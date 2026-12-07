using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace YouTube
{
    /// <summary>
    /// Loads video thumbnails (and other images by URL: channel avatars, playlist thumbnails) in the background,
    /// a few at a time, and keeps the most recent ones in memory.
    /// Uses the locally cached copies of downloaded videos when there are any.
    /// Only meant to be used from the UI thread.
    /// </summary>
    public static class ThumbnailLoader
    {
        private const int MaxConcurrent = 3;
        private const int MaxCached = 300;

        private class Request
        {
            public string Key;
            public string VideoId;
            public string Url; // instead of a video id
            public bool HighQuality;
            public int DecodeWidth;
            public List<Action<ImageSource>> Callbacks = new List<Action<ImageSource>>();
        }

        private static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>();
        private static readonly LinkedList<string> cacheOrder = new LinkedList<string>(); // least recently used first

        private static readonly Dictionary<string, Request> pending = new Dictionary<string, Request>();
        private static readonly LinkedList<Request> waiting = new LinkedList<Request>(); // newest first: what's on screen now
        private static int running;

        /// <summary>
        /// Gets the thumbnail of a video; the callback runs on the UI thread, right away if it's in memory.
        /// The callback gets null if the thumbnail can't be loaded.
        /// </summary>
        public static void Load(string videoId, bool hq, int decodeWidth, Action<ImageSource> callback)
        {
            if (string.IsNullOrEmpty(videoId))
            {
                callback(null);
                return;
            }

            Load(videoId + (hq ? "_hq" : "") + "_" + decodeWidth, callback,
                () => new Request { VideoId = videoId, HighQuality = hq, DecodeWidth = decodeWidth });
        }

        private static void Load(string key, Action<ImageSource> callback, Func<Request> createRequest)
        {
            ImageSource image;
            if (cache.TryGetValue(key, out image))
            {
                cacheOrder.Remove(key);
                cacheOrder.AddLast(key);
                callback(image);
                return;
            }

            Request request;
            if (pending.TryGetValue(key, out request))
            {
                request.Callbacks.Add(callback);

                // requested again: likely visible now, load it sooner
                if (waiting.Remove(request))
                    waiting.AddFirst(request);

                return;
            }

            request = createRequest();
            request.Key = key;
            request.Callbacks.Add(callback);
            pending[key] = request;
            waiting.AddFirst(request);

            StartNext();
        }

        /// <summary>
        /// Gets an image by its URL, like Load
        /// </summary>
        public static void LoadUrl(string url, int decodeWidth, Action<ImageSource> callback)
        {
            if (string.IsNullOrEmpty(url))
            {
                callback(null);
                return;
            }

            Load("url:" + url + "_" + decodeWidth, callback,
                () => new Request { VideoId = null, Url = url, DecodeWidth = decodeWidth });
        }

        private static void StartNext()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;

            while (running < MaxConcurrent && waiting.Count > 0)
            {
                var request = waiting.First.Value;
                waiting.RemoveFirst();
                running++;

                ThreadPool.QueueUserWorkItem(delegate
                {
                    var image = Fetch(request);

                    dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate { Complete(request, image); });
                });
            }
        }

        private static void Complete(Request request, ImageSource image)
        {
            running--;
            pending.Remove(request.Key);

            if (image != null)
            {
                cache[request.Key] = image;
                cacheOrder.AddLast(request.Key);

                while (cacheOrder.Count > MaxCached)
                {
                    cache.Remove(cacheOrder.First.Value);
                    cacheOrder.RemoveFirst();
                }
            }

            foreach (var callback in request.Callbacks)
                callback(image);

            StartNext();
        }

        // worker thread
        private static ImageSource Fetch(Request request)
        {
            try
            {
                byte[] data;
                var cachePath = request.Url == null ? Utils.GetThumbnailCachePath(request.VideoId, request.HighQuality) : null;

                if (cachePath != null && File.Exists(cachePath))
                {
                    data = File.ReadAllBytes(cachePath);
                }
                else
                {
                    using (var client = new WebClient())
                    {
                        data = client.DownloadData(request.Url ?? Utils.GetThumbnailWebUrl(request.VideoId, request.HighQuality));
                    }
                }

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(data);
                if (request.DecodeWidth > 0)
                    image.DecodePixelWidth = request.DecodeWidth;
                image.EndInit();
                image.Freeze();

                return image;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
