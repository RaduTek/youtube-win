using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YouTube.Themes;

namespace YouTube
{
    /// <summary>
    /// The app window: shared header (light on Browse, dark on Watch) and the Browse and Watch views
    /// </summary>
    public partial class MainWindow : Window
    {
        public static MainWindow Instance { get; private set; }

        public MainWindow()
        {
            Instance = this;
            InitializeComponent();

            LoadBounds();
            SetHeaderTheme(false);

            musicMode = Settings.Default.MusicMode;
            ShowMode();

            DownloadManager.Changed += delegate { UpdateDownloadsButton(); };
            BrowseFrame.Navigating += BrowseFrame_Navigating;
            BrowseFrame.Navigated += BrowseFrame_Navigated;
            HeaderLeft.SizeChanged += HeaderParts_SizeChanged;
            ModeSwitch.SizeChanged += HeaderParts_SizeChanged;
            HeaderRight.SizeChanged += HeaderParts_SizeChanged;
            Guide.FeedClicked += SelectFeed;
            Guide.PlaylistClicked += OpenPlaylist;
            Guide.ChannelClicked += OpenChannel;
            Guide.MusicPlaylistClicked += (url, title) => OpenMusicList(url, title, false);
            Guide.AlbumClicked += (url, title) => OpenMusicList(url, title, true);
            Guide.ArtistClicked += OpenArtist;
            Watch.HistoryChanged += delegate { UpdateBackButton(); };
            Watch.HasVideoChanged += delegate { UpdateSwitchButton(); };

            SourceInitialized += delegate { Watch.InitializePlayer(this); };
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            PreviewKeyDown += MainWindow_PreviewKeyDown;
        }

        public bool IsWatchVisible
        {
            get { return Watch.Visibility == Visibility.Visible; }
        }

        /// <summary>
        /// Where the header lives; it's moved over the video in the large layout
        /// </summary>
        public System.Windows.Controls.Decorator HeaderSlotElement
        {
            get { return HeaderSlot; }
        }

        /// <summary>
        /// Playback bar of the Browse view
        /// </summary>
        public Views.PlayerBar BrowsePlayerBar
        {
            get { return PlayerBar; }
        }

        #region Mode

        // Videos or Music: the music mode has its own guide, square art, and a Watch view built around the player bar

        private bool musicMode;

        public bool IsMusicMode
        {
            get { return musicMode; }
        }

        /// <summary>
        /// The mode was switched
        /// </summary>
        public event EventHandler MusicModeChanged;

        /// <summary>
        /// The feed the mode starts with
        /// </summary>
        private string HomeFeed
        {
            get { return musicMode ? "music:home" : "most_popular"; }
        }

        public void SetMusicMode(bool music)
        {
            if (music == musicMode) return;

            musicMode = music;
            Settings.Default.MusicMode = music; // saved when the window closes
            ShowMode();

            if (MusicModeChanged != null) MusicModeChanged(this, EventArgs.Empty);

            // A standard feed is the feed of a mode: the other mode starts with its own home. Any other page (a channel,
            // a playlist, an album, the history...) stays where it is. On Watch the view stays as it is, the page is
            // ready for Browse.
            var page = BrowseFrame.Content as Views.BrowsePage;
            if (page != null && !page.IsStandardFeed) return;

            if (IsWatchVisible)
                BrowseFrame.Navigate(new Views.FeedPage(HomeFeed));
            else
                SelectFeed(HomeFeed);
        }

        // the mode switch, the guide and what depends on it in the views
        private void ShowMode()
        {
            VideosModeButton.IsChecked = !musicMode;
            MusicModeButton.IsChecked = musicMode;

            Guide.SetMusicMode(musicMode);
            UpdateGuide();
            SetHeaderTheme(darkHeader); // the player size button isn't there in the music mode
            Watch.UpdateMode();
        }

        // the guide is part of Browse; the music mode keeps it on Watch too
        private void UpdateGuide()
        {
            Guide.Visibility = !IsWatchVisible || musicMode ? Visibility.Visible : Visibility.Collapsed;
            Guide.SetDark(IsWatchVisible);
        }

