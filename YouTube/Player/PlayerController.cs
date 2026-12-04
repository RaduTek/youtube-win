using System;
using System.Collections.Generic;
using System.Windows.Threading;
using WMPLib;

namespace YouTube.Player
{
    /// <summary>
    /// Playback through the Windows Media Player control: play state, position, volume, and the
    /// fallback between stream URLs (the next one is tried when one can't be played).
    /// Raises its events on the UI thread.
    /// </summary>
    public class PlayerController
    {
        private readonly AxWMPLib.AxWindowsMediaPlayer wmp;
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer timer;

        private List<string> urls = new List<string>();
        private int urlIndex;
        private int attempt; // changes with every URL set, to ignore errors of earlier ones
        private bool autoPlay;
        private bool started; // the current URL has played, its errors don't lead to a fallback

        public PlayerController(AxWMPLib.AxWindowsMediaPlayer wmp)
        {
            this.wmp = wmp;
            dispatcher = Dispatcher.CurrentDispatcher;

            wmp.uiMode = "none";
            wmp.stretchToFit = true;
            wmp.enableContextMenu = false;
            wmp.settings.enableErrorDialogs = false;
            wmp.settings.autoStart = false;
            wmp.settings.volume = 100;

            wmp.PlayStateChange += Wmp_PlayStateChange;
            wmp.MediaError += delegate { OnError(); };
            wmp.ErrorEvent += delegate { OnError(); };
            wmp.ClickEvent += Wmp_ClickEvent;
            wmp.DoubleClickEvent += Wmp_DoubleClickEvent;

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += delegate { OnTick(); };
        }

        /// <summary>
        /// Play state changed (playing, paused, stopped, ...)
        /// </summary>
        public event EventHandler StateChanged;

        /// <summary>
        /// Playback reached the end of the video
        /// </summary>
        public event EventHandler MediaEnded;

        /// <summary>
        /// None of the stream URLs could be played
        /// </summary>
        public event EventHandler Failed;

        /// <summary>
        /// Position update while playing (every 250 ms)
        /// </summary>
        public event EventHandler Tick;

        public event EventHandler Clicked;

        public event EventHandler DoubleClicked;

        public WMPPlayState State
        {
            get { return wmp.playState; }
        }

        public bool IsPlaying
        {
            get { return wmp.playState == WMPPlayState.wmppsPlaying; }
        }

        /// <summary>
        /// Playing or paused: there's a video frame to show
        /// </summary>
        public bool HasVideo
        {
            get
            {
                var state = wmp.playState;
                return state == WMPPlayState.wmppsPlaying || state == WMPPlayState.wmppsPaused
                    || state == WMPPlayState.wmppsScanForward || state == WMPPlayState.wmppsScanReverse;
            }
        }

        public double Position
        {
            get { return wmp.Ctlcontrols.currentPosition; }
            set
            {
                var duration = Duration;
                if (duration > 0) value = Math.Min(value, duration - 0.5);
                wmp.Ctlcontrols.currentPosition = Math.Max(0, value);
                OnTick();
            }
        }

        public double Duration
        {
            get { return wmp.currentMedia != null ? wmp.currentMedia.duration : 0; }
        }

        /// <summary>
        /// Position up to which the video is downloaded (progressive download)
        /// </summary>
        public double BufferedPosition
        {
            get
            {
                try
                {
                    return Duration * wmp.network.downloadProgress / 100.0;
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        public bool Mute
        {
            get { return wmp.settings.mute; }
            set
            {
                wmp.settings.mute = value;
                OnStateChanged();
            }
        }

        public int Volume
        {
            get { return wmp.settings.volume; }
            set
            {
                wmp.settings.volume = Math.Max(0, Math.Min(100, value));
                if (value > 0 && wmp.settings.mute) wmp.settings.mute = false;
                OnStateChanged();
            }
        }

        /// <summary>
        /// Opens a video from a list of stream URLs, best first; the next one is tried if one fails
        /// </summary>
        public void Open(IList<string> streamUrls, bool play)
        {
            urls = new List<string>(streamUrls);
            urlIndex = 0;
            autoPlay = play;

            if (urls.Count == 0)
            {
                Clear();
                OnFailed();
                return;
            }

            SetUrl(urls[0]);
        }

        /// <summary>
        /// Opens a local file
        /// </summary>
        public void OpenFile(string path, bool play)
        {
            Open(new[] { path }, play);
        }

        public void Play()
        {
            wmp.Ctlcontrols.play();
        }

        public void Pause()
        {
            wmp.Ctlcontrols.pause();
        }

        public void PlayPause()
        {
            if (IsPlaying)
                Pause();
            else
                Play();
        }

        /// <summary>
        /// Unloads the current video
        /// </summary>
        public void Clear()
        {
            attempt++;
            urls.Clear();
            wmp.URL = "";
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

        public void Close()
        {
            timer.Stop();
            try
            {
                wmp.Ctlcontrols.stop();
            }
            catch (Exception) { }
        }

        private void SetUrl(string url)
        {
            attempt++;
            started = false;

            wmp.settings.autoStart = false;
            wmp.URL = url;

            if (autoPlay) wmp.Ctlcontrols.play();
        }

        private void OnError()
        {
            var failedAttempt = attempt;

            // WMP doesn't allow changing the media from within its events
            dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
            {
                // already moved on, not playing anything, or failing after it played
                if (failedAttempt != attempt || urls.Count == 0 || started) return;

                urlIndex++;
                if (urlIndex < urls.Count)
                {
                    SetUrl(urls[urlIndex]);
                }
                else
                {
                    Clear();
                    OnFailed();
                }
            });
        }

        private void Wmp_PlayStateChange(object sender, AxWMPLib._WMPOCXEvents_PlayStateChangeEvent e)
        {
            switch ((WMPPlayState)e.newState)
            {
                case WMPPlayState.wmppsPlaying:
                    // this URL works: no more fallbacks once it's played
                    started = true;
                    timer.Start();
                    break;

                case WMPPlayState.wmppsPaused:
                case WMPPlayState.wmppsStopped:
                    timer.Stop();
                    break;

                case WMPPlayState.wmppsMediaEnded:
                    timer.Stop();

                    // only fires when playback reaches the end (unlike Stopped, which also follows
                    // a stop, URL change or error); WMP doesn't allow changing the media from here
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
                    {
                        if (MediaEnded != null) MediaEnded(this, EventArgs.Empty);
                    });
                    break;
            }

            OnStateChanged();
            OnTick();
        }

        private void Wmp_ClickEvent(object sender, AxWMPLib._WMPOCXEvents_ClickEvent e)
        {
            if ((e.nButton & 1) == 1 && Clicked != null)
                Clicked(this, EventArgs.Empty);
        }

        private void Wmp_DoubleClickEvent(object sender, AxWMPLib._WMPOCXEvents_DoubleClickEvent e)
        {
            if ((e.nButton & 1) == 1 && DoubleClicked != null)
                DoubleClicked(this, EventArgs.Empty);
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
