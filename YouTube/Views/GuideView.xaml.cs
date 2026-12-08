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

        public GuideView()
        {
            InitializeComponent();

            LocalFeed.Subscriptions.Changed += delegate { RenderSubscriptions(); };
            LocalFeed.Playlists.Changed += delegate { RenderPlaylists(); };
        }

        /// <summary>
        /// A feed was clicked (by its name: standard feeds, and internal_* for the local feeds)
        /// </summary>
        public event Action<string> FeedClicked;

        public event Action<string, string> PlaylistClicked; // id, title

        public event Action<string, string> ChannelClicked; // id, title

        /// <summary>
        /// Lists the saved playlists and subscriptions
        /// </summary>
        public void Render()
        {
            RenderPlaylists();
            RenderSubscriptions();
        }

        /// <summary>
        /// Marks the item of the page shown now (feed name, channel id or playlist id), none for null
        /// </summary>
        public void SetSelection(string key)
        {
            selection = key;

            foreach (var button in GuideButtons())
                button.IsChecked = key != null && button.FeedName == key;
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
            else if (FeedClicked != null)
            {
                FeedClicked(button.FeedName);
            }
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

        // Saved playlists or subscribed channels, listed in a guide section that's hidden while there are none
        private void RenderGuideList(LocalFeed store, Panel list, FrameworkElement section, string icon)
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

                if (selection != null && selection == entry.VideoId)
                    button.IsChecked = true;

                list.Children.Add(button);
            }

            section.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RenderSubscriptions()
        {
            RenderGuideList(LocalFeed.Subscriptions, SubscriptionsList, SubscriptionsSection, "FeedChannel");
        }

        private void RenderPlaylists()
        {
            RenderGuideList(LocalFeed.Playlists, PlaylistsList, PlaylistsSection, "FeedPlaylist");
        }
    }
}
