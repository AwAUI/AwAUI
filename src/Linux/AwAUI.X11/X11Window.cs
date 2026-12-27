using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// X11 顶层窗口。M0 采用软件呈现：框架渲染到 <see cref="X11Framebuffer"/>，在帧末与 Expose 时经 XPutImage / XShmPutImage 上屏。
/// <para>
/// 帧节拍：<see cref="RequestFrame"/> 只登记需求，由 <see cref="X11Platform"/> 的循环按单调时钟（默认 60Hz）发出
/// <see cref="IWindowEvents.OnFrame"/>；窗口未映射（最小化、未显示）时暂停。没有需求时循环完全阻塞在 poll 上。
/// </para>
/// 所有成员只能在平台线程上调用（<see cref="RequestFrame"/> 除外，它会转投到平台线程）。
/// </summary>
public sealed unsafe class X11Window : WindowImpl, IWindowChrome
{
    /// <summary>Linux 桌面使用常驻的经典滚动条。</summary>
    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Classic;
    public override bool SupportsTrackpadBounce => true;

    readonly X11Platform _platform;
    readonly IntPtr _display;
    readonly ulong _window;
    readonly IntPtr _gc;
    readonly X11Framebuffer _framebuffer;
    readonly X11Surface _surface;
    readonly X11Window? _owner;
    readonly X11Visual _visual;
    readonly bool _ownsVisual;
    readonly bool _transparentRequested;
    readonly X11DragDropTarget _dragDropTarget;
    X11DragSource? _dragSource;
    X11NativeViewHostManager? _nativeViewHost;
    LinuxNativeMenuBar? _menuBar;   // 全局菜单（com.canonical.AppMenu.Registrar + dbusmenu，design/59 §4.2）
    bool _menuBarProbed;
    IntPtr _ic;
    IntPtr _icCallbacks;
    bool _onTheSpot;
    X11TextInput? _textInput;
    X11AccessibilityBridge? _accessibility;

    PixelSize _clientPx;
    /// <summary>
    /// 程序性缩放（SetClientSize）期待的目标设备尺寸。X11 无法区分配置是用户拖动还是程序请求：
    /// ConfigureNotify 命中该尺寸时视为程序性；尺寸变化又不命中时视为外部（用户 / 窗口管理器）调整。
    /// </summary>
    PixelSize? _programmaticResizeTarget;
    bool _closed;
    bool _mapped;
    bool _focused;

    // 帧调度
    bool _frameRequested;
    int _postedFrame;
    bool _inFrame;
    bool _presentPending;

    // Expose 累积的脏矩形（设备像素）
    int _exposeX0 = int.MaxValue, _exposeY0 = int.MaxValue, _exposeX1 = int.MinValue, _exposeY1 = int.MinValue;

    // 指针
    PointerButtons _buttons;
    bool _inside;
    bool _leavePending;    // 按住按钮拖出窗口：离开推迟到全部按钮抬起（与 Win32 的捕获语义一致）
    int _lastRootX, _lastRootY; // 最近一次指针事件的根窗口坐标（_NET_WM_MOVERESIZE）
    Point _lastPointerPos;      // 最近一次指针事件的逻辑坐标（交给窗口管理器拖动后补发 Cancel 用）
    TimeSpan _lastPointerTime;
    KeyModifiers _lastModifiers;
    int _input2PointerDevice;   // 最近一次 XI2 按下的主指针设备（_NET_WM_MOVERESIZE 与 XI2 拖动抓取使用）

    // 窗口模型（design/04「窗口状态与几何」）
    readonly WindowDecorations _decorations;
    WindowBackdrop _backdrop;
    WindowTheme _theme;
    Thickness _frameShadowInsets;
    double _lastGtkFrameExtentsScale;
    Point _position;
    WindowState _windowState;
    bool _topmost;
    internal bool IsDesktopLayer { get; }
    WindowInputRegion? _inputRegion;
    bool _resizable;
    readonly bool _canActivate;
    readonly bool _showActivated;
    PixelSize _normalClientPx;            // 进入全屏前的非全屏尺寸：退出全屏且 Resizable = false 时按此尺寸恢复锁定
    double? _minWidth;
    double? _minHeight;
    double? _maxWidth;
    double? _maxHeight;
    bool _startMinimized;                 // 首次映射后再发 WM_CHANGE_STATE IconicState
    (Point Position, PixelSize Size)? _fullScreenRestore; // 非 null：没有 WM 代办全屏，本窗口自行铺满了显示器
    readonly HashSet<ulong> _preMapStates = new(); // 映射前写在 _NET_WM_STATE 属性里的状态（映射后改为 ClientMessage）

    // 键盘
    readonly bool[] _keyDown = new bool[256];
    readonly bool _useInput2;
    readonly Dictionary<long, X11ScrollValuatorState> _input2Scroll = new();
    readonly Dictionary<long, float> _input2Pressure = new();
    readonly HashSet<int> _activeTouches = new();

    internal bool HasTouchOnlyPointerState => _activeTouches.Count > 0 && _buttons == PointerButtons.None;

