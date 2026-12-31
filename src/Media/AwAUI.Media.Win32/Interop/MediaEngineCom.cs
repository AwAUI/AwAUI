using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.Media.Win32.Interop;

/// <summary>
/// Windows Media Foundation <c>IMFMediaEngine</c>（Frame-Server 模式）与 WIC 位图 COM ABI 常量及 vtable 槽位索引（#339）。
/// 公开为静态常量便于跨平台单元测试校验二进制 ABI 契约。
/// </summary>
public static class MediaEngineVtableSlots
{
    // IMFAttributes (inherits IUnknown 0..2)
    public const int Attributes_SetUINT32 = 21;
    public const int Attributes_SetUnknown = 27;

    // IMFMediaEngineClassFactory (inherits IUnknown 0..2)
    public const int Factory_CreateInstance = 3;

    // IMFMediaEngineNotify (inherits IUnknown 0..2)
    public const int Notify_EventNotify = 3;

    // IMFMediaEngine (inherits IUnknown 0..2)
    public const int Engine_SetSource = 6;
    public const int Engine_Load = 12;
    public const int Engine_GetCurrentTime = 16;
    public const int Engine_SetCurrentTime = 17;
    public const int Engine_GetDuration = 19;
    public const int Engine_SetDefaultPlaybackRate = 22;
    public const int Engine_SetPlaybackRate = 24;
    public const int Engine_SetLoop = 31;
    public const int Engine_Play = 32;
    public const int Engine_Pause = 33;
    public const int Engine_SetMuted = 35;
    public const int Engine_SetVolume = 37;
    public const int Engine_HasVideo = 38;
    public const int Engine_GetNativeVideoSize = 40;
    public const int Engine_Shutdown = 42;
    public const int Engine_TransferVideoFrame = 43;
    public const int Engine_OnVideoStreamTick = 44;

    // IWICImagingFactory (inherits IUnknown 0..2)
    public const int WicFactory_CreateBitmap = 17;

    // IWICBitmap (inherits IWICBitmapSource 3..7, IUnknown 0..2)
    public const int WicBitmap_Lock = 8;

    // IWICBitmapLock (inherits IUnknown 0..2)
    public const int WicLock_GetSize = 3;
    public const int WicLock_GetStride = 4;
    public const int WicLock_GetDataPointer = 5;
}

/// <summary>Media Engine 事件与格式常量（跨平台可单测）。</summary>
public static class Win32MediaEngineConstants
{
    public const uint MF_VERSION = 0x00020070;
    public const uint MFSTARTUP_LITE = 0x1;
    public const uint CLSCTX_INPROC_SERVER = 0x1;
    public const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    public const uint WICBitmapCacheOnLoad = 2;
    public const uint WICBitmapLockRead = 1;

    public const uint MF_MEDIA_ENGINE_EVENT_ERROR = 5;
    public const uint MF_MEDIA_ENGINE_EVENT_PLAY = 8;
    public const uint MF_MEDIA_ENGINE_EVENT_PAUSE = 9;
    public const uint MF_MEDIA_ENGINE_EVENT_LOADEDMETADATA = 10;
    public const uint MF_MEDIA_ENGINE_EVENT_LOADEDDATA = 11;
    public const uint MF_MEDIA_ENGINE_EVENT_WAITING = 12;
    public const uint MF_MEDIA_ENGINE_EVENT_PLAYING = 13;
    public const uint MF_MEDIA_ENGINE_EVENT_CANPLAY = 14;
    public const uint MF_MEDIA_ENGINE_EVENT_SEEKED = 17;
    public const uint MF_MEDIA_ENGINE_EVENT_TIMEUPDATE = 18;
    public const uint MF_MEDIA_ENGINE_EVENT_ENDED = 19;
    public const uint MF_MEDIA_ENGINE_EVENT_DURATIONCHANGE = 21;
    public const uint MF_MEDIA_ENGINE_EVENT_BUFFERINGSTARTED = 1005;
    public const uint MF_MEDIA_ENGINE_EVENT_BUFFERINGENDED = 1006;
    public const uint MF_MEDIA_ENGINE_EVENT_FIRSTFRAMEREADY = 1009;

