using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using YouTube.Controls;
using YouTube.Data;
using YouTube.Themes;

namespace YouTube.Views
{
    /// <summary>
    /// The guide: feeds, local feeds, saved playlists and subscriptions. It only reports what was clicked;
    /// the window navigates, and tells the guide what is shown (SetSelection).
    /// </summary>
    public partial class GuideView : UserControl
    {
        private string selection; // feed name, channel id or playlist id shown now, null for none
        private bool dark; // dark on Watch (music mode), light on Browse

        public GuideView()
        {
            InitializeComponent();

            LocalFeed.Subscriptions.Changed += delegate { RenderSubscriptions(); };
            LocalFeed.Playlists.Changed += delegate { RenderPlaylists(); };
            LocalFeed.MusicPlaylists.Changed += delegate { RenderMusicPlaylists(); };
            LocalFeed.Albums.Changed += delegate { RenderAlbums(); };
            LocalFeed.Artists.Changed += delegate { RenderArtists(); };
        }

        private bool music;

        /// <summary>
        /// A feed was clicked (by its name: standard feeds, and internal_* for the local feeds)
        /// </summary>
        public event Action<string> FeedClicked;

        public event Action<string, string> PlaylistClicked; // id, title

        public event Action<string, string> ChannelClicked; // id, title

        public event Action<string, string> MusicPlaylistClicked; // address of the feed, title

        public event Action<string, string> AlbumClicked; // address of the feed, title

        public event Action<string, string> ArtistClicked; // id, title

        /// <summary>
        /// Lists the saved playlists and subscriptions
        /// </summary>
        public void Render()
        {
            RenderPlaylists();
            RenderSubscriptions();
            RenderMusicPlaylists();
            RenderAlbums();
            RenderArtists();
        }

        /// <summary>
        /// The guide of the music mode (dark, with the music feeds), or of the videos mode
        /// </summary>
        public void SetMusicMode(bool value)
        {
            music = value;
            VideoSections.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            MusicSections.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            LibraryHeader.Text = value ? "My Music" : "My YouTube";

            // each mode lists its own playlists and channels
            RenderPlaylists();
            RenderSubscriptions();
            RenderMusicPlaylists();
            RenderAlbums();
            RenderArtists();

            SetSelection(selection);
        }

        /// <summary>
        /// The dark style (with the dark scroll bar) is for the guide on Watch; Browse has the light one
        /// </summary>
        public void SetDark(bool value)
        {
            if (value == dark && GuideBorder.Background != null && themed) return;

            dark = value;
            themed = true;

            GuideBorder.Background = (System.Windows.Media.Brush)FindResource(value ? "GuideDarkBackgroundBrush" : "GuideBackgroundBrush");

            if (value)
                GuideBorder.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] =
                    new Style(typeof(System.Windows.Controls.Primitives.ScrollBar), (Style)FindResource("DarkScrollBar"));
            else
                GuideBorder.Resources.Remove(typeof(System.Windows.Controls.Primitives.ScrollBar));

            ApplyTheme(Content as DependencyObject);
        }

        private bool themed;

        // the dark or light style of the headers and items under the element
        private void ApplyTheme(DependencyObject parent)
        {
            if (parent == null) return;

            foreach (var child in LogicalTreeHelper.GetChildren(parent))
            {
                var button = child as GuideButton;
                var header = child as TextBlock;

                if (button != null)
                    StyleButton(button);
                else if (header != null)
                    header.Style = (Style)FindResource(dark ? "GuideHeaderDark" : "GuideHeader");
                else if (child is DependencyObject)
                    ApplyTheme((DependencyObject)child);
            }
        }

        private void StyleButton(GuideButton button)
        {
            if (dark)
                button.Style = (Style)FindResource("GuideButtonDark");
            else
                button.ClearValue(StyleProperty); // the implicit (light) style
        }

        /// <summary>
        /// Marks the item of the page shown now (feed name, channel id or playlist id), none for null
        /// </summary>
        public void SetSelection(string key)
        {
            selection = key;

            // an item of the other guide, hidden, isn't marked (it can have the same name)
            foreach (var button in GuideButtons())
                button.IsChecked = key != null && button.FeedName == key && IsShown(button);
        }

        private bool IsShown(FrameworkElement element)
        {
            for (var parent = element; parent != null && parent != this; parent = parent.Parent as FrameworkElement)
            {
                if (parent.Visibility != Visibility.Visible) return false;
            }

            return true;
        }

        private void Guide_Click(object sender, RoutedEventArgs e)
        {
            var button = (GuideButton)sender;
            var entry = button.Tag as Entry;

            if (button.Parent == PlaylistsList)
            {
                if (PlaylistClicked != null) PlaylistClicked(button.FeedName, entry.Title);
            }
            else if (button.Parent == SubscriptionsList)
            {
                if (ChannelClicked != null) ChannelClicked(button.FeedName, entry.Title);
            }
            else if (button.Parent == MusicPlaylistsList)
            {
                if (MusicPlaylistClicked != null) MusicPlaylistClicked(entry.GetContentFeedUrl() ?? button.FeedName, entry.Title);
            }
            else if (button.Parent == AlbumsList)
            {
                if (AlbumClicked != null) AlbumClicked(entry.GetContentFeedUrl() ?? button.FeedName, entry.Title);
            }
            else if (button.Parent == ArtistsList)
            {
                if (ArtistClicked != null) ArtistClicked(button.FeedName, entry.Title);
            }
            else if (FeedClicked != null)
            {
                FeedClicked(button.FeedName);
            }
        }

        private IEnumerable<GuideButton> GuideButtons()
        {
            return GuideButtons(Content as DependencyObject);
        }

        private static IEnumerable<GuideButton> GuideButtons(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent))
            {
                var button = child as GuideButton;
                if (button != null)
                {
                    yield return button;
                }
                else if (child is DependencyObject)
                {
                    foreach (var inner in GuideButtons((DependencyObject)child))
                        yield return inner;
                }
            }
        }

        // Saved playlists or subscribed channels, listed in a guide section that's hidden while there are none, and
        // while the mode isn't the one of the list
        private void RenderGuideList(LocalFeed store, Panel list, FrameworkElement section, string icon, bool inMusicMode)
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
                StyleButton(button);

                if (selection != null && selection == entry.VideoId)
                    button.IsChecked = true;

                list.Children.Add(button);
            }

            section.Visibility = entries.Count > 0 && inMusicMode == music ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RenderSubscriptions()
        {
            RenderGuideList(LocalFeed.Subscriptions, SubscriptionsList, SubscriptionsSection, "FeedChannel", false);
        }

        private void RenderPlaylists()
        {
            RenderGuideList(LocalFeed.Playlists, PlaylistsList, PlaylistsSection, "FeedPlaylist", false);
        }

        private void RenderArtists()
        {
            RenderGuideList(LocalFeed.Artists, ArtistsList, ArtistsSection, "FeedChannel", true);
        }

        private void RenderAlbums()
        {
            RenderGuideList(LocalFeed.Albums, AlbumsList, AlbumsSection, "FeedPlaylist", true);
        }

        private void RenderMusicPlaylists()
        {
            RenderGuideList(LocalFeed.MusicPlaylists, MusicPlaylistsList, MusicPlaylistsSection, "FeedPlaylist", true);
        }
    }
}
