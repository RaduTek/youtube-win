using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using YouTube.Data;

namespace YouTube.Views
{
    /// <summary>
    /// Commands of video items, handled by the view that shows them; the parameter is the item
    /// </summary>
    public static class VideoCommands
    {
        public static readonly RoutedUICommand Play = new RoutedUICommand("Play", "Play", typeof(VideoCommands));
        public static readonly RoutedUICommand ToggleQueue = new RoutedUICommand("Add to / Remove from Queue", "ToggleQueue", typeof(VideoCommands));
        public static readonly RoutedUICommand Download = new RoutedUICommand("Download", "Download", typeof(VideoCommands));
        public static readonly RoutedUICommand OpenChannel = new RoutedUICommand("Open Channel", "OpenChannel", typeof(VideoCommands));
        public static readonly RoutedUICommand OpenAlbum = new RoutedUICommand("Open Album", "OpenAlbum", typeof(VideoCommands)); // the parameter is a VideoItem
        public static readonly RoutedUICommand RemoveFromQueue = new RoutedUICommand("Remove from Queue", "RemoveFromQueue", typeof(VideoCommands));
        public static readonly RoutedUICommand LoadMore = new RoutedUICommand("Load More", "LoadMore", typeof(VideoCommands));
        public static readonly RoutedUICommand Retry = new RoutedUICommand("Retry", "Retry", typeof(VideoCommands));

        // browse page: the parameter is a PlaylistItem / the name of a channel tab (ChannelTab)
        public static readonly RoutedUICommand OpenPlaylist = new RoutedUICommand("Open Playlist", "OpenPlaylist", typeof(VideoCommands));
        public static readonly RoutedUICommand OpenChannelItem = new RoutedUICommand("Open Channel", "OpenChannelItem", typeof(VideoCommands)); // the parameter is a ChannelItem
        public static readonly RoutedUICommand OpenChannelTab =new RoutedUICommand("Open Channel Tab", "OpenChannelTab", typeof(VideoCommands));

        public static readonly RoutedUICommand DownloadCancel = new RoutedUICommand("Cancel", "DownloadCancel", typeof(VideoCommands));
        public static readonly RoutedUICommand DownloadRetry = new RoutedUICommand("Retry", "DownloadRetry", typeof(VideoCommands));
        public static readonly RoutedUICommand DownloadDismiss = new RoutedUICommand("Remove", "DownloadDismiss", typeof(VideoCommands));
    }

    public abstract class ViewModelBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged(string name)
        {
            if (PropertyChanged != null)
                PropertyChanged(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>
        /// Notifies that every property may have changed
        /// </summary>
        protected void OnAllChanged()
        {
            OnPropertyChanged(null);
        }
    }

    /// <summary>
    /// A video in a list (results, related, queue, local feeds)
    /// </summary>
    public class VideoItem : ViewModelBase
    {
        public VideoItem(Entry entry)
        {
            Entry = entry;
            Refresh();
        }

        public Entry Entry { get; private set; }

        public string VideoId
        {
            get { return Entry.VideoId; }
        }

        public string Title
        {
            get { return Entry.Title; }
        }

        public string Description
        {
            get { return (Entry.Content ?? "").Replace("\r", " ").Replace("\n", " "); }
        }

        // the channel, or the artists of a song
        public string Author
        {
            get { return VideoDetails.GetAuthorNames(Entry); }
        }

        // pictures of songs are square album art (null for the videos of the video API: the picture of the video is used)
        public string ThumbnailUrl
        {
            get { return Entry.IsMusic ? Entry.GetThumbnailUrl(226, true) : null; }
        }

        public string SmallThumbnailUrl
        {
            get { return Entry.IsMusic ? Entry.GetThumbnailUrl(120, true) : null; }
        }

        // the album of a song (music mode): its name, and the feed of its tracks
        public string AlbumTitle
        {
            get { var link = Entry.GetAlbumLink(); return link != null ? link.Title : ""; }
        }

