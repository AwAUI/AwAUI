using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS NEXT / OpenHarmony 平台后端（支持 UIAbility 主窗口、多 <c>SubWindow</c> 与多物理显示器）。
/// <para>
/// 主线程调度由鸿蒙主事件循环（ArkTS UI 线程 / libuv <c>uv_async</c>）驱动：后台线程 <see cref="IDispatcher.Post"/>
/// 入队后经 <see cref="OhosHostBridge.RequestWakeup"/> 唤醒宿主，宿主在主线程调用 <see cref="DrainDispatcher"/> 执行。
/// </para>
/// </summary>
public sealed class OhosPlatform : PlatformBackend, IDisposable
{
    readonly OhosHostBridge _hostBridge;
    readonly OhosDispatcher _dispatcher;
    readonly OhosScreens _screens;
    readonly OhosClipboard _clipboard;
    readonly OhosStorageProvider _storageProvider;
    readonly OhosLauncher _launcher;
    readonly OhosBackButtonService _backButton;
    readonly OhosHapticsService _haptics;
    readonly OhosShareService _share;
    readonly OhosAppActivationService _activation;
    readonly OhosSystemBarsService _systemBars;
    readonly OhosPlatformSettings _settings;
    readonly OhosAppearancePreference _appearance;
    readonly OhosReducedMotionPreference _reducedMotion;
    readonly OhosTrayIconProvider _trayIconProvider;
    readonly OhosNotificationService _notifications;
    readonly OhosDialogService _dialogs;
    readonly object _windowsLock = new();
    readonly Dictionary<int, OhosWindow> _windowsById = new();
    readonly List<OhosWindow> _windowsOrder = new();
    OhosDeviceType _deviceType = OhosDeviceType.Phone;
    OhosWindow? _mainWindow;
    int _nextWindowId;
    bool _disposed;

    public OhosPlatform(OhosHostBridge? hostBridge = null, int initialPixelWidth = 1080, int initialPixelHeight = 2340, double initialDensity = 3.0)
    {
        _hostBridge = hostBridge ?? new DefaultOhosHostBridge();
        _dispatcher = new OhosDispatcher(_hostBridge);
        (_hostBridge as Interop.OhosHostCallbacksBridge)?.BindDispatcher(_dispatcher);
        _screens = new OhosScreens(initialPixelWidth, initialPixelHeight, initialDensity);
        _clipboard = new OhosClipboard(_hostBridge);
        _storageProvider = new OhosStorageProvider(_hostBridge);
        _launcher = new OhosLauncher(_hostBridge);
        _backButton = new OhosBackButtonService();
        _haptics = new OhosHapticsService(_hostBridge);
        _share = new OhosShareService(_hostBridge);
        _activation = new OhosAppActivationService();
        _systemBars = new OhosSystemBarsService(_hostBridge);
        _settings = new OhosPlatformSettings();
        _appearance = new OhosAppearancePreference();
        _reducedMotion = new OhosReducedMotionPreference();
        _trayIconProvider = new OhosTrayIconProvider(_hostBridge);
        _notifications = new OhosNotificationService(_hostBridge, _dispatcher);
        _dialogs = new OhosDialogService(_hostBridge, _dispatcher);
    }

    /// <summary>宿主 ArkTS / NAPI 桥接实例。</summary>
    public OhosHostBridge HostBridge => _hostBridge;

    /// <summary>鸿蒙 PC / 2-in-1 系统托盘图标工厂（与 <c>GetService&lt;TrayIconProvider&gt;()</c> 返回同一实例）。</summary>
    public OhosTrayIconProvider TrayIconProvider => _trayIconProvider;

    /// <summary>鸿蒙系统通知服务（与 <c>GetService&lt;NotificationService&gt;()</c> 返回同一实例）。</summary>
    public OhosNotificationService NotificationService => _notifications;

    public override NotificationService? Notifications => _notifications;

    /// <summary>鸿蒙原生消息框服务（与 <c>GetService&lt;DialogService&gt;()</c> 返回同一实例）。</summary>
    public OhosDialogService DialogService => _dialogs;

    /// <summary>主窗口（<c>WindowId == 0</c>）；未创建或已关闭时为 null。</summary>
    public OhosWindow? MainWindow
    {
        get { lock (_windowsLock) return _mainWindow; }
    }

