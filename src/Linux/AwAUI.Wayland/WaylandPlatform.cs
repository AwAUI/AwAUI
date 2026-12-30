using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Linux.Shared;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Threading;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

/// <summary>
/// Linux Wayland platform backend: pure C# P/Invoke over <c>libwayland-client.so.0</c>,
/// <c>libwayland-egl.so.1</c>, and <c>libxkbcommon.so.0</c>, with <c>wl_shm</c> software fallback.
/// </summary>
public sealed unsafe class WaylandPlatform : PlatformBackend, IDisposable
{
    readonly WaylandDispatcher _dispatcher;
    readonly List<WaylandWindow> _windows = new();
    readonly Queue<WaylandWindow> _readyFrames = new();
    readonly Dictionary<IntPtr, WaylandWindow> _windowsBySurface = new();
    readonly Dictionary<uint, WaylandOutputState> _outputs = new();
    readonly WaylandScreens _screens;
    readonly WaylandSettingsPreference _preferences;
    readonly WaylandXkbState _xkb = new();
    readonly WaylandAxisTracker _axisTracker = new();
    readonly WaylandGestureTracker _gestureTracker = new();
    readonly WaylandKeyRepeat _keyRepeat = new();
    readonly Dictionary<int, WaylandWindow> _touches = new();
    readonly Dictionary<int, Point> _touchPositions = new();
    readonly GCHandle _selfHandle;
    readonly int _threadId = Environment.CurrentManagedThreadId;

    IntPtr _display;
    IntPtr _registry;
    IntPtr _compositor;
    IntPtr _subcompositor;
    uint _dmaBufName;
    IntPtr _dmaBuf;
    IntPtr* _dmaBufListener;
    HashSet<(uint Format, ulong Modifier)>? _dmaBufFormats;
    IntPtr _shm;
    IntPtr _xdgWmBase;
    IntPtr _seat;
    IntPtr _pointer;
    IntPtr _keyboard;
    IntPtr _touch;
    IntPtr _dataDeviceManager;
    IntPtr _dataDevice;
    IntPtr _decorationManager;
    IntPtr _xdgOutputManager;
    IntPtr _layerShell;
    uint _layerShellName;
    uint _xdgOutputManagerName;
    IntPtr _fractionalScaleManager;
    IntPtr _viewporter;
    IntPtr _textInputManager;
    IntPtr _cursorShapeManager;
    IntPtr _cursorShapeDevice;
    uint _pointerEnterSerial;
    uint _exporterName;
    IntPtr _exporter;
    IntPtr _xdgActivation;
    IntPtr _extBackgroundEffectManager;
    uint _extBackgroundEffectCaps;
    uint _extBackgroundEffectName;
    uint _kdeBlurManagerName;
    bool _blurRefreshPending;
    IntPtr _kdeBlurManager;
    IntPtr _toplevelIconManager;
    IntPtr _pointerGestures;
    uint _pointerGesturesVersion;
    IntPtr _swipeGesture;
    IntPtr _pinchGesture;
    IntPtr _holdGesture;

    IntPtr* _registryListener;
    IntPtr* _xdgWmBaseListener;
    IntPtr* _extBackgroundEffectListener;
    IntPtr* _seatListener;
    IntPtr* _pointerListener;
    IntPtr* _swipeGestureListener;
    IntPtr* _pinchGestureListener;
    IntPtr* _holdGestureListener;
    IntPtr* _keyboardListener;
    IntPtr* _touchListener;
    IntPtr* _dataDeviceListener;

    WaylandClipboard? _clipboard;
    WaylandDragDropManager? _dragDrop;
    WaylandDragSource? _activeDragSource;
    LinuxSniTrayIconProvider? _trayProvider;
    LinuxStorageProvider? _storageProvider;
    LinuxDBusNotificationService? _notifications;
    WaylandWindow? _pointerFocus;
    WaylandWindow? _gestureFocus;
    WaylandWindow? _keyboardFocus;
    Point _pointerPos;
    WaylandPointerGrab _pointerGrab;
    PointerButtons _pointerButtons;
    uint _lastPointerPressSerial;
    uint _lastInputSerial;

    volatile bool _exit;
    bool _running;
    bool _disposed;

