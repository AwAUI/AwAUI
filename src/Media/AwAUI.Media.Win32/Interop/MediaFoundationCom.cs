using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.Media.Win32.Interop;

/// <summary>
/// Windows Media Foundation <c>mfplay.h</c> 公开 COM ABI 常量与 vtable 槽位索引。
/// 公开为静态常量便于跨平台单元测试校验二进制 ABI 契约。
/// </summary>
public static class MediaFoundationVtableSlots
{
    // IUnknown
    public const int IUnknown_QueryInterface = 0;
    public const int IUnknown_AddRef = 1;
    public const int IUnknown_Release = 2;

    // IMFPMediaPlayer (IID: A714590A-58AF-430A-85BF-44F5EC838D85)
    public const int Player_Play = 3;
    public const int Player_Pause = 4;
    public const int Player_Stop = 5;
    public const int Player_FrameStep = 6;
    public const int Player_SetPosition = 7;
    public const int Player_GetPosition = 8;
    public const int Player_GetDuration = 9;
    public const int Player_SetRate = 10;
    public const int Player_GetRate = 11;
    public const int Player_GetSupportedRates = 12;
    public const int Player_GetState = 13;
    public const int Player_CreateMediaItemFromURL = 14;
    public const int Player_CreateMediaItemFromObject = 15;
    public const int Player_SetMediaItem = 16;
    public const int Player_ClearMediaItem = 17;
    public const int Player_GetMediaItem = 18;
    public const int Player_GetVolume = 19;
    public const int Player_SetVolume = 20;
    public const int Player_GetBalance = 21;
    public const int Player_SetBalance = 22;
    public const int Player_GetMute = 23;
    public const int Player_SetMute = 24;
    public const int Player_GetNativeVideoSize = 25;
    public const int Player_GetIdealVideoSize = 26;
    public const int Player_SetVideoSourceRect = 27;
    public const int Player_GetVideoSourceRect = 28;
    public const int Player_SetAspectRatioMode = 29;
    public const int Player_GetAspectRatioMode = 30;
    public const int Player_GetVideoWindow = 31;
    public const int Player_UpdateVideo = 32;
    public const int Player_Shutdown = 38;

    // IMFPMediaPlayerCallback (IID: 766C8FFB-5FDB-4FEA-A28D-B912996F51BD)
    public const int Callback_OnMediaPlayerEvent = 3;
}

/// <summary>Media Foundation 枚举映射与纯逻辑换算（不依赖 Win32 DLL，跨平台可测）。</summary>
public static class Win32MediaInteropMath
{
    public const uint MFVideoARMode_None = 0x0;
    public const uint MFVideoARMode_PreservePicture = 0x1;
    public const uint MFVideoARMode_PreservePixel = 0x2;
    public const uint MFVideoARMode_NonLinearStretch = 0x4;

    public const int MFP_EVENT_TYPE_PLAY = 1;
    public const int MFP_EVENT_TYPE_PAUSE = 2;
    public const int MFP_EVENT_TYPE_STOP = 3;
    public const int MFP_EVENT_TYPE_POSITION_SET = 4;
    public const int MFP_EVENT_TYPE_RATE_SET = 5;
    public const int MFP_EVENT_TYPE_MEDIAITEM_CREATED = 6;
    public const int MFP_EVENT_TYPE_MEDIAITEM_SET = 7;
    public const int MFP_EVENT_TYPE_MEDIAITEM_CLEARED = 9;
    public const int MFP_EVENT_TYPE_ERROR = 11;
    public const int MFP_EVENT_TYPE_PLAYBACK_ENDED = 12;

    public const int MFP_STATE_EMPTY = 0;
    public const int MFP_STATE_SHUTDOWN = 1;
    public const int MFP_STATE_STOPPED = 2;
    public const int MFP_STATE_PAUSED = 3;
    public const int MFP_STATE_PLAYING = 4;

    public static uint ToAspectRatioMode(VideoStretch stretch) => stretch switch
    {
        VideoStretch.Fill => MFVideoARMode_None,
        VideoStretch.UniformToFill => MFVideoARMode_PreservePicture | MFVideoARMode_NonLinearStretch,
        VideoStretch.None => MFVideoARMode_PreservePixel,
        _ => MFVideoARMode_PreservePicture,
    };

    public static MediaPlaybackState FromMfpState(int mfpState) => mfpState switch
    {
        MFP_STATE_PLAYING => MediaPlaybackState.Playing,
        MFP_STATE_PAUSED => MediaPlaybackState.Paused,
        MFP_STATE_STOPPED => MediaPlaybackState.Stopped,
        MFP_STATE_SHUTDOWN => MediaPlaybackState.Disposed,
        _ => MediaPlaybackState.Idle,
    };