    public static readonly Guid CLSID_MFMediaEngineClassFactory = new("b44392da-499b-446b-a4cb-005fead0e6d5");
    public static readonly Guid IID_IMFMediaEngineClassFactory = new("4d645ace-26aa-4688-9be1-df3516990b93");
    public static readonly Guid IID_IMFMediaEngineNotify = new("fee7c112-e776-42b5-9bbf-0048524e2bd5");
    public static readonly Guid MF_MEDIA_ENGINE_CALLBACK = new("c60381b8-83a4-41f8-a3d0-de05076849a9");
    public static readonly Guid MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT = new("5066893c-8cf9-42bc-8b8a-472212e52726");
    public static readonly Guid CLSID_WICImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    public static readonly Guid IID_IWICImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    public static readonly Guid GUID_WICPixelFormat32bppBGRA = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
}

[StructLayout(LayoutKind.Sequential)]
internal struct MFVideoNormalizedRect
{
    public float Left;
    public float Top;
    public float Right;
    public float Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Win32Rect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MFArgb
{
    public byte B;
    public byte G;
    public byte R;
    public byte A;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WicRect
{
    public int X;
    public int Y;
    public int Width;
    public int Height;
}

internal static unsafe class MediaEngineNative
{
    const string Kernel32 = "kernel32.dll";
    const string Ole32 = "ole32.dll";
    const string OleAut32 = "oleaut32.dll";

    static readonly object s_loadGate = new();
    static IntPtr s_mfplatModule;
    static IntPtr s_mfStartupProc;
    static IntPtr s_mfCreateAttributesProc;
    static bool s_mfStarted;

    [DllImport(Kernel32, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport(Kernel32, CharSet = CharSet.Ansi, SetLastError = true, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport(Ole32)]
    static extern int CoCreateInstance(Guid* rclsid, IntPtr pUnkOuter, uint dwClsContext, Guid* riid, IntPtr* ppv);

    [DllImport(OleAut32, CharSet = CharSet.Unicode)]
    static extern IntPtr SysAllocString(string? psz);

    [DllImport(OleAut32)]
    static extern void SysFreeString(IntPtr bstr);

    public static bool EnsureLoaded(out string? error)
    {
        if (s_mfStarted)
        {
            error = null;
            return true;
        }
        lock (s_loadGate)
        {
            if (s_mfStarted)
            {
                error = null;
                return true;
            }
            s_mfplatModule = LoadLibraryW("mfplat.dll");
            if (s_mfplatModule == IntPtr.Zero)
            {
                error = "Failed to load system mfplat.dll (Windows Media Foundation feature pack may be missing).";
                return false;
            }
            s_mfStartupProc = GetProcAddress(s_mfplatModule, "MFStartup");
            s_mfCreateAttributesProc = GetProcAddress(s_mfplatModule, "MFCreateAttributes");
            if (s_mfStartupProc == IntPtr.Zero || s_mfCreateAttributesProc == IntPtr.Zero)
            {
                error = "Required MFStartup / MFCreateAttributes exports were not found in mfplat.dll.";
                return false;
            }

            var startup = (delegate* unmanaged[Stdcall]<uint, uint, int>)s_mfStartupProc;
            int hr = startup(Win32MediaEngineConstants.MF_VERSION, Win32MediaEngineConstants.MFSTARTUP_LITE);
            if (hr < 0)
            {
                error = $"MFStartup failed with HRESULT 0x{hr:X8}.";
                return false;
            }
            s_mfStarted = true;
            error = null;
            return true;
        }
    }

    public static int CreateAttributes(uint initialSize, out IntPtr attributes)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr*, uint, int>)s_mfCreateAttributesProc;
        IntPtr outAttr = IntPtr.Zero;
        int hr = fn(&outAttr, initialSize);
        attributes = outAttr;
        return hr;
    }

    public static int CoCreateFactory(out IntPtr factory)
    {
        Guid clsid = Win32MediaEngineConstants.CLSID_MFMediaEngineClassFactory;
        Guid iid = Win32MediaEngineConstants.IID_IMFMediaEngineClassFactory;
        IntPtr outPtr = IntPtr.Zero;
        int hr = CoCreateInstance(&clsid, IntPtr.Zero, Win32MediaEngineConstants.CLSCTX_INPROC_SERVER, &iid, &outPtr);
        factory = outPtr;
        return hr;
    }

    public static int CoCreateWicFactory(out IntPtr wicFactory)
    {
        Guid clsid = Win32MediaEngineConstants.CLSID_WICImagingFactory;
        Guid iid = Win32MediaEngineConstants.IID_IWICImagingFactory;
        IntPtr outPtr = IntPtr.Zero;
        int hr = CoCreateInstance(&clsid, IntPtr.Zero, Win32MediaEngineConstants.CLSCTX_INPROC_SERVER, &iid, &outPtr);
        wicFactory = outPtr;
        return hr;
    }

    public static int AttributesSetUInt32(IntPtr attr, Guid key, uint value)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)vtbl[MediaEngineVtableSlots.Attributes_SetUINT32])(attr, &key, value);
    }

    public static int AttributesSetUnknown(IntPtr attr, Guid key, IntPtr unk)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)vtbl[MediaEngineVtableSlots.Attributes_SetUnknown])(attr, &key, unk);
    }

    public static int FactoryCreateInstance(IntPtr factory, uint flags, IntPtr attributes, out IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)factory;
        IntPtr outEngine = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)vtbl[MediaEngineVtableSlots.Factory_CreateInstance])(
            factory, flags, attributes, &outEngine);
        engine = outEngine;
        return hr;
    }

    public static int SetSource(IntPtr engine, string url)
    {
        IntPtr bstr = SysAllocString(url);
        try
        {
            IntPtr* vtbl = *(IntPtr**)engine;
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[MediaEngineVtableSlots.Engine_SetSource])(engine, bstr);
        }
        finally
        {
            if (bstr != IntPtr.Zero) SysFreeString(bstr);
        }
    }

    public static int Load(IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaEngineVtableSlots.Engine_Load])(engine);
    }

    public static int Play(IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaEngineVtableSlots.Engine_Play])(engine);
    }

    public static int Pause(IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaEngineVtableSlots.Engine_Pause])(engine);
    }

    public static int Shutdown(IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaEngineVtableSlots.Engine_Shutdown])(engine);
    }

    public static double GetCurrentTime(IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, double>)vtbl[MediaEngineVtableSlots.Engine_GetCurrentTime])(engine);
    }

    public static int SetCurrentTime(IntPtr engine, double seconds)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)vtbl[MediaEngineVtableSlots.Engine_SetCurrentTime])(engine, seconds);
    }

    public static double GetDuration(IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, double>)vtbl[MediaEngineVtableSlots.Engine_GetDuration])(engine);
    }

    public static int SetPlaybackRate(IntPtr engine, double rate)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        _ = ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)vtbl[MediaEngineVtableSlots.Engine_SetDefaultPlaybackRate])(engine, rate);
        return ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)vtbl[MediaEngineVtableSlots.Engine_SetPlaybackRate])(engine, rate);
    }

    public static int SetLoop(IntPtr engine, bool loop)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)vtbl[MediaEngineVtableSlots.Engine_SetLoop])(engine, loop ? 1 : 0);
    }

    public static int SetMuted(IntPtr engine, bool muted)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)vtbl[MediaEngineVtableSlots.Engine_SetMuted])(engine, muted ? 1 : 0);
    }

    public static int SetVolume(IntPtr engine, double volume)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)vtbl[MediaEngineVtableSlots.Engine_SetVolume])(engine, volume);
    }

    public static bool HasVideo(IntPtr engine)
    {
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[MediaEngineVtableSlots.Engine_HasVideo])(engine) != 0;
    }

    public static bool TryGetNativeVideoSize(IntPtr engine, out int width, out int height)
    {
        uint cx = 0, cy = 0;
        IntPtr* vtbl = *(IntPtr**)engine;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)vtbl[MediaEngineVtableSlots.Engine_GetNativeVideoSize])(engine, &cx, &cy);
        if (hr >= 0 && cx > 0 && cy > 0)
        {
            width = (int)cx;
            height = (int)cy;
            return true;
        }
        width = 0;
        height = 0;
        return false;
    }

    public static bool OnVideoStreamTick(IntPtr engine, out long pts)
    {
        long localPts = 0;
        IntPtr* vtbl = *(IntPtr**)engine;
        // S_OK (0) 表示有新视频帧待提取，S_FALSE (1) 表示无新帧
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)vtbl[MediaEngineVtableSlots.Engine_OnVideoStreamTick])(engine, &localPts);
        pts = localPts;
        return hr == 0;
    }

    public static int TransferVideoFrame(IntPtr engine, IntPtr wicBitmap, int width, int height)
    {
        var src = new MFVideoNormalizedRect { Left = 0f, Top = 0f, Right = 1f, Bottom = 1f };
        var dst = new Win32Rect { Left = 0, Top = 0, Right = width, Bottom = height };
        var border = new MFArgb { B = 0, G = 0, R = 0, A = 255 };
        IntPtr* vtbl = *(IntPtr**)engine;
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, MFVideoNormalizedRect*, Win32Rect*, MFArgb*, int>)vtbl[MediaEngineVtableSlots.Engine_TransferVideoFrame])(
            engine, wicBitmap, &src, &dst, &border);
    }

    public static int WicCreateBitmap(IntPtr wicFactory, int width, int height, out IntPtr wicBitmap)
    {
        Guid fmt = Win32MediaEngineConstants.GUID_WICPixelFormat32bppBGRA;
        IntPtr outBmp = IntPtr.Zero;
        IntPtr* vtbl = *(IntPtr**)wicFactory;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, Guid*, uint, IntPtr*, int>)vtbl[MediaEngineVtableSlots.WicFactory_CreateBitmap])(
            wicFactory, (uint)width, (uint)height, &fmt, Win32MediaEngineConstants.WICBitmapCacheOnLoad, &outBmp);
        wicBitmap = outBmp;
        return hr;
    }

    public static int WicBitmapLockRead(IntPtr wicBitmap, int width, int height, out IntPtr lockObj)
    {
        var rect = new WicRect { X = 0, Y = 0, Width = width, Height = height };
        IntPtr outLock = IntPtr.Zero;
        IntPtr* vtbl = *(IntPtr**)wicBitmap;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, WicRect*, uint, IntPtr*, int>)vtbl[MediaEngineVtableSlots.WicBitmap_Lock])(
            wicBitmap, &rect, Win32MediaEngineConstants.WICBitmapLockRead, &outLock);
        lockObj = outLock;
        return hr;
    }

    public static bool WicLockGetPixels(IntPtr lockObj, out IntPtr dataPtr, out int stride)
    {
        uint s = 0, bufSize = 0;
        IntPtr ptr = IntPtr.Zero;
        IntPtr* vtbl = *(IntPtr**)lockObj;
        int hr1 = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vtbl[MediaEngineVtableSlots.WicLock_GetStride])(lockObj, &s);
        int hr2 = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)vtbl[MediaEngineVtableSlots.WicLock_GetDataPointer])(lockObj, &bufSize, &ptr);
        if (hr1 >= 0 && hr2 >= 0 && ptr != IntPtr.Zero && s > 0)
        {
            dataPtr = ptr;
            stride = (int)s;
            return true;
        }
        dataPtr = IntPtr.Zero;
        stride = 0;
        return false;
    }
}

