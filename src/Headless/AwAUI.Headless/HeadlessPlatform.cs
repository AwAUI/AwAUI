using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Headless;

/// <summary>
/// 无窗口平台：窗口的帧缓冲就是内存位图。用于测试、截图与服务端渲染。
/// 时间由调用方推进（<see cref="RunFrame"/>），结果完全确定。
/// 同时提供可脚本化的显示器、文件选择器、外观启动器与内存剪贴板，作为第十二批平台 API 的参考实现与测试床。
/// </summary>
public sealed class HeadlessPlatform : PlatformBackend
{
    readonly HeadlessDispatcher _dispatcher = new();
    readonly List<HeadlessWindow> _windows = new();
    readonly HeadlessClipboard _clipboard = new();
    readonly HeadlessScreens _screens = new();
    readonly HeadlessStorageProvider _storage = new();
    readonly HeadlessLauncher _launcher = new();
    readonly HeadlessPlatformSettings _settings = new();
    readonly HeadlessAppearancePreference _appearance = new();
    readonly HeadlessReducedMotionPreference _reducedMotion = new();
    readonly HeadlessClock _clock = new();
    readonly HeadlessMenuBar _appMenuBar = new();
    readonly HeadlessTrayIconProvider _trayIcons = new();
    readonly HeadlessDialogService _dialogs = new();
    readonly HeadlessNotificationService _notifications = new();
    readonly HeadlessGlobalHotKeyService _hotKeys = new();
    readonly MemoryPreferencesStore _preferences = new();
    readonly MemorySecureStorage _secureStorage = new();
    readonly MemoryAutoStartService _autoStart = new();
    readonly DesktopAppActivationService _activation;
    bool _exit;
    TimeSpan _time;

    public override string Name => "Headless";
    public override IDispatcher Dispatcher => _dispatcher;

    /// <summary>是否在测试中模拟支持多 UI 线程（默认 true；设为 false 可测试 macOS 等单线程平台分支）。</summary>
    public bool SimulateMultipleUiThreads { get; set; } = true;

    public override bool SupportsMultipleUiThreads => SimulateMultipleUiThreads;

