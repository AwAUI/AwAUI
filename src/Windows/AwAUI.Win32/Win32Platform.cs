using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// Windows 平台后端：blittable P/Invoke 直接调用 user32 / gdi32（design/04、design/38）。
/// 必须在将要运行消息循环的线程上创建；窗口、调度器、消息循环都绑定到该线程。
/// 同一进程内不同线程可各自创建独立的 <see cref="Win32Platform"/> 实例（每线程一个独立 STA 消息循环与输入队列）。
/// </summary>
public sealed unsafe class Win32Platform : PlatformBackend, IDisposable
{
    /// <summary>私有消息：执行调度器队列。</summary>
    internal const uint WM_AWAUI_DRAIN = WM_APP + 1;
    /// <summary>私有消息：从其他线程请求退出消息循环。</summary>
    internal const uint WM_AWAUI_EXIT = WM_APP + 2;
    /// <summary>私有消息：连续动画的下一帧（等 DWM 合成后请求重绘，见 <see cref="Win32Window.Paint"/>）。</summary>
    internal const uint WM_AWAUI_FRAME = WM_APP + 4;

    const string WindowClassName = "AwAUIWindow";
    const string MessageClassName = "AwAUIMessageWindow";

    static readonly object s_processInitGate = new();
    static volatile bool s_processInitialized;
    static IntPtr s_moduleInstance;
    static ushort s_windowClass;
    static ushort s_messageClass;
    static uint s_taskbarCreatedMessage;

    [ThreadStatic]
    static Win32Platform? t_current;

    readonly Win32Dispatcher _dispatcher;
    readonly Dictionary<IntPtr, Win32Window> _windowsByHandle = new();
    readonly List<Win32Window> _windows = new();
    readonly List<Win32Window> _dueWindows = new();
    IntPtr _messageWindow;
    readonly ushort _messageClass;
    IntPtr _trayWindow;
    IntPtr _frameWaitTimer;
    bool _frameWaitTimerAttempted;
    bool _frameWaitTimerArmed;
    internal readonly IntPtr Instance;
    internal readonly ushort WindowClass;
    internal readonly Stopwatch Clock = Stopwatch.StartNew();
    Win32Window? _creating;
    bool _running;
    volatile bool _exitRequested;
    volatile bool _disposed;
    bool _oleAttempted;
    bool _oleInitialized;
    readonly Win32AppearancePreference _appearance = new();
    readonly Win32ReducedMotionPreference _reducedMotion = new();
    readonly Dictionary<int, Win32TrayIcon> _trayIcons = new();
    readonly uint _taskbarCreatedMessage;
    int _nextTrayId;
    Win32GlobalHotKeyService? _hotKeys;
    Win32DialogService? _dialogs;
    Win32ShareService? _share;

    const uint WM_HOTKEY = 0x0312;

    /// <summary>OLE（STA）是否可用；惰性初始化（拖放首次使用时再加载 ole32/combase），不可用时退化为 null / 拒绝。</summary>
    internal bool OleAvailable => EnsureOleInitialized();

    internal bool EnsureOleInitialized()
    {
        if (_oleAttempted) return _oleInitialized;
        _oleAttempted = true;
        try
        {
            _oleInitialized = Ole32.OleInitialize(IntPtr.Zero) >= 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _oleInitialized = false;
        }
        return _oleInitialized;
    }

