using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Linux.Gtk;

/// <summary>
/// GTK 原生子视图的纯几何换算（逻辑像素，不依赖 GTK 运行时，跨平台可测）。
/// </summary>
public static class GtkNativeViewLayoutMath
{
    public readonly struct Placement : IEquatable<Placement>
    {
        public Placement(int x, int y, int width, int height, bool isVisible)
            : this(x, y, width, height, 0, 0, width, height, isVisible)
        {
        }

        public Placement(int x, int y, int width, int height, int childX, int childY, int childWidth, int childHeight, bool isVisible)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
            ChildX = childX;
            ChildY = childY;
            ChildWidth = childWidth;
            ChildHeight = childHeight;
            IsVisible = isVisible;
        }

        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public int ChildX { get; }
        public int ChildY { get; }
        public int ChildWidth { get; }
        public int ChildHeight { get; }
        public bool IsVisible { get; }

        public bool Equals(Placement other) =>
            X == other.X && Y == other.Y && Width == other.Width && Height == other.Height
            && ChildX == other.ChildX && ChildY == other.ChildY && ChildWidth == other.ChildWidth && ChildHeight == other.ChildHeight
            && IsVisible == other.IsVisible;
        public override bool Equals(object? obj) => obj is Placement other && Equals(other);
        public override int GetHashCode() => unchecked((((X * 397) ^ Y) * 397 ^ Width) * 397 ^ Height);
    }

    public static Placement Compute(in NativeViewLayout layout)
    {
        if (!layout.IsVisible || layout.Bounds.IsEmpty || layout.ClipRect.IsEmpty)
            return new Placement(0, 0, 0, 0, isVisible: false);

        int x = (int)Math.Round(layout.ClipRect.Left);
        int y = (int)Math.Round(layout.ClipRect.Top);
        int w = Math.Max(0, (int)Math.Round(layout.ClipRect.Right) - x);
        int h = Math.Max(0, (int)Math.Round(layout.ClipRect.Bottom) - y);
        if (w <= 0 || h <= 0) return new Placement(0, 0, 0, 0, isVisible: false);

        int bx = (int)Math.Round(layout.Bounds.Left);
        int by = (int)Math.Round(layout.Bounds.Top);
        int bw = Math.Max(0, (int)Math.Round(layout.Bounds.Right) - bx);
        int bh = Math.Max(0, (int)Math.Round(layout.Bounds.Bottom) - by);
        return new Placement(x, y, w, h, bx - x, by - y, bw, bh, isVisible: true);
    }
}

/// <summary>
/// Linux 轻量 GTK 宿主平台（design/31 §4.3，D56 方案 A）：
/// 用于在 Wayland（及可选 X11）下原生承载 WebKitGTK 等 GTK 子控件，底层自绘表面走 <c>GtkDrawingArea</c> + Cairo，
/// 上层 <c>GtkOverlay + GtkFixed</c> 挂载原生 <c>GtkWidget*</c>。
/// </summary>
public sealed unsafe class GtkPlatform : PlatformBackend, IDisposable
{
    readonly GtkDispatcher _dispatcher;
    readonly List<GtkWindow> _windows = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;
    LinuxSniTrayIconProvider? _trayProvider;
    LinuxStorageProvider? _storageProvider;
    LinuxDBusNotificationService? _notifications;
    GlobalHotKeyService? _hotKeys;
    LinuxDialogService? _dialogs;
    LinuxShareService? _share;
    volatile bool _exit;
    bool _disposed;

    public static bool IsAvailable => GtkNative.EnsureLoaded();
    public static GtkApiVersion DetectedVersion => GtkNative.EnsureLoaded() ? GtkNative.Version : GtkApiVersion.None;

    public GtkPlatform()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            throw new PlatformNotSupportedException("GtkPlatform requires Linux.");
        if (!GtkNative.EnsureLoaded())
            throw new PlatformNotSupportedException("GtkPlatform could not load libgtk-4.so.1 or libgtk-3.so.0.");

