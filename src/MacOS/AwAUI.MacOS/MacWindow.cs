using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.MacOS.Accessibility;
using AwAUI.MacOS.Interop;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>窗口内容的呈现方式（见 <see cref="MacWindow.PresentationMode"/>）。</summary>
public enum MacPresentationMode
{
    /// <summary>软件呈现：框架渲染到内存帧缓冲，<c>drawRect:</c> 中经 CGImage 画到视图上。</summary>
    Framebuffer,

    /// <summary>GPU 呈现：视图上铺满一个 CAMetalLayer 子层，渲染后端直接向层的可绘制纹理渲染并呈现。</summary>
    MetalLayer,
}

/// <summary>
/// NSWindow + 自定义 NSView。表面（<see cref="Surface"/>）同时提供两种能力，呈现方式由渲染后端决定，应用不需要任何设置：
/// <list type="bullet">
/// <item>软件后端锁定 <see cref="IFramebufferSurface"/>：内存帧缓冲在 <c>drawRect:</c> 中经 CGImage 画到视图上（默认）。</item>
/// <item>GPU 后端读取 <see cref="IMetalLayerSurface.MetalLayer"/>：视图第一次被要求提供层时在自己的后备层上加一个铺满视图的 CAMetalLayer 子层，
/// 之后不再经过 <c>drawRect:</c>，帧由节拍直接驱动，后端向层的可绘制纹理渲染并呈现。
/// 层的 <c>contentsScale</c> 跟随 <c>backingScaleFactor</c>；可绘制尺寸由后端在 <see cref="IWindowEvents.OnResized"/> 之后经
/// <see cref="RenderTarget.Resize"/> 设置。拖动缩放期间层设为 <c>presentsWithTransaction</c>，每次尺寸变化同步出一帧，
/// 新内容与窗口的新尺寸在同一个 Core Animation 事务里上屏，因此不会拉伸或闪烁。
/// 不可见期间的帧可能因 <c>nextDrawable</c> 超时被丢弃；渲染目标经 <see cref="RenderTarget.LastFramePresented"/> 报告，
/// 宿主保留损伤并在下一个节拍整帧重画，窗口本身不再为此调用 <see cref="IWindowEvents.OnResized"/>。GPU 后端回退到软件（设备丢失）时再次锁定帧缓冲，视图恢复为 <c>drawRect:</c> 呈现。</item>
/// </list>
/// 不支持 CAMetalLayer 的系统上 <c>GetFeature&lt;IMetalLayerSurface&gt;()</c> 返回 null，GPU 后端因此不能为这个窗口创建渲染目标。
/// <para>
/// 帧节拍（design/18 帧调度）：<see cref="RequestFrame"/> 只登记需求并启动显示器同步的节拍源
/// （CADisplayLink，旧系统用 CVDisplayLink）；每个有需求的节拍出一帧（软件模式同步重绘视图，GPU 模式直接调用），
/// <see cref="IWindowEvents.OnFrame"/> 收到这一拍的预计呈现时间。没有需求、窗口被完全遮挡或最小化时节拍暂停，空闲应用不占 CPU。
/// </para>
/// </summary>
public sealed partial class MacWindow : WindowImpl, IWindowChrome, IWindowPresentationGate
{
    readonly MacPlatform _platform;
    IntPtr _window;
    IntPtr _view;
    IntPtr _delegate;
    readonly MacSurface _surface;
    static IntPtr s_colorSpace;

    MacFrameClock? _clock;
    MacFrameClockStartup _clockStartup;
    MacStartupPresentation _startupPresentation;

    // 无障碍桥：第一次读取 Accessibility 时创建；窗口关闭时释放（design/10）。
    MacAccessibilityBridge? _accessibility;
    bool _accessibilityCreated;
    MacNativeViewHostManager? _nativeViewHost;

    Size _lastSize;
    /// <summary>交互式缩放开始时的客户区尺寸；结束时对比以判定用户是否真的调整了大小。</summary>
    Size? _sizeAtLiveResizeStart;
    double _lastScale;
    bool _inFrame;          // 正在调用 OnFrame
    bool _inDrawRect;       // 正在 drawRect: 中（软件模式；之后会把帧缓冲画到视图上）
    bool _closed;

    // 窗口模型（只在主线程上读取 AppKit；其他线程读到的是缓存）
    Point _lastPosition;
    WindowState _lastState;
    WindowState _pendingState;   // 显示后要应用的状态（全屏等需要窗口已上屏）
    bool _topmost;
    volatile bool _excludeFromCapture;
    bool _active;
    bool _transparentBackground;
    readonly WindowDecorations _decorations;
    WindowBackdrop _backdrop;
    WindowCornerPreference _cornerPreference;
    WindowTheme _theme;
    Color? _titleBarColor;
    IntPtr _visualEffectView;
    IntPtr _glassEffectView;
    Thickness _lastTitleBarInsets;
    bool _suppressNextLeftMouseUp;

    // 呈现方式（只在主线程上访问）
    MacPresentationMode _mode;
    IntPtr _metalLayer;     // GPU 模式下铺满视图的 CAMetalLayer 子层（+1 引用）
    bool _metalHasFrame;    // GPU 模式下是否已经出过一帧
    bool _liveResize;       // 正在拖动缩放
    bool _framePosted;      // 没有节拍源时，已投递一次出帧

    // 帧调度状态（全部只在主线程上访问）
    bool _frameRequested;   // 框架请求了下一帧
    bool _occluded;         // 窗口不可见（被完全遮挡 / 最小化 / 未显示）
    bool _tickDraw;         // 当前 drawRect: 由节拍驱动
    bool _inClockPresent;   // 节拍回调中正在同步出帧并紧接着 displayRect:
    bool _drawnInTick;      // 节拍内的 display 确实调用了 drawRect:
    double _tickTarget;     // 当前节拍的预计呈现时间（相对平台时间原点，秒）
    double _lastFrameTime = double.NegativeInfinity;
    double _refreshInterval;
    long _tickCount, _frameCount;
    PointerButtons _buttons;
    ulong _lastModifierFlags;  // 上一次 flagsChanged: 的修饰键位（用于判断按下 / 松开）
    bool _capsLockDown;        // CapsLock 的两次 flagsChanged: 交替为按下 / 松开
    Point _lastPointer;
    KeyModifiers _lastPointerModifiers;
    TimeSpan _lastPointerTime;

    // 手写笔状态：buttonMask 是权威来源（笔尖 / 两个桶键可以组合），相邻事件比较出变化的按钮。
    PointerButtons _penButtons;
    long _penPointerId = MacPointerInput.TabletPointerId(0);
    bool _penInProximity;
    // 直接触摸（触摸屏 / 支持 direct touch 的设备）的活动指针；触控板 indirect touch 不映射成屏幕触摸。
    readonly HashSet<long> _activeTouchPointers = new();
    readonly MacGestureTracker _gestureTracker = new();
    MacWindow? _ownerWindow;
    bool _attachedToOwner;
    bool _isModal;
    bool _ownerDisabled;
    int _modalBlockCount;
    long _attentionRequestId;
    readonly bool _canActivate;
    readonly bool _showActivated;

    internal MacWindow(MacPlatform platform, WindowOptions options)
    {
        _platform = platform;
        _canActivate = options.CanActivate;
        _showActivated = options.ShowActivated && options.CanActivate;
        var pool = objc_autoreleasePoolPush();
        // Titled | Closable | Miniaturizable | Resizable；无边框时去掉标题栏与关闭按钮，保留最小化与缩放。
        // 无边框窗口默认不能成为 key window，所以用 AwAUIWindow（canBecomeKeyWindow / canBecomeMainWindow 为 YES）。
        // CanActivate = false 时使用 AwAUINonActivatingPanel + NSWindowStyleMaskNonactivatingPanel（1 << 7）。
        _decorations = options.Decorations;
        bool borderless = options.Decorations == WindowDecorations.None;
        bool extendedClientArea = options.Decorations == WindowDecorations.ExtendClientArea;
        ulong style = MacWindowChromeLogic.ComputeStyleMask(options.Decorations, options.Resizable, _canActivate);
        var rect = new NSRect(0, 0, options.Size.Width, options.Size.Height);
        var windowClass = Class(!_canActivate ? "AwAUINonActivatingPanel" : borderless ? "AwAUIWindow" : "NSWindow");
        _window = Send(Send(windowClass, Sel("alloc")), Sel("initWithContentRect:styleMask:backing:defer:"), rect, style, 2UL, (byte)0);
        SendBool(_window, Sel("setReleasedWhenClosed:"), 0);
        if (!_canActivate) SendBool(_window, Sel("setHidesOnDeactivate:"), 0);
        if (extendedClientArea)
        {
            SendBool(_window, Sel("setTitlebarAppearsTransparent:"), 1);
            SendVoidLong(_window, Sel("setTitleVisibility:"), MacWindowChromeLogic.TitleHidden);
            var sepSel = Sel("setTitlebarSeparatorStyle:");
            if (SendByte(_window, Sel("respondsToSelector:"), sepSel) != 0)
                SendVoidLong(_window, sepSel, MacWindowChromeLogic.ResolveTitlebarSeparatorStyle(_decorations));
        }
        SetTitle(options.Title);

        _view = Send(Send(Class("AwAUIView"), Sel("alloc")), Sel("initWithFrame:"), rect);
        Send(_window, Sel("setContentView:"), _view);
        SendBool(_window, Sel("setAcceptsMouseMovedEvents:"), 1);
        Send(_window, Sel("makeFirstResponder:"), _view);
        ConfigureTouchInput();

        // 跟踪区域：鼠标进入/离开/移动（InVisibleRect 让它随视图大小自动更新）
        const ulong trackingOptions = 0x01 | 0x02 | 0x80 | 0x200;
        var tracking = Send(Send(Class("NSTrackingArea"), Sel("alloc")), Sel("initWithRect:options:owner:userInfo:"),
            new NSRect(0, 0, 0, 0), trackingOptions, _view, IntPtr.Zero);
        Send(_view, Sel("addTrackingArea:"), tracking);
        Release(tracking);

        _delegate = Send(Send(Class("AwAUIWindowDelegate"), Sel("alloc")), Sel("init"));
        Send(_window, Sel("setDelegate:"), _delegate);
        ApplyStartupOptions(options);
        RegisterDragTypes();

        _platform.Register(_window, this);
        _platform.Register(_view, this);
        _platform.Register(_delegate, this);
        _surface = new MacSurface(this);
        _lastSize = ClientSize;
        _lastScale = RenderScale;
        objc_autoreleasePoolPop(pool);
    }

    public override NativeSurface Surface => _surface;

    public override Size ClientSize
    {
        get
        {
            if (_closed || _view == IntPtr.Zero) return _lastSize;
            var b = SendRect(_view, Sel("bounds"));
            return new Size((float)b.Size.Width, (float)b.Size.Height);
        }
    }

    public override double RenderScale =>
        _closed || _window == IntPtr.Zero ? (_lastScale > 0 ? _lastScale : 1.0) : SendDouble(_window, Sel("backingScaleFactor"));

    /// <summary>
    /// 程序性设置客户区（内容视图）尺寸（SizeToContent 等）。尺寸变化在下一帧节拍检测并经 OnResized 上报；
    /// 同时 windowDidResize: 走正常的几何更新路径。
    /// </summary>
    public override void SetClientSize(Size size)
    {
        if (_closed || _window == IntPtr.Zero) return;
        Send(_window, Sel("setContentSize:"), new NSSize(size.Width, size.Height));
    }

    public override T? GetFeature<T>() where T : class
    {
        var feature = base.GetFeature<T>();
        if (feature is not null) return feature;
        if (typeof(T) == typeof(DragSource)) return (_dragSource ??= new MacDragSource(this)) as T;
        if (typeof(T) == typeof(NativeViewHostManager)) return (_nativeViewHost ??= new MacNativeViewHostManager(this)) as T;
        return _platform.ReducedMotionPreference as T ?? _platform.AppearancePreference as T;
    }

    /// <summary>NSWindow 指针（同后端的窗口之间建立所有者关系或原生子视图聚焦时使用）。</summary>
    public IntPtr WindowHandle => _window;

    internal bool CanActivateWindow => _canActivate;

    /// <inheritdoc />
    public override PlatformHandle? TryGetPlatformHandle() =>
        !_closed && _window != IntPtr.Zero ? new PlatformHandle(_window, "NSWindow") : null;

    /// <summary>
    /// 跟随系统设置「显示滚动条」：[NSScroller preferredScrollerStyle] 为 NSScrollerStyleOverlay（1）时用覆盖式，Legacy（0，接有鼠标或设为「始终」）时用经典式。
    /// </summary>
    public override ScrollbarStyle PreferredScrollbarStyle =>
        SendULong(Class("NSScroller"), Sel("preferredScrollerStyle")) == 0 ? ScrollbarStyle.Classic : ScrollbarStyle.Overlay;

    /// <summary>macOS 触控板支持带相位的越界橡皮筋回弹。</summary>
    public override bool SupportsTrackpadBounce => true;
    public override ScrollEdgeEffect PreferredScrollEdgeEffect => ScrollEdgeEffect.Elastic;

