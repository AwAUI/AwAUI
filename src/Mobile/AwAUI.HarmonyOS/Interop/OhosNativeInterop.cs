using System;
using System.Runtime.InteropServices;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>
/// OpenHarmony / HarmonyOS NEXT 原生 NDK 互操作绑定（NativeAOT 友好、纯 blittable 类型）。
/// 覆盖 <c>libnative_window.so</c>、<c>libnative_vsync.so</c> 与 <c>libhilog_ndk.z.so</c>；
/// 所有动态库均按需探测，在非鸿蒙宿主（如 macOS/Linux/Windows 单元测试）下安全降级。
/// </summary>
internal static unsafe class OhosNativeInterop
{
    public const string NativeWindowLib = "libnative_window.so";
    public const string NativeVSyncLib = "libnative_vsync.so";
    public const string HiLogLib = "libhilog_ndk.z.so";
    public const string LibC = "libc";

    // NativeWindowOperation 枚举值（native_window/external_window.h）
    public const int SET_BUFFER_GEOMETRY = 0;
    public const int GET_BUFFER_GEOMETRY = 1;
    public const int GET_FORMAT = 2;
    public const int SET_FORMAT = 3;
    public const int GET_USAGE = 4;
    public const int SET_USAGE = 5;

    // OH_NativeBuffer_Format（native_buffer/native_buffer.h）
    public const int NATIVEBUFFER_PIXEL_FMT_RGBA_8888 = 12;
    public const int NATIVEBUFFER_PIXEL_FMT_BGRA_8888 = 20;

    // OH_NativeBuffer_Usage
    public const ulong NATIVEBUFFER_USAGE_CPU_READ = 1UL << 0;
    public const ulong NATIVEBUFFER_USAGE_CPU_WRITE = 1UL << 1;
    public const ulong NATIVEBUFFER_USAGE_MEM_DMA = 1UL << 3;

    // POSIX mmap 标志
    public const int PROT_READ = 0x1;
    public const int PROT_WRITE = 0x2;
    public const int MAP_SHARED = 0x01;

    // HiLog 常量
    public const int LOG_APP = 0;
    public const int LOG_DEBUG = 3;
    public const int LOG_INFO = 4;
    public const int LOG_WARN = 5;
    public const int LOG_ERROR = 6;

    static int s_nativeWindowProbe;
    static int s_nativeVSyncProbe;
    static int s_hiLogProbe;

    public static bool IsNativeWindowAvailable => ProbeLibrary(NativeWindowLib, ref s_nativeWindowProbe);
    public static bool IsNativeVSyncAvailable => ProbeLibrary(NativeVSyncLib, ref s_nativeVSyncProbe);
    public static bool IsHiLogAvailable => ProbeLibrary(HiLogLib, ref s_hiLogProbe);

    static bool ProbeLibrary(string name, ref int state)
    {
        int current = System.Threading.Volatile.Read(ref state);
        if (current != 0) return current > 0;
        bool loaded = NativeLibrary.TryLoad(name, out IntPtr handle);
        if (loaded && handle != IntPtr.Zero)
            NativeLibrary.Free(handle);
        System.Threading.Volatile.Write(ref state, loaded ? 1 : -1);
        return loaded;
    }

    /// <summary>OpenHarmony <c>BufferHandle</c> 头部布局（<c>native_window/buffer_handle.h</c>）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OhBufferHandle
    {
        public int Fd;
        public int Width;
        public int Stride;
        public int Height;
        public int Size;
        public int Format;
        public ulong Usage;
        public IntPtr VirAddr;
        public int Key;
        public ulong PhyAddr;
        public uint ReserveFds;
        public uint ReserveInts;
    }

    public const short POLLIN = 0x0001;
    public const short POLLERR = 0x0008;
    public const short POLLHUP = 0x0010;
    public const short POLLNVAL = 0x0020;
    public const int EINTR = 4;

    /// <summary>POSIX <c>struct pollfd</c>（用于等待 NativeWindow release fence 就绪）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OhPollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    /// <summary>OpenHarmony <c>Region::Rect</c>。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OhRegionRect
    {
        public int X;
        public int Y;
        public uint W;
        public uint H;
    }

    /// <summary>OpenHarmony <c>Region</c>（传递给 <c>OH_NativeWindow_NativeWindowFlushBuffer</c>）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct OhRegion
    {
        public OhRegionRect* Rects;
        public int RectNumber;
    }

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeObjectReference", CallingConvention = CallingConvention.Cdecl)]
    public static extern int NativeObjectReference(IntPtr obj);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeObjectUnreference", CallingConvention = CallingConvention.Cdecl)]
    public static extern int NativeObjectUnreference(IntPtr obj);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeWindowHandleOpt", CallingConvention = CallingConvention.Cdecl)]
    public static extern int NativeWindowHandleOptGeometry(IntPtr window, int code, int width, int height);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeWindowHandleOpt", CallingConvention = CallingConvention.Cdecl)]
    public static extern int NativeWindowHandleOptInt(IntPtr window, int code, int value);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeWindowHandleOpt", CallingConvention = CallingConvention.Cdecl)]
    public static extern int NativeWindowHandleOptUlong(IntPtr window, int code, ulong value);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeWindowRequestBuffer", CallingConvention = CallingConvention.Cdecl)]
    public static extern int RequestBuffer(IntPtr window, out IntPtr buffer, out int fenceFd);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeWindowFlushBuffer", CallingConvention = CallingConvention.Cdecl)]
    public static extern int FlushBuffer(IntPtr window, IntPtr buffer, int fenceFd, OhRegion region);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_NativeWindowAbortBuffer", CallingConvention = CallingConvention.Cdecl)]
    public static extern int AbortBuffer(IntPtr window, IntPtr buffer);