        public string AlbumUrl
        {
            get { var link = Entry.GetAlbumLink(); return link != null ? link.Href : null; }
        }

        public bool HasAlbum
        {
            get { return Entry.GetAlbumLink() != null; }
        }

        public string AuthorText
        {
            get { return "By " + Author; }
        }

        public string DurationText
        {
            get
            {
                return Entry.Media != null && Entry.Media.Duration != null
                    ? Utils.FormatDurationSeconds(Entry.Media.Duration.Seconds)
                    : "";
            }
        }

        public string ViewsText
        {
            get
            {
                var views = Entry.Statistics != null ? Entry.Statistics.ViewCount : 0;
                return views <= 0 && Entry.IsMusic ? "" : views.ToString("N0") + " views"; // songs often have no count
            }
        }

        // empty for the songs, which have no date of publishing
        public string PublishedText
        {
            get { return Entry.Published.Year < 1990 ? "" : Utils.FormatRelativeDate(Entry.Published); }
        }

        // " | 1,234 views | 2 weeks ago", after the author on results
        public string InfoText
        {
            get { return Join(" | ", true); }
        }

        // "1,234 views • 2 weeks ago", on related items
        public string StatsText
        {
            get { return Join(" • ", false); }
        }

        private string Join(string separator, bool leading)
        {
            var text = "";

            foreach (var part in new[] { ViewsText, PublishedText })
            {
                if (part.Length == 0) continue;
                text += (text.Length > 0 || leading ? separator : "") + part;
            }

            return text;
        }

        public bool IsQueued { get; private set; }

        public bool CanDownload { get; private set; }

        // queue only
        private int number;
        private bool isCurrent;

        public int Number
        {
            get { return number; }
            set { number = value; OnPropertyChanged("Number"); }
        }

        public bool IsCurrent
        {
            get { return isCurrent; }
            set { isCurrent = value; OnPropertyChanged("IsCurrent"); }
        }

        /// <summary>
        /// Updates the queue and download state
        /// </summary>
        public void Refresh()
        {
            var queued = PlaybackQueue.IndexOf(VideoId) >= 0;
            var canDownload = DownloadManager.GetLocalPath(VideoId) == null && DownloadManager.Find(VideoId) == null;

            if (queued != IsQueued)
            {
                IsQueued = queued;
                OnPropertyChanged("IsQueued");
            }

            if (canDownload != CanDownload)
            {
                CanDownload = canDownload;
                OnPropertyChanged("CanDownload");
            }
        }
    }

    /// <summary>
    /// An unfinished download (waiting, in progress, failed or cancelled) on the Downloads feed
    /// </summary>
    public class DownloadItemView : ViewModelBase
    {
        public DownloadItemView(DownloadItem item)
        {
            Item = item;
        }

        public DownloadItem Item { get; private set; }

        public string VideoId
        {
            get { return Item.VideoId; }
        }

        public string Title
        {
            get { return Item.Entry.Title; }
        }

        public string StatusText
        {
            get { return Item.StatusText; }
        }

        public bool IsFailed
        {
            get { return Item.Status == DownloadStatus.Error; }
        }

        public bool IsActive
        {
            get { return Item.Status == DownloadStatus.Waiting || Item.Status == DownloadStatus.Downloading; }
        }

        public void Refresh()
        {
            OnAllChanged();
        }
    }

    public class CommentItem
    {
        public CommentItem(Entry entry)
        {
            Text = entry.Content ?? "";
            Author = entry.Author != null ? entry.Author.Title : "";

            var likes = entry.Rating != null ? entry.Rating.Likes : 0;
            InfoText = " • " + likes.ToString("N0") + " likes • " + Utils.FormatRelativeDate(entry.Published);
        }

        public string Text { get; private set; }

        public string Author { get; private set; }

        public string InfoText { get; private set; }
    }

    /// <summary>
    /// Title line of a browse page ("Search results for ...", feed title)
    /// </summary>
    public class BrowseHeader
    {
        public string Text { get; set; }

        public string BoldText { get; set; }
    }