    /// <summary>Returns true if the current process environment looks configured for Wayland.</summary>
    public static bool IsEnvironmentConfigured()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return false;
        if (IntPtr.Size != 8) return false;
        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    }

    /// <summary>
    /// Returns true if running on 64-bit Linux with <c>WAYLAND_DISPLAY</c> set and
    /// <c>libwayland-client.so.0</c> loadable. Does not open a compositor connection.
    /// </summary>
    public static bool IsAvailable() =>
        IsEnvironmentConfigured() && CanLoadLibrary(WaylandClientLib);

    /// <summary>
    /// Connects to the Wayland compositor specified by <c>WAYLAND_DISPLAY</c>.
    /// Throws <see cref="PlatformNotSupportedException"/> if not on 64-bit Linux,
    /// <c>WAYLAND_DISPLAY</c> is unset, <c>libwayland-client.so.0</c> is missing, or required globals are absent.
    /// </summary>
    public WaylandPlatform()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            throw new PlatformNotSupportedException("WaylandPlatform requires Linux.");
        if (IntPtr.Size != 8)
            throw new PlatformNotSupportedException("WaylandPlatform supports 64-bit processes only.");
        string? displayName = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        if (string.IsNullOrEmpty(displayName))
            throw new PlatformNotSupportedException("WaylandPlatform: WAYLAND_DISPLAY is not set.");

        try
        {
            _display = wl_display_connect(null);
        }
        catch (DllNotFoundException e)
        {
            throw new PlatformNotSupportedException("WaylandPlatform: libwayland-client.so.0 could not be loaded.", e);
        }
        catch (EntryPointNotFoundException e)
        {
            throw new PlatformNotSupportedException("WaylandPlatform: libwayland-client.so.0 is missing required entry points.", e);
        }

        if (_display == IntPtr.Zero)
            throw new PlatformNotSupportedException($"WaylandPlatform: cannot connect to Wayland display '{displayName}'.");

        _selfHandle = GCHandle.Alloc(this);
        _screens = new WaylandScreens();
        _preferences = new WaylandSettingsPreference();
        _dragDrop = new WaylandDragDropManager(this);

        try
        {
            _registry = MarshalConstructor(_display, WL_DISPLAY_GET_REGISTRY, WlProtocols.WlRegistry, 1);
            if (_registry == IntPtr.Zero)
                throw new PlatformNotSupportedException("WaylandPlatform: wl_display_get_registry failed.");

            _registryListener = AllocTable(2, RegistryGlobalEntry, RegistryGlobalRemoveEntry);
            wl_proxy_add_listener(_registry, _registryListener, GCHandle.ToIntPtr(_selfHandle));

            wl_display_roundtrip(_display);

            if (_compositor == IntPtr.Zero || _shm == IntPtr.Zero || _xdgWmBase == IntPtr.Zero)
                throw new PlatformNotSupportedException(
                    "WaylandPlatform: compositor is missing required globals (wl_compositor, wl_shm, or xdg_wm_base).");

            if (_dataDeviceManager != IntPtr.Zero && _seat != IntPtr.Zero)
            {
                _dataDevice = MarshalConstructor(_dataDeviceManager, WL_DATA_DEVICE_MANAGER_GET_DATA_DEVICE,
                    WlProtocols.WlDataDevice, wl_proxy_get_version(_dataDeviceManager),
                    default, WlArgument.FromPointer(_seat));
                if (_dataDevice != IntPtr.Zero)
                {
                    _dataDeviceListener = AllocTable(6,
                        DataDeviceOfferEntry, DataDeviceEnterEntry, DataDeviceLeaveEntry,
                        DataDeviceMotionEntry, DataDeviceDropEntry, DataDeviceSelectionEntry);
                    wl_proxy_add_listener(_dataDevice, _dataDeviceListener, GCHandle.ToIntPtr(_selfHandle));
                }
            }

            wl_display_roundtrip(_display);
            _dispatcher = new WaylandDispatcher();
            AttachPortalSettings();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// 读取 xdg-desktop-portal Settings。首次连接（portal 可能正被 D-Bus 激活）最多等 300ms 以免首帧闪烁浅色主题，
    /// 超时则在后台完成后再切换。
    /// </summary>
    void AttachPortalSettings()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("AWAUI_NO_PORTAL"), "1", StringComparison.Ordinal)) return;
        var dispatcher = _dispatcher;
        var pending = Task.Run(LinuxPortalSettings.TryCreate);
        void Attach(LinuxPortalSettings? portal)
        {
            if (_disposed) { portal?.Dispose(); return; }
            _preferences.AttachPortal(portal, action => dispatcher.Post(action));
        }
        if (pending.Wait(300)) Attach(pending.Result);
        else pending.ContinueWith(t => dispatcher.Post(() =>
        {
            Attach(t.Status == TaskStatus.RanToCompletion ? t.Result : null);
            _preferences.NotifyAttachedLate();
        }), TaskScheduler.Default);
    }

    public override string Name => "Wayland";
    public override IDispatcher Dispatcher => _dispatcher;
    public override Screens Screens => _screens;
    public override Clipboard Clipboard => _clipboard ??= new WaylandClipboard(this);

    LinuxLauncher? _launcher;

    /// <summary>xdg-open，缺失时退回 xdg-desktop-portal OpenURI；在文件管理器中显示经 FileManager1。</summary>
    public override Launcher Launcher => _launcher ??= new LinuxLauncher();
    public override StorageProvider StorageProvider => _storageProvider ??= new LinuxStorageProvider();
    public override NotificationService Notifications => _notifications ??= new LinuxDBusNotificationService(_dispatcher);

    internal IntPtr Display => _display;
    internal IntPtr Compositor => _compositor;
    internal IntPtr Subcompositor => _subcompositor;
    internal IntPtr Shm => _shm;
    internal IntPtr XdgWmBase => _xdgWmBase;
    internal IntPtr Seat => _seat;
    internal IntPtr DataDeviceManager => _dataDeviceManager;
    internal IntPtr DataDevice => _dataDevice;
    /// <summary>当前 Wayland 合成器是否通告了 <c>zxdg_decoration_manager_v1</c>（服务端标题栏装饰）。</summary>
    public bool SupportsServerSideDecorations => _decorationManager != IntPtr.Zero;

    /// <summary>当前合成器是否提供可选的桌面分层窗口协议。</summary>
    public bool SupportsLayerShell => _layerShell != IntPtr.Zero;
    internal IntPtr LayerShell => _layerShell;

    internal WaylandOutputState? FindOutput(string? name)
    {
        if (name is null) return null;
        foreach (var output in _outputs.Values)
            if (output.Name == name) return output;
        return null;
    }

    internal WaylandOutputState? FindOutput(IntPtr proxy)
    {
        foreach (var output in _outputs.Values)
            if (output.Handle == proxy) return output;
        return null;
    }

    internal IntPtr DecorationManager => _decorationManager;
    internal IntPtr FractionalScaleManager => _fractionalScaleManager;
    internal IntPtr Viewporter => _viewporter;
    internal IntPtr TextInputManager => _textInputManager;
    internal IntPtr XdgActivation => _xdgActivation;
    internal IntPtr ExtBackgroundEffectManager => _extBackgroundEffectManager;
    internal bool SupportsExtBackgroundBlur =>
        _extBackgroundEffectManager != IntPtr.Zero
        && (_extBackgroundEffectCaps & WaylandWindowChromeLogic.ExtBackgroundEffectCapabilityBlur) != 0;
    internal IntPtr KdeBlurManager => _kdeBlurManager;
    internal bool SupportsBackgroundBlur => SupportsExtBackgroundBlur || _kdeBlurManager != IntPtr.Zero;
    internal IntPtr ToplevelIconManager => _toplevelIconManager;
    internal IntPtr ActiveSurface => (_keyboardFocus ?? _pointerFocus)?.WlSurface ?? IntPtr.Zero;
    internal uint LastPointerPressSerial => _lastPointerPressSerial;
    internal uint LastInputSerial => _lastInputSerial;
    internal KeyModifiers CurrentModifiers => _xkb.Modifiers;
    internal DataTransfer? ActiveDragData => _activeDragSource?.ActiveDragData;

    internal WaylandWindow? FindWindowBySurface(IntPtr surface) =>
        surface != IntPtr.Zero && _windowsBySurface.TryGetValue(surface, out var win) ? win : null;

    internal void SetActiveDragSource(WaylandDragSource source) => _activeDragSource = source;

    internal void ClearActiveDragSource(WaylandDragSource source)
    {
        if (ReferenceEquals(_activeDragSource, source)) _activeDragSource = null;
    }

    GlobalHotKeyService? _hotKeys;
    LinuxDialogService? _dialogs;
    LinuxShareService? _share;

    /// <summary>分享 portal 的父窗口：键盘焦点窗口，否则活动或第一个可见窗口（在平台线程上调用，经 xdg-foreign 导出）。</summary>
    ILinuxFileChooserParent? FindShareParent() =>
        _keyboardFocus is { IsVisible: true } focused ? focused : LinuxPortalParent.PickWindow(_windows);

    FontconfigSystemFontProvider? _systemFonts;

    public override T? GetService<T>() where T : class
    {
        if (this is T self) return self;
        if (_preferences is T pref) return pref;
        if (_trayProvider is T tray) return tray;
        if (typeof(T) == typeof(TrayIconProvider))
        {
            _trayProvider ??= new LinuxSniTrayIconProvider(Dispatcher);
            return (T)(object)_trayProvider;
        }
        if (typeof(T) == typeof(StorageProvider))
            return StorageProvider as T;
        if (typeof(T) == typeof(SystemFontProvider))
            return (T)(object)(_systemFonts ??= new FontconfigSystemFontProvider());
        if (typeof(T) == typeof(NotificationService))
            return Notifications as T;
        // Wayland 不开放传统全局键盘抓取：经 xdg-desktop-portal GlobalShortcuts 申请（design/59 D95）
        if (typeof(T) == typeof(GlobalHotKeyService))
            return (T)(object)(_hotKeys ??= new LinuxPortalGlobalHotKeyService(_dispatcher));
        if (typeof(T) == typeof(DialogService))
            return (T)(object)(_dialogs ??= new LinuxDialogService());
        // 分享映射为撰写邮件：Email portal，回退 xdg-email
        if (typeof(T) == typeof(IShareService))
        {
            if (_disposed) return null;
            return (T)(object)(_share ??= new LinuxShareService(_dispatcher, FindShareParent));
        }
        // 激活 / 首选项 / 安全存储是进程级单例；Linux 安全存储默认为 0600 用户隔离文件（design/59，D94–D97）
        if (DesktopServices.GetService<T>(this) is { } desktop)
            return desktop;
        // 只在类型相关时实例化：无关的查询不应绑定数据设备或连接 D-Bus
        if (typeof(T).IsAssignableFrom(typeof(WaylandClipboard))) return Clipboard as T;
        if (typeof(T).IsAssignableFrom(typeof(WaylandScreens))) return Screens as T;
        if (typeof(T).IsAssignableFrom(typeof(LinuxLauncher))) return Launcher as T;
        if (typeof(T).IsAssignableFrom(typeof(LinuxDBusNotificationService))) return Notifications as T;
        return null;
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WaylandPlatform));
        _dispatcher.VerifyAccess();
        var window = new WaylandWindow(this, options);
        _windows.Add(window);
        AttachSurface(window);
        return window;
    }

    internal void DetachSurface(WaylandWindow window)
    {
        if (_pointerFocus == window) ClearPointerFocus();
        if (_gestureFocus == window) _gestureFocus = null;
        if (_keyboardFocus == window)
        {
            _keyboardFocus = null;
            _keyRepeat.Cancel();
        }
        if (_touches.Count > 0)
        {
            var staleTouches = new List<int>();
            foreach (var pair in _touches)
                if (ReferenceEquals(pair.Value, window)) staleTouches.Add(pair.Key);
            foreach (int id in staleTouches)
            {
                _touches.Remove(id);
                _touchPositions.Remove(id);
            }
        }
        _dragDrop?.OnWindowClosed(window);
        _windowsBySurface.Remove(window.WlSurface);
    }

    internal void AttachSurface(WaylandWindow window) => _windowsBySurface.Add(window.WlSurface, window);

    internal void OnWindowClosed(WaylandWindow window)
    {
        DetachSurface(window);
        _windows.Remove(window);
        if (_windows.Count == 0 && ExitOnLastWindowClose) Exit();
    }

    // 在 dispatch_pending 返回后才进入绘制，避免从非托管回调重入 EGL / Vulkan 的事件队列。
    internal void QueueFrame(WaylandWindow window) => _readyFrames.Enqueue(window);

    WaylandGlibPoll? _glib;

    // WebKit 的异步响应和子进程回收可能晚于最后一个视图销毁，保留到本次平台循环结束。
    internal void EnableGlibDispatch() => _glib ??= new WaylandGlibPoll();

    public override void Run()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WaylandPlatform));
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("WaylandPlatform.Run must be called on the thread that created the platform.");
        if (_running) throw new InvalidOperationException("WaylandPlatform.Run is already running.");

        _running = true;
        _exit = false;
        int displayFd = wl_display_get_fd(_display);
        var fds = stackalloc PollFd[2];

        try
        {
            while (!_exit)
            {
                _dispatcher.Drain();
                while (!_exit && _readyFrames.TryDequeue(out var readyWindow))
                    readyWindow.DispatchFrame();
                if (_exit) break;

                using var glib = _glib?.Prepare();
                foreach (var window in _windows) window.FlushPendingState();
                if (wl_display_prepare_read(_display) != 0)
                {
                    if (wl_display_dispatch_pending(_display) < 0) break;
                    continue;
                }

                short events = POLLIN;
                if (wl_display_flush(_display) < 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error != EAGAIN)
                    {
                        wl_display_cancel_read(_display);
                        if (error == EINTR) continue;
                        break;
                    }
                    events |= POLLOUT;
                }
                fds[0] = new PollFd { fd = displayFd, events = events, revents = 0 };
                fds[1] = new PollFd { fd = _dispatcher.WakeFd, events = POLLIN, revents = 0 };

                int timeout = _dispatcher.HasWork ? 0 : RepeatPollTimeoutMilliseconds();
                // 仅在其他线程暂时占有 GLib 上下文时限时重试，避免无限等待未注册的 GLib fd。
                if (_glib is not null && glib is null && (timeout < 0 || timeout > 10)) timeout = 10;
                int now = Environment.TickCount;
                foreach (var window in _windows) timeout = window.PollInitialFrame(now, timeout);
                int ready = glib is null ? poll(fds, 2, timeout) : glib.Wait(fds, timeout);
                if (ready < 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    wl_display_cancel_read(_display);
                    if (error == EINTR) continue;
                    break;
                }

                if (ready > 0 && (fds[0].revents & POLLIN) != 0)
                {
                    if (wl_display_read_events(_display) < 0)
                    {
                        _exit = true;
                        break;
                    }
                    if (wl_display_dispatch_pending(_display) < 0)
                    {
                        _exit = true;
                        break;
                    }
                }
                else
                {
                    wl_display_cancel_read(_display);
                }

                if (ready > 0 && (fds[1].revents & POLLIN) != 0)
                    _dispatcher.ClearWake();

                if (ready > 0 && ((fds[0].revents & (POLLERR | POLLHUP | POLLNVAL)) != 0))
                {
                    _exit = true;
                    break;
                }

                // 不能在 prepare_read 和 read_events/cancel_read 之间调用应用回调。
                glib?.Dispatch();
                ProcessKeyRepeat();
            }
        }
        finally
        {
            _running = false;
        }
    }

    public override void Exit()
    {
        _exit = true;
        _dispatcher?.Wake();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _exit = true;

        foreach (var w in _windows.ToArray()) w.Close();
        _trayProvider?.Dispose();
        _trayProvider = null;
        _preferences?.Dispose();
        _hotKeys?.Dispose();
        _hotKeys = null;
        _storageProvider?.Dispose();
        _notifications?.Dispose();
        _notifications = null;
        _share?.Dispose();
        _share = null;
        _dragDrop?.Dispose();
        _dragDrop = null;
        _clipboard?.Dispose();
        _xkb.Dispose();

        foreach (var o in _outputs.Values) o.Dispose();
        _outputs.Clear();

        ReleasePointerGestures();
        if (_pointerGestures != IntPtr.Zero)
        {
            if (_pointerGesturesVersion >= 2) MarshalDestroy(_pointerGestures, ZWP_POINTER_GESTURES_V1_RELEASE);
            else wl_proxy_destroy(_pointerGestures);
            _pointerGestures = IntPtr.Zero;
            _pointerGesturesVersion = 0;
        }
        ReleaseCursorShapeDevice();
        if (_cursorShapeManager != IntPtr.Zero) { MarshalDestroy(_cursorShapeManager, WP_CURSOR_SHAPE_MANAGER_V1_DESTROY); _cursorShapeManager = IntPtr.Zero; }
        if (_pointer != IntPtr.Zero) { MarshalDestroy(_pointer, WL_POINTER_RELEASE); _pointer = IntPtr.Zero; }
        if (_keyboard != IntPtr.Zero) { MarshalDestroy(_keyboard, WL_KEYBOARD_RELEASE); _keyboard = IntPtr.Zero; }
        if (_touch != IntPtr.Zero) { MarshalDestroy(_touch, WL_TOUCH_RELEASE); _touch = IntPtr.Zero; }
        if (_dataDevice != IntPtr.Zero) { wl_proxy_destroy(_dataDevice); _dataDevice = IntPtr.Zero; }
        if (_dataDeviceManager != IntPtr.Zero) { wl_proxy_destroy(_dataDeviceManager); _dataDeviceManager = IntPtr.Zero; }
        if (_seat != IntPtr.Zero) { wl_proxy_destroy(_seat); _seat = IntPtr.Zero; }
        ReleaseLayerShell();
        ReleaseDmaBuf();
        if (_xdgOutputManager != IntPtr.Zero) MarshalDestroy(_xdgOutputManager, ZXDG_OUTPUT_MANAGER_V1_DESTROY);
        if (_decorationManager != IntPtr.Zero) { MarshalDestroy(_decorationManager, ZXDG_DECORATION_MANAGER_V1_DESTROY); _decorationManager = IntPtr.Zero; }
        if (_fractionalScaleManager != IntPtr.Zero) { MarshalDestroy(_fractionalScaleManager, WP_FRACTIONAL_SCALE_MANAGER_V1_DESTROY); _fractionalScaleManager = IntPtr.Zero; }
        if (_viewporter != IntPtr.Zero) { MarshalDestroy(_viewporter, WP_VIEWPORTER_DESTROY); _viewporter = IntPtr.Zero; }
        if (_textInputManager != IntPtr.Zero) { MarshalDestroy(_textInputManager, ZWP_TEXT_INPUT_MANAGER_V3_DESTROY); _textInputManager = IntPtr.Zero; }
        ReleaseExporter();
        if (_xdgActivation != IntPtr.Zero) { MarshalDestroy(_xdgActivation, XDG_ACTIVATION_V1_DESTROY); _xdgActivation = IntPtr.Zero; }
        if (_extBackgroundEffectManager != IntPtr.Zero) { MarshalDestroy(_extBackgroundEffectManager, EXT_BACKGROUND_EFFECT_MANAGER_V1_DESTROY); _extBackgroundEffectManager = IntPtr.Zero; }
        if (_kdeBlurManager != IntPtr.Zero) { wl_proxy_destroy(_kdeBlurManager); _kdeBlurManager = IntPtr.Zero; }
        if (_toplevelIconManager != IntPtr.Zero) { MarshalDestroy(_toplevelIconManager, XDG_TOPLEVEL_ICON_MANAGER_V1_DESTROY); _toplevelIconManager = IntPtr.Zero; }
        if (_xdgWmBase != IntPtr.Zero) { MarshalDestroy(_xdgWmBase, XDG_WM_BASE_DESTROY); _xdgWmBase = IntPtr.Zero; }
        if (_shm != IntPtr.Zero) { wl_proxy_destroy(_shm); _shm = IntPtr.Zero; }
        if (_subcompositor != IntPtr.Zero) { MarshalDestroy(_subcompositor, WL_SUBCOMPOSITOR_DESTROY); _subcompositor = IntPtr.Zero; }
        if (_compositor != IntPtr.Zero) { wl_proxy_destroy(_compositor); _compositor = IntPtr.Zero; }
        if (_registry != IntPtr.Zero) { wl_proxy_destroy(_registry); _registry = IntPtr.Zero; }

        FreeTable(ref _registryListener);
        FreeTable(ref _xdgWmBaseListener);
        FreeTable(ref _extBackgroundEffectListener);
        FreeTable(ref _seatListener);
        FreeTable(ref _pointerListener);
        FreeTable(ref _swipeGestureListener);
        FreeTable(ref _pinchGestureListener);
        FreeTable(ref _holdGestureListener);
        FreeTable(ref _keyboardListener);
        FreeTable(ref _touchListener);
        FreeTable(ref _dataDeviceListener);

        if (_display != IntPtr.Zero)
        {
            wl_display_disconnect(_display);
            _display = IntPtr.Zero;
        }
        _dispatcher?.Dispose();
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }

    // ---------------------------------------------------------------- Registry & Globals

    internal IntPtr ExportToplevel(IntPtr surface)
    {
        if (_exporterName == 0) return IntPtr.Zero;
        if (_exporter == IntPtr.Zero) _exporter = RegistryBind(_registry, _exporterName, WlProtocols.ZxdgExporterV2, 1u);
        return _exporter == IntPtr.Zero ? IntPtr.Zero : MarshalConstructor(_exporter, ZXDG_EXPORTER_V2_EXPORT_TOPLEVEL,
            WlProtocols.ZxdgExportedV2, 1u, default, WlArgument.FromPointer(surface));
    }

    void ReleaseExporter()
    {
        if (_exporter != IntPtr.Zero) MarshalDestroy(_exporter, ZXDG_EXPORTER_V2_DESTROY);
        _exporter = IntPtr.Zero;
        _exporterName = 0;
    }

    void OnRegistryGlobal(uint name, byte* ifacePtr, uint version)
    {
        string? iface = PtrToStringUtf8(ifacePtr);
        if (iface is null) return;

        switch (iface)
        {
            case "wl_compositor":
                _compositor = RegistryBind(_registry, name, WlProtocols.WlCompositor, Math.Min(version, 6u));
                break;
            case "wl_subcompositor":
                _subcompositor = RegistryBind(_registry, name, WlProtocols.WlSubcompositor, Math.Min(version, 1u));
                break;
            case "wl_shm":
                _shm = RegistryBind(_registry, name, WlProtocols.WlShm, Math.Min(version, 1u));
                break;
            case "zwp_linux_dmabuf_v1":
                if (version >= 3) _dmaBufName = name;
                break;
            case "xdg_wm_base":
                _xdgWmBase = RegistryBind(_registry, name, WlProtocols.XdgWmBase, Math.Min(version, 5u));
                if (_xdgWmBaseListener == null) _xdgWmBaseListener = AllocTable(1, XdgWmBasePingEntry);
                wl_proxy_add_listener(_xdgWmBase, _xdgWmBaseListener, GCHandle.ToIntPtr(_selfHandle));
                break;
            case "wl_seat":
                if (_seat == IntPtr.Zero)
                {
                    _seat = RegistryBind(_registry, name, WlProtocols.WlSeat, Math.Min(version, 7u));
                    if (_seatListener == null) _seatListener = AllocTable(2, SeatCapabilitiesEntry, SeatNameEntry);
                    wl_proxy_add_listener(_seat, _seatListener, GCHandle.ToIntPtr(_selfHandle));
                }
                break;
            case "wl_output":
                IntPtr outputProxy = RegistryBind(_registry, name, WlProtocols.WlOutput, Math.Min(version, 4u));
                if (outputProxy != IntPtr.Zero)
                {
                    var output = new WaylandOutputState(name, outputProxy, _screens);
                    _outputs[name] = output;
                    if (_xdgOutputManager != IntPtr.Zero) output.BindLogicalOutput(_xdgOutputManager);
                }
                break;
            case "wl_data_device_manager":
                _dataDeviceManager = RegistryBind(_registry, name, WlProtocols.WlDataDeviceManager, Math.Min(version, 3u));
                break;
            case "zwlr_layer_shell_v1":
                _layerShell = RegistryBind(_registry, name, WlProtocols.ZwlrLayerShellV1, Math.Min(version, 4u));
                _layerShellName = name;
                break;
            case "zxdg_output_manager_v1":
                _xdgOutputManager = RegistryBind(_registry, name, WlProtocols.ZxdgOutputManagerV1, Math.Min(version, 3u));
                _xdgOutputManagerName = name;
                if (_xdgOutputManager != IntPtr.Zero)
                    foreach (var existing in _outputs.Values) existing.BindLogicalOutput(_xdgOutputManager);
                break;
            case "zxdg_decoration_manager_v1":
                _decorationManager = RegistryBind(_registry, name, WlProtocols.ZxdgDecorationManagerV1, 1u);
                break;
            case "wp_fractional_scale_manager_v1":
                _fractionalScaleManager = RegistryBind(_registry, name, WlProtocols.WpFractionalScaleManagerV1, 1u);
                break;
            case "wp_viewporter":
                _viewporter = RegistryBind(_registry, name, WlProtocols.WpViewporter, 1u);
                break;
            case "zwp_text_input_manager_v3":
                _textInputManager = RegistryBind(_registry, name, WlProtocols.ZwpTextInputManagerV3, 1u);
                break;
            case "wp_cursor_shape_manager_v1":
                _cursorShapeManager = RegistryBind(_registry, name, WlProtocols.WpCursorShapeManagerV1, 1u);
                break;
            case "zxdg_exporter_v2":
                _exporterName = name;
                break;
            case "xdg_activation_v1":
                _xdgActivation = RegistryBind(_registry, name, WlProtocols.XdgActivationV1, 1u);
                break;
            case "ext_background_effect_manager_v1":
                _extBackgroundEffectName = name;
                _extBackgroundEffectManager = RegistryBind(_registry, name, WlProtocols.ExtBackgroundEffectManagerV1, 1u);
                if (_extBackgroundEffectManager != IntPtr.Zero)
                {
                    if (_extBackgroundEffectListener == null)
                        _extBackgroundEffectListener = AllocTable(1, ExtBackgroundEffectCapsEntry);
                    wl_proxy_add_listener(_extBackgroundEffectManager, _extBackgroundEffectListener, GCHandle.ToIntPtr(_selfHandle));
                }
                break;
            case "org_kde_kwin_blur_manager":
                _kdeBlurManagerName = name;
                _kdeBlurManager = RegistryBind(_registry, name, WlProtocols.OrgKdeKwinBlurManager, 1u);
                QueueBlurRefresh();
                break;
            case "xdg_toplevel_icon_manager_v1":
                _toplevelIconManager = RegistryBind(_registry, name, WlProtocols.XdgToplevelIconManagerV1, 1u);
                break;
            case "zwp_pointer_gestures_v1":
                _pointerGesturesVersion = Math.Min(version, 3u);
                _pointerGestures = RegistryBind(_registry, name, WlProtocols.ZwpPointerGesturesV1, _pointerGesturesVersion);
                AttachPointerGestures();
                break;
        }
    }

    void ReleaseLayerShell()
    {
        if (_layerShell == IntPtr.Zero) return;
        if (wl_proxy_get_version(_layerShell) >= 3) MarshalDestroy(_layerShell, ZWLR_LAYER_SHELL_V1_DESTROY);
        else wl_proxy_destroy(_layerShell);
        _layerShell = IntPtr.Zero;
    }

    // 第一个嵌入视图按需绑定。一个连接共享一份修饰符表，避免每个标签重复请求完整列表。
    internal void EnsureDmaBuf()
    {
        if (_dmaBufName == 0 || _dmaBuf != IntPtr.Zero) return;
        _dmaBuf = RegistryBind(_registry, _dmaBufName, WlProtocols.ZwpLinuxDmabufV1, 3);
        if (_dmaBuf == IntPtr.Zero) return;
        _dmaBufListener = AllocTable(2,
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, void>)&DmaBufFormat,
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, uint, uint, void>)&DmaBufModifier);
        if (wl_proxy_add_listener(_dmaBuf, _dmaBufListener, GCHandle.ToIntPtr(_selfHandle)) != 0) ReleaseDmaBuf();
    }

    internal IntPtr DmaBufForFormat(uint format, ulong modifier) =>
        _dmaBufFormats?.Contains((format, modifier)) == true ? _dmaBuf : IntPtr.Zero;

    void ReleaseDmaBuf()
    {
        if (_dmaBuf != IntPtr.Zero) MarshalDestroy(_dmaBuf, ZWP_LINUX_DMABUF_V1_DESTROY);
        _dmaBuf = IntPtr.Zero;
        FreeTable(ref _dmaBufListener);
        _dmaBufFormats = null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void DmaBufFormat(IntPtr data, IntPtr dmaBuf, uint format)
    {
        // v3 的 format 事件不能单独证明支持某个 modifier。
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void DmaBufModifier(IntPtr data, IntPtr dmaBuf, uint format, uint high, uint low)
    {
        if (FromUserData(data) is { } platform && platform._dmaBuf == dmaBuf)
            (platform._dmaBufFormats ??= new()).Add((format, ((ulong)high << 32) | low));
    }

    void OnRegistryGlobalRemove(uint name)
    {
        if (name == _dmaBufName)
        {
            _dmaBufName = 0;
            ReleaseDmaBuf();
        }
        if (name == _layerShellName) ReleaseLayerShell();
        if (name == _extBackgroundEffectName && _extBackgroundEffectManager != IntPtr.Zero)
        {
            MarshalDestroy(_extBackgroundEffectManager, EXT_BACKGROUND_EFFECT_MANAGER_V1_DESTROY);
            _extBackgroundEffectManager = IntPtr.Zero;
            _extBackgroundEffectCaps = 0;
            QueueBlurRefresh();
        }
        if (name == _kdeBlurManagerName && _kdeBlurManager != IntPtr.Zero)
        {
            wl_proxy_destroy(_kdeBlurManager);
            _kdeBlurManager = IntPtr.Zero;
            QueueBlurRefresh();
        }
        if (name == _xdgOutputManagerName)
        {
            MarshalDestroy(_xdgOutputManager, ZXDG_OUTPUT_MANAGER_V1_DESTROY);
            _xdgOutputManager = IntPtr.Zero;
        }
        if (_outputs.TryGetValue(name, out var output))
        {
            _outputs.Remove(name);
            output.Dispose();
            _screens.RemoveOutput(output);
        }
        if (name == _exporterName) ReleaseExporter();
    }

    void OnSeatCapabilities(uint caps)
    {
        bool hasPointer = (caps & WL_SEAT_CAPABILITY_POINTER) != 0;
        if (hasPointer && _pointer == IntPtr.Zero)
        {
            _pointer = MarshalConstructor(_seat, WL_SEAT_GET_POINTER, WlProtocols.WlPointer, wl_proxy_get_version(_seat));
            if (_pointer != IntPtr.Zero)
            {
                if (_pointerListener == null)
                    _pointerListener = AllocTable(11,
                        PointerEnterEntry, PointerLeaveEntry, PointerMotionEntry, PointerButtonEntry,
                        PointerAxisEntry, PointerFrameEntry, PointerAxisSourceEntry, PointerAxisStopEntry,
                        PointerAxisDiscreteEntry, PointerAxisValue120Entry, PointerAxisRelativeDirEntry);
                wl_proxy_add_listener(_pointer, _pointerListener, GCHandle.ToIntPtr(_selfHandle));
                AttachPointerGestures();
            }
        }
        else if (!hasPointer && _pointer != IntPtr.Zero)
        {
            ClearPointerFocus();
            ReleasePointerGestures();
            ReleaseCursorShapeDevice();
            MarshalDestroy(_pointer, WL_POINTER_RELEASE);
            _pointer = IntPtr.Zero;
        }

        bool hasKeyboard = (caps & WL_SEAT_CAPABILITY_KEYBOARD) != 0;
        if (hasKeyboard && _keyboard == IntPtr.Zero)
        {
            _keyboard = MarshalConstructor(_seat, WL_SEAT_GET_KEYBOARD, WlProtocols.WlKeyboard, wl_proxy_get_version(_seat));
            if (_keyboard != IntPtr.Zero)
            {
                if (_keyboardListener == null)
                    _keyboardListener = AllocTable(6,
                        KeyboardKeymapEntry, KeyboardEnterEntry, KeyboardLeaveEntry,
                        KeyboardKeyEntry, KeyboardModifiersEntry, KeyboardRepeatInfoEntry);
                wl_proxy_add_listener(_keyboard, _keyboardListener, GCHandle.ToIntPtr(_selfHandle));
            }
        }
        else if (!hasKeyboard && _keyboard != IntPtr.Zero)
        {
            var focused = _keyboardFocus;
            _keyboardFocus = null;
            _keyRepeat.Cancel();
            MarshalDestroy(_keyboard, WL_KEYBOARD_RELEASE);
            _keyboard = IntPtr.Zero;
            focused?.DispatchFocusChanged(false);
        }

        bool hasTouch = (caps & WL_SEAT_CAPABILITY_TOUCH) != 0;
        if (hasTouch && _touch == IntPtr.Zero)
        {
            _touch = MarshalConstructor(_seat, WL_SEAT_GET_TOUCH, WlProtocols.WlTouch, wl_proxy_get_version(_seat));
            if (_touch != IntPtr.Zero)
            {
                if (_touchListener == null)
                    _touchListener = AllocTable(7,
                        TouchDownEntry, TouchUpEntry, TouchMotionEntry, TouchFrameEntry,
                        TouchCancelEntry, TouchShapeEntry, TouchOrientationEntry);
                wl_proxy_add_listener(_touch, _touchListener, GCHandle.ToIntPtr(_selfHandle));
            }
        }
        else if (!hasTouch && _touch != IntPtr.Zero)
        {
            MarshalDestroy(_touch, WL_TOUCH_RELEASE);
            _touch = IntPtr.Zero;
            _touches.Clear();
            _touchPositions.Clear();
        }
    }

    // ---------------------------------------------------------------- Pointer & Keyboard events

    void ClearPointerFocus()
    {
        _pointerFocus = null;
        _pointerGrab = default;
        _pointerButtons = PointerButtons.None;
        _lastPointerPressSerial = 0;
        _axisTracker.Reset();
    }

    void ReleaseCursorShapeDevice()
    {
        if (_cursorShapeDevice == IntPtr.Zero) return;
        MarshalDestroy(_cursorShapeDevice, WP_CURSOR_SHAPE_DEVICE_V1_DESTROY);
        _cursorShapeDevice = IntPtr.Zero;
    }

    /// <summary>窗口请求光标形状；只有指针当前在该窗口上时才立即生效，否则在下次 enter 时应用。</summary>
    internal void SetCursor(WaylandWindow window, CursorShape shape)
    {
        if (_pointerFocus == window) ApplyCursor(shape);
    }

    /// <summary>
    /// 经 <c>wp_cursor_shape_v1</c> 让合成器按系统光标主题绘制（GNOME 46+、KDE Plasma 6、wlroots）；
    /// <see cref="CursorShape.None"/> 用空表面隐藏。合成器不支持该协议时保持合成器的默认光标。
    /// </summary>
    void ApplyCursor(CursorShape shape)
    {
        if (_pointer == IntPtr.Zero || _pointerEnterSerial == 0) return;
        if (shape == CursorShape.None)
        {
            MarshalVoid(_pointer, WL_POINTER_SET_CURSOR, WlArgument.FromUint(_pointerEnterSerial),
                WlArgument.FromPointer(IntPtr.Zero), WlArgument.FromInt(0), WlArgument.FromInt(0));
            return;
        }
        if (_cursorShapeManager == IntPtr.Zero) return;
        if (_cursorShapeDevice == IntPtr.Zero)
        {
            _cursorShapeDevice = MarshalConstructor(_cursorShapeManager, WP_CURSOR_SHAPE_MANAGER_V1_GET_POINTER,
                WlProtocols.WpCursorShapeDeviceV1, wl_proxy_get_version(_cursorShapeManager),
                default, WlArgument.FromPointer(_pointer));
            if (_cursorShapeDevice == IntPtr.Zero) return;
        }
        MarshalVoid(_cursorShapeDevice, WP_CURSOR_SHAPE_DEVICE_V1_SET_SHAPE,
            WlArgument.FromUint(_pointerEnterSerial), WlArgument.FromUint(WaylandCursorShapes.ToProtocol(shape)));
    }

    void OnPointerEnter(uint serial, IntPtr surface, int sx, int sy)
    {
        _lastInputSerial = serial;
        _pointerEnterSerial = serial;
        _pointerGrab = default;
        _pointerPos = new Point((float)WlFixedToDouble(sx), (float)WlFixedToDouble(sy));
        if (_windowsBySurface.TryGetValue(surface, out var win))
        {
            _pointerFocus = win;
            ApplyCursor(win.Cursor);
            win.DispatchPointer(new RawPointerEvent(
                RawPointerEventType.Enter, PointerType.Mouse, 0, _pointerPos,
                PointerButtons.None, _pointerButtons, _xkb.Modifiers, MonotonicTime()));
        }
    }

    void OnPointerLeave(uint serial, IntPtr surface)
    {
        _lastInputSerial = serial;
        if (_pointerFocus is { } win && win.WlSurface == surface)
        {
            win.DispatchPointer(new RawPointerEvent(
                RawPointerEventType.Leave, PointerType.Mouse, 0, _pointerPos,
                PointerButtons.None, _pointerButtons, _xkb.Modifiers, MonotonicTime()));
            _pointerFocus = null;
        }
    }

    void OnPointerMotion(uint time, int sx, int sy)
    {
        var position = new Point((float)WlFixedToDouble(sx), (float)WlFixedToDouble(sy));
        _pointerPos = _pointerGrab.Motion(position, _pointerButtons != PointerButtons.None);
        _pointerFocus?.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Move, PointerType.Mouse, 0, _pointerPos,
            PointerButtons.None, _pointerButtons, _xkb.Modifiers, TimeSpan.FromMilliseconds(time)));
    }

    void OnPointerButton(uint serial, uint time, uint button, uint state)
    {
        _lastInputSerial = serial;
        PointerButtons btn = WaylandInput.MapPointerButton(button);
        if (btn == PointerButtons.None) return;

        bool pressed = state == WL_POINTER_BUTTON_STATE_PRESSED;
        var focus = _pointerFocus;
        if (pressed)
        {
            if (_pointerButtons == PointerButtons.None && focus is not null)
                _pointerGrab.Begin(focus.Position, _pointerPos);
            _lastPointerPressSerial = serial;
            _pointerButtons |= btn;
        }
        else
        {
            _pointerButtons &= ~btn;
        }

        focus?.DispatchPointer(new RawPointerEvent(
            pressed ? RawPointerEventType.Down : RawPointerEventType.Up,
            PointerType.Mouse, 0, _pointerPos, btn, _pointerButtons, _xkb.Modifiers,
            TimeSpan.FromMilliseconds(time)));
        if (!pressed && _pointerButtons == PointerButtons.None && focus is not null && _pointerFocus == focus)
            _pointerPos = _pointerGrab.End(focus.Position, _pointerPos);
    }

    void OnPointerAxis(uint time, uint axis, int value) => _axisTracker.OnAxis(time, axis, WlFixedToDouble(value));

    void OnPointerAxisSource(uint source) => _axisTracker.OnAxisSource(source);

    void OnPointerAxisDiscrete(uint axis, int discrete) => _axisTracker.OnAxisDiscrete(axis, discrete);

    void OnPointerAxisValue120(uint axis, int value120) => _axisTracker.OnAxisValue120(axis, value120);

    void OnPointerAxisStop(uint time, uint axis) => _axisTracker.OnAxisStop(time, axis);

    void OnPointerFrame()
    {
        if (!_axisTracker.HasEvents || _pointerFocus is not { } win)
        {
            _axisTracker.EndCombinedFrame(MonotonicTime());
            return;
        }

        uint? source = _axisTracker.Source;
        if (_axisTracker.EndCombinedFrame(MonotonicTime()) is { } combined)
        {
            win.DispatchPointer(WaylandInput.MapCombinedAxisWheel(
                _pointerPos, combined, source, _pointerButtons, _xkb.Modifiers));
        }
    }

    // ---------------------------------------------------------------- Pointer Gestures (zwp_pointer_gestures_v1)

    void AttachPointerGestures()
    {
        if (_pointer == IntPtr.Zero || _pointerGestures == IntPtr.Zero) return;
        IntPtr ud = GCHandle.ToIntPtr(_selfHandle);

        if (_swipeGesture == IntPtr.Zero)
        {
            _swipeGesture = MarshalConstructor(_pointerGestures, ZWP_POINTER_GESTURES_V1_GET_SWIPE_GESTURE,
                WlProtocols.ZwpPointerGestureSwipeV1, _pointerGesturesVersion, default, WlArgument.FromPointer(_pointer));
            if (_swipeGesture != IntPtr.Zero)
            {
                if (_swipeGestureListener == null)
                    _swipeGestureListener = AllocTable(3, GestureSwipeBeginEntry, GestureSwipeUpdateEntry, GestureSwipeEndEntry);
                wl_proxy_add_listener(_swipeGesture, _swipeGestureListener, ud);
            }
        }
        if (_pinchGesture == IntPtr.Zero)
        {
            _pinchGesture = MarshalConstructor(_pointerGestures, ZWP_POINTER_GESTURES_V1_GET_PINCH_GESTURE,
                WlProtocols.ZwpPointerGesturePinchV1, _pointerGesturesVersion, default, WlArgument.FromPointer(_pointer));
            if (_pinchGesture != IntPtr.Zero)
            {
                if (_pinchGestureListener == null)
                    _pinchGestureListener = AllocTable(3, GesturePinchBeginEntry, GesturePinchUpdateEntry, GesturePinchEndEntry);
                wl_proxy_add_listener(_pinchGesture, _pinchGestureListener, ud);
            }
        }
        if (_holdGesture == IntPtr.Zero && _pointerGesturesVersion >= 3)
        {
            _holdGesture = MarshalConstructor(_pointerGestures, ZWP_POINTER_GESTURES_V1_GET_HOLD_GESTURE,
                WlProtocols.ZwpPointerGestureHoldV1, _pointerGesturesVersion, default, WlArgument.FromPointer(_pointer));
            if (_holdGesture != IntPtr.Zero)
            {
                if (_holdGestureListener == null)
                    _holdGestureListener = AllocTable(2, GestureHoldBeginEntry, GestureHoldEndEntry);
                wl_proxy_add_listener(_holdGesture, _holdGestureListener, ud);
            }
        }
    }

    void ReleasePointerGestures()
    {
        if (_swipeGesture != IntPtr.Zero) { MarshalDestroy(_swipeGesture, ZWP_POINTER_GESTURE_DESTROY); _swipeGesture = IntPtr.Zero; }
        if (_pinchGesture != IntPtr.Zero) { MarshalDestroy(_pinchGesture, ZWP_POINTER_GESTURE_DESTROY); _pinchGesture = IntPtr.Zero; }
        if (_holdGesture != IntPtr.Zero) { MarshalDestroy(_holdGesture, ZWP_POINTER_GESTURE_DESTROY); _holdGesture = IntPtr.Zero; }
        _gestureFocus = null;
    }

    WaylandWindow? ResolveGestureWindow(IntPtr surface) =>
        surface != IntPtr.Zero && _windowsBySurface.TryGetValue(surface, out var win) ? win : _pointerFocus;

    void OnGestureSwipeBegin(uint serial, uint time, IntPtr surface, uint fingers)
    {
        _lastInputSerial = serial;
        _gestureFocus = ResolveGestureWindow(surface);
        _gestureFocus?.DispatchGesture(_gestureTracker.OnSwipeBegin(time, fingers, _pointerPos, _xkb.Modifiers));
    }

    void OnGestureSwipeUpdate(uint time, int dx, int dy)
    {
        (_gestureFocus ?? _pointerFocus)?.DispatchGesture(
            _gestureTracker.OnSwipeUpdate(time, WlFixedToDouble(dx), WlFixedToDouble(dy), _pointerPos, _xkb.Modifiers));
    }

    void OnGestureSwipeEnd(uint serial, uint time, int cancelled)
    {
        _lastInputSerial = serial;
        var win = _gestureFocus ?? _pointerFocus;
        _gestureFocus = null;
        win?.DispatchGesture(_gestureTracker.OnSwipeEnd(time, cancelled != 0, _pointerPos, _xkb.Modifiers));
    }

    void OnGesturePinchBegin(uint serial, uint time, IntPtr surface, uint fingers)
    {
        _lastInputSerial = serial;
        _gestureFocus = ResolveGestureWindow(surface);
        _gestureFocus?.DispatchGesture(_gestureTracker.OnPinchBegin(time, fingers, _pointerPos, _xkb.Modifiers));
    }

    void OnGesturePinchUpdate(uint time, int dx, int dy, int scale, int rotation)
    {
        _ = dx; _ = dy;
        var win = _gestureFocus ?? _pointerFocus;
        if (win is null) return;
        _gestureTracker.OnPinchUpdate(time, WlFixedToDouble(scale), WlFixedToDouble(rotation), _pointerPos, _xkb.Modifiers,
            out var pinch, out var rotate);
        win.DispatchGesture(pinch);
        if (rotate is { } rot) win.DispatchGesture(rot);
    }

    void OnGesturePinchEnd(uint serial, uint time, int cancelled)
    {
        _lastInputSerial = serial;
        var win = _gestureFocus ?? _pointerFocus;
        _gestureFocus = null;
        if (win is null) return;
        _gestureTracker.OnPinchEnd(time, cancelled != 0, _pointerPos, _xkb.Modifiers, out var pinch, out var rotate);
        win.DispatchGesture(pinch);
        if (rotate is { } rot) win.DispatchGesture(rot);
    }

    void OnGestureHoldBegin(uint serial, uint time, IntPtr surface, uint fingers)
    {
        _lastInputSerial = serial;
        _ = fingers;
        var win = ResolveGestureWindow(surface);
        win?.DispatchPointer(WaylandGestureTracker.OnHoldBegin(time, _pointerPos, _pointerButtons, _xkb.Modifiers));
    }

    void OnGestureHoldEnd(uint serial, uint time, int cancelled)
    {
        _lastInputSerial = serial;
        _ = time; _ = cancelled;
    }

    // ---------------------------------------------------------------- Touch events

    void OnTouchDown(uint serial, uint time, IntPtr surface, int id, int sx, int sy)
    {
        _lastInputSerial = serial;
        if (!_windowsBySurface.TryGetValue(surface, out var win)) return;
        var pos = new Point((float)WlFixedToDouble(sx), (float)WlFixedToDouble(sy));
        _touches[id] = win;
        _touchPositions[id] = pos;
        var (changed, buttons) = WaylandTouchMapping.ButtonsFor(RawPointerEventType.Down);
        win.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Down, PointerType.Touch, id + 1L, pos,
            changed, buttons, _xkb.Modifiers,
            TimeSpan.FromMilliseconds(time), pressure: 1f));
    }

    void OnTouchUp(uint time, int id)
    {
        if (!_touches.TryGetValue(id, out var win)) return;
        _touches.Remove(id);
        _touchPositions.TryGetValue(id, out var pos);
        _touchPositions.Remove(id);
        var (changed, buttons) = WaylandTouchMapping.ButtonsFor(RawPointerEventType.Up);
        win.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Up, PointerType.Touch, id + 1L, pos,
            changed, buttons, _xkb.Modifiers,
            TimeSpan.FromMilliseconds(time), pressure: 0f));
    }

    void OnTouchMotion(uint time, int id, int sx, int sy)
    {
        if (!_touches.TryGetValue(id, out var win)) return;
        var pos = new Point((float)WlFixedToDouble(sx), (float)WlFixedToDouble(sy));
        _touchPositions[id] = pos;
        var (changed, buttons) = WaylandTouchMapping.ButtonsFor(RawPointerEventType.Move);
        win.DispatchPointer(new RawPointerEvent(
            RawPointerEventType.Move, PointerType.Touch, id + 1L, pos,
            changed, buttons, _xkb.Modifiers,
            TimeSpan.FromMilliseconds(time), pressure: 1f));
    }

    void OnTouchCancel()
    {
        foreach (var pair in _touches)
        {
            pair.Value.DispatchPointer(new RawPointerEvent(
                RawPointerEventType.Cancel, PointerType.Touch, pair.Key + 1L, _touchPositions.TryGetValue(pair.Key, out var p) ? p : default,
                PointerButtons.None, PointerButtons.None, _xkb.Modifiers, MonotonicTime(), pressure: 0f));
        }
        _touches.Clear();
        _touchPositions.Clear();
    }

    void OnKeyboardKeymap(uint format, int fd, uint size)
    {
        try
        {
            if (format == WL_KEYBOARD_KEYMAP_FORMAT_XKB_V1 && size > 0)
            {
                IntPtr mem = mmap(IntPtr.Zero, (UIntPtr)size, PROT_READ, MAP_SHARED, fd, 0);
                if (mem != new IntPtr(-1))
                {
                    try { _xkb.LoadKeymapFromMemory(mem, size); }
                    finally { munmap(mem, (UIntPtr)size); }
                }
            }
        }
        finally
        {
            if (fd >= 0) close(fd);
        }
    }

    void OnKeyboardEnter(uint serial, IntPtr surface, WlArray* keys)
    {
        _lastInputSerial = serial;
        if (_windowsBySurface.TryGetValue(surface, out var win))
        {
            _keyboardFocus = win;
            win.DispatchFocusChanged(true);
        }
    }

    void OnKeyboardLeave(uint serial, IntPtr surface)
    {
        _lastInputSerial = serial;
        if (_keyboardFocus is { } win && win.WlSurface == surface)
        {
            win.DispatchFocusChanged(false);
            _keyboardFocus = null;
            _keyRepeat.Cancel();
        }
    }

    // 与窗口帧共用单调时钟，避免先将纳秒时间戳乘以每秒刻度数导致溢出。
    static long RepeatNowTicks => MonotonicTicks();

    void OnKeyboardKey(uint serial, uint time, uint key, uint state)
    {
        _lastInputSerial = serial;
        if (_keyboardFocus is not { } win) return;

        bool down = state == WL_KEYBOARD_KEY_STATE_PRESSED;
        if (down)
        {
            if (_xkb.KeyRepeats(key)) _keyRepeat.KeyDown(key, RepeatNowTicks);
            else _keyRepeat.Cancel();
        }
        else
        {
            _keyRepeat.KeyUp(key);
        }
        DispatchKey(win, key, time, down, isRepeat: false);
    }

    void DispatchKey(WaylandWindow win, uint key, uint time, bool down, bool isRepeat)
    {
        PhysicalKey physical = WaylandInput.EvdevToPhysicalKey(key);
        if (win.FocusedSlot is { View: { } view } slot)
        {
            var modifiers = _xkb.Modifiers;
            if (slot.Events is { } events && WaylandNativeViewHostManager.IsShortcut(physical, modifiers))
            {
                var shortcut = new RawKeyEvent(down ? RawKeyEventType.Down : RawKeyEventType.Up,
                    physical, modifiers, isRepeat, (int)key, TimeSpan.FromMilliseconds(time), _xkb.TranslateKey(key).logicalKey);
                if (events.OnNativeKey(in shortcut) || win.FocusedSlot != slot) return;
            }
            view.Key(key, _xkb.KeySym(key), time, down, modifiers);
            return;
        }

        var (logical, utf8) = _xkb.TranslateKey(key);

        win.DispatchKey(new RawKeyEvent(
            down ? RawKeyEventType.Down : RawKeyEventType.Up,
            physical,
            _xkb.Modifiers,
            isRepeat,
            (int)key,
            TimeSpan.FromMilliseconds(time),
            logical));

        if (down && !string.IsNullOrEmpty(utf8) && (_xkb.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
        {
            if (KeyValues.IsCharacter(utf8))
                win.DispatchTextInput(utf8!);
        }
    }

    void OnKeyboardRepeatInfo(int rate, int delay) => _keyRepeat.Configure(rate, delay);

    void ProcessKeyRepeat()
    {
        if (_keyboardFocus is not { } win) return;
        long now = RepeatNowTicks;
        int count = _keyRepeat.TakeDueCount(now);
        if (count == 0 || _keyRepeat.RepeatedKey is not uint key) return;
        uint time = unchecked((uint)(now / TimeSpan.TicksPerMillisecond));
        for (int i = 0; i < count && _keyboardFocus == win; i++)
            DispatchKey(win, key, time, down: true, isRepeat: true);
    }

    int RepeatPollTimeoutMilliseconds()
    {
        if (_keyRepeat.NextDueTicks is not long due) return -1;
        long remaining = due - RepeatNowTicks;
        if (remaining <= 0) return 0;
        return (int)Math.Min(int.MaxValue, (remaining + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond);
    }

    void OnKeyboardModifiers(uint serial, uint depressed, uint latched, uint locked, uint group)
    {
        _xkb.UpdateModifiers(depressed, latched, locked, group);
    }

    // ---------------------------------------------------------------- Native callback trampolines

    static WaylandPlatform? FromUserData(IntPtr data) =>
        data != IntPtr.Zero && GCHandle.FromIntPtr(data).Target is WaylandPlatform p && !p._disposed ? p : null;

    static IntPtr* AllocTable(int count, params IntPtr[] entries)
    {
        var table = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * count);
        for (int i = 0; i < count; i++)
            table[i] = i < entries.Length ? entries[i] : IntPtr.Zero;
        return table;
    }

    static void FreeTable(ref IntPtr* table)
    {
        if (table != null) { Marshal.FreeHGlobal((IntPtr)table); table = null; }
    }

    static void RegistryGlobalImpl(IntPtr d, IntPtr r, uint n, byte* i, uint v) => FromUserData(d)?.OnRegistryGlobal(n, i, v);
    static void RegistryGlobalRemoveImpl(IntPtr d, IntPtr r, uint n) => FromUserData(d)?.OnRegistryGlobalRemove(n);
    static void XdgWmBasePingImpl(IntPtr d, IntPtr wm, uint serial) => MarshalVoid(wm, XDG_WM_BASE_PONG, WlArgument.FromUint(serial));
    static void SeatCapabilitiesImpl(IntPtr d, IntPtr s, uint caps) => FromUserData(d)?.OnSeatCapabilities(caps);
    static void SeatNameImpl(IntPtr d, IntPtr s, byte* name) { }
    static void PointerEnterImpl(IntPtr d, IntPtr p, uint ser, IntPtr surf, int sx, int sy) => FromUserData(d)?.OnPointerEnter(ser, surf, sx, sy);
    static void PointerLeaveImpl(IntPtr d, IntPtr p, uint ser, IntPtr surf) => FromUserData(d)?.OnPointerLeave(ser, surf);
    static void PointerMotionImpl(IntPtr d, IntPtr p, uint t, int sx, int sy) => FromUserData(d)?.OnPointerMotion(t, sx, sy);
    static void PointerButtonImpl(IntPtr d, IntPtr p, uint ser, uint t, uint btn, uint st) => FromUserData(d)?.OnPointerButton(ser, t, btn, st);
    static void PointerAxisImpl(IntPtr d, IntPtr p, uint t, uint ax, int val) => FromUserData(d)?.OnPointerAxis(t, ax, val);
    static void PointerFrameImpl(IntPtr d, IntPtr p) => FromUserData(d)?.OnPointerFrame();
    static void PointerAxisSourceImpl(IntPtr d, IntPtr p, uint src) => FromUserData(d)?.OnPointerAxisSource(src);
    static void PointerAxisStopImpl(IntPtr d, IntPtr p, uint t, uint ax) => FromUserData(d)?.OnPointerAxisStop(t, ax);
    static void PointerAxisDiscreteImpl(IntPtr d, IntPtr p, uint ax, int disc) => FromUserData(d)?.OnPointerAxisDiscrete(ax, disc);
    static void PointerAxisValue120Impl(IntPtr d, IntPtr p, uint ax, int v120) => FromUserData(d)?.OnPointerAxisValue120(ax, v120);
    static void PointerAxisRelDirImpl(IntPtr d, IntPtr p, uint ax, uint dir) { }
    static void GestureSwipeBeginImpl(IntPtr d, IntPtr g, uint ser, uint t, IntPtr surf, uint f) => FromUserData(d)?.OnGestureSwipeBegin(ser, t, surf, f);
    static void GestureSwipeUpdateImpl(IntPtr d, IntPtr g, uint t, int dx, int dy) => FromUserData(d)?.OnGestureSwipeUpdate(t, dx, dy);
    static void GestureSwipeEndImpl(IntPtr d, IntPtr g, uint ser, uint t, int c) => FromUserData(d)?.OnGestureSwipeEnd(ser, t, c);
    static void GesturePinchBeginImpl(IntPtr d, IntPtr g, uint ser, uint t, IntPtr surf, uint f) => FromUserData(d)?.OnGesturePinchBegin(ser, t, surf, f);
    static void GesturePinchUpdateImpl(IntPtr d, IntPtr g, uint t, int dx, int dy, int sc, int rot) => FromUserData(d)?.OnGesturePinchUpdate(t, dx, dy, sc, rot);
    static void GesturePinchEndImpl(IntPtr d, IntPtr g, uint ser, uint t, int c) => FromUserData(d)?.OnGesturePinchEnd(ser, t, c);
    static void GestureHoldBeginImpl(IntPtr d, IntPtr g, uint ser, uint t, IntPtr surf, uint f) => FromUserData(d)?.OnGestureHoldBegin(ser, t, surf, f);
    static void GestureHoldEndImpl(IntPtr d, IntPtr g, uint ser, uint t, int c) => FromUserData(d)?.OnGestureHoldEnd(ser, t, c);
    static void KeyboardKeymapImpl(IntPtr d, IntPtr k, uint fmt, int fd, uint sz) => FromUserData(d)?.OnKeyboardKeymap(fmt, fd, sz);
    static void KeyboardEnterImpl(IntPtr d, IntPtr k, uint ser, IntPtr surf, WlArray* keys) => FromUserData(d)?.OnKeyboardEnter(ser, surf, keys);
    static void KeyboardLeaveImpl(IntPtr d, IntPtr k, uint ser, IntPtr surf) => FromUserData(d)?.OnKeyboardLeave(ser, surf);
    static void KeyboardKeyImpl(IntPtr d, IntPtr k, uint ser, uint t, uint key, uint st) => FromUserData(d)?.OnKeyboardKey(ser, t, key, st);
    static void KeyboardModifiersImpl(IntPtr d, IntPtr k, uint ser, uint dep, uint lat, uint lck, uint grp) => FromUserData(d)?.OnKeyboardModifiers(ser, dep, lat, lck, grp);
    static void KeyboardRepeatInfoImpl(IntPtr d, IntPtr k, int rate, int delay) => FromUserData(d)?.OnKeyboardRepeatInfo(rate, delay);
    static void TouchDownImpl(IntPtr d, IntPtr t, uint ser, uint time, IntPtr surf, int id, int x, int y) => FromUserData(d)?.OnTouchDown(ser, time, surf, id, x, y);
    static void TouchUpImpl(IntPtr d, IntPtr t, uint ser, uint time, int id) => FromUserData(d)?.OnTouchUp(time, id);
    static void TouchMotionImpl(IntPtr d, IntPtr t, uint time, int id, int x, int y) => FromUserData(d)?.OnTouchMotion(time, id, x, y);
    static void TouchFrameImpl(IntPtr d, IntPtr t) { }
    static void TouchCancelImpl(IntPtr d, IntPtr t) => FromUserData(d)?.OnTouchCancel();
    static void TouchShapeImpl(IntPtr d, IntPtr t, int id, int major, int minor) { }
    static void TouchOrientationImpl(IntPtr d, IntPtr t, int id, int orientation) { }
    void OnDataOffer(IntPtr offer) => _dragDrop?.OnDataOffer(offer);

    void OnDataSelection(IntPtr offer)
    {
        // Selection may arrive before a control first requests the clipboard.
        if (offer == IntPtr.Zero && _clipboard is null) return;
        (_clipboard ??= new WaylandClipboard(this)).OnSelection(offer, _dragDrop?.TakeSelection(offer));
    }

    static void DataDeviceOfferImpl(IntPtr d, IntPtr dd, IntPtr offer) => FromUserData(d)?.OnDataOffer(offer);
    static void DataDeviceEnterImpl(IntPtr d, IntPtr dd, uint ser, IntPtr surf, int x, int y, IntPtr offer) => FromUserData(d)?._dragDrop?.OnEnter(ser, surf, x, y, offer);
    static void DataDeviceLeaveImpl(IntPtr d, IntPtr dd) => FromUserData(d)?._dragDrop?.OnLeave();
    static void DataDeviceMotionImpl(IntPtr d, IntPtr dd, uint t, int x, int y) => FromUserData(d)?._dragDrop?.OnMotion(t, x, y);
    static void DataDeviceDropImpl(IntPtr d, IntPtr dd) => FromUserData(d)?._dragDrop?.OnDrop();
    static void DataDeviceSelectionImpl(IntPtr d, IntPtr dd, IntPtr offer) => FromUserData(d)?.OnDataSelection(offer);
    static void ExtBackgroundEffectCapsImpl(IntPtr d, IntPtr mgr, uint caps)
    {
        if (FromUserData(d) is not { } p || p._extBackgroundEffectManager != mgr || p._extBackgroundEffectCaps == caps) return;
        p._extBackgroundEffectCaps = caps;
        p.QueueBlurRefresh();
    }

    void QueueBlurRefresh()
    {
        if (_blurRefreshPending || _windows.Count == 0) return;
        _blurRefreshPending = true;
        _dispatcher.Post(() =>
        {
            _blurRefreshPending = false;
            foreach (var window in _windows.ToArray()) window.OnBlurCapabilitiesChanged();
        });
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly] static void ExtBgCapsCb(IntPtr d, IntPtr m, uint c) => ExtBackgroundEffectCapsImpl(d, m, c);
    static IntPtr ExtBackgroundEffectCapsEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&ExtBgCapsCb;
    [UnmanagedCallersOnly] static void RegGlobalCb(IntPtr d, IntPtr r, uint n, byte* i, uint v) => RegistryGlobalImpl(d, r, n, i, v);
    [UnmanagedCallersOnly] static void RegRemoveCb(IntPtr d, IntPtr r, uint n) => RegistryGlobalRemoveImpl(d, r, n);
    [UnmanagedCallersOnly] static void WmPingCb(IntPtr d, IntPtr w, uint s) => XdgWmBasePingImpl(d, w, s);
    [UnmanagedCallersOnly] static void SeatCapsCb(IntPtr d, IntPtr s, uint c) => SeatCapabilitiesImpl(d, s, c);
    [UnmanagedCallersOnly] static void SeatNameCb(IntPtr d, IntPtr s, byte* n) => SeatNameImpl(d, s, n);
    [UnmanagedCallersOnly] static void PtrEnterCb(IntPtr d, IntPtr p, uint ser, IntPtr su, int x, int y) => PointerEnterImpl(d, p, ser, su, x, y);
    [UnmanagedCallersOnly] static void PtrLeaveCb(IntPtr d, IntPtr p, uint ser, IntPtr su) => PointerLeaveImpl(d, p, ser, su);
    [UnmanagedCallersOnly] static void PtrMotionCb(IntPtr d, IntPtr p, uint t, int x, int y) => PointerMotionImpl(d, p, t, x, y);
    [UnmanagedCallersOnly] static void PtrBtnCb(IntPtr d, IntPtr p, uint ser, uint t, uint b, uint st) => PointerButtonImpl(d, p, ser, t, b, st);
    [UnmanagedCallersOnly] static void PtrAxisCb(IntPtr d, IntPtr p, uint t, uint ax, int val) => PointerAxisImpl(d, p, t, ax, val);
    [UnmanagedCallersOnly] static void PtrFrameCb(IntPtr d, IntPtr p) => PointerFrameImpl(d, p);
    [UnmanagedCallersOnly] static void PtrAxisSrcCb(IntPtr d, IntPtr p, uint src) => PointerAxisSourceImpl(d, p, src);
    [UnmanagedCallersOnly] static void PtrAxisStopCb(IntPtr d, IntPtr p, uint t, uint ax) => PointerAxisStopImpl(d, p, t, ax);
    [UnmanagedCallersOnly] static void PtrAxisDiscCb(IntPtr d, IntPtr p, uint ax, int di) => PointerAxisDiscreteImpl(d, p, ax, di);
    [UnmanagedCallersOnly] static void PtrAxisV120Cb(IntPtr d, IntPtr p, uint ax, int v) => PointerAxisValue120Impl(d, p, ax, v);
    [UnmanagedCallersOnly] static void PtrAxisRelCb(IntPtr d, IntPtr p, uint ax, uint dir) => PointerAxisRelDirImpl(d, p, ax, dir);
    [UnmanagedCallersOnly] static void GSwipeBeginCb(IntPtr d, IntPtr g, uint ser, uint t, IntPtr su, uint f) => GestureSwipeBeginImpl(d, g, ser, t, su, f);
    [UnmanagedCallersOnly] static void GSwipeUpdCb(IntPtr d, IntPtr g, uint t, int dx, int dy) => GestureSwipeUpdateImpl(d, g, t, dx, dy);
    [UnmanagedCallersOnly] static void GSwipeEndCb(IntPtr d, IntPtr g, uint ser, uint t, int c) => GestureSwipeEndImpl(d, g, ser, t, c);
    [UnmanagedCallersOnly] static void GPinchBeginCb(IntPtr d, IntPtr g, uint ser, uint t, IntPtr su, uint f) => GesturePinchBeginImpl(d, g, ser, t, su, f);
    [UnmanagedCallersOnly] static void GPinchUpdCb(IntPtr d, IntPtr g, uint t, int dx, int dy, int sc, int rot) => GesturePinchUpdateImpl(d, g, t, dx, dy, sc, rot);
    [UnmanagedCallersOnly] static void GPinchEndCb(IntPtr d, IntPtr g, uint ser, uint t, int c) => GesturePinchEndImpl(d, g, ser, t, c);
    [UnmanagedCallersOnly] static void GHoldBeginCb(IntPtr d, IntPtr g, uint ser, uint t, IntPtr su, uint f) => GestureHoldBeginImpl(d, g, ser, t, su, f);
    [UnmanagedCallersOnly] static void GHoldEndCb(IntPtr d, IntPtr g, uint ser, uint t, int c) => GestureHoldEndImpl(d, g, ser, t, c);
    [UnmanagedCallersOnly] static void KbdKeymapCb(IntPtr d, IntPtr k, uint fmt, int fd, uint sz) => KeyboardKeymapImpl(d, k, fmt, fd, sz);
    [UnmanagedCallersOnly] static void KbdEnterCb(IntPtr d, IntPtr k, uint ser, IntPtr su, WlArray* keys) => KeyboardEnterImpl(d, k, ser, su, keys);
    [UnmanagedCallersOnly] static void KbdLeaveCb(IntPtr d, IntPtr k, uint ser, IntPtr su) => KeyboardLeaveImpl(d, k, ser, su);
    [UnmanagedCallersOnly] static void KbdKeyCb(IntPtr d, IntPtr k, uint ser, uint t, uint key, uint st) => KeyboardKeyImpl(d, k, ser, t, key, st);
    [UnmanagedCallersOnly] static void KbdModsCb(IntPtr d, IntPtr k, uint ser, uint dep, uint lat, uint lck, uint grp) => KeyboardModifiersImpl(d, k, ser, dep, lat, lck, grp);
    [UnmanagedCallersOnly] static void KbdRepCb(IntPtr d, IntPtr k, int r, int del) => KeyboardRepeatInfoImpl(d, k, r, del);
    [UnmanagedCallersOnly] static void TouchDownCb(IntPtr d, IntPtr t, uint ser, uint time, IntPtr su, int id, int x, int y) => TouchDownImpl(d, t, ser, time, su, id, x, y);
    [UnmanagedCallersOnly] static void TouchUpCb(IntPtr d, IntPtr t, uint ser, uint time, int id) => TouchUpImpl(d, t, ser, time, id);
    [UnmanagedCallersOnly] static void TouchMotionCb(IntPtr d, IntPtr t, uint time, int id, int x, int y) => TouchMotionImpl(d, t, time, id, x, y);
    [UnmanagedCallersOnly] static void TouchFrameCb(IntPtr d, IntPtr t) => TouchFrameImpl(d, t);
    [UnmanagedCallersOnly] static void TouchCancelCb(IntPtr d, IntPtr t) => TouchCancelImpl(d, t);
    [UnmanagedCallersOnly] static void TouchShapeCb(IntPtr d, IntPtr t, int id, int major, int minor) => TouchShapeImpl(d, t, id, major, minor);
    [UnmanagedCallersOnly] static void TouchOrientationCb(IntPtr d, IntPtr t, int id, int orientation) => TouchOrientationImpl(d, t, id, orientation);
    [UnmanagedCallersOnly] static void DdOfferCb(IntPtr d, IntPtr dd, IntPtr o) => DataDeviceOfferImpl(d, dd, o);
    [UnmanagedCallersOnly] static void DdEnterCb(IntPtr d, IntPtr dd, uint s, IntPtr su, int x, int y, IntPtr o) => DataDeviceEnterImpl(d, dd, s, su, x, y, o);
    [UnmanagedCallersOnly] static void DdLeaveCb(IntPtr d, IntPtr dd) => DataDeviceLeaveImpl(d, dd);
    [UnmanagedCallersOnly] static void DdMotionCb(IntPtr d, IntPtr dd, uint t, int x, int y) => DataDeviceMotionImpl(d, dd, t, x, y);
    [UnmanagedCallersOnly] static void DdDropCb(IntPtr d, IntPtr dd) => DataDeviceDropImpl(d, dd);
    [UnmanagedCallersOnly] static void DdSelCb(IntPtr d, IntPtr dd, IntPtr o) => DataDeviceSelectionImpl(d, dd, o);

    static IntPtr RegistryGlobalEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, byte*, uint, void>)&RegGlobalCb;
    static IntPtr RegistryGlobalRemoveEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&RegRemoveCb;
    static IntPtr XdgWmBasePingEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&WmPingCb;
    static IntPtr SeatCapabilitiesEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&SeatCapsCb;
    static IntPtr SeatNameEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&SeatNameCb;
    static IntPtr PointerEnterEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, int, int, void>)&PtrEnterCb;
    static IntPtr PointerLeaveEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, void>)&PtrLeaveCb;
    static IntPtr PointerMotionEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, int, void>)&PtrMotionCb;
    static IntPtr PointerButtonEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, uint, void>)&PtrBtnCb;
    static IntPtr PointerAxisEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, int, void>)&PtrAxisCb;
    static IntPtr PointerFrameEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&PtrFrameCb;
    static IntPtr PointerAxisSourceEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&PtrAxisSrcCb;
    static IntPtr PointerAxisStopEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, void>)&PtrAxisStopCb;
    static IntPtr PointerAxisDiscreteEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, void>)&PtrAxisDiscCb;
    static IntPtr PointerAxisValue120Entry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, void>)&PtrAxisV120Cb;
    static IntPtr PointerAxisRelativeDirEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, void>)&PtrAxisRelCb;
    static IntPtr GestureSwipeBeginEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, IntPtr, uint, void>)&GSwipeBeginCb;
    static IntPtr GestureSwipeUpdateEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, int, void>)&GSwipeUpdCb;
    static IntPtr GestureSwipeEndEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, int, void>)&GSwipeEndCb;
    static IntPtr GesturePinchBeginEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, IntPtr, uint, void>)&GPinchBeginCb;
    static IntPtr GesturePinchUpdateEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, int, int, int, void>)&GPinchUpdCb;
    static IntPtr GesturePinchEndEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, int, void>)&GPinchEndCb;
    static IntPtr GestureHoldBeginEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, IntPtr, uint, void>)&GHoldBeginCb;
    static IntPtr GestureHoldEndEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, int, void>)&GHoldEndCb;
    static IntPtr KeyboardKeymapEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, uint, void>)&KbdKeymapCb;
    static IntPtr KeyboardEnterEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, WlArray*, void>)&KbdEnterCb;
    static IntPtr KeyboardLeaveEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, void>)&KbdLeaveCb;
    static IntPtr KeyboardKeyEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, uint, void>)&KbdKeyCb;
    static IntPtr KeyboardModifiersEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, uint, uint, void>)&KbdModsCb;
    static IntPtr KeyboardRepeatInfoEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, void>)&KbdRepCb;
    static IntPtr TouchDownEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, IntPtr, int, int, int, void>)&TouchDownCb;
    static IntPtr TouchUpEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, int, void>)&TouchUpCb;
    static IntPtr TouchMotionEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, int, int, void>)&TouchMotionCb;
    static IntPtr TouchFrameEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&TouchFrameCb;
    static IntPtr TouchCancelEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&TouchCancelCb;
    static IntPtr TouchShapeEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, int, void>)&TouchShapeCb;
    static IntPtr TouchOrientationEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, void>)&TouchOrientationCb;
    static IntPtr DataDeviceOfferEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&DdOfferCb;
    static IntPtr DataDeviceEnterEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, IntPtr, int, int, IntPtr, void>)&DdEnterCb;
    static IntPtr DataDeviceLeaveEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&DdLeaveCb;
    static IntPtr DataDeviceMotionEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, int, void>)&DdMotionCb;
    static IntPtr DataDeviceDropEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&DdDropCb;
    static IntPtr DataDeviceSelectionEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&DdSelCb;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void RegGlobalFn(IntPtr d, IntPtr r, uint n, byte* i, uint v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrUintFn(IntPtr d, IntPtr a, uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrStrFn(IntPtr d, IntPtr a, byte* b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrEnterFn(IntPtr d, IntPtr p, uint ser, IntPtr su, int x, int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrLeaveFn(IntPtr d, IntPtr p, uint ser, IntPtr su);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrMotionFn(IntPtr d, IntPtr p, uint t, int x, int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrBtnFn(IntPtr d, IntPtr p, uint ser, uint t, uint b, uint st);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrAxisFn(IntPtr d, IntPtr p, uint t, uint ax, int val);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrFn(IntPtr d, IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Ptr2UintFn(IntPtr d, IntPtr p, uint a, uint b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrUintIntFn(IntPtr d, IntPtr p, uint a, int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void KbdKeymapFn(IntPtr d, IntPtr k, uint fmt, int fd, uint sz);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void KbdEnterFn(IntPtr d, IntPtr k, uint ser, IntPtr su, WlArray* keys);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void KbdModsFn(IntPtr d, IntPtr k, uint ser, uint dep, uint lat, uint lck, uint grp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Ptr2IntFn(IntPtr d, IntPtr k, int a, int b);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PtrPtrFn(IntPtr d, IntPtr dd, IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DdEnterFn(IntPtr d, IntPtr dd, uint s, IntPtr su, int x, int y, IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void TouchDownFn(IntPtr d, IntPtr t, uint ser, uint time, IntPtr su, int id, int x, int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void TouchUpFn(IntPtr d, IntPtr t, uint ser, uint time, int id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void TouchMotionFn(IntPtr d, IntPtr t, uint time, int id, int x, int y);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void TouchShapeFn(IntPtr d, IntPtr t, int id, int major, int minor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void TouchOrientationFn(IntPtr d, IntPtr t, int id, int orientation);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void GestureBeginFn(IntPtr d, IntPtr g, uint ser, uint t, IntPtr su, uint f);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void GesturePinchUpdFn(IntPtr d, IntPtr g, uint t, int dx, int dy, int sc, int rot);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void GestureEndFn(IntPtr d, IntPtr g, uint ser, uint t, int c);

    static readonly RegGlobalFn s_regGlobal = RegistryGlobalImpl;
    static readonly PtrUintFn s_regRemove = RegistryGlobalRemoveImpl, s_wmPing = XdgWmBasePingImpl, s_seatCaps = SeatCapabilitiesImpl, s_axisSrc = PointerAxisSourceImpl, s_extBgCaps = ExtBackgroundEffectCapsImpl;
    static readonly PtrStrFn s_seatName = SeatNameImpl;
    static readonly PtrEnterFn s_ptrEnter = PointerEnterImpl;
    static readonly PtrLeaveFn s_ptrLeave = PointerLeaveImpl, s_kbdLeave = KeyboardLeaveImpl;
    static readonly PtrMotionFn s_ptrMotion = PointerMotionImpl, s_ddMotion = DataDeviceMotionImpl;
    static readonly PtrBtnFn s_ptrBtn = PointerButtonImpl, s_kbdKey = KeyboardKeyImpl;
    static readonly PtrAxisFn s_ptrAxis = PointerAxisImpl;
    static readonly PtrFn s_ptrFrame = PointerFrameImpl, s_ddLeave = DataDeviceLeaveImpl, s_ddDrop = DataDeviceDropImpl;
    static readonly Ptr2UintFn s_axisStop = PointerAxisStopImpl, s_axisRel = PointerAxisRelDirImpl;
    static readonly PtrUintIntFn s_axisDisc = PointerAxisDiscreteImpl, s_axisV120 = PointerAxisValue120Impl;
    static readonly KbdKeymapFn s_kbdKeymap = KeyboardKeymapImpl;
    static readonly KbdEnterFn s_kbdEnter = KeyboardEnterImpl;
    static readonly KbdModsFn s_kbdMods = KeyboardModifiersImpl;
    static readonly Ptr2IntFn s_kbdRep = KeyboardRepeatInfoImpl;
    static readonly PtrPtrFn s_ddOffer = DataDeviceOfferImpl, s_ddSel = DataDeviceSelectionImpl;
    static readonly TouchDownFn s_touchDown = TouchDownImpl;
    static readonly TouchUpFn s_touchUp = TouchUpImpl;
    static readonly TouchMotionFn s_touchMotion = TouchMotionImpl;
    static readonly PtrFn s_touchFrame = TouchFrameImpl, s_touchCancel = TouchCancelImpl;
    static readonly TouchShapeFn s_touchShape = TouchShapeImpl;
    static readonly TouchOrientationFn s_touchOrientation = TouchOrientationImpl;
    static readonly DdEnterFn s_ddEnter = DataDeviceEnterImpl;
    static readonly GestureBeginFn s_gSwipeBegin = GestureSwipeBeginImpl, s_gPinchBegin = GesturePinchBeginImpl, s_gHoldBegin = GestureHoldBeginImpl;
    static readonly PtrMotionFn s_gSwipeUpd = GestureSwipeUpdateImpl;
    static readonly GesturePinchUpdFn s_gPinchUpd = GesturePinchUpdateImpl;
    static readonly GestureEndFn s_gSwipeEnd = GestureSwipeEndImpl, s_gPinchEnd = GesturePinchEndImpl, s_gHoldEnd = GestureHoldEndImpl;

    static IntPtr RegistryGlobalEntry => Marshal.GetFunctionPointerForDelegate(s_regGlobal);
    static IntPtr RegistryGlobalRemoveEntry => Marshal.GetFunctionPointerForDelegate(s_regRemove);
    static IntPtr XdgWmBasePingEntry => Marshal.GetFunctionPointerForDelegate(s_wmPing);
    static IntPtr ExtBackgroundEffectCapsEntry => Marshal.GetFunctionPointerForDelegate(s_extBgCaps);
    static IntPtr SeatCapabilitiesEntry => Marshal.GetFunctionPointerForDelegate(s_seatCaps);
    static IntPtr SeatNameEntry => Marshal.GetFunctionPointerForDelegate(s_seatName);
    static IntPtr PointerEnterEntry => Marshal.GetFunctionPointerForDelegate(s_ptrEnter);
    static IntPtr PointerLeaveEntry => Marshal.GetFunctionPointerForDelegate(s_ptrLeave);
    static IntPtr PointerMotionEntry => Marshal.GetFunctionPointerForDelegate(s_ptrMotion);
    static IntPtr PointerButtonEntry => Marshal.GetFunctionPointerForDelegate(s_ptrBtn);
    static IntPtr PointerAxisEntry => Marshal.GetFunctionPointerForDelegate(s_ptrAxis);
    static IntPtr PointerFrameEntry => Marshal.GetFunctionPointerForDelegate(s_ptrFrame);
    static IntPtr PointerAxisSourceEntry => Marshal.GetFunctionPointerForDelegate(s_axisSrc);
    static IntPtr PointerAxisStopEntry => Marshal.GetFunctionPointerForDelegate(s_axisStop);
    static IntPtr PointerAxisDiscreteEntry => Marshal.GetFunctionPointerForDelegate(s_axisDisc);
    static IntPtr PointerAxisValue120Entry => Marshal.GetFunctionPointerForDelegate(s_axisV120);
    static IntPtr PointerAxisRelativeDirEntry => Marshal.GetFunctionPointerForDelegate(s_axisRel);
    static IntPtr KeyboardKeymapEntry => Marshal.GetFunctionPointerForDelegate(s_kbdKeymap);
    static IntPtr KeyboardEnterEntry => Marshal.GetFunctionPointerForDelegate(s_kbdEnter);
    static IntPtr KeyboardLeaveEntry => Marshal.GetFunctionPointerForDelegate(s_kbdLeave);
    static IntPtr KeyboardKeyEntry => Marshal.GetFunctionPointerForDelegate(s_kbdKey);
    static IntPtr KeyboardModifiersEntry => Marshal.GetFunctionPointerForDelegate(s_kbdMods);
    static IntPtr KeyboardRepeatInfoEntry => Marshal.GetFunctionPointerForDelegate(s_kbdRep);
    static IntPtr DataDeviceOfferEntry => Marshal.GetFunctionPointerForDelegate(s_ddOffer);
    static IntPtr DataDeviceEnterEntry => Marshal.GetFunctionPointerForDelegate(s_ddEnter);
    static IntPtr DataDeviceLeaveEntry => Marshal.GetFunctionPointerForDelegate(s_ddLeave);
    static IntPtr DataDeviceMotionEntry => Marshal.GetFunctionPointerForDelegate(s_ddMotion);
    static IntPtr DataDeviceDropEntry => Marshal.GetFunctionPointerForDelegate(s_ddDrop);
    static IntPtr DataDeviceSelectionEntry => Marshal.GetFunctionPointerForDelegate(s_ddSel);
    static IntPtr TouchDownEntry => Marshal.GetFunctionPointerForDelegate(s_touchDown);
    static IntPtr TouchUpEntry => Marshal.GetFunctionPointerForDelegate(s_touchUp);
    static IntPtr TouchMotionEntry => Marshal.GetFunctionPointerForDelegate(s_touchMotion);
    static IntPtr TouchFrameEntry => Marshal.GetFunctionPointerForDelegate(s_touchFrame);
    static IntPtr TouchCancelEntry => Marshal.GetFunctionPointerForDelegate(s_touchCancel);
    static IntPtr TouchShapeEntry => Marshal.GetFunctionPointerForDelegate(s_touchShape);
    static IntPtr TouchOrientationEntry => Marshal.GetFunctionPointerForDelegate(s_touchOrientation);
    static IntPtr GestureSwipeBeginEntry => Marshal.GetFunctionPointerForDelegate(s_gSwipeBegin);
    static IntPtr GestureSwipeUpdateEntry => Marshal.GetFunctionPointerForDelegate(s_gSwipeUpd);
    static IntPtr GestureSwipeEndEntry => Marshal.GetFunctionPointerForDelegate(s_gSwipeEnd);
    static IntPtr GesturePinchBeginEntry => Marshal.GetFunctionPointerForDelegate(s_gPinchBegin);
    static IntPtr GesturePinchUpdateEntry => Marshal.GetFunctionPointerForDelegate(s_gPinchUpd);
    static IntPtr GesturePinchEndEntry => Marshal.GetFunctionPointerForDelegate(s_gPinchEnd);
    static IntPtr GestureHoldBeginEntry => Marshal.GetFunctionPointerForDelegate(s_gHoldBegin);
    static IntPtr GestureHoldEndEntry => Marshal.GetFunctionPointerForDelegate(s_gHoldEnd);
#endif
}

/// <summary>Main-thread dispatcher using a non-blocking <c>pipe2</c> self-wake pipe.</summary>
internal sealed unsafe class WaylandDispatcher : IDispatcher, IDisposable
{
    readonly Queue<Action> _queue = new();
    readonly int _threadId = Environment.CurrentManagedThreadId;
    readonly int _readFd;
    readonly int _writeFd;
    bool _signaled;

    public WaylandDispatcher()
    {
        int* fds = stackalloc int[2];
        if (pipe2(fds, O_NONBLOCK | O_CLOEXEC) != 0)
            throw new InvalidOperationException($"pipe2 failed (errno {Marshal.GetLastWin32Error()}).");
        _readFd = fds[0];
        _writeFd = fds[1];
    }

    public int WakeFd => _readFd;
    public bool CheckAccess() => Environment.CurrentManagedThreadId == _threadId;
    public bool HasWork { get { lock (_queue) return _queue.Count > 0; } }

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

    public void Wake()
    {
        byte b = 1;
        write(_writeFd, &b, (UIntPtr)1u);
    }

    public void ClearWake()
    {
        byte* buf = stackalloc byte[64];
        while ((long)read(_readFd, buf, (UIntPtr)64u) > 0) { }
    }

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
        close(_readFd);
        close(_writeFd);
    }
}

internal sealed unsafe class WaylandOutputState : IDisposable
{
    readonly WaylandScreens _screens;
    readonly GCHandle _selfHandle;
    IntPtr _output;
    IntPtr* _listener;

    IntPtr _logicalOutput;
    IntPtr* _logicalListener;
    Point? _logicalOrigin;
    Size? _logicalSize;
    int _x, _y, _width = 1920, _height = 1080, _scale = 1;
    bool _rotated;
    public IntPtr Handle => _output;
    public string Name => _name;
    public int Scale => _scale;
    public Point Origin => _logicalOrigin ?? new Point(_x, _y);
    string _name;
    Screen? _screen;
    readonly bool _hasDone;

    public double Scaling => _logicalSize is { } size
        ? Math.Max(1, Math.Round((_rotated ? _height : _width) * 120.0 / size.Width)) / 120
        : _scale;

    public WaylandOutputState(uint globalName, IntPtr output, WaylandScreens screens)
    {
        GlobalName = globalName;
        _name = $"Wayland-{globalName}";
        _hasDone = wl_proxy_get_version(output) >= 2;
        _output = output;
        _screens = screens;
        _selfHandle = GCHandle.Alloc(this);
        _listener = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * 6);
        _listener[0] = GeometryEntry;
        _listener[1] = ModeEntry;
        _listener[2] = DoneEntry;
        _listener[3] = ScaleEntry;
        _listener[4] = NameEntry;
        _listener[5] = DescriptionEntry;
        wl_proxy_add_listener(_output, _listener, GCHandle.ToIntPtr(_selfHandle));
    }

    public uint GlobalName { get; }
    internal int RefreshMilliHz { get; private set; }
    internal PixelSize PhysicalMillimetres { get; private set; }
    internal Rect LogicalBounds => new(Origin, _logicalSize ?? new Size(
        (float)(_rotated ? _height : _width) / _scale, (float)(_rotated ? _width : _height) / _scale));

    public void BindLogicalOutput(IntPtr manager)
    {
        // zxdg_output v3 使用 wl_output.done，wl_output v1 不具备此事件。
        if (_logicalOutput != IntPtr.Zero || (!_hasDone && wl_proxy_get_version(manager) >= 3)) return;
        _logicalOutput = MarshalConstructor(manager, ZXDG_OUTPUT_MANAGER_V1_GET_XDG_OUTPUT,
            WlProtocols.ZxdgOutputV1, wl_proxy_get_version(manager), default, WlArgument.FromPointer(_output));
        if (_logicalOutput == IntPtr.Zero) return;
        _logicalListener = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * 5);
        _logicalListener[0] = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, void>)&LogicalPosition;
        _logicalListener[1] = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, void>)&LogicalSize;
        _logicalListener[2] = DoneEntry;
        _logicalListener[3] = NameEntry;
        _logicalListener[4] = DescriptionEntry;
        wl_proxy_add_listener(_logicalOutput, _logicalListener, GCHandle.ToIntPtr(_selfHandle));
    }

    [UnmanagedCallersOnly]
    static void LogicalPosition(IntPtr data, IntPtr output, int x, int y)
    {
        if (FromData(data) is { } state) state._logicalOrigin = new Point(x, y);
    }

    [UnmanagedCallersOnly]
    static void LogicalSize(IntPtr data, IntPtr output, int width, int height)
    {
        if (FromData(data) is { } state && width > 0 && height > 0) state._logicalSize = new Size(width, height);
    }

    public Screen ToScreen(bool isPrimary)
    {
        var bounds = LogicalBounds;
        // 屏幕的桌面逻辑尺寸可包含分数缩放；窗口渲染比例仍以合成器的首选比例为准。
        double scale = Scaling;
        if (_screen is { } cached && cached.Name == _name && cached.Bounds == bounds
            && cached.Scaling == scale && cached.IsPrimary == isPrimary)
            return cached;
        return _screen = new Screen(_name, bounds, bounds, scale, isPrimary);
    }

    public void Dispose()
    {
        if (_logicalOutput != IntPtr.Zero) MarshalDestroy(_logicalOutput, ZXDG_OUTPUT_V1_DESTROY);
        if (_logicalListener != null) Marshal.FreeHGlobal((IntPtr)_logicalListener);
        if (_output != IntPtr.Zero)
        {
            if (wl_proxy_get_version(_output) >= 3) MarshalDestroy(_output, WL_OUTPUT_RELEASE);
            else wl_proxy_destroy(_output);
            _output = IntPtr.Zero;
        }
        if (_listener != null) { Marshal.FreeHGlobal((IntPtr)_listener); _listener = null; }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }

    static WaylandOutputState? FromData(IntPtr d) =>
        d != IntPtr.Zero && GCHandle.FromIntPtr(d).Target is WaylandOutputState o ? o : null;

    static void GeometryImpl(IntPtr d, IntPtr o, int x, int y, int pw, int ph, int sub, byte* make, byte* model, int tx)
    {
        if (FromData(d) is not { } s) return;
        s._x = x;
        s._y = y;
        s._rotated = (tx & 1) != 0;
        s.PhysicalMillimetres = pw > 0 && ph > 0
            ? (s._rotated ? new PixelSize(ph, pw) : new PixelSize(pw, ph))
            : default;
        if (!s._hasDone) s._screens.AddOrUpdateOutput(s);
    }
    static void ModeImpl(IntPtr d, IntPtr o, uint flags, int w, int h, int refresh)
    {
        if (FromData(d) is not { } s || (flags & 1u) == 0 || w <= 0 || h <= 0) return;
        s._width = w;
        s._height = h;
        if (s.RefreshMilliHz != refresh)
        {
            s.RefreshMilliHz = refresh;
            s._screen = null; // 只切换刷新率也需要通知屏幕观察者。
        }
        if (!s._hasDone) s._screens.AddOrUpdateOutput(s);
    }
    static void DoneImpl(IntPtr d, IntPtr o)
    {
        if (FromData(d) is { } s) s._screens.AddOrUpdateOutput(s);
    }
    static void ScaleImpl(IntPtr d, IntPtr o, int factor) { if (FromData(d) is { } s && factor > 0) s._scale = factor; }
    static void NameImpl(IntPtr d, IntPtr o, byte* name) { if (FromData(d) is { } s) s._name = PtrToStringUtf8(name) ?? "Wayland"; }
    static void DescriptionImpl(IntPtr d, IntPtr o, byte* desc) { }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly] static void GeoCb(IntPtr d, IntPtr o, int x, int y, int pw, int ph, int sub, byte* mk, byte* md, int tx) => GeometryImpl(d, o, x, y, pw, ph, sub, mk, md, tx);
    [UnmanagedCallersOnly] static void ModeCb(IntPtr d, IntPtr o, uint fl, int w, int h, int r) => ModeImpl(d, o, fl, w, h, r);
    [UnmanagedCallersOnly] static void DoneCb(IntPtr d, IntPtr o) => DoneImpl(d, o);
    [UnmanagedCallersOnly] static void ScaleCb(IntPtr d, IntPtr o, int f) => ScaleImpl(d, o, f);
    [UnmanagedCallersOnly] static void NameCb(IntPtr d, IntPtr o, byte* n) => NameImpl(d, o, n);
    [UnmanagedCallersOnly] static void DescCb(IntPtr d, IntPtr o, byte* n) => DescriptionImpl(d, o, n);

    static IntPtr GeometryEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, int, int, int, byte*, byte*, int, void>)&GeoCb;
    static IntPtr ModeEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, int, int, void>)&ModeCb;
    static IntPtr DoneEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&DoneCb;
    static IntPtr ScaleEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, void>)&ScaleCb;
    static IntPtr NameEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&NameCb;
    static IntPtr DescriptionEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&DescCb;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void GeoFn(IntPtr d, IntPtr o, int x, int y, int pw, int ph, int sub, byte* mk, byte* md, int tx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ModeFn(IntPtr d, IntPtr o, uint fl, int w, int h, int r);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DoneFn(IntPtr d, IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ScaleFn(IntPtr d, IntPtr o, int f);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void StrFn(IntPtr d, IntPtr o, byte* n);

    static readonly GeoFn s_geo = GeometryImpl;
    static readonly ModeFn s_mode = ModeImpl;
    static readonly DoneFn s_done = DoneImpl;
    static readonly ScaleFn s_scale = ScaleImpl;
    static readonly StrFn s_name = NameImpl, s_desc = DescriptionImpl;

    static IntPtr GeometryEntry => Marshal.GetFunctionPointerForDelegate(s_geo);
    static IntPtr ModeEntry => Marshal.GetFunctionPointerForDelegate(s_mode);
    static IntPtr DoneEntry => Marshal.GetFunctionPointerForDelegate(s_done);
    static IntPtr ScaleEntry => Marshal.GetFunctionPointerForDelegate(s_scale);
    static IntPtr NameEntry => Marshal.GetFunctionPointerForDelegate(s_name);
    static IntPtr DescriptionEntry => Marshal.GetFunctionPointerForDelegate(s_desc);
#endif
}

internal sealed class WaylandScreens : Screens
{
    readonly List<WaylandOutputState> _outputs = new();
    readonly List<Screen> _screens = new() { new Screen("Wayland", new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1080), 1.0, isPrimary: true) };

    public override IReadOnlyList<Screen> All => _screens;
    public override Screen Primary => _screens[0];

    public override Screen? FromWindow(WindowImpl window)
    {
        if (window is WaylandWindow { CurrentOutput: { } output })
        {
            int index = _outputs.IndexOf(output);
            if (index >= 0) return _screens[index];
        }
        return base.FromWindow(window);
    }

    public void AddOrUpdateOutput(WaylandOutputState output)
    {
        int index = _outputs.IndexOf(output);
        if (index < 0) _outputs.Add(output);
        else if (ReferenceEquals(_screens[index], output.ToScreen(index == 0))) return;
        Rebuild();
    }

    public void RemoveOutput(WaylandOutputState output)
    {
        if (_outputs.Remove(output)) Rebuild();
    }

    void Rebuild()
    {
        _screens.Clear();
        if (_outputs.Count == 0)
        {
            _screens.Add(new Screen("Wayland", new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1080), 1.0, isPrimary: true));
        }
        else
        {
            for (int i = 0; i < _outputs.Count; i++)
                _screens.Add(_outputs[i].ToScreen(i == 0));
        }
        OnChanged();
    }
}

internal sealed unsafe class WaylandClipboard : Clipboard, IDisposable
{
    readonly WaylandPlatform _platform;
    readonly GCHandle _selfHandle;
    WaylandDragDropManager.TrackedOffer? _currentOffer;
    IntPtr _currentSource;
    IntPtr* _sourceListener;
    // 本进程持有选区时按 MIME 提供的数据（文本、HTML、应用自定义格式）
    Dictionary<string, byte[]> _owned = new(StringComparer.Ordinal);

    public WaylandClipboard(WaylandPlatform platform)
    {
        _platform = platform;
        _selfHandle = GCHandle.Alloc(this);
    }

    public override ClipboardFormats SupportedFormats =>
        ClipboardFormats.Text | ClipboardFormats.Html | ClipboardFormats.Custom | ClipboardFormats.Files;

    // Prefer the original files to any bitmap preview offered by the file manager.
    static readonly string[] FileFormats = [WaylandDragDropLogic.MimeUriList, "image/png", "image/jpeg"];

    public override async Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        foreach (var format in FileFormats)
        {
            if (_currentSource != IntPtr.Zero ? !_owned.ContainsKey(format) :
                _currentOffer is not { } offer || ExactMime(offer.Metadata.Mimes, format) is null) continue;
            // Only initiate a read on the display thread, before the first asynchronous wait.
            var bytes = await GetDataAsync(format).ConfigureAwait(false);
            return DecodeFiles(format, bytes);
        }
        return Array.Empty<StorageFile>();
    }

    internal static IReadOnlyList<StorageFile> DecodeFiles(string format, byte[]? bytes)
    {
        if (bytes is not { Length: > 0 }) return Array.Empty<StorageFile>();
        if (format == WaylandDragDropLogic.MimeUriList)
            return WaylandDragDropLogic.DecodePayloadForMime(format, bytes)?.Files ?? Array.Empty<StorageFile>();
        if (format is not ("image/png" or "image/jpeg")) return Array.Empty<StorageFile>();
        var name = format == "image/png" ? "clipboard.png" : "clipboard.jpg";
        return [new VirtualStorageFile(name, () => Task.FromResult<System.IO.Stream>(
            new System.IO.MemoryStream(bytes, writable: false)), bytes.Length, format)];
    }

    public override Task<bool> SetFilesAsync(IReadOnlyList<StorageFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        string? list = WaylandDragDropLogic.BuildUriList(new DataTransfer { Files = files });
        return list is null ? Task.FromResult(false)
            : SetDataAsync(WaylandDragDropLogic.MimeUriList, Encoding.UTF8.GetBytes(list));
    }

    public void OnSelection(IntPtr proxy, WaylandDragDropManager.TrackedOffer? offer)
    {
        if (_currentOffer?.Proxy == proxy) return;
        _currentOffer?.Dispose();
        _currentOffer = offer;
    }

    internal static string? TextMime(IReadOnlyList<string> formats)
    {
        string? plain = null;
        foreach (string mime in formats)
        {
            if (string.Equals(mime, WaylandDragDropLogic.MimeTextUtf8, StringComparison.OrdinalIgnoreCase))
                return mime;
            if (mime == WaylandDragDropLogic.MimeUtf8String) plain = mime;
            else if (plain is null && mime == WaylandDragDropLogic.MimeTextPlain) plain = mime;
        }
        return plain;
    }

    static string? ExactMime(IReadOnlyList<string> formats, string wanted)
    {
        foreach (string mime in formats)
            if (string.Equals(mime, wanted, StringComparison.Ordinal)) return mime;
        return null;
    }

    public override async Task<string?> GetTextAsync()
    {
        if (_currentSource != IntPtr.Zero)
            return _owned.TryGetValue(WaylandDragDropLogic.MimeTextUtf8, out var own) ? Encoding.UTF8.GetString(own) : string.Empty;
        if (_currentOffer is not { } offer || TextMime(offer.Metadata.Mimes) is not { } mime) return null;
        var bytes = await ReceiveAsync(offer, mime, MaxTextLength * 3).ConfigureAwait(false);
        return bytes is null ? null : LimitLength(Encoding.UTF8.GetString(bytes));
    }

    public override async Task<string?> GetHtmlAsync()
    {
        if (_currentSource != IntPtr.Zero)
            return _owned.TryGetValue(WaylandDragDropLogic.MimeHtml, out var own) ? Encoding.UTF8.GetString(own) : null;
        if (_currentOffer is not { } offer || ExactMime(offer.Metadata.Mimes, WaylandDragDropLogic.MimeHtml) is not { } mime) return null;
        var bytes = await ReceiveAsync(offer, mime, MaxTextLength * 3).ConfigureAwait(false);
        return bytes is null ? null : LimitLength(Encoding.UTF8.GetString(bytes));
    }

    public override async Task<byte[]?> GetDataAsync(string format)
    {
        ValidateFormat(format);
        if (_currentSource != IntPtr.Zero)
            return _owned.TryGetValue(format, out var own) ? (byte[])own.Clone() : null;
        if (_currentOffer is not { } offer || ExactMime(offer.Metadata.Mimes, format) is not { } mime) return null;
        return await ReceiveAsync(offer, mime, MaxDataLength).ConfigureAwait(false);
    }

    Task<byte[]?> ReceiveAsync(WaylandDragDropManager.TrackedOffer offer, string mime, int maxBytes)
    {
        int* fds = stackalloc int[2];
        if (pipe2(fds, O_CLOEXEC) != 0) return Task.FromResult<byte[]?>(null);
        try
        {
            fixed (byte* p = Encoding.UTF8.GetBytes(mime + "\0"))
                MarshalVoid(offer.Proxy, WL_DATA_OFFER_RECEIVE,
                    WlArgument.FromPointer((IntPtr)p), WlArgument.FromFd(fds[1]));
            wl_display_flush(_platform.Display);
            // Keep Wayland calls on the display thread. The sender may itself need this event loop.
            int fd = fds[0];
            var task = Task.Run(() => ReadAll(fd, maxBytes));
            fds[0] = -1;
            return task;
        }
        finally
        {
            close(fds[1]);
            if (fds[0] >= 0) close(fds[0]);
        }
    }

    static byte[]? ReadAll(int fd, int maxBytes)
    {
        try
        {
            var buffer = new ArrayBufferWriter<byte>(4096);
            var pfd = new PollFd { fd = fd, events = POLLIN };
            long deadline = Environment.TickCount64 + 5000;
            while (buffer.WrittenCount < maxBytes)
            {
                if (Environment.TickCount64 >= deadline || poll(&pfd, 1, 2000) <= 0) return null;
                if ((pfd.revents & POLLIN) == 0) break;
                int count = Math.Min(4096, maxBytes - buffer.WrittenCount);
                fixed (byte* p = buffer.GetSpan(count))
                {
                    int length = (int)read(fd, p, (nuint)count);
                    if (length < 0) return null;
                    if (length == 0) break;
                    buffer.Advance(length);
                }
            }
            return buffer.WrittenSpan.ToArray();
        }
        finally { close(fd); }
    }

    static void AddText(Dictionary<string, byte[]> payload, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(LimitLength(text));
        payload[WaylandDragDropLogic.MimeTextUtf8] = bytes;
        payload[WaylandDragDropLogic.MimeTextPlain] = bytes;
        payload[WaylandDragDropLogic.MimeUtf8String] = bytes;
    }

    public override Task<bool> SetTextAsync(string text)
    {
        var payload = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        AddText(payload, text ?? string.Empty);
        return Task.FromResult(SetSelection(payload));
    }

    public override Task<bool> SetHtmlAsync(string html)
    {
        var payload = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [WaylandDragDropLogic.MimeHtml] = Encoding.UTF8.GetBytes(LimitLength(html ?? string.Empty)),
        };
        return Task.FromResult(SetSelection(payload));
    }

    public override Task<bool> SetDataAsync(string format, byte[] data, string? text = null)
    {
        ValidateFormat(format);
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > MaxDataLength) return Task.FromResult(false);
        var payload = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [format] = (byte[])data.Clone() };
        if (text is not null) AddText(payload, text);
        return Task.FromResult(SetSelection(payload));
    }

    bool SetSelection(Dictionary<string, byte[]> payload)
    {
        if (_platform.DataDeviceManager == IntPtr.Zero || _platform.DataDevice == IntPtr.Zero)
            return false;

        if (_currentSource != IntPtr.Zero)
        {
            MarshalDestroy(_currentSource, WL_DATA_SOURCE_DESTROY);
            _currentSource = IntPtr.Zero;
        }

        _currentSource = MarshalConstructor(_platform.DataDeviceManager, WL_DATA_DEVICE_MANAGER_CREATE_DATA_SOURCE,
            WlProtocols.WlDataSource, wl_proxy_get_version(_platform.DataDeviceManager));
        if (_currentSource == IntPtr.Zero) return false;
        _owned = payload;

        if (_sourceListener == null) _sourceListener = AllocSourceTable();
        wl_proxy_add_listener(_currentSource, _sourceListener, GCHandle.ToIntPtr(_selfHandle));

        foreach (string mime in payload.Keys) OfferMime(mime);

        MarshalVoid(_platform.DataDevice, WL_DATA_DEVICE_SET_SELECTION,
            WlArgument.FromPointer(_currentSource), WlArgument.FromUint(_platform.LastInputSerial));
        wl_display_flush(_platform.Display);
        return true;
    }

    void OfferMime(string mime)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(mime + "\0");
        fixed (byte* p = bytes)
            MarshalVoid(_currentSource, WL_DATA_SOURCE_OFFER, WlArgument.FromPointer((IntPtr)p));
    }

    static void SendBytes(int fd, byte[] data)
    {
        try
        {
            var pfd = new PollFd { fd = fd, events = POLLOUT };
            long deadline = Environment.TickCount64 + 5000;
            int offset = 0;
            while (offset < data.Length && Environment.TickCount64 < deadline)
            {
                if (poll(&pfd, 1, 2000) <= 0 || (pfd.revents & POLLOUT) == 0) break;
                fixed (byte* p = data)
                {
                    int written = (int)write(fd, p + offset, (nuint)Math.Min(4096, data.Length - offset));
                    if (written <= 0) break;
                    offset += written;
                }
            }
        }
        finally { close(fd); }
    }

    public void Dispose()
    {
        _currentOffer?.Dispose();
        _currentOffer = null;
        if (_currentSource != IntPtr.Zero) { MarshalDestroy(_currentSource, WL_DATA_SOURCE_DESTROY); _currentSource = IntPtr.Zero; }
        if (_sourceListener != null) { Marshal.FreeHGlobal((IntPtr)_sourceListener); _sourceListener = null; }
        if (_selfHandle.IsAllocated) _selfHandle.Free();
    }

    static IntPtr* AllocSourceTable()
    {
        var t = (IntPtr*)Marshal.AllocHGlobal(sizeof(IntPtr) * 6);
        t[0] = TargetEntry;
        t[1] = SendEntry;
        t[2] = CancelledEntry;
        t[3] = NoOpVoidEntry;
        t[4] = NoOpVoidEntry;
        t[5] = NoOpUintEntry;
        return t;
    }

    static WaylandClipboard? FromData(IntPtr d) =>
        d != IntPtr.Zero && GCHandle.FromIntPtr(d).Target is WaylandClipboard c ? c : null;

    static void TargetImpl(IntPtr d, IntPtr src, byte* mime) { }
    static void SendImpl(IntPtr d, IntPtr src, byte* mime, int fd)
    {
        if (FromData(d) is not { } clipboard || clipboard._currentSource != src)
        {
            close(fd);
            return;
        }
        string? requested = mime == null ? null : Marshal.PtrToStringUTF8((IntPtr)mime);
        if (requested is null || !clipboard._owned.TryGetValue(requested, out var data))
        {
            close(fd);
            return;
        }
        _ = Task.Run(() => SendBytes(fd, data));
    }

    static void CancelledImpl(IntPtr d, IntPtr src)
    {
        if (FromData(d) is not { } clipboard || clipboard._currentSource != src) return;
        MarshalDestroy(src, WL_DATA_SOURCE_DESTROY);
        clipboard._currentSource = IntPtr.Zero;
        clipboard._owned = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    }
    static void NoOpVoidImpl(IntPtr d, IntPtr src) { }
    static void NoOpUintImpl(IntPtr d, IntPtr src, uint action) { }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly] static void TargetCb(IntPtr d, IntPtr s, byte* m) => TargetImpl(d, s, m);
    [UnmanagedCallersOnly] static void SendCb(IntPtr d, IntPtr s, byte* m, int fd) => SendImpl(d, s, m, fd);
    [UnmanagedCallersOnly] static void CancelledCb(IntPtr d, IntPtr s) => CancelledImpl(d, s);
    [UnmanagedCallersOnly] static void NoOpVoidCb(IntPtr d, IntPtr s) => NoOpVoidImpl(d, s);
    [UnmanagedCallersOnly] static void NoOpUintCb(IntPtr d, IntPtr s, uint a) => NoOpUintImpl(d, s, a);
    static IntPtr TargetEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&TargetCb;
    static IntPtr SendEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, int, void>)&SendCb;
    static IntPtr CancelledEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&CancelledCb;
    static IntPtr NoOpVoidEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&NoOpVoidCb;
    static IntPtr NoOpUintEntry => (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&NoOpUintCb;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void TargetFn(IntPtr d, IntPtr s, byte* m);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void SendFn(IntPtr d, IntPtr s, byte* m, int fd);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void CancelFn(IntPtr d, IntPtr s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void UintFn(IntPtr d, IntPtr s, uint a);
    static readonly TargetFn s_target = TargetImpl;
    static readonly SendFn s_send = SendImpl;
    static readonly CancelFn s_cancel = CancelledImpl, s_noopVoid = NoOpVoidImpl;
    static readonly UintFn s_noopUint = NoOpUintImpl;
    static IntPtr TargetEntry => Marshal.GetFunctionPointerForDelegate(s_target);
    static IntPtr SendEntry => Marshal.GetFunctionPointerForDelegate(s_send);
    static IntPtr CancelledEntry => Marshal.GetFunctionPointerForDelegate(s_cancel);
    static IntPtr NoOpVoidEntry => Marshal.GetFunctionPointerForDelegate(s_noopVoid);
    static IntPtr NoOpUintEntry => Marshal.GetFunctionPointerForDelegate(s_noopUint);
#endif
}

/// <summary>
/// Wayland 的系统外观：优先读取 xdg-desktop-portal Settings（深浅色、强调色、高对比、动效，并随桌面设置实时变化），
/// 没有 portal 时退回环境变量 <c>GTK_THEME</c>（名称含 dark）与 <c>AWAUI_REDUCED_MOTION</c>。环境变量
/// <c>AWAUI_REDUCED_MOTION</c> 始终优先于桌面设置。
/// </summary>
internal sealed class WaylandSettingsPreference : PlatformSettings, IAppearancePreference, IReducedMotionPreference, IDisposable
{
    readonly bool _envDark;
    readonly bool? _envReducedMotion;
    LinuxPortalSettings? _portal;
    Action<Action>? _post;

    public WaylandSettingsPreference()
    {
        string? gtkTheme = Environment.GetEnvironmentVariable("GTK_THEME");
        _envDark = !string.IsNullOrEmpty(gtkTheme) &&
            gtkTheme!.IndexOf("dark", StringComparison.OrdinalIgnoreCase) >= 0;

        string? reduced = Environment.GetEnvironmentVariable("AWAUI_REDUCED_MOTION");
        if (!string.IsNullOrEmpty(reduced))
            _envReducedMotion = string.Equals(reduced, "1", StringComparison.Ordinal) ||
                string.Equals(reduced, "true", StringComparison.OrdinalIgnoreCase);

        PrefersDark = _envDark;
        PrefersReducedMotion = _envReducedMotion ?? false;
    }

    /// <summary>接入 portal：<paramref name="post"/> 把变化通知切回 UI 线程。没有 portal 时保持环境变量的值。</summary>
    public void AttachPortal(LinuxPortalSettings? portal, Action<Action> post)
    {
        if (portal is null) return;
        _portal = portal;
        _post = post;
        Refresh(raise: false);
        portal.Changed += () => _post?.Invoke(() => Refresh(raise: true));
    }

    /// <summary>portal 在首帧之后才就绪：把与环境变量默认值不同的设置作为变化通知出去。</summary>
    public void NotifyAttachedLate()
    {
        bool dark = PrefersDark, reduced = PrefersReducedMotion;
        PrefersDark = _envDark;
        PrefersReducedMotion = _envReducedMotion ?? false;
        _accent = null;
        _highContrast = false;
        if (_portal is not null) Refresh(raise: true);
        else { PrefersDark = dark; PrefersReducedMotion = reduced; }
    }

    void Refresh(bool raise)
    {
        if (_portal is not { } portal) return;
        bool dark = portal.PrefersDark ?? _envDark;
        bool reduced = _envReducedMotion ?? portal.PrefersReducedMotion ?? false;
        bool settingsChanged = portal.AccentColor != _accent || portal.HighContrast != _highContrast;
        _accent = portal.AccentColor;
        _highContrast = portal.HighContrast;

        bool darkChanged = dark != PrefersDark;
        bool motionChanged = reduced != PrefersReducedMotion;
        PrefersDark = dark;
        PrefersReducedMotion = reduced;
        if (!raise) return;
        if (darkChanged) PrefersDarkChanged?.Invoke(dark);
        if (motionChanged) PrefersReducedMotionChanged?.Invoke(reduced);
        if (darkChanged || motionChanged || settingsChanged) OnChanged();
    }

    Color? _accent;
    bool _highContrast;

    public override Color? AccentColor => _accent;
    public override bool HighContrast => _highContrast;

    public bool PrefersDark { get; private set; }
    public bool PrefersReducedMotion { get; private set; }

    public event Action<bool>? PrefersDarkChanged;
    public event Action<bool>? PrefersReducedMotionChanged;

    public void Dispose()
    {
        _post = null;
        _portal?.Dispose();
        _portal = null;
    }
}

/// <summary><see cref="CursorShape"/> 到 <c>wp_cursor_shape_device_v1.shape</c> 枚举值的映射。</summary>
internal static class WaylandCursorShapes
{
    public static uint ToProtocol(CursorShape shape) => shape switch
    {
        CursorShape.IBeam => 9,             // text
        CursorShape.Hand => 4,              // pointer
        CursorShape.Crosshair => 8,         // crosshair
        CursorShape.ResizeHorizontal => 26, // ew_resize
        CursorShape.ResizeVertical => 27,   // ns_resize
        CursorShape.Wait => 6,              // wait
        CursorShape.NotAllowed => 15,       // not_allowed
        CursorShape.ResizeNwse => 29,       // nwse_resize
        CursorShape.ResizeNesw => 28,       // nesw_resize
        CursorShape.Move => 13,             // move
        _ => 1,                             // default
    };
}
