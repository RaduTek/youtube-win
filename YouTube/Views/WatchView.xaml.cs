using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WMPLib;
using YouTube.Api;
using YouTube.Data;
using YouTube.Player;
using YouTube.Themes;

namespace YouTube.Views
{
    /// <summary>
    /// Watch page: video (played in the WMP host window over VideoArea), player controls,
    /// details and comments, related videos and the queue
    /// </summary>
    public partial class WatchView : UserControl
    {
        private const double MinDetailsHeight = 154;
        private const double SeekStep = 5, SmallSeekStep = 1;
        private const int VolumeStep = 10;

        private enum Cover { None, Start, Loading, End, Message }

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
        private bool waitingForDownload; // download before play: waiting for the file
        private bool streamsOpened; // the player has the video's URLs
        private bool loadingQueueMore;

        private Cover cover = Cover.None;
        private Action messageAction;

        private bool largeLayout;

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

            CommandBindings.Add(new CommandBinding(VideoCommands.Play, Play_Executed));
            CommandBindings.Add(new CommandBinding(VideoCommands.ToggleQueue, (s, e) => ToggleQueued(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.RemoveFromQueue, (s, e) => PlaybackQueue.Remove(PlaybackQueue.IndexOf(((VideoItem)e.Parameter).VideoId))));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannel, (s, e) => Browse.OpenChannel(((VideoItem)e.Parameter).Entry)));

