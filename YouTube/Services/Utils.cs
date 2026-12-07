using System;
using System.IO;
using System.Net;

namespace YouTube
{
    static class Utils
    {
        public static string GetMyVideosFolder()
        {
            bool isWinXP = Environment.OSVersion.Platform == PlatformID.Win32NT &&
                                 Environment.OSVersion.Version.Major < 6;

            if (isWinXP)
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "My Videos");
            }
            else
            {
                return Path.Combine(
                    Environment.GetEnvironmentVariable("USERPROFILE"),
                    "Videos");
            }
        }

        public static void InitialSettings()
        {
            if (string.IsNullOrEmpty(Settings.Default.DownloadFolder))
                Settings.Default.DownloadFolder =
                    Path.Combine(
                        GetMyVideosFolder(),
                        "YouTube Downloads"
                    );

            Settings.Default.Save();
        }

        public static string FormatRelativeDate(DateTime date)
        {
            DateTime now = DateTime.Now;
            TimeSpan difference = now - date;

            // Handle future dates
            if (difference.TotalSeconds < 0)
            {
                return date.ToShortDateString();
            }

            int days = difference.Days;

            if (days == 0)
            {
                return "today";
            }

            if (days < 7)
            {
                return days + " day" + (days == 1 ? "" : "s") + " ago";
            }

            int weeks = days / 7;

            if (days < 30)
            {
                return weeks + " week" + (weeks == 1 ? "" : "s") + " ago";
            }

            int months = days / 30;

            if (days < 365)
            {
                return months + " month" + (months == 1 ? "" : "s") + " ago";
            }

            int years = days / 365;

            return years + " year" + (years == 1 ? "" : "s") + " ago";
        }

        public static string FormatFileName(string name)
        {
            string invalidChars = new string(Path.GetInvalidFileNameChars()) + new string(Path.GetInvalidPathChars());
            string sanitizedName = name;
            foreach (char c in invalidChars)
            {
                sanitizedName = sanitizedName.Replace(c.ToString(), "");
            }
            return sanitizedName;
        }

        public static string GetVideoFileName(string videoId, string videoTitle)
        {
            return FormatFileName(videoTitle) + " [" + videoId + "].mp4";
        }

        public static string GetVideoFilePath(string videoId, string videoTitle)
        {
            return Path.Combine(Settings.Default.DownloadFolder, GetVideoFileName(videoId, videoTitle));
        }

        public static string ThumbnailFolder
        {
            get { return Path.Combine(LocalFeed.DataFolder, "thumbs"); }
        }

        public static string GetThumbnailCachePath(string videoId, bool hq)
        {
            return Path.Combine(ThumbnailFolder, videoId + (hq ? "_hq" : "") + ".jpg");
        }

        public static string GetThumbnailWebUrl(string videoId, bool hq)
        {
            return "http://i.ytimg.com/vi/" + videoId + (hq ? "/hqdefault.jpg" : "/default.jpg");
        }

        public static string FormatDurationSeconds(int seconds)
        {
            TimeSpan duration = TimeSpan.FromSeconds(seconds);

            if (duration.TotalHours >= 1)
                return string.Format("{0}:{1:D2}:{2:D2}",
                    (int)duration.TotalHours,
                    duration.Minutes,
                    duration.Seconds);
            else
                return string.Format("{0}:{1:D2}",
                    duration.Minutes,
                    duration.Seconds);
        }

        public static bool IsUrlOk(string url)
        {
            HttpWebResponse response = null;

            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = 10000;

                response = (HttpWebResponse)request.GetResponse();

                return response.StatusCode == HttpStatusCode.OK;
            }
            catch (WebException)
            {
                return false;
            }
            catch (UriFormatException)
            {
                return false;
            }
            finally
            {
                if (response != null)
                {
                    response.Close();
                }
            }
        }

        public static string GetVideoUrlID(string url)
        {
            return GetVideoUrlID(url, null);
        }

        public static string GetVideoUrlID(string url, string fallback)
        {
            if (string.IsNullOrEmpty(url))
                return null;

            Uri uri;
            try
            {
                uri = new Uri(url);
            }
            catch (UriFormatException)
            {
                return fallback;  // only fallback when it's not a valid URL, may already be a video ID
            }

            if (!string.Equals(uri.AbsolutePath, "/watch", StringComparison.OrdinalIgnoreCase))
                return null;

            string query = uri.Query;
            if (string.IsNullOrEmpty(query))
                return null;

            if (query.StartsWith("?"))
                query = query.Substring(1);

            string[] pairs = query.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                string pair = pairs[i];
                if (pair.Length == 0)
                    continue;

                int eqIndex = pair.IndexOf('=');
                string key = eqIndex >= 0 ? pair.Substring(0, eqIndex) : pair;
                string value = eqIndex >= 0 ? pair.Substring(eqIndex + 1) : string.Empty;

                if (string.Equals(key, "v", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(value.Replace("+", " "));
                }
            }

            return null;
        }
    }
}
