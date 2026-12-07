using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Threading;
using YouTube.Data;
using YouTube.Player.DirectShow;
using YouTube.Streaming;

namespace YouTube.Player
{
    public enum PlayerState
    {
        /// <summary>
        /// Nothing loaded
        /// </summary>
        Closed,

        /// <summary>
        /// A video is set but not opened yet: it's opened (downloaded) when played
        /// </summary>
        Ready,

        /// <summary>
        /// Downloading the start of the video and building the graph
        /// </summary>
        Opening,

        /// <summary>
        /// Paused while waiting for data to play
        /// </summary>
        Buffering,

        Playing,
        Paused,
        Ended
    }

    /// <summary>
    /// Playback of a video: it's downloaded into a MediaSource (cache file) with HTTP range requests,
    /// and played by a DirectShow graph from there. Handles the play state, buffering (the graph is paused
    /// while the data at the play position isn't downloaded), seeking, volume, and the fallback between
    /// stream URLs (the next one is tried when one can't be played).
    ///
    /// When saving, the file is kept: once complete it's in the downloads folder, and if the video is left
    /// before that, the rest is downloaded by the DownloadManager.
    ///
    /// Raises its events on the UI thread.
    /// </summary>
    public class PlayerController
    {
        private const long Second = 10000000;
        private const long ResumeAhead = 3 * Second; // buffering ends when this much is downloaded ahead
        private const long StallAhead = Second / 2;  // playing pauses when less than this is

        private readonly PlayerHostForm host;
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer timer;

        private Entry entry;
        private List<string> urls = new List<string>();
        private int urlIndex;
        private string filePath;
        private bool save;

        private int attempt; // changes with every open, to ignore results of earlier ones
        private bool wantPlay;
        private bool started; // the current source has played: its errors don't lead to a fallback
        private PlayerState state = PlayerState.Closed;
        private double pendingSeek = -1;

        private MediaSource source;
        private Mp4Demuxer demuxer;
        private GraphPlayer graph;

        private int volume = 100;
        private bool mute;

        private int rangesVersion = -1;
        private List<Range<double>> bufferedRanges = new List<Range<double>>();

        public PlayerController(PlayerHostForm host)
        {
            this.host = host;
            dispatcher = Dispatcher.CurrentDispatcher;

            host.Clicked += delegate { if (Clicked != null) Clicked(this, EventArgs.Empty); };
            host.DoubleClicked += delegate { if (DoubleClicked != null) DoubleClicked(this, EventArgs.Empty); };
            host.GraphNotify += delegate { OnGraphEvents(); };

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += delegate
            {
                CheckBuffering();
                OnTick();
            };
        }

        /// <summary>
        /// Play state changed (playing, paused, buffering, ...)
        /// </summary>
        public event EventHandler StateChanged;

        /// <summary>
        /// Playback reached the end of the video
        /// </summary>
        public event EventHandler MediaEnded;

        /// <summary>
        /// The video can't be played (none of the stream URLs, or the download failed)
        /// </summary>
        public event EventHandler Failed;

        /// <summary>
        /// Position and buffer update (every 250 ms while a video is open)
        /// </summary>
        public event EventHandler Tick;

        public event EventHandler Clicked;

        public event EventHandler DoubleClicked;

        public PlayerState State
        {
            get { return state; }
        }

        /// <summary>
        /// Playing, or about to (opening or buffering to play)
        /// </summary>
        public bool IsPlaying
        {
            get
            {
                return state == PlayerState.Playing
                    || (wantPlay && (state == PlayerState.Opening || state == PlayerState.Buffering));
            }
        }

        /// <summary>
        /// The video is open: there's a video frame to show, and it can be seeked
        /// </summary>
        public bool HasVideo
        {
            get
            {
                return graph != null && (state == PlayerState.Playing || state == PlayerState.Paused
                    || state == PlayerState.Buffering || state == PlayerState.Ended);
            }
        }