    /// <summary>
    /// 平台无障碍桥（design/10）：第一次读取时惰性创建 NSAccessibility 桥并给内容视图补上
    /// <c>accessibilityChildren</c> / <c>accessibilityFocusedUIElement</c>。类注册失败或
    /// <c>AWAUI_MAC_A11Y=0</c> 时返回 null，宿主因此不创建语义树。
    /// </summary>
    public override AccessibilityBridge? Accessibility
    {
        get
        {
            if (_accessibilityCreated) return _accessibility;
            _accessibilityCreated = true;
            if (_closed) return null;
            _accessibility = MacAccessibilityBridge.TryCreate(_view, _window);
            return _accessibility;
        }
    }

    // ---------------------------------------------------------------- 窗口几何与状态

    /// <summary>平台服务（与 <see cref="MacPlatform"/> 相同）。</summary>
    public override Screens? Screens => _platform.Screens;

    /// <inheritdoc cref="WindowImpl.StorageProvider"/>
    public override StorageProvider? StorageProvider => _platform.StorageProvider;

    /// <inheritdoc cref="WindowImpl.Launcher"/>
    public override Launcher? Launcher => _platform.Launcher;

    /// <inheritdoc cref="WindowImpl.Notifications"/>
    public override NotificationService? Notifications => _platform.Notifications;

    /// <summary>桌面窗口没有刘海 / 软键盘安全区。</summary>
    public override Thickness SafeAreaInsets => Thickness.Zero;

    public override bool UsesClientSideDecorations => _decorations != WindowDecorations.System;

    public override WindowBackdrop Backdrop => _backdrop;