        int ok = GtkNative.Version == GtkApiVersion.Gtk4
            ? GtkNative.gtk_init_check_v4()
            : GtkNative.gtk_init_check_v3(null, null);
        if (ok == 0)
            throw new PlatformNotSupportedException("gtk_init_check failed (no display available).");

        _dispatcher = new GtkDispatcher(_threadId);
    }

    public GtkApiVersion ApiVersion => GtkNative.Version;
    public override string Name => ApiVersion == GtkApiVersion.Gtk4 ? "Linux GTK4" : "Linux GTK3";
    public override IDispatcher Dispatcher => _dispatcher;
    public override StorageProvider StorageProvider => _storageProvider ??= new LinuxStorageProvider();
    public override NotificationService Notifications => _notifications ??= new LinuxDBusNotificationService(_dispatcher);

    public override T? GetService<T>() where T : class
    {
        if (this is T self) return self;
        if (typeof(T) == typeof(TrayIconProvider))
        {
            _trayProvider ??= new LinuxSniTrayIconProvider(_dispatcher);
            return (T)(object)_trayProvider;
        }
        if (typeof(T) == typeof(StorageProvider))
            return StorageProvider as T;
        if (typeof(T) == typeof(NotificationService))
            return Notifications as T;
        // GTK 宿主主要用于 Wayland（也可能跑在 X11 上，但不直接持有 Xlib 连接）：全局快捷键经 portal GlobalShortcuts（design/59 D95）
        if (typeof(T) == typeof(GlobalHotKeyService))
            return (T)(object)(_hotKeys ??= new LinuxPortalGlobalHotKeyService(_dispatcher));
        if (typeof(T) == typeof(DialogService))
            return (T)(object)(_dialogs ??= new LinuxDialogService());
        // 分享映射为撰写邮件：Email portal（父窗口经 GDK 导出），回退 xdg-email
        if (typeof(T) == typeof(IShareService))
        {
            if (_disposed) return null;
            return (T)(object)(_share ??= new LinuxShareService(_dispatcher, () => LinuxPortalParent.PickWindow(_windows)));
        }
        // 激活 / 首选项 / 安全存储是进程级单例；Linux 安全存储默认为 0600 用户隔离文件（design/59，D94–D97）
        return DesktopServices.GetService<T>(this);
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GtkPlatform));
        var window = new GtkWindow(this, options ?? new WindowOptions());
        _windows.Add(window);
        return window;
    }

    internal void RemoveWindow(GtkWindow window)
    {
        _windows.Remove(window);
        if (_windows.Count == 0 && ExitOnLastWindowClose) Exit();
    }

    public override void Run()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GtkPlatform));
        _exit = false;
        IntPtr ctx = GtkNative.g_main_context_default();
        while (!_exit && (!ExitOnLastWindowClose || _windows.Count > 0))
        {
            _dispatcher.Drain();
            if (_exit || (ExitOnLastWindowClose && _windows.Count == 0)) break;
            GtkNative.g_main_context_iteration(ctx, 1);
        }
    }

    public override void Exit()
    {
        _exit = true;
        if (GtkNative.g_main_context_default != null && GtkNative.g_main_context_wakeup != null)
            GtkNative.g_main_context_wakeup(GtkNative.g_main_context_default());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Exit();
        for (int i = _windows.Count - 1; i >= 0; i--) _windows[i].Close();
        _windows.Clear();
        _trayProvider?.Dispose();
        _trayProvider = null;
        _hotKeys?.Dispose();
        _hotKeys = null;
        _storageProvider?.Dispose();
        _notifications?.Dispose();
        _notifications = null;
        _share?.Dispose();
        _share = null;
    }
}

internal sealed unsafe class GtkDispatcher : IDispatcher
{
    readonly ConcurrentQueue<Action> _queue = new();
    readonly int _threadId;

    public GtkDispatcher(int threadId) => _threadId = threadId;

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public void Post(Action action)
    {
        if (action is null) return;
        _queue.Enqueue(action);
        if (GtkNative.g_main_context_default != null && GtkNative.g_main_context_wakeup != null)
            GtkNative.g_main_context_wakeup(GtkNative.g_main_context_default());
    }

