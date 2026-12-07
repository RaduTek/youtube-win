using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace YouTube.Player.MediaFoundation
{
    // Minimal Media Foundation interop (Windows 7 and later). The MF objects are called through raw
    // interface pointers (Mf.*), like the DirectShow ones: they're free-threaded, and raw pointers can be
    // used from the UI thread, the build thread and MF's own threads alike.

    internal static class MfGuid
    {
        public static readonly Guid IUnknown = new Guid("00000000-0000-0000-C000-000000000046");
        public static readonly Guid IMFMediaSource = new Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66");
        public static readonly Guid IMFPresentationClock = new Guid("868ce85c-8ea9-4f55-ab82-b009a910a805");
        public static readonly Guid IMFVideoDisplayControl = new Guid("a490b1e4-ab84-4d31-a1b2-181e03b1077a");
        public static readonly Guid IMFSimpleAudioVolume = new Guid("089edf13-cf71-4338-8d13-9e569dbdc319");

        public static readonly Guid MR_VIDEO_RENDER_SERVICE = new Guid("1092a86c-ab1a-459a-a336-831fbc4d11ff");
        public static readonly Guid MR_POLICY_VOLUME_SERVICE = new Guid("1abaa2ac-9d3b-47c6-ab48-c59506de784d");

        public static readonly Guid MF_TOPONODE_SOURCE = new Guid("835c58ec-e075-4bc7-bcba-4de000df9ae6");
        public static readonly Guid MF_TOPONODE_PRESENTATION_DESCRIPTOR = new Guid("835c58ed-e075-4bc7-bcba-4de000df9ae6");
        public static readonly Guid MF_TOPONODE_STREAM_DESCRIPTOR = new Guid("835c58ee-e075-4bc7-bcba-4de000df9ae6");
        public static readonly Guid MF_EVENT_TOPOLOGY_STATUS = new Guid("30c5018d-9a53-454b-ad9e-6d5f8fa7c43b");

        public static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        public static readonly Guid MFMediaType_Audio = new Guid("73647561-0000-0010-8000-00aa00389b71");
    }

    internal static class MfConst
    {
        public const int MF_VERSION = 0x00020070; // Windows 7
        public const int MF_RESOLUTION_MEDIASOURCE = 0x1;
        public const int MF_TOPOLOGY_OUTPUT_NODE = 0;
        public const int MF_TOPOLOGY_SOURCESTREAM_NODE = 1;
        public const int MF_TOPOSTATUS_READY = 100;

        public const int MFBYTESTREAM_IS_READABLE = 0x1;
        public const int MFBYTESTREAM_IS_SEEKABLE = 0x4;

        public const int S_OK = 0;
        public const int S_FALSE = 1;
        public const int E_NOTIMPL = unchecked((int)0x80004001);
        public const int E_INVALIDARG = unchecked((int)0x80070057);
        public const int E_POINTER = unchecked((int)0x80004003);
        public const int E_ABORT = unchecked((int)0x80004004);
        public const int E_FAIL = unchecked((int)0x80004005);
        public const int MF_E_SHUTDOWN = unchecked((int)0xC00D3E85);
        public const int HRESULT_READ_FAULT = unchecked((int)0x8007001E); // ERROR_READ_FAULT

        public const short VT_EMPTY = 0;
        public const short VT_I8 = 20;
    }

    // media event types
    internal static class MfEvent
    {
        public const int MEError = 1;
        public const int MESessionTopologySet = 101;
        public const int MESessionStarted = 103;
        public const int MESessionPaused = 104;
        public const int MESessionStopped = 105;
        public const int MESessionClosed = 106;
        public const int MESessionEnded = 107;
        public const int MESessionTopologyStatus = 111;
    }

    /// <summary>
    /// IMFAsyncCallback, implemented by us (session events, byte stream reads)
    /// </summary>
    [ComImport, Guid("a27003cf-2354-4f2a-8d6a-ab7cff15437e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFAsyncCallback
    {
        [PreserveSig] int GetParameters(out int flags, out int queue);
        [PreserveSig] int Invoke(IntPtr asyncResult);
    }

    /// <summary>
    /// IMFByteStream, implemented by us over the download cache
    /// </summary>
    [ComImport, Guid("ad4c1b00-4bf7-422f-9175-756693d9130d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFByteStream
    {
        [PreserveSig] int GetCapabilities(out int capabilities);
        [PreserveSig] int GetLength(out long length);
        [PreserveSig] int SetLength(long length);
        [PreserveSig] int GetCurrentPosition(out long position);
        [PreserveSig] int SetCurrentPosition(long position);
        [PreserveSig] int IsEndOfStream(out int endOfStream);
        [PreserveSig] int Read(IntPtr buffer, int count, out int read);
        [PreserveSig] int BeginRead(IntPtr buffer, int count, IntPtr callback, IntPtr state);
        [PreserveSig] int EndRead(IntPtr result, out int read);
        [PreserveSig] int Write(IntPtr buffer, int count, out int written);
        [PreserveSig] int BeginWrite(IntPtr buffer, int count, IntPtr callback, IntPtr state);
        [PreserveSig] int EndWrite(IntPtr result, out int written);
        [PreserveSig] int Seek(int origin, long offset, int flags, out long position);
        [PreserveSig] int Flush();
        [PreserveSig] int Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MfRect
    {
        public int Left, Top, Right, Bottom;

        public MfRect(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }
    }

    /// <summary>
    /// Media Foundation functions, and methods called through raw interface pointers
    /// </summary>
    internal static class Mf
    {
        #region Functions

        [DllImport("mfplat.dll", ExactSpelling = true)]
        public static extern int MFStartup(int version, int flags);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        public static extern int MFCreateAsyncResult(IntPtr obj, IntPtr callback, IntPtr state, out IntPtr result);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        public static extern int MFInvokeCallback(IntPtr result);

        [DllImport("mfplat.dll", EntryPoint = "MFCreateSourceResolver", ExactSpelling = true)]
        private static extern int MFCreateSourceResolverPlat(out IntPtr resolver);

        [DllImport("mf.dll", EntryPoint = "MFCreateSourceResolver", ExactSpelling = true)]
        private static extern int MFCreateSourceResolverMf(out IntPtr resolver);

        public static int MFCreateSourceResolver(out IntPtr resolver)
        {
            try
            {
                return MFCreateSourceResolverPlat(out resolver);
            }
            catch (EntryPointNotFoundException)
            {
                return MFCreateSourceResolverMf(out resolver);
            }
        }

        [DllImport("mf.dll", ExactSpelling = true)]
        public static extern int MFCreateMediaSession(IntPtr configuration, out IntPtr session);

        [DllImport("mf.dll", ExactSpelling = true)]
        public static extern int MFCreateTopology(out IntPtr topology);

        [DllImport("mf.dll", ExactSpelling = true)]
        public static extern int MFCreateTopologyNode(int type, out IntPtr node);

        [DllImport("mf.dll", ExactSpelling = true)]
        public static extern int MFCreateVideoRendererActivate(IntPtr hwnd, out IntPtr activate);

        [DllImport("mf.dll", ExactSpelling = true)]
        public static extern int MFCreateAudioRendererActivate(out IntPtr activate);

        [DllImport("mf.dll", ExactSpelling = true)]
        public static extern int MFGetService(IntPtr obj, [In] ref Guid service, [In] ref Guid iid, out IntPtr result);

        #endregion

        #region Raw calls

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Fn0(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnInt(IntPtr self, int a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnPtr(IntPtr self, IntPtr a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnPtrPtr(IntPtr self, IntPtr a, IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnIntPtr(IntPtr self, int a, IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutPtr(IntPtr self, out IntPtr a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutInt(IntPtr self, out int a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutLong(IntPtr self, out long a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutGuid(IntPtr self, out Guid a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnFloat(IntPtr self, float a);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnPtrOutPtr(IntPtr self, IntPtr a, out IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnGuidPtr(IntPtr self, [In] ref Guid a, IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnGuidOutInt(IntPtr self, [In] ref Guid a, out int b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnGuidRefPtr(IntPtr self, [In] ref Guid a, IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnIntOutIntOutPtr(IntPtr self, int a, out int b, out IntPtr c);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnIntPtrInt(IntPtr self, int a, IntPtr b, int c);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnPtrRect(IntPtr self, IntPtr a, ref MfRect b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnCreateFromByteStream(IntPtr self, IntPtr byteStream, [MarshalAs(UnmanagedType.LPWStr)] string url,
            int flags, IntPtr props, out int objectType, out IntPtr obj);

        private static readonly Dictionary<IntPtr, Delegate> delegates = new Dictionary<IntPtr, Delegate>();

        private static T Method<T>(IntPtr self, int index) where T : class
        {
            if (self == IntPtr.Zero) throw new ArgumentNullException("self");

            var vtable = Marshal.ReadIntPtr(self);
            var function = Marshal.ReadIntPtr(vtable, index * IntPtr.Size);

            lock (delegates)
            {
                Delegate d;
                if (!delegates.TryGetValue(function, out d) || !(d is T))
                {
                    d = Marshal.GetDelegateForFunctionPointer(function, typeof(T));
                    delegates[function] = d;
                }
                return (T)(object)d;
            }
        }

        public static IntPtr QueryInterface(IntPtr unknown, Guid iid)
        {
            if (unknown == IntPtr.Zero) return IntPtr.Zero;

            IntPtr result;
            return Marshal.QueryInterface(unknown, ref iid, out result) == 0 ? result : IntPtr.Zero;
        }

        public static void Release(ref IntPtr unknown)
        {
            if (unknown == IntPtr.Zero) return;
            Marshal.Release(unknown);
            unknown = IntPtr.Zero;
        }

        public static void Check(int hr, string what)
        {
            if (hr < 0) throw new COMException(string.Format("Media Foundation: could not {0} (0x{1:X8}).", what, hr), hr);
        }

        // IMFAttributes (base of events, descriptors, topologies and nodes): 3..32
        public static int GetUINT32(IntPtr attributes, Guid key, out int value) { return Method<FnGuidOutInt>(attributes, 7)(attributes, ref key, out value); }
        public static int SetUnknown(IntPtr attributes, Guid key, IntPtr value) { return Method<FnGuidPtr>(attributes, 27)(attributes, ref key, value); }

        // IMFMediaEventGenerator (base of the session and the source): 3..6
        public static int BeginGetEvent(IntPtr generator, IntPtr callback, IntPtr state) { return Method<FnPtrPtr>(generator, 4)(generator, callback, state); }
        public static int EndGetEvent(IntPtr generator, IntPtr result, out IntPtr mediaEvent) { return Method<FnPtrOutPtr>(generator, 5)(generator, result, out mediaEvent); }

        // IMFMediaEvent : IMFAttributes
        public static int EventGetType(IntPtr mediaEvent, out int type) { return Method<FnOutInt>(mediaEvent, 33)(mediaEvent, out type); }
        public static int EventGetStatus(IntPtr mediaEvent, out int status) { return Method<FnOutInt>(mediaEvent, 35)(mediaEvent, out status); }

        // IMFMediaSession : IMFMediaEventGenerator
        public static int SessionSetTopology(IntPtr session, int flags, IntPtr topology) { return Method<FnIntPtr>(session, 7)(session, flags, topology); }
        public static int SessionStart(IntPtr session, Guid timeFormat, IntPtr startPosition) { return Method<FnGuidRefPtr>(session, 9)(session, ref timeFormat, startPosition); }
        public static int SessionPause(IntPtr session) { return Method<Fn0>(session, 10)(session); }
        public static int SessionStop(IntPtr session) { return Method<Fn0>(session, 11)(session); }
        public static int SessionClose(IntPtr session) { return Method<Fn0>(session, 12)(session); }
        public static int SessionShutdown(IntPtr session) { return Method<Fn0>(session, 13)(session); }
        public static int SessionGetClock(IntPtr session, out IntPtr clock) { return Method<FnOutPtr>(session, 14)(session, out clock); }

        // IMFMediaSource : IMFMediaEventGenerator
        public static int SourceCreatePresentationDescriptor(IntPtr source, out IntPtr descriptor) { return Method<FnOutPtr>(source, 8)(source, out descriptor); }
        public static int SourceShutdown(IntPtr source) { return Method<Fn0>(source, 12)(source); }

        // IMFSourceResolver
        public static int ResolverCreateObjectFromByteStream(IntPtr resolver, IntPtr byteStream, string url, int flags, out int objectType, out IntPtr obj)
        {
            return Method<FnCreateFromByteStream>(resolver, 4)(resolver, byteStream, url, flags, IntPtr.Zero, out objectType, out obj);
        }

        // IMFPresentationDescriptor : IMFAttributes
        public static int PdGetStreamDescriptorCount(IntPtr pd, out int count) { return Method<FnOutInt>(pd, 33)(pd, out count); }
        public static int PdGetStreamDescriptorByIndex(IntPtr pd, int index, out int selected, out IntPtr sd) { return Method<FnIntOutIntOutPtr>(pd, 34)(pd, index, out selected, out sd); }
        public static int PdDeselectStream(IntPtr pd, int index) { return Method<FnInt>(pd, 36)(pd, index); }

        // IMFStreamDescriptor : IMFAttributes
        public static int SdGetMediaTypeHandler(IntPtr sd, out IntPtr handler) { return Method<FnOutPtr>(sd, 34)(sd, out handler); }

        // IMFMediaTypeHandler
        public static int HandlerGetMajorType(IntPtr handler, out Guid majorType) { return Method<FnOutGuid>(handler, 8)(handler, out majorType); }

        // IMFTopology : IMFAttributes
        public static int TopologyAddNode(IntPtr topology, IntPtr node) { return Method<FnPtr>(topology, 34)(topology, node); }

        // IMFTopologyNode : IMFAttributes
        public static int NodeSetObject(IntPtr node, IntPtr obj) { return Method<FnPtr>(node, 33)(node, obj); }
        public static int NodeConnectOutput(IntPtr node, int outputIndex, IntPtr downstream, int inputIndex) { return Method<FnIntPtrInt>(node, 40)(node, outputIndex, downstream, inputIndex); }

        // IMFPresentationClock : IMFClock
        public static int ClockGetTime(IntPtr clock, out long time) { return Method<FnOutLong>(clock, 10)(clock, out time); }

        // IMFVideoDisplayControl
        public static int DisplaySetVideoPosition(IntPtr display, ref MfRect destination) { return Method<FnPtrRect>(display, 5)(display, IntPtr.Zero, ref destination); }
        public static int DisplaySetAspectRatioMode(IntPtr display, int mode) { return Method<FnInt>(display, 7)(display, mode); }
        public static int DisplayRepaintVideo(IntPtr display) { return Method<Fn0>(display, 11)(display); }
        public static int DisplaySetBorderColor(IntPtr display, int color) { return Method<FnInt>(display, 13)(display, color); }

        // IMFSimpleAudioVolume
        public static int VolumeSetMasterVolume(IntPtr volume, float level) { return Method<FnFloat>(volume, 3)(volume, level); }

        // IMFAsyncResult
        public static int AsyncResultGetStatus(IntPtr result) { return Method<Fn0>(result, 4)(result); }
        public static int AsyncResultSetStatus(IntPtr result, int status) { return Method<FnInt>(result, 5)(result, status); }
        public static int AsyncResultGetObject(IntPtr result, out IntPtr obj) { return Method<FnOutPtr>(result, 6)(result, out obj); }

        #endregion
    }
}
