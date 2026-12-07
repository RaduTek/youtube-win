using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Xml.Serialization;
using YouTube.Data;

namespace YouTube.Streaming
{
    /// <summary>
    /// What's needed to resume a partial download, stored next to the .part file
    /// </summary>
    [XmlRoot("partialDownload")]
    public class PartInfo
    {
        [XmlElement("url")]
        public string Url { get; set; }

        [XmlElement("length")]
        public long Length { get; set; }

        [XmlElement("ranges")]
        public string Ranges { get; set; }

        [XmlElement("entry", Namespace = Xmlns.Atom)]
        public Entry Entry { get; set; }

        public static PartInfo Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;

                using (var stream = File.OpenRead(path))
                    return (PartInfo)new XmlSerializer(typeof(PartInfo)).Deserialize(stream);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public void Save(string path)
        {
            try
            {
                var temp = path + ".tmp";
                using (var stream = File.Create(temp))
                    new XmlSerializer(typeof(PartInfo)).Serialize(stream, this);

                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception)
            {
                // resuming is a convenience
            }
        }
    }

    /// <summary>
    /// A video being downloaded (or a local file): its cache file and the downloader filling it.
    ///
    /// Shared by the player and the download manager: there's one per video, Acquire returns the one
    /// already open, and it's closed when the last user releases it.
    ///
    /// When saving, the file is "Title [id].mp4.part" in the downloads folder with its PartInfo in
    /// ".part.info", and it's renamed to "Title [id].mp4" once complete. Otherwise it's a temporary file,
    /// deleted when released.
    ///
    /// Only used from the UI thread; its events are raised there.
    /// </summary>
    public class MediaSource
    {
        private const int InfoSaveIntervalMs = 5000;

        private static readonly Dictionary<string, MediaSource> open = new Dictionary<string, MediaSource>();

        private readonly Dispatcher dispatcher;
        private RangeDownloader downloader;
        private int refs;
        private bool save;
        private int fillAllHolders;
        private bool finished; // complete and renamed (if saved)
        private bool closed;
        private int lastInfoSave;

        private MediaSource()
        {
            dispatcher = Dispatcher.CurrentDispatcher;
        }

        /// <summary>
        /// A saved video is complete and in the downloads folder (FinalPath)
        /// </summary>
        public static event EventHandler Saved;

        public Entry Entry { get; private set; }

        public string VideoId
        {
            get { return Entry != null ? Entry.VideoId : null; }
        }

        public string Url { get; private set; }

        public MediaCache Cache { get; private set; }

        /// <summary>
        /// Path of the complete saved file
        /// </summary>
        public string FinalPath { get; private set; }

        /// <summary>
        /// The data came from an earlier partial download
        /// </summary>
        public bool IsResumed { get; private set; }

        /// <summary>
        /// A local file, nothing to download
        /// </summary>
        public bool IsLocalFile { get; private set; }

        public bool IsComplete
        {
            get { return Cache.IsComplete; }
        }

        public int Percent
        {
            get
            {
                var length = Cache.Length;
                return length > 0 ? (int)(Cache.Downloaded * 100 / length) : 0;
            }
        }

        /// <summary>
        /// Data was downloaded (throttled)
        /// </summary>
        public event EventHandler Progress;

        /// <summary>
        /// All of the file is downloaded (and saved, if saving)
        /// </summary>
        public event EventHandler Completed;

        /// <summary>
        /// The download failed (Cache.Error)
        /// </summary>
        public event EventHandler Failed;

        /// <summary>
        /// Keep the file: it's moved to the downloads folder once complete
        /// </summary>
        public bool Save
        {
            get { return save; }
            set
            {
                if (save == value || IsLocalFile) return;
                save = value;

                UpdateFillAll();

                if (save)
                {
                    // from the temporary folder to the downloads folder (now if possible, else when closed)
                    var savedPath = SavedPartPath(Entry);
                    if (!string.Equals(Cache.FilePath, savedPath, StringComparison.OrdinalIgnoreCase))
                        Cache.TryMove(savedPath);
                    SaveInfo();
                    if (IsComplete) Finish();
                }
            }
        }

