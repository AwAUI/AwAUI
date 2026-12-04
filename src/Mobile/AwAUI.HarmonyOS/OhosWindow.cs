using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>鸿蒙文本上下文菜单动作类型。</summary>
public enum OhosTextMenuAction
{
    Cut,
    Copy,
    Paste,
    SelectAll,
}

/// <summary>
/// HarmonyOS / OpenHarmony 平台窗口：包装 ArkUI <c>XComponent</c> 原生表面（<c>OHNativeWindow</c>）、
/// <c>OH_NativeVSync</c> 帧钟、触摸/键鼠输入、IME 软键盘与编辑菜单、安全区与无障碍桥。
/// </summary>
public sealed class OhosWindow : WindowImpl, IAppearancePreference, IReducedMotionPreference
{
    readonly OhosPlatform _platform;
    readonly OhosSurface _surface;
    readonly OhosFrameClock _frameClock;
    readonly OhosTextInput _textInput;
    readonly OhosAccessibilityBridge _accessibility;
    Size _clientSize;
    double _renderScale;
    Thickness _safeAreaInsets;
    WindowState _windowState = WindowState.Normal;
    bool _isActive = true;
    bool _disposed;

    internal OhosWindow(OhosPlatform platform, WindowOptions options)
    {
        _platform = platform;
        _renderScale = OhosInputMapping.NormalizeScale(platform.ScreensInternal.Primary.Scaling);
        _clientSize = options.Size.Width > 0 && options.Size.Height > 0
            ? options.Size
            : new Size(platform.ScreensInternal.Primary.Bounds.Width, platform.ScreensInternal.Primary.Bounds.Height);

        _surface = new OhosSurface(this);
        _frameClock = new OhosFrameClock(this, platform.HostBridge);
        _textInput = new OhosTextInput(this, platform.HostBridge);
        _accessibility = new OhosAccessibilityBridge(platform.HostBridge);

        _platform.Appearance.PrefersDarkChanged += OnPrefersDarkChanged;
        _platform.ReducedMotion.PrefersReducedMotionChanged += OnPrefersReducedMotionChanged;

        if (!string.IsNullOrEmpty(options.Title))
            SetTitle(options.Title);
        if (options.State == WindowState.FullScreen)
            SetWindowState(WindowState.FullScreen);
    }

    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _clientSize;
    public override double RenderScale => _renderScale;
    public override TextInputMethod? TextInput => _textInput;
    public override Clipboard? Clipboard => _platform.Clipboard;
    public override Screens? Screens => _platform.Screens;
    public override StorageProvider? StorageProvider => _platform.StorageProvider;
    public override Launcher? Launcher => _platform.Launcher;
    public override AccessibilityBridge? Accessibility => _accessibility;
    public override Thickness SafeAreaInsets => _safeAreaInsets;
    public override WindowState WindowState => _windowState;
    public override bool IsActive => _isActive;
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Overlay;

    /// <summary>鸿蒙输入法控制器（供 NAPI / ArkTS <c>@ohos.inputMethod</c> 回调直接驱动）。</summary>
    public OhosTextInput OhosTextInput => _textInput;

    /// <summary>鸿蒙无障碍桥（供 NDK <c>ArkUI_AccessibilityProvider</c> 回调查询与执行动作）。</summary>
    public OhosAccessibilityBridge OhosAccessibility => _accessibility;

    public bool PrefersDark => _platform.Appearance.PrefersDark;
    public event Action<bool>? PrefersDarkChanged;

