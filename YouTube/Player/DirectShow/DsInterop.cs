using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security;

namespace YouTube.Player.DirectShow
{
    internal static class HResult
    {
        public const int S_OK = 0;
        public const int S_FALSE = 1;
        public const int E_NOTIMPL = unchecked((int)0x80004001);
        public const int E_NOINTERFACE = unchecked((int)0x80004002);
        public const int E_POINTER = unchecked((int)0x80004003);
        public const int E_FAIL = unchecked((int)0x80004005);
        public const int E_UNEXPECTED = unchecked((int)0x8000FFFF);
        public const int E_INVALIDARG = unchecked((int)0x80070057);

        public const int VFW_S_NO_MORE_ITEMS = 0x00040103;
        public const int VFW_E_ALREADY_CONNECTED = unchecked((int)0x80040204);
        public const int VFW_E_NO_ACCEPTABLE_TYPES = unchecked((int)0x80040207);
        public const int VFW_E_NOT_CONNECTED = unchecked((int)0x80040209);
        public const int VFW_E_NOT_FOUND = unchecked((int)0x80040216);
        public const int VFW_E_NOT_STOPPED = unchecked((int)0x80040224);
        public const int VFW_E_WRONG_STATE = unchecked((int)0x80040227);
        public const int VFW_E_TYPE_NOT_ACCEPTED = unchecked((int)0x8004022A);
        public const int VFW_E_INVALID_DIRECTION = unchecked((int)0x80040208);

        public static bool Failed(int hr)
        {
            return hr < 0;
        }
    }

    internal static class Clsid
    {
        public static readonly Guid FilterGraph = new Guid("e436ebb3-524f-11ce-9f53-0020af0ba770");
        public static readonly Guid MemoryAllocator = new Guid("1e651cc0-b199-11d0-8212-00c04fc32c45");
        public static readonly Guid EnhancedVideoRenderer = new Guid("fa10746c-9b63-4b6c-bc49-fc300ea5f256");
        public static readonly Guid VideoMixingRenderer9 = new Guid("51b4abf3-748f-4e3b-a276-c828330e926a");
        public static readonly Guid DSoundRender = new Guid("79376820-07d0-11cf-a24d-0020afd79767");

        // our source filter (only used for GetClassID, it's never registered)
        public static readonly Guid Mp4Source = new Guid("2f6d1f0a-6b1e-4c5a-9a3e-5b3e1d9c7a41");
    }

    internal static class Iid
    {
        public static readonly Guid IUnknown = new Guid("00000000-0000-0000-C000-000000000046");
        public static readonly Guid IBaseFilter = new Guid("56a86895-0ad4-11ce-b03a-0020af0ba770");
        public static readonly Guid IPin = new Guid("56a86891-0ad4-11ce-b03a-0020af0ba770");
        public static readonly Guid IMemInputPin = new Guid("56a8689d-0ad4-11ce-b03a-0020af0ba770");
        public static readonly Guid IMemAllocator = new Guid("56a8689c-0ad4-11ce-b03a-0020af0ba770");
        public static readonly Guid IMediaEventSink = new Guid("56a868a2-0ad4-11ce-b03a-0020af0ba770");
        public static readonly Guid IMediaSeeking = new Guid("36b73880-c2c8-11cf-8b46-00805f6cef60");
        public static readonly Guid IFilterGraph2 = new Guid("36b73882-c2c8-11cf-8b46-00805f6cef60");
        public static readonly Guid IMFGetService = new Guid("fa993888-4383-415a-a930-dd472a8cf6f7");
        public static readonly Guid IMFVideoDisplayControl = new Guid("a490b1e4-ab84-4d31-a1b2-181e03b1077a");
        public static readonly Guid MR_VIDEO_RENDER_SERVICE = new Guid("1092a86c-ab1a-459a-a336-831fbc4d11ff");
    }

    internal static class MediaTypes
    {
        public static readonly Guid Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid Audio = new Guid("73647561-0000-0010-8000-00AA00389B71");

