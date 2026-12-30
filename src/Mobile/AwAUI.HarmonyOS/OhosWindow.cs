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
public sealed class OhosWindow : WindowImpl, IAppearancePreference, IReducedMotionPreference, IWindowChrome
{
    readonly OhosPlatform _platform;
    readonly OhosSurface _surface;
    readonly OhosFrameClock _frameClock;
    readonly OhosTextInput _textInput;
    readonly OhosAccessibilityBridge _accessibility;
    readonly OhosNativeViewHostManager _nativeViewHost;
    readonly WindowDecorations _decorations;
    readonly bool _transparentBackground;
    Size _clientSize;
    Point _position;
    double _renderScale;
    Thickness _safeAreaInsets;
    Rect _titleButtonRect;
    Thickness _titleBarInsets;
    WindowState _windowState = WindowState.Normal;
    AwAUI.Platform.WindowBackdrop _backdrop = AwAUI.Platform.WindowBackdrop.None;
    OhosWindowBackdrop _windowBackdrop = OhosWindowBackdrop.None;
    WindowCornerPreference _cornerPreference = WindowCornerPreference.Default;
    bool _hasCustomCornerRadius;
    WindowTheme _theme = WindowTheme.System;
    Color? _titleBarColor;
    Color? _titleBarTextColor;
    bool _topmost;
    bool _isActive = true;
    bool _disposed;

    internal OhosWindow(OhosPlatform platform, int windowId, OhosWindow? ownerWindow, WindowOptions options)
    {
        _platform = platform;
        WindowId = windowId;
        OwnerWindow = ownerWindow;
        _decorations = options.Decorations;
        _transparentBackground = options.TransparentBackground;
        _backdrop = options.Backdrop;
        _windowBackdrop = OhosWindowChromeLogic.MapToOhosBackdrop(options.Backdrop);
        _cornerPreference = options.CornerPreference;
        _theme = options.Theme;
        _titleBarColor = options.TitleBarColor;
        _titleBarTextColor = options.TitleBarTextColor;
        _renderScale = OhosInputMapping.NormalizeScale(platform.ScreensInternal.Primary.Scaling);
        _clientSize = options.Size.Width > 0 && options.Size.Height > 0
            ? options.Size
            : new Size(platform.ScreensInternal.Primary.Bounds.Width, platform.ScreensInternal.Primary.Bounds.Height);

        _surface = new OhosSurface(this);
        _frameClock = new OhosFrameClock(this, platform.HostBridge);
        _textInput = new OhosTextInput(this, platform.HostBridge);
        _accessibility = new OhosAccessibilityBridge(platform.HostBridge);
        _nativeViewHost = new OhosNativeViewHostManager(platform.HostBridge);

        _platform.Appearance.PrefersDarkChanged += OnPrefersDarkChanged;
        _platform.ReducedMotion.PrefersReducedMotionChanged += OnPrefersReducedMotionChanged;

        if (IsSubWindow)
        {
            if (options.Position.HasValue)
                _position = options.Position.Value;
            _topmost = options.Topmost;
        }
    }

    internal void ApplyInitialMainWindowOptions(WindowOptions options)
    {
        if (!string.IsNullOrEmpty(options.Title))
            SetTitle(options.Title);
        if (_decorations != WindowDecorations.System)
            _platform.HostBridge.SetWindowDecorVisible(WindowId, false);
        if (_transparentBackground || _windowBackdrop != OhosWindowBackdrop.None)
            _platform.HostBridge.SetTransparentBackground(WindowId, true);
        if (_windowBackdrop != OhosWindowBackdrop.None)
            _platform.HostBridge.SetWindowBackdrop(WindowId, _windowBackdrop);
        if (_cornerPreference != WindowCornerPreference.Default)
            ApplyCornerPreference(_cornerPreference);
        if (_theme != WindowTheme.System)
            _platform.HostBridge.SetWindowTheme(WindowId, _theme);
        if (_titleBarColor is not null || _titleBarTextColor is not null)
            _platform.HostBridge.SetWindowTitleBarColors(WindowId, _titleBarColor, _titleBarTextColor);
        if (options.Position.HasValue)
            SetPosition(options.Position.Value);
        if (options.Topmost)
            Topmost = true;
        if (options.State != WindowState.Normal)
            SetWindowState(options.State);
    }

    /// <summary>窗口在当前 <see cref="OhosPlatform"/> 内的唯一编号（0 为主窗口，&gt;0 为子窗口）。</summary>
    public int WindowId { get; }

    /// <summary>是否为 HarmonyOS <c>SubWindow</c>（<c>WindowId != 0</c>）。</summary>
    public bool IsSubWindow => WindowId != 0;

    /// <summary>子窗口所属的父窗口（主窗口为 null）。</summary>
    public OhosWindow? OwnerWindow { get; }

    /// <summary>所属鸿蒙平台的 ArkTS / NAPI 宿主桥。</summary>
    public OhosHostBridge HostBridge => _platform.HostBridge;

    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _clientSize;
    public override Point Position => _position;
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
    public override ScrollEdgeEffect PreferredScrollEdgeEffect => ScrollEdgeEffect.Elastic;
    public override ScrollbarStyle PreferredScrollbarStyle =>
        _platform.DeviceType == OhosDeviceType.TwoInOne ? ScrollbarStyle.Classic : ScrollbarStyle.Overlay;

    public override bool Topmost
    {
        get => _topmost;
        set
        {
            if (_disposed || _topmost == value) return;
            _topmost = value;
            _platform.HostBridge.SetWindowTopmost(WindowId, value);
        }
    }

    /// <summary>窗口装饰模式（<see cref="WindowDecorations.None"/> 时隐藏系统标题栏）。</summary>
    public WindowDecorations Decorations => _decorations;

    /// <summary>是否启用了逐像素透明窗口背景。</summary>
    public bool TransparentBackground => _transparentBackground;

    /// <summary>当前窗口背景毛玻璃 / 系统材质模式。</summary>
    public OhosWindowBackdrop WindowBackdrop => _windowBackdrop;

    /// <summary>当前窗口圆角半径（逻辑像素）。</summary>
    public double CornerRadius { get; private set; }

    /// <summary>当前窗口阴影半径（物理像素，-1 表示使用系统默认阴影）。</summary>
    public double ShadowRadius { get; private set; } = -1;

    /// <summary>系统右上角三键（最小化/最大化/关闭）占用的逻辑像素矩形（供无边框自绘标题栏避让）。</summary>
    public Rect TitleButtonRect => _titleButtonRect;

    /// <summary>系统标题栏按钮避让矩形变化通知（逻辑像素）。</summary>
    public event Action<Rect>? TitleButtonRectChanged;

    /// <summary>是否处于最大化状态（<see cref="IWindowChrome.IsMaximized"/>）。</summary>
    public bool IsMaximized => _windowState == WindowState.Maximized;

    /// <summary>鸿蒙输入法控制器（供 NAPI / ArkTS <c>@ohos.inputMethod</c> 回调直接驱动）。</summary>
    public OhosTextInput OhosTextInput => _textInput;

    /// <summary>鸿蒙无障碍桥（供 NDK <c>ArkUI_AccessibilityProvider</c> 回调查询与执行动作）。</summary>
    public OhosAccessibilityBridge OhosAccessibility => _accessibility;

    /// <summary>当前窗口期望的 LTPO 动态刷新率范围（供 <c>OH_DisplaySoloist</c> 调度）。</summary>
    public OhosFrameRateRange ExpectedFrameRateRange => _frameClock.ExpectedFrameRateRange;

    /// <summary>设置期望的 LTPO 动态刷新率范围（30–120Hz，支持空闲降频与高刷切换）。</summary>
    public void SetExpectedFrameRateRange(OhosFrameRateRange range)
    {
        if (_disposed) return;
        _frameClock.SetExpectedFrameRateRange(range);
    }

    /// <summary>
    /// 宿主显式指定的有效呈现区域（设备像素）；为 <c>null</c> 时默认跟随当前 <c>XComponent</c> 物理像素区域
    /// <c>(0, 0, Width, Height)</c>（左下角原点，钳制到查询得到的底层表面边界）。
    /// </summary>
    public SurfacePresentationRegion? PresentationRegionOverride => _surface.PresentationRegionOverride;

    /// <summary>
    /// 覆盖本窗口的有效呈现区域（供宿主在底层 EGL 表面采用独立分配尺寸或自定义裁剪区域/原点时显式配置）；
    /// 传 <c>null</c> 恢复跟随 <c>XComponent</c> 物理像素尺寸的默认策略。
    /// </summary>
    public void SetPresentationRegion(SurfacePresentationRegion? region)
    {
        if (_disposed) return;
        if (_surface.SetPresentationRegionOverride(region))
            RequestFrame();
    }

