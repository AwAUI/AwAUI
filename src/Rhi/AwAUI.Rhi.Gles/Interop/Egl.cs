using System;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.Gles.Interop;

/// <summary>EGL 1.4 / 1.5 常量与不透明句柄约定。句柄（Display / Config / Surface / Context）一律是指针大小的不透明值。</summary>
internal static class EglConstants
{
    public const int EGL_FALSE = 0;
    public const int EGL_TRUE = 1;
    public const int EGL_NONE = 0x3038;

    // 错误码
    public const int EGL_SUCCESS = 0x3000;
    public const int EGL_NOT_INITIALIZED = 0x3001;
    public const int EGL_BAD_ACCESS = 0x3002;
    public const int EGL_BAD_ALLOC = 0x3003;
    public const int EGL_BAD_ATTRIBUTE = 0x3004;
    public const int EGL_BAD_CONFIG = 0x3005;
    public const int EGL_BAD_CONTEXT = 0x3006;
    public const int EGL_BAD_CURRENT_SURFACE = 0x3007;
    public const int EGL_BAD_DISPLAY = 0x3008;
    public const int EGL_BAD_MATCH = 0x3009;
    public const int EGL_BAD_NATIVE_PIXMAP = 0x300A;
    public const int EGL_BAD_NATIVE_WINDOW = 0x300B;
    public const int EGL_BAD_PARAMETER = 0x300C;
    public const int EGL_BAD_SURFACE = 0x300D;
    /// <summary>上下文已丢失（GPU 重置 / 驱动更新）。之后必须丢弃设备资源并重建设备。</summary>
    public const int EGL_CONTEXT_LOST = 0x300E;

    // 配置属性
    public const int EGL_ALPHA_SIZE = 0x3021;
    public const int EGL_BLUE_SIZE = 0x3022;
    public const int EGL_GREEN_SIZE = 0x3023;
    public const int EGL_RED_SIZE = 0x3024;
    public const int EGL_DEPTH_SIZE = 0x3025;
    public const int EGL_STENCIL_SIZE = 0x3026;
    public const int EGL_CONFIG_CAVEAT = 0x3027;
    public const int EGL_CONFIG_ID = 0x3028;
    public const int EGL_LEVEL = 0x3029;
    public const int EGL_MAX_PBUFFER_WIDTH = 0x302C;
    public const int EGL_NATIVE_RENDERABLE = 0x302D;
    public const int EGL_NATIVE_VISUAL_ID = 0x302E;
    public const int EGL_NATIVE_VISUAL_TYPE = 0x302F;
    public const int EGL_SAMPLES = 0x3031;
    public const int EGL_SAMPLE_BUFFERS = 0x3032;
    public const int EGL_SURFACE_TYPE = 0x3033;
    public const int EGL_RENDERABLE_TYPE = 0x3040;
    public const int EGL_CONFORMANT = 0x3042;
    public const int EGL_COLOR_BUFFER_TYPE = 0x303F;
    public const int EGL_RGB_BUFFER = 0x308E;

    public const int EGL_WINDOW_BIT = 0x0004;
    public const int EGL_PBUFFER_BIT = 0x0001;

    public const int EGL_OPENGL_ES_API = 0x30A0;
    public const int EGL_OPENGL_ES2_BIT = 0x0004;
    public const int EGL_OPENGL_ES3_BIT = 0x0040;

    // 上下文属性
    public const int EGL_CONTEXT_CLIENT_VERSION = 0x3098;

    // 表面属性
    public const int EGL_WIDTH = 0x3057;
    public const int EGL_HEIGHT = 0x3056;

    // 平台类型（EGL_EXT_platform_base）
    public const uint EGL_PLATFORM_X11_KHR = 0x31D5;
    public const uint EGL_PLATFORM_WAYLAND_KHR = 0x31D8;
    public const uint EGL_PLATFORM_ANGLE_ANGLE = 0x3202;

    // 扩展查询与 EGLImage / DMA-BUF / Android HardwareBuffer 互操作常量
    public const int EGL_EXTENSIONS = 0x3055;
    public const int EGL_IMAGE_PRESERVED_KHR = 0x30D2;
    public const uint EGL_NATIVE_BUFFER_ANDROID = 0x3140;
    public const uint EGL_LINUX_DMA_BUF_EXT = 0x3270;
    public const int EGL_LINUX_DRM_FOURCC_EXT = 0x3271;
    public const int EGL_DMA_BUF_PLANE0_FD_EXT = 0x3272;
    public const int EGL_DMA_BUF_PLANE0_OFFSET_EXT = 0x3273;
    public const int EGL_DMA_BUF_PLANE0_PITCH_EXT = 0x3274;
    public const int EGL_DMA_BUF_PLANE0_MODIFIER_LO_EXT = 0x3443;
    public const int EGL_DMA_BUF_PLANE0_MODIFIER_HI_EXT = 0x3444;

