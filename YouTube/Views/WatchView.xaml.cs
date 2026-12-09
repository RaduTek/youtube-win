using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using YouTube.Api;
using YouTube.Data;
using YouTube.Player;
using YouTube.Streaming;
using YouTube.Themes;

namespace YouTube.Views
{
    /// <summary>
    /// Watch page: video (played in the host window over VideoArea), player controls,
    /// details and comments, related videos and the queue
    /// </summary>
    public partial class WatchView : UserControl
    {
        private const double MinDetailsHeight = 154;
        private const double ExpandedVideoScale = 0.4;   // video height with the details pane expanded
        private const double MinExpandedVideoHeight = 90;
        private const double SeekStep = 5, SmallSeekStep = 1;
        private const int VolumeStep = 10;

        private enum Cover { None, Start, Loading, End, Message }

        private DispatcherTimer clickTimer;
        private bool detailsExpanded; // the selected details tab was clicked again: the pane is taller
        private bool helpShown;
        private FrameworkElement bufferingIndicator; // over the playing video, while it buffers (DWM only)

        private PlayerHostForm host;
        private PlayerController player;
        private VideoSurface surface;

        private VideoDetails video; // shown video
        private Entry pendingVideo; // queued before anything was loaded, shown when switching to Watch

        private readonly NavigationHistory<Entry> history = new NavigationHistory<Entry>();
        private bool navigatingBack;

        private readonly RequestCounter detailsRequests = new RequestCounter();
        private readonly RequestCounter relatedRequests = new RequestCounter();
        private readonly RequestCounter commentsRequests = new RequestCounter();
        private string commentsVideoId;

        private bool autoPlay; // start playback once the video is opened
        private bool historyPending; // add to history once it plays
        private bool streamsOpened; // the player has the video's URLs
        private bool loadingQueueMore;

        private Cover cover = Cover.None;
        private Action messageAction;

        private bool largeLayout;

        // music mode: the video is shown in place of the album art (kept while switching songs)
        private bool showVideoView;

        private readonly ObservableCollection<VideoItem> related = new ObservableCollection<VideoItem>();
        private readonly ObservableCollection<VideoItem> queue = new ObservableCollection<VideoItem>();

        public WatchView()
        {
            InitializeComponent();

            RelatedList.ItemsSource = related;
            QueueList.ItemsSource = queue;

            history.Changed += delegate { if (HistoryChanged != null) HistoryChanged(this, EventArgs.Empty); };
            PlaybackQueue.Changed += delegate { RenderQueue(); RefreshRelated(); };
            DownloadManager.Changed += DownloadManager_Changed;
            LocalFeed.Favorites.Changed += delegate { RefreshDetails(); };
            LocalFeed.Subscriptions.Changed += delegate { RefreshDetails(); };
            LocalFeed.Artists.Changed += delegate { RefreshDetails(); };

            CommandBindings.Add(new CommandBinding(VideoCommands.Play, Play_Executed));
            CommandBindings.Add(new CommandBinding(VideoCommands.ToggleQueue, (s, e) => ToggleQueued(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.RemoveFromQueue, (s, e) => PlaybackQueue.Remove(PlaybackQueue.IndexOf(((VideoItem)e.Parameter).VideoId))));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannel, (s, e) => MainWindow.Instance.OpenChannel(((VideoItem)e.Parameter).Entry)));

            QueueList.PreviewMouseLeftButtonDown += QueueList_PreviewMouseLeftButtonDown;
            QueueList.PreviewMouseMove += QueueList_PreviewMouseMove;
            QueueList.PreviewMouseLeftButtonUp += QueueList_PreviewMouseLeftButtonUp;
            RelatedList.PreviewMouseLeftButtonDown += RelatedList_PreviewMouseLeftButtonDown;
            QueueList.LostMouseCapture += delegate { EndQueueDrag(false); };

            QueueAutoPlayButton.IsChecked = Settings.Default.QueueAutoPlay;
            QueueRepeatButton.IsChecked = PlaybackQueue.Repeat = Settings.Default.QueueRepeat;
            QueueShuffleButton.IsChecked = PlaybackQueue.Shuffle = Settings.Default.QueueShuffle;

            RenderQueue();
            ShowCover(Cover.None);
        }

        public event EventHandler HistoryChanged;

        public event EventHandler HasVideoChanged;

        public bool HasVideo
        {
            get { return video != null || pendingVideo != null; }
        }

        public string VideoTitle
        {
            get { return video != null ? video.Title : null; }
        }

        public bool CanGoBack
        {
            get { return history.CanGoBack; }
        }

        #region Player setup