    /// <summary>当前活跃根窗口：优先返回存活的 <see cref="MainWindow"/>，否则返回首个存活窗口，全部关闭时为 null。</summary>
    public OhosWindow? CurrentWindow
    {
        get
        {
            lock (_windowsLock)
                return _mainWindow ?? (_windowsOrder.Count > 0 ? _windowsOrder[0] : null);
        }
    }

    /// <summary>当前存活的全部窗口快照（按创建顺序，含主窗口与子窗口）。</summary>
    public IReadOnlyList<OhosWindow> Windows
    {
        get { lock (_windowsLock) return _windowsOrder.ToArray(); }
    }

    /// <summary>按 <see cref="OhosWindow.WindowId"/> 查找存活窗口；不存在时返回 null。</summary>
    public OhosWindow? FindWindow(int windowId)
    {
        lock (_windowsLock)
            return _windowsById.TryGetValue(windowId, out var window) ? window : null;
    }

    /// <summary>当前运行的鸿蒙设备形态（默认 <see cref="OhosDeviceType.Phone"/>）。</summary>
    public OhosDeviceType DeviceType => _deviceType;

    /// <summary>设备形态变化通知（通常由宿主在启动时根据 <c>deviceInfo.deviceType</c> 报告）。</summary>
    public event Action<OhosDeviceType>? DeviceTypeChanged;

    public override string Name => "HarmonyOS";
    public override IDispatcher Dispatcher => _dispatcher;
    public override Clipboard? Clipboard => _clipboard;
    public override Screens? Screens => _screens;
    public override StorageProvider? StorageProvider => _storageProvider;
    public override Launcher? Launcher => _launcher;

    public override T? GetService<T>() where T : class
    {
        if (typeof(T) == typeof(Clipboard)) return _clipboard as T;
        if (typeof(T) == typeof(Screens)) return _screens as T;
        if (typeof(T) == typeof(StorageProvider)) return _storageProvider as T;
        if (typeof(T) == typeof(Launcher)) return _launcher as T;
        if (typeof(T) == typeof(IBackButtonService)) return _backButton as T;
        if (typeof(T) == typeof(IHapticsService)) return _haptics as T;
        if (typeof(T) == typeof(IShareService)) return _share as T;
        if (typeof(T) == typeof(IAppActivationService)) return _activation as T;
        if (typeof(T) == typeof(ISystemBarsService)) return _systemBars as T;
        if (typeof(T) == typeof(PlatformSettings)) return _settings as T;
        if (typeof(T) == typeof(IAppearancePreference)) return _appearance as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return _reducedMotion as T;
        if (typeof(T) == typeof(TrayIconProvider)) return _trayIconProvider as T;
        if (typeof(T) == typeof(NotificationService)) return _notifications as T;
        if (typeof(T) == typeof(DialogService)) return _dialogs as T;
        return null;
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        var effectiveOptions = options ?? new WindowOptions();
        OhosWindow window;
        OhosWindow? ownerWindow;
        int windowId;

        lock (_windowsLock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(OhosPlatform));
            windowId = _nextWindowId++;
            ownerWindow = windowId > 0
                ? (effectiveOptions.Owner as OhosWindow) ?? _mainWindow
                : null;
            window = new OhosWindow(this, windowId, ownerWindow, effectiveOptions);
            _windowsById[windowId] = window;
            _windowsOrder.Add(window);
            if (windowId == 0)
                _mainWindow = window;
        }

        if (window.IsSubWindow)
        {
            var request = new OhosSubWindowRequest(
                windowId: windowId,
                name: $"awaui_subwin_{windowId}",
                title: effectiveOptions.Title ?? string.Empty,
                sizeDip: window.ClientSize,
                positionDip: effectiveOptions.Position,
                decorEnabled: effectiveOptions.Decorations == WindowDecorations.System,
                transparentBackground: effectiveOptions.TransparentBackground,
                isModal: effectiveOptions.IsModal,
                topmost: effectiveOptions.Topmost,
                backdrop: window.WindowBackdrop,
                cornerRadiusDip: null,
                shadowRadiusPx: null,
                ownerWindowId: ownerWindow?.WindowId ?? -1);
            _hostBridge.CreateSubWindow(request);
            if (effectiveOptions.State != WindowState.Normal)
                window.SetWindowState(effectiveOptions.State);
        }
        else
        {
            window.ApplyInitialMainWindowOptions(effectiveOptions);
        }

