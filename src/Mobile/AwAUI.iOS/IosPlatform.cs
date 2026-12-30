using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Graphics.Text;
using AwAUI.Mobile;
using AwAUI.Platform;
using AwAUI.Threading;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;
using Clipboard = AwAUI.Platform.Clipboard;

namespace AwAUI.iOS;

/// <summary>
/// iOS 平台后端（design/24 §3）。单根视图模型；主线程调度由 <see cref="NSRunLoop.Main"/> 驱动。
/// </summary>
public sealed class IosPlatform : PlatformBackend, IDisposable
{
    readonly UIWindowScene? _windowScene;
    readonly IosDispatcher _dispatcher;
    readonly IosScreens _screens;
    readonly IosClipboard _clipboard;
    readonly IosStorageProvider _storageProvider;
    readonly IosLauncher _launcher;
    readonly IosSystemFontProvider _systemFonts;
    readonly IosHapticsService _haptics;
    readonly IosShareService _share;
    readonly IosDialogService _dialogs;
    readonly IosAppActivationService _activation;
    readonly IosSystemBarsService _systemBars;
    readonly IosPlatformSettings _settings;
    readonly IosAppearancePreference _appearance;
    readonly IosReducedMotionPreference _reducedMotion;
    readonly IosNotificationService _notifications;
    readonly IosPreferencesStore _preferences;
    readonly IosSecureStorage _secureStorage;
    IosWindow? _window;
    bool _disposed;

    public IosPlatform() : this(windowScene: null) { }

    public IosPlatform(UIWindowScene? windowScene)
    {
        _windowScene = windowScene;
        _dispatcher = new IosDispatcher();
        _screens = new IosScreens(windowScene);
        _clipboard = new IosClipboard(_dispatcher);
        _storageProvider = new IosStorageProvider(this, _dispatcher);
        _launcher = new IosLauncher(this, _dispatcher);
        _systemFonts = new IosSystemFontProvider();
        _haptics = new IosHapticsService(this, _dispatcher);
        _share = new IosShareService(this, _dispatcher);
        _dialogs = new IosDialogService(this, _dispatcher);
        _activation = new IosAppActivationService();
        _systemBars = new IosSystemBarsService(this, _dispatcher);
        _settings = new IosPlatformSettings();
        _appearance = new IosAppearancePreference();
        _reducedMotion = new IosReducedMotionPreference();
        _notifications = new IosNotificationService(_dispatcher);
        _preferences = IosPreferencesStore.Shared;
        _secureStorage = IosSecureStorage.Shared;
    }

    /// <summary>关联的 <see cref="UIWindowScene"/>（传统 AppDelegate 模式下为 null）。</summary>
    public UIWindowScene? WindowScene => _windowScene;

    /// <summary>当前创建的根窗口；未创建或已释放时为 null。</summary>
    public IosWindow? CurrentWindow => _window;

    public override string Name => "iOS";
    public override IDispatcher Dispatcher => _dispatcher;
    public override Clipboard? Clipboard => _clipboard;
    public override Screens? Screens => _screens;
    public override StorageProvider? StorageProvider => _storageProvider;
    public override Launcher? Launcher => _launcher;
    public override NotificationService? Notifications => _notifications;

    public override T? GetService<T>() where T : class
    {
        if (typeof(T) == typeof(Clipboard)) return _clipboard as T;
        if (typeof(T) == typeof(Screens)) return _screens as T;
        if (typeof(T) == typeof(StorageProvider)) return _storageProvider as T;
        if (typeof(T) == typeof(Launcher)) return _launcher as T;
        if (typeof(T) == typeof(SystemFontProvider)) return _systemFonts as T;
        if (typeof(T) == typeof(IHapticsService)) return _haptics as T;
        if (typeof(T) == typeof(IShareService)) return _share as T;
        if (typeof(T) == typeof(DialogService)) return _dialogs as T;
        if (typeof(T) == typeof(IAppActivationService)) return _activation as T;
        if (typeof(T) == typeof(ISystemBarsService)) return _systemBars as T;
        if (typeof(T) == typeof(PlatformSettings)) return _settings as T;
        if (typeof(T) == typeof(IAppearancePreference)) return _appearance as T;
        if (typeof(T) == typeof(IReducedMotionPreference)) return _reducedMotion as T;
        if (typeof(T) == typeof(NotificationService)) return _notifications as T;
        if (typeof(T) == typeof(PreferencesStore)) return _preferences as T;
        if (typeof(T) == typeof(SecureStorage)) return _secureStorage as T;
        return null;
    }