    // DRM FourCC（小端四字符码，与 drm_fourcc.h 一致）
    public const int DRM_FORMAT_ABGR8888 = 0x34324241;       // 'A','B','2','4' -> 内存序 R,G,B,A
    public const int DRM_FORMAT_ARGB8888 = 0x34325241;       // 'A','R','2','4' -> 内存序 B,G,R,A
    public const int DRM_FORMAT_ABGR16161616F = 0x48344241;  // 'A','B','4','H' -> 内存序 R16F,G16F,B16F,A16F

    public static readonly IntPtr EGL_NO_CONTEXT = IntPtr.Zero;
    public static readonly IntPtr EGL_NO_SURFACE = IntPtr.Zero;
    public static readonly IntPtr EGL_NO_IMAGE_KHR = IntPtr.Zero;
    public static readonly IntPtr EGL_DEFAULT_DISPLAY = IntPtr.Zero;
}

/// <summary>原生显示的类别（选择 <c>eglGetPlatformDisplay</c> 的 platform 参数）。</summary>
internal enum EglNativeDisplayKind
{
    /// <summary><c>EGL_DEFAULT_DISPLAY</c>（Android、ANGLE、以及 eglGetDisplay 的平台默认值）。</summary>
    Default,
    X11,
    Wayland,
}

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglGetDisplayDelegate(IntPtr nativeDisplay);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglGetPlatformDisplayDelegate(uint platform, IntPtr nativeDisplay, IntPtr attribList);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglInitializeDelegate(IntPtr display, out int major, out int minor);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglTerminateDelegate(IntPtr display);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglGetProcAddressDelegate([MarshalAs(UnmanagedType.LPStr)] string procName);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglChooseConfigDelegate(IntPtr display, int[] attribList, IntPtr configs, int configSize, out int numConfig);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglGetConfigAttribDelegate(IntPtr display, IntPtr config, int attribute, out int value);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglCreateWindowSurfaceDelegate(IntPtr display, IntPtr config, IntPtr nativeWindow, int[] attribList);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglCreatePbufferSurfaceDelegate(IntPtr display, IntPtr config, int[] attribList);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglCreateContextDelegate(IntPtr display, IntPtr config, IntPtr shareContext, int[] attribList);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglMakeCurrentDelegate(IntPtr display, IntPtr drawSurface, IntPtr readSurface, IntPtr context);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglSwapBuffersDelegate(IntPtr display, IntPtr surface);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglSwapIntervalDelegate(IntPtr display, int interval);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglQuerySurfaceDelegate(IntPtr display, IntPtr surface, int attribute, out int value);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglDestroySurfaceDelegate(IntPtr display, IntPtr surface);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglDestroyContextDelegate(IntPtr display, IntPtr context);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int EglGetErrorDelegate();

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglBindApiDelegate(uint api);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglGetCurrentContextDelegate();

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglGetCurrentSurfaceDelegate(int readDraw);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglReleaseThreadDelegate();

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglQueryStringDelegate(IntPtr display, int name);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglCreateImageKhrDelegate(IntPtr display, IntPtr context, uint target, IntPtr buffer, int[]? attribList);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint EglDestroyImageKhrDelegate(IntPtr display, IntPtr image);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr EglGetNativeClientBufferAndroidDelegate(IntPtr aHardwareBuffer);

/// <summary>
/// 动态装载的 EGL 入口点。构造函数只在 <see cref="TryLoad"/> 中调用；必需入口点缺失时 <see cref="TryLoad"/> 返回 null。
/// <para>入口点用 <c>dlsym</c> / <c>GetProcAddress</c> 从已装载的 EGL 库解析（不用 DllImport 绑定固定库名），
/// 因此同一份二进制可以跑在 Linux 的 libEGL.so.1、Android 的 libEGL.so 与 ANGLE 上。</para>
/// </summary>
internal sealed class EglApi
{
    /// <summary>候选库名，按优先顺序。前三个是 Linux / Android，后面是 macOS / Windows 上的 ANGLE。</summary>
    internal static readonly string[] LibraryNames =
    {
        "libEGL.so.1", "libEGL.so", "libEGL.dylib", "libEGL.dll", "EGL",
    };

    readonly IntPtr _handle;

