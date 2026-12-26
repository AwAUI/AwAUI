using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Linux.Shared;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// Linux X11 平台后端（design/04）：libX11 裸 P/Invoke，软件呈现（XPutImage，可用时走 MIT-SHM）。
/// 消息循环在创建平台的线程上运行：poll 同时等待 X 连接与自唤醒管道，<see cref="IDispatcher.Post"/> 可从任意线程唤醒它；
/// <see cref="WindowImpl.RequestFrame"/> 的帧按单调时钟限速（默认 60Hz）在下一轮循环中发出。
/// 只支持 64 位（LP64）进程。
/// </summary>
public sealed unsafe class X11Platform : PlatformBackend, IDisposable
{
    readonly X11Dispatcher _dispatcher;
    readonly Dictionary<ulong, X11Window> _windowsByHandle = new();
    readonly List<X11Window> _windows = new();
    X11Window[]? _windowSnapshot;
    // 帧回调可能增删窗口。仅在集合发生变化时重建遍历快照。
    X11Window[] WindowSnapshot => _windowSnapshot ??= _windows.ToArray();
    int _desktopWindows;
    bool _restackPending;
    bool? _supportsInputRegion;
    internal bool SupportsInputRegion => _supportsInputRegion ??= XShape.SupportsInput(_display);
    readonly Dictionary<CursorShape, ulong> _cursors = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;
    readonly int _connectionFd;
    readonly long _epoch;

    IntPtr _display;
    IntPtr _im;
    bool _imCallbacks;
    X11Clipboard? _clipboard;
    X11SettingsPreference? _preferences;
    X11Screens? _screens;
    LinuxStorageProvider? _storageProvider;
    LinuxLauncher? _launcher;
    X11TrayIconProvider? _trayProvider;
    X11Input2Devices? _input2Devices;
    X11GlobalHotKeyService? _hotKeys;
    LinuxDialogService? _dialogs;
    readonly List<X11DragSource> _dragSources = new();
    readonly List<X11TrayIcon> _trayIcons = new();
    readonly List<LoopPumpEntry> _loopPumps = new();
    LoopPumpEntry[]? _pumpSnapshot;
    readonly List<PollSourceEntry> _pollSources = new();
    IX11PollSource[]? _pollSourceSnapshot;
    readonly X11PollCoordinator _pollCoordinator = new();
    ulong _lastRawTime;
    long _lastFrame;
    volatile bool _exit;
    bool _running;
    bool _disposed;

    // X 服务器时间（32 位毫秒，约 49.7 天回绕）扩展为 64 位
    uint _lastServerTime;
    long _serverTimeWraps;

    /// <summary>
    /// 连接 DISPLAY 指定的 X 服务器。非 Linux、32 位进程、DISPLAY 未设置、libX11 不可用或无法连接时抛出
    /// <see cref="PlatformNotSupportedException"/>。
    /// </summary>
    public X11Platform()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            throw new PlatformNotSupportedException("X11Platform requires Linux.");
        if (IntPtr.Size != 8)
            throw new PlatformNotSupportedException("X11Platform supports 64-bit processes only (Xlib structure layouts are declared for LP64).");
        var displayName = Environment.GetEnvironmentVariable("DISPLAY");
        if (string.IsNullOrEmpty(displayName))
            throw new PlatformNotSupportedException("X11Platform: the DISPLAY environment variable is not set, so no X server is available.");

        try
        {
            XInitThreads(); // 必须是进程中第一个 Xlib 调用
            _display = XOpenDisplay(null);
        }
        catch (DllNotFoundException e)
        {
            throw new PlatformNotSupportedException("X11Platform: libX11.so.6 could not be loaded (is libX11 installed?).", e);
        }
        catch (EntryPointNotFoundException e)
        {
            throw new PlatformNotSupportedException("X11Platform: libX11.so.6 is missing required entry points.", e);
        }
        if (_display == IntPtr.Zero)
            throw new PlatformNotSupportedException($"X11Platform: cannot open X display '{displayName}'.");