    public bool PrefersReducedMotion => _platform.ReducedMotion.PrefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    void OnPrefersDarkChanged(bool value) => PrefersDarkChanged?.Invoke(value);
    void OnPrefersReducedMotionChanged(bool value) => PrefersReducedMotionChanged?.Invoke(value);

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(IAppearancePreference)) return this as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return this as T;
        if (typeof(T) == typeof(IBackButtonService)) return _platform.BackButtonService as T;
        if (typeof(T) == typeof(IHapticsService)) return _platform.HapticsService as T;
        if (typeof(T) == typeof(IShareService)) return _platform.ShareService as T;
        if (typeof(T) == typeof(IAppActivationService)) return _platform.ActivationService as T;
        if (typeof(T) == typeof(ISystemBarsService)) return _platform.SystemBarsService as T;
        return base.GetFeature<T>();
    }

    public override void Show()
    {
        if (_disposed) return;
        _platform.SystemBarsService.Apply();
        if (_windowState == WindowState.FullScreen)
            _platform.HostBridge.SetFullScreen(true);
    }

    public override void Close()
    {
        if (_disposed) return;
        _disposed = true;
        _platform.Appearance.PrefersDarkChanged -= OnPrefersDarkChanged;
        _platform.ReducedMotion.PrefersReducedMotionChanged -= OnPrefersReducedMotionChanged;
        _frameClock.Dispose();
        _textInput.SetClient(null);
        Events?.OnClosed();
        _surface.Dispose();
        _platform.DetachWindow(this);
    }

    public override void SetTitle(string title)
    {
        if (title is not null)
            _platform.HostBridge.SetWindowTitle(title);
    }

    public override void SetWindowState(WindowState state)
    {
        var normalized = state == WindowState.FullScreen ? WindowState.FullScreen : WindowState.Normal;
        if (_windowState == normalized) return;
        _windowState = normalized;
        _platform.HostBridge.SetFullScreen(normalized == WindowState.FullScreen);
        (Events as IWindowStateEvents)?.OnWindowStateChanged(normalized);
    }

    public override void RequestFrame()
    {
        if (!_disposed) _frameClock.Request();
    }

    /// <summary>ArkUI <c>XComponent.OnSurfaceCreated</c> 回调：绑定 <c>OHNativeWindow*</c> 并通知框架表面可用。</summary>
    public void NotifySurfaceCreated(IntPtr ohNativeWindow, int pixelWidth, int pixelHeight, double density)
    {
        if (_disposed) return;
        UpdateSizeAndDensity(pixelWidth, pixelHeight, density, raiseResize: true);
        _surface.AttachNativeWindow(ohNativeWindow, pixelWidth, pixelHeight);
        (Events as IWindowLifecycleEvents)?.OnSurfaceRestored();
        RequestFrame();
    }

    /// <summary>ArkUI <c>XComponent.OnSurfaceChanged</c> 回调：尺寸或缩放变化（含折叠屏展开/分屏）。</summary>
    public void NotifySurfaceChanged(int pixelWidth, int pixelHeight, double density)
    {
        if (_disposed) return;
        UpdateSizeAndDensity(pixelWidth, pixelHeight, density, raiseResize: true);
        _surface.Resize(pixelWidth, pixelHeight);
        RequestFrame();
    }

    /// <summary>ArkUI <c>XComponent.OnSurfaceDestroyed</c> 回调：释放原生窗口引用并通知框架释放表面资源。</summary>
    public void NotifySurfaceDestroyed()
    {
        if (_disposed) return;
        _surface.DetachNativeWindow();
        (Events as IWindowLifecycleEvents)?.OnSurfaceLost();
    }

    /// <summary>由 <c>OH_NativeVSync</c> 或 ArkTS DisplaySync 触发单帧回调。</summary>
    public void NotifyVSync(long timestampNanoseconds)
    {
        if (_disposed) return;
        _frameClock.OnVSync(timestampNanoseconds);
    }

    /// <summary>派发触摸/手写笔原始事件（坐标为 XComponent 物理像素，自动按 <see cref="RenderScale"/> 换算为逻辑像素）。</summary>
    public void NotifyTouch(
        OhosTouchEventType type,
        OhosTouchSourceTool tool,
        long pointerId,
        float physicalX,
        float physicalY,
        float pressure,
        long timestampNanoseconds,
        bool isPredicted = false)
    {
        if (_disposed) return;
        var mappedType = OhosInputMapping.MapTouchType(type);
        if (mappedType is null) return;

        var device = OhosInputMapping.MapSourceTool(tool);
        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, _renderScale);
        var buttons = mappedType is RawPointerEventType.Down or RawPointerEventType.Move
            ? PointerButtons.Left
            : PointerButtons.None;
        var changed = mappedType is RawPointerEventType.Down or RawPointerEventType.Up
            ? PointerButtons.Left
            : PointerButtons.None;
        var ts = TimeSpan.FromTicks(timestampNanoseconds / 100L);
        var ev = new RawPointerEvent(
            mappedType.Value, device, pointerId, pos, changed, buttons, KeyModifiers.None, ts,
            pressure: pressure, wheelDeltaX: 0f, wheelDeltaY: 0f, preciseWheel: false, isPredicted: isPredicted);
        Events?.OnPointer(in ev);
    }

    /// <summary>派发鼠标/触控板指针事件（HarmonyOS 平板/2-in-1 外接鼠键支持）。</summary>
    public void NotifyMouse(
        OhosMouseEventAction action,
        OhosMouseEventButton changedButton,
        OhosMouseEventButton pressedButtons,
        float physicalX,
        float physicalY,
        OhosKeyModifierFlags modifiers,
        long timestampNanoseconds)
    {
        if (_disposed) return;
        var mappedAction = OhosInputMapping.MapMouseAction(action);
        if (mappedAction is null) return;

        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, _renderScale);
        var changed = OhosInputMapping.MapMouseButtons(changedButton);
        var buttons = OhosInputMapping.MapMouseButtons(pressedButtons);
        var mods = OhosInputMapping.MapModifiers(modifiers);
        var ts = TimeSpan.FromTicks(timestampNanoseconds / 100L);
        var ev = new RawPointerEvent(mappedAction.Value, PointerType.Mouse, 0, pos, changed, buttons, mods, ts);
        Events?.OnPointer(in ev);
    }

    /// <summary>派发滚轮/触控板滚动事件。</summary>
    public void NotifyWheel(
        float physicalX,
        float physicalY,
        float deltaX,
        float deltaY,
        bool precise,
        ScrollPhase phase,
        ScrollPhase momentumPhase,
        OhosMouseEventButton pressedButtons,
        OhosKeyModifierFlags modifiers,
        long timestampNanoseconds)
    {
        if (_disposed) return;
        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, _renderScale);
        var buttons = OhosInputMapping.MapMouseButtons(pressedButtons);
        var mods = OhosInputMapping.MapModifiers(modifiers);
        var ts = TimeSpan.FromTicks(timestampNanoseconds / 100L);
        var ev = RawPointerEvent.CreateWheel(
            pos, deltaX, deltaY,
            precise ? WheelDeltaMode.Pixel : WheelDeltaMode.Line,
            precise, phase, momentumPhase, buttons, mods, ts);
        Events?.OnPointer(in ev);
    }

    /// <summary>派发实体键盘或系统返回键事件。</summary>
    public bool NotifyKey(
        OhosKeyAction action,
        int ohosKeyCode,
        OhosKeyModifierFlags modifiers,
        bool isRepeat,
        long timestampNanoseconds,
        string? logicalKey = null)
    {
        if (_disposed) return false;
        if (ohosKeyCode == OhosInputMapping.KeyCodeBack)
        {
            return action == OhosKeyAction.Up && HandleBackPressed();
        }
        if (action is not (OhosKeyAction.Down or OhosKeyAction.Up))
            return false;

        var keyType = action == OhosKeyAction.Down ? RawKeyEventType.Down : RawKeyEventType.Up;
        var key = OhosInputMapping.MapKeyCode(ohosKeyCode);
        var mods = OhosInputMapping.MapModifiers(modifiers);
        var ts = TimeSpan.FromTicks(timestampNanoseconds / 100L);
        var ev = new RawKeyEvent(keyType, key, mods, isRepeat, ohosKeyCode, ts, logicalKey);
        Events?.OnKey(in ev);
        return key != PhysicalKey.Unknown;
    }

    /// <summary>直接注入非 IME 字符输入。</summary>
    public void NotifyTextInput(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text)) return;
        Events?.OnTextInput(text);
    }

    /// <summary>更新安全区（状态栏、挖孔/灵动区域、底部导航条与软键盘避让高度，均为物理像素）。</summary>
    public void NotifySafeAreaChanged(
        double leftPx,
        double topPx,
        double rightPx,
        double bottomPx,
        double keyboardHeightPx = 0)
    {
        if (_disposed) return;
        double effectiveBottom = Math.Max(bottomPx, keyboardHeightPx);
        var insets = OhosInputMapping.PixelsToDip(leftPx, topPx, rightPx, effectiveBottom, _renderScale);
        if (insets == _safeAreaInsets) return;
        _safeAreaInsets = insets;
        _platform.ScreensInternal.UpdateSafeArea(insets);
        (Events as IWindowLifecycleEvents)?.OnSafeAreaChanged(insets);
    }

    /// <summary>更新应用前后台生命周期状态。</summary>
    public void NotifyLifecycle(AppLifecycle state)
    {
        if (_disposed) return;
        if (state == AppLifecycle.Background)
            _frameClock.Cancel();
        (Events as IWindowLifecycleEvents)?.OnLifecycle(state);
    }

    /// <summary>更新窗口激活状态。</summary>
    public void NotifyActivated(bool activated)
    {
        if (_disposed || _isActive == activated) return;
        _isActive = activated;
        (Events as IWindowLifecycleEvents)?.OnActivated(activated);
    }

    /// <summary>更新窗口输入焦点。</summary>
    public void NotifyFocusChanged(bool focused)
    {
        if (_disposed) return;
        Events?.OnFocusChanged(focused);
    }

    /// <summary>派发系统内存压力通知（对应 <c>AbilityStage.onMemoryLevel</c>）。</summary>
    public void NotifyMemoryPressure(OhosMemoryLevel level)
    {
        if (_disposed) return;
        if (OhosInputMapping.ShouldNotifyMemoryPressure(level))
            (Events as IWindowMemoryPressureEvents)?.OnMemoryPressure();
    }

    /// <summary>派发系统返回手势/返回键；先询问导航层，未被消费时再回退到关闭请求。</summary>
    public bool HandleBackPressed()
    {
        if (_disposed) return false;
        if (_platform.BackButtonService.DispatchBackPressed())
            return true;
        return Events is not null && !Events.OnCloseRequested();
    }

    internal OhosPlatform PlatformInternal => _platform;

    internal void DispatchFrame(TimeSpan timestamp)
    {
        if (_disposed) return;
        _platform.DrainDispatcher();
        Events?.OnFrame(timestamp);
    }

    void UpdateSizeAndDensity(int pixelWidth, int pixelHeight, double density, bool raiseResize)
    {
        double newScale = OhosInputMapping.NormalizeScale(density);
        int w = Math.Max(1, pixelWidth);
        int h = Math.Max(1, pixelHeight);
        var newSize = new Size((float)(w / newScale), (float)(h / newScale));
        bool changed = Math.Abs(newScale - _renderScale) > 1e-6 || newSize != _clientSize;
        _renderScale = newScale;
        _clientSize = newSize;
        _platform.ScreensInternal.UpdateMetrics(w, h, newScale);
        if (changed && raiseResize)
            Events?.OnResized(_clientSize, _renderScale);
    }
}