    /// <summary>100 纳秒单位与 <see cref="TimeSpan"/> 的无损互转（两者均以 100ns tick 计）。</summary>
    public static long ToHns(TimeSpan time) => time <= TimeSpan.Zero ? 0L : time.Ticks;

    public static TimeSpan FromHns(long hns) => hns <= 0 ? TimeSpan.Zero : TimeSpan.FromTicks(hns);
}

internal static class MediaFoundationGuids
{
    public static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IMFPMediaPlayerCallback = new("766C8FFB-5FDB-4FEA-A28D-B912996F51BD");
    public static readonly Guid PositionType100Ns = Guid.Empty;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MFSize
{
    public int Width;
    public int Height;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariantI8
{
    public const ushort VT_EMPTY = 0;
    public const ushort VT_I8 = 20;
    public const ushort VT_UI8 = 21;

    [FieldOffset(0)] public ushort vt;
    [FieldOffset(2)] public ushort reserved1;
    [FieldOffset(4)] public ushort reserved2;
    [FieldOffset(6)] public ushort reserved3;
    [FieldOffset(8)] public long hVal;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MfpEventHeader
{
    public int EventType;
    public int HrEvent;
    public IntPtr Player;
    public int State;
    public IntPtr PropertyStore;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MfpMediaItemCreatedEvent
{
    public MfpEventHeader Header;
    public IntPtr MediaItem;
    public IntPtr UserData;
}

internal static unsafe class MediaFoundationNative
{
    const string Kernel32 = "kernel32.dll";
    const string User32 = "user32.dll";
    const string Ole32 = "ole32.dll";

    public const uint WS_CHILD = 0x40000000;
    public const uint WS_VISIBLE = 0x10000000;
    public const uint WS_CLIPSIBLINGS = 0x04000000;
    public const uint WS_CLIPCHILDREN = 0x02000000;
    public const uint COINIT_APARTMENTTHREADED = 0x2;

    static readonly object s_loadGate = new();
    static IntPtr s_mfplayModule;
    static IntPtr s_createPlayerProc;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int MFPCreateMediaPlayerDelegate(
        char* pwszURL,
        int fStartPlayback,
        uint creationOptions,
        IntPtr pCallback,
        IntPtr hWnd,
        out IntPtr ppMediaPlayer);

    [DllImport(Kernel32, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport(Kernel32, CharSet = CharSet.Ansi, SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport(Ole32)]
    public static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport(User32, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport(User32, SetLastError = true)]
    public static extern int DestroyWindow(IntPtr hWnd);

    public static bool EnsureLoaded(out string? error)
    {
        if (s_createPlayerProc != IntPtr.Zero)
        {
            error = null;
            return true;
        }
        lock (s_loadGate)
        {
            if (s_createPlayerProc != IntPtr.Zero)
            {
                error = null;
                return true;
            }
            s_mfplayModule = LoadLibraryW("mfplay.dll");
            if (s_mfplayModule == IntPtr.Zero)
            {
                error = "Failed to load system mfplay.dll (Windows Media Foundation feature pack may be missing).";
                return false;
            }
            s_createPlayerProc = GetProcAddress(s_mfplayModule, "MFPCreateMediaPlayer");
            if (s_createPlayerProc == IntPtr.Zero)
            {
                error = "MFPCreateMediaPlayer export was not found in mfplay.dll.";
                return false;
            }
            error = null;
            return true;
        }
    }

    public static int CreateMediaPlayer(
        string? url,
        bool startPlayback,
        uint creationOptions,
        IntPtr callbackComPtr,
        IntPtr hwnd,
        out IntPtr playerPtr)
    {
        var fn = (delegate* unmanaged[Stdcall]<char*, int, uint, IntPtr, IntPtr, IntPtr*, int>)s_createPlayerProc;
        IntPtr outPlayer = IntPtr.Zero;
        int hr;
        if (url is null)
        {
            hr = fn(null, startPlayback ? 1 : 0, creationOptions, callbackComPtr, hwnd, &outPlayer);
        }
        else
        {
            fixed (char* pUrl = url)
                hr = fn(pUrl, startPlayback ? 1 : 0, creationOptions, callbackComPtr, hwnd, &outPlayer);
        }
        playerPtr = outPlayer;
        return hr;
    }

    // ------------------------------------------------------------ COM 裸 vtable 调用辅助

    public static void Release(IntPtr unk)
    {
        if (unk == IntPtr.Zero) return;
        IntPtr* vtbl = *(IntPtr**)unk;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[MediaFoundationVtableSlots.IUnknown_Release];
        fn(unk);
    }

    public static int Play(IntPtr player)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaFoundationVtableSlots.Player_Play])(player);
    }

    public static int Pause(IntPtr player)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaFoundationVtableSlots.Player_Pause])(player);
    }