    internal OhosSurface OhosSurfaceInternal => _surface;

    public bool PrefersDark => _platform.Appearance.PrefersDark;
    public event Action<bool>? PrefersDarkChanged;

    public bool PrefersReducedMotion => _platform.ReducedMotion.PrefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    void OnPrefersDarkChanged(bool value) => PrefersDarkChanged?.Invoke(value);
    void OnPrefersReducedMotionChanged(bool value) => PrefersReducedMotionChanged?.Invoke(value);

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(IWindowChrome)) return this as T;
        if (typeof(T) == typeof(IAppearancePreference)) return this as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return this as T;
        if (typeof(T) == typeof(IBackButtonService)) return _platform.BackButtonService as T;
        if (typeof(T) == typeof(IHapticsService)) return _platform.HapticsService as T;
        if (typeof(T) == typeof(IShareService)) return _platform.ShareService as T;
        if (typeof(T) == typeof(IAppActivationService)) return _platform.ActivationService as T;
        if (typeof(T) == typeof(ISystemBarsService)) return _platform.SystemBarsService as T;
        if (typeof(T) == typeof(DragSource)) return OhosDragSource as T;
        if (typeof(T) == typeof(NativeMenuBar)) return OhosMenuBar as T;
        if (typeof(T) == typeof(NativeViewHostManager)) return _disposed ? null : _nativeViewHost as T;
        return base.GetFeature<T>();
    }

    public override void Show()
    {
        if (_disposed || IsSubWindow) return;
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
        _menuBar?.Dispose();
        _nativeViewHost.DisposeAll();
        Events?.OnClosed();
        _surface.Dispose();
        _platform.DetachWindow(this);
    }

    public override void SetTitle(string title)
    {
        if (!_disposed && title is not null)
            _platform.HostBridge.SetWindowTitle(WindowId, title);
    }

    public override void SetCursor(CursorShape cursor)
    {
        if (_disposed) return;
        _platform.HostBridge.SetCursor(WindowId, cursor);
    }

    public override void SetClientSize(Size size)
    {
        if (_disposed || size.Width <= 0 || size.Height <= 0) return;
        _platform.HostBridge.SetWindowSize(WindowId, size.Width, size.Height);
    }

    public override void SetPosition(Point position)
    {
        if (_disposed) return;
        _position = position;
        _platform.HostBridge.SetWindowPosition(WindowId, position.X, position.Y);
    }

    public override void Activate()
    {
        if (_disposed) return;
        _platform.HostBridge.ActivateWindow(WindowId);
    }

    public override WindowCapabilities Capabilities =>
        WindowCapabilities.CustomChrome
        | WindowCapabilities.TransparentBackground
        | WindowCapabilities.SystemBackdrop
        | WindowCapabilities.ExtendedClientArea
        | WindowCapabilities.WindowCornerPreference
        | WindowCapabilities.WindowThemeOverride
        | WindowCapabilities.WindowFrameCustomization;

    public override bool UsesClientSideDecorations => _decorations != WindowDecorations.System;

    public override Thickness TitleBarInsets => _titleBarInsets;

    public override AwAUI.Platform.WindowBackdrop Backdrop => _backdrop;

    public override bool SetBackdrop(AwAUI.Platform.WindowBackdrop backdrop)
    {
        if (_disposed) return false;
        _backdrop = backdrop;
        if (backdrop != AwAUI.Platform.WindowBackdrop.None && !_transparentBackground)
            _platform.HostBridge.SetTransparentBackground(WindowId, true);
        else if (backdrop == AwAUI.Platform.WindowBackdrop.None && !_transparentBackground)
            _platform.HostBridge.SetTransparentBackground(WindowId, false);
        SetWindowBackdrop(OhosWindowChromeLogic.MapToOhosBackdrop(backdrop));
        return true;
    }

    public override WindowCornerPreference CornerPreference => _cornerPreference;

    public override bool SetCornerPreference(WindowCornerPreference preference)
    {
        if (_disposed) return false;
        _cornerPreference = preference;
        ApplyCornerPreference(preference);
        return true;
    }

    void ApplyCornerPreference(WindowCornerPreference preference)
    {
        double radius = OhosWindowChromeLogic.ResolveCornerRadiusDip(preference, _hasCustomCornerRadius || CornerRadius > 0.0);
        if (radius >= 0.0)
        {
            SetCornerRadius(radius);
            _hasCustomCornerRadius = preference != WindowCornerPreference.Default;
        }
    }

    public override WindowTheme Theme => _theme;

    public override bool SetTheme(WindowTheme theme)
    {
        if (_disposed) return false;
        _theme = theme;
        _platform.HostBridge.SetWindowTheme(WindowId, theme);
        return true;
    }

    public override Color? TitleBarColor => _titleBarColor;

    public override bool SetTitleBarColor(Color? color)
    {
        if (_disposed) return false;
        _titleBarColor = color;
        _platform.HostBridge.SetWindowTitleBarColors(WindowId, _titleBarColor, _titleBarTextColor);
        return true;
    }

    public override Color? TitleBarTextColor => _titleBarTextColor;

    public override bool SetTitleBarTextColor(Color? color)
    {
        if (_disposed) return false;
        _titleBarTextColor = color;
        _platform.HostBridge.SetWindowTitleBarColors(WindowId, _titleBarColor, _titleBarTextColor);
        return true;
    }

    /// <summary>设置窗口背景毛玻璃 / 系统材质效果。</summary>
    public void SetWindowBackdrop(OhosWindowBackdrop backdrop)
    {
        if (_disposed || _windowBackdrop == backdrop) return;
        _windowBackdrop = backdrop;
        _platform.HostBridge.SetWindowBackdrop(WindowId, backdrop);
    }

    /// <summary>设置窗口圆角半径（逻辑像素，对应 <c>Window.setWindowCornerRadius</c>）。</summary>
    public void SetCornerRadius(double radiusDip)
    {
        if (_disposed) return;
        double clamped = double.IsNaN(radiusDip) || double.IsInfinity(radiusDip) ? 0.0 : Math.Max(0.0, radiusDip);
        if (Math.Abs(clamped - CornerRadius) < 1e-6) return;
        CornerRadius = clamped;
        _platform.HostBridge.SetWindowCornerRadius(WindowId, clamped);
    }

    /// <summary>设置窗口阴影半径（物理像素，-1 表示系统默认，0 表示无阴影）。</summary>
    public void SetShadowRadius(double radiusPx)
    {
        if (_disposed) return;
        double normalized = double.IsNaN(radiusPx) || double.IsInfinity(radiusPx) ? -1.0 : Math.Max(-1.0, radiusPx);
        if (Math.Abs(normalized - ShadowRadius) < 1e-6) return;
        ShadowRadius = normalized;
        _platform.HostBridge.SetWindowShadowRadius(WindowId, normalized);
    }

    public void BeginDragMove()
    {
        if (_disposed) return;
        _platform.HostBridge.BeginWindowDragMove(WindowId);
    }

    public void Minimize() => SetWindowState(WindowState.Minimized);

    public void ToggleMaximize()
    {
        if (_disposed) return;
        SetWindowState(IsMaximized ? WindowState.Normal : WindowState.Maximized);
    }

    public override void SetWindowState(WindowState state)
    {
        if (_disposed || _windowState == state) return;
        var previous = _windowState;
        _windowState = state;
        switch (state)
        {
            case WindowState.FullScreen:
                if (!IsSubWindow)
                    _platform.HostBridge.SetFullScreen(true);
                break;
            case WindowState.Maximized:
                if (previous == WindowState.FullScreen && !IsSubWindow)
                    _platform.HostBridge.SetFullScreen(false);
                _platform.HostBridge.MaximizeWindow(WindowId);
                break;
            case WindowState.Minimized:
                _platform.HostBridge.MinimizeWindow(WindowId);
                break;
            case WindowState.Normal:
                if (previous == WindowState.FullScreen)
                {
                    if (!IsSubWindow)
                        _platform.HostBridge.SetFullScreen(false);
                }
                else
                {
                    _platform.HostBridge.RecoverWindow(WindowId);
                }
                break;
        }
        (Events as IWindowStateEvents)?.OnWindowStateChanged(state);
    }

    public override void RequestFrame()
    {
        if (!_disposed) _frameClock.Request();
    }

    /// <summary>ArkUI <c>XComponent.OnSurfaceCreated</c> 回调：绑定 <c>OHNativeWindow*</c> 并通知框架表面可用。</summary>
    public void NotifySurfaceCreated(IntPtr ohNativeWindow, int pixelWidth, int pixelHeight, double density)
    {
        if (_disposed) return;
        // 先更新原生窗口与表面物理像素尺寸，再触发 OnResized，确保 UIHost.OnResized 读取到精确的 Surface.Size（避免分数 DPI 往返误差）。
        _surface.AttachNativeWindow(ohNativeWindow, pixelWidth, pixelHeight);
        UpdateSizeAndDensity(pixelWidth, pixelHeight, density, raiseResize: true);
        (Events as IWindowLifecycleEvents)?.OnSurfaceRestored();
        RequestFrame();
    }

    /// <summary>ArkUI <c>XComponent.OnSurfaceChanged</c> 回调：尺寸或缩放变化（含折叠屏展开/分屏）。</summary>
    public void NotifySurfaceChanged(int pixelWidth, int pixelHeight, double density)
    {
        if (_disposed) return;
        // 先更新表面物理像素尺寸，再触发 OnResized，保证交换链尺寸与 XComponent 物理像素严格一致。
        _surface.Resize(pixelWidth, pixelHeight);
        UpdateSizeAndDensity(pixelWidth, pixelHeight, density, raiseResize: true);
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

    /// <summary>派发鼠标悬停进入/离开事件（对应 <c>OH_NativeXComponent_MouseEvent_Callback.DispatchHoverEvent</c>）。</summary>
    public void NotifyMouseHover(bool entered, float physicalX, float physicalY, long timestampNanoseconds)
    {
        if (_disposed) return;
        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, _renderScale);
        var ts = TimeSpan.FromTicks(timestampNanoseconds / 100L);
        var ev = new RawPointerEvent(
            entered ? RawPointerEventType.Enter : RawPointerEventType.Leave,
            PointerType.Mouse,
            0,
            pos,
            PointerButtons.None,
            PointerButtons.None,
            KeyModifiers.None,
            ts);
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

    /// <summary>派发原生触控板高级手势事件（2-in-1 / 平板外接触控板的捏合、旋转、多指轻扫、智能缩放）。</summary>
    public void NotifyGesture(
        RawGestureKind kind,
        RawGesturePhase phase,
        float physicalX,
        float physicalY,
        float scale,
        float deltaScale,
        float rotationDegrees,
        float deltaRotationDegrees,
        float deltaX,
        float deltaY,
        byte fingerCount,
        OhosKeyModifierFlags modifiers,
        long timestampNanoseconds)
    {
        if (_disposed) return;
        var ev = OhosInputMapping.CreateGestureEvent(
            kind, phase, physicalX, physicalY, _renderScale,
            scale, deltaScale, rotationDegrees, deltaRotationDegrees, deltaX, deltaY,
            fingerCount, modifiers, timestampNanoseconds);
        (Events as IWindowGestureEvents)?.OnGesture(in ev);
    }

    /// <summary>派发实体键盘或系统返回键事件。</summary>
    public bool NotifyKey(
        OhosKeyAction action,
        int ohosKeyCode,
        OhosKeyModifierFlags modifiers,
        bool isRepeat,
        long timestampNanoseconds,
        string? logicalKey) =>
        NotifyKey(action, ohosKeyCode, modifiers, isRepeat, timestampNanoseconds, logicalKey, capsLock: false);

    /// <summary>派发实体键盘或系统返回键事件（支持 CapsLock 状态，自动填充逻辑字符并派发可打印文本输入）。</summary>
    public bool NotifyKey(
        OhosKeyAction action,
        int ohosKeyCode,
        OhosKeyModifierFlags modifiers,
        bool isRepeat,
        long timestampNanoseconds,
        string? logicalKey = null,
        bool capsLock = false)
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
        string? text = OhosInputMapping.TryMapKeyToText(ohosKeyCode, modifiers, capsLock);
        string? resolvedLogicalKey = logicalKey
            ?? text
            ?? OhosInputMapping.TryMapKeyToText(ohosKeyCode, modifiers & OhosKeyModifierFlags.Shift, capsLock);
        var ev = new RawKeyEvent(keyType, key, mods, isRepeat, ohosKeyCode, ts, resolvedLogicalKey);
        Events?.OnKey(in ev);

        if (action == OhosKeyAction.Down && !string.IsNullOrEmpty(text))
        {
            bool hasCommandModifier = (modifiers & (OhosKeyModifierFlags.Ctrl | OhosKeyModifierFlags.Alt | OhosKeyModifierFlags.Meta)) != 0
                && (modifiers & OhosKeyModifierFlags.AltGraph) == 0;
            if (!hasCommandModifier)
                Events?.OnTextInput(text);
        }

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
        if (!IsSubWindow)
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

    /// <summary>由宿主同步系统窗口状态变化（如用户点击系统最大化/最小化/还原按钮）。</summary>
    public void NotifyWindowStateChanged(WindowState state)
    {
        if (_disposed || _windowState == state) return;
        _windowState = state;
        (Events as IWindowStateEvents)?.OnWindowStateChanged(state);
    }

    /// <summary>窗口即将关闭时由宿主调用（对应 <c>onWindowWillClose</c>）；返回 true 表示应用取消关闭，false 表示允许关闭。</summary>
    public bool NotifyCloseRequested()
    {
        if (_disposed || Events is null) return false;
        return !Events.OnCloseRequested();
    }

    /// <summary>更新系统标题栏按钮避让矩形（物理像素，自动按 <see cref="RenderScale"/> 换算为逻辑像素）。</summary>
    public void NotifyTitleButtonRectChanged(double leftPx, double topPx, double widthPx, double heightPx)
    {
        if (_disposed) return;
        double scale = OhosInputMapping.NormalizeScale(_renderScale);
        var rect = new Rect(
            (float)(leftPx / scale),
            (float)(topPx / scale),
            (float)Math.Max(0, widthPx / scale),
            (float)Math.Max(0, heightPx / scale));
        if (rect == _titleButtonRect) return;
        _titleButtonRect = rect;
        TitleButtonRectChanged?.Invoke(rect);
        var nextInsets = OhosWindowChromeLogic.ComputeTitleBarInsets(_decorations, rect, _clientSize);
        if (nextInsets != _titleBarInsets)
        {
            _titleBarInsets = nextInsets;
            (Events as IWindowLifecycleEvents)?.OnTitleBarInsetsChanged(nextInsets);
        }
    }

    /// <summary>更新窗口或嵌入 XComponent 的键盘输入焦点。</summary>
    public void NotifyFocusChanged(bool focused)
    {
        if (_disposed) return;
        Events?.OnFocusChanged(focused);
        _textInput.OnHostFocusChanged(focused);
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
        if (!IsSubWindow)
            _platform.ScreensInternal.UpdateMetricsFromWindow(w, h, newScale);
        if (_titleButtonRect.Width > 0f && _titleButtonRect.Height > 0f)
        {
            var nextInsets = OhosWindowChromeLogic.ComputeTitleBarInsets(_decorations, _titleButtonRect, _clientSize);
            if (nextInsets != _titleBarInsets)
            {
                _titleBarInsets = nextInsets;
                (Events as IWindowLifecycleEvents)?.OnTitleBarInsetsChanged(nextInsets);
            }
        }
        if (changed && raiseResize)
            Events?.OnResized(_clientSize, _renderScale);
    }

    // ---------- 跨应用拖放挂接 ----------
    OhosDragSource? _dragSource;

    /// <summary>鸿蒙跨应用拖放源（<see cref="AwAUI.Platform.DragSource"/>）。</summary>
    public DragSource DragSource => OhosDragSource;

    /// <summary>鸿蒙跨应用拖放源与入站拖放事件路由（供 NAPI / ArkTS 拖放回调驱动）。</summary>
    public OhosDragSource OhosDragSource =>
        _dragSource ?? Interlocked.CompareExchange(ref _dragSource, new OhosDragSource(this, _platform.HostBridge), null) ?? _dragSource;

    // ---------- PC / 2-in-1 原生菜单栏挂接 ----------
    OhosNativeMenuBar? _menuBar;

    /// <summary>鸿蒙 PC / 2-in-1 窗口级原生菜单栏（延迟创建，经 <c>GetFeature&lt;NativeMenuBar&gt;()</c> 获取同一实例）。</summary>
    public OhosNativeMenuBar OhosMenuBar =>
        _menuBar ?? Interlocked.CompareExchange(ref _menuBar, new OhosNativeMenuBar(WindowId, _platform.HostBridge), null) ?? _menuBar;

    internal OhosNativeMenuBar? ExistingMenuBar => Volatile.Read(ref _menuBar);
}

