using System;
using System.Runtime.InteropServices;

namespace AwAUI.X11.Interop;

/// <summary>
/// XRandR（libXrandr）的最小互操作：订阅显示器布局变化事件（DllImport），以及多显示器枚举（design/59 §4.2）。
/// 枚举 API 经 <see cref="NativeLibrary.TryLoad(string, out IntPtr)"/> 动态加载并逐个取函数指针：
/// libXrandr 未安装、版本低于 1.2 或缺少某个导出时，<see cref="AwAUI.X11.X11Screens"/> 静默退回 Xlib 单屏路径。
/// </summary>
internal static unsafe class Xrandr
{
    const string Lib = "libXrandr.so.2";

    /// <summary>RR 事件基值 + <see cref="ScreenChangeNotify"/> 即 RRScreenChangeNotify 的事件类型。</summary>
    public const int ScreenChangeNotify = 0;

    /// <summary>RR 事件基值 + <see cref="Notify"/> 即 RRNotify（CRTC / 输出变化，RandR 1.2+）。</summary>
    public const int Notify = 1;

    /// <summary>RRScreenChangeNotifyMask（randr.h）。</summary>
    public const int ScreenChangeNotifyMask = 1;

    /// <summary>RRCrtcChangeNotifyMask | RROutputChangeNotifyMask（randr.h，RandR 1.2+）。</summary>
    public const int CrtcChangeNotifyMask = 1 << 1, OutputChangeNotifyMask = 1 << 2;

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int XRRQueryExtension(IntPtr display, out int eventBase, out int errorBase);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void XRRSelectInput(IntPtr display, ulong window, int mask);

    /// <summary>用事件里的新布局更新 Xlib 的屏幕尺寸缓存；返回是否更新。</summary>
    [DllImport(Lib, ExactSpelling = true)]
    public static extern int XRRUpdateConfiguration(XEvent* ev);

    // ------------------------------------------------------------ 多显示器枚举（动态加载）

    static readonly object Gate = new();
    static bool s_loaded;
    static delegate* unmanaged<IntPtr, int*, int*, int> s_queryVersion;
    static delegate* unmanaged<IntPtr, ulong, XRRScreenResources*> s_getScreenResourcesCurrent;
    static delegate* unmanaged<IntPtr, ulong, XRRScreenResources*> s_getScreenResources;
    static delegate* unmanaged<XRRScreenResources*, void> s_freeScreenResources;
    static delegate* unmanaged<IntPtr, XRRScreenResources*, ulong, XRROutputInfo*> s_getOutputInfo;
    static delegate* unmanaged<XRROutputInfo*, void> s_freeOutputInfo;
    static delegate* unmanaged<IntPtr, XRRScreenResources*, ulong, XRRCrtcInfo*> s_getCrtcInfo;
    static delegate* unmanaged<XRRCrtcInfo*, void> s_freeCrtcInfo;
    static delegate* unmanaged<IntPtr, ulong, ulong> s_getOutputPrimary;

    /// <summary>
    /// 加载 libXrandr 并解析枚举所需的导出；资源 / 输出 / CRTC 的查询与释放函数缺一不可，主输出查询可选（RandR 1.3）。
    /// </summary>
    public static bool MonitorApiAvailable
    {
        get
        {
            lock (Gate)
            {
                if (!s_loaded)
                {
                    s_loaded = true;
                    LoadMonitorApi();
                }
                return s_getOutputInfo != null && s_freeOutputInfo != null && s_getCrtcInfo != null && s_freeCrtcInfo != null
                    && s_freeScreenResources != null && (s_getScreenResourcesCurrent != null || s_getScreenResources != null);
            }
        }
    }