    public static int Stop(IntPtr player)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaFoundationVtableSlots.Player_Stop])(player);
    }

    public static int Shutdown(IntPtr player)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaFoundationVtableSlots.Player_Shutdown])(player);
    }

    public static int UpdateVideo(IntPtr player)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaFoundationVtableSlots.Player_UpdateVideo])(player);
    }

    public static int SetVolume(IntPtr player, float volume)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, float, int>)vtbl[MediaFoundationVtableSlots.Player_SetVolume])(player, volume);
    }

    public static int SetMute(IntPtr player, bool muted)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)vtbl[MediaFoundationVtableSlots.Player_SetMute])(player, muted ? 1 : 0);
    }

    public static int SetRate(IntPtr player, float rate)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, float, int>)vtbl[MediaFoundationVtableSlots.Player_SetRate])(player, rate);
    }

    public static int SetAspectRatioMode(IntPtr player, uint mode)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtbl[MediaFoundationVtableSlots.Player_SetAspectRatioMode])(player, mode);
    }

    public static int CreateMediaItemFromURL(IntPtr player, string url, bool sync, IntPtr userData, out IntPtr item)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, char*, int, IntPtr, IntPtr*, int>)vtbl[MediaFoundationVtableSlots.Player_CreateMediaItemFromURL];
        IntPtr outItem = IntPtr.Zero;
        fixed (char* pUrl = url)
        {
            int hr = fn(player, pUrl, sync ? 1 : 0, userData, &outItem);
            item = outItem;
            return hr;
        }
    }

    public static int SetMediaItem(IntPtr player, IntPtr item)
    {
        IntPtr* vtbl = *(IntPtr**)player;
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[MediaFoundationVtableSlots.Player_SetMediaItem])(player, item);
    }

    public static int SetPosition(IntPtr player, long hns)
    {
        Guid posType = MediaFoundationGuids.PositionType100Ns;
        var pv = new PropVariantI8 { vt = PropVariantI8.VT_I8, hVal = hns };
        IntPtr* vtbl = *(IntPtr**)player;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, PropVariantI8*, int>)vtbl[MediaFoundationVtableSlots.Player_SetPosition];
        return fn(player, &posType, &pv);
    }

    public static bool TryGetPosition(IntPtr player, out long hns)
    {
        Guid posType = MediaFoundationGuids.PositionType100Ns;
        PropVariantI8 pv = default;
        IntPtr* vtbl = *(IntPtr**)player;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, PropVariantI8*, int>)vtbl[MediaFoundationVtableSlots.Player_GetPosition];
        if (fn(player, &posType, &pv) >= 0 && (pv.vt == PropVariantI8.VT_I8 || pv.vt == PropVariantI8.VT_UI8))
        {
            hns = pv.hVal;
            return true;
        }
        hns = 0;
        return false;
    }

    public static bool TryGetDuration(IntPtr player, out long hns)
    {
        Guid posType = MediaFoundationGuids.PositionType100Ns;
        PropVariantI8 pv = default;
        IntPtr* vtbl = *(IntPtr**)player;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, PropVariantI8*, int>)vtbl[MediaFoundationVtableSlots.Player_GetDuration];
        if (fn(player, &posType, &pv) >= 0 && (pv.vt == PropVariantI8.VT_I8 || pv.vt == PropVariantI8.VT_UI8))
        {
            hns = pv.hVal;
            return true;
        }
        hns = 0;
        return false;
    }

    public static bool TryGetNativeVideoSize(IntPtr player, out int width, out int height)
    {
        MFSize video = default;
        MFSize ar = default;
        IntPtr* vtbl = *(IntPtr**)player;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, MFSize*, MFSize*, int>)vtbl[MediaFoundationVtableSlots.Player_GetNativeVideoSize];
        if (fn(player, &video, &ar) >= 0)
        {
            width = ar.Width > 0 ? ar.Width : video.Width;
            height = ar.Height > 0 ? ar.Height : video.Height;
            return width > 0 && height > 0;
        }
        width = 0;
        height = 0;
        return false;
    }
}