/// <summary>
/// HarmonyOS 图形表面：同时暴露 <see cref="IOhosWindowSurface"/>（供 <c>AwAUI.Rhi.Gles</c> 零拷贝 EGL 渲染）
/// 与 <see cref="IFramebufferSurface"/>（始终维护持久化像素影子缓冲 <c>_shadowPixels</c>，保证跨帧局部光栅化像素完整保留，
/// 解锁时按行拷贝并提交到 <c>OH_NativeWindow</c>）。
/// </summary>
internal sealed class OhosSurface : NativeSurface, IFramebufferSurface, IOhosWindowSurface, IDisposable
{
    readonly OhosWindow _window;
    readonly object _lock = new();
    IntPtr _nativeWindow;
    bool _ownsNativeReference;
    IntPtr _configuredWindow;
    int _configuredWidth;
    int _configuredHeight;
    int _pixelWidth;
    int _pixelHeight;
    SurfacePresentationRegion? _presentationRegionOverride;
    byte[]? _shadowPixels;
    int _shadowWidth;
    int _shadowHeight;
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

    public SurfacePresentationRegion? PresentationRegionOverride
    {
        get { lock (_lock) return _presentationRegionOverride; }
    }

    public bool SetPresentationRegionOverride(SurfacePresentationRegion? region)
    {
        lock (_lock)
        {
            if (_disposed || _presentationRegionOverride == region) return false;
            _presentationRegionOverride = region;
            return true;
        }
    }

