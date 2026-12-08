using System;
using System.Windows;
using System.Windows.Controls;
using YouTube.Api;
using YouTube.Controls;
using YouTube.Data;

namespace YouTube.Views
{
    /// <summary>
    /// The videos of a playlist, numbered, with Play all and Save
    /// </summary>
    public partial class PlaylistPage : BrowsePage
    {
        private readonly string playlistId;
        private string title;
        private Feed playlistFeed; // first page of the playlist, for its title and owner
        private readonly ActionButton saveButton;

        public PlaylistPage(string playlistId, string title)
        {
            this.playlistId = playlistId;
            this.title = title;

            InitializeComponent();

            // the second of the buttons: they're in the list's name scope, so not named
            saveButton = (ActionButton)((Panel)ResultsList.Actions).Children[1];

            ResultsList.SetFixedLayout(BrowseLayout.Playlist);
            ResultsList.Start(Load);

            // listened to while shown only (see ResultsView)
            Loaded += delegate
            {
                LocalFeed.Playlists.Changed += Playlists_Changed;
                UpdateSave();
            };
            Unloaded += delegate { LocalFeed.Playlists.Changed -= Playlists_Changed; };
        }

        public override string LocationKey
        {
            get { return "playlist:" + playlistId; }
        }

        public override string GuideKey
        {
            get { return playlistId; }
        }

        private void Load()
        {
            playlistFeed = null;
            ResultsList.LoadFeed(GDataClient.PlaylistUrl(playlistId), new BrowseHeader { Text = "Playlist: ", BoldText = title },
                ListKind.NumberedVideos, ShowPlaylistInfo);
        }

        // the playlist's title and number of videos, once its feed is loaded
        private void ShowPlaylistInfo(Feed feed)
        {
            playlistFeed = feed;

            if (!string.IsNullOrEmpty(feed.Title))
            {
                ResultsList.HeaderBold = feed.Title;
                title = feed.Title;
            }

            if (feed.CountHintSpecified)
                ResultsList.HeaderInfo = "  " + PlaylistItem.FormatVideoCount(feed.CountHint);
        }

        private void Playlists_Changed(object sender, EventArgs e)
        {
            UpdateSave();
        }

        private void UpdateSave()
        {
            saveButton.IsChecked = LocalFeed.Playlists.Contains(playlistId);
        }

        // plays the playlist from the start, as the queue
        private void PlaylistPlayAll_Click(object sender, RoutedEventArgs e)
        {
            var entries = ResultsList.FeedEntries;
            if (entries.Count == 0) return;

            Watch.PlayFromFeed(entries[0], entries, ResultsList.NextUrl, true);
        }

        // adds the playlist to the guide, or removes it
        private void PlaylistSave_Click(object sender, RoutedEventArgs e)
        {
            if (!LocalFeed.Playlists.Remove(playlistId))
            {
                LocalFeed.Playlists.Add(new Entry
                {
                    Id = playlistId,
                    PlaylistId = playlistId,
                    Title = string.IsNullOrEmpty(title) ? playlistId : title,
                    Author = playlistFeed != null ? playlistFeed.Author : null,
                    Media = new MediaGroup { VideoId = new YouTubeVideoId { Id = playlistId } }
                });
            }
        }
    }
}