    static void LoadMonitorApi()
    {
        if (!NativeLibrary.TryLoad(Lib, out IntPtr lib) || lib == IntPtr.Zero) return;
        if (NativeLibrary.TryGetExport(lib, "XRRQueryVersion", out IntPtr p))
            s_queryVersion = (delegate* unmanaged<IntPtr, int*, int*, int>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRGetScreenResourcesCurrent", out p))
            s_getScreenResourcesCurrent = (delegate* unmanaged<IntPtr, ulong, XRRScreenResources*>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRGetScreenResources", out p))
            s_getScreenResources = (delegate* unmanaged<IntPtr, ulong, XRRScreenResources*>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRFreeScreenResources", out p))
            s_freeScreenResources = (delegate* unmanaged<XRRScreenResources*, void>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRGetOutputInfo", out p))
            s_getOutputInfo = (delegate* unmanaged<IntPtr, XRRScreenResources*, ulong, XRROutputInfo*>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRFreeOutputInfo", out p))
            s_freeOutputInfo = (delegate* unmanaged<XRROutputInfo*, void>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRGetCrtcInfo", out p))
            s_getCrtcInfo = (delegate* unmanaged<IntPtr, XRRScreenResources*, ulong, XRRCrtcInfo*>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRFreeCrtcInfo", out p))
            s_freeCrtcInfo = (delegate* unmanaged<XRRCrtcInfo*, void>)p;
        if (NativeLibrary.TryGetExport(lib, "XRRGetOutputPrimary", out p))
            s_getOutputPrimary = (delegate* unmanaged<IntPtr, ulong, ulong>)p;
        // 库句柄不释放：函数指针在进程生命周期内保持有效
    }

    /// <summary>服务器端 RandR 版本是否至少为 1.2（输出 / CRTC 模型）。没有版本查询导出时按可用处理。</summary>
    public static bool ServerSupportsOutputs(IntPtr display)
    {
        if (!MonitorApiAvailable) return false;
        if (s_queryVersion == null) return true;
        int major = 0, minor = 0;
        if (s_queryVersion(display, &major, &minor) == 0) return false;
        return major > 1 || (major == 1 && minor >= 2);
    }

    /// <summary>
    /// 当前屏幕资源：优先 <c>XRRGetScreenResourcesCurrent</c>（RandR 1.3，不触发硬件重新探测，不阻塞），否则退回
    /// <c>XRRGetScreenResources</c>。返回值必须用 <see cref="FreeScreenResources"/> 释放。
    /// </summary>
    public static XRRScreenResources* GetScreenResources(IntPtr display, ulong root)
    {
        if (!MonitorApiAvailable) return null;
        return s_getScreenResourcesCurrent != null
            ? s_getScreenResourcesCurrent(display, root)
            : s_getScreenResources(display, root);
    }

    public static void FreeScreenResources(XRRScreenResources* resources)
    {
        if (resources != null && s_freeScreenResources != null) s_freeScreenResources(resources);
    }

    /// <summary>输出信息；必须用 <see cref="FreeOutputInfo"/> 释放。</summary>
    public static XRROutputInfo* GetOutputInfo(IntPtr display, XRRScreenResources* resources, ulong output) =>
        s_getOutputInfo != null ? s_getOutputInfo(display, resources, output) : null;

    public static void FreeOutputInfo(XRROutputInfo* info)
    {
        if (info != null && s_freeOutputInfo != null) s_freeOutputInfo(info);
    }

    /// <summary>CRTC 信息；必须用 <see cref="FreeCrtcInfo"/> 释放。</summary>
    public static XRRCrtcInfo* GetCrtcInfo(IntPtr display, XRRScreenResources* resources, ulong crtc) =>
        s_getCrtcInfo != null ? s_getCrtcInfo(display, resources, crtc) : null;

    public static void FreeCrtcInfo(XRRCrtcInfo* info)
    {
        if (info != null && s_freeCrtcInfo != null) s_freeCrtcInfo(info);
    }

    /// <summary>主输出（RandR 1.3）；未设置或不支持时为 0。</summary>
    public static ulong GetOutputPrimary(IntPtr display, ulong root) =>
        s_getOutputPrimary != null ? s_getOutputPrimary(display, root) : 0;
}

/// <summary>XRRScreenResources（Xrandr.h，LP64）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XRRScreenResources
{
    public ulong timestamp;          // 0  Time
    public ulong configTimestamp;    // 8  Time
    public int ncrtc;                // 16
    public ulong* crtcs;             // 24 RRCrtc*
    public int noutput;              // 32
    public ulong* outputs;           // 40 RROutput*
    public int nmode;                // 48
    public IntPtr modes;             // 56 XRRModeInfo*
}

/// <summary>XRROutputInfo（Xrandr.h，LP64）。只读取前面用到的成员，但完整声明以保证偏移正确。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XRROutputInfo
{
    public ulong timestamp;          // 0  Time
    public ulong crtc;               // 8  RRCrtc
    public byte* name;               // 16 char*
    public int nameLen;              // 24
    public ulong mm_width;           // 32 unsigned long
    public ulong mm_height;          // 40 unsigned long
    public ushort connection;        // 48 Connection
    public ushort subpixel_order;    // 50 SubpixelOrder
    public int ncrtc;                // 52
    public ulong* crtcs;             // 56
    public int nclone;               // 64
    public ulong* clones;            // 72
    public int nmode;                // 80
    public int npreferred;           // 84
    public ulong* modes;             // 88
}

/// <summary>XRRCrtcInfo（Xrandr.h，LP64）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct XRRCrtcInfo
{
    public ulong timestamp;          // 0  Time
    public int x, y;                 // 8, 12
    public uint width, height;       // 16, 20
    public ulong mode;               // 24 RRMode
    public ushort rotation;          // 32 Rotation
    public int noutput;              // 36
    public ulong* outputs;           // 40
    public ushort rotations;         // 48 Rotation
    public int npossible;            // 52
    public ulong* possible;          // 56
}