    /// <summary>每帧推进的时间（默认 60Hz）。</summary>
    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);

    public IReadOnlyList<HeadlessWindow> Windows => _windows;

    public double DefaultScale { get; set; } = 1.0;

    /// <summary>新窗口报告的滚动条样式偏好（见 <see cref="HeadlessWindow.ScrollbarStyle"/>）。</summary>
    public ScrollbarStyle DefaultScrollbarStyle { get; set; } = ScrollbarStyle.Overlay;

    /// <summary>新窗口是否模拟触控板越界橡皮筋回弹（见 <see cref="HeadlessWindow.SimulatedTrackpadBounce"/>）。</summary>
    public bool DefaultTrackpadBounce { get; set; }

    /// <summary>新窗口是否模拟精确滚轮帧间插值（如 Win32 DirectManipulation，见 <see cref="HeadlessWindow.SimulatedInterpolatePreciseWheel"/>）。</summary>
    public bool DefaultInterpolatePreciseWheel { get; set; }

    /// <summary>新窗口的键盘布局（<see cref="HeadlessWindow.TypeKey"/> 用它求逻辑键与文本）。</summary>
    public HeadlessKeyboardLayout DefaultKeyboardLayout { get; set; } = HeadlessKeyboardLayout.UnitedStates;

    /// <summary>
    /// 创建采用 Windows 桌面 <see cref="ScrollbarStyle.Classic"/> 预设的无头平台，
    /// 用于在无头测试中复现 Windows 经典滚动条槽（<c>scrollbar-width: auto</c> 12px / <c>thin</c> 8px）与 Win32 滚轮偏好。
    /// </summary>
    public static HeadlessPlatform CreateClassic(double scale = 1.0) => new()
    {
        DefaultScale = scale,
        DefaultScrollbarStyle = ScrollbarStyle.Classic,
        DefaultTrackpadBounce = true,
        DefaultInterpolatePreciseWheel = true,
    };

    /// <summary>内存中的剪贴板（所有窗口共享）。</summary>
    public override Clipboard Clipboard => _clipboard;

    /// <inheritdoc cref="Clipboard"/>
    public HeadlessClipboard HeadlessClipboard => _clipboard;

    /// <summary>可脚本化的显示器集合（所有窗口共享）；默认一块 1920×1080 主显示器。</summary>
    public override Screens Screens => _screens;

    /// <inheritdoc cref="Screens"/>
    public HeadlessScreens HeadlessScreens => _screens;

    /// <summary>可脚本化的文件与目录选择器（所有窗口共享）。</summary>
    public override StorageProvider StorageProvider => _storage;

    /// <inheritdoc cref="StorageProvider"/>
    public HeadlessStorageProvider HeadlessStorageProvider => _storage;

    /// <summary>可脚本化的默认程序启动器（所有窗口共享）。</summary>
    public override Launcher Launcher => _launcher;

    /// <inheritdoc cref="Launcher"/>
    public HeadlessLauncher HeadlessLauncher => _launcher;

    /// <summary>可脚本化的系统设置（强调色、高对比、双击参数）；也经 <see cref="GetService{T}"/> 以 <see cref="PlatformSettings"/> 取得。</summary>
    public HeadlessPlatformSettings HeadlessSettings => _settings;

    /// <summary>可脚本化的系统外观偏好；窗口经 <c>GetFeature&lt;IAppearancePreference&gt;()</c> 取得同一实例。</summary>
    public HeadlessAppearancePreference AppearancePreference => _appearance;

    /// <summary>可脚本化的减少动态效果偏好；窗口经 <c>GetFeature&lt;IReducedMotionPreference&gt;()</c> 取得同一实例。</summary>
    public HeadlessReducedMotionPreference ReducedMotionPreference => _reducedMotion;

    /// <summary>随 <see cref="RunFrame"/> 确定性推进的虚拟平台时钟；窗口经 <c>GetFeature&lt;IPlatformClock&gt;()</c> 取得同一实例。</summary>
    public IPlatformClock Clock => _clock;

    /// <summary>应用级原生菜单栏（macOS 的全局菜单栏）；窗口级菜单栏见 <see cref="HeadlessWindow.MenuBar"/>。</summary>
    public HeadlessMenuBar AppMenuBar => _appMenuBar;

    /// <summary>可脚本化的原生消息框；经 <c>PlatformServices.Dialogs</c> 取得同一实例。</summary>
    public HeadlessDialogService Dialogs => _dialogs;

    /// <summary>可脚本化的托盘图标工厂。</summary>
    public HeadlessTrayIconProvider TrayIcons => _trayIcons;

    /// <summary>可脚本化的系统通知服务。</summary>
    public override NotificationService Notifications => _notifications;

    /// <inheritdoc cref="Notifications"/>
    public HeadlessNotificationService HeadlessNotifications => _notifications;

    /// <summary>可脚本化的全局快捷键服务（<see cref="HeadlessGlobalHotKeyService.Trigger"/> 模拟按下）。</summary>
    public HeadlessGlobalHotKeyService GlobalHotKeys => _hotKeys;

    /// <summary>内存首选项存储（不落盘，design/59 D97）。</summary>
    public MemoryPreferencesStore Preferences => _preferences;

    /// <summary>内存安全存储（design/59 D96）。</summary>
    public MemorySecureStorage SecureStorage => _secureStorage;

    /// <summary>内存开机自启服务替身（不修改操作系统配置，#215）。</summary>
    public MemoryAutoStartService AutoStart => _autoStart;

    /// <summary>外部激活服务：测试用 <see cref="DesktopAppActivationService.NotifyUri"/> / <c>NotifyFiles</c> 模拟 Deep Link 与文件关联。</summary>
    public DesktopAppActivationService Activation => _activation;

    public HeadlessPlatform() => _activation = new DesktopAppActivationService(_dispatcher);

    public override T? GetService<T>() where T : class
    {
        if (_clipboard is T clipboard) return clipboard;
        if (_screens is T screens) return screens;
        if (_storage is T storage) return storage;
        if (_launcher is T launcher) return launcher;
        if (_notifications is T notifications) return notifications;
        if (_settings is T settings) return settings;
        if (_appearance is T appearance) return appearance;
        if (_reducedMotion is T reducedMotion) return reducedMotion;
        if (_clock is T clock) return clock;
        if (_appMenuBar is T menuBar) return menuBar;
        if (_trayIcons is T trayIconProvider) return trayIconProvider;
        if (_dialogs is T dialogs) return dialogs;
        // 无头平台不使用进程级 DesktopServices：每个实例独立、不触碰磁盘与系统钥匙串
        if (_hotKeys is T hotKeys) return hotKeys;
        if (_preferences is T preferences) return preferences;
        if (_secureStorage is T secureStorage) return secureStorage;
        if (_autoStart is T autoStart) return autoStart;
        if (_activation is T activation) return activation;
        return null;
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        var w = new HeadlessWindow(this, options ?? new WindowOptions(), DefaultScale) { KeyboardLayout = DefaultKeyboardLayout };
        _windows.Add(w);
        return w;
    }

    /// <summary>按无头扩展选项创建窗口（可按窗口覆写滚动条样式、缩放比例、滚轮插值与键盘布局）。</summary>
    public HeadlessWindow CreateWindow(HeadlessWindowOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        var w = new HeadlessWindow(this, options.Window ?? new WindowOptions(), options.Scale ?? DefaultScale)
        {
            KeyboardLayout = options.KeyboardLayout ?? DefaultKeyboardLayout,
            ScrollbarStyle = options.ScrollbarStyle ?? DefaultScrollbarStyle,
            SimulatedTrackpadBounce = options.TrackpadBounce ?? DefaultTrackpadBounce,
            SimulatedInterpolatePreciseWheel = options.InterpolatePreciseWheel ?? DefaultInterpolatePreciseWheel,
        };
        _windows.Add(w);
        return w;
    }

    internal void Remove(HeadlessWindow w) => _windows.Remove(w);

    internal void Wake() => _dispatcher.Wake();

    /// <summary>执行排队的操作，按 <see cref="FrameInterval"/> 推进平台虚拟时钟并触发到期定时回调，再为请求了帧的窗口推进一帧。</summary>
    public void RunFrame()
    {
        _dispatcher.Drain();
        _time += FrameInterval;
        _clock.AdvanceTo(_time);
        _dispatcher.Drain();
        foreach (var w in _windows.ToArray()) w.DeliverFrame(_time);
        _dispatcher.Drain();
    }

    public override void Run()
    {
        _exit = false;
        long lastFrameTicks = Stopwatch.GetTimestamp();
        while (!_exit && (!ExitOnLastWindowClose || _windows.Count > 0))
        {
            RunFrame();
            bool pending = false;
            foreach (var w in _windows) pending |= w.FrameRequested;
            if (!pending)
            {
                if (!_dispatcher.HasWork) _dispatcher.WaitForWork(TimeSpan.FromMilliseconds(16));
                lastFrameTicks = Stopwatch.GetTimestamp();
            }
            else if (!_dispatcher.HasWork)
            {
                // 连续动画按 FrameInterval 节流，同时仍会在收到 Dispatcher 投递时立刻唤醒。
                long now = Stopwatch.GetTimestamp();
                double elapsedMs = (now - lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
                double remainingMs = FrameInterval.TotalMilliseconds - elapsedMs;
                if (remainingMs > 0.5)
                    _dispatcher.WaitForWork(TimeSpan.FromMilliseconds(remainingMs));
                lastFrameTicks = Stopwatch.GetTimestamp();
            }
        }
    }

    public override void Exit()
    {
        _exit = true;
        _dispatcher.Wake();
    }

    sealed class HeadlessClock : IPlatformClock
    {
        const int MaxCallbacksPerAdvance = 100_000;

        readonly object _gate = new();
        readonly List<Entry> _pending = new();
        TimeSpan _now;
        long _seq;

        public TimeSpan Now
        {
            get
            {
                lock (_gate) return _now;
            }
        }

        public IDisposable Schedule(TimeSpan delay, Action callback)
        {
            if (callback is null) throw new ArgumentNullException(nameof(callback));
            if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
            lock (_gate)
            {
                var entry = new Entry(this, _now + delay, ++_seq, callback);
                _pending.Add(entry);
                return entry;
            }
        }

        internal void AdvanceTo(TimeSpan target)
        {
            for (int n = 0; n < MaxCallbacksPerAdvance; n++)
            {
                Entry? next = null;
                lock (_gate)
                {
                    if (target < _now) return;
                    for (int i = 0; i < _pending.Count; i++)
                    {
                        var e = _pending[i];
                        if (e.Due <= target && (next is null || e.Due < next.Due || (e.Due == next.Due && e.Seq < next.Seq)))
                            next = e;
                    }
                    if (next is null)
                    {
                        _now = target;
                        return;
                    }
                    _pending.Remove(next);
                    if (next.Due > _now) _now = next.Due;
                }
                next.Callback();
            }
            lock (_gate)
            {
                if (target > _now) _now = target;
            }
        }

        void Cancel(Entry entry)
        {
            lock (_gate) _pending.Remove(entry);
        }

        sealed class Entry(HeadlessClock owner, TimeSpan due, long seq, Action callback) : IDisposable
        {
            public TimeSpan Due { get; } = due;
            public long Seq { get; } = seq;
            public Action Callback { get; } = callback;

            public void Dispose() => owner.Cancel(this);
        }
    }
}

