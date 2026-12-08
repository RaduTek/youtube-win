using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using YouTube.Api;
using YouTube.Controls;
using YouTube.Data;

namespace YouTube.Views
{
    /// <summary>
    /// A page of the music mode with tabs (search results by kind, the lists of an artist). Built in code: the tabs
    /// are the same kind of list with a feed each. A tab is loaded when first selected and kept, with its scroll position.
    /// </summary>
    public abstract class MusicTabsPage : BrowsePage
    {
        private class Tab
        {
            public string Title;
            public string Url;
            public BrowseLayout? Layout; // a layout of its own, null for the user's choice
            public ResultsView List;
        }

        private readonly List<Tab> tabs = new List<Tab>();
        private readonly Grid body = new Grid();
        private readonly DockPanel barContent = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
        private bool updating;
        private int selected = -1;

        protected MusicTabsPage()
        {
            var bar = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("SectionBorderBrush"),
                Background = (System.Windows.Media.Brush)Application.Current.FindResource("ChannelHeaderBrush"),
                SnapsToDevicePixels = true,
                Child = barContent
            };

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            root.Children.Add(body);
            Content = root;
        }

        /// <summary>
        /// The left part of the bar (artist name and picture); the tabs are on the right, or at the left without it
        /// </summary>
        protected void SetBarHeader(UIElement header)
        {
            DockPanel.SetDock(header, Dock.Left);
            barContent.Children.Insert(0, header);
        }

        protected void AddTab(string title, string url, BrowseLayout? layout)
        {
            tabs.Add(new Tab { Title = title, Url = url, Layout = layout });
        }

        /// <summary>
        /// Shows the tabs added; the first one is selected
        /// </summary>
        protected void StartTabs(bool tabsOnRight)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (tabsOnRight)
            {
                DockPanel.SetDock(buttons, Dock.Right);
                buttons.Margin = new Thickness(12, 0, 0, 0);
            }

            var style = (Style)Application.Current.FindResource("TextSegmentButton");

            for (var i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i];
                var index = i;

                tab.List = new ResultsView { Visibility = Visibility.Collapsed };
                if (tab.Layout.HasValue) tab.List.SetFixedLayout(tab.Layout.Value);
                body.Children.Add(tab.List);

