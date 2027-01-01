using System;
using System.Collections.Generic;
using System.Diagnostics;
using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>宿主一帧的统计（毫秒，墙钟时间）。</summary>
public readonly struct HostFrameStatistics
{
    public HostFrameStatistics(long frame, double buildMs, FrameTimings pipeline, double rasterMs, double totalMs, bool rendered)
    {
        Frame = frame;
        BuildMs = buildMs;
        Pipeline = pipeline;
        RasterMs = rasterMs;
        TotalMs = totalMs;
        Rendered = rendered;
    }

    /// <summary><see cref="UIRoot.FrameNumber"/>。</summary>
    public long Frame { get; }

    /// <summary>驱动本帧的平台帧钟时间戳（手动 RunFrame 时为宿主相对时间）。用于比较同一时钟的相邻帧，不是屏幕呈现时间。</summary>
    public TimeSpan Timestamp { get; init; }

    /// <summary>Build 阶段（组件重建、协调、提交）。</summary>
    public double BuildMs { get; }

    /// <summary>样式 / 布局 / 绘制各阶段。</summary>
    public FrameTimings Pipeline { get; }

    /// <summary>后端把 DisplayList 光栅化并呈现到窗口的时间；没有新内容时为 0。</summary>
    public double RasterMs { get; }

    public double TotalMs { get; }

    /// <summary>本帧是否向渲染目标提交了新内容并已呈现（渲染目标丢帧时为 false，见 <see cref="UIHost.DroppedFrames"/>）。</summary>
    public bool Rendered { get; }

    public override string ToString() =>
        FormattableString.Invariant($"frame {Frame}: build {BuildMs:F2} ms, {Pipeline}, raster {RasterMs:F2} ms, total {TotalMs:F2} ms");
}

/// <summary>
/// 把一个平台窗口接到 UI 根上的宿主（design/01 组合根的运行时部分）：
/// <list type="bullet">
/// <item>窗口事件（指针、按键、文本输入、尺寸与缩放变化、关闭）→ <see cref="UIRoot"/> 的输入派发与 <see cref="RenderPipeline"/> 的视口。</item>
/// <item>帧调度：只在有东西变脏时（State 变化、悬停 / 焦点等伪状态、尺寸变化）向平台帧时钟请求一帧；
/// 收到 <see cref="IWindowEvents.OnFrame"/> 后执行 Build → Style → Layout → Paint，有新 DisplayList 时交给渲染后端。</item>
/// <item>光标：悬停元素的 CSS <c>cursor</c> 转发给窗口。布局变化后按最近的指针位置重新命中，更新悬停。</item>
/// </list>
/// 渲染后端与文本引擎由应用传入（UI 不引用 AwAUI.Render，design/01 规则 1）。所有方法只能在 UI 线程上调用。
/// </summary>
public sealed class UIHost : IWindowEvents, IWindowStateEvents, IWindowLifecycleEvents, IWindowMemoryPressureEvents, IWindowDragDropEvents, IWindowClipboardEvents, IWindowUserResizeEvents, IWindowGestureEvents, IDisposable
{
    readonly WindowImpl _window;
    readonly RenderTarget _target;
    readonly IReducedMotionPreference? _reducedMotion;
    readonly IAppearancePreference? _appearance;
    readonly PlatformSettings? _settings;
    readonly SizeToContent _sizeToContent;
    bool _sizeToContentFollows = true;
    long _renderedVersion = -1;
    bool _needsPresent = true;
    bool _pointerInside;
    bool _pointerPressed;
    Point _lastPointer;
    CursorShape _cursor = CursorShape.Arrow;
    bool _disposed;
    bool _suppressFrameRequest;
    bool _frameRequestSuppressed;
    bool _inRunFrame;
    bool _targetBusy;
    PixelSize? _pendingTargetSize;
    bool _reentrantFrameRequested;
    readonly IDispatcher? _dispatcher;
    SyncContextLease? _syncContextLease;
    int _syncContextThreadId;
    readonly long _startTimestamp = Stopwatch.GetTimestamp();
    UIDevTools? _devTools;
    AgentSession? _agentSession;
    int _renderedOverlayVersion = -1;
    bool _overlayShown;
    IDisposable? _accessibilityConnection;
    internal IServiceProvider? _services;

    internal void SetServices(IServiceProvider? services)
    {
        if (ReferenceEquals(_services, services)) return;
        _services = services;
        ServiceProviderRegistry.BumpGeneration();
    }