internal sealed class HeadlessDispatcher : IDispatcher
{
    readonly Queue<Action> _queue = new();
    readonly object _lock = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public void Post(Action action)
    {
        lock (_lock)
        {
            _queue.Enqueue(action);
            Monitor.PulseAll(_lock);
        }
    }

    public void Wake()
    {
        lock (_lock) Monitor.PulseAll(_lock);
    }

    public bool HasWork { get { lock (_lock) return _queue.Count > 0; } }

    public void WaitForWork(TimeSpan timeout)
    {
        lock (_lock)
            if (_queue.Count == 0) Monitor.Wait(_lock, timeout);
    }

    public void Drain()
    {
        while (true)
        {
            Action a;
            lock (_lock)
            {
                if (_queue.Count == 0) return;
                a = _queue.Dequeue();
            }
            a();
        }
    }
}

/// <summary>
/// 无窗口窗口：把 <see cref="WindowOptions"/> 中的新字段（位置、启动位置、状态、置顶、尺寸约束、图标、
/// 任务栏可见性、<see cref="SizeToContent"/>）记录为可断言的快照，并实现位置 / 状态 / 激活 / 重绘等平台成员。
/// <para>
/// 平台回调由测试脚本驱动：<see cref="SendStateChanged"/>、<see cref="SendPositionChanged"/>、
/// <see cref="SendActivated"/>、<see cref="SendLifecycle"/>、<see cref="SendSafeArea"/> 与
/// <see cref="SendSurfaceLost"/> / <see cref="SendSurfaceRestored"/> 只调用 <see cref="WindowImpl.Events"/> 上对应的可选接口，
/// 与真实平台一致。
/// </para>
/// </summary>
public sealed class HeadlessWindow : WindowImpl, IWindowChrome
{
    readonly HeadlessPlatform _platform;
    readonly HeadlessSurface _surface;
    readonly HeadlessMenuBar _menuBar = new();
    readonly HeadlessDragSource _dragSource = new();
    readonly HeadlessNativeViewHostManager _nativeViewHostManager = new();
    Size _size;
    double _scale;
    Point _position;
    WindowState _state;
    WindowBackdrop _backdrop;
    WindowCornerPreference _cornerPreference;
    WindowTheme _theme;
    Color? _borderColor;
    Color? _titleBarColor;
    Color? _titleBarTextColor;
    Thickness _titleBarInsets;
    Thickness _frameShadowInsets;
    bool _simulatedUsesCsd;
    bool _topmost;
    bool _excludeFromCapture;
    bool _active = true;
    Thickness _safeArea;
    int _invalidateCount;
    Rect _lastInvalidatedRect;

    internal HeadlessWindow(HeadlessPlatform platform, WindowOptions options, double scale)
    {
        _platform = platform;
        Options = options.Clone();
        Owner = options.Owner;
        IsModal = options.IsModal;
        TransparentBackground = options.TransparentBackground;
        _backdrop = options.Backdrop;
        _cornerPreference = options.CornerPreference;
        _theme = options.Theme;
        _borderColor = options.BorderColor;
        _titleBarColor = options.TitleBarColor;
        _titleBarTextColor = options.TitleBarTextColor;
        _simulatedUsesCsd = options.Decorations != WindowDecorations.System;
        _scale = scale;
        _size = ApplySizeConstraints(Options.Size, Options);
        _position = ResolvePosition(Options, platform, _size);
        _state = Options.State;
        _topmost = Options.Topmost;
        _excludeFromCapture = Options.ExcludeFromCapture;
        _active = Options.ShowActivated && Options.CanActivate;
        Decorations = Options.Decorations;
        _surface = new HeadlessSurface(this);
        _textInput = new HeadlessTextInput(this);
        ScrollbarStyle = platform.DefaultScrollbarStyle;
        SimulatedTrackpadBounce = platform.DefaultTrackpadBounce;
        SimulatedInterpolatePreciseWheel = platform.DefaultInterpolatePreciseWheel;
    }