    public override bool SetBackdrop(WindowBackdrop backdrop)
    {
        if (_closed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetBackdrop(backdrop));
            return true;
        }
        return ApplyBackdrop(backdrop);
    }

    public override WindowCornerPreference CornerPreference => _cornerPreference;

    public override bool SetCornerPreference(WindowCornerPreference preference)
    {
        if (_closed) return false;
        if (!MacWindowChromeLogic.SupportsCornerPreference(_decorations, _glassEffectView != IntPtr.Zero)
            && preference != WindowCornerPreference.Default)
            return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetCornerPreference(preference));
            return true;
        }
        return ApplyCornerPreference(preference);
    }

    public override WindowTheme Theme => _theme;

    public override bool SetTheme(WindowTheme theme)
    {
        if (_closed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetTheme(theme));
            return true;
        }
        return ApplyTheme(theme);
    }

    public override Color? TitleBarColor => _titleBarColor;

    public override bool SetTitleBarColor(Color? color)
    {
        if (_closed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetTitleBarColor(color));
            return true;
        }
        return ApplyTitleBarColor(color);
    }

    public override Thickness TitleBarInsets
    {
        get
        {
            if (_closed || _decorations != WindowDecorations.ExtendClientArea) return Thickness.Zero;
            if (!_platform.Dispatcher.CheckAccess()) return _lastTitleBarInsets;
            _lastTitleBarInsets = ReadTitleBarInsets();
            return _lastTitleBarInsets;
        }
    }

    Thickness ReadTitleBarInsets()
    {
        bool fullScreen = (SendULong(_window, Sel("styleMask")) & FullScreenStyleMask) != 0;
        if (fullScreen) return Thickness.Zero;
        var frame = SendRect(_window, Sel("frame"));
        var contentLayout = SendRect(_window, Sel("contentLayoutRect"));
        double zoomMaxX = 0;
        var zoomButton = Send(_window, Sel("standardWindowButton:"), MacWindowChromeLogic.StandardButtonZoom);
        if (zoomButton != IntPtr.Zero)
        {
            var btnFrame = SendRect(zoomButton, Sel("frame"));
            zoomMaxX = btnFrame.Origin.X + btnFrame.Size.Width;
        }
        return MacWindowChromeLogic.ComputeTitleBarInsets(
            _decorations,
            fullScreen,
            frame.Size.Height,
            contentLayout.Size.Height,
            zoomMaxX);
    }

    void NotifyTitleBarInsetsIfNeeded()
    {
        if (_closed || _decorations != WindowDecorations.ExtendClientArea) return;
        var updated = ReadTitleBarInsets();
        if (updated == _lastTitleBarInsets) return;
        _lastTitleBarInsets = updated;
        (Events as IWindowLifecycleEvents)?.OnTitleBarInsetsChanged(updated);
    }

    void ExecuteCaptionDoubleClick()
    {
        var defaults = Send(Class("NSUserDefaults"), Sel("standardUserDefaults"));
        string? pref = null;
        if (defaults != IntPtr.Zero)
        {
            var key = NewString("AppleActionOnDoubleClick");
            try
            {
                pref = GetString(Send(defaults, Sel("stringForKey:"), key));
            }
            finally
            {
                Release(key);
            }
        }
        switch (MacWindowChromeLogic.ResolveDoubleClickAction(pref))
        {
            case MacTitleBarDoubleClickAction.Minimize:
                Minimize();
                break;
            case MacTitleBarDoubleClickAction.Maximize:
                ToggleMaximize();
                break;
        }
    }

    /// <summary>窗口左上角（屏幕逻辑像素，主显示器左上为原点）。AppKit 只能在主线程读取，其他线程返回缓存。</summary>
    public override Point Position
    {
        get
        {
            if (_closed || !_platform.Dispatcher.CheckAccess()) return _lastPosition;
            _lastPosition = ReadPosition();
            return _lastPosition;
        }
    }

    public override void SetPosition(Point position) =>
        RunOnMain(() =>
        {
            ApplyPosition(position);
            _lastPosition = position;
        });

    /// <summary>当前状态：最小化优先，其次是全屏与缩放（最大化）。</summary>
    public override WindowState WindowState
    {
        get
        {
            if (_closed || !_platform.Dispatcher.CheckAccess()) return _lastState;
            _lastState = ReadState();
            return _lastState;
        }
    }

    public override void SetWindowState(WindowState state) => RunOnMain(() => SetWindowStateCore(state));

    public override bool Topmost
    {
        get => _topmost;
        set
        {
            if (_topmost == value) return;
            _topmost = value;
            RunOnMain(() => Send(_window, Sel("setLevel:"), (long)(value ? FloatingWindowLevel : NormalWindowLevel)));
        }
    }

    public override bool ExcludeFromCapture => _excludeFromCapture;

    public override bool SetExcludeFromCapture(bool exclude)
    {
        if (_closed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetExcludeFromCapture(exclude));
            return true;
        }
        return ApplyExcludeFromCapture(exclude);
    }

    bool ApplyExcludeFromCapture(bool exclude)
    {
        if (_closed) return false;
        if (_excludeFromCapture == exclude) return true;
        _excludeFromCapture = exclude;
        SendVoidULong(_window, Sel("setSharingType:"), MacWindowChromeLogic.ResolveSharingType(exclude));
        return true;
    }

    public override bool IsActive
    {
        get
        {
            if (_closed) return false;
            return _platform.Dispatcher.CheckAccess() ? SendByte(_window, Sel("isKeyWindow")) != 0 : _active;
        }
    }

    public override void Activate()
    {
        if (!_canActivate) return;
        RunOnMain(() =>
        {
            SendBool(_platform.Application, Sel("activateIgnoringOtherApps:"), 1);
            Send(_window, Sel("makeKeyAndOrderFront:"), IntPtr.Zero);
        });
    }

    const long NormalWindowLevel = 0;      // NSNormalWindowLevel
    const long FloatingWindowLevel = 3;    // NSFloatingWindowLevel
    const ulong NonactivatingPanelStyleMask = 1UL << 7; // NSWindowStyleMaskNonactivatingPanel
    const ulong FullScreenStyleMask = 1UL << 14; // NSWindowStyleMaskFullScreen

    /// <summary>应用前后台状态变化（NSApplicationDidBecomeActive / DidResignActive）：通知生命周期监听者。</summary>
    internal void NotifyApplicationActive(bool active)
    {
        if (_closed) return;
        _active = active && SendByte(_window, Sel("isKeyWindow")) != 0;
        if (Events is IWindowLifecycleEvents lifecycle)
        {
            lifecycle.OnActivated(active);
            lifecycle.OnLifecycle(active ? AppLifecycle.Active : AppLifecycle.Inactive);
        }
    }

    /// <summary>创建时应用 <see cref="WindowOptions"/>：位置 / 启动位置、所有者 / 模态、最小最大尺寸、置顶、程序坞、图标与初始状态。</summary>
    void ApplyStartupOptions(WindowOptions options)
    {
        if (options.MinWidth.HasValue || options.MinHeight.HasValue)
            Send(_window, Sel("setContentMinSize:"), new NSSize(options.MinWidth ?? 0, options.MinHeight ?? 0));
        if (options.MaxWidth.HasValue || options.MaxHeight.HasValue)
            Send(_window, Sel("setContentMaxSize:"),
                new NSSize(options.MaxWidth ?? double.MaxValue, options.MaxHeight ?? double.MaxValue));

        // 所有者必须是同一个后端创建的窗口；其他情况忽略（契约允许忽略）
        var owner = options.Owner as MacWindow;
        if (owner is not null && owner._closed) owner = null;

        if (options.StartupLocation == WindowStartupLocation.Manual && options.Position is { } position)
        {
            ApplyPosition(position);
            _lastPosition = position;
        }
        else if (options.StartupLocation == WindowStartupLocation.CenterOwner && owner is not null)
        {
            CenterOverOwner(owner);
            _lastPosition = ReadPosition();
        }
        else
        {
            // CenterScreen / CenterOwner（没有所有者概念）与未给位置的 Manual：平台决定，沿用 AppKit 的居中
            Send(_window, Sel("center"));
            _lastPosition = ReadPosition();
        }

        if (owner is not null)
        {
            _ownerWindow = owner;
            _isModal = options.IsModal;
            // 推迟到 Show() 再调用 [owner addChildWindow:child ordered:NSWindowAbove]，
            // 避免构造期（首帧尚未挂载渲染）就被 AppKit 立即上屏出现空白闪烁。
        }

        _transparentBackground = options.TransparentBackground;
        if (_transparentBackground) ApplyTransparentBackground();
        if (options.Theme != WindowTheme.System) ApplyTheme(options.Theme);
        if (options.TitleBarColor is { } titleBarColor) ApplyTitleBarColor(titleBarColor);
        if (options.Backdrop != WindowBackdrop.None) ApplyBackdrop(options.Backdrop);
        if (options.CornerPreference != WindowCornerPreference.Default) ApplyCornerPreference(options.CornerPreference);

        if (options.Topmost)
        {
            _topmost = true;
            Send(_window, Sel("setLevel:"), FloatingWindowLevel);
        }
        if (options.ExcludeFromCapture) ApplyExcludeFromCapture(true);
        if (!options.ShowInTaskbar)
        {
            // macOS 没有逐窗口的任务栏：近似为不进入「窗口」菜单（程序坞图标仍属于整个应用）
            SendBool(_window, Sel("setExcludedFromWindowsMenu:"), 1);
        }
        if (options.Icon is { } icon) ApplyIcon(icon);

        _lastState = ReadState();
        _pendingState = options.State;
        if (_decorations == WindowDecorations.ExtendClientArea)
            _lastTitleBarInsets = ReadTitleBarInsets();
    }

    /// <summary>把窗口居中到所有者 frame 的中心（两者都在 Cocoa 屏幕坐标里）。</summary>
    void CenterOverOwner(MacWindow owner)
    {
        var ownerFrame = SendRect(owner.WindowHandle, Sel("frame"));
        var frame = SendRect(_window, Sel("frame"));
        double x = ownerFrame.Origin.X + (ownerFrame.Size.Width - frame.Size.Width) / 2;
        double y = ownerFrame.Origin.Y + (ownerFrame.Size.Height - frame.Size.Height) / 2;
        Send(_window, Sel("setFrameOrigin:"), new NSPoint(x, y));
    }

    /// <summary>逐像素透明背景：窗口不透明性为 NO、背景色清空，内容视图的层也不标记为不透明。</summary>
    void ApplyTransparentBackground()
    {
        SendBool(_window, Sel("setOpaque:"), 0);
        Send(_window, Sel("setBackgroundColor:"), Send(Class("NSColor"), Sel("clearColor")));
        SendBool(_view, Sel("setWantsLayer:"), 1);
        var layer = Send(_view, Sel("layer"));
        if (layer != IntPtr.Zero) SendBool(layer, Sel("setOpaque:"), 0);
        if (_metalLayer != IntPtr.Zero) SendBool(_metalLayer, Sel("setOpaque:"), 0);
    }

    bool RequiresNonOpaqueSurface => _transparentBackground || _backdrop != WindowBackdrop.None;

    bool ApplyTheme(WindowTheme theme)
    {
        if (_closed) return false;
        string? appearanceName = MacWindowChromeLogic.ResolveAppearanceName(theme);
        if (appearanceName is null)
        {
            Send(_window, Sel("setAppearance:"), IntPtr.Zero);
            _theme = WindowTheme.System;
            return true;
        }
        var cls = TryClass("NSAppearance");
        if (cls == IntPtr.Zero) return false;
        var pool = objc_autoreleasePoolPush();
        var nsName = NewString(appearanceName);
        try
        {
            var appearance = Send(cls, Sel("appearanceNamed:"), nsName);
            if (appearance == IntPtr.Zero) return false;
            Send(_window, Sel("setAppearance:"), appearance);
            _theme = theme;
            return true;
        }
        finally
        {
            Release(nsName);
            objc_autoreleasePoolPop(pool);
        }
    }

    bool ApplyTitleBarColor(Color? color)
    {
        if (_closed) return false;
        _titleBarColor = color;
        if (RequiresNonOpaqueSurface) return true;
        var pool = objc_autoreleasePoolPush();
        try
        {
            var nsColorClass = Class("NSColor");
            IntPtr nsColor = color is { } c
                ? SendRGBA(nsColorClass, Sel("colorWithSRGBRed:green:blue:alpha:"), c.R, c.G, c.B, 1.0)
                : Send(nsColorClass, Sel("windowBackgroundColor"));
            if (nsColor != IntPtr.Zero)
                Send(_window, Sel("setBackgroundColor:"), nsColor);
            return true;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    bool ApplyCornerPreference(WindowCornerPreference preference)
    {
        if (_closed) return false;
        if (!MacWindowChromeLogic.SupportsCornerPreference(_decorations, _glassEffectView != IntPtr.Zero))
        {
            if (preference != WindowCornerPreference.Default)
                return false;
            _cornerPreference = WindowCornerPreference.Default;
            return true;
        }
        _cornerPreference = preference;
        if (_glassEffectView != IntPtr.Zero)
        {
            double radius = MacWindowChromeLogic.ResolveCornerRadius(preference, forLiquidGlass: true);
            var sel = Sel("setCornerRadius:");
            if (radius >= 0 && SendByte(_glassEffectView, Sel("respondsToSelector:"), sel) != 0)
                SendDoubleArg(_glassEffectView, sel, radius);
            return true;
        }

        double cornerRadius = MacWindowChromeLogic.ResolveCornerRadius(preference, forLiquidGlass: false);
        var hostView = Send(_window, Sel("contentView"));
        if (hostView != IntPtr.Zero)
        {
            SendBool(hostView, Sel("setWantsLayer:"), 1);
            var layer = Send(hostView, Sel("layer"));
            if (layer != IntPtr.Zero)
            {
                double effective = cornerRadius >= 0 ? cornerRadius : 0.0;
                SendDoubleArg(layer, Sel("setCornerRadius:"), effective);
                SendBool(layer, Sel("setMasksToBounds:"), effective > 0 ? (byte)1 : (byte)0);
            }
            Send(_window, Sel("invalidateShadow"));
        }
        return true;
    }

    void DetachBackdropHostViews()
    {
        if (_visualEffectView == IntPtr.Zero && _glassEffectView == IntPtr.Zero) return;
        var pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr currentHost = _glassEffectView != IntPtr.Zero ? _glassEffectView : _visualEffectView;
            var bounds = SendRect(currentHost, Sel("bounds"));
            Retain(_view);
            if (_glassEffectView != IntPtr.Zero)
            {
                var contentSel = Sel("setContentView:");
                if (SendByte(_glassEffectView, Sel("respondsToSelector:"), contentSel) != 0)
                    Send(_glassEffectView, contentSel, IntPtr.Zero);
            }
            Send(_view, Sel("removeFromSuperview"));
            Send(_view, Sel("setFrame:"), bounds);
            Send(_window, Sel("setContentView:"), _view);
            Release(_view);
            Send(_window, Sel("makeFirstResponder:"), _view);
            if (_visualEffectView != IntPtr.Zero) { Release(_visualEffectView); _visualEffectView = IntPtr.Zero; }
            if (_glassEffectView != IntPtr.Zero) { Release(_glassEffectView); _glassEffectView = IntPtr.Zero; }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// 启用或切换 macOS 原生背景材质（macOS 26 Tahoe <c>NSGlassEffectView</c> 液态玻璃，或 <c>NSVisualEffectView</c> 毛玻璃）：
    /// 切回 <see cref="WindowBackdrop.None"/> 时恢复 <c>AwAUIView</c> 为直接 contentView 并还原不透明背景色。
    /// </summary>
    bool ApplyBackdrop(WindowBackdrop backdrop)
    {
        if (_closed) return false;
        var glassClass = TryClass("NSGlassEffectView");
        var kind = MacWindowChromeLogic.ResolveBackdropKind(backdrop, supportsLiquidGlass: glassClass != IntPtr.Zero);
        if (kind == MacBackdropKind.None)
        {
            _backdrop = WindowBackdrop.None;
            DetachBackdropHostViews();
            if (!_transparentBackground)
            {
                SendBool(_window, Sel("setOpaque:"), 1);
                var layer = Send(_view, Sel("layer"));
                if (layer != IntPtr.Zero) SendBool(layer, Sel("setOpaque:"), 1);
                if (_metalLayer != IntPtr.Zero) SendBool(_metalLayer, Sel("setOpaque:"), 1);
                ApplyTitleBarColor(_titleBarColor);
            }
            if (_decorations == WindowDecorations.None && _cornerPreference != WindowCornerPreference.Default)
                ApplyCornerPreference(_cornerPreference);
            return true;
        }

        if (kind == MacBackdropKind.LiquidGlass && glassClass != IntPtr.Zero)
        {
            var p = objc_autoreleasePoolPush();
            try
            {
                if (_glassEffectView == IntPtr.Zero)
                {
                    var bounds = _visualEffectView != IntPtr.Zero
                        ? SendRect(_visualEffectView, Sel("bounds"))
                        : SendRect(_view, Sel("bounds"));
                    var glassView = Send(Send(glassClass, Sel("alloc")), Sel("initWithFrame:"), bounds);
                    if (glassView == IntPtr.Zero) return false;
                    SendVoidULong(glassView, Sel("setAutoresizingMask:"), MacWindowChromeLogic.AutoresizingWidthAndHeight);
                    var styleSel = Sel("setStyle:");
                    if (SendByte(glassView, Sel("respondsToSelector:"), styleSel) != 0)
                        SendVoidLong(glassView, styleSel, MacWindowChromeLogic.GlassEffectStyleRegular);
                    double radius = MacWindowChromeLogic.ResolveCornerRadius(_cornerPreference, forLiquidGlass: true);
                    var cornerSel = Sel("setCornerRadius:");
                    if (radius >= 0 && SendByte(glassView, Sel("respondsToSelector:"), cornerSel) != 0)
                        SendDoubleArg(glassView, cornerSel, radius);

                    if (_visualEffectView != IntPtr.Zero) DetachBackdropHostViews();

                    _backdrop = backdrop;
                    ApplyTransparentBackground();
                    Retain(_view);
                    Send(_view, Sel("removeFromSuperview"));
                    Send(_window, Sel("setContentView:"), glassView);
                    Send(_view, Sel("setFrame:"), bounds);
                    SendVoidULong(_view, Sel("setAutoresizingMask:"), MacWindowChromeLogic.AutoresizingWidthAndHeight);
                    var contentSel = Sel("setContentView:");
                    if (SendByte(glassView, Sel("respondsToSelector:"), contentSel) != 0)
                        Send(glassView, contentSel, _view);
                    else
                        Send(glassView, Sel("addSubview:"), _view);
                    Release(_view);
                    Send(_window, Sel("makeFirstResponder:"), _view);
                    _glassEffectView = glassView;
                }
                else
                {
                    _backdrop = backdrop;
                    ApplyTransparentBackground();
                }
            }
            finally
            {
                objc_autoreleasePoolPop(p);
            }
            return true;
        }

        long material = MacWindowChromeLogic.ResolveVisualEffectMaterial(backdrop);
        var effectClass = TryClass("NSVisualEffectView");
        if (material < 0 || effectClass == IntPtr.Zero) return false;

        var pool = objc_autoreleasePoolPush();
        try
        {
            if (_visualEffectView == IntPtr.Zero)
            {
                var bounds = _glassEffectView != IntPtr.Zero
                    ? SendRect(_glassEffectView, Sel("bounds"))
                    : SendRect(_view, Sel("bounds"));
                var effectView = Send(Send(effectClass, Sel("alloc")), Sel("initWithFrame:"), bounds);
                if (effectView == IntPtr.Zero) return false;
                SendVoidULong(effectView, Sel("setAutoresizingMask:"), MacWindowChromeLogic.AutoresizingWidthAndHeight);
                SendVoidLong(effectView, Sel("setBlendingMode:"), MacWindowChromeLogic.BlendingModeBehindWindow);
                SendVoidLong(effectView, Sel("setState:"), MacWindowChromeLogic.StateFollowsWindowActiveState);
                SendVoidLong(effectView, Sel("setMaterial:"), material);

                if (_glassEffectView != IntPtr.Zero) DetachBackdropHostViews();

                _backdrop = backdrop;
                ApplyTransparentBackground();
                Retain(_view);
                Send(_view, Sel("removeFromSuperview"));
                Send(_window, Sel("setContentView:"), effectView);
                Send(_view, Sel("setFrame:"), bounds);
                SendVoidULong(_view, Sel("setAutoresizingMask:"), MacWindowChromeLogic.AutoresizingWidthAndHeight);
                Send(effectView, Sel("addSubview:"), _view);
                Release(_view);
                Send(_window, Sel("makeFirstResponder:"), _view);
                _visualEffectView = effectView;
                if (_decorations == WindowDecorations.None && _cornerPreference != WindowCornerPreference.Default)
                    ApplyCornerPreference(_cornerPreference);
            }
            else
            {
                _backdrop = backdrop;
                ApplyTransparentBackground();
                SendVoidLong(_visualEffectView, Sel("setMaterial:"), material);
            }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
        return true;
    }

    void ApplyIcon(Bitmap icon)
    {
        var image = MacImages.CreateNSImage(icon);
        if (image == IntPtr.Zero) return;
        try
        {
            Send(_window, Sel("setMiniwindowImage:"), image);
            Send(_platform.Application, Sel("setApplicationIconImage:"), image);
        }
        finally
        {
            Release(image);
        }
    }

    Point ReadPosition()
    {
        var frame = SendRect(_window, Sel("frame"));
        return MacScreenMath.PositionFromCocoa(frame.Origin.X, frame.Origin.Y, frame.Size.Height, _platform.PrimaryScreenTop);
    }

    void ApplyPosition(Point position)
    {
        var frame = SendRect(_window, Sel("frame"));
        MacScreenMath.ToCocoaOrigin(position, frame.Size.Height, _platform.PrimaryScreenTop, out double x, out double y);
        var moved = new NSRect(x, y, frame.Size.Width, frame.Size.Height);
        SendRectBool(_window, Sel("setFrame:display:"), moved, 1);
    }

    WindowState ReadState()
    {
        if (SendByte(_window, Sel("isMiniaturized")) != 0) return WindowState.Minimized;
        if ((SendULong(_window, Sel("styleMask")) & FullScreenStyleMask) != 0) return WindowState.FullScreen;
        if (SendByte(_window, Sel("isZoomed")) != 0) return WindowState.Maximized;
        return WindowState.Normal;
    }

    void SetWindowStateCore(WindowState state)
    {
        bool miniaturized = SendByte(_window, Sel("isMiniaturized")) != 0;
        bool fullScreen = (SendULong(_window, Sel("styleMask")) & FullScreenStyleMask) != 0;
        bool zoomed = SendByte(_window, Sel("isZoomed")) != 0;
        switch (state)
        {
            case WindowState.Normal:
                if (miniaturized) Send(_window, Sel("deminiaturize:"), IntPtr.Zero);
                else if (fullScreen) Send(_window, Sel("toggleFullScreen:"), IntPtr.Zero);
                else if (zoomed) Send(_window, Sel("zoom:"), IntPtr.Zero);
                break;
            case WindowState.Minimized:
                if (!miniaturized) Send(_window, Sel("miniaturize:"), IntPtr.Zero);
                break;
            case WindowState.Maximized:
                if (miniaturized) Send(_window, Sel("deminiaturize:"), IntPtr.Zero);
                if (fullScreen) Send(_window, Sel("toggleFullScreen:"), IntPtr.Zero);
                else if (!zoomed) Send(_window, Sel("zoom:"), IntPtr.Zero);
                break;
            case WindowState.FullScreen:
                if (miniaturized) Send(_window, Sel("deminiaturize:"), IntPtr.Zero);
                if (!fullScreen) Send(_window, Sel("toggleFullScreen:"), IntPtr.Zero);
                break;
        }
        NotifyState();
    }

    void NotifyPosition()
    {
        if (_closed) return;
        var position = ReadPosition();
        if (position == _lastPosition) return;
        _lastPosition = position;
        (Events as IWindowStateEvents)?.OnPositionChanged(position);
    }

    void NotifyState()
    {
        if (_closed) return;
        var state = ReadState();
        if (state == _lastState) return;
        _lastState = state;
        (Events as IWindowStateEvents)?.OnWindowStateChanged(state);
    }

    /// <summary>在主线程上执行；窗口已关闭时忽略。</summary>
    void RunOnMain(Action action)
    {
        if (_closed) return;
        if (_platform.Dispatcher.CheckAccess()) { action(); return; }
        _platform.Dispatcher.Post(() => { if (!_closed) action(); });
    }

    /// <summary>NSWindow* 句柄。</summary>
    public IntPtr Handle => _window;

    /// <summary>当前使用的帧节拍来源。</summary>
    public MacFrameClockKind FrameClock
    {
        get
        {
            // 在首个请求前显式查询节拍来源时，仍可在主线程探测实际可用的后端。
            if (!_closed && !_clockStartup.Initialized && _platform.Dispatcher.CheckAccess()) InitializeClock();
            return _clock?.Kind ?? MacFrameClockKind.None;
        }
    }

    /// <summary>最近一次观测到的显示器刷新间隔；尚未收到节拍时为 <see cref="TimeSpan.Zero"/>。</summary>
    public TimeSpan RefreshInterval => Seconds(_refreshInterval);

    /// <summary>节拍源是否正在运行（诊断用：空闲时应为 false）。</summary>
    public bool IsFrameClockRunning => _clock?.Running ?? false;

    /// <summary>累计收到的节拍数与发出的 <see cref="IWindowEvents.OnFrame"/> 数（诊断用）。</summary>
    public long FrameClockTicks => _tickCount;

    /// <inheritdoc cref="FrameClockTicks"/>
    public long FramesDelivered => _frameCount;

    /// <summary>窗口当前是否被视为不可见（最小化、被完全遮挡等）。不可见时不出帧，请求会保留到重新可见。</summary>
    public bool IsOccluded => _occluded;

    /// <summary>当前的呈现方式：由渲染后端使用的表面能力决定（见类说明）。</summary>
    public MacPresentationMode PresentationMode => _mode;

    /// <summary>是否正在拖动缩放窗口（GPU 模式下此时每次尺寸变化都同步出帧并随窗口事务呈现）。</summary>
    public bool InLiveResize => _liveResize;

    bool _visible;

    public override bool IsVisible => _visible && !_closed;

    public override void Show()
    {
        if (_closed) return;
        bool firstWindow = _platform.ClaimStartupPresentation();
        _visible = true;
        // 低层直接调用 CreateWindow(IsModal=true) 时的兜底模态屏蔽；高层 Window.ShowDialogAsync 已通过 SetModalBlocked 计数。
        if (_isModal && !_ownerDisabled && _ownerWindow is { _closed: false, _modalBlockCount: 0 } owner)
        {
            _ownerDisabled = true;
            owner.SetModalBlocked(true);
        }
        if (!_attachedToOwner && _ownerWindow is { _closed: false } parent)
        {
            _attachedToOwner = true;
            Send(parent.WindowHandle, Sel("addChildWindow:ordered:"), _window, (IntPtr)1); // NSWindowAbove
        }
        if (_showActivated)
            Send(_window, Sel("makeKeyAndOrderFront:"), IntPtr.Zero);
        else
            Send(_window, Sel("orderFrontRegardless"));
        _clock?.ScreenChanged(_window);
        var initialState = _pendingState;
        // 全屏 / 最小化需要窗口已经在屏幕上；初始状态在显示之后再应用
        if (_pendingState != WindowState.Normal)
        {
            var state = _pendingState;
            _pendingState = WindowState.Normal;
            SetWindowStateCore(state);
        }
        // 首帧快速呈现：GPU 模式下宿主在 Mount() 时已准备好首帧 DisplayList 并登记过 RequestFrame()；
        // 窗口首次上屏后立即同步提交首帧到 CAMetalLayer，不必等 NSApplication.run 启动后多等 2–3 拍 CADisplayLink（~35–55 ms）。
        if (_mode == MacPresentationMode.MetalLayer && !_metalHasFrame && _frameRequested && !_inFrame && Events is not null)
        {
            if (firstWindow && initialState == WindowState.Normal && _showActivated && _ownerWindow is null
                && !_isModal && !_liveResize && _metalLayer != IntPtr.Zero)
                PresentStartupFrame();
            else
                DispatchFrame(tick: false);
        }
        _clockStartup.DidShow();
        // 遮挡状态在上屏后异步更新，这里不读取：以 windowDidChangeOcclusionState: 通知为准，初始视为可见
        UpdateClock();
        _platform.EnsureApplicationMenu();
    }

    bool IWindowPresentationGate.CanPresent => true;
    bool IWindowPresentationGate.NeedsInitialPresent => _startupPresentation.Pending;
    void IWindowPresentationGate.OnInitialPresent() => _startupPresentation.OnPresented();

    // 直接使用窗口时可能先 Show 再挂载，样式请求的空帧不能提前上屏。帧回调还可能隐藏窗口或打开其他窗口。
    bool CanPresentStartupContent => IsVisible && !_occluded && _lastState == WindowState.Normal
        && _platform.Windows.Count == 1 && Events is { CanPresentInitialFrameEarly: true };

    void IWindowPresentationGate.PreparePresent()
    {
        // 只在宿主真正调用 Render 前切换。直接使用 IWindowEvents 的自定义渲染循环不受影响。
        if (_startupPresentation.CanPrepare(_metalLayer) && !_liveResize && CanPresentStartupContent)
        {
            bool enabled = SendByte(_metalLayer, Sel("presentsWithTransaction")) != 0;
            _startupPresentation.Prepare(enabled);
            if (!enabled) SendBool(_metalLayer, Sel("setPresentsWithTransaction:"), 1);
        }
    }

    // NSApplication.run 之前没有事件循环及时提交隐式 CA 事务。Metal 事务模式会先提交命令、
    // 等待调度并调用 drawable.present；宿主确认成功后，窗口与第一帧随同一事务上屏。
    void PresentStartupFrame()
    {
        _startupPresentation = new MacStartupPresentation(_metalLayer);
        try
        {
            DispatchFrame(tick: false);
            if (_startupPresentation.CanFlush(_metalLayer, CanPresentStartupContent, _liveResize))
                Send(Class("CATransaction"), Sel("flush"));
        }
        finally
        {
            if (_startupPresentation.End(_metalLayer, _liveResize))
                SendBool(_metalLayer, Sel("setPresentsWithTransaction:"), 0);
        }
    }

    public override void Hide()
    {
        if (_closed) return;
        _visible = false;
        if (_attachedToOwner && _ownerWindow is { _closed: false } parent)
        {
            _attachedToOwner = false;
            Send(parent.WindowHandle, Sel("removeChildWindow:"), _window);
        }
        Send(_window, Sel("orderOut:"), IntPtr.Zero);
        UpdateClock();
    }

    public override void Close()
    {
        if (_closed) return;
        _visible = false;
        _nativeViewHost?.DisposeAll();
        Send(_window, Sel("close")); // 触发 windowWillClose:
    }

    // ------------------------------------------------------------ 自绘标题栏（design/04）

    public void BeginDragMove()
    {
        if (_closed) return;
        var app = Send(Class("NSApplication"), Sel("sharedApplication"));
        var current = Send(app, Sel("currentEvent"));
        if (current == IntPtr.Zero) return;
        Send(_window, Sel("performWindowDragWithEvent:"), current);
        // 拖动由 AppKit 接管，期间的 mouseUp 不会送到视图；补一次取消让框架清除按下状态
        if (_buttons == PointerButtons.None) return;
        _buttons = PointerButtons.None;
        Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Cancel, PointerType.Mouse, 0, _lastPointer,
            PointerButtons.None, PointerButtons.None, _lastPointerModifiers, _lastPointerTime));
    }

    public void Minimize()
    {
        if (!_closed) Send(_window, Sel("miniaturize:"), IntPtr.Zero);
    }

    public void ToggleMaximize()
    {
        if (!_closed) Send(_window, Sel("zoom:"), IntPtr.Zero);
    }

    public bool IsMaximized => !_closed && SendByte(_window, Sel("isZoomed")) != 0;

    public override WindowCapabilities Capabilities =>
        (WindowCapabilities.StandardDesktop & ~WindowCapabilities.InteractiveResize)
        | WindowCapabilities.TransparentBackground
        | WindowCapabilities.NoActivate
        | WindowCapabilities.SystemBackdrop
        | WindowCapabilities.NativeCaptionHitTest
        | WindowCapabilities.ExtendedClientArea
        | WindowCapabilities.WindowThemeOverride
        | WindowCapabilities.WindowFrameCustomization
        | WindowCapabilities.ExcludeFromCapture
        | (MacWindowChromeLogic.SupportsCornerPreference(_decorations, _glassEffectView != IntPtr.Zero)
            ? WindowCapabilities.WindowCornerPreference
            : WindowCapabilities.None);

    public override void SetModalBlocked(bool blocked)
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetModalBlocked(blocked)); return; }
        if (blocked)
        {
            _modalBlockCount++;
            if (_modalBlockCount == 1)
                SendBool(_window, Sel("setIgnoresMouseEvents:"), 1);
        }
        else if (_modalBlockCount > 0)
        {
            _modalBlockCount--;
            if (_modalBlockCount == 0)
                SendBool(_window, Sel("setIgnoresMouseEvents:"), 0);
        }
    }

    public override void SetSizeConstraints(double? minWidth, double? minHeight, double? maxWidth, double? maxHeight)
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetSizeConstraints(minWidth, minHeight, maxWidth, maxHeight));
            return;
        }
        Send(_window, Sel("setContentMinSize:"), new NSSize(minWidth ?? 0, minHeight ?? 0));
        Send(_window, Sel("setContentMaxSize:"),
            new NSSize(maxWidth ?? float.MaxValue, maxHeight ?? float.MaxValue));
    }

    public override void SetResizable(bool resizable)
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess()) { _platform.Dispatcher.Post(() => SetResizable(resizable)); return; }
        ulong mask = SendULong(_window, Sel("styleMask"));
        ulong updated = resizable ? (mask | 8UL) : (mask & ~8UL);
        if (updated != mask)
            SendVoidULong(_window, Sel("setStyleMask:"), updated);
    }

    public override void RequestAttention(WindowAttentionKind kind)
    {
        if (_closed) return;
        RunOnMain(() =>
        {
            var app = _platform.Application;
            if (app == IntPtr.Zero) return;
            if (kind == WindowAttentionKind.None)
            {
                if (_attentionRequestId != 0)
                {
                    SendVoidLong(app, Sel("cancelUserAttentionRequest:"), _attentionRequestId);
                    _attentionRequestId = 0;
                }
                return;
            }
            // NSCriticalRequest = 0, NSInformationalRequest = 10
            long requestType = kind == WindowAttentionKind.Critical ? 0 : 10;
            _attentionRequestId = Send(app, Sel("requestUserAttention:"), requestType).ToInt64();
        });
    }

    public override void SetIcon(Bitmap? icon)
    {
        if (_closed || _window == IntPtr.Zero) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetIcon(icon));
            return;
        }
        if (icon is null)
        {
            Send(_window, Sel("setMiniwindowImage:"), IntPtr.Zero);
            Send(_platform.Application, Sel("setApplicationIconImage:"), IntPtr.Zero);
            return;
        }
        ApplyIcon(icon);
    }

    public override void SetTitle(string title)
    {
        if (_closed || _window == IntPtr.Zero) return;
        var s = NewString(title);
        Send(_window, Sel("setTitle:"), s);
        Release(s);
    }

    public override void RequestFrame()
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(RequestFrame);
            return;
        }
        // 只登记需求：在 OnFrame 内再次请求（动画）时，下一个节拍继续出帧
        _frameRequested = true;
        UpdateClock();
    }

    /// <summary>让 AppKit 在下一个显示周期重新呈现帧缓冲（不触发 OnFrame）。</summary>
    void Invalidate()
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(Invalidate);
            return;
        }
        SendBool(_view, Sel("setNeedsDisplay:"), 1);
    }

    /// <summary>让 AppKit 在下一个显示周期仅重绘指定的设备像素区域（不触发 OnFrame）。</summary>
    void InvalidateDeviceRect(PixelRect damage)
    {
        if (_closed || damage.IsEmpty) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            var copy = damage;
            _platform.Dispatcher.Post(() => InvalidateDeviceRect(copy));
            return;
        }
        var rect = DeviceToViewRect(damage);
        if (rect.Size.Width > 0 && rect.Size.Height > 0)
            Send(_view, Sel("setNeedsDisplayInRect:"), rect);
    }

    /// <summary>将自顶向下的设备像素损伤区映射为 AppKit 左下原点的逻辑视图矩形（向外取整到整数点）。</summary>
    NSRect DeviceToViewRect(PixelRect damage)
    {
        var size = ClientSize;
        double scale = RenderScale;
        if (scale <= 0) scale = 1;
        double x0 = Math.Max(0, Math.Floor(damage.X / scale));
        double x1 = Math.Min(size.Width, Math.Ceiling(damage.Right / scale));
        double y0 = Math.Max(0, Math.Floor(size.Height - damage.Bottom / scale));
        double y1 = Math.Min(size.Height, Math.Ceiling(size.Height - damage.Y / scale));
        return new NSRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    void InitializeClock()
    {
        _clockStartup.Initialized = true; // 包括环境变量指定 none 以及系统不支持的情况
        var pool = objc_autoreleasePoolPush();
        try
        {
            _clock = MacFrameClock.Create(_view);
            if (_visible) _clock?.ScreenChanged(_window);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    /// <summary>按「是否需要帧」与可见性启停节拍源。</summary>
    void UpdateClock()
    {
        if (_closed) return;
        // 即使读取 FrameClock 已初始化节拍源，首个 Metal 帧也要留给 Show 同步派发。
        bool want = _clockStartup.NeedsClock(_frameRequested && !_occluded, _mode == MacPresentationMode.MetalLayer);
        if (!_clockStartup.Initialized)
        {
            if (!want) return;
            InitializeClock();
        }
        if (_clock == null)
        {
            // 没有显示器同步的节拍源：软件模式退回由 AppKit 显示周期合并的 setNeedsDisplay:；
            // GPU 模式没有 drawRect:，投递到消息循环出帧（nextDrawable 在可绘制对象用完时按显示器节拍阻塞，不会空转）
            if (!want) return;
            if (_mode == MacPresentationMode.MetalLayer || _inFrame)
            {
                if (_framePosted) return;
                _framePosted = true;
                _platform.Dispatcher.Post(() =>
                {
                    _framePosted = false;
                    if (_closed || !_frameRequested || _occluded) return;
                    if (_mode == MacPresentationMode.MetalLayer) DispatchFrame(tick: false);
                    else SendBool(_view, Sel("setNeedsDisplay:"), 1);
                });
            }
            else SendBool(_view, Sel("setNeedsDisplay:"), 1);
            return;
        }
        if (want) _clock.Start();
        else _clock.Stop();
    }

    void UpdateOcclusion()
    {
        if (_closed) return;
        // NSWindowOcclusionStateVisible = 1 << 1；最小化、被完全遮挡或未显示时该位为 0
        _occluded = (SendULong(_window, Sel("occlusionState")) & 2) == 0;
        // GPU 模式下不可见期间被丢掉的帧（nextDrawable 超时）由宿主按 RenderTarget.LastFramePresented 在下一个节拍整帧重画，
        // 重新可见时恢复节拍即可，不再需要经 OnResized 强制重呈现
        UpdateClock();
    }

    /// <summary>节拍到达（主线程）。</summary>
    void OnClockTick(IntPtr arg)
    {
        if (_closed || _clock == null) return;
        if (!_clock.ReadTick(arg, out double target, out double interval)) return;
        _tickCount++;
        if (interval > 0) _refreshInterval = interval;
        if (!_frameRequested || _occluded)
        {
            _clock.Stop(); // 没有需求：暂停，应用静止
            return;
        }

        _tickTarget = target - _platform.Epoch;
        if (_mode == MacPresentationMode.MetalLayer)
        {
            // GPU 模式：视图没有 drawRect:，直接出帧；后端在 OnFrame 内向 CAMetalLayer 呈现
            DispatchFrame(tick: true);
            return;
        }
        _inClockPresent = true;
        try { DispatchFrame(tick: true); }
        finally { _inClockPresent = false; }
        if (_closed || _mode != MacPresentationMode.Framebuffer) return;

        bool hasUpdate = _surface.ConsumePendingBlit(out bool fullBlit, out var surfaceDamage);
        if (!hasUpdate) return; // 本节拍未改写帧缓冲：跳过 AppKit display

        _tickDraw = true;
        _drawnInTick = false;
        try
        {
            if (fullBlit)
            {
                Send(_view, Sel("display"));
            }
            else
            {
                var rect = DeviceToViewRect(surfaceDamage);
                if (rect.Size.Width > 0 && rect.Size.Height > 0)
                    Send(_view, Sel("displayRect:"), rect);
                else
                    _drawnInTick = true; // 损伤完全落在视口外
            }
        }
        finally { _tickDraw = false; }

        if (!_drawnInTick && !_closed)
        {
            // 视图当前不能绘制（例如窗口尚未上屏）：恢复全帧待呈现标记，停止空转，交给 AppKit 在可绘制时调用 drawRect:
            _surface.MarkFullBlitPending();
            _clock.Stop();
            SendBool(_view, Sel("setNeedsDisplay:"), 1);
        }
    }

    public override void SetCursor(CursorShape cursor)
    {
        if (cursor == CursorShape.Move)
        {
            Send(MoveCursor(), Sel("set"));
            return;
        }
        if (cursor is CursorShape.ResizeNwse or CursorShape.ResizeNesw)
        {
            var cls = Class("NSCursor");
            var resize = Sel("frameResizeCursorFromPosition:inDirections:");
            if (SendByte(cls, Sel("respondsToSelector:"), resize) != 0) // macOS 15+
            {
                const int top = 1, left = 2, right = 8, bothDirections = 3;
                int corner = top | (cursor == CursorShape.ResizeNwse ? left : right);
                Send(Send(cls, resize, (IntPtr)corner, (long)bothDirections), Sel("set"));
                return;
            }
        }
        string sel = cursor switch
        {
            CursorShape.IBeam => "IBeamCursor",
            CursorShape.Hand => "pointingHandCursor",
            CursorShape.Crosshair => "crosshairCursor",
            CursorShape.ResizeHorizontal => "resizeLeftRightCursor",
            CursorShape.ResizeVertical => "resizeUpDownCursor",
            CursorShape.NotAllowed => "operationNotAllowedCursor",
            _ => "arrowCursor",
        };
        Send(Send(Class("NSCursor"), Sel(sel)), Sel("set"));
    }

    static IntPtr s_moveCursor;

    /// <summary>
    /// AppKit 没有公开的 move 光标：加载系统 HIServices 自带的四向箭头资源，
    /// 热点取其 info.plist 的 (12, 12)；资源缺失时退回张开的手。进程内只创建一次。
    /// </summary>
    static IntPtr MoveCursor()
    {
        if (s_moveCursor != IntPtr.Zero) return s_moveCursor;
        const string path = "/System/Library/Frameworks/ApplicationServices.framework/Versions/A/Frameworks/HIServices.framework/Versions/A/Resources/cursors/move/cursor.pdf";
        var nsPath = NewString(path);
        var image = Send(Send(Class("NSImage"), Sel("alloc")), Sel("initWithContentsOfFile:"), nsPath);
        Release(nsPath);
        if (image != IntPtr.Zero)
        {
            s_moveCursor = Send(Send(Class("NSCursor"), Sel("alloc")), Sel("initWithImage:hotSpot:"), image, new NSPoint(12, 12));
            Release(image);
        }
        if (s_moveCursor == IntPtr.Zero) s_moveCursor = Send(Class("NSCursor"), Sel("openHandCursor"));
        return s_moveCursor;
    }

    // ---------------------------------------------------------------- 原生回调

    internal bool ShouldClose() => Events?.OnCloseRequested() ?? true;

    internal void DrawRect(NSRect dirtyRect)
    {
        _drawnInTick = _tickDraw;
        if (_mode != MacPresentationMode.Framebuffer) return; // GPU 模式下重绘策略为 Never，防御性检查
        _inDrawRect = true;
        bool needExtraFull = false;
        PixelRect extraDamage = default;
        try
        {
            if (!_tickDraw)
            {
                DispatchFrame(tick: false);
                if (_closed || _mode != MacPresentationMode.Framebuffer) return;
                if (_surface.ConsumePendingBlit(out bool fullBlit, out var surfaceDamage))
                {
                    if (fullBlit)
                    {
                        var size = ClientSize;
                        if (dirtyRect.Origin.X > 1e-3 || dirtyRect.Origin.Y > 1e-3
                            || dirtyRect.Origin.X + dirtyRect.Size.Width < size.Width - 1e-3
                            || dirtyRect.Origin.Y + dirtyRect.Size.Height < size.Height - 1e-3)
                            needExtraFull = true;
                    }
                    else if (!surfaceDamage.IsEmpty)
                    {
                        var need = DeviceToViewRect(surfaceDamage);
                        if (need.Origin.X < dirtyRect.Origin.X - 1e-3 || need.Origin.Y < dirtyRect.Origin.Y - 1e-3
                            || need.Origin.X + need.Size.Width > dirtyRect.Origin.X + dirtyRect.Size.Width + 1e-3
                            || need.Origin.Y + need.Size.Height > dirtyRect.Origin.Y + dirtyRect.Size.Height + 1e-3)
                            extraDamage = surfaceDamage;
                    }
                }
            }
            BlitFramebuffer(dirtyRect);
        }
        finally
        {
            _inDrawRect = false;
        }
        // drawRect: 返回时 AppKit 会清空当前脏区标记，补刷必须投递到下一次消息循环
        if (needExtraFull) _platform.Dispatcher.Post(Invalidate);
        else if (!extraDamage.IsEmpty)
        {
            var copy = extraDamage;
            _platform.Dispatcher.Post(() => InvalidateDeviceRect(copy));
        }
    }

    /// <summary>
    /// 两种呈现方式共用的出帧逻辑：先检测尺寸与缩放变化（<see cref="IWindowEvents.OnResized"/>），再在需要时调用 <see cref="IWindowEvents.OnFrame"/>。
    /// 节拍驱动、有待处理的请求、尺寸变化（拖动缩放时 AppKit 同步调用）或还没有内容时出帧；
    /// 否则只是系统要求重新显示（例如暴露），软件模式直接呈现已有的帧缓冲。
    /// </summary>
    void DispatchFrame(bool tick)
    {
        // 每帧一个自动释放池：GPU 模式的帧不在 AppKit 的绘制周期里（节拍 / 投递的消息直接调用），
        // 帧内自动释放的对象（Metal 的描述符、可绘制对象等）在这一帧结束时就释放，不依赖消息循环何时排空外层的池
        var pool = objc_autoreleasePoolPush();
        try
        {
            DispatchFrameCore(tick);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    void DispatchFrameCore(bool tick)
    {
        var size = ClientSize;
        double scale = RenderScale;
        bool resized = size != _lastSize || scale != _lastScale;
        if (resized)
        {
            _lastSize = size;
            _lastScale = scale;
            UpdateMetalLayerGeometry();
            Events?.OnResized(size, scale);
        }

        // 配置窗口尺寸时 AppKit 会同步回调。照常更新布局视口，但把首帧留给 Show，
        // 否则根节点尚未挂载就会提交空帧，并置位 _metalHasFrame 跳过真正的首帧。
        if (_clockStartup.DeferFrameUntilShow(_mode == MacPresentationMode.MetalLayer, _visible))
        {
            _frameRequested = true;
            return;
        }

        bool noContent = _mode == MacPresentationMode.MetalLayer ? !_metalHasFrame : !_surface.HasRenderedContent;
        if (!(tick || _frameRequested || resized || noContent)) return;
        _frameRequested = false; // 先清除：OnFrame 内的请求留给下一个节拍
        double t = tick ? _tickTarget : HostTime.Now - _platform.Epoch;
        if (t < _lastFrameTime) t = _lastFrameTime; // 保证单调
        _lastFrameTime = t;
        _frameCount++;
        _inFrame = true;
        try { Events?.OnFrame(Seconds(t)); }
        finally { _inFrame = false; }
        if (_mode == MacPresentationMode.MetalLayer) _metalHasFrame = true;
    }

    /// <summary>软件模式：按 AppKit 传入的 <paramref name="dirtyRect"/> 只拷贝帧缓冲对应的设备像素子矩形。</summary>
    void BlitFramebuffer(NSRect dirtyRect)
    {
        var size = ClientSize;
        double scale = RenderScale;
        var fb = _surface.Framebuffer;
        if (fb == null || scale <= 0) return;
        var nsContext = Send(Class("NSGraphicsContext"), Sel("currentContext"));
        if (nsContext == IntPtr.Zero) return;
        var cg = Send(nsContext, Sel("CGContext"));

        int x0 = 0, y0 = 0, x1 = fb.Width, y1 = fb.Height;
        if (dirtyRect.Size.Width > 0 && dirtyRect.Size.Height > 0)
        {
            x0 = Math.Max(0, (int)Math.Floor(dirtyRect.Origin.X * scale));
            x1 = Math.Min(fb.Width, (int)Math.Ceiling((dirtyRect.Origin.X + dirtyRect.Size.Width) * scale));
            y0 = Math.Max(0, (int)Math.Floor((size.Height - (dirtyRect.Origin.Y + dirtyRect.Size.Height)) * scale));
            y1 = Math.Min(fb.Height, (int)Math.Ceiling((size.Height - dirtyRect.Origin.Y) * scale));
        }
        int subW = x1 - x0, subH = y1 - y0;
        if (subW <= 0 || subH <= 0) return;

        // 先对完整水平条带 [0, y0, fb.Width, subH) 建 CGDataProvider（长度精确为 subH * RowBytes，满足 CGImage 校验且不越界），
        // 水平方向需裁剪时再经零拷贝 CGImageCreateWithImageInRect 切出 [x0, 0, subW, subH)。
        IntPtr bandPtr = fb.Address + (nint)y0 * fb.RowBytes;
        ulong bandLen = (ulong)subH * (ulong)fb.RowBytes;
        var provider = CG.CGDataProviderCreateWithData(IntPtr.Zero, bandPtr, (UIntPtr)bandLen, IntPtr.Zero);
        if (provider == IntPtr.Zero) return;
        var bandImage = CG.CGImageCreate((UIntPtr)(uint)fb.Width, (UIntPtr)(uint)subH, (UIntPtr)8u, (UIntPtr)32u,
            (UIntPtr)(uint)fb.RowBytes, SrgbColorSpace, CG.AlphaPremultipliedLast, provider, IntPtr.Zero, 0, 0);
        if (bandImage == IntPtr.Zero)
        {
            CG.CGDataProviderRelease(provider);
            return;
        }
        IntPtr cropped = IntPtr.Zero;
        IntPtr drawImage = bandImage;
        if (x0 > 0 || subW < fb.Width)
        {
            cropped = CG.CGImageCreateWithImageInRect(bandImage, new NSRect(x0, 0, subW, subH));
            if (cropped != IntPtr.Zero) drawImage = cropped;
        }
        CG.CGContextSetInterpolationQuality(cg, 1); // 不插值：帧缓冲与设备像素一一对应
        CG.CGContextSetBlendMode(cg, CG.BlendModeCopy);
        // 视图坐标原点在左下：让帧缓冲子矩形与视图对应设备像素精确对齐
        if (drawImage == bandImage && (x0 > 0 || subW < fb.Width))
            CG.CGContextDrawImage(cg, new NSRect(0, size.Height - y1 / scale, fb.Width / scale, subH / scale), drawImage);
        else
            CG.CGContextDrawImage(cg, new NSRect(x0 / scale, size.Height - y1 / scale, subW / scale, subH / scale), drawImage);
        if (cropped != IntPtr.Zero) CG.CGImageRelease(cropped);
        CG.CGImageRelease(bandImage);
        CG.CGDataProviderRelease(provider);
    }

    internal void HandleEvent(IntPtr sel, IntPtr e)
    {
        if (sel == Sel("windowWillClose:")) { OnWillClose(); return; }
        if (sel == Sel("windowDidBecomeKey:"))
        {
            _active = true;
            Events?.OnFocusChanged(true);
            _accessibility?.OnWindowFocusChanged(true); // 辅助技术重新查询焦点元素
            return;
        }
        if (sel == Sel("windowDidResignKey:"))
        {
            _active = false;
            Events?.OnFocusChanged(false);
            _accessibility?.OnWindowFocusChanged(false);
            return;
        }
        if (sel == Sel("windowDidMove:")) { NotifyPosition(); _accessibility?.OnGeometryChanged(); return; }
        if (sel == Sel("windowDidMiniaturize:") || sel == Sel("windowDidDeminiaturize:") ||
            sel == Sel("windowDidEnterFullScreen:") || sel == Sel("windowDidExitFullScreen:"))
        {
            NotifyState();
            NotifyTitleBarInsetsIfNeeded();
            return;
        }
        if (sel == Sel(MacFrameClock.TickSelector)) { OnClockTick(e); return; }
        // 编辑命令（参数是 SEL 而不是对象）：输入法的取消 / 提交 / 方向键命令在这里翻译成客户端操作，
        // 其余命令保持空实现以避免 NSResponder 的提示音
        if (sel == Sel("doCommandBySelector:")) { HandleCommand(e); return; }
        if (sel == Sel("windowDidChangeBackingProperties:"))
        {
            // 软件模式：下一帧在 drawRect: 中检测到新的缩放；GPU 模式：立即更新层并出帧
            if (_mode == MacPresentationMode.Framebuffer) RequestFrame();
            else OnGeometryChanged();
            _accessibility?.OnGeometryChanged(); // AXFrame 使用屏幕坐标，缩放后需重新计算
            return;
        }
        if (sel == Sel("windowDidResize:"))
        {
            if (_mode == MacPresentationMode.MetalLayer) OnGeometryChanged();
            NotifyState(); // 缩放（最大化）会随尺寸变化生效
            NotifyTitleBarInsetsIfNeeded();
            _accessibility?.OnGeometryChanged();
            return;
        }
        if (sel == Sel("windowWillStartLiveResize:"))
        {
            _sizeAtLiveResizeStart = ClientSize;
            SetLiveResize(true);
            return;
        }
        if (sel == Sel("windowDidEndLiveResize:"))
        {
            SetLiveResize(false);
            // 用户拖动边框完成且尺寸确实变化：报告「用户手动调整」，SizeToContent 停止跟随（WPF 语义）。
            if (_sizeAtLiveResizeStart is { } start && start != ClientSize)
                (Events as IWindowUserResizeEvents)?.OnUserResize();
            _sizeAtLiveResizeStart = null;
            return;
        }
        if (sel == Sel("windowDidChangeOcclusionState:")) { UpdateOcclusion(); return; }
        if (sel == Sel("windowDidChangeScreen:")) { _clock?.ScreenChanged(_window); return; }
        if (sel == Sel("draggingExited:")) { HandleDragLeave(); return; }
        if (Events == null || e == IntPtr.Zero) return;

        var time = Seconds(SendDouble(e, Sel("timestamp")));
        var mods = KeyMap.Modifiers(SendULong(e, Sel("modifierFlags")));

        if (sel == Sel("keyDown:") || sel == Sel("keyUp:"))
        {
            HandleKeyEvent(e, sel == Sel("keyDown:"), mods, time);
            return;
        }
        if (sel == Sel("flagsChanged:"))
        {
            HandleFlagsChanged(e, mods, time);
            return;
        }
        if (sel == Sel("touchesBeganWithEvent:") || sel == Sel("touchesMovedWithEvent:") ||
            sel == Sel("touchesEndedWithEvent:") || sel == Sel("touchesCancelledWithEvent:"))
        {
            HandleTouchSequence(sel, e, mods, time);
            return;
        }
        if (sel == Sel("tabletProximity:"))
        {
            HandleTabletProximity(e, mods, time);
            return;
        }
        if (sel == Sel("pressureChangeWithEvent:"))
        {
            // pressure 是手势事件而不是普通鼠标事件；位置沿用最近一次指针位置，避免依赖该事件的 locationInWindow
            HandlePressureChange(e, _lastPointer, mods, time);
            return;
        }

        var pos = EventPosition(e);
        _lastPointer = pos;
        _lastPointerModifiers = mods;
        _lastPointerTime = time;

        if (sel == Sel("scrollWheel:"))
        {
            // 触控板：精确增量 + 手势相位（phase）与系统惯性相位（momentumPhase），框架直接跟随，不叠加自己的惯性
            bool precise = SendByte(e, Sel("hasPreciseScrollingDeltas")) != 0;
            MacWheel.Translate(SendDouble(e, Sel("scrollingDeltaX")), SendDouble(e, Sel("scrollingDeltaY")), precise,
                out float dx, out float dy, out var mode);
            var phase = MacWheel.MapPhase(SendULong(e, Sel("phase")));
            var momentum = MacWheel.MapPhase(SendULong(e, Sel("momentumPhase")));
            long scrollSubtype = SendShort(e, Sel("subtype"));
            var device = MacPointerInput.IsTouchScrollDevice(scrollSubtype, SendULong(e, Sel("phase")), SendULong(e, Sel("momentumPhase")))
                ? PointerType.Touch : PointerType.Mouse;
            Events.OnPointer(RawPointerEvent.CreateWheel(pos, dx, dy, mode, precise, phase, momentum, _buttons, mods, time, device));
            return;
        }
        if (sel == Sel("magnifyWithEvent:"))
        {
            var raw = _gestureTracker.OnMagnify(SendULong(e, Sel("phase")), SendDouble(e, Sel("magnification")), pos, mods, time);
            (Events as IWindowGestureEvents)?.OnGesture(raw);
            return;
        }
        if (sel == Sel("rotateWithEvent:"))
        {
            var raw = _gestureTracker.OnRotate(SendULong(e, Sel("phase")), SendFloat(e, Sel("rotation")), pos, mods, time);
            (Events as IWindowGestureEvents)?.OnGesture(raw);
            return;
        }
        if (sel == Sel("swipeWithEvent:"))
        {
            var raw = MacGestureTracker.OnSwipe(SendDouble(e, Sel("deltaX")), SendDouble(e, Sel("deltaY")), pos, mods, time);
            (Events as IWindowGestureEvents)?.OnGesture(raw);
            return;
        }
        if (sel == Sel("smartMagnifyWithEvent:"))
        {
            var raw = MacGestureTracker.OnSmartMagnify(pos, mods, time);
            (Events as IWindowGestureEvents)?.OnGesture(raw);
            return;
        }
        ulong eventType = SendULong(e, Sel("type"));
        long subtype = MacPointerInput.CanReadSubtype(eventType) ? SendShort(e, Sel("subtype")) : 0;
        // MouseEntered/Exited 不能读 subtype（会抛异常）；笔在感应区时它们按笔事件归属
        bool penEnterLeave = _penInProximity && (sel == Sel("mouseEntered:") || sel == Sel("mouseExited:"));
        if (sel == Sel("tabletPoint:") || penEnterLeave || MacPointerInput.IsTabletPoint(eventType, subtype) || MacPointerInput.IsTabletProximity(eventType, subtype))
        {
            HandleTabletPoint(sel, e, pos, mods, time);
            return;
        }

        RawPointerEventType type;
        var changed = PointerButtons.None;
        if (sel == Sel("mouseDown:"))
        {
            if (NonClientHitTest is { } hitTest && hitTest(pos) == WindowHitTestKind.Caption)
            {
                if (SendULong(e, Sel("clickCount")) >= 2)
                {
                    _suppressNextLeftMouseUp = true;
                    ExecuteCaptionDoubleClick();
                }
                else
                {
                    BeginDragMove();
                }
                return;
            }
            _suppressNextLeftMouseUp = false;
            type = RawPointerEventType.Down;
            changed = PointerButtons.Left;
        }
        else if (sel == Sel("mouseUp:"))
        {
            if (_suppressNextLeftMouseUp)
            {
                _suppressNextLeftMouseUp = false;
                return;
            }
            type = RawPointerEventType.Up;
            changed = PointerButtons.Left;
        }
        else if (sel == Sel("rightMouseDown:")) { type = RawPointerEventType.Down; changed = PointerButtons.Right; }
        else if (sel == Sel("rightMouseUp:")) { type = RawPointerEventType.Up; changed = PointerButtons.Right; }
        else if (sel == Sel("otherMouseDown:")) { type = RawPointerEventType.Down; changed = OtherButton(e); }
        else if (sel == Sel("otherMouseUp:")) { type = RawPointerEventType.Up; changed = OtherButton(e); }
        else if (sel == Sel("mouseEntered:")) type = RawPointerEventType.Enter;
        else if (sel == Sel("mouseExited:")) type = RawPointerEventType.Leave;
        else type = RawPointerEventType.Move; // mouseMoved / *Dragged

        if (type == RawPointerEventType.Down) _buttons |= changed;
        else if (type == RawPointerEventType.Up) _buttons &= ~changed;
        float pressure = MacPointerInput.PressureForEvent(0, pressureSensitive: false, type, _buttons);
        Events.OnPointer(new RawPointerEvent(type, PointerType.Mouse, 0, pos, changed, _buttons, mods, time, pressure));
    }

    static PointerButtons OtherButton(IntPtr e) => (long)SendULong(e, Sel("buttonNumber")) switch
    {
        2 => PointerButtons.Middle,
        3 => PointerButtons.X1,
        4 => PointerButtons.X2,
        _ => PointerButtons.None,
    };

    /// <summary>AppKit 事件在内容视图客户区中的位置（左上原点）。</summary>
    Point EventPosition(IntPtr e)
    {
        var location = SendPoint(e, Sel("locationInWindow"));
        var local = SendPoint(_view, Sel("convertPoint:fromView:"), location, IntPtr.Zero);
        return MacPointerInput.PositionInView(local.X, local.Y, ClientSize.Height);
    }

    /// <summary>
    /// 只接收 direct touch（触摸屏类设备）。macOS 触控板是 indirect touch：触点坐标在触控板设备空间，
    /// 不是窗口坐标，把它冒充屏幕触摸会破坏 Pointer 模型；触控板滚动与手势仍走 scrollWheel:/手势事件。
    /// </summary>
    void ConfigureTouchInput()
    {
        const ulong directTouchTypeMask = 1; // NSTouchTypeMaskDirect
        if (SendByte(_view, Sel("respondsToSelector:"), Sel("setAllowedTouchTypes:")) != 0)
            SendVoidULong(_view, Sel("setAllowedTouchTypes:"), directTouchTypeMask);
        else if (SendByte(_view, Sel("respondsToSelector:"), Sel("setAcceptsTouchEvents:")) != 0)
            SendBool(_view, Sel("setAcceptsTouchEvents:"), 1); // 旧系统；处理器再按 NSTouch.type 过滤
    }

    /// <summary>
    /// 直接触摸序列。NSTouch 的每个相位都是新快照对象，identity 在同一手指的序列中稳定；
    /// indirect（触控板）触点没有屏幕位置，明确忽略。
    /// </summary>
    void HandleTouchSequence(IntPtr sel, IntPtr e, KeyModifiers mods, TimeSpan time)
    {
        var events = Events;
        if (events == null) return;
        ulong wanted = sel == Sel("touchesBeganWithEvent:") ? MacPointerInput.TouchPhaseBegan
            : sel == Sel("touchesEndedWithEvent:") ? MacPointerInput.TouchPhaseEnded
            : sel == Sel("touchesCancelledWithEvent:") ? MacPointerInput.TouchPhaseCancelled
            : MacPointerInput.TouchPhaseMoved;
        var set = Send(e, Sel("touchesMatchingPhase:inView:"), (IntPtr)(long)wanted, _view);
        if (set == IntPtr.Zero) return;
        var touches = Send(set, Sel("allObjects"));
        if (touches == IntPtr.Zero) return;
        ulong count = SendULong(touches, Sel("count"));
        var size = ClientSize;
        for (ulong i = 0; i < count; i++)
        {
            var touch = Send(touches, Sel("objectAtIndex:"), (long)i);
            if (touch == IntPtr.Zero) continue;
            // NSTouchTypeDirect = 0；旧系统没有 type 属性，而旧系统上这些触点只可能来自间接触控板
            if (SendByte(touch, Sel("respondsToSelector:"), Sel("type")) == 0 || SendULong(touch, Sel("type")) != 0) continue;

            ulong identity = unchecked((ulong)Send(touch, Sel("identity")).ToInt64());
            ulong device = unchecked((ulong)Send(touch, Sel("device")).ToInt64());
            long pointerId = MacPointerInput.TouchPointerId(identity, device);
            ulong phase = SendULong(touch, Sel("phase"));
            RawPointerEventType type = (phase & MacPointerInput.TouchPhaseBegan) != 0 ? RawPointerEventType.Down
                : (phase & MacPointerInput.TouchPhaseEnded) != 0 ? RawPointerEventType.Up
                : (phase & MacPointerInput.TouchPhaseCancelled) != 0 ? RawPointerEventType.Cancel
                : RawPointerEventType.Move;
            if ((type == RawPointerEventType.Up || type == RawPointerEventType.Cancel) && !_activeTouchPointers.Contains(pointerId)) continue;

            Point pos;
            if (SendByte(touch, Sel("respondsToSelector:"), Sel("locationInView:")) != 0)
            {
                var local = SendPoint(touch, Sel("locationInView:"), _view);
                pos = MacPointerInput.PositionInView(local.X, local.Y, size.Height);
            }
            else
            {
                var normalized = SendPoint(touch, Sel("normalizedPosition"));
                pos = MacPointerInput.NormalizedTouchPosition(normalized.X, normalized.Y, size.Width, size.Height);
            }

            var changed = PointerButtons.None;
            var buttons = PointerButtons.None;
            if (type == RawPointerEventType.Down)
            {
                changed = PointerButtons.Left;
                buttons = PointerButtons.Left;
                _activeTouchPointers.Add(pointerId);
            }
            else if (type == RawPointerEventType.Move)
            {
                buttons = PointerButtons.Left;
            }
            else if (type == RawPointerEventType.Up)
            {
                changed = PointerButtons.Left;
                _activeTouchPointers.Remove(pointerId);
            }
            else if (type == RawPointerEventType.Cancel)
            {
                _activeTouchPointers.Remove(pointerId);
            }
            float pressure = MacPointerInput.ResolvePressure(0, pressureSensitive: false, type == RawPointerEventType.Down || type == RawPointerEventType.Move);
            events.OnPointer(new RawPointerEvent(type, PointerType.Touch, pointerId, pos, changed, buttons, mods, time, pressure));
        }
    }

    /// <summary>手写笔进出感应区。离区时若仍在接触，补一个 Cancel；Enter/Leave 仍按指针是否进入视图由普通事件路径产生。</summary>
    void HandleTabletProximity(IntPtr e, KeyModifiers mods, TimeSpan time)
    {
        ulong deviceId = SendULong(e, Sel("deviceID"));
        if (deviceId != 0) _penPointerId = MacPointerInput.TabletPointerId(deviceId);
        bool entering = SendByte(e, Sel("isEnteringProximity")) != 0;
        _penInProximity = entering;
        if (entering)
        {
            _penButtons = PointerButtons.None;
            return;
        }
        if (_penButtons != PointerButtons.None)
        {
            Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Cancel, PointerType.Pen, _penPointerId, _lastPointer,
                PointerButtons.None, PointerButtons.None, mods, time, 0f));
        }
        _penButtons = PointerButtons.None;
    }

    /// <summary>
    /// 手写笔点事件。大多数驱动把笔事件包装成带 tablet subtype 的鼠标事件；少数情况（例如只有压力变化、
    /// 第二支笔不移动光标）产生原生 NSTabletPoint，两种路径都汇到这里。buttonMask 是权威按钮状态。
    /// </summary>
    void HandleTabletPoint(IntPtr sel, IntPtr e, Point pos, KeyModifiers mods, TimeSpan time)
    {
        ulong deviceId = SendULong(e, Sel("deviceID"));
        if (deviceId != 0) _penPointerId = MacPointerInput.TabletPointerId(deviceId);
        var buttons = MacPointerInput.TabletButtons(SendULong(e, Sel("buttonMask")));
        var changed = MacPointerInput.FirstButtonTransition(_penButtons, buttons, out var type);

        // 兼容不报告完整 buttonMask 的旧驱动：按鼠标事件选择器补出按下 / 松开语义
        if (type == RawPointerEventType.Move)
        {
            PointerButtons fallback = sel == Sel("mouseDown:") || sel == Sel("mouseUp:") ? PointerButtons.Left
                : sel == Sel("rightMouseDown:") || sel == Sel("rightMouseUp:") ? PointerButtons.Right
                : sel == Sel("otherMouseDown:") || sel == Sel("otherMouseUp:") ? OtherButton(e)
                : PointerButtons.None;
            if (fallback != PointerButtons.None)
            {
                bool down = sel == Sel("mouseDown:") || sel == Sel("rightMouseDown:") || sel == Sel("otherMouseDown:");
                type = down ? RawPointerEventType.Down : RawPointerEventType.Up;
                changed = fallback;
                if (down) buttons |= fallback;
                else buttons &= ~fallback;
            }
        }
        if (sel == Sel("mouseEntered:")) { type = RawPointerEventType.Enter; changed = PointerButtons.None; }
        else if (sel == Sel("mouseExited:")) { type = RawPointerEventType.Leave; changed = PointerButtons.None; }

        _penButtons = buttons;
        ulong eventType = SendULong(e, Sel("type"));
        double nativePressure = MacPointerInput.CanReadPressure(eventType) ? SendFloat(e, Sel("pressure")) : 0;
        float pressure = MacPointerInput.PressureForEvent(nativePressure, pressureSensitive: true, type, buttons);
        Events?.OnPointer(new RawPointerEvent(type, PointerType.Pen, _penPointerId, pos, changed, buttons, mods, time, pressure));
    }

    /// <summary>
    /// Force Touch 触控板的 pressure 事件。它仍由光标位置寻址，所以设备类型保持 Mouse；
    /// 与普通的 0/0.5 鼠标压力不同，这里上交真实压强，按键状态沿用当前鼠标按钮。
    /// </summary>
    void HandlePressureChange(IntPtr e, Point pos, KeyModifiers mods, TimeSpan time)
    {
        if (_buttons == PointerButtons.None) return;
        float pressure = MacPointerInput.ClampPressure(SendFloat(e, Sel("pressure")));
        Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 0, pos,
            PointerButtons.None, _buttons, mods, time, pressure));
    }

    /// <summary>
    /// <c>flagsChanged:</c>：单独按下 / 松开修饰键不产生 <c>keyDown:</c> / <c>keyUp:</c>，只来这一个事件。
    /// 按修饰位的变化把它翻译成对应物理键的 <see cref="RawKeyEvent"/>，让框架看到 Shift / Control / Option / Command 的按下与松开。
    /// 修饰位是「整个修饰键类别」而不是左右两侧：两侧同时按下时只有第一侧产生按下、最后松开的一侧产生松开。
    /// 修饰键本身不影响组合，输入上下文不需要这一事件。
    /// </summary>
    void HandleFlagsChanged(IntPtr e, KeyModifiers mods, TimeSpan time)
    {
        var events = Events;
        if (events == null) return;
        ushort code = (ushort)SendULong(e, Sel("keyCode"));
        var key = KeyMap.Get(code);
        if (key == PhysicalKey.CapsLock)
        {
            // 锁定键的修饰位表示「锁定状态」而不是「按下状态」：按下与松开的事件位相同，只能按事件次数交替。
            _capsLockDown = !_capsLockDown;
            events.OnKey(ModifierKeyEvent(key, _capsLockDown, mods, code, time));
            return;
        }
        ulong bit = ModifierBit(key);
        if (bit == 0) return;
        ulong flags = SendULong(e, Sel("modifierFlags"));
        bool wasDown = (_lastModifierFlags & bit) != 0;
        bool isDown = (flags & bit) != 0;
        _lastModifierFlags = flags;
        if (wasDown == isDown) return;
        events.OnKey(ModifierKeyEvent(key, isDown, mods, code, time));
    }

    static RawKeyEvent ModifierKeyEvent(PhysicalKey key, bool down, KeyModifiers mods, ushort code, TimeSpan time) =>
        new(down ? RawKeyEventType.Down : RawKeyEventType.Up, key, mods, false, code, time,
            KeyMap.LogicalKey(key, null, null, mods));

    /// <summary>修饰键物理键 → NSEvent 的修饰位（NSEventModifierFlagShift / Control / Option / Command）。</summary>
    static ulong ModifierBit(PhysicalKey key) => key switch
    {
        PhysicalKey.ShiftLeft or PhysicalKey.ShiftRight => 1UL << 17,
        PhysicalKey.ControlLeft or PhysicalKey.ControlRight => 1UL << 18,
        PhysicalKey.AltLeft or PhysicalKey.AltRight => 1UL << 19,
        PhysicalKey.MetaLeft or PhysicalKey.MetaRight => 1UL << 20,
        _ => 0,
    };

    // 按 tick 精确换算，避免双精度秒到毫秒的中间舍入
    static TimeSpan Seconds(double s) => TimeSpan.FromTicks((long)(s * TimeSpan.TicksPerSecond));

    static bool IsPrintable(string text)
    {
        foreach (var c in text)
            if (c < 0x20 || c == 0x7F || (c >= 0xF700 && c <= 0xF8FF)) return false; // 控制字符与功能键私用区
        return true;
    }

    /// <summary>sRGB 色彩空间（进程内共享，不释放）。帧缓冲与 CAMetalLayer 的内容都按 sRGB 解释。</summary>
    internal static IntPtr SrgbColorSpace
    {
        get
        {
            if (s_colorSpace == IntPtr.Zero)
            {
                var srgb = CG.GetConstant("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics", "kCGColorSpaceSRGB");
                s_colorSpace = srgb != IntPtr.Zero ? CG.CGColorSpaceCreateWithName(srgb) : CG.CGColorSpaceCreateDeviceRGB();
            }
            return s_colorSpace;
        }
    }

    /// <summary>
    /// 诊断：截取窗口内容区经窗口服务器合成后的像素（RGBA8 预乘，设备像素，转换回 sRGB），即用户实际看到的画面。
    /// 用于在测试与示例里自检两种呈现方式的真实输出。用 CGWindowListCreateImage 截取本进程自己的窗口（不需要屏幕录制权限）；
    /// 该 API 在新系统上已标记为弃用，不可用、窗口不在屏幕上或截取失败时返回 null。只能在主线程上调用。
    /// </summary>
    public Bitmap? CaptureContent()
    {
        if (_closed) return null;
        var pool = objc_autoreleasePoolPush();
        try
        {
            uint number = (uint)SendULong(_window, Sel("windowNumber"));
            IntPtr image;
            try
            {
                // CGRectNull + kCGWindowListOptionIncludingWindow；kCGWindowImageBoundsIgnoreFraming | kCGWindowImageBestResolution
                image = CG.CGWindowListCreateImage(new NSRect(double.PositiveInfinity, double.PositiveInfinity, 0, 0), 8, number, 1 | 8);
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
            if (image == IntPtr.Zero) return null;
            try
            {
                int w = (int)(ulong)CG.CGImageGetWidth(image), h = (int)(ulong)CG.CGImageGetHeight(image);
                var content = PixelSize.FromSize(ClientSize, RenderScale);
                if (w <= 0 || h <= 0 || content.IsEmpty) return null;
                // 截图包含标题栏：内容区在图像底部，宽度相同
                int cw = Math.Min(w, content.Width), ch = Math.Min(h, content.Height);
                var result = new Bitmap(new PixelSize(cw, ch));
                var ctx = CG.CGBitmapContextCreate(result.Address, (UIntPtr)(uint)cw, (UIntPtr)(uint)ch, (UIntPtr)8u, (UIntPtr)(uint)result.RowBytes,
                    SrgbColorSpace, CG.AlphaPremultipliedLast);
                if (ctx == IntPtr.Zero)
                {
                    result.Dispose();
                    return null;
                }
                CG.CGContextSetBlendMode(ctx, CG.BlendModeCopy);
                // 位图上下文原点在左下：整张截图的底边对齐上下文底边，标题栏落在上下文之外
                CG.CGContextDrawImage(ctx, new NSRect(0, 0, w, h), image);
                CG.CGContextRelease(ctx);
                return result;
            }
            finally
            {
                CG.CGImageRelease(image);
            }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    // ---------------------------------------------------------------- 呈现方式

    /// <summary>当前系统能否创建 CAMetalLayer（QuartzCore 随 AppKit 加载）。</summary>
    internal static bool MetalLayerSupported => s_metalLayerSupported ??= TryClass("CAMetalLayer") != IntPtr.Zero;
    static bool? s_metalLayerSupported;

    /// <summary>
    /// 切换到 GPU 呈现并返回 CAMetalLayer（渲染后端经 <see cref="IMetalLayerSurface.MetalLayer"/> 调用）。
    /// 层作为子层铺满视图的后备层（视图本身保持普通的层支持视图，事件与软件模式完全相同；切回软件时只需移除子层）；
    /// 视图的 <c>layerContentsRedrawPolicy</c> 设为 Never，AppKit 不再为它调用 <c>drawRect:</c>。层只创建一次，切回软件后再次调用会重新创建。
    /// </summary>
    IntPtr EnterMetalLayerMode()
    {
        if (_closed) throw new ObjectDisposedException(nameof(MacWindow));
        if (!_platform.Dispatcher.CheckAccess()) throw new InvalidOperationException("The Metal layer must be requested on the main thread.");
        if (_metalLayer != IntPtr.Zero) return _metalLayer;
        var cls = TryClass("CAMetalLayer");
        if (cls == IntPtr.Zero) throw new NotSupportedException("CAMetalLayer is not available on this system.");
        var pool = objc_autoreleasePoolPush();
        try
        {
            SendBool(_view, Sel("setWantsLayer:"), 1);
            var host = Send(_view, Sel("layer"));
            if (host == IntPtr.Zero) throw new NotSupportedException("The view has no backing layer.");
            var layer = Retain(Send(cls, Sel("layer")));
            if (layer == IntPtr.Zero) throw new NotSupportedException("Could not create a CAMetalLayer.");
            // 可绘制尺寸与层尺寸暂时不一致时（尺寸变化后、新帧呈现前）内容贴住左上角，不拉伸
            var gravity = CG.GetConstant(QuartzCore, "kCAGravityTopLeft");
            if (gravity != IntPtr.Zero) Send(layer, Sel("setContentsGravity:"), gravity);
            if (_liveResize) SendBool(layer, Sel("setPresentsWithTransaction:"), 1);
            // 与软件模式的 CGImage 一样标记为 sRGB：未标记的层按显示器色彩空间解释（P3 屏上颜色偏艳，两种模式不一致）
            Send(layer, Sel("setColorspace:"), SrgbColorSpace);
            // CAMetalLayer 默认 opaque = YES；逐像素透明窗口或系统材质必须显式关闭，否则透明区域在 Metal 下显示为黑底
            if (RequiresNonOpaqueSurface) SendBool(layer, Sel("setOpaque:"), 0);
            _savedRedrawPolicy = (long)SendULong(_view, Sel("layerContentsRedrawPolicy"));
            Send(_view, Sel("setLayerContentsRedrawPolicy:"), 0L); // NSViewLayerContentsRedrawNever
            Send(host, Sel("setContents:"), IntPtr.Zero); // 软件模式画过的内容不能从透明像素后面透出来
            _metalLayer = layer;
            UpdateMetalLayerGeometry();
            Send(host, Sel("addSublayer:"), layer);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
        _mode = MacPresentationMode.MetalLayer;
        _metalHasFrame = false;
        // 软件模式留下的帧缓冲不再需要
        _surface.Dispose();
        return _metalLayer;
    }

    long _savedRedrawPolicy;

    /// <summary>让 CAMetalLayer 铺满视图并跟随缩放（关闭隐式动画：尺寸变化立即生效，不做 0.25 s 的过渡）。</summary>
    void UpdateMetalLayerGeometry()
    {
        if (_metalLayer == IntPtr.Zero) return;
        var tx = Class("CATransaction");
        Send(tx, Sel("begin"));
        SendBool(tx, Sel("setDisableActions:"), 1);
        Send(_metalLayer, Sel("setFrame:"), SendRect(_view, Sel("bounds")));
        SendDoubleArg(_metalLayer, Sel("setContentsScale:"), RenderScale);
        Send(tx, Sel("commit"));
    }

    /// <summary>切回软件呈现（软件后端锁定帧缓冲时调用；例如 GPU 后端因设备丢失回退）。</summary>
    void EnterFramebufferMode()
    {
        if (_mode == MacPresentationMode.Framebuffer) return;
        _mode = MacPresentationMode.Framebuffer;
        var layer = _metalLayer;
        _metalLayer = IntPtr.Zero;
        if (layer != IntPtr.Zero)
        {
            var tx = Class("CATransaction");
            Send(tx, Sel("begin"));
            SendBool(tx, Sel("setDisableActions:"), 1);
            Send(layer, Sel("removeFromSuperlayer"));
            Send(tx, Sel("commit"));
            Release(layer); // 交换链若还持有它，由交换链释放时最终销毁
        }
        if (_closed) return;
        Send(_view, Sel("setLayerContentsRedrawPolicy:"), _savedRedrawPolicy);
        SendBool(_view, Sel("setNeedsDisplay:"), 1);
    }

    /// <summary>GPU 模式下尺寸或缩放变化（windowDidResize: / windowDidChangeBackingProperties:）。软件模式由 AppKit 调用 drawRect: 处理。</summary>
    void OnGeometryChanged()
    {
        if (_closed || _mode != MacPresentationMode.MetalLayer) return;
        UpdateMetalLayerGeometry();
        // 同步出帧。拖动缩放期间层 presentsWithTransaction，新帧与窗口的新尺寸在同一个事务里上屏；不可见时留到重新可见。
        // 通知在 OnFrame 内部到达（帧回调里改了窗口尺寸等）时不能重入出帧：登记请求，下一个节拍检测到尺寸变化
        if (_occluded || _inFrame) { RequestFrame(); return; }
        if (ClientSize != _lastSize || RenderScale != _lastScale) DispatchFrame(tick: false);
    }

    void SetLiveResize(bool active)
    {
        if (_closed || _liveResize == active) return;
        _liveResize = active;
        if (_metalLayer != IntPtr.Zero) SendBool(_metalLayer, Sel("setPresentsWithTransaction:"), active ? (byte)1 : (byte)0);
        if (!active) RequestFrame(); // 结束后按常规节拍再出一帧
    }

    const string QuartzCore = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";

    void OnWillClose()
    {
        if (_closed) return;
        _closed = true;
        _visible = false;
        if (_ownerWindow is { } owner)
        {
            if (_ownerDisabled)
            {
                _ownerDisabled = false;
                if (!owner._closed) owner.SetModalBlocked(false);
            }
            if (_attachedToOwner && !owner._closed)
                Send(owner.WindowHandle, Sel("removeChildWindow:"), _window);
            _attachedToOwner = false;
            _ownerWindow = null;
        }
        _accessibility?.Dispose(); // 释放代理元素并断开视图注册
        _accessibility = null;
        _clock?.Dispose(); // invalidate 显示链接，解除它对视图的持有
        _platform.Unregister(_window);
        _platform.Unregister(_view);
        _platform.Unregister(_delegate);
        Send(_window, Sel("setDelegate:"), IntPtr.Zero);
        Events?.OnClosed();
        _nativeViewHost?.DisposeAll();
        _surface.Dispose();

        // 先从视图后备层摘除 CAMetalLayer 再释放引用，确保交换链关闭后层及其 IOSurface 立即解除持有
        var metalLayer = _metalLayer;
        _metalLayer = IntPtr.Zero;
        if (metalLayer != IntPtr.Zero)
        {
            var tx = Class("CATransaction");
            Send(tx, Sel("begin"));
            SendBool(tx, Sel("setDisableActions:"), 1);
            Send(metalLayer, Sel("removeFromSuperlayer"));
            Send(tx, Sel("commit"));
            Release(metalLayer);
        }

        // 断开第一响应者、拖放注册、材质宿主与窗口对 AwAUIView 的引用，避免关闭后视图仍挂在层级中
        if (_window != IntPtr.Zero)
            Send(_window, Sel("makeFirstResponder:"), IntPtr.Zero);
        if (_view != IntPtr.Zero)
        {
            Send(_view, Sel("unregisterDraggedTypes"));
            Send(_view, Sel("removeFromSuperview"));
        }
        if (_glassEffectView != IntPtr.Zero)
        {
            var contentSel = Sel("setContentView:");
            if (SendByte(_glassEffectView, Sel("respondsToSelector:"), contentSel) != 0)
                Send(_glassEffectView, contentSel, IntPtr.Zero);
        }
        if (_window != IntPtr.Zero)
            Send(_window, Sel("setContentView:"), IntPtr.Zero);

        if (_visualEffectView != IntPtr.Zero)
        {
            Release(_visualEffectView);
            _visualEffectView = IntPtr.Zero;
        }
        if (_glassEffectView != IntPtr.Zero)
        {
            Release(_glassEffectView);
            _glassEffectView = IntPtr.Zero;
        }

        // 构造函数以 alloc/init 持有 _window / _view / _delegate 且关闭了 releasedWhenClosed。
        // 当前仍处于 -[NSWindow close] -> windowWillClose: 回调栈内，将释放推迟到下一轮主线程事件循环，
        // 避免在 AppKit 关闭收尾期间同步销毁窗口或当前 delegate。
        MacWindowChromeLogic.ScheduleDeferredRelease(
            ref _window,
            ref _view,
            ref _delegate,
            _platform.Dispatcher.Post,
            ReleaseClosedNativeObjects);

        _platform.OnWindowClosed(this);
    }

    static void ReleaseClosedNativeObjects(IntPtr window, IntPtr view, IntPtr windowDelegate)
    {
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (window != IntPtr.Zero) Release(window);
            if (view != IntPtr.Zero) Release(view);
            if (windowDelegate != IntPtr.Zero) Release(windowDelegate);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>
    /// 窗口表面：同时提供软件呈现的 <see cref="IFramebufferSurface"/> 与 GPU 呈现的 <see cref="IMetalLayerSurface"/>，
    /// 后端第一次使用哪种能力，窗口就切换到哪种呈现方式（见 <see cref="MacWindow"/> 的说明）。
    /// </summary>
    sealed class MacSurface : NativeSurface, IFramebufferSurface, IMetalLayerSurface, IDisposable
    {
        readonly MacWindow _owner;
        public Bitmap? Framebuffer;
        bool _hasRenderedContent;
        bool _needsFullBlit;
        bool _pendingFullBlit;
        PixelRect _pendingDamage;
        Locked? _locked;

        public MacSurface(MacWindow owner) => _owner = owner;

        internal bool HasRenderedContent => Framebuffer != null && _hasRenderedContent;

        public override PixelSize Size => PixelSize.FromSize(_owner.ClientSize, _owner.RenderScale);
        public override double Scale => _owner.RenderScale;

        public override T? GetFeature<T>() where T : class
        {
            if (typeof(T) == typeof(IMetalLayerSurface) && !MetalLayerSupported) return null;
            return this as T;
        }

        /// <summary>读取即切换到 GPU 呈现（视图上加一个 CAMetalLayer 子层）。只能在主线程上调用。</summary>
        public IntPtr MetalLayer => _owner.EnterMetalLayerMode();

        internal void MarkFullBlitPending()
        {
            _pendingFullBlit = true;
            _pendingDamage = default;
        }

        internal bool ConsumePendingBlit(out bool full, out PixelRect damage)
        {
            full = _pendingFullBlit;
            damage = _pendingDamage;
            _pendingFullBlit = false;
            _pendingDamage = default;
            return full || !damage.IsEmpty;
        }

        public ILockedFramebuffer Lock() => LockForUpdate(null);

        public ILockedFramebuffer LockForUpdate(PixelRect? damage)
        {
            _owner.EnterFramebufferMode();
            bool readOnly = damage is { IsEmpty: true };
            var size = Size;
            if (size.IsEmpty) size = new PixelSize(1, 1);
            bool recreated = Framebuffer == null || Framebuffer.Size != size;
            if (recreated)
            {
                Framebuffer?.Dispose();
                Framebuffer = new Bitmap(size);
                _hasRenderedContent = false;
                _needsFullBlit = true;
            }
            bool full = false;
            PixelRect clipped = default;
            if (!readOnly)
            {
                _hasRenderedContent = true;
                if (recreated || _needsFullBlit || damage is null)
                {
                    _pendingFullBlit = true;
                    _pendingDamage = default;
                    _needsFullBlit = false;
                    full = true;
                }
                else
                {
                    clipped = damage.Value.Intersect(new PixelRect(0, 0, Framebuffer!.Width, Framebuffer.Height));
                    if (!_pendingFullBlit && !clipped.IsEmpty)
                        _pendingDamage = _pendingDamage.IsEmpty ? clipped : _pendingDamage.Union(clipped);
                    full = _pendingFullBlit;
                }
            }
            var cached = _locked;
            Locked locked;
            if (cached is null)
            {
                locked = _locked = new Locked(_owner);
            }
            else if (!cached.InUse)
            {
                locked = cached;
            }
            else
            {
                locked = new Locked(_owner);
            }
            locked.Reset(Framebuffer!, readOnly, full, clipped);
            return locked;
        }

        public void Dispose()
        {
            Framebuffer?.Dispose();
            Framebuffer = null;
            _hasRenderedContent = false;
            _needsFullBlit = false;
        }

        sealed class Locked : ILockedFramebuffer
        {
            readonly MacWindow _owner;
            Bitmap? _bitmap;
            bool _readOnly;
            bool _full;
            PixelRect _damage;
            internal bool InUse;

            public Locked(MacWindow owner) => _owner = owner;

            public void Reset(Bitmap bitmap, bool readOnly, bool full, PixelRect damage)
            {
                _bitmap = bitmap;
                _readOnly = readOnly;
                _full = full;
                _damage = damage;
                InUse = true;
            }

            public IntPtr Address => _bitmap!.Address;
            public PixelSize Size => _bitmap!.Size;
            public int RowBytes => _bitmap!.RowBytes;
            public PixelFormat Format => _bitmap!.Format;

            // 在 drawRect: / 节拍同步呈现之外绘制时（包括 GPU 回退到软件后绘制），只需让 AppKit 在下一个显示周期呈现脏区（只读锁与重复释放不触发）
            public void Dispose()
            {
                if (!InUse) return;
                InUse = false;
                _bitmap = null;
                if (_readOnly || _owner._inDrawRect || _owner._inClockPresent) return;
                if (_full) _owner.Invalidate();
                else if (!_damage.IsEmpty) _owner.InvalidateDeviceRect(_damage);
            }
        }
    }
}