        /// <summary>
        /// Creates the video window; needs the main window's handle
        /// </summary>
        public void InitializePlayer(Window window)
        {
            host = new PlayerHostForm();
            host.Initialize(new System.Windows.Interop.WindowInteropHelper(window).Handle);

            player = new PlayerController(host);
            player.StateChanged += Player_StateChanged;
            player.Tick += Player_Tick;
            player.MediaEnded += delegate { PlayAfterVideoEnded(); };
            player.Failed += Player_Failed;
            // a click plays or pauses once it's clear it isn't the first click of a double-click (full screen):
            // double-tapping the video doesn't pause and resume it
            clickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime) };
            clickTimer.Tick += delegate
            {
                clickTimer.Stop();
                if (player.HasVideo) player.PlayPause();
            };
            player.Clicked += delegate
            {
                // the video is in another window: clicking it doesn't take the focus from the search box by itself
                MainWindow.Instance.ReleaseTextFocus();
                if (Settings.Default.ClickToPlayPause) clickTimer.Start();
            };
            player.DoubleClicked += delegate
            {
                clickTimer.Stop();
                ToggleFullscreen();
            };

            surface = new VideoSurface(window, host);
            surface.Target = VideoArea;
            surface.OverlayKeyDown += (s, e) => HandleKey(e);
            surface.CompositionChanged += delegate { UpdateVideoVisible(); };

            // a small box: the spinner's animation only redraws that much of the window over the video
            bufferingIndicator = new Border
            {
                Width = 60,
                Height = 60,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)),
                Child = new Control { Style = (Style)FindResource("LoadingSpinner"), Foreground = Brushes.White },
            };

            InitializePlayerBar();
            UpdatePlayerButtons();
        }

        #region Browse playback bar

        private PlayerBar playerBar;

        private void InitializePlayerBar()
        {
            playerBar = MainWindow.Instance.BrowsePlayerBar;

            playerBar.Prev.Click += delegate { PlayPreviousInQueue(); };
            playerBar.Play.Click += delegate { TogglePlay(); };
            playerBar.Next.Click += delegate { PlayNextInQueue(); };
            playerBar.Mute.Click += delegate { player.Mute = !player.Mute; };
            playerBar.Repeat.Click += delegate { SetQueueRepeat(playerBar.Repeat.IsChecked == true); };
            playerBar.Shuffle.Click += delegate { SetQueueShuffle(playerBar.Shuffle.IsChecked == true); };
            playerBar.Seek.SeekFinished += SeekBar_SeekFinished;
            playerBar.VideoClicked += delegate { MainWindow.Instance.ShowWatch(); };
            playerBar.VideoView.Click += delegate { SetVideoView(playerBar.VideoView.IsChecked == true); };
            playerBar.Favorite.Click += delegate { FavoriteButton_Click(null, null); UpdatePlayerBarActions(); };
            playerBar.Download.Click += delegate { DownloadButton_Click(null, null); UpdatePlayerBarActions(); };

            UpdateQueueModeButtons();
            UpdatePlayerBar();
        }

        /// <summary>
        /// Shows the Browse playback bar while the video keeps playing in Browse, with the current video
        /// </summary>
        public void UpdatePlayerBar()
        {
            if (playerBar == null) return;

            // in the music mode the bar is also the player controls of Watch
            var onWatch = MainWindow.Instance.IsWatchVisible;
            var show = IsPlayingInBrowse || (MusicMode && onWatch && video != null);
            playerBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;

            // (its seek bar is kept up to date with the player's, shown or not)
            playerBar.SetMusicMode(MusicMode, onWatch);
            playerBar.VideoView.IsChecked = showVideoView && !IsAudioOnly;
            playerBar.SetVideoViewEnabled(!IsAudioOnly);
            UpdatePlayerBarActions();
            playerBar.SetVideo(video.VideoId, video.Entry.IsMusic ? video.Entry.GetThumbnailUrl(120, true) : null, video.Title, video.Author);
        }

        // favorite and download state of the video playing
        private void UpdatePlayerBarActions()
        {
            if (playerBar == null || video == null) return;

            playerBar.SetActions(video.IsFavorite, video.IsDownloaded, video.IsDownloaded ? "Show the downloaded file" : video.DownloadToolTip);
        }

        // a song: there's no video to show
        private bool IsAudioOnly
        {
            get { return video != null && StreamSelector.IsAudioOnly(video.Entry); }
        }

        #endregion

        public void Shutdown()
        {
            if (player == null) return;

            player.Close();
            surface.Close();
            host.Close();
            host.Dispose();
        }

        #endregion

        #region Loading videos

        /// <summary>
        /// Loads a video by id (command line): the full entry is fetched first
        /// </summary>
        public void LoadVideo(string videoId)
        {
            pendingVideo = null;
            MainWindow.Instance.ShowWatch();
            ShowCover(Cover.Loading);

            var requestId = detailsRequests.Next();

            Async.Run(
                () => GDataClient.Video(videoId),
                entry =>
                {
                    if (!detailsRequests.IsCurrent(requestId)) return;
                    UpdateSubscriptionName(entry);
                    ShowVideo(entry, true, Settings.Default.AutoPlayVideo);
                },
                ex =>
                {
                    if (!detailsRequests.IsCurrent(requestId)) return;

                    // a downloaded or watched video can still be shown from what was saved of it
                    var local = LocalFeed.Downloads.Find(videoId) ?? LocalFeed.History.Find(videoId) ?? LocalFeed.Favorites.Find(videoId);
                    if (local != null)
                        ShowVideo(local, true, Settings.Default.AutoPlayVideo);
                    else
                        ShowMessage("The video could not be loaded.\n" + ex.Message, "Retry", () => LoadVideo(videoId));
                });
        }

        public void AddToQueue(Entry entry)
        {
            PlaybackQueue.Add(entry);

            // nothing loaded since app start: make it the current video, without switching view or playing
            if (!HasVideo)
            {
                pendingVideo = entry;
                OnHasVideoChanged();
            }
        }

        // Thumbnail queue button: adds the video, or removes it if already queued
        public void ToggleQueued(Entry entry)
        {
            var index = PlaybackQueue.IndexOf(entry.VideoId);

            if (index >= 0)
                PlaybackQueue.Remove(index);
            else
                AddToQueue(entry);
        }

        // Play button of a related video: what happens to the queue depends on the queuing mode
        public void PlayInNewQueue(Entry entry)
        {
            Play(entry, null, null, false);
        }

        // Play button on a feed item: with the Replace mode the queue becomes the feed, continuing with nextUrl when its end
        // is reached. replace: play all, the queue is replaced whatever the mode.
        public void PlayFromFeed(Entry entry, IEnumerable<Entry> feedEntries, string nextUrl, bool replace)
        {
            Play(entry, feedEntries, nextUrl, replace);
        }

        public void PlayFromFeed(Entry entry, IEnumerable<Entry> feedEntries, string nextUrl)
        {
            Play(entry, feedEntries, nextUrl, false);
        }

        // Plays a video that isn't taken from the queue; list is the feed it's in, if any
        private void Play(Entry entry, IEnumerable<Entry> list, string nextUrl, bool replace)
        {
            var mode = replace ? QueueMode.Replace : PlaybackQueue.ParseMode(Settings.Default.QueueMode);

            if (mode == QueueMode.Keep)
            {
                if (!ShowIfLoaded(entry, false)) ShowVideo(entry, false, true, false);
                return;
            }

            if (mode == QueueMode.Replace)
            {
                if (list == null)
                {
                    if (ShowIfLoaded(entry, false)) return;

                    loadingQueueMore = false;
                    PlaybackQueue.Clear();
                }
                else
                {
                    loadingQueueMore = false;
                    PlaybackQueue.ReplaceWithFeed(list, nextUrl);
                }
            }

            var index = PlaybackQueue.IndexOf(entry.VideoId);
            if (index < 0) index = PlaybackQueue.Add(entry);

            if (ShowIfLoaded(entry, false))
                PlaybackQueue.SetCurrent(entry.VideoId);
            else
                PlayQueueItem(index, false);
        }

        // The video is already loaded: switch to it instead of reloading it.
        // keepView: stay in Browse, if the video plays there (queue navigation from its playback bar, the next video).
        private bool ShowIfLoaded(Entry entry, bool keepView)
        {
            if (video == null || video.VideoId != entry.VideoId) return false;

            if (!keepView || !IsPlayingInBrowse) MainWindow.Instance.ShowWatch();
            return true;
        }

        // The previous, next or ended video's next one: the view stays (Browse, if it plays there)
        private void PlayQueueItem(int index)
        {
            PlayQueueItem(index, true);
        }

        private void PlayQueueItem(int index, bool keepView)
        {
            if (index < 0 || index >= PlaybackQueue.Items.Count) return;

            var entry = PlaybackQueue.Items[index];
            if (ShowIfLoaded(entry, keepView))
            {
                // replay from the queue
                if (!player.IsPlaying) player.Play();
                return;
            }

            // queue playback starts regardless of the auto play setting
            ShowVideo(entry, false, true, keepView);
        }

        // the video keeps playing in Browse, with the playback bar
        private bool IsPlayingInBrowse
        {
            get { return !MainWindow.Instance.IsWatchVisible && Settings.Default.PlayInBrowse && video != null; }
        }

        // Loads the next page of the queue's feed; done(true) when new items were appended
        private void LoadMoreQueue(Action<bool> done)
        {
            var url = PlaybackQueue.NextUrl;
            if (url == null || loadingQueueMore)
            {
                if (done != null) done(false);
                return;
            }

            loadingQueueMore = true;
            UpdateQueueFooter();

            Async.Run(
                () => GDataClient.GetFeed(url),
                feed =>
                {
                    // the queue was replaced while loading
                    if (!loadingQueueMore || PlaybackQueue.NextUrl != url) return;

                    loadingQueueMore = false;

                    var before = PlaybackQueue.Items.Count;
                    if (feed.Entries != null)
                        PlaybackQueue.AppendFeed(feed);
                    else
                        UpdateQueueFooter();

                    if (done != null) done(PlaybackQueue.Items.Count > before);
                },
                ex =>
                {
                    if (!loadingQueueMore || PlaybackQueue.NextUrl != url) return;

                    loadingQueueMore = false;
                    UpdateQueueFooter();

                    if (done != null) done(false);
                });
        }

        // A video played to its end: continue with the queue, unless auto play is off
        private void PlayAfterVideoEnded()
        {
            // the music mode always continues with the queue
            if (MusicMode || Settings.Default.QueueAutoPlay)
                PlayNextInQueue();
            else
                ShowCover(Cover.End);
        }

        // The end of the queue: starts again if repeat is on
        private void PlayAfterQueueEnded()
        {
            var index = PlaybackQueue.GetRepeatIndex();
            if (index >= 0)
                PlayQueueItem(index);
            else
                ShowCover(Cover.End);
        }

        // Plays the item after the current one, loading the next page of the feed first if the loaded part has ended
        private void PlayNextInQueue()
        {
            var next = PlaybackQueue.GetNextIndex();
            if (next >= 0)
            {
                PlayQueueItem(next);
                return;
            }

            if (PlaybackQueue.NextUrl == null)
            {
                PlayAfterQueueEnded();
                return;
            }

            LoadMoreQueue(delegate(bool added)
            {
                // pages that only held queued videos: keep going
                if (!added && PlaybackQueue.NextUrl != null && !loadingQueueMore)
                {
                    PlayNextInQueue();
                    return;
                }

                var index = PlaybackQueue.GetNextIndex();
                if (index >= 0)
                    PlayQueueItem(index);
                else
                    PlayAfterQueueEnded();
            });
        }

        private void PlayPreviousInQueue()
        {
            var index = PlaybackQueue.GetPreviousIndex();
            if (index >= 0)
                PlayQueueItem(index);
            else if (player.HasVideo)
                player.Position = 0;
        }

        /// <summary>
        /// Shows a video and starts loading it.
        /// complete: the entry came from the video API (it has all the streams and details).
        /// play: start playback once it's opened; otherwise the start screen is shown.
        /// </summary>
        private void ShowVideo(Entry entry, bool complete, bool play)
        {
            ShowVideo(entry, complete, play, false);
        }

        // keepView: stay in Browse, if the video plays there
        private void ShowVideo(Entry entry, bool complete, bool play, bool keepView)
        {
            var hadVideo = HasVideo;
            var showWatch = !keepView || !IsPlayingInBrowse;

            pendingVideo = null;
            video = new VideoDetails(entry, complete);
            video.PropertyChanged += delegate { UpdatePlayerBarActions(); };
            DetailsPanel.DataContext = video;
            DetailsPanel.Visibility = Visibility.Visible;

            autoPlay = play;
            historyPending = !play;
            streamsOpened = false;

            if (!navigatingBack && (history.Current == null || history.Current.VideoId != entry.VideoId))
                history.Push(entry);

            if (play) LocalFeed.History.Add(entry);

            PlaybackQueue.SetCurrent(entry.VideoId);

            if (showWatch) MainWindow.Instance.ShowWatch();
            MainWindow.Instance.UpdateTitle();
            if (!hadVideo) OnHasVideoChanged();

            // player
            player.Clear();
            CoverThumbnail.VideoId = entry.VideoId;
            ArtThumbnail.Url = entry.IsMusic ? entry.GetThumbnailUrl(544, true) : null; // the album art of a song
            ArtThumbnail.VideoId = entry.VideoId;
            foreach (var seekBar in SeekBars)
            {
                seekBar.IsEnabled = false;
                seekBar.Maximum = Math.Max(1, entry.Media != null && entry.Media.Duration != null ? entry.Media.Duration.Seconds : 1);
                seekBar.SetPosition(0);
                seekBar.BufferRanges = null;
            }
            UpdateTime();
            UpdatePlayerBar();

            ShowCover(play ? Cover.Loading : Cover.Start);
            StartPlayback(entry);

            // details: comments are loaded again when their tab is shown
            commentsVideoId = null;
            DetailsTabs.SelectedIndex = 0;
            ScrollDetailsToTop();

            LoadRelated();

            if (!complete) LoadFullDetails(entry);
        }

        // Plays the downloaded file if there is one, otherwise streams it (saving it as it plays, if enabled)
        private void StartPlayback(Entry entry)
        {
            var localPath = DownloadManager.GetLocalPath(entry.VideoId);

            if (localPath != null)
            {
                streamsOpened = true;
                player.OpenFile(localPath, entry, autoPlay);
            }
            else if (video.IsComplete || MediaSource.Find(entry.VideoId) != null)
            {
                // a video being downloaded already has its stream
                OpenStreams(entry);
            }

            // otherwise the streams are opened once the full entry is loaded (feed entries only list the default one)
        }

        private void OpenStreams(Entry entry)
        {
            streamsOpened = true;

            var urls = new List<string>();
            foreach (var content in StreamSelector.GetStreams(entry))
                urls.Add(content.Url);

            // a video being downloaded is played from its download, whatever its URL
            var downloading = MediaSource.Find(entry.VideoId);
            if (downloading != null && !urls.Contains(downloading.Url)) urls.Insert(0, downloading.Url);

            player.Open(entry, urls, Settings.Default.SaveWhilePlaying, autoPlay);
        }

        // Full entry of a video from a feed: all of its streams, description, rating
        private void LoadFullDetails(Entry partial)
        {
            var videoId = partial.VideoId;
            var requestId = detailsRequests.Next();

            Async.Run(
                () => GDataClient.Video(partial),
                full =>
                {
                    if (!detailsRequests.IsCurrent(requestId) || video == null || video.VideoId != videoId) return;

                    var wasOpened = streamsOpened;
                    video = new VideoDetails(full, true);
                    video.PropertyChanged += delegate { UpdatePlayerBarActions(); };
                    DetailsPanel.DataContext = video;
                    MainWindow.Instance.UpdateTitle();
                    UpdatePlayerBar();

                    // replace the partial history entry with the full metadata
                    var stored = LocalFeed.History.Find(videoId);
                    if (stored != null)
                    {
                        full.Mode = stored.Mode ?? EntryMode.Videos; // no tag: from the video mode
                        LocalFeed.History.Add(full);
                    }

                    UpdateSubscriptionName(full);

                    if (!wasOpened) OpenStreams(full);
                },
                ex =>
                {
                    if (!detailsRequests.IsCurrent(requestId) || video == null || video.VideoId != videoId) return;

                    // play what the feed entry lists
                    if (!streamsOpened) OpenStreams(video.Entry);
                });
        }

        public void GoBack()
        {
            if (!history.CanGoBack) return;

            var previous = history.GoBack();

            navigatingBack = true;
            try
            {
                ShowVideo(previous, false, Settings.Default.AutoPlayVideo);
            }
            finally
            {
                navigatingBack = false;
            }
        }

        private void OnHasVideoChanged()
        {
            if (HasVideoChanged != null) HasVideoChanged(this, EventArgs.Empty);
        }

        #endregion

        #region View events

        /// <summary>
        /// The Watch view became visible
        /// </summary>
        public void OnShown()
        {
            // a video queued before anything was played
            if (video == null && pendingVideo != null)
            {
                ShowVideo(pendingVideo, false, Settings.Default.AutoPlayVideo);
                return;
            }

            ApplyLayout();
            if (surface != null) surface.Update();
        }

        /// <summary>
        /// The Watch view is about to be hidden (switching to Browse)
        /// </summary>
        public void OnHiding()
        {
            if (IsFullscreen) surface.ExitFullscreen();

            // the header goes back to the main window
            if (surface != null) surface.ExitOverlayMode();

            ShowHelp(false);

            if (player != null && !Settings.Default.PlayInBrowse)
                player.Pause();

            // hidden after the layout pass that collapses the view
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, (Action)delegate
            {
                if (surface != null) surface.Update();
            });
        }

        public void PauseForDialog()
        {
            if (player != null) player.Pause();
        }

        public void OnSettingsChanged()
        {
            ApplyLayout();
            UpdatePlayerBar();
        }

        #endregion

        #region Cover screens

        private void ShowCover(Cover value)
        {
            cover = value;

            StartCover.Visibility = value == Cover.Start ? Visibility.Visible : Visibility.Collapsed;
            LoadingCover.Visibility = value == Cover.Loading ? Visibility.Visible : Visibility.Collapsed;
            EndCover.Visibility = value == Cover.End ? Visibility.Visible : Visibility.Collapsed;
            MessageCover.Visibility = value == Cover.Message ? Visibility.Visible : Visibility.Collapsed;

            UpdateVideoVisible();
        }

        private void ShowMessage(string text, string actionText, Action action)
        {
            MessageText.Text = text;
            MessageAction.Content = actionText;
            MessageAction.Visibility = actionText != null ? Visibility.Visible : Visibility.Collapsed;
            messageAction = action;

            ShowCover(Cover.Message);
        }

        private void ShowHelp(bool show)
        {
            helpShown = show;
            UpdateVideoVisible();
        }

        private bool IsHelpShown
        {
            get { return helpShown; }
        }

        // The video window is shown when there's a video frame, and no cover screen over it. With DWM, the
        // help and the loading spinner are shown over the playing video instead (in a window over it);
        // without DWM, in the video area instead of the video.
        private void UpdateVideoVisible()
        {
            if (surface == null) return;

            var overVideo = surface.CanCoverVideo && player.HasVideo && !ArtShown;
            var helpOverVideo = helpShown && overVideo;
            var loading = cover == Cover.Loading || (player.State == PlayerState.Buffering && player.IsPlaying);

            FrameworkElement content = null;
            if (helpOverVideo)
                content = HelpCover;
            else if (overVideo && loading)
                content = bufferingIndicator;

            // the help moves between the video area and the window over the video
            if (helpOverVideo && HelpCover.Parent == VideoArea) VideoArea.Children.Remove(HelpCover);
            surface.SetVideoCover(content, content == HelpCover);
            if (!helpOverVideo && HelpCover.Parent == null) VideoArea.Children.Add(HelpCover);

            HelpCover.Visibility = helpShown ? Visibility.Visible : Visibility.Collapsed;
            LoadingCover.Visibility = cover == Cover.Loading && !overVideo ? Visibility.Visible : Visibility.Collapsed;

            surface.VideoVisible = player.HasVideo && !ArtShown
                && (cover == Cover.None || (cover == Cover.Loading && overVideo))
                && (!helpShown || overVideo);
        }

        // a click on the album art plays or pauses, like a click on the video
        private void ArtView_Click(object sender, MouseButtonEventArgs e)
        {
            MainWindow.Instance.ReleaseTextFocus();
            if (Settings.Default.ClickToPlayPause && player.HasVideo) player.PlayPause();
        }

        private void StartCover_Click(object sender, MouseButtonEventArgs e)
        {
            if (video == null) return;

            autoPlay = true;
            ShowCover(Cover.Loading);

            if (streamsOpened)
                player.Play();

            // otherwise it starts once the full entry is loaded
        }

        private void EndCover_Click(object sender, MouseButtonEventArgs e)
        {
            if (video == null) return;

            ShowCover(Cover.Loading);
            player.Position = 0;
            player.Play();
        }

        private void MessageAction_Click(object sender, RoutedEventArgs e)
        {
            if (messageAction != null) messageAction();
        }

        private void HelpCover_Click(object sender, MouseButtonEventArgs e)
        {
            ShowHelp(false);
        }

        private void VideoArea_MouseMove(object sender, MouseEventArgs e)
        {
            if (surface != null) surface.OnMouseActivity();
        }

        #endregion

        #region Player events

        private void Player_StateChanged(object sender, EventArgs e)
        {
            switch (player.State)
            {
                case PlayerState.Playing:
                    ShowCover(Cover.None);

                    if (historyPending && video != null)
                    {
                        historyPending = false;
                        LocalFeed.History.Add(video.Entry);
                    }

                    EnableSeekBar();
                    break;

                case PlayerState.Paused:
                    // paused while it was opening: show the first frame
                    if (cover == Cover.Loading) ShowCover(Cover.None);
                    EnableSeekBar();
                    break;

                case PlayerState.Opening:
                    if (cover == Cover.None && !player.HasVideo && autoPlay) ShowCover(Cover.Loading);
                    break;
            }

            UpdateVideoVisible();
            UpdatePlayerButtons();

            if (surface != null) surface.AutoHide = player.IsPlaying;
        }

        // the player's seek bar and the Browse playback bar's
        private IEnumerable<Controls.SeekBar> SeekBars
        {
            get
            {
                yield return SeekBar;
                if (playerBar != null) yield return playerBar.Seek;
            }
        }

        private void EnableSeekBar()
        {
            foreach (var seekBar in SeekBars)
            {
                if (seekBar.IsEnabled) continue;

                seekBar.IsEnabled = true;
                if (player.Duration > 0) seekBar.Maximum = player.Duration;
            }
        }

        private void Player_Tick(object sender, EventArgs e)
        {
            foreach (var seekBar in SeekBars)
            {
                if (!seekBar.IsSeeking) seekBar.SetPosition(player.Position);
                seekBar.BufferRanges = player.BufferedRanges;
            }

            UpdateTime();
        }

        private void Player_Failed(object sender, EventArgs e)
        {
            if (video == null) return;

            var entry = video.Entry;
            ShowMessage("This video can't be played.", "Retry", delegate
            {
                ShowCover(Cover.Loading);
                autoPlay = true;
                OpenStreams(entry);
            });
        }

        private void UpdateTime()
        {
            var duration = player != null && player.Duration > 0 ? player.Duration : SeekBar.Maximum;
            var position = SeekBar.IsSeeking || player == null ? SeekBar.Value : player.Position;

            var text = Utils.FormatDurationSeconds((int)position) + " / " + Utils.FormatDurationSeconds((int)duration);
            TimeText.Text = text;
            if (playerBar != null) playerBar.SetTime(text);
        }

        private void UpdatePlayerButtons()
        {
            if (player == null) return;

            var playing = player.IsPlaying;
            PlayButton.Icon = Icons.Get(playing ? "PlayerPause" : "PlayerPlay");
            PlayButton.ToolTip = playing ? "Pause" : "Play";

            string volumeIcon;
            if (player.Mute || player.Volume == 0)
                volumeIcon = "PlayerMute";
            else if (player.Volume < 34)
                volumeIcon = "PlayerVolumeMin";
            else if (player.Volume < 67)
                volumeIcon = "PlayerVolumeMed";
            else
                volumeIcon = "PlayerVolumeMax";

            MuteButton.Icon = Icons.Get(volumeIcon);
            MuteButton.ToolTip = (player.Mute ? "Unmute" : "Mute") + " (volume " + player.Volume + "%)";

            if (playerBar != null)
            {
                playerBar.Play.Icon = PlayButton.Icon;
                playerBar.Play.ToolTip = PlayButton.ToolTip;
                playerBar.Mute.Icon = MuteButton.Icon;
                playerBar.Mute.ToolTip = MuteButton.ToolTip;
            }

            var fullscreen = IsFullscreen;
            FullscreenButton.Icon = Icons.Get(fullscreen ? "PlayerExitFullscreen" : "PlayerFullscreen");
            FullscreenButton.ToolTip = fullscreen ? "Exit Full Screen" : "Full Screen";

            SizeButton.Icon = Icons.Get(largeLayout ? "PlayerNormal" : "PlayerLarge");
            SizeButton.ToolTip = largeLayout ? "Normal Player" : "Large Player";
            SizeButton.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            TogglePlay();
        }

        private void TogglePlay()
        {
            if (video == null) return;

            if (cover == Cover.Start)
                StartCover_Click(null, null);
            else if (cover == Cover.End)
                EndCover_Click(null, null);
            else
                player.PlayPause();
        }

        private void PrevButton_Click(object sender, RoutedEventArgs e)
        {
            PlayPreviousInQueue();
        }

        private void NextButton_Click(object sender, RoutedEventArgs e)
        {
            PlayNextInQueue();
        }

        private void MuteButton_Click(object sender, RoutedEventArgs e)
        {
            player.Mute = !player.Mute;
        }

        private void FullscreenButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleFullscreen();
        }

        private void SizeButton_Click(object sender, RoutedEventArgs e)
        {
            ToggleLargeLayout();
        }

        private void SeekBar_SeekFinished(object sender, Controls.SeekEventArgs e)
        {
            if (player.HasVideo) player.Position = e.Position;
        }

        #endregion

        #region Layout

        public void ToggleLargeLayout()
        {
            if (MusicMode) return; // the art is square, and the controls are the player bar

            largeLayout = !largeLayout;
            ApplyLayout();
        }

        private bool IsFullscreen
        {
            get { return surface != null && surface.IsFullscreen; }
        }

        public void ToggleFullscreen()
        {
            if (video == null || surface == null) return;
            if (ArtShown) return; // only the video is shown full screen

            // the main window stays as it is: the video area moves into a window covering the monitor
            // (fading in and out, with DWM)
            surface.ToggleFullscreen(VideoSlot, ApplyLayout);
        }

        // Normal: video, controls and details on the left, sidebar on the right.
        // Large: the video fills the window, the header and controls are overlays over it.
        // Full screen: the video covers the monitor, the controls are an overlay over it; the main window keeps its layout.
        private void ApplyLayout()
        {
            if (surface == null) return;

            var music = MusicMode;
            var fullscreen = IsFullscreen;
            var large = largeLayout && MainWindow.Instance.IsWatchVisible && !music;
            var overlay = (large || fullscreen) && MainWindow.Instance.IsWatchVisible;

            // music mode: no details, and the player bar in place of the controls (except in full screen)
            DetailsTabs.Visibility = large || music ? Visibility.Collapsed : Visibility.Visible;
            SidebarColumn.Width = new GridLength(large ? 0 : SidebarWidth);
            SidebarTabs.Visibility = large ? Visibility.Collapsed : Visibility.Visible;
            ControlsSlot.Visibility = Visibility.Visible; // for the overlay to take them

            // larger controls in full screen
            ControlsBar.LayoutTransform = fullscreen && Settings.Default.LargePlayerControls
                ? new ScaleTransform(1.5, 1.5)
                : null;

            // the header is only an overlay in the large layout (in full screen it's hidden)
            if (overlay)
                surface.EnterOverlayMode(large ? MainWindow.Instance.HeaderSlotElement : null, ControlsSlot);
            else
                surface.ExitOverlayMode();

            if (music && !fullscreen) ControlsSlot.Visibility = Visibility.Collapsed;

            MainWindow.Instance.SetPlayerSizeIcon(largeLayout);
            UpdatePlayerButtons();
            AdjustPanelSizes();
        }


        private void MainColumn_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            AdjustPanelSizes();
        }

        // 16:9 video, the details pane gets the rest (at least MinDetailsHeight).
        // Expanded: the video is smaller, the details pane gets more room.
        private void AdjustPanelSizes()
        {
            if (DetailsTabs.Visibility != Visibility.Visible)
            {
                VideoRow.Height = new GridLength(1, GridUnitType.Star);
                DetailsRow.Height = new GridLength(0);
                return;
            }

            var width = MainColumn.ActualWidth;
            var available = MainColumn.ActualHeight - ControlsSlot.ActualHeight;
            if (width <= 0 || available <= 0) return;

            var videoHeight = Math.Floor(width * 9 / 16);
            if (detailsExpanded)
                videoHeight = Math.Max(MinExpandedVideoHeight, Math.Floor(videoHeight * ExpandedVideoScale));
            videoHeight = Math.Max(0, Math.Min(videoHeight, available - MinDetailsHeight));

            VideoRow.Height = new GridLength(videoHeight);
            DetailsRow.Height = new GridLength(1, GridUnitType.Star);
        }

        #endregion

        #region Music mode

        private const double SidebarWidth = 280;

        private static bool MusicMode
        {
            get { return MainWindow.Instance.IsMusicMode; }
        }

        // the album art is shown in place of the video
        private bool ArtShown
        {
            get { return MusicMode && (!showVideoView || IsAudioOnly); }
        }

        /// <summary>
        /// Switches between the album art and the video (music mode)
        /// </summary>
        public void SetVideoView(bool showVideo)
        {
            if (showVideoView == showVideo) return;

            showVideoView = showVideo;

            // leaving the video leaves full screen too
            if (!showVideo && IsFullscreen) surface.ExitFullscreen();

            UpdateVideoVisible();
            UpdatePlayerBar();
        }

        /// <summary>
        /// The mode was switched (and at startup): the layout of Watch, the order of the sidebar tabs, the item styles
        /// </summary>
        public void UpdateMode()
        {
            var music = MusicMode;

            CoverView.Visibility = music ? Visibility.Collapsed : Visibility.Visible;
            ArtView.Visibility = music ? Visibility.Visible : Visibility.Collapsed;

            // the queue comes first in the music mode, and is the one shown
            SidebarTabs.Items.Remove(RelatedTab);
            SidebarTabs.Items.Remove(QueueTab);
            if (music)
            {
                SidebarTabs.Items.Add(QueueTab);
                SidebarTabs.Items.Add(RelatedTab);
            }
            else
            {
                SidebarTabs.Items.Add(RelatedTab);
                SidebarTabs.Items.Add(QueueTab);
            }
            SidebarTabs.SelectedIndex = 0;

            // the player bar has the repeat and shuffle toggles; the clear button has no place yet
            QueueFooter.Visibility = music ? Visibility.Collapsed : Visibility.Visible;

            RelatedList.ItemTemplate = (DataTemplate)FindResource(music ? "MusicRelatedItemTemplate" : "RelatedVideoTemplate");
            QueueList.ItemTemplate = (DataTemplate)FindResource(music ? "MusicQueueItemTemplate" : "QueueItemTemplate");

            ApplyLayout();
            UpdatePlayerBar();
            UpdateVideoVisible();
        }

        #endregion

        #region Keyboard

        /// <summary>
        /// Player shortcuts, from the main window and the overlays
        /// </summary>
        public void HandleKey(KeyEventArgs e)
        {
            if (player == null) return;

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

            if (surface != null) surface.OnUserActivity();

            var handled = true;

            if (key >= Key.D0 && key <= Key.D9 && !alt)
                SeekToFraction((key - Key.D0) / 10.0);
            else if (key >= Key.NumPad0 && key <= Key.NumPad9)
                SeekToFraction((key - Key.NumPad0) / 10.0);
            else
            {
                switch (key)
                {
                    case Key.Space:
                    case Key.K:
                        TogglePlay();
                        break;
                    case Key.Left:
                    case Key.J:
                        if (player.HasVideo) player.SeekBy(shift ? -SmallSeekStep : -SeekStep);
                        break;
                    case Key.Right:
                    case Key.L:
                        if (player.HasVideo) player.SeekBy(shift ? SmallSeekStep : SeekStep);
                        break;
                    case Key.Up:
                        player.Volume += VolumeStep;
                        break;
                    case Key.Down:
                        player.Volume -= VolumeStep;
                        break;
                    case Key.M:
                        player.Mute = !player.Mute;
                        break;
                    case Key.F:
                    case Key.F11:
                        ToggleFullscreen();
                        break;
                    case Key.Enter:
                        if (alt) ToggleFullscreen(); else handled = false;
                        break;
                    case Key.T:
                        if (!IsFullscreen) ToggleLargeLayout();
                        break;
                    case Key.F1:
                        ShowHelp(!IsHelpShown);
                        break;
                    case Key.Escape:
                        if (IsHelpShown)
                            ShowHelp(false);
                        else if (IsFullscreen)
                            ToggleFullscreen();
                        else
                            handled = false;
                        break;
                    default:
                        handled = false;
                        break;
                }
            }

            if (handled) e.Handled = true;
        }

        private void SeekToFraction(double fraction)
        {
            if (player.HasVideo) player.SeekToFraction(fraction);
        }

        #endregion

        #region Details

        private void RefreshDetails()
        {
            if (video != null) video.Refresh();
        }

        private void ScrollDetailsToTop()
        {
            var scroller = DetailsPanel.Parent as ScrollViewer;
            if (scroller != null) scroller.ScrollToTop();
        }

        private void AuthorLink_Click(object sender, RoutedEventArgs e)
        {
            if (video != null) MainWindow.Instance.OpenChannel(video.Entry);
        }

        private void FavoriteButton_Click(object sender, RoutedEventArgs e)
        {
            if (video == null) return;

            if (!LocalFeed.Favorites.Remove(video.VideoId))
                LocalFeed.Favorites.Add(video.Entry);

            video.Refresh();
        }

        // adds the video's channel to the Subscriptions feed, or removes it
        private void SubscribeButton_Click(object sender, RoutedEventArgs e)
        {
            if (video == null || video.Entry.Author == null) return;

            var channelId = video.ChannelId;
            var followed = LocalFeed.FollowedFor(video.Entry); // the artists of a song, else the subscriptions

            if (!followed.Remove(channelId))
            {
                followed.Add(new Entry
                {
                    Id = channelId,
                    Title = video.Entry.Author.Title,
                    Author = video.Entry.Author,
                    Media = new MediaGroup { VideoId = new YouTubeVideoId { Id = channelId } }
                });
            }

            video.Refresh();
        }

        // Subscriptions made by the WinForms version stored the channel id as the name:
        // the display name of the channel is filled in once one of its videos is loaded
        private static void UpdateSubscriptionName(Entry video)
        {
            if (video.Author == null || string.IsNullOrEmpty(video.Author.DisplayName)) return;

            LocalFeed.FollowedFor(video).Update(VideoDetails.GetChannelId(video), channel =>
            {
                if (channel.Title == video.Author.DisplayName) return false;

                channel.Title = video.Author.DisplayName;
                channel.Author = video.Author;
                return true;
            });
        }

        private void DownloadButton_Click(object sender, RoutedEventArgs e)
        {
            if (video == null) return;

            var videoId = video.VideoId;
            var item = DownloadManager.Find(videoId);

            if (video.IsDownloaded)
                DownloadManager.OpenFileLocation(videoId);
            else if (item != null && (item.Status == DownloadStatus.Waiting || item.Status == DownloadStatus.Downloading))
                DownloadManager.Cancel(videoId);
            else
                DownloadManager.Enqueue(video.Entry, false);

            video.Refresh();
        }

        private void DownloadManager_Changed(object sender, DownloadEventArgs e)
        {
            RefreshRelated();
            foreach (var item in queue) item.Refresh();

            if (video == null || e.VideoId != video.VideoId) return;

            video.Refresh();
        }

        // a click on the tab that's already selected expands the pane, another one shrinks it back
        private void DetailsTabs_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var element = e.OriginalSource as DependencyObject;
            while (element != null && element != DetailsTabs && !(element is TabItem))
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

            var tab = element as TabItem;
            if (tab == null || !tab.IsSelected) return;

            detailsExpanded = !detailsExpanded;
            AdjustPanelSizes();
        }

        private void DetailsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource != DetailsTabs) return;

            if (DetailsTabs.SelectedIndex == 1 && video != null && commentsVideoId != video.VideoId)
                LoadComments();
        }

        private void LoadComments()
        {
            var videoId = video.VideoId;
            commentsVideoId = videoId;

            CommentsList.ItemsSource = null;
            CommentsMessage.Visibility = Visibility.Collapsed;
            CommentsLoading.Visibility = Visibility.Visible;

            var requestId = commentsRequests.Next();

            Async.Run(
                () => GDataClient.Comments(videoId),
                feed =>
                {
                    if (!commentsRequests.IsCurrent(requestId)) return;

                    CommentsLoading.Visibility = Visibility.Collapsed;

                    var items = new List<CommentItem>();
                    if (feed.Entries != null)
                    {
                        foreach (var entry in feed.Entries)
                            items.Add(new CommentItem(entry));
                    }

                    CommentsList.ItemsSource = items;

                    if (items.Count == 0)
                    {
                        CommentsMessage.Text = "No comments.";
                        CommentsMessage.Visibility = Visibility.Visible;
                    }
                },
                ex =>
                {
                    if (!commentsRequests.IsCurrent(requestId)) return;

                    // loaded again next time the tab is shown
                    commentsVideoId = null;
                    CommentsLoading.Visibility = Visibility.Collapsed;
                    CommentsMessage.Text = "Comments could not be loaded.\n" + ex.Message;
                    CommentsMessage.Visibility = Visibility.Visible;
                });
        }

        #endregion

        #region Sidebar

        private void Play_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            PlayItem((VideoItem)e.Parameter);
        }

        private void PlayItem(VideoItem item)
        {
            var index = PlaybackQueue.IndexOf(item.VideoId);
            if (index >= 0)
                PlayQueueItem(index);
            else
                PlayInNewQueue(item.Entry);
        }

        private void LoadRelated()
        {
            var current = video.Entry;

            related.Clear();
            RelatedError.Visibility = Visibility.Collapsed;
            RelatedLoading.Visibility = Visibility.Visible;

            var requestId = relatedRequests.Next();

            Async.Run(
                () => GDataClient.Related(current),
                feed =>
                {
                    if (!relatedRequests.IsCurrent(requestId)) return;

                    RelatedLoading.Visibility = Visibility.Collapsed;

                    if (feed.Entries != null)
                    {
                        foreach (var entry in feed.Entries)
                        {
                            if (entry.VideoId != null) related.Add(new VideoItem(entry));
                        }
                    }

                    if (related.Count > 0)
                        RelatedList.ScrollIntoView(related[0]);
                },
                ex =>
                {
                    if (!relatedRequests.IsCurrent(requestId)) return;

                    RelatedLoading.Visibility = Visibility.Collapsed;
                    RelatedErrorText.Text = "Related videos could not be loaded.\n" + ex.Message;
                    RelatedError.Visibility = Visibility.Visible;
                });
        }

        private void RelatedRetry_Click(object sender, RoutedEventArgs e)
        {
            if (video != null) LoadRelated();
        }

        private void RefreshRelated()
        {
            foreach (var item in related) item.Refresh();
        }

        private int shownCurrentIndex = -1; // the current item the queue list was last scrolled to

        // Updates the list to the queue: items are added, removed and moved rather than all replaced,
        // so the scroll position stays
        private void RenderQueue()
        {
            var items = PlaybackQueue.Items;

            for (int i = queue.Count - 1; i >= 0; i--)
            {
                if (!items.Contains(queue[i].Entry)) queue.RemoveAt(i);
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (i < queue.Count && ReferenceEquals(queue[i].Entry, items[i])) continue;

                var found = -1;
                for (int j = i + 1; j < queue.Count; j++)
                {
                    if (ReferenceEquals(queue[j].Entry, items[i]))
                    {
                        found = j;
                        break;
                    }
                }

                if (found >= 0)
                    queue.Move(found, i);
                else
                    queue.Insert(i, new VideoItem(items[i]));
            }

            for (int i = 0; i < queue.Count; i++)
            {
                queue[i].Number = i + 1;
                queue[i].IsCurrent = i == PlaybackQueue.CurrentIndex;
            }

            QueueTab.Header = queue.Count > 0 ? "Queue (" + queue.Count + ")" : "Queue";
            QueueEmpty.Visibility = queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // another video is playing: show it, when the queue is what's shown
            if (PlaybackQueue.CurrentIndex != shownCurrentIndex)
            {
                shownCurrentIndex = PlaybackQueue.CurrentIndex;
                if (QueueTab.IsSelected) ScrollQueueToCurrent();
            }

            UpdateQueueFooter();
        }

        private void UpdateQueueFooter()
        {
            QueueLoading.Visibility = loadingQueueMore ? Visibility.Visible : Visibility.Collapsed;
            QueueClear.Visibility = queue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void QueueClear_Click(object sender, RoutedEventArgs e)
        {
            loadingQueueMore = false;
            PlaybackQueue.Clear();
        }

        private void SidebarTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // not the selection changes of lists inside the tabs
            if (e.OriginalSource != SidebarTabs || !QueueTab.IsSelected) return;

            ScrollQueueToCurrent();
        }

        // Scrolls the queue so that the playing item is in the middle, once the list is laid out
        private void ScrollQueueToCurrent()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)delegate
            {
                var index = PlaybackQueue.CurrentIndex;
                if (index < 0 || index >= queue.Count) return;

                var container = QueueList.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
                var viewer = FindScrollViewer(QueueList);
                if (container == null || viewer == null || !viewer.IsVisible) return;

                var top = container.TranslatePoint(new Point(0, 0), viewer).Y + viewer.VerticalOffset;
                viewer.ScrollToVerticalOffset(Math.Max(0, top - (viewer.ViewportHeight - container.ActualHeight) / 2));
            });
        }

        private static ScrollViewer FindScrollViewer(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var viewer = child as ScrollViewer ?? FindScrollViewer(child);
                if (viewer != null) return viewer;
            }

            return null;
        }

        #region Queue buttons

        private void QueueAutoPlay_Click(object sender, RoutedEventArgs e)
        {
            Settings.Default.QueueAutoPlay = QueueAutoPlayButton.IsChecked == true;
            Settings.Default.Save();
        }

        private void QueueRepeat_Click(object sender, RoutedEventArgs e)
        {
            SetQueueRepeat(QueueRepeatButton.IsChecked == true);
        }

        private void QueueShuffle_Click(object sender, RoutedEventArgs e)
        {
            SetQueueShuffle(QueueShuffleButton.IsChecked == true);
        }

        // from the Queue tab or the Browse playback bar: both show it
        private void SetQueueRepeat(bool on)
        {
            PlaybackQueue.Repeat = on;
            Settings.Default.QueueRepeat = on;
            Settings.Default.Save();
            UpdateQueueModeButtons();
        }

        private void SetQueueShuffle(bool on)
        {
            PlaybackQueue.Shuffle = on;
            Settings.Default.QueueShuffle = on;
            Settings.Default.Save();
            UpdateQueueModeButtons();
        }

        private void UpdateQueueModeButtons()
        {
            QueueRepeatButton.IsChecked = PlaybackQueue.Repeat;
            QueueShuffleButton.IsChecked = PlaybackQueue.Shuffle;

            if (playerBar != null)
            {
                playerBar.Repeat.IsChecked = PlaybackQueue.Repeat;
                playerBar.Shuffle.IsChecked = PlaybackQueue.Shuffle;
            }
        }

        #endregion

        #region Loading more on scroll

        private const double QueueLoadDistance = 300; // DIPs left to scroll when the next page is loaded

        private void QueueList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ViewportHeight <= 0 || loadingQueueMore || PlaybackQueue.NextUrl == null) return;

            if (e.ExtentHeight - (e.VerticalOffset + e.ViewportHeight) < QueueLoadDistance)
                LoadMoreQueue(null);
        }

        #endregion

        #region Reordering

        private VideoItem dragItem; // the item being dragged by its grabber
        private int dragFrom;
        private int dropIndex; // the item it's dropped before (queue.Count = at the end)
        private double dragY; // pointer position in the list
        private DispatcherTimer dragScrollTimer;

        private const double DragScrollZone = 36; // DIPs at the top and bottom of the list that scroll it while dragging

        private void QueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject element = e.OriginalSource as DependencyObject;
            var onGrip = false;

            while (element != null && element != QueueList)
            {
                var fe = element as FrameworkElement;
                if (fe != null && fe.Name == "Grip") onGrip = true;

                var container = element as ListBoxItem;
                if (container != null)
                {
                    if (!onGrip)
                    {
                        // music mode: a click anywhere on an item but the grip plays it (when released, see PressItem)
                        PressItem(QueueList, container, e);
                        return;
                    }

                    dragItem = QueueList.ItemContainerGenerator.ItemFromContainer(container) as VideoItem;
                    dragFrom = dragItem != null ? queue.IndexOf(dragItem) : -1;
                    if (dragFrom < 0)
                    {
                        dragItem = null;
                        return;
                    }

                    dropIndex = dragFrom;
                    dragY = e.GetPosition(QueueList).Y;
                    QueueList.CaptureMouse();
                    QueueList.Cursor = Cursors.SizeNS;
                    e.Handled = true;

                    dragScrollTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
                    dragScrollTimer.Tick += DragScrollTimer_Tick;
                    dragScrollTimer.Start();
                    return;
                }

                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }
        }

        // An item is played when the button is released on it without the pointer having moved: pressing and swiping
        // (scrolling with the touch screen) doesn't play it
        private VideoItem pressedItem;
        private Point pressedAt;
        private ListBox pressedList;

        private void PressItem(ListBox list, ListBoxItem container, MouseButtonEventArgs e)
        {
            pressedItem = MusicMode ? list.ItemContainerGenerator.ItemFromContainer(container) as VideoItem : null;
            pressedList = list;
            pressedAt = e.GetPosition(list);

            // (a release that didn't reach the list leaves the handler of the last press)
            list.PreviewMouseLeftButtonUp -= Item_PreviewMouseLeftButtonUp;
            if (pressedItem != null) list.PreviewMouseLeftButtonUp += Item_PreviewMouseLeftButtonUp;
        }

        private void Item_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var list = (ListBox)sender;
            list.PreviewMouseLeftButtonUp -= Item_PreviewMouseLeftButtonUp;

            var item = pressedItem;
            pressedItem = null;
            if (item == null || list != pressedList) return;

            var moved = e.GetPosition(list) - pressedAt;
            if (Math.Abs(moved.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(moved.Y) > SystemParameters.MinimumVerticalDragDistance) return;

            // released on the item pressed
            DependencyObject element = e.OriginalSource as DependencyObject;
            while (element != null && element != list)
            {
                var container = element as ListBoxItem;
                if (container != null)
                {
                    if (list.ItemContainerGenerator.ItemFromContainer(container) == item) PlayItem(item);
                    return;
                }

                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }
        }

        // music mode: a click anywhere on a related item plays it
        private void RelatedList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!MusicMode) return;

            DependencyObject element = e.OriginalSource as DependencyObject;
            while (element != null && element != RelatedList)
            {
                var container = element as ListBoxItem;
                if (container != null)
                {
                    PressItem(RelatedList, container, e);
                    return;
                }

                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }
        }

        private void QueueList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (dragItem == null) return;

            dragY = e.GetPosition(QueueList).Y;
            UpdateDropMarker();
            e.Handled = true;
        }

        private void QueueList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (dragItem == null) return;

            EndQueueDrag(true);
            e.Handled = true;
        }

        private void DragScrollTimer_Tick(object sender, EventArgs e)
        {
            var viewer = FindScrollViewer(QueueList);
            if (viewer == null) return;

            var speed = 0.0;
            if (dragY < DragScrollZone)
                speed = -(DragScrollZone - dragY) / 2;
            else if (dragY > QueueList.ActualHeight - DragScrollZone)
                speed = (dragY - (QueueList.ActualHeight - DragScrollZone)) / 2;

            if (speed == 0) return;

            viewer.ScrollToVerticalOffset(Math.Max(0, Math.Min(viewer.ScrollableHeight, viewer.VerticalOffset + speed)));
            viewer.UpdateLayout();
            UpdateDropMarker();
        }

        // Finds where the dragged item would go from the pointer position and shows it with a line
        private void UpdateDropMarker()
        {
            var markerY = 0.0;
            dropIndex = queue.Count;

            for (int i = 0; i < queue.Count; i++)
            {
                var container = QueueList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                if (container == null) continue;

                var top = container.TranslatePoint(new Point(0, 0), QueueList).Y;
                markerY = top + container.ActualHeight;

                if (dragY < top + container.ActualHeight / 2)
                {
                    dropIndex = i;
                    markerY = top;
                    break;
                }
            }

            // dropped where it is: nothing to show
            var target = dropIndex > dragFrom ? dropIndex - 1 : dropIndex;
            if (target == dragFrom)
            {
                QueueDropMarker.Visibility = Visibility.Collapsed;
                return;
            }

            markerY = Math.Max(1, Math.Min(QueueList.ActualHeight - 1, markerY));
            QueueDropMarker.Margin = new Thickness(6, markerY - 1, 6, 0);
            QueueDropMarker.Visibility = Visibility.Visible;
        }

        private void EndQueueDrag(bool drop)
        {
            if (dragItem == null) return;

            var from = dragFrom;
            var to = dropIndex > dragFrom ? dropIndex - 1 : dropIndex;

            dragItem = null;
            dragScrollTimer.Stop();
            dragScrollTimer = null;
            QueueDropMarker.Visibility = Visibility.Collapsed;
            QueueList.ClearValue(FrameworkElement.CursorProperty);
            QueueList.ReleaseMouseCapture();

            if (drop) PlaybackQueue.Move(from, to);
        }

        #endregion

        #endregion
    }
}