        /// <summary>
        /// The video file being played, or downloaded while it's played
        /// </summary>
        public MediaSource Source
        {
            get { return source; }
        }

        /// <summary>
        /// Name of the renderer showing the video (diagnostics)
        /// </summary>
        public string RendererName
        {
            get { return graph != null ? graph.VideoRendererName : null; }
        }

        /// <summary>
        /// The filters playing the video (diagnostics)
        /// </summary>
        public string GraphDescription
        {
            get { return graph != null ? string.Join(", ", graph.GetFilterNames().ToArray()) : null; }
        }

        public double Position
        {
            get
            {
                if (graph != null) return graph.Position / (double)Second;
                return pendingSeek >= 0 ? pendingSeek : 0;
            }
            set
            {
                var duration = Duration;
                if (duration > 0) value = Math.Min(value, duration - 0.5);
                value = Math.Max(0, value);

                if (graph == null)
                {
                    pendingSeek = value;
                    OnTick();
                    return;
                }

                graph.Position = (long)(value * Second);

                if (state == PlayerState.Ended)
                {
                    SetState(wantPlay ? PlayerState.Buffering : PlayerState.Paused);
                    timer.Start();
                }

                CheckBuffering();
                OnTick();
            }
        }

        public double Duration
        {
            get { return demuxer != null ? demuxer.DurationSeconds : 0; }
        }

        /// <summary>
        /// Parts of the video that are downloaded (seconds)
        /// </summary>
        public List<Range<double>> BufferedRanges
        {
            get
            {
                if (demuxer == null || source == null)
                {
                    bufferedRanges = new List<Range<double>>();
                    rangesVersion = -1;
                    return bufferedRanges;
                }

                var version = source.Cache.Version;
                if (version == rangesVersion) return bufferedRanges;
                rangesVersion = version;

                var result = new List<Range<double>>();

                if (source.IsComplete)
                {
                    result.Add(new Range<double>(0, demuxer.DurationSeconds));
                }
                else
                {
                    foreach (var range in demuxer.GetAvailableTimes(source.Cache.GetRanges()))
                        result.Add(new Range<double>(range.Start / (double)Second, range.End / (double)Second));
                }

                bufferedRanges = result;
                return result;
            }
        }

        public bool Mute
        {
            get { return mute; }
            set
            {
                mute = value;
                ApplyVolume();
                OnStateChanged();
            }
        }

        public int Volume
        {
            get { return volume; }
            set
            {
                volume = Math.Max(0, Math.Min(100, value));
                if (value > 0) mute = false;
                ApplyVolume();
                OnStateChanged();
            }
        }

        /// <summary>
        /// Sets a video from a list of stream URLs, best first; the next one is tried if one fails.
        /// It's downloaded once played (now if play).
        /// </summary>
        public void Open(Entry video, IList<string> streamUrls, bool saveVideo, bool play)
        {
            Clear();

            entry = video;
            urls = new List<string>(streamUrls);
            urlIndex = 0;
            filePath = null;
            save = saveVideo;

            if (urls.Count == 0)
            {
                OnFailed();
                return;
            }

            Load(play);
        }

        /// <summary>
        /// Sets a local file
        /// </summary>
        public void OpenFile(string path, Entry video, bool play)
        {
            Clear();

            entry = video;
            urls = new List<string>();
            filePath = path;
            save = false;

            Load(play);
        }

        private void Load(bool play)
        {
            wantPlay = play;
            SetState(PlayerState.Ready);

            if (play) StartOpen();
        }

        public void Play()
        {
            wantPlay = true;

            switch (state)
            {
                case PlayerState.Ready:
                    StartOpen();
                    break;

                case PlayerState.Ended:
                    Position = 0;
                    break;

                case PlayerState.Paused:
                    SetState(PlayerState.Buffering);
                    CheckBuffering();
                    break;

                case PlayerState.Opening:
                case PlayerState.Buffering:
                    OnStateChanged();
                    CheckBuffering();
                    break;
            }
        }

