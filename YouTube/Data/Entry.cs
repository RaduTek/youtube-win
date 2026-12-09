using System;
using System.Collections.Generic;
using System.Text;
using System.Xml.Serialization;

namespace YouTube.Data
{
    [XmlRoot("entry", Namespace = Xmlns.Atom)]
    public class Entry
    {
        [XmlElement("id", Namespace = Xmlns.Atom)]
        public string Id { get; set; }

        [XmlElement("title", Namespace = Xmlns.Atom)]
        public string Title { get; set; }

        [XmlElement("published", Namespace = Xmlns.Atom)]
        public DateTime Published { get; set; }

        [XmlElement("content", Namespace = Xmlns.Atom)]
        public string Content { get; set; }

        // a song can have several artists; the first one is the main author
        [XmlElement("author", Namespace = Xmlns.Atom)]
        public List<Author> Authors { get; set; }

        [XmlIgnore]
        public Author Author
        {
            get { return Authors != null && Authors.Count > 0 ? Authors[0] : null; }
            set { Authors = value != null ? new List<Author> { value } : null; }
        }

        // the kind of an entry of the music API is in its gd:kind category (...#music.song)
        [XmlElement("category", Namespace = Xmlns.Atom)]
        public List<AtomCategory> Categories { get; set; }

        [XmlElement("link", Namespace = Xmlns.Atom)]
        public List<Link> Links { get; set; }

        // feeds of the entry's contents (the tracks of an album or playlist)
        [XmlElement("feedLink", Namespace = Xmlns.Gd)]
        public List<FeedLink> FeedLinks { get; set; }

        // song, official_video, ... (music API)
        [XmlElement("videoType", Namespace = Xmlns.Music)]
        public string VideoType { get; set; }

        // position in a chart
        [XmlElement("rank", Namespace = Xmlns.Music)]
        public int Rank { get; set; }

        [XmlIgnore]
        public bool RankSpecified { get; set; }

        // the section of the music home page the entry is in
        [XmlElement("shelf", Namespace = Xmlns.Music)]
        public string Shelf { get; set; }

        [XmlElement("year", Namespace = Xmlns.Music)]
        public string Year { get; set; }

        // Album, Single, EP
        [XmlElement("albumType", Namespace = Xmlns.Music)]
        public string AlbumType { get; set; }

        [XmlElement("trackNumber", Namespace = Xmlns.Music)]
        public int TrackNumber { get; set; }

        [XmlIgnore]
        public bool TrackNumberSpecified { get; set; }

        // "3 hours, 2 minutes", on albums
        [XmlElement("totalDuration", Namespace = Xmlns.Music)]
        public string TotalDuration { get; set; }

        /// <summary>
        /// What an entry of the music API is: music.song, music.album, music.playlist or music.artist (null for the others)
        /// </summary>
        [XmlIgnore]
        public string MusicKind
        {
            get
            {
                if (Categories == null) return null;

                foreach (var category in Categories)
                {
                    var term = category.Term;
                    var index = term != null ? term.IndexOf("#music.", StringComparison.Ordinal) : -1;
                    if (index >= 0) return term.Substring(index + 1);
                }

                return null;
            }
        }

        [XmlIgnore]
        public bool IsMusic
        {
            get { return MusicKind != null; }
        }