/// <summary>
/// 托管侧 <c>IMFMediaEngineNotify</c> 裸 COM 回调对象（零运行时反射，兼容裁剪与 NativeAOT）。
/// </summary>
internal sealed unsafe class MediaEngineNotifyComObject : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct NativeObject
    {
        public IntPtr Vtbl;
        public int RefCount;
        public IntPtr ManagedHandle;
    }

    static readonly IntPtr s_vtbl;

    static MediaEngineNotifyComObject()
    {
        s_vtbl = Marshal.AllocHGlobal(IntPtr.Size * 4);
        IntPtr* slots = (IntPtr*)s_vtbl;
        slots[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OnQueryInterface;
        slots[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnAddRef;
        slots[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OnRelease;
        slots[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, uint, int>)&OnEventNotify;
    }

    readonly Action<uint, nuint, uint> _handler;
    GCHandle _selfHandle;
    IntPtr _nativePtr;

    public MediaEngineNotifyComObject(Action<uint, nuint, uint> handler)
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

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnQueryInterface(IntPtr self, Guid* riid, IntPtr* ppvObject)
    {
        if (ppvObject is null) return unchecked((int)0x80004003);
        if (riid is not null && (*riid == MediaFoundationGuids.IUnknown || *riid == Win32MediaEngineConstants.IID_IMFMediaEngineNotify))
        {
            *ppvObject = self;
            AddRefImpl(self);
            return 0;
        }
        *ppvObject = IntPtr.Zero;
        return unchecked((int)0x80004002);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint OnAddRef(IntPtr self) => AddRefImpl(self);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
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

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int OnEventNotify(IntPtr self, uint eventCode, nuint param1, uint param2)
    {
        if (self == IntPtr.Zero) return 0;
        var obj = (NativeObject*)self;
        if (obj->ManagedHandle == IntPtr.Zero) return 0;
        var handle = GCHandle.FromIntPtr(obj->ManagedHandle);
        if (handle.Target is MediaEngineNotifyComObject target)
        {
            try { target._handler(eventCode, param1, param2); } catch { /* 禁止托管异常跨 COM 边界 */ }
        }
        return 0;
    }

    public void Dispose()
    {
        var ptr = _nativePtr;
        if (ptr == IntPtr.Zero) return;
        _nativePtr = IntPtr.Zero;
        ReleaseImpl(ptr);
    }
}
