using System;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// 最近一次 GLES 窗口呈现的诊断快照：记录交换链逻辑像素尺寸、缓存的 EGL 查询尺寸、
/// 实际生效的默认帧缓冲呈现区域（左下角原点）以及提交给 <c>glBlitFramebuffer</c> 的精确源/目的坐标。
/// </summary>
public readonly struct GlesPresentationInfo
{
    public GlesPresentationInfo(
        PixelSize swapchainSize,
        PixelSize queriedEglSurfaceSize,
        PixelRect presentationRect,
        bool usedDirectFramebuffer,
        int blitSourceX0 = 0,
        int blitSourceY0 = 0,
        int blitSourceX1 = 0,
        int blitSourceY1 = 0,
        int blitDestinationX0 = 0,
        int blitDestinationY0 = 0,
        int blitDestinationX1 = 0,
        int blitDestinationY1 = 0)
    {
        SwapchainSize = swapchainSize;
        QueriedEglSurfaceSize = queriedEglSurfaceSize;
        PresentationRect = presentationRect;
        UsedDirectFramebuffer = usedDirectFramebuffer;
        BlitSourceX0 = blitSourceX0;
        BlitSourceY0 = blitSourceY0;
        BlitSourceX1 = blitSourceX1;
        BlitSourceY1 = blitSourceY1;
        BlitDestinationX0 = blitDestinationX0;
        BlitDestinationY0 = blitDestinationY0;
        BlitDestinationX1 = blitDestinationX1;
        BlitDestinationY1 = blitDestinationY1;
    }

    internal static GlesPresentationInfo Direct(PixelSize swapchainSize, PixelSize queriedEglSurfaceSize, PixelRect presentationRect) =>
        new(swapchainSize, queriedEglSurfaceSize, presentationRect, usedDirectFramebuffer: true);

    internal static GlesPresentationInfo Blit(
        PixelSize swapchainSize,
        PixelSize queriedEglSurfaceSize,
        PixelRect presentationRect,
        GlBlitRect source,
        GlBlitRect destination) =>
        new(swapchainSize, queriedEglSurfaceSize, presentationRect, usedDirectFramebuffer: false,
            source.X0, source.Y0, source.X1, source.Y1,
            destination.X0, destination.Y0, destination.X1, destination.Y1);

    /// <summary>交换链逻辑目标像素尺寸。</summary>
    public PixelSize SwapchainSize { get; }

    /// <summary>最近一次 <c>eglQuerySurface(EGL_WIDTH / EGL_HEIGHT)</c> 返回的尺寸；未查询或失败时为空。</summary>
    public PixelSize QueriedEglSurfaceSize { get; }

    /// <summary>默认帧缓冲（FBO 0，左下角原点）中实际使用的有效呈现矩形。</summary>
    public PixelRect PresentationRect { get; }

    /// <summary>本帧是否直接渲染到默认帧缓冲（FBO 0）；为 false 表示走离屏纹理 + <c>glBlitFramebuffer</c> 呈现。</summary>
    public bool UsedDirectFramebuffer { get; }

    public int BlitSourceX0 { get; }
    public int BlitSourceY0 { get; }
    public int BlitSourceX1 { get; }
    public int BlitSourceY1 { get; }
    public int BlitDestinationX0 { get; }
    public int BlitDestinationY0 { get; }
    public int BlitDestinationX1 { get; }
    public int BlitDestinationY1 { get; }

    public override string ToString() => UsedDirectFramebuffer
        ? $"direct swapchain={SwapchainSize} egl={QueriedEglSurfaceSize} region={PresentationRect}"
        : $"blit swapchain={SwapchainSize} egl={QueriedEglSurfaceSize} region={PresentationRect} src=({BlitSourceX0},{BlitSourceY0})->({BlitSourceX1},{BlitSourceY1}) dst=({BlitDestinationX0},{BlitDestinationY0})->({BlitDestinationX1},{BlitDestinationY1})";
}