/// <summary>
/// HarmonyOS 图形表面：同时暴露 <see cref="IOhosWindowSurface"/>（供 <c>AwAUI.Rhi.Gles</c> 零拷贝 EGL 渲染）
/// 与 <see cref="IFramebufferSurface"/>（支持 <c>OH_NativeWindow</c> 软件缓冲以及无原生窗口时的内存缓冲回退）。
/// </summary>
internal sealed class OhosSurface : NativeSurface, IFramebufferSurface, IOhosWindowSurface, IDisposable
{
    readonly OhosWindow _window;
    readonly object _lock = new();
    IntPtr _nativeWindow;
    bool _ownsNativeReference;
    int _pixelWidth;
    int _pixelHeight;
    byte[]? _fallbackPixels;
    bool _disposed;

    public OhosSurface(OhosWindow window)
    {
        _window = window;
        _pixelWidth = Math.Max(1, (int)Math.Round(window.ClientSize.Width * window.RenderScale));
        _pixelHeight = Math.Max(1, (int)Math.Round(window.ClientSize.Height * window.RenderScale));
    }

    public IntPtr OhNativeWindow
    {
        get { lock (_lock) return _nativeWindow; }
    }

    public override PixelSize Size
    {
        get { lock (_lock) return new PixelSize(_pixelWidth, _pixelHeight); }
    }