    /// <summary>
    /// 鸿蒙 <c>XComponent</c> 默认以自身物理像素区域 <c>(0, 0, Width, Height)</c>（GL 左下角原点、钳制到查询得到的底层表面边界）
    /// 作为有效呈现区域：当驱动（如部分 OpenHarmony Mesa 实现）对横向窗口持续返回方形 <c>EGL_WIDTH × EGL_HEIGHT</c>（#318）时，
    /// 呈现阶段仍以窗口实际可见区域为基准对齐并裁剪；底层尺寸与窗口一致时则继续零拷贝直出 FBO 0。
    /// 宿主亦可通过 <see cref="OhosWindow.SetPresentationRegion"/> 显式覆盖有效区域与坐标原点。
    /// </summary>
    public override SurfacePresentationRegion? PresentationRegion
    {
        get
        {
            lock (_lock)
            {
                if (_presentationRegionOverride.HasValue)
                    return _presentationRegionOverride.Value;
                return _pixelWidth > 0 && _pixelHeight > 0
                    ? new SurfacePresentationRegion(new PixelRect(0, 0, _pixelWidth, _pixelHeight), SurfaceOrigin.BottomLeft, clampToSurface: true)
                    : null;
            }
        }
    }

    public override T? GetFeature<T>() where T : class => this as T;

    public void AttachNativeWindow(IntPtr nativeWindow, int pixelWidth, int pixelHeight)
    {
        bool hadDifferentWindow;
        lock (_lock)
        {
            if (_disposed) return;
            hadDifferentWindow = _nativeWindow != IntPtr.Zero && _nativeWindow != nativeWindow;
        }
        if (hadDifferentWindow)
            OnReleasing();

        lock (_lock)
        {
            if (_disposed) return;
            if (_nativeWindow == nativeWindow)
            {
                UpdateDimensionsLocked(pixelWidth, pixelHeight);
                return;
            }
            ReleaseNativeWindowLocked();
            UpdateDimensionsLocked(pixelWidth, pixelHeight);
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
            UpdateDimensionsLocked(pixelWidth, pixelHeight);
        }
    }

    public void DetachNativeWindow()
    {
        bool hadNativeWindow;
        lock (_lock) hadNativeWindow = _nativeWindow != IntPtr.Zero;
        if (hadNativeWindow)
            OnReleasing();
        lock (_lock) ReleaseNativeWindowLocked();
    }