        return window;
    }

    /// <summary>鸿蒙主事件循环由系统 UIAbility / libuv 托管，此方法为空操作。</summary>
    public override void Run() { }

    public override void Exit() => _hostBridge.ExitApplication();

    internal OhosDispatcher DispatcherInternal => _dispatcher;
    internal OhosScreens ScreensInternal => _screens;
    internal OhosAppearancePreference Appearance => _appearance;
    internal OhosReducedMotionPreference ReducedMotion => _reducedMotion;
    internal OhosBackButtonService BackButtonService => _backButton;
    internal OhosHapticsService HapticsService => _haptics;
    internal OhosShareService ShareService => _share;
    internal OhosAppActivationService ActivationService => _activation;
    internal OhosSystemBarsService SystemBarsService => _systemBars;

    /// <summary>在鸿蒙主线程排空通过 <see cref="Dispatcher"/> 投递的全部待执行回调；返回实际执行数量。</summary>
    public int DrainDispatcher() => _dispatcher.Drain();

    /// <summary>更新当前运行的鸿蒙设备形态（如手机、平板、2-in-1 桌面设备），并同步指针精确度偏好。</summary>
    public void NotifyDeviceTypeChanged(OhosDeviceType deviceType)
    {
        if (_deviceType == deviceType) return;
        _deviceType = deviceType;
        _settings.UpdateDeviceType(deviceType);
        DeviceTypeChanged?.Invoke(deviceType);
    }

    /// <summary>更新系统配置（深色模式、字体缩放、减弱动效、高对比度、强调色、屏幕尺寸/DPI）。</summary>
    public void NotifyConfigurationChanged(
        bool? prefersDark = null,
        double? fontScale = null,
        bool? prefersReducedMotion = null,
        bool? highContrast = null,
        Color? accentColor = null,
        int? pixelWidth = null,
        int? pixelHeight = null,
        double? density = null)
    {
        if (prefersDark.HasValue) _appearance.Update(prefersDark.Value);
        if (prefersReducedMotion.HasValue) _reducedMotion.Update(prefersReducedMotion.Value);
        if (fontScale.HasValue || highContrast.HasValue || accentColor.HasValue)
            _settings.Update(fontScale, highContrast, accentColor);
        if (pixelWidth.HasValue && pixelHeight.HasValue)
            _screens.UpdateMetrics(pixelWidth.Value, pixelHeight.Value, density ?? _screens.Primary.Scaling);
    }

    /// <summary>向应用唤起服务派发来自 <c>UIAbility.onCreate/onNewWant</c> 的 URI（Deep Link / App Linking）。</summary>
    public void NotifyWantUri(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString)) return;
        if (!Uri.TryCreate(uriString, UriKind.Absolute, out var uri)) return;
        _activation.Notify(new AppActivationArgs(AppActivationKind.Uri, uri: uri));
    }

    /// <summary>向应用唤起服务派发来自 <c>UIAbility.onCreate/onNewWant</c> 的文件打开请求。</summary>
    public void NotifyWantFiles(IReadOnlyList<StorageFile> files)
    {
        if (files is null || files.Count == 0) return;
        _activation.Notify(new AppActivationArgs(AppActivationKind.File, files: files));
    }

    /// <summary>更新多物理显示器拓扑（如笔记本内置屏 + 外接 4K 显示器），同步 <see cref="Screens"/> 并触发 <see cref="Screens.Changed"/>。</summary>
    public void NotifyDisplaysChanged(IReadOnlyList<OhosDisplayInfo> displays) =>
        _screens.UpdateDisplays(displays);

    /// <summary>由宿主 <c>EntryAbility</c> / 页面 <c>onBackPress</c> 调用；返回 true 表示框架已消费。</summary>
    public bool HandleBackPressed()
    {
        var window = CurrentWindow;
        if (window is not null)
            return window.HandleBackPressed();
        return _backButton.DispatchBackPressed();
    }

    internal void DetachWindow(OhosWindow window)
    {
        bool removed;
        lock (_windowsLock)
        {
            removed = _windowsById.Remove(window.WindowId);
            if (removed)
                _windowsOrder.Remove(window);
            if (ReferenceEquals(_mainWindow, window))
                _mainWindow = null;
        }

        if (removed && window.IsSubWindow)
            _hostBridge.DestroySubWindow(window.WindowId);
    }

    public void Dispose()
    {
        OhosWindow[] snapshot;
        lock (_windowsLock)
        {
            if (_disposed) return;
            _disposed = true;
            snapshot = _windowsOrder.ToArray();
        }

        for (int i = snapshot.Length - 1; i >= 0; i--)
        {
            if (snapshot[i].IsSubWindow)
                snapshot[i].Dispose();
        }
        for (int i = snapshot.Length - 1; i >= 0; i--)
        {
            if (!snapshot[i].IsSubWindow)
                snapshot[i].Dispose();
        }
        _trayIconProvider.DisposeAll();
        _notifications.Dispose();
        _dialogs.CompleteAllAsDismissed();
        if (_hostBridge is Interop.OhosHostCallbacksBridge callbacks)
            Interop.OhosFilePicker.Cancel(callbacks);
    }
}