    public override double Scale => _window.RenderScale;

    public override T? GetFeature<T>() where T : class => this as T;

    public void AttachNativeWindow(IntPtr nativeWindow, int pixelWidth, int pixelHeight)
    {
        lock (_lock)
        {
            if (_disposed) return;
            ReleaseNativeWindowLocked();
            _pixelWidth = Math.Max(1, pixelWidth);
            _pixelHeight = Math.Max(1, pixelHeight);
            _nativeWindow = nativeWindow;
            if (nativeWindow != IntPtr.Zero && OhosNativeInterop.IsNativeWindowAvailable)
            {
                _ = OhosNativeInterop.NativeObjectReference(nativeWindow);
                _ownsNativeReference = true;
            }
        }
    }

    public void Resize(int pixelWidth, int pixelHeight)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _pixelWidth = Math.Max(1, pixelWidth);
            _pixelHeight = Math.Max(1, pixelHeight);
        }
    }

    public void DetachNativeWindow()
    {
        lock (_lock) ReleaseNativeWindowLocked();
    }

    public unsafe ILockedFramebuffer Lock()
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(OhosSurface));
            int w = Math.Max(1, _pixelWidth);
            int h = Math.Max(1, _pixelHeight);

            if (_nativeWindow != IntPtr.Zero && OhosNativeInterop.IsNativeWindowAvailable)
            {
                if (TryLockNativeWindow(_nativeWindow, w, h, out var nativeFb))
                    return nativeFb!;
            }

            int stride = w * 4;
            int bytes = stride * h;
            if (_fallbackPixels is null || _fallbackPixels.Length < bytes)
                _fallbackPixels = new byte[bytes];
            return new ManagedLockedFramebuffer(_fallbackPixels, w, h, stride, PixelFormat.Bgra8888);
        }
    }

    static unsafe bool TryLockNativeWindow(IntPtr window, int width, int height, out ILockedFramebuffer? framebuffer)
    {
        framebuffer = null;
        _ = OhosNativeInterop.NativeWindowHandleOptGeometry(window, OhosNativeInterop.SET_BUFFER_GEOMETRY, width, height);
        _ = OhosNativeInterop.NativeWindowHandleOptInt(window, OhosNativeInterop.SET_FORMAT, OhosNativeInterop.NATIVEBUFFER_PIXEL_FMT_BGRA_8888);
        _ = OhosNativeInterop.NativeWindowHandleOptUlong(
            window,
            OhosNativeInterop.SET_USAGE,
            OhosNativeInterop.NATIVEBUFFER_USAGE_CPU_READ | OhosNativeInterop.NATIVEBUFFER_USAGE_CPU_WRITE | OhosNativeInterop.NATIVEBUFFER_USAGE_MEM_DMA);

        if (OhosNativeInterop.RequestBuffer(window, out IntPtr nativeBuffer, out int fenceFd) != 0 || nativeBuffer == IntPtr.Zero)
            return false;

        if (fenceFd >= 0)
            _ = OhosNativeInterop.CloseFd(fenceFd);

        OhosNativeInterop.OhBufferHandle* handle = OhosNativeInterop.GetBufferHandleFromNative(nativeBuffer);
        if (handle == null || handle->Width <= 0 || handle->Height <= 0 || handle->Stride <= 0)
        {
            _ = OhosNativeInterop.AbortBuffer(window, nativeBuffer);
            return false;
        }

        IntPtr mapped = handle->VirAddr;
        bool needsMunmap = false;
        nuint mapSize = (nuint)Math.Max(handle->Size, handle->Stride * handle->Height);
        if (mapped == IntPtr.Zero && handle->Fd >= 0)
        {
            mapped = OhosNativeInterop.Mmap(
                IntPtr.Zero,
                mapSize,
                OhosNativeInterop.PROT_READ | OhosNativeInterop.PROT_WRITE,
                OhosNativeInterop.MAP_SHARED,
                handle->Fd,
                0);
            if (mapped == IntPtr.Zero || mapped == new IntPtr(-1))
            {
                _ = OhosNativeInterop.AbortBuffer(window, nativeBuffer);
                return false;
            }
            needsMunmap = true;
        }

        if (mapped == IntPtr.Zero)
        {
            _ = OhosNativeInterop.AbortBuffer(window, nativeBuffer);
            return false;
        }

        var format = handle->Format == OhosNativeInterop.NATIVEBUFFER_PIXEL_FMT_RGBA_8888
            ? PixelFormat.Rgba8888
            : PixelFormat.Bgra8888;
        framebuffer = new NativeWindowLockedFramebuffer(
            window, nativeBuffer, mapped, needsMunmap ? mapSize : 0,
            handle->Width, handle->Height, handle->Stride, format);
        return true;
    }

    void ReleaseNativeWindowLocked()
    {
        if (_nativeWindow != IntPtr.Zero && _ownsNativeReference && OhosNativeInterop.IsNativeWindowAvailable)
            _ = OhosNativeInterop.NativeObjectUnreference(_nativeWindow);
        _nativeWindow = IntPtr.Zero;
        _ownsNativeReference = false;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseNativeWindowLocked();
            _fallbackPixels = null;
        }
    }

    sealed class ManagedLockedFramebuffer : ILockedFramebuffer
    {
        GCHandle _pin;
        bool _disposed;

        public ManagedLockedFramebuffer(byte[] buffer, int width, int height, int stride, PixelFormat format)
        {
            _pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            Address = _pin.AddrOfPinnedObject();
            Size = new PixelSize(width, height);
            RowBytes = stride;
            Format = format;
        }

        public IntPtr Address { get; }
        public PixelSize Size { get; }
        public int RowBytes { get; }
        public PixelFormat Format { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_pin.IsAllocated) _pin.Free();
        }
    }

    sealed class NativeWindowLockedFramebuffer : ILockedFramebuffer
    {
        readonly IntPtr _window;
        readonly IntPtr _nativeBuffer;
        readonly nuint _mappedSize;
        bool _disposed;

        public NativeWindowLockedFramebuffer(
            IntPtr window, IntPtr nativeBuffer, IntPtr address, nuint mappedSize,
            int width, int height, int stride, PixelFormat format)
        {
            _window = window;
            _nativeBuffer = nativeBuffer;
            _mappedSize = mappedSize;
            Address = address;
            Size = new PixelSize(width, height);
            RowBytes = stride;
            Format = format;
        }

        public IntPtr Address { get; }
        public PixelSize Size { get; }
        public int RowBytes { get; }
        public PixelFormat Format { get; }

        public unsafe void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_mappedSize > 0)
                _ = OhosNativeInterop.Munmap(Address, _mappedSize);

            var rect = new OhosNativeInterop.OhRegionRect
            {
                X = 0,
                Y = 0,
                W = (uint)Size.Width,
                H = (uint)Size.Height,
            };
            var region = new OhosNativeInterop.OhRegion
            {
                Rects = &rect,
                RectNumber = 1,
            };
            _ = OhosNativeInterop.FlushBuffer(_window, _nativeBuffer, -1, region);
        }
    }
}