    /// <summary>
    /// Section title in a browse page (Downloads: In Progress / Downloaded; channel Featured: Recent uploads /
    /// Playlists), optionally with a link on the right that opens a channel tab
    /// </summary>
    public class BrowseSection
    {
        public string Title { get; set; }

        public string LinkText { get; set; }

        public string LinkTab { get; set; } // ChannelTab name, the parameter of OpenChannelTab
    }

    /// <summary>
    /// A paragraph of text in a browse page (channel description)
    /// </summary>
    public class BrowseText
    {
        public string Text { get; set; }
    }

    /// <summary>
    /// A playlist in a browse page (a channel's playlists)
    /// </summary>
    public class PlaylistItem
    {
        public PlaylistItem(Entry entry)
        {
            Entry = entry;
        }

        public Entry Entry { get; private set; }

        public string PlaylistId
        {
            get { return Entry.PlaylistId; }
        }

        public string Title
        {
            get { return Entry.Title; }
        }

        public string Description
        {
            get { return (Entry.Content ?? "").Replace("\r", " ").Replace("\n", " "); }
        }

        public string ThumbnailUrl
        {
            get { return Entry.IsMusic ? Entry.GetThumbnailUrl(226) : Entry.GetThumbnailUrl(0); }
        }

        /// <summary>
        /// An album or a playlist of the music API (opened as a list of songs)
        /// </summary>
        public bool IsMusic
        {
            get { return Entry.IsMusic; }
        }

        // the number of videos is on the thumbnail of a playlist (not of an album, where it isn't known)
        public System.Windows.Visibility CountVisibility
        {
            get { return Entry.IsMusic || Entry.CountHint <= 0 ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible; }
        }

        // an album: "Album • Daft Punk • 1997"
        public string MusicInfoText
        {
            get
            {
                var parts = new List<string>();

                if (Entry.MusicKind == "music.album" && !string.IsNullOrEmpty(Entry.AlbumType)) parts.Add(Entry.AlbumType);
                var author = VideoDetails.GetAuthorNames(Entry);
                if (author.Length > 0) parts.Add(author);
                if (!string.IsNullOrEmpty(Entry.Year)) parts.Add(Entry.Year);

                return string.Join(" • ", parts.ToArray());
            }
        }

        public string VideoCountText
        {
            get { return Entry.IsMusic ? MusicInfoText : FormatVideoCount(Entry.CountHint); }
        }

        // under the number on the thumbnail
        public string VideoCountUnit
        {
            get { return Entry.CountHint == 1 ? "video" : "videos"; }
        }

        public static string FormatVideoCount(int count)
        {
            return count == 1 ? "1 video" : count.ToString("N0") + " videos";
        }
    }

    /// <summary>
    /// A channel in a browse page (channel search results)
    /// </summary>
    public class ChannelItem
    {
        public ChannelItem(Entry entry)
        {
            Entry = entry;
        }

        public Entry Entry { get; private set; }

        public string ChannelId
        {
            get { return VideoDetails.GetChannelId(Entry); }
        }

        public string Title
        {
            get { return !string.IsNullOrEmpty(Entry.Title) ? Entry.Title : (Entry.Author != null ? Entry.Author.Title : ""); }
        }

        public string Description
        {
            get { return (Entry.Content ?? "").Replace("\r", " ").Replace("\n", " "); }
        }

        public string ThumbnailUrl
        {
            get { return Entry.Thumbnail != null ? Entry.Thumbnail.Url : Entry.GetThumbnailUrl(226); }
        }

        // an artist of the music API
        public bool IsMusic
        {
            get { return Entry.IsMusic; }
        }

        // empty when the server doesn't know (search results often carry no counts)
        public string SubscribersText
        {
            get
            {
                var count = Entry.Statistics != null ? Entry.Statistics.SubscriberCount : 0;
                if (count <= 0) return "";

                return count == 1 ? "1 subscriber" : count.ToString("N0") + " subscribers";
            }
        }
    }

