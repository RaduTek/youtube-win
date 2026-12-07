using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using YouTube.Streaming;

namespace YouTube.Player.DirectShow
{
    /// <summary>
    /// DirectShow source filter for an MP4 file in a MediaCache: one output pin per track (video, audio),
    /// each with a thread pushing the track's samples downstream, in decode order, from the seek position.
    ///
    /// Reads block until the data is downloaded; Starving is raised first, so the player can pause the
    /// graph while it waits (the clock would otherwise run ahead of the data).
    ///
    /// Seeking is done through the pins' IMediaSeeking (the renderers pass it upstream), by the first pin
    /// only: the filter graph manager sends the same seek through every renderer.
    /// </summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class Mp4SourceFilter : IBaseFilter, IMediaFilter, IPersist
    {
        private readonly object filterLock = new object();
        private readonly List<Mp4OutputPin> pins = new List<Mp4OutputPin>();

        private FilterState state = FilterState.Stopped;
        private IntPtr graph; // not AddRef'd, the graph holds us
        private IntPtr clock;
        private string name = "MP4 Source";

        private long startTime;  // seek position (100 ns)
        private long stopTime;

        internal Mp4SourceFilter(Mp4Demuxer demuxer, MediaCache cache)
        {
            Demuxer = demuxer;
            Cache = cache;
            stopTime = demuxer.Duration;

            if (demuxer.Video != null)
            {
                var formats = TrackFormats.For(demuxer.Video);
                if (formats.Count > 0) pins.Add(new Mp4OutputPin(this, demuxer.Video, "Video", formats));
            }

            if (demuxer.Audio != null)
            {
                var formats = TrackFormats.For(demuxer.Audio);
                if (formats.Count > 0) pins.Add(new Mp4OutputPin(this, demuxer.Audio, "Audio", formats));
            }

            if (pins.Count == 0) throw new InvalidDataException("The video's formats aren't supported.");

            pins[0].IsSeekingPin = true;
        }

        internal Mp4Demuxer Demuxer { get; private set; }

        internal MediaCache Cache { get; private set; }

        internal object Lock
        {
            get { return filterLock; }
        }

        internal FilterState State
        {
            get { return state; }
        }

        internal long StartTime
        {
            get { return startTime; }
        }

        internal long StopTime
        {
            get { return stopTime; }
        }

        public IList<Mp4OutputPin> Pins
        {
            get { return pins.AsReadOnly(); }
        }

        /// <summary>
        /// A pin is about to wait for data that isn't downloaded (raised on its streaming thread)
        /// </summary>
        public event EventHandler Starving;

        /// <summary>
        /// Reading the file failed (download error), raised on a streaming thread
        /// </summary>
        public event EventHandler<ErrorEventArgs> StreamError;

        internal void OnStarving()
        {
            var handler = Starving;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        internal void OnStreamError(Exception ex)
        {
            var handler = StreamError;
            if (handler != null) handler(this, new ErrorEventArgs(ex));
        }

        #region IPersist, IMediaFilter, IBaseFilter

        public int GetClassID(out Guid clsid)
        {
            clsid = Clsid.Mp4Source;
            return HResult.S_OK;
        }

        public int Stop()
        {
            lock (filterLock)
            {
                if (state == FilterState.Stopped) return HResult.S_OK;

                // decommitting unblocks the streaming threads waiting for buffers
                foreach (var pin in pins) pin.Inactive();
                foreach (var pin in pins) pin.StopStreaming();

                state = FilterState.Stopped;
                return HResult.S_OK;
            }
        }

        public int Pause()
        {
            lock (filterLock)
            {
                if (state == FilterState.Stopped)
                {
                    foreach (var pin in pins)
                    {
                        var hr = pin.Active();
                        if (HResult.Failed(hr)) return hr;
                    }

                    foreach (var pin in pins) pin.StartStreaming(startTime);
                }

                state = FilterState.Paused;
                return HResult.S_OK;
            }
        }

        public int Run(long start)
        {
            lock (filterLock)
            {
                if (state == FilterState.Stopped)
                {
                    var hr = Pause();
                    if (HResult.Failed(hr)) return hr;
                }

                state = FilterState.Running;
                return HResult.S_OK;
            }
        }

        public int GetState(int timeoutMs, out FilterState filterState)
        {
            filterState = state;
            return HResult.S_OK;
        }

        public int SetSyncSource(IntPtr newClock)
        {
            lock (filterLock)
            {
                if (newClock != IntPtr.Zero) Marshal.AddRef(newClock);
                Native.Release(ref clock);
                clock = newClock;
                return HResult.S_OK;
            }
        }

        public int GetSyncSource(out IntPtr result)
        {
            lock (filterLock)
            {
                result = clock;
                if (result != IntPtr.Zero) Marshal.AddRef(result);
                return HResult.S_OK;
            }
        }

        public int EnumPins(out IntPtr enumPins)
        {
            enumPins = Marshal.GetComInterfaceForObject(new PinEnumerator(pins, 0), typeof(IEnumPins));
            return HResult.S_OK;
        }

        public int FindPin(string id, out IntPtr pin)
        {
            foreach (var p in pins)
            {
                if (p.Name == id)
                {
                    pin = Marshal.GetComInterfaceForObject(p, typeof(IPin));
                    return HResult.S_OK;
                }
            }

            pin = IntPtr.Zero;
            return HResult.VFW_E_NOT_FOUND;
        }

        // FILTER_INFO: WCHAR achName[128], IFilterGraph *pGraph
        public int QueryFilterInfo(IntPtr info)
        {
            if (info == IntPtr.Zero) return HResult.E_POINTER;

            WriteName(info, name);

            if (graph != IntPtr.Zero) Marshal.AddRef(graph);
            Marshal.WriteIntPtr(info, 256, graph);
            return HResult.S_OK;
        }

        public int JoinFilterGraph(IntPtr newGraph, string newName)
        {
            lock (filterLock)
            {
                graph = newGraph;
                if (newName != null) name = newName;
                return HResult.S_OK;
            }
        }

        public int QueryVendorInfo(out IntPtr vendorInfo)
        {
            vendorInfo = IntPtr.Zero;
            return HResult.E_NOTIMPL;
        }

        #endregion

        #region Seeking (through the pins)

        internal int SetPositions(Mp4OutputPin caller, IntPtr current, int currentFlags, IntPtr stop, int stopFlags)
        {
            var positioning = currentFlags & SeekingFlags.PositioningBitsMask;
            var stopPositioning = stopFlags & SeekingFlags.PositioningBitsMask;

            lock (filterLock)
            {
                var newStart = startTime;
                if (positioning == SeekingFlags.AbsolutePositioning && current != IntPtr.Zero)
                    newStart = Marshal.ReadInt64(current);
                else if (positioning == SeekingFlags.RelativePositioning && current != IntPtr.Zero)
                    newStart = startTime + Marshal.ReadInt64(current);

                if (stopPositioning == SeekingFlags.AbsolutePositioning && stop != IntPtr.Zero)
                    stopTime = Math.Min(Demuxer.Duration, Marshal.ReadInt64(stop));
                else if (stopPositioning == SeekingFlags.RelativePositioning && stop != IntPtr.Zero)
                    stopTime = Math.Min(Demuxer.Duration, stopTime + Marshal.ReadInt64(stop));

                newStart = Math.Max(0, Math.Min(newStart, Demuxer.Duration));

                // the same seek comes through every renderer, in any order: all of them report the new
                // position (the graph takes it from the first one), only one pin carries it out
                if (positioning != SeekingFlags.NoPositioning)
                {
                    if (caller.IsSeekingPin)
                        Seek(newStart);
                    else
                        startTime = newStart;
                }

                if ((currentFlags & SeekingFlags.ReturnTime) != 0 && current != IntPtr.Zero)
                    Marshal.WriteInt64(current, startTime);
                if ((stopFlags & SeekingFlags.ReturnTime) != 0 && stop != IntPtr.Zero)
                    Marshal.WriteInt64(stop, stopTime);

                return HResult.S_OK;
            }
        }

        // flush everything downstream and start pushing again from the new position
        private void Seek(long position)
        {
            if (state == FilterState.Stopped)
            {
                startTime = position;
                return;
            }

            foreach (var pin in pins) pin.BeginStopStreaming();
            foreach (var pin in pins) pin.DeliverBeginFlush();
            foreach (var pin in pins) pin.StopStreaming();
            foreach (var pin in pins) pin.DeliverEndFlush();

            startTime = position;

            foreach (var pin in pins) pin.StartStreaming(startTime);
        }

        #endregion

        /// <summary>
        /// Releases the pins' connections and readers (after the graph is stopped and torn down)
        /// </summary>
        public void Close()
        {
            Stop();
            foreach (var pin in pins) pin.Close();
            Native.Release(ref clock);
        }

        internal static void WriteName(IntPtr destination, string text)
        {
            var chars = (text ?? "").ToCharArray();
            var count = Math.Min(chars.Length, 127);
            Marshal.Copy(chars, 0, destination, count);
            Marshal.WriteInt16(destination, count * 2, 0);
        }
    }

    /// <summary>
    /// Output pin for one track: media type negotiation, allocator, and the streaming thread
    /// </summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class Mp4OutputPin : IPin, IMediaSeeking
    {
        private readonly Mp4SourceFilter filter;
        private readonly Mp4Track track;
        private readonly List<TrackFormat> formats;

        private IntPtr connected, memInput, allocator;
        private TrackFormat format;

        private CacheReader reader;
        private Thread thread;
        private volatile bool stopping;

        internal Mp4OutputPin(Mp4SourceFilter filter, Mp4Track track, string name, List<TrackFormat> formats)
        {
            this.filter = filter;
            this.track = track;
            this.formats = formats;
            Name = name;
        }

        public string Name { get; private set; }

        internal bool IsSeekingPin { get; set; }

        public bool IsConnected
        {
            get { return connected != IntPtr.Zero; }
        }

        internal Mp4Track Track
        {
            get { return track; }
        }

        /// <summary>
        /// The connected media type's subtype (for diagnostics)
        /// </summary>
        public Guid ConnectedSubtype
        {
            get { return format != null ? format.Type.Sub : Guid.Empty; }
        }

        #region IPin

        public int Connect(IntPtr receivePin, IntPtr mediaType)
        {
            if (receivePin == IntPtr.Zero) return HResult.E_POINTER;

            lock (filter.Lock)
            {
                if (connected != IntPtr.Zero) return HResult.VFW_E_ALREADY_CONNECTED;
                if (filter.State != FilterState.Stopped) return HResult.VFW_E_NOT_STOPPED;

                var wanted = mediaType != IntPtr.Zero ? MediaType.FromNative(mediaType) : null;

                foreach (var candidate in formats)
                {
                    if (wanted != null && !candidate.Type.Matches(wanted)) continue;
                    if (TryConnect(receivePin, candidate)) return HResult.S_OK;
                }

                return HResult.VFW_E_NO_ACCEPTABLE_TYPES;
            }
        }

        private bool TryConnect(IntPtr receivePin, TrackFormat candidate)
        {
            var self = Marshal.GetComInterfaceForObject(this, typeof(IPin));
            var nativeType = candidate.Type.ToNewNative();
            int hr;

            try
            {
                hr = Native.PinReceiveConnection(receivePin, self, nativeType);
            }
            finally
            {
                MediaType.Delete(nativeType);
                Marshal.Release(self);
            }

            if (hr != HResult.S_OK) return false;

            Marshal.AddRef(receivePin);
            connected = receivePin;
            format = candidate;

            memInput = Native.QueryInterface(receivePin, Iid.IMemInputPin);
            if (memInput != IntPtr.Zero && DecideAllocator()) return true;

            Native.PinDisconnect(receivePin);
            ReleaseConnection();
            return false;
        }

        // the downstream pin's allocator if it has one, our own memory allocator otherwise
        private bool DecideAllocator()
        {
            AllocatorProperties requirements;
            if (Native.MemInputGetAllocatorRequirements(memInput, out requirements) != HResult.S_OK)
                requirements = new AllocatorProperties();

            IntPtr candidate;
            if (Native.MemInputGetAllocator(memInput, out candidate) == HResult.S_OK && candidate != IntPtr.Zero)
            {
                if (SetBufferSize(candidate, requirements) && Native.MemInputNotifyAllocator(memInput, candidate, false) == HResult.S_OK)
                {
                    allocator = candidate;
                    return true;
                }
                Marshal.Release(candidate);
            }

            candidate = Native.CreateInstance(Clsid.MemoryAllocator, Iid.IMemAllocator);
            if (candidate == IntPtr.Zero) return false;

            if (SetBufferSize(candidate, requirements) && Native.MemInputNotifyAllocator(memInput, candidate, false) == HResult.S_OK)
            {
                allocator = candidate;
                return true;
            }

            Marshal.Release(candidate);
            return false;
        }

        private bool SetBufferSize(IntPtr candidate, AllocatorProperties requirements)
        {
            var size = format.MaxSampleSize + 64;

            var request = new AllocatorProperties
            {
                cBuffers = Math.Max(requirements.cBuffers, track.Kind == TrackKind.Video ? 8 : 16),
                cbBuffer = Math.Max(requirements.cbBuffer, size),
                cbAlign = Math.Max(1, requirements.cbAlign),
                cbPrefix = requirements.cbPrefix
            };

            AllocatorProperties actual;
            if (HResult.Failed(Native.AllocatorSetProperties(candidate, ref request, out actual))) return false;

            return actual.cbBuffer >= size && actual.cBuffers > 0;
        }

        private void ReleaseConnection()
        {
            Native.Release(ref allocator);
            Native.Release(ref memInput);
            Native.Release(ref connected);
            format = null;
        }

        public int ReceiveConnection(IntPtr connector, IntPtr mediaType)
        {
            // an output pin
            return HResult.E_UNEXPECTED;
        }

        public int Disconnect()
        {
            lock (filter.Lock)
            {
                if (filter.State != FilterState.Stopped) return HResult.VFW_E_NOT_STOPPED;
                if (connected == IntPtr.Zero) return HResult.S_FALSE;

                ReleaseConnection();
                return HResult.S_OK;
            }
        }

        public int ConnectedTo(out IntPtr pin)
        {
            lock (filter.Lock)
            {
                pin = connected;
                if (pin == IntPtr.Zero) return HResult.VFW_E_NOT_CONNECTED;

                Marshal.AddRef(pin);
                return HResult.S_OK;
            }
        }

        public int ConnectionMediaType(IntPtr mediaType)
        {
            if (mediaType == IntPtr.Zero) return HResult.E_POINTER;

            lock (filter.Lock)
            {
                if (connected == IntPtr.Zero || format == null)
                {
                    new MediaType().WriteTo(mediaType);
                    return HResult.VFW_E_NOT_CONNECTED;
                }

                format.Type.WriteTo(mediaType);
                return HResult.S_OK;
            }
        }

        // PIN_INFO: IBaseFilter *pFilter, PIN_DIRECTION dir, WCHAR achName[128]
        public int QueryPinInfo(IntPtr info)
        {
            if (info == IntPtr.Zero) return HResult.E_POINTER;

            Marshal.WriteIntPtr(info, 0, Marshal.GetComInterfaceForObject(filter, typeof(IBaseFilter)));
            Marshal.WriteInt32(info, IntPtr.Size, 1); // PINDIR_OUTPUT
            Mp4SourceFilter.WriteName(new IntPtr(info.ToInt64() + IntPtr.Size + 4), Name);
            return HResult.S_OK;
        }

        public int QueryDirection(out int direction)
        {
            direction = 1; // PINDIR_OUTPUT
            return HResult.S_OK;
        }

        public int QueryId(out IntPtr id)
        {
            id = Marshal.StringToCoTaskMemUni(Name);
            return HResult.S_OK;
        }

        public int QueryAccept(IntPtr mediaType)
        {
            if (mediaType == IntPtr.Zero) return HResult.E_POINTER;

            var type = MediaType.FromNative(mediaType);
            foreach (var candidate in formats)
            {
                if (candidate.Type.Major == type.Major && candidate.Type.Sub == type.Sub && candidate.Type.Format == type.Format)
                    return HResult.S_OK;
            }

            return HResult.S_FALSE;
        }

        public int EnumMediaTypes(out IntPtr enumMediaTypes)
        {
            var types = new List<MediaType>();
            foreach (var candidate in formats) types.Add(candidate.Type);

            enumMediaTypes = Marshal.GetComInterfaceForObject(new MediaTypeEnumerator(types, 0), typeof(IEnumMediaTypes));
            return HResult.S_OK;
        }

        public int QueryInternalConnections(IntPtr pins, ref int count)
        {
            return HResult.E_NOTIMPL;
        }

        // input pin methods
        public int EndOfStream() { return HResult.E_UNEXPECTED; }
        public int BeginFlush() { return HResult.E_UNEXPECTED; }
        public int EndFlush() { return HResult.E_UNEXPECTED; }
        public int NewSegment(long start, long stop, double rate) { return HResult.E_UNEXPECTED; }

        #endregion

        #region IMediaSeeking (handled by the filter)

        public int GetCapabilities(out int capabilities)
        {
            capabilities = SeekingFlags.CanSeekAbsolute | SeekingFlags.CanSeekForwards | SeekingFlags.CanSeekBackwards
                | SeekingFlags.CanGetCurrentPos | SeekingFlags.CanGetStopPos | SeekingFlags.CanGetDuration;
            return HResult.S_OK;
        }

        public int CheckCapabilities(ref int capabilities)
        {
            int supported;
            GetCapabilities(out supported);

            var requested = capabilities;
            capabilities &= supported;
            return capabilities == requested ? HResult.S_OK : (capabilities != 0 ? HResult.S_FALSE : HResult.E_FAIL);
        }

        public int IsFormatSupported(ref Guid timeFormat)
        {
            return timeFormat == MediaTypes.TimeFormatMediaTime ? HResult.S_OK : HResult.S_FALSE;
        }

        public int QueryPreferredFormat(out Guid timeFormat)
        {
            timeFormat = MediaTypes.TimeFormatMediaTime;
            return HResult.S_OK;
        }

        public int GetTimeFormat(out Guid timeFormat)
        {
            timeFormat = MediaTypes.TimeFormatMediaTime;
            return HResult.S_OK;
        }

        public int IsUsingTimeFormat(ref Guid timeFormat)
        {
            return timeFormat == MediaTypes.TimeFormatMediaTime ? HResult.S_OK : HResult.S_FALSE;
        }

        public int SetTimeFormat(ref Guid timeFormat)
        {
            return timeFormat == MediaTypes.TimeFormatMediaTime ? HResult.S_OK : HResult.E_INVALIDARG;
        }

        public int GetDuration(out long duration)
        {
            duration = filter.Demuxer.Duration;
            return HResult.S_OK;
        }

        public int GetStopPosition(out long stop)
        {
            stop = filter.StopTime;
            return HResult.S_OK;
        }

        public int GetCurrentPosition(out long current)
        {
            current = filter.StartTime;
            return HResult.S_OK;
        }

        public int ConvertTimeFormat(out long target, IntPtr targetFormat, long source, IntPtr sourceFormat)
        {
            target = source;

            if (targetFormat != IntPtr.Zero && ReadGuid(targetFormat) != MediaTypes.TimeFormatMediaTime) return HResult.E_INVALIDARG;
            if (sourceFormat != IntPtr.Zero && ReadGuid(sourceFormat) != MediaTypes.TimeFormatMediaTime) return HResult.E_INVALIDARG;

            return HResult.S_OK;
        }

        private static Guid ReadGuid(IntPtr p)
        {
            return (Guid)Marshal.PtrToStructure(p, typeof(Guid));
        }

        public int SetPositions(IntPtr current, int currentFlags, IntPtr stop, int stopFlags)
        {
            return filter.SetPositions(this, current, currentFlags, stop, stopFlags);
        }

        public int GetPositions(out long current, out long stop)
        {
            current = filter.StartTime;
            stop = filter.StopTime;
            return HResult.S_OK;
        }

        public int GetAvailable(out long earliest, out long latest)
        {
            earliest = 0;
            latest = filter.Demuxer.Duration;
            return HResult.S_OK;
        }

        public int SetRate(double rate)
        {
            return rate == 1.0 ? HResult.S_OK : HResult.E_INVALIDARG;
        }

        public int GetRate(out double rate)
        {
            rate = 1.0;
            return HResult.S_OK;
        }

        public int GetPreroll(out long preroll)
        {
            preroll = 0;
            return HResult.S_OK;
        }

        #endregion

        #region Streaming

        // Stopped -> Paused
        internal int Active()
        {
            if (allocator == IntPtr.Zero) return HResult.S_OK;
            return Native.AllocatorCommit(allocator);
        }

        // -> Stopped: unblocks the streaming thread if it waits for a buffer
        internal void Inactive()
        {
            if (allocator != IntPtr.Zero) Native.AllocatorDecommit(allocator);
        }

        internal void DeliverBeginFlush()
        {
            if (connected != IntPtr.Zero) Native.PinBeginFlush(connected);
        }

        internal void DeliverEndFlush()
        {
            if (connected != IntPtr.Zero) Native.PinEndFlush(connected);
        }

        internal void StartStreaming(long start)
        {
            if (connected == IntPtr.Zero) return;

            if (reader == null) reader = filter.Cache.CreateReader();
            reader.Reset();

            stopping = false;
            thread = new Thread(delegate() { Stream(start); })
            {
                IsBackground = true,
                Name = Name + " streaming"
            };
            thread.Start();
        }

        /// <summary>
        /// Makes a blocked read end (before flushing, which ends a blocked delivery)
        /// </summary>
        internal void BeginStopStreaming()
        {
            stopping = true;
            if (reader != null) reader.Cancel();
        }

        internal void StopStreaming()
        {
            BeginStopStreaming();

            var t = thread;
            if (t != null) t.Join();
            thread = null;
        }

        private void Stream(long start)
        {
            try
            {
                Native.PinNewSegment(connected, start, filter.StopTime, 1.0);

                var index = track.Kind == TrackKind.Video ? track.FindSeekSample(start) : track.FindByDecodeTime(start);
                var buffer = new byte[track.MaxSampleSize + 16];
                var first = true;

                for (; index < track.Count; index++)
                {
                    if (stopping) return;

                    var offset = track.Offsets[index];
                    var size = track.Sizes[index];

                    if (!filter.Cache.IsAvailable(offset, size)) filter.OnStarving();

                    var read = reader.Read(offset, buffer, 0, size);
                    if (read < size) throw new IOException("The video file ends early.");

                    if (stopping) return;

                    IntPtr sample;
                    if (Native.AllocatorGetBuffer(allocator, out sample) != HResult.S_OK || sample == IntPtr.Zero)
                        return; // decommitted: stopping

                    int hr;
                    try
                    {
                        IntPtr data;
                        Native.SampleGetPointer(sample, out data);
                        var capacity = Native.SampleGetSize(sample);

                        var length = TrackFormats.Write(format, track, buffer, size, data, capacity);
                        if (length < 0) continue; // can't happen with the buffer size we asked for

                        var sampleStart = track.Pts[index] - start;
                        var sampleStop = sampleStart + Math.Max(1, track.Durations[index]);

                        Native.SampleSetActualDataLength(sample, length);
                        Native.SampleSetTime(sample, sampleStart, sampleStop);
                        Native.SampleSetSyncPoint(sample, track.IsSync(index));
                        Native.SampleSetDiscontinuity(sample, first);

                        // decoded only to get to the seek position, not shown
                        Native.SampleSetPreroll(sample, track.Kind == TrackKind.Video && sampleStop <= 0);

                        hr = Native.MemInputReceive(memInput, sample);
                    }
                    finally
                    {
                        Marshal.Release(sample);
                    }

                    first = false;

                    // S_FALSE: flushing or stopping; errors are reported by the filter that has them
                    if (hr != HResult.S_OK) return;
                }

                if (!stopping) Native.PinEndOfStream(connected);
            }
            catch (OperationCanceledException)
            {
                // stopping or seeking
            }
            catch (Exception ex)
            {
                if (!stopping) filter.OnStreamError(ex);
            }
            finally
            {
                if (reader != null) reader.Idle();
            }
        }

        internal void Close()
        {
            StopStreaming();

            if (reader != null)
            {
                reader.Close();
                reader = null;
            }

            ReleaseConnection();
        }

        #endregion
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class PinEnumerator : IEnumPins
    {
        private readonly List<Mp4OutputPin> pins;
        private int position;

        internal PinEnumerator(List<Mp4OutputPin> pins, int position)
        {
            this.pins = pins;
            this.position = position;
        }

        public int Next(int count, IntPtr result, IntPtr fetched)
        {
            if (result == IntPtr.Zero) return HResult.E_POINTER;

            var n = 0;
            while (n < count && position < pins.Count)
            {
                Marshal.WriteIntPtr(result, n * IntPtr.Size, Marshal.GetComInterfaceForObject(pins[position], typeof(IPin)));
                n++;
                position++;
            }

            if (fetched != IntPtr.Zero) Marshal.WriteInt32(fetched, n);
            return n == count ? HResult.S_OK : HResult.S_FALSE;
        }

        public int Skip(int count)
        {
            position += count;
            return position <= pins.Count ? HResult.S_OK : HResult.S_FALSE;
        }

        public int Reset()
        {
            position = 0;
            return HResult.S_OK;
        }

        public int Clone(out IntPtr enumPins)
        {
            enumPins = Marshal.GetComInterfaceForObject(new PinEnumerator(pins, position), typeof(IEnumPins));
            return HResult.S_OK;
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class MediaTypeEnumerator : IEnumMediaTypes
    {
        private readonly List<MediaType> types;
        private int position;

        internal MediaTypeEnumerator(List<MediaType> types, int position)
        {
            this.types = types;
            this.position = position;
        }

        public int Next(int count, IntPtr result, IntPtr fetched)
        {
            if (result == IntPtr.Zero) return HResult.E_POINTER;

            var n = 0;
            while (n < count && position < types.Count)
            {
                Marshal.WriteIntPtr(result, n * IntPtr.Size, types[position].ToNewNative());
                n++;
                position++;
            }

            if (fetched != IntPtr.Zero) Marshal.WriteInt32(fetched, n);
            return n == count ? HResult.S_OK : HResult.S_FALSE;
        }

        public int Skip(int count)
        {
            position += count;
            return position <= types.Count ? HResult.S_OK : HResult.S_FALSE;
        }

        public int Reset()
        {
            position = 0;
            return HResult.S_OK;
        }

        public int Clone(out IntPtr enumMediaTypes)
        {
            enumMediaTypes = Marshal.GetComInterfaceForObject(new MediaTypeEnumerator(types, position), typeof(IEnumMediaTypes));
            return HResult.S_OK;
        }
    }
}