    EglApi(IntPtr handle,
        EglGetDisplayDelegate? getDisplay,
        EglGetPlatformDisplayDelegate? getPlatformDisplay,
        EglInitializeDelegate initialize,
        EglTerminateDelegate terminate,
        EglGetProcAddressDelegate getProcAddress,
        EglChooseConfigDelegate chooseConfig,
        EglCreateWindowSurfaceDelegate createWindowSurface,
        EglCreatePbufferSurfaceDelegate createPbufferSurface,
        EglCreateContextDelegate createContext,
        EglMakeCurrentDelegate makeCurrent,
        EglSwapBuffersDelegate swapBuffers,
        EglSwapIntervalDelegate swapInterval,
        EglDestroySurfaceDelegate destroySurface,
        EglDestroyContextDelegate destroyContext,
        EglGetErrorDelegate getError,
        EglBindApiDelegate bindApi,
        EglGetCurrentContextDelegate getCurrentContext,
        EglQuerySurfaceDelegate? querySurface,
        EglGetConfigAttribDelegate? getConfigAttrib,
        EglReleaseThreadDelegate? releaseThread,
        EglQueryStringDelegate? queryString,
        EglCreateImageKhrDelegate? createImageKhr,
        EglDestroyImageKhrDelegate? destroyImageKhr,
        EglGetNativeClientBufferAndroidDelegate? getNativeClientBufferAndroid)
    {
        _handle = handle;
        GetDisplay = getDisplay;
        GetPlatformDisplay = getPlatformDisplay;
        Initialize = initialize;
        Terminate = terminate;
        GetProcAddress = getProcAddress;
        ChooseConfig = chooseConfig;
        CreateWindowSurface = createWindowSurface;
        CreatePbufferSurface = createPbufferSurface;
        CreateContext = createContext;
        MakeCurrent = makeCurrent;
        SwapBuffers = swapBuffers;
        SwapInterval = swapInterval;
        DestroySurface = destroySurface;
        DestroyContext = destroyContext;
        GetError = getError;
        BindApi = bindApi;
        GetCurrentContext = getCurrentContext;
        QuerySurface = querySurface;
        GetConfigAttrib = getConfigAttrib;
        ReleaseThread = releaseThread;
        QueryString = queryString;
        CreateImageKhr = createImageKhr;
        DestroyImageKhr = destroyImageKhr;
        GetNativeClientBufferAndroid = getNativeClientBufferAndroid;
    }

    public IntPtr Handle => _handle;

    public EglGetDisplayDelegate? GetDisplay { get; }
    public EglGetPlatformDisplayDelegate? GetPlatformDisplay { get; }
    public EglInitializeDelegate Initialize { get; }
    public EglTerminateDelegate Terminate { get; }
    public EglGetProcAddressDelegate GetProcAddress { get; }
    public EglChooseConfigDelegate ChooseConfig { get; }
    public EglCreateWindowSurfaceDelegate CreateWindowSurface { get; }
    public EglCreatePbufferSurfaceDelegate CreatePbufferSurface { get; }
    public EglCreateContextDelegate CreateContext { get; }
    public EglMakeCurrentDelegate MakeCurrent { get; }
    public EglSwapBuffersDelegate SwapBuffers { get; }
    public EglSwapIntervalDelegate SwapInterval { get; }
    public EglDestroySurfaceDelegate DestroySurface { get; }
    public EglDestroyContextDelegate DestroyContext { get; }
    public EglGetErrorDelegate GetError { get; }
    public EglBindApiDelegate BindApi { get; }
    public EglGetCurrentContextDelegate GetCurrentContext { get; }
    public EglQuerySurfaceDelegate? QuerySurface { get; }
    public EglGetConfigAttribDelegate? GetConfigAttrib { get; }
    public EglReleaseThreadDelegate? ReleaseThread { get; }
    public EglQueryStringDelegate? QueryString { get; }
    public EglCreateImageKhrDelegate? CreateImageKhr { get; }
    public EglDestroyImageKhrDelegate? DestroyImageKhr { get; }
    public EglGetNativeClientBufferAndroidDelegate? GetNativeClientBufferAndroid { get; }

    public string QueryExtensions(IntPtr display)
    {
        if (QueryString is null) return string.Empty;
        var ptr = QueryString(display, EglConstants.EGL_EXTENSIONS);
        return ptr == IntPtr.Zero ? string.Empty : (unsafe(Marshal.PtrToStringAnsi(ptr)) ?? string.Empty);
    }