                var button = new SegmentButton
                {
                    Style = style,
                    Content = tab.Title,
                    CornerRadius = new CornerRadius(i == 0 ? 3 : 0, i == tabs.Count - 1 ? 3 : 0, i == tabs.Count - 1 ? 3 : 0, i == 0 ? 3 : 0),
                    Margin = new Thickness(i == 0 ? 0 : -1, 0, 0, 0)
                };
                button.Checked += delegate { if (!updating) SelectTab(index); };
                buttons.Children.Add(button);
            }

            barContent.Children.Add(buttons);
            SelectTab(0);
        }

        private void SelectTab(int index)
        {
            if (index == selected) return;
            selected = index;

            var bar = (Panel)barContent.Children[barContent.Children.Count - 1];

            updating = true;
            for (var i = 0; i < tabs.Count; i++)
            {
                ((SegmentButton)bar.Children[i]).IsChecked = i == index;
                tabs[i].List.Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            }
            updating = false;

            // the first time only: a tab that was loaded stays as it is
            var current = tabs[index];
            current.List.Start(() => current.List.LoadFeed(current.Url, null, ListKind.Mixed, null));
        }
    }

    /// <summary>
    /// Search of the music mode: songs, videos, artists, albums and playlists
    /// </summary>
    public class MusicSearchPage : MusicTabsPage
    {
        private readonly string query;

        public MusicSearchPage(string query)
        {
            this.query = query;

            AddTab("Songs", GDataClient.MusicSearchUrl("songs", query), null);
            AddTab("Videos", GDataClient.MusicSearchUrl("videos", query), null);
            AddTab("Artists", GDataClient.MusicSearchUrl("artists", query), null);
            AddTab("Albums", GDataClient.MusicSearchUrl("albums", query), null);
            AddTab("Playlists", GDataClient.MusicSearchUrl("playlists", query), null);
            StartTabs(false);
        }

        public override string LocationKey
        {
            get { return "music-search:" + query; }
        }
    }

    /// <summary>
    /// An artist: the name and picture, and the lists of songs, albums, singles, videos, playlists and related artists
    /// </summary>
    public class ArtistPage : MusicTabsPage
    {
        private readonly string artistId;
        private readonly TextBlock nameText = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x22, 0x22, 0x22)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        private readonly TextBlock subscribersText = new TextBlock { Margin = new Thickness(0, 1, 0, 0) };
        private readonly Thumbnail avatar = new Thumbnail { DecodeWidth = 96 };
        private readonly RequestCounter profileRequests = new RequestCounter();

        public ArtistPage(string artistId, string title)
        {
            this.artistId = artistId;

            nameText.Text = string.IsNullOrEmpty(title) ? artistId : title;
            subscribersText.Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("TextSecondaryBrush");

            // the round picture of an artist
            var avatarBox = new Grid
            {
                Width = 44,
                Height = 44,
                Background = System.Windows.Media.Brushes.LightGray,
                ClipToBounds = true,
                OpacityMask = (System.Windows.Media.Brush)Application.Current.FindResource("RoundMask"),
                Margin = new Thickness(0, 0, 10, 0)
            };
            avatarBox.Children.Add(avatar);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(nameText);
            text.Children.Add(subscribersText);

            var header = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(avatarBox, Dock.Left);
            header.Children.Add(avatarBox);
            header.Children.Add(text);
            SetBarHeader(header);

            AddTab("Songs", GDataClient.MusicArtistFeedUrl(artistId, "songs"), null);
            AddTab("Albums", GDataClient.MusicArtistFeedUrl(artistId, "albums"), null);
            AddTab("Singles", GDataClient.MusicArtistFeedUrl(artistId, "singles"), null);
            AddTab("Videos", GDataClient.MusicArtistFeedUrl(artistId, "videos"), null);
            AddTab("Playlists", GDataClient.MusicArtistFeedUrl(artistId, "playlists"), null);
            AddTab("Related", GDataClient.MusicArtistFeedUrl(artistId, "related"), null);
            StartTabs(true);

            LoadProfile();
        }

        public override string LocationKey
        {
            get { return "artist:" + artistId; }
        }

        // the name, picture and number of subscribers, loaded once for the page
        private void LoadProfile()
        {
            if (!GDataClient.IsConfigured) return;

            var requestId = profileRequests.Next();

            Async.Run(
                () => GDataClient.GetEntry(GDataClient.MusicArtistUrl(artistId)),
                profile =>
                {
                    if (!profileRequests.IsCurrent(requestId)) return;

                    if (!string.IsNullOrEmpty(profile.Title)) nameText.Text = profile.Title;

                    var statistics = profile.Statistics;
                    if (statistics != null && statistics.SubscriberCount > 0)
                    {
                        subscribersText.Text = statistics.SubscriberCount.ToString("N0") +
                            (statistics.SubscriberCount == 1 ? " subscriber" : " subscribers");
                    }

                    avatar.Url = profile.GetThumbnailUrl(226);
                },
                ex =>
                {
                    // the name stays as it was given
                });
        }
    }

    /// <summary>
    /// An album or a playlist of the music API: its songs, numbered, with Play all
    /// </summary>
    public class MusicListPage : BrowsePage
    {
        private readonly string feedUrl;
        private readonly string title;
        private readonly ResultsView list = new ResultsView();

        public MusicListPage(string feedUrl, string title)
        {
            this.feedUrl = feedUrl;
            this.title = title;

            var playAll = new ActionButton
            {
                Text = "Play all",
                Icon = Themes.Icons.Get("ButtonPlay"),
                HoverIcon = Themes.Icons.Get("ButtonPlay_Hover")
            };
            playAll.Click += PlayAll_Click;
            list.Actions = playAll;

            list.SetFixedLayout(BrowseLayout.Playlist);
            Content = list;
            list.Start(Load);
        }

        public override string LocationKey
        {
            get { return "music-list:" + feedUrl; }
        }

        private void Load()
        {
            list.LoadFeed(feedUrl, new BrowseHeader { BoldText = title }, ListKind.NumberedVideos, ShowInfo);
        }

        // "Daft Punk • Album • 1997 • 3 hours, 2 minutes", once the feed is loaded
        private void ShowInfo(Feed feed)
        {
            if (!string.IsNullOrEmpty(feed.Title)) list.HeaderBold = feed.Title;

            var parts = new List<string>();
            if (feed.Author != null && !string.IsNullOrEmpty(feed.Author.Title)) parts.Add(feed.Author.Title);
            if (!string.IsNullOrEmpty(feed.AlbumType)) parts.Add(feed.AlbumType);
            if (!string.IsNullOrEmpty(feed.Year)) parts.Add(feed.Year);
            if (!string.IsNullOrEmpty(feed.TotalDuration)) parts.Add(feed.TotalDuration);

            if (parts.Count > 0) list.HeaderInfo = "  " + string.Join(" • ", parts.ToArray());
        }

        // plays the list from the start, as the queue
        private void PlayAll_Click(object sender, RoutedEventArgs e)
        {
            var entries = list.FeedEntries;
            if (entries.Count == 0) return;

            Watch.PlayFromFeed(entries[0], entries, list.NextUrl, true);
        }
    }
}