    public unsafe ILockedFramebuffer Lock()
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(OhosSurface));
            int w = Math.Max(1, _pixelWidth);
            int h = Math.Max(1, _pixelHeight);
            int stride = checked(w * 4);
            int bytes = checked(stride * h);

            if (_shadowPixels is null || _shadowWidth != w || _shadowHeight != h || _shadowPixels.Length != bytes)
            {
                _shadowPixels = new byte[bytes];
                _shadowWidth = w;
                _shadowHeight = h;
            }

            return new ShadowLockedFramebuffer(this, _shadowPixels, w, h, stride, PixelFormat.Bgra8888);
        }
    }

    /// <summary>返回当前影子缓冲区的字节快照副本（仅用于内部校验与单元测试）。</summary>
    internal byte[]? SnapshotShadowPixels()
    {
        lock (_lock)
        {
            if (_shadowPixels is null) return null;
            var copy = new byte[_shadowPixels.Length];
            Buffer.BlockCopy(_shadowPixels, 0, copy, 0, _shadowPixels.Length);
            return copy;
        }
    }

    void UpdateDimensionsLocked(int pixelWidth, int pixelHeight)
    {
        int newW = Math.Max(1, pixelWidth);
        int newH = Math.Max(1, pixelHeight);
        if (newW != _pixelWidth || newH != _pixelHeight)
        {
            _pixelWidth = newW;
            _pixelHeight = newH;
            _shadowPixels = null;
            _shadowWidth = 0;
            _shadowHeight = 0;
        }
    }

    unsafe void CommitShadowBuffer(byte[] shadowBuffer, int width, int height, int shadowStride)
    {
        lock (_lock)
        {
            if (_disposed || _nativeWindow == IntPtr.Zero || !OhosNativeInterop.IsNativeWindowAvailable)
                return;

            bool needsConfigure = _configuredWindow != _nativeWindow || _configuredWidth != width || _configuredHeight != height;
            if (needsConfigure)
            {
                _ = OhosNativeInterop.NativeWindowHandleOptGeometry(_nativeWindow, OhosNativeInterop.SET_BUFFER_GEOMETRY, width, height);
                _ = OhosNativeInterop.NativeWindowHandleOptInt(_nativeWindow, OhosNativeInterop.SET_FORMAT, OhosNativeInterop.NATIVEBUFFER_PIXEL_FMT_BGRA_8888);
                _ = OhosNativeInterop.NativeWindowHandleOptUlong(
                    _nativeWindow,
                    OhosNativeInterop.SET_USAGE,
                    OhosNativeInterop.NATIVEBUFFER_USAGE_CPU_READ | OhosNativeInterop.NATIVEBUFFER_USAGE_CPU_WRITE | OhosNativeInterop.NATIVEBUFFER_USAGE_MEM_DMA);
                _configuredWindow = _nativeWindow;
                _configuredWidth = width;
                _configuredHeight = height;
            }

            BlitShadowToNativeWindow(_nativeWindow, shadowBuffer, width, height, shadowStride);
        }
    }

    internal const int ReleaseFenceWaitTimeoutMs = 3000;

    internal unsafe delegate int NativeRequestBufferDelegate(IntPtr window, out IntPtr buffer, out int fenceFd);
    internal unsafe delegate int NativePollFenceDelegate(ref OhosNativeInterop.OhPollFd pfd, int timeoutMs, out int errorCode);
    internal unsafe delegate int NativeCloseFdDelegate(int fd);
    internal unsafe delegate OhosNativeInterop.OhBufferHandle* NativeGetBufferHandleDelegate(IntPtr buffer);
    internal unsafe delegate IntPtr NativeMmapDelegate(IntPtr addr, nuint length, int prot, int flags, int fd, nint offset);
    internal unsafe delegate int NativeMunmapDelegate(IntPtr addr, nuint length);
    internal unsafe delegate int NativeFlushBufferDelegate(IntPtr window, IntPtr buffer, int fenceFd, OhosNativeInterop.OhRegion region);
    internal unsafe delegate int NativeAbortBufferDelegate(IntPtr window, IntPtr buffer);

    internal readonly struct NativeWindowBlitOps
    {
        public required NativeRequestBufferDelegate RequestBuffer { get; init; }
        public required NativePollFenceDelegate PollFence { get; init; }
        public required NativeCloseFdDelegate CloseFd { get; init; }
        public required NativeGetBufferHandleDelegate GetBufferHandle { get; init; }
        public required NativeMmapDelegate Mmap { get; init; }
        public required NativeMunmapDelegate Munmap { get; init; }
        public required NativeFlushBufferDelegate FlushBuffer { get; init; }
        public required NativeAbortBufferDelegate AbortBuffer { get; init; }

        public static unsafe NativeWindowBlitOps Default { get; } = new()
        {
            RequestBuffer = OhosNativeInterop.RequestBuffer,
            PollFence = PollReleaseFenceNative,
            CloseFd = OhosNativeInterop.CloseFd,
            GetBufferHandle = OhosNativeInterop.GetBufferHandleFromNative,
            Mmap = OhosNativeInterop.Mmap,
            Munmap = OhosNativeInterop.Munmap,
            FlushBuffer = OhosNativeInterop.FlushBuffer,
            AbortBuffer = OhosNativeInterop.AbortBuffer,
        };
    }

    static unsafe int PollReleaseFenceNative(ref OhosNativeInterop.OhPollFd pfd, int timeoutMs, out int errorCode)
    {
        fixed (OhosNativeInterop.OhPollFd* ptr = &pfd)
        {
            int ret = OhosNativeInterop.Poll(ptr, 1, timeoutMs);
            errorCode = ret < 0 ? Marshal.GetLastPInvokeError() : 0;
            return ret;
        }
    }

    /// <summary>
    /// 等待 OpenHarmony NativeWindow 返回的 release fence 就绪并在退出前关闭文件描述符（#298）。
    /// <paramref name="fenceFd"/> 小于 0 表示无需等待，直接返回 <c>true</c>。
    /// </summary>
    internal static bool WaitAndCloseReleaseFence(
        int fenceFd,
        NativePollFenceDelegate pollFence,
        NativeCloseFdDelegate closeFd,
        int timeoutMs = ReleaseFenceWaitTimeoutMs)
    {
        if (fenceFd < 0)
            return true;

        try
        {
            long deadline = timeoutMs >= 0 ? Environment.TickCount64 + timeoutMs : long.MaxValue;
            while (true)
            {
                int remaining = timeoutMs < 0
                    ? -1
                    : (int)Math.Max(0, deadline - Environment.TickCount64);
                var pfd = new OhosNativeInterop.OhPollFd
                {
                    Fd = fenceFd,
                    Events = OhosNativeInterop.POLLIN,
                    Revents = 0,
                };
                int ret = pollFence(ref pfd, remaining, out int err);
                if (ret > 0)
                {
                    return (pfd.Revents & OhosNativeInterop.POLLIN) != 0
                        && (pfd.Revents & (OhosNativeInterop.POLLERR | OhosNativeInterop.POLLNVAL)) == 0;
                }
                if (ret == 0)
                    return false;
                if (err != OhosNativeInterop.EINTR)
                    return false;
                if (timeoutMs >= 0 && Environment.TickCount64 >= deadline)
                    return false;
            }
        }
        finally
        {
            _ = closeFd(fenceFd);
        }
    }

    static unsafe void BlitShadowToNativeWindow(
        IntPtr window,
        byte[] shadowBuffer,
        int width,
        int height,
        int shadowStride) =>
        _ = BlitShadowToNativeWindowCore(window, shadowBuffer, width, height, shadowStride, NativeWindowBlitOps.Default);

    internal static unsafe bool BlitShadowToNativeWindowCore(
        IntPtr window,
        byte[] shadowBuffer,
        int width,
        int height,
        int shadowStride,
        in NativeWindowBlitOps ops,
        int fenceTimeoutMs = ReleaseFenceWaitTimeoutMs)
    {
        if (ops.RequestBuffer(window, out IntPtr nativeBuffer, out int fenceFd) != 0 || nativeBuffer == IntPtr.Zero)
        {
            if (fenceFd >= 0)
                _ = ops.CloseFd(fenceFd);
            return false;
        }

        if (!WaitAndCloseReleaseFence(fenceFd, ops.PollFence, ops.CloseFd, fenceTimeoutMs))
        {
            _ = ops.AbortBuffer(window, nativeBuffer);
            return false;
        }

        OhosNativeInterop.OhBufferHandle* handle = ops.GetBufferHandle(nativeBuffer);
        if (handle == null || handle->Width <= 0 || handle->Height <= 0 || handle->Stride <= 0)
        {
            _ = ops.AbortBuffer(window, nativeBuffer);
            return false;
        }

        IntPtr mapped = handle->VirAddr;
        bool needsMunmap = false;
        nuint mapSize = (nuint)Math.Max(handle->Size, handle->Stride * handle->Height);
        if (mapped == IntPtr.Zero && handle->Fd >= 0)
        {
            mapped = ops.Mmap(
                IntPtr.Zero,
                mapSize,
                OhosNativeInterop.PROT_READ | OhosNativeInterop.PROT_WRITE,
                OhosNativeInterop.MAP_SHARED,
                handle->Fd,
                0);
            if (mapped == IntPtr.Zero || mapped == new IntPtr(-1))
            {
                _ = ops.AbortBuffer(window, nativeBuffer);
                return false;
            }
            needsMunmap = true;
        }

        if (mapped == IntPtr.Zero)
        {
            _ = ops.AbortBuffer(window, nativeBuffer);
            return false;
        }

        try
        {
            int copyRows = Math.Min(height, handle->Height);
            int copyRowBytes = Math.Min(shadowStride, Math.Min(handle->Stride, handle->Width * 4));
            bool swizzleRgba = handle->Format == OhosNativeInterop.NATIVEBUFFER_PIXEL_FMT_RGBA_8888;
            fixed (byte* srcBase = shadowBuffer)
            {
                byte* dstBase = (byte*)mapped;
                for (int y = 0; y < copyRows; y++)
                {
                    byte* srcRow = srcBase + (nint)y * shadowStride;
                    byte* dstRow = dstBase + (nint)y * handle->Stride;
                    if (!swizzleRgba)
                    {
                        Buffer.MemoryCopy(srcRow, dstRow, handle->Stride, copyRowBytes);
                    }
                    else
                    {
                        uint* srcPx = (uint*)srcRow;
                        uint* dstPx = (uint*)dstRow;
                        int pixels = copyRowBytes >> 2;
                        for (int x = 0; x < pixels; x++)
                        {
                            uint bgra = srcPx[x];
                            dstPx[x] = (bgra & 0xFF00FF00u) | ((bgra & 0x00FF0000u) >> 16) | ((bgra & 0x000000FFu) << 16);
                        }
                    }
                }
            }
        }
        finally
        {
            if (needsMunmap)
                _ = ops.Munmap(mapped, mapSize);
        }

        var rect = new OhosNativeInterop.OhRegionRect
        {
            X = 0,
            Y = 0,
            W = (uint)handle->Width,
            H = (uint)handle->Height,
        };
        var region = new OhosNativeInterop.OhRegion
        {
            Rects = &rect,
            RectNumber = 1,
        };
        return ops.FlushBuffer(window, nativeBuffer, -1, region) == 0;
    }

    void ReleaseNativeWindowLocked()
    {
        if (_nativeWindow != IntPtr.Zero && _ownsNativeReference && OhosNativeInterop.IsNativeWindowAvailable)
            _ = OhosNativeInterop.NativeObjectUnreference(_nativeWindow);
        _nativeWindow = IntPtr.Zero;
        _ownsNativeReference = false;
        _configuredWindow = IntPtr.Zero;
        _configuredWidth = 0;
        _configuredHeight = 0;
    }

    public void Dispose()
    {
        bool hadNativeWindow;
        lock (_lock)
        {
            if (_disposed) return;
            hadNativeWindow = _nativeWindow != IntPtr.Zero;
        }
        if (hadNativeWindow)
            OnReleasing();
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseNativeWindowLocked();
            _shadowPixels = null;
            _shadowWidth = 0;
            _shadowHeight = 0;
        }
    }

    sealed class ShadowLockedFramebuffer : ILockedFramebuffer
    {
        readonly OhosSurface _surface;
        readonly byte[] _buffer;
        GCHandle _pin;
        bool _disposed;

        public ShadowLockedFramebuffer(
            OhosSurface surface,
            byte[] buffer,
            int width,
            int height,
            int stride,
            PixelFormat format)
        {
            _surface = surface;
            _buffer = buffer;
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
            try
            {
                _surface.CommitShadowBuffer(_buffer, Size.Width, Size.Height, RowBytes);
            }
            finally
            {
                if (_pin.IsAllocated) _pin.Free();
            }
        }
    }
}

/// <summary>
/// 鸿蒙帧钟：优先使用 API 12+ <c>OH_DisplaySoloist</c>（120Hz LTPO 动态刷新率，无帧请求时自动停止以保持 0% 空闲功耗），
/// 不可用时无缝回退到 <c>OH_NativeVSync</c>，最后回退到 <see cref="OhosHostBridge.RequestVSync"/>。
/// </summary>
internal sealed unsafe class OhosFrameClock : IDisposable
{
    static readonly byte[] s_vsyncName = System.Text.Encoding.UTF8.GetBytes("AwAUI_VSync\0");

    readonly OhosWindow _window;
    readonly OhosHostBridge _hostBridge;
    readonly Action _deliverPendingFrameAction;
    readonly object _gate = new();
    OhosFrameRateRange _expectedFrameRateRange = OhosFrameRateRange.Adaptive;
    IntPtr _displaySoloist;
    bool _displaySoloistAttempted;
    bool _displaySoloistRunning;
    IntPtr _nativeVSync;
    bool _nativeVSyncAttempted;
    GCHandle _selfHandle;
    int _pending;
    long _pendingFrameTimestampNs;
    volatile bool _disposed;

    public OhosFrameClock(OhosWindow window, OhosHostBridge hostBridge)
    {
        _window = window;
        _hostBridge = hostBridge;
        _deliverPendingFrameAction = DeliverPendingFrame;
    }