    /// <summary>创建时请求的所有者窗口（design/04「所有者与模态」）；null 表示顶层窗口。</summary>
    public WindowImpl? Owner { get; }

    /// <summary>创建时请求的系统模态标记。没有 <see cref="Owner"/> 时物理平台会忽略它；这里按请求记录供测试断言。</summary>
    public bool IsModal { get; }

    /// <summary>模态是否实际生效（请求了模态且确实有所有者）。</summary>
    public bool IsModalActive => IsModal && Owner is not null;

    /// <summary>创建时是否请求透明背景（无窗口后端记录请求；呈现仍是 RGBA 帧缓冲）。</summary>
    public bool TransparentBackground { get; }

    /// <summary>窗口级原生菜单栏；经 <c>GetFeature&lt;NativeMenuBar&gt;()</c> 取得同一实例。</summary>
    public HeadlessMenuBar MenuBar => _menuBar;

    /// <summary>窗口的拖动源；经 <c>GetFeature&lt;DragSource&gt;()</c> 取得同一实例。</summary>
    public HeadlessDragSource DragSource => _dragSource;

    /// <summary>窗口的原生子视图宿主管理器；经 <c>GetFeature&lt;NativeViewHostManager&gt;()</c> 取得同一实例。</summary>
    public HeadlessNativeViewHostManager NativeViewHostManager => _nativeViewHostManager;

    /// <summary>可在测试中覆写的模拟平台能力位（用于测试 Wayland / 移动端受限能力分支）。</summary>
    public WindowCapabilities SimulatedCapabilities { get; set; } =
        WindowCapabilities.StandardDesktop
        | WindowCapabilities.TransparentBackground
        | WindowCapabilities.NoActivate
        | WindowCapabilities.SystemBackdrop
        | WindowCapabilities.NativeCaptionHitTest
        | WindowCapabilities.ExtendedClientArea
        | WindowCapabilities.WindowCornerPreference
        | WindowCapabilities.WindowFrameCustomization
        | WindowCapabilities.WindowThemeOverride
        | WindowCapabilities.ExcludeFromCapture;

    public override WindowCapabilities Capabilities => SimulatedCapabilities;

    public override WindowBackdrop Backdrop => _backdrop;

    public override bool SetBackdrop(WindowBackdrop backdrop)
    {
        if (!SimulatedCapabilities.HasFlag(WindowCapabilities.SystemBackdrop)) return false;
        _backdrop = backdrop;
        return true;
    }

    public override WindowCornerPreference CornerPreference => _cornerPreference;

    public override bool SetCornerPreference(WindowCornerPreference preference)
    {
        if (!SimulatedCapabilities.HasFlag(WindowCapabilities.WindowCornerPreference)) return false;
        _cornerPreference = preference;
        return true;
    }

    public override WindowTheme Theme => _theme;

    public override bool SetTheme(WindowTheme theme)
    {
        if (!SimulatedCapabilities.HasFlag(WindowCapabilities.WindowThemeOverride)) return false;
        _theme = theme;
        return true;
    }

    public override Color? BorderColor => _borderColor;

    public override bool SetBorderColor(Color? color)
    {
        if (!SimulatedCapabilities.HasFlag(WindowCapabilities.WindowFrameCustomization)) return false;
        _borderColor = color;
        return true;
    }

    public override Color? TitleBarColor => _titleBarColor;

    public override bool SetTitleBarColor(Color? color)
    {
        if (!SimulatedCapabilities.HasFlag(WindowCapabilities.WindowFrameCustomization)) return false;
        _titleBarColor = color;
        return true;
    }

    public override Color? TitleBarTextColor => _titleBarTextColor;

    public override bool SetTitleBarTextColor(Color? color)
    {
        if (!SimulatedCapabilities.HasFlag(WindowCapabilities.WindowFrameCustomization)) return false;
        _titleBarTextColor = color;
        return true;
    }

    public override bool ExcludeFromCapture => _excludeFromCapture;

    public override bool SetExcludeFromCapture(bool exclude)
    {
        if (!SimulatedCapabilities.HasFlag(WindowCapabilities.ExcludeFromCapture)) return false;
        _excludeFromCapture = exclude;
        return true;
    }

    /// <summary>模拟当前窗口是否处于客户端自绘装饰（如 GNOME Wayland 无 SSD 回退）；变更时自动触发 <see cref="IWindowLifecycleEvents.OnClientSideDecorationsChanged"/>。</summary>
    public bool SimulatedUsesClientSideDecorations
    {
        get => _simulatedUsesCsd;
        set
        {
            if (_simulatedUsesCsd == value) return;
            _simulatedUsesCsd = value;
            (Events as IWindowLifecycleEvents)?.OnClientSideDecorationsChanged(value);
        }
    }

    public override bool UsesClientSideDecorations => _simulatedUsesCsd;

    public override Thickness FrameShadowInsets => _frameShadowInsets;

    public override bool SetFrameShadowInsets(Thickness insets)
    {
        _frameShadowInsets = insets;
        return true;
    }