/// <summary>鸿蒙帧钟：优先使用 <c>OH_NativeVSync</c>，不可用时回退到 <see cref="OhosHostBridge.RequestVSync"/>。</summary>
internal sealed unsafe class OhosFrameClock : IDisposable
{
    static readonly byte[] s_vsyncName = System.Text.Encoding.UTF8.GetBytes("AwAUI_VSync\0");

    readonly OhosWindow _window;
    readonly OhosHostBridge _hostBridge;
    IntPtr _nativeVSync;
    GCHandle _selfHandle;
    int _pending;
    bool _disposed;

    public OhosFrameClock(OhosWindow window, OhosHostBridge hostBridge)
    {
        _window = window;
        _hostBridge = hostBridge;
        if (!hostBridge.PreferHostVSync && OhosNativeInterop.IsNativeVSyncAvailable)
        {
            fixed (byte* pName = s_vsyncName)
            {
                _nativeVSync = OhosNativeInterop.NativeVSyncCreate(pName, (uint)(s_vsyncName.Length - 1));
            }
            if (_nativeVSync != IntPtr.Zero)
                _selfHandle = GCHandle.Alloc(this);
        }
    }

    public void Request()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;

        if (_nativeVSync != IntPtr.Zero && _selfHandle.IsAllocated)
        {
            int status = OhosNativeInterop.NativeVSyncRequestFrame(
                _nativeVSync,
                &OnNativeVSyncCallback,
                GCHandle.ToIntPtr(_selfHandle));
            if (status == 0) return;
        }

