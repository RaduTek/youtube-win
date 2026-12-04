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

        private bool isFullscreen;
        private WindowState prevWindowState;
        private WindowStyle prevWindowStyle;
        private ResizeMode prevResizeMode;

        public MainWindow()
        {
            Instance = this;
            InitializeComponent();

            LoadBounds();
            SetHeaderTheme(false);

            DownloadManager.Changed += delegate { UpdateDownloadsButton(); };
            Browse.HistoryChanged += delegate { UpdateBackButton(); };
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

        #region Views

        public void ShowWatch()
        {
            if (IsWatchVisible) return;

            Browse.Visibility = Visibility.Collapsed;
            Watch.Visibility = Visibility.Visible;
            SetHeaderTheme(true);
            UpdateBackButton();
            UpdateTitle();

            Watch.OnShown();
        }

        public void ShowBrowse()
        {
            if (!IsWatchVisible) return;

            Watch.OnHiding();

            Watch.Visibility = Visibility.Collapsed;
            Browse.Visibility = Visibility.Visible;
            SetHeaderTheme(false);
            UpdateBackButton();
            UpdateTitle();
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

            PlayerSizeButton.Visibility = dark ? Visibility.Visible : Visibility.Collapsed;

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
            BackButton.IsEnabled = IsWatchVisible ? Watch.CanGoBack : Browse.CanGoBack;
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
            else
                Browse.GoBack();
        }

        private void Search()
        {
            var query = SearchText.Text.Trim();
            if (query.Length == 0) return;

            Browse.Search(query);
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
            Browse.ShowDownloads();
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

        #region Full screen

        public bool IsFullscreen
        {
            get { return isFullscreen; }
        }

        /// <summary>
        /// Borderless window covering the screen (the Watch view makes the video fill it)
        /// </summary>
        public void SetFullscreen(bool value)
        {
            if (isFullscreen == value) return;
            isFullscreen = value;

            if (value)
            {
                prevWindowState = WindowState;
                prevWindowStyle = WindowStyle;
                prevResizeMode = ResizeMode;

                // maximizing a borderless window covers the taskbar, it has to be restored first
                if (WindowState != WindowState.Normal)
                    WindowState = WindowState.Normal;

                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                WindowStyle = prevWindowStyle;
                ResizeMode = prevResizeMode;
                WindowState = prevWindowState;
            }
        }

        #endregion

        #region Events

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Root.Focus();

            UpdateDownloadsButton();

            // the default feed is loaded even when starting on a video, for switching to Browse
            Browse.Start();

            if (App.StartVideoId != null)
                Watch.LoadVideo(App.StartVideoId);
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (isFullscreen) SetFullscreen(false);

            SaveBounds();
            Watch.Shutdown();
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