    /// <summary>测试中可模拟的扩展标题栏安全内边距；变更时自动触发 <see cref="IWindowLifecycleEvents.OnTitleBarInsetsChanged"/>。</summary>
    public Thickness SimulatedTitleBarInsets
    {
        get => _titleBarInsets;
        set
        {
            if (_titleBarInsets == value) return;
            _titleBarInsets = value;
            (Events as IWindowLifecycleEvents)?.OnTitleBarInsetsChanged(value);
        }
    }

    public override Thickness TitleBarInsets => _titleBarInsets;

    /// <summary><see cref="ShowSystemMenu"/> 被调用的次数。</summary>
    public int SystemMenuRequestCount { get; private set; }

    /// <summary>最近一次 <see cref="ShowSystemMenu"/> 请求的客户区逻辑坐标。</summary>
    public Point? LastSystemMenuPosition { get; private set; }

    public override bool ShowSystemMenu(Point? clientPosition = null)
    {
        if (IsClosed) return false;
        SystemMenuRequestCount++;
        LastSystemMenuPosition = clientPosition;
        return true;
    }

    /// <summary>模拟平台是否支持触控板越界橡皮筋回弹（默认 false；设为 true 可测试 macOS / Win32 触控板回弹行为）。</summary>
    public bool SimulatedTrackpadBounce { get; set; }

    public override bool SupportsTrackpadBounce => SimulatedTrackpadBounce;

    /// <summary>模拟触控板手指停住但平台仍能确认滚动接触的情形。</summary>
    public bool SimulatedTrackpadScrollContact { get; set; }

    public override bool HasTrackpadScrollContact => SimulatedTrackpadScrollContact;

    /// <summary>模拟平台是否对低频精确滚轮样本做帧间插值（如 Win32 DirectManipulation）。</summary>
    public bool SimulatedInterpolatePreciseWheel { get; set; }

    public override bool InterpolatePreciseWheel => SimulatedInterpolatePreciseWheel;

    /// <summary>模态阻塞计数（由 <see cref="SetModalBlocked"/> 增减）。</summary>
    public int ModalBlockCount { get; private set; }

    /// <summary>窗口当前是否处于平台模态阻塞状态。</summary>
    public bool IsModalBlocked => ModalBlockCount > 0;

    /// <summary><see cref="BeginDragResize"/> 被调用的次数。</summary>
    public int DragResizeCount { get; private set; }

    /// <summary>最近一次 <see cref="BeginDragResize"/> 请求的缩放方向。</summary>
    public WindowResizeEdge LastDragResizeEdge { get; private set; }

    /// <summary><see cref="Activate"/> 被调用的次数。</summary>
    public int ActivateCount { get; private set; }

    /// <summary><see cref="RequestAttention"/> 被调用的次数。</summary>
    public int AttentionRequestCount { get; private set; }

    /// <summary>最近一次 <see cref="RequestAttention"/> 请求的级别。</summary>
    public WindowAttentionKind LastAttentionKind { get; private set; }

    /// <summary>窗口是否允许用户交互调整尺寸。</summary>
    public bool Resizable => Options.Resizable;

    public override T? GetFeature<T>() where T : class =>
        base.GetFeature<T>()
        ?? _menuBar as T
        ?? _dragSource as T
        ?? (_nativeViewHostManager.Enabled ? _nativeViewHostManager as T : null)
        ?? _platform.AppearancePreference as T
        ?? _platform.ReducedMotionPreference as T
        ?? _platform.Clock as T;

    /// <summary>创建时应用后的选项快照（之后的修改不会反映到这里）。</summary>
    public WindowOptions Options { get; }

    /// <summary>创建时请求的窗口装饰方式（供测试断言）。</summary>
    public WindowDecorations Decorations { get; }

    /// <summary>创建时请求的启动位置策略。</summary>
    public WindowStartupLocation StartupLocation => Options.StartupLocation;

    /// <summary>创建时请求的最小 / 最大尺寸与图标等（便捷访问 <see cref="Options"/>）。</summary>
    public double? MinWidth => Options.MinWidth;
    public double? MinHeight => Options.MinHeight;
    public double? MaxWidth => Options.MaxWidth;
    public double? MaxHeight => Options.MaxHeight;
    public Bitmap? Icon => Options.Icon;
    public bool ShowInTaskbar => Options.ShowInTaskbar;
    public bool ShowActivated => Options.ShowActivated;
    public bool CanActivate => Options.CanActivate;

    /// <summary>测试用原生句柄模拟值；默认为 null。</summary>
    public PlatformHandle? MockPlatformHandle { get; set; }

    /// <inheritdoc />
    public override PlatformHandle? TryGetPlatformHandle() => IsClosed ? null : MockPlatformHandle;

    /// <summary>拖动请求次数（<see cref="BeginDragMove"/>）。</summary>
    public int DragMoveCount { get; private set; }

    /// <summary>是否被最小化（由 <see cref="WindowState"/> 推导）。</summary>
    public bool IsMinimized => _state == AwAUI.Platform.WindowState.Minimized;

    /// <summary>是否最大化或全屏（由 <see cref="WindowState"/> 推导）。</summary>
    public bool IsMaximized =>
        _state == AwAUI.Platform.WindowState.Maximized || _state == AwAUI.Platform.WindowState.FullScreen;

    public void BeginDragMove() => DragMoveCount++;

    public void Minimize() => _state = AwAUI.Platform.WindowState.Minimized;

    public void ToggleMaximize() =>
        _state = IsMaximized ? AwAUI.Platform.WindowState.Normal : AwAUI.Platform.WindowState.Maximized;

    readonly HeadlessTextInput _textInput;

