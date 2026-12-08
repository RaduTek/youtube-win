using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using YouTube.Streaming;

namespace YouTube.Player.MediaFoundation
{
    /// <summary>
    /// Plays the video through a Media Foundation session (Windows 7 and later): MF's MPEG-4 source reading
    /// the download cache (CacheByteStream), the system decoders, the EVR drawing into the host window,
    /// and the audio renderer. Same pipeline as Windows Media Player on Windows 7 and later: the hardware
    /// decoding setup is fast there, where DirectShow's Microsoft DTV-DVD decoder took 9-13 s on some
    /// devices (Atom Z3735G).
    ///
    /// All the MF objects are called through raw pointers; the session's events arrive on MF's threads.
    /// </summary>
    internal sealed class MfPlayer : IPlaybackEngine
    {
        private const long Second = 10000000;
        private const int ReadyTimeoutMs = 60000;
        private const int CloseTimeoutMs = 5000;

        private static int startup; // 0: not tried, 1: started, -1: not available

        private readonly IntPtr hwnd;
        private CacheByteStream byteStream;
        private IntPtr byteStreamPointer;
        private IntPtr source;      // IMFMediaSource
        private IntPtr session;     // IMFMediaSession
        private IntPtr clock;       // IMFPresentationClock
        private IntPtr display;     // IMFVideoDisplayControl
        private IntPtr volume;      // IMFSimpleAudioVolume

        private readonly object sessionLock = new object(); // the session pointer, between events and closing
        private EventCallback callback;
        private IntPtr callbackPointer;

        // building: set when the topology is ready, or it failed
        private readonly ManualResetEvent readyEvent = new ManualResetEvent(false);
        private readonly ManualResetEvent closedEvent = new ManualResetEvent(false);
        private volatile int buildError;
        private volatile bool built;
        private volatile bool disposed;
        private volatile bool ended;  // the session stopped at the end: Pause isn't valid until it's started again

        private bool started;       // the session was started (Pause is only valid after that)
        private bool running;
        private long position;      // last position (100 ns)
        private long seekTarget = -1;
        private int seeksPending;   // seeks whose MESessionStarted hasn't arrived (the clock is stale until then)
        private int width, height;

        private MfPlayer(IntPtr hwnd)
        {
            this.hwnd = hwnd;
        }

        public event EventHandler Starving;

        public event EventHandler Ended;

        public int ReadBlockSize
        {
            // the MPEG-4 source reads 256 KB blocks, in order (seen in its reads' offsets and sizes)
            get { return 256 * 1024; }
        }

        public event EventHandler<ErrorEventArgs> Error;

        /// <summary>
        /// Media Foundation can play here (Windows 7 or later, MF started)
        /// </summary>
        public static bool IsAvailable
        {
            get
            {
                if (startup == 0)
                {
                    var version = Environment.OSVersion.Version;
                    var win7 = version.Major > 6 || (version.Major == 6 && version.Minor >= 1);

                    var ok = false;
                    if (win7)
                    {
                        try { ok = Mf.MFStartup(MfConst.MF_VERSION, 0) >= 0; }
                        catch (Exception) { ok = false; } // DllNotFoundException: N editions without the Media Feature Pack
                    }
                    startup = ok ? 1 : -1;
                }
                return startup > 0;
            }
        }

        public string VideoRendererName
        {
            get { return "EVR (Media Foundation)"; }
        }

        public string Description
        {
            get { return "Media Foundation"; }
        }