/// <summary>鸿蒙主线程调度器：跨线程投递到并发队列，通过宿主桥唤醒主事件循环排空。</summary>
public sealed class OhosDispatcher : IDispatcher
{
    readonly OhosHostBridge _hostBridge;
    readonly ConcurrentQueue<Action> _queue = new();
    int _mainThreadId;
    int _wakeupPending;

    internal OhosDispatcher(OhosHostBridge hostBridge)
    {
        _hostBridge = hostBridge;
        _mainThreadId = Environment.CurrentManagedThreadId;
    }

    /// <summary>显式绑定鸿蒙主线程 ID（当构造与主循环在不同线程时由宿主调用）。</summary>
    public void AttachMainThread() =>
        Volatile.Write(ref _mainThreadId, Environment.CurrentManagedThreadId);

    public bool CheckAccess() =>
        Environment.CurrentManagedThreadId == Volatile.Read(ref _mainThreadId);

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        _queue.Enqueue(action);
        if (Interlocked.Exchange(ref _wakeupPending, 1) == 0)
            _hostBridge.RequestWakeup();
    }

    /// <summary>排空队列中的所有回调；必须由宿主在主线程调用。</summary>
    public int Drain()
    {
        Volatile.Write(ref _mainThreadId, Environment.CurrentManagedThreadId);
        Interlocked.Exchange(ref _wakeupPending, 0);
        int count = 0;
        while (_queue.TryDequeue(out var action))
        {
            action();
            count++;
        }
        return count;
    }
}

/// <summary>鸿蒙显示器信息：根据物理分辨率、密度与安全区动态计算 <see cref="Screen.WorkingArea"/>，并支持多物理显示器拓扑。</summary>
internal sealed class OhosScreens : Screens
{
    Screen _primary;
    Screen[] _all;
    int _primaryIndex;
    int _pixelWidth;
    int _pixelHeight;
    double _density;
    Thickness _safeArea;
    bool _hasExplicitDisplays;

    public OhosScreens(int pixelWidth, int pixelHeight, double density)
    {
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        _density = OhosInputMapping.NormalizeScale(density);
        _primary = BuildPrimary();
        _all = new[] { _primary };
        _primaryIndex = 0;
    }

    public override IReadOnlyList<Screen> All => _all;
    public override Screen Primary => _primary;

    public void UpdateMetricsFromWindow(int pixelWidth, int pixelHeight, double density)
    {
        if (_hasExplicitDisplays) return;
        UpdateMetrics(pixelWidth, pixelHeight, density);
    }

    public void UpdateMetrics(int pixelWidth, int pixelHeight, double density)
    {
        int w = Math.Max(1, pixelWidth);
        int h = Math.Max(1, pixelHeight);
        double s = OhosInputMapping.NormalizeScale(density);
        if (w == _pixelWidth && h == _pixelHeight && Math.Abs(s - _density) < 1e-6)
            return;
        _pixelWidth = w;
        _pixelHeight = h;
        _density = s;
        if (_hasExplicitDisplays)
        {
            var bounds = new Rect(_primary.Bounds.X, _primary.Bounds.Y, (float)(_pixelWidth / _density), (float)(_pixelHeight / _density));
            var workingArea = OhosInputMapping.CalculateWorkingArea(bounds, _safeArea);
            _primary = new Screen(_primary.Name, bounds, workingArea, _density, isPrimary: true);
            var next = (Screen[])_all.Clone();
            next[_primaryIndex] = _primary;
            _all = next;
            OnChanged();
            return;
        }
        Rebuild();
    }