        /// <summary>
        /// The video being downloaded or played, if any
        /// </summary>
        public static MediaSource Find(string videoId)
        {
            MediaSource source;
            return videoId != null && open.TryGetValue(videoId, out source) ? source : null;
        }

        /// <summary>
        /// The open source of the video, or a new one (resuming a partial download of it if there is one).
        /// url is only used when nothing was downloaded before; null to only resume.
        /// </summary>
        public static MediaSource Acquire(Entry entry, string url, bool save)
        {
            var existing = Find(entry.VideoId);
            if (existing != null)
            {
                existing.refs++;
                if (save) existing.Save = true;
                return existing;
            }

            var source = new MediaSource { Entry = entry.Clone(), refs = 1 };

            var savedPath = SavedPartPath(entry);
            var savedInfo = File.Exists(savedPath) ? PartInfo.Load(savedPath + ".info") : null;

            var tempPath = TempPartPath(entry.VideoId);
            TryDelete(tempPath);
            TryDelete(tempPath + ".info");

            if (savedInfo != null && !string.IsNullOrEmpty(savedInfo.Url))
            {
                // resume what was saved before; it keeps being saved
                source.Url = savedInfo.Url;
                source.save = true;
                source.IsResumed = true;
                source.Cache = new MediaCache(savedPath, savedInfo.Length, RangeSet.Parse(savedInfo.Ranges));
            }
            else
            {
                if (url == null) return null;

                // a .part without its info can't be trusted
                if (save) TryDelete(savedPath);

                source.Url = url;
                source.save = save;
                source.Cache = new MediaCache(save ? savedPath : tempPath, -1, null);
            }

            open[entry.VideoId] = source;
            source.StartDownload();
            source.SaveInfo();
            return source;
        }

        /// <summary>
        /// A complete local file (not shared, not downloaded)
        /// </summary>
        public static MediaSource OpenFile(string path, Entry entry)
        {
            return new MediaSource
            {
                Entry = entry,
                IsLocalFile = true,
                refs = 1,
                finished = true,
                FinalPath = path,
                Cache = MediaCache.OpenFile(path)
            };
        }

        public static string SavedPartPath(Entry entry)
        {
            return Utils.GetVideoFilePath(entry.VideoId, entry.Title) + ".part";
        }

        private static string TempPartPath(string videoId)
        {
            return Path.Combine(Path.Combine(Path.GetTempPath(), "YouTube"), videoId + ".part");
        }

        /// <summary>
        /// Partial downloads left in the downloads folder (to resume)
        /// </summary>
        public static List<PartInfo> FindSavedParts()
        {
            var result = new List<PartInfo>();

            try
            {
                var folder = Settings.Default.DownloadFolder;
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return result;

                foreach (var infoPath in Directory.GetFiles(folder, "*.part.info"))
                {
                    var info = PartInfo.Load(infoPath);
                    var partPath = infoPath.Substring(0, infoPath.Length - ".info".Length);

                    if (info != null && info.Entry != null && info.Entry.VideoId != null && File.Exists(partPath))
                        result.Add(info);
                }
            }
            catch (Exception) { }

            return result;
        }

        /// <summary>
        /// Another user wants the whole file downloaded (the download manager)
        /// </summary>
        public void AddFillAll()
        {
            fillAllHolders++;
            UpdateFillAll();
        }

        public void RemoveFillAll()
        {
            if (fillAllHolders > 0) fillAllHolders--;
            UpdateFillAll();
        }

        private void UpdateFillAll()
        {
            if (downloader == null) return;

            downloader.FillAll = save || fillAllHolders > 0;
            downloader.Wake();
        }

        private void StartDownload()
        {
            if (Cache.IsComplete)
            {
                // complete, but not renamed before (closed while the file was open on another volume)
                dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Finish);
                return;
            }

            downloader = new RangeDownloader(Cache, Url) { FillAll = save || fillAllHolders > 0 };