    public Win32Platform()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) throw new PlatformNotSupportedException("Win32Platform requires Windows.");
        if (t_current != null) throw new InvalidOperationException("Only one Win32Platform may be created per UI thread.");

        EnsureProcessInitialized();

        Instance = s_moduleInstance;
        WindowClass = s_windowClass;
        _messageClass = s_messageClass;
        _taskbarCreatedMessage = s_taskbarCreatedMessage;

        // 先赋值 t_current，窗口过程才能把本线程消息路由到这里；仅消息窗口在创建期间的消息走 DefWindowProc
        t_current = this;
        _messageWindow = User32.CreateWindowExW(0, (char*)_messageClass, null, 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, Instance, IntPtr.Zero);
        if (_messageWindow == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            t_current = null;
            throw new InvalidOperationException($"CreateWindowExW (message window) failed, error {error}.");
        }
        _dispatcher = new Win32Dispatcher(_messageWindow);
        RefreshPreferences();
    }

    static void EnsureProcessInitialized()
    {
        if (s_processInitialized) return;
        lock (s_processInitGate)
        {
            if (s_processInitialized) return;

            // 必须在创建任何窗口之前设置
            EnableDpiAwareness();

            // UIA 必须在首个窗口、首个 WM_GETOBJECT 以及 OLE/COM 惰性初始化之前完成进程内初始化。
            // AccessKit issue #37：若初始化发生在 WM_GETOBJECT 内，STA 下可能重入 WM_GETOBJECT 并崩溃/漏检 provider。
            if (Win32AccessibilityBridge.IsConfiguredEnabled)
                Win32AccessibilityBridge.EnsureUiaInitialized();

            s_moduleInstance = Kernel32.GetModuleHandleW(null);
            var appIcon = User32.LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION));
            s_windowClass = RegisterClass(s_moduleInstance, WindowClassName, CS_HREDRAW | CS_VREDRAW, User32.LoadCursorW(IntPtr.Zero, new IntPtr(IDC_ARROW)), appIcon);
            s_messageClass = RegisterClass(s_moduleInstance, MessageClassName, 0, IntPtr.Zero, IntPtr.Zero);
            s_taskbarCreatedMessage = RegisterTaskbarCreatedMessage();
            s_processInitialized = true;
        }
    }

    internal IAppearancePreference AppearancePreference => _appearance;
    internal IReducedMotionPreference ReducedMotionPreference => _reducedMotion;

    /// <summary>重新读取外观与辅助功能偏好（<see cref="Const.WM_SETTINGCHANGE"/> / <see cref="Const.WM_THEMECHANGED"/> 后）。只报告变化。</summary>
    internal void RefreshPreferences()
    {
        _appearance.Refresh();
        _reducedMotion.Refresh();
    }

    public override string Name => "Win32";
    public override bool SupportsMultipleUiThreads => true;

    Win32Clipboard? _clipboard;
    Win32Screens? _screens;
    Win32StorageProvider? _storage;
    Win32Launcher? _launcher;
    Win32PlatformSettings? _settings;
    Win32TrayIconProvider? _trayProvider;
    Win32NotificationService? _notifications;

    /// <summary>系统剪贴板（文本、HTML、图片、文件）。</summary>
    public override Clipboard Clipboard => _clipboard ??= new Win32Clipboard(this);

    /// <summary>显示器集合（Per-Monitor V2）。</summary>
    public override Screens Screens => _screens ??= new Win32Screens();

    /// <summary>文件与目录选择器（comdlg32 / shell32）。</summary>
    public override StorageProvider StorageProvider => _storage ??= new Win32StorageProvider(this);

    /// <summary>打开 URI / 文件 / 目录（ShellExecuteW）。</summary>
    public override Launcher Launcher => _launcher ??= new Win32Launcher(this);

    /// <summary>系统通知服务（WinRT Toast，无有效 AUMID 时降级为托盘气泡通知）。</summary>
    public override NotificationService Notifications => _notifications ??= new Win32NotificationService(this);

    Win32SystemFontProvider? _systemFonts;

    public override T? GetService<T>() where T : class
    {
        // 与 macOS / Headless 一致：具体类型（Win32Screens、Win32Clipboard……）也能取到，
        // 调用方不必知道服务属性声明成哪个抽象类型。
        if (this is T self) return self;
        if (typeof(T) == typeof(PlatformSettings))
            return (T)(object)(_settings ??= new Win32PlatformSettings());
        if (typeof(T) == typeof(TrayIconProvider))
            return (T)(object)(_trayProvider ??= new Win32TrayIconProvider(this));
        if (typeof(T) == typeof(NotificationService))
            return Notifications as T;
        if (typeof(T) == typeof(GlobalHotKeyService))
            return (T)(object)(_hotKeys ??= new Win32GlobalHotKeyService(this));
        if (typeof(T) == typeof(DialogService))
            return (T)(object)(_dialogs ??= new Win32DialogService(this));
        if (typeof(T) == typeof(IShareService))
            return (T)(object)(_share ??= new Win32ShareService(this));
        if (typeof(T) == typeof(SystemFontProvider))
            return (T)(object)(_systemFonts ??= new Win32SystemFontProvider());
        // 激活 / 首选项 / 安全存储是进程级单例（design/59，D94–D97）
        if (DesktopServices.GetService<T>(this, static appId => new Win32SecureStorage(appId)) is { } desktop)
            return desktop;
        // 只在类型相关时实例化（含具体类型 Win32Screens……）：不为无关查询创建通知等重量级服务
        if (typeof(T).IsAssignableFrom(typeof(Win32Clipboard))) return Clipboard as T;
        if (typeof(T).IsAssignableFrom(typeof(Win32Screens))) return Screens as T;
        if (typeof(T).IsAssignableFrom(typeof(Win32StorageProvider))) return StorageProvider as T;
        if (typeof(T).IsAssignableFrom(typeof(Win32Launcher))) return Launcher as T;
        return _notifications as T;
    }

    /// <summary>平台设置缓存；尚未创建时为 null（窗口收到系统设置消息时不强行创建）。</summary>
    internal Win32PlatformSettings? SettingsOrNull => _settings;

    /// <summary>托盘图标登记：返回进程内唯一的图标 ID（回调消息的 wParam）。</summary>
    internal int RegisterTrayIcon(Win32TrayIcon icon)
    {
        int id = ++_nextTrayId;
        _trayIcons[id] = icon;
        return id;
    }

    internal void UnregisterTrayIcon(int id) => _trayIcons.Remove(id);

    /// <summary>消息窗口收到托盘回调：按 wParam 找到图标，把 lParam（鼠标消息）转给它。</summary>
    internal void HandleTrayMessage(IntPtr wParam, IntPtr lParam)
    {
        int id = (int)(long)wParam;
        int code = (int)(long)lParam & 0xFFFF;
        if (_trayIcons.TryGetValue(id, out var icon))
            icon.HandleCallback(code);
        else
            BalloonCallback?.Invoke(id, code);
    }

    internal Action<int, int>? BalloonCallback { get; set; }

    internal void HandleTaskbarCreated()
    {
        foreach (var icon in new List<Win32TrayIcon>(_trayIcons.Values))
            icon.ReAddAfterTaskbarRestart();
    }

    static uint RegisterTaskbarCreatedMessage()
    {
        try
        {
            fixed (char* name = "TaskbarCreated")
                return User32.RegisterWindowMessageW(name);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    /// <summary>显示器布局变化（WM_DISPLAYCHANGE / SPI_SETWORKAREA）后刷新。</summary>
    internal void RefreshScreens() => _screens?.Refresh();

    /// <summary>仅消息窗口（剪贴板的所有者窗口）。</summary>
    internal IntPtr MessageWindow => _messageWindow;

    /// <summary>
    /// 托盘图标使用的隐藏顶层窗口（惰性创建）。它是普通顶层窗口而不是 HWND_MESSAGE：
    /// TrackPopupMenu 需要能成为前台的窗口，点击别处时菜单才会关闭。
    /// </summary>
    internal IntPtr TrayWindow
    {
        get
        {
            if (_trayWindow != IntPtr.Zero) return _trayWindow;
            // 创建托盘图标的约定是在 UI 线程；其他线程退回仅消息窗口（图标仍能出现，不抛异常）。
            if (!_dispatcher.CheckAccess()) return _messageWindow;
            _trayWindow = User32.CreateWindowExW(0, (char*)_messageClass, null, 0, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, Instance, IntPtr.Zero);
            return _trayWindow;
        }
    }
    public override IDispatcher Dispatcher => _dispatcher;
    public IReadOnlyList<Win32Window> Windows => _windows;

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (!_dispatcher.CheckAccess()) throw new InvalidOperationException("Windows must be created on the UI thread.");
        var w = new Win32Window(this, options);
        _windows.Add(w);
        return w;
    }

    /// <summary>
    /// 创建窗口的 UI Automation 桥（design/10）。环境变量 <c>AWAUI_WIN32_UIA=0</c> 关闭；
    /// 初始化失败时记录并返回 null，窗口其余功能不受影响。
    /// </summary>
    internal Win32AccessibilityBridge? CreateAccessibilityBridge(Win32Window window)
    {
        if (!Win32AccessibilityBridge.IsEnabled) return null;
        try
        {
            return new Win32AccessibilityBridge(this, window);
        }
        catch (Exception e)
        {
            try { Console.Error.WriteLine("[AwAUI.Win32.UIA] failed to create accessibility bridge: " + e); } catch { }
            return null;
        }
    }

    public override void Run()
    {
        if (!_dispatcher.CheckAccess()) throw new InvalidOperationException("Run must be called on the UI thread.");
        if (_disposed || _exitRequested || (ExitOnLastWindowClose && _windows.Count == 0)) return;
        _running = true;
        EnsureFrameWaitTimer();
        try
        {
            MSG msg;
            while (!_exitRequested)
            {
                // 1. 排空队列消息；对同窗口连续 WM_MOUSEMOVE 合并，并在有帧到期时主动让位出帧，
                // 彻底避免 Win32 队列优先级（WM_MOUSEMOVE > WM_PAINT > WM_TIMER）下高频鼠标移动饿死动画。
                int dispatched = 0;
                bool dispatchedMouseMove = false;
                while (!_exitRequested && User32.PeekMessageW(&msg, IntPtr.Zero, 0, 0, PM_REMOVE) != 0)
                {
                    if (msg.message == WM_QUIT)
                    {
                        _exitRequested = true;
                        break;
                    }
                    if (msg.message == WM_MOUSEMOVE)
                    {
                        MSG next;
                        int coalesced = 0;
                        while (coalesced < Win32FramePacingLogic.MaxMouseMoveCoalesce
                            && User32.PeekMessageW(&next, msg.hwnd, 0, 0, PM_NOREMOVE) != 0
                            && next.message == WM_MOUSEMOVE)
                        {
                            if (User32.PeekMessageW(&msg, msg.hwnd, 0, 0, PM_REMOVE) == 0) break;
                            coalesced++;
                        }
                        dispatchedMouseMove = true;
                    }
                    User32.TranslateMessage(&msg); // 由 WM_KEYDOWN 生成 WM_CHAR
                    User32.DispatchMessageW(&msg);
                    dispatched++;

                    if (Win32FramePacingLogic.ShouldYieldDrainToDueFrame(
                            hasDueFrame: HasDueFrame(Stopwatch.GetTimestamp()),
                            dispatchedMouseMove: dispatchedMouseMove,
                            messagesDispatched: dispatched))
                    {
                        break;
                    }
                }
                if (_exitRequested) break;

                // 2. 立即推送所有已到点的计划帧（直达 Paint()），再回到顶部优先响应新到达的输入/调度器消息。
                if (FlushDueFrames(Stopwatch.GetTimestamp()))
                    continue;

                // 3. 空闲时完全阻塞零 CPU；有连续动画时用高分辨率 WaitableTimer 精确定点唤醒，不改变系统全局时钟粒度。
                long earliestDueTicks = GetEarliestFrameDueTicks();
                if (earliestDueTicks == long.MaxValue)
                {
                    CancelFrameWaitTimer();
                    uint wait = User32.MsgWaitForMultipleObjectsEx(0, null, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                    if (wait == WAIT_FAILED)
                    {
                        if (User32.GetMessageW(&msg, IntPtr.Zero, 0, 0) <= 0) break;
                        User32.TranslateMessage(&msg);
                        User32.DispatchMessageW(&msg);
                    }
                }
                else
                {
                    long nowTicks = Stopwatch.GetTimestamp();
                    if (earliestDueTicks <= nowTicks) continue;

                    uint wait;
                    if (_frameWaitTimer != IntPtr.Zero)
                    {
                        long due100ns = Win32FramePacingLogic.ComputeWaitableTimerDueTime100ns(
                            nowTicks, earliestDueTicks, Stopwatch.Frequency);
                        if (due100ns == 0) continue;
                        if (Kernel32.SetWaitableTimer(_frameWaitTimer, &due100ns, 0, IntPtr.Zero, IntPtr.Zero, 0) != 0)
                        {
                            _frameWaitTimerArmed = true;
                            IntPtr handle = _frameWaitTimer;
                            wait = User32.MsgWaitForMultipleObjectsEx(1, &handle, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                        }
                        else
                        {
                            uint timeoutMs = Win32FramePacingLogic.ComputeFallbackWaitTimeoutMs(
                                nowTicks, earliestDueTicks, Stopwatch.Frequency);
                            wait = User32.MsgWaitForMultipleObjectsEx(0, null, timeoutMs, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                        }
                    }
                    else
                    {
                        uint timeoutMs = Win32FramePacingLogic.ComputeFallbackWaitTimeoutMs(
                            nowTicks, earliestDueTicks, Stopwatch.Frequency);
                        wait = User32.MsgWaitForMultipleObjectsEx(0, null, timeoutMs, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                    }

                    if (wait == WAIT_FAILED)
                    {
                        if (User32.GetMessageW(&msg, IntPtr.Zero, 0, 0) <= 0) break;
                        User32.TranslateMessage(&msg);
                        User32.DispatchMessageW(&msg);
                    }
                }
            }
        }
        finally
        {
            CancelFrameWaitTimer();
            _running = false;
            // 消息循环在 UI 线程上结束：配对此前成功的 OleInitialize（只调用一次）。
            ReleaseOle();
        }
    }

    void EnsureFrameWaitTimer()
    {
        if (_frameWaitTimerAttempted) return;
        _frameWaitTimerAttempted = true;
        try
        {
            // Windows 10 1803+ 高分辨率自动复位定时器（亚毫秒唤醒且不全局拉高 timeBeginPeriod 功耗）
            _frameWaitTimer = Kernel32.CreateWaitableTimerExW(
                IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        }
        catch (EntryPointNotFoundException)
        {
            _frameWaitTimer = IntPtr.Zero;
        }
        if (_frameWaitTimer == IntPtr.Zero)
        {
            _frameWaitTimer = Kernel32.CreateWaitableTimerW(IntPtr.Zero, 0, null);
        }
    }

    void CancelFrameWaitTimer()
    {
        if (!_frameWaitTimerArmed || _frameWaitTimer == IntPtr.Zero) return;
        _frameWaitTimerArmed = false;
        Kernel32.CancelWaitableTimer(_frameWaitTimer);
    }

    bool HasDueFrame(long nowTicks)
    {
        for (int i = 0; i < _windows.Count; i++)
        {
            if (_windows[i].IsFrameDue(nowTicks))
                return true;
        }
        return false;
    }

    long GetEarliestFrameDueTicks()
    {
        long earliest = long.MaxValue;
        for (int i = 0; i < _windows.Count; i++)
        {
            var w = _windows[i];
            if (w.CanPumpScheduledFrame && w.NextFrameDueTicks < earliest)
                earliest = w.NextFrameDueTicks;
        }
        return earliest;
    }

    bool FlushDueFrames(long nowTicks)
    {
        _dueWindows.Clear();
        for (int i = 0; i < _windows.Count; i++)
        {
            var w = _windows[i];
            if (w.IsFrameDue(nowTicks))
                _dueWindows.Add(w);
        }
        if (_dueWindows.Count == 0) return false;
        try
        {
            for (int i = 0; i < _dueWindows.Count; i++)
            {
                var w = _dueWindows[i];
                if (!w.IsClosed) w.FlushDueFrame();
            }
        }
        finally
        {
            _dueWindows.Clear();
        }
        return true;
    }

    /// <summary>在初始化 OLE 的同一线程上配对 <see cref="Ole32.OleUninitialize"/>；初始化未成功时什么也不做。</summary>
    void ReleaseOle()
    {
        if (!_oleInitialized) return;
        _oleInitialized = false;
        try { Ole32.OleUninitialize(); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    public override void Exit()
    {
        if (_disposed) return;
        _exitRequested = true;
        if (!_dispatcher.CheckAccess())
        {
            var hwnd = _messageWindow;
            if (hwnd != IntPtr.Zero) User32.PostMessageW(hwnd, WM_AWAUI_EXIT, IntPtr.Zero, IntPtr.Zero);
            return;
        }
        if (_running) User32.PostQuitMessage(0);
    }

    /// <summary>释放本 UI 线程创建的隐藏消息窗口、托盘窗口与 OLE 状态，允许该线程干净退出（design/38）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _exitRequested = true;
        _dispatcher.Invalidate();
        if (_dispatcher.CheckAccess())
        {
            if (_windows.Count > 0)
            {
                foreach (var win in _windows.ToArray())
                    win.Close();
            }
            _hotKeys?.Dispose();
            _hotKeys = null;
            _notifications?.Dispose();
            _notifications = null;
            _share?.Dispose();
            _share = null;
            if (_trayWindow != IntPtr.Zero)
            {
                User32.DestroyWindow(_trayWindow);
                _trayWindow = IntPtr.Zero;
            }
            if (_messageWindow != IntPtr.Zero)
            {
                User32.DestroyWindow(_messageWindow);
                _messageWindow = IntPtr.Zero;
            }
            if (_frameWaitTimer != IntPtr.Zero)
            {
                Kernel32.CloseHandle(_frameWaitTimer);
                _frameWaitTimer = IntPtr.Zero;
                _frameWaitTimerArmed = false;
            }
            ReleaseOle();
            if (ReferenceEquals(t_current, this)) t_current = null;
        }
    }

    // ---------------------------------------------------------------- 窗口登记

    /// <summary>CreateWindowExW 期间到达的消息（WM_NCCREATE、WM_CREATE……）在句柄登记前就会发生，借此关联到正在创建的窗口。</summary>
    internal void BeginCreate(Win32Window window) => _creating = window;
    internal void EndCreate() => _creating = null;

    internal void Unregister(IntPtr hwnd) => _windowsByHandle.Remove(hwnd);

    internal void OnWindowClosed(Win32Window w)
    {
        _windows.Remove(w);
        if (_windows.Count == 0 && ExitOnLastWindowClose) Exit();
    }

    /// <summary>所有窗口共用的窗口过程（经 <see cref="WndProc"/> 入口进入，异常已在入口处捕获）。</summary>
    internal static IntPtr HandleMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var p = t_current;
        if (p != null)
        {
            if (p._taskbarCreatedMessage != 0 && msg == p._taskbarCreatedMessage
                && (hwnd == p._trayWindow || hwnd == p._messageWindow))
            {
                p.HandleTaskbarCreated();
                return IntPtr.Zero;
            }
            if (hwnd == p._messageWindow)
            {
                if (msg == WM_AWAUI_DRAIN) { p._dispatcher.Drain(); return IntPtr.Zero; }
                if (msg == WM_AWAUI_EXIT) { p._exitRequested = true; if (p._running) User32.PostQuitMessage(0); return IntPtr.Zero; }
                if (msg == WM_AWAUI_TRAY) { p.HandleTrayMessage(wParam, lParam); return IntPtr.Zero; }
                if (msg == WM_HOTKEY) { p._hotKeys?.HandleHotKey((int)wParam); return IntPtr.Zero; }
            }
            else if (p._trayWindow != IntPtr.Zero && hwnd == p._trayWindow)
            {
                if (msg == WM_AWAUI_TRAY) { p.HandleTrayMessage(wParam, lParam); return IntPtr.Zero; }
            }
            else
            {
                if (!p._windowsByHandle.TryGetValue(hwnd, out var window) && p._creating != null)
                {
                    window = p._creating;
                    p._creating = null;
                    window.Attach(hwnd);
                    p._windowsByHandle[hwnd] = window;
                }
                if (window != null) return window.WndProc(msg, wParam, lParam);
            }
        }
        return User32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    static ushort RegisterClass(IntPtr instance, string name, uint style, IntPtr cursor, IntPtr icon)
    {
        fixed (char* pName = name)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                style = style,
                lpfnWndProc = Interop.WndProc.Pointer,
                hInstance = instance,
                hIcon = icon,
                hCursor = cursor,
                lpszClassName = pName,
            };
            ushort atom = User32.RegisterClassExW(&wc);
            if (atom == 0)
                throw new InvalidOperationException($"RegisterClassExW({name}) failed, error {Marshal.GetLastWin32Error()}.");
            return atom;
        }
    }

    // ---------------------------------------------------------------- DPI

    static bool s_noGetDpiForWindow, s_noAdjustForDpi, s_noGetSystemMetricsForDpi, s_noDwmFlush;

    /// <summary>
    /// 按可用性依次尝试：Per-Monitor V2（Win10 1703+）→ Per-Monitor（Win8.1+，shcore）→ System DPI aware（Vista+）。
    /// 若进程已由清单或宿主设置过 DPI 感知，这些调用会失败并保持原设置，属预期行为。
    /// </summary>
    static void EnableDpiAwareness()
    {
        try
        {
            if (User32.SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) != 0) return;
        }
        catch (EntryPointNotFoundException) { }

        try
        {
            Shcore.SetProcessDpiAwareness(PROCESS_PER_MONITOR_DPI_AWARE);
            return; // 返回 E_ACCESSDENIED 表示已设置过，同样不再回退
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }

        try { User32.SetProcessDPIAware(); }
        catch (EntryPointNotFoundException) { }
    }

    internal static uint GetWindowDpi(IntPtr hwnd)
    {
        if (!s_noGetDpiForWindow)
        {
            try
            {
                uint dpi = User32.GetDpiForWindow(hwnd);
                if (dpi != 0) return dpi;
            }
            catch (EntryPointNotFoundException) { s_noGetDpiForWindow = true; }
        }
        // 回退：系统 DPI（Win8.1 的 Per-Monitor 模式随后经 WM_DPICHANGED 校正）
        var dc = User32.GetDC(IntPtr.Zero);
        int sys = dc != IntPtr.Zero ? Gdi32.GetDeviceCaps(dc, LOGPIXELSX) : 0;
        if (dc != IntPtr.Zero) User32.ReleaseDC(IntPtr.Zero, dc);
        return sys > 0 ? (uint)sys : USER_DEFAULT_SCREEN_DPI;
    }

    /// <summary>按给定 DPI 查询系统指标（Windows 10 1607+ 优先 <c>GetSystemMetricsForDpi</c>，否则回退 <c>GetSystemMetrics</c>）。</summary>
    internal static int GetSystemMetricsForDpi(int index, uint dpi)
    {
        if (!s_noGetSystemMetricsForDpi && dpi != 0)
        {
            try
            {
                int value = User32.GetSystemMetricsForDpi(index, dpi);
                if (value > 0) return value;
            }
            catch (EntryPointNotFoundException) { s_noGetSystemMetricsForDpi = true; }
        }
        return User32.GetSystemMetrics(index);
    }

    /// <summary>由客户区矩形计算窗口矩形（含标题栏与边框，按给定 DPI 缩放非客户区）。</summary>
    internal static void AdjustWindowRect(RECT* rect, uint style, uint exStyle, uint dpi)
    {
        if (!s_noAdjustForDpi)
        {
            try
            {
                if (User32.AdjustWindowRectExForDpi(rect, style, 0, exStyle, dpi) != 0) return;
            }
            catch (EntryPointNotFoundException) { s_noAdjustForDpi = true; }
        }
        User32.AdjustWindowRectEx(rect, style, 0, exStyle);
    }

    /// <summary>等待 DWM 下一次合成（近似垂直同步），用于给连续动画定速。不可用时立即返回。</summary>
    internal static void WaitForVBlank()
    {
        if (s_noDwmFlush) return;
        try
        {
            if (Dwmapi.DwmFlush() < 0) s_noDwmFlush = true; // 例如合成被禁用（Win7 Basic）
        }
        catch (DllNotFoundException) { s_noDwmFlush = true; }
        catch (EntryPointNotFoundException) { s_noDwmFlush = true; }
    }
}

/// <summary>
/// 主线程调度器：操作进入加锁队列，通过向仅消息窗口投递私有消息唤醒消息循环执行。
/// 每次只执行投递时已在队列中的操作，执行期间新投递的操作留到下一条消息，避免饿死输入与绘制。
/// </summary>
internal sealed class Win32Dispatcher : IDispatcher
{
    readonly IntPtr _hwnd;
    readonly Queue<Action> _queue = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;
    bool _scheduled;
    volatile bool _invalidated;

    public Win32Dispatcher(IntPtr messageWindow) => _hwnd = messageWindow;

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;

    internal void Invalidate()
    {
        lock (_queue)
        {
            _invalidated = true;
            _queue.Clear();
            _scheduled = false;
        }
    }

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        if (_invalidated) return;
        bool schedule;
        lock (_queue)
        {
            if (_invalidated) return;
            _queue.Enqueue(action);
            schedule = !_scheduled;
            _scheduled = true;
        }
        if (schedule && User32.PostMessageW(_hwnd, Win32Platform.WM_AWAUI_DRAIN, IntPtr.Zero, IntPtr.Zero) == 0)
        {
            // 投递失败（消息队列已满）：允许下一次 Post 重试
            lock (_queue) _scheduled = false;
        }
    }

    public void Drain()
    {
        int count;
        lock (_queue)
        {
            if (_invalidated) return;
            count = _queue.Count;
        }
        try
        {
            for (int i = 0; i < count; i++)
            {
                Action a;
                lock (_queue)
                {
                    if (_invalidated || _queue.Count == 0) return;
                    a = _queue.Dequeue();
                }
                a();
            }
        }
        finally
        {
            // 即使某个操作抛出异常，也要保证剩余操作会被再次调度
            bool repost;
            lock (_queue)
            {
                repost = !_invalidated && _queue.Count > 0;
                _scheduled = repost;
            }
            if (repost && User32.PostMessageW(_hwnd, Win32Platform.WM_AWAUI_DRAIN, IntPtr.Zero, IntPtr.Zero) == 0)
                lock (_queue) _scheduled = false;
        }
    }
}
