using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YouTube.Api;
using YouTube.Data;

namespace YouTube.Views
{
    // What a results list holds
    public enum ListKind
    {
        Videos,
        NumberedVideos, // playlist page
        Playlists, // channel Playlists tab, playlist search
        Channels, // channel search
        Mixed // music: songs, albums, playlists and artists, each as what it is; sectioned by shelf (home)
    }

    /// <summary>
    /// One scrolled list of results with its own state: the items, the paging, the scroll position, loading
    /// and errors. Every page, and every tab of a page, has its own, so switching between them never
    /// loads or scrolls anything again.
    /// </summary>
    public partial class ResultsView : UserControl
    {
        // The layout chosen with the layout buttons, shared by all lists; playlist pages always use BrowseLayout.Playlist
        private static BrowseLayout userLayout = LoadLayout();

        private static event EventHandler UserLayoutChanged;

        private readonly RequestCounter requests = new RequestCounter();
        private readonly ObservableCollection<object> items = new ObservableCollection<object>();
        private List<Entry> feedEntries = new List<Entry>(); // entries of the shown feed, become the queue on play
        private ListKind listKind;
        private string lastShelf; // the section of the last item of a Mixed list
        private string nextUrl;
        private bool loadingMore;
        private LoadMoreItem loadMoreItem;
        private LocalFeed currentLocalFeed; // local feed being shown, null for online feeds

        private Action loader; // loads the list, for the first load and for Retry
        private bool started;
        private bool fixedLayout; // a layout of its own, not the user's choice
        private BrowseLayout pageLayout;