    public OhosFrameRateRange ExpectedFrameRateRange
    {
        get { lock (_gate) return _expectedFrameRateRange; }
    }

    public void SetExpectedFrameRateRange(OhosFrameRateRange range)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _expectedFrameRateRange = range;
            if (_displaySoloist != IntPtr.Zero)
                ApplyExpectedFrameRateRangeLocked();
        }
    }

    public void Request()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;

        if (!_hostBridge.PreferHostVSync)
        {
            if (TryStartDisplaySoloist())
                return;

            if (TryRequestNativeVSync())
                return;
        }

        _hostBridge.RequestVSync();
    }

    public void Cancel()
    {
        Interlocked.Exchange(ref _pending, 0);
        StopDisplaySoloistIfIdle();
    }

    public void OnVSync(long timestampNanoseconds)
    {
        if (_disposed)
        {
            StopDisplaySoloistIfIdle();
            return;
        }
        if (Interlocked.Exchange(ref _pending, 0) == 0)
        {
            StopDisplaySoloistIfIdle();
            return;
        }

        var dispatcher = _window.PlatformInternal.DispatcherInternal;
        if (dispatcher.CheckAccess())
        {
            DeliverFrame(TimeSpan.FromTicks(timestampNanoseconds / 100L));
        }
        else
        {
            Interlocked.Exchange(ref _pendingFrameTimestampNs, timestampNanoseconds);
            dispatcher.Post(_deliverPendingFrameAction);
        }
    }

    void DeliverPendingFrame()
    {
        long tsNs = Interlocked.Read(ref _pendingFrameTimestampNs);
        DeliverFrame(TimeSpan.FromTicks(tsNs / 100L));
    }

    void DeliverFrame(TimeSpan timestamp)
    {
        try
        {
            _window.DispatchFrame(timestamp);
        }
        finally
        {
            StopDisplaySoloistIfIdle();
        }
    }

    bool TryStartDisplaySoloist()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (!_displaySoloistAttempted)
            {
                _displaySoloistAttempted = true;
                if (OhosDisplaySoloistNative.IsAvailable)
                {
                    _displaySoloist = OhosDisplaySoloistNative.OH_DisplaySoloist_Create(0);
                    if (_displaySoloist != IntPtr.Zero)
                    {
                        EnsureSelfHandleLocked();
                        ApplyExpectedFrameRateRangeLocked();
                    }
                }
            }

            if (_displaySoloist == IntPtr.Zero || !_selfHandle.IsAllocated)
                return false;

            if (_displaySoloistRunning)
                return true;

            IntPtr callbackPtr = (IntPtr)(delegate* unmanaged[Cdecl]<long, long, IntPtr, void>)&OnDisplaySoloistFrame;
            int status = OhosDisplaySoloistNative.OH_DisplaySoloist_Start(
                _displaySoloist,
                callbackPtr,
                GCHandle.ToIntPtr(_selfHandle));
            if (status == 0)
            {
                _displaySoloistRunning = true;
                return true;
            }
            return false;
        }
    }

    bool TryRequestNativeVSync()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (!_nativeVSyncAttempted)
            {
                _nativeVSyncAttempted = true;
                if (OhosNativeInterop.IsNativeVSyncAvailable)
                {
                    fixed (byte* pName = s_vsyncName)
                    {
                        _nativeVSync = OhosNativeInterop.NativeVSyncCreate(pName, (uint)(s_vsyncName.Length - 1));
                    }
                    if (_nativeVSync != IntPtr.Zero)
                        EnsureSelfHandleLocked();
                }
            }

            if (_nativeVSync == IntPtr.Zero || !_selfHandle.IsAllocated)
                return false;

            int status = OhosNativeInterop.NativeVSyncRequestFrame(
                _nativeVSync,
                &OnNativeVSyncCallback,
                GCHandle.ToIntPtr(_selfHandle));
            return status == 0;
        }
    }

    void StopDisplaySoloistIfIdle()
    {
        lock (_gate)
        {
            if (_displaySoloist != IntPtr.Zero && _displaySoloistRunning && (_disposed || Volatile.Read(ref _pending) == 0))
            {
                _ = OhosDisplaySoloistNative.OH_DisplaySoloist_Stop(_displaySoloist);
                _displaySoloistRunning = false;
            }
        }
    }

    void EnsureSelfHandleLocked()
    {
        if (!_selfHandle.IsAllocated)
            _selfHandle = GCHandle.Alloc(this);
    }

    void ApplyExpectedFrameRateRangeLocked()
    {
        var nativeRange = new OhosDisplaySoloistExpectedRateRange
        {
            Min = _expectedFrameRateRange.Min,
            Max = _expectedFrameRateRange.Max,
            Expected = _expectedFrameRateRange.Expected,
        };
        _ = OhosDisplaySoloistNative.OH_DisplaySoloist_SetExpectedFrameRateRange(_displaySoloist, &nativeRange);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnDisplaySoloistFrame(long timestamp, long targetTimestamp, IntPtr data)
    {
        if (data == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(data);
        if (handle.Target is OhosFrameClock clock)
            clock.OnVSync(timestamp);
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
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Exchange(ref _pending, 0);
            if (_displaySoloist != IntPtr.Zero)
            {
                if (_displaySoloistRunning)
                {
                    _ = OhosDisplaySoloistNative.OH_DisplaySoloist_Stop(_displaySoloist);
                    _displaySoloistRunning = false;
                }
                _ = OhosDisplaySoloistNative.OH_DisplaySoloist_Destroy(_displaySoloist);
                _displaySoloist = IntPtr.Zero;
            }
            if (_nativeVSync != IntPtr.Zero)
            {
                OhosNativeInterop.NativeVSyncDestroy(_nativeVSync);
                _nativeVSync = IntPtr.Zero;
            }
            if (_selfHandle.IsAllocated)
                _selfHandle.Free();
        }
    }
}

/// <summary>
/// HarmonyOS 输入法与编辑菜单桥（<see cref="TextInputMethod"/>）：
/// 复用 <see cref="MobileTextInputEditing"/> 字素簇编辑逻辑，完整支持软键盘配置、组合输入、只读/密码保护与长按上下文菜单。
/// <para>
/// OpenHarmony NDK <c>OH_TextEditorProxy</c> 的回调运行在 IPC 工作线程而非 UI 主线程：
/// 所有编辑与动作方法在非 UI 线程调用时都会按 FIFO 顺序投递回 <see cref="OhosDispatcher"/> 主线程执行，并携带单调递增的会话代数，
/// 失焦或切换输入框后陈旧会话的在途回调会被丢弃；同步上下文查询在非 UI 线程读取主线程发布的不可变快照，避免数据竞争与 IPC↔UI 互锁。
/// </para>
/// </summary>
public sealed class OhosTextInput : TextInputMethod
{
    const int SnapshotContextWindowChars = 4096;

    sealed class ImeTextSnapshot
    {
        public static readonly ImeTextSnapshot Inactive = new(
            client: null,
            sessionId: 0,
            isEditable: false,
            isPassword: false,
            cursorIndex: -1,
            leftText: string.Empty,
            rightText: string.Empty);

        public ImeTextSnapshot(
            ITextInputClient? client,
            long sessionId,
            bool isEditable,
            bool isPassword,
            int cursorIndex,
            string leftText,
            string rightText)
        {
            Client = client;
            SessionId = sessionId;
            IsEditable = isEditable;
            IsPassword = isPassword;
            CursorIndex = cursorIndex;
            LeftText = leftText;
            RightText = rightText;
        }

        public ITextInputClient? Client { get; }
        public long SessionId { get; }
        public bool IsActive => Client is not null;
        public bool IsEditable { get; }
        public bool IsPassword { get; }
        public int CursorIndex { get; }
        public string LeftText { get; }
        public string RightText { get; }
    }

    readonly OhosWindow _window;
    readonly OhosHostBridge _hostBridge;
    readonly OhosDispatcher _dispatcher;
    Rect _cursorRect;
    bool _menuVisible;
    long _sessionId;
    ImeTextSnapshot _snapshot = ImeTextSnapshot.Inactive;

    internal OhosTextInput(OhosWindow window, OhosHostBridge hostBridge)
    {
        _window = window;
        _hostBridge = hostBridge;
        _dispatcher = window.PlatformInternal.DispatcherInternal;
    }

    public bool IsActive => _dispatcher.CheckAccess()
        ? Client is not null
        : Volatile.Read(ref _snapshot).IsActive;

    public Rect CursorRect => _cursorRect;
    public bool IsEditMenuVisible => _menuVisible;

    bool IsCurrentSession(long sessionId, ITextInputClient? expectedClient) =>
        Volatile.Read(ref _sessionId) == sessionId && ReferenceEquals(Client, expectedClient);