        _hostBridge.RequestVSync();
    }

    public void Cancel() => Interlocked.Exchange(ref _pending, 0);

    public void OnVSync(long timestampNanoseconds)
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _pending, 0) == 0) return;
        var ts = TimeSpan.FromTicks(timestampNanoseconds / 100L);
        var dispatcher = _window.PlatformInternal.DispatcherInternal;
        if (dispatcher.CheckAccess())
            _window.DispatchFrame(ts);
        else
            dispatcher.Post(() => _window.DispatchFrame(ts));
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnNativeVSyncCallback(long timestamp, IntPtr data)
    {
        if (data == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(data);
        if (handle.Target is OhosFrameClock clock)
            clock.OnVSync(timestamp);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Exchange(ref _pending, 0);
        if (_nativeVSync != IntPtr.Zero)
        {
            OhosNativeInterop.NativeVSyncDestroy(_nativeVSync);
            _nativeVSync = IntPtr.Zero;
        }
        if (_selfHandle.IsAllocated)
            _selfHandle.Free();
    }
}

/// <summary>
/// HarmonyOS 输入法与编辑菜单桥（<see cref="TextInputMethod"/>）：
/// 复用 <see cref="MobileTextInputEditing"/> 字素簇编辑逻辑，完整支持软键盘配置、组合输入、只读/密码保护与长按上下文菜单。
/// </summary>
public sealed class OhosTextInput : TextInputMethod
{
    readonly OhosWindow _window;
    readonly OhosHostBridge _hostBridge;
    Rect _cursorRect;
    bool _menuVisible;

    internal OhosTextInput(OhosWindow window, OhosHostBridge hostBridge)
    {
        _window = window;
        _hostBridge = hostBridge;
    }

    public bool IsActive => Client is not null;
    public Rect CursorRect => _cursorRect;
    public bool IsEditMenuVisible => _menuVisible;

    protected override void OnClientChanged(ITextInputClient? oldClient, ITextInputClient? newClient)
    {
        HideContextMenu();
        if (newClient is null)
        {
            _hostBridge.HideSoftKeyboard();
            return;
        }

        _cursorRect = newClient.GetCaretRect();
        var options = newClient.Options;
        if (options.IsReadOnly || options.InputMode == TextInputMode.None)
        {
            _hostBridge.HideSoftKeyboard();
            return;
        }

        Show();
    }