    public void UpdateSafeArea(Thickness safeArea)
    {
        if (safeArea == _safeArea) return;
        _safeArea = safeArea;
        if (_hasExplicitDisplays)
        {
            var workingArea = OhosInputMapping.CalculateWorkingArea(_primary.Bounds, _safeArea);
            _primary = new Screen(_primary.Name, _primary.Bounds, workingArea, _primary.Scaling, isPrimary: true);
            var next = (Screen[])_all.Clone();
            next[_primaryIndex] = _primary;
            _all = next;
            OnChanged();
            return;
        }
        Rebuild();
    }

    public void UpdateDisplays(IReadOnlyList<OhosDisplayInfo> displays)
    {
        if (displays is null || displays.Count == 0) return;

        int primaryIndex = -1;
        for (int i = 0; i < displays.Count; i++)
        {
            if (displays[i].IsPrimary)
            {
                primaryIndex = i;
                break;
            }
        }
        if (primaryIndex < 0)
            primaryIndex = 0;

        var screens = new Screen[displays.Count];
        for (int i = 0; i < displays.Count; i++)
        {
            var info = displays[i];
            bool isPrimary = i == primaryIndex;
            string name = string.IsNullOrWhiteSpace(info.Name)
                ? $"HarmonyOS Display {info.DisplayId}"
                : info.Name;
            int pxW = Math.Max(1, info.PixelWidth);
            int pxH = Math.Max(1, info.PixelHeight);
            double density = OhosInputMapping.NormalizeScale(info.Density);
            float widthDip = (float)(pxW / density);
            float heightDip = (float)(pxH / density);

            Rect bounds;
            Rect workingArea;
            if (info.WorkingAreaDip.Width > 0 && info.WorkingAreaDip.Height > 0)
            {
                float originX = (info.WorkingAreaDip.X < 0 || info.WorkingAreaDip.X + info.WorkingAreaDip.Width > widthDip + 1f)
                    ? info.WorkingAreaDip.X
                    : 0f;
                float originY = (info.WorkingAreaDip.Y < 0 || info.WorkingAreaDip.Y + info.WorkingAreaDip.Height > heightDip + 1f)
                    ? info.WorkingAreaDip.Y
                    : 0f;
                bounds = new Rect(originX, originY, widthDip, heightDip);
                workingArea = info.WorkingAreaDip;
            }
            else
            {
                bounds = new Rect(0, 0, widthDip, heightDip);
                workingArea = isPrimary
                    ? OhosInputMapping.CalculateWorkingArea(bounds, _safeArea)
                    : bounds;
            }

            screens[i] = new Screen(name, bounds, workingArea, density, isPrimary: isPrimary);
            if (isPrimary)
            {
                _pixelWidth = pxW;
                _pixelHeight = pxH;
                _density = density;
            }
        }

        _primaryIndex = primaryIndex;
        _primary = screens[primaryIndex];
        _all = screens;
        _hasExplicitDisplays = true;
        OnChanged();
    }

    void Rebuild()
    {
        _primary = BuildPrimary();
        _all = new[] { _primary };
        _primaryIndex = 0;
        OnChanged();
    }

    Screen BuildPrimary()
    {
        var bounds = new Rect(0, 0, (float)(_pixelWidth / _density), (float)(_pixelHeight / _density));
        var workingArea = OhosInputMapping.CalculateWorkingArea(bounds, _safeArea);
        return new Screen("HarmonyOS Display", bounds, workingArea, _density, isPrimary: true);
    }
}

/// <summary>鸿蒙剪贴板（经 <see cref="OhosHostBridge"/> 桥接 <c>@ohos.pasteboard</c>，统一做长度限制与换行规范化）。</summary>
internal sealed class OhosClipboard : Clipboard
{
    readonly OhosHostBridge _hostBridge;

    public OhosClipboard(OhosHostBridge hostBridge) => _hostBridge = hostBridge;

    public override ClipboardFormats SupportedFormats => _hostBridge is Interop.OhosHostCallbacksBridge callbacks
        ? callbacks.ClipboardCapabilities : ClipboardFormats.Text | ClipboardFormats.Html;

    public override bool IsSupported => SupportedFormats != ClipboardFormats.None;

    public override async Task<string?> GetTextAsync()
    {
        string? raw = await _hostBridge.GetClipboardTextAsync().ConfigureAwait(false);
        if (raw is null) return null;
        return NormalizeNewlines(LimitLength(raw));
    }