    /// <summary>探测并解析 EGL；没有可用的 EGL 库或必需入口点时返回 null。</summary>
    public static EglApi? TryLoad()
    {
        var handle = NativeLibraryLoader.TryLoad(LibraryNames);
        if (handle == IntPtr.Zero) return null;

        T? Get<T>(string name) where T : Delegate
        {
            var p = NativeLibraryLoader.TryGetExport(handle, name);
            return NativeLibraryLoader.TryGetDelegate<T>(p);
        }

        var getDisplay = Get<EglGetDisplayDelegate>("eglGetDisplay");
        var getPlatformDisplay = Get<EglGetPlatformDisplayDelegate>("eglGetPlatformDisplay");
        if (getPlatformDisplay is null)
            getPlatformDisplay = Get<EglGetPlatformDisplayDelegate>("eglGetPlatformDisplayEXT");
        if (getDisplay is null && getPlatformDisplay is null) return null;

        var initialize = Get<EglInitializeDelegate>("eglInitialize");
        var terminate = Get<EglTerminateDelegate>("eglTerminate");
        var getProcAddress = Get<EglGetProcAddressDelegate>("eglGetProcAddress");
        var chooseConfig = Get<EglChooseConfigDelegate>("eglChooseConfig");
        var createWindowSurface = Get<EglCreateWindowSurfaceDelegate>("eglCreateWindowSurface");
        var createPbufferSurface = Get<EglCreatePbufferSurfaceDelegate>("eglCreatePbufferSurface");
        var createContext = Get<EglCreateContextDelegate>("eglCreateContext");
        var makeCurrent = Get<EglMakeCurrentDelegate>("eglMakeCurrent");
        var swapBuffers = Get<EglSwapBuffersDelegate>("eglSwapBuffers");
        var swapInterval = Get<EglSwapIntervalDelegate>("eglSwapInterval");
        var destroySurface = Get<EglDestroySurfaceDelegate>("eglDestroySurface");
        var destroyContext = Get<EglDestroyContextDelegate>("eglDestroyContext");
        var getError = Get<EglGetErrorDelegate>("eglGetError");
        var bindApi = Get<EglBindApiDelegate>("eglBindAPI");
        var getCurrentContext = Get<EglGetCurrentContextDelegate>("eglGetCurrentContext");

        if (initialize is null || terminate is null || getProcAddress is null || chooseConfig is null
            || createWindowSurface is null || createPbufferSurface is null || createContext is null
            || makeCurrent is null || swapBuffers is null || swapInterval is null
            || destroySurface is null || destroyContext is null || getError is null
            || bindApi is null || getCurrentContext is null)
            return null;

        T? GetExt<T>(string name) where T : Delegate
        {
            var p = getProcAddress(name);
            if (p == IntPtr.Zero) p = NativeLibraryLoader.TryGetExport(handle, name);
            return NativeLibraryLoader.TryGetDelegate<T>(p);
        }

        return new EglApi(handle, getDisplay, getPlatformDisplay, initialize, terminate, getProcAddress,
            chooseConfig, createWindowSurface, createPbufferSurface, createContext, makeCurrent, swapBuffers,
            swapInterval, destroySurface, destroyContext, getError, bindApi, getCurrentContext,
            Get<EglQuerySurfaceDelegate>("eglQuerySurface"),
            Get<EglGetConfigAttribDelegate>("eglGetConfigAttrib"),
            Get<EglReleaseThreadDelegate>("eglReleaseThread"),
            Get<EglQueryStringDelegate>("eglQueryString"),
            GetExt<EglCreateImageKhrDelegate>("eglCreateImageKHR"),
            GetExt<EglDestroyImageKhrDelegate>("eglDestroyImageKHR"),
            GetExt<EglGetNativeClientBufferAndroidDelegate>("eglGetNativeClientBufferANDROID"));
    }

    /// <summary>取得原生显示对应的 EGLDisplay；失败时返回 0。优先用 EGL 1.5 的 <c>eglGetPlatformDisplay</c>。</summary>
    public IntPtr GetDisplayFor(EglNativeDisplayKind kind, IntPtr nativeDisplay)
    {
        uint platform = kind switch
        {
            EglNativeDisplayKind.X11 => EglConstants.EGL_PLATFORM_X11_KHR,
            EglNativeDisplayKind.Wayland => EglConstants.EGL_PLATFORM_WAYLAND_KHR,
            _ => 0,
        };
        if (platform != 0 && GetPlatformDisplay is not null)
        {
            var d = GetPlatformDisplay(platform, nativeDisplay, IntPtr.Zero);
            if (d != IntPtr.Zero) return d;
        }
        // Default（Android、ANGLE、以及 EGL_DEFAULT_DISPLAY）用 eglGetDisplay：platform 的取值因实现而异，
        // 传 0 在 Mesa 上是 EGL_BAD_PARAMETER。
        return GetDisplay?.Invoke(nativeDisplay) ?? IntPtr.Zero;
    }
}