    /// <param name="window">平台窗口；宿主成为它的 <see cref="WindowImpl.Events"/>。</param>
    /// <param name="backend">渲染后端（软件 / GPU），由应用的组合根选择。</param>
    /// <param name="textEngine">文本引擎（字体、整形、段落）。</param>
    /// <param name="dispatcher">UI 线程调度器（通常是 <see cref="PlatformBackend.Dispatcher"/>），用于跨线程的 State 写入。</param>
    /// <param name="settings">
    /// 系统外观与输入设置（通常是 <c>PlatformBackend.GetService&lt;PlatformSettings&gt;()</c>）；null 表示平台不提供，
    /// 强制颜色 / 对比度保持默认、双击参数使用 <see cref="PlatformSettings"/> 的默认值。
    /// </param>
    /// <param name="windowOptions">创建平台窗口时的选项；用于 SizeToContent 与尺寸约束。null 按 Manual 处理。</param>
    public UIHost(WindowImpl window, RenderBackend backend, TextEngine textEngine, IDispatcher? dispatcher = null, PlatformSettings? settings = null,
        WindowOptions? windowOptions = null)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        if (backend is null) throw new ArgumentNullException(nameof(backend));
        _dispatcher = dispatcher;
        _backend = backend;
        _settings = settings;
        _sizeToContent = windowOptions?.SizeToContent ?? SizeToContent.Manual;
        _transparentSupported = windowOptions?.TransparentBackground == true
            && window.Capabilities.HasFlag(WindowCapabilities.TransparentBackground);
        if (_transparentSupported || window.Backdrop != WindowBackdrop.None)
            _clearColor = Color.Transparent;
        _defaultHitTestBridgeEnabled = window.UsesClientSideDecorations
            || (windowOptions is not null && windowOptions.Decorations != WindowDecorations.System);
        Root = new UIRoot(dispatcher);
        Root.Host = this;
        // 窗口宿主默认启用 32 MiB 有界 LRU 图片空闲保留池，避免虚拟列表滚动与 Tab 切换反复解码。
        Root.Images.MaxRetainedDecodedBytes = 32L * 1024 * 1024;
        Pipeline = new RenderPipeline(textEngine);
        if (windowOptions is not null)
            Pipeline.ConfigureContentSizing(_sizeToContent, windowOptions.MinWidth, windowOptions.MinHeight, windowOptions.MaxWidth, windowOptions.MaxHeight);
        // UIHost 直接向渲染目标提交规范的 DisplayList（Pipeline.Frame），不消费 SceneFrame / LayerDescriptionTree：
        // 关闭每帧层树与命令流切片构建可显著降低每帧分配与常驻内存。
        Pipeline.BuildLayerTree = false;
        // 桌面主循环同步提交每一帧到渲染后端：启用根 DisplayList 双缓冲命令流复用，彻底消除高频大帧的 LOH 分配与 GC 抖动。
        Pipeline.ReuseRootDisplayListBuffer = true;
        Root.Pipeline = Pipeline;
        // 帧时钟：State 写入或脏标记出现时请求一帧（宿主调度，不在处理器里同步执行帧）
        Root.FrameRequested += _ => RequestFrame();
        _target = backend.CreateRenderTarget(window.Surface);
        _softwareLcdTextSurface = window.Surface.GetFeature<ISoftwareLcdTextSurface>();
        // 必须在 CreateRenderTarget 之后查询 GpuInteropFeature，以确保 Vulkan / GLES 等延迟初始化 GPU 设备的后端已完成设备创建。
        Root.GpuInterop = backend.GetFeature<GpuInteropFeature>();
        _windowClientSize = window.ClientSize;
        _windowScale = window.RenderScale;
        _windowSafeArea = window.SafeAreaInsets;
        ApplyContentViewport();
        // 滚动条样式与触控板越界回弹随平台（design/21「滚动条」「滚动物理」）
        Pipeline.ScrollbarStyle = window.PreferredScrollbarStyle;
        Pipeline.InterpolatePreciseWheel = window.InterpolatePreciseWheel;
        Pipeline.DefaultScrollPhysics = window.PreferredScrollEdgeEffect switch
        {
            ScrollEdgeEffect.Overpan => ScrollPhysics.Overpan,
            ScrollEdgeEffect.Elastic => ScrollPhysics.Elastic,
            ScrollEdgeEffect.Stretch => ScrollPhysics.Stretch,
            _ => ScrollPhysics.None,
        };
        window.Events = this;
        if (window.NonClientHitTest is null && _defaultHitTestBridgeEnabled)
        {
            _nonClientHitTestBridge = ResolveNonClientHitTest;
            window.NonClientHitTest = _nonClientHitTestBridge;
        }
        // 输入法桥与剪贴板：焦点所在的输入框作为文本输入客户端交给窗口（design/04「IME」）
        Root.Input.TextInputMethod = window.TextInput;
        Root.Input.Clipboard = window.Clipboard;
        // 无障碍桥（design/10）：平台把语义树暴露给辅助技术；没有桥或关闭无障碍开关时不创建语义树
        _accessibilityConnection = AwAUI.UI.Accessibility.AccessibilityFeatures.IsEnabled && window.Accessibility is { } accessibility
            ? Root.Accessibility.ConnectBridge(accessibility)
            : null;
        _reducedMotion = window.GetFeature<IReducedMotionPreference>();
        if (_reducedMotion is { } preference)
        {
            preference.PrefersReducedMotionChanged += OnReducedMotionChanged;
            Pipeline.SetPrefersReducedMotion(preference.PrefersReducedMotion);
        }
        // 系统外观（浅色 / 深色）驱动 prefers-color-scheme（design/08「媒体查询」）
        _appearance = window.GetFeature<IAppearancePreference>();
        if (_appearance is { } appearance)
        {
            appearance.PrefersDarkChanged += OnAppearanceChanged;
            Pipeline.SetPrefersDark(appearance.PrefersDark);
        }
        // 系统外观与输入设置（design/04「平台偏好」）：强制颜色 / 对比度、强调色与双击参数
        Root.PlatformSettings = settings;
        if (settings is { } platformSettings)
        {
            platformSettings.Changed += OnPlatformSettingsChanged;
            ApplyPlatformSettings(platformSettings);
        }
    }

    /// <summary>UI 根（组件、元素树、输入与焦点）。</summary>
    public UIRoot Root { get; }

    /// <summary>样式 / 布局 / 绘制管线（加样式表、命中测试、最近一帧的 DisplayList）。</summary>
    public RenderPipeline Pipeline { get; }

    public WindowImpl Window => _window;

    /// <summary>创建这个宿主窗口的平台后端。由生命周期 / <see cref="AwApp.CreateHost"/> 设置；自行构造宿主时可选。</summary>
    public PlatformBackend? PlatformBackend { get; init; }

    PlatformServices? _platformServices;

    /// <summary>平台服务统一入口，owner 绑定为本宿主的窗口。</summary>
    public PlatformServices Platform => _platformServices ??= new PlatformServices(() => PlatformBackend ?? Application.Current?.Lifetime?.PlatformBackend, () => _window);

    /// <summary>UI 线程调度器；无窗口单线程构造时可能为 null。</summary>
    public IDispatcher? Dispatcher => _dispatcher;

    /// <summary>本宿主已启用的 UI 线程 <see cref="DispatcherSynchronizationContext"/>；未启用时为 null。</summary>
    public DispatcherSynchronizationContext? SynchronizationContext => _syncContextLease?.Context;

    /// <summary>
    /// 在当前 UI 线程上启用基于 <see cref="Dispatcher"/> 的 <see cref="DispatcherSynchronizationContext"/>（opt-in，默认不启用）。
    /// 启用后，UI 事件处理器中的 <c>async</c>/<c>await</c> 续延会自动恢复回本宿主的 UI 线程；同一 UI 线程上的多个宿主共享引用计数，
    /// 最后一个宿主释放（或调用 <see cref="DisableSynchronizationContext"/>）时恢复安装前的上下文。
    /// </summary>
    public DispatcherSynchronizationContext EnableSynchronizationContext()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UIHost));
        if (_dispatcher is null)
            throw new InvalidOperationException("UIHost does not have an IDispatcher; cannot enable SynchronizationContext.");
        _dispatcher.VerifyAccess();
        if (_syncContextLease is { } existing)
        {
            if (System.Threading.SynchronizationContext.Current is null)
                System.Threading.SynchronizationContext.SetSynchronizationContext(existing.Context);
            return existing.Context;
        }

        for (var node = t_syncContextLease; node is not null; node = node.Next)
        {
            if (ReferenceEquals(node.Dispatcher, _dispatcher))
            {
                node.RefCount++;
                _syncContextLease = node;
                _syncContextThreadId = Environment.CurrentManagedThreadId;
                if (System.Threading.SynchronizationContext.Current is null)
                    System.Threading.SynchronizationContext.SetSynchronizationContext(node.Context);
                return node.Context;
            }
        }

        var context = new DispatcherSynchronizationContext(_dispatcher);
        var previous = System.Threading.SynchronizationContext.Current;
        var lease = new SyncContextLease(_dispatcher, context, previous, t_syncContextLease);
        t_syncContextLease = lease;
        System.Threading.SynchronizationContext.SetSynchronizationContext(context);
        _syncContextLease = lease;
        _syncContextThreadId = Environment.CurrentManagedThreadId;
        return context;
    }

    /// <summary>取消本宿主对 UI 线程 <see cref="DispatcherSynchronizationContext"/> 的启用（若为该线程最后一个持有者则恢复原上下文）。</summary>
    public void DisableSynchronizationContext()
    {
        var lease = _syncContextLease;
        if (lease is null) return;
        _syncContextLease = null;
        if (Environment.CurrentManagedThreadId != _syncContextThreadId) return;
        if (--lease.RefCount > 0) return;

        // 从当前线程链表中摘除
        if (ReferenceEquals(t_syncContextLease, lease))
        {
            t_syncContextLease = lease.Next;
        }
        else
        {
            for (var prev = t_syncContextLease; prev is not null; prev = prev.Next)
            {
                if (ReferenceEquals(prev.Next, lease))
                {
                    prev.Next = lease.Next;
                    break;
                }
            }
        }

        if (ReferenceEquals(System.Threading.SynchronizationContext.Current, lease.Context))
            System.Threading.SynchronizationContext.SetSynchronizationContext(lease.Previous);
    }

    [ThreadStatic]
    static SyncContextLease? t_syncContextLease;

    sealed class SyncContextLease
    {
        public readonly IDispatcher Dispatcher;
        public readonly DispatcherSynchronizationContext Context;
        public readonly System.Threading.SynchronizationContext? Previous;
        public SyncContextLease? Next;
        public int RefCount;

        public SyncContextLease(IDispatcher dispatcher, DispatcherSynchronizationContext context, System.Threading.SynchronizationContext? previous, SyncContextLease? next)
        {
            Dispatcher = dispatcher;
            Context = context;
            Previous = previous;
            Next = next;
            RefCount = 1;
        }
    }

    /// <summary>系统外观与输入设置；平台不提供时为 null。</summary>
    public PlatformSettings? PlatformSettings => _settings;

    /// <summary>
    /// 原生菜单栏：窗口级（Win32 / X11）或应用级（macOS，经平台后端解析）；平台不支持时为 null。
    /// </summary>
    public NativeMenuBar? MenuBar => Platform.MenuBar is { IsSupported: true } menu ? menu : null;

    /// <summary>窗口级原生子视图宿主管理器（design/31 §2.1）；平台不支持原生嵌入时为 null。</summary>
    public NativeViewHostManager? NativeViewHostManager => _window.GetFeature<NativeViewHostManager>();

    /// <summary>
    /// 托管这个宿主的顶层窗口（<see cref="AwAUI.UI.Window"/>）；宿主由 <see cref="AwApp.CreateHost"/> 直接创建时为 null。
    /// </summary>
    public Window? TopLevel { get; internal set; }

    /// <summary>平台报告窗口状态变化。</summary>
    public event Action<WindowState>? WindowStateChanged;

    /// <summary>平台报告窗口位置变化。</summary>
    public event Action<Point>? WindowPositionChanged;

    /// <summary>平台报告窗口激活状态变化。</summary>
    public event Action<bool>? WindowActivated;

    /// <summary>平台报告应用生命周期变化。</summary>
    public event Action<AppLifecycle>? LifecycleChanged;

    /// <summary>安全区变化（逻辑像素）。</summary>
    public event Action<Thickness>? SafeAreaChanged;

    /// <summary>扩展客户区模式下原生标题栏/系统按钮避让区变化（逻辑像素，design/58）。</summary>
    public event Action<Thickness>? TitleBarInsetsChanged;

    /// <summary>窗口客户端自绘装饰（CSD）状态变化（例如 Wayland 合成器动态切换 SSD/CSD，design/58）。</summary>
    public event Action<bool>? ClientSideDecorationsChanged;

    /// <summary>平台关闭请求（标题栏关闭按钮、Alt+F4）：返回 false 取消。由 <see cref="Window"/> 设置。</summary>
    internal Func<bool>? CloseRequested { get; set; }

    /// <summary>是否已批准关闭（<see cref="Window.Close()"/> 已询问过 <see cref="Closing"/>，平台不必再问）。</summary>
    internal bool CloseApproved { get; set; }

    /// <summary>
    /// 托管层模态输入屏障（design/35，D74）：为 true 时丢弃指针、按键与文本输入，
    /// 并在点击或误激活时触发 <see cref="ModalInteractionAttempted"/> 将栈顶模态子窗置前。
    /// </summary>
    internal bool IsModalBlocked { get; set; }

    /// <summary>窗口在模态阻塞态收到指针按下或平台激活时触发，由 <see cref="Window"/> 绑定至焦点回弹。</summary>
    internal Action? ModalInteractionAttempted { get; set; }

    /// <summary>
    /// 是否只光栅化相对上一帧变化的区域（<see cref="RenderPipeline.LastDamage"/> → <see cref="RenderOptions.Damage"/>）。
    /// 默认对软件后端，以及能跨帧保留窗口画面的 GPU 后端开启。默认值每帧按后端当前的
    /// <see cref="RenderBackend.Capabilities"/> 判断，GPU 后端运行中回退到软件后随之开启；显式赋值后固定为该值。
    /// </summary>
    public bool PartialRaster
    {
        get => _partialRaster ?? (_backend.Capabilities is var c && ((c & BackendCapabilities.Gpu) == 0
            || (c & (BackendCapabilities.ScrollShift | BackendCapabilities.SurfaceDamage)) != 0));
        set => _partialRaster = value;
    }

    readonly RenderBackend _backend;
    readonly ISoftwareLcdTextSurface? _softwareLcdTextSurface;
    LcdPixelGeometry _softwareLcdGeometry;
    readonly bool _transparentSupported;
    bool _defaultHitTestBridgeEnabled;
    bool? _partialRaster;
    bool _hasExplicitRootFontScale;
    Color _clearColor = Color.White;
    bool _hasExplicitClearColor;
    Func<Point, WindowHitTestKind>? _userNonClientHitTest;
    Func<Point, WindowHitTestKind>? _nonClientHitTestBridge;

    /// <summary>
    /// 每帧光栅化前清屏的颜色（根元素背景会覆盖它）。
    /// 窗口启用 <see cref="WindowOptions.TransparentBackground"/> 或非 <see cref="WindowBackdrop.None"/> 系统材质且平台支持、
    /// 同时未显式设置本属性时，默认自动采用 <see cref="Color.Transparent"/> 以透出底层桌面或系统材质（design/58，D91）。
    /// </summary>
    public Color ClearColor
    {
        get => _clearColor;
        set
        {
            _clearColor = value;
            _hasExplicitClearColor = true;
        }
    }

    /// <summary>
    /// 可选的非客户区命中测试回调（design/58，D90–D91）：优先生效；返回 <see cref="WindowHitTestKind.Default"/> 时
    /// 自动回落至元素树的 <c>data-window-region</c> 声明式命中测试。
    /// </summary>
    public Func<Point, WindowHitTestKind>? NonClientHitTest
    {
        get => _userNonClientHitTest;
        set
        {
            _userNonClientHitTest = value;
            if (_disposed) return;
            if (value is not null)
            {
                if (_nonClientHitTestBridge is null)
                {
                    _nonClientHitTestBridge = ResolveNonClientHitTest;
                    _window.NonClientHitTest = _nonClientHitTestBridge;
                }
            }
            else if (!_defaultHitTestBridgeEnabled && _nonClientHitTestBridge is not null)
            {
                if (ReferenceEquals(_window.NonClientHitTest, _nonClientHitTestBridge))
                    _window.NonClientHitTest = null;
                _nonClientHitTestBridge = null;
            }
        }
    }

    internal void SyncBackdropClearColor(WindowBackdrop effectiveBackdrop)
    {
        if (_hasExplicitClearColor) return;
        _clearColor = (_transparentSupported || effectiveBackdrop != WindowBackdrop.None) ? Color.Transparent : Color.White;
    }

    /// <summary>
    /// 按用户回调与元素树 <c>data-window-region</c> 属性解析指定客户区逻辑坐标的非客户区命中语义（design/58，D91）。
    /// </summary>
    public WindowHitTestKind HitTestWindowRegion(Point clientPoint) => ResolveNonClientHitTest(clientPoint);

    WindowHitTestKind ResolveNonClientHitTest(Point clientPoint)
    {
        if (_disposed) return WindowHitTestKind.Default;
        if (_userNonClientHitTest is { } custom)
        {
            var customResult = custom(clientPoint);
            if (customResult != WindowHitTestKind.Default) return customResult;
        }
        var hit = Pipeline.HitTest(WindowToContent(clientPoint));
        return ResolveElementWindowRegion(hit);
    }

    internal static WindowHitTestKind ResolveElementWindowRegion(Element? element)
    {
        bool encounteredInteractive = false;
        for (var cur = element; cur is not null; cur = cur.Parent)
        {
            var raw = cur.GetAttribute("data-window-region");
            if (raw is not null)
            {
                var parsed = ParseWindowHitTestRegion(raw);
                if (parsed != WindowHitTestKind.Default)
                {
                    if (encounteredInteractive && parsed == WindowHitTestKind.Caption)
                        return WindowHitTestKind.Client;
                    return parsed;
                }
            }
            if (!encounteredInteractive && IsInteractiveControl(cur))
                encounteredInteractive = true;
        }
        return WindowHitTestKind.Default;
    }

    static bool IsInteractiveControl(Element element)
    {
        if (element.IsDisabled) return false;
        if (element.IsFocusable) return true;
        if (IsInteractiveRole(element.Role)) return true;
        if (element.GetAttribute("role") is { } roleAttr && IsInteractiveRoleAttribute(roleAttr)) return true;
        if (element.GetHandler(EventKind.Click) is not null
            || element.GetHandler(EventKind.PointerDown) is not null
            || element.GetHandler(EventKind.Tap) is not null
            || element.GetHandler(EventKind.LongPress) is not null)
            return true;

        var tag = element.Tag;
        if (string.Equals(tag, "button", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tag, "input", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tag, "textarea", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tag, "select", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(tag, "a", StringComparison.OrdinalIgnoreCase) && element.GetAttribute("href") is not null)
            return true;
        var contentEditable = element.GetAttribute("contenteditable");
        if (contentEditable is not null && !string.Equals(contentEditable, "false", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    static bool IsInteractiveRole(Role role) => role is
        Role.Button or Role.Link or Role.TextBox or Role.CheckBox or Role.Radio or Role.Switch
        or Role.Slider or Role.ComboBox or Role.Option or Role.TreeItem or Role.Tab or Role.MenuItem;

    static bool IsInteractiveRoleAttribute(string value)
    {
        ReadOnlySpan<char> span = value.AsSpan().Trim();
        return span.Equals("button", StringComparison.OrdinalIgnoreCase)
            || span.Equals("link", StringComparison.OrdinalIgnoreCase)
            || span.Equals("textbox", StringComparison.OrdinalIgnoreCase)
            || span.Equals("checkbox", StringComparison.OrdinalIgnoreCase)
            || span.Equals("radio", StringComparison.OrdinalIgnoreCase)
            || span.Equals("switch", StringComparison.OrdinalIgnoreCase)
            || span.Equals("slider", StringComparison.OrdinalIgnoreCase)
            || span.Equals("combobox", StringComparison.OrdinalIgnoreCase)
            || span.Equals("option", StringComparison.OrdinalIgnoreCase)
            || span.Equals("treeitem", StringComparison.OrdinalIgnoreCase)
            || span.Equals("tab", StringComparison.OrdinalIgnoreCase)
            || span.Equals("menuitem", StringComparison.OrdinalIgnoreCase);
    }

    internal static WindowHitTestKind ParseWindowHitTestRegion(string? value)
    {
        if (string.IsNullOrEmpty(value)) return WindowHitTestKind.Default;
        ReadOnlySpan<char> span = value.AsSpan().Trim();
        if (span.IsEmpty) return WindowHitTestKind.Default;
        if (span.Equals("caption", StringComparison.OrdinalIgnoreCase) || span.Equals("drag", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.Caption;
        if (span.Equals("client", StringComparison.OrdinalIgnoreCase) || span.Equals("no-drag", StringComparison.OrdinalIgnoreCase) || span.Equals("none", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.Client;
        if (span.Equals("minimize", StringComparison.OrdinalIgnoreCase) || span.Equals("min", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.MinimizeButton;
        if (span.Equals("maximize", StringComparison.OrdinalIgnoreCase) || span.Equals("max", StringComparison.OrdinalIgnoreCase) || span.Equals("restore", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.MaximizeButton;
        if (span.Equals("close", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.CloseButton;
        if (span.Equals("sysmenu", StringComparison.OrdinalIgnoreCase) || span.Equals("system-menu", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.SystemMenu;
        if (span.Equals("resize-w", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-west", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-left", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeWest;
        if (span.Equals("resize-e", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-east", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-right", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeEast;
        if (span.Equals("resize-n", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-north", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-top", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeNorth;
        if (span.Equals("resize-s", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-south", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-bottom", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeSouth;
        if (span.Equals("resize-nw", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-northwest", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-top-left", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeNorthWest;
        if (span.Equals("resize-ne", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-northeast", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-top-right", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeNorthEast;
        if (span.Equals("resize-sw", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-southwest", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-bottom-left", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeSouthWest;
        if (span.Equals("resize-se", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-southeast", StringComparison.OrdinalIgnoreCase) || span.Equals("resize-bottom-right", StringComparison.OrdinalIgnoreCase))
            return WindowHitTestKind.ResizeSouthEast;
        return WindowHitTestKind.Default;
    }

    /// <summary>最近一帧的统计。</summary>
    public HostFrameStatistics LastFrame { get; private set; }

    /// <summary>渲染后端的名字（DevTools 的 App.getInfo 报告它）。</summary>
    public string BackendName => _backend.Name;

    /// <summary>渲染后端（DevTools 的 Render 域用它做离屏回放与截图）。</summary>
    internal RenderBackend Backend => _backend;

    /// <summary>最近一次交给渲染后端的 DisplayList（应用帧；启用 DevTools 且有高亮时含叠加层）。</summary>
    public DisplayList PresentedFrame { get; private set; } = DisplayList.Empty;

    /// <summary>
    /// 捕获当前窗口已呈现帧的位图快照（例如用于跨主题裁剪转场）。调用方负责释放返回的 <see cref="Bitmap"/>；
    /// 视口为空或尚未渲染时返回 null。
    /// </summary>
    public Bitmap? CaptureSnapshot(float? scale = null) => CaptureRegion(null, scale);

    /// <summary>
    /// 捕获指定元素在当前帧中区域的位图快照（例如用于黑洞吸入、翻页、贴纸剥离、像素粒子消散等视觉特效）。
    /// 调用方负责释放返回的 <see cref="Bitmap"/>；元素未布局或不可见时返回 null。
    /// </summary>
    public Bitmap? CaptureElementSnapshot(Element element, float? scale = null)
    {
        if (_disposed || element is null) return null;
        var rect = element.GetBoundingClientRect();
        if (!rect.IsFinite || rect.IsEmpty) return null;
        return CaptureRegion(rect, scale);
    }

    /// <summary>
    /// 将指定元素子树隔离渲染到离屏位图（默认透明底），可选排除 <paramref name="exclude"/> 集合内的子元素。
    /// 避免整帧裁剪带来的父背景圆角渗色，适合黑洞吸入、翻页、贴纸剥离、粒子消散等像素级特效。
    /// </summary>
    public Bitmap? CaptureSubtreeSnapshot(Element element, float? scale = null, Color? clear = null, IReadOnlySet<Element>? exclude = null)
    {
        if (_disposed || element is null) return null;
        var list = Pipeline.TryRecordSubtreeDisplayList(element, exclude, out var bounds);
        if (list is null || list.IsEmpty || bounds.IsEmpty) return null;
        double s = scale ?? Pipeline.Scale;
        if (!(s > 0)) s = 1;
        if (s > 8) s = 8;
        var size = PixelSize.FromSize(new Size(bounds.Width, bounds.Height), s);
        if (size.IsEmpty) return null;
        using var target = _backend.CreateOffscreenTarget(size, s);
        target.Render(list, new RenderOptions(clear ?? Color.Transparent, visualSlots: Pipeline.VisualSlots));
        return ReadSnapshot(target, size);
    }

    Bitmap? CaptureRegion(Rect? crop, float? scale)
    {
        if (_disposed) return null;
        var list = Pipeline.Frame;
        if (list.IsEmpty) list = PresentedFrame;
        if (list.IsEmpty) return null;
        var viewport = Pipeline.Viewport;
        if (!(viewport.Width > 0) || !(viewport.Height > 0)) return null;
        double s = scale ?? Pipeline.Scale;
        if (!(s > 0)) s = 1;
        if (s > 8) s = 8;

        Rect region = new Rect(0, 0, viewport.Width, viewport.Height);
        DisplayList renderList = list;
        if (crop is { } c && c.IsFinite)
        {
            region = c.Intersect(region);
            if (region.IsEmpty) return null;
            using var dc = new DrawingContext(64);
            dc.Translate(-region.X, -region.Y);
            dc.DrawDisplayList(list);
            renderList = dc.Finish();
        }

        var size = PixelSize.FromSize(new Size(region.Width, region.Height), s);
        if (size.IsEmpty) return null;
        using var target = _backend.CreateOffscreenTarget(size, s);
        target.Render(renderList, new RenderOptions(ClearColor, visualSlots: Pipeline.VisualSlots));
        return ReadSnapshot(target, size);
    }

    static unsafe Bitmap ReadSnapshot(RenderTarget target, PixelSize size)
    {
        // 软件与 GPU 回读的像素均已预乘。直接写入新建位图的连续行，避免整图复制和再次预乘。
        int bytes = checked(size.Width * size.Height * 4);
        var bitmap = new Bitmap(size, PixelFormat.Rgba8888);
        try
        {
            var pixels = new Span<byte>((void*)bitmap.Address, bytes);
            target.ReadPixels(new PixelRect(0, 0, size.Width, size.Height), pixels, bitmap.Format);
            bitmap.Invalidate();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    // ------------------------------------------------------------ DevTools

    /// <summary>本窗口的 DevTools 接入；没有启用时为 null。</summary>
    public UIDevTools? DevTools => _devTools;

    /// <summary>
    /// 启用 DevTools（design/06）：把窗口登记为调试目标（元素树、CSS、高亮与拾取），F12 切换拾取模式，
    /// 可选地在本机 WebSocket 上监听（<see cref="UIDevToolsOptions.ListenWebSocket"/>）。重复调用返回已有的实例。
    /// 诊断被特性开关 <c>AwAUI.Diagnostics.Enabled</c> 关闭时抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    public UIDevTools EnableDevTools(UIDevToolsOptions? options = null)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UIHost));
        if (_devTools is not null) return _devTools;
        if (!AwAUI.Diagnostics.DiagnosticsFeature.IsEnabled)
            throw new InvalidOperationException("DevTools are disabled by the '" + AwAUI.Diagnostics.DiagnosticsFeature.SwitchName + "' feature switch.");
        _devTools = new UIDevTools(this, options ?? new UIDevToolsOptions(), _dispatcher);
        RequestFrame();
        return _devTools;
    }

    /// <summary>叠加层内容变化：下一帧重新合成并呈现。</summary>
    internal void OnOverlayChanged() => RequestFrame();

    /// <summary>当前根字体缩放倍数（<c>rem</c> 基准倍数，默认 1.0）。</summary>
    public double RootFontScale => Pipeline.RootFontScale;

    // ------------------------------------------------------------ 内容缩放（应用级界面缩放）

    /// <summary><see cref="ContentScale"/> 的下限。</summary>
    public const double MinContentScale = 0.25;

    /// <summary><see cref="ContentScale"/> 的上限。</summary>
    public const double MaxContentScale = 5.0;

    double _contentScale = 1.0;
    Size _windowClientSize;
    double _windowScale = 1.0;
    Thickness _windowSafeArea;

    /// <summary>
    /// 内容缩放倍数（默认 1.0）：在平台 DPI 缩放之上把整个窗口内容统一放大或缩小，对应浏览器 / Electron 的页面缩放
    /// （例如编辑器的 <c>window.zoomLevel</c>）。
    /// <list type="bullet">
    /// <item>布局视口 = 窗口客户区 / <see cref="ContentScale"/>；<c>px</c>、<c>em</c>、<c>rem</c>、视口单位与媒体查询都按缩放后的视口计算。</item>
    /// <item>光栅化缩放 = <see cref="WindowImpl.RenderScale"/> × <see cref="ContentScale"/>（<see cref="EffectiveRenderScale"/>），
    /// 文本、矢量与 <see cref="DrawingSurfaceElement"/> 内容按放大后的设备像素重新光栅化，而不是拉伸位图。</item>
    /// <item>指针、滚轮、手势、拖放与非客户区命中测试的窗口坐标先除以它再派发；原生子视图几何、输入法插入点与无障碍边界再乘回窗口坐标。</item>
    /// </list>
    /// 取值限制在 [<see cref="MinContentScale"/>, <see cref="MaxContentScale"/>]，非有限或非正值按 1.0 处理。
    /// </summary>
    public double ContentScale
    {
        get => _contentScale;
        set => SetContentScale(value);
    }

    /// <summary>窗口 DPI 缩放与 <see cref="ContentScale"/> 的乘积：一个内容逻辑像素对应的设备像素数。</summary>
    public double EffectiveRenderScale => _windowScale * _contentScale;

    /// <summary><see cref="ContentScale"/> 变化后触发（参数为新的倍数）。</summary>
    public event Action<double>? ContentScaleChanged;

    /// <summary>设置 <see cref="ContentScale"/>；值（限制之后）确有变化时返回 true，并在下一帧重新布局与整帧重画。</summary>
    public bool SetContentScale(double scale)
    {
        scale = NormalizeContentScale(scale);
        if (scale == _contentScale) return false;
        _contentScale = scale;
        Root.Input.ContentScale = scale;
        if (_disposed) return true;
        ApplyContentViewport();
        // 渲染目标的物理像素尺寸不变，只改变逻辑像素到设备像素的映射
        var size = _pendingTargetSize ?? _target.PixelSize;
        if (!size.IsEmpty) ResizeTarget(size);
        _needsPresent = true;
        // 平台无障碍快照的边界按窗口坐标给出，倍数变化后要重新推送
        if (_accessibilityConnection is not null) Root.Accessibility.Invalidate();
        ContentScaleChanged?.Invoke(scale);
        RequestFrame();
        return true;
    }

    internal static double NormalizeContentScale(double scale)
    {
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0) return 1.0;
        return Math.Clamp(scale, MinContentScale, MaxContentScale);
    }

    /// <summary>窗口客户区坐标 → 内容坐标。</summary>
    public Point WindowToContent(Point windowPoint) => _contentScale == 1
        ? windowPoint
        : new Point((float)(windowPoint.X / _contentScale), (float)(windowPoint.Y / _contentScale));

    /// <summary>内容坐标 → 窗口客户区坐标。</summary>
    public Point ContentToWindow(Point contentPoint) => _contentScale == 1
        ? contentPoint
        : new Point((float)(contentPoint.X * _contentScale), (float)(contentPoint.Y * _contentScale));

    /// <summary>内容矩形 → 窗口客户区矩形。</summary>
    public Rect ContentToWindow(Rect contentRect) => ScaleRect(contentRect, _contentScale);

    // 不按 IsEmpty 短路：插入点矩形宽度为 0，但位置仍需要换算
    internal static Rect ScaleRect(Rect r, double factor) => factor == 1
        ? r
        : new Rect((float)(r.X * factor), (float)(r.Y * factor), (float)(r.Width * factor), (float)(r.Height * factor));

    /// <summary>把最近一次平台报告的客户区尺寸、DPI 与安全区按 <see cref="ContentScale"/> 换算后交给管线。</summary>
    void ApplyContentViewport()
    {
        double z = _contentScale;
        var size = z == 1
            ? _windowClientSize
            : new Size((float)(_windowClientSize.Width / z), (float)(_windowClientSize.Height / z));
        Pipeline.SetViewport(size, (float)(_windowScale * z));
        var insets = _windowSafeArea;
        Pipeline.SetSafeArea(z == 1 ? insets : new Thickness(insets.Left / z, insets.Top / z, insets.Right / z, insets.Bottom / z));
    }

    /// <summary>
    /// 设置根字体缩放倍数（design/24 §1，供 iOS Dynamic Type / Android <c>fontScale</c> 或应用无障碍缩放使用）。
    /// </summary>
    public void SetRootFontScale(double scale)
    {
        _hasExplicitRootFontScale = true;
        if (!_disposed && Pipeline.SetRootFontScale(scale)) RequestFrame();
    }

    /// <summary>每帧结束（光栅化之后）触发。</summary>
    public event Action<UIHost>? FrameCompleted;

    /// <summary>窗口关闭后触发。</summary>
    public event Action<UIHost>? Closed;

    Dictionary<StyleSheet, CascadeStyleSheet>? _hostStyleSheets;

    /// <summary>加入应用样式表。</summary>
    public void AddStyleSheet(StyleSheet sheet)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        var added = Pipeline.AddStyleSheet(sheet);
        (_hostStyleSheets ??= new Dictionary<StyleSheet, CascadeStyleSheet>())[sheet] = added;
        RequestFrame();
    }

    /// <summary>幂等地加入应用样式表（已存在同一引用时跳过，避免并发快照与动态同步重复叠加）。</summary>
    internal void EnsureStyleSheet(StyleSheet sheet)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        if (_hostStyleSheets is not null && _hostStyleSheets.ContainsKey(sheet)) return;
        AddStyleSheet(sheet);
    }

    /// <summary>移除先前经 <see cref="AddStyleSheet(StyleSheet)"/> 加入的样式表。</summary>
    public bool RemoveStyleSheet(StyleSheet sheet)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        if (_hostStyleSheets is null || !_hostStyleSheets.TryGetValue(sheet, out var cascade)) return false;
        _hostStyleSheets.Remove(sheet);
        bool removed = Pipeline.RemoveStyleSheet(cascade);
        if (removed) RequestFrame();
        return removed;
    }

    /// <summary>解析并加入应用样式表。</summary>
    public void AddStyleSheet(string css, string? sourceName = null) => Pipeline.AddStyleSheet(css, sourceName);

    bool _configuringBeforeFirstFrame;
    bool _suppressDirectRootSync;

    /// <summary>宿主挂载或卸载根节点时通知所属 <see cref="Window"/> 保持 <see cref="Window.Content"/> 同步。</summary>
    internal Action<Node?>? RootNodeChanged;

    /// <summary>挂载根节点（通常是根组件）并请求第一帧；若在帧执行期间调用则延迟到下一帧生效。</summary>
    public void Mount(Node root)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        if (_disposed) return;
        if (_configuringBeforeFirstFrame)
        {
            Root.SetPendingRoot(root);
            RootNodeChanged?.Invoke(root);
            return;
        }
        if (_inRunFrame || Root.IsInFrame)
        {
            Root.SetPendingRoot(root);
            Pipeline.InvalidateAll();
            _needsPresent = true;
            RootNodeChanged?.Invoke(root);
            RequestFrame();
            return;
        }
        Mount(root, null);
    }

    /// <summary>卸载当前根节点并请求清屏呈现；若在帧执行期间调用则延迟到下一帧生效。</summary>
    public void Unmount()
    {
        if (_disposed) return;
        if (_configuringBeforeFirstFrame)
        {
            Root.SetPendingRoot(null);
            RootNodeChanged?.Invoke(null);
            return;
        }
        if (_inRunFrame || Root.IsInFrame)
        {
            Root.SetPendingRoot(null);
            Pipeline.InvalidateAll();
            _needsPresent = true;
            RootNodeChanged?.Invoke(null);
            RequestFrame();
            return;
        }
        Pipeline.InvalidateAll();
        _suppressDirectRootSync = true;
        try
        {
            Root.Unmount();
        }
        finally
        {
            _suppressDirectRootSync = false;
        }
        _needsPresent = true;
        RootNodeChanged?.Invoke(null);
        SyncNativeViews();
        ApplySizeToContent();
        RequestFrame();
    }

    /// <summary>调用方直接调用 <see cref="UIRoot.Mount"/> / <see cref="UIRoot.Unmount"/> 时，确保宿主同步呈现并清理旧像素。</summary>
    internal void OnDirectRootTreeReplaced(Node? root)
    {
        if (_suppressDirectRootSync || _disposed) return;
        RootNodeChanged?.Invoke(root);
        if (_inRunFrame) return;
        Pipeline.InvalidateAll();
        _needsPresent = true;
        SyncNativeViews();
        ApplySizeToContent();
        RequestFrame();
    }

    /// <summary>
    /// 挂载根节点；<paramref name="beforeFirstFrame"/> 在根节点登记之后、挂载帧之前运行（宿主配置回调：主题、服务容器等），
    /// 使首帧直接以配置后的样式构建，而不是先按未配置状态完整排版一遍、配置后再整体重排。
    /// </summary>
    internal void Mount(Node root, Action<UIHost>? beforeFirstFrame)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        if (Root.RootNode is not null)
        {
            Pipeline.InvalidateAll();
            _needsPresent = true;
        }
        if (beforeFirstFrame is not null)
        {
            Root.SetPendingRoot(root);
            _configuringBeforeFirstFrame = true;
            try
            {
                beforeFirstFrame(this);
            }
            finally
            {
                _configuringBeforeFirstFrame = false;
            }
        }
        // 立即执行一帧（Build → Style → Layout → Paint）；光栅化留给下一次帧时钟回调
        long sw = Stopwatch.GetTimestamp();
        _suppressDirectRootSync = true;
        try
        {
            if (beforeFirstFrame is null) Root.Mount(root);
            else Root.RunFrame();
        }
        finally
        {
            _suppressDirectRootSync = false;
        }
        RootNodeChanged?.Invoke(Root.RootNode);
        double total = FrameClock.ElapsedMs(sw);
        var t = Pipeline.LastTimings;
        LastFrame = new HostFrameStatistics(Root.FrameNumber, Math.Max(0, total - t.StyleMs - t.LayoutMs - t.PaintMs), t, 0, total, false);
        MountStatistics = LastFrame;
        if (AwAUI.Diagnostics.DiagnosticsFeature.IsEnabled && _dispatcher is not null)
            _agentSession ??= AgentSession.TryAttach(this);
        SyncNativeViews();
        ApplySizeToContent();
        RequestFrame();
    }

    /// <summary>挂载那一帧的统计（不含光栅化）。</summary>
    public HostFrameStatistics MountStatistics { get; private set; }

    /// <summary>
    /// 回收渲染后端与文本引擎中的空闲缓存以降低内存 / 显存占用（例如窗口失焦、进入空闲或显式降内存时调用）。
    /// <paramref name="aggressive"/> 为 <c>true</c> 时执行激进回收：等待 GPU 队列空闲并清空全部保留层、离屏纹理池、
    /// 图片纹理缓存及空闲解码图片保留池；后续帧按需重建。只能在 UI 线程上调用。
    /// </summary>
    public void TrimMemory(bool aggressive = false)
    {
        if (_disposed) return;
        _backend.TrimMemory(aggressive);
        Pipeline.TextEngine?.ClearCaches();
        if (aggressive)
            Root.Images.ClearRetained();
    }

    /// <summary>请求在下一个垂直同步时执行一帧。</summary>
    public void RequestFrame()
    {
        if (_disposed) return;
        if (_suppressFrameRequest)
        {
            _frameRequestSuppressed = true;
            return;
        }
        _window.RequestFrame();
    }

    /// <summary>
    /// 立即执行一帧：Build → Style → Layout → Paint，若有新内容则光栅化到窗口。平台帧时钟经 <see cref="IWindowEvents.OnFrame"/> 调用它；
    /// 测试与无窗口渲染也可以直接调用。启用 DevTools 渲染慢放或暂停时，遵循当前帧节流/步进配置。
    /// </summary>
    public void RunFrame() => RunPacedFrame(CurrentTimestamp(), fromVSync: false);

    // ------------------------------------------------------------ DevTools 渲染慢放与单帧步进（#347）

    double? _slowMotionFps;
    double _slowMotionTimeScale = 1.0;
    bool _framePacingPaused;
    int _pendingStepFrames;
    bool _allowPausedInternalRedraw;
    long _lastPacedFrameTicks;
    IDisposable? _pacedFrameTimer;

    internal (double? TargetFps, double TimeScale, bool Paused) GetFramePacing() =>
        (_slowMotionFps, _slowMotionTimeScale, _framePacingPaused);

    internal (double? TargetFps, double TimeScale, bool Paused) SetFramePacing(
        bool targetFpsSpecified,
        double? targetFps,
        double? timeScale,
        bool? paused)
    {
        if (targetFpsSpecified)
            _slowMotionFps = targetFps is { } fps && double.IsFinite(fps) ? Math.Clamp(fps, 0.1, 240.0) : null;

        if (timeScale is { } ts && double.IsFinite(ts))
            _slowMotionTimeScale = Math.Clamp(ts, 0.01, 2.0);
        else if (targetFpsSpecified)
            _slowMotionTimeScale = _slowMotionFps is { } fps ? Math.Clamp(fps / 60.0, 1.0 / 60.0, 1.0) : 1.0;

        if (paused is { } p) _framePacingPaused = p;
        CancelPacedFrameTimer();
        Pipeline.SetAnimationTimePacing(_slowMotionTimeScale, _framePacingPaused);
        _lastPacedFrameTicks = -1;
        if (!_framePacingPaused)
        {
            _pendingStepFrames = 0;
            _allowPausedInternalRedraw = false;
            RequestFrame();
        }
        return GetFramePacing();
    }

    // 仅停靠面板请求额外重绘，不能把独立面板所检查窗口的动画请求当成内部重绘吞掉。
    internal void RequestPausedPanelRedraw()
    {
        if (!_framePacingPaused) return;
        _allowPausedInternalRedraw = true;
        RequestFrame();
    }

    internal long StepFrame(int count = 1)
    {
        _pendingStepFrames = Math.Min(60, _pendingStepFrames + Math.Clamp(count, 1, 60));
        CancelPacedFrameTimer();
        RequestFrame();
        return Root.FrameNumber;
    }

    void CancelPacedFrameTimer()
    {
        _pacedFrameTimer?.Dispose();
        _pacedFrameTimer = null;
    }

    void SchedulePacedFrameWake(long remainingTicks)
    {
        if (_disposed || _pacedFrameTimer is not null) return;
        var clock = Root.Clock ?? (_dispatcher is null ? null : UIClock.CreateSystem(_dispatcher));
        _pacedFrameTimer = clock?.Schedule(TimeSpan.FromTicks(remainingTicks), OnPacedFrameWake);
    }

    void OnPacedFrameWake()
    {
        _pacedFrameTimer = null;
        if (_disposed || _framePacingPaused) return;
        RequestFrame();
    }

    void RunPacedFrame(TimeSpan timestamp, bool fromVSync = true)
    {
        if (_disposed) return;
        if (!_framePacingPaused && _slowMotionFps is null)
        {
            RunFrameCore(timestamp, fromVSync: fromVSync);
            return;
        }

        bool redrawPanel = _allowPausedInternalRedraw;
        _allowPausedInternalRedraw = false;
        // 节流和唤醒用同一单调时钟，包括无头平台的虚拟时钟。
        long now = (Root.Clock?.Now ?? CurrentTimestamp()).Ticks;
        if (_pendingStepFrames > 0)
        {
            _pendingStepFrames--;
            if (_framePacingPaused) Pipeline.QueueAnimationStep(1.0 / 60.0);
        }
        else if (_framePacingPaused)
        {
            if (redrawPanel) RunFrameCore(timestamp, internalRedrawOnly: true, fromVSync: false);
            return;
        }
        else if (_slowMotionFps is { } fps && _lastPacedFrameTicks >= 0)
        {
            long interval = (long)Math.Round(TimeSpan.TicksPerSecond / fps);
            long remaining = interval - (now - _lastPacedFrameTicks);
            if (remaining > 0)
            {
                SchedulePacedFrameWake(remaining);
                if (redrawPanel) RunFrameCore(timestamp, internalRedrawOnly: true, fromVSync: false);
                return;
            }
        }

        _lastPacedFrameTicks = now;
        CancelPacedFrameTimer();
        RunFrameCore(timestamp, fromVSync: fromVSync);
        if (_pendingStepFrames > 0) RequestFrame();
    }

    // Platform frame clocks may be paused for background windows. Never acknowledge
    // a hot reload on the strength of a dispatcher callback alone.
    internal void PresentDebugFrame()
    {
        _needsPresent = true;
        RunFrameCore(CurrentTimestamp(), fromVSync: false);
    }

    internal string CurrentDebugTheme
    {
        get
        {
            // 优先反映应用在根元素上设置的显式主题（ShadcnTheme.SetDark / FluentTheme.SetVariant），再回落到系统深浅色偏好（#213）
            string? rootTheme = Root.RootElement.GetAttributeOverride("data-aw-theme");
            if (string.Equals(rootTheme, "dark", StringComparison.OrdinalIgnoreCase)) return "dark";
            if (string.Equals(rootTheme, "light", StringComparison.OrdinalIgnoreCase)) return "light";
            return Pipeline.IsPrefersDark ? "dark" : "light";
        }
    }

    internal void ResizeForDebug(Size size, double? scale)
    {
        if (scale is { } s)
        {
            if (!_window.SetClientSizeAndScale(size, s))
            {
                _window.SetClientSize(size);
                SetContentScale(s);
            }
        }
        else
        {
            _window.SetClientSize(size);
        }
        PresentDebugFrame();
    }

    internal string SetDebugTheme(string theme)
    {
        switch (theme.ToLowerInvariant())
        {
            case "dark":
                _window.SetTheme(WindowTheme.Dark);
                Pipeline.SetPrefersDark(true);
                break;
            case "light":
                _window.SetTheme(WindowTheme.Light);
                Pipeline.SetPrefersDark(false);
                break;
            case "system":
                _window.SetTheme(WindowTheme.System);
                Pipeline.SetPrefersDark(_appearance?.PrefersDark ?? false);
                break;
            default:
                throw new ArgumentException("Theme must be light, dark, or system.");
        }
        PresentDebugFrame();
        return CurrentDebugTheme;
    }

    TimeSpan CurrentTimestamp()
    {
        double elapsedSeconds = (Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency;
        return elapsedSeconds > 0 ? TimeSpan.FromSeconds(elapsedSeconds) : TimeSpan.Zero;
    }

    void RunFrameCore(TimeSpan timestamp, bool internalRedrawOnly = false, bool fromVSync = false)
    {
        if (_disposed) return;
        if (_inRunFrame || _targetBusy)
        {
            // 防御平台回调重入（例如 Windows COM/TSF/UIA 模态循环在帧内再次触发 OnFrame）：
            // 不重入 Root.RunFrame()，记下待补帧并在外层帧完成后重新请求一帧。
            _reentrantFrameRequested = true;
            return;
        }
        _inRunFrame = true;
        bool ranRootFrame = false;
        if (fromVSync && !internalRedrawOnly) Root.BeginVSyncFrame(timestamp);
        try
        {
            long sw = Stopwatch.GetTimestamp();
            // 上一次提交期间收到的最后一个物理尺寸，在取得新后备缓冲之前应用。
            if (_pendingTargetSize is { } pending) ResizeTarget(pending);
            if (!internalRedrawOnly)
            {
                _suppressFrameRequest = true;
                _frameRequestSuppressed = false;
                try
                {
                    // 先推进逐帧动画：它们写入的状态与重绘请求由紧接着的 Root.RunFrame 在本帧内处理
                    Root.RunFrameCallbacks();
                    TickGpuViewports(timestamp);
                }
                finally
                {
                    _suppressFrameRequest = false;
                }
            }
            // 整帧重绘的后端不消费像素搬移与脏矩形，跳过 RenderPipeline 里的滚动搬移安全遍历与损伤收集/分解
            bool fullRaster = !PartialRaster;
            // 只会按受损区域重画、不会搬移像素的 GPU 后端：滚动帧的损伤必须是整个滚动区域，不能只有新露出的条带
            Pipeline.SuppressScrollShift = fullRaster
                || (_backend.Capabilities & (BackendCapabilities.Gpu | BackendCapabilities.ScrollShift)) == BackendCapabilities.Gpu;
            Pipeline.SuppressDamageTracking = fullRaster;
            _frameRequestSuppressed = false;
            ranRootFrame = true;
            Root.RunFrame();
            bool surfacePresentDirty = Root.ConsumeGpuSurfacePresentDirty(Pipeline, out var surfaceDamage);
            double frameMs = FrameClock.ElapsedMs(sw);
            var timings = Pipeline.LastTimings;
            double buildMs = Math.Max(0, frameMs - timings.StyleMs - timings.LayoutMs - timings.PaintMs);
            double rasterMs = 0;
            bool rendered = false;
            if (_softwareLcdTextSurface is { } lcdSurface && (_backend.Capabilities & BackendCapabilities.SubpixelText) != 0)
            {
                var geometry = lcdSurface.LcdPixelGeometry;
                if (geometry != _softwareLcdGeometry)
                {
                    _softwareLcdGeometry = geometry;
                    _needsPresent = true; // 两种像素排列之间切换时不复用上一帧的像素。
                }
            }
            var dt = _devTools;
            bool overlay = dt is not null && dt.HasOverlay;
            int overlayVersion = dt?.OverlayVersion ?? -1;
            bool pipelineChanged = Pipeline.FrameVersion != _renderedVersion;
            var gate = _window as IWindowPresentationGate;
            if (gate is { NeedsInitialPresent: true }) _needsPresent = true;
            if (gate is not { CanPresent: false } &&
                (pipelineChanged || surfacePresentDirty || _needsPresent || overlay != _overlayShown || (overlay && overlayVersion != _renderedOverlayVersion)))
            {
                long r = Stopwatch.GetTimestamp();
                // DevTools 的叠加层画在应用帧之上（独立于应用的 DisplayList，不参与命中测试），跟随最新布局
                var frame = overlay ? dt!.Compose(Pipeline.Frame) : Pipeline.Frame;
                bool surfaceOnlyPresent = !pipelineChanged && surfacePresentDirty;
                var damage = surfaceOnlyPresent
                    ? ComputeSurfaceOnlyDamage(overlay, surfaceDamage)
                    : ComputeDamage(overlay);
                LastDamage = damage;
                bool submitted = damage is not { IsEmpty: true };
                // 纯滚动帧：把上一帧的像素按位移搬移，只重画新露出的条带（软件后端；GPU 交换链不保留像素，damage 为 null 时忽略）
                var shift = (damage is null || surfaceOnlyPresent) ? null : Pipeline.LastScrollShift;
                // 受损区域的精确分解：纯滚动帧用 LastScrollDamage（设备像素），其余局部光栅化用逻辑损伤矩形。
                // 不支持多矩形的后端忽略它，退回按 Damage 包围盒重画（结果相同）。
                IReadOnlyList<PixelRect>? damageRects = shift is null ? null : ExpandDamageRects(Pipeline.LastScrollDamage, _target.PixelSize);
                if (!surfaceOnlyPresent && damageRects is null && damage is { IsEmpty: false } && Pipeline.LastDamageRects is { Count: > 1 } logical)
                    damageRects = ExpandDamageRects(logical, Pipeline.Scale, _target.PixelSize);
                if (submitted)
                {
                    var options = new RenderOptions(ClearColor, damage, shift, damageRects, Pipeline.VisualSlots);
                    gate?.PreparePresent();
                    _targetBusy = true;
                    try { _target.Render(frame, options); }
                    finally { _targetBusy = false; }
                }
                PresentedFrame = frame;
                rasterMs = FrameClock.ElapsedMs(r);
                _renderedVersion = Pipeline.FrameVersion;
                _renderedOverlayVersion = overlayVersion;
                _overlayShown = overlay;
                _needsPresent = false;
                rendered = true;
                if (submitted && !_target.LastFramePresented)
                {
                    // 丢帧（RenderTarget.LastFramePresented：交换链没有给出可绘制纹理，窗口隐藏 / 最小化 / 超时）：表面仍显示更早的一帧。
                    // 下一个帧时钟节拍整帧重画（_needsPresent 使损伤为整个目标）；不在这里立即重试，取可绘制纹理可能阻塞约 1 秒
                    _needsPresent = true;
                    rendered = false;
                    DroppedFrames++;
                    RequestFrame();
                }
                else if (submitted)
                {
                    gate?.OnPresented();
                }
            }
            // 在帧呈现之后同步原生子视图显隐与几何，确保 Airspace 冻结快照已提交到表面后再隐藏原生视图，消除一帧白/黑闪。
            SyncNativeViews();
            try
            {
                if (_pointerInside && !_pointerPressed)
                {
                    if (timings.LayoutRan)
                    {
                        _pendingScrollRehover = false;
                        _lastScrollRehoverTicks = 0;
                        RehoverAfterLayout();
                    }
                    else if (Pipeline.LastFrameScrolled)
                    {
                        // 高频滚轮/触控板滚动期间节流悬停重算（避免每 8ms 触发卡片 :hover 与 transition-colors），停滚后补一次精确命中
                        long nowTicks = Stopwatch.GetTimestamp();
                        if (_lastScrollRehoverTicks == 0 || nowTicks - _lastScrollRehoverTicks >= ScrollRehoverIntervalTicks)
                        {
                            _lastScrollRehoverTicks = nowTicks;
                            _pendingScrollRehover = false;
                            RehoverAfterLayout();
                        }
                        else
                        {
                            _pendingScrollRehover = true;
                            ScheduleScrollRehover();
                        }
                    }
                    else if (_pendingScrollRehover)
                    {
                        _pendingScrollRehover = false;
                        _lastScrollRehoverTicks = 0;
                        RehoverAfterLayout();
                    }
                }
            }
            finally
            {
                UpdateCursor();
                if (!internalRedrawOnly)
                {
                    LastFrame = new HostFrameStatistics(Root.FrameNumber, buildMs, timings, rasterMs, FrameClock.ElapsedMs(sw), rendered)
                    {
                        Timestamp = timestamp,
                    };
                    // DevTools 的 Perf 采样需要本帧统计；FlushFrame 仍在 FrameCompleted 之前执行
                    dt?.AfterFrame();
                }
                else
                {
                    dt?.Agent.FlushFrame();
                }
            }
            // 滚动动画、惯性、覆盖式滚动条淡出、连续渲染 GPU 视口与逐帧回调需要后续的帧
            if (!internalRedrawOnly && (Pipeline.NeedsAnimationFrame || Root.HasPendingGpuViewportFrames || Root.HasPendingFrameCallbacks)) RequestFrame();
            // 布局之后：输入框的插入点矩形可能变了，通知输入法（候选窗跟随）
            Root.Input.AfterFrame();
            ApplySizeToContent();
            if (!internalRedrawOnly) FrameCompleted?.Invoke(this);
        }
        finally
        {
            if (fromVSync && !internalRedrawOnly) Root.EndVSyncFrame();
            _inRunFrame = false;
            bool needFollowUp = _pendingTargetSize.HasValue || _reentrantFrameRequested || (!ranRootFrame && _frameRequestSuppressed);
            _reentrantFrameRequested = false;
            _frameRequestSuppressed = false;
            if (needFollowUp && !_disposed)
                RequestFrame();
        }
    }

    List<GpuViewportElement>? _gpuViewportOrder;

    /// <summary>
    /// 驱动已注册且处于连续渲染（或手动请求重绘）状态的 <see cref="GpuViewportElement"/> 触发 <see cref="GpuViewport.OnRenderTick"/>；
    /// 没有活跃视口时零开销且不请求下一帧。
    /// </summary>
    void TickGpuViewports(TimeSpan timestamp)
    {
        var viewports = Root.GpuViewportsOrNull;
        if (viewports is null || viewports.Count == 0) return;

        var snapshot = _gpuViewportOrder ??= new List<GpuViewportElement>(viewports.Count);
        snapshot.Clear();
        for (int i = 0; i < viewports.Count; i++)
        {
            var vp = viewports[i];
            if (vp.NeedsTick) snapshot.Add(vp);
        }
        if (snapshot.Count == 0) return;

        for (int i = 0; i < snapshot.Count; i++)
        {
            if (_disposed) break;
            snapshot[i].TickRender(timestamp);
        }
        snapshot.Clear();
    }

    List<NativeViewHostElement>? _nativeViewOrder;
    List<NativeViewHostElement>? _nativeViewDirty;
    List<(NativeViewHostElement Element, bool Occluded)>? _nativeViewOcclusionChanges;

    /// <summary>
    /// 每帧布局之后、呈现之前，将已挂接的 <see cref="NativeViewHostElement"/> 几何、裁剪与可见性
    /// 以批量事务增量同步到平台原生覆盖层（design/31 §2.2），并检测更高层 <see cref="OverlayRoot"/> 浮层遮挡。
    /// 没有原生视图且无变化时零原生调用。
    /// </summary>
    void SyncNativeViews()
    {
        var hosts = Root.NativeViewHostsOrNull;
        if (hosts is null || hosts.Count == 0) return;
        var manager = _window.GetFeature<NativeViewHostManager>();
        if (manager is null) return;

        var ordered = _nativeViewOrder ??= new List<NativeViewHostElement>(hosts.Count);
        ordered.Clear();
        for (int i = 0; i < hosts.Count; i++) ordered.Add(hosts[i]);
        if (ordered.Count > 1)
        {
            ordered.Sort(static (a, b) =>
            {
                if (ReferenceEquals(a, b)) return 0;
                return (a.CompareDocumentPosition(b) & DocumentPosition.Following) != 0 ? -1 : 1;
            });
        }

        // 布局在内容坐标中进行；视口取管线（内容）视口，结果再按 ContentScale 换算到窗口客户区坐标
        var viewport = new Rect(0, 0, Pipeline.Viewport.Width, Pipeline.Viewport.Height);
        double scale = _window.RenderScale;
        float scaleF = (float)Math.Max(0.01, scale);
        bool hasOverlay = Root.Overlay.IsAttached;

        var dirty = _nativeViewDirty ??= new List<NativeViewHostElement>(ordered.Count);
        dirty.Clear();
        _nativeViewOcclusionChanges?.Clear();

        int zOrder = 0;
        for (int i = 0; i < ordered.Count; i++)
        {
            var el = ordered[i];
            int currentZ = el.AttachedSlot is not null ? zOrder++ : zOrder;
            var layout = ComputeNativeViewLayout(el, viewport, scale, scaleF, zOrder: currentZ, out var geometricClip);
            if (el.AttachedSlot is not null && el.TryPrepareLayoutUpdate(in layout)) dirty.Add(el);

            bool occluded = hasOverlay && !geometricClip.IsEmpty && IsOccludedByHigherOverlay(el, geometricClip);
            if (el.IsOccludedByOverlay != occluded)
            {
                (_nativeViewOcclusionChanges ??= new List<(NativeViewHostElement, bool)>()).Add((el, occluded));
            }
        }

        if (dirty.Count > 0)
        {
            manager.BeginLayoutTransaction();
            try
            {
                for (int i = 0; i < dirty.Count; i++) dirty[i].CommitPreparedLayout();
            }
            finally
            {
                manager.EndLayoutTransaction();
            }
        }

        if (_nativeViewOcclusionChanges is { Count: > 0 } changes)
        {
            for (int i = 0; i < changes.Count; i++)
                changes[i].Element.SetOverlayOccluded(changes[i].Occluded);
            changes.Clear();
        }
    }

    bool IsOccludedByHigherOverlay(NativeViewHostElement el, Rect targetRect)
    {
        var overlay = Root.Overlay;
        var layers = overlay.Layers;
        if (layers.Count == 0) return false;
        int elLayerIndex = overlay.IndexOfLayer(overlay.LayerOf(el));
        for (int i = elLayerIndex + 1; i < layers.Count; i++)
        {
            if (SubtreeIntersectsOverlayTarget(layers[i], targetRect)) return true;
        }
        return false;
    }

    static bool SubtreeIntersectsOverlayTarget(Element element, Rect targetRect)
    {
        var box = element.Render;
        var style = box?.Style;
        if (style is not null && (style.Display == CssDisplay.None || style.Opacity <= 0f)) return false;

        if (box is { HasBox: true } && style is not null
            && style.Visibility == CssVisibility.Visible)
        {
            bool visuallyPainted = style.PointerEvents != CssPointerEvents.None
                || style.ResolveColor(style.BackgroundColor).A > 0f
                || element is ReplacedElement
                || element.IsTextNode;
            if (visuallyPainted)
            {
                var boxRect = element.GetBoundingClientRect();
                if (!boxRect.IsEmpty && !boxRect.Intersect(targetRect).IsEmpty)
                    return true;
            }
        }

        var children = element.Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (SubtreeIntersectsOverlayTarget(children[i], targetRect)) return true;
        }
        return false;
    }

    NativeViewLayout ComputeNativeViewLayout(NativeViewHostElement el, Rect viewport, double scale, float scaleF, int zOrder, out Rect geometricClip)
    {
        var box = el.Render;
        if (box is null || !box.HasBox || box.Style is not { } style || style.Display == CssDisplay.None || style.Opacity <= 0f)
        {
            geometricClip = Rect.Empty;
            return new NativeViewLayout(Rect.Empty, Rect.Empty, NativeViewCornerRadius.Zero, zOrder, isVisible: false, scale);
        }

        var g = box.Geometry;
        Rect rawContent = g.Valid
            ? new Rect(
                box.Border.X + g.ContentX,
                box.Border.Y + g.ContentY,
                Math.Max(0, g.ContentRight - g.ContentX),
                Math.Max(0, g.ContentBottom - g.ContentY))
            : box.Border;
        Rect bounds = rawContent.TransformBounds(Pipeline.GetElementTransform(el));

        bool ancestorVisible = style.Visibility == CssVisibility.Visible;
        for (var ancestor = el.Parent; ancestor is not null && ancestorVisible; ancestor = ancestor.Parent)
        {
            var ab = ancestor.Render;
            if (ab is null || !ab.HasBox || ab.Style is not { } aStyle) continue;
            if (aStyle.Display == CssDisplay.None || aStyle.Opacity <= 0f)
            {
                ancestorVisible = false;
                break;
            }
        }

        // 沿包含块链取经过 CSS 变换的裁剪盒（fixed 仅受视口裁剪、absolute 跳过非定位祖先）
        Rect clipRect = el.GetClippingRect();
        Rect clip = bounds.Intersect(viewport).Intersect(clipRect);
        geometricClip = ancestorVisible && !bounds.IsEmpty ? clip : Rect.Empty;

        NativeViewCornerRadius radius = NativeViewCornerRadius.Zero;
        if (ReplacedContent.ContentShape(bounds, style, el) is { } rr)
        {
            radius = new NativeViewCornerRadius(
                Math.Min(rr.TopLeft.Width, rr.TopLeft.Height),
                Math.Min(rr.TopRight.Width, rr.TopRight.Height),
                Math.Min(rr.BottomRight.Width, rr.BottomRight.Height),
                Math.Min(rr.BottomLeft.Width, rr.BottomLeft.Height));
        }

        bool isVisible = ancestorVisible
            && !el.SuppressNativeView
            && !el.AutoSuppressed
            && el.Snapshot is null
            && !bounds.IsEmpty
            && !clip.IsEmpty;

        double z = _contentScale;
        if (z != 1)
        {
            bounds = ScaleRect(bounds, z);
            clip = ScaleRect(clip, z);
            radius = new NativeViewCornerRadius(
                (float)(radius.TopLeft * z), (float)(radius.TopRight * z),
                (float)(radius.BottomRight * z), (float)(radius.BottomLeft * z));
        }
        return new NativeViewLayout(bounds, isVisible ? clip : Rect.Empty, radius, zOrder, isVisible, scale);
    }

    /// <summary>
    /// SizeToContent：布局阶段已按当前内容求出目标客户区尺寸。只在 Normal 状态下跟随；
    /// 用户交互式调整尺寸后（平台经 <see cref="IWindowUserResizeEvents"/> 报告）永久停止跟随，与 WPF 一致。
    /// 小于约半个设备像素的差异不调整，避免 DPI 取整在相邻两帧间来回振荡。
    /// </summary>
    void ApplySizeToContent()
    {
        if (_sizeToContent == SizeToContent.Manual || !_sizeToContentFollows || _disposed) return;
        if (_window.WindowState != WindowState.Normal) return;
        if (!Pipeline.TryGetContentSizeTarget(out var target) || target.IsEmpty) return;
        if (_contentScale != 1)
            target = new Size((float)(target.Width * _contentScale), (float)(target.Height * _contentScale));
        var current = _window.ClientSize;
        double tolerance = 0.51 / Math.Max(0.01, _window.RenderScale);
        if (Math.Abs(target.Width - current.Width) <= tolerance && Math.Abs(target.Height - current.Height) <= tolerance) return;
        _window.SetClientSize(target);
    }

    /// <summary>
    /// 渲染目标报告没有呈现的帧数（<see cref="RenderTarget.LastFramePresented"/> 为 false）。每次丢帧后宿主在下一个帧时钟节拍整帧重画，
    /// 所以窗口重新可见后会显示最新内容（不依赖平台在可见性变化时补发尺寸通知）。
    /// </summary>
    public long DroppedFrames { get; private set; }

    /// <summary>最近一次光栅化的设备像素区域；null 表示整个目标（全量光栅化）。</summary>
    public PixelRect? LastDamage { get; private set; }

    /// <summary>
    /// 本帧需要光栅化的设备像素区域：只有应用帧恰好前进一个版本、没有叠加层变化且后端保留像素时才局部光栅化，其余情况整帧。
    /// 逻辑像素的损伤矩形向外取整并多扩一个设备像素（抗锯齿边缘）。
    /// </summary>
    PixelRect? ComputeSurfaceOnlyDamage(bool overlay, Rect d)
    {
        if (!PartialRaster || overlay || _overlayShown || _needsPresent || _renderedVersion < 0)
            return null;
        if (d.Width <= 0 || d.Height <= 0) return new PixelRect(0, 0, 0, 0);
        double scale = Pipeline.Scale;
        int x0 = (int)Math.Floor(d.Left * scale) - 1, y0 = (int)Math.Floor(d.Top * scale) - 1;
        int x1 = (int)Math.Ceiling(d.Right * scale) + 1, y1 = (int)Math.Ceiling(d.Bottom * scale) + 1;
        x0 = Math.Max(0, x0);
        y0 = Math.Max(0, y0);
        return new PixelRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    PixelRect? ComputeDamage(bool overlay)
    {
        if (!PartialRaster || overlay || _overlayShown || _needsPresent || _renderedVersion < 0
            || Pipeline.FrameVersion != _renderedVersion + 1 || Pipeline.LastDamage is not { } d)
            return null;
        if (d.Width <= 0 || d.Height <= 0) return new PixelRect(0, 0, 0, 0);
        double scale = Pipeline.Scale;
        int x0 = (int)Math.Floor(d.Left * scale) - 1, y0 = (int)Math.Floor(d.Top * scale) - 1;
        int x1 = (int)Math.Ceiling(d.Right * scale) + 1, y1 = (int)Math.Ceiling(d.Bottom * scale) + 1;
        x0 = Math.Max(0, x0);
        y0 = Math.Max(0, y0);
        return new PixelRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    /// <summary>
    /// 非滚动帧的损伤分解：逻辑像素转设备像素，取整与余量规则与 <see cref="ComputeDamage"/> 的包围盒完全一致
    /// （向外取整、四周多扩一个设备像素），再裁剪到目标。各矩形的包围盒因此恰为 <see cref="ComputeDamage"/> 的结果。
    /// </summary>
    static PixelRect[] ExpandDamageRects(IReadOnlyList<Rect> rects, double scale, PixelSize size)
    {
        var full = new PixelRect(0, 0, size.Width, size.Height);
        var result = new PixelRect[rects.Count];
        for (int i = 0; i < result.Length; i++)
        {
            var r = rects[i];
            int x0 = Math.Max(0, (int)Math.Floor(r.Left * scale) - 1);
            int y0 = Math.Max(0, (int)Math.Floor(r.Top * scale) - 1);
            int x1 = (int)Math.Ceiling(r.Right * scale) + 1;
            int y1 = (int)Math.Ceiling(r.Bottom * scale) + 1;
            result[i] = PixelRect.FromLTRB(x0, y0, x1, y1).Intersect(full);
        }
        return result;
    }

    /// <summary>纯滚动帧的多个受损矩形：各向外扩一个设备像素（抗锯齿边缘）并裁剪到目标。</summary>
    static PixelRect[] ExpandDamageRects(IReadOnlyList<PixelRect>? rects, PixelSize size)
    {
        var full = new PixelRect(0, 0, size.Width, size.Height);
        var result = new PixelRect[rects?.Count ?? 0];
        for (int i = 0; i < result.Length; i++)
        {
            var r = rects![i];
            result[i] = PixelRect.FromLTRB(Math.Max(0, r.X - 1), Math.Max(0, r.Y - 1), r.Right + 1, r.Bottom + 1).Intersect(full);
        }
        return result;
    }

    static readonly long ScrollRehoverIntervalTicks = (long)(Stopwatch.Frequency * 0.05);
    long _lastScrollRehoverTicks;
    bool _pendingScrollRehover;
    IDisposable? _scrollRehoverTimer;

    void ScheduleScrollRehover()
    {
        if (_scrollRehoverTimer is not null || _disposed) return;
        _scrollRehoverTimer = Root.Clock?.Schedule(TimeSpan.FromMilliseconds(55), () =>
        {
            _scrollRehoverTimer = null;
            if (_disposed || !_pendingScrollRehover) return;
            _pendingScrollRehover = false;
            _lastScrollRehoverTicks = 0;
            if (_pointerInside && !_pointerPressed)
            {
                RehoverAfterLayout();
                UpdateCursor();
            }
        });
    }

    /// <summary>布局变化后指针下的元素可能变了：按最近的指针位置重新命中并更新悬停（触发 enter/leave 与 :hover 重算）。</summary>
    void RehoverAfterLayout()
    {
        var hit = Pipeline.HitTest(_lastPointer);
        if (ReferenceEquals(hit, Root.Input.HoveredElement)) return;
        var move = new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, _lastPointer, PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero);
        // 与常规派发一样包装：enter / leave 处理器中未被错误边界捕获的异常在这里抛出，而不是拖到下一次派发
        Root.BeginDispatch();
        try
        {
            Root.Input.UpdateHover(hit, move);
        }
        finally
        {
            Root.EndDispatch();
        }
    }

    void UpdateCursor()
    {
        var shape = _pointerInside ? CursorFor(Root.Input.HoveredElement) : CursorShape.Arrow;
        if (shape == _cursor) return;
        _cursor = shape;
        _window.SetCursor(shape);
    }

    /// <summary>CSS <c>cursor</c> → 平台光标形状。<c>auto</c> 在输入框上为文本光标，其余为箭头。</summary>
    internal static CursorShape CursorFor(Element? e)
    {
        if (e is null) return CursorShape.Arrow;
        var s = e.ComputedStyle;
        if (s is null) return CursorShape.Arrow;
        return s.Cursor switch
        {
            CssCursor.Auto => e is InputElement ? CursorShape.IBeam : CursorShape.Arrow,
            CssCursor.Pointer => CursorShape.Hand,
            CssCursor.Text or CssCursor.VerticalText => CursorShape.IBeam,
            CssCursor.Crosshair or CssCursor.Cell => CursorShape.Crosshair,
            CssCursor.EwResize or CssCursor.ColResize or CssCursor.EResize or CssCursor.WResize => CursorShape.ResizeHorizontal,
            CssCursor.NsResize or CssCursor.RowResize or CssCursor.NResize or CssCursor.SResize => CursorShape.ResizeVertical,
            CssCursor.NwseResize or CssCursor.NwResize or CssCursor.SeResize => CursorShape.ResizeNwse,
            CssCursor.NeswResize or CssCursor.NeResize or CssCursor.SwResize => CursorShape.ResizeNesw,
            CssCursor.Wait or CssCursor.Progress => CursorShape.Wait,
            CssCursor.NotAllowed or CssCursor.NoDrop => CursorShape.NotAllowed,
            CssCursor.None => CursorShape.None,
            CssCursor.Move => CursorShape.Move,
            _ => CursorShape.Arrow,
        };
    }

    // ------------------------------------------------------------ IWindowEvents

    // 未挂载时也会录制窗口底色。挂载后是否留白由应用决定，实际提交仍由 PreparePresent / OnPresented 确认。
    bool IWindowEvents.CanPresentInitialFrameEarly => Root.RootNode is not null;

    void IWindowEvents.OnFrame(TimeSpan timestamp) => RunPacedFrame(timestamp, fromVSync: true);

    void IWindowEvents.OnResized(Size clientSize, double scale)
    {
        _windowClientSize = clientSize;
        _windowScale = scale > 0 && !double.IsInfinity(scale) ? scale : 1.0;
        ApplyContentViewport();
        // 平台表面已给出精确物理像素尺寸（例如 Android SurfaceChanged 的 1080×2400 @ 2.75x）时优先直接使用，
        // 避免逻辑尺寸经 float 往返再向上取整产生 1px 偏差（如 2401px）。
        var surfaceSize = _window.Surface.Size;
        var targetSize = !surfaceSize.IsEmpty
            && Math.Abs(surfaceSize.Width - clientSize.Width * scale) <= 1.5
            && Math.Abs(surfaceSize.Height - clientSize.Height * scale) <= 1.5
            ? surfaceSize
            : PixelSize.FromSize(clientSize, scale);
        ResizeTarget(targetSize);
        // 提交中收到的整批通知由 RunFrameCore 的 finally 统一申请一次补帧。
        if (!_targetBusy || !_inRunFrame) RequestFrame();
    }

    // WM_SIZE 可能从驱动或平台消息循环同步重入。Render/Resize 返回前不能释放当前 RTV。
    // 正常拖拽立即生效；帧间新通知也会取代上一帧留下的尺寸，不回放过期值。
    void ResizeTarget(PixelSize size)
    {
        if (_targetBusy)
        {
            _pendingTargetSize = size;
            return;
        }
        _pendingTargetSize = null;
        _targetBusy = true;
        try { _target.Resize(size, EffectiveRenderScale); }
        finally { _targetBusy = false; }
        _needsPresent = true;
    }

    void IWindowEvents.OnPointer(in RawPointerEvent e) =>
        OnContentPointer(_contentScale == 1 ? e : e.Scaled(1.0 / _contentScale));

    /// <summary>派发已经换算到内容坐标的指针事件（平台事件经 <see cref="IWindowEvents.OnPointer"/> 换算后进入；DevTools 代理直接注入）。</summary>
    internal void OnContentPointer(in RawPointerEvent e)
    {
        if (IsModalBlocked)
        {
            if (e.Type == RawPointerEventType.Down) ModalInteractionAttempted?.Invoke();
            return;
        }
        _lastPointer = e.Position;
        _pointerInside = e.Type != RawPointerEventType.Leave;
        _pointerPressed = e.Buttons != PointerButtons.None;
        // DevTools 拾取模式：输入在路由进应用之前被截获（design/06）
        if (_devTools is { } dt && dt.HandlePointer(e))
        {
            RequestFrame();
            return;
        }
        Root.Input.DispatchPointer(e);
        if ((_framePacingPaused || _slowMotionFps is not null)
            && UIDevTools.IsInternalElement(Pipeline.HitTest(e.Position)))
        {
            _allowPausedInternalRedraw = true;
            RequestFrame();
        }
        UpdateCursor();
    }

    void IWindowEvents.OnKey(in RawKeyEvent e) => ((IWindowEvents)this).OnKeyHandled(e);

    bool IWindowEvents.OnKeyHandled(in RawKeyEvent e)
    {
        if (IsModalBlocked) return true;
        if (_devTools is { } dt && dt.HandleKey(e)) return true;
        return Root.Input.DispatchKeyHandled(e);
    }

    bool IWindowClipboardEvents.OnPaste(string? text, IReadOnlyList<StorageFile> files) =>
        IsModalBlocked || _disposed || Root.Input.HandlePaste(text, files);

    void IWindowEvents.OnTextInput(string text)
    {
        if (IsModalBlocked) return;
        Root.Input.DispatchTextInput(text);
    }

    void IWindowEvents.OnFocusChanged(bool focused)
    {
        // 窗口失去键盘焦点：输入法会话随窗口失活而结束，放弃进行中的组合（恢复焦点时输入法会重新开始，无需额外动作）
        if (!focused)
        {
            Root.Input.TextInputMethod?.ResetComposition();
            // 应用内拖动与选区自动滚动在窗口失焦时停止（与 DOM 一致）
            Root.Input.CancelInProcessDrag();
            Root.Input.StopSelectionAutoScroll();
        }
    }

    // ------------------------------------------------------------ 拖放目标（design/04「拖放」）

    DragDropEffects IWindowDragDropEvents.OnDragEnter(RawDragEvent e) =>
        Root.DragDrop.Enter(e.Data, WindowToContent(e.Position), e.AllowedEffects, e.Modifiers);

    DragDropEffects IWindowDragDropEvents.OnDragOver(RawDragEvent e) =>
        Root.DragDrop.Over(e.Data, WindowToContent(e.Position), e.AllowedEffects, e.Modifiers);

    void IWindowDragDropEvents.OnDragLeave() => Root.DragDrop.Leave();

    DragDropEffects IWindowDragDropEvents.OnDrop(RawDragEvent e) =>
        Root.DragDrop.Drop(e.Data, WindowToContent(e.Position), e.AllowedEffects, e.Modifiers);

    // ------------------------------------------------------------ 可选平台回调

    void IWindowStateEvents.OnWindowStateChanged(WindowState state)
    {
        WindowStateChanged?.Invoke(state);
        RequestFrame();
    }

    void IWindowStateEvents.OnPositionChanged(Point position) => WindowPositionChanged?.Invoke(position);

    void IWindowUserResizeEvents.OnUserResize()
    {
        // WPF 语义：用户交互式调整尺寸之后停止自动跟随内容。程序性 SetClientSize、
        // 最大化/还原与窗口状态切换不视为用户调整（平台只报告真正的交互式 resize）。
        _sizeToContentFollows = false;
    }

    void IWindowGestureEvents.OnGesture(in RawGestureEvent e)
    {
        if (IsModalBlocked) return;
        var content = _contentScale == 1 ? e : e.Scaled(1.0 / _contentScale);
        _lastPointer = content.Position;
        Root.Input.DispatchPlatformGesture(content);
    }

    void IWindowLifecycleEvents.OnSurfaceLost()
    {
        // 平台表面丢失：渲染目标与设备资源在恢复前不可用（移动端切后台、GPU 设备丢失）。
        _backend.InvalidateDeviceResources();
    }

    void IWindowLifecycleEvents.OnSurfaceRestored()
    {
        _backend.InvalidateDeviceResources();
        _needsPresent = true;
        RequestFrame();
    }

    void IWindowLifecycleEvents.OnLifecycle(AppLifecycle state)
    {
        if (state == AppLifecycle.Background || state == AppLifecycle.Inactive)
            Root.Input.TextInputMethod?.ResetComposition();
        if (state == AppLifecycle.Background)
        {
            // 进入后台时回收空闲 GPU/CPU 临时缓冲并等待在途命令完成（避免 iOS 后台 GPU 提交被终止），
            // 但保留核心字形图集与图片纹理以便切回前台秒出首帧；后台状态不再申请新帧。
            _backend.TrimMemory(aggressive: false);
            LifecycleChanged?.Invoke(state);
            return;
        }
        if (state == AppLifecycle.Foreground)
            _needsPresent = true;
        LifecycleChanged?.Invoke(state);
        RequestFrame();
    }

    void IWindowLifecycleEvents.OnBackdropChanged(WindowBackdrop backdrop)
    {
        SyncBackdropClearColor(backdrop);
        _needsPresent = true;
        RequestFrame();
    }

    void IWindowLifecycleEvents.OnPresentationInvalidated()
    {
        _needsPresent = true;
        RequestFrame();
    }

    bool IWindowLifecycleEvents.OnBackPressed()
    {
        if (_disposed || IsModalBlocked) return false;
        var ts = TimeSpan.FromSeconds((double)(Stopwatch.GetTimestamp() - _startTimestamp) / Stopwatch.Frequency);
        bool handled = Root.Input.DispatchKeyHandled(new RawKeyEvent(
            RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, isRepeat: false, nativeCode: 0, ts, "Escape"));
        Root.Input.DispatchKey(new RawKeyEvent(
            RawKeyEventType.Up, PhysicalKey.Escape, KeyModifiers.None, isRepeat: false, nativeCode: 0, ts, "Escape"));
        if (Root.NeedsFrame) RequestFrame();
        return handled;
    }

    void IWindowLifecycleEvents.OnActivated(bool activated)
    {
        if (activated && IsModalBlocked)
            ModalInteractionAttempted?.Invoke();
        WindowActivated?.Invoke(activated);
        RequestFrame();
    }

    void IWindowLifecycleEvents.OnSafeAreaChanged(Thickness insets)
    {
        _windowSafeArea = insets;
        ApplyContentViewport();
        if (insets.Bottom > 0 && Root.Input.TextInputTarget is { IsAttached: true } activeInput)
            Root.Input.Scrolling?.RevealFocused(activeInput);
        SafeAreaChanged?.Invoke(insets);
        RequestFrame();
    }

    void IWindowLifecycleEvents.OnTitleBarInsetsChanged(Thickness insets)
    {
        TitleBarInsetsChanged?.Invoke(insets);
        RequestFrame();
    }

    void IWindowLifecycleEvents.OnClientSideDecorationsChanged(bool usesClientSideDecorations)
    {
        if (_disposed) return;
        _defaultHitTestBridgeEnabled = usesClientSideDecorations;
        if (usesClientSideDecorations)
        {
            if (_nonClientHitTestBridge is null && _window.NonClientHitTest is null)
            {
                _nonClientHitTestBridge = ResolveNonClientHitTest;
                _window.NonClientHitTest = _nonClientHitTestBridge;
            }
        }
        else if (_userNonClientHitTest is null && _nonClientHitTestBridge is not null)
        {
            if (ReferenceEquals(_window.NonClientHitTest, _nonClientHitTestBridge))
                _window.NonClientHitTest = null;
            _nonClientHitTestBridge = null;
        }
        ClientSideDecorationsChanged?.Invoke(usesClientSideDecorations);
        RequestFrame();
    }

    void IWindowMemoryPressureEvents.OnMemoryPressure()
    {
        // 系统内存压力（移动端）：同时回收 GPU 设备缓存、文本引擎缓存与 32 MiB CPU 解码图片保留池，
        // 降低 iOS Jetsam / Android LMK 杀进程风险；保留窗口内容与布局，下一次呈现时按需重建。
        _backend.InvalidateDeviceResources();
        TrimMemory(aggressive: true);
        _needsPresent = true;
    }

    void OnReducedMotionChanged(bool value)
    {
        if (!_disposed && Pipeline.SetPrefersReducedMotion(value)) RequestFrame();
    }

    void OnAppearanceChanged(bool value)
    {
        if (!_disposed && Pipeline.SetPrefersDark(value)) RequestFrame();
    }

    // ------------------------------------------------------------ 平台设置（design/04「平台偏好」）

    /// <summary>把平台设置同步到媒体查询与 CSS：<c>forced-colors</c> / <c>prefers-contrast</c>、系统强调色、设备形态与根字体缩放。</summary>
    void ApplyPlatformSettings(PlatformSettings settings)
    {
        Pipeline.SetForcedColors(settings.HighContrast);
        Pipeline.SetPointerCapabilities(settings.PrimaryPointerCapability, settings.AnyPointerCapability);
        ApplyFormFactor(settings.FormFactor);
        ApplyAccentColor(settings.AccentColor);
        if (!_hasExplicitRootFontScale)
            Pipeline.SetRootFontScale(settings.FontScale);
    }

    /// <summary>
    /// 把设备形态同步为根元素运行时属性 <c>data-aw-form-factor</c>（例如 <c>tv</c> / <c>phone</c> / <c>tablet</c> / <c>desktop</c>），
    /// 供样式表与主题应用 10-foot TV 焦点环、Overscan 安全边距等差异化规则。
    /// </summary>
    void ApplyFormFactor(DeviceFormFactor formFactor)
    {
        string? value = formFactor switch
        {
            DeviceFormFactor.Desktop => "desktop",
            DeviceFormFactor.Phone => "phone",
            DeviceFormFactor.Tablet => "tablet",
            DeviceFormFactor.Tv => "tv",
            DeviceFormFactor.Watch => "watch",
            DeviceFormFactor.Automotive => "automotive",
            _ => null,
        };
        Root.RootElement.SetAttributeOverride("data-aw-form-factor", value);
    }

    /// <summary>
    /// 系统强调色经根元素的自定义属性 <c>--awaui-accent-color</c> 暴露给 CSS（例如 <c>var(--awaui-accent-color)</c>）；
    /// 平台没有强调色时移除该属性。
    /// </summary>
    void ApplyAccentColor(Color? accent)
    {
        Root.RootElement.SetStyleOverride("--awaui-accent-color", accent?.ToString());
        // 系统颜色 AccentColor 等（CSS Color 4 §6.2）同样取平台强调色
        Pipeline.SetAccentColor(accent);
    }

    void OnPlatformSettingsChanged()
    {
        if (_disposed || _settings is not { } settings) return;
        ApplyPlatformSettings(settings);
        RequestFrame();
    }

    bool IWindowEvents.OnCloseRequested()
    {
        if (CloseApproved) return true;
        bool allow = CloseRequested?.Invoke() ?? true;
        if (allow) CloseApproved = true;
        return allow;
    }

    void IWindowEvents.OnClosed()
    {
        try { Closed?.Invoke(this); }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisableSynchronizationContext();
        _scrollRehoverTimer?.Dispose();
        _scrollRehoverTimer = null;
        CancelPacedFrameTimer();
        if (Root.RootNode is not null && (_dispatcher is null || _dispatcher.CheckAccess()))
        {
            // 释放窗口宿主前卸载组件树，让各组件的 OnUnmount / UseEffect 清理执行（解除外部订阅与适配器）；
            // 临时断开 Pipeline，避免销毁阶段再做空树的样式/布局/绘制。
            var prevPipeline = Root.Pipeline;
            Root.Pipeline = null;
            try { Root.Unmount(); }
            catch (InvalidOperationException) { }
            finally { Root.Pipeline = prevPipeline; }
            Root.Images.DisposeRetainedImmediate();
        }
        if (ReferenceEquals(Root.Host, this)) Root.Host = null;
        if (Root.NativeViewHostsOrNull is { Count: > 0 } remainingNativeHosts)
        {
            var toDetach = new NativeViewHostElement[remainingNativeHosts.Count];
            for (int i = 0; i < toDetach.Length; i++) toDetach[i] = remainingNativeHosts[i];
            if (_dispatcher is null || _dispatcher.CheckAccess())
            {
                for (int i = toDetach.Length - 1; i >= 0; i--) toDetach[i].DetachSlot();
            }
            else
            {
                _dispatcher.Post(() =>
                {
                    for (int i = toDetach.Length - 1; i >= 0; i--) toDetach[i].DetachSlot();
                });
            }
        }
        if (Root.GpuViewportsOrNull is { Count: > 0 } remainingGpuViewports)
        {
            var toDetach = new GpuViewportElement[remainingGpuViewports.Count];
            for (int i = 0; i < toDetach.Length; i++) toDetach[i] = remainingGpuViewports[i];
            if (_dispatcher is null || _dispatcher.CheckAccess())
            {
                for (int i = toDetach.Length - 1; i >= 0; i--) toDetach[i].ReleaseContent();
            }
            else
            {
                _dispatcher.Post(() =>
                {
                    for (int i = toDetach.Length - 1; i >= 0; i--) toDetach[i].ReleaseContent();
                });
            }
        }
        if (_reducedMotion is { } preference) preference.PrefersReducedMotionChanged -= OnReducedMotionChanged;
        if (_appearance is { } appearance) appearance.PrefersDarkChanged -= OnAppearanceChanged;
        if (_settings is { } settings) settings.Changed -= OnPlatformSettingsChanged;
        if (ReferenceEquals(_window.Events, this)) _window.Events = null;
        if (_nonClientHitTestBridge is not null && ReferenceEquals(_window.NonClientHitTest, _nonClientHitTestBridge))
            _window.NonClientHitTest = null;
        _nonClientHitTestBridge = null;
        _accessibilityConnection?.Dispose();
        _accessibilityConnection = null;
        Root.Input.StopSelectionAutoScroll();
        Root.Input.TextInputMethod = null;
        _agentSession?.Dispose();
        _devTools?.Dispose();
        _devTools = null;
        _target.Dispose();
    }
}

/// <summary>
/// 低层宿主 API：平台、渲染后端、文本引擎与样式表都由调用方传入，框架不做任何默认选择（design/01 规则 5）。
/// 用于无窗口渲染、测试与在已有平台上挂载子宿主。应用入口请用各平台的构建器
/// （<c>AwAppBuilder</c>、<c>BrowserAppBuilder</c>、<c>IosAppBuilder</c>、<c>AwAUIActivity</c>、<c>OhosAppBuilder</c>），
/// 它们在此之上提供默认值、应用生命周期与主题。
/// <code>
/// UIHost host = AwApp.CreateHost(platform, new WindowOptions { Title = "Counter" }, renderer, textEngine, new Counter());
/// </code>
/// </summary>
public static class AwApp
{
    /// <summary>创建窗口与宿主、加入样式表、挂载根节点并显示窗口；不进入消息循环（无窗口渲染与测试使用）。</summary>
    public static UIHost CreateHost(PlatformBackend platform, WindowOptions options, RenderBackend backend, TextEngine textEngine,
        Node root, params StyleSheet[] styleSheets) =>
        CreateHost(platform, options, backend, textEngine, root, null, styleSheets);

    /// <summary>同上；<paramref name="configure"/> 在挂载帧之前运行（见 <see cref="UIHost.Mount(Node, Action{UIHost})"/>）。</summary>
    internal static UIHost CreateHost(PlatformBackend platform, WindowOptions options, RenderBackend backend, TextEngine textEngine,
        Node root, Action<UIHost>? configure, StyleSheet[]? styleSheets)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        if (root is null) throw new ArgumentNullException(nameof(root));
        var effectiveOptions = options ?? new WindowOptions();
        var window = platform.CreateWindow(effectiveOptions);
        var host = new UIHost(window, backend, textEngine, platform.Dispatcher, platform.GetService<PlatformSettings>(), effectiveOptions) { PlatformBackend = platform };
        if (styleSheets is not null)
            foreach (var sheet in styleSheets)
                if (sheet is not null) host.AddStyleSheet(sheet);
        // Show 可能同步触发首帧（Metal / WM_PAINT）。与 Window.ShowCore 一样，先挂载，避免只提交清屏色。
        host.Mount(root, configure);
        window.Show();
        return host;
    }
}
