using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>
/// 应用面向的平台服务统一入口（design/04「平台服务」）。窗口（<c>Window.Platform</c>）、组件（<c>Component.Platform</c>）、
/// <c>Application.Current.Platform</c> 与 DI 容器拿到的都是这个类型，取代 <see cref="PlatformBackend.GetService{T}"/>、
/// <see cref="WindowImpl.GetFeature{T}"/>、窗口属性与静态单例等多条获取途径。
/// <para>规则：</para>
/// <list type="bullet">
/// <item>服务属性永不为 null。平台不支持时返回 <c>IsSupported == false</c> 的占位实现：调用返回 false / null / <see cref="PickerStatus.Unsupported"/>，不抛异常。</item>
/// <item>解析顺序固定为「所属窗口 → 平台后端 → 进程级桌面服务」，因此窗口级实现（例如绑定了父窗口的文件选择器）优先。</item>
/// <item>从窗口或组件取得的实例绑定该窗口为 owner：文件选择器、消息框等对话框挂在这个窗口上。</item>
/// </list>
/// </summary>
public sealed class PlatformServices
{
    readonly Func<PlatformBackend?> _platform;
    readonly Func<WindowImpl?> _window;

    /// <summary>没有后端的实例：所有服务都是 <c>IsSupported == false</c> 的占位实现（应用尚未运行或在单元测试中）。</summary>
    public static PlatformServices Detached { get; } = new((PlatformBackend?)null);

    /// <summary>绑定固定的后端与（可选的）owner 窗口。</summary>
    public PlatformServices(PlatformBackend? platform, WindowImpl? owner = null)
    {
        _platform = () => platform;
        _window = () => owner;
    }

