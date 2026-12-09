using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Xml.Serialization;
using YouTube.Data;

namespace YouTube.Api
{
    /// <summary>
    /// Client for the GData (YouTube Data API v2) feeds of a BackTube instance.
    /// Every request carries the stream formats this client can play (formats=...), so the
    /// server can limit the media:content entries it returns to those.
    /// All methods block: call them from a worker thread (see Async).
    /// </summary>
    public static class GDataClient
    {
        // fail reasonably fast when offline, instead of the 100 second default
        private const int RequestTimeout = 15000;

        private static readonly XmlSerializer feedSerializer = new XmlSerializer(typeof(Feed));
        private static readonly XmlSerializer entrySerializer = new XmlSerializer(typeof(Entry));

        public static string BaseUrl
        {
            get { return Settings.Default.InstanceBaseUrl ?? ""; }
        }

        public static bool IsConfigured
        {
            get { return BaseUrl.Length > 0; }
        }

        /// <summary>
        /// Builds an API URL from a path below the instance base URL and query parameters.
        /// The supported formats are added to every URL.
        /// </summary>
        public static string BuildUrl(string path, params string[] query)
        {
            return BuildInstanceUrl(BaseUrl, path, query);
        }

        public static string BuildInstanceUrl(string baseUrl, string path, params string[] query)
        {
            var url = new StringBuilder(baseUrl.TrimEnd('/'));
            url.Append('/').Append(path.TrimStart('/'));

            var separator = path.IndexOf('?') >= 0 ? '&' : '?';

            // name, value pairs
            for (int i = 0; i + 1 < query.Length; i += 2)
            {
                if (query[i + 1] == null) continue;

                url.Append(separator).Append(query[i]).Append('=').Append(Uri.EscapeDataString(query[i + 1]));
                separator = '&';
            }

            var formats = StreamSelector.SupportedFormatsParameter;
            if (formats.Length > 0)
                url.Append(separator).Append("formats=").Append(Uri.EscapeDataString(formats));

            return url.ToString();
        }

        /// <summary>
        /// Makes sure a URL given by the server (e.g. a feed's next link) asks for the supported formats too
        /// </summary>
        public static string WithFormats(string url)
        {
            if (string.IsNullOrEmpty(url) || url.IndexOf("formats=", StringComparison.OrdinalIgnoreCase) >= 0)
                return url;

            var formats = StreamSelector.SupportedFormatsParameter;
            if (formats.Length == 0) return url;

            return url + (url.IndexOf('?') >= 0 ? "&" : "?") + "formats=" + Uri.EscapeDataString(formats);
        }

        #region Feeds

        public static Feed GetFeed(string url)
        {
            return (Feed)Get(WithFormats(url), feedSerializer);
        }

        public static Entry GetEntry(string url)
        {
            return (Entry)Get(WithFormats(url), entrySerializer);
        }

        public static string SearchUrl(string query)
        {
            return BuildUrl("feeds/api/videos", "q", query);
        }

        /// <summary>
        /// Search of videos, channels or playlists (by the filters' type), with the filters that apply to it
        /// </summary>
        public static string SearchUrl(string query, SearchFilters filters)
        {
            if (filters == null) return SearchUrl(query);

            string path;
            switch (filters.Type)
            {
                case SearchType.Channels:
                    path = "feeds/api/channels";
                    break;
                case SearchType.Playlists:
                    path = "feeds/api/playlists/snippets";
                    break;
                default:
                    path = "feeds/api/videos";
                    break;
            }

            var args = new List<string> { "q", query };
            args.AddRange(filters.ToQuery());

            return BuildUrl(path, args.ToArray());
        }

        public static string StandardFeedUrl(string feedName)
        {
            return BuildUrl("feeds/api/standardfeeds/" + feedName);
        }

        public static string RelatedUrl(string videoId)
        {
            return BuildUrl("feeds/api/videos/" + videoId + "/related");
        }

        public static string UserUploadsUrl(string user)
        {
            return BuildUrl("feeds/api/users/" + Uri.EscapeDataString(user) + "/uploads");
        }

        /// <summary>
        /// Profile entry of a channel: title, avatar, subscriber count, description
        /// </summary>
        public static string UserProfileUrl(string user)
        {
            return BuildUrl("feeds/api/users/" + Uri.EscapeDataString(user));
        }

        /// <summary>
        /// Uploads of a channel, newest first; maxResults 0 = the server's default page size
        /// </summary>
        public static string UserUploadsUrl(string user, int maxResults)
        {
            return BuildUrl("feeds/api/users/" + Uri.EscapeDataString(user) + "/uploads",
                "max-results", maxResults > 0 ? maxResults.ToString() : null);
        }

        /// <summary>
        /// Playlists of a channel (playlist entries, not videos); maxResults 0 = the server's default page size
        /// </summary>
        public static string UserPlaylistsUrl(string user, int maxResults)
        {
            return BuildUrl("feeds/api/users/" + Uri.EscapeDataString(user) + "/playlists",
                "max-results", maxResults > 0 ? maxResults.ToString() : null);
        }

