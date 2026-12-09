using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using YouTube.Api;
using YouTube.Data;
using YouTube.Streaming;

namespace YouTube
{
    public enum DownloadStatus
    {
        Idle,
        Waiting,
        Downloading,
        Downloaded,
        Cancelled,
        Error
    }

    public class DownloadItem
    {
        public Entry Entry { get; set; }

        public string VideoId
        {
            get { return Entry.VideoId; }
        }

        public DownloadStatus Status { get; set; }

        public int Progress { get; set; } // 0 - 100

        public string Error { get; set; }

        /// <summary>
        /// The download, once started (shared with the player if it plays the video)
        /// </summary>
        public MediaSource Source { get; set; }

        public string StatusText
        {
            get
            {
                switch (Status)
                {
                    case DownloadStatus.Waiting: return "Waiting";
                    case DownloadStatus.Downloading: return "Downloading " + Progress + "%";
                    case DownloadStatus.Downloaded: return "Downloaded";
                    case DownloadStatus.Cancelled: return "Cancelled";
                    case DownloadStatus.Error: return "Failed: " + Error;
                    default: return "";
                }
            }
        }
    }

    public class DownloadEventArgs : EventArgs
    {
        public DownloadItem Item { get; set; }

        public string VideoId
        {
            get { return Item.VideoId; }
        }
    }

    /// <summary>
    /// Downloads videos one at a time. Finished downloads are stored in LocalFeed.Downloads,
    /// unfinished ones (waiting, downloading, failed, cancelled) are kept in Items.
    ///
    /// Downloads go through MediaSource, like playback: a video being played is downloaded from the
    /// player's own download (it's saved instead of thrown away), and partial downloads are resumed.
    /// Videos saved by the player while playing are registered here too.
    ///
    /// Only meant to be used from the UI thread.
    /// </summary>
    public static class DownloadManager
    {
        public static readonly List<DownloadItem> Items = new List<DownloadItem>();

        public static event EventHandler<DownloadEventArgs> Changed;

        private static DownloadItem current;

        static DownloadManager()
        {
            MediaSource.Saved += (s, e) => OnSaved((MediaSource)s);
        }

        /// <summary>
        /// Number of downloads waiting or in progress
        /// </summary>
        public static int ActiveCount
        {
            get
            {
                int count = 0;
                foreach (var item in Items)
                {
                    if (item.Status == DownloadStatus.Waiting || item.Status == DownloadStatus.Downloading)
                        count++;
                }
                return count;
            }
        }

        public static DownloadItem Current
        {
            get { return current; }
        }

        /// <summary>
        /// Adds a video to the download queue; first puts it in front of the waiting downloads.
        /// Returns null if the video is already downloaded.
        /// A video that's being played is saved from the player's download right away.
        /// </summary>
        public static DownloadItem Enqueue(Entry entry, bool first)
        {
            var videoId = entry.VideoId;

            if (GetLocalPath(videoId) != null) return null;

            var item = Find(videoId);

            if (item == null)
            {
                item = new DownloadItem { Entry = entry.Clone() };

                // stored in the mode it was started in, whatever mode is shown when it's finished
                if (string.IsNullOrEmpty(item.Entry.Mode))
                    item.Entry.Mode = EntryMode.Get(item.Entry.IsMusic || MainWindow.Instance.IsMusicMode);
                Items.Add(item);
            }
            else if (item.Status == DownloadStatus.Downloading || (item.Status == DownloadStatus.Waiting && !first))
            {
                return item;
            }

            item.Status = DownloadStatus.Waiting;
            item.Progress = 0;
            item.Error = null;

            if (first)
            {
                Items.Remove(item);
                Items.Insert(current != null && Items.Contains(current) ? Items.IndexOf(current) + 1 : 0, item);
            }

            // already downloading for the player: no need to wait for a turn
            var playing = MediaSource.Find(videoId);
            if (playing != null)
            {
                item.Status = DownloadStatus.Downloading;
                Attach(item, MediaSource.Acquire(item.Entry, null, true));
                OnChanged(item);
                return item;
            }

            OnChanged(item);
            StartNext();

            return item;
        }