        public static readonly Guid FormatVideoInfo = new Guid("05589f80-c356-11ce-bf01-00aa0055595a");
        public static readonly Guid FormatVideoInfo2 = new Guid("f72a76a0-eb0a-11d0-ace4-0000c0cc16ba");
        public static readonly Guid FormatMpeg2Video = new Guid("e06d80e3-db46-11cf-b4d1-00805f6cbbea");
        public static readonly Guid FormatWaveFormatEx = new Guid("05589f81-c356-11ce-bf01-00aa0055595a");

        public static readonly Guid TimeFormatMediaTime = new Guid("7b785574-8c82-11cf-bc0c-00aa00ac74f6");

        public static readonly Guid MpegHeAac = FromWaveTag(0x1610);
        public static readonly Guid MpegAdtsAac = FromWaveTag(0x1600);
        public static readonly Guid RawAac1 = FromWaveTag(0x00FF);

        /// <summary>
        /// Subtype of a FourCC ('AVC1' -> {31435641-0000-0010-8000-00AA00389B71})
        /// </summary>
        public static Guid FromFourCC(string fourCC)
        {
            return FromWaveTag(FourCC(fourCC));
        }

        public static Guid FromWaveTag(int tag)
        {
            return new Guid(tag, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
        }

        public static int FourCC(string fourCC)
        {
            return fourCC[0] | (fourCC[1] << 8) | (fourCC[2] << 16) | (fourCC[3] << 24);
        }
    }

    internal static class EventCode
    {
        public const int Complete = 0x01;
        public const int UserAbort = 0x02;
        public const int ErrorAbort = 0x03;
        public const int ErrorAbortEx = 0x45;
    }