        // the search box is centered in the window: it keeps clear of the wider side on both
        private void HeaderParts_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var left = HeaderLeft.ActualWidth + ModeSwitch.ActualWidth + ModeSwitch.Margin.Left;
            var right = HeaderRight.ActualWidth + HeaderRight.Margin.Right;
            var side = Math.Max(left, right) + 16;
            SearchBox.Margin = new Thickness(side, 0, side, 0);
        }

        private void ModeButton_Checked(object sender, RoutedEventArgs e)
        {
            SetMusicMode((string)((FrameworkElement)sender).Tag == "Music");
        }

        #endregion

        #region Views

        public void ShowWatch()
        {
            if (IsWatchVisible) return;

            BrowseFrame.Visibility = Visibility.Collapsed;
            Watch.Visibility = Visibility.Visible;
            UpdateGuide();
            SetHeaderTheme(true);
            UpdateBackButton();
            UpdateTitle();

            Watch.OnShown();
            Watch.UpdatePlayerBar();
        }

        public void ShowBrowse()
        {
            if (!IsWatchVisible) return;

            Watch.OnHiding();

            Watch.Visibility = Visibility.Collapsed;
            BrowseFrame.Visibility = Visibility.Visible;
            UpdateGuide();
            SetHeaderTheme(false);
            UpdateBackButton();
            UpdateTitle();

            Watch.UpdatePlayerBar();
        }

        public void SwitchView()
        {
            if (IsWatchVisible)
                ShowBrowse();
            else if (Watch.HasVideo)
                ShowWatch();
        }

        public void UpdateTitle()
        {
            var title = IsWatchVisible ? Watch.VideoTitle : null;
            Title = string.IsNullOrEmpty(title) ? "YouTube" : title + " - YouTube";
        }

        #endregion

        #region Browse navigation

        // the page is shown in the browse frame; the pages left are kept by the frame, for going back to them

        public void SelectFeed(string feedName)
        {
            Navigate(new Views.FeedPage(feedName));
        }

        public void SearchFor(string query)
        {
            SetSearchText(query);

            if (musicMode)
                Navigate(new Views.MusicSearchPage(query));
            else
                Navigate(new Views.SearchPage(query));
        }

        /// <summary>
        /// Channel page of the channel of a video
        /// </summary>
        public void OpenChannel(Data.Entry video)
        {
            if (video.Author == null) return;

            // the artist of a song
            if (video.IsMusic)
            {
                OpenArtist(Views.VideoDetails.GetChannelId(video), video.Author.Title);
                return;
            }

            OpenChannel(Views.VideoDetails.GetChannelId(video), video.Author.Title);
        }

        public void OpenChannel(string channelId, string title)
        {
            if (string.IsNullOrEmpty(channelId)) return;

            Navigate(new Views.ChannelPage(channelId, title));
        }

        public void OpenArtist(string artistId, string title)
        {
            if (string.IsNullOrEmpty(artistId)) return;

            Navigate(new Views.ArtistPage(artistId, title));
        }

        /// <summary>
        /// An album or a playlist of the music API, from the address of its feed
        /// </summary>
        public void OpenMusicList(string feedUrl, string title, bool album)
        {
            if (string.IsNullOrEmpty(feedUrl)) return;

            Navigate(new Views.MusicListPage(feedUrl, title, album));
        }

        public void OpenPlaylist(string playlistId, string title)
        {
            if (string.IsNullOrEmpty(playlistId)) return;

            Navigate(new Views.PlaylistPage(playlistId, title));
        }

        private void Navigate(Views.BrowsePage page)
        {
            ShowBrowse();

            // the page shown now again doesn't add a history entry
            var current = BrowseFrame.Content as Views.BrowsePage;
            if (current != null && current.LocationKey == page.LocationKey) return;

            BrowseFrame.Navigate(page);
        }

        private System.Windows.Navigation.NavigationMode browseNavigationMode; // of the navigation in progress
        private Views.BrowsePage leavingPage; // page shown when the navigation started