        /// <summary>
        /// The album of a song: the link whose relation names an album (its title and the feed of its tracks); null if
        /// the entry has none
        /// </summary>
        public Link GetAlbumLink()
        {
            if (Links == null) return null;

            foreach (var link in Links)
            {
                if (link.Relationship != null && link.Relationship.IndexOf("album", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    !string.IsNullOrEmpty(link.Href) && !string.IsNullOrEmpty(link.Title))
                    return link;
            }

            return null;
        }

        /// <summary>
        /// Link of a feed of the entry (an album's tracks, a playlist's videos), null if it has none
        /// </summary>
        public string GetContentFeedUrl()
        {
            if (FeedLinks != null)
            {
                foreach (var link in FeedLinks)
                {
                    if (!string.IsNullOrEmpty(link.Href)) return link.Href;
                }
            }

            return null;
        }

        /// <summary>
        /// Address of the picture with at least the width (the smallest that is, else the largest); null if the
        /// entry has none. The pictures of the music API are square.
        /// </summary>
        public string GetThumbnailUrl(int width)
        {
            return GetThumbnailUrl(width, false);
        }

        /// <param name="squareOnly">only the square pictures (album art); a song of a chart only has the picture of its video</param>
        public string GetThumbnailUrl(int width, bool squareOnly)
        {
            var thumbnails = Media != null ? Media.Thumbnails : null;
            if (thumbnails == null || thumbnails.Length == 0) return null;

            MediaThumbnail best = null;
            foreach (var thumbnail in thumbnails)
            {
                if (string.IsNullOrEmpty(thumbnail.Url)) continue;
                if (squareOnly && (thumbnail.Width <= 0 || thumbnail.Width != thumbnail.Height)) continue;

                if (best == null) { best = thumbnail; continue; }

                var fits = thumbnail.Width >= width;
                var bestFits = best.Width >= width;

                if (fits && (!bestFits || thumbnail.Width < best.Width))
                    best = thumbnail;
                else if (!fits && !bestFits && thumbnail.Width > best.Width)
                    best = thumbnail;
            }

            return best != null ? best.Url : null;
        }

        [XmlElement("group", Namespace = Xmlns.Media)]
        public MediaGroup Media { get; set; }

        // Id field of local feed entries saved before the media group's yt:videoid was used
        // (subscriptions from older versions); moved into Media when a local feed is loaded
        [XmlElement("youTubeId", Namespace = Xmlns.Atom)]
        public YouTubeVideoId LegacyId { get; set; }

        [XmlElement("rating", Namespace = Xmlns.YouTube)]
        public YtRating Rating { get; set; }

        [XmlElement("statistics", Namespace = Xmlns.YouTube)]
        public YtStatistics Statistics { get; set; }

        // Channel avatar, on user profile entries
        [XmlElement("thumbnail", Namespace = Xmlns.Media)]
        public MediaThumbnail Thumbnail { get; set; }

        // On playlist entries (a channel's playlists, saved playlists)
        [XmlElement("playlistId", Namespace = Xmlns.YouTube)]
        public string PlaylistId { get; set; }

        // Number of videos, on playlist entries
        [XmlElement("countHint", Namespace = Xmlns.YouTube)]
        public int CountHint { get; set; }

        [XmlIgnore]
        public bool CountHintSpecified { get; set; }

        // Date the entry was added to a local feed (watched / favorited / downloaded)
        [XmlElement("added", Namespace = Xmlns.Local)]
        public DateTime Added { get; set; }

        [XmlIgnore]
        public bool AddedSpecified { get; set; }

        // The mode the entry was stored in (EntryMode.Videos or EntryMode.Music), in the local feeds; none: a video
        [XmlElement("mode", Namespace = Xmlns.Local)]
        public string Mode { get; set; }

        /// <summary>
        /// True for an entry stored in the music mode (an entry without a tag comes from the video mode)
        /// </summary>
        [XmlIgnore]
        public bool IsMusicModeEntry
        {
            get { return Mode == EntryMode.Music; }
        }

        // Local file path, used by the downloads feed
        [XmlElement("localPath", Namespace = Xmlns.Local)]
        public string LocalPath { get; set; }

        // The video id (or channel id for subscriptions), from the yt:videoid tag of the media group
        [XmlIgnore]
        public string VideoId
        {
            get
            {
                if (Media == null || Media.VideoId == null) return null;

                // the music API gives the id as the text of the tag, the video API as its id attribute
                var id = Media.VideoId.Id;
                if (string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(Media.VideoId.Value)) id = Media.VideoId.Value.Trim();
                return id;
            }
        }

        public Entry Clone()
        {
            return (Entry)MemberwiseClone();
        }
    }

    /// <summary>
    /// The tags of the mode an entry of a local feed was stored in
    /// </summary>
    public static class EntryMode
    {
        public const string Videos = "videos";
        public const string Music = "music";

        public static string Get(bool music)
        {
            return music ? Music : Videos;
        }
    }

    public class Author
    {
        // channel handle (or id), also used as the channel key for subscriptions
        [XmlElement("name")]
        public string Name { get; set; }

        // channel title, when the server sends it
        [XmlElement("displayName")]
        public string DisplayName { get; set; }

        [XmlIgnore]
        public string Title
        {
            get { return string.IsNullOrEmpty(DisplayName) ? Name : DisplayName; }
        }

        [XmlElement("uri")]
        public string Uri { get; set; }

        [XmlElement("userId", Namespace = Xmlns.YouTube)]
        public string UserId { get; set; }
    }

    public class AtomCategory
    {
        [XmlAttribute("scheme")]
        public string Scheme { get; set; }

        [XmlAttribute("term")]
        public string Term { get; set; }
    }

    public class FeedLink
    {
        [XmlAttribute("rel")]
        public string Relationship { get; set; }

        [XmlAttribute("href")]
        public string Href { get; set; }
    }

    public class YtRating
    {
        [XmlAttribute("numLikes")]
        public double Likes { get; set; }

        [XmlAttribute("numDislikes")]
        public double Dislikes { get; set; }
    }

    public class YtStatistics
    {
        [XmlAttribute("favoriteCount")]
        public double FavoriteCount { get; set; }

        [XmlAttribute("viewCount")]
        public double ViewCount { get; set; }

        // on user profile entries
        [XmlAttribute("subscriberCount")]
        public double SubscriberCount { get; set; }

        [XmlIgnore]
        public bool SubscriberCountSpecified { get; set; }
    }
}