            downloader.Progress += delegate { Post(OnProgress); };
            downloader.Completed += delegate { Post(Finish); };
            downloader.Failed += delegate { Post(OnFailed); };

            downloader.Start();
        }

        private void Post(Action action)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
            {
                if (!closed) action();
            });
        }

        private void OnProgress()
        {
            if (unchecked(Environment.TickCount - lastInfoSave) > InfoSaveIntervalMs) SaveInfo();

            if (Progress != null) Progress(this, EventArgs.Empty);
        }

        private void OnFailed()
        {
            if (Failed != null) Failed(this, EventArgs.Empty);
        }

        // complete: rename the saved file (or wait until it's closed, if it can't be renamed while open)
        private void Finish()
        {
            if (finished || !Cache.IsComplete) return;

            if (save)
            {
                var finalPath = Utils.GetVideoFilePath(Entry.VideoId, Entry.Title);
                if (File.Exists(finalPath)) TryDelete(finalPath);

                Cache.CloseWriter();
                if (!Cache.TryMove(finalPath)) return; // done on close

                TryDelete(SavedPartPath(Entry) + ".info");
                FinalPath = finalPath;
                finished = true;

                if (Saved != null) Saved(this, EventArgs.Empty);
            }

            if (Completed != null) Completed(this, EventArgs.Empty);
        }

        private void SaveInfo()
        {
            lastInfoSave = Environment.TickCount;
            if (!save || IsLocalFile || finished || Cache.Length < 0) return;

            new PartInfo
            {
                Url = Url,
                Length = Cache.Length,
                Ranges = Cache.RangesText,
                Entry = Entry
            }.Save(SavedPartPath(Entry) + ".info");
        }

        /// <summary>
        /// Done with it: when the last user releases it, the download stops and the file is closed
        /// (kept as a partial download if saving, deleted if not)
        /// </summary>
        public void Release()
        {
            Close(false);
        }

        /// <summary>
        /// Releases it and deletes the downloaded data if nobody else uses it (failed or cancelled)
        /// </summary>
        public void Discard()
        {
            Close(true);
        }

        private void Close(bool discard)
        {
            if (closed || --refs > 0) return;
            closed = true;

            if (!IsLocalFile && VideoId != null) open.Remove(VideoId);

            if (downloader != null)
            {
                downloader.Stop();
                downloader = null;
            }

            var path = Cache.FilePath;
            var complete = Cache.IsComplete;
            Cache.Dispose();

            if (IsLocalFile) return;

            var savedPart = SavedPartPath(Entry);

            if (discard || !save)
            {
                if (!finished)
                {
                    TryDelete(path);
                    TryDelete(savedPart + ".info");
                }
                return;
            }

            if (complete && !finished)
            {
                // complete but not renamed while open
                var finalPath = Utils.GetVideoFilePath(Entry.VideoId, Entry.Title);
                if (MoveFile(path, finalPath))
                {
                    TryDelete(savedPart + ".info");
                    FinalPath = finalPath;
                    finished = true;
                    if (Saved != null) Saved(this, EventArgs.Empty);
                }
                return;
            }

            if (!finished)
            {
                // a partial download to resume: in the downloads folder, with its info
                if (path != savedPart && !MoveFile(path, savedPart)) return;

                new PartInfo
                {
                    Url = Url,
                    Length = Cache.Length,
                    Ranges = Cache.RangesText,
                    Entry = Entry
                }.Save(savedPart + ".info");
            }
        }

        private const int MOVEFILE_REPLACE_EXISTING = 0x1;
        private const int MOVEFILE_COPY_ALLOWED = 0x2;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool MoveFileEx(string existing, string newName, int flags);

        // a closed file, across volumes too
        private static bool MoveFile(string from, string to)
        {
            try
            {
                var directory = Path.GetDirectoryName(to);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                return MoveFileEx(from, to, MOVEFILE_REPLACE_EXISTING | MOVEFILE_COPY_ALLOWED);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception) { }
        }
    }
}