        // only going back is possible: there are no forward entries to go to
        private void BrowseFrame_Navigating(object sender, System.Windows.Navigation.NavigatingCancelEventArgs e)
        {
            if (e.NavigationMode == System.Windows.Navigation.NavigationMode.Forward)
            {
                e.Cancel = true;
                return;
            }

            browseNavigationMode = e.NavigationMode;
            leavingPage = BrowseFrame.Content as Views.BrowsePage;
        }

        private void BrowseFrame_Navigated(object sender, System.Windows.Navigation.NavigationEventArgs e)
        {
            UpdateBackButton();

            var page = e.Content as Views.BrowsePage;
            if (page == null) return;

            Guide.SetSelection(page.GuideKey);

            var search = page as Views.SearchPage;
            if (search != null) SetSearchText(search.Query);

            // The page left by going back is never shown again. WPF can't remove forward entries (the journal drops
            // them with the next navigation), so what the page holds is released now.
            if (browseNavigationMode == System.Windows.Navigation.NavigationMode.Back && leavingPage != null && leavingPage != page)
                leavingPage.Release();

            leavingPage = null;
        }

        #endregion

        #region Header

        private bool darkHeader;

        private void SetHeaderTheme(bool dark)
        {
            darkHeader = dark;

            Header.Background = (System.Windows.Media.Brush)FindResource(dark ? "HeaderDarkBrush" : "HeaderLightBrush");
            Header.BorderBrush = (System.Windows.Media.Brush)FindResource(dark ? "HeaderDarkBorderBrush" : "HeaderLightBorderBrush");

            var buttonStyle = (Style)FindResource(dark ? "HeaderButtonDark" : "HeaderButtonLight");
            BackButton.Style = DownloadsButton.Style = PlayerSizeButton.Style = SettingsButton.Style = SwitchViewButton.Style = buttonStyle;
            PlayerSizeButton.Width = 36;

            var suffix = dark ? "Dark" : "Light";
            BackButton.Icon = Icons.Get("Back" + suffix);
            DownloadsButton.Icon = Icons.Get("Downloads" + suffix);
            SettingsButton.Icon = Icons.Get("Settings" + suffix);
            Logo.Source = Icons.Get(dark ? "WatchHeaderLogo" : "BrowseHeaderLogo");

            SearchBox.Style = (Style)FindResource(dark ? "SearchBoxBorderDark" : "SearchBoxBorderLight");
            SearchButton.Style = (Style)FindResource(dark ? "SearchButtonDark" : "SearchButtonLight");
            SearchText.Foreground = dark ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Black;
            // not drawn; sets the caret color to its inverse (white on the dark header)
            SearchText.Background = dark ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;

            var modeStyle = (Style)FindResource(dark ? "TextSegmentButtonDark" : "TextSegmentButton");
            VideosModeButton.Style = MusicModeButton.Style = modeStyle;

            PlayerSizeButton.Visibility = dark && !musicMode ? Visibility.Visible : Visibility.Collapsed;

            UpdateSwitchButton();
        }

        public void UpdateSwitchButton()
        {
            SwitchViewButton.Icon = Icons.Get(darkHeader ? "WatchToBrowse" : "BrowseToWatch");
            SwitchViewButton.ToolTip = darkHeader ? "Switch to Browse" : "Switch to Watch";
            SwitchViewButton.IsEnabled = darkHeader || Watch.HasVideo;
        }

        /// <summary>
        /// Icon of the player size button, for the current layout
        /// </summary>
        public void SetPlayerSizeIcon(bool large)
        {
            PlayerSizeButton.Icon = Icons.Get(large ? "WatchVideoNormal" : "WatchVideoLarge");
        }

        private void UpdateBackButton()
        {
            BackButton.IsEnabled = IsWatchVisible ? Watch.CanGoBack : BrowseFrame.CanGoBack;
        }

