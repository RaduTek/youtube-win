using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Threading;
using YouTube.Streaming;

namespace YouTube.Player.DirectShow
{
    /// <summary>
    /// A DirectShow filter graph playing an MP4 file through Mp4SourceFilter: the system decoders,
    /// a windowless video renderer drawing into the host window (EVR, VMR-9, or the default renderer
    /// as a child window), and the DirectSound renderer.
    ///
    /// Used on the UI thread, except for connecting the pins to the EVR and the audio renderer: that runs
    /// on a background thread (through raw pointers), because setting up hardware decoding takes seconds
    /// on some systems (9-11 s on an Atom Z3735G with Windows 8), which froze the window.
    /// </summary>
    internal class GraphPlayer : IPlaybackEngine
    {
        private const int WS_CHILD = 0x40000000;
        private const int WS_CLIPSIBLINGS = 0x04000000;
        private const int WS_CLIPCHILDREN = 0x02000000;

        private object graphObject;
        private IFilterGraph2 graph;
        private IntPtr graphPointer; // IFilterGraph2, for the background thread
        private IMediaControl control;
        private IMediaEventEx events;
        private IMediaSeeking seeking;
        private IBasicAudio basicAudio;

        private Mp4SourceFilter source;
        private IntPtr sourceFilter;

        private IntPtr videoRenderer, audioRenderer;
        private IMFVideoDisplayControl evr;
        private IntPtr evrDisplay;   // set up on the background thread, wrapped as evr on the UI thread
        private IVMRWindowlessControl9 vmr;
        private IVideoWindow videoWindow;

        private readonly IntPtr hwnd;
        private int rotCookie;

        // the position is read on a thread of its own: the graph's GetCurrentPosition waits while the graph
        // is changing state (until the renderers get their first frames when starting or after a seek),
        // which froze the whole window for seconds when called from the UI thread
        private Thread positionThread;
        private volatile bool closing;
        private long position;      // last known position (100 ns), read with Interlocked
        private int seekCount;      // positions read before the last seek are stale

        private GraphPlayer(IntPtr hwnd)
        {
            this.hwnd = hwnd;
        }

        public event EventHandler Starving;

        public event EventHandler Ended;

        public int ReadBlockSize
        {
            get { return 1; }
        }

        public event EventHandler<ErrorEventArgs> Error;

        public string Description
        {
            get { return "DirectShow: " + string.Join(", ", GetFilterNames().ToArray()); }
        }

        public bool HasAudio { get; private set; }

        /// <summary>
        /// Which renderer shows the video, for diagnostics
        /// </summary>
        public string VideoRendererName { get; private set; }

        public int VideoWidth { get; private set; }

        public int VideoHeight { get; private set; }

