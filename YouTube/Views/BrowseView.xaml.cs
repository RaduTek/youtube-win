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
    /// Browse page: guide (feeds, local feeds, subscriptions) and the video list of the selected feed or search
    /// </summary>
    public partial class BrowseView : UserControl
    {
        private enum LocationKind { Feed, Search, Channel }

        // A feed (standard or local, by guide name), a search or a channel, for the back history
        private class BrowseLocation
        {
            public LocationKind Kind;
            public string Name; // feed name, search query or channel id
            public string Title; // channel name

            public override bool Equals(object obj)
            {
                var other = obj as BrowseLocation;
                return other != null && other.Kind == Kind && other.Name == Name;
            }

            public override int GetHashCode()
            {
                return (Name ?? "").GetHashCode() ^ Kind.GetHashCode();
            }
        }

        private readonly NavigationHistory<BrowseLocation> history = new NavigationHistory<BrowseLocation>();
        private bool navigatingBack;
        private BrowseLocation location; // shown now, for Retry

        private readonly RequestCounter requests = new RequestCounter();
        private readonly ObservableCollection<object> items = new ObservableCollection<object>();
        private List<Entry> feedEntries = new List<Entry>(); // entries of the shown feed, become the queue on play
        private string nextUrl;
        private bool loadingMore;
        private LoadMoreItem loadMoreItem;
        private LocalFeed currentLocalFeed; // local feed being shown, null for online feeds

        public BrowseView()
        {
            InitializeComponent();

            Results.ItemsSource = items;
            ApplyLayout(LoadLayout());

            history.Changed += delegate { if (HistoryChanged != null) HistoryChanged(this, EventArgs.Empty); };
            PlaybackQueue.Changed += delegate { RefreshItems(); };
            DownloadManager.Changed += DownloadManager_Changed;
            LocalFeed.Subscriptions.Changed += delegate { RenderSubscriptions(); };

            CommandBindings.Add(new CommandBinding(VideoCommands.Play, (s, e) => Play((VideoItem)e.Parameter)));
            CommandBindings.Add(new CommandBinding(VideoCommands.ToggleQueue, (s, e) => Watch.ToggleQueued(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.Download, (s, e) => DownloadManager.Enqueue(((VideoItem)e.Parameter).Entry, false)));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannel, (s, e) => OpenChannel(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.LoadMore, (s, e) => LoadMore()));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadCancel, (s, e) => DownloadManager.Cancel(((DownloadItemView)e.Parameter).VideoId)));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadRetry, (s, e) => DownloadManager.Retry(((DownloadItemView)e.Parameter).VideoId)));
            CommandBindings.Add(new CommandBinding(VideoCommands.DownloadDismiss, (s, e) => DownloadManager.Dismiss(((DownloadItemView)e.Parameter).VideoId)));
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
            RenderSubscriptions();
            SelectFeed("most_popular");
        }

        public void Search(string query)
        {
            MainWindow.Instance.ShowBrowse();
            MainWindow.Instance.SetSearchText(query);

            Navigate(new BrowseLocation { Kind = LocationKind.Search, Name = query });
        }

        public void ShowDownloads()
        {
            MainWindow.Instance.ShowBrowse();
            SelectFeed("internal_downloads");
        }

        /// <summary>
        /// Uploads of the channel of a video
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
            Navigate(new BrowseLocation { Kind = LocationKind.Channel, Name = channelId, Title = title });
        }

        private void SelectFeed(string feedName)
        {
            Navigate(new BrowseLocation { Kind = LocationKind.Feed, Name = feedName });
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

            switch (target.Kind)
            {
                case LocationKind.Search:
                    SetGuideSelection(null);
                    MainWindow.Instance.SetSearchText(target.Name);
                    LoadFeed(GDataClient.SearchUrl(target.Name), new BrowseHeader { Text = "Search results for ", BoldText = target.Name });
                    break;

                case LocationKind.Channel:
                    SetGuideSelection(target.Name);
                    LoadFeed(GDataClient.UserUploadsUrl(target.Name), new BrowseHeader { Text = "Videos by ", BoldText = target.Title });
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

        #endregion

        #region Layout

        private static BrowseLayout LoadLayout()
        {
            try
            {
                return (BrowseLayout)Enum.Parse(typeof(BrowseLayout), Settings.Default.BrowseLayout ?? "", true);
            }
            catch (ArgumentException)
            {
                return BrowseLayout.List;
            }
        }

        private void ApplyLayout(BrowseLayout layout)
        {
            // inherited by the items panel and the items, which pick their template by it
            BrowseItemsPanel.SetLayout(Results, layout);

            ListLayoutButton.IsChecked = layout == BrowseLayout.List;
            TilesLayoutButton.IsChecked = layout == BrowseLayout.Tiles;
            GridLayoutButton.IsChecked = layout == BrowseLayout.Grid;
        }

        private void LayoutButton_Checked(object sender, RoutedEventArgs e)
        {
            var layout = (BrowseLayout)((FrameworkElement)sender).Tag;
            if (layout == BrowseItemsPanel.GetLayout(Results)) return;

            ApplyLayout(layout);
            Settings.Default.BrowseLayout = layout.ToString(); // saved when the window closes
        }

        #endregion

        #region Feeds

        private void LoadFeed(string url, BrowseHeader header)
        {
            ClearPage();
            SetHeader(header);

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
                items.Add(new BrowseHeader { Text = "No videos." });

            foreach (var entry in feedEntries)
                items.Add(new VideoItem(entry));

            UpdateLoadMore();
            ScrollToTop();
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
                            items.Insert(index++, new VideoItem(entry));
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

        #region Guide

        private void Guide_Click(object sender, RoutedEventArgs e)
        {
            var button = (GuideButton)sender;

            if (button.Tag is Entry)
            {
                var channel = (Entry)button.Tag;
                OpenChannel(button.FeedName, channel.Title);
            }
            else
            {
                SelectFeed(button.FeedName);
            }
        }

        private IEnumerable<GuideButton> GuideButtons()
        {
            foreach (var panel in new[] { (Panel)((FrameworkElement)SubscriptionsSection.Parent), SubscriptionsList })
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

        // Subscribed channels, listed in the guide; the section is hidden while there are none
        private void RenderSubscriptions()
        {
            var channels = new List<Entry>(LocalFeed.Subscriptions.Feed.Entries);
            channels.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));

            SubscriptionsList.Children.Clear();

            foreach (var channel in channels)
            {
                var button = new GuideButton
                {
                    FeedName = channel.VideoId,
                    Content = channel.Title,
                    ToolTip = channel.Title,
                    Tag = channel,
                    Icon = Icons.Get("FeedChannel"),
                    CheckedIcon = Icons.Get("FeedChannel_Selected"),
                };
                button.Click += Guide_Click;

                if (location != null && location.Kind == LocationKind.Channel && location.Name == channel.VideoId)
                    button.IsChecked = true;

                SubscriptionsList.Children.Add(button);
            }

            SubscriptionsSection.Visibility = channels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion
    }
}