/// <summary>
/// 托管侧 <c>IMFPMediaPlayerCallback</c> 裸 COM 回调对象（零运行时反射，兼容 netstandard2.0 与 NativeAOT）。
/// </summary>
internal sealed unsafe class MfpCallbackComObject : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct NativeObject
    {
        public IntPtr Vtbl;
        public int RefCount;
        public IntPtr ManagedHandle;
    }

#if NETSTANDARD2_0
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int QueryInterfaceDelegate(IntPtr self, Guid* riid, IntPtr* ppvObject);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint AddRefDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint ReleaseDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void OnMediaPlayerEventDelegate(IntPtr self, MfpEventHeader* header);

    static readonly QueryInterfaceDelegate s_qi = OnQueryInterface;
    static readonly AddRefDelegate s_addRef = OnAddRef;
    static readonly ReleaseDelegate s_release = OnRelease;
    static readonly OnMediaPlayerEventDelegate s_onEvent = OnEvent;
#endif
    static readonly IntPtr s_vtbl;

    static MfpCallbackComObject()
    {
        s_vtbl = Marshal.AllocHGlobal(IntPtr.Size * 4);
        IntPtr* slots = (IntPtr*)s_vtbl;
#if NET8_0_OR_GREATER
        slots[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface;
        slots[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef;
        slots[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease;
        slots[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, MfpEventHeader*, void>)&OnEvent;
#else
        slots[0] = Marshal.GetFunctionPointerForDelegate(s_qi);
        slots[1] = Marshal.GetFunctionPointerForDelegate(s_addRef);
        slots[2] = Marshal.GetFunctionPointerForDelegate(s_release);
        slots[3] = Marshal.GetFunctionPointerForDelegate(s_onEvent);
#endif
    }

    readonly Action<IntPtr> _handler;
    GCHandle _selfHandle;
    IntPtr _nativePtr;

    public MfpCallbackComObject(Action<IntPtr> handler)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _selfHandle = GCHandle.Alloc(this);
        _nativePtr = Marshal.AllocHGlobal(sizeof(NativeObject));
        var obj = (NativeObject*)_nativePtr;
        obj->Vtbl = s_vtbl;
        obj->RefCount = 1;
        obj->ManagedHandle = GCHandle.ToIntPtr(_selfHandle);
    }

    public IntPtr ComPointer => _nativePtr;

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static int OnQueryInterface(IntPtr self, Guid* riid, IntPtr* ppvObject)
    {
        if (ppvObject is null) return unchecked((int)0x80004003);
        if (riid is not null && (*riid == MediaFoundationGuids.IUnknown || *riid == MediaFoundationGuids.IMFPMediaPlayerCallback))
        {
            *ppvObject = self;
            AddRefImpl(self);
            return 0;
        }
        *ppvObject = IntPtr.Zero;
        return unchecked((int)0x80004002); // E_NOINTERFACE
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static uint OnAddRef(IntPtr self) => AddRefImpl(self);

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static uint OnRelease(IntPtr self) => ReleaseImpl(self);

    static uint AddRefImpl(IntPtr self)
    {
        var obj = (NativeObject*)self;
        return (uint)System.Threading.Interlocked.Increment(ref obj->RefCount);
    }

    static uint ReleaseImpl(IntPtr self)
    {
        var obj = (NativeObject*)self;
        int remaining = System.Threading.Interlocked.Decrement(ref obj->RefCount);
        if (remaining <= 0)
        {
            if (obj->ManagedHandle != IntPtr.Zero)
            {
                var h = GCHandle.FromIntPtr(obj->ManagedHandle);
                obj->ManagedHandle = IntPtr.Zero;
                if (h.IsAllocated) h.Free();
            }
            Marshal.FreeHGlobal(self);
            return 0;
        }
        return (uint)remaining;
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static void OnEvent(IntPtr self, MfpEventHeader* header)
    {
        if (self == IntPtr.Zero || header is null) return;
        var obj = (NativeObject*)self;
        if (obj->ManagedHandle == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(obj->ManagedHandle);
        if (handle.Target is MfpCallbackComObject target)
        {
            try { target._handler((IntPtr)header); } catch { /* 禁止托管异常跨 COM 边界传播 */ }
        }
    }

    public void Dispose()
    {
        var ptr = _nativePtr;
        if (ptr == IntPtr.Zero) return;
        _nativePtr = IntPtr.Zero;
        ReleaseImpl(ptr);
    }
}