    [DllImport(NativeWindowLib, EntryPoint = "OH_NativeWindow_GetBufferHandleFromNative", CallingConvention = CallingConvention.Cdecl)]
    public static extern OhBufferHandle* GetBufferHandleFromNative(IntPtr buffer);

    [DllImport(NativeVSyncLib, EntryPoint = "OH_NativeVSync_Create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr NativeVSyncCreate(byte* name, uint length);

    [DllImport(NativeVSyncLib, EntryPoint = "OH_NativeVSync_Destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern void NativeVSyncDestroy(IntPtr nativeVSync);

    [DllImport(NativeVSyncLib, EntryPoint = "OH_NativeVSync_RequestFrame", CallingConvention = CallingConvention.Cdecl)]
    public static extern int NativeVSyncRequestFrame(
        IntPtr nativeVSync,
        delegate* unmanaged[Cdecl]<long, IntPtr, void> callback,
        IntPtr data);

    [DllImport(HiLogLib, EntryPoint = "OH_LOG_Print", CallingConvention = CallingConvention.Cdecl)]
    public static extern int HiLogPrint(int type, int level, uint domain, byte* tag, byte* fmt, byte* arg);

    [DllImport(LibC, EntryPoint = "mmap", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr Mmap(IntPtr addr, nuint length, int prot, int flags, int fd, nint offset);

    [DllImport(LibC, EntryPoint = "munmap", CallingConvention = CallingConvention.Cdecl)]
    public static extern int Munmap(IntPtr addr, nuint length);

    [DllImport(LibC, EntryPoint = "close", CallingConvention = CallingConvention.Cdecl)]
    public static extern int CloseFd(int fd);

    [DllImport(LibC, EntryPoint = "poll", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    public static extern int Poll(OhPollFd* fds, nuint nfds, int timeoutMs);

    public static void LogInfo(string tag, string message)
    {
        if (!IsHiLogAvailable) return;
        try
        {
            byte[] tagBytes = System.Text.Encoding.UTF8.GetBytes((tag ?? "AwAUI") + "\0");
            byte[] fmtBytes = System.Text.Encoding.UTF8.GetBytes("%{public}s\0");
            byte[] msgBytes = System.Text.Encoding.UTF8.GetBytes((message ?? string.Empty) + "\0");
            fixed (byte* pTag = tagBytes)
            fixed (byte* pFmt = fmtBytes)
            fixed (byte* pMsg = msgBytes)
            {
                HiLogPrint(LOG_APP, LOG_INFO, 0xD00A001, pTag, pFmt, pMsg);
            }
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }
}

/// <summary>
/// OpenHarmony <c>DisplaySoloist_ExpectedRateRange</c>（<c>native_display_soloist/native_display_soloist.h</c>）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct OhosDisplaySoloistExpectedRateRange
{
    public int Min;
    public int Max;
    public int Expected;
}

/// <summary>
/// OpenHarmony / HarmonyOS NEXT 120Hz LTPO 动态刷新率调度 NDK 绑定（<c>libnative_display_soloist.so</c>，API 12+）。
/// 按需探测动态库并在非鸿蒙宿主安全降级，不抛出 <see cref="DllNotFoundException"/>。
/// </summary>
internal static unsafe class OhosDisplaySoloistNative
{
    public const string LibraryName = "libnative_display_soloist.so";

    static int s_probeState;

    public static bool IsAvailable
    {
        get
        {
            int current = System.Threading.Volatile.Read(ref s_probeState);
            if (current != 0) return current > 0;
            bool loaded = NativeLibrary.TryLoad(LibraryName, out IntPtr handle);
            if (loaded && handle != IntPtr.Zero)
                NativeLibrary.Free(handle);
            System.Threading.Volatile.Write(ref s_probeState, loaded ? 1 : -1);
            return loaded;
        }
    }

    [DllImport(LibraryName, EntryPoint = "OH_DisplaySoloist_Create", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr OH_DisplaySoloist_Create(byte useExclusiveThread);

    [DllImport(LibraryName, EntryPoint = "OH_DisplaySoloist_Destroy", CallingConvention = CallingConvention.Cdecl)]
    public static extern int OH_DisplaySoloist_Destroy(IntPtr displaySoloist);

    [DllImport(LibraryName, EntryPoint = "OH_DisplaySoloist_Start", CallingConvention = CallingConvention.Cdecl)]
    public static extern int OH_DisplaySoloist_Start(IntPtr displaySoloist, IntPtr callback, IntPtr data);

    [DllImport(LibraryName, EntryPoint = "OH_DisplaySoloist_Stop", CallingConvention = CallingConvention.Cdecl)]
    public static extern int OH_DisplaySoloist_Stop(IntPtr displaySoloist);

    [DllImport(LibraryName, EntryPoint = "OH_DisplaySoloist_SetExpectedFrameRateRange", CallingConvention = CallingConvention.Cdecl)]
    public static extern int OH_DisplaySoloist_SetExpectedFrameRateRange(
        IntPtr displaySoloist,
        OhosDisplaySoloistExpectedRateRange* range);
}