    public enum FilterState
    {
        Stopped = 0,
        Paused = 1,
        Running = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AMMediaType
    {
        public Guid majorType;
        public Guid subType;
        public int fixedSizeSamples;
        public int temporalCompression;
        public int sampleSize;
        public Guid formatType;
        public IntPtr unkPtr;
        public int formatSize;
        public IntPtr formatPtr;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AllocatorProperties
    {
        public int cBuffers;
        public int cbBuffer;
        public int cbAlign;
        public int cbPrefix;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int left, top, right, bottom;

        public RECT(int left, int top, int right, int bottom)
        {
            this.left = left;
            this.top = top;
            this.right = right;
            this.bottom = bottom;
        }
    }

    /// <summary>
    /// A media type in managed memory, converted to and from AM_MEDIA_TYPE
    /// </summary>
    internal class MediaType
    {
        public Guid Major;
        public Guid Sub;
        public Guid Format;
        public bool FixedSizeSamples;
        public bool TemporalCompression;
        public int SampleSize;
        public byte[] FormatData = new byte[0];

        public static int NativeSize
        {
            get { return Marshal.SizeOf(typeof(AMMediaType)); }
        }

        /// <summary>
        /// Fills an AM_MEDIA_TYPE (the format block is allocated with CoTaskMemAlloc)
        /// </summary>
        public void WriteTo(IntPtr pmt)
        {
            var mt = new AMMediaType
            {
                majorType = Major,
                subType = Sub,
                formatType = Format,
                fixedSizeSamples = FixedSizeSamples ? 1 : 0,
                temporalCompression = TemporalCompression ? 1 : 0,
                sampleSize = SampleSize,
                formatSize = FormatData.Length,
                formatPtr = IntPtr.Zero,
                unkPtr = IntPtr.Zero
            };

            if (FormatData.Length > 0)
            {
                mt.formatPtr = Marshal.AllocCoTaskMem(FormatData.Length);
                Marshal.Copy(FormatData, 0, mt.formatPtr, FormatData.Length);
            }

            Marshal.StructureToPtr(mt, pmt, false);
        }

        /// <summary>
        /// A new AM_MEDIA_TYPE allocated with CoTaskMemAlloc (freed by the receiver, DeleteMediaType)
        /// </summary>
        public IntPtr ToNewNative()
        {
            var pmt = Marshal.AllocCoTaskMem(NativeSize);
            WriteTo(pmt);
            return pmt;
        }

        public static MediaType FromNative(IntPtr pmt)
        {
            var mt = (AMMediaType)Marshal.PtrToStructure(pmt, typeof(AMMediaType));
            var result = new MediaType
            {
                Major = mt.majorType,
                Sub = mt.subType,
                Format = mt.formatType,
                FixedSizeSamples = mt.fixedSizeSamples != 0,
                TemporalCompression = mt.temporalCompression != 0,
                SampleSize = mt.sampleSize
            };

            if (mt.formatSize > 0 && mt.formatPtr != IntPtr.Zero)
            {
                result.FormatData = new byte[mt.formatSize];
                Marshal.Copy(mt.formatPtr, result.FormatData, 0, mt.formatSize);
            }

            return result;
        }

        /// <summary>
        /// Frees the contents of an AM_MEDIA_TYPE (FreeMediaType), not the structure itself
        /// </summary>
        public static void FreeContents(IntPtr pmt)
        {
            if (pmt == IntPtr.Zero) return;

            var mt = (AMMediaType)Marshal.PtrToStructure(pmt, typeof(AMMediaType));
            if (mt.formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mt.formatPtr);
            if (mt.unkPtr != IntPtr.Zero) Marshal.Release(mt.unkPtr);

            mt.formatPtr = IntPtr.Zero;
            mt.unkPtr = IntPtr.Zero;
            mt.formatSize = 0;
            Marshal.StructureToPtr(mt, pmt, false);
        }

        /// <summary>
        /// DeleteMediaType: frees the contents and the structure
        /// </summary>
        public static void Delete(IntPtr pmt)
        {
            if (pmt == IntPtr.Zero) return;
            FreeContents(pmt);
            Marshal.FreeCoTaskMem(pmt);
        }

        /// <summary>
        /// The other type is compatible with this one: same major, subtype and format, or GUID_NULL (any) there
        /// </summary>
        public bool Matches(MediaType other)
        {
            return (other.Major == Guid.Empty || other.Major == Major)
                && (other.Sub == Guid.Empty || other.Sub == Sub)
                && (other.Format == Guid.Empty || other.Format == Format);
        }
    }

    #region Interfaces implemented by the source filter (called by DirectShow)

    // Interface pointers are passed as IntPtr: the source filter calls other filters through their
    // vtables (Native below) on its own threads, without the CLR's apartment checks and marshaling.

    [ComImport, ComVisible(true), Guid("0000010c-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPersist
    {
        [PreserveSig] int GetClassID(out Guid clsid);
    }

    [ComImport, ComVisible(true), Guid("56a86899-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMediaFilter
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int Stop();
        [PreserveSig] int Pause();
        [PreserveSig] int Run(long start);
        [PreserveSig] int GetState(int timeoutMs, out FilterState state);
        [PreserveSig] int SetSyncSource(IntPtr clock);
        [PreserveSig] int GetSyncSource(out IntPtr clock);
    }

    [ComImport, ComVisible(true), Guid("56a86895-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IBaseFilter
    {
        [PreserveSig] int GetClassID(out Guid clsid);
        [PreserveSig] int Stop();
        [PreserveSig] int Pause();
        [PreserveSig] int Run(long start);
        [PreserveSig] int GetState(int timeoutMs, out FilterState state);
        [PreserveSig] int SetSyncSource(IntPtr clock);
        [PreserveSig] int GetSyncSource(out IntPtr clock);
        [PreserveSig] int EnumPins(out IntPtr enumPins);
        [PreserveSig] int FindPin([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr pin);
        [PreserveSig] int QueryFilterInfo(IntPtr info);
        [PreserveSig] int JoinFilterGraph(IntPtr graph, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int QueryVendorInfo(out IntPtr vendorInfo);
    }

    [ComImport, ComVisible(true), Guid("56a86891-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPin
    {
        [PreserveSig] int Connect(IntPtr receivePin, IntPtr mediaType);
        [PreserveSig] int ReceiveConnection(IntPtr connector, IntPtr mediaType);
        [PreserveSig] int Disconnect();
        [PreserveSig] int ConnectedTo(out IntPtr pin);
        [PreserveSig] int ConnectionMediaType(IntPtr mediaType);
        [PreserveSig] int QueryPinInfo(IntPtr info);
        [PreserveSig] int QueryDirection(out int direction);
        [PreserveSig] int QueryId(out IntPtr id);
        [PreserveSig] int QueryAccept(IntPtr mediaType);
        [PreserveSig] int EnumMediaTypes(out IntPtr enumMediaTypes);
        [PreserveSig] int QueryInternalConnections(IntPtr pins, ref int count);
        [PreserveSig] int EndOfStream();
        [PreserveSig] int BeginFlush();
        [PreserveSig] int EndFlush();
        [PreserveSig] int NewSegment(long start, long stop, double rate);
    }

    [ComImport, ComVisible(true), Guid("56a86892-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumPins
    {
        [PreserveSig] int Next(int count, IntPtr pins, IntPtr fetched);
        [PreserveSig] int Skip(int count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IntPtr enumPins);
    }

    [ComImport, ComVisible(true), Guid("89c31040-846b-11ce-97d3-00aa0055595a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumMediaTypes
    {
        [PreserveSig] int Next(int count, IntPtr mediaTypes, IntPtr fetched);
        [PreserveSig] int Skip(int count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IntPtr enumMediaTypes);
    }

    [ComImport, ComVisible(true), Guid("36b73880-c2c8-11cf-8b46-00805f6cef60"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMediaSeeking
    {
        [PreserveSig] int GetCapabilities(out int capabilities);
        [PreserveSig] int CheckCapabilities(ref int capabilities);
        [PreserveSig] int IsFormatSupported([In] ref Guid format);
        [PreserveSig] int QueryPreferredFormat(out Guid format);
        [PreserveSig] int GetTimeFormat(out Guid format);
        [PreserveSig] int IsUsingTimeFormat([In] ref Guid format);
        [PreserveSig] int SetTimeFormat([In] ref Guid format);
        [PreserveSig] int GetDuration(out long duration);
        [PreserveSig] int GetStopPosition(out long stop);
        [PreserveSig] int GetCurrentPosition(out long current);
        [PreserveSig] int ConvertTimeFormat(out long target, IntPtr targetFormat, long source, IntPtr sourceFormat);
        [PreserveSig] int SetPositions(IntPtr current, int currentFlags, IntPtr stop, int stopFlags);
        [PreserveSig] int GetPositions(out long current, out long stop);
        [PreserveSig] int GetAvailable(out long earliest, out long latest);
        [PreserveSig] int SetRate(double rate);
        [PreserveSig] int GetRate(out double rate);
        [PreserveSig] int GetPreroll(out long preroll);
    }

    internal static class SeekingFlags
    {
        public const int NoPositioning = 0x0;
        public const int AbsolutePositioning = 0x1;
        public const int RelativePositioning = 0x2;
        public const int IncrementalPositioning = 0x3;
        public const int PositioningBitsMask = 0x3;
        public const int SeekToKeyFrame = 0x4;
        public const int ReturnTime = 0x8;

        public const int CanSeekAbsolute = 0x1;
        public const int CanSeekForwards = 0x2;
        public const int CanSeekBackwards = 0x4;
        public const int CanGetCurrentPos = 0x8;
        public const int CanGetStopPos = 0x10;
        public const int CanGetDuration = 0x20;
    }

    #endregion

    #region Interfaces of the filter graph and renderers (used from the UI thread)

    [ComImport, Guid("36b73882-c2c8-11cf-8b46-00805f6cef60"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFilterGraph2
    {
        // IFilterGraph
        [PreserveSig] int AddFilter(IntPtr filter, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int RemoveFilter(IntPtr filter);
        [PreserveSig] int EnumFilters(out IntPtr enumFilters);
        [PreserveSig] int FindFilterByName([MarshalAs(UnmanagedType.LPWStr)] string name, out IntPtr filter);
        [PreserveSig] int ConnectDirect(IntPtr pinOut, IntPtr pinIn, IntPtr mediaType);
        [PreserveSig] int Reconnect(IntPtr pin);
        [PreserveSig] int Disconnect(IntPtr pin);
        [PreserveSig] int SetDefaultSyncSource();

        // IGraphBuilder
        [PreserveSig] int Connect(IntPtr pinOut, IntPtr pinIn);
        [PreserveSig] int Render(IntPtr pinOut);
        [PreserveSig] int RenderFile([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.LPWStr)] string playList);
        [PreserveSig] int AddSourceFilter([MarshalAs(UnmanagedType.LPWStr)] string fileName, [MarshalAs(UnmanagedType.LPWStr)] string filterName, out IntPtr filter);
        [PreserveSig] int SetLogFile(IntPtr file);
        [PreserveSig] int Abort();
        [PreserveSig] int ShouldOperationContinue();

        // IFilterGraph2
        [PreserveSig] int AddSourceFilterForMoniker(IntPtr moniker, IntPtr bindContext, [MarshalAs(UnmanagedType.LPWStr)] string filterName, out IntPtr filter);
        [PreserveSig] int ReconnectEx(IntPtr pin, IntPtr mediaType);
        [PreserveSig] int RenderEx(IntPtr pinOut, int flags, IntPtr context);
    }

    internal static class RenderExFlags
    {
        public const int RenderToExistingRenderers = 1;
    }

    [ComImport, Guid("56a868b1-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IMediaControl
    {
        [PreserveSig] int Run();
        [PreserveSig] int Pause();
        [PreserveSig] int Stop();
        [PreserveSig] int GetState(int timeoutMs, out FilterState state);
        [PreserveSig] int RenderFile([MarshalAs(UnmanagedType.BStr)] string fileName);
        [PreserveSig] int AddSourceFilter([MarshalAs(UnmanagedType.BStr)] string fileName, [MarshalAs(UnmanagedType.IDispatch)] out object filterInfo);
        [PreserveSig] int get_FilterCollection([MarshalAs(UnmanagedType.IDispatch)] out object collection);
        [PreserveSig] int get_RegFilterCollection([MarshalAs(UnmanagedType.IDispatch)] out object collection);
        [PreserveSig] int StopWhenReady();
    }

    [ComImport, Guid("56a868c0-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IMediaEventEx
    {
        // IMediaEvent
        [PreserveSig] int GetEventHandle(out IntPtr handle);
        [PreserveSig] int GetEvent(out int code, out IntPtr param1, out IntPtr param2, int timeoutMs);
        [PreserveSig] int WaitForCompletion(int timeoutMs, out int code);
        [PreserveSig] int CancelDefaultHandling(int code);
        [PreserveSig] int RestoreDefaultHandling(int code);
        [PreserveSig] int FreeEventParams(int code, IntPtr param1, IntPtr param2);

        // IMediaEventEx
        [PreserveSig] int SetNotifyWindow(IntPtr hwnd, int message, IntPtr instanceData);
        [PreserveSig] int SetNotifyFlags(int flags);
        [PreserveSig] int GetNotifyFlags(out int flags);
    }

    [ComImport, Guid("56a868b3-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IBasicAudio
    {
        [PreserveSig] int put_Volume(int volume);
        [PreserveSig] int get_Volume(out int volume);
        [PreserveSig] int put_Balance(int balance);
        [PreserveSig] int get_Balance(out int balance);
    }

    [ComImport, Guid("56a868b4-0ad4-11ce-b03a-0020af0ba770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IVideoWindow
    {
        [PreserveSig] int put_Caption([MarshalAs(UnmanagedType.BStr)] string caption);
        [PreserveSig] int get_Caption([MarshalAs(UnmanagedType.BStr)] out string caption);
        [PreserveSig] int put_WindowStyle(int style);
        [PreserveSig] int get_WindowStyle(out int style);
        [PreserveSig] int put_WindowStyleEx(int style);
        [PreserveSig] int get_WindowStyleEx(out int style);
        [PreserveSig] int put_AutoShow(int autoShow);
        [PreserveSig] int get_AutoShow(out int autoShow);
        [PreserveSig] int put_WindowState(int state);
        [PreserveSig] int get_WindowState(out int state);
        [PreserveSig] int put_BackgroundPalette(int palette);
        [PreserveSig] int get_BackgroundPalette(out int palette);
        [PreserveSig] int put_Visible(int visible);
        [PreserveSig] int get_Visible(out int visible);
        [PreserveSig] int put_Left(int left);
        [PreserveSig] int get_Left(out int left);
        [PreserveSig] int put_Width(int width);
        [PreserveSig] int get_Width(out int width);
        [PreserveSig] int put_Top(int top);
        [PreserveSig] int get_Top(out int top);
        [PreserveSig] int put_Height(int height);
        [PreserveSig] int get_Height(out int height);
        [PreserveSig] int put_Owner(IntPtr owner);
        [PreserveSig] int get_Owner(out IntPtr owner);
        [PreserveSig] int put_MessageDrain(IntPtr drain);
        [PreserveSig] int get_MessageDrain(out IntPtr drain);
        [PreserveSig] int get_BorderColor(out int color);
        [PreserveSig] int put_BorderColor(int color);
        [PreserveSig] int get_FullScreenMode(out int fullScreen);
        [PreserveSig] int put_FullScreenMode(int fullScreen);
        [PreserveSig] int SetWindowForeground(int focus);
        [PreserveSig] int NotifyOwnerMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int SetWindowPosition(int left, int top, int width, int height);
        [PreserveSig] int GetWindowPosition(out int left, out int top, out int width, out int height);
        [PreserveSig] int GetMinIdealImageSize(out int width, out int height);
        [PreserveSig] int GetMaxIdealImageSize(out int width, out int height);
        [PreserveSig] int GetRestoredPosition(out int left, out int top, out int width, out int height);
        [PreserveSig] int HideCursor(int hide);
        [PreserveSig] int IsCursorHidden(out int hidden);
    }

    [ComImport, Guid("5a804648-4f66-4867-9c43-4f5c822cf1b8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IVMRFilterConfig9
    {
        [PreserveSig] int SetImageCompositor(IntPtr compositor);
        [PreserveSig] int SetNumberOfStreams(int streams);
        [PreserveSig] int GetNumberOfStreams(out int streams);
        [PreserveSig] int SetRenderingPrefs(int prefs);
        [PreserveSig] int GetRenderingPrefs(out int prefs);
        [PreserveSig] int SetRenderingMode(int mode);
        [PreserveSig] int GetRenderingMode(out int mode);
    }

    [ComImport, Guid("8f537d09-f85e-4414-b23b-502e54c79927"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IVMRWindowlessControl9
    {
        [PreserveSig] int GetNativeVideoSize(out int width, out int height, out int arWidth, out int arHeight);
        [PreserveSig] int GetMinIdealVideoSize(out int width, out int height);
        [PreserveSig] int GetMaxIdealVideoSize(out int width, out int height);
        [PreserveSig] int SetVideoPosition(IntPtr source, [In] ref RECT destination);
        [PreserveSig] int GetVideoPosition(out RECT source, out RECT destination);
        [PreserveSig] int GetAspectRatioMode(out int mode);
        [PreserveSig] int SetAspectRatioMode(int mode);
        [PreserveSig] int SetVideoClippingWindow(IntPtr hwnd);
        [PreserveSig] int RepaintVideo(IntPtr hwnd, IntPtr hdc);
        [PreserveSig] int DisplayModeChanged();
        [PreserveSig] int GetCurrentImage(out IntPtr dib);
        [PreserveSig] int SetBorderColor(int color);
        [PreserveSig] int GetBorderColor(out int color);
    }

    internal static class Vmr9
    {
        public const int ModeWindowless = 2;
        public const int AspectRatioLetterBox = 1;
    }

    [ComImport, Guid("fa993888-4383-415a-a930-dd472a8cf6f7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFGetService
    {
        [PreserveSig] int GetService([In] ref Guid service, [In] ref Guid riid, out IntPtr result);
    }

    [ComImport, Guid("a490b1e4-ab84-4d31-a1b2-181e03b1077a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFVideoDisplayControl
    {
        [PreserveSig] int GetNativeVideoSize(IntPtr videoSize, IntPtr aspectRatio);
        [PreserveSig] int GetIdealVideoSize(IntPtr min, IntPtr max);
        [PreserveSig] int SetVideoPosition(IntPtr source, [In] ref RECT destination);
        [PreserveSig] int GetVideoPosition(IntPtr source, out RECT destination);
        [PreserveSig] int SetAspectRatioMode(int mode);
        [PreserveSig] int GetAspectRatioMode(out int mode);
        [PreserveSig] int SetVideoWindow(IntPtr hwnd);
        [PreserveSig] int GetVideoWindow(out IntPtr hwnd);
        [PreserveSig] int RepaintVideo();
        [PreserveSig] int GetCurrentImage(IntPtr header, out IntPtr dib, out int dibSize, out long timeStamp);
        [PreserveSig] int SetBorderColor(int color);
        [PreserveSig] int GetBorderColor(out int color);
        [PreserveSig] int SetRenderingPrefs(int prefs);
        [PreserveSig] int GetRenderingPrefs(out int prefs);
        [PreserveSig] int SetFullscreen([MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        [PreserveSig] int GetFullscreen([MarshalAs(UnmanagedType.Bool)] out bool fullscreen);
    }

    internal static class Evr
    {
        public const int AspectRatioPreservePicture = 1;
    }

    #endregion

    /// <summary>
    /// Calls to COM objects through their vtables, with raw interface pointers (any thread)
    /// </summary>
    [SuppressUnmanagedCodeSecurity]
    internal static class Native
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Fn0(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnPtr(IntPtr self, IntPtr a);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnPtrPtr(IntPtr self, IntPtr a, IntPtr b);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnPtrInt(IntPtr self, IntPtr a, int b);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnInt(IntPtr self, int a);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnOutPtr(IntPtr self, out IntPtr a);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnNewSegment(IntPtr self, long start, long stop, double rate);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSetTime(IntPtr self, ref long start, ref long stop);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnGetBuffer(IntPtr self, out IntPtr sample, IntPtr start, IntPtr stop, int flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSetProperties(IntPtr self, ref AllocatorProperties request, out AllocatorProperties actual);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnGetProperties(IntPtr self, out AllocatorProperties properties);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnNotify(IntPtr self, int code, IntPtr param1, IntPtr param2);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnOutLong(IntPtr self, out long a);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnPtrString(IntPtr self, IntPtr a, [MarshalAs(UnmanagedType.LPWStr)] string b);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnPtrIntPtr(IntPtr self, IntPtr a, int b, IntPtr c);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnGetService(IntPtr self, ref Guid service, ref Guid iid, out IntPtr result);

        private static readonly Dictionary<IntPtr, Delegate> delegates = new Dictionary<IntPtr, Delegate>();

        private static T Method<T>(IntPtr self, int index) where T : class
        {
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
            return Marshal.QueryInterface(unknown, ref iid, out result) == HResult.S_OK ? result : IntPtr.Zero;
        }

        public static void Release(ref IntPtr unknown)
        {
            if (unknown == IntPtr.Zero) return;
            Marshal.Release(unknown);
            unknown = IntPtr.Zero;
        }

        // IPin
        public static int PinReceiveConnection(IntPtr pin, IntPtr connector, IntPtr mediaType) { return Method<FnPtrPtr>(pin, 4)(pin, connector, mediaType); }
        public static int PinDisconnect(IntPtr pin) { return Method<Fn0>(pin, 5)(pin); }
        public static int PinEndOfStream(IntPtr pin) { return Method<Fn0>(pin, 14)(pin); }
        public static int PinBeginFlush(IntPtr pin) { return Method<Fn0>(pin, 15)(pin); }
        public static int PinEndFlush(IntPtr pin) { return Method<Fn0>(pin, 16)(pin); }
        public static int PinNewSegment(IntPtr pin, long start, long stop, double rate) { return Method<FnNewSegment>(pin, 17)(pin, start, stop, rate); }

        // IMemInputPin
        public static int MemInputGetAllocator(IntPtr pin, out IntPtr allocator) { return Method<FnOutPtr>(pin, 3)(pin, out allocator); }
        public static int MemInputNotifyAllocator(IntPtr pin, IntPtr allocator, bool readOnly) { return Method<FnPtrInt>(pin, 4)(pin, allocator, readOnly ? 1 : 0); }
        public static int MemInputGetAllocatorRequirements(IntPtr pin, out AllocatorProperties properties) { return Method<FnGetProperties>(pin, 5)(pin, out properties); }
        public static int MemInputReceive(IntPtr pin, IntPtr sample) { return Method<FnPtr>(pin, 6)(pin, sample); }

        // IMemAllocator
        public static int AllocatorSetProperties(IntPtr allocator, ref AllocatorProperties request, out AllocatorProperties actual) { return Method<FnSetProperties>(allocator, 3)(allocator, ref request, out actual); }
        public static int AllocatorCommit(IntPtr allocator) { return Method<Fn0>(allocator, 5)(allocator); }
        public static int AllocatorDecommit(IntPtr allocator) { return Method<Fn0>(allocator, 6)(allocator); }
        public static int AllocatorGetBuffer(IntPtr allocator, out IntPtr sample) { return Method<FnGetBuffer>(allocator, 7)(allocator, out sample, IntPtr.Zero, IntPtr.Zero, 0); }

        // IMediaSample
        public static int SampleGetPointer(IntPtr sample, out IntPtr buffer) { return Method<FnOutPtr>(sample, 3)(sample, out buffer); }
        public static int SampleGetSize(IntPtr sample) { return Method<Fn0>(sample, 4)(sample); }
        public static int SampleSetTime(IntPtr sample, long start, long stop) { return Method<FnSetTime>(sample, 6)(sample, ref start, ref stop); }
        public static int SampleSetSyncPoint(IntPtr sample, bool value) { return Method<FnInt>(sample, 8)(sample, value ? 1 : 0); }
        public static int SampleSetPreroll(IntPtr sample, bool value) { return Method<FnInt>(sample, 10)(sample, value ? 1 : 0); }
        public static int SampleSetActualDataLength(IntPtr sample, int length) { return Method<FnInt>(sample, 12)(sample, length); }
        public static int SampleSetMediaType(IntPtr sample, IntPtr mediaType) { return Method<FnPtr>(sample, 14)(sample, mediaType); }
        public static int SampleSetDiscontinuity(IntPtr sample, bool value) { return Method<FnInt>(sample, 16)(sample, value ? 1 : 0); }

        // IMediaSeeking
        public static int SeekingGetCurrentPosition(IntPtr seeking, out long position) { return Method<FnOutLong>(seeking, 12)(seeking, out position); }

        // IFilterGraph2 (building the graph on a background thread)
        public static int GraphAddFilter(IntPtr graph, IntPtr filter, string name) { return Method<FnPtrString>(graph, 3)(graph, filter, name); }
        public static int GraphRemoveFilter(IntPtr graph, IntPtr filter) { return Method<FnPtr>(graph, 4)(graph, filter); }
        public static int GraphRenderEx(IntPtr graph, IntPtr pin, int flags) { return Method<FnPtrIntPtr>(graph, 20)(graph, pin, flags, IntPtr.Zero); }

        // IMFGetService, IMFVideoDisplayControl
        public static int GetService(IntPtr getService, Guid service, Guid iid, out IntPtr result) { return Method<FnGetService>(getService, 3)(getService, ref service, ref iid, out result); }
        public static int DisplaySetAspectRatioMode(IntPtr display, int mode) { return Method<FnInt>(display, 7)(display, mode); }
        public static int DisplaySetVideoWindow(IntPtr display, IntPtr hwnd) { return Method<FnPtr>(display, 9)(display, hwnd); }
        public static int DisplaySetBorderColor(IntPtr display, int color) { return Method<FnInt>(display, 13)(display, color); }

        // IMediaEventSink
        public static int EventSinkNotify(IntPtr sink, int code, IntPtr param1, IntPtr param2) { return Method<FnNotify>(sink, 3)(sink, code, param1, param2); }

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance([In] ref Guid clsid, IntPtr outer, int context, [In] ref Guid iid, out IntPtr result);

        private const int CLSCTX_INPROC_SERVER = 1;

        public static IntPtr CreateInstance(Guid clsid, Guid iid)
        {
            IntPtr result;
            var hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out result);
            return hr == HResult.S_OK ? result : IntPtr.Zero;
        }
    }
}
