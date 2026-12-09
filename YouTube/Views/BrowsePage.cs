using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using YouTube.Api;
using YouTube.Data;

namespace YouTube.Views
{
    /// <summary>
    /// A page of the browse frame: a feed, a search, a channel or a playlist. The frame keeps the pages it left,
    /// so going back shows them as they were (loaded, scrolled), without loading anything.
    /// </summary>
    public abstract class BrowsePage : Page
    {
        protected BrowsePage()
        {
            ShowsNavigationUI = false;

            // a frame doesn't pass the window's font on to its pages
            FontFamily = MainWindow.Instance.FontFamily;
            FontSize = MainWindow.Instance.FontSize;

            // nor its resources: the light scroll bar the window uses for everything
            Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)Application.Current.FindResource("LightScrollBar")));
            Background = (System.Windows.Media.Brush)Application.Current.FindResource("BrowseBackgroundBrush");

            // opening another page; the items raise these, wherever in the page they are
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannel,
                (s, e) => MainWindow.Instance.OpenChannel(((VideoItem)e.Parameter).Entry)));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenAlbum,
                (s, e) => { var item = (VideoItem)e.Parameter; MainWindow.Instance.OpenMusicList(item.AlbumUrl, item.AlbumTitle, true); }));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenPlaylist, (s, e) =>
            {
                var playlist = (PlaylistItem)e.Parameter;

                // an album or a playlist of the music API is a list of songs, loaded from its own feed
                if (playlist.IsMusic)
                    MainWindow.Instance.OpenMusicList(playlist.Entry.GetContentFeedUrl(), playlist.Title, playlist.Entry.MusicKind == "music.album");
                else if (MainWindow.Instance.IsMusicMode)
                    // a playlist of a channel, in the music mode: its tracks come from the music API (artist and album of
                    // each), and it is saved with the music playlists
                    MainWindow.Instance.OpenMusicList(GDataClient.MusicPlaylistUrl(playlist.PlaylistId), playlist.Title, false);
                else
                    MainWindow.Instance.OpenPlaylist(playlist.PlaylistId, playlist.Title);
            }));
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannelItem, (s, e) =>
            {
                var channel = (ChannelItem)e.Parameter;

                if (channel.IsMusic)
                    MainWindow.Instance.OpenArtist(channel.ChannelId, channel.Title);
                else
                    MainWindow.Instance.OpenChannel(channel.ChannelId, channel.Title);
            }));
        }

        /// <summary>
        /// Identifies what the page shows: opening the page shown now again does nothing
        /// </summary>
        public abstract string LocationKey { get; }

        /// <summary>
        /// The guide item to mark (feed name, channel id or playlist id), null for none
        /// </summary>
        public virtual string GuideKey
        {
            get { return null; }
        }

        /// <summary>
        /// True for a standard feed (the home, charts, most popular...): switching the mode moves on to the other mode's
        /// home from it, and stays on any other page
        /// </summary>
        public virtual bool IsStandardFeed
        {
            get { return false; }
        }

        /// <summary>
        /// Frees what the page holds (loaded items, running loads), for a page that is left for good
        /// </summary>
        public void Release()
        {
            ReleaseLists(this);
        }

        private static void ReleaseLists(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent))
            {
                var list = child as ResultsView;
                if (list != null)
                    list.Release();
                else if (child is DependencyObject)
                    ReleaseLists((DependencyObject)child);
            }
        }

        protected static WatchView Watch
        {
            get { return MainWindow.Instance.Watch; }
        }
    }

    /// <summary>
    /// A standard feed (by its guide name), or one of the local feeds (history, favorites, downloads)
    /// </summary>
    public class FeedPage : BrowsePage
    {
        private readonly string name;
        private readonly ResultsView results = new ResultsView();
        private LocalFeed local;
        private int shownCount;
        private bool shownMusic; // the mode of the local feed listed
        private bool shown;
        private readonly string musicFeed;

        // The region of the charts: chosen on any of them, kept for all (empty: the server's default)
        private static string musicRegion = "";
        private string loadedRegion = "";
        private ComboBox regionBox;
        private bool updatingRegion;

        // regions the charts are offered for
        private static readonly string[] RegionCodes =
        {
            "AR", "AU", "AT", "BE", "BR", "CA", "CL", "CO", "CZ", "DK", "EG", "FI", "FR", "DE", "GH", "GR", "HK", "HU", "IN",
            "ID", "IE", "IL", "IT", "JP", "JO", "KE", "MY", "MX", "MA", "NL", "NZ", "NG", "NO", "PE", "PH", "PL", "PT", "RO",
            "RU", "SA", "SN", "SG", "ZA", "KR", "ES", "SE", "CH", "TW", "TZ", "TR", "UG", "UA", "AE", "GB", "US", "ZW"
        };

        // the charts depend on the region, the home page doesn't
        private static bool IsRegional(string musicFeed)
        {
            switch (musicFeed)
            {
                case "charts":
                case "top_artists":
                case "top_videos":
                case "top_100_videos":
                case "top_live":
                case "trending":
                    return true;
                default:
                    return false;
            }
        }

        public FeedPage(string name)
        {
            this.name = name;

            switch (name)
            {
                case "internal_history":
                    local = LocalFeed.History;
                    break;
                case "internal_favorites":
                    local = LocalFeed.Favorites;
                    break;
                case "internal_downloads":
                    local = LocalFeed.Downloads;
                    break;
            }

            // the feeds of the music mode: music:home, music:charts, ...
            if (name.StartsWith("music:", StringComparison.Ordinal))
            {
                musicFeed = name.Substring(6);

                // the charts of songs are lists of numbered songs
                if (musicFeed == "top_videos" || musicFeed == "top_100_videos" || musicFeed == "top_live" || musicFeed == "trending")
                    results.SetFixedLayout(BrowseLayout.Playlist);
            }

            if (musicFeed != null && IsRegional(musicFeed))
            {
                loadedRegion = musicRegion;
                Content = CreateRegionLayout();
            }
            else
            {
                Content = results;
            }

            results.Start(Load);

            // a local feed is a snapshot: when coming back to it, it's listed again if it changed meanwhile
            Loaded += delegate
            {
                if (local != null) MainWindow.Instance.MusicModeChanged += MusicModeChanged;

                // the region was changed on another page of charts meanwhile
                if (regionBox != null && loadedRegion != musicRegion)
                {
                    ShowRegion();
                    loadedRegion = musicRegion;
                    results.Reload();
                }

                if (local != null && shown && (MainWindow.Instance.IsMusicMode != shownMusic ||
                    local.GetEntries(shownMusic).Count != shownCount))
                    results.Reload();

                shown = true;
            };
            Unloaded += delegate { MainWindow.Instance.MusicModeChanged -= MusicModeChanged; };
        }

        // a local feed shows what was stored in the mode: the other mode's entries are listed now
        private void MusicModeChanged(object sender, EventArgs e)
        {
            if (local != null) results.Reload();
        }

        // the list with the region picker in a bar above it
        private UIElement CreateRegionLayout()
        {
            var label = new TextBlock { Text = "Region", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            label.Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("TextSecondaryBrush");

            regionBox = new ComboBox { Width = 180, VerticalAlignment = VerticalAlignment.Center };
            regionBox.Items.Add(new ComboBoxItem { Content = "Default", Tag = "" });

            var regions = new List<KeyValuePair<string, string>>();
            foreach (var code in RegionCodes)
            {
                try
                {
                    regions.Add(new KeyValuePair<string, string>(new RegionInfo(code).EnglishName, code));
                }
                catch (ArgumentException)
                {
                    // not known to this system
                }
            }
            regions.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.CurrentCulture));

            foreach (var region in regions)
                regionBox.Items.Add(new ComboBoxItem { Content = region.Key, Tag = region.Value });

            ShowRegion();
            regionBox.SelectionChanged += RegionBox_SelectionChanged;

            var bar = new DockPanel { Margin = new Thickness(12, 6, 12, 6), LastChildFill = false };
            DockPanel.SetDock(regionBox, Dock.Right);
            DockPanel.SetDock(label, Dock.Right);
            bar.Children.Add(regionBox);
            bar.Children.Add(label);

            var border = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = (System.Windows.Media.Brush)Application.Current.FindResource("SectionBorderBrush"),
                Background = (System.Windows.Media.Brush)Application.Current.FindResource("ChannelHeaderBrush"),
                SnapsToDevicePixels = true,
                Child = bar
            };

            var root = new DockPanel();
            DockPanel.SetDock(border, Dock.Top);
            root.Children.Add(border);
            root.Children.Add(results);
            return root;
        }

        // selects the region in use in the picker
        private void ShowRegion()
        {
            updatingRegion = true;
            regionBox.SelectedIndex = 0;

            foreach (ComboBoxItem item in regionBox.Items)
            {
                if ((string)item.Tag == musicRegion) regionBox.SelectedItem = item;
            }
            updatingRegion = false;
        }

        private void RegionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (updatingRegion) return;

            var item = regionBox.SelectedItem as ComboBoxItem;
            if (item == null) return;

            musicRegion = (string)item.Tag;
            loadedRegion = musicRegion;
            results.Reload();
        }

        public override string LocationKey
        {
            get { return "feed:" + name; }
        }

        public override string GuideKey
        {
            get { return name; }
        }

        // the local feeds (history, favorites, downloads) are not
        public override bool IsStandardFeed
        {
            get { return local == null; }
        }

        private void Load()
        {
            if (local != null)
            {
                shownMusic = MainWindow.Instance.IsMusicMode;
                shownCount = local.GetEntries(shownMusic).Count;
                results.ShowLocalFeed(local);
            }
            else if (musicFeed != null)
            {
                var region = IsRegional(musicFeed) ? musicRegion : null;
                results.LoadFeed(GDataClient.MusicStandardFeedUrl(musicFeed, region), null, ListKind.Mixed, null);
            }
            else
            {
                results.LoadFeed(GDataClient.StandardFeedUrl(name), null);
            }
        }
    }
}
