using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;

namespace YouTube.Streaming
{
    /// <summary>
    /// Downloads a file into a MediaCache with HTTP range requests, on its own thread.
    ///
    /// One request at a time, open ended ("bytes=N-"), read until it's no longer useful:
    /// a reader waits for data elsewhere (seek), the data ahead is already there, or (when not saving)
    /// the readers are far enough behind. The next request starts at the first missing byte after
    /// the readers, then (when saving the whole file) at the first missing byte from the start.
    ///
    /// Servers without range support (200 instead of 206) are read from the start, skipping what's cached.
    /// </summary>
    public class RangeDownloader : IDisposable
    {
        private const int ChunkSize = 64 * 1024;
        private const long RestartDistance = 1024 * 1024; // a waiting reader further ahead than this: new request
        private const long SkipCachedThreshold = 256 * 1024; // cached data ahead longer than this: new request after it
        private const int MaxFailures = 5;
        private const int ProgressIntervalMs = 500;

        private readonly MediaCache cache;
        private readonly string url;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly object requestLock = new object();

        private Thread thread;
        private volatile bool stopped;
        private volatile bool restart;
        private HttpWebRequest request;
        private string requestUrl; // where the URL redirects to: later requests skip the redirect
        private long requestPosition = -1; // where the current request is writing, guarded by requestLock
        private bool receivedAny;
        private int lastProgress;

        static RangeDownloader()
        {
            // the player and a download can use the same server at once
            if (ServicePointManager.DefaultConnectionLimit < 8)
                ServicePointManager.DefaultConnectionLimit = 8;
        }

        public RangeDownloader(MediaCache cache, string url)
        {
            this.cache = cache;
            this.url = url;
            requestUrl = url;

            ReadAheadLimit = 32 * 1024 * 1024;
            SupportsRanges = true;

            cache.DataNeeded += delegate { Wake(); };
        }

        public string Url
        {
            get { return url; }
        }

        /// <summary>
        /// Download the whole file, not only what the readers need next
        /// </summary>
        public bool FillAll { get; set; }

        /// <summary>
        /// How far ahead of the readers to download when not filling all
        /// </summary>
        public long ReadAheadLimit { get; set; }

        public bool SupportsRanges { get; private set; }

        public bool IsRunning
        {
            get { return thread != null && !stopped; }
        }

        /// <summary>
        /// Data was written (throttled), raised on the download thread
        /// </summary>
        public event EventHandler Progress;

        /// <summary>
        /// The whole file is there, raised on the download thread
        /// </summary>
        public event EventHandler Completed;

        /// <summary>
        /// Gave up (see cache.Error), raised on the download thread
        /// </summary>
        public event EventHandler Failed;

        public void Start()
        {
            if (thread != null) return;

            stopped = false;
            thread = new Thread(Run) { IsBackground = true, Name = "RangeDownloader" };
            thread.Start();
        }

        /// <summary>
        /// Something changed (a reader waits for data, FillAll): reconsider what to download
        /// </summary>
        public void Wake()
        {
            wake.Set();

            // a stalled read of the current request would delay a seek: abort it if it can't serve the reader
            long position;
            lock (requestLock) position = request != null ? requestPosition : -1;

            if (position >= 0 && ShouldRestart(position))
            {
                restart = true;
                AbortRequest();
            }
        }

        public void Stop()
        {
            stopped = true;
            wake.Set();
            AbortRequest();

            var t = thread;
            if (t != null && t != Thread.CurrentThread) t.Join(5000);
            thread = null;
        }

        public void Dispose()
        {
            Stop();
        }

        private void AbortRequest()
        {
            lock (requestLock)
            {
                if (request != null)
                {
                    try { request.Abort(); }
                    catch (Exception) { }
                }
            }
        }

        private void Run()
        {
            var failures = 0;

            while (!stopped)
            {
                if (cache.IsComplete)
                {
                    RaiseProgress(true);
                    if (Completed != null) Completed(this, EventArgs.Empty);
                    break;
                }

                var start = ChooseStart();
                if (start < 0)
                {
                    wake.WaitOne(1000, false);
                    continue;
                }

                restart = false;

                try
                {
                    Download(start);
                    failures = 0;
                }
                catch (Exception ex)
                {
                    if (stopped) break;
                    if (restart) continue; // aborted to start elsewhere

                    failures++;

                    // the redirect target may have changed
                    requestUrl = url;

                    // nothing ever came: a wrong URL, give up quickly so the next one can be tried
                    var http = ex as WebException;
                    var status = http != null && http.Response is HttpWebResponse
                        ? (int)((HttpWebResponse)http.Response).StatusCode
                        : 0;

                    if ((!receivedAny && (failures >= 2 || (status >= 400 && status < 500))) || failures >= MaxFailures * (receivedAny ? 4 : 1))
                    {
                        cache.Fail(ex);
                        if (Failed != null) Failed(this, EventArgs.Empty);

                        // a waiting reader (seek, retry) tries again
                        while (!stopped && cache.GetWaitingOffsets().Count == 0)
                            wake.WaitOne(1000, false);

                        cache.ClearError();
                        failures = 0;
                        continue;
                    }

                    wake.WaitOne(Math.Min(10000, 1000 * failures), false);
                }
            }
        }