    public override void NotifyStateChanged()
    {
        var client = Client;
        if (client is null) return;
        var rect = client.GetCaretRect();
        if (rect != _cursorRect)
        {
            _cursorRect = rect;
            _hostBridge.UpdateCursorRect(_cursorRect);
        }
    }

    public override void ResetComposition()
    {
        HideContextMenu();
    }

    public override void Show()
    {
        var client = Client;
        if (client is null) return;
        var options = client.Options;
        if (options.IsReadOnly || options.InputMode == TextInputMode.None)
        {
            _hostBridge.HideSoftKeyboard();
            return;
        }

        _cursorRect = client.GetCaretRect();
        var config = new OhosSoftKeyboardConfig(
            OhosInputMapping.MapKeyboardType(options),
            OhosInputMapping.MapEnterKeyType(options),
            options,
            _cursorRect);
        _hostBridge.ShowSoftKeyboard(config);
    }

    public override void Hide()
    {
        HideContextMenu();
        _hostBridge.HideSoftKeyboard();
    }

    /// <summary>提交输入法文本（对应 <c>inputMethod.on('insertText')</c>）。</summary>
    public bool CommitText(string text, int newCursorPosition = 1)
    {
        var client = Client;
        if (client is null || client.Options.IsReadOnly) return false;
        string value = text ?? string.Empty;
        int lengthBefore = client.Length;
        int insertionStart = (client.Composition ?? client.Selection).Clamp(lengthBefore).Start;

        client.Commit(value);
        int caret = insertionStart + MobileTextInputEditing.AndroidCursorOffsetInInsertedText(value.Length, newCursorPosition);
        client.Selection = TextInputRange.Caret(Math.Clamp(caret, 0, client.Length));
        HideContextMenu();
        NotifyStateChanged();
        return true;
    }

    /// <summary>更新组合输入（拼音/五笔候选态；密码框直接提交）。</summary>
    public bool SetComposingText(string text, int newCursorPosition = 1)
    {
        var client = Client;
        if (client is null || client.Options.IsReadOnly) return false;
        string value = text ?? string.Empty;
        if (client.Options.IsPassword)
            return CommitText(value, newCursorPosition);

        int relativeCaret = MobileTextInputEditing.AndroidCursorOffsetInInsertedText(value.Length, newCursorPosition);
        client.SetComposition(value, TextInputRange.Caret(relativeCaret));
        HideContextMenu();
        NotifyStateChanged();
        return true;
    }

    /// <summary>把既有范围重新标为组合输入区。</summary>
    public bool SetComposingRegion(int start, int end)
    {
        var client = Client;
        if (client is null) return false;
        bool ok = MobileTextInputEditing.SetComposingRegion(client, start, end);
        if (ok) NotifyStateChanged();
        return ok;
    }

    /// <summary>结束当前组合态并保留文本。</summary>
    public bool FinishComposingText()
    {
        var client = Client;
        if (client is null) return false;
        if (client.Composition is { } comp)
        {
            string text = client.GetText(comp);
            var sel = client.Selection;
            client.Commit(text);
            client.Selection = sel.Clamp(client.Length);
            NotifyStateChanged();
        }
        return true;
    }

    /// <summary>退格删除（优先删选区，否则按完整字素簇向左删一格）。</summary>
    public bool DeleteBackward()
    {
        var client = Client;
        if (client is null || client.Options.IsReadOnly) return false;
        string doc = client.GetText(new TextInputRange(0, client.Length));
        var range = MobileTextInputEditing.DeleteBackwardRange(doc, client.Selection);
        if (range.IsEmpty) return false;
        client.Selection = range;
        client.Commit(string.Empty);
        HideContextMenu();
        NotifyStateChanged();
        return true;
    }

    /// <summary>向前删除一个完整字素簇或当前选区。</summary>
    public bool DeleteForward()
    {
        var client = Client;
        if (client is null || client.Options.IsReadOnly) return false;
        var sel = client.Selection.Clamp(client.Length);
        if (!sel.IsEmpty)
        {
            client.Commit(string.Empty);
            HideContextMenu();
            NotifyStateChanged();
            return true;
        }
        string doc = client.GetText(new TextInputRange(0, client.Length));
        int next = MobileTextInputEditing.NextGraphemeBoundary(doc, sel.End);
        if (next <= sel.End) return false;
        client.Selection = new TextInputRange(sel.Start, next);
        client.Commit(string.Empty);
        HideContextMenu();
        NotifyStateChanged();
        return true;
    }

    /// <summary>删除光标前后指定数量字符（对应 <c>deleteLeft</c> / <c>deleteRight</c>）。</summary>
    public bool DeleteSurroundingText(int beforeLength, int afterLength)
    {
        var client = Client;
        if (client is null || client.Options.IsReadOnly) return false;
        MobileTextInputEditing.DeleteSurroundingText(client, beforeLength, afterLength);
        HideContextMenu();
        NotifyStateChanged();
        return true;
    }

