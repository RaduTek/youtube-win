using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using YouTube.Data;

namespace YouTube
{
    /// <summary>
    /// A list of videos stored locally as an Atom feed XML file in AppData.
    /// Only meant to be used from the UI thread.
    /// </summary>
    public class LocalFeed
    {
        public static readonly LocalFeed History = new LocalFeed("history", "History", 500);
        public static readonly LocalFeed Favorites = new LocalFeed("favorites", "Favorites", 0);
        public static readonly LocalFeed Downloads = new LocalFeed("downloads", "Downloads", 0);

        // Channels rather than videos: one entry per channel, keyed by the channel id in the media group video id
        public static readonly LocalFeed Subscriptions = new LocalFeed("subscriptions", "Subscriptions", 0);

        // Saved playlists, listed in the guide: one entry per playlist, keyed by the playlist id in the media group video id
        public static readonly LocalFeed Playlists = new LocalFeed("playlists", "Playlists", 0);

        // The music mode has its own lists, not a filter of the others: saved playlists (keyed by the address
        // of their feed), and the artists followed (keyed by the artist id)
        public static readonly LocalFeed MusicPlaylists = new LocalFeed("music_playlists", "Music Playlists", 0);
        public static readonly LocalFeed Albums = new LocalFeed("albums", "Albums", 0); // saved albums, the same way
        public static readonly LocalFeed Artists = new LocalFeed("artists", "Artists", 0);

        /// <summary>
        /// The list of the channels followed for the entry: the artists for a song, else the subscriptions
        /// </summary>
        public static LocalFeed FollowedFor(Entry entry)
        {
            return entry != null && entry.IsMusic ? Artists : Subscriptions;
        }

        // the mode new entries are tagged with
        private static bool CurrentIsMusic
        {
            get { return MainWindow.Instance != null && MainWindow.Instance.IsMusicMode; }
        }

        public static string DataFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YouTube"); }
        }

        private readonly string name, title;
        private readonly int maxEntries; // 0 = unlimited
        private Feed feed;

        public LocalFeed(string name, string title, int maxEntries)
        {
            this.name = name;
            this.title = title;
            this.maxEntries = maxEntries;
        }

        public event EventHandler Changed;

        public string FilePath
        {
            get { return Path.Combine(DataFolder, name + ".xml"); }
        }

        public Feed Feed
        {
            get
            {
                if (feed == null) Load();
                return feed;
            }
        }

        public Entry Find(string videoId)
        {
            foreach (var entry in Feed.Entries)
            {
                if (entry.VideoId == videoId)
                    return entry;
            }

            return null;
        }

        public bool Contains(string videoId)
        {
            return Find(videoId) != null;
        }

        /// <summary>
        /// The entries stored in the mode (the ones without a tag come from the video mode)
        /// </summary>
        public List<Entry> GetEntries(bool music)
        {
            var entries = new List<Entry>();

            foreach (var entry in Feed.Entries)
            {
                if (entry.IsMusicModeEntry == music) entries.Add(entry);
            }

            return entries;
        }

        /// <summary>
        /// Adds a copy of the entry at the top of the feed, replacing any existing entry for the same video.
        /// The copy is tagged with the mode the entry was stored in, else the mode shown now.
        /// </summary>
        public Entry Add(Entry entry)
        {
            var item = entry.Clone();
            item.Added = DateTime.Now;
            item.AddedSpecified = true;

            if (string.IsNullOrEmpty(item.Mode))
                item.Mode = EntryMode.Get(item.IsMusic || CurrentIsMusic);

            RemoveEntry(item.VideoId);
            Feed.Entries.Insert(0, item);

            if (maxEntries > 0 && Feed.Entries.Count > maxEntries)
                Feed.Entries.RemoveRange(maxEntries, Feed.Entries.Count - maxEntries);

            SaveChanged();
            return item;
        }

        /// <summary>
        /// Changes a stored entry in place (keeping its position and date added), and saves if anything changed
        /// </summary>
        public void Update(string videoId, Func<Entry, bool> change)
        {
            var entry = Find(videoId);
            if (entry != null && change(entry))
                SaveChanged();
        }

        public bool Remove(string videoId)
        {
            if (!RemoveEntry(videoId)) return false;

            SaveChanged();
            return true;
        }

        public void Clear()
        {
            Feed.Entries.Clear();
            SaveChanged();
        }

        public void Save()
        {
            Directory.CreateDirectory(DataFolder);

            var ns = new XmlSerializerNamespaces();
            ns.Add("", Xmlns.Atom);
            ns.Add("media", Xmlns.Media);
            ns.Add("yt", Xmlns.YouTube);
            ns.Add("local", Xmlns.Local);

            // write to a temp file first so a failed write can't corrupt the existing file
            var tempPath = FilePath + ".tmp";

            using (var stream = File.Create(tempPath))
            {
                new XmlSerializer(typeof(Feed)).Serialize(stream, Feed, ns);
            }

            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tempPath, FilePath);
        }

        // Entries of older versions kept the id in their own element instead of the media group
        private static void MigrateLegacyIds(Feed feed)
        {
            if (feed.Entries == null) return;

            foreach (var entry in feed.Entries)
            {
                if (entry.LegacyId == null) continue;

                if (entry.Media == null) entry.Media = new MediaGroup();
                if (entry.Media.VideoId == null) entry.Media.VideoId = entry.LegacyId;
                entry.LegacyId = null;
            }
        }

        private void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    using (var stream = File.OpenRead(FilePath))
                    {
                        feed = (Feed)new XmlSerializer(typeof(Feed)).Deserialize(stream);
                    }

                    MigrateLegacyIds(feed);
                }
            }
            catch (Exception)
            {
                // keep the unreadable file around instead of overwriting it on next save
                try { File.Copy(FilePath, FilePath + ".bak", true); } catch (Exception) { }
                feed = null;
            }

            if (feed == null) feed = new Feed();
            if (feed.Entries == null) feed.Entries = new List<Entry>();
            feed.Title = title;
        }

        private bool RemoveEntry(string videoId)
        {
            var existing = Find(videoId);
            if (existing == null) return false;

            Feed.Entries.Remove(existing);
            return true;
        }

        private void SaveChanged()
        {
            Save();

            if (Changed != null)
                Changed(this, EventArgs.Empty);
        }
    }
}