    public override WindowImpl CreateWindow(WindowOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(IosPlatform));
        if (_window is not null)
            throw new InvalidOperationException("iOS backend supports only a single root window.");
        _window = new IosWindow(this, options ?? new WindowOptions(), _windowScene);
        return _window;
    }

    /// <summary>iOS 主消息循环由 <see cref="UIApplication.Main"/> 驱动，此方法为空操作。</summary>
    public override void Run() { }

    /// <summary>iOS 无合法强制退出 API，只停止帧钟。</summary>
    public override void Exit() => _window?.StopFrameClock();

    internal IosAppearancePreference Appearance => _appearance;
    internal IosReducedMotionPreference ReducedMotion => _reducedMotion;
    internal IosScreens ScreensInternal => _screens;
    internal IosPlatformSettings SettingsInternal => _settings;
    internal IosHapticsService HapticsService => _haptics;
    internal IosShareService ShareService => _share;
    internal IosAppActivationService ActivationService => _activation;
    internal IosSystemBarsService SystemBarsService => _systemBars;

    /// <summary>把 AppDelegate / SceneDelegate 收到的外部 URL 转发给 <see cref="IAppActivationService"/>。</summary>
    public void HandleOpenUrl(NSUrl? url) => _activation.HandleOpenUrl(url);

    /// <summary>把 Universal Link 等 <see cref="NSUserActivity"/> 转发给 <see cref="IAppActivationService"/>。</summary>
    public bool HandleUserActivity(NSUserActivity? userActivity) => _activation.HandleUserActivity(userActivity);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _haptics.Dispose();
        _storageProvider.Dispose();
        _notifications.Dispose();
        _window?.Dispose();
        _window = null;
        _screens.Dispose();
        _settings.Dispose();
        _reducedMotion.Dispose();
    }
}

/// <summary>基于 <see cref="NSRunLoop.Main"/> 的主线程调度器。</summary>
public sealed class IosDispatcher : IDispatcher
{
    public bool CheckAccess() => NSThread.IsMain;

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        NSRunLoop.Main.BeginInvokeOnMainThread(action);
    }
}

/// <summary>iOS 显示器集合（<see cref="UIScreen"/>）。</summary>
public sealed class IosScreens : Screens, IDisposable
{
    readonly UIWindowScene? _windowScene;
    readonly NSObject _connectObserver;
    readonly NSObject _disconnectObserver;
    readonly NSObject _modeObserver;
    Thickness _safeAreaInsets;
    IReadOnlyList<Screen> _all;
    Screen _primary;

    public IosScreens(UIWindowScene? windowScene = null)
    {
        _windowScene = windowScene;
        (_all, _primary) = QueryScreens(_windowScene, _safeAreaInsets);
        var center = NSNotificationCenter.DefaultCenter;
        _connectObserver = center.AddObserver(UIScreen.DidConnectNotification, _ => Refresh());
        _disconnectObserver = center.AddObserver(UIScreen.DidDisconnectNotification, _ => Refresh());
        _modeObserver = center.AddObserver(UIScreen.ModeDidChangeNotification, _ => Refresh());
    }

    public override IReadOnlyList<Screen> All => _all;
    public override Screen Primary => _primary;

    internal void UpdateSafeAreaInsets(Thickness insets)
    {
        if (insets == _safeAreaInsets) return;
        _safeAreaInsets = insets;
        Refresh();
    }

    void Refresh()
    {
        (_all, _primary) = QueryScreens(_windowScene, _safeAreaInsets);
        OnChanged();
    }