        // where the next request starts, -1 for nothing to do now
        private long ChooseStart()
        {
            if (cache.Length < 0) return 0;

            // a blocked reader first
            var waiting = cache.GetWaitingOffsets();
            if (waiting.Count > 0)
            {
                waiting.Sort();
                foreach (var offset in waiting)
                {
                    var gap = cache.NextGap(offset);
                    if (gap >= 0 && gap < offset + RestartDistance) return gap;
                }
            }

            // then ahead of the readers
            var readPosition = cache.ReadPosition;
            if (readPosition >= 0)
            {
                var gap = cache.NextGap(readPosition);
                if (gap >= 0 && (FillAll || gap - readPosition < ReadAheadLimit))
                    return gap;
            }

            // then everything else
            if (FillAll) return cache.NextGap(0);

            return -1;
        }

        private void Download(long start)
        {
            if (start > int.MaxValue) throw new IOException("The file is too large.");

            var req = (HttpWebRequest)WebRequest.Create(requestUrl);
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            req.AllowAutoRedirect = true;
            if (SupportsRanges) req.AddRange((int)start);

            lock (requestLock) request = req;

            try
            {
                using (var response = (HttpWebResponse)req.GetResponse())
                using (var stream = response.GetResponseStream())
                {
                    if (response.ResponseUri != null) requestUrl = response.ResponseUri.AbsoluteUri;

                    long position;
                    long total;

                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        long rangeStart;
                        ParseContentRange(response.Headers["Content-Range"], out rangeStart, out total);
                        if (total < 0) total = cache.Length;
                        position = rangeStart;
                    }
                    else
                    {
                        // no range support: the whole file
                        SupportsRanges = false;
                        total = response.ContentLength;
                        position = 0;
                    }

                    if (total <= 0) throw new IOException("The server didn't send the size of the video.");

                    if (cache.Length < 0)
                        cache.SetLength(total);
                    else if (cache.Length != total)
                        throw new IOException("The video changed on the server.");

                    var buffer = new byte[ChunkSize];

                    while (!stopped && !restart)
                    {
                        // skip over data that's already there
                        var cachedEnd = cache.ContiguousEnd(position);
                        if (cachedEnd - position > SkipCachedThreshold && SupportsRanges) return;

                        if (ShouldRestart(position)) return;

                        lock (requestLock) requestPosition = position;

                        var read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0) break;

                        receivedAny = true;
                        cache.Write(position, buffer, read);
                        position += read;

                        RaiseProgress(false);

                        if (position >= total) break;
                    }
                }
            }
            finally
            {
                lock (requestLock)
                {
                    request = null;
                    requestPosition = -1;
                }
            }
        }

        // this request no longer helps: a reader waits somewhere else, or we're far enough ahead
        private bool ShouldRestart(long position)
        {
            if (!SupportsRanges) return false;

            foreach (var offset in cache.GetWaitingOffsets())
            {
                if (offset < position || offset > position + RestartDistance)
                {
                    if (!cache.IsAvailable(offset, 1)) return true;
                }
            }

            if (!FillAll)
            {
                var readPosition = cache.ReadPosition;
                if (readPosition >= 0 && position - readPosition > ReadAheadLimit) return true;
            }

            return false;
        }

        private void RaiseProgress(bool force)
        {
            var now = Environment.TickCount;
            if (!force && unchecked(now - lastProgress) < ProgressIntervalMs) return;
            lastProgress = now;

            if (Progress != null) Progress(this, EventArgs.Empty);
        }

        // "bytes 100-199/1000"
        private static void ParseContentRange(string header, out long start, out long total)
        {
            start = 0;
            total = -1;
            if (string.IsNullOrEmpty(header)) return;

            var text = header.Trim();
            if (text.StartsWith("bytes", StringComparison.OrdinalIgnoreCase)) text = text.Substring(5).Trim();

            var slash = text.IndexOf('/');
            var range = slash >= 0 ? text.Substring(0, slash) : text;
            var size = slash >= 0 ? text.Substring(slash + 1) : "*";

            var dash = range.IndexOf('-');
            if (dash > 0)
                long.TryParse(range.Substring(0, dash), NumberStyles.Integer, CultureInfo.InvariantCulture, out start);

            long value;
            if (size != "*" && long.TryParse(size, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                total = value;
        }
    }
}
