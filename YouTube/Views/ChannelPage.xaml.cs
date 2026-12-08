using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using YouTube.Api;
using YouTube.Data;

namespace YouTube.Views
{
    /// <summary>
    /// A channel: header (name, avatar, subscribers, Subscribe) and the Featured, Videos and Playlists tabs.
    /// A tab is loaded when first selected and kept, with its scroll position.
    /// </summary>
    public partial class ChannelPage : BrowsePage
    {
        // Tabs of a channel page
        private enum ChannelTab { Featured, Videos, Playlists }

        // Videos and playlists shown on a channel's Featured tab
        private const int FeaturedCount = 6;

        private readonly string channelId;
        private string title;

        private readonly RequestCounter profileRequests = new RequestCounter();
        private Entry channelProfile; // the channel's profile entry, null until loaded

        private ChannelTab tab = ChannelTab.Featured;
        private bool updatingTabs = true;

        public ChannelPage(string channelId, string title)
        {
            this.channelId = channelId;
            this.title = title;

            InitializeComponent();

            CommandBindings.Add(new CommandBinding(VideoCommands.OpenChannelTab, (s, e) =>
                SelectTab((ChannelTab)Enum.Parse(typeof(ChannelTab), (string)e.Parameter))));

            // listened to while shown only (see ResultsView)
            Loaded += delegate
            {
                LocalFeed.Subscriptions.Changed += Subscriptions_Changed;
                UpdateSubscribe();
            };
            Unloaded += delegate { LocalFeed.Subscriptions.Changed -= Subscriptions_Changed; };

            FeaturedTabButton.IsChecked = true;
            updatingTabs = false;

            LoadProfile();
            SelectTab(ChannelTab.Featured);
        }

        public override string LocationKey
        {
            get { return "channel:" + channelId; }
        }

        public override string GuideKey
        {
            get { return channelId; }
        }

        #region Tabs

        private ResultsView ListOf(ChannelTab channelTab)
        {
            return channelTab == ChannelTab.Videos ? VideosList
                : channelTab == ChannelTab.Playlists ? PlaylistsList
                : FeaturedList;
        }

        private void SelectTab(ChannelTab selected)
        {
            tab = selected;

            updatingTabs = true;
            FeaturedTabButton.IsChecked = selected == ChannelTab.Featured;
            VideosTabButton.IsChecked = selected == ChannelTab.Videos;
            PlaylistsTabButton.IsChecked = selected == ChannelTab.Playlists;
            updatingTabs = false;

            foreach (ChannelTab other in Enum.GetValues(typeof(ChannelTab)))
                ListOf(other).Visibility = other == selected ? Visibility.Visible : Visibility.Collapsed;

            // the first time only: a tab that was loaded stays as it is
            switch (selected)
            {
                case ChannelTab.Featured:
                    FeaturedList.Start(LoadFeatured);
                    break;
                case ChannelTab.Videos:
                    VideosList.Start(() => VideosList.LoadFeed(GDataClient.UserUploadsUrl(channelId), null));
                    break;
                case ChannelTab.Playlists:
                    PlaylistsList.Start(() => PlaylistsList.LoadFeed(GDataClient.UserPlaylistsUrl(channelId, 0), null, ListKind.Playlists, null));
                    break;
            }
        }

        private void ChannelTab_Checked(object sender, RoutedEventArgs e)
        {
            if (updatingTabs) return;

            var selected = (ChannelTab)Enum.Parse(typeof(ChannelTab), (string)((FrameworkElement)sender).Tag);
            if (selected != tab) SelectTab(selected);
        }

        #endregion

        #region Header

        // Channel name, avatar and subscribers, loaded once for the page
        private void LoadProfile()
        {
            ChannelName.Text = string.IsNullOrEmpty(title) ? channelId : title;
            ChannelSubscribers.Text = null;
            ChannelAvatar.Url = null;

            if (!GDataClient.IsConfigured) return;

            var requestId = profileRequests.Next();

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
                        title = name;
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
                    // the name stays as it was given
                });
        }

        private void Subscriptions_Changed(object sender, EventArgs e)
        {
            UpdateSubscribe();
        }

        private void UpdateSubscribe()
        {
            ChannelSubscribeButton.IsChecked = LocalFeed.Subscriptions.Contains(channelId);
        }

        // adds the channel to the Subscriptions feed, or removes it
        private void ChannelSubscribe_Click(object sender, RoutedEventArgs e)
        {
            if (!LocalFeed.Subscriptions.Remove(channelId))
            {
                var author = channelProfile != null && channelProfile.Author != null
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

        #endregion

        #region Featured

        private class FeaturedContent
        {
            public Feed Uploads;
            public Feed Playlists; // null if they couldn't be loaded
        }

        // Featured tab: the channel description, its latest uploads and its first playlists
        private void LoadFeatured()
        {
            var list = FeaturedList;
            list.Clear();

            if (!GDataClient.IsConfigured)
            {
                list.ShowError("The instance URL is not set. Please set it in Settings.", false);
                return;
            }

            var requestId = list.Requests.Next();
            list.ShowLoading(true);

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
                    if (!list.Requests.IsCurrent(requestId)) return;

                    list.ShowLoading(false);
                    ShowFeatured(content);
                },
                ex =>
                {
                    if (!list.Requests.IsCurrent(requestId)) return;

                    list.ShowLoading(false);
                    list.ShowError("Error: " + ex.Message, true);
                });
        }

        private void ShowFeatured(FeaturedContent content)
        {
            var list = FeaturedList;
            var uploads = content.Uploads.Entries ?? new List<Entry>();
            list.ShowEntries(uploads); // the queue when one of them is played

            var playlists = content.Playlists != null && content.Playlists.Entries != null
                ? content.Playlists.Entries
                : new List<Entry>();

            if (uploads.Count > 0)
            {
                list.Items.Add(new BrowseSection { Title = "Recent uploads", LinkText = "See all videos", LinkTab = ChannelTab.Videos.ToString() });

                foreach (var entry in uploads)
                    list.Items.Add(new VideoItem(entry));
            }

            if (playlists.Count > 0)
            {
                list.Items.Add(new BrowseSection { Title = "Playlists", LinkText = "See all playlists", LinkTab = ChannelTab.Playlists.ToString() });

                foreach (var entry in playlists)
                    list.Items.Add(new PlaylistItem(entry));
            }

            if (uploads.Count == 0 && playlists.Count == 0)
                list.Items.Add(new BrowseHeader { Text = "This channel has no videos." });

            AddChannelDescription(); // at the top, if the profile is already loaded
        }

        // The description at the top of the Featured tab, once both the tab and the profile are loaded
        private void AddChannelDescription()
        {
            var items = FeaturedList.Items;
            if (channelProfile == null) return;
            if (items.Count == 0 || items[0] is BrowseText) return; // not shown yet, or already there

            var description = (channelProfile.Content ?? "").Trim();
            if (description.Length > 0)
                items.Insert(0, new BrowseText { Text = description });
        }

        #endregion
    }
}
