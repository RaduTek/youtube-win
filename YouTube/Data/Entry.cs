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

        [XmlElement("author", Namespace = Xmlns.Atom)]
        public Author Author { get; set; }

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

        // Local file path, used by the downloads feed
        [XmlElement("localPath", Namespace = Xmlns.Local)]
        public string LocalPath { get; set; }

        // The video id (or channel id for subscriptions), from the yt:videoid tag of the media group
        [XmlIgnore]
        public string VideoId
        {
            get { return Media != null && Media.VideoId != null ? Media.VideoId.Id : null; }
        }

        public Entry Clone()
        {
            return (Entry)MemberwiseClone();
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
