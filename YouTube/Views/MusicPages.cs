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
            public ListKind Kind = ListKind.Mixed;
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
            AddTab(title, url, layout, ListKind.Mixed);
        }

        protected void AddTab(string title, string url, BrowseLayout? layout, ListKind kind)
        {
            tabs.Add(new Tab { Title = title, Url = url, Layout = layout, Kind = kind });
        }

        /// <summary>
        /// Shows the tabs added; the first one is selected
        /// </summary>
        protected void StartTabs(bool tabsOnRight)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (tabsOnRight)
            {
                // (the last child of the bar fills it, so the dock side alone doesn't move the tabs)
                DockPanel.SetDock(buttons, Dock.Right);
                buttons.HorizontalAlignment = HorizontalAlignment.Right;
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
            current.List.Start(() => current.List.LoadFeed(current.Url, null, current.Kind, null));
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

            // the channels of the video API (the playlists of a channel can be saved as music playlists)
            AddTab("Channels", GDataClient.SearchUrl(query, new SearchFilters { Type = SearchType.Channels }), null, ListKind.Channels);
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
        private readonly ActionButton followButton = new ActionButton
        {
            Text = "Subscribe",
            CheckedText = "Subscribed",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            ToolTip = "Show this artist in the guide"
        };

        public ArtistPage(string artistId, string title)
        {
            this.artistId = artistId;

            followButton.Icon = Themes.Icons.Get("ButtonSubscribe");
            followButton.HoverIcon = Themes.Icons.Get("ButtonSubscribe_Hover");
            followButton.CheckedIcon = Themes.Icons.Get("ButtonSubscribe_Selected");
            followButton.Click += Follow_Click;

            // listened to while shown only (see ResultsView)
            Loaded += delegate
            {
                LocalFeed.Artists.Changed += Artists_Changed;
                UpdateFollow();
            };
            Unloaded += delegate { LocalFeed.Artists.Changed -= Artists_Changed; };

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
            DockPanel.SetDock(followButton, Dock.Right);
            header.Children.Add(avatarBox);
            header.Children.Add(followButton);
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

        public override string GuideKey
        {
            get { return artistId; }
        }

        private void Artists_Changed(object sender, EventArgs e)
        {
            UpdateFollow();
        }

        private void UpdateFollow()
        {
            followButton.IsChecked = LocalFeed.Artists.Contains(artistId);
        }

        // adds the artist to the Artists list of the guide, or removes it
        private void Follow_Click(object sender, RoutedEventArgs e)
        {
            if (LocalFeed.Artists.Remove(artistId)) return;

            LocalFeed.Artists.Add(new Entry
            {
                Id = artistId,
                Title = nameText.Text,
                Author = new Author { DisplayName = nameText.Text, UserId = artistId },
                Media = new MediaGroup { VideoId = new YouTubeVideoId { Id = artistId } }
            });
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

                    if (!string.IsNullOrEmpty(profile.Title))
                    {
                        nameText.Text = profile.Title;

                        // a followed artist stored with another name gets the current one
                        LocalFeed.Artists.Update(artistId, artist =>
                        {
                            if (artist.Title == profile.Title) return false;

                            artist.Title = profile.Title;
                            return true;
                        });
                    }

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
        private string title;
        private readonly ResultsView list = new ResultsView();
        private readonly ActionButton saveButton;
        private readonly LocalFeed store;

        public MusicListPage(string feedUrl, string title, bool album)
        {
            this.feedUrl = feedUrl;
            this.title = title;
            store = album ? LocalFeed.Albums : LocalFeed.MusicPlaylists; // saved in the list of its own kind

            var playAll = new ActionButton
            {
                Text = "Play all",
                Icon = Themes.Icons.Get("ButtonPlay"),
                HoverIcon = Themes.Icons.Get("ButtonPlay_Hover")
            };
            playAll.Click += PlayAll_Click;

            saveButton = new ActionButton
            {
                Text = "Save",
                CheckedText = "Saved",
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Show this in the guide",
                Icon = Themes.Icons.Get("ButtonAdd"),
                HoverIcon = Themes.Icons.Get("ButtonAdd_Hover"),
                CheckedIcon = Themes.Icons.Get("ButtonAdd_Selected")
            };
            saveButton.Click += Save_Click;

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(playAll);
            actions.Children.Add(saveButton);
            list.Actions = actions;

            // listened to while shown only (see ResultsView)
            Loaded += delegate
            {
                store.Changed += Store_Changed;
                UpdateSave();
            };
            Unloaded += delegate { store.Changed -= Store_Changed; };

            list.SetFixedLayout(BrowseLayout.Playlist);
            Content = list;
            list.Start(Load);
        }

        public override string LocationKey
        {
            get { return "music-list:" + feedUrl; }
        }

        public override string GuideKey
        {
            get { return feedUrl; }
        }

        private void Store_Changed(object sender, EventArgs e)
        {
            UpdateSave();
        }

        private void UpdateSave()
        {
            saveButton.IsChecked = store.Contains(feedUrl);
        }

        // adds the album or playlist to its list of the guide (Albums, Music Playlists), or removes it; it is kept by the address of its feed
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (store.Remove(feedUrl)) return;

            store.Add(new Entry
            {
                Id = feedUrl,
                Title = string.IsNullOrEmpty(title) ? feedUrl : title,
                FeedLinks = new List<FeedLink> { new FeedLink { Href = feedUrl } },
                Media = new MediaGroup { VideoId = new YouTubeVideoId { Id = feedUrl } }
            });
        }

        private void Load()
        {
            list.LoadFeed(feedUrl, new BrowseHeader { BoldText = title }, ListKind.NumberedVideos, ShowInfo);
        }

        // "Daft Punk • Album • 1997 • 3 hours, 2 minutes", once the feed is loaded
        private void ShowInfo(Feed feed)
        {
            if (!string.IsNullOrEmpty(feed.Title))
            {
                list.HeaderBold = feed.Title;
                title = feed.Title;
            }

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