        public static void Cancel(string videoId)
        {
            var item = Find(videoId);
            if (item == null) return;

            if (item.Status == DownloadStatus.Downloading)
            {
                if (item.Source != null)
                {
                    // the player (if it has it) stops saving it too
                    var source = Detach(item);
                    source.Save = false;
                    source.Release();
                }

                item.Status = DownloadStatus.Cancelled;
                if (current == item) current = null;
                OnChanged(item);
                StartNext();
            }
            else if (item.Status == DownloadStatus.Waiting)
            {
                item.Status = DownloadStatus.Cancelled;
                OnChanged(item);
            }
        }

        public static void Retry(string videoId)
        {
            var item = Find(videoId);
            if (item == null) return;

            if (item.Status == DownloadStatus.Cancelled || item.Status == DownloadStatus.Error)
                Enqueue(item.Entry, false);
        }

        /// <summary>
        /// Removes a cancelled or failed download from the list
        /// </summary>
        public static void Dismiss(string videoId)
        {
            var item = Find(videoId);
            if (item == null || item.Status == DownloadStatus.Downloading || item.Status == DownloadStatus.Waiting) return;

            Items.Remove(item);
            OnChanged(item);
        }

        public static DownloadItem Find(string videoId)
        {
            foreach (var item in Items)
            {
                if (item.VideoId == videoId)
                    return item;
            }

            return null;
        }

        /// <summary>
        /// Path of the downloaded video file, or null if not downloaded
        /// </summary>
        public static string GetLocalPath(string videoId)
        {
            var entry = LocalFeed.Downloads.Find(videoId);

            if (entry == null || string.IsNullOrEmpty(entry.LocalPath) || !File.Exists(entry.LocalPath))
                return null;

            return entry.LocalPath;
        }

        public static void OpenFileLocation(string videoId)
        {
            var path = GetLocalPath(videoId);

            if (path != null)
                Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }

        /// <summary>
        /// Queues the partial downloads left from the last session (in the downloads folder)
        /// </summary>
        public static void ResumeSaved()
        {
            foreach (var info in MediaSource.FindSavedParts())
            {
                if (Find(info.Entry.VideoId) == null && GetLocalPath(info.Entry.VideoId) == null)
                    Enqueue(info.Entry, false);
            }
        }

        /// <summary>
        /// Stops the downloads, keeping what's downloaded to resume next time
        /// </summary>
        public static void Shutdown()
        {
            foreach (var item in Items)
            {
                if (item.Source != null) Detach(item).Release();
            }

            current = null;
        }

        private static void StartNext()
        {
            if (current != null) return;

            foreach (var item in Items)
            {
                if (item.Status == DownloadStatus.Waiting)
                {
                    Start(item);
                    return;
                }
            }
        }

        private static void Start(DownloadItem item)
        {
            current = item;

            try
            {
                Directory.CreateDirectory(Settings.Default.DownloadFolder);
                var path = Utils.GetVideoFilePath(item.VideoId, item.Entry.Title);

                // file from an earlier download that isn't registered yet
                if (File.Exists(path))
                {
                    Complete(item, path);
                    return;
                }
            }
            catch (Exception ex)
            {
                Fail(item, ex.Message);
                return;
            }

            CacheThumbnails(item.VideoId);

            item.Status = DownloadStatus.Downloading;
            OnChanged(item);

            // played or partly downloaded before: go on from there
            var source = MediaSource.Acquire(item.Entry, null, true);
            if (source != null)
            {
                Attach(item, source);
                return;
            }

            // the stream URL comes from the full video entry, feed entries only list the default stream
            var entry = item.Entry;
            Async.Run(
                () => ResolveStreamUrl(entry),
                url =>
                {
                    // cancelled while resolving
                    if (current != item || item.Status != DownloadStatus.Downloading) return;

                    try
                    {
                        Attach(item, MediaSource.Acquire(item.Entry, url, true));
                    }
                    catch (Exception ex)
                    {
                        Fail(item, ex.Message);
                    }
                },
                ex =>
                {
                    if (current != item || item.Status != DownloadStatus.Downloading) return;

                    Fail(item, ex.Message);
                });
        }