    internal X11Window(X11Platform platform, WindowOptions options)
    {
        _platform = platform;
        _display = platform.Display;
        double scale = platform.Scale;
        var px = PixelSize.FromSize(options.Size, scale);
        if (px.IsEmpty) px = new PixelSize(Math.Max(1, px.Width), Math.Max(1, px.Height));
        _clientPx = px;
        _normalClientPx = px;
        // override_redirect 只能在首次映射前确定。普通窗口、对话框仍由窗口管理器管理。
        IsDesktopLayer = options.DesktopLayer is not null && options.Owner is null && !options.IsModal;
        _canActivate = options.CanActivate && (!IsDesktopLayer || options.DesktopLayer!.KeyboardOnDemand);
        _showActivated = options.ShowActivated && _canActivate && !IsDesktopLayer;

        // 所有者（design/04「所有者与模态」）：必须由同一个后端创建，否则按顶层窗口处理
        var owner = options.Owner as X11Window;
        if (owner is not null && !ReferenceEquals(owner.Platform, platform)) owner = null;
        _owner = owner;

        // 首次显示的几何（design/04）：Position / StartupLocation（含 CenterOwner）换算为根窗口坐标
        Rect? ownerBounds = owner is null
            ? null
            : new Rect(owner.Position.X, owner.Position.Y, owner.ClientSize.Width, owner.ClientSize.Height);
        var start = IsDesktopLayer
            ? X11WindowGeometry.ResolveDesktopPosition(options, platform.Screens)
            : X11WindowGeometry.ResolveStartupPosition(options, platform.Screens.Primary, ownerBounds);
        _position = start;
        int startX = X11WindowGeometry.ToPixelCoordinate(start.X, scale);
        int startY = X11WindowGeometry.ToPixelCoordinate(start.Y, scale);

        // 透明背景与系统背景模糊材质需要 32 位 ARGB 视觉；没有合成管理器或服务器没有该视觉时忽略，窗口保持不透明（design/04、58）
        X11Visual visual = platform.Visual;
        bool ownsVisual = false;
        bool needsArgb = X11WindowChromeLogic.RequiresArgbVisual(options.TransparentBackground, options.Backdrop);
        if (needsArgb && platform.HasCompositor)
        {
            var argb = X11Visual.TryChooseArgb(_display, platform.Screen, platform.Root);
            if (argb is not null)
            {
                visual = argb;
                ownsVisual = true;
            }
        }
        _visual = visual;
        _ownsVisual = ownsVisual;
        _transparentRequested = options.TransparentBackground;
        _decorations = options.Decorations;

        // 初始状态 / 置顶 / 任务栏可见性：映射前写入 _NET_WM_STATE 属性（EWMH 要求映射后改用 ClientMessage）
        _windowState = options.State;
        _topmost = IsDesktopLayer ? options.DesktopLayer!.Layer is DesktopLayer.Top or DesktopLayer.Overlay : options.Topmost;
        _resizable = options.Resizable;
        _minWidth = options.MinWidth;
        _minHeight = options.MinHeight;
        _maxWidth = options.MaxWidth;
        _maxHeight = options.MaxHeight;
        _startMinimized = options.State == WindowState.Minimized;
        if (options.State == WindowState.Maximized)
        {
            _preMapStates.Add(platform.NetWmStateMaximizedVert);
            _preMapStates.Add(platform.NetWmStateMaximizedHorz);
        }
        else if (options.State == WindowState.FullScreen)
        {
            _preMapStates.Add(platform.NetWmStateFullscreen);
        }
        if (options.Topmost) _preMapStates.Add(platform.NetWmStateAbove);
        if (!options.ShowInTaskbar)
        {
            _preMapStates.Add(platform.NetWmStateSkipTaskbar);
            _preMapStates.Add(platform.NetWmStateSkipPager);
        }
        // 系统模态：没有所有者时忽略
        if (options.IsModal && owner is not null && platform.NetWmStateModal != 0)
            _preMapStates.Add(platform.NetWmStateModal);

        var attributes = new XSetWindowAttributes
        {
            background_pixmap = 0,           // None：服务器不清背景，缩放时不闪烁
            border_pixel = 0,                // 非默认视觉时必须显式给出，否则 BadMatch
            bit_gravity = NorthWestGravity,  // 缩放时保留左上角内容，等待新帧
            colormap = visual.Colormap,
            override_redirect = IsDesktopLayer ? 1 : 0,
            event_mask = KeyPressMask | KeyReleaseMask | ButtonPressMask | ButtonReleaseMask | PointerMotionMask
                | EnterWindowMask | LeaveWindowMask | ExposureMask | StructureNotifyMask | FocusChangeMask | PropertyChangeMask,
        };
        _window = XCreateWindow(_display, platform.Root, startX, startY, (uint)px.Width, (uint)px.Height, 0, visual.Depth, InputOutput,
            visual.Visual, CWBackPixmap | CWBorderPixel | CWBitGravity | CWEventMask | CWColormap | CWOverrideRedirect, &attributes);
        if (_window == 0) throw new InvalidOperationException("XCreateWindow failed.");
        // XI2 选择在服务器端失败时（异步 BadValue 等）退回核心输入：此时窗口上没有 XI2 选择，服务器照常投递核心事件
        _useInput2 = platform.SelectInput2(_window, out string input2Detail);
        if (options.InputRegion is { } region) SetInputRegion(region);

        ulong deleteWindow = platform.WmDeleteWindow;
        XSetWMProtocols(_display, _window, &deleteWindow, 1);
        if (owner is not null)
        {
            // ICCCM：从属窗口总在所有者之上、随其最小化（WM_TRANSIENT_FOR 的语义）
            ulong ownerHandle = owner.Handle;
            XChangeProperty(_display, _window, platform.WmTransientFor, XA_WINDOW, 32, PropModeReplace, (byte*)&ownerHandle, 1);
        }
        SetClassHint();
        SetTitle(options.Title);
        ApplyNormalHints(options, px, startX, startY);
        if (!_canActivate)
        {
            var wmHints = new XWMHints { flags = InputHint, input = 0 };
            XSetWMHints(_display, _window, &wmHints);
        }
        if (!_showActivated && _platform.NetWmUserTime != 0)
        {
            long userTimeZero = 0;
            XChangeProperty(_display, _window, _platform.NetWmUserTime, XA_CARDINAL, 32, PropModeReplace, (byte*)&userTimeZero, 1);
        }
        if (_preMapStates.Count > 0) WritePreMapStates();
        if (options.Icon is Bitmap icon) SetIcon(icon);
        if (options.Theme != WindowTheme.System) _ = ApplyThemeCore(options.Theme);
        if (options.Backdrop != WindowBackdrop.None) _ = ApplyBackdropCore(options.Backdrop);
        if (options.Decorations != WindowDecorations.System)
        {
            // Motif 提示：窗口管理器不画标题栏与边框（必须在 map 之前设置）。未识别的 WM 仍可能加边框。
            long* hints = stackalloc long[5];
            hints[0] = MwmHintsDecorations; // flags
            hints[1] = 0;                   // functions
            hints[2] = 0;                   // decorations = 0
            hints[3] = 0;                   // input_mode
            hints[4] = 0;                   // status
            XChangeProperty(_display, _window, _platform.MotifWmHints, _platform.MotifWmHints, 32, PropModeReplace,
                (byte*)hints, 5);
        }

        platform.Screens.Changed += OnScreensChanged;
        _gc = XCreateGC(_display, _window, 0, null);
        _ic = platform.CreateInputContext(_window, out _icCallbacks, out _onTheSpot);
        _framebuffer = new X11Framebuffer(platform, _window, _gc, _visual);
        _surface = new X11Surface(this);
        _dragDropTarget = new X11DragDropTarget(this);
        XFlush(_display);
        // AT-SPI2 桥（design/10）：连接失败时返回 null，框架因此不会构建语义树
        _accessibility = X11AccessibilityBridge.TryCreate(this, platform.Dispatcher, out string a11yStatus);
        if (LinuxDiagnosticsLog.IsEnabled)
        {
            LinuxDiagnosticsLog.Write("AwAUI.X11", string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"window 0x{_window:x} size={px.Width}x{px.Height} input={input2Detail} visual depth={_visual.Depth}{(ownsVisual ? " (ARGB)" : "")} transparentRequested={_transparentRequested} decorations={options.Decorations} shm={(_platform.ShmAvailable ? "yes" : "no")} xic={(_ic != IntPtr.Zero ? (_onTheSpot ? "on-the-spot" : "root") : "none")} a11y={a11yStatus}"));
        }
    }

    public override NativeSurface Surface => _surface;

    public override Size ClientSize => new((float)(_clientPx.Width / RenderScale), (float)(_clientPx.Height / RenderScale));

    /// <summary>
    /// 程序性设置客户区尺寸（SizeToContent 等）：XResizeWindow 只是请求，窗口管理器可依据
    /// 尺寸约束（XSizeHints）或平铺策略改写到别的尺寸；实际结果经 ConfigureNotify → OnResized 上报。
    /// </summary>
    public override void SetClientSize(Size size)
    {
        if (_closed || IsFillingScreen) return;
        double scale = RenderScale;
        var px = new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)));
        if (px == _clientPx) return;
        _programmaticResizeTarget = px;
        XResizeWindow(_display, _window, (uint)px.Width, (uint)px.Height);
        XFlush(_display);
    }

    public override double RenderScale => _platform.Scale;

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(StorageProvider)) return StorageProvider as T;
        if (typeof(T) == typeof(DragSource)) return (T)(object)(_dragSource ??= new X11DragSource(this));
        if (typeof(T) == typeof(NativeViewHostManager)) return (T)(object)(_nativeViewHost ??= new X11NativeViewHostManager(this));
        if (typeof(T) == typeof(NativeMenuBar) || typeof(T) == typeof(LinuxNativeMenuBar)) return GetGlobalMenuBar() as T;
        return base.GetFeature<T>() ?? _platform.AppearancePreference as T ?? _platform.ReducedMotionPreference as T;
    }

    /// <summary>
    /// 全局菜单栏：会话总线上有 <c>com.canonical.AppMenu.Registrar</c>（KDE 全局菜单、vala-panel-appmenu 等）时，
    /// 以 dbusmenu 导出并按 XID 登记；没有注册器时为 null（应用自行在窗口内绘制菜单）。每个窗口只探测一次，
    /// 进程内首次探测失败后其余窗口不再重复连接总线。
    /// </summary>
    LinuxNativeMenuBar? GetGlobalMenuBar()
    {
        if (_menuBarProbed || _closed || _window == 0) return _menuBar;
        _menuBarProbed = true;
        if (_platform.GlobalMenuAvailable == false) return null;
        _menuBar = LinuxNativeMenuBar.TryCreate(_platform.Dispatcher, unchecked((uint)_window));
        _platform.GlobalMenuAvailable = _menuBar is not null;
        return _menuBar;
    }

    /// <summary>顶层 X11 Window ID（原生子视图嵌入宿主使用）。</summary>
    public ulong WindowHandle => _window;

    /// <summary>X11 Display 句柄（原生子视图嵌入宿主使用）。</summary>
    public IntPtr DisplayHandle => _display;

    /// <inheritdoc />
    public override PlatformHandle? TryGetPlatformHandle() =>
        !_closed && _window != 0 ? new PlatformHandle(unchecked((IntPtr)(long)_window), "XID", _display) : null;

    /// <summary>所属 <see cref="X11Platform"/> 实例（供外部事件泵注册使用）。</summary>
    public X11Platform HostPlatform => _platform;

    internal X11Platform Platform => _platform;

    /// <summary>窗口是否已销毁（拖动源在开始前检查）。</summary>
    internal bool IsClosed => _closed;

    /// <summary>所有者窗口（WM_TRANSIENT_FOR）；它不是从属窗口，或不是同一个后端时为 null。</summary>
    internal X11Window? OwnerWindow => _owner;

    /// <summary>最近一次指针事件的根窗口坐标（拖动源用）。</summary>
    internal int LastRootX => _lastRootX;
    internal int LastRootY => _lastRootY;

    /// <summary>本窗口是否启用了 XInput2 指针事件路径（拖动源据此匹配 XI2 / 核心抓取路径）。</summary>
    internal bool UsesInput2 => _useInput2;

    /// <summary>最近一次记录的 XI2 主指针设备 ID（用于 XIGrabDevice / XIUngrabDevice）。</summary>
    internal int Input2PointerDevice => _input2PointerDevice;

    /// <summary>最近一次输入事件携带的键盘修饰键（拖动源用于解析 Copy/Move/Link 请求动作）。</summary>
    internal KeyModifiers LastModifiers => _lastModifiers;

    /// <summary>本窗口正在进行的平台拖动的数据；同窗口拖放的目标直接取用（未拖动时为 null）。</summary>
    internal DataTransfer? ActiveDragData => _dragSource?.ActiveDragData;

    // ------------------------------------------------------------ 窗口模型（design/04）

    /// <summary>窗口左上角在根窗口中的逻辑坐标；首次映射使用请求的位置，之后跟随 ConfigureNotify。</summary>
    public override Point Position => _position;

    public override WindowState WindowState => _windowState;

    public override bool Topmost
    {
        get => _topmost;
        set => SetTopmost(value);
    }

    public override bool IsActive => _focused;

    /// <summary>桌面窗口没有刘海或软键盘占位。</summary>
    public override Thickness SafeAreaInsets => Thickness.Zero;

    public override Screens Screens => _platform.Screens;

    public override NotificationService? Notifications => _platform.Notifications;

    public override bool IsVisible => _mapped && !_closed;

    LinuxStorageProvider? _storageProvider;
    public override StorageProvider StorageProvider => _storageProvider ??= new LinuxStorageProvider($"x11:{_window:x}");

    public override Launcher Launcher => _platform.Launcher;

    void PostInputRegion(WindowInputRegion? region) => _platform.Dispatcher.Post(() => SetInputRegion(region));

    public override bool SetInputRegion(WindowInputRegion? region)
    {
        if (_closed || !_platform.SupportsInputRegion) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostInputRegion(region);
            return true;
        }
        if (Equals(_inputRegion, region)) return true;
        _inputRegion = region;
        XShape.SetInput(_display, _window, region, RenderScale);
        XFlush(_display);
        return true;
    }

    public override void SetPosition(Point position)
    {
        if (_closed || IsFillingScreen) return;
        int x = X11WindowGeometry.ToPixelCoordinate(position.X, RenderScale);
        int y = X11WindowGeometry.ToPixelCoordinate(position.Y, RenderScale);
        if (IsDesktopLayer && x == X11WindowGeometry.ToPixelCoordinate(_position.X, RenderScale)
            && y == X11WindowGeometry.ToPixelCoordinate(_position.Y, RenderScale)) return;
        _position = position;
        XMoveWindow(_display, _window, x, y);
        XFlush(_display);
    }

    public override void SetWindowState(WindowState state)
    {
        if (_closed) return;
        bool wasFullScreen = _windowState == WindowState.FullScreen;
        switch (state)
        {
            case WindowState.Normal:
                _startMinimized = false;
                if (_mapped)
                {
                    RequestNetWmState(_platform.NetWmStateFullscreen, false);
                    RequestMaximized(false);
                    if (_windowState == WindowState.Minimized)
                    {
                        XMapWindow(_display, _window);
                        Activate();
                    }
                }
                else
                {
                    _preMapStates.Remove(_platform.NetWmStateFullscreen);
                    _preMapStates.Remove(_platform.NetWmStateMaximizedVert);
                    _preMapStates.Remove(_platform.NetWmStateMaximizedHorz);
                    WritePreMapStates();
                }
                LeaveFullScreenFallback();
                UpdateState(WindowState.Normal);
                if (wasFullScreen) ApplyRuntimeSizeHints(_normalClientPx);
                break;
            case WindowState.Minimized:
                if (_mapped) SendRootClientMessage(_platform.WmChangeState, IconicState, 0, 0, 0, 0);
                else _startMinimized = true;
                UpdateState(WindowState.Minimized);
                if (wasFullScreen) ApplyRuntimeSizeHints(_normalClientPx);
                break;
            case WindowState.Maximized:
                _startMinimized = false;
                if (_mapped)
                {
                    RequestNetWmState(_platform.NetWmStateFullscreen, false);
                    RequestMaximized(true);
                }
                else
                {
                    _preMapStates.Remove(_platform.NetWmStateFullscreen);
                    _preMapStates.Add(_platform.NetWmStateMaximizedVert);
                    _preMapStates.Add(_platform.NetWmStateMaximizedHorz);
                    WritePreMapStates();
                }
                LeaveFullScreenFallback();
                UpdateState(WindowState.Maximized);
                if (wasFullScreen) ApplyRuntimeSizeHints(_normalClientPx);
                break;
            case WindowState.FullScreen:
                _startMinimized = false;
                if (!wasFullScreen) _normalClientPx = _clientPx;
                UpdateState(WindowState.FullScreen);
                // 先解除 WM_NORMAL_HINTS 固定尺寸约束，再发送全屏请求（兼容 ukwm / Kylin UKUI 等严格重父化 WM）
                ApplyRuntimeSizeHints();
                if (_mapped)
                {
                    RequestMaximized(false);
                    RequestNetWmState(_platform.NetWmStateFullscreen, true);
                    if (!_platform.WindowManagerSupportsFullScreen)
                    {
                        WriteFullScreenState(true);
                        FillScreen();
                    }
                }
                else
                {
                    _preMapStates.Remove(_platform.NetWmStateMaximizedVert);
                    _preMapStates.Remove(_platform.NetWmStateMaximizedHorz);
                    _preMapStates.Add(_platform.NetWmStateFullscreen);
                    WritePreMapStates();
                }
                break;
        }
        XFlush(_display);
    }

    public override void Activate()
    {
        if (_closed || !_canActivate) return;
        // EWMH：l0 = 来源（1 = 应用），l1 = 时间戳（选择协议要求真实时间，没有输入事件时为 0）
        SendRootClientMessage(_platform.NetActiveWindow, NetWmMoveresizeSourceApplication, (long)_platform.LastEventTime, 0, 0, 0);
        FocusWithoutWindowManager();
        XFlush(_display);
    }

    /// <summary>
    /// 没有窗口管理器时没人分配焦点：停留在 PointerRoot 上按键虽然能收到，但窗口永远不会激活，输入法也拿不到焦点。
    /// </summary>
    void FocusWithoutWindowManager()
    {
        // 只对可见窗口调用 XSetInputFocus（否则 BadMatch）
        if (!_mapped || IsDesktopLayer || _platform.HasWindowManager) return;
        XSetInputFocus(_display, _window, RevertToPointerRoot, CurrentTime);
    }

    // ------------------------------------------------------------ 无 WM 时的全屏

    bool IsFillingScreen => _fullScreenRestore is not null && _windowState == WindowState.FullScreen;

    /// <summary>
    /// 没有支持 EWMH 全屏的窗口管理器（kiosk 常见的裸 X 会话）时 <c>_NET_WM_STATE</c> 无人处理，
    /// 由本窗口直接铺满所在显示器。
    /// </summary>
    void FillScreen()
    {
        _fullScreenRestore ??= (_position, _normalClientPx);
        var window = new Rect(_position.X, _position.Y, ClientSize.Width, ClientSize.Height);
        var (x, y, width, height) = X11WindowGeometry.ResolveFullScreenBounds(_platform.Screens, window, RenderScale);
        // 自行铺满与还原不是用户拖动，不能触发 OnUserResize 并停用 SizeToContent。
        var size = new PixelSize(width, height);
        if (_clientPx != size) _programmaticResizeTarget = size;
        XMoveResizeWindow(_display, _window, x, y, (uint)width, (uint)height);
        XRaiseWindow(_display, _window);
        XFlush(_display);
    }

    void LeaveFullScreenFallback()
    {
        if (_fullScreenRestore is not { } restore) return;
        _fullScreenRestore = null;
        if (_mapped) WriteFullScreenState(false);
        if (_clientPx != restore.Size) _programmaticResizeTarget = restore.Size;
        XMoveResizeWindow(_display, _window,
            X11WindowGeometry.ToPixelCoordinate(restore.Position.X, RenderScale),
            X11WindowGeometry.ToPixelCoordinate(restore.Position.Y, RenderScale),
            (uint)restore.Size.Width, (uint)restore.Size.Height);
    }

    /// <summary>没有 WM 处理 ClientMessage 时由客户端自己维护属性，之后启动的 WM 与状态回读都以它为准。</summary>
    void WriteFullScreenState(bool fullScreen)
    {
        ulong atom = _platform.NetWmStateFullscreen;
        if (fullScreen) _preMapStates.Add(atom);
        else _preMapStates.Remove(atom);
        var atoms = new List<ulong>(ReadAtomList(_platform.NetWmState));
        atoms.Remove(atom);
        if (fullScreen) atoms.Add(atom);
        fixed (ulong* data = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(atoms))
            XChangeProperty(_display, _window, _platform.NetWmState, XA_ATOM, 32, PropModeReplace, (byte*)data, atoms.Count);
    }

    void OnScreensChanged()
    {
        if (!_closed && IsFillingScreen) FillScreen();
    }

    void SetTopmost(bool value)
    {
        if (_closed) return;
        if (_topmost == value) return;
        _topmost = value;
        if (IsDesktopLayer)
        {
            if (value) XRaiseWindow(_display, _window);
            else XLowerWindow(_display, _window);
            XFlush(_display);
            return;
        }
        if (_mapped)
        {
            RequestNetWmState(_platform.NetWmStateAbove, value);
            XFlush(_display);
        }
        else
        {
            if (value) _preMapStates.Add(_platform.NetWmStateAbove);
            else _preMapStates.Remove(_platform.NetWmStateAbove);
            WritePreMapStates();
        }
    }

    // EWMH §5.7 允许一次改变两个状态。分开发送时，Xfwm4 可能在处理第二条消息时撤销最大化。
    void RequestMaximized(bool maximized) =>
        RequestNetWmState(_platform.NetWmStateMaximizedVert, maximized, _platform.NetWmStateMaximizedHorz);

    void RequestNetWmState(ulong atom, bool add, ulong secondAtom = 0)
    {
        if (atom == 0) return;
        SendRootClientMessage(_platform.NetWmState, add ? NetWmStateAdd : NetWmStateRemove, (long)atom, (long)secondAtom,
            NetWmMoveresizeSourceApplication, 0);
    }

    void UpdateState(WindowState state)
    {
        if (_windowState == state) return;
        _windowState = state;
        (Events as IWindowStateEvents)?.OnWindowStateChanged(state);
    }

    void RefreshStateFromProperties()
    {
        if (IsDesktopLayer) return;
        var atoms = ReadAtomList(_platform.NetWmState);
        bool fullscreen = ContainsAtom(atoms, _platform.NetWmStateFullscreen);
        bool maximized = ContainsAtom(atoms, _platform.NetWmStateMaximizedVert)
            && ContainsAtom(atoms, _platform.NetWmStateMaximizedHorz);
        _topmost = ContainsAtom(atoms, _platform.NetWmStateAbove);

        int? wmState = ReadWmState();
        WindowState state;
        if (wmState == IconicState) state = WindowState.Minimized;
        else if (fullscreen) state = WindowState.FullScreen;
        else if (maximized) state = WindowState.Maximized;
        else state = WindowState.Normal;
        bool wasFullScreen = _windowState == WindowState.FullScreen;
        bool fullScreenChanged = wasFullScreen != (state == WindowState.FullScreen);
        if (state == WindowState.FullScreen && !wasFullScreen)
            _normalClientPx = _clientPx;
        UpdateState(state);
        if (fullScreenChanged) ApplyRuntimeSizeHints(wasFullScreen ? _normalClientPx : null);
    }

    static bool ContainsAtom(ulong[] atoms, ulong atom)
    {
        if (atom == 0) return false;
        foreach (var value in atoms)
            if (value == atom) return true;
        return false;
    }

    /// <summary>读取窗口上的 32 位 ATOM 列表属性（最多 64 项）；属性不存在或格式不符时返回空数组。</summary>
    ulong[] ReadAtomList(ulong property)
    {
        ulong actualType, nitems, bytesAfter;
        int format;
        byte* data = null;
        int status = XGetWindowProperty(_display, _window, property, 0, 64, 0, XA_ATOM,
            &actualType, &format, &nitems, &bytesAfter, &data);
        try
        {
            if (status != 0 || data == null || format != 32 || nitems == 0) return Array.Empty<ulong>();
            int n = (int)Math.Min(nitems, 64UL);
            var values = new ulong[n];
            long* p = (long*)data;
            for (int i = 0; i < n; i++) values[i] = (ulong)p[i];
            return values;
        }
        finally
        {
            if (data != null) XFree(data);
        }
    }

    /// <summary>读取 ICCCM 的 <c>WM_STATE</c>（[state, icon_window]）；窗口管理器未设置时为 null。</summary>
    int? ReadWmState()
    {
        ulong actualType, nitems, bytesAfter;
        int format;
        byte* data = null;
        int status = XGetWindowProperty(_display, _window, _platform.WmState, 0, 2, 0, AnyPropertyType,
            &actualType, &format, &nitems, &bytesAfter, &data);
        try
        {
            if (status != 0 || data == null || format != 32 || nitems == 0) return null;
            return (int)((long*)data)[0];
        }
        finally
        {
            if (data != null) XFree(data);
        }
    }

    void ApplyNormalHints(WindowOptions options, PixelSize px, int startX, int startY)
    {
        var hints = new XSizeHints();
        long flags = 0;
        bool hasExplicitPosition = options.StartupLocation == WindowStartupLocation.Manual && options.Position.HasValue;
        bool positioned = hasExplicitPosition || options.StartupLocation != WindowStartupLocation.Manual;
        if (positioned)
        {
            flags |= hasExplicitPosition ? USPosition : PPosition;
            hints.x = startX;
            hints.y = startY;
        }

        var constraints = X11WindowGeometry.ComputeSizeConstraints(
            options.Resizable, options.State, px,
            options.MinWidth, options.MinHeight, options.MaxWidth, options.MaxHeight, RenderScale);
        if (constraints.HasMin)
        {
            flags |= PMinSize;
            hints.min_width = constraints.MinWidth;
            hints.min_height = constraints.MinHeight;
        }
        if (constraints.HasMax)
        {
            flags |= PMaxSize;
            hints.max_width = constraints.MaxWidth;
            hints.max_height = constraints.MaxHeight;
        }
        if (flags == 0) return;
        hints.flags = flags;
        XSetWMNormalHints(_display, _window, &hints);
    }

    void ApplyRuntimeSizeHints(PixelSize? overrideClientPx = null)
    {
        if (_closed) return;
        var hints = new XSizeHints();
        long flags = 0;
        var basePx = overrideClientPx ?? _clientPx;
        var constraints = X11WindowGeometry.ComputeSizeConstraints(
            _resizable, _windowState, basePx,
            _minWidth, _minHeight, _maxWidth, _maxHeight, RenderScale);
        if (constraints.HasMin)
        {
            flags |= PMinSize;
            hints.min_width = constraints.MinWidth;
            hints.min_height = constraints.MinHeight;
        }
        if (constraints.HasMax)
        {
            flags |= PMaxSize;
            hints.max_width = constraints.MaxWidth;
            hints.max_height = constraints.MaxHeight;
        }
        hints.flags = flags;
        XSetWMNormalHints(_display, _window, &hints);
        XFlush(_display);
    }

    /// <summary>映射前把状态原子写进 <c>_NET_WM_STATE</c>；没有状态时删除属性。</summary>
    void WritePreMapStates()
    {
        if (_preMapStates.Count == 0)
        {
            XDeleteProperty(_display, _window, _platform.NetWmState);
            return;
        }
        long* data = stackalloc long[_preMapStates.Count];
        int i = 0;
        foreach (var atom in _preMapStates) data[i++] = (long)atom;
        XChangeProperty(_display, _window, _platform.NetWmState, XA_ATOM, 32, PropModeReplace, (byte*)data, i);
    }

    /// <summary>把位图转为 <c>_NET_WM_ICON</c>（ARGB 像素，32 位 CARDINAL）；传 <c>null</c> 删除自定义图标属性。超过约 1M 像素时跳过。</summary>
    public override void SetIcon(Bitmap? icon)
    {
        if (_closed || _window == 0) return;
        if (icon is null)
        {
            XDeleteProperty(_display, _window, _platform.NetWmIcon);
            XFlush(_display);
            return;
        }
        int width = icon.Width, height = icon.Height;
        if (width <= 0 || height <= 0 || (long)width * height > 1 << 20) return;
        byte[] rgba = icon.ToRgbaUnpremultiplied();
        int pixels = width * height;
        var data = new long[pixels + 2];
        data[0] = width;
        data[1] = height;
        for (int i = 0, o = 0; i < pixels; i++, o += 4)
            data[i + 2] = ((long)rgba[o + 3] << 24) | ((long)rgba[o] << 16) | ((long)rgba[o + 1] << 8) | rgba[o + 2];
        fixed (long* p = data)
            XChangeProperty(_display, _window, _platform.NetWmIcon, XA_CARDINAL, 32, PropModeReplace, (byte*)p, data.Length);
        XFlush(_display);
    }

    /// <summary>X 窗口 ID（XID）。</summary>
    public ulong Handle => _window;

    /// <summary>Display* 句柄（输入法换算根窗口坐标时需要）。</summary>
    internal IntPtr Display => _display;

    /// <summary>屏幕根窗口 XID（XNSpotLocation 等根窗口坐标的参照）。</summary>
    internal ulong RootWindow => _platform.Root;

    /// <summary>客户区尺寸（设备像素）。</summary>
    public PixelSize ClientPixelSize => _clientPx;

    /// <summary>当前帧缓冲是否经 MIT-SHM 呈现（诊断用）。</summary>
    public bool UsesSharedMemory => _framebuffer.UsesSharedMemory;

    /// <summary>窗口是否使用 X 输入法上下文（否则文本输入走 XLookupString）。</summary>
    public bool HasInputContext => _ic != IntPtr.Zero;

    /// <summary>输入法桥（XIM）。</summary>
    public override TextInputMethod TextInput => _textInput ??= new X11TextInput(this);

    /// <summary>平台剪贴板（CLIPBOARD 选择）。</summary>
    public override Clipboard Clipboard => _platform.Clipboard;

    /// <summary>AT-SPI2 无障碍桥；无障碍总线不可用时为 null。</summary>
    public override AccessibilityBridge? Accessibility => _accessibility;

    internal IntPtr InputContext => _closed ? IntPtr.Zero : _ic;

    /// <summary>输入上下文使用 on-the-spot 预编辑（XIMPreeditCallbacks）。</summary>
    internal bool PreeditCallbacks => _onTheSpot && _ic != IntPtr.Zero;

    internal void OnPreedit(int kind, IntPtr callData)
    {
        if (!_closed) ((X11TextInput)TextInput).OnPreedit(kind, callData);
    }

    internal bool WantsFrame => _frameRequested && _mapped && !_closed;

    public override void Show()
    {
        if (_closed) return;
        if (!_showActivated && _platform.NetWmUserTime != 0)
        {
            long userTimeZero = 0;
            XChangeProperty(_display, _window, _platform.NetWmUserTime, XA_CARDINAL, 32, PropModeReplace, (byte*)&userTimeZero, 1);
        }
        if (_windowState == WindowState.FullScreen && !IsDesktopLayer && !_platform.WindowManagerSupportsFullScreen)
            FillScreen(); // 映射前就铺满，首帧即全屏尺寸
        XMapWindow(_display, _window);
        if (IsDesktopLayer)
        {
            if (_topmost) XRaiseWindow(_display, _window);
            else XLowerWindow(_display, _window);
        }
        else if (_startMinimized)
        {
            // ICCCM 没有「以图标状态映射」的请求；映射后立即请求窗口管理器最小化
            _startMinimized = false;
            SendRootClientMessage(_platform.WmChangeState, IconicState, 0, 0, 0, 0);
        }
        XFlush(_display);
    }

    public override void Hide()
    {
        if (_closed || _window == 0) return;
        _dragSource?.Cancel();
        _mapped = false;
        XUnmapWindow(_display, _window);
        XFlush(_display);
    }

    public override void Close()
    {
        if (_closed) return;
        Destroy();
    }

    // ------------------------------------------------------------ 自绘标题栏（design/04）

    public void BeginDragMove()
    {
        if (_closed) return;
        // EWMH：把移动交给窗口管理器；坐标用最近一次指针事件的根窗口坐标
        ReleasePointerForWindowManager();
        SendRootClientMessage(_platform.NetWmMoveresize, _lastRootX, _lastRootY,
            NetWmMoveresizeMove, 1 /* button 1 */, NetWmMoveresizeSourceApplication);
    }

    /// <summary>
    /// EWMH _NET_WM_MOVERESIZE：「The Client MUST release all grabs prior to sending such message」。按下按钮时服务器为本客户端
    /// 激活了隐式指针抓取（核心与 XI2 投递都会），不释放则窗口管理器的主动抓取失败（AlreadyGrabbed），拖动不开始，
    /// 或者窗口管理器拿到抓取后按钮抬起不再送到本窗口。做法与 GTK（gdk_seat_ungrab）/ Qt（xcb_ungrab_pointer）一致：
    /// <list type="bullet">
    /// <item><c>XUngrabPointer(CurrentTime)</c> 释放 ClientPointer 主设备上本客户端的抓取（隐式抓取也是 deviceGrab）；</item>
    /// <item>XI2 下再对产生这次按下的主指针设备 <c>XIUngrabDevice</c>（多主设备 / MPX 时它不一定是 ClientPointer）。</item>
    /// </list>
    /// 两个请求与随后的 ClientMessage 在同一连接上按序处理，窗口管理器收到消息时抓取已释放。之后的 ButtonRelease 归窗口管理器，
    /// 本窗口收不到：立即清除按下状态，并在当前指针事件派发结束后补发一次 Cancel（与 macOS / Win32 后端的约定一致，见 IWindowChrome）。
    /// </summary>
    void ReleasePointerForWindowManager()
    {
        XUngrabPointer(_display, CurrentTime);
        if (_useInput2 && X11Input2Logic.IsSpecificDeviceId(_input2PointerDevice))
        {
            try { Xi.XIUngrabDevice(_display, _input2PointerDevice, CurrentTime); }
            catch (EntryPointNotFoundException) { }
        }
        XFlush(_display);

        CancelActivePointerState();
    }

    /// <summary>
    /// 拖动在按钮未抬起时被取消（如 Escape）释放了指针抓取：若指针位于窗口外，后续 ButtonRelease 不会再送达本窗口，
    /// 因此立即清除按下与推迟离开状态并异步补发 Cancel，保证下次拖动干净启动。
    /// </summary>
    internal void OnDragGrabCancelled() => CancelActivePointerState();

    void CancelActivePointerState()
    {
        _leavePending = false;
        if (_buttons == PointerButtons.None) return;
        _buttons = PointerButtons.None;
        var pos = _lastPointerPos;
        var time = _lastPointerTime;
        // 投递而不是同步派发：可能在按下/按键处理器内触发，Cancel 排在当前事件派发结束之后
        _platform.Dispatcher.Post(() =>
        {
            if (_closed) return;
            Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Cancel, PointerType.Mouse, 0, pos,
                PointerButtons.None, PointerButtons.None, KeyModifiers.None, time, 0f));
        });
    }

    public void Minimize()
    {
        if (_closed) return;
        // ICCCM WM_CHANGE_STATE → IconicState
        SendRootClientMessage(_platform.WmChangeState, IconicState, 0, 0, 0, 0);
    }

    public void ToggleMaximize()
    {
        if (_closed) return;
        SetWindowState(_windowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
    }

    public bool IsMaximized => _windowState == WindowState.Maximized;

    public override WindowCapabilities Capabilities =>
        (IsDesktopLayer
            ? WindowCapabilities.DesktopLayer | WindowCapabilities.MultipleWindows | WindowCapabilities.ClientPositioning
              | WindowCapabilities.ClientResizing | WindowCapabilities.Topmost | WindowCapabilities.HideWithoutDestroy
            : WindowCapabilities.StandardDesktop)
        | (_platform.SupportsInputRegion ? WindowCapabilities.InputRegion : WindowCapabilities.None)
        | WindowCapabilities.NoActivate
        | WindowCapabilities.NativeCaptionHitTest
        | WindowCapabilities.ExtendedClientArea
        | (X11WindowChromeLogic.SupportsThemeOverride(_platform.GtkThemeVariant)
            ? WindowCapabilities.WindowThemeOverride
            : WindowCapabilities.None)
        | ((_transparentRequested ? _ownsVisual : _platform.HasCompositor)
            ? WindowCapabilities.TransparentBackground
            : WindowCapabilities.None)
        | (_ownsVisual && _platform.HasCompositor && _platform.KdeNetWmBlurBehindRegion != 0
            ? WindowCapabilities.SystemBackdrop
            : WindowCapabilities.None);

    public override bool UsesClientSideDecorations => _decorations != WindowDecorations.System;

    public override WindowTheme Theme => _theme;

    public override bool SetTheme(WindowTheme theme)
    {
        if (_closed || !X11WindowChromeLogic.SupportsThemeOverride(_platform.GtkThemeVariant)) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetTheme(theme));
            return true;
        }
        if (_theme == theme) return true;
        return ApplyThemeCore(theme);
    }

    public override WindowBackdrop Backdrop => _backdrop;

    public override bool SetBackdrop(WindowBackdrop backdrop)
    {
        if (_closed) return false;
        if (backdrop != WindowBackdrop.None
            && !X11WindowChromeLogic.ShouldEnableBlurBehind(backdrop, _platform.HasCompositor, _ownsVisual))
            return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetBackdrop(backdrop));
            return true;
        }
        if (_backdrop == backdrop) return true;
        return ApplyBackdropCore(backdrop);
    }

    public override Thickness FrameShadowInsets => _frameShadowInsets;

    public override bool SetFrameShadowInsets(Thickness insets)
    {
        if (_closed || _platform.GtkFrameExtents == 0) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            _platform.Dispatcher.Post(() => SetFrameShadowInsets(insets));
            return true;
        }
        _frameShadowInsets = insets;
        ApplyFrameShadowInsetsCore(insets);
        return true;
    }

    void ApplyFrameShadowInsetsCore(Thickness insets)
    {
        if (_closed || _platform.GtkFrameExtents == 0) return;
        double scale = RenderScale;
        _lastGtkFrameExtentsScale = scale;
        var (left, right, top, bottom) = X11WindowChromeLogic.ComputeGtkFrameExtents(insets, scale);
        if (left == 0 && right == 0 && top == 0 && bottom == 0)
        {
            XDeleteProperty(_display, _window, _platform.GtkFrameExtents);
        }
        else
        {
            long* extents = stackalloc long[4];
            extents[0] = left;
            extents[1] = right;
            extents[2] = top;
            extents[3] = bottom;
            XChangeProperty(_display, _window, _platform.GtkFrameExtents, XA_CARDINAL, 32, PropModeReplace, (byte*)extents, 4);
        }
        XFlush(_display);
    }

    internal void RefreshFrameShadowInsetsIfScaleChanged()
    {
        if (!_closed && X11WindowChromeLogic.ShouldRefreshGtkFrameExtents(_frameShadowInsets, _lastGtkFrameExtentsScale, RenderScale))
            ApplyFrameShadowInsetsCore(_frameShadowInsets);
    }

    bool ApplyThemeCore(WindowTheme theme)
    {
        if (_platform.GtkThemeVariant == 0) return false;
        string? variant = X11WindowChromeLogic.ResolveGtkThemeVariant(theme);
        if (variant is null)
        {
            XDeleteProperty(_display, _window, _platform.GtkThemeVariant);
        }
        else
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(variant);
            fixed (byte* p = bytes)
                XChangeProperty(_display, _window, _platform.GtkThemeVariant, _platform.Utf8String, 8, PropModeReplace, p, bytes.Length);
        }
        _theme = theme;
        XFlush(_display);
        return true;
    }

    bool ApplyBackdropCore(WindowBackdrop backdrop)
    {
        if (_platform.KdeNetWmBlurBehindRegion == 0) return false;
        if (backdrop == WindowBackdrop.None)
        {
            XDeleteProperty(_display, _window, _platform.KdeNetWmBlurBehindRegion);
            _backdrop = WindowBackdrop.None;
            XFlush(_display);
            return true;
        }
        if (!X11WindowChromeLogic.ShouldEnableBlurBehind(backdrop, _platform.HasCompositor, _ownsVisual))
            return false;
        long zero = 0;
        XChangeProperty(_display, _window, _platform.KdeNetWmBlurBehindRegion, XA_CARDINAL, 32, PropModeReplace, (byte*)&zero, 1);
        _backdrop = backdrop;
        XFlush(_display);
        return true;
    }

    public override void SetSizeConstraints(double? minWidth, double? minHeight, double? maxWidth, double? maxHeight)
    {
        if (_closed) return;
        _minWidth = minWidth;
        _minHeight = minHeight;
        _maxWidth = maxWidth;
        _maxHeight = maxHeight;
        ApplyRuntimeSizeHints();
    }

    public override void SetResizable(bool resizable)
    {
        if (_closed || _resizable == resizable) return;
        _resizable = resizable;
        ApplyRuntimeSizeHints();
    }

    public override bool BeginDragResize(WindowResizeEdge edge)
    {
        if (_closed) return false;
        // EWMH _NET_WM_MOVERESIZE 方向码：0=TopLeft, 1=Top, 2=TopRight, 3=Right, 4=BottomRight, 5=Bottom, 6=BottomLeft, 7=Left
        long direction = edge switch
        {
            WindowResizeEdge.NorthWest => 0,
            WindowResizeEdge.North => 1,
            WindowResizeEdge.NorthEast => 2,
            WindowResizeEdge.East => 3,
            WindowResizeEdge.SouthEast => 4,
            WindowResizeEdge.South => 5,
            WindowResizeEdge.SouthWest => 6,
            WindowResizeEdge.West => 7,
            _ => -1,
        };
        if (direction < 0) return false;
        ReleasePointerForWindowManager();
        SendRootClientMessage(_platform.NetWmMoveresize, _lastRootX, _lastRootY,
            direction, 1 /* button 1 */, NetWmMoveresizeSourceApplication);
        return true;
    }

    public override void RequestAttention(WindowAttentionKind kind)
    {
        if (_closed || _platform.NetWmState == 0 || _platform.NetWmStateDemandsAttention == 0) return;
        long action = kind == WindowAttentionKind.None ? NetWmStateRemove : NetWmStateAdd;
        SendRootClientMessage(_platform.NetWmState, action, (long)_platform.NetWmStateDemandsAttention, 0,
            NetWmMoveresizeSourceApplication, 0);
    }

    /// <summary>向根窗口投递一条 EWMH / ICCCM ClientMessage（格式化按 long[5]）。</summary>
    void SendRootClientMessage(ulong type, long l0, long l1, long l2, long l3, long l4)
    {
        var ev = new XEvent();
        ev.xclient.type = ClientMessage;
        ev.xclient.window = _window;
        ev.xclient.message_type = type;
        ev.xclient.format = 32;
        ev.xclient.l0 = l0;
        ev.xclient.l1 = l1;
        ev.xclient.l2 = l2;
        ev.xclient.l3 = l3;
        ev.xclient.l4 = l4;
        XSendEvent(_display, _platform.Root, 0, SubstructureRedirectMask | SubstructureNotifyMask, &ev);
        XFlush(_display);
    }

    /// <summary>最近一次设置的窗口标题（AT-SPI 窗口对象的名称）。</summary>
    internal string Title { get; private set; } = "";

    public override void SetTitle(string title)
    {
        if (_closed) return;
        title ??= "";
        Title = title;
        var utf8 = Encoding.UTF8.GetBytes(title);
        var latin1 = new byte[title.Length];
        for (int i = 0; i < title.Length; i++) latin1[i] = title[i] <= 0xFF ? (byte)title[i] : (byte)'?';
        fixed (byte* u = utf8)
        fixed (byte* l = latin1)
        {
            // 现代窗口管理器读 _NET_WM_NAME（UTF-8），旧的读 WM_NAME（Latin-1 STRING）
            XChangeProperty(_display, _window, _platform.NetWmName, _platform.Utf8String, 8, PropModeReplace, u, utf8.Length);
            XChangeProperty(_display, _window, _platform.NetWmIconName, _platform.Utf8String, 8, PropModeReplace, u, utf8.Length);
            XChangeProperty(_display, _window, XA_WM_NAME, XA_STRING, 8, PropModeReplace, l, latin1.Length);
            XChangeProperty(_display, _window, XA_WM_ICON_NAME, XA_STRING, 8, PropModeReplace, l, latin1.Length);
        }
        XFlush(_display);
    }

    void SetClassHint()
    {
        // WM_CLASS = "res_name\0res_class\0"：任务栏分组与 .desktop 关联用
        string name = "awaui";
        try
        {
            var friendly = AppDomain.CurrentDomain.FriendlyName;
            if (!string.IsNullOrEmpty(friendly))
            {
                if (friendly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || friendly.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    friendly = friendly.Substring(0, friendly.Length - 4);
                if (friendly.Length > 0) name = friendly;
            }
        }
        catch { }
        string cls = char.ToUpperInvariant(name[0]) + name.Substring(1);
        var data = new byte[name.Length + cls.Length + 2];
        int n = 0;
        foreach (var c in name) data[n++] = c <= 0xFF ? (byte)c : (byte)'?';
        data[n++] = 0;
        foreach (var c in cls) data[n++] = c <= 0xFF ? (byte)c : (byte)'?';
        data[n] = 0;
        fixed (byte* p = data) XChangeProperty(_display, _window, XA_WM_CLASS, XA_STRING, 8, PropModeReplace, p, data.Length);
    }

    public override void SetCursor(CursorShape cursor)
    {
        if (_closed) return;
        XDefineCursor(_display, _window, _platform.GetCursor(cursor));
        XFlush(_display);
    }

    public override void RequestFrame()
    {
        if (_closed) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            if (Interlocked.Exchange(ref _postedFrame, 1) == 0) _platform.Dispatcher.Post(DispatchFrameRequest);
            return;
        }
        // 只登记需求：在 OnFrame 内再次请求（动画）时，下一个节拍继续出帧
        _frameRequested = true;
    }

    // ---------------------------------------------------------------- 帧与呈现

    void DispatchFrameRequest()
    {
        Interlocked.Exchange(ref _postedFrame, 0);
        RequestFrame();
    }

    internal void DeliverFrame(TimeSpan timestamp)
    {
        _frameRequested = false; // 先清除：OnFrame 内的请求留给下一个节拍
        _inFrame = true;
        try { Events?.OnFrame(timestamp); }
        finally { _inFrame = false; }
        if (_closed) return;
        if (_presentPending)
        {
            _presentPending = false;
            PresentAll();
        }
    }

    void PresentAll()
    {
        if (_closed) return;
        var size = _framebuffer.Size;
        _framebuffer.Present(0, 0, size.Width, size.Height);
    }

    /// <summary>渲染器释放了帧缓冲锁。</summary>
    void OnFramebufferCommitted()
    {
        if (_closed) return;
        _framebuffer.Commit();
        if (_inFrame) { _presentPending = true; return; } // 帧末统一呈现
        if (_platform.Dispatcher.CheckAccess()) PresentAll();
        else _platform.Dispatcher.Post(PresentAll);
    }

    internal void OnShmCompletion() => _framebuffer.OnShmCompletion();

    // ---------------------------------------------------------------- 事件

    internal void HandleEvent(XEvent* ev)
    {
        if (_closed) return;
        switch (ev->type)
        {
            case Expose: OnExpose(&ev->xexpose); break;
            case ConfigureNotify: OnConfigure(&ev->xconfigure); break;
            case MapNotify:
                _mapped = true;
                RefreshStateFromProperties();
                if (_showActivated) FocusWithoutWindowManager();
                break;
            case UnmapNotify:
                _dragSource?.Cancel();
                _mapped = false;
                RefreshStateFromProperties();
                break;
            case PropertyNotify:
                if (ev->xproperty.window == _window &&
                    (ev->xproperty.atom == _platform.NetWmState || ev->xproperty.atom == _platform.WmState))
                    RefreshStateFromProperties();
                break;
            case ClientMessage:
                // XDND：目标消息与拖动源的 XdndStatus / XdndFinished 都发到本窗口
                if (_dragDropTarget.HandleEvent(ev)) break;
                if (_dragSource is not null && _dragSource.HandleClientMessage(ev)) break;
                if (ev->xclient.message_type == _platform.WmProtocols && (ulong)ev->xclient.l0 == _platform.WmDeleteWindow)
                {
                    if (Events?.OnCloseRequested() ?? true) Destroy();
                }
                break;
            case SelectionNotify:
                _dragDropTarget.HandleEvent(ev);
                break;
            case FocusIn:
            case FocusOut:
                OnFocus(ev->type == FocusIn, &ev->xfocus);
                break;
            case KeyPress:
            case KeyRelease:
                OnKey(ev);
                break;
            case ButtonPress:
            case ButtonRelease:
                OnButton(ev->type == ButtonPress, &ev->xbutton);
                break;
            case MotionNotify:
                OnMotion(&ev->xmotion);
                break;
            case EnterNotify:
            case LeaveNotify:
                OnCrossing(ev->type == EnterNotify, &ev->xcrossing);
                break;
        }
    }

    void OnExpose(XExposeEvent* e)
    {
        _exposeX0 = Math.Min(_exposeX0, e->x);
        _exposeY0 = Math.Min(_exposeY0, e->y);
        _exposeX1 = Math.Max(_exposeX1, e->x + e->width);
        _exposeY1 = Math.Max(_exposeY1, e->y + e->height);
        if (e->count > 0) return; // 同一批 Expose 的最后一个才呈现
        int x = _exposeX0, y = _exposeY0, w = _exposeX1 - _exposeX0, h = _exposeY1 - _exposeY0;
        _exposeX0 = _exposeY0 = int.MaxValue;
        _exposeX1 = _exposeY1 = int.MinValue;
        if (_framebuffer.HasContent) _framebuffer.Present(x, y, w, h);
        else _frameRequested = true; // 还没有内容（首次映射）：出一帧
    }

    void OnConfigure(XConfigureEvent* e)
    {
        UpdatePosition(e);
        RefreshFrameShadowInsetsIfScaleChanged();
        var size = new PixelSize(Math.Max(1, e->width), Math.Max(1, e->height));
        if (size == _clientPx) return; // 只是移动
        bool programmatic = _programmaticResizeTarget is { } target
            && Math.Abs(target.Width - size.Width) <= 2 && Math.Abs(target.Height - size.Height) <= 2;
        if (programmatic || _programmaticResizeTarget is not null) _programmaticResizeTarget = null;
        _clientPx = size;
        if (!programmatic)
            // 非程序性尺寸变化（用户拖动边框、窗口管理器平铺/约束改写）：SizeToContent 停止跟随（WPF 语义）。
            (Events as IWindowUserResizeEvents)?.OnUserResize();
        Events?.OnResized(ClientSize, RenderScale);
        _frameRequested = true;
    }

    /// <summary>
    /// ConfigureNotify 的 x/y 是相对父窗口（窗口管理器重设父窗口后是框架）的坐标；用 XTranslateCoordinates
    /// 换成根窗口坐标，再按缩放换成逻辑像素。换算失败时退回事件里的坐标。
    /// </summary>
    void UpdatePosition(XConfigureEvent* e)
    {
        int rootX = e->x, rootY = e->y;
        ulong child;
        // override-redirect 桌面窗口直接挂在根窗口下，拖动时不用每次同步查询服务器。
        if (!IsDesktopLayer && XTranslateCoordinates(_display, _window, _platform.Root, 0, 0, &rootX, &rootY, &child) == 0)
        {
            rootX = e->x;
            rootY = e->y;
        }
        double scale = RenderScale;
        if (!(scale > 0) || double.IsInfinity(scale)) scale = 1;
        var position = new Point((float)(rootX / scale), (float)(rootY / scale));
        if (position == _position) return;
        _position = position;
        (Events as IWindowStateEvents)?.OnPositionChanged(position);
    }

    void OnFocus(bool focused, XFocusChangeEvent* e)
    {
        // NotifyPointer 是指针所在窗口的「伴随」焦点事件，不代表本窗口获得键盘焦点
        if (e->detail == NotifyPointer) return;
        if (_ic != IntPtr.Zero)
        {
            // 没有文本客户端或客户端是密码框时不让输入上下文获得焦点：窗口重新获得焦点时也要保持这一状态，
            // 否则密码框会重新启用输入法组合（XIC 与窗口的关联本身保留，见 X11TextInput.OnClientChanged）。
            if (focused && _textInput?.Client is { Options.IsPassword: false }) XSetICFocus(_ic);
            else XUnsetICFocus(_ic);
        }
        if (!focused) Array.Clear(_keyDown, 0, _keyDown.Length); // 失焦期间的抬起收不到
        if (focused == _focused) return;
        _focused = focused;
        Events?.OnFocusChanged(focused);
        (Events as IWindowLifecycleEvents)?.OnActivated(focused);
        _accessibility?.OnWindowActivated(focused);
    }

    void OnKey(XEvent* ev)
    {
        var e = &ev->xkey;
        bool down = e->type == KeyPress;
        uint code = e->keycode;
        var events = Events;

        if (!down && !_platform.DetectableAutoRepeat && IsAutoRepeatRelease(e)) return;

        // 按下时只调用一次查找（Xutf8LookupString 推进输入法状态），同时得到 keysym 与文本；抬起时用 XLookupString 取 keysym
        ulong keysym = 0;
        string? text = null;
        if (down) text = LookupText(e, out keysym);
        else keysym = LookupKeysym(e);

        // 平台拖动期间 Escape 取消：向当前目标发 XdndLeave，结果按 None 结束，并消费本次按键避免同时关闭弹窗。
        if (down && keysym == X11Keysyms.XK_Escape && _dragSource is { IsActive: true } dragSource && dragSource.Cancel())
            return;

        // 输入法提交文本时会合成 keycode 为 0 的 KeyPress：只有文本，没有物理键
        if (code != 0 && code < 256)
        {
            bool repeat = down && _keyDown[code];
            _keyDown[code] = down;
            var key = KeyMap.Get(code);
            var mods = KeyMap.Modifiers(e->state, key, down);
            _lastModifiers = mods;
            if (_dragSource is { IsActive: true } activeDrag)
                activeDrag.OnModifiersChanged(mods, e->time);
            string logical = X11Keysyms.ToKeyValue(keysym, text) ?? KeyValues.FromPhysicalKey(key, mods);
            events?.OnKey(new RawKeyEvent(down ? RawKeyEventType.Down : RawKeyEventType.Up, key, mods, repeat, (int)code,
                _platform.ServerTime(e->time), logical));
            if (_closed) return;
        }
        if (!down || events == null) return;

        // Ctrl / Alt 组合是快捷键，不产生文本（AltGr 是 Mod5，不受影响）
        if ((e->state & (ControlMask | Mod1Mask)) != 0) return;
        if (!string.IsNullOrEmpty(text) && IsPrintable(text!)) DeliverText(text!);
    }

    /// <summary>已提交的文本：有输入法客户端时交给它，否则经 OnTextInput。</summary>
    void DeliverText(string text)
    {
        if (_textInput?.Client is { } client) client.Commit(text);
        else Events?.OnTextInput(text);
    }

    ulong LookupKeysym(XKeyEvent* e)
    {
        ulong keysym;
        var buffer = stackalloc byte[16];
        XLookupString(e, buffer, 16, &keysym, null);
        return keysym;
    }

    /// <summary>不支持可检测自动重复时，自动重复表现为同一时间戳的 KeyRelease + KeyPress，丢弃这个 KeyRelease。</summary>
    bool IsAutoRepeatRelease(XKeyEvent* e)
    {
        if (XEventsQueued(_display, QueuedAfterReading) == 0) return false;
        XEvent next;
        XPeekEvent(_display, &next);
        return next.type == KeyPress && next.xkey.window == e->window && next.xkey.keycode == e->keycode && next.xkey.time == e->time;
    }

    string? LookupText(XKeyEvent* e, out ulong keysym)
    {
        ulong sym = 0;
        var buffer = stackalloc byte[64];
        string? result = null;
        if (_ic != IntPtr.Zero)
        {
            int status;
            int len = Xutf8LookupString(_ic, e, buffer, 64, &sym, &status);
            if (status == XBufferOverflow && len > 0)
            {
                // 输入法一次提交的长文本：按需要的长度再取一次（上限 1 MB）
                int size = Math.Min(len, 1 << 20) + 1;
                var big = new byte[size];
                fixed (byte* p = big)
                {
                    len = Xutf8LookupString(_ic, e, p, big.Length, &sym, &status);
                    result = status is XLookupChars or XLookupBoth && len > 0 ? Encoding.UTF8.GetString(p, Math.Min(len, big.Length)) : null;
                }
            }
            else result = status is XLookupChars or XLookupBoth && len > 0 ? Encoding.UTF8.GetString(buffer, len) : null;
            keysym = status is XLookupKeySym or XLookupBoth ? sym : 0;
            return result;
        }
        // 没有输入法：XLookupString 返回 Latin-1
        int n = XLookupString(e, buffer, 64, &sym, null);
        keysym = sym;
        if (n <= 0) return null;
        var sb = new StringBuilder(n);
        for (int i = 0; i < n; i++) sb.Append((char)buffer[i]);
        return sb.ToString();
    }

    static bool IsPrintable(string text)
    {
        foreach (var c in text)
            if (c < 0x20 || c == 0x7F || (c >= 0x80 && c < 0xA0)) return false; // C0 / DEL / C1 控制字符
        return true;
    }

    Point ToLogical(int x, int y)
    {
        double s = RenderScale;
        return new Point((float)(x / s), (float)(y / s));
    }

    // ---------------------------------------------------------------- XInput2

    static ulong Input2Time(byte* e) => *(ulong*)(e + 40);
    static int Input2Device(byte* e) => *(int*)(e + 48);
    static int Input2Source(byte* e) => *(int*)(e + 52);
    static int Input2Detail(byte* e) => *(int*)(e + 56);
    static double Input2RootX(byte* e) => *(double*)(e + 88);
    static double Input2RootY(byte* e) => *(double*)(e + 96);
    static double Input2EventX(byte* e) => *(double*)(e + 104);
    static double Input2EventY(byte* e) => *(double*)(e + 112);
    static int Input2Flags(byte* e) => *(int*)(e + 120);

    static uint Input2ModifierState(byte* e)
    {
        // XIModifierState at offset 168 is base/latched/locked/effective; effective is the core-style union.
        return (uint)*(int*)(e + 180);
    }

    static bool TryGetInput2Valuator(byte* e, int number, out double value)
    {
        value = 0;
        if (number < 0) return false;
        int maskLen = *(int*)(e + 144);
        byte* mask = *(byte**)(e + 152);
        double* values = *(double**)(e + 160);
        if (values == null) return false;
        int index = X11Input2Logic.ValuatorValueIndex(mask, maskLen, number);
        if (index < 0) return false;
        value = values[index]; // XI2 values are dense: one double per set mask bit, in valuator order
        return true;
    }

    Point Input2Position(byte* e)
    {
        double scale = RenderScale;
        return new Point((float)(Input2EventX(e) / scale), (float)(Input2EventY(e) / scale));
    }

    float Input2Pressure(byte* e, X11Input2Devices.DeviceInfo device, bool pressed)
    {
        if (!device.HasPressure) return pressed ? 0.5f : 0f;
        int id = Input2Source(e) != 0 ? Input2Source(e) : Input2Device(e);
        long key = ((long)id << 32) | (uint)device.PressureNumber;
        if (TryGetInput2Valuator(e, device.PressureNumber, out double raw))
        {
            float normalized = X11Input2Logic.NormalizePressure(raw, device.PressureMin, device.PressureMax, pressed);
            _input2Pressure[key] = normalized;
            return normalized;
        }
        // XI2 only includes changed/reported valuators in each event; pressure often stays unchanged during motion.
        if (!pressed)
        {
            _input2Pressure.Remove(key);
            return 0f;
        }
        if (_input2Pressure.TryGetValue(key, out float last)) return last;
        return 0.5f;
    }

    internal void ResetInput2DeviceState()
    {
        _input2Scroll.Clear();
        _input2Pressure.Clear();
        _activeTouches.Clear();
        if (_platform.Input2Devices is { HasKnownDevices: true } devices)
        {
            if (_input2PointerDevice > 0 && !devices.HasMasterPointer(_input2PointerDevice))
                _input2PointerDevice = 0;
            _dragSource?.OnInput2HierarchyChanged(devices.HasMasterPointer);
        }
    }

    internal void HandleInput2(int evtype, byte* e)
    {
        if (_closed) return;
        if (evtype is Xi.XITouchBegin or Xi.XITouchUpdate or Xi.XITouchEnd)
        {
            OnInput2Touch(evtype, e);
            return;
        }
        if ((Input2Flags(e) & Xi.XIPointerEmulated) != 0) return; // compatibility event synthesized from touch or scroll valuators
        if (evtype == Xi.XIMotion) OnInput2Motion(e);
        else if (evtype is Xi.XIButtonPress or Xi.XIButtonRelease) OnInput2Button(evtype == Xi.XIButtonPress, e);
    }

    void OnInput2Touch(int evtype, byte* e)
    {
        int id = Input2Detail(e);
        if (evtype == Xi.XITouchBegin) _activeTouches.Add(id);
        else if (evtype == Xi.XITouchEnd) _activeTouches.Remove(id);

        _lastRootX = (int)Math.Round(Input2RootX(e));
        _lastRootY = (int)Math.Round(Input2RootY(e));
        var pos = Input2Position(e);
        ulong rawTime = Input2Time(e);
        var time = _platform.ServerTime(rawTime);
        _lastPointerPos = pos;
        _lastPointerTime = time;
        var mods = KeyMap.Modifiers(Input2ModifierState(e));
        _lastModifiers = mods;

        var devices = _platform.Input2Devices;
        var device = new X11Input2Devices.DeviceInfo();
        devices?.TryGet(Input2Device(e), Input2Source(e), out device);
        bool down = evtype != Xi.XITouchEnd;
        float pressure = down
            ? device.HasPressure ? Input2Pressure(e, device, true) : 1f
            : 0f;

        var eventType = evtype == Xi.XITouchBegin ? RawPointerEventType.Down : evtype == Xi.XITouchEnd ? RawPointerEventType.Up : RawPointerEventType.Move;
        var (changed, buttons) = X11Input2Logic.TouchButtons(eventType);
        Events?.OnPointer(new RawPointerEvent(
            eventType, PointerType.Touch, id + 1L, pos, changed, buttons,
            mods, time, pressure));
    }

    void OnInput2Motion(byte* e)
    {
        _lastRootX = (int)Math.Round(Input2RootX(e));
        _lastRootY = (int)Math.Round(Input2RootY(e));
        ulong rawTime = Input2Time(e);
        var time = _platform.ServerTime(rawTime);
        var pos = Input2Position(e);
        _lastPointerPos = pos;
        _lastPointerTime = time;
        var mods = KeyMap.Modifiers(Input2ModifierState(e));
        _lastModifiers = mods;
        int deviceId = Input2Device(e), sourceId = Input2Source(e);
        if (X11Input2Logic.IsSpecificDeviceId(deviceId) &&
            (_buttons == PointerButtons.None || !X11Input2Logic.IsSpecificDeviceId(_input2PointerDevice)))
        {
            _input2PointerDevice = deviceId;
        }
        _dragSource?.OnInput2Motion(deviceId, _lastRootX, _lastRootY, rawTime, mods);
        var devices = _platform.Input2Devices;
        var device = new X11Input2Devices.DeviceInfo();
        bool hasDevice = devices is not null && devices.TryGet(deviceId, sourceId, out device);

        if (hasDevice) DispatchInput2Scroll(e, device, deviceId, sourceId, pos, mods, time);

        bool pressed = _buttons != PointerButtons.None;
        float pressure = Input2Pressure(e, device, pressed);
        var pointerType = device.HasPressure ? PointerType.Pen : PointerType.Mouse;
        Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Move, pointerType, 0, pos,
            PointerButtons.None, _buttons, mods, time, pressure));
    }

    void DispatchInput2Scroll(byte* e, X11Input2Devices.DeviceInfo device, int deviceId, int sourceId, Point pos, KeyModifiers mods, TimeSpan time)
    {
        float dx = 0, dy = 0;
        dx = UpdateInput2Scroll(e, device.HorizontalScrollNumber, device.HorizontalScrollIncrement, deviceId, sourceId, horizontal: true);
        dy = UpdateInput2Scroll(e, device.VerticalScrollNumber, device.VerticalScrollIncrement, deviceId, sourceId, horizontal: false);
        if (dx == 0 && dy == 0) return;
        Events?.OnPointer(RawPointerEvent.CreateWheel(pos, dx, dy, WheelDeltaMode.Pixel, precise: true,
            ScrollPhase.None, ScrollPhase.None, _buttons, mods, time, device.IsTouchpad ? PointerType.Touch : PointerType.Mouse));
    }

    float UpdateInput2Scroll(byte* e, int number, double increment, int deviceId, int sourceId, bool horizontal)
    {
        if (number < 0 || !(increment != 0) || double.IsNaN(increment) || double.IsInfinity(increment) || !TryGetInput2Valuator(e, number, out double value)) return 0f;
        int id = sourceId != 0 ? sourceId : deviceId;
        long key = ((long)id << 32) | (uint)number;
        if (!_input2Scroll.TryGetValue(key, out var state)) state = default;
        float delta = state.Update(value, increment, WheelDeltas.DefaultLinesPerNotch, horizontal);
        _input2Scroll[key] = state;
        return delta;
    }

    void OnInput2Button(bool down, byte* e)
    {
        _lastRootX = (int)Math.Round(Input2RootX(e));
        _lastRootY = (int)Math.Round(Input2RootY(e));
        uint button = (uint)Input2Detail(e);
        var pos = Input2Position(e);
        ulong rawTime = Input2Time(e);
        var time = _platform.ServerTime(rawTime);
        _lastPointerPos = pos;
        _lastPointerTime = time;
        var mods = KeyMap.Modifiers(Input2ModifierState(e));
        _lastModifiers = mods;
        int deviceId = Input2Device(e), sourceId = Input2Source(e);
        if (down && !X11Wheel.IsWheelButton(button) && X11Input2Logic.IsSpecificDeviceId(deviceId))
            _input2PointerDevice = deviceId; // master pointer (selection is XIAllMasterDevices)
        var device = new X11Input2Devices.DeviceInfo();
        bool hasDevice = _platform.Input2Devices is not null && _platform.Input2Devices.TryGet(deviceId, sourceId, out device);
        if (!down && !X11Wheel.IsWheelButton(button))
            _dragSource?.OnInput2ButtonReleased(deviceId, rawTime);

        if (X11Wheel.IsWheelButton(button))
        {
            if (!down) return;
            // Devices with XI2 scroll classes already reported the continuous valuator in XI_Motion;
            // these button events are the server's compatibility emulation and must not double-scroll.
            if (hasDevice && (device.VerticalScrollNumber >= 0 || device.HorizontalScrollNumber >= 0)) return;
            X11Wheel.TryGetDelta(button, WheelDeltas.DefaultLinesPerNotch, out float dx, out float dy);
            Events?.OnPointer(RawPointerEvent.CreateWheel(pos, dx, dy, WheelDeltaMode.Line, precise: false,
                ScrollPhase.None, ScrollPhase.None, _buttons, mods, time));
            return;
        }

        var changed = button switch
        {
            1 => PointerButtons.Left,
            2 => PointerButtons.Middle,
            3 => PointerButtons.Right,
            8 => PointerButtons.X1,
            9 => PointerButtons.X2,
            _ => PointerButtons.None,
        };
        if (changed == PointerButtons.None) return;
        if (down && TryHandleNonClientPointerDown(changed, pos, time)) return;
        if (!down && _suppressNextNonClientUp)
        {
            _suppressNextNonClientUp = false;
            _buttons &= ~changed;
            return;
        }
        if (down) _buttons |= changed;
        else _buttons &= ~changed;
        float pressure = Input2Pressure(e, device, _buttons != PointerButtons.None || down);
        Events?.OnPointer(new RawPointerEvent(down ? RawPointerEventType.Down : RawPointerEventType.Up,
            device.HasPressure ? PointerType.Pen : PointerType.Mouse, 0, pos, changed, _buttons, mods, time, pressure));
        if (_closed) return;

        // 与核心路径相同：拖出窗口后在外面抬起，补发推迟的离开（否则 _leavePending 残留，下一次进入被吞掉）
        if (!down && _buttons == PointerButtons.None && _leavePending)
        {
            _leavePending = false;
            _inside = false;
            Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Leave, PointerType.Mouse, 0, pos, PointerButtons.None,
                PointerButtons.None, mods, time, 0f));
        }
    }

    TimeSpan _lastCaptionClickTime = TimeSpan.MinValue;
    Point _lastCaptionClickPos;
    bool _suppressNextNonClientUp;

    bool TryHandleNonClientPointerDown(PointerButtons changed, Point pos, TimeSpan time)
    {
        if (changed != PointerButtons.Left || NonClientHitTest is not { } hitTest) return false;
        var region = hitTest(pos);
        if (region == WindowHitTestKind.Caption)
        {
            bool isDoubleClick = _lastCaptionClickTime != TimeSpan.MinValue
                && (time - _lastCaptionClickTime).TotalMilliseconds is >= 0 and <= 400
                && Math.Abs(pos.X - _lastCaptionClickPos.X) <= 4
                && Math.Abs(pos.Y - _lastCaptionClickPos.Y) <= 4;
            if (isDoubleClick)
            {
                _lastCaptionClickTime = TimeSpan.MinValue;
                _suppressNextNonClientUp = true;
                ToggleMaximize();
            }
            else
            {
                _lastCaptionClickTime = time;
                _lastCaptionClickPos = pos;
                BeginDragMove();
            }
            return true;
        }
        WindowResizeEdge edge = region switch
        {
            WindowHitTestKind.ResizeWest => WindowResizeEdge.West,
            WindowHitTestKind.ResizeEast => WindowResizeEdge.East,
            WindowHitTestKind.ResizeNorth => WindowResizeEdge.North,
            WindowHitTestKind.ResizeNorthWest => WindowResizeEdge.NorthWest,
            WindowHitTestKind.ResizeNorthEast => WindowResizeEdge.NorthEast,
            WindowHitTestKind.ResizeSouth => WindowResizeEdge.South,
            WindowHitTestKind.ResizeSouthWest => WindowResizeEdge.SouthWest,
            WindowHitTestKind.ResizeSouthEast => WindowResizeEdge.SouthEast,
            _ => 0,
        };
        return edge != 0 && BeginDragResize(edge);
    }

    void OnButton(bool down, XButtonEvent* e)
    {
        // 窗口上有 XI2 按钮选择时服务器不再投递核心按钮事件（XI2 > XI1 > core，只投递最高的一种）；这里只是防御
        if (_useInput2) return;
        if (!down && !X11Wheel.IsWheelButton(e->button) && _dragSource is not null)
            _dragSource.OnCoreButtonReleased(e->time);
        var events = Events;
        var pos = ToLogical(e->x, e->y);
        var time = _platform.ServerTime(e->time);
        var mods = KeyMap.Modifiers(e->state);
        _lastModifiers = mods;
        _lastRootX = e->x_root;
        _lastRootY = e->y_root;
        _lastPointerPos = pos;
        _lastPointerTime = time;

        // 滚轮是按钮 4–7（只有按下有意义）。符号约定与 macOS/Win32 后端一致：dy > 0 向上，dx > 0 向左（换算见 Input/X11Wheel.cs）
        if (X11Wheel.IsWheelButton(e->button))
        {
            if (!down) return;
            X11Wheel.TryGetDelta(e->button, WheelDeltas.DefaultLinesPerNotch, out float dx, out float dy);
            events?.OnPointer(RawPointerEvent.CreateWheel(pos, dx, dy, WheelDeltaMode.Line, precise: false, ScrollPhase.None, ScrollPhase.None,
                _buttons, mods, time));
            return;
        }

        var changed = e->button switch
        {
            1 => PointerButtons.Left,
            2 => PointerButtons.Middle,
            3 => PointerButtons.Right,
            8 => PointerButtons.X1,
            9 => PointerButtons.X2,
            _ => PointerButtons.None,
        };
        if (changed == PointerButtons.None) return;
        if (down && TryHandleNonClientPointerDown(changed, pos, time)) return;
        if (!down && _suppressNextNonClientUp)
        {
            _suppressNextNonClientUp = false;
            _buttons &= ~changed;
            return;
        }
        if (down) _buttons |= changed;
        else _buttons &= ~changed;
        events?.OnPointer(new RawPointerEvent(down ? RawPointerEventType.Down : RawPointerEventType.Up, PointerType.Mouse, 0, pos,
            changed, _buttons, mods, time, 0.5f));
        if (_closed) return;

        // 拖出窗口后在外面抬起：补发推迟的离开
        if (!down && _buttons == PointerButtons.None && _leavePending)
        {
            _leavePending = false;
            _inside = false;
            Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Leave, PointerType.Mouse, 0, pos, PointerButtons.None,
                PointerButtons.None, mods, time, 0f));
        }
    }

    void OnMotion(XMotionEvent* e)
    {
        if (_useInput2) return; // XI2 motion is the authoritative stream (pressure and smooth-scroll valuators)
        _lastRootX = e->x_root;
        _lastRootY = e->y_root;
        _lastPointerPos = ToLogical(e->x, e->y);
        _lastPointerTime = _platform.ServerTime(e->time);
        var mods = KeyMap.Modifiers(e->state);
        _lastModifiers = mods;
        _dragSource?.OnCoreMotion(e->x_root, e->y_root, e->time, mods);
        float pressure = _buttons == PointerButtons.None ? 0f : 0.5f;
        Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 0, ToLogical(e->x, e->y),
            PointerButtons.None, _buttons, mods, _platform.ServerTime(e->time), pressure));
    }

    void OnCrossing(bool enter, XCrossingEvent* e)
    {
        // 没有子窗口，NotifyInferior 不会发生在我们身上；Grab/Ungrab 模式（窗口管理器抓取）按普通进出处理
        var pos = ToLogical(e->x, e->y);
        var time = _platform.ServerTime(e->time);
        var mods = KeyMap.Modifiers(e->state);
        _lastRootX = e->x_root;
        _lastRootY = e->y_root;
        if (enter)
        {
            if (_leavePending) { _leavePending = false; return; } // 拖出又拖回：对上层而言从未离开
            if (_inside) return;
            _inside = true;
            Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Enter, PointerType.Mouse, 0, pos, PointerButtons.None,
                _buttons, mods, time, 0f));
        }
        else
        {
            if (!_inside || _leavePending) return;
            if (_buttons != PointerButtons.None && e->mode == NotifyNormal)
            {
                _leavePending = true; // 隐式抓取期间继续收到移动与抬起
                return;
            }
            _inside = false;
            Events?.OnPointer(new RawPointerEvent(RawPointerEventType.Leave, PointerType.Mouse, 0, pos, PointerButtons.None,
                _buttons, mods, time, 0f));
        }
    }

    /// <summary>拖放状态的超时检查（由平台的循环调用）。</summary>
    internal void CheckDragDropTimeouts(long now) => _dragDropTarget.CheckTimeout(now);

    /// <summary>放下数据转换的截止时间；没有等待中的转换时为 null。</summary>
    internal long? NextDragDropDeadline => _dragDropTarget.NextDeadline;

    // ---------------------------------------------------------------- 关闭

    void Destroy()
    {
        if (_closed) return;
        // 先于 _closed = true 与 XDestroyWindow 摘除原生子视图，防止连带销毁 GTK3 reparent 的 XID 引发 BadWindow
        _nativeViewHost?.DisposeAll();
        _closed = true;
        _platform.Screens.Changed -= OnScreensChanged;
        _storageProvider?.Dispose();
        // 先于 OnClosed 与 XDestroyWindow 释放拖动源的指针抓取和选择所有权，避免回调异常或窗口销毁导致抓取泄漏
        _dragSource?.Dispose();
        _dragSource = null;
        Events?.OnClosed();
        _accessibility?.Dispose();
        _accessibility = null;
        _menuBar?.Dispose();
        _menuBar = null;
        if (_ic != IntPtr.Zero)
        {
            XDestroyIC(_ic);
            _ic = IntPtr.Zero;
        }
        if (_icCallbacks != IntPtr.Zero)
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(_icCallbacks);
            _icCallbacks = IntPtr.Zero;
        }
        _framebuffer.Dispose();
        XFreeGC(_display, _gc);
        XDestroyWindow(_display, _window);
        if (_ownsVisual) _visual.Free(_display);
        XFlush(_display);
        _platform.OnWindowClosed(this);
    }

    /// <summary>
    /// 软件呈现用的帧缓冲表面；同时向 GPU 后端提供 EGL 窗口表面能力（Xlib <c>Display*</c>、<c>Window</c> 与 VisualID，
    /// 见 design/02 的 <see cref="IX11WindowSurface"/>）。GLES RHI 据此创建 EGL 窗口表面，平台层不引用渲染实现。
    /// </summary>
    sealed class X11Surface : NativeSurface, IFramebufferSurface, IX11WindowSurface
    {
        readonly X11Window _owner;

        public X11Surface(X11Window owner) => _owner = owner;

        public override PixelSize Size => _owner._clientPx;
        public override double Scale => _owner.RenderScale;

        // EGL 用 Display* 定位原生显示、Window 创建 EGLSurface，并用 VisualID 选择与窗口视觉匹配的配置。
        IntPtr IX11WindowSurface.Display => _owner._display;

        IntPtr IX11WindowSurface.Window => unchecked((IntPtr)(long)_owner._window);

        IntPtr IX11WindowSurface.VisualId => unchecked((IntPtr)(long)XVisualIDFromVisual(_owner._visual.Visual));

        public ILockedFramebuffer Lock()
        {
            if (_owner._closed) throw new ObjectDisposedException(nameof(X11Window));
            var fb = _owner._framebuffer;
            fb.Prepare(_owner._clientPx);
            return new Locked(_owner, fb.Address, fb.Size, fb.RowBytes, fb.Format);
        }

        sealed class Locked : ILockedFramebuffer
        {
            readonly X11Window _owner;
            bool _disposed;

            public Locked(X11Window owner, IntPtr address, PixelSize size, int rowBytes, PixelFormat format)
            {
                _owner = owner;
                Address = address;
                Size = size;
                RowBytes = rowBytes;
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
                _owner.OnFramebufferCommitted();
            }
        }
    }
}
