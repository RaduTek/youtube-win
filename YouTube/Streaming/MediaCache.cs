using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace YouTube.Streaming
{
    /// <summary>
    /// A reader of a MediaCache (the demuxer, one per output pin of the source filter). Its position tells
    /// the downloader where data is needed, and a cancelled reader's blocked reads end at once.
    /// </summary>
    public class CacheReader
    {
        private readonly MediaCache cache;
        private volatile bool cancelled;

        internal CacheReader(MediaCache cache)
        {
            this.cache = cache;
            Position = -1;
        }

        /// <summary>
        /// Offset of the last read, -1 if the reader isn't reading now
        /// </summary>
        public long Position { get; internal set; }

        /// <summary>
        /// Offset a blocked read waits for, -1 if not blocked (guarded by the cache's lock)
        /// </summary>
        internal long Waiting = -1;

        public bool IsCancelled
        {
            get { return cancelled; }
        }

        /// <summary>
        /// Size of the file, -1 until the download has started
        /// </summary>
        public long Length
        {
            get { return cache.Length; }
        }

        /// <summary>
        /// Ends a blocked read (and all later ones) with OperationCanceledException
        /// </summary>
        public void Cancel()
        {
            cancelled = true;
            cache.WakeReaders();
        }

        public void Reset()
        {
            cancelled = false;
        }

        public int Read(long offset, byte[] buffer, int index, int count)
        {
            return cache.Read(this, offset, buffer, index, count);
        }

        /// <summary>
        /// Reads exactly count bytes (fewer only at the end of the file)
        /// </summary>
        public byte[] ReadBytes(long offset, int count)
        {
            var buffer = new byte[count];
            var read = Read(offset, buffer, 0, count);
            if (read < count) Array.Resize(ref buffer, read);
            return buffer;
        }

        /// <summary>
        /// Done reading for now: no longer counts as a read position for the downloader
        /// </summary>
        public void Idle()
        {
            Position = -1;
        }

        public void Close()
        {
            Cancel();
            cache.RemoveReader(this);
        }
    }

    /// <summary>
    /// A video file being downloaded: data is written at any offset by the downloader, reads block until
    /// the bytes they need are there. The downloaded parts are tracked as byte ranges.
    ///
    /// Files are opened with delete sharing, so they can be renamed (moved to the downloads folder)
    /// while they're being read.
    /// </summary>
    public class MediaCache : IDisposable
    {
        private const int WaitSliceMs = 500;

        private readonly object sync = new object();
        private readonly object readLock = new object();
        private readonly List<CacheReader> readers = new List<CacheReader>();
        private readonly RangeSet ranges;

        private string path;
        private FileStream writer, reader;
        private long length = -1;
        private bool closed;
        private Exception error;
        private int version;
        private long lastReadPosition; // where the readers were last, while none is reading

        /// <summary>
        /// Opens a file being downloaded (created if it doesn't exist), with the ranges downloaded earlier
        /// </summary>
        public MediaCache(string path, long length, RangeSet downloaded)
        {
            this.path = path;
            ranges = downloaded ?? new RangeSet();

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var existed = File.Exists(path);
            writer = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete, 4096);
            reader = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096);

            // nothing written there can be trusted if the file is gone or shorter
            if (!existed || (length > 0 && writer.Length != length)) ranges.Clear();

            if (length > 0) SetLength(length);
        }

        private MediaCache(string path)
        {
            this.path = path;
            reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            length = reader.Length;
            ranges = new RangeSet();
            ranges.Add(0, length);
        }

        /// <summary>
        /// A complete local file
        /// </summary>
        public static MediaCache OpenFile(string path)
        {
            return new MediaCache(path);
        }

        /// <summary>
        /// A reader was blocked waiting for data at this offset (raised on the reader's thread)
        /// </summary>
        public event EventHandler DataNeeded;

        public string FilePath
        {
            get { lock (sync) return path; }
        }

        /// <summary>
        /// Total size, -1 until the first response of the server
        /// </summary>
        public long Length
        {
            get { lock (sync) return length; }
        }

        /// <summary>
        /// Changes whenever data is added
        /// </summary>
        public int Version
        {
            get { lock (sync) return version; }
        }

        public bool IsComplete
        {
            get { lock (sync) return length >= 0 && ranges.Contains(0, length); }
        }

        public long Downloaded
        {
            get { lock (sync) return ranges.Covered; }
        }

        public bool IsWritable
        {
            get { return writer != null; }
        }

        public Exception Error
        {
            get { lock (sync) return error; }
        }

        public RangeSet GetRanges()
        {
            lock (sync) return ranges.Clone();
        }

        public string RangesText
        {
            get { lock (sync) return ranges.ToString(); }
        }

        public bool IsAvailable(long offset, long count)
        {
            lock (sync)
            {
                if (length >= 0) count = Math.Min(count, length - offset);
                return ranges.Contains(offset, offset + count);
            }
        }

        /// <summary>
        /// End of the downloaded data that starts at offset
        /// </summary>
        public long ContiguousEnd(long offset)
        {
            lock (sync) return ranges.ContiguousEnd(offset);
        }

        /// <summary>
        /// First offset at or after 'from' that isn't downloaded, -1 if there's none
        /// </summary>
        public long NextGap(long from)
        {
            lock (sync) return length < 0 ? from : ranges.NextGap(from, length);
        }

        public CacheReader CreateReader()
        {
            var r = new CacheReader(this);
            lock (sync) readers.Add(r);
            return r;
        }

        internal void RemoveReader(CacheReader r)
        {
            lock (sync) readers.Remove(r);
        }

        /// <summary>
        /// Lowest position of the readers that are reading, or where they last read if none is
        /// </summary>
        public long ReadPosition
        {
            get
            {
                lock (sync)
                {
                    long position = -1;
                    foreach (var r in readers)
                    {
                        if (r.Position >= 0 && (position < 0 || r.Position < position))
                            position = r.Position;
                    }
                    return position >= 0 ? position : lastReadPosition;
                }
            }
        }

        /// <summary>
        /// Offsets the blocked readers are waiting for
        /// </summary>
        public List<long> GetWaitingOffsets()
        {
            lock (sync)
            {
                var list = new List<long>();
                foreach (var r in readers)
                {
                    if (r.Waiting >= 0) list.Add(r.Waiting);
                }
                return list;
            }
        }

        public void SetLength(long value)
        {
            lock (sync)
            {
                if (length == value) return;
                length = value;

                if (writer != null && writer.Length != value)
                {
                    MakeSparse(writer.SafeFileHandle);
                    writer.SetLength(value);
                }

                version++;
                Monitor.PulseAll(sync);
            }
        }

        /// <summary>
        /// Downloaded data (downloader thread)
        /// </summary>
        public void Write(long offset, byte[] buffer, int count)
        {
            if (writer == null) throw new InvalidOperationException("The file is read only.");

            lock (readLock)
            {
                writer.Position = offset;
                writer.Write(buffer, 0, count);
                writer.Flush();
            }

            lock (sync)
            {
                ranges.Add(offset, offset + count);
                version++;
                Monitor.PulseAll(sync);
            }
        }

        /// <summary>
        /// The download failed for good: blocked and later reads of missing data fail with it
        /// </summary>
        public void Fail(Exception ex)
        {
            lock (sync)
            {
                error = ex;
                Monitor.PulseAll(sync);
            }
        }

        public void ClearError()
        {
            lock (sync) error = null;
        }

        internal void WakeReaders()
        {
            lock (sync) Monitor.PulseAll(sync);
        }

        internal int Read(CacheReader r, long offset, byte[] buffer, int index, int count)
        {
            var notified = false;

            lock (sync)
            {
                r.Position = offset;
                lastReadPosition = offset;

                while (true)
                {
                    if (r.IsCancelled || closed) throw new OperationCanceledException();

                    if (length >= 0)
                    {
                        if (offset >= length) return 0;
                        count = (int)Math.Min(count, length - offset);
                        if (ranges.Contains(offset, offset + count)) break;
                    }

                    if (error != null) throw new IOException(error.Message, error);

                    r.Waiting = offset;

                    if (!notified)
                    {
                        notified = true;
                        var handler = DataNeeded;
                        if (handler != null)
                        {
                            // outside the lock: the handler talks to the downloader
                            Monitor.Exit(sync);
                            try { handler(this, EventArgs.Empty); }
                            finally { Monitor.Enter(sync); }
                            continue;
                        }
                    }

                    Monitor.Wait(sync, WaitSliceMs);
                }

                r.Waiting = -1;
            }

            lock (readLock)
            {
                if (reader == null) throw new OperationCanceledException();

                reader.Position = offset;
                var total = 0;
                while (total < count)
                {
                    var n = reader.Read(buffer, index + total, count - total);
                    if (n <= 0) break;
                    total += n;
                }
                return total;
            }
        }

        /// <summary>
        /// Renames the file (it stays readable). False if it can't be done while open (another volume).
        /// </summary>
        public bool TryMove(string newPath)
        {
            lock (readLock)
            {
                try
                {
                    var directory = Path.GetDirectoryName(newPath);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                    if (!MoveFileEx(path, newPath, 0)) return false;

                    lock (sync) path = newPath;
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Stops writing (the download is complete or stopped): the file can then be moved across volumes
        /// </summary>
        public void CloseWriter()
        {
            lock (readLock)
            {
                if (writer == null) return;
                try { writer.Close(); }
                catch (Exception) { }
                writer = null;
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                closed = true;
                Monitor.PulseAll(sync);
            }

            lock (readLock)
            {
                if (writer != null)
                {
                    try { writer.Close(); }
                    catch (Exception) { }
                    writer = null;
                }

                if (reader != null)
                {
                    try { reader.Close(); }
                    catch (Exception) { }
                    reader = null;
                }
            }
        }

        #region Native

        private const uint FSCTL_SET_SPARSE = 0x000900C4;

        // a sparse file doesn't have to be filled with zeros up to where the download starts
        // (after a seek), best effort: FAT has no sparse files
        private static void MakeSparse(SafeFileHandle handle)
        {
            try
            {
                int returned;
                DeviceIoControl(handle, FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
            }
            catch (Exception) { }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr inBuffer, int inSize,
            IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool MoveFileEx(string existing, string newName, int flags);

        #endregion
    }
}