        public static string PlaylistUrl(string playlistId)
        {
            return BuildUrl("feeds/api/playlists/" + Uri.EscapeDataString(playlistId));
        }

        #region Music

        // the music API: songs, music videos, artists, albums and playlists, under feeds/api/music

        /// <summary>
        /// Search of a kind of music result: songs, videos, artists, albums or playlists
        /// </summary>
        public static string MusicSearchUrl(string kind, string query)
        {
            if (kind == "playlists")
                return BuildUrl("feeds/api/music/playlists", "q", query, "type", "community");

            return BuildUrl("feeds/api/music/" + kind, "q", query);
        }

        /// <summary>
        /// A feed of the music home (home) and charts (charts, top_artists, top_videos, top_100_videos, top_live, trending)
        /// </summary>
        public static string MusicStandardFeedUrl(string feedName)
        {
            return MusicStandardFeedUrl(feedName, null);
        }

        /// <summary>
        /// A chart of a region (a two letter country code, like the standard feeds of the YouTube API: standardfeeds/US/...);
        /// the server's default region for an empty code
        /// </summary>
        public static string MusicStandardFeedUrl(string feedName, string region)
        {
            var path = "feeds/api/music/standardfeeds/";
            if (!string.IsNullOrEmpty(region)) path += Uri.EscapeDataString(region) + "/";

            return BuildUrl(path + feedName);
        }

        /// <summary>
        /// The tracks of a playlist, from the music API: songs with their artists and albums, not videos with the
        /// channel that uploaded them ("Artist - Topic")
        /// </summary>
        public static string MusicPlaylistUrl(string playlistId)
        {
            return BuildUrl("feeds/api/music/playlists/" + Uri.EscapeDataString(playlistId));
        }

        public static string MusicArtistUrl(string artistId)
        {
            return BuildUrl("feeds/api/music/artists/" + Uri.EscapeDataString(artistId));
        }

        /// <summary>
        /// A list of an artist: songs, albums, singles, videos, playlists or related (artists)
        /// </summary>
        public static string MusicArtistFeedUrl(string artistId, string list)
        {
            return BuildUrl("feeds/api/music/artists/" + Uri.EscapeDataString(artistId) + "/" + list);
        }

        /// <summary>
        /// Songs that follow a song (its radio)
        /// </summary>
        public static string MusicRelatedUrl(string songId)
        {
            return BuildUrl("feeds/api/music/songs/" + songId + "/related");
        }

        #endregion

        public static Feed Search(string query)
        {
            return GetFeed(SearchUrl(query));
        }

        public static Feed StandardFeed(string feedName)
        {
            return GetFeed(StandardFeedUrl(feedName));
        }

        public static Feed Related(string videoId)
        {
            return GetFeed(RelatedUrl(videoId));
        }

        /// <summary>
        /// Related items of a video, or the radio of a song
        /// </summary>
        public static Feed Related(Entry entry)
        {
            if (entry != null && entry.MusicKind == "music.song")
                return GetFeed(MusicRelatedUrl(entry.VideoId));

            return Related(entry.VideoId);
        }

        public static Feed Comments(string videoId)
        {
            return GetFeed(BuildUrl("feeds/api/videos/" + videoId + "/comments"));
        }

        public static Feed UserUploads(string user)
        {
            return GetFeed(UserUploadsUrl(user));
        }

        public static Feed Playlist(string playlistId)
        {
            return GetFeed(PlaylistUrl(playlistId));
        }

        /// <summary>
        /// The full entry of a video from a feed: a song comes from the music API (its audio streams)
        /// </summary>
        public static Entry Video(Entry partial)
        {
            if (partial.MusicKind == "music.song")
                return GetEntry(BuildUrl("feeds/api/music/songs/" + partial.VideoId));

            return Video(partial.VideoId);
        }

        /// <summary>
        /// The full video entry, with every stream format the server offers
        /// </summary>
        public static Entry Video(string videoId)
        {
            return GetEntry(BuildUrl("feeds/api/videos/" + videoId));
        }

        #endregion

        /// <summary>
        /// True if the URL points to a BackTube instance
        /// </summary>
        public static bool TestInstance(string baseUrl)
        {
            return Utils.IsUrlOk(baseUrl.TrimEnd('/') + "/backtube_test");
        }

        private static object Get(string url, XmlSerializer serializer)
        {
            if (!IsConfigured)
                throw new InvalidOperationException("The instance URL is not set, it can be set in Settings.");

            var request = (HttpWebRequest)WebRequest.Create(url);

            request.Method = "GET";
            request.Timeout = RequestTimeout;

            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream stream = response.GetResponseStream())
            {
                return serializer.Deserialize(stream);
            }
        }
    }
}
