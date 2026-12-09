using System;
using System.Collections.Generic;
using YouTube.Data;

namespace YouTube.Api
{
    /// <summary>
    /// A video stream format, identified by its YouTube format number (yt:format of media:content)
    /// </summary>
    public class StreamFormat
    {
        public int Id { get; private set; }

        public int Height { get; private set; }

        public string Description { get; private set; }

        public string Quality
        {
            get { return Height + "p"; }
        }

        public StreamFormat(int id, int height, string description)
        {
            Id = id;
            Height = height;
            Description = description;
        }
    }

    /// <summary>
    /// Picks the stream to play (or download) from the media:content entries of a video,
    /// limited to the formats this client supports and ordered by the preferred quality.
    /// </summary>
    public static class StreamSelector
    {
        /// <summary>
        /// Formats served by the GData API, lowest quality first
        /// </summary>
        public static readonly StreamFormat[] KnownFormats =
        {
            new StreamFormat(17, 240, "240p MP4"),
            new StreamFormat(18, 360, "360p MP4"),
            new StreamFormat(22, 720, "720p MP4 (HD)"),
            new StreamFormat(37, 1080, "1080p MP4 (Full HD)"),
        };

        /// <summary>
        /// Values of the VideoQuality setting
        /// </summary>
        public static readonly string[] Qualities = { "1080p", "720p", "360p", "240p" };

        public static StreamFormat FindFormat(int id)
        {
            foreach (var format in KnownFormats)
            {
                if (format.Id == id) return format;
            }

            return null;
        }

        /// <summary>
        /// Formats enabled in settings (all known formats if the setting is empty or invalid)
        /// </summary>
        public static List<StreamFormat> SupportedFormats
        {
            get
            {
                var result = new List<StreamFormat>();

                foreach (var part in (Settings.Default.SupportedFormats ?? "").Split(','))
                {
                    int id;
                    if (!int.TryParse(part.Trim(), out id)) continue;

                    var format = FindFormat(id);
                    if (format != null && !result.Contains(format))
                        result.Add(format);
                }

                if (result.Count == 0)
                    result.AddRange(KnownFormats);

                return result;
            }
        }

        /// <summary>
        /// The supported formats as sent to the API, e.g. "18,22,37,17"
        /// </summary>
        public static string SupportedFormatsParameter
        {
            get
            {
                var ids = new List<string>();
                foreach (var format in SupportedFormats)
                    ids.Add(format.Id.ToString());

                return string.Join(",", ids.ToArray());
            }
        }

        /// <summary>
        /// Height of a VideoQuality setting value ("720p" -> 720), 360 if it can't be read
        /// </summary>
        public static int ParseQuality(string quality)
        {
            int height;
            if (quality != null && int.TryParse(quality.TrimEnd('p', 'P'), out height) && height > 0)
                return height;

            return 360;
        }

        /// <summary>
        /// Playable streams of the entry, best match for the preferred quality first: the preferred quality,
        /// then lower ones (highest first), then higher ones (lowest first)
        /// </summary>
        public static List<MediaContent> GetStreams(Entry entry, string preferredQuality)
        {
            var preferred = ParseQuality(preferredQuality);
            var supported = SupportedFormats;
            var streams = new List<MediaContent>();

            if (entry == null || entry.Media == null || entry.Media.Contents == null)
                return streams;

            foreach (var content in entry.Media.Contents)
            {
                if (string.IsNullOrEmpty(content.Url)) continue;

                var format = FindFormat(content.Format);
                if (format == null || !supported.Contains(format)) continue;

                // one stream per format
                if (streams.Exists(s => s.Format == content.Format)) continue;

                streams.Add(content);
            }

            streams.Sort((a, b) => Rank(a, preferred).CompareTo(Rank(b, preferred)));

            // songs only have audio: the best one (the first, 140), then the lower one
            if (streams.Count == 0)
                streams.AddRange(GetAudioStreams(entry));

            return streams;
        }

        /// <summary>
        /// Audio streams of the entry (AAC 128 kbps, then 48 kbps), best first
        /// </summary>
        public static List<MediaContent> GetAudioStreams(Entry entry)
        {
            var streams = new List<MediaContent>();
            if (entry == null || entry.Media == null || entry.Media.Contents == null) return streams;

            foreach (var content in entry.Media.Contents)
            {
                if (string.IsNullOrEmpty(content.Url)) continue;
                if (content.Format != AudioHighFormat && content.Format != AudioLowFormat) continue;
                if (streams.Exists(s => s.Format == content.Format)) continue;

                streams.Add(content);
            }

            streams.Sort((a, b) => b.Format.CompareTo(a.Format)); // 140 before 139
            return streams;
        }

        /// <summary>
        /// True if the entry has no video to play, only audio (a song). A partial entry from a feed lists no streams
        /// yet: its kind says.
        /// </summary>
        public static bool IsAudioOnly(Entry entry)
        {
            if (entry == null) return false;

            var streams = GetStreams(entry, Settings.Default.VideoQuality);
            if (streams.Count == 0) return entry.VideoType == "song";

            return streams.TrueForAll(s => s.Format == AudioHighFormat || s.Format == AudioLowFormat);
        }

        public const int AudioHighFormat = 140;
        public const int AudioLowFormat = 139;

        public static List<MediaContent> GetStreams(Entry entry)
        {
            return GetStreams(entry, Settings.Default.VideoQuality);
        }

        /// <summary>
        /// URL of the best stream, or null if the entry doesn't offer a supported one
        /// </summary>
        public static string GetBestUrl(Entry entry)
        {
            var streams = GetStreams(entry);
            return streams.Count > 0 ? streams[0].Url : null;
        }

        // lower is better
        private static int Rank(MediaContent content, int preferred)
        {
            var height = FindFormat(content.Format).Height;

            if (height <= preferred)
                return preferred - height;

            // higher than wanted: after every lower quality
            return 100000 + height;
        }
    }
}