        // only visible while downloads are waiting or in progress
        private void UpdateDownloadsButton()
        {
            var count = DownloadManager.ActiveCount;

            DownloadsButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (count == 0) return;

            var text = "Downloading " + count + (count == 1 ? " video" : " videos");

            var current = DownloadManager.Current;
            if (current != null && current.Status == DownloadStatus.Downloading)
                text += ", " + current.Progress + "%";

            DownloadsButton.ToolTip = text;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (IsWatchVisible)
                Watch.GoBack();
            else if (BrowseFrame.CanGoBack)
                BrowseFrame.GoBack();
        }

        private void Search()
        {
            var query = SearchText.Text.Trim();
            if (query.Length == 0) return;

            SearchFor(query);
            ReleaseTextFocus();
        }

        private void SearchText_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Search();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                ReleaseTextFocus();
            }
        }

        /// <summary>
        /// True while typing in a text box: keys are text, not player shortcuts
        /// </summary>
        public static bool IsEditingText(object element)
        {
            var textBox = element as System.Windows.Controls.Primitives.TextBoxBase;
            return textBox != null && !textBox.IsReadOnly;
        }

        /// <summary>
        /// Takes the keyboard focus away from the search box (also when it's in a player overlay),
        /// so the keyboard shortcuts work again
        /// </summary>
        public void ReleaseTextFocus()
        {
            if (!IsActive) Activate();
            Root.Focus();
        }

        // a click anywhere but in a text box ends typing
        private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsEditingText(Keyboard.FocusedElement)) return;

            for (var element = e.OriginalSource as DependencyObject; element != null;
                element = element is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(element) : null)
            {
                if (element is System.Windows.Controls.Primitives.TextBoxBase) return;
            }

            Root.Focus();
        }

        private void SearchButton_Click(object sender, RoutedEventArgs e)
        {
            Search();
        }

        public void SetSearchText(string text)
        {
            SearchText.Text = text;
        }

        private void DownloadsButton_Click(object sender, RoutedEventArgs e)
        {
            SelectFeed("internal_downloads");
        }

        private void PlayerSizeButton_Click(object sender, RoutedEventArgs e)
        {
            Watch.ToggleLargeLayout();
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            ShowSettings();
        }

        public void ShowSettings()
        {
            Watch.PauseForDialog();

            var dialog = new Views.SettingsWindow { Owner = this };
            dialog.ShowDialog();

            Watch.OnSettingsChanged();
        }

        private void SwitchViewButton_Click(object sender, RoutedEventArgs e)
        {
            SwitchView();
        }

        #endregion

        #region Events

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Root.Focus();

            UpdateDownloadsButton();

            // partial downloads of the last session (left videos that were saved while playing, unfinished downloads)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)DownloadManager.ResumeSaved);

            // the default feed is loaded even when starting on a video, for switching to Browse
            Guide.Render();
            SelectFeed(HomeFeed);

            if (App.StartVideoId != null)
                Watch.LoadVideo(App.StartVideoId);
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            SaveBounds();
            Watch.Shutdown();
            DownloadManager.Shutdown();
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!IsWatchVisible) return;

            // typing in the search box
            if (IsEditingText(Keyboard.FocusedElement) && e.Key != Key.F11) return;

            Watch.HandleKey(e);
        }

        #endregion

        #region Window bounds

        // saved in DIPs; the old WinForms app wasn't DPI aware, so its bounds are in the same units
        private void LoadBounds()
        {
            var bounds = Settings.Default.WindowBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            // still on screen?
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var rect = new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            if (!screen.IntersectsWith(rect)) return;

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = rect.X;
            Top = rect.Y;
            Width = rect.Width;
            Height = rect.Height;

            if (Settings.Default.WindowState == System.Windows.Forms.FormWindowState.Maximized)
                WindowState = WindowState.Maximized;
        }

        private void SaveBounds()
        {
            var rect = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;

            Settings.Default.WindowBounds = new System.Drawing.Rectangle(
                (int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
            Settings.Default.WindowState = WindowState == WindowState.Maximized
                ? System.Windows.Forms.FormWindowState.Maximized
                : System.Windows.Forms.FormWindowState.Normal;
            Settings.Default.Save();
        }

        #endregion
    }
}