    static (IReadOnlyList<Screen> All, Screen Primary) QueryScreens(UIWindowScene? windowScene, Thickness safeAreaInsets)
    {
#pragma warning disable CA1422 // UIScreen.Screens / MainScreen 在多 Scene 下标记过时，作平台统一查询回退
        var uiScreens = UIScreen.Screens;
        var main = windowScene?.Screen ?? UIScreen.MainScreen;
#pragma warning restore CA1422
        var list = new List<Screen>(uiScreens.Length);
        Screen? primary = null;
        for (int i = 0; i < uiScreens.Length; i++)
        {
            var s = uiScreens[i];
            var b = s.Bounds;
            var rect = new Rect((float)b.X, (float)b.Y, (float)b.Width, (float)b.Height);
            bool isPrimary = ReferenceEquals(s, main) || (primary is null && i == 0);
            var workingArea = isPrimary ? MobileScreenGeometry.ComputeWorkingArea(rect, safeAreaInsets) : rect;
            var screen = new Screen($"Screen {i + 1}", rect, workingArea, (double)s.Scale, isPrimary);
            if (isPrimary) primary = screen;
            list.Add(screen);
        }
        if (list.Count == 0)
        {
            var fallback = new Rect(0, 0, 390, 844);
            var work = MobileScreenGeometry.ComputeWorkingArea(fallback, safeAreaInsets);
            primary = new Screen("Main", fallback, work, 2.0, isPrimary: true);
            list.Add(primary);
        }
        return (list, primary ?? list[0]);
    }

    public void Dispose()
    {
        var center = NSNotificationCenter.DefaultCenter;
        center.RemoveObserver(_connectObserver);
        center.RemoveObserver(_disconnectObserver);
        center.RemoveObserver(_modeObserver);
    }
}

/// <summary>iOS 系统剪贴板（<see cref="UIPasteboard.General"/>）。</summary>
public sealed class IosClipboard : Clipboard
{
    readonly IosDispatcher _dispatcher;

    public IosClipboard(IosDispatcher dispatcher) => _dispatcher = dispatcher;

    public override ClipboardFormats SupportedFormats => ClipboardFormats.Text | ClipboardFormats.Html | ClipboardFormats.Files;

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync() => RunOnMain<IReadOnlyList<StorageFile>>(() =>
    {
        var files = new List<StorageFile>();
        var clipboard = UIPasteboard.General;
        if (clipboard.Urls is { } urls)
            foreach (var url in urls)
                if (url.IsFileUrl && !url.HasDirectoryPath)
                    files.Add(new IosStorageFile(url, securityScoped: true));

        if (files.Count > 0 || clipboard.Images is not { } images) return files;
        foreach (var image in images)
        {
            using var png = image.AsPNG();
            if (png is null || png.Length == 0 || png.Length > MaxDataLength) continue;
            var bytes = png.ToArray();
            string name = files.Count == 0 ? "clipboard.png" : $"clipboard-{files.Count + 1}.png";
            files.Add(new VirtualStorageFile(name, () => Task.FromResult<System.IO.Stream>(
                new System.IO.MemoryStream(bytes, writable: false)), bytes.Length, "image/png"));
        }
        return files;
    });

    public override Task<string?> GetTextAsync() => RunOnMain(() =>
    {
        var text = UIPasteboard.General.String;
        return text is null ? null : LimitLength(text);
    });

    public override Task<bool> SetTextAsync(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return RunOnMain(() =>
        {
            UIPasteboard.General.String = LimitLength(text);
            return true;
        });
    }

    public override Task<string?> GetHtmlAsync() => RunOnMain(() =>
    {
        var data = UIPasteboard.General.DataForPasteboardType(UTTypes.Html.Identifier);
        if (data is null) return null;
        var html = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
        return html is null ? null : LimitLength(html);
    });

    public override Task<bool> SetHtmlAsync(string html)
    {
        if (html is null) throw new ArgumentNullException(nameof(html));
        return RunOnMain(() =>
        {
            string limited = LimitLength(html);
            var dict = new NSDictionary(
                new NSString(UTTypes.Html.Identifier), new NSString(limited),
                new NSString(UTTypes.Utf8PlainText.Identifier), new NSString(limited));
            UIPasteboard.General.Items = new[] { dict };
            return true;
        });
    }

    public override Task<bool> ClearAsync() => RunOnMain(() =>
    {
        UIPasteboard.General.Items = Array.Empty<NSDictionary>();
        return true;
    });

    Task<T> RunOnMain<T>(Func<T> func)
    {
        if (_dispatcher.CheckAccess())
            return Task.FromResult(func());
        var tcs = new TaskCompletionSource<T>();
        _dispatcher.Post(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }
}

/// <summary>iOS 平台设置（Dynamic Type 字体缩放、高对比度与系统强调色）。</summary>
public sealed class IosPlatformSettings : PlatformSettings, IDisposable
{
    readonly NSObject _contentSizeObserver;
    readonly NSObject _darkerColorsObserver;
    double _fontScale;
    bool _highContrast;
    Color? _accentColor;