        /// <summary>
        /// Builds the graph, partly on a background thread. Called on the UI thread; done is called on it
        /// with the player, or with the error. Graph events are posted to hwnd as notifyMessage.
        /// </summary>
        public static void BeginBuild(Mp4Demuxer demuxer, MediaCache cache, IntPtr hwnd, int notifyMessage,
            Dispatcher dispatcher, Action<GraphPlayer, Exception> done)
        {
            var player = new GraphPlayer(hwnd);

            try
            {
                player.CreateGraph(demuxer, cache);
            }
            catch (Exception ex)
            {
                player.Dispose();
                done(null, ex);
                return;
            }

            var thread = new Thread(delegate()
            {
                Exception error = null;
                try
                {
                    player.ConnectInBackground();
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
                {
                    if (error == null)
                    {
                        try { player.FinishBuild(notifyMessage); }
                        catch (Exception ex) { error = ex; }
                    }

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
            thread.Name = "Graph build";
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        // UI thread: the graph and the source filter
        private void CreateGraph(Mp4Demuxer demuxer, MediaCache cache)
        {
            graphObject = Activator.CreateInstance(Type.GetTypeFromCLSID(Clsid.FilterGraph));
            graph = (IFilterGraph2)graphObject;
            control = (IMediaControl)graphObject;
            events = (IMediaEventEx)graphObject;
            seeking = (IMediaSeeking)graphObject;
            StartPositionThread();

            source = new Mp4SourceFilter(demuxer, cache);
            source.Starving += delegate { if (Starving != null) Starving(this, EventArgs.Empty); };
            source.StreamError += (s, e) => { if (Error != null) Error(this, e); };
            sourceFilter = Marshal.GetComInterfaceForObject(source, typeof(IBaseFilter));
            Check(graph.AddFilter(sourceFilter, "MP4 Source"), "add the source filter");

            var unknown = Marshal.GetIUnknownForObject(graphObject);
            graphPointer = Native.QueryInterface(unknown, Iid.IFilterGraph2);
            Marshal.Release(unknown);
            if (graphPointer == IntPtr.Zero) throw new InvalidOperationException("The filter graph doesn't support IFilterGraph2.");

            if (demuxer.Video != null)
            {
                VideoWidth = demuxer.Video.Width;
                VideoHeight = demuxer.Video.Height;
            }

            AddPreferredFilters();
        }

        // background thread: only raw pointers here (the RCWs belong to the UI thread). The graph manager,
        // the renderers and the decoders are free-threaded, and the source filter's pins are managed (agile).
        private void ConnectInBackground()
        {
            foreach (var pin in source.Pins)
            {
                var pinPointer = Marshal.GetComInterfaceForObject(pin, typeof(IPin));
                try
                {
                    if (pin.Track.Kind == TrackKind.Video)
                    {
                        // Vista and later: EVR (hardware acceleration through DXVA2). XP: VMR-9, on the UI thread
                        if (Environment.OSVersion.Version.Major >= 6)
                        {
                            TryEvr(pinPointer);
                        }
                    }
                    else
                    {
                        HasAudio = TryAudio(pinPointer);
                    }
                }
                finally
                {
                    Marshal.Release(pinPointer);
                }
            }
        }

        private bool TryEvr(IntPtr pin)
        {
            var renderer = Native.CreateInstance(Clsid.EnhancedVideoRenderer, Iid.IBaseFilter);
            if (renderer == IntPtr.Zero) return false;

            if (Native.GraphAddFilter(graphPointer, renderer, "EVR") < 0)
            {
                Native.Release(ref renderer);
                return false;
            }

            bool configured;
            configured = ConfigureEvr(renderer);

            int hr = -1;
            if (configured)
            {
                hr = Native.GraphRenderEx(graphPointer, pin, RenderExFlags.RenderToExistingRenderers);
            }

            if (configured && hr >= 0)
            {
                videoRenderer = renderer;
                VideoRendererName = "EVR";
                return true;
            }

            // the decoders the attempt left behind are removed on the UI thread
            Native.Release(ref evrDisplay);
            Native.GraphRemoveFilter(graphPointer, renderer);
            Native.Release(ref renderer);
            return false;
        }

        // windowless, drawing into the host window, keeping the aspect ratio
        private bool ConfigureEvr(IntPtr renderer)
        {
            var getService = Native.QueryInterface(renderer, Iid.IMFGetService);
            if (getService == IntPtr.Zero) return false;

            try
            {
                IntPtr display;
                if (Native.GetService(getService, Iid.MR_VIDEO_RENDER_SERVICE, Iid.IMFVideoDisplayControl, out display) < 0
                    || display == IntPtr.Zero)
                    return false;

                evrDisplay = display;
                return Native.DisplaySetVideoWindow(display, hwnd) >= 0
                    && Native.DisplaySetAspectRatioMode(display, Evr.AspectRatioPreservePicture) >= 0
                    && Native.DisplaySetBorderColor(display, 0) >= 0;
            }
            finally
            {
                Native.Release(ref getService);
            }
        }

        private bool TryAudio(IntPtr pin)
        {
            audioRenderer = Native.CreateInstance(Clsid.DSoundRender, Iid.IBaseFilter);
            if (audioRenderer != IntPtr.Zero && Native.GraphAddFilter(graphPointer, audioRenderer, "Audio Renderer") >= 0)
            {
                if (Native.GraphRenderEx(graphPointer, pin, RenderExFlags.RenderToExistingRenderers) >= 0)
                    return true;

                Native.GraphRemoveFilter(graphPointer, audioRenderer);
            }

            Native.Release(ref audioRenderer);

            // no sound device, or no decoder: play without sound
            Debug.WriteLine("Audio can't be rendered");
            return false;
        }

        // UI thread: the EVR interface, or the other renderers if the EVR wasn't used
        private void FinishBuild(int notifyMessage)
        {
            if (evrDisplay != IntPtr.Zero)
            {
                evr = (IMFVideoDisplayControl)Marshal.GetObjectForIUnknown(evrDisplay);
                Native.Release(ref evrDisplay);
            }

            foreach (var pin in source.Pins)
            {
                if (pin.Track.Kind == TrackKind.Video && videoRenderer == IntPtr.Zero)
                {
                    RemoveUnconnectedFilters();
                    RenderVideo(pin);
                }
            }

            RemoveUnconnectedFilters();

            Check(events.SetNotifyWindow(hwnd, notifyMessage, IntPtr.Zero), "set the notify window");
            basicAudio = graphObject as IBasicAudio;

            AddToRot();
        }

        // Debug builds: filters (CLSIDs separated by ';') to add before rendering, so they're tried first.
        // To test the Windows decoders on a system with others installed (LAV, ffdshow):
        // YOUTUBE_PREFER_FILTERS={212690FB-83E5-4526-8FD7-74478B7939CD};{E1F1A0B8-BEEE-490D-BA7C-066C40B5E2B9}
        [Conditional("DEBUG")]
        private void AddPreferredFilters()
        {
            var setting = Environment.GetEnvironmentVariable("YOUTUBE_PREFER_FILTERS");
            if (string.IsNullOrEmpty(setting)) return;

            foreach (var part in setting.Split(';'))
            {
                try
                {
                    var filter = Native.CreateInstance(new Guid(part.Trim()), Iid.IBaseFilter);
                    if (filter == IntPtr.Zero) continue;

                    graph.AddFilter(filter, part.Trim());
                    Marshal.Release(filter);
                }
                catch (FormatException) { }
            }
        }

        private void RenderVideo(Mp4OutputPin pin)
        {
            var pinPointer = Marshal.GetComInterfaceForObject(pin, typeof(IPin));

            try
            {
                // (the EVR was tried in the background)
                // XP: VMR-9 (DXVA1 with decoders that support it)
                if (TryRenderWith(pinPointer, Clsid.VideoMixingRenderer9, "VMR-9", ConfigureVmr))
                    return;

                // whatever the graph picks, in a child window of the host
                if (graph.Render(pinPointer) >= 0)
                {
                    videoWindow = graphObject as IVideoWindow;
                    if (videoWindow != null)
                    {
                        videoWindow.put_Owner(hwnd);
                        videoWindow.put_WindowStyle(WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN);
                        videoWindow.put_MessageDrain(hwnd);
                        videoWindow.put_Visible(-1);
                    }
                    VideoRendererName = "Default";
                    return;
                }

                throw new InvalidOperationException(
                    "The video can't be decoded. An H.264 (or MPEG-4) DirectShow decoder is needed.");
            }
            finally
            {
                Marshal.Release(pinPointer);
            }
        }

        private bool TryRenderWith(IntPtr pin, Guid clsid, string name, Func<IntPtr, bool> configure)
        {
            var renderer = Native.CreateInstance(clsid, Iid.IBaseFilter);
            if (renderer == IntPtr.Zero) return false;

            if (graph.AddFilter(renderer, name) < 0)
            {
                Marshal.Release(renderer);
                return false;
            }

            bool configured;
            configured = configure(renderer);

            int hr = -1;
            if (configured)
            {
                hr = graph.RenderEx(pin, RenderExFlags.RenderToExistingRenderers, IntPtr.Zero);
            }

            if (configured && hr >= 0)
            {
                videoRenderer = renderer;
                VideoRendererName = name;
                return true;
            }

            // remove it, and the decoders the attempt left behind
            ReleaseRendererInterfaces();
            graph.RemoveFilter(renderer);
            Marshal.Release(renderer);
            RemoveUnconnectedFilters();
            return false;
        }

        private bool ConfigureVmr(IntPtr renderer)
        {
            try
            {
                var config = (IVMRFilterConfig9)Marshal.GetObjectForIUnknown(renderer);
                if (config.SetRenderingMode(Vmr9.ModeWindowless) < 0) return false;

                vmr = (IVMRWindowlessControl9)config;
                vmr.SetVideoClippingWindow(hwnd);
                vmr.SetAspectRatioMode(Vmr9.AspectRatioLetterBox);
                vmr.SetBorderColor(0);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void ReleaseRendererInterfaces()
        {
            if (evr != null)
            {
                Marshal.ReleaseComObject(evr);
                evr = null;
            }

            if (vmr != null)
            {
                Marshal.ReleaseComObject(vmr);
                vmr = null;
            }
        }

        // decoders added by a failed render attempt
        private void RemoveUnconnectedFilters()
        {
            IntPtr enumFilters;
            if (graph.EnumFilters(out enumFilters) < 0 || enumFilters == IntPtr.Zero) return;

            var filters = new List<IntPtr>();
            try
            {
                var enumerator = (IEnumFiltersRaw)Marshal.GetObjectForIUnknown(enumFilters);
                var buffer = Marshal.AllocCoTaskMem(IntPtr.Size);
                try
                {
                    int fetched;
                    while (enumerator.Next(1, buffer, out fetched) == HResult.S_OK && fetched == 1)
                        filters.Add(Marshal.ReadIntPtr(buffer));
                }
                finally
                {
                    Marshal.FreeCoTaskMem(buffer);
                    Marshal.ReleaseComObject(enumerator);
                }
            }
            finally
            {
                Marshal.Release(enumFilters);
            }

            foreach (var filter in filters)
            {
                if (filter != sourceFilter && !IsSameObject(filter, sourceFilter) && !HasConnectedPin(filter))
                    graph.RemoveFilter(filter);
                Marshal.Release(filter);
            }
        }

        /// <summary>
        /// Names of the filters in the graph (diagnostics: which decoders were picked)
        /// </summary>
        public List<string> GetFilterNames()
        {
            var names = new List<string>();

            IntPtr enumFilters;
            if (graph == null || graph.EnumFilters(out enumFilters) < 0 || enumFilters == IntPtr.Zero) return names;

            var enumerator = (IEnumFiltersRaw)Marshal.GetObjectForIUnknown(enumFilters);
            Marshal.Release(enumFilters);

            var buffer = Marshal.AllocCoTaskMem(IntPtr.Size);
            var info = Marshal.AllocCoTaskMem(256 + IntPtr.Size);
            try
            {
                int fetched;
                while (enumerator.Next(1, buffer, out fetched) == HResult.S_OK && fetched == 1)
                {
                    var filter = Marshal.ReadIntPtr(buffer);
                    if (IsSameObject(filter, sourceFilter))
                    {
                        names.Add("MP4 Source");
                    }
                    else
                    {
                        var baseFilter = (IBaseFilter)Marshal.GetObjectForIUnknown(filter);
                        if (baseFilter.QueryFilterInfo(info) >= 0)
                        {
                            names.Add(Marshal.PtrToStringUni(info));
                            var graphPointer = Marshal.ReadIntPtr(info, 256);
                            if (graphPointer != IntPtr.Zero) Marshal.Release(graphPointer);
                        }
                        Marshal.ReleaseComObject(baseFilter);
                    }
                    Marshal.Release(filter);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(buffer);
                Marshal.FreeCoTaskMem(info);
                Marshal.ReleaseComObject(enumerator);
            }

            return names;
        }

        private static bool IsSameObject(IntPtr a, IntPtr b)
        {
            var ua = Native.QueryInterface(a, Iid.IUnknown);
            var ub = Native.QueryInterface(b, Iid.IUnknown);
            var same = ua == ub;
            Native.Release(ref ua);
            Native.Release(ref ub);
            return same;
        }

        private static bool HasConnectedPin(IntPtr filter)
        {
            var baseFilter = (IBaseFilter)Marshal.GetObjectForIUnknown(filter);
            try
            {
                IntPtr enumPins;
                if (baseFilter.EnumPins(out enumPins) < 0 || enumPins == IntPtr.Zero) return false;

                var enumerator = (IEnumPins)Marshal.GetObjectForIUnknown(enumPins);
                Marshal.Release(enumPins);

                var buffer = Marshal.AllocCoTaskMem(IntPtr.Size);
                var fetchedBuffer = Marshal.AllocCoTaskMem(4);
                try
                {
                    while (enumerator.Next(1, buffer, fetchedBuffer) == HResult.S_OK)
                    {
                        var pin = Marshal.ReadIntPtr(buffer);
                        var pinObject = (IPin)Marshal.GetObjectForIUnknown(pin);
                        Marshal.Release(pin);

                        IntPtr other;
                        var connected = pinObject.ConnectedTo(out other) == HResult.S_OK && other != IntPtr.Zero;
                        if (other != IntPtr.Zero) Marshal.Release(other);
                        Marshal.ReleaseComObject(pinObject);

                        if (connected) return true;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(buffer);
                    Marshal.FreeCoTaskMem(fetchedBuffer);
                    Marshal.ReleaseComObject(enumerator);
                }

                return false;
            }
            finally
            {
                Marshal.ReleaseComObject(baseFilter);
            }
        }

        private static void Check(int hr, string what)
        {
            if (hr < 0) throw new COMException("Could not " + what + ".", hr);
        }

        #region Playback

        public void Run()
        {
            control.Run();
        }

        public void Pause()
        {
            control.Pause();
        }

        public void Stop()
        {
            control.Stop();
        }

        /// <summary>
        /// Position (100 ns). Reading it never waits: it's the last position the graph reported
        /// (within 100 ms), or the position of the last seek.
        /// </summary>
        public long Position
        {
            get
            {
                return Interlocked.Read(ref position);
            }
            set
            {
                Interlocked.Increment(ref seekCount);
                Interlocked.Exchange(ref position, value);

                var buffer = Marshal.AllocCoTaskMem(8);
                try
                {
                    Marshal.WriteInt64(buffer, value);
                    seeking.SetPositions(buffer, SeekingFlags.AbsolutePositioning, IntPtr.Zero, SeekingFlags.NoPositioning);

                    // a read that overlapped the seek may have the old position
                    Interlocked.Increment(ref seekCount);
                    Interlocked.Exchange(ref position, value);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(buffer);
                }
            }
        }

        /// <summary>
        /// Volume in hundredths of a decibel: -10000 (silence) to 0 (full)
        /// </summary>
        public void SetVolume(int volume)
        {
            if (basicAudio != null && HasAudio)
                basicAudio.put_Volume(Math.Max(-10000, Math.Min(0, volume)));
        }

        /// <summary>
        /// The notify message: the graph has events
        /// </summary>
        public void HandleNotify()
        {
            if (events == null) return;

            int code;
            IntPtr param1, param2;
            while (events != null && events.GetEvent(out code, out param1, out param2, 0) == HResult.S_OK)
            {
                events.FreeEventParams(code, param1, param2);

                switch (code)
                {
                    case EventCode.Complete:
                        if (Ended != null) Ended(this, EventArgs.Empty);
                        break;

                    case EventCode.ErrorAbort:
                    case EventCode.ErrorAbortEx:
                    case EventCode.UserAbort:
                        if (Error != null)
                            Error(this, new ErrorEventArgs(new InvalidOperationException("Playback stopped (event " + code + ").")));
                        return;
                }
            }
        }

        #endregion

        #region Video window

        /// <summary>
        /// The host window was resized: the video fills it, letterboxed
        /// </summary>
        public void SetVideoRect(int width, int height)
        {
            var rect = new RECT(0, 0, width, height);

            if (evr != null)
            {
                evr.SetVideoPosition(IntPtr.Zero, ref rect);
            }
            else if (vmr != null)
            {
                vmr.SetVideoPosition(IntPtr.Zero, ref rect);
            }
            else if (videoWindow != null)
            {
                // the default renderer stretches: keep the aspect ratio ourselves
                var box = Letterbox(width, height);
                videoWindow.SetWindowPosition(box.left, box.top, box.right - box.left, box.bottom - box.top);
            }
        }

        private RECT Letterbox(int width, int height)
        {
            if (VideoWidth <= 0 || VideoHeight <= 0 || width <= 0 || height <= 0)
                return new RECT(0, 0, width, height);

            var scale = Math.Min(width / (double)VideoWidth, height / (double)VideoHeight);
            var w = (int)Math.Round(VideoWidth * scale);
            var h = (int)Math.Round(VideoHeight * scale);
            var x = (width - w) / 2;
            var y = (height - h) / 2;
            return new RECT(x, y, x + w, y + h);
        }

        /// <summary>
        /// True if the renderer draws the whole window itself (no background painting needed)
        /// </summary>
        public bool PaintsWindow
        {
            get { return evr != null || vmr != null; }
        }

        public void Repaint(IntPtr hdc)
        {
            try
            {
                if (evr != null) evr.RepaintVideo();
                else if (vmr != null) vmr.RepaintVideo(hwnd, hdc);
            }
            catch (Exception) { }
        }

        public void DisplayModeChanged()
        {
            try
            {
                if (vmr != null) vmr.DisplayModeChanged();
            }
            catch (Exception) { }
        }

        #endregion

        #region Running object table (GraphEdit / GraphStudioNext: connect to remote graph)

        [Conditional("DEBUG")]
        private void AddToRot()
        {
            try
            {
                IRunningObjectTable rot;
                if (GetRunningObjectTable(0, out rot) != 0) return;

                var unknown = Marshal.GetIUnknownForObject(graphObject);
                var name = string.Format("FilterGraph {0:x8} pid {1:x8}", unknown.ToInt64(), Process.GetCurrentProcess().Id);
                Marshal.Release(unknown);

                IMoniker moniker;
                if (CreateItemMoniker("!", name, out moniker) != 0) return;

                rotCookie = rot.Register(1, graphObject, moniker); // ROTFLAGS_REGISTRATIONKEEPSALIVE
            }
            catch (Exception) { }
        }

        private void RemoveFromRot()
        {
            if (rotCookie == 0) return;

            try
            {
                IRunningObjectTable rot;
                if (GetRunningObjectTable(0, out rot) == 0) rot.Revoke(rotCookie);
            }
            catch (Exception) { }

            rotCookie = 0;
        }

        [DllImport("ole32.dll")]
        private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable rot);

        [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
        private static extern int CreateItemMoniker(string delimiter, string item, out IMoniker moniker);

        #endregion

        private void StartPositionThread()
        {
            // the graph manager is free-threaded: its own pointer can be called from any thread.
            // The thread holds a reference until it ends, so a call still waiting when the graph is
            // disposed can't outlive the object.
            var unknown = Marshal.GetIUnknownForObject(graphObject);
            var seekingPointer = Native.QueryInterface(unknown, Iid.IMediaSeeking);
            Marshal.Release(unknown);
            if (seekingPointer == IntPtr.Zero) return;

            positionThread = new Thread(delegate()
            {
                try
                {
                    while (!closing)
                    {
                        var seeks = Thread.VolatileRead(ref seekCount);

                        long current;
                        if (Native.SeekingGetCurrentPosition(seekingPointer, out current) >= 0
                            && seeks == Thread.VolatileRead(ref seekCount) && !closing)
                        {
                            Interlocked.Exchange(ref position, current);
                        }

                        Thread.Sleep(100);
                    }
                }
                finally
                {
                    Marshal.Release(seekingPointer);
                }
            });
            positionThread.Name = "Graph position";
            positionThread.IsBackground = true;
            positionThread.Start();
        }

        public void Dispose()
        {
            DisposeGraph();
        }

        private void DisposeGraph()
        {
            closing = true;
            RemoveFromRot();

            if (control != null)
            {
                try { control.Stop(); }
                catch (Exception) { }
            }

            if (events != null)
            {
                try { events.SetNotifyWindow(IntPtr.Zero, 0, IntPtr.Zero); }
                catch (Exception) { }
            }

            if (videoWindow != null)
            {
                try
                {
                    videoWindow.put_Visible(0);
                    videoWindow.put_Owner(IntPtr.Zero);
                }
                catch (Exception) { }
            }

            ReleaseRendererInterfaces();
            Native.Release(ref evrDisplay);
            Native.Release(ref graphPointer);

            // the graph disconnects and releases the filters when it goes away
            Native.Release(ref videoRenderer);
            Native.Release(ref audioRenderer);

            if (graphObject != null)
            {
                Marshal.FinalReleaseComObject(graphObject);
                graphObject = null;
            }

            graph = null;
            control = null;
            events = null;
            seeking = null;
            basicAudio = null;
            videoWindow = null;

            if (source != null)
            {
                source.Close();
                source = null;
            }

            Native.Release(ref sourceFilter);
        }
    }

    // IEnumFilters, with the filters as raw pointers
    [ComImport, Guid("56a86893-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumFiltersRaw
    {
        [PreserveSig] int Next(int count, IntPtr filters, out int fetched);
        [PreserveSig] int Skip(int count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IntPtr enumFilters);
    }
}