    /// <summary>
    /// 动态解析后端与 owner：每次访问服务时调用委托。供 <c>Application.Current.Platform</c> 跟随当前活动窗口使用。
    /// </summary>
    public PlatformServices(Func<PlatformBackend?> platform, Func<WindowImpl?> owner)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _window = owner ?? throw new ArgumentNullException(nameof(owner));
    }

    /// <summary>底层平台后端；尚未运行（例如窗口还没显示且没有应用生命周期）时为 null。</summary>
    public PlatformBackend? Backend => _platform();

    /// <summary>对话框的 owner 窗口；应用级入口在没有活动窗口时为 null。</summary>
    public WindowImpl? Owner => _window();

    /// <summary>后端名称（"Win32"、"macOS"、"Wayland"、"Browser"……）；尚无后端时为 null。</summary>
    public string? PlatformName => _platform()?.Name;

    /// <summary>系统剪贴板。</summary>
    public Clipboard Clipboard => Resolve<Clipboard>() ?? UnsupportedServices.Clipboard;

    /// <summary>文件与目录选择器（打开 / 保存 / 选择目录）。返回的实例自动把 <see cref="Owner"/> 填入 <see cref="FilePickerOptions.Owner"/>。</summary>
    public StorageProvider Files
    {
        get
        {
            var files = Resolve<StorageProvider>();
            if (files is null) return UnsupportedServices.Files;
            var owner = Owner;
            return owner is null ? files : new OwnerBoundStorageProvider(files, owner);
        }
    }

    /// <summary>打开 URI / 文件 / 目录，在文件管理器中显示。</summary>
    public Launcher Launcher => Resolve<Launcher>() ?? UnsupportedServices.Launcher;

    /// <summary>系统通知。</summary>
    public NotificationService Notifications => Resolve<NotificationService>() ?? UnsupportedServices.Notifications;

    /// <summary>显示器集合。</summary>
    public Screens Screens => Resolve<Screens>() ?? UnsupportedServices.Screens;

    /// <summary>全局（系统级）快捷键。</summary>
    public GlobalHotKeyService HotKeys => Resolve<GlobalHotKeyService>() ?? UnsupportedServices.HotKeys;

    /// <summary>系统托盘 / 菜单栏额外图标。</summary>
    public TrayIconProvider Tray => Resolve<TrayIconProvider>() ?? UnsupportedServices.Tray;

    /// <summary>原生菜单栏：窗口级（Win32 / X11）或应用级（macOS）。</summary>
    public NativeMenuBar MenuBar => Resolve<NativeMenuBar>() ?? UnsupportedServices.MenuBar;

    /// <summary>键值首选项。没有平台实现时退回进程内存存储（<see cref="PreferencesStore.IsSupported"/> 为 false，不持久化）。</summary>
    public PreferencesStore Preferences => Resolve<PreferencesStore>() ?? UnsupportedServices.Preferences;

    /// <summary>安全存储（钥匙串 / 凭据管理器 / Keystore）。</summary>
    public SecureStorage SecureStorage => Resolve<SecureStorage>() ?? UnsupportedServices.SecureStorage;

    /// <summary>开机自启（登录时自动启动）服务。</summary>
    public AutoStartService AutoStart => Resolve<AutoStartService>() ?? UnsupportedServices.AutoStart;

    /// <summary>系统分享面板。</summary>
    public IShareService Share => Resolve<IShareService>() ?? UnsupportedServices.Share;

    /// <summary>触觉反馈。</summary>
    public IHapticsService Haptics => Resolve<IHapticsService>() ?? UnsupportedServices.Haptics;

    /// <summary>原生消息框与确认框。</summary>
    public DialogService Dialogs
    {
        get
        {
            var dialogs = Resolve<DialogService>() ?? UnsupportedServices.Dialogs;
            var owner = Owner;
            return owner is null ? dialogs : new OwnerBoundDialogService(dialogs, owner);
        }
    }

    /// <summary>按应用标识分目录的应用数据、缓存、文档与临时目录。</summary>
    public AppPaths Paths => Resolve<AppPaths>() ?? AppPaths.Default;

    /// <summary>系统外观与输入设置；平台不提供时为 null（这是数据快照而非可调用的服务）。</summary>
    public PlatformSettings? Settings => Resolve<PlatformSettings>();

    /// <summary>
    /// 扩展点：按类型解析任意可选服务或窗口特性（取代 <see cref="PlatformBackend.GetService{T}"/> 与
    /// <see cref="WindowImpl.GetFeature{T}"/> 双通道）。顺序为窗口特性 → 窗口服务属性 → 后端服务 → 进程级桌面服务；都没有时返回 null。
    /// </summary>
    public T? Get<T>() where T : class => Resolve<T>();

    T? Resolve<T>() where T : class
    {
        var window = _window();
        var platform = _platform();
        if (window is not null)
        {
            if (FromWindow<T>(window) is { } fromWindowProperty) return fromWindowProperty;
            // GetFeature 的默认实现是 `this as T`：查询 WindowImpl 本身实现的接口（IWindowChrome、IAppearancePreference……）
            if (window.GetFeature<T>() is { } feature) return feature;
        }
        if (platform is not null)
        {
            if (FromPlatform<T>(platform) is { } fromPlatformProperty) return fromPlatformProperty;
            if (platform.GetService<T>() is { } service) return service;
        }
        return null;
    }

    static T? FromWindow<T>(WindowImpl window) where T : class
    {
        if (typeof(T) == typeof(Clipboard)) return window.Clipboard as T;
        if (typeof(T) == typeof(StorageProvider)) return window.StorageProvider as T;
        if (typeof(T) == typeof(Launcher)) return window.Launcher as T;
        if (typeof(T) == typeof(NotificationService)) return window.Notifications as T;
        if (typeof(T) == typeof(Screens)) return window.Screens as T;
        return null;
    }

    static T? FromPlatform<T>(PlatformBackend platform) where T : class
    {
        if (typeof(T) == typeof(Clipboard)) return platform.Clipboard as T;
        if (typeof(T) == typeof(StorageProvider)) return platform.StorageProvider as T;
        if (typeof(T) == typeof(Launcher)) return platform.Launcher as T;
        if (typeof(T) == typeof(NotificationService)) return platform.Notifications as T;
        if (typeof(T) == typeof(Screens)) return platform.Screens as T;
        if (typeof(T) == typeof(LocationHistoryService)) return platform.LocationHistory as T;
        return null;
    }
}

/// <summary>选择器 / 对话框调用的结果状态。</summary>
public enum PickerStatus
{
    /// <summary>用户完成了选择。</summary>
    Ok,

    /// <summary>用户取消（关闭了对话框或没有选择任何项）。</summary>
    Cancelled,

    /// <summary>当前平台或桌面环境没有这项能力（例如 Linux 上既没有 xdg-desktop-portal 也没有 zenity）。</summary>
    Unsupported,

    /// <summary>平台调用失败；详见 <see cref="PickerResult{T}.Error"/>。</summary>
    Failed,
}