    /// <summary>可由测试脚本驱动的输入法桥。</summary>
    public override TextInputMethod TextInput => _textInput;

    /// <inheritdoc cref="TextInput"/>
    public HeadlessTextInput HeadlessTextInput => _textInput;

    public override Clipboard Clipboard => _platform.Clipboard;

    public override Screens Screens => _platform.Screens;

    public override StorageProvider StorageProvider => _platform.StorageProvider;

    public override Launcher Launcher => _platform.Launcher;

    public override NotificationService Notifications => _platform.Notifications;

    /// <summary><see cref="TypeKey"/> 使用的键盘布局。</summary>
    public HeadlessKeyboardLayout KeyboardLayout { get; set; } = HeadlessKeyboardLayout.UnitedStates;

    /// <summary>窗口已关闭。</summary>
    public bool IsClosed { get; private set; }

    public override NativeSurface Surface => _surface;
    public override Size ClientSize => _size;

    /// <summary>窗口报告的滚动条样式偏好（宿主创建时读取；默认覆盖式）。初值取 <see cref="HeadlessPlatform.DefaultScrollbarStyle"/>。</summary>
    public ScrollbarStyle ScrollbarStyle { get; set; }

    public override ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle;
    public override double RenderScale => _scale;
    public string Title { get; private set; } = "";
    bool _isVisible;
    public override bool IsVisible => _isVisible;
    internal bool FrameRequested { get; private set; }

    /// <summary>最近一次呈现的帧。</summary>
    public Bitmap? Framebuffer => _surface.Bitmap;

    /// <summary>最近一次设置的光标形状（供测试检查）。</summary>
    public CursorShape Cursor { get; private set; } = CursorShape.Arrow;

    // ------------------------------------------------------------ 位置 / 状态 / 激活

    /// <summary>窗口左上角在屏幕逻辑坐标中的位置。程序调用 <see cref="SetPosition"/> 立即更新。</summary>
    public override Point Position => _position;

    public override void SetPosition(Point position) => _position = position;

    public override WindowState WindowState => _state;

    public override void SetWindowState(WindowState state) => _state = state;

    public override bool Topmost
    {
        get => _topmost;
        set => _topmost = value;
    }

    public override bool IsActive => _active;

    /// <summary>请求激活：headless 中立即把 <see cref="IsActive"/> 设为 true（当 <see cref="CanActivate"/> 为 true 时），但不回调事件（用 <see cref="SendActivated"/> 模拟平台报告）。</summary>
    public override void Activate()
    {
        if (!Options.CanActivate) return;
        ActivateCount++;
        _active = true;
    }

    public override void SetSizeConstraints(double? minWidth, double? minHeight, double? maxWidth, double? maxHeight)
    {
        if (IsClosed) return;
        Options.MinWidth = minWidth;
        Options.MinHeight = minHeight;
        Options.MaxWidth = maxWidth;
        Options.MaxHeight = maxHeight;
        var constrained = ApplySizeConstraints(_size, Options);
        if (constrained != _size)
        {
            _size = constrained;
            Events?.OnResized(_size, _scale);
        }
    }

    public override void SetResizable(bool resizable)
    {
        if (IsClosed) return;
        Options.Resizable = resizable;
    }

    public override bool BeginDragResize(WindowResizeEdge edge)
    {
        if (IsClosed || (SimulatedCapabilities & WindowCapabilities.InteractiveResize) == 0) return false;
        DragResizeCount++;
        LastDragResizeEdge = edge;
        return true;
    }

    public override void SetModalBlocked(bool blocked)
    {
        if (IsClosed) return;
        if (blocked) ModalBlockCount++;
        else if (ModalBlockCount > 0) ModalBlockCount--;
    }

    public override void RequestAttention(WindowAttentionKind kind)
    {
        if (IsClosed) return;
        AttentionRequestCount++;
        LastAttentionKind = kind;
    }

    public override Thickness SafeAreaInsets => _safeArea;

    /// <summary><see cref="Invalidate"/> 被调用的次数。</summary>
    public int InvalidateCount => _invalidateCount;

    /// <summary>最近一次 <see cref="Invalidate"/> 的矩形（空矩形表示整窗）。</summary>
    public Rect LastInvalidatedRect => _lastInvalidatedRect;

    /// <summary>最近一次 <see cref="Invalidate"/> 是否请求了整个窗口。</summary>
    public bool LastInvalidationWasWholeWindow => _lastInvalidatedRect.IsEmpty;

    /// <summary>请求重绘指定区域（逻辑像素；空矩形表示整窗），并像平台一样请求下一帧。</summary>
    public override void Invalidate(in Rect rect)
    {
        _invalidateCount++;
        _lastInvalidatedRect = rect;
        RequestFrame();
    }

    public override void Show()
    {
        if (IsClosed) return;
        _isVisible = true;
    }

    public override void Hide()
    {
        if (IsClosed) return;
        _isVisible = false;
    }

    public override void SetTitle(string title) => Title = title;
    public override void SetIcon(Bitmap? icon) => Options.Icon = icon;
    public override void SetCursor(CursorShape cursor) => Cursor = cursor;
    public override void RequestFrame()
    {
        FrameRequested = true;
        _platform.Wake();
    }

    public override void Close()
    {
        if (IsClosed) return;
        if (Events?.OnCloseRequested() == false) return;
        IsClosed = true;
        _isVisible = false;
        _platform.Remove(this);
        Events?.OnClosed();
        _surface.Dispose();
    }

    /// <summary>模拟窗口尺寸或缩放变化；尺寸按 <see cref="WindowOptions.MinWidth"/> / Max 约束。</summary>
    public void Resize(Size size, double scale)
    {
        _size = ApplySizeConstraints(size, Options);
        _scale = scale;
        Events?.OnResized(_size, scale);
    }