    public IosPlatformSettings()
    {
        _fontScale = QueryFontScale();
        _highContrast = UIAccessibility.DarkerSystemColorsEnabled;
        _accentColor = QueryAccentColor();

        var center = NSNotificationCenter.DefaultCenter;
        _contentSizeObserver = center.AddObserver(
            new NSString("UIContentSizeCategoryDidChangeNotification"),
            _ => Refresh());
        _darkerColorsObserver = center.AddObserver(
            new NSString("UIAccessibilityDarkerSystemColorsStatusDidChangeNotification"),
            _ => Refresh());
    }

    public override Color? AccentColor => _accentColor;

    public override bool HighContrast => _highContrast;

    public override double TouchDoubleClickDistance => 16;

    public override PointerCapability PrimaryPointerCapability => PointerCapability.Coarse;

    public override PointerCapability AnyPointerCapability => PointerCapability.Coarse;

    public override double FontScale => _fontScale;

    internal void Refresh()
    {
        double nextScale = QueryFontScale();
        bool nextContrast = UIAccessibility.DarkerSystemColorsEnabled;
        Color? nextAccent = QueryAccentColor();
        if (nextScale.Equals(_fontScale) && nextContrast == _highContrast && Nullable.Equals(nextAccent, _accentColor))
            return;
        _fontScale = nextScale;
        _highContrast = nextContrast;
        _accentColor = nextAccent;
        OnChanged();
    }

    static double QueryFontScale()
    {
        try
        {
            double scaled = (double)UIFontMetrics.DefaultMetrics.GetScaledValue(16f);
            return MobileScreenGeometry.NormalizeFontScale(scaled / 16.0);
        }
        catch
        {
            return 1.0;
        }
    }

    static Color? QueryAccentColor()
    {
        try
        {
            var tint = UIColor.SystemBlue;
            tint.GetRGBA(out nfloat r, out nfloat g, out nfloat b, out nfloat a);
            return new Color(
                (byte)Math.Clamp(Math.Round((double)r * 255.0), 0, 255),
                (byte)Math.Clamp(Math.Round((double)g * 255.0), 0, 255),
                (byte)Math.Clamp(Math.Round((double)b * 255.0), 0, 255),
                (byte)Math.Clamp(Math.Round((double)a * 255.0), 0, 255));
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        var center = NSNotificationCenter.DefaultCenter;
        center.RemoveObserver(_contentSizeObserver);
        center.RemoveObserver(_darkerColorsObserver);
    }
}

/// <summary>iOS 深色模式偏好（<see cref="UITraitCollection"/>）。</summary>
public sealed class IosAppearancePreference : IAppearancePreference
{
    bool _prefersDark;

    public IosAppearancePreference()
    {
#pragma warning disable CA1422 // CurrentTraitCollection 在 iOS 17+ 标记过时，初始化读取默认外观
        _prefersDark = UITraitCollection.CurrentTraitCollection.UserInterfaceStyle == UIUserInterfaceStyle.Dark;
#pragma warning restore CA1422
    }

    public bool PrefersDark => _prefersDark;
    public event Action<bool>? PrefersDarkChanged;

    internal void UpdateFromTraitCollection(UITraitCollection? traitCollection)
    {
        if (traitCollection is null) return;
        bool dark = traitCollection.UserInterfaceStyle == UIUserInterfaceStyle.Dark;
        if (dark == _prefersDark) return;
        _prefersDark = dark;
        PrefersDarkChanged?.Invoke(dark);
    }
}

/// <summary>iOS 减少动态效果偏好（<see cref="UIAccessibility.IsReduceMotionEnabled"/>）。</summary>
public sealed class IosReducedMotionPreference : IReducedMotionPreference, IDisposable
{
    readonly NSObject _observer;
    bool _prefersReducedMotion;

    public IosReducedMotionPreference()
    {
        _prefersReducedMotion = UIAccessibility.IsReduceMotionEnabled;
        _observer = NSNotificationCenter.DefaultCenter.AddObserver(
            new NSString("UIAccessibilityReduceMotionStatusDidChangeNotification"),
            _ =>
            {
                bool next = UIAccessibility.IsReduceMotionEnabled;
                if (next == _prefersReducedMotion) return;
                _prefersReducedMotion = next;
                PrefersReducedMotionChanged?.Invoke(next);
            });
    }

    public bool PrefersReducedMotion => _prefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    public void Dispose() => NSNotificationCenter.DefaultCenter.RemoveObserver(_observer);
}