/// <summary>区分「完成 / 取消 / 不支持 / 失败」的选择器结果。</summary>
public readonly struct PickerResult<T>
{
    PickerResult(PickerStatus status, T? value, Exception? error)
    {
        Status = status;
        Value = value;
        Error = error;
    }

    /// <summary>结果状态。</summary>
    public PickerStatus Status { get; }

    /// <summary><see cref="PickerStatus.Ok"/> 时的选择结果；其余状态为 default。</summary>
    public T? Value { get; }

    /// <summary><see cref="PickerStatus.Failed"/> 时的异常。</summary>
    public Exception? Error { get; }

    /// <summary>是否为 <see cref="PickerStatus.Ok"/>。</summary>
    public bool IsOk => Status == PickerStatus.Ok;

    public static PickerResult<T> Ok(T value) => new(PickerStatus.Ok, value, null);
    public static PickerResult<T> Cancelled() => new(PickerStatus.Cancelled, default, null);
    public static PickerResult<T> Unsupported() => new(PickerStatus.Unsupported, default, null);
    public static PickerResult<T> Failed(Exception error) => new(PickerStatus.Failed, default, error ?? throw new ArgumentNullException(nameof(error)));

    public override string ToString() => Status == PickerStatus.Ok ? $"Ok({Value})" : Status.ToString();
}

/// <summary>文件选择器支持的操作。</summary>
[Flags]
public enum FilePickerCapabilities
{
    None = 0,
    /// <summary>打开单个文件。</summary>
    OpenFile = 1,
    /// <summary>一次打开多个文件。</summary>
    OpenMultipleFiles = 2,
    /// <summary>选择保存位置。</summary>
    SaveFile = 4,
    /// <summary>选择目录。</summary>
    OpenFolder = 8,
    /// <summary>全部能力。</summary>
    All = OpenFile | OpenMultipleFiles | SaveFile | OpenFolder,
}

/// <summary>把 owner 窗口写入每次调用的 <see cref="FilePickerOptions.Owner"/>，其余转发给平台实现。</summary>
sealed class OwnerBoundStorageProvider : StorageProvider
{
    readonly StorageProvider _inner;
    readonly WindowImpl _owner;

    public OwnerBoundStorageProvider(StorageProvider inner, WindowImpl owner)
    {
        _inner = inner;
        _owner = owner;
    }

    public override bool IsSupported => _inner.IsSupported;
    public override FilePickerCapabilities Capabilities => _inner.Capabilities;

    FilePickerOptions Bind(FilePickerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Owner ??= _owner;
        return options;
    }

    public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) => _inner.OpenFilesAsync(Bind(options));
    public override Task<StorageFile?> OpenFileAsync(FilePickerOptions options) => _inner.OpenFileAsync(Bind(options));
    public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options) => _inner.SaveFileAsync(Bind(options));
    public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) => _inner.OpenFolderAsync(Bind(options));
    public override Task<StorageFile?> TryGetFileFromPathAsync(string path) => _inner.TryGetFileFromPathAsync(path);
    public override Task<StorageFolder?> TryGetFolderFromPathAsync(string path) => _inner.TryGetFolderFromPathAsync(path);

    public override Task<PickerResult<IReadOnlyList<StorageFile>>> PickFilesAsync(FilePickerOptions options, CancellationToken cancellationToken = default) =>
        _inner.PickFilesAsync(Bind(options), cancellationToken);
    public override Task<PickerResult<StorageFile>> PickSaveFileAsync(FilePickerOptions options, CancellationToken cancellationToken = default) =>
        _inner.PickSaveFileAsync(Bind(options), cancellationToken);
    public override Task<PickerResult<StorageFolder>> PickFolderAsync(FilePickerOptions options, CancellationToken cancellationToken = default) =>
        _inner.PickFolderAsync(Bind(options), cancellationToken);
}