    public override Task<bool> SetTextAsync(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return _hostBridge.SetClipboardTextAsync(LimitLength(text));
    }

    public override async Task<string?> GetHtmlAsync()
    {
        string? raw = await _hostBridge.GetClipboardHtmlAsync().ConfigureAwait(false);
        return raw is null ? null : LimitLength(raw);
    }

    public override Task<bool> SetHtmlAsync(string html)
    {
        if (html is null) throw new ArgumentNullException(nameof(html));
        return _hostBridge.SetClipboardHtmlAsync(LimitLength(html));
    }

    public override Task<bool> ClearAsync() => _hostBridge.ClearClipboardAsync();
}

/// <summary>鸿蒙文件与目录选择器（桥接 ArkTS <c>DocumentViewPicker</c> 并支持沙箱绝对路径直接访问）。</summary>
internal sealed class OhosStorageProvider : StorageProvider
{
    readonly OhosHostBridge _hostBridge;

    public OhosStorageProvider(OhosHostBridge hostBridge) => _hostBridge = hostBridge;

    public override FilePickerCapabilities Capabilities => _hostBridge switch
    {
        Interop.OhosHostCallbacksBridge callbacks => callbacks.PickerCapabilities,
        DefaultOhosHostBridge => FilePickerCapabilities.None,
        _ => base.Capabilities,
    };

    public override bool IsSupported => Capabilities != FilePickerCapabilities.None;

    public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) =>
        _hostBridge.OpenFilesAsync(options ?? new FilePickerOptions());

    public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options) =>
        _hostBridge.SaveFileAsync(options ?? new FilePickerOptions());

    public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) =>
        _hostBridge.OpenFolderAsync(options ?? new FilePickerOptions());

    public override Task<StorageFile?> TryGetFileFromPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Task.FromResult<StorageFile?>(null);
        return Task.FromResult<StorageFile?>(new OhosStorageFile(path));
    }

    public override Task<StorageFolder?> TryGetFolderFromPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return Task.FromResult<StorageFolder?>(null);
        return Task.FromResult<StorageFolder?>(new OhosStorageFolder(path));
    }
}

/// <summary>鸿蒙外部链接与文件拉起服务（强制通过 <see cref="MobileLauncherValidation"/> 白名单校验）。</summary>
internal sealed class OhosLauncher : Launcher
{
    readonly OhosHostBridge _hostBridge;

    public OhosLauncher(OhosHostBridge hostBridge) => _hostBridge = hostBridge;

    public override bool CanLaunchUri(Uri? uri) => MobileLauncherValidation.CanLaunchUri(uri);

    public override Task<bool> LaunchUriAsync(Uri uri)
    {
        if (!CanLaunchUri(uri)) return Task.FromResult(false);
        return _hostBridge.LaunchUriAsync(uri);
    }

    public override Task<bool> LaunchFileAsync(StorageFile file)
    {
        if (file is null) return Task.FromResult(false);
        return _hostBridge.LaunchFileAsync(file);
    }

    public override Task<bool> LaunchFolderAsync(StorageFolder folder)
    {
        if (folder is null) return Task.FromResult(false);
        return _hostBridge.LaunchFolderAsync(folder);
    }
}

internal sealed class OhosBackButtonService : IBackButtonService
{
    public event Action? BackRequested;

    public bool DispatchBackPressed()
    {
        var handler = BackRequested;
        if (handler is null) return false;
        handler();
        return true;
    }
}

internal sealed class OhosHapticsService : IHapticsService
{
    readonly OhosHostBridge _hostBridge;
    public OhosHapticsService(OhosHostBridge hostBridge) => _hostBridge = hostBridge;
    public void Perform(HapticFeedbackKind kind) => _hostBridge.PerformHaptics(kind);
}

internal sealed class OhosShareService : IShareService
{
    readonly OhosHostBridge _hostBridge;
    public OhosShareService(OhosHostBridge hostBridge) => _hostBridge = hostBridge;

    public bool IsSupported => _hostBridge.SupportsShare;

    public Task<bool> ShareAsync(ShareRequest request)
    {
        if (request is null || request.IsEmpty) return Task.FromResult(false);
        return _hostBridge.ShareAsync(request);
    }
}

internal sealed class OhosAppActivationService : IAppActivationService
{
    AppActivationArgs? _initial;
    public AppActivationArgs? InitialActivation => _initial;
    public event Action<AppActivationArgs>? Activated;

