using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using YouTube.Streaming;

namespace YouTube.Player.MediaFoundation
{
    /// <summary>
    /// The video file for Media Foundation's MPEG-4 source: an IMFByteStream over the download cache.
    /// Reads wait until the data is downloaded (Starving is raised first, so the player can pause).
    ///
    /// The asynchronous reads run independently, each with a cache reader of its own: the source reads
    /// ahead up to the download edge, and a read waiting there mustn't hold up the reads of data that's
    /// already downloaded (that stalled playback for about a second at a time).
    /// </summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    internal sealed class CacheByteStream : IMFByteStream
    {
        private readonly MediaCache cache;
        private readonly object positionLock = new object();
        private long position;

        private readonly List<CacheReader> readers = new List<CacheReader>(); // reads in progress
        private volatile bool closed;

        public CacheByteStream(MediaCache cache)
        {
            this.cache = cache;
        }

        /// <summary>
        /// A read waits for data that isn't downloaded yet (raised on the reading thread)
        /// </summary>
        public event EventHandler Starving;

        /// <summary>
        /// A read failed: the download gave up (raised on the reading thread)
        /// </summary>
        public event EventHandler<ErrorEventArgs> ReadError;

        // a read of BeginRead; the object of its async result, so EndRead finds it
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        private sealed class ReadRequest
        {
            public long Offset;
            public IntPtr Buffer;
            public int Count;
            public IntPtr Result;   // IMFAsyncResult
            public int Read;
            public int Status;
        }

        public int GetCapabilities(out int capabilities)
        {
            capabilities = MfConst.MFBYTESTREAM_IS_READABLE | MfConst.MFBYTESTREAM_IS_SEEKABLE;
            return MfConst.S_OK;
        }

        public int GetLength(out long length)
        {
            length = cache.Length;
            return MfConst.S_OK;
        }

        public int SetLength(long length)
        {
            return MfConst.E_NOTIMPL;
        }

        public int GetCurrentPosition(out long value)
        {
            lock (positionLock) value = position;
            return MfConst.S_OK;
        }

        public int SetCurrentPosition(long value)
        {
            if (value < 0) return MfConst.E_INVALIDARG;
            lock (positionLock) position = value;
            return MfConst.S_OK;
        }

        public int IsEndOfStream(out int endOfStream)
        {
            lock (positionLock) endOfStream = position >= cache.Length ? 1 : 0;
            return MfConst.S_OK;
        }

        public int Read(IntPtr buffer, int count, out int read)
        {
            read = 0;
            if (buffer == IntPtr.Zero && count > 0) return MfConst.E_POINTER;
            if (closed) return MfConst.MF_E_SHUTDOWN;

            long offset;
            lock (positionLock)
            {
                offset = position;
                count = Clamp(offset, count);
                position += count;
            }

            int status;
            read = ReadAt(offset, buffer, count, out status);
            return status;
        }

        public int BeginRead(IntPtr buffer, int count, IntPtr callback, IntPtr state)
        {
            if (callback == IntPtr.Zero || (buffer == IntPtr.Zero && count > 0)) return MfConst.E_POINTER;
            if (closed) return MfConst.MF_E_SHUTDOWN;

            var request = new ReadRequest { Buffer = buffer };
            lock (positionLock)
            {
                request.Offset = position;
                request.Count = Clamp(position, count);
                position += request.Count;
            }

            // the request is the result's object: EndRead gets it back from there
            var unknown = Marshal.GetIUnknownForObject(request);
            IntPtr result;
            var hr = Mf.MFCreateAsyncResult(unknown, callback, state, out result);
            Marshal.Release(unknown);
            if (hr < 0) return hr;
            request.Result = result;

            ThreadPool.QueueUserWorkItem(delegate { Complete(request); });
            return MfConst.S_OK;
        }

        private void Complete(ReadRequest request)
        {
            request.Read = ReadAt(request.Offset, request.Buffer, request.Count, out request.Status);

            // done (or failed): MF calls EndRead from the callback
            Mf.AsyncResultSetStatus(request.Result, request.Status);
            Mf.MFInvokeCallback(request.Result);
            Marshal.Release(request.Result);
            request.Result = IntPtr.Zero;
        }

        public int EndRead(IntPtr result, out int read)
        {
            read = 0;
            if (result == IntPtr.Zero) return MfConst.E_POINTER;

            IntPtr unknown;
            var hr = Mf.AsyncResultGetObject(result, out unknown);
            if (hr < 0) return hr;

            var request = Marshal.GetObjectForIUnknown(unknown) as ReadRequest;
            Marshal.Release(unknown);
            if (request == null) return MfConst.E_INVALIDARG;

            read = request.Read;
            return request.Status;
        }

        public int Write(IntPtr buffer, int count, out int written)
        {
            written = 0;
            return MfConst.E_NOTIMPL;
        }

        public int BeginWrite(IntPtr buffer, int count, IntPtr callback, IntPtr state)
        {
            return MfConst.E_NOTIMPL;
        }

        public int EndWrite(IntPtr result, out int written)
        {
            written = 0;
            return MfConst.E_NOTIMPL;
        }

        public int Seek(int origin, long offset, int flags, out long newPosition)
        {
            lock (positionLock)
            {
                // msoBegin = 0, msoCurrent = 1
                var target = origin == 1 ? position + offset : offset;
                if (target < 0)
                {
                    newPosition = position;
                    return MfConst.E_INVALIDARG;
                }

                position = target;
                newPosition = target;
            }
            return MfConst.S_OK;
        }

        public int Flush()
        {
            return MfConst.S_OK;
        }

        public int Close()
        {
            Shutdown();
            return MfConst.S_OK;
        }

        /// <summary>
        /// Ends the waiting reads (they fail), and all later ones
        /// </summary>
        public void Shutdown()
        {
            CacheReader[] active;
            lock (readers)
            {
                if (closed) return;
                closed = true;
                active = readers.ToArray();
            }

            foreach (var reader in active) reader.Cancel();
        }

        private int Clamp(long offset, int count)
        {
            var length = cache.Length;
            if (length >= 0) count = (int)Math.Max(0, Math.Min(count, length - offset));
            return Math.Max(0, count);
        }

        // reads count bytes at offset into buffer, waiting for the download
        private int ReadAt(long offset, IntPtr buffer, int count, out int status)
        {
            status = MfConst.S_OK;
            if (count == 0) return 0;

            CacheReader reader;
            lock (readers)
            {
                if (closed)
                {
                    status = MfConst.MF_E_SHUTDOWN;
                    return 0;
                }

                reader = cache.CreateReader();
                readers.Add(reader);
            }

            try
            {
                if (!cache.IsAvailable(offset, count) && Starving != null) Starving(this, EventArgs.Empty);

                var data = new byte[count];
                var read = reader.Read(offset, data, 0, count);
                Marshal.Copy(data, 0, buffer, read);
                return read;
            }
            catch (OperationCanceledException)
            {
                status = MfConst.MF_E_SHUTDOWN;
                return 0;
            }
            catch (Exception ex)
            {
                status = MfConst.HRESULT_READ_FAULT;
                if (!closed && ReadError != null) ReadError(this, new ErrorEventArgs(ex));
                return 0;
            }
            finally
            {
                lock (readers) readers.Remove(reader);
                reader.Close();
            }
        }
    }
}