/// <summary>
/// EGL 窗口表面的交换链。每帧先渲染到一张 RGBA8 离屏纹理（FBO），提交时把这张纹理
/// <c>glBlitFramebuffer</c> 到窗口的默认帧缓冲（上下翻转）并 <c>eglSwapBuffers</c>。
/// 与 Metal 的 CAMetalLayer 交换链语义相同：取得的纹理只在本帧有效、内容未定义（每帧完整重画）。
/// <para>
/// 表面尚未创建（<c>Window</c> / <c>ANativeWindow</c> / <c>wl_egl_window</c> 为 0）或尺寸为 0 时
/// <see cref="AcquireNextTexture"/> 返回 null，调用方跳过本帧。
/// </para>
/// <para>交换间隔（vsync）由 <see cref="SwapInterval"/> 控制，默认 1（跟随显示器刷新）；0 关闭垂直同步。</para>
/// </summary>
public sealed class GlesSwapchain : GpuSwapchain
{
    readonly GlesDevice _device;
    readonly NativeSurface _surface;
    readonly IntPtr _eglDisplay;
    readonly IntPtr _config;
    readonly bool _recreateSurfaceOnResize;
    readonly IAndroidWindowSurface? _androidSurface;
    readonly IOhosWindowSurface? _ohosSurface;
    readonly IWlEglSurface? _waylandSurface;
    readonly IX11WindowSurface? _x11Surface;
    readonly IWin32WindowSurface? _win32Surface;
    IntPtr _boundNativeWindow;
    IntPtr _eglSurface;
    PixelSize _size;
    PixelSize _cachedEglSurfaceSize;
    bool _surfaceResizePending;
    bool _surfaceSizeVerified;
    PixelSize _recreatedForSize;
    GlesTexture? _texture;
    GlesPresentationInfo? _lastPresentation;
    int _swapInterval = 1;
    int? _appliedSwapInterval;

    GlesSwapchain(GlesDevice device, NativeSurface surface, IntPtr config, IntPtr boundNativeWindow, IntPtr eglSurface, PixelSize size, bool recreateSurfaceOnResize)
    {
        _device = device;
        _surface = surface;
        _eglDisplay = device.EglDisplay;
        _config = config;
        _recreateSurfaceOnResize = recreateSurfaceOnResize;
        _androidSurface = surface.GetFeature<IAndroidWindowSurface>();
        _ohosSurface = _androidSurface is null ? surface.GetFeature<IOhosWindowSurface>() : null;
        _waylandSurface = _androidSurface is null && _ohosSurface is null ? surface.GetFeature<IWlEglSurface>() : null;
        _x11Surface = _androidSurface is null && _ohosSurface is null && _waylandSurface is null ? surface.GetFeature<IX11WindowSurface>() : null;
        _win32Surface = _androidSurface is null && _ohosSurface is null && _waylandSurface is null && _x11Surface is null ? surface.GetFeature<IWin32WindowSurface>() : null;
        _boundNativeWindow = boundNativeWindow;
        _eglSurface = eglSurface;
        _size = size;
        surface.Releasing += ReleaseWindowSurface;
    }