        /// <summary>
        /// Builds the session on a background thread (opening the source, resolving the decoders and the
        /// renderers). done is called on the UI thread with the player, or with the error.
        /// </summary>
        public static void BeginBuild(MediaCache cache, IntPtr hwnd, Dispatcher dispatcher, Action<MfPlayer, Exception> done)
        {
            var player = new MfPlayer(hwnd);

            var thread = new Thread(delegate()
            {
                Exception error = null;
                try
                {
                    player.Build(cache);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
                {

                    if (error != null)
                    {
                        player.Dispose();
                        done(null, error);
                    }
                    else
                    {
                        done(player, null);
                    }
                });
            });
            thread.Name = "MF build";
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        // build thread
        private void Build(MediaCache cache)
        {
            byteStream = new CacheByteStream(cache);
            byteStream.Starving += delegate { if (Starving != null) Starving(this, EventArgs.Empty); };
            byteStream.ReadError += (s, e) => { if (Error != null && built) Error(this, e); };
            byteStreamPointer = Marshal.GetComInterfaceForObject(byteStream, typeof(IMFByteStream));

            CreateSource();

            IntPtr topology;
            topology = CreateTopology();

            try
            {
                Mf.Check(Mf.MFCreateMediaSession(IntPtr.Zero, out session), "create the session");

                callback = new EventCallback(this);
                callbackPointer = Marshal.GetComInterfaceForObject(callback, typeof(IMFAsyncCallback));
                Mf.Check(Mf.BeginGetEvent(session, callbackPointer, IntPtr.Zero), "get the session events");

                // the session resolves the decoders and creates the renderers on its own threads
                Mf.Check(Mf.SessionSetTopology(session, 0, topology), "set the topology");
                if (!readyEvent.WaitOne(ReadyTimeoutMs, false))
                    throw new TimeoutException("Media Foundation didn't get ready to play.");
            }
            finally
            {
                Mf.Release(ref topology);
            }

            if (buildError != 0) Mf.Check(buildError, "play the video");

            // the renderers exist now
            var service = MfGuid.MR_VIDEO_RENDER_SERVICE;
            var iid = MfGuid.IMFVideoDisplayControl;
            if (Mf.MFGetService(session, ref service, ref iid, out display) >= 0 && display != IntPtr.Zero)
                Mf.DisplaySetBorderColor(display, 0);
            else
                display = IntPtr.Zero;

            service = MfGuid.MR_POLICY_VOLUME_SERVICE;
            iid = MfGuid.IMFSimpleAudioVolume;
            if (Mf.MFGetService(session, ref service, ref iid, out volume) < 0) volume = IntPtr.Zero;

            IntPtr baseClock;
            if (Mf.SessionGetClock(session, out baseClock) >= 0 && baseClock != IntPtr.Zero)
            {
                clock = Mf.QueryInterface(baseClock, MfGuid.IMFPresentationClock);
                Mf.Release(ref baseClock);
            }

            built = true;
        }

        private void CreateSource()
        {
            IntPtr resolver;
            Mf.Check(Mf.MFCreateSourceResolver(out resolver), "create the source resolver");
            try
            {
                // the URL's extension picks the MPEG-4 source
                int objectType;
                IntPtr unknown;
                Mf.Check(Mf.ResolverCreateObjectFromByteStream(resolver, byteStreamPointer, "video.mp4",
                    MfConst.MF_RESOLUTION_MEDIASOURCE, out objectType, out unknown), "open the video");

                source = Mf.QueryInterface(unknown, MfGuid.IMFMediaSource);
                Mf.Release(ref unknown);
                if (source == IntPtr.Zero) throw new InvalidOperationException("Media Foundation didn't open a media source.");
            }
            finally
            {
                Mf.Release(ref resolver);
            }
        }

        // source stream -> renderer, for the video and the audio stream; the session adds the decoders
        private IntPtr CreateTopology()
        {
            IntPtr topology, descriptor = IntPtr.Zero;
            Mf.Check(Mf.MFCreateTopology(out topology), "create the topology");

            try
            {
                Mf.Check(Mf.SourceCreatePresentationDescriptor(source, out descriptor), "describe the video");

                int count;
                Mf.Check(Mf.PdGetStreamDescriptorCount(descriptor, out count), "count the streams");

                bool hasVideo = false, hasAudio = false;
                for (var i = 0; i < count; i++)
                {
                    int selected;
                    IntPtr stream;
                    if (Mf.PdGetStreamDescriptorByIndex(descriptor, i, out selected, out stream) < 0) continue;

                    try
                    {
                        var major = MajorType(stream);
                        IntPtr activate = IntPtr.Zero;

                        if (selected != 0 && major == MfGuid.MFMediaType_Video && !hasVideo)
                        {
                            if (Mf.MFCreateVideoRendererActivate(hwnd, out activate) >= 0) hasVideo = true;
                        }
                        else if (selected != 0 && major == MfGuid.MFMediaType_Audio && !hasAudio)
                        {
                            // no sound device: play without sound
                            if (Mf.MFCreateAudioRendererActivate(out activate) >= 0) hasAudio = true;
                        }

                        if (activate == IntPtr.Zero)
                        {
                            if (selected != 0) Mf.PdDeselectStream(descriptor, i);
                            continue;
                        }

                        try
                        {
                            AddBranch(topology, descriptor, stream, activate);
                        }
                        finally
                        {
                            Mf.Release(ref activate);
                        }
                    }
                    finally
                    {
                        Mf.Release(ref stream);
                    }
                }

                // songs are audio only: there's no video renderer (no display) then
                if (!hasVideo && !hasAudio) throw new InvalidOperationException("The video has no stream Media Foundation can play.");
                return topology;
            }
            catch (Exception)
            {
                Mf.Release(ref topology);
                throw;
            }
            finally
            {
                Mf.Release(ref descriptor);
            }
        }

        private static Guid MajorType(IntPtr stream)
        {
            IntPtr handler;
            if (Mf.SdGetMediaTypeHandler(stream, out handler) < 0) return Guid.Empty;

            Guid major;
            var hr = Mf.HandlerGetMajorType(handler, out major);
            Mf.Release(ref handler);
            return hr >= 0 ? major : Guid.Empty;
        }

        private void AddBranch(IntPtr topology, IntPtr descriptor, IntPtr stream, IntPtr activate)
        {
            IntPtr sourceNode = IntPtr.Zero, outputNode = IntPtr.Zero;
            try
            {
                Mf.Check(Mf.MFCreateTopologyNode(MfConst.MF_TOPOLOGY_SOURCESTREAM_NODE, out sourceNode), "create a source node");
                Mf.Check(Mf.SetUnknown(sourceNode, MfGuid.MF_TOPONODE_SOURCE, source), "set up a source node");
                Mf.Check(Mf.SetUnknown(sourceNode, MfGuid.MF_TOPONODE_PRESENTATION_DESCRIPTOR, descriptor), "set up a source node");
                Mf.Check(Mf.SetUnknown(sourceNode, MfGuid.MF_TOPONODE_STREAM_DESCRIPTOR, stream), "set up a source node");
                Mf.Check(Mf.TopologyAddNode(topology, sourceNode), "add a source node");

                Mf.Check(Mf.MFCreateTopologyNode(MfConst.MF_TOPOLOGY_OUTPUT_NODE, out outputNode), "create an output node");
                Mf.Check(Mf.NodeSetObject(outputNode, activate), "set up an output node");
                Mf.Check(Mf.TopologyAddNode(topology, outputNode), "add an output node");

                Mf.Check(Mf.NodeConnectOutput(sourceNode, 0, outputNode, 0), "connect the nodes");
            }
            finally
            {
                Mf.Release(ref sourceNode);
                Mf.Release(ref outputNode);
            }
        }

        #region Session events (MF threads)

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        private sealed class EventCallback : IMFAsyncCallback
        {
            private readonly MfPlayer player;

            public EventCallback(MfPlayer player)
            {
                this.player = player;
            }

            public int GetParameters(out int flags, out int queue)
            {
                flags = 0;
                queue = 0;
                return MfConst.E_NOTIMPL;
            }

            public int Invoke(IntPtr asyncResult)
            {
                try
                {
                    player.OnSessionEvent(asyncResult);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("Media Foundation event handling failed: " + ex);
                }
                return MfConst.S_OK;
            }
        }

        private void OnSessionEvent(IntPtr asyncResult)
        {
            int type = 0, status = 0, topologyStatus = 0;

            lock (sessionLock)
            {
                if (session == IntPtr.Zero) return;

                IntPtr mediaEvent;
                if (Mf.EndGetEvent(session, asyncResult, out mediaEvent) < 0 || mediaEvent == IntPtr.Zero)
                {
                    closedEvent.Set();
                    readyEvent.Set();
                    return;
                }

                try
                {
                    Mf.EventGetType(mediaEvent, out type);
                    Mf.EventGetStatus(mediaEvent, out status);
                    if (type == MfEvent.MESessionTopologyStatus)
                        Mf.GetUINT32(mediaEvent, MfGuid.MF_EVENT_TOPOLOGY_STATUS, out topologyStatus);
                }
                finally
                {
                    Mf.Release(ref mediaEvent);
                }

                // the next event (none after MESessionClosed)
                if (type != MfEvent.MESessionClosed && Mf.BeginGetEvent(session, callbackPointer, IntPtr.Zero) < 0)
                    closedEvent.Set();
            }

            if (type == MfEvent.MESessionClosed)
            {
                closedEvent.Set();
                return;
            }

            // a failed pause or stop (at the end of the video) isn't a playback error
            if (status < 0 && (type == MfEvent.MESessionPaused || type == MfEvent.MESessionStopped) && built)
                return;

            if (status < 0)
            {
                if (!built)
                {
                    buildError = status;
                    readyEvent.Set();
                }
                else if (!disposed && Error != null)
                {
                    Error(this, new ErrorEventArgs(new COMException("Media Foundation playback failed (event " + type + ").", status)));
                }
                return;
            }

            switch (type)
            {
                case MfEvent.MESessionTopologyStatus:
                    if (topologyStatus == MfConst.MF_TOPOSTATUS_READY) readyEvent.Set();
                    break;

                case MfEvent.MESessionStarted:
                    if (Interlocked.Decrement(ref seeksPending) < 0) Interlocked.Exchange(ref seeksPending, 0);
                    break;

                case MfEvent.MESessionEnded:
                    ended = true;
                    if (!disposed && Ended != null) Ended(this, EventArgs.Empty);
                    break;
            }
        }

        #endregion

        #region Playback (UI thread)

        public void Run()
        {
            // from the current position
            StartAt(-1);
            running = true;
        }

        public void Pause()
        {
            if (!started || ended) return;

            Mf.SessionPause(session);
            running = false;
        }

        public long Position
        {
            get
            {
                if (Thread.VolatileRead(ref seeksPending) > 0 && seekTarget >= 0) return seekTarget;
                if (ended) return position; // the stopped clock says 0

                long time;
                if (started && clock != IntPtr.Zero && Mf.ClockGetTime(clock, out time) >= 0)
                    position = time;
                return position;
            }
            set
            {
                if (session == IntPtr.Zero) return;

                position = value;
                seekTarget = value;
                StartAt(value);

                // Start plays: a seek while paused pauses again (the session shows the frame there)
                if (!running) Mf.SessionPause(session);
            }
        }

        // Start from a position (100 ns), or from the current one (-1)
        private void StartAt(long start)
        {
            var variant = Marshal.AllocCoTaskMem(16); // PROPVARIANT
            try
            {
                for (var i = 0; i < 16; i += 4) Marshal.WriteInt32(variant, i, 0);
                if (start >= 0)
                {
                    Marshal.WriteInt16(variant, 0, MfConst.VT_I8);
                    Marshal.WriteInt64(variant, 8, start);
                    Interlocked.Increment(ref seeksPending);
                }

                ended = false;
                var hr = Mf.SessionStart(session, Guid.Empty, variant);
                if (hr < 0)
                {
                    if (start >= 0) Interlocked.Decrement(ref seeksPending);
                    System.Diagnostics.Debug.WriteLine(string.Format("Media Foundation Start failed: 0x{0:X8}", hr));
                }
                else
                {
                    started = true;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(variant);
            }
        }

        public void SetVolume(int level)
        {
            if (volume == IntPtr.Zero) return;

            // hundredths of a decibel -> amplitude
            var amplitude = level <= -10000 ? 0f : (float)Math.Pow(10, level / 2000.0);
            Mf.VolumeSetMasterVolume(volume, Math.Max(0f, Math.Min(1f, amplitude)));
        }

        public void HandleNotify()
        {
            // the session's events come through its callback
        }

        #endregion

        #region Video window

        public void SetVideoRect(int width, int height)
        {
            this.width = width;
            this.height = height;

            // the EVR keeps the aspect ratio (letterboxed) within the rectangle
            if (display != IntPtr.Zero)
            {
                var rect = new MfRect(0, 0, width, height);
                Mf.DisplaySetVideoPosition(display, ref rect);
            }
        }

        public bool PaintsWindow
        {
            get { return display != IntPtr.Zero; }
        }

        public void Repaint(IntPtr hdc)
        {
            if (display != IntPtr.Zero) Mf.DisplayRepaintVideo(display);
        }

        public void DisplayModeChanged()
        {
        }

        #endregion

        /// <summary>
        /// Closes the session on a background thread (closing waits for the session's MESessionClosed)
        /// </summary>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            // waiting reads end first, so the source isn't stuck in one
            if (byteStream != null) byteStream.Shutdown();

            var closeThread = new Thread(Close) { IsBackground = true, Name = "MF close" };
            closeThread.SetApartmentState(ApartmentState.MTA);
            closeThread.Start();
        }

        private void Close()
        {
            if (session != IntPtr.Zero && Mf.SessionClose(session) >= 0)
                closedEvent.WaitOne(CloseTimeoutMs, false);

            if (source != IntPtr.Zero) Mf.SourceShutdown(source);
            if (session != IntPtr.Zero) Mf.SessionShutdown(session);

            Mf.Release(ref clock);
            Mf.Release(ref display);
            Mf.Release(ref volume);
            Mf.Release(ref source);

            lock (sessionLock) Mf.Release(ref session);

            Mf.Release(ref callbackPointer);
            Mf.Release(ref byteStreamPointer);
        }
    }
}