        public ResultsView()
        {
            InitializeComponent();

            Results.ItemsSource = items;
            ApplyLayout();

            Loaded += delegate
            {
                // the static events are only listened to while shown, so pages left in the history don't keep working
                PlaybackQueue.Changed += PlaybackQueue_Changed;
                DownloadManager.Changed += DownloadManager_Changed;
                UserLayoutChanged += UserLayout_Changed;
                MainWindow.Instance.MusicModeChanged += MusicModeChanged;

                ApplyLayout();
                RefreshItems();
            };
            Unloaded += delegate
            {
                PlaybackQueue.Changed -= PlaybackQueue_Changed;
                DownloadManager.Changed -= DownloadManager_Changed;
                UserLayoutChanged -= UserLayout_Changed;
                MainWindow.Instance.MusicModeChanged -= MusicModeChanged;
            };

            CommandBindings.Add(new CommandBinding(VideoCommands.Play, (s, e) => Play((VideoItem)e.Parameter)));
            CommandBindings.Add(new CommandBinding(VideoCommands.ToggleQueue, (s, e) => Watch.ToggleQueued(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.Download, (s, e) => DownloadManager.Enqueue(((VideoItem)e.Parameter).Entry, false)));
            CommandBindings.Add(new CommandBinding(VideoCommands.LoadMore, (s, e) => LoadMore()));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadCancel, (s, e) => DownloadManager.Cancel(((DownloadItemView)e.Parameter).VideoId)));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadRetry, (s, e) => DownloadManager.Retry(((DownloadItemView)e.Parameter).VideoId)));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadDismiss, (s, e) => DownloadManager.Dismiss(((DownloadItemView)e.Parameter).VideoId)));
        }

        // square thumbnails in the music mode
        private void MusicModeChanged(object sender, EventArgs e)
        {
            ApplyLayout();
        }

        private static WatchView Watch
        {
            get { return MainWindow.Instance.Watch; }
        }

        #region Properties

        /// <summary>
        /// Buttons shown at the right of the header, in place of the layout buttons (the layout is fixed then)
        /// </summary>
        public object Actions
        {
            get { return ActionsPresenter.Content; }
            set
            {
                ActionsPresenter.Content = value;
                ActionsPresenter.Visibility = value != null ? Visibility.Visible : Visibility.Collapsed;
                LayoutButtons.Visibility = value != null ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        /// <summary>
        /// Shows the list in this layout, whatever the user chose (playlist pages)
        /// </summary>
        public void SetFixedLayout(BrowseLayout layout)
        {
            fixedLayout = true;
            pageLayout = layout;
            ApplyLayout();
        }

        public ObservableCollection<object> Items
        {
            get { return items; }
        }

        public List<Entry> FeedEntries
        {
            get { return feedEntries; }
        }

        public string NextUrl
        {
            get { return nextUrl; }
        }

        public RequestCounter Requests
        {
            get { return requests; }
        }

        public bool HasStarted
        {
            get { return started; }
        }

        public string HeaderBold
        {
            get { return HeaderBoldText.Text; }
            set { HeaderBoldText.Text = value; }
        }

        public string HeaderInfo
        {
            get { return HeaderInfoText.Text; }
            set { HeaderInfoText.Text = value; }
        }

        #endregion

        #region Loading

        /// <summary>
        /// Runs the loader the first time; it is also what Retry and Reload run again.
        /// </summary>
        public void Start(Action load)
        {
            loader = load;
            if (started) return;

            started = true;
            load();
        }

        /// <summary>
        /// Loads the list again (other search filters)
        /// </summary>
        public void Reload()
        {
            if (loader == null) return;

            started = true;
            loader();
        }

        public void LoadFeed(string url, BrowseHeader header)
        {
            LoadFeed(url, header, ListKind.Videos, null);
        }

        /// <param name="loaded">called with the feed once it's shown, if not null</param>
        public void LoadFeed(string url, BrowseHeader header, ListKind kind, Action<Feed> loaded)
        {
            Clear();
            SetHeader(header);
            listKind = kind;

            if (!GDataClient.IsConfigured)
            {
                ShowError("The instance URL is not set. Please set it in Settings.", false);
                return;
            }

            var requestId = requests.Next();
            Loading.Visibility = Visibility.Visible;

            Async.Run(
                () => GDataClient.GetFeed(url),
                feed =>
                {
                    // the list was loaded again while loading
                    if (!requests.IsCurrent(requestId)) return;

                    Loading.Visibility = Visibility.Collapsed;
                    ShowFeed(feed.Entries, feed.GetNextUrl());

                    if (loaded != null) loaded(feed);
                },
                ex =>
                {
                    if (!requests.IsCurrent(requestId)) return;

                    Loading.Visibility = Visibility.Collapsed;
                    ShowError("Error: " + ex.Message, true);
                });
        }

        /// <summary>
        /// Empties the list and drops what is loading
        /// </summary>
        public void Clear()
        {
            requests.Cancel();
            items.Clear();
            feedEntries = new List<Entry>();
            listKind = ListKind.Videos;
            lastShelf = null;
            nextUrl = null;
            loadingMore = false;
            loadMoreItem = null;
            currentLocalFeed = null;
            SetHeader(null);

            Loading.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// The list is not shown again: drops the items and what is loading
        /// </summary>
        public void Release()
        {
            Clear();
            loader = null;
        }

        public void ShowLoading(bool loading)
        {
            Loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        }

        public void ShowFeed(List<Entry> entries, string next)
        {
            feedEntries = entries ?? new List<Entry>();
            nextUrl = next;

            if (feedEntries.Count == 0)
                items.Add(new BrowseHeader
                {
                    Text = listKind == ListKind.Playlists ? "No playlists."
                        : listKind == ListKind.Channels ? "No channels."
                        : listKind == ListKind.Mixed ? "Nothing here."
                        : "No videos."
                });

            for (var i = 0; i < feedEntries.Count; i++)
            {
                var section = GetShelfSection(feedEntries[i]);
                if (section != null) items.Add(section);

                items.Add(CreateItem(feedEntries[i], i));
            }

            UpdateLoadMore();
            ResultsScroller.ScrollToTop();
        }

        /// <summary>
        /// Shows items that aren't a feed (the Featured tab of a channel); the entries are the queue when one is played
        /// </summary>
        public void ShowEntries(List<Entry> entries)
        {
            feedEntries = entries ?? new List<Entry>();
            nextUrl = null;
        }

        // The title of the shelf the entry starts, in a Mixed list (the music home is made of shelves)
        private BrowseSection GetShelfSection(Entry entry)
        {
            if (listKind != ListKind.Mixed || string.IsNullOrEmpty(entry.Shelf) || entry.Shelf == lastShelf) return null;

            lastShelf = entry.Shelf;
            return new BrowseSection { Title = entry.Shelf };
        }

        // the list item of the entry at the index of the feed
        private object CreateItem(Entry entry, int index)
        {
            switch (listKind)
            {
                case ListKind.Mixed:
                    switch (entry.MusicKind)
                    {
                        case "music.album":
                        case "music.playlist":
                            return new PlaylistItem(entry);
                        case "music.artist":
                            return new ChannelItem(entry);
                        default:
                            return new VideoItem(entry) { Number = entry.RankSpecified ? entry.Rank : index + 1 };
                    }
                case ListKind.Playlists:
                    return new PlaylistItem(entry);
                case ListKind.Channels:
                    return new ChannelItem(entry);
                case ListKind.NumberedVideos:
                    return new VideoItem(entry) { Number = index + 1 };
                default:
                    return new VideoItem(entry);
            }
        }

        public void ShowLocalFeed(LocalFeed store)
        {
            Clear();
            currentLocalFeed = store;

            SetHeader(new BrowseHeader { Text = store.Feed.Title });

            // only what was stored in the mode shown
            var music = MainWindow.Instance.IsMusicMode;

            // unfinished downloads are listed above the downloaded videos
            if (store == LocalFeed.Downloads)
            {
                var unfinished = DownloadManager.Items.FindAll(d => d.Entry.IsMusicModeEntry == music);

                if (unfinished.Count > 0)
                {
                    items.Add(new BrowseSection { Title = "In Progress" });

                    foreach (var item in unfinished)
                        items.Add(new DownloadItemView(item));

                    items.Add(new BrowseSection { Title = "Downloaded" });
                }
            }

            // snapshot, so changes to the store (e.g. history updated by watching) don't change the list
            ShowFeed(store.GetEntries(music), null);
        }

        // the text above the results ("Search results for ..."), empty for null
        public void SetHeader(BrowseHeader header)
        {
            HeaderText.Text = header != null ? header.Text : null;
            HeaderBoldText.Text = header != null ? header.BoldText : null;
            HeaderInfoText.Text = null;
        }

        public void ShowError(string message, bool canRetry)
        {
            ErrorText.Text = message;
            ErrorRetry.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Visible;
        }

        private void ErrorRetry_Click(object sender, RoutedEventArgs e)
        {
            Reload();
        }

        private void UpdateLoadMore()
        {
            if (nextUrl != null && loadMoreItem == null)
            {
                loadMoreItem = new LoadMoreItem();
                items.Add(loadMoreItem);
            }
            else if (nextUrl == null && loadMoreItem != null)
            {
                items.Remove(loadMoreItem);
                loadMoreItem = null;
            }
        }

        private void LoadMore()
        {
            if (loadingMore || nextUrl == null) return;

            loadingMore = true;
            loadMoreItem.IsLoading = true;

            var url = nextUrl;
            var entriesAtRequest = feedEntries;

            Async.Run(
                () => GDataClient.GetFeed(url),
                feed =>
                {
                    // the list was replaced (loaded again) while loading
                    if (feedEntries != entriesAtRequest) return;

                    loadingMore = false;

                    var index = items.IndexOf(loadMoreItem);
                    if (feed.Entries != null)
                    {
                        foreach (var entry in feed.Entries)
                        {
                            feedEntries.Add(entry);

                            var section = GetShelfSection(entry);
                            if (section != null) items.Insert(index++, section);

                            items.Insert(index++, CreateItem(entry, feedEntries.Count - 1));
                        }
                    }

                    nextUrl = feed.GetNextUrl();
                    loadMoreItem.IsLoading = false;
                    UpdateLoadMore();
                },
                ex =>
                {
                    if (feedEntries != entriesAtRequest) return;

                    // the link stays, to try again
                    loadingMore = false;
                    loadMoreItem.IsLoading = false;
                });
        }

        // more results are loaded when nearing the end of the list
        private void Results_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (nextUrl == null || loadingMore || e.ExtentHeight <= 0) return;

            // a few items before the end, so scrolling doesn't have to stop
            if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 300)
                LoadMore();
        }

        private void Play(VideoItem item)
        {
            Watch.PlayFromFeed(item.Entry, feedEntries, currentLocalFeed == null ? nextUrl : null);
        }

        private void PlaybackQueue_Changed(object sender, EventArgs e)
        {
            RefreshItems();
        }

        private void RefreshItems()
        {
            foreach (var item in items)
            {
                var video = item as VideoItem;
                if (video != null) video.Refresh();
            }
        }

        private void DownloadManager_Changed(object sender, DownloadEventArgs e)
        {
            RefreshItems();

            if (currentLocalFeed != LocalFeed.Downloads) return;

            var view = FindDownloadItem(e.Item);

            if (e.Item.Status == DownloadStatus.Downloaded || view == null || !DownloadManager.Items.Contains(e.Item))
            {
                // moved into the downloaded videos, added or dismissed: list again
                ShowLocalFeed(LocalFeed.Downloads);
            }
            else
            {
                view.Refresh();
            }
        }

        private DownloadItemView FindDownloadItem(DownloadItem item)
        {
            foreach (var entry in items)
            {
                var view = entry as DownloadItemView;
                if (view != null && view.Item == item) return view;
            }

            return null;
        }

        #endregion

        #region Layout

        private static BrowseLayout LoadLayout()
        {
            try
            {
                var layout = (BrowseLayout)Enum.Parse(typeof(BrowseLayout), Settings.Default.BrowseLayout ?? "", true);
                return layout == BrowseLayout.Playlist ? BrowseLayout.List : layout;
            }
            catch (ArgumentException)
            {
                return BrowseLayout.Grid;
            }
        }

        // the layout buttons and the layout of the items, from the user's choice (or the fixed layout)
        private void ApplyLayout()
        {
            ListLayoutButton.IsChecked = userLayout == BrowseLayout.List;
            TilesLayoutButton.IsChecked = userLayout == BrowseLayout.Tiles;
            GridLayoutButton.IsChecked = userLayout == BrowseLayout.Grid;

            // inherited by the items panel and the items, which pick their template by it
            BrowseItemsPanel.SetLayout(Results, fixedLayout ? pageLayout : userLayout);
            BrowseItemsPanel.SetMusicMode(Results, MainWindow.Instance.IsMusicMode);
        }

        private void LayoutButton_Checked(object sender, RoutedEventArgs e)
        {
            var layout = (BrowseLayout)((FrameworkElement)sender).Tag;
            if (layout == userLayout) return;

            userLayout = layout;
            Settings.Default.BrowseLayout = layout.ToString(); // saved when the window closes

            ApplyLayout();

            // the other lists follow: the choice is for all of them
            if (UserLayoutChanged != null) UserLayoutChanged(this, EventArgs.Empty);
        }

        private void UserLayout_Changed(object sender, EventArgs e)
        {
            if (sender != this) ApplyLayout();
        }

        #endregion
    }
}
