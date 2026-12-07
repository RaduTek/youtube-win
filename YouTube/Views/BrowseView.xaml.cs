using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YouTube.Api;
using YouTube.Controls;
using YouTube.Data;
using YouTube.Themes;

namespace YouTube.Views
{
    /// <summary>
    /// Browse page: guide (feeds, local feeds, saved playlists, subscriptions) and the list of the selected feed,
    /// search, channel or playlist
    /// </summary>
    public partial class BrowseView : UserControl
    {
        private enum LocationKind { Feed, Search, Channel, Playlist }

        // Tabs of a channel page
        private enum ChannelTab { Featured, Videos, Playlists }

        // What the shown list holds
        private enum ListKind
        {
            Videos,
            NumberedVideos, // playlist page
            Playlists, // channel Playlists tab, playlist search
            Channels // channel search
        }

        // A feed (standard or local, by guide name), a search, a channel tab or a playlist, for the back history
        private class BrowseLocation
        {
            public LocationKind Kind;
            public string Name; // feed name, search query, channel id or playlist id
            public string Title; // channel or playlist title
            public ChannelTab Tab; // channel pages
            public SearchFilters Filters; // searches

            public override bool Equals(object obj)
            {
                var other = obj as BrowseLocation;
                return other != null && other.Kind == Kind && other.Name == Name && other.Tab == Tab
                    && (Filters == null ? other.Filters == null : Filters.SameAs(other.Filters));
            }

            public override int GetHashCode()
            {
                return (Name ?? "").GetHashCode() ^ Kind.GetHashCode() ^ Tab.GetHashCode();
            }
        }

        // Videos and playlists shown on a channel's Featured tab
        private const int FeaturedCount = 6;

        private readonly NavigationHistory<BrowseLocation> history = new NavigationHistory<BrowseLocation>();
        private bool navigatingBack;
        private BrowseLocation location; // shown now, for Retry

        private readonly RequestCounter requests = new RequestCounter();
        private readonly ObservableCollection<object> items = new ObservableCollection<object>();
        private List<Entry> feedEntries = new List<Entry>(); // entries of the shown feed, become the queue on play
        private ListKind listKind;
        private string nextUrl;
        private bool loadingMore;
        private LoadMoreItem loadMoreItem;
        private LocalFeed currentLocalFeed; // local feed being shown, null for online feeds

        private BrowseLayout userLayout; // chosen with the layout buttons; playlist pages always use BrowseLayout.Playlist

        // channel header
        private readonly RequestCounter profileRequests = new RequestCounter();
        private string headerChannelId; // channel the header shows (or is loading)
        private Entry channelProfile; // its profile entry, null until loaded

        private Feed playlistFeed; // first page of the shown playlist, for its title and owner

        // the filter controls are being set from the location, not by the user
        private bool updatingFilters = true;

        // whether the filters are shown, kept while the program runs
        private static bool filtersShown;

