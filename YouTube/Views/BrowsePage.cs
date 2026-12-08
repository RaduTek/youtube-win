using System;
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
            CommandBindings.Add(new CommandBinding(VideoCommands.OpenPlaylist, (s, e) =>
            {
                var playlist = (PlaylistItem)e.Parameter;

                // an album or a playlist of the music API is a list of songs, loaded from its own feed
                if (playlist.IsMusic)
                    MainWindow.Instance.OpenMusicList(playlist.Entry.GetContentFeedUrl(), playlist.Title);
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
        private bool shown;
        private readonly string musicFeed;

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

            Content = results;
            results.Start(Load);

            // a local feed is a snapshot: when coming back to it, it's listed again if it changed meanwhile
            Loaded += delegate
            {
                if (local != null && shown && local.Feed.Entries.Count != shownCount)
                    results.Reload();

                shown = true;
            };
        }

        public override string LocationKey
        {
            get { return "feed:" + name; }
        }

        public override string GuideKey
        {
            get { return name; }
        }

        private void Load()
        {
            if (local != null)
            {
                shownCount = local.Feed.Entries.Count;
                results.ShowLocalFeed(local);
            }
            else if (musicFeed != null)
            {
                results.LoadFeed(GDataClient.MusicStandardFeedUrl(musicFeed), null, ListKind.Mixed, null);
            }
            else
            {
                results.LoadFeed(GDataClient.StandardFeedUrl(name), null);
            }
        }
    }
}