        public void Pause()
        {
            wantPlay = false;

            if (graph != null && (state == PlayerState.Playing || state == PlayerState.Buffering))
            {
                graph.Pause();
                SetState(PlayerState.Paused);
            }
            else
            {
                OnStateChanged();
            }
        }

        public void PlayPause()
        {
            if (IsPlaying)
                Pause();
            else
                Play();
        }

        public void SeekBy(double seconds)
        {
            Position = Position + seconds;
        }

        /// <summary>
        /// Seeks to a fraction (0 - 1) of the video
        /// </summary>
        public void SeekToFraction(double fraction)
        {
            Position = Duration * fraction;
        }

        /// <summary>
        /// Unloads the current video. If it was being saved and isn't complete, the download manager
        /// finishes it.
        /// </summary>
        public void Clear()
        {
            Unload(true);
            SetState(PlayerState.Closed);
        }

        /// <summary>
        /// Unloads the video at shutdown: a partial saved video is kept to resume later
        /// </summary>
        public void Close()
        {
            Unload(false);
            state = PlayerState.Closed;
        }

        private void Unload(bool handOver)
        {
            attempt++;
            timer.Stop();

            CloseGraph();

            if (source != null)
            {
                var s = source;
                source = null;

                if (!started && !s.IsResumed)
                {
                    // never played: nothing worth keeping
                    s.Discard();
                }
                else
                {
                    if (handOver && s.Save && !s.IsComplete && !s.IsLocalFile && s.Entry != null)
                        DownloadManager.Enqueue(s.Entry, false); // takes over the open source

                    s.Release();
                }
            }

            pendingSeek = -1;
            started = false;
            rangesVersion = -1;
        }

        private void CloseGraph()
        {
            host.Graph = null;

            if (graph != null)
            {
                graph.Dispose();
                graph = null;
            }

            demuxer = null;
        }

        #region Opening

        private void StartOpen()
        {
            var id = ++attempt;
            SetState(PlayerState.Opening);

            try
            {
                if (filePath != null)
                {
                    source = MediaSource.OpenFile(filePath, entry);
                }
                else
                {
                    source = MediaSource.Acquire(entry, urls[urlIndex], save);
                    if (source == null) throw new InvalidOperationException("The video couldn't be opened.");
                }
            }
            catch (Exception ex)
            {
                OnOpenFailed(id, ex);
                return;
            }

            var reader = source.Cache.CreateReader();

            // the moov box can take a while: the start of the file (or its end) has to be downloaded first
            ThreadPool.QueueUserWorkItem(delegate
            {
                Mp4Demuxer result = null;
                Exception error = null;

                try
                {
                    result = Mp4Demuxer.Open(reader);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    reader.Close();
                }

                dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
                {
                    if (id != attempt) return;

                    if (error != null)
                        OnOpenFailed(id, error);
                    else
                        OnDemuxed(id, result);
                });
            });
        }