    public void Notify(AppActivationArgs args)
    {
        if (args is null) return;
        _initial ??= args;
        Activated?.Invoke(args);
    }
}

internal sealed class OhosSystemBarsService : ISystemBarsService
{
    readonly OhosHostBridge _hostBridge;
    SystemBarStyle _statusBarStyle = SystemBarStyle.Default;
    SystemBarStyle _navigationBarStyle = SystemBarStyle.Default;
    bool _isStatusBarVisible = true;
    bool _isNavigationBarVisible = true;

    public OhosSystemBarsService(OhosHostBridge hostBridge) => _hostBridge = hostBridge;

    public SystemBarStyle StatusBarStyle => _statusBarStyle;
    public SystemBarStyle NavigationBarStyle => _navigationBarStyle;

    public bool IsStatusBarVisible
    {
        get => _isStatusBarVisible;
        set { if (_isStatusBarVisible != value) { _isStatusBarVisible = value; Apply(); } }
    }

    public bool IsNavigationBarVisible
    {
        get => _isNavigationBarVisible;
        set { if (_isNavigationBarVisible != value) { _isNavigationBarVisible = value; Apply(); } }
    }

    public void SetStatusBarStyle(SystemBarStyle style)
    {
        if (_statusBarStyle == style) return;
        _statusBarStyle = style;
        Apply();
    }

    public void SetNavigationBarStyle(SystemBarStyle style)
    {
        if (_navigationBarStyle == style) return;
        _navigationBarStyle = style;
        Apply();
    }

    public void Apply() =>
        _hostBridge.ApplySystemBars(new OhosSystemBarsState(
            _statusBarStyle, _navigationBarStyle, _isStatusBarVisible, _isNavigationBarVisible));
}

internal sealed class OhosPlatformSettings : PlatformSettings
{
    double _fontScale = 1.0;
    bool _highContrast;
    Color? _accentColor;
    OhosDeviceType _deviceType = OhosDeviceType.Phone;

    public override double FontScale => _fontScale;
    public override bool HighContrast => _highContrast;
    public override Color? AccentColor => _accentColor;
    public override PointerCapability PrimaryPointerCapability =>
        _deviceType == OhosDeviceType.TwoInOne ? PointerCapability.Fine : PointerCapability.Coarse;
    public override PointerCapability AnyPointerCapability =>
        _deviceType == OhosDeviceType.TwoInOne ? PointerCapability.Fine : PointerCapability.Coarse;

    public void UpdateDeviceType(OhosDeviceType deviceType)
    {
        if (_deviceType == deviceType) return;
        var prevPrimary = PrimaryPointerCapability;
        _deviceType = deviceType;
        if (PrimaryPointerCapability != prevPrimary)
            OnChanged();
    }

    public void Update(double? fontScale, bool? highContrast, Color? accentColor)
    {
        bool changed = false;
        if (fontScale.HasValue)
        {
            double normalized = OhosInputMapping.ClampFontScale(fontScale.Value);
            if (Math.Abs(normalized - _fontScale) > 1e-4)
            {
                _fontScale = normalized;
                changed = true;
            }
        }
        if (highContrast.HasValue && highContrast.Value != _highContrast)
        {
            _highContrast = highContrast.Value;
            changed = true;
        }
        if (accentColor.HasValue && !Nullable.Equals(accentColor, _accentColor))
        {
            _accentColor = accentColor;
            changed = true;
        }
        if (changed) OnChanged();
    }
}

internal sealed class OhosAppearancePreference : IAppearancePreference
{
    bool _prefersDark;
    public bool PrefersDark => _prefersDark;
    public event Action<bool>? PrefersDarkChanged;

    public void Update(bool prefersDark)
    {
        if (_prefersDark == prefersDark) return;
        _prefersDark = prefersDark;
        PrefersDarkChanged?.Invoke(prefersDark);
    }
}

internal sealed class OhosReducedMotionPreference : IReducedMotionPreference
{
    bool _prefersReducedMotion;
    public bool PrefersReducedMotion => _prefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    public void Update(bool prefersReducedMotion)
    {
        if (_prefersReducedMotion == prefersReducedMotion) return;
        _prefersReducedMotion = prefersReducedMotion;
        PrefersReducedMotionChanged?.Invoke(prefersReducedMotion);
    }
}