        private static void Attach(DownloadItem item, MediaSource source)
        {
            item.Source = source;
            item.Progress = source.Percent;

            source.AddFillAll();
            source.Progress += Source_Progress;
            source.Failed += Source_Failed;

            // complete already (saved when renamed, see OnSaved)
            if (source.FinalPath != null) OnSaved(source);
        }

        private static MediaSource Detach(DownloadItem item)
        {
            var source = item.Source;
            item.Source = null;

            source.Progress -= Source_Progress;
            source.Failed -= Source_Failed;
            source.RemoveFillAll();
            return source;
        }

        private static DownloadItem FindBySource(MediaSource source)
        {
            foreach (var item in Items)
            {
                if (item.Source == source) return item;
            }
            return null;
        }

        private static void Source_Progress(object sender, EventArgs e)
        {
            var item = FindBySource((MediaSource)sender);
            if (item == null) return;

            // only report actual changes
            var progress = item.Source.Percent;
            if (progress == item.Progress) return;

            item.Progress = progress;
            OnChanged(item);
        }

        private static void Source_Failed(object sender, EventArgs e)
        {
            var source = (MediaSource)sender;
            var item = FindBySource(source);
            if (item == null) return;

            var error = source.Cache.Error;

            // what's downloaded stays, Retry goes on from there
            Detach(item).Release();
            Fail(item, error != null ? error.Message : "Download failed.");
        }

        // worker thread
        private static string ResolveStreamUrl(Entry entry)
        {
            Entry full = null;

            try
            {
                full = GDataClient.Video(entry);
            }
            catch (Exception)
            {
                // offline or not found: try what the entry we have offers
            }

            var url = StreamSelector.GetBestUrl(full ?? entry) ?? StreamSelector.GetBestUrl(entry);
            if (url == null)
                throw new Exception("No supported video format is available.");

            return url;
        }

        // a video is complete in the downloads folder: by a download, or saved by the player
        private static void OnSaved(MediaSource source)
        {
            var item = Find(source.VideoId);

            if (item != null)
            {
                if (item.Source == source) Detach(item).Release();
                Complete(item, source.FinalPath);
                return;
            }

            var entry = source.Entry.Clone();
            entry.LocalPath = source.FinalPath;
            LocalFeed.Downloads.Add(entry);

            OnChanged(new DownloadItem { Entry = source.Entry, Status = DownloadStatus.Downloaded, Progress = 100 });
        }

        private static void Complete(DownloadItem item, string path)
        {
            var entry = item.Entry.Clone();
            entry.LocalPath = path;
            LocalFeed.Downloads.Add(entry);

            item.Status = DownloadStatus.Downloaded;
            item.Progress = 100;
            Items.Remove(item);
            if (current == item) current = null;

            OnChanged(item);
            StartNext();
        }

        private static void Fail(DownloadItem item, string error)
        {
            item.Status = DownloadStatus.Error;
            item.Error = error;
            if (current == item) current = null;

            OnChanged(item);
            StartNext();
        }

        // Thumbnails are stored locally, so downloaded videos show them offline
        private static void CacheThumbnails(string videoId)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Directory.CreateDirectory(Utils.ThumbnailFolder);

                    using (var client = new WebClient())
                    {
                        client.DownloadFile(Utils.GetThumbnailWebUrl(videoId, false), Utils.GetThumbnailCachePath(videoId, false));
                        client.DownloadFile(Utils.GetThumbnailWebUrl(videoId, true), Utils.GetThumbnailCachePath(videoId, true));
                    }
                }
                catch (Exception)
                {
                    // thumbnails are optional
                }
            });
        }

        private static void OnChanged(DownloadItem item)
        {
            if (Changed != null)
                Changed(null, new DownloadEventArgs { Item = item });
        }
    }
}