    void RefreshSnapshot()
    {
        long sessionId = Volatile.Read(ref _sessionId);
        var client = Client;
        if (client is null)
        {
            Volatile.Write(ref _snapshot, ImeTextSnapshot.Inactive);
            return;
        }

        var options = client.Options;
        int cursorIndex = client.Selection.Clamp(client.Length).End;
        string leftText = MobileTextInputEditing.GetTextBeforeCursor(client, SnapshotContextWindowChars);
        string rightText = MobileTextInputEditing.GetTextAfterCursor(client, SnapshotContextWindowChars);
        Volatile.Write(ref _snapshot, new ImeTextSnapshot(
            client,
            sessionId,
            isEditable: !options.IsReadOnly,
            isPassword: options.IsPassword,
            cursorIndex: cursorIndex,
            leftText: leftText,
            rightText: rightText));
    }

    bool PostIfActive(bool requireEditable, Action<OhosTextInput> uiAction)
    {
        var snap = Volatile.Read(ref _snapshot);
        if (!snap.IsActive) return false;
        if (requireEditable && !snap.IsEditable) return false;

        long sessionId = snap.SessionId;
        var expectedClient = snap.Client;
        _dispatcher.Post(() =>
        {
            if (IsCurrentSession(sessionId, expectedClient))
                uiAction(this);
        });
        return true;
    }