    /// <inheritdoc />
    public override bool SetClientSizeAndScale(Size size, double scale)
    {
        if (IsClosed || !(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) return false;
        Resize(size, scale);
        return true;
    }

    /// <summary>
    /// 程序性设置客户区尺寸（SizeToContent 等）。与真实后端一致：应用 min/max 约束并经
    /// OnResized 上报实际结果；不触发「用户手动调整」（这是程序性路径）。
    /// </summary>
    public override void SetClientSize(Size size)
    {
        if (IsClosed) return;
        var constrained = ApplySizeConstraints(size, Options);
        if (constrained == _size) return;
        _size = constrained;
        Events?.OnResized(_size, _scale);
    }

    /// <summary>模拟用户交互式调整尺寸（拖动边框）：上报 <see cref="IWindowUserResizeEvents.OnUserResize"/>。</summary>
    public void SendUserResize()
    {
        (Events as IWindowUserResizeEvents)?.OnUserResize();
    }

    // ------------------------------------------------------------ 可脚本化的平台回调

    /// <summary>模拟平台报告窗口状态变化（同时更新 <see cref="WindowState"/>）。</summary>
    public void SendStateChanged(WindowState state)
    {
        _state = state;
        (Events as IWindowStateEvents)?.OnWindowStateChanged(state);
    }

    /// <summary>模拟平台报告窗口位置变化（同时更新 <see cref="Position"/>）。</summary>
    public void SendPositionChanged(Point position)
    {
        _position = position;
        (Events as IWindowStateEvents)?.OnPositionChanged(position);
    }

    /// <summary>模拟平台报告窗口激活状态变化（同时更新 <see cref="IsActive"/>）。</summary>
    public void SendActivated(bool activated)
    {
        _active = activated;
        (Events as IWindowLifecycleEvents)?.OnActivated(activated);
    }

    /// <summary>模拟平台报告应用前后台状态变化。</summary>
    public void SendLifecycle(AppLifecycle state) =>
        (Events as IWindowLifecycleEvents)?.OnLifecycle(state);

    /// <summary>模拟平台报告安全区变化（同时更新 <see cref="SafeAreaInsets"/>）。</summary>
    public void SendSafeArea(Thickness insets)
    {
        _safeArea = insets;
        (Events as IWindowLifecycleEvents)?.OnSafeAreaChanged(insets);
    }

    /// <summary>模拟图形表面丢失（移动端切后台、GPU 设备丢失）。</summary>
    public void SendSurfaceLost() => (Events as IWindowLifecycleEvents)?.OnSurfaceLost();

    /// <summary>模拟图形表面恢复。</summary>
    public void SendSurfaceRestored() => (Events as IWindowLifecycleEvents)?.OnSurfaceRestored();

    public void SendPointer(in RawPointerEvent e) => Events?.OnPointer(e);
    public void SendKey(in RawKeyEvent e) => Events?.OnKey(e);

    /// <summary>模拟平台发送一条原生触控板高级手势事件（<see cref="IWindowGestureEvents.OnGesture"/>）。</summary>
    public void SendGesture(in RawGestureEvent e) => (Events as IWindowGestureEvents)?.OnGesture(e);

    // ------------------------------------------------------------ 拖放目标

    /// <summary>
    /// 像平台一样把一次「拖动进入」送给 <see cref="WindowImpl.Events"/> 上的 <see cref="IWindowDragDropEvents"/>，
    /// 返回目标选择的效果（没有实现该接口时为 <see cref="DragDropEffects.None"/>，即不接受拖放）。
    /// </summary>
    public DragDropEffects SendDragEnter(DataTransfer data, Point position,
        DragDropEffects allowedEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link,
        KeyModifiers modifiers = KeyModifiers.None) =>
        (Events as IWindowDragDropEvents)?.OnDragEnter(new RawDragEvent(data, position, allowedEffects, modifiers))
        ?? DragDropEffects.None;

    /// <summary>像平台一样把一次「拖动悬停」送给目标；返回值同上。</summary>
    public DragDropEffects SendDragOver(DataTransfer data, Point position,
        DragDropEffects allowedEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link,
        KeyModifiers modifiers = KeyModifiers.None) =>
        (Events as IWindowDragDropEvents)?.OnDragOver(new RawDragEvent(data, position, allowedEffects, modifiers))
        ?? DragDropEffects.None;

    /// <summary>像平台一样报告拖动离开（目标放弃高亮）；没有实现拖放接口时什么也不做。</summary>
    public void SendDragLeave() => (Events as IWindowDragDropEvents)?.OnDragLeave();

    /// <summary>像平台一样把一次「放下」送给目标；返回最终执行的效果（None 表示拒绝）。</summary>
    public DragDropEffects SendDrop(DataTransfer data, Point position,
        DragDropEffects allowedEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link,
        KeyModifiers modifiers = KeyModifiers.None) =>
        (Events as IWindowDragDropEvents)?.OnDrop(new RawDragEvent(data, position, allowedEffects, modifiers))
        ?? DragDropEffects.None;

    /// <summary>
    /// 模拟可脚本化的滚轮输入：普通分格滚轮转动 <paramref name="down"/> 格（正值向下滚动，可为小数）与 <paramref name="right"/> 格（正值向右），
    /// 按 <paramref name="linesPerNotch"/> 行（Windows 默认 3 行）与 <see cref="WheelDeltas.PixelsPerLine"/> 换算成像素，与 Win32 / X11 后端一致。
    /// </summary>
    public void WheelNotches(Point position, float down, float right = 0, KeyModifiers modifiers = KeyModifiers.None,
        int linesPerNotch = WheelDeltas.DefaultLinesPerNotch, TimeSpan timestamp = default) =>
        Events?.OnPointer(RawPointerEvent.CreateWheel(position, -WheelDeltas.NotchesToPixels(right, linesPerNotch),
            -WheelDeltas.NotchesToPixels(down, linesPerNotch), WheelDeltaMode.Line, precise: false, ScrollPhase.None, ScrollPhase.None,
            PointerButtons.None, modifiers, timestamp));

    /// <summary>
    /// 模拟触控板（精确）滚动的一个事件：<paramref name="down"/> / <paramref name="right"/> 为向下 / 向右滚动的像素（与 macOS 的
    /// scrollingDeltaY 符号相反），带手势相位与系统惯性相位。
    /// </summary>
    public void TrackpadScroll(Point position, float down, float right, ScrollPhase phase, ScrollPhase momentumPhase = ScrollPhase.None,
        KeyModifiers modifiers = KeyModifiers.None, TimeSpan timestamp = default, PointerType device = PointerType.Mouse) =>
        Events?.OnPointer(RawPointerEvent.CreateWheel(position, -right, -down, WheelDeltaMode.Pixel, precise: true, phase, momentumPhase,
            PointerButtons.None, modifiers, timestamp, device));

    /// <summary>直接经 <see cref="IWindowEvents.OnTextInput"/> 送达文本（绕过输入法桥；平台式的送达见 <see cref="TypeText"/>）。</summary>
    public void SendText(string text) => Events?.OnTextInput(text);

    /// <summary>
    /// 像真实平台一样敲一个键：按 <see cref="KeyboardLayout"/> 求出逻辑键，发出按下；若该键产生文本（不是快捷键、控制键或死键），
    /// 把文本交给输入法桥的客户端（没有客户端时经 <see cref="IWindowEvents.OnTextInput"/>）；最后发出抬起。
    /// </summary>
    public void TypeKey(PhysicalKey key, KeyModifiers modifiers = KeyModifiers.None)
    {
        KeyboardLayout.Translate(key, modifiers, out var logical, out var text);
        Events?.OnKey(new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical));
        if (text is not null && !IsClosed) _textInput.DeliverText(text);
        if (!IsClosed) Events?.OnKey(new RawKeyEvent(RawKeyEventType.Up, key, modifiers, false, 0, TimeSpan.Zero, logical));
    }