/// <summary>平台不支持某项服务时 <see cref="PlatformServices"/> 返回的占位实现。</summary>
static class UnsupportedServices
{
    public static readonly Clipboard Clipboard = new UnsupportedClipboard();
    public static readonly StorageProvider Files = new UnsupportedStorageProvider();
    public static readonly Launcher Launcher = new UnsupportedLauncher();
    public static readonly NotificationService Notifications = new UnsupportedNotifications();
    public static readonly Screens Screens = new UnsupportedScreens();
    public static readonly GlobalHotKeyService HotKeys = new UnsupportedHotKeys();
    public static readonly TrayIconProvider Tray = new UnsupportedTray();
    public static readonly NativeMenuBar MenuBar = new UnsupportedMenuBar();
    public static readonly PreferencesStore Preferences = new UnsupportedPreferences();
    public static readonly SecureStorage SecureStorage = new UnsupportedSecureStorage();
    public static readonly AutoStartService AutoStart = new UnsupportedAutoStart();
    public static readonly IShareService Share = new UnsupportedShare();
    public static readonly IHapticsService Haptics = new UnsupportedHaptics();
    public static readonly DialogService Dialogs = new UnsupportedDialogs();

    sealed class UnsupportedClipboard : Clipboard
    {
        public override bool IsSupported => false;
        public override Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
        public override Task<bool> SetTextAsync(string text) => Task.FromResult(false);
        public override Task<bool> ClearAsync() => Task.FromResult(false);
    }

    sealed class UnsupportedStorageProvider : StorageProvider
    {
        public override bool IsSupported => false;
        public override FilePickerCapabilities Capabilities => FilePickerCapabilities.None;
        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) => Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
        public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options) => Task.FromResult<StorageFile?>(null);
        public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) => Task.FromResult<StorageFolder?>(null);
    }

    sealed class UnsupportedLauncher : Launcher
    {
        public override bool IsSupported => false;
        public override Task<bool> LaunchUriAsync(Uri uri) => Task.FromResult(false);
        public override bool CanLaunchUri(Uri? uri) => false;
    }

    sealed class UnsupportedNotifications : NotificationService
    {
        public override bool IsSupported => false;
        public override Task<NotificationPermission> GetPermissionAsync() => Task.FromResult(NotificationPermission.Unsupported);
        public override Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    sealed class UnsupportedScreens : Screens
    {
        static readonly Screen s_none = new("", default, default, 1, true);
        public override bool IsSupported => false;
        public override IReadOnlyList<Screen> All => Array.Empty<Screen>();
        public override Screen Primary => s_none;
        public override Screen? FromPoint(Point point) => null;
    }

    sealed class UnsupportedHotKeys : GlobalHotKeyService
    {
        public override bool IsSupported => false;
        public override GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback) => null;
    }

    sealed class UnsupportedTray : TrayIconProvider
    {
        public override bool IsSupported => false;
        public override TrayIcon Create() => throw new PlatformNotSupportedException("This platform has no system tray. Check PlatformServices.Tray.IsSupported first.");
    }

    sealed class UnsupportedMenuBar : NativeMenuBar
    {
        public override bool IsSupported => false;
        public override NativeMenu? Menu { get => null; set { } }
    }

    sealed class UnsupportedPreferences : PreferencesStore
    {
        readonly MemoryPreferencesStore _memory = new();
        public override bool IsSupported => false;
        public override bool ContainsKey(string key) => _memory.ContainsKey(key);
        public override string? GetString(string key, string? defaultValue = null) => _memory.GetString(key, defaultValue);
        public override void SetString(string key, string value) => _memory.SetString(key, value);
        public override bool Remove(string key) => _memory.Remove(key);
        public override void Clear() => _memory.Clear();
    }

    sealed class UnsupportedSecureStorage : SecureStorage
    {
        public override bool IsSupported => false;
        public override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public override Task SetAsync(string key, string value, CancellationToken cancellationToken = default) =>
            Task.FromException(new PlatformNotSupportedException("This platform has no secure storage. Check PlatformServices.SecureStorage.IsSupported first."));
        public override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public override Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    sealed class UnsupportedAutoStart : AutoStartService
    {
        public override bool IsSupported => false;
        public override Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public override Task<bool> SetEnabledAsync(bool enabled, AutoStartOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    sealed class UnsupportedShare : IShareService
    {
        public bool IsSupported => false;
        public Task<bool> ShareAsync(ShareRequest request) => Task.FromResult(false);
    }

    sealed class UnsupportedHaptics : IHapticsService
    {
        public bool IsSupported => false;
        public void Perform(HapticFeedbackKind kind) { }
    }

    sealed class UnsupportedDialogs : DialogService
    {
        public override bool IsSupported => false;
        public override Task<MessageBoxResult> ShowAsync(MessageBoxOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(MessageBoxResult.Unsupported);
    }
}