    /// <summary>
    /// Last item of a browse page that can load more results
    /// </summary>
    public class LoadMoreItem : ViewModelBase
    {
        private bool isLoading;

        public bool IsLoading
        {
            get { return isLoading; }
            set { isLoading = value; OnPropertyChanged("IsLoading"); }
        }
    }

    /// <summary>
    /// The video shown on the Watch page: details pane and action buttons
    /// </summary>
    public class VideoDetails : ViewModelBase
    {
        public VideoDetails(Entry entry, bool complete)
        {
            Entry = entry;
            IsComplete = complete;
            Refresh();
        }

        public Entry Entry { get; private set; }

        /// <summary>
        /// False while only the partial entry from a feed is known
        /// </summary>
        public bool IsComplete { get; private set; }

        public string VideoId
        {
            get { return Entry.VideoId; }
        }

        public string Title
        {
            get { return Entry.Title; }
        }

        public string Description
        {
            get { return Entry.Content ?? ""; }
        }

        public string Author
        {
            get { return GetAuthorNames(Entry); }
        }

        public string ChannelId
        {
            get { return GetChannelId(Entry); }
        }

        public string ViewCountText
        {
            get { return (Entry.Statistics != null ? Entry.Statistics.ViewCount : 0).ToString("N0"); }
        }

        public string PublishedText
        {
            get { return Entry.Published.ToLongDateString(); }
        }

        private double Likes
        {
            get { return Entry.Rating != null ? Entry.Rating.Likes : 0; }
        }

        private double Dislikes
        {
            get { return Entry.Rating != null ? Entry.Rating.Dislikes : 0; }
        }

        public string LikesText
        {
            get { return Likes.ToString("N0"); }
        }

        public string DislikesText
        {
            get { return Dislikes.ToString("N0"); }
        }

        // rating bar proportions; no ratings -> empty bar
        public double LikesWeight
        {
            get { return Likes; }
        }

        public double DislikesWeight
        {
            get { return Dislikes; }
        }

        public double EmptyWeight
        {
            get { return Likes + Dislikes > 0 ? 0 : 1; }
        }

        public bool IsFavorite { get; private set; }

        public bool IsSubscribed { get; private set; }

        public bool IsDownloaded { get; private set; }

        public string DownloadText { get; private set; }

        public string DownloadToolTip { get; private set; }

        public void Refresh()
        {
            var videoId = VideoId;
            var item = DownloadManager.Find(videoId);

            IsFavorite = LocalFeed.Favorites.Contains(videoId);
            IsSubscribed = LocalFeed.FollowedFor(Entry).Contains(ChannelId);
            IsDownloaded = DownloadManager.GetLocalPath(videoId) != null;

            if (IsDownloaded)
            {
                DownloadText = "Downloaded";
                DownloadToolTip = "Show the downloaded file";
            }
            else if (item != null && (item.Status == DownloadStatus.Waiting || item.Status == DownloadStatus.Downloading))
            {
                DownloadText = item.Status == DownloadStatus.Waiting ? "Waiting" : item.Progress + "%";
                DownloadToolTip = "Cancel download";
            }
            else
            {
                DownloadText = "Download";
                DownloadToolTip = "Download this video";
            }

            OnAllChanged();
        }

        /// <summary>
        /// The names of the authors, separated by commas (a song can have several artists)
        /// </summary>
        public static string GetAuthorNames(Entry entry)
        {
            if (entry.Authors == null || entry.Authors.Count == 0) return "";
            if (entry.Authors.Count == 1) return entry.Authors[0].Title;

            var names = new List<string>();
            foreach (var author in entry.Authors)
            {
                if (!string.IsNullOrEmpty(author.Title) && !names.Contains(author.Title))
                    names.Add(author.Title);
            }

            return string.Join(", ", names.ToArray());
        }

        public static string GetChannelId(Entry video)
        {
            var author = video.Author;
            if (author == null) return "";

            return string.IsNullOrEmpty(author.UserId) ? author.Name : author.UserId;
        }
    }
}