    public void Drain()
    {
        while (_queue.TryDequeue(out var a)) a();
    }
}

/// <summary>GTK 顶层宿主窗口：底层 <c>GtkDrawingArea</c> 自绘，上层 <c>GtkFixed</c> 承载原生 <c>GtkWidget*</c>。</summary>
public sealed unsafe partial class GtkWindow : WindowImpl
{
    const int CAIRO_FORMAT_ARGB32 = 0;

    static readonly ConcurrentDictionary<IntPtr, GtkWindow> s_byWidget = new();

#if NET8_0_OR_GREATER
    static readonly IntPtr s_drawV4Ptr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, IntPtr, void>)&OnDrawV4;
    static readonly IntPtr s_drawV3Ptr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnDrawV3;
    static readonly IntPtr s_closeRequestPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)&OnCloseRequest;
    static readonly IntPtr s_deleteEventPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnDeleteEventV3;
    static readonly IntPtr s_destroyPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnWidgetDestroy;
    static readonly IntPtr s_resizeV4Ptr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, int, IntPtr, void>)&OnResizeV4;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void DrawV4Callback(IntPtr area, IntPtr cr, int width, int height, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int DrawV3Callback(IntPtr area, IntPtr cr, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int CloseRequestCallback(IntPtr win, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int DeleteEventV3Callback(IntPtr win, IntPtr evt, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void DestroyCallback(IntPtr win, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ResizeV4Callback(IntPtr area, int width, int height, IntPtr userData);

    static readonly DrawV4Callback s_drawV4 = OnDrawV4;
    static readonly DrawV3Callback s_drawV3 = OnDrawV3;
    static readonly CloseRequestCallback s_closeReq = OnCloseRequest;
    static readonly DeleteEventV3Callback s_deleteEvt = OnDeleteEventV3;
    static readonly DestroyCallback s_destroy = OnWidgetDestroy;
    static readonly ResizeV4Callback s_resizeV4 = OnResizeV4;

    static readonly IntPtr s_drawV4Ptr = Marshal.GetFunctionPointerForDelegate(s_drawV4);
    static readonly IntPtr s_drawV3Ptr = Marshal.GetFunctionPointerForDelegate(s_drawV3);
    static readonly IntPtr s_closeRequestPtr = Marshal.GetFunctionPointerForDelegate(s_closeReq);
    static readonly IntPtr s_deleteEventPtr = Marshal.GetFunctionPointerForDelegate(s_deleteEvt);
    static readonly IntPtr s_destroyPtr = Marshal.GetFunctionPointerForDelegate(s_destroy);
    static readonly IntPtr s_resizeV4Ptr = Marshal.GetFunctionPointerForDelegate(s_resizeV4);
#endif

    readonly GtkPlatform _platform;
    readonly GtkFramebufferSurface _surface;
    readonly GtkNativeViewHostManager _nativeViewHost;
    readonly IntPtr _gtkWindow;
    readonly IntPtr _overlay;
    readonly IntPtr _drawingArea;
    readonly IntPtr _fixedOverlay;
    readonly long _startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    Size _clientSize;
    int _frameRequested;
    uint _tickId;
    double _lastScale = 1;
    ulong _scaleHandler;
    bool _closed;

    internal GtkWindow(GtkPlatform platform, WindowOptions options)
    {
        _platform = platform;
        _clientSize = options.Size.Width > 0 && options.Size.Height > 0 ? options.Size : new Size(800, 600);

        _gtkWindow = GtkNative.Version == GtkApiVersion.Gtk4
            ? GtkNative.gtk_window_new_v4()
            : GtkNative.gtk_window_new_v3(0);
        if (_gtkWindow == IntPtr.Zero)
            throw new InvalidOperationException("Failed to create GtkWindow.");

        _overlay = GtkNative.gtk_overlay_new();
        _drawingArea = GtkNative.gtk_drawing_area_new();
        _fixedOverlay = GtkNative.gtk_fixed_new();

        if (GtkNative.Version == GtkApiVersion.Gtk4)
        {
            GtkNative.gtk_overlay_set_child(_overlay, _drawingArea);
            GtkNative.gtk_overlay_add_overlay(_overlay, _fixedOverlay);
            GtkNative.gtk_window_set_child(_gtkWindow, _overlay);
        }
        else
        {
            GtkNative.gtk_container_add(_overlay, _drawingArea);
            GtkNative.gtk_overlay_add_overlay(_overlay, _fixedOverlay);
            GtkNative.gtk_container_add(_gtkWindow, _overlay);
        }

        GtkNative.gtk_window_set_default_size(_gtkWindow, (int)Math.Round(_clientSize.Width), (int)Math.Round(_clientSize.Height));
        SetTitle(options.Title ?? "AwAUI");

        _surface = new GtkFramebufferSurface(this);
        _nativeViewHost = new GtkNativeViewHostManager(_fixedOverlay, _drawingArea);

        s_byWidget[_gtkWindow] = this;
        s_byWidget[_drawingArea] = this;
        WireSignals();
        WireInput();
        WireDragDrop();
        SetInputRegion(options.InputRegion);
    }

    void WireSignals()
    {
        Connect(_drawingArea, "notify::scale-factor"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnScaleChanged);
        if (GtkNative.gdk_surface_get_scale != null)
        {
            Connect(_gtkWindow, "realize"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnRealize);
            Connect(_gtkWindow, "unrealize"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnUnrealize);
        }
        if (GtkNative.Version == GtkApiVersion.Gtk4)
        {
            if (GtkNative.gtk_drawing_area_set_draw_func != null)
                GtkNative.gtk_drawing_area_set_draw_func(_drawingArea, s_drawV4Ptr, IntPtr.Zero, IntPtr.Zero);
            fixed (byte* sClose = Encoding.UTF8.GetBytes("close-request\0"))
                GtkNative.g_signal_connect_data(_gtkWindow, sClose, s_closeRequestPtr, IntPtr.Zero, IntPtr.Zero, 0);
            fixed (byte* sResize = Encoding.UTF8.GetBytes("resize\0"))
                GtkNative.g_signal_connect_data(_drawingArea, sResize, s_resizeV4Ptr, IntPtr.Zero, IntPtr.Zero, 0);
        }
        else
        {
            fixed (byte* sDraw = Encoding.UTF8.GetBytes("draw\0"))
                GtkNative.g_signal_connect_data(_drawingArea, sDraw, s_drawV3Ptr, IntPtr.Zero, IntPtr.Zero, 0);
            fixed (byte* sDelete = Encoding.UTF8.GetBytes("delete-event\0"))
                GtkNative.g_signal_connect_data(_gtkWindow, sDelete, s_deleteEventPtr, IntPtr.Zero, IntPtr.Zero, 0);
        }
        fixed (byte* sDestroy = Encoding.UTF8.GetBytes("destroy\0"))
            GtkNative.g_signal_connect_data(_gtkWindow, sDestroy, s_destroyPtr, IntPtr.Zero, IntPtr.Zero, 0);
    }

    void PaintSurfaceToCairo(IntPtr cr)
    {
        if (_closed || cr == IntPtr.Zero || GtkNative.cairo_image_surface_create_for_data == null) return;
        var bmp = _surface.CurrentBitmap;
        if (bmp is null || bmp.IsDisposed || bmp.Width <= 0 || bmp.Height <= 0) return;

        IntPtr imgSurf = GtkNative.cairo_image_surface_create_for_data(
            bmp.Address, CAIRO_FORMAT_ARGB32, bmp.Width, bmp.Height, bmp.RowBytes);
        if (imgSurf == IntPtr.Zero) return;
        try
        {
            double scale = RenderScale;
            if (scale > 1.0 && GtkNative.cairo_scale != null)
                GtkNative.cairo_scale(cr, 1.0 / scale, 1.0 / scale);
            GtkNative.cairo_set_source_surface(cr, imgSurf, 0, 0);
            GtkNative.cairo_paint(cr);
        }
        finally
        {
            GtkNative.cairo_surface_destroy(imgSurf);
        }
    }

    void HandleResized(int width, int height)
    {
        if (_closed || width <= 0 || height <= 0) return;
        var next = new Size(width, height);
        UpdateMetrics(next);
    }

    void UpdateMetrics(Size size)
    {
        double scale = RenderScale;
        if (_clientSize == size && _lastScale == scale) return;
        _clientSize = size;
        _lastScale = scale;
        if (_inputRegion is not null) _inputRegionChanged = true;
        Events?.OnResized(size, scale);
    }

    int HandleOsCloseRequest()
    {
        if (_closed) return 0;
        bool allow = Events?.OnCloseRequested() ?? true;
        if (!allow) return 1; // 阻止 GTK 关闭窗口
        CloseFromOs(destroyNative: true);
        return 1;
    }

    void HandleOsDestroyed()
    {
        if (_closed) return;
        CloseFromOs(destroyNative: false);
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnDrawV4(IntPtr area, IntPtr cr, int width, int height, IntPtr userData)
    {
        try
        {
            if (s_byWidget.TryGetValue(area, out var win))
            {
                win.HandleResized(width, height);
                if (win._inputRegionChanged) win.ApplyInputRegion();
                win.PaintSurfaceToCairo(cr);
            }
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static int OnDrawV3(IntPtr area, IntPtr cr, IntPtr userData)
    {
        try
        {
            if (s_byWidget.TryGetValue(area, out var win))
            {
                win.HandleResized(GtkNative.gtk_widget_get_allocated_width(area), GtkNative.gtk_widget_get_allocated_height(area));
                if (win._inputRegionChanged) win.ApplyInputRegion();
                win.PaintSurfaceToCairo(cr);
            }
        }
        catch { }
        return 0;
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static int OnCloseRequest(IntPtr gtkWin, IntPtr userData)
    {
        try { return s_byWidget.TryGetValue(gtkWin, out var win) ? win.HandleOsCloseRequest() : 0; }
        catch { return 0; }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static int OnDeleteEventV3(IntPtr gtkWin, IntPtr evt, IntPtr userData)
    {
        try { return s_byWidget.TryGetValue(gtkWin, out var win) ? win.HandleOsCloseRequest() : 0; }
        catch { return 0; }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnWidgetDestroy(IntPtr gtkWin, IntPtr userData)
    {
        try
        {
            if (s_byWidget.TryGetValue(gtkWin, out var win))
                win.HandleOsDestroyed();
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnResizeV4(IntPtr area, int width, int height, IntPtr userData)
    {
        try
        {
            if (s_byWidget.TryGetValue(area, out var win))
                win.HandleResized(width, height);
        }
        catch { }
    }

    public IntPtr NativeGtkWindow => _gtkWindow;
    public GtkApiVersion ApiVersion => _platform.ApiVersion;
    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _clientSize;
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Classic;
    public override bool SupportsTrackpadBounce => true;
    LinuxStorageProvider? _storageProvider;
    public override StorageProvider StorageProvider => _storageProvider ??= new LinuxStorageProvider(owner: this);
    public override NotificationService? Notifications => _platform.Notifications;
    bool _visible;
    public override bool IsVisible => _visible && !_closed;

    public override double RenderScale
    {
        get
        {
            if (_closed) return 1.0;
            if (GtkNative.gdk_surface_get_scale != null)
            {
                IntPtr surface = GtkNative.gtk_native_get_surface(_gtkWindow);
                if (surface != IntPtr.Zero) return GtkNative.gdk_surface_get_scale(surface);
            }
            if (GtkNative.gtk_widget_get_scale_factor == null) return 1.0;
            int s = GtkNative.gtk_widget_get_scale_factor(_gtkWindow);
            return s > 0 ? s : 1.0;
        }
    }

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(StorageProvider)) return StorageProvider as T;
        if (typeof(T) == typeof(NativeViewHostManager)) return _nativeViewHost as T;
        return base.GetFeature<T>();
    }

    /// <inheritdoc />
    public override PlatformHandle? TryGetPlatformHandle() =>
        !_closed && _gtkWindow != IntPtr.Zero ? new PlatformHandle(_gtkWindow, "GtkWindow") : null;

    public override void Show()
    {
        if (_closed) return;
        _visible = true;
        if (GtkNative.Version == GtkApiVersion.Gtk3 && GtkNative.gtk_widget_show_all != null)
            GtkNative.gtk_widget_show_all(_gtkWindow);
        if (_inputRegion is not null) _inputRegionChanged = true;
        GtkNative.gtk_window_present(_gtkWindow);
        EnsureTick();
    }

    public override void Hide()
    {
        if (_closed || _gtkWindow == IntPtr.Zero) return;
        _visible = false;
        StopTick();
        GtkNative.gtk_widget_set_visible(_gtkWindow, 0);
    }

    public override void SetTitle(string title)
    {
        if (_closed || _gtkWindow == IntPtr.Zero) return;
        var bytes = Encoding.UTF8.GetBytes((title ?? string.Empty) + "\0");
        fixed (byte* p = bytes) GtkNative.gtk_window_set_title(_gtkWindow, p);
    }

    public override void RequestFrame()
    {
        if (_closed || Interlocked.Exchange(ref _frameRequested, 1) != 0) return;
        if (_platform.Dispatcher.CheckAccess()) EnsureTick();
        else _platform.Dispatcher.Post(EnsureTick);
    }

    void EnsureTick()
    {
        if (!IsVisible || _tickId != 0 || Volatile.Read(ref _frameRequested) == 0) return;
        _tickId = GtkNative.gtk_widget_add_tick_callback(_drawingArea,
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnTick, IntPtr.Zero, IntPtr.Zero);
    }

    void StopTick()
    {
        if (_tickId == 0) return;
        GtkNative.gtk_widget_remove_tick_callback(_drawingArea, _tickId);
        _tickId = 0;
    }

    // 使用控件所属输出的帧时钟；只有帧内再次请求绘制时才保留回调。
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int OnTick(IntPtr area, IntPtr clock, IntPtr data)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return 0;
        uint tick = win._tickId;
        try
        {
            if (win.IsVisible && Interlocked.Exchange(ref win._frameRequested, 0) != 0)
                win.Events?.OnFrame(System.Diagnostics.Stopwatch.GetElapsedTime(win._startTicks));
            if (win._tickId != tick) return 0;
            if (win.IsVisible && Volatile.Read(ref win._frameRequested) != 0) return 1;
        }
        catch (Exception ex) { win.ReportInputError(ex); }
        win._tickId = 0;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnRealize(IntPtr widget, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return;
        IntPtr surface = GtkNative.gtk_native_get_surface(widget);
        fixed (byte* name = "notify::scale"u8)
            win._scaleHandler = GtkNative.g_signal_connect_data(surface, name,
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnScaleChanged, area, IntPtr.Zero, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnUnrealize(IntPtr widget, IntPtr area)
    {
        if (s_byWidget.TryGetValue(area, out var win)) win.DisconnectScale();
    }

    void DisconnectScale()
    {
        if (_scaleHandler == 0) return;
        IntPtr surface = GtkNative.gtk_native_get_surface(_gtkWindow);
        if (surface != IntPtr.Zero) GtkNative.g_signal_handler_disconnect(surface, _scaleHandler);
        _scaleHandler = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnScaleChanged(IntPtr widget, IntPtr property, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return;
        try { win.UpdateMetrics(win._clientSize); }
        catch (Exception ex) { win.ReportInputError(ex); }
    }

    internal void QueueDraw()
    {
        if (!_closed && _drawingArea != IntPtr.Zero && GtkNative.gtk_widget_queue_draw != null)
            GtkNative.gtk_widget_queue_draw(_drawingArea);
    }

    public override void Close() => CloseFromOs(destroyNative: true);

    void CloseFromOs(bool destroyNative)
    {
        if (_closed) return;
        _closed = true;
        _visible = false;
        if (destroyNative)
        {
            StopTick();
            DisconnectScale();
        }
        s_byWidget.TryRemove(_gtkWindow, out _);
        s_byWidget.TryRemove(_drawingArea, out _);
        ReleaseDragDrop(destroyNative);
        ReleaseInput();
        _storageProvider?.Dispose();
        _nativeViewHost.DisposeAll();
        _surface.Dispose();
        if (destroyNative && _gtkWindow != IntPtr.Zero)
        {
            if (GtkNative.Version == GtkApiVersion.Gtk4 && GtkNative.gtk_window_destroy != null)
                GtkNative.gtk_window_destroy(_gtkWindow);
            else if (GtkNative.gtk_widget_destroy != null)
                GtkNative.gtk_widget_destroy(_gtkWindow);
        }
        Events?.OnClosed();
        _platform.RemoveWindow(this);
    }

    sealed class GtkFramebufferSurface : NativeSurface, IFramebufferSurface, IDisposable
    {
        readonly GtkWindow _window;
        Bitmap? _bitmap;

        public GtkFramebufferSurface(GtkWindow window) => _window = window;

        internal Bitmap? CurrentBitmap => _bitmap;

        public override PixelSize Size => PixelSize.FromSize(_window.ClientSize, _window.RenderScale);
        public override double Scale => _window.RenderScale;

        public ILockedFramebuffer Lock()
        {
            var size = Size;
            if (size.IsEmpty) size = new PixelSize(1, 1);
            if (_bitmap is null || !_bitmap.Size.Equals(size))
            {
                _bitmap?.Dispose();
                _bitmap = new Bitmap(size, PixelFormat.Bgra8888);
            }
            return new Locked(_bitmap, _window);
        }

        public void Dispose()
        {
            _bitmap?.Dispose();
            _bitmap = null;
        }

        sealed class Locked : ILockedFramebuffer
        {
            readonly Bitmap _bitmap;
            readonly GtkWindow _window;
            public Locked(Bitmap bitmap, GtkWindow window) { _bitmap = bitmap; _window = window; }
            public IntPtr Address => _bitmap.Address;
            public PixelSize Size => _bitmap.Size;
            public int RowBytes => _bitmap.RowBytes;
            public PixelFormat Format => _bitmap.Format;
            public void Dispose()
            {
                _bitmap.Invalidate();
                _window.QueueDraw();
            }
        }
    }
}

/// <summary>GTK 窗口级原生子视图宿主管理器（直接把原生 <c>GtkWidget*</c> 放入 <c>GtkFixed</c> 叠加层）。</summary>
internal sealed unsafe class GtkNativeViewHostManager : NativeViewHostManager
{
    readonly IntPtr _fixedOverlay;
    readonly IntPtr _baseWidget;
    readonly List<GtkNativeViewSlot> _slots = new();

    internal GtkNativeViewHostManager(IntPtr fixedOverlay, IntPtr baseWidget)
    {
        _fixedOverlay = fixedOverlay;
        _baseWidget = baseWidget;
    }

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        if (handle.Handle == IntPtr.Zero)
            throw new ArgumentException("GTK NativeViewHandle must specify a non-zero GtkWidget* pointer.", nameof(handle));

        // 为每个原生子控件套一层裁剪 GtkFixed（GTK4 开启 GTK_OVERFLOW_HIDDEN），实现滚动裁剪而非缩放变形
        IntPtr clipFixed = GtkNative.gtk_fixed_new();
        if (GtkNative.Version == GtkApiVersion.Gtk4)
        {
            if (GtkNative.gtk_widget_set_overflow != null)
                GtkNative.gtk_widget_set_overflow(clipFixed, 1); // GTK_OVERFLOW_HIDDEN
            GtkNative.gtk_fixed_put_v4(clipFixed, handle.Handle, 0, 0);
            GtkNative.gtk_fixed_put_v4(_fixedOverlay, clipFixed, 0, 0);
        }
        else
        {
            GtkNative.gtk_fixed_put_v3(clipFixed, handle.Handle, 0, 0);
            GtkNative.gtk_fixed_put_v3(_fixedOverlay, clipFixed, 0, 0);
        }

        GtkNative.gtk_widget_set_visible(clipFixed, 0);
        GtkNative.gtk_widget_set_visible(handle.Handle, 1);
        var slot = new GtkNativeViewSlot(this, handle, _fixedOverlay, clipFixed, _baseWidget);
        _slots.Add(slot);
        return slot;
    }

    internal void Remove(GtkNativeViewSlot slot) => _slots.Remove(slot);

    internal void DisposeAll()
    {
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Dispose();
        _slots.Clear();
    }
}

internal sealed unsafe class GtkNativeViewSlot : NativeViewSlot
{
    readonly GtkNativeViewHostManager _owner;
    readonly IntPtr _fixedOverlay;
    readonly IntPtr _clipFixed;
    readonly IntPtr _baseWidget;
    bool _disposed;

    internal GtkNativeViewSlot(GtkNativeViewHostManager owner, NativeViewHandle handle, IntPtr fixedOverlay, IntPtr clipFixed, IntPtr baseWidget)
    {
        _owner = owner;
        Handle = handle;
        _fixedOverlay = fixedOverlay;
        _clipFixed = clipFixed;
        _baseWidget = baseWidget;
    }

    public override NativeViewHandle Handle { get; }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed || Handle.Handle == IntPtr.Zero || _clipFixed == IntPtr.Zero) return;
        var p = GtkNativeViewLayoutMath.Compute(in layout);
        if (!p.IsVisible)
        {
            GtkNative.gtk_widget_set_visible(_clipFixed, 0);
            return;
        }

        GtkNative.gtk_widget_set_size_request(_clipFixed, p.Width, p.Height);
        GtkNative.gtk_widget_set_size_request(Handle.Handle, p.ChildWidth, p.ChildHeight);
        if (GtkNative.Version == GtkApiVersion.Gtk4)
        {
            GtkNative.gtk_fixed_move_v4(_fixedOverlay, _clipFixed, p.X, p.Y);
            GtkNative.gtk_fixed_move_v4(_clipFixed, Handle.Handle, p.ChildX, p.ChildY);
        }
        else
        {
            GtkNative.gtk_fixed_move_v3(_fixedOverlay, _clipFixed, p.X, p.Y);
            GtkNative.gtk_fixed_move_v3(_clipFixed, Handle.Handle, p.ChildX, p.ChildY);
        }

        GtkNative.gtk_widget_set_visible(Handle.Handle, 1);
        GtkNative.gtk_widget_set_visible(_clipFixed, 1);
    }

    public override void Focus()
    {
        if (!_disposed && Handle.Handle != IntPtr.Zero)
            GtkNative.GrabFocus(Handle.Handle);
    }

    public override void Blur()
    {
        if (!_disposed && _baseWidget != IntPtr.Zero)
            GtkNative.GrabFocus(_baseWidget);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        if (_clipFixed != IntPtr.Zero)
        {
            if (Handle.Handle != IntPtr.Zero)
            {
                if (GtkNative.Version == GtkApiVersion.Gtk4 && GtkNative.gtk_fixed_remove != null)
                    GtkNative.gtk_fixed_remove(_clipFixed, Handle.Handle);
                else if (GtkNative.gtk_container_remove != null)
                    GtkNative.gtk_container_remove(_clipFixed, Handle.Handle);
            }
            if (GtkNative.Version == GtkApiVersion.Gtk4 && GtkNative.gtk_fixed_remove != null)
                GtkNative.gtk_fixed_remove(_fixedOverlay, _clipFixed);
            else if (GtkNative.gtk_container_remove != null)
                GtkNative.gtk_container_remove(_fixedOverlay, _clipFixed);
        }
    }
}