        public BrowseView()
        {
            InitializeComponent();
            updatingFilters = false;

            Results.ItemsSource = items;
            ApplyLayout(LoadLayout());

            history.Changed += delegate { if (HistoryChanged != null) HistoryChanged(this, EventArgs.Empty); };
            PlaybackQueue.Changed += delegate { RefreshItems(); };
            DownloadManager.Changed += DownloadManager_Changed;
            LocalFeed.Subscriptions.Changed += delegate
            {
                RenderSubscriptions();
                UpdateChannelSubscribe();
            };
            LocalFeed.Playlists.Changed += delegate
            {
                RenderPlaylists();
                UpdatePlaylistSave();
            };

            CommandBindings.Add(new CommandBinding(VideoCommands.Play, (s, e) => Play((VideoItem)e.Parameter)));
            CommandBindings.Add(new CommandBinding(VideoCommands.ToggleQueue, (s, e) => Watch.ToggleQueued(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.Download, (s, e) => DownloadManager.Enqueue(((VideoItem)e.Parameter).Entry, false)));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannel, (s, e) => OpenChannel(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.LoadMore, (s, e) => LoadMore()));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadCancel, (s, e) => DownloadManager.Cancel(((DownloadItemView)e.Parameter).VideoId)));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadRetry, (s, e) => DownloadManager.Retry(((DownloadItemView)e.Parameter).VideoId)));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadDismiss, (s, e) => DownloadManager.Dismiss(((DownloadItemView)e.Parameter).VideoId)));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenPlaylist, (s, e) =>
            {
                var playlist = (PlaylistItem)e.Parameter;
                OpenPlaylist(playlist.PlaylistId, playlist.Title);
            }));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannelItem, (s, e) =>
            {
                var channel = (ChannelItem)e.Parameter;
                OpenChannel(channel.ChannelId, channel.Title);
            }));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannelTab, (s, e) =>
                SelectChannelTab((ChannelTab)Enum.Parse(typeof(ChannelTab), (string)e.Parameter))));
        }

        public event EventHandler HistoryChanged;

        public bool CanGoBack
        {
            get { return history.CanGoBack; }
        }

        private static WatchView Watch
        {
            get { return MainWindow.Instance.Watch; }
        }

        #region Navigation

        /// <summary>
        /// First load: the guide and the default feed
        /// </summary>
        public void Start()
        {
            RenderPlaylists();
            RenderSubscriptions();
            SelectFeed("most_popular");
        }

        public void Search(string query)
        {
            MainWindow.Instance.ShowBrowse();
            MainWindow.Instance.SetSearchText(query);

            // a new search starts with the default filters
            Navigate(new BrowseLocation { Kind = LocationKind.Search, Name = query, Filters = new SearchFilters() });
        }

        public void ShowDownloads()
        {
            MainWindow.Instance.ShowBrowse();
            SelectFeed("internal_downloads");
        }

        /// <summary>
        /// Channel page of the channel of a video
        /// </summary>
        public void OpenChannel(Entry video)
        {
            if (video.Author == null) return;

            OpenChannel(VideoDetails.GetChannelId(video), video.Author.Title);
        }

        public void OpenChannel(string channelId, string title)
        {
            if (string.IsNullOrEmpty(channelId)) return;

            MainWindow.Instance.ShowBrowse();
            Navigate(new BrowseLocation { Kind = LocationKind.Channel, Name = channelId, Title = title, Tab = ChannelTab.Featured });
        }

        public void OpenPlaylist(string playlistId, string title)
        {
            if (string.IsNullOrEmpty(playlistId)) return;

            MainWindow.Instance.ShowBrowse();
            Navigate(new BrowseLocation { Kind = LocationKind.Playlist, Name = playlistId, Title = title });
        }

        private void SelectFeed(string feedName)
        {
            Navigate(new BrowseLocation { Kind = LocationKind.Feed, Name = feedName });
        }

        // another tab of the channel shown now
        private void SelectChannelTab(ChannelTab tab)
        {
            if (location == null || location.Kind != LocationKind.Channel || location.Tab == tab) return;

            Navigate(new BrowseLocation { Kind = LocationKind.Channel, Name = location.Name, Title = location.Title, Tab = tab });
        }

        public void GoBack()
        {
            if (!history.CanGoBack) return;

            var previous = history.GoBack();

            navigatingBack = true;
            try
            {
                Navigate(previous);
            }
            finally
            {
                navigatingBack = false;
            }
        }

        private void Navigate(BrowseLocation target)
        {
            location = target;

            // the same location again doesn't add a history entry
            if (!navigatingBack && !target.Equals(history.Current))
                history.Push(target);

            UpdatePageChrome();

            switch (target.Kind)
            {
                case LocationKind.Search:
                    SetGuideSelection(null);
                    MainWindow.Instance.SetSearchText(target.Name);
                    {
                        var filters = target.Filters ?? new SearchFilters();
                        var kind = filters.Type == SearchType.Channels ? ListKind.Channels
                            : filters.Type == SearchType.Playlists ? ListKind.Playlists
                            : ListKind.Videos;

                        LoadFeed(GDataClient.SearchUrl(target.Name, filters),
                            new BrowseHeader { Text = "Search results for ", BoldText = target.Name }, kind, null);
                    }
                    break;

                case LocationKind.Channel:
                    SetGuideSelection(target.Name);
                    ShowChannelHeader(target);

                    switch (target.Tab)
                    {
                        case ChannelTab.Featured:
                            LoadFeatured(target.Name);
                            break;
                        case ChannelTab.Videos:
                            LoadFeed(GDataClient.UserUploadsUrl(target.Name), null);
                            break;
                        case ChannelTab.Playlists:
                            LoadFeed(GDataClient.UserPlaylistsUrl(target.Name, 0), null, ListKind.Playlists, null);
                            break;
                    }
                    break;

                case LocationKind.Playlist:
                    SetGuideSelection(target.Name);
                    playlistFeed = null;
                    LoadFeed(GDataClient.PlaylistUrl(target.Name), new BrowseHeader { Text = "Playlist: ", BoldText = target.Title },
                        ListKind.NumberedVideos, ShowPlaylistInfo);
                    break;

                default:
                    SetGuideSelection(target.Name);

                    switch (target.Name)
                    {
                        case "internal_history":
                            ShowLocalFeed(LocalFeed.History);
                            break;
                        case "internal_favorites":
                            ShowLocalFeed(LocalFeed.Favorites);
                            break;
                        case "internal_downloads":
                            ShowLocalFeed(LocalFeed.Downloads);
                            break;
                        default:
                            LoadFeed(GDataClient.StandardFeedUrl(target.Name), null);
                            break;
                    }
                    break;
            }
        }

        // the parts of the page that depend on the kind of location: channel header, playlist / layout buttons, layout
        private void UpdatePageChrome()
        {
            var playlist = location != null && location.Kind == LocationKind.Playlist;

            ChannelHeader.Visibility = location != null && location.Kind == LocationKind.Channel
                ? Visibility.Visible
                : Visibility.Collapsed;
            var search = location != null && location.Kind == LocationKind.Search;
            SearchBar.Visibility = search ? Visibility.Visible : Visibility.Collapsed;
            if (search) UpdateSearchBar();

            PlaylistActions.Visibility = playlist ? Visibility.Visible : Visibility.Collapsed;
            LayoutButtons.Visibility = playlist ? Visibility.Collapsed : Visibility.Visible;

            BrowseItemsPanel.SetLayout(Results, playlist ? BrowseLayout.Playlist : userLayout);

            if (playlist) UpdatePlaylistSave();
        }

        #endregion

        #region Search filters

        // shows the type and filters of the search location in the search bar
        private void UpdateSearchBar()
        {
            var filters = location.Filters ?? new SearchFilters();

            updatingFilters = true;
            try
            {
                VideosSearchButton.IsChecked = filters.Type == SearchType.Videos;
                ChannelsSearchButton.IsChecked = filters.Type == SearchType.Channels;
                PlaylistsSearchButton.IsChecked = filters.Type == SearchType.Playlists;

                SelectByTag(OrderByBox, filters.OrderBy);
                SelectByTag(TimeBox, filters.Time);
                SelectByTag(DurationBox, filters.Duration);
                SelectByTag(CategoryBox, filters.Category);
                HDBox.IsChecked = filters.HD;
                CaptionsBox.IsChecked = filters.Captions;
                CreativeCommonsBox.IsChecked = filters.CreativeCommons;
                ThreeDBox.IsChecked = filters.ThreeD;
                PaidBox.IsChecked = filters.PaidContent;
            }
            finally
            {
                updatingFilters = false;
            }

            // the server filters video searches only
            var videos = filters.Type == SearchType.Videos;
            FiltersToggle.Visibility = videos ? Visibility.Visible : Visibility.Collapsed;
            FiltersPanel.Visibility = videos && filtersShown ? Visibility.Visible : Visibility.Collapsed;
            FiltersToggle.Content = filtersShown ? "Hide filters" : (filters.IsDefault ? "Show filters" : "Show filters (active)");
        }

        private static void SelectByTag(ComboBox box, string tag)
        {
            foreach (ComboBoxItem item in box.Items)
            {
                if ((string)item.Tag == (tag ?? ""))
                {
                    box.SelectedItem = item;
                    return;
                }
            }

            box.SelectedIndex = 0;
        }

        private static string TagOf(ComboBox box)
        {
            var item = box.SelectedItem as ComboBoxItem;
            return item != null ? (string)item.Tag : "";
        }

        // runs the search again with other filters
        private void SearchWith(SearchFilters filters)
        {
            if (location == null || location.Kind != LocationKind.Search) return;

            Navigate(new BrowseLocation { Kind = LocationKind.Search, Name = location.Name, Filters = filters });
        }

        private void SearchType_Checked(object sender, RoutedEventArgs e)
        {
            if (updatingFilters || location == null || location.Kind != LocationKind.Search) return;

            var type = (SearchType)Enum.Parse(typeof(SearchType), (string)((FrameworkElement)sender).Tag);
            var filters = (location.Filters ?? new SearchFilters()).Clone();
            if (filters.Type == type) return;

            filters.Type = type;
            SearchWith(filters);
        }

        private void FiltersToggle_Click(object sender, RoutedEventArgs e)
        {
            filtersShown = !filtersShown;
            UpdateSearchBar();
        }

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            if (updatingFilters || location == null || location.Kind != LocationKind.Search) return;

            var filters = (location.Filters ?? new SearchFilters()).Clone();
            filters.OrderBy = TagOf(OrderByBox);
            filters.Time = TagOf(TimeBox);
            filters.Duration = TagOf(DurationBox);
            filters.Category = TagOf(CategoryBox);
            filters.HD = HDBox.IsChecked == true;
            filters.Captions = CaptionsBox.IsChecked == true;
            filters.CreativeCommons = CreativeCommonsBox.IsChecked == true;
            filters.ThreeD = ThreeDBox.IsChecked == true;
            filters.PaidContent = PaidBox.IsChecked == true;

            SearchWith(filters);
        }

        private void FiltersReset_Click(object sender, RoutedEventArgs e)
        {
            if (location == null || location.Kind != LocationKind.Search) return;

            var filters = new SearchFilters { Type = (location.Filters ?? new SearchFilters()).Type };
            SearchWith(filters);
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

        private void ApplyLayout(BrowseLayout layout)
        {
            userLayout = layout;

            ListLayoutButton.IsChecked = layout == BrowseLayout.List;
            TilesLayoutButton.IsChecked = layout == BrowseLayout.Tiles;
            GridLayoutButton.IsChecked = layout == BrowseLayout.Grid;

            // inherited by the items panel and the items, which pick their template by it
            UpdatePageChrome();
        }

        private void LayoutButton_Checked(object sender, RoutedEventArgs e)
        {
            var layout = (BrowseLayout)((FrameworkElement)sender).Tag;
            if (layout == userLayout) return;

            ApplyLayout(layout);
            Settings.Default.BrowseLayout = layout.ToString(); // saved when the window closes
        }

        #endregion

        #region Feeds

        private void LoadFeed(string url, BrowseHeader header)
        {
            LoadFeed(url, header, ListKind.Videos, null);
        }

        /// <param name="loaded">called with the feed once it's shown, if not null</param>
        private void LoadFeed(string url, BrowseHeader header, ListKind kind, Action<Feed> loaded)
        {
            ClearPage();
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
                    // another feed was selected while loading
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

        private void ClearPage()
        {
            requests.Cancel();
            items.Clear();
            feedEntries = new List<Entry>();
            listKind = ListKind.Videos;
            nextUrl = null;
            loadingMore = false;
            loadMoreItem = null;
            currentLocalFeed = null;
            SetHeader(null);

            Loading.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Collapsed;
        }

        private void ShowFeed(List<Entry> entries, string next)
        {
            feedEntries = entries ?? new List<Entry>();
            nextUrl = next;

            if (feedEntries.Count == 0)
                items.Add(new BrowseHeader
                {
                    Text = listKind == ListKind.Playlists ? "No playlists."
                        : listKind == ListKind.Channels ? "No channels."
                        : "No videos."
                });

            for (var i = 0; i < feedEntries.Count; i++)
                items.Add(CreateItem(feedEntries[i], i));

            UpdateLoadMore();
            ScrollToTop();
        }

        // the list item of the entry at the index of the feed
        private object CreateItem(Entry entry, int index)
        {
            switch (listKind)
            {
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

        private void ShowLocalFeed(LocalFeed store)
        {
            ClearPage();
            currentLocalFeed = store;

            SetHeader(new BrowseHeader { Text = store.Feed.Title });

            // unfinished downloads are listed above the downloaded videos
            if (store == LocalFeed.Downloads && DownloadManager.Items.Count > 0)
            {
                items.Add(new BrowseSection { Title = "In Progress" });

                foreach (var item in DownloadManager.Items)
                    items.Add(new DownloadItemView(item));

                items.Add(new BrowseSection { Title = "Downloaded" });
            }

            // snapshot, so changes to the store (e.g. history updated by watching) don't change the list
            ShowFeed(new List<Entry>(store.Feed.Entries), null);
        }

        // the text above the results ("Search results for ..."), empty for null
        private void SetHeader(BrowseHeader header)
        {
            HeaderText.Text = header != null ? header.Text : null;
            HeaderBoldText.Text = header != null ? header.BoldText : null;
            HeaderInfoText.Text = null;
        }

        private void ShowError(string message, bool canRetry)
        {
            ErrorText.Text = message;
            ErrorRetry.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Visible;
        }

        private void ErrorRetry_Click(object sender, RoutedEventArgs e)
        {
            if (location == null) return;

            navigatingBack = true; // don't record it again
            try
            {
                Navigate(location);
            }
            finally
            {
                navigatingBack = false;
            }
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
                    // the feed was replaced (new search / feed selected) while loading
                    if (feedEntries != entriesAtRequest) return;

                    loadingMore = false;

                    var index = items.IndexOf(loadMoreItem);
                    if (feed.Entries != null)
                    {
                        foreach (var entry in feed.Entries)
                        {
                            feedEntries.Add(entry);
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

        private void ScrollToTop()
        {
            ResultsScroller.ScrollToTop();
        }

        private void Play(VideoItem item)
        {
            Watch.PlayFromFeed(item.Entry, feedEntries, currentLocalFeed == null ? nextUrl : null);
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

        #region Channel

        // Channel name, avatar and subscribers: loaded once per channel, kept while switching its tabs
        private void ShowChannelHeader(BrowseLocation target)
        {
            FeaturedTabButton.IsChecked = target.Tab == ChannelTab.Featured;
            VideosTabButton.IsChecked = target.Tab == ChannelTab.Videos;
            PlaylistsTabButton.IsChecked = target.Tab == ChannelTab.Playlists;
            UpdateChannelSubscribe();

            if (headerChannelId == target.Name) return;

            headerChannelId = target.Name;
            channelProfile = null;
            ChannelName.Text = string.IsNullOrEmpty(target.Title) ? target.Name : target.Title;
            ChannelSubscribers.Text = null;
            ChannelAvatar.Url = null;

            if (!GDataClient.IsConfigured) return;

            var requestId = profileRequests.Next();
            var channelId = target.Name;

            Async.Run(
                () => GDataClient.GetEntry(GDataClient.UserProfileUrl(channelId)),
                profile =>
                {
                    if (!profileRequests.IsCurrent(requestId)) return;

                    channelProfile = profile;

                    var name = profile.Author != null ? profile.Author.Title : null;
                    if (!string.IsNullOrEmpty(name))
                    {
                        ChannelName.Text = name;
                        if (location != null && location.Name == channelId) location.Title = name;
                        UpdateSubscriptionName(channelId, profile.Author);
                    }

                    var statistics = profile.Statistics;
                    ChannelSubscribers.Text = statistics != null && statistics.SubscriberCountSpecified
                        ? statistics.SubscriberCount.ToString("N0") + (statistics.SubscriberCount == 1 ? " subscriber" : " subscribers")
                        : null;

                    ChannelAvatar.Url = profile.Thumbnail != null ? profile.Thumbnail.Url : null;

                    AddChannelDescription();
                },
                ex =>
                {
                    // the name stays as it was given; loaded again next time the channel is opened
                    if (profileRequests.IsCurrent(requestId)) headerChannelId = null;
                });
        }

        private bool IsShowingChannel(string channelId)
        {
            return location != null && location.Kind == LocationKind.Channel && location.Name == channelId;
        }

        private void UpdateChannelSubscribe()
        {
            if (location != null && location.Kind == LocationKind.Channel)
                ChannelSubscribeButton.IsChecked = LocalFeed.Subscriptions.Contains(location.Name);
        }

        // adds the channel to the Subscriptions feed, or removes it
        private void ChannelSubscribe_Click(object sender, RoutedEventArgs e)
        {
            if (location == null || location.Kind != LocationKind.Channel) return;

            var channelId = location.Name;

            if (!LocalFeed.Subscriptions.Remove(channelId))
            {
                var author = channelProfile != null && channelProfile.Author != null && headerChannelId == channelId
                    ? channelProfile.Author
                    : new Author { DisplayName = ChannelName.Text, UserId = channelId };

                LocalFeed.Subscriptions.Add(new Entry
                {
                    Id = channelId,
                    Title = ChannelName.Text,
                    Author = author,
                    Media = new MediaGroup { VideoId = new YouTubeVideoId { Id = channelId } }
                });
            }
        }

        // a subscription stored with an older or missing name gets the channel's current one
        private static void UpdateSubscriptionName(string channelId, Author author)
        {
            LocalFeed.Subscriptions.Update(channelId, channel =>
            {
                if (channel.Title == author.Title) return false;

                channel.Title = author.Title;
                channel.Author = author;
                return true;
            });
        }

        private void ChannelTab_Checked(object sender, RoutedEventArgs e)
        {
            SelectChannelTab((ChannelTab)Enum.Parse(typeof(ChannelTab), (string)((FrameworkElement)sender).Tag));
        }

        private class FeaturedContent
        {
            public Feed Uploads;
            public Feed Playlists; // null if they couldn't be loaded
        }

        // Featured tab: the channel description, its latest uploads and its first playlists
        private void LoadFeatured(string channelId)
        {
            ClearPage();

            if (!GDataClient.IsConfigured)
            {
                ShowError("The instance URL is not set. Please set it in Settings.", false);
                return;
            }

            var requestId = requests.Next();
            Loading.Visibility = Visibility.Visible;

            Async.Run(
                () =>
                {
                    var content = new FeaturedContent
                    {
                        Uploads = GDataClient.GetFeed(GDataClient.UserUploadsUrl(channelId, FeaturedCount))
                    };

                    // the uploads are the main part: the page is still shown without the playlists
                    try
                    {
                        content.Playlists = GDataClient.GetFeed(GDataClient.UserPlaylistsUrl(channelId, FeaturedCount));
                    }
                    catch (Exception)
                    {
                    }

                    return content;
                },
                content =>
                {
                    if (!requests.IsCurrent(requestId)) return;

                    Loading.Visibility = Visibility.Collapsed;
                    ShowFeatured(content);
                },
                ex =>
                {
                    if (!requests.IsCurrent(requestId)) return;

                    Loading.Visibility = Visibility.Collapsed;
                    ShowError("Error: " + ex.Message, true);
                });
        }

        private void ShowFeatured(FeaturedContent content)
        {
            feedEntries = content.Uploads.Entries ?? new List<Entry>(); // the queue when one of them is played
            nextUrl = null;

            var playlists = content.Playlists != null && content.Playlists.Entries != null
                ? content.Playlists.Entries
                : new List<Entry>();

            if (feedEntries.Count > 0)
            {
                items.Add(new BrowseSection { Title = "Recent uploads", LinkText = "See all videos", LinkTab = ChannelTab.Videos.ToString() });

                foreach (var entry in feedEntries)
                    items.Add(new VideoItem(entry));
            }

            if (playlists.Count > 0)
            {
                items.Add(new BrowseSection { Title = "Playlists", LinkText = "See all playlists", LinkTab = ChannelTab.Playlists.ToString() });

                foreach (var entry in playlists)
                    items.Add(new PlaylistItem(entry));
            }

            if (feedEntries.Count == 0 && playlists.Count == 0)
                items.Add(new BrowseHeader { Text = "This channel has no videos." });

            AddChannelDescription(); // at the top, if the profile is already loaded
            ScrollToTop();
        }

        // The description at the top of the Featured tab, once both the tab and the profile are loaded
        private void AddChannelDescription()
        {
            if (channelProfile == null || !IsShowingChannel(headerChannelId) || location.Tab != ChannelTab.Featured) return;
            if (items.Count == 0 || items[0] is BrowseText) return; // not shown yet, or already there

            var description = (channelProfile.Content ?? "").Trim();
            if (description.Length > 0)
                items.Insert(0, new BrowseText { Text = description });
        }

        #endregion

        #region Playlist

        // the playlist's title and number of videos, once its feed is loaded
        private void ShowPlaylistInfo(Feed feed)
        {
            playlistFeed = feed;

            if (!string.IsNullOrEmpty(feed.Title))
            {
                HeaderBoldText.Text = feed.Title;
                location.Title = feed.Title;
            }

            if (feed.CountHintSpecified)
                HeaderInfoText.Text = "  " + PlaylistItem.FormatVideoCount(feed.CountHint);
        }

        private void UpdatePlaylistSave()
        {
            if (location != null && location.Kind == LocationKind.Playlist)
                PlaylistSaveButton.IsChecked = LocalFeed.Playlists.Contains(location.Name);
        }

        // plays the playlist from the start, as the queue
        private void PlaylistPlayAll_Click(object sender, RoutedEventArgs e)
        {
            if (location == null || location.Kind != LocationKind.Playlist || feedEntries.Count == 0) return;

            Watch.PlayFromFeed(feedEntries[0], feedEntries, nextUrl, true);
        }

        // adds the playlist to the guide, or removes it
        private void PlaylistSave_Click(object sender, RoutedEventArgs e)
        {
            if (location == null || location.Kind != LocationKind.Playlist) return;

            var playlistId = location.Name;

            if (!LocalFeed.Playlists.Remove(playlistId))
            {
                LocalFeed.Playlists.Add(new Entry
                {
                    Id = playlistId,
                    PlaylistId = playlistId,
                    Title = string.IsNullOrEmpty(location.Title) ? playlistId : location.Title,
                    Author = playlistFeed != null ? playlistFeed.Author : null,
                    Media = new MediaGroup { VideoId = new YouTubeVideoId { Id = playlistId } }
                });
            }
        }

        #endregion

        #region Guide

        private void Guide_Click(object sender, RoutedEventArgs e)
        {
            var button = (GuideButton)sender;

            if (button.Parent == PlaylistsList)
                OpenPlaylist(button.FeedName, ((Entry)button.Tag).Title);
            else if (button.Parent == SubscriptionsList)
                OpenChannel(button.FeedName, ((Entry)button.Tag).Title);
            else
                SelectFeed(button.FeedName);
        }

        private IEnumerable<GuideButton> GuideButtons()
        {
            foreach (var panel in new[] { (Panel)((FrameworkElement)SubscriptionsSection.Parent), PlaylistsList, SubscriptionsList })
            {
                foreach (var child in panel.Children)
                {
                    var button = child as GuideButton;
                    if (button != null) yield return button;
                }
            }
        }

        private void SetGuideSelection(string feedName)
        {
            foreach (var button in GuideButtons())
                button.IsChecked = feedName != null && button.FeedName == feedName;
        }

        // Saved playlists or subscribed channels, listed in a guide section that's hidden while there are none
        private void RenderGuideList(LocalFeed store, Panel list, FrameworkElement section, string icon, LocationKind kind)
        {
            var entries = new List<Entry>(store.Feed.Entries);
            entries.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));

            list.Children.Clear();

            foreach (var entry in entries)
            {
                var button = new GuideButton
                {
                    FeedName = entry.VideoId,
                    Content = entry.Title,
                    ToolTip = entry.Title,
                    Tag = entry,
                    Icon = Icons.Get(icon),
                    CheckedIcon = Icons.Get(icon + "_Selected"),
                };
                button.Click += Guide_Click;

                if (location != null && location.Kind == kind && location.Name == entry.VideoId)
                    button.IsChecked = true;

                list.Children.Add(button);
            }

            section.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RenderSubscriptions()
        {
            RenderGuideList(LocalFeed.Subscriptions, SubscriptionsList, SubscriptionsSection, "FeedChannel", LocationKind.Channel);
        }

        private void RenderPlaylists()
        {
            RenderGuideList(LocalFeed.Playlists, PlaylistsList, PlaylistsSection, "FeedPlaylist", LocationKind.Playlist);
        }

        #endregion
    }
}