        private void OnDemuxed(int id, Mp4Demuxer result)
        {
            demuxer = result;

            try
            {
                graph = GraphPlayer.Build(result, source.Cache, host.Handle, PlayerHostForm.GraphNotifyMessage);
            }
            catch (Exception ex)
            {
                OnOpenFailed(id, ex);
                return;
            }

            var current = graph;
            graph.Source.Starving += delegate
            {
                dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
                {
                    if (graph == current) CheckBuffering();
                });
            };
            graph.Source.StreamError += (s, e) =>
            {
                var error = e.GetException();
                dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
                {
                    if (graph == current) OnPlaybackError(error);
                });
            };

            ApplyVolume();

            if (pendingSeek >= 0)
            {
                graph.Position = (long)(pendingSeek * Second);
                pendingSeek = -1;
            }

            host.Graph = graph;
            System.Diagnostics.Debug.WriteLine("Playing with: " + GraphDescription);

            // the pins start reading (and the renderers wait for their first frames)
            graph.Pause();
            timer.Start();

            CheckBuffering();
            OnTick();
        }

        private void OnOpenFailed(int id, Exception error)
        {
            if (id != attempt) return;

            System.Diagnostics.Debug.WriteLine("Can't play " + (filePath ?? (urlIndex < urls.Count ? urls[urlIndex] : "")) + ": " + error);

            var resumed = source != null && source.IsResumed;

            timer.Stop();
            CloseGraph();

            if (source != null)
            {
                // the data of a URL that didn't work isn't worth keeping
                source.Discard();
                source = null;
            }

            if (filePath == null && !started)
            {
                // a resumed download's URL may have expired: start over with the same stream
                if (!resumed) urlIndex++;

                if (urlIndex < urls.Count)
                {
                    StartOpen();
                    return;
                }
            }

            Unload(false);
            SetState(PlayerState.Closed);
            OnFailed();
        }

        // reading failed while playing (the download gave up)
        private void OnPlaybackError(Exception error)
        {
            if (!started)
            {
                OnOpenFailed(attempt, error);
                return;
            }

            System.Diagnostics.Debug.WriteLine("Playback failed: " + error);

            Unload(false);
            SetState(PlayerState.Closed);
            OnFailed();
        }

        #endregion

        #region Buffering

        // pauses the graph while the data at the play position isn't downloaded, plays once enough is
        private void CheckBuffering()
        {
            if (graph == null || demuxer == null) return;

            switch (state)
            {
                case PlayerState.Opening:
                case PlayerState.Buffering:
                    if (HasDataAhead(ResumeAhead))
                    {
                        if (wantPlay)
                        {
                            graph.Run();
                            started = true;
                            SetState(PlayerState.Playing);
                        }
                        else
                        {
                            SetState(PlayerState.Paused);
                        }
                    }
                    break;

                case PlayerState.Playing:
                    if (!HasDataAhead(StallAhead))
                    {
                        graph.Pause();
                        SetState(PlayerState.Buffering);
                    }
                    break;
            }
        }

        private bool HasDataAhead(long ahead)
        {
            if (source.IsComplete) return true;

            var position = graph.Position;
            var end = Math.Min(position + ahead, demuxer.Duration);
            return demuxer.IsAvailable(source.Cache.GetRanges(), position, end);
        }

        #endregion

        private void OnGraphEvents()
        {
            if (graph == null) return;

            foreach (var code in graph.GetEvents())
            {
                switch (code)
                {
                    case EventCode.Complete:
                        OnEnded();
                        break;

                    case EventCode.ErrorAbort:
                    case EventCode.ErrorAbortEx:
                    case EventCode.UserAbort:
                        OnPlaybackError(new InvalidOperationException("Playback stopped (event " + code + ")."));
                        return;
                }
            }
        }

        private void OnEnded()
        {
            if (state == PlayerState.Ended) return;

            graph.Pause();
            wantPlay = false;
            timer.Stop();

            SetState(PlayerState.Ended);
            OnTick();

            if (MediaEnded != null) MediaEnded(this, EventArgs.Empty);
        }

        private void ApplyVolume()
        {
            if (graph == null) return;

            // perceived loudness: amplitude follows the square of the volume
            var level = mute || volume == 0 ? -10000 : (int)Math.Round(4000 * Math.Log10(volume / 100.0));
            graph.SetVolume(level);
        }

        private void SetState(PlayerState value)
        {
            state = value;
            OnStateChanged();
            OnTick();
        }

        private void OnStateChanged()
        {
            if (StateChanged != null) StateChanged(this, EventArgs.Empty);
        }

        private void OnTick()
        {
            if (Tick != null) Tick(this, EventArgs.Empty);
        }

        private void OnFailed()
        {
            if (Failed != null) Failed(this, EventArgs.Empty);
        }
    }
}