            RenderQueue();
            ShowCover(Cover.None);
        }

        public event EventHandler HistoryChanged;

        public event EventHandler HasVideoChanged;

        private static BrowseView Browse
        {
            get { return MainWindow.Instance.Browse; }
        }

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
        /// Creates the WMP window; needs the main window's handle
        /// </summary>
        public void InitializePlayer(Window window)
        {
            host = new PlayerHostForm();
            host.Initialize(new System.Windows.Interop.WindowInteropHelper(window).Handle);

            player = new PlayerController(host.Player);
            player.StateChanged += Player_StateChanged;
            player.Tick += Player_Tick;
            player.MediaEnded += delegate { PlayNextInQueue(); };
            player.Failed += Player_Failed;
            player.Clicked += delegate
            {
                // the video is in another window: clicking it doesn't take the focus from the search box by itself
                MainWindow.Instance.ReleaseTextFocus();
                if (player.HasVideo) player.PlayPause();
            };
            player.DoubleClicked += delegate { ToggleFullscreen(); };

            surface = new VideoSurface(window, host);
            surface.Target = VideoArea;
            surface.OverlayKeyDown += (s, e) => HandleKey(e);

            UpdatePlayerButtons();
        }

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

        // Play button of a related video: starts a new queue with it
        public void PlayInNewQueue(Entry entry)
        {
            if (ShowIfLoaded(entry)) return;

            loadingQueueMore = false;
            PlaybackQueue.Clear();
            PlayQueueItem(PlaybackQueue.Add(entry));
        }

        // Play button on a feed item: the queue becomes the feed, continuing with nextUrl when its end is reached
        public void PlayFromFeed(Entry entry, IEnumerable<Entry> feedEntries, string nextUrl)
        {
            loadingQueueMore = false;
            PlaybackQueue.ReplaceWithFeed(feedEntries, nextUrl);

            var index = PlaybackQueue.IndexOf(entry.VideoId);
            if (index < 0) index = PlaybackQueue.Add(entry);

            if (ShowIfLoaded(entry))
                PlaybackQueue.SetCurrent(entry.VideoId);
            else
                PlayQueueItem(index);
        }

        // The video is already loaded: switch to it instead of reloading it
        private bool ShowIfLoaded(Entry entry)
        {
            if (video == null || video.VideoId != entry.VideoId) return false;

            MainWindow.Instance.ShowWatch();
            return true;
        }

        private void PlayQueueItem(int index)
        {
            if (index < 0 || index >= PlaybackQueue.Items.Count) return;

            var entry = PlaybackQueue.Items[index];
            if (ShowIfLoaded(entry))
            {
                // replay from the queue
                if (!player.IsPlaying) player.Play();
                return;
            }

            // queue playback starts regardless of the auto play setting
            ShowVideo(entry, false, true);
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
                ShowCover(Cover.End);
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
                    ShowCover(Cover.End);
            });
        }

        private void PlayPreviousInQueue()
        {
            var index = video != null ? PlaybackQueue.IndexOf(video.VideoId) : -1;
            if (index > 0)
                PlayQueueItem(index - 1);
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
            var hadVideo = HasVideo;

            pendingVideo = null;
            video = new VideoDetails(entry, complete);
            DetailsPanel.DataContext = video;
            DetailsPanel.Visibility = Visibility.Visible;

            autoPlay = play;
            historyPending = !play;
            waitingForDownload = false;
            streamsOpened = false;

            if (!navigatingBack && (history.Current == null || history.Current.VideoId != entry.VideoId))
                history.Push(entry);

            if (play) LocalFeed.History.Add(entry);

            PlaybackQueue.SetCurrent(entry.VideoId);

            MainWindow.Instance.ShowWatch();
            MainWindow.Instance.UpdateTitle();
            if (!hadVideo) OnHasVideoChanged();

            // player
            player.Clear();
            CoverThumbnail.VideoId = entry.VideoId;
            SeekBar.IsEnabled = false;
            SeekBar.Maximum = Math.Max(1, entry.Media != null && entry.Media.Duration != null ? entry.Media.Duration.Seconds : 1);
            SeekBar.SetPosition(0);
            SeekBar.BufferValue = 0;
            UpdateTime();

            ShowCover(play ? Cover.Loading : Cover.Start);
            StartPlayback(entry);

            // details: comments are loaded again when their tab is shown
            commentsVideoId = null;
            DetailsTabs.SelectedIndex = 0;
            ScrollDetailsToTop();

            LoadRelated();

            if (!complete) LoadFullDetails(entry.VideoId);
        }

        // Plays the downloaded file if there is one, otherwise downloads it first (if enabled) or streams it
        private void StartPlayback(Entry entry)
        {
            var localPath = DownloadManager.GetLocalPath(entry.VideoId);

            if (localPath != null)
            {
                streamsOpened = true;
                player.OpenFile(localPath, autoPlay);
            }
            else if (Settings.Default.DownloadBeforePlay)
            {
                waitingForDownload = true;

                var item = DownloadManager.Enqueue(entry, true);
                ShowDownloadProgress(item ?? DownloadManager.Find(entry.VideoId));
            }
            else if (video.IsComplete)
            {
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

            player.Open(urls, autoPlay);
        }

        // Full entry of a video from a feed: all of its streams, description, rating
        private void LoadFullDetails(string videoId)
        {
            var requestId = detailsRequests.Next();

            Async.Run(
                () => GDataClient.Video(videoId),
                full =>
                {
                    if (!detailsRequests.IsCurrent(requestId) || video == null || video.VideoId != videoId) return;

                    var wasOpened = streamsOpened;
                    video = new VideoDetails(full, true);
                    DetailsPanel.DataContext = video;
                    MainWindow.Instance.UpdateTitle();

                    // replace the partial history entry with the full metadata
                    if (LocalFeed.History.Contains(videoId))
                        LocalFeed.History.Add(full);

                    UpdateSubscriptionName(full);

                    if (!wasOpened && !waitingForDownload) OpenStreams(full);
                },
                ex =>
                {
                    if (!detailsRequests.IsCurrent(requestId) || video == null || video.VideoId != videoId) return;

                    // play what the feed entry lists
                    if (!streamsOpened && !waitingForDownload) OpenStreams(video.Entry);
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
            if (MainWindow.Instance.IsFullscreen)
                MainWindow.Instance.SetFullscreen(false);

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
            HelpCover.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            UpdateVideoVisible();
        }

        private bool IsHelpShown
        {
            get { return HelpCover.Visibility == Visibility.Visible; }
        }

        // the WMP window is only shown when there's a video frame and no cover over it
        private void UpdateVideoVisible()
        {
            if (surface == null) return;

            surface.VideoVisible = cover == Cover.None && !IsHelpShown && player.HasVideo;
        }

        private void StartCover_Click(object sender, MouseButtonEventArgs e)
        {
            if (video == null) return;

            autoPlay = true;
            ShowCover(Cover.Loading);

            if (streamsOpened)
                player.Play();
            else if (waitingForDownload)
                ShowDownloadProgress(DownloadManager.Find(video.VideoId));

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
                case WMPPlayState.wmppsPlaying:
                    ShowCover(Cover.None);

                    if (historyPending && video != null)
                    {
                        historyPending = false;
                        LocalFeed.History.Add(video.Entry);
                    }

                    if (!SeekBar.IsEnabled)
                    {
                        SeekBar.IsEnabled = true;
                        if (player.Duration > 0) SeekBar.Maximum = player.Duration;
                    }
                    break;

                case WMPPlayState.wmppsPaused:
                    // paused before it ever played (no auto play): keep the start screen
                    if (cover == Cover.Loading) ShowCover(Cover.None);
                    break;

                case WMPPlayState.wmppsTransitioning:
                case WMPPlayState.wmppsBuffering:
                case WMPPlayState.wmppsWaiting:
                    if (cover == Cover.None && !player.HasVideo && autoPlay) ShowCover(Cover.Loading);
                    break;
            }

            UpdateVideoVisible();
            UpdatePlayerButtons();

            if (surface != null) surface.AutoHide = player.IsPlaying;
        }

        private void Player_Tick(object sender, EventArgs e)
        {
            if (!SeekBar.IsSeeking)
                SeekBar.SetPosition(player.Position);

            SeekBar.BufferValue = player.BufferedPosition;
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

            TimeText.Text = Utils.FormatDurationSeconds((int)position) + " / " + Utils.FormatDurationSeconds((int)duration);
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

            var fullscreen = MainWindow.Instance != null && MainWindow.Instance.IsFullscreen;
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
            largeLayout = !largeLayout;
            ApplyLayout();
        }

        public void ToggleFullscreen()
        {
            if (video == null) return;

            MainWindow.Instance.SetFullscreen(!MainWindow.Instance.IsFullscreen);
            ApplyLayout();
        }

        // Normal: video, controls and details on the left, sidebar on the right.
        // Large and full screen: the video fills the window, the header and controls are overlays over it.
        private void ApplyLayout()
        {
            if (surface == null) return;

            var fullscreen = MainWindow.Instance.IsFullscreen;
            var overlay = (largeLayout || fullscreen) && MainWindow.Instance.IsWatchVisible;

            DetailsTabs.Visibility = overlay ? Visibility.Collapsed : Visibility.Visible;
            SidebarColumn.Width = new GridLength(overlay ? 0 : 280);
            SidebarTabs.Visibility = overlay ? Visibility.Collapsed : Visibility.Visible;

            // larger controls in full screen
            ControlsBar.LayoutTransform = fullscreen && Settings.Default.LargePlayerControls
                ? new ScaleTransform(1.5, 1.5)
                : null;

            surface.IsFullscreen = fullscreen;

            if (overlay)
                surface.EnterOverlayMode(MainWindow.Instance.HeaderSlotElement, ControlsSlot);
            else
                surface.ExitOverlayMode();

            MainWindow.Instance.SetPlayerSizeIcon(largeLayout);
            UpdatePlayerButtons();
            AdjustPanelSizes();
        }

        private void MainColumn_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            AdjustPanelSizes();
        }

        // 16:9 video, the details pane gets the rest (at least MinDetailsHeight)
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
            videoHeight = Math.Max(0, Math.Min(videoHeight, available - MinDetailsHeight));

            VideoRow.Height = new GridLength(videoHeight);
            DetailsRow.Height = new GridLength(1, GridUnitType.Star);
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
                        if (!MainWindow.Instance.IsFullscreen) ToggleLargeLayout();
                        break;
                    case Key.F1:
                        ShowHelp(!IsHelpShown);
                        break;
                    case Key.Escape:
                        if (IsHelpShown)
                            ShowHelp(false);
                        else if (MainWindow.Instance.IsFullscreen)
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
            if (video != null) Browse.OpenChannel(video.Entry);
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

            if (!LocalFeed.Subscriptions.Remove(channelId))
            {
                LocalFeed.Subscriptions.Add(new Entry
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

            LocalFeed.Subscriptions.Update(VideoDetails.GetChannelId(video), channel =>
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

            if (waitingForDownload) ShowDownloadProgress(e.Item);
        }

        // Download before play: progress on the cover, then playback from the file
        private void ShowDownloadProgress(DownloadItem item)
        {
            if (item == null) return;

            switch (item.Status)
            {
                case DownloadStatus.Downloaded:
                    var path = DownloadManager.GetLocalPath(item.VideoId);
                    if (path == null) break;

                    waitingForDownload = false;
                    streamsOpened = true;
                    ShowCover(autoPlay ? Cover.Loading : Cover.Start);
                    player.OpenFile(path, autoPlay);
                    break;

                case DownloadStatus.Error:
                case DownloadStatus.Cancelled:
                    var entry = video.Entry;
                    ShowMessage("The video could not be downloaded.\n" + item.StatusText, "Retry", delegate
                    {
                        waitingForDownload = true;
                        DownloadManager.Retry(entry.VideoId);
                        ShowDownloadProgress(DownloadManager.Find(entry.VideoId) ?? DownloadManager.Enqueue(entry, true));
                    });
                    break;

                default:
                    // not started yet, the start screen stays until it's clicked
                    if (cover == Cover.Start && !autoPlay) break;
                    ShowMessage("Downloading the video before playing it...\n" + item.StatusText, null, null);
                    break;
            }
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
            var item = (VideoItem)e.Parameter;

            var index = PlaybackQueue.IndexOf(item.VideoId);
            if (index >= 0)
                PlayQueueItem(index);
            else
                PlayInNewQueue(item.Entry);
        }

        private void LoadRelated()
        {
            var videoId = video.VideoId;

            related.Clear();
            RelatedError.Visibility = Visibility.Collapsed;
            RelatedLoading.Visibility = Visibility.Visible;

            var requestId = relatedRequests.Next();

            Async.Run(
                () => GDataClient.Related(videoId),
                feed =>
                {
                    if (!relatedRequests.IsCurrent(requestId)) return;

                    RelatedLoading.Visibility = Visibility.Collapsed;

                    if (feed.Entries != null)
                    {
                        foreach (var entry in feed.Entries)
                            related.Add(new VideoItem(entry));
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

        private void RenderQueue()
        {
            queue.Clear();

            for (int i = 0; i < PlaybackQueue.Items.Count; i++)
            {
                queue.Add(new VideoItem(PlaybackQueue.Items[i])
                {
                    Number = i + 1,
                    IsCurrent = i == PlaybackQueue.CurrentIndex
                });
            }

            QueueTab.Header = queue.Count > 0 ? "Queue (" + queue.Count + ")" : "Queue";
            QueueEmpty.Visibility = queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (PlaybackQueue.CurrentIndex >= 0 && PlaybackQueue.CurrentIndex < queue.Count)
                QueueList.ScrollIntoView(queue[PlaybackQueue.CurrentIndex]);

            UpdateQueueFooter();
        }

        private void UpdateQueueFooter()
        {
            var canLoad = PlaybackQueue.NextUrl != null;

            QueueLoadMore.Visibility = canLoad && !loadingQueueMore ? Visibility.Visible : Visibility.Collapsed;
            QueueLoading.Visibility = loadingQueueMore ? Visibility.Visible : Visibility.Collapsed;
            QueueClear.Visibility = queue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void QueueLoadMore_Click(object sender, RoutedEventArgs e)
        {
            LoadMoreQueue(null);
        }

        private void QueueClear_Click(object sender, RoutedEventArgs e)
        {
            loadingQueueMore = false;
            PlaybackQueue.Clear();
        }

        #endregion
    }
}