    System.Threading.Tasks.Task<T> RunOnUiThreadAsync<T>(Func<T> work)
    {
        if (_dispatcher.CheckAccess())
            return System.Threading.Tasks.Task.FromResult(work());

        var tcs = new System.Threading.Tasks.TaskCompletionSource<T>(
            System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Post(() =>
        {
            try { tcs.TrySetResult(work()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    static string SliceTrailingSafe(string text, int maxLength)
    {
        if (maxLength <= 0 || text.Length == 0) return string.Empty;
        if (text.Length <= maxLength) return text;
        int start = text.Length - maxLength;
        if (start < text.Length && char.IsLowSurrogate(text[start]))
            start++;
        return start >= text.Length ? string.Empty : text.Substring(start);
    }

    static string SliceLeadingSafe(string text, int maxLength)
    {
        if (maxLength <= 0 || text.Length == 0) return string.Empty;
        if (text.Length <= maxLength) return text;
        int end = maxLength;
        if (end > 0 && char.IsHighSurrogate(text[end - 1]))
            end--;
        return end <= 0 ? string.Empty : text.Substring(0, end);
    }

    protected override void OnClientChanged(ITextInputClient? oldClient, ITextInputClient? newClient)
    {
        Interlocked.Increment(ref _sessionId);
        HideContextMenu();
        RefreshSnapshot();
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
        RefreshSnapshot();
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
        RefreshSnapshot();
    }

    public override void Show()
    {
        var client = Client;
        RefreshSnapshot();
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
        Interlocked.Increment(ref _sessionId);
        HideContextMenu();
        RefreshSnapshot();
        _hostBridge.HideSoftKeyboard();
    }

    /// <summary>
    /// 宿主窗口或嵌入 <c>XComponent</c> 失去 / 重获焦点时同步系统 IME 会话：
    /// 失焦时解绑当前代理并推进会话代数（保留托管焦点元素，不清空选区）；
    /// 重新获焦时若当前焦点仍为可编辑客户端，立即重新请求宿主附着输入法，避免跨 ArkUI 原生控件切回后
    /// 原生代理仍停留在 <c>IME_ERR_DETACHED</c>。
    /// </summary>
    internal void OnHostFocusChanged(bool focused)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.Post(() => OnHostFocusChanged(focused));
            return;
        }

        if (!focused)
        {
            Interlocked.Increment(ref _sessionId);
            HideContextMenu();
            RefreshSnapshot();
            if (Client is not null)
                _hostBridge.HideSoftKeyboard();
            return;
        }

        var client = Client;
        if (client is null) return;
        var options = client.Options;
        if (options.IsReadOnly || options.InputMode == TextInputMode.None) return;
        Show();
    }

    /// <summary>提交输入法文本（对应 <c>inputMethod.on('insertText')</c>）。</summary>
    public bool CommitText(string text, int newCursorPosition = 1)
    {
        string value = text ?? string.Empty;
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: true, ime => ime.CommitTextCore(value, newCursorPosition));
        return CommitTextCore(value, newCursorPosition);
    }

    bool CommitTextCore(string value, int newCursorPosition)
    {
        var client = Client;
        if (client is null || client.Options.IsReadOnly) return false;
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
        string value = text ?? string.Empty;
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: true, ime => ime.SetComposingTextCore(value, newCursorPosition));
        return SetComposingTextCore(value, newCursorPosition);
    }

    bool SetComposingTextCore(string value, int newCursorPosition)
    {
        var client = Client;
        if (client is null || client.Options.IsReadOnly) return false;
        if (client.Options.IsPassword)
            return CommitTextCore(value, newCursorPosition);

        int relativeCaret = MobileTextInputEditing.AndroidCursorOffsetInInsertedText(value.Length, newCursorPosition);
        client.SetComposition(value, TextInputRange.Caret(relativeCaret));
        HideContextMenu();
        NotifyStateChanged();
        return true;
    }

    /// <summary>把既有范围重新标为组合输入区。</summary>
    public bool SetComposingRegion(int start, int end)
    {
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: false, ime => ime.SetComposingRegionCore(start, end));
        return SetComposingRegionCore(start, end);
    }

    bool SetComposingRegionCore(int start, int end)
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
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: false, static ime => ime.FinishComposingTextCore());
        return FinishComposingTextCore();
    }

    bool FinishComposingTextCore()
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
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: true, static ime => ime.DeleteBackwardCore());
        return DeleteBackwardCore();
    }

    bool DeleteBackwardCore()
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
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: true, static ime => ime.DeleteForwardCore());
        return DeleteForwardCore();
    }

    bool DeleteForwardCore()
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
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: true, ime => ime.DeleteSurroundingTextCore(beforeLength, afterLength));
        return DeleteSurroundingTextCore(beforeLength, afterLength);
    }

    bool DeleteSurroundingTextCore(int beforeLength, int afterLength)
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
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: false, ime => ime.SetSelectionCore(start, end));
        return SetSelectionCore(start, end);
    }

    bool SetSelectionCore(int start, int end)
    {
        var client = Client;
        if (client is null) return false;
        client.Selection = new TextInputRange(start, end).Clamp(client.Length);
        NotifyStateChanged();
        return true;
    }

    /// <summary>查询光标左侧最多 <paramref name="maxLength"/> 个 UTF-16 字符（对应 <c>OH_TextEditorProxy</c> 左文本查询）。</summary>
    public string GetLeftTextOfCursor(int maxLength)
    {
        if (maxLength <= 0) return string.Empty;
        if (!_dispatcher.CheckAccess())
        {
            var snap = Volatile.Read(ref _snapshot);
            return snap.IsActive ? SliceTrailingSafe(snap.LeftText, maxLength) : string.Empty;
        }

        var client = Client;
        if (client is null) return string.Empty;
        return MobileTextInputEditing.GetTextBeforeCursor(client, maxLength);
    }

    /// <summary>查询光标右侧最多 <paramref name="maxLength"/> 个 UTF-16 字符（对应 <c>OH_TextEditorProxy</c> 右文本查询）。</summary>
    public string GetRightTextOfCursor(int maxLength)
    {
        if (maxLength <= 0) return string.Empty;
        if (!_dispatcher.CheckAccess())
        {
            var snap = Volatile.Read(ref _snapshot);
            return snap.IsActive ? SliceLeadingSafe(snap.RightText, maxLength) : string.Empty;
        }

        var client = Client;
        if (client is null) return string.Empty;
        return MobileTextInputEditing.GetTextAfterCursor(client, maxLength);
    }

    /// <summary>查询当前光标在文档中的 UTF-16 索引；无活跃客户端时返回 -1。</summary>
    public int GetTextIndexAtCursor()
    {
        if (!_dispatcher.CheckAccess())
            return Volatile.Read(ref _snapshot).CursorIndex;

        var client = Client;
        if (client is null) return -1;
        return client.Selection.Clamp(client.Length).End;
    }

    /// <summary>
    /// 移动光标（对应 OpenHarmony <c>InputMethod_Direction</c>：1=Up, 2=Down, 3=Left, 4=Right）。
    /// 左右移动按完整字素簇步进，上下移动按行与列对齐并避免拆分代理对。
    /// </summary>
    public bool MoveCursor(int direction)
    {
        if (direction is < 1 or > 4) return false;
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: false, ime => ime.MoveCursorCore(direction));
        return MoveCursorCore(direction);
    }

    bool MoveCursorCore(int direction)
    {
        var client = Client;
        if (client is null) return false;

        int length = client.Length;
        var sel = client.Selection.Clamp(length);
        string doc = client.GetText(new TextInputRange(0, length));
        int newCaret;

        switch (direction)
        {
            case 3: // IME_DIRECTION_LEFT
                newCaret = !sel.IsEmpty
                    ? sel.Start
                    : MobileTextInputEditing.PreviousGraphemeBoundary(doc, sel.Start);
                break;

            case 4: // IME_DIRECTION_RIGHT
                newCaret = !sel.IsEmpty
                    ? sel.End
                    : MobileTextInputEditing.NextGraphemeBoundary(doc, sel.End);
                break;

            case 1: // IME_DIRECTION_UP
                newCaret = MoveCursorVertical(doc, sel.Start, up: true);
                break;

            case 2: // IME_DIRECTION_DOWN
                newCaret = MoveCursorVertical(doc, sel.End, up: false);
                break;

            default:
                return false;
        }

        client.Selection = TextInputRange.Caret(Math.Clamp(newCaret, 0, length));
        HideContextMenu();
        NotifyStateChanged();
        return true;
    }

    /// <summary>由输入法句柄设置选区范围（对应 <c>OH_TextEditorProxy_SetHandleSetSelectionFunc</c>）。</summary>
    public bool HandleSetSelection(int start, int end) => SetSelection(start, end);

    /// <summary>
    /// 执行 OpenHarmony <c>InputMethod_ExtendAction</c> 扩展编辑动作
    /// （0=SelectAll, 3=Cut, 4=Copy, 5=Paste，见 <c>inputmethod_types_capi.h</c>）。
    /// </summary>
    public bool HandleExtendAction(int action)
    {
        OhosTextMenuAction menuAction;
        switch (action)
        {
            case 0: // IME_EXTEND_ACTION_SELECT_ALL
                menuAction = OhosTextMenuAction.SelectAll;
                break;
            case 3: // IME_EXTEND_ACTION_CUT
                menuAction = OhosTextMenuAction.Cut;
                break;
            case 4: // IME_EXTEND_ACTION_COPY
                menuAction = OhosTextMenuAction.Copy;
                break;
            case 5: // IME_EXTEND_ACTION_PASTE
                menuAction = OhosTextMenuAction.Paste;
                break;
            default:
                return false;
        }

        if (!_dispatcher.CheckAccess())
        {
            var snap = Volatile.Read(ref _snapshot);
            if (!snap.IsActive) return false;
            if ((menuAction is OhosTextMenuAction.Cut or OhosTextMenuAction.Paste) && !snap.IsEditable) return false;
            if ((menuAction is OhosTextMenuAction.Cut or OhosTextMenuAction.Copy) && snap.IsPassword) return false;

            long sessionId = snap.SessionId;
            var expectedClient = snap.Client;
            _dispatcher.Post(() =>
            {
                if (!IsCurrentSession(sessionId, expectedClient)) return;
                ObserveMenuActionTask(PerformContextMenuActionCoreAsync(menuAction));
            });
            return true;
        }

        if (Client is null) return false;

        var task = PerformContextMenuActionCoreAsync(menuAction);
        if (task.IsCompletedSuccessfully)
            return task.Result;
        if (task.IsFaulted || task.IsCanceled)
            return false;

        ObserveMenuActionTask(task);
        return true;
    }

    static void ObserveMenuActionTask(System.Threading.Tasks.Task<bool> task)
    {
        if (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    static int MoveCursorVertical(string doc, int caret, bool up)
    {
        int len = doc.Length;
        int pos = Math.Clamp(caret, 0, len);
        int lineStart = pos > 0 ? doc.LastIndexOf('\n', pos - 1) + 1 : 0;
        int col = pos - lineStart;

        if (up)
        {
            if (lineStart == 0)
                return 0;

            int prevLineEnd = lineStart - 1;
            if (prevLineEnd > 0 && doc[prevLineEnd - 1] == '\r')
                prevLineEnd--;
            int prevLineStart = prevLineEnd > 0 ? doc.LastIndexOf('\n', prevLineEnd - 1) + 1 : 0;
            int target = Math.Min(prevLineStart + col, prevLineEnd);
            return SnapToGraphemeBoundary(doc, target);
        }
        else
        {
            int nextNewline = doc.IndexOf('\n', pos);
            if (nextNewline < 0)
                return len;

            int nextLineStart = nextNewline + 1;
            int nextLineEnd = doc.IndexOf('\n', nextLineStart);
            if (nextLineEnd < 0) nextLineEnd = len;
            if (nextLineEnd > nextLineStart && doc[nextLineEnd - 1] == '\r')
                nextLineEnd--;
            int target = Math.Min(nextLineStart + col, nextLineEnd);
            return SnapToGraphemeBoundary(doc, target);
        }
    }

    static int SnapToGraphemeBoundary(string doc, int index)
    {
        if (index <= 0) return 0;
        if (index >= doc.Length) return doc.Length;
        var range = MobileTextInputEditing.GraphemeRangeAt(doc, index);
        return range.Start;
    }

    /// <summary>响应软键盘功能回车键（Done/Go/Search/Send/Next/Previous/Return）。</summary>
    public bool PerformEditorAction(OhosEnterKeyType action)
    {
        if (!_dispatcher.CheckAccess())
            return PostIfActive(requireEditable: false, ime => ime.PerformEditorActionCore(action));
        return PerformEditorActionCore(action);
    }

    bool PerformEditorActionCore(OhosEnterKeyType action)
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
            return CommitTextCore("\n", 1);
        }
        DispatchSyntheticKey(PhysicalKey.Enter, KeyModifiers.None, ts);
        return true;
    }

    /// <summary>在指定锚点弹出系统浮动文本编辑菜单（剪切/复制/粘贴/全选）。</summary>
    public override void ShowContextMenu(Rect anchor)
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

    public override void HideContextMenu()
    {
        if (!_menuVisible) return;
        _menuVisible = false;
        _hostBridge.HideTextEditMenu();
    }

    /// <summary>执行文本编辑菜单动作（遵循只读与密码保护规则；异步剪贴板续体自动切回 UI 线程并校验会话代数）。</summary>
    public System.Threading.Tasks.Task<bool> PerformContextMenuActionAsync(OhosTextMenuAction action)
    {
        if (!_dispatcher.CheckAccess())
        {
            var snap = Volatile.Read(ref _snapshot);
            if (!snap.IsActive) return System.Threading.Tasks.Task.FromResult(false);
            long sessionId = snap.SessionId;
            var expectedClient = snap.Client;
            return PerformContextMenuActionFromBackgroundAsync(action, sessionId, expectedClient);
        }

        return PerformContextMenuActionCoreAsync(action);
    }

    async System.Threading.Tasks.Task<bool> PerformContextMenuActionFromBackgroundAsync(
        OhosTextMenuAction action,
        long sessionId,
        ITextInputClient? expectedClient)
    {
        var innerTask = await RunOnUiThreadAsync(() =>
            IsCurrentSession(sessionId, expectedClient)
                ? PerformContextMenuActionCoreAsync(action)
                : System.Threading.Tasks.Task.FromResult(false)).ConfigureAwait(false);
        return await innerTask.ConfigureAwait(false);
    }

    async System.Threading.Tasks.Task<bool> PerformContextMenuActionCoreAsync(OhosTextMenuAction action)
    {
        var client = Client;
        if (client is null) return false;
        long sessionId = Volatile.Read(ref _sessionId);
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
                string copyText = client.GetText(copyRange);
                HideContextMenu();
                return await clipboard.SetTextAsync(copyText).ConfigureAwait(false);

            case OhosTextMenuAction.Cut:
                if (options.IsReadOnly || options.IsPassword || clipboard is null) return false;
                var cutRange = client.Selection.Clamp(client.Length);
                if (cutRange.IsEmpty) return false;
                string cutText = client.GetText(cutRange);
                bool copied = await clipboard.SetTextAsync(cutText).ConfigureAwait(false);
                return await RunOnUiThreadAsync(() =>
                {
                    if (!IsCurrentSession(sessionId, client)) return false;
                    if (copied && !client.Options.IsReadOnly)
                    {
                        client.Selection = cutRange.Clamp(client.Length);
                        client.Commit(string.Empty);
                        NotifyStateChanged();
                    }
                    HideContextMenu();
                    return copied;
                }).ConfigureAwait(false);

            case OhosTextMenuAction.Paste:
                if (options.IsReadOnly || clipboard is null) return false;
                string? pasted = await clipboard.GetTextAsync().ConfigureAwait(false);
                if (string.IsNullOrEmpty(pasted)) return false;
                return await RunOnUiThreadAsync(() =>
                {
                    if (!IsCurrentSession(sessionId, client)) return false;
                    HideContextMenu();
                    return CommitTextCore(pasted, 1);
                }).ConfigureAwait(false);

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