    /// <summary>更新选区范围。</summary>
    public bool SetSelection(int start, int end)
    {
        var client = Client;
        if (client is null) return false;
        client.Selection = new TextInputRange(start, end).Clamp(client.Length);
        NotifyStateChanged();
        return true;
    }

    /// <summary>响应软键盘功能回车键（Done/Go/Search/Send/Next/Previous/Return）。</summary>
    public bool PerformEditorAction(OhosEnterKeyType action)
    {
        var client = Client;
        if (client is null) return false;
        var ts = TimeSpan.Zero;
        if (action == OhosEnterKeyType.Next)
        {
            DispatchSyntheticKey(PhysicalKey.Tab, KeyModifiers.None, ts);
            return true;
        }
        if (action == OhosEnterKeyType.Previous)
        {
            DispatchSyntheticKey(PhysicalKey.Tab, KeyModifiers.Shift, ts);
            return true;
        }
        if (action == OhosEnterKeyType.Newline && client.Options.Multiline && !client.Options.IsReadOnly)
        {
            return CommitText("\n");
        }
        DispatchSyntheticKey(PhysicalKey.Enter, KeyModifiers.None, ts);
        return true;
    }

    /// <summary>在指定锚点弹出系统浮动文本编辑菜单（剪切/复制/粘贴/全选）。</summary>
    public void ShowContextMenu(Rect anchor)
    {
        var client = Client;
        if (client is null) return;
        var options = client.Options;
        bool hasSelection = !client.Selection.Clamp(client.Length).IsEmpty;
        bool canCut = hasSelection && !options.IsReadOnly && !options.IsPassword;
        bool canCopy = hasSelection && !options.IsPassword;
        bool canPaste = !options.IsReadOnly;
        bool canSelectAll = client.Length > 0 && client.Selection.Clamp(client.Length).Length < client.Length;
        if (!canCut && !canCopy && !canPaste && !canSelectAll) return;

        _menuVisible = true;
        _hostBridge.ShowTextEditMenu(new OhosTextEditMenuRequest(anchor, canCut, canCopy, canPaste, canSelectAll));
    }

    public void HideContextMenu()
    {
        if (!_menuVisible) return;
        _menuVisible = false;
        _hostBridge.HideTextEditMenu();
    }

    /// <summary>执行文本编辑菜单动作（遵循只读与密码保护规则）。</summary>
    public async System.Threading.Tasks.Task<bool> PerformContextMenuActionAsync(OhosTextMenuAction action)
    {
        var client = Client;
        if (client is null) return false;
        var options = client.Options;
        var clipboard = _window.Clipboard;

        switch (action)
        {
            case OhosTextMenuAction.SelectAll:
                if (client.Length == 0) return false;
                client.Selection = new TextInputRange(0, client.Length);
                NotifyStateChanged();
                return true;

            case OhosTextMenuAction.Copy:
                if (options.IsPassword || clipboard is null) return false;
                var copyRange = client.Selection.Clamp(client.Length);
                if (copyRange.IsEmpty) return false;
                HideContextMenu();
                return await clipboard.SetTextAsync(client.GetText(copyRange)).ConfigureAwait(false);

            case OhosTextMenuAction.Cut:
                if (options.IsReadOnly || options.IsPassword || clipboard is null) return false;
                var cutRange = client.Selection.Clamp(client.Length);
                if (cutRange.IsEmpty) return false;
                string cutText = client.GetText(cutRange);
                bool copied = await clipboard.SetTextAsync(cutText).ConfigureAwait(false);
                if (copied)
                {
                    client.Selection = cutRange;
                    client.Commit(string.Empty);
                    NotifyStateChanged();
                }
                HideContextMenu();
                return copied;

            case OhosTextMenuAction.Paste:
                if (options.IsReadOnly || clipboard is null) return false;
                string? pasted = await clipboard.GetTextAsync().ConfigureAwait(false);
                if (string.IsNullOrEmpty(pasted)) return false;
                HideContextMenu();
                return CommitText(pasted);

            default:
                return false;
        }
    }

    void DispatchSyntheticKey(PhysicalKey key, KeyModifiers modifiers, TimeSpan timestamp)
    {
        var down = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, timestamp);
        var up = new RawKeyEvent(RawKeyEventType.Up, key, modifiers, false, 0, timestamp);
        _window.Events?.OnKey(in down);
        _window.Events?.OnKey(in up);
    }
}