        try
        {
            XErrors.Install();
            Screen = XDefaultScreen(_display);
            Root = XRootWindow(_display, Screen);
            Visual = X11Visual.Choose(_display, Screen, Root);
            Scale = ReadScale(_display, out string scaleSource);
            ScaleSource = scaleSource;
            _connectionFd = XConnectionNumber(_display);

            WmProtocols = InternAtom(_display, "WM_PROTOCOLS");
            WmDeleteWindow = InternAtom(_display, "WM_DELETE_WINDOW");
            NetWmName = InternAtom(_display, "_NET_WM_NAME");
            NetWmIconName = InternAtom(_display, "_NET_WM_ICON_NAME");
            Utf8String = InternAtom(_display, "UTF8_STRING");
            // 自绘标题栏（design/04）：无边框、拖动、最小化与最大化
            MotifWmHints = InternAtom(_display, "_MOTIF_WM_HINTS");
            WmChangeState = InternAtom(_display, "WM_CHANGE_STATE");
            NetWmMoveresize = InternAtom(_display, "_NET_WM_MOVERESIZE");
            NetWmState = InternAtom(_display, "_NET_WM_STATE");
            NetWmStateMaximizedVert = InternAtom(_display, "_NET_WM_STATE_MAXIMIZED_VERT");
            NetWmStateMaximizedHorz = InternAtom(_display, "_NET_WM_STATE_MAXIMIZED_HORZ");
            NetWmStateAbove = InternAtom(_display, "_NET_WM_STATE_ABOVE");
            NetWmStateFullscreen = InternAtom(_display, "_NET_WM_STATE_FULLSCREEN");
            NetSupported = InternAtom(_display, "_NET_SUPPORTED");
            NetWmStateHidden = InternAtom(_display, "_NET_WM_STATE_HIDDEN");
            NetWmStateSkipTaskbar = InternAtom(_display, "_NET_WM_STATE_SKIP_TASKBAR");
            NetWmStateSkipPager = InternAtom(_display, "_NET_WM_STATE_SKIP_PAGER");
            NetActiveWindow = InternAtom(_display, "_NET_ACTIVE_WINDOW");
            NetWmIcon = InternAtom(_display, "_NET_WM_ICON");
            NetWorkarea = InternAtom(_display, "_NET_WORKAREA");
            NetCurrentDesktop = InternAtom(_display, "_NET_CURRENT_DESKTOP");
            WmState = InternAtom(_display, "WM_STATE");
            // 所有者 / 模态（design/04「所有者与模态」）
            WmTransientFor = InternAtom(_display, "WM_TRANSIENT_FOR");
            NetWmStateModal = InternAtom(_display, "_NET_WM_STATE_MODAL");
            NetWmStateDemandsAttention = InternAtom(_display, "_NET_WM_STATE_DEMANDS_ATTENTION");
            NetWmUserTime = InternAtom(_display, "_NET_WM_USER_TIME");
            GtkThemeVariant = InternAtom(_display, "_GTK_THEME_VARIANT");
            KdeNetWmBlurBehindRegion = InternAtom(_display, "_KDE_NET_WM_BLUR_BEHIND_REGION");
            GtkFrameExtents = InternAtom(_display, "_GTK_FRAME_EXTENTS");

            int supported = 0;
            DetectableAutoRepeat = XkbSetDetectableAutoRepeat(_display, 1, &supported) != 0 && supported != 0;

            InitInput2();
            InitSharedMemory(displayName!);
            InitInputMethod();
            _preferences = new X11SettingsPreference(_display, Root, Scale);
            _screens = new X11Screens(this);
            _dispatcher = new X11Dispatcher();
            try { LogStartupDiagnostics(displayName!); } catch { /* diagnostics are best-effort */ }
        }
        catch
        {
            XCloseDisplay(_display);
            _display = IntPtr.Zero;
            throw;
        }
        _epoch = LibC.MonotonicTicks();
    }

    public override string Name => "X11";

    /// <summary>系统剪贴板（CLIPBOARD 选择）。第一次访问时创建选择窗口；只能在平台线程上首次访问。</summary>
    public override Clipboard Clipboard => _clipboard ??= new X11Clipboard(this);

    /// <summary>XSETTINGS 的浅色 / 深色外观（没有设置管理器时为浅色）。</summary>
    internal IAppearancePreference? AppearancePreference => _preferences;

    /// <summary>XSETTINGS 的 <c>Gtk/EnableAnimations</c> 反向映射（为 0 即减少动效）。</summary>
    internal IReducedMotionPreference? ReducedMotionPreference => _preferences;

    /// <summary>最近一个输入事件的服务器时间（选择协议要求用真实时间戳而不是 CurrentTime）；还没有输入事件时为 0。</summary>
    internal ulong LastEventTime => _lastRawTime;

    /// <summary>输入法服务器是否支持 on-the-spot 预编辑（XIMPreeditCallbacks）。</summary>
    public bool SupportsPreeditCallbacks => _imCallbacks;
    public override IDispatcher Dispatcher => _dispatcher;
    public IReadOnlyList<X11Window> Windows => _windows;

    /// <summary>Display* 句柄。</summary>
    public IntPtr Display => _display;

    /// <summary>逻辑像素到设备像素的缩放：AWAUI_SCALE 环境变量，否则 Xft.dpi / 96，默认 1。</summary>
    public double Scale { get; }

    /// <summary>Where <see cref="Scale"/> came from: <c>AWAUI_SCALE</c>, <c>Xft.dpi=N</c> or <c>default</c> (diagnostics).</summary>
    internal string ScaleSource { get; }

    /// <summary>XInput2 negotiation result for diagnostics, e.g. <c>2.2 (opcode 131)</c> or why XI2 is off.</summary>
    internal string Input2Status { get; private set; } = "not initialized";

    /// <summary>帧之间的最小间隔（默认 60Hz）。X11 后端尚无垂直同步（Present 扩展），以单调时钟限速。</summary>
    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);

    /// <summary>是否可以（仍然）使用 MIT-SHM 呈现。首次附加失败后关闭。</summary>
    public bool ShmAvailable { get; private set; }

    /// <summary>是否打开了 X 输入法（XIM）；否则文本经 XLookupString（Latin-1）获取。</summary>
    public bool HasInputMethod => _im != IntPtr.Zero;

    internal int Screen { get; }
    internal ulong Root { get; }
    internal X11Visual Visual { get; }
    internal bool DetectableAutoRepeat { get; }
    internal bool Input2Available { get; private set; }
    internal int Input2Opcode { get; private set; }
    internal int Input2Minor { get; private set; }
    internal X11Input2Devices? Input2Devices => _input2Devices;
    internal int ShmEventBase { get; private set; } = -1;
    internal ulong WmProtocols { get; }
    internal ulong WmDeleteWindow { get; }
    internal ulong NetWmName { get; }
    internal ulong NetWmIconName { get; }
    internal ulong Utf8String { get; }
    internal ulong MotifWmHints { get; }
    internal ulong WmChangeState { get; }
    internal ulong NetWmMoveresize { get; }
    internal ulong NetWmState { get; }
    internal ulong NetWmStateMaximizedVert { get; }
    internal ulong NetWmStateMaximizedHorz { get; }
    internal ulong NetWmStateAbove { get; }
    internal ulong NetWmStateFullscreen { get; }
    internal ulong NetSupported { get; }

    /// <summary>
    /// 根窗口上是否有客户端选择了 SubstructureRedirect，即是否有窗口管理器在运行。每次现查：
    /// 极简会话里窗口管理器可能晚于应用启动，也可能根本没有。
    /// </summary>
    internal bool HasWindowManager
    {
        get
        {
            XWindowAttributes attributes;
            return XGetWindowAttributes(_display, Root, &attributes) != 0
                && (attributes.all_event_masks & SubstructureRedirectMask) != 0;
        }
    }

    /// <summary>窗口管理器是否在 <c>_NET_SUPPORTED</c> 中声明支持 EWMH 全屏。</summary>
    internal bool WindowManagerSupportsFullScreen
    {
        get
        {
            // WM 退出后根属性可能残留，先确认确实有 WM
            if (!HasWindowManager) return false;
            ulong actualType, nitems, bytesAfter;
            int format;
            byte* data = null;
            int status = XGetWindowProperty(_display, Root, NetSupported, 0, 4096, 0, XA_ATOM,
                &actualType, &format, &nitems, &bytesAfter, &data);
            try
            {
                if (status != 0 || data == null || format != 32) return false;
                long* atoms = (long*)data;
                for (ulong i = 0; i < nitems; i++)
                    if ((ulong)atoms[i] == NetWmStateFullscreen) return true;
                return false;
            }
            finally
            {
                if (data != null) XFree(data);
            }
        }
    }
    internal ulong NetWmStateHidden { get; }
    internal ulong NetWmStateSkipTaskbar { get; }
    internal ulong NetWmStateSkipPager { get; }
    internal ulong NetActiveWindow { get; }
    internal ulong NetWmIcon { get; }
    internal ulong NetWorkarea { get; }
    internal ulong NetCurrentDesktop { get; }
    internal ulong WmState { get; }
    internal ulong WmTransientFor { get; }
    internal ulong NetWmStateModal { get; }
    internal ulong NetWmStateDemandsAttention { get; }
    internal ulong NetWmUserTime { get; }
    internal ulong GtkThemeVariant { get; }
    internal ulong KdeNetWmBlurBehindRegion { get; }
    internal ulong GtkFrameExtents { get; }

    /// <summary>
    /// 当前屏幕是否有合成管理器（<c>_NET_WM_CM_S&lt;n&gt;</c> 选择的所有者）。决定
    /// <see cref="WindowOptions.TransparentBackground"/> 是否可以得到 32 位 ARGB 视觉；每次现查（窗口创建很少）。
    /// </summary>
    internal bool HasCompositor
    {
        get
        {
            if (_display == IntPtr.Zero) return false;
            try { return XGetSelectionOwner(_display, InternAtom(_display, "_NET_WM_CM_S" + Screen)) != 0; }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }
    }

    /// <summary>
    /// 全局菜单注册器（<c>com.canonical.AppMenu.Registrar</c>）是否可用：null 为尚未探测；首次探测失败后其余窗口不再重复连接会话总线。
    /// </summary>
    internal bool? GlobalMenuAvailable { get; set; }

    /// <summary>显示器集合（平台线程上创建；布局变化时触发 <see cref="Screens.Changed"/>）。</summary>
    public override Screens Screens => _screens!;

    /// <summary>文件与目录选择器。优先使用桌面 portal，不可用时回退到 zenity / kdialog。</summary>
    public override StorageProvider StorageProvider => _storageProvider ??= new LinuxStorageProvider();

    /// <summary>用默认程序打开 URI / 文件（xdg-open）。</summary>
    public override Launcher Launcher => _launcher ??= new LinuxLauncher();

    LinuxDBusNotificationService? _notifications;
    LinuxShareService? _share;

    /// <summary>分享 portal 的父窗口：活动且可见的窗口，否则第一个可见窗口（在平台线程上调用）。</summary>
    ILinuxFileChooserParent? FindShareParent() =>
        LinuxPortalParent.PickWindow(_windows) is { } window ? LinuxPortalParent.Fixed(_dispatcher, $"x11:{window.Handle:x}") : null;

    /// <summary>系统通知服务（org.freedesktop.Notifications D-Bus）。</summary>
    public override NotificationService Notifications => _notifications ??= new LinuxDBusNotificationService(_dispatcher);

    FontconfigSystemFontProvider? _systemFonts;

    /// <summary>
    /// 可选服务查询：剪贴板、显示器、文件选择器、启动器、系统通知、系统偏好、托盘图标、全局快捷键，
    /// 以及进程级的外部激活 / 首选项 / 安全存储（design/59，D94–D97）。
    /// </summary>
    public override T? GetService<T>() where T : class
    {
        // 与 macOS / Headless 一致：具体类型（X11Screens、X11Clipboard……）也能取到。
        if (this is T self) return self;
        if (_preferences is T settings) return settings;
        if (_trayProvider is T tray) return tray;
        if (typeof(T) == typeof(TrayIconProvider))
        {
            _trayProvider ??= new X11TrayIconProvider(this);
            return (T)(object)_trayProvider;
        }
        if (typeof(T) == typeof(SystemFontProvider))
            return (T)(object)(_systemFonts ??= new FontconfigSystemFontProvider());
        if (typeof(T) == typeof(NotificationService))
            return Notifications as T;
        if (typeof(T) == typeof(GlobalHotKeyService))
        {
            if (_disposed) return null;
            return (T)(object)(_hotKeys ??= new X11GlobalHotKeyService(this));
        }
        if (typeof(T) == typeof(DialogService))
            return (T)(object)(_dialogs ??= new LinuxDialogService());
        // 分享映射为撰写邮件：Email portal（父窗口为活动窗口的 x11:<xid>），回退 xdg-email
        if (typeof(T) == typeof(IShareService))
        {
            if (_disposed) return null;
            return (T)(object)(_share ??= new LinuxShareService(_dispatcher, FindShareParent));
        }
        // 激活 / 首选项 / 安全存储是进程级单例；Linux 安全存储默认为 0600 用户隔离文件（预留 D-Bus Secret Service 扩展点）
        if (DesktopServices.GetService<T>(this) is { } desktop)
            return desktop;
        // 只在类型相关时实例化：无关的查询不应创建剪贴板窗口或连接 D-Bus
        if (typeof(T).IsAssignableFrom(typeof(X11Clipboard))) return Clipboard as T;
        if (typeof(T).IsAssignableFrom(typeof(X11Screens))) return Screens as T;
        if (typeof(T).IsAssignableFrom(typeof(LinuxStorageProvider))) return StorageProvider as T;
        if (typeof(T).IsAssignableFrom(typeof(LinuxLauncher))) return Launcher as T;
        if (typeof(T).IsAssignableFrom(typeof(LinuxDBusNotificationService))) return Notifications as T;
        return null;
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(X11Platform));
        _dispatcher.VerifyAccess();
        var w = new X11Window(this, options);
        _windows.Add(w);
        _windowSnapshot = null;
        _windowsByHandle[w.Handle] = w;
        if (w.IsDesktopLayer && ++_desktopWindows == 1)
            XSelectInput(_display, Root, PropertyChangeMask | StructureNotifyMask | SubstructureNotifyMask);
        return w;
    }

    internal void OnWindowClosed(X11Window w)
    {
        // 所有者关闭时一并关闭它的从属窗口（WM_TRANSIENT_FOR 的语义，design/04）
        foreach (var child in WindowSnapshot)
        {
            if (!ReferenceEquals(child, w) && ReferenceEquals(child.OwnerWindow, w)) child.Close();
        }
        _windowsByHandle.Remove(w.Handle);
        _windows.Remove(w);
        _windowSnapshot = null;
        if (w.IsDesktopLayer && --_desktopWindows == 0)
            XSelectInput(_display, Root, PropertyChangeMask | StructureNotifyMask);
        if (_windows.Count == 0 && ExitOnLastWindowClose) Exit();
    }

    internal void RegisterDragSource(X11DragSource source) { if (!_dragSources.Contains(source)) _dragSources.Add(source); }

    internal void UnregisterDragSource(X11DragSource source) => _dragSources.Remove(source);

    internal void RegisterTrayIcon(X11TrayIcon icon) { if (!_trayIcons.Contains(icon)) _trayIcons.Add(icon); }

    internal void UnregisterTrayIcon(X11TrayIcon icon) => _trayIcons.Remove(icon);

    sealed class LoopPumpEntry : IDisposable
    {
        readonly X11Platform _owner;
        public readonly Action Tick;
        public readonly int IntervalMs;
        bool _disposed;

        public LoopPumpEntry(X11Platform owner, Action tick, int intervalMs)
        {
            _owner = owner;
            Tick = tick;
            IntervalMs = Math.Max(1, intervalMs);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_owner._loopPumps)
            {
                _owner._loopPumps.Remove(this);
                _owner._pumpSnapshot = null;
            }
        }
    }

    sealed class PollSourceEntry : IDisposable
    {
        readonly X11Platform _owner;
        public readonly IX11PollSource Source;
        bool _disposed;

        public PollSourceEntry(X11Platform owner, IX11PollSource source)
        {
            _owner = owner;
            Source = source;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_owner._pollSources)
            {
                _owner._pollSources.Remove(this);
                _owner._pollSourceSnapshot = null;
            }
        }
    }

    /// <summary>
    /// 向 X11 主循环注册可并入单次 <c>poll</c> 等待的外部事件源（例如 GLib 默认上下文）。
    /// 注册后主循环按事件就绪情况立即唤醒，空闲时不再定时轮询。
    /// </summary>
    public IDisposable RegisterPollSource(IX11PollSource source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        var entry = new PollSourceEntry(this, source);
        lock (_pollSources)
        {
            _pollSources.Add(entry);
            _pollSourceSnapshot = null;
        }
        _dispatcher.Wake();
        return entry;
    }

    IX11PollSource[] SnapshotPollSources()
    {
        lock (_pollSources)
        {
            if (_pollSourceSnapshot is { } cached) return cached;
            if (_pollSources.Count == 0) return _pollSourceSnapshot = Array.Empty<IX11PollSource>();
            var arr = new IX11PollSource[_pollSources.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = _pollSources[i].Source;
            return _pollSourceSnapshot = arr;
        }
    }

    static int PollDescriptors(X11PollDescriptor[] descriptors, int count, int timeoutMs)
    {
        fixed (X11PollDescriptor* p = descriptors)
            return LibC.poll((PollFd*)p, (ulong)count, timeoutMs);
    }

    /// <summary>
    /// 向 X11 主循环注册外部事件泵（例如 WebKitGTK 的 <c>g_main_context_iteration(false)</c>，design/31 §4.3）。
    /// 未注册任何泵时主循环依然完全阻塞在 <c>poll</c> 上，空闲零功耗。
    /// </summary>
    public IDisposable RegisterLoopPump(Action tick, int maxPollIntervalMs = 16)
    {
        if (tick is null) throw new ArgumentNullException(nameof(tick));
        var entry = new LoopPumpEntry(this, tick, maxPollIntervalMs);
        lock (_loopPumps)
        {
            _loopPumps.Add(entry);
            _pumpSnapshot = null;
        }
        _dispatcher.Wake();
        return entry;
    }

    LoopPumpEntry[] SnapshotLoopPumps()
    {
        lock (_loopPumps) return _pumpSnapshot ??= _loopPumps.ToArray();
    }

    // ---------------------------------------------------------------- 消息循环

    public override void Run()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(X11Platform));
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("X11Platform.Run must be called on the thread that created the platform.");
        if (_running) throw new InvalidOperationException("X11Platform.Run is already running.");
        _running = true;
        _exit = false;
        var fds = stackalloc PollFd[2];
        try
        {
            while (!_exit)
            {
                long loopNow = LibC.MonotonicTicks();
                _clipboard?.CheckTimeouts(loopNow);
                foreach (var window in WindowSnapshot) window.CheckDragDropTimeouts(loopNow);
                for (int i = 0; i < _dragSources.Count; i++) _dragSources[i].CheckTimeout(loopNow);
                _dispatcher.Drain();
                if (_exit) break;
                var pumps = SnapshotLoopPumps();
                for (int i = 0; i < pumps.Length; i++) pumps[i].Tick();
                if (_exit) break;
                ProcessEvents();
                if (_exit) break;

                int timeout = -1;
                long interval = Math.Max(1, FrameInterval.Ticks);
                if (AnyFrameWanted())
                {
                    long now = LibC.MonotonicTicks();
                    long due = _lastFrame + interval;
                    if (now >= due)
                    {
                        // 落后不足一个间隔时沿节拍推进，避免累积漂移；否则从现在重新起拍
                        _lastFrame = now - due < interval ? due : now;
                        DeliverFrames(now);
                        if (_exit) break;
                    }
                    if (AnyFrameWanted())
                    {
                        now = LibC.MonotonicTicks();
                        long wait = _lastFrame + interval - now;
                        timeout = wait <= 0 ? 0 : (int)Math.Min(int.MaxValue, (wait + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond);
                    }
                }
                if (_dispatcher.HasWork) timeout = 0;
                if (_clipboard?.NextDeadline is long deadline)
                {
                    long wait = deadline - LibC.MonotonicTicks();
                    int ms = wait <= 0 ? 0 : (int)Math.Min(int.MaxValue, (wait + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond);
                    timeout = timeout < 0 ? ms : Math.Min(timeout, ms);
                }
                foreach (var window in WindowSnapshot)
                {
                    if (window.NextDragDropDeadline is not long dragDeadline) continue;
                    long wait = dragDeadline - LibC.MonotonicTicks();
                    int ms = wait <= 0 ? 0 : (int)Math.Min(int.MaxValue, (wait + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond);
                    timeout = timeout < 0 ? ms : Math.Min(timeout, ms);
                }
                foreach (var source in _dragSources)
                {
                    if (source.NextDeadline is not long dragDeadline) continue;
                    long wait = dragDeadline - LibC.MonotonicTicks();
                    int ms = wait <= 0 ? 0 : (int)Math.Min(int.MaxValue, (wait + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond);
                    timeout = timeout < 0 ? ms : Math.Min(timeout, ms);
                }
                var activePumps = SnapshotLoopPumps();
                for (int i = 0; i < activePumps.Length; i++)
                {
                    int ms = activePumps[i].IntervalMs;
                    timeout = timeout < 0 ? ms : Math.Min(timeout, ms);
                }

                // XPending 先冲刷输出缓冲（包括刚发出的 XPutImage），并读入已到达的事件
                bool hasImmediateHostWork = XPending(_display) > 0 || timeout == 0;
                var pollSources = SnapshotPollSources();
                if (pollSources.Length > 0)
                {
                    int n = _pollCoordinator.RunWait(
                        _connectionFd,
                        _dispatcher.WakeFd,
                        LibC.POLLIN,
                        timeout,
                        hasImmediateHostWork,
                        pollSources,
                        PollDescriptors,
                        out _,
                        out short wakeRevents);
                    if (n > 0 && (wakeRevents & LibC.POLLIN) != 0) _dispatcher.ClearWake();
                    continue;
                }

                if (hasImmediateHostWork) continue;

                fds[0] = new PollFd { fd = _connectionFd, events = LibC.POLLIN };
                fds[1] = new PollFd { fd = _dispatcher.WakeFd, events = LibC.POLLIN };
                int ready = LibC.poll(fds, 2, timeout);
                if (ready > 0 && (fds[1].revents & LibC.POLLIN) != 0) _dispatcher.ClearWake();
                // ready < 0（EINTR 等）直接进入下一轮
            }
        }
        finally
        {
            _running = false;
        }
    }

    public override void Exit()
    {
        if (!_running) return;
        _exit = true;
        _dispatcher.Wake();
    }

    void ProcessEvents()
    {
        XEvent ev;
        while (!_exit && _display != IntPtr.Zero && XPending(_display) > 0)
        {
            XNextEvent(_display, &ev);
            if (HandleInput2Event(&ev)) continue;
            // 全局快捷键：被动抓取激活后 KeyPress / KeyRelease 送到根窗口（先于输入法过滤，避免被组合状态吞掉）
            if ((ev.type == KeyPress || ev.type == KeyRelease) && ev.xkey.window == Root
                && _hotKeys is not null && _hotKeys.HandleKeyEvent(&ev)) continue;
            // 输入法可能吞掉事件（组合键、候选选择）；所有事件都要先交给它
            if (XFilterEvent(&ev, 0) != 0) continue;
            Dispatch(&ev);
        }
        if (_restackPending)
        {
            _restackPending = false;
            foreach (var window in _windows)
                if (window.IsDesktopLayer && window.IsVisible && window.Topmost)
                    XRaiseWindow(_display, window.Handle);
        }
    }

    void Dispatch(XEvent* ev)
    {
        if (ev->type == MappingNotify)
        {
            XRefreshKeyboardMapping(ev); // 键盘布局变化：更新 XLookupString 使用的映射
            _hotKeys?.OnKeyboardMappingChanged(); // 全局快捷键按新映射重新抓取
            return;
        }
        // 只响应普通根子窗，忽略自身和其他 override-redirect 窗口，避免两个悬浮窗相互抬升。
        if (_desktopWindows > 0 && ev->xany.window == Root)
        {
            if (ev->type == MapNotify && ev->xmap.override_redirect == 0)
                _restackPending = true;
            if (ev->type == ConfigureNotify && ev->xconfigure.window != Root && ev->xconfigure.override_redirect == 0)
            {
                _restackPending = true;
                return;
            }
        }
        // 显示器布局事件（XRandR）与根窗口的工作区/尺寸变化先于 XSETTINGS：后者会消费所有根窗口 PropertyNotify
        if (_screens is not null && _screens.HandleEvent(ev)) return;
        if (_preferences is not null && _preferences.HandleEvent(ev)) return;
        // 拖动源的选择服务器窗口与托盘图标窗口不属于普通顶层窗口；先于剪贴板，避免 INCR 通知被剪贴板的状态机吞掉
        for (int i = 0; i < _dragSources.Count; i++)
            if (_dragSources[i].OwnsWindow(ev->xany.window) && _dragSources[i].HandleEvent(ev)) return;
        for (int i = 0; i < _trayIcons.Count; i++)
            if (_trayIcons[i].OwnsWindow(ev->xany.window) && _trayIcons[i].HandleEvent(ev)) return;
        if (_clipboard is not null && _clipboard.HandleEvent(ev)) return;
        if (!_windowsByHandle.TryGetValue(ev->xany.window, out var w)) return;
        if (ShmEventBase >= 0 && ev->type == ShmEventBase + XShm.ShmCompletion)
        {
            w.OnShmCompletion(); // XShmCompletionEvent.drawable 与 XAnyEvent.window 同在偏移 32
            return;
        }
        w.HandleEvent(ev);
    }

    bool AnyFrameWanted()
    {
        foreach (var w in _windows)
            if (w.WantsFrame) return true;
        return false;
    }

    void DeliverFrames(long now)
    {
        var t = TimeSpan.FromTicks(now - _epoch);
        foreach (var w in WindowSnapshot)
        {
            if (_exit) return;
            if (w.WantsFrame) w.DeliverFrame(t);
        }
    }

    /// <summary>X 服务器时间（毫秒）→ 单调的 64 位时间戳。</summary>
    internal TimeSpan ServerTime(ulong time)
    {
        uint t = (uint)time;
        if (time != 0) _lastRawTime = time;
        if (t < _lastServerTime && _lastServerTime - t > 0x80000000u) _serverTimeWraps++;
        _lastServerTime = t;
        return TimeSpan.FromTicks(((_serverTimeWraps << 32) + t) * TimeSpan.TicksPerMillisecond);
    }

    // ---------------------------------------------------------------- XInput2

    void InitInput2()
    {
        Input2Available = false;
        if (Environment.GetEnvironmentVariable("AWAUI_X11_XI2") == "0") { Input2Status = "disabled by AWAUI_X11_XI2=0"; return; }
        try
        {
            int opcode = 0, firstEvent = 0, firstError = 0;
            var name = Z("XInputExtension");
            fixed (byte* p = name)
                if (XQueryExtension(_display, p, &opcode, &firstEvent, &firstError) == 0) { Input2Status = "XInputExtension not present"; return; }
            int major = 2, minor = 2;
            if (Xi.XIQueryVersion(_display, &major, &minor) != 0 || major < 2)
            {
                Input2Status = string.Create(CultureInfo.InvariantCulture, $"server XInput {major}.{minor} < 2.0");
                return;
            }
            Input2Opcode = opcode;
            Input2Minor = minor;
            _input2Devices = X11Input2Devices.Query(_display);
            Input2Available = true;
            string hierarchy = SelectInput2HierarchyEvents();
            Input2Status = string.Create(CultureInfo.InvariantCulture,
                $"{major}.{minor} (opcode {opcode}, devices {_input2Devices.Count}, hierarchy {hierarchy})");
        }
        catch (DllNotFoundException) { Input2Status = "libXi.so.6 not found"; }
        catch (EntryPointNotFoundException) { Input2Status = "libXi.so.6 missing entry points"; }
    }

    string SelectInput2HierarchyEvents()
    {
        // XI_HierarchyChanged is only meaningful (and only accepted by the server) for XIAllDevices.
        byte* mask = stackalloc byte[X11Input2Logic.MaskLength(Xi.XIHierarchyChanged)];
        new Span<byte>(mask, X11Input2Logic.MaskLength(Xi.XIHierarchyChanged)).Clear();
        Xi.SetMask(mask, Xi.XIHierarchyChanged);
        var eventMask = new Xi.XIEventMask { deviceid = Xi.XIAllDevices, mask_len = X11Input2Logic.MaskLength(Xi.XIHierarchyChanged), mask = mask };
        try
        {
            int error = SelectInput2Checked(Root, &eventMask);
            return error == 0 ? "ok" : DescribeXError(error);
        }
        catch (DllNotFoundException) { Input2Available = false; return "libXi.so.6 not found"; }
        catch (EntryPointNotFoundException) { Input2Available = false; return "libXi.so.6 missing entry points"; }
    }

    /// <summary>
    /// Selects XI2 pointer (button / motion) and, with XI 2.2, touch events for a newly created window.
    /// <para>
    /// Selection is on <see cref="Xi.XIAllMasterDevices"/>: every physical event is reported once, by its master pointer
    /// (<c>deviceid</c> = master, <c>sourceid</c> = the slave that generated it). Selecting <see cref="Xi.XIAllDevices"/>
    /// would additionally deliver the same event from the slave device, i.e. every press / release / motion twice.
    /// Valuator classes (pressure, smooth-scroll) are looked up by <c>sourceid</c>; the master carries the current slave's
    /// classes (XI2proto "DeviceChanged / SlaveSwitch"), so valuator numbers in master events match the slave's.
    /// </para>
    /// <para>
    /// <c>XISelectEvents</c> only queues the request; BadValue / BadWindow / BadAccess arrive asynchronously. The selection is
    /// therefore made under <see cref="XErrors.Trap"/> + <c>XSync</c>. When the touch selection is rejected the pointer-only
    /// mask is retried; when that also fails this returns false and the window must keep using core input
    /// (the server then still delivers core ButtonPress / MotionNotify, because no XI2 selection exists on the window).
    /// </para>
    /// </summary>
    internal bool SelectInput2(ulong window, out string detail)
    {
        if (!Input2Available) { detail = "core input (XI2 unavailable: " + Input2Status + ")"; return false; }
        bool touch = Input2Minor >= 2;
        try
        {
            int error = SelectInput2Pointer(window, touch);
            if (error == 0)
            {
                detail = touch ? "XI2 master pointer + touch" : "XI2 master pointer (no touch: XI < 2.2)";
                return true;
            }
            if (touch)
            {
                int pointerOnly = SelectInput2Pointer(window, includeTouch: false);
                if (pointerOnly == 0)
                {
                    detail = "XI2 master pointer (touch selection rejected: " + DescribeXError(error) + ")";
                    return true;
                }
                error = pointerOnly;
            }
            detail = "core input (XI2 selection rejected: " + DescribeXError(error) + ")";
            return false;
        }
        catch (DllNotFoundException) { Input2Available = false; }
        catch (EntryPointNotFoundException) { Input2Available = false; }
        detail = "core input (libXi unusable)";
        return false;
    }

    int SelectInput2Pointer(ulong window, bool includeTouch)
    {
        byte* mask = stackalloc byte[4];
        int length = X11Input2Logic.BuildPointerEventMask(new Span<byte>(mask, 4), includeTouch);
        var eventMask = new Xi.XIEventMask { deviceid = Xi.XIAllMasterDevices, mask_len = length, mask = mask };
        return SelectInput2Checked(window, &eventMask);
    }

    /// <summary>XISelectEvents + XSync under an error trap. Returns 0 on success, the X error code, or -2 for a client-side failure.</summary>
    int SelectInput2Checked(ulong window, Xi.XIEventMask* eventMask)
    {
        XErrors.Trap();
        int status, error;
        try
        {
            status = Xi.XISelectEvents(_display, window, eventMask, 1);
            XSync(_display, 0); // round trip: any BadValue / BadWindow / BadAccess for the request has now been handled
        }
        finally
        {
            error = XErrors.Untrap();
        }
        if (error != 0) return error;
        return status == 0 ? 0 : -2;
    }

    static string DescribeXError(int code) => code switch
    {
        -2 => "XISelectEvents failed client-side",
        2 => "BadValue",
        3 => "BadWindow",
        10 => "BadAccess",
        _ => "X error " + code.ToString(CultureInfo.InvariantCulture),
    };

    bool HandleInput2Event(XEvent* ev)
    {
        if (!Input2Available || ev->type != GenericEvent || ev->xcookie.extension != Input2Opcode) return false;
        if (XGetEventData(_display, &ev->xcookie) == 0) return true;
        try
        {
            byte* data = (byte*)ev->xcookie.data;
            if (data == null) return true;
            if (ev->xcookie.evtype == Xi.XIHierarchyChanged)
            {
                _input2Devices = X11Input2Devices.Query(_display);
                foreach (var trackedWindow in _windowsByHandle.Values) trackedWindow.ResetInput2DeviceState();
                return true;
            }
            ulong window = *(ulong*)(data + 72); // XIDeviceEvent.event, LP64
            if (_windowsByHandle.TryGetValue(window, out var w))
                w.HandleInput2(ev->xcookie.evtype, data);
        }
        finally
        {
            XFreeEventData(_display, &ev->xcookie);
        }
        return true;
    }

    // ---------------------------------------------------------------- MIT-SHM

    void InitSharedMemory(string displayName)
    {
        if (Environment.GetEnvironmentVariable("AWAUI_X11_SHM") == "0") return;
        if (Visual.DirectFormat == null) return; // 转换形态不能零拷贝
        // "host:0" / "localhost:10"（SSH 转发）是 TCP 连接，服务器看不到本机共享内存；":0" 与 "unix:0" 是本地
        int colon = displayName.LastIndexOf(':');
        string host = colon > 0 ? displayName.Substring(0, colon) : "";
        if (host.Length > 0 && host != "unix" && !host.StartsWith("/", StringComparison.Ordinal)) return;
        try
        {
            if (XShm.XShmQueryExtension(_display) == 0) return;
            if (XImageByteOrder(_display) != LSBFirst) return; // 共享内存不经 Xlib 交换字节序
            ShmEventBase = XShm.XShmGetEventBase(_display);
            ShmAvailable = true;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    internal void DisableShm(string reason)
    {
        if (!ShmAvailable) return;
        ShmAvailable = false;
        // LinuxDiagnosticsLog mirrors to stderr under AWAUI_X11_DEBUG=1 (the previous behaviour) and to AWAUI_LINUX_LOG
        LinuxDiagnosticsLog.Write("AwAUI.X11", "MIT-SHM disabled, falling back to XPutImage: " + reason);
    }

    // ---------------------------------------------------------------- 输入法

    void InitInputMethod()
    {
        if (Environment.GetEnvironmentVariable("AWAUI_X11_XIM") == "0") return;
        try
        {
            // XIM 依赖 C 库的 LC_CTYPE 区域设置（与 GTK/Qt 相同的做法）
            var empty = stackalloc byte[1];
            empty[0] = 0;
            LibC.setlocale(LibC.LC_CTYPE, empty);
            if (XSupportsLocale() == 0) return;
            XSetLocaleModifiers(empty);
            _im = XOpenIM(_display, IntPtr.Zero, null, null);
            if (_im == IntPtr.Zero)
            {
                // 没有输入法服务器：退回 Xlib 内建的组合键处理（仍可用 Xutf8LookupString）
                var none = Z("@im=none");
                fixed (byte* p = none) XSetLocaleModifiers(p);
                _im = XOpenIM(_display, IntPtr.Zero, null, null);
            }
        }
        catch (DllNotFoundException) { _im = IntPtr.Zero; }
        catch (EntryPointNotFoundException) { _im = IntPtr.Zero; }
        if (_im == IntPtr.Zero) return;
        _imCallbacks = Environment.GetEnvironmentVariable("AWAUI_X11_PREEDIT") != "root" && QueryStyle(XIMPreeditCallbacks | XIMStatusNothing);
        // 预编辑回调的客户数据是窗口 XID
        Callbacks.OnPreedit = (kind, client, call) =>
        {
            if (_windowsByHandle.TryGetValue((ulong)(long)client, out var w)) w.OnPreedit(kind, call);
        };
    }

    static readonly byte[] s_xnQueryInputStyle = Z("queryInputStyle");

    /// <summary>输入法服务器是否支持给定的输入风格。</summary>
    bool QueryStyle(long style)
    {
        IntPtr stylesPtr = IntPtr.Zero;
        fixed (byte* name = s_xnQueryInputStyle)
            if (XGetIMValues(_im, name, &stylesPtr, IntPtr.Zero) != IntPtr.Zero || stylesPtr == IntPtr.Zero) return false;
        try
        {
            var styles = (XIMStyles*)stylesPtr;
            int n = Math.Min((int)styles->count_styles, 256);
            for (int i = 0; i < n; i++)
                if ((long)styles->supported_styles[i] == style) return true;
            return false;
        }
        finally
        {
            XFree((void*)stylesPtr);
        }
    }

    static readonly byte[] s_xnInputStyle = Z("inputStyle");
    static readonly byte[] s_xnClientWindow = Z("clientWindow");
    static readonly byte[] s_xnFocusWindow = Z("focusWindow");

    static readonly byte[] s_xnPreeditAttributes = Z("preeditAttributes");
    static readonly byte[] s_xnPreeditStart = Z("preeditStartCallback");
    static readonly byte[] s_xnPreeditDone = Z("preeditDoneCallback");
    static readonly byte[] s_xnPreeditDraw = Z("preeditDrawCallback");
    static readonly byte[] s_xnPreeditCaret = Z("preeditCaretCallback");

    /// <summary>
    /// 为窗口创建输入上下文。服务器支持时用 on-the-spot（XIMPreeditCallbacks：预编辑经回调交给框架绘制，回调结构放在
    /// <paramref name="callbacks"/> 指向的非托管内存中，随窗口释放），否则用 Root 风格（预编辑与状态由输入法自己显示）。
    /// 失败时返回 0，窗口退回 XLookupString。
    /// </summary>
    internal IntPtr CreateInputContext(ulong window, out IntPtr callbacks, out bool onTheSpot)
    {
        callbacks = IntPtr.Zero;
        onTheSpot = false;
        if (_im == IntPtr.Zero) return IntPtr.Zero;
        fixed (byte* style = s_xnInputStyle)
        fixed (byte* client = s_xnClientWindow)
        fixed (byte* focus = s_xnFocusWindow)
        {
            if (_imCallbacks)
            {
                var mem = Marshal.AllocHGlobal(sizeof(XIMCallback) * 4);
                var cb = (XIMCallback*)mem;
                var data = (IntPtr)(long)window;
                cb[0] = new XIMCallback { client_data = data, callback = Callbacks.PreeditStart };
                cb[1] = new XIMCallback { client_data = data, callback = Callbacks.PreeditDone };
                cb[2] = new XIMCallback { client_data = data, callback = Callbacks.PreeditDraw };
                cb[3] = new XIMCallback { client_data = data, callback = Callbacks.PreeditCaret };
                IntPtr ic = IntPtr.Zero;
                fixed (byte* attrs = s_xnPreeditAttributes)
                fixed (byte* start = s_xnPreeditStart)
                fixed (byte* done = s_xnPreeditDone)
                fixed (byte* draw = s_xnPreeditDraw)
                fixed (byte* caret = s_xnPreeditCaret)
                {
                    var list = XVaCreateNestedList4(0, start, (IntPtr)(&cb[0]), done, (IntPtr)(&cb[1]), draw, (IntPtr)(&cb[2]), caret, (IntPtr)(&cb[3]), IntPtr.Zero);
                    if (list != IntPtr.Zero)
                    {
                        ic = XCreateIC4(_im, style, (IntPtr)(XIMPreeditCallbacks | XIMStatusNothing), client, (IntPtr)(long)window,
                            focus, (IntPtr)(long)window, attrs, list, IntPtr.Zero);
                        XFree((void*)list);
                    }
                }
                if (ic != IntPtr.Zero)
                {
                    callbacks = mem;
                    onTheSpot = true;
                    return ic;
                }
                Marshal.FreeHGlobal(mem);
            }
            return XCreateIC(_im, style, (IntPtr)(XIMPreeditNothing | XIMStatusNothing),
                client, (IntPtr)(long)window, focus, (IntPtr)(long)window, IntPtr.Zero);
        }
    }

    // ---------------------------------------------------------------- 光标

    internal ulong GetCursor(CursorShape shape)
    {
        if (_cursors.TryGetValue(shape, out var c)) return c;
        if (shape == CursorShape.None)
        {
            // 1x1 全透明位图光标
            byte zero = 0;
            ulong pixmap = XCreateBitmapFromData(_display, Root, &zero, 1, 1);
            XColor black = default;
            c = XCreatePixmapCursor(_display, pixmap, pixmap, &black, &black, 0, 0);
            XFreePixmap(_display, pixmap);
        }
        else
        {
            uint glyph = shape switch
            {
                CursorShape.IBeam => XC_xterm,
                CursorShape.Hand => XC_hand2,
                CursorShape.Crosshair => XC_crosshair,
                CursorShape.ResizeHorizontal => XC_sb_h_double_arrow,
                CursorShape.ResizeVertical => XC_sb_v_double_arrow,
                CursorShape.ResizeNwse => XC_top_left_corner,
                CursorShape.ResizeNesw => XC_top_right_corner,
                CursorShape.Wait => XC_watch,
                CursorShape.NotAllowed => XC_X_cursor,
                CursorShape.Move => XC_fleur,
                _ => XC_left_ptr,
            };
            c = XCreateFontCursor(_display, glyph);
        }
        _cursors[shape] = c;
        return c;
    }

    // ---------------------------------------------------------------- DPI

    static double ReadScale(IntPtr display, out string source)
    {
        var env = Environment.GetEnvironmentVariable("AWAUI_SCALE");
        if (!string.IsNullOrEmpty(env) && double.TryParse(env, NumberStyles.Float, CultureInfo.InvariantCulture, out var forced) && forced > 0)
        {
            source = "AWAUI_SCALE";
            return forced;
        }
        var rms = (byte*)XResourceManagerString(display);
        if (rms != null)
        {
            double? dpi = ParseXftDpi(ReadLatin1(rms));
            if (dpi is double d && d > 0)
            {
                source = "Xft.dpi=" + d.ToString(CultureInfo.InvariantCulture);
                return d / 96.0;
            }
        }
        source = rms == null ? "default (no RESOURCE_MANAGER)" : "default (no Xft.dpi)";
        return 1.0;
    }

    // ---------------------------------------------------------------- 诊断

    /// <summary>One-shot startup facts for <c>AWAUI_LINUX_LOG</c> (issue: input / scaling / presentation triage on X11 and XWayland).</summary>
    void LogStartupDiagnostics(string displayName)
    {
        if (!LinuxDiagnosticsLog.IsEnabled) return;
        string vendor = "?";
        int release = 0;
        bool xwayland = false;
        try
        {
            var v = (byte*)XServerVendor(_display);
            if (v != null) vendor = ReadLatin1(v);
            release = XVendorRelease(_display);
            int opcode = 0, firstEvent = 0, firstError = 0;
            // Xwayland advertises the "XWAYLAND" extension; the session type is the fallback hint for older servers.
            fixed (byte* p = Z("XWAYLAND"))
                xwayland = XQueryExtension(_display, p, &opcode, &firstEvent, &firstError) != 0;
        }
        catch (EntryPointNotFoundException) { }
        bool waylandSession = string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        string xwaylandText = xwayland ? "yes (XWAYLAND extension)" : waylandSession ? "likely (Wayland session)" : "no";
        var inv = CultureInfo.InvariantCulture;
        LinuxDiagnosticsLog.Write("AwAUI.X11", string.Create(inv,
            $"display='{displayName}' vendor='{vendor}' release={release} xwayland={xwaylandText} {LinuxDiagnosticsLog.DescribeSession()}"));
        LinuxDiagnosticsLog.Write("AwAUI.X11", string.Create(inv,
            $"scale={Scale:0.###} source={ScaleSource} xi2={(Input2Available ? Input2Status : "off: " + Input2Status)}"));
        LinuxDiagnosticsLog.Write("AwAUI.X11", string.Create(inv,
            $"visual depth={Visual.Depth} bpp={Visual.BitsPerPixel} direct={(Visual.DirectFormat?.ToString() ?? "converted")} compositor={(HasCompositor ? "yes" : "no")} shm={(ShmAvailable ? "yes" : "no")} xim={(HasInputMethod ? (_imCallbacks ? "on-the-spot" : "root") : "none")} xkbDetectableRepeat={DetectableAutoRepeat}"));
    }

    /// <summary>在 X 资源字符串（"name:\tvalue" 每行一条）中查找 Xft.dpi。</summary>
    internal static double? ParseXftDpi(string resources)
    {
        foreach (var raw in resources.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("Xft.dpi", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            if (colon < 0 || line.Substring(0, colon).Trim() != "Xft.dpi") continue;
            if (double.TryParse(line.Substring(colon + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dpi))
                return dpi;
        }
        return null;
    }

    internal static string ReadLatin1(byte* s)
    {
        var sb = new StringBuilder();
        for (; *s != 0; s++) sb.Append((char)*s);
        return sb.ToString();
    }

    // ---------------------------------------------------------------- 释放

    /// <summary>关闭所有窗口与 X 连接。之后平台不可再用。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        foreach (var w in WindowSnapshot) w.Close();
        _hotKeys?.Dispose();
        _hotKeys = null;
        _trayProvider?.Dispose();
        _trayProvider = null;
        _storageProvider?.Dispose();
        _notifications?.Dispose();
        _notifications = null;
        _share?.Dispose();
        _share = null;
        foreach (var source in _dragSources.ToArray()) source.Dispose();
        _disposed = true;
        if (_display != IntPtr.Zero)
        {
            foreach (var c in _cursors.Values) XFreeCursor(_display, c);
            _cursors.Clear();
            _clipboard?.Dispose();
            _clipboard = null;
            if (_im != IntPtr.Zero) { XCloseIM(_im); _im = IntPtr.Zero; }
            Visual.Free(_display);
            XCloseDisplay(_display);
            _display = IntPtr.Zero;
        }
        _dispatcher.Dispose();
    }
}

/// <summary>
/// 主线程调度器：队列 + 自唤醒管道。<see cref="Post"/> 可从任意线程调用，向管道写一个字节唤醒 poll；
/// 同一轮内多次投递只写一次。
/// </summary>
internal sealed unsafe class X11Dispatcher : IDispatcher, IDisposable
{
    readonly Queue<Action> _queue = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;
    readonly int _readFd;
    readonly int _writeFd;
    bool _signaled;

    public X11Dispatcher()
    {
        int* fds = stackalloc int[2];
        if (LibC.pipe2(fds, LibC.O_NONBLOCK | LibC.O_CLOEXEC) != 0)
            throw new InvalidOperationException($"pipe2 failed (errno {Marshal.GetLastWin32Error()}).");
        _readFd = fds[0];
        _writeFd = fds[1];
    }

    public int WakeFd => _readFd;

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    public void Post(Action action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        bool wake;
        lock (_queue)
        {
            _queue.Enqueue(action);
            wake = !_signaled;
            _signaled = true;
        }
        if (wake) Wake();
    }

    public bool HasWork { get { lock (_queue) return _queue.Count > 0; } }

    /// <summary>向管道写一个字节；管道已满（EAGAIN）说明循环必然会醒来，忽略即可。</summary>
    public void Wake()
    {
        byte b = 1;
        LibC.write(_writeFd, &b, (UIntPtr)1u);
    }

    /// <summary>读空管道（非阻塞）。</summary>
    public void ClearWake()
    {
        var buffer = stackalloc byte[64];
        while ((long)LibC.read(_readFd, buffer, (UIntPtr)64u) > 0) { }
    }

    /// <summary>执行所有排队的操作（包括执行期间新投递的）。</summary>
    public void Drain()
    {
        while (true)
        {
            Action a;
            lock (_queue)
            {
                if (_queue.Count == 0) { _signaled = false; return; }
                a = _queue.Dequeue();
            }
            a();
        }
    }

    public void Dispose()
    {
        LibC.close(_readFd);
        LibC.close(_writeFd);
    }
}
