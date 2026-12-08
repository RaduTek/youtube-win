using System;
using System.Collections.Generic;
using YouTube.Data;

namespace YouTube
{
    /// <summary>
    /// What playing a video that isn't taken from the queue does to the queue
    /// </summary>
    public enum QueueMode
    {
        Replace, // the queue becomes the list the video is in (feed, playlist), or just the video
        Append, // the video is added to the queue
        Keep // the queue is left as it is
    }

    /// <summary>
    /// In-memory list of videos to play, in order. Played items stay in the list,
    /// the one currently playing is tracked by CurrentIndex.
    /// Only meant to be used from the UI thread.
    /// </summary>
    public static class PlaybackQueue
    {
        public static readonly List<Entry> Items = new List<Entry>();

        // highlighted (currently loaded) item, -1 = none
        public static int CurrentIndex { get; private set; } = -1;

        // item to continue with when the current item was removed from the queue, -1 = none
        private static int resumeIndex = -1;

        public static event EventHandler Changed;

        // play the items in random order, each once before any is repeated
        public static bool Shuffle
        {
            get { return shuffle; }
            set
            {
                if (shuffle == value) return;

                shuffle = value;
                played.Clear();
                if (shuffle && CurrentIndex >= 0) played.Add(Items[CurrentIndex].VideoId);
            }
        }

        // start again from the beginning (or reshuffle) when the end is reached
        public static bool Repeat { get; set; }

        private static bool shuffle;
        private static readonly Random random = new Random();

        // ids of the videos played since the shuffle started or restarted, in order; the last one is the current
        private static readonly List<string> played = new List<string>();

        public static QueueMode ParseMode(string value)
        {
            try
            {
                return (QueueMode)Enum.Parse(typeof(QueueMode), value ?? "", true);
            }
            catch (ArgumentException)
            {
                return QueueMode.Replace;
            }
        }

        /// <summary>
        /// Appends a copy of the entry, if not queued already. Returns its index.
        /// </summary>
        public static int Add(Entry entry)
        {
            var index = IndexOf(entry.VideoId);
            if (index >= 0) return index;

            Items.Add(entry.Clone());
            OnChanged();

            return Items.Count - 1;
        }

        public static void Remove(int index)
        {
            if (index < 0 || index >= Items.Count) return;

            played.Remove(Items[index].VideoId);
            Items.RemoveAt(index);

            if (index < CurrentIndex)
            {
                CurrentIndex--;
            }
            else if (index == CurrentIndex)
            {
                // the item that moved into its place plays next
                CurrentIndex = -1;
                resumeIndex = index;
            }
            else if (index < resumeIndex)
            {
                resumeIndex--;
            }

            OnChanged();
        }

        public static void Clear()
        {
            Items.Clear();
            played.Clear();
            CurrentIndex = -1;
            resumeIndex = -1;
            NextUrl = null;
            OnChanged();
        }

        /// <summary>
        /// Moves an item to another place; to is the index it has afterwards. The current item stays the current item.
        /// </summary>
        public static void Move(int from, int to)
        {
            if (from < 0 || from >= Items.Count || to < 0 || to >= Items.Count || from == to) return;

            var entry = Items[from];
            Items.RemoveAt(from);
            Items.Insert(to, entry);

            if (CurrentIndex >= 0) CurrentIndex = MapIndex(CurrentIndex, from, to);
            if (resumeIndex >= 0) resumeIndex = MapIndex(resumeIndex, from, to);

            OnChanged();
        }

        private static int MapIndex(int index, int from, int to)
        {
            if (index == from) return to;
            if (from < to && index > from && index <= to) return index - 1;
            if (from > to && index >= to && index < from) return index + 1;
            return index;
        }

        /// <summary>
        /// URL of the next page of the feed the queue was filled from, null when there is none.
        /// </summary>
        public static string NextUrl { get; private set; }

        /// <summary>
        /// Replaces the queue with the entries of a feed; more can be loaded through NextUrl.
        /// </summary>
        public static void ReplaceWithFeed(IEnumerable<Entry> entries, string nextUrl)
        {
            Items.Clear();
            played.Clear();
            CurrentIndex = -1;
            resumeIndex = -1;

            foreach (var entry in entries)
            {
                // albums, artists and the like in a music feed aren't playable
                if (entry.VideoId != null && IndexOf(entry.VideoId) < 0)
                    Items.Add(entry.Clone());
            }

            NextUrl = nextUrl;
            OnChanged();
        }

        /// <summary>
        /// Appends the entries of a feed page (skipping queued ones) and takes over its continuation.
        /// </summary>
        public static void AppendFeed(Feed feed)
        {
            foreach (var entry in feed.Entries)
            {
                if (entry.VideoId != null && IndexOf(entry.VideoId) < 0)
                    Items.Add(entry.Clone());
            }

            NextUrl = feed.GetNextUrl();
            OnChanged();
        }

        public static int IndexOf(string videoId)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].VideoId == videoId)
                    return i;
            }

            return -1;
        }

        /// <summary>
        /// Index of the item to play after the current one, or -1 if there is none (the end of the loaded part
        /// of the queue, or with shuffle: every item was played).
        /// </summary>
        public static int GetNextIndex()
        {
            if (shuffle && Items.Count > 0)
            {
                var candidates = new List<int>();
                for (int i = 0; i < Items.Count; i++)
                {
                    if (i != CurrentIndex && !played.Contains(Items[i].VideoId))
                        candidates.Add(i);
                }

                return candidates.Count > 0 ? candidates[random.Next(candidates.Count)] : -1;
            }

            var next = CurrentIndex >= 0 ? CurrentIndex + 1 : resumeIndex;

            return next >= 0 && next < Items.Count ? next : -1;
        }

        /// <summary>
        /// Index of the item to play when the end was reached with repeat on: the first one, or a random one with shuffle
        /// (a new round of shuffling starts). -1 if the queue is empty or the playing video isn't in it.
        /// </summary>
        public static int GetRepeatIndex()
        {
            if (!Repeat || Items.Count == 0 || (CurrentIndex < 0 && resumeIndex < 0)) return -1;

            if (!shuffle) return 0;

            played.Clear();
            if (CurrentIndex >= 0) played.Add(Items[CurrentIndex].VideoId);

            var index = random.Next(Items.Count);
            if (index == CurrentIndex && Items.Count > 1) index = (index + 1 + random.Next(Items.Count - 1)) % Items.Count;
            return index;
        }

        /// <summary>
        /// Index of the item played before the current one (with shuffle: the one that really was played before), or -1.
        /// </summary>
        public static int GetPreviousIndex()
        {
            if (CurrentIndex < 0) return -1;

            if (!shuffle) return CurrentIndex - 1;

            // played ends with the current item
            if (played.Count < 2) return -1;

            var index = IndexOf(played[played.Count - 2]);

            // SetCurrent adds the previous one again
            played.RemoveRange(played.Count - 2, 2);

            return index;
        }

        public static void SetCurrent(string videoId)
        {
            var index = IndexOf(videoId);

            if (shuffle && index >= 0 && (played.Count == 0 || played[played.Count - 1] != videoId))
            {
                played.Remove(videoId);
                played.Add(videoId);
            }

            if (index == CurrentIndex && resumeIndex == -1) return;

            CurrentIndex = index;
            resumeIndex = -1;
            OnChanged();
        }

        private static void OnChanged()
        {
            if (Changed != null)
                Changed(null, EventArgs.Empty);
        }
    }
}