    /// <summary>为本表面创建交换链；表面不提供本设备能用的原生窗口时抛 <see cref="NotSupportedException"/>。</summary>
    internal static GlesSwapchain Create(GlesDevice device, NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        var egl = device.Egl;
        var display = device.EglDisplay;
        IntPtr nativeWindow;
        bool alpha;
        bool recreateSurfaceOnResize = false;
        IntPtr visualId = IntPtr.Zero;
        int[] configAttributes;

        if (surface.GetFeature<IWlEglSurface>() is { } wayland)
        {
            EnsureSameDisplay(device, egl.GetDisplayFor(EglNativeDisplayKind.Wayland, wayland.WlDisplay), "Wayland");
            nativeWindow = wayland.WlEglWindow;
            alpha = true;
            configAttributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha);
        }
        else if (surface.GetFeature<IX11WindowSurface>() is { } x11)
        {
            EnsureSameDisplay(device, egl.GetDisplayFor(EglNativeDisplayKind.X11, x11.Display), "X11");
            nativeWindow = x11.Window;
            visualId = x11.VisualId;
            alpha = visualId == IntPtr.Zero;
            configAttributes = EglConfigAttributes.BuildWindow(visualId, alpha);
        }
        else if (surface.GetFeature<IAndroidWindowSurface>() is { } android)
        {
            nativeWindow = android.ANativeWindow;
            alpha = true;
            recreateSurfaceOnResize = true;
            configAttributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha);
        }
        else if (surface.GetFeature<IOhosWindowSurface>() is { } ohos)
        {
            nativeWindow = ohos.OhNativeWindow;
            alpha = true;
            recreateSurfaceOnResize = true;
            configAttributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha);
        }
        else if (surface.GetFeature<IWin32WindowSurface>() is { } win32)
        {
            nativeWindow = win32.Hwnd;
            alpha = true;
            configAttributes = EglConfigAttributes.BuildWindow(IntPtr.Zero, alpha);
        }
        else
        {
            throw new NotSupportedException(
                "The GLES device requires a surface that provides IX11WindowSurface, IWlEglSurface, IAndroidWindowSurface, IOhosWindowSurface or IWin32WindowSurface.");
        }

        // 上下文与窗口表面必须使用同一个 EGL config（否则呈现时 eglMakeCurrent 报 EGL_BAD_MATCH）。
        // CreateForSurface 已用窗口的配置属性创建上下文，这里直接复用；不是的话退回重新选择并明确报错。
        IntPtr config;
        if (device.Config != IntPtr.Zero && ConfigMatchesWindow(egl, display, device.Config, visualId))
        {
            config = device.Config;
        }
        else if (!TryChooseConfig(egl, display, configAttributes, out config))
        {
            // 该窗口的视觉没有对应的 ES3 窗口配置：只影响这个窗口，不是 EGL 初始化失败。
            throw new GlesVisualMismatchException(
                "EGL has no OpenGL ES 3.0 window config for this surface's visual (VisualID=" +
                (visualId == IntPtr.Zero ? "unknown" : "0x" + EglConfigAttributes.ToEglInt(visualId).ToString("X", System.Globalization.CultureInfo.InvariantCulture)) + ").");
        }
        else if (device.Config != IntPtr.Zero && config != device.Config)
        {
            // 设备上下文绑定在另一个 EGL config（另一种视觉）上：同一个 EGL 设备只能服务一种视觉。
            throw new GlesVisualMismatchException(
                "The GLES device's EGL config does not match this window surface (the device was created for another visual). " +
                "Create a separate device with GlesDevice.CreateForSurface(surface) for windows that need a different visual.");
        }

        if (nativeWindow == IntPtr.Zero)
        {
            // 平台窗口还在创建 / 已经销毁（例如 Android SurfaceView 尚未 SurfaceCreated）：
            // 保存 config 与 surface，在 AcquireNextTexture 时按需延迟绑定 ANativeWindow。
            return new GlesSwapchain(device, surface, config, IntPtr.Zero, IntPtr.Zero, surface.Size, recreateSurfaceOnResize);
        }

        var eglSurface = egl.CreateWindowSurface(display, config, nativeWindow, new[] { EglConstants.EGL_NONE });
        if (eglSurface == IntPtr.Zero)
        {
            int error = egl.GetError();
            if (error == EglConstants.EGL_CONTEXT_LOST) device.MarkLost();
            throw new GpuException($"eglCreateWindowSurface failed (0x{error:X4}).");
        }
        return new GlesSwapchain(device, surface, config, nativeWindow, eglSurface, surface.Size, recreateSurfaceOnResize);
    }

    static void EnsureSameDisplay(GlesDevice device, IntPtr display, string platform)
    {
        if (display == IntPtr.Zero)
            throw new NotSupportedException($"Could not obtain the EGL display for this {platform} surface.");
        if (display != device.EglDisplay)
            throw new NotSupportedException(
                $"The {platform} surface uses a native display that differs from the device's EGL display. " +
                "Create the device with GlesDevice.CreateForSurface(surface) (or the same native display) so the context is shared.");
    }

    /// <summary>设备的 config 是否能用于这个窗口（支持 EGL_WINDOW_BIT，且视觉与 X11 <c>VisualID</c> 匹配）。</summary>
    static bool ConfigMatchesWindow(EglApi egl, IntPtr display, IntPtr config, IntPtr visualId)
    {
        if (egl.GetConfigAttrib is null) return true;
        return GlesWindowConfig.IsCompatible(
            name => egl.GetConfigAttrib(display, config, name, out int value) != 0 ? value : (int?)null,
            visualId);
    }

    static bool TryChooseConfig(EglApi egl, IntPtr display, int[] attributes, out IntPtr config)
    {
        config = IntPtr.Zero;
        if (egl.ChooseConfig(display, attributes, IntPtr.Zero, 0, out int count) == 0 || count <= 0)
        {
            egl.GetError();
            return false;
        }
        var configs = new IntPtr[count];
        fixed (IntPtr* p = configs)
        {
            if (egl.ChooseConfig(display, attributes, (IntPtr)p, count, out int written) == 0 || written <= 0)
            {
                egl.GetError();
                return false;
            }
        }
        config = configs[0];
        return true;
    }

    /// <summary>EGL 表面句柄（诊断用）；表面不可用时为 0。</summary>
    public IntPtr EglSurface => _eglSurface;

    /// <summary>交换链当前是否可用（原生窗口存在）。</summary>
    public bool IsValid => _eglSurface != IntPtr.Zero;

    // 只为 Android 窗口的同步呈现限制在途提交；不改变原生 BufferQueue 或用户选择的交换间隔。
    internal bool IsPacedAndroidWindow => _androidSurface is not null && _swapInterval == 1;

    /// <summary>是否与显示器同步呈现（<c>eglSwapInterval</c>，默认 1）。</summary>
    public int SwapInterval
    {
        get => _swapInterval;
        set
        {
            if (value < -1) throw new ArgumentOutOfRangeException(nameof(value));
            _swapInterval = value;
            _appliedSwapInterval = null;
        }
    }

    public override PixelSize Size => _size;

    /// <summary>EGL 窗口的默认帧缓冲是 RGBA8；交换链纹理也以此为格式。</summary>
    public override GpuTextureFormat Format => GpuTextureFormat.Rgba8Unorm;

    /// <summary>本帧取得、尚未呈现的纹理；呈现前为 null。</summary>
    internal GlesTexture? CurrentTexture => _texture;

    /// <summary>最近一次查询到的 EGL 窗口表面像素尺寸（<c>EGL_WIDTH / EGL_HEIGHT</c>）；未查询时为空。</summary>
    public PixelSize QueriedEglSurfaceSize => _cachedEglSurfaceSize;

    /// <summary>宿主通过 <see cref="NativeSurface.PresentationRegion"/> 声明的有效呈现区域；未声明时为 null。</summary>
    public SurfacePresentationRegion? PresentationRegion => _surface.PresentationRegion;

    /// <summary>最近一次呈现的诊断信息（缓存 EGL 尺寸、有效区域与实际 blit 矩形）；尚未呈现时为 null。</summary>
    public GlesPresentationInfo? LastPresentation => _lastPresentation;

    /// <summary>最近一次查询到的 EGL 窗口表面像素尺寸（尺寸不匹配回退 blit 时使用）。</summary>
    internal PixelSize CachedEglSurfaceSize => _cachedEglSurfaceSize;

    internal void RecordPresentation(in GlesPresentationInfo info) => _lastPresentation = info;

    /// <summary>
    /// 诊断：为 true 时每次呈现都读回窗口默认帧缓冲的内容（上屏 blit 之后、<c>eglSwapBuffers</c> 之前），
    /// <see cref="ReadPresentedFrame"/> 因此可以读回最近实际呈现到窗口的那一帧（已包含 y 翻转）。
    /// 与 Metal 的 <c>CapturePresentedFrames</c> 语义一致（多一次整帧 <c>glReadPixels</c>）。默认关闭。
    /// </summary>
    internal bool CapturePresentedFrames { get; set; }

    GpuReadback? _capture;

    /// <summary>替换捕获的呈现帧（由命令列表在提交时调用）。</summary>
    internal void SetCapture(GpuReadback readback)
    {
        _capture?.Dispose();
        _capture = readback;
    }

    /// <summary>
    /// 读回最近一次呈现的帧（RGBA8，预乘，行序与逻辑像素从上到下一致）；需要先打开 <see cref="CapturePresentedFrames"/>，
    /// 还没有捕获到帧时返回 null。与 Metal 的 <c>ReadPresentedFrame</c> 相同：内容在提交呈现时已经复制到 CPU 侧缓冲，
    /// 之后交换链纹理被下一帧覆盖也不影响返回值。
    /// </summary>
    internal Bitmap? ReadPresentedFrame()
    {
        var capture = _capture;
        if (capture is null || capture.Size.IsEmpty) return null;
        var bitmap = new Bitmap(capture.Size, PixelFormat.Rgba8888);
        Span<byte> dst = unsafe(new Span<byte>((void*)bitmap.Address, bitmap.RowBytes * bitmap.Height));
        capture.CopyTo(dst, bitmap.RowBytes);
        return bitmap;
    }

    public override void Resize(PixelSize size)
    {
        if (size == _size) return;
        _size = size;
        _surfaceResizePending = true;
        _surfaceSizeVerified = false;
        _recreatedForSize = default;
        if (_texture is not null && (_texture.Width != size.Width || _texture.Height != size.Height))
        {
            _texture.Dispose();
            _texture = null;
        }
    }

    public override GpuTexture? AcquireNextTexture()
    {
        SyncNativeWindowSurface();
        if (_size.IsEmpty || _eglSurface == IntPtr.Zero) return null;

        // 默认帧缓冲直出：只要 EGLSurface 实际尺寸与逻辑目标一致且宿主未指定子区域/偏移，直接渲染到 FBO 0，
        // 彻底省去每帧离屏 FBO 分配、全屏 glBlitFramebuffer 与两次 eglMakeCurrent 上下文切换。
        bool useDirect = GlesCoordinates.CanUseDirectFramebuffer(_size, _cachedEglSurfaceSize, _surface.PresentationRegion);
        if (useDirect)
        {
            _device.MakeWindowCurrent(_eglSurface);
            if (_texture is null || !_texture.IsDefaultFramebuffer || _texture.Width != _size.Width
                || _texture.Height != _size.Height || _texture.EglSurface != _eglSurface)
            {
                _texture?.Dispose();
                _texture = GlesTexture.CreateDefaultFramebuffer(_device, _eglSurface, _size.Width, _size.Height, GpuTextureFormat.Rgba8Unorm, androidWindow: _androidSurface is not null);
            }
            return _texture;
        }

        if (_texture is null || _texture.IsDefaultFramebuffer || _texture.Width != _size.Width || _texture.Height != _size.Height)
        {
            _texture?.Dispose();
            _texture = (GlesTexture)_device.CreateTexture(new GpuTextureDesc(_size.Width, _size.Height,
                GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "AwAUI swapchain"));
        }
        return _texture;
    }

    /// <summary>查询当前 EGL 窗口表面的实际像素尺寸（<c>EGL_WIDTH / EGL_HEIGHT</c>）；不可用时返回 false。</summary>
    internal bool TryQueryEglSurfaceSize(out PixelSize size)
    {
        size = default;
        if (_eglSurface == IntPtr.Zero || _device.Disposed) return false;
        var query = _device.Egl.QuerySurface;
        if (query is null) return false;
        if (query(_eglDisplay, _eglSurface, EglConstants.EGL_WIDTH, out int w) == 0
            || query(_eglDisplay, _eglSurface, EglConstants.EGL_HEIGHT, out int h) == 0)
        {
            _device.Egl.GetError();
            return false;
        }
        if (w <= 0 || h <= 0) return false;
        size = new PixelSize(w, h);
        return true;
    }

    /// <summary>
    /// 判定是否需要销毁并重建 EGLWindowSurface（纯逻辑，可单元测试）。
    /// Android / HarmonyOS 上 <c>ANativeWindow</c> 指针在 <c>SurfaceChanged</c> 尺寸变化时不变，但部分驱动（如 Adreno）
    /// 的既有 <c>EGLSurface</c> 不会立即刷新到新尺寸，需要随尺寸变化重建以清空旧尺寸的缓冲队列。
    /// </summary>
    internal static bool ShouldRecreateWindowSurface(
        IntPtr boundNativeWindow,
        IntPtr currentNativeWindow,
        IntPtr eglSurface,
        bool recreateOnResize,
        bool resizePending,
        PixelSize targetSize,
        PixelSize? queriedSurfaceSize,
        PixelSize lastRecreatedForSize)
    {
        if (currentNativeWindow != boundNativeWindow) return true;
        if (currentNativeWindow == IntPtr.Zero) return false;
        if (eglSurface == IntPtr.Zero) return true;
        if (targetSize.IsEmpty) return false;
        if (recreateOnResize && resizePending) return true;
        if (queriedSurfaceSize is { Width: > 0, Height: > 0 } qs
            && (qs.Width != targetSize.Width || qs.Height != targetSize.Height)
            && lastRecreatedForSize != targetSize)
            return true;
        return false;
    }

    void SyncNativeWindowSurface()
    {
        if (_device.Disposed || _config == IntPtr.Zero) return;
        IntPtr current = ResolveNativeWindow();
        // 稳态热路径：表面已校验、无待处理 Resize 且原生窗口句柄未变，跳过每帧 eglQuerySurface IPC 开销。
        if (!_surfaceResizePending && _surfaceSizeVerified && _eglSurface != IntPtr.Zero && current == _boundNativeWindow)
            return;

        PixelSize? queried = _eglSurface != IntPtr.Zero && TryQueryEglSurfaceSize(out var eglSize) ? eglSize : null;
        if (!ShouldRecreateWindowSurface(_boundNativeWindow, current, _eglSurface, _recreateSurfaceOnResize, _surfaceResizePending, _size, queried, _recreatedForSize))
        {
            _surfaceResizePending = false;
            if (_eglSurface != IntPtr.Zero)
            {
                _cachedEglSurfaceSize = queried ?? _size;
                _surfaceSizeVerified = true;
            }
            return;
        }

        if (_eglSurface != IntPtr.Zero)
        {
            _device.DetachSurfaceIfCurrent(_eglSurface);
            _device.Egl.DestroySurface(_eglDisplay, _eglSurface);
            _eglSurface = IntPtr.Zero;
        }
        _boundNativeWindow = current;
        _appliedSwapInterval = null;
        _surfaceResizePending = false;
        _surfaceSizeVerified = false;
        _cachedEglSurfaceSize = default;
        if (_texture is { IsDefaultFramebuffer: true })
        {
            _texture.Dispose();
            _texture = null;
        }
        if (current == IntPtr.Zero)
        {
            _recreatedForSize = default;
            return;
        }

        var created = _device.Egl.CreateWindowSurface(_eglDisplay, _config, current, new[] { EglConstants.EGL_NONE });
        if (created == IntPtr.Zero)
        {
            int error = _device.Egl.GetError();
            if (error == EglConstants.EGL_CONTEXT_LOST) _device.MarkLost();
            _boundNativeWindow = IntPtr.Zero;
            return;
        }
        _eglSurface = created;
        _recreatedForSize = _size;
        _cachedEglSurfaceSize = TryQueryEglSurfaceSize(out var createdSize) ? createdSize : _size;
        _surfaceSizeVerified = true;
    }

    IntPtr ResolveNativeWindow()
    {
        if (_androidSurface is not null) return _androidSurface.ANativeWindow;
        if (_ohosSurface is not null) return _ohosSurface.OhNativeWindow;
        if (_waylandSurface is not null) return _waylandSurface.WlEglWindow;
        if (_x11Surface is not null) return _x11Surface.Window;
        if (_win32Surface is not null) return _win32Surface.Hwnd;
        return IntPtr.Zero;
    }

    /// <summary>呈现前设置交换间隔（需要窗口表面 current；由命令列表在 blit 前调用）。</summary>
    internal void ApplySwapInterval()
    {
        if (_appliedSwapInterval == _swapInterval) return;
        _device.SetSwapInterval(_swapInterval);
        _appliedSwapInterval = _swapInterval;
    }

    protected override void Release()
    {
        _surface.Releasing -= ReleaseWindowSurface;
        _capture?.Dispose();
        _capture = null;
        _texture?.Dispose();
        _texture = null;
        ReleaseWindowSurface();
        GC.KeepAlive(_device);
    }

    /// <summary>释放 EGL 窗口表面；原生窗口仍在时，下一次 <see cref="AcquireNextTexture"/> 重新创建。</summary>
    internal void ReleaseWindowSurface()
    {
        _boundNativeWindow = IntPtr.Zero;
        _surfaceSizeVerified = false;
        _cachedEglSurfaceSize = default;
        if (_texture is { IsDefaultFramebuffer: true })
        {
            _texture.Dispose();
            _texture = null;
        }
        if (_eglSurface != IntPtr.Zero && !_device.Disposed)
        {
            _device.DetachSurfaceIfCurrent(_eglSurface);
            _device.Egl.DestroySurface(_eglDisplay, _eglSurface);
            _eglSurface = IntPtr.Zero;
        }
    }
}