    /// <summary>平台式地送达已提交的文本（有输入法客户端时交给客户端，否则经 <see cref="IWindowEvents.OnTextInput"/>），不产生按键事件。</summary>
    public void TypeText(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (text.Length > 0) _textInput.DeliverText(text);
    }

    internal void DeliverFrame(TimeSpan time)
    {
        if (!FrameRequested) return;
        FrameRequested = false;
        Events?.OnFrame(time);
    }

    // ------------------------------------------------------------ WindowOptions 应用

    static Size ApplySizeConstraints(Size size, WindowOptions options)
    {
        double width = size.Width, height = size.Height;
        if (IsFinite(options.MinWidth)) width = Math.Max(width, options.MinWidth!.Value);
        if (IsFinite(options.MinHeight)) height = Math.Max(height, options.MinHeight!.Value);
        if (IsFinite(options.MaxWidth)) width = Math.Min(width, options.MaxWidth!.Value);
        if (IsFinite(options.MaxHeight)) height = Math.Min(height, options.MaxHeight!.Value);
        return new Size((float)width, (float)height);
    }

    static bool IsFinite(double? value) =>
        value is { } v && !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0;

    static Point ResolvePosition(WindowOptions options, HeadlessPlatform platform, Size size)
    {
        if (options.StartupLocation == WindowStartupLocation.Manual)
            return options.Position ?? default;
        // CenterOwner 以所有者窗口左上角与客户区尺寸为基准（所有者可以来自任何后端：WindowImpl 暴露这两项）。
        if (options.StartupLocation == WindowStartupLocation.CenterOwner && options.Owner is { } owner)
        {
            var origin = owner.Position;
            var ownerSize = owner.ClientSize;
            return new Point(
                origin.X + (ownerSize.Width - size.Width) / 2f,
                origin.Y + (ownerSize.Height - size.Height) / 2f);
        }
        // CenterScreen，或没有所有者的 CenterOwner：在主显示器工作区居中。
        var area = platform.Screens.Primary.WorkingArea;
        return new Point(area.X + (area.Width - size.Width) / 2f, area.Y + (area.Height - size.Height) / 2f);
    }

    sealed class HeadlessSurface : NativeSurface, IFramebufferSurface, IDisposable
    {
        readonly HeadlessWindow _owner;
        public Bitmap? Bitmap;

        public HeadlessSurface(HeadlessWindow owner) => _owner = owner;

        public override PixelSize Size => PixelSize.FromSize(_owner._size, _owner._scale);
        public override double Scale => _owner._scale;

        public ILockedFramebuffer Lock()
        {
            var size = Size;
            if (Bitmap == null || Bitmap.Size != size)
            {
                Bitmap?.Dispose();
                Bitmap = new Bitmap(size);
            }
            return new Locked(Bitmap);
        }

        public void Dispose() => Bitmap?.Dispose();

        sealed class Locked : ILockedFramebuffer
        {
            readonly Bitmap _bitmap;
            public Locked(Bitmap bitmap) => _bitmap = bitmap;
            public IntPtr Address => _bitmap.Address;
            public PixelSize Size => _bitmap.Size;
            public int RowBytes => _bitmap.RowBytes;
            public PixelFormat Format => _bitmap.Format;
            public void Dispose() { }
        }
    }
}
