using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Hardware.Display;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Android.Util;
using Android.Views;
using AwAUI.Mobile;
using AwAUI.Platform;
using AwAUI.Threading;
using Clipboard = AwAUI.Platform.Clipboard;
using Screen = AwAUI.Platform.Screen;

namespace AwAUI.Android;

/// <summary>
/// Android 平台后端（design/24 §2）。单 Activity 单窗口模型；主线程调度由 <see cref="Looper.MainLooper"/> 驱动。
/// </summary>
public sealed class AndroidPlatform : PlatformBackend, IDisposable
{
    readonly Activity _activity;
    readonly AndroidDispatcher _dispatcher;
    readonly AndroidScreens _screens;
    readonly AndroidClipboard _clipboard;
    readonly AndroidStorageProvider _storageProvider;
    readonly AndroidLauncher _launcher;
    readonly AndroidBackButtonService _backButton;
    readonly AndroidHapticsService _haptics;
    readonly AndroidShareService _share;
    readonly AndroidDialogService _dialogs;
    readonly AndroidAppActivationService _activation;
    readonly AndroidSystemBarsService _systemBars;
    readonly AndroidPlatformSettings _settings;
    readonly AndroidAppearancePreference _appearance;
    readonly AndroidReducedMotionPreference _reducedMotion;
    readonly AndroidNotificationService _notifications;
    readonly AndroidPreferencesStore _preferences;
    readonly AndroidSecureStorage _secureStorage;
    AndroidWindow? _window;
    bool _disposed;

    public AndroidPlatform(Activity activity)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _dispatcher = new AndroidDispatcher();
        _screens = new AndroidScreens(activity);
        _clipboard = new AndroidClipboard(activity);
        _storageProvider = new AndroidStorageProvider(activity, _dispatcher);
        _launcher = new AndroidLauncher(activity, _dispatcher);
        _backButton = new AndroidBackButtonService();
        _haptics = new AndroidHapticsService(this, activity);
        _share = new AndroidShareService(activity, _dispatcher);
        _dialogs = new AndroidDialogService(activity, _dispatcher);
        _activation = new AndroidAppActivationService(activity);
        _systemBars = new AndroidSystemBarsService(activity);
        _settings = new AndroidPlatformSettings(activity);
        _appearance = new AndroidAppearancePreference(activity);
        _reducedMotion = new AndroidReducedMotionPreference(activity);
        _notifications = new AndroidNotificationService(activity, _dispatcher);
        _preferences = AndroidPreferencesStore.GetShared(activity);
        _secureStorage = AndroidSecureStorage.GetShared(activity);
    }

    /// <summary>关联的宿主 <see cref="Activity"/>。</summary>
    public Activity Activity => _activity;

    /// <summary>当前创建的根窗口；未创建或已释放时为 null。</summary>
    public AndroidWindow? CurrentWindow => _window;

    public override string Name => "Android";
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
        if (typeof(T) == typeof(IBackButtonService)) return _backButton as T;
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
        if (_disposed) throw new ObjectDisposedException(nameof(AndroidPlatform));
        if (_window is not null)
            throw new InvalidOperationException("Android backend supports only a single root window per Activity.");
        _window = new AndroidWindow(this, _activity, options ?? new WindowOptions());
        return _window;
    }

    /// <summary>Android 主消息循环由系统 Looper 托管，此方法为空操作。</summary>
    public override void Run() { }

    public override void Exit()
    {
        if (!_activity.IsFinishing)
            _activity.Finish();
    }

    internal AndroidAppearancePreference Appearance => _appearance;
    internal AndroidReducedMotionPreference ReducedMotion => _reducedMotion;
    internal AndroidBackButtonService BackButtonService => _backButton;
    internal AndroidHapticsService HapticsService => _haptics;
    internal AndroidShareService ShareService => _share;
    internal AndroidAppActivationService ActivationService => _activation;
    internal AndroidSystemBarsService SystemBarsService => _systemBars;
    internal AndroidScreens ScreensInternal => _screens;
    internal AndroidClipboard ClipboardInternal => _clipboard;
    internal AndroidPlatformSettings SettingsInternal => _settings;

    /// <summary>把宿主 Activity 的 <c>OnNewIntent</c> 转发给应用唤起服务（Deep Link / 文件打开）。</summary>
    public void HandleNewIntent(Intent? intent)
    {
        // 通知点击 Intent 由通知服务消费，不再作为 Deep Link 派发。
        if (_notifications.HandleIntent(intent)) return;
        _activation.HandleIntent(intent);
    }

    /// <summary>把宿主 Activity 的 <c>OnRequestPermissionsResult</c> 转发给平台服务（如 Android 13+ 通知权限）。</summary>
    public bool HandleRequestPermissionsResult(int requestCode, string[] permissions, global::Android.Content.PM.Permission[] grantResults) =>
        _notifications.HandleRequestPermissionsResult(requestCode, permissions, grantResults);

    /// <summary>把宿主 Activity 的 <c>OnActivityResult</c> 转发给平台服务（如 SAF 文件选择器）。</summary>
    public bool HandleActivityResult(int requestCode, Result resultCode, Intent? data) =>
        _storageProvider.HandleActivityResult(requestCode, resultCode, data);

    /// <summary>把宿主 Activity 的 <c>OnConfigurationChanged</c> 转发给平台服务。</summary>
    public void HandleConfigurationChanged(Configuration newConfig) => OnConfigurationChanged(newConfig);

    internal void OnConfigurationChanged(Configuration newConfig)
    {
        _screens.Refresh();
        _appearance.UpdateFromConfiguration(newConfig);
        _reducedMotion.Refresh();
        _settings.UpdateFromConfiguration(_activity, newConfig);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _storageProvider.Dispose();
        _notifications.Dispose();
        _window?.Dispose();
        _window = null;
        _screens.Dispose();
        _reducedMotion.Dispose();
    }
}

/// <summary>基于 <see cref="Looper.MainLooper"/> 的主线程调度器。</summary>
public sealed class AndroidDispatcher : IDispatcher
{
    readonly Looper _mainLooper;
    readonly Handler _handler;
    readonly System.Collections.Concurrent.ConcurrentQueue<Action> _queue = new();
    readonly Java.Lang.Runnable _drainRunnable;
    int _scheduled;

    public AndroidDispatcher()
    {
        _mainLooper = Looper.MainLooper ?? throw new InvalidOperationException("Main looper is unavailable.");
        _handler = new Handler(_mainLooper);
        // 复用单一 Java.Lang.Runnable 排空托管队列，避免每次 Post(Action) 创建短命 RunnableImplementor GREF 触发 ART GC Bridge。
        _drainRunnable = new Java.Lang.Runnable(Drain);
    }

    public bool CheckAccess() => Looper.MyLooper() == _mainLooper;

    public void Post(Action action)
    {
        if (action is null) throw new ArgumentNullException(nameof(action));
        _queue.Enqueue(action);
        if (System.Threading.Interlocked.Exchange(ref _scheduled, 1) == 0)
            _handler.Post(_drainRunnable);
    }

    void Drain()
    {
        System.Threading.Interlocked.Exchange(ref _scheduled, 0);
        while (_queue.TryDequeue(out var action))
            action();
        if (!_queue.IsEmpty && System.Threading.Interlocked.Exchange(ref _scheduled, 1) == 0)
            _handler.Post(_drainRunnable);
    }
}

/// <summary>Android 显示器集合（<see cref="DisplayManager"/>）。</summary>
public sealed class AndroidScreens : Screens, IDisposable
{
    readonly Activity _activity;
    readonly DisplayManager? _displayManager;
    readonly DisplayListener? _listener;
    Thickness _systemBarInsets;
    IReadOnlyList<Screen> _all;
    Screen _primary;

    public AndroidScreens(Activity activity)
    {
        _activity = activity;
        _displayManager = activity.GetSystemService(Context.DisplayService) as DisplayManager;
        (_all, _primary) = QueryScreens();
        if (_displayManager is not null)
        {
            _listener = new DisplayListener(this);
            _displayManager.RegisterDisplayListener(_listener, new Handler(Looper.MainLooper!));
        }
    }

    public override IReadOnlyList<Screen> All => _all;
    public override Screen Primary => _primary;

    internal void UpdateSystemBarInsets(Thickness insets)
    {
        if (insets == _systemBarInsets) return;
        _systemBarInsets = insets;
        Refresh();
    }

    internal void Refresh()
    {
        (_all, _primary) = QueryScreens();
        OnChanged();
    }

    (IReadOnlyList<Screen> All, Screen Primary) QueryScreens()
    {
        var metrics = _activity.Resources?.DisplayMetrics;
        double density = AndroidInputMapping.NormalizeScale(metrics?.Density ?? 1.0);
        var list = new List<Screen>();

        var displays = _displayManager?.GetDisplays();
        if (displays is { Length: > 0 })
        {
            for (int i = 0; i < displays.Length; i++)
            {
                var d = displays[i];
                if (d is null) continue;
                var screen = CreateScreenFromDisplay(d, density, isPrimary: d.DisplayId == Display.DefaultDisplay);
                list.Add(screen);
            }
        }

        if (list.Count == 0)
        {
            float w = (float)((metrics?.WidthPixels ?? 1080) / density);
            float h = (float)((metrics?.HeightPixels ?? 1920) / density);
            var bounds = new Rect(0, 0, w, h);
            var work = MobileScreenGeometry.ComputeWorkingArea(bounds, _systemBarInsets);
            list.Add(new Screen("Default", bounds, work, density, isPrimary: true));
        }

        var primary = list[0];
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].IsPrimary)
            {
                primary = list[i];
                break;
            }
        }

        return (list, primary);
    }

    Screen CreateScreenFromDisplay(Display display, double fallbackDensity, bool isPrimary)
    {
        double scale = fallbackDensity;
        double widthPx;
        double heightPx;
        Thickness insets = isPrimary ? _systemBarInsets : Thickness.Zero;

        if (OperatingSystem.IsAndroidVersionAtLeast(30) && isPrimary && _activity.WindowManager?.CurrentWindowMetrics is { } wm)
        {
            var b = wm.Bounds;
            widthPx = b.Width();
            heightPx = b.Height();
            var sysInsets = wm.WindowInsets?.GetInsetsIgnoringVisibility(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
            if (sysInsets is not null)
                insets = AndroidInputMapping.InsetsFromPixels(sysInsets.Left, sysInsets.Top, sysInsets.Right, sysInsets.Bottom, scale);
        }
        else
        {
            var dm = new DisplayMetrics();
#pragma warning disable CA1422 // API < 30 回退
            display.GetRealMetrics(dm);
#pragma warning restore CA1422
            widthPx = dm.WidthPixels;
            heightPx = dm.HeightPixels;
            scale = AndroidInputMapping.NormalizeScale(dm.Density);
        }

        var bounds = new Rect(0, 0, (float)(widthPx / scale), (float)(heightPx / scale));
        var workingArea = isPrimary ? MobileScreenGeometry.ComputeWorkingArea(bounds, insets) : bounds;
        return new Screen(display.Name ?? "Display", bounds, workingArea, scale, isPrimary);
    }

    public void Dispose()
    {
        if (_displayManager is not null && _listener is not null)
            _displayManager.UnregisterDisplayListener(_listener);
        _listener?.Dispose();
    }

    sealed class DisplayListener : Java.Lang.Object, DisplayManager.IDisplayListener
    {
        readonly AndroidScreens _owner;
        public DisplayListener(AndroidScreens owner) => _owner = owner;
        public void OnDisplayAdded(int displayId) => _owner.Refresh();
        public void OnDisplayChanged(int displayId) => _owner.Refresh();
        public void OnDisplayRemoved(int displayId) => _owner.Refresh();
    }
}

/// <summary>Android 系统剪贴板（<see cref="ClipboardManager"/>）。</summary>
public sealed class AndroidClipboard : Clipboard
{
    readonly Context _context;
    readonly ClipboardManager? _manager;

    public AndroidClipboard(Context context)
    {
        _context = context;
        _manager = context.GetSystemService(Context.ClipboardService) as ClipboardManager;
    }

    public override ClipboardFormats SupportedFormats => ClipboardFormats.Text | ClipboardFormats.Html | ClipboardFormats.Files;

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        var files = new List<StorageFile>();
        try
        {
            if (_manager?.PrimaryClip is { } clip)
                for (int i = 0; i < clip.ItemCount; i++)
                    if (clip.GetItemAt(i)?.Uri is { Scheme: "content" } uri)
                        files.Add(new AndroidStorageFile(_context, uri));
        }
        catch (Java.Lang.SecurityException) { files.Clear(); }
        return Task.FromResult<IReadOnlyList<StorageFile>>(files);
    }

    internal bool HasText()
    {
        if (_manager is null || !_manager.HasPrimaryClip)
            return false;
        try
        {
            var desc = _manager.PrimaryClipDescription;
            if (desc is null) return false;
            return desc.HasMimeType(ClipDescription.MimetypeTextPlain)
                || desc.HasMimeType(ClipDescription.MimetypeTextHtml);
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }

    public override Task<string?> GetTextAsync()
    {
        if (_manager is null || !_manager.HasPrimaryClip)
            return Task.FromResult<string?>(null);
        try
        {
            var clip = _manager.PrimaryClip;
            if (clip is null || clip.ItemCount == 0) return Task.FromResult<string?>(null);
            var text = clip.GetItemAt(0)?.Text;
            return Task.FromResult(text is null ? null : LimitLength(text));
        }
        catch (Java.Lang.SecurityException)
        {
            return Task.FromResult<string?>(null);
        }
    }

    public override Task<bool> SetTextAsync(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (_manager is null) return Task.FromResult(false);
        try
        {
            var limited = LimitLength(text);
            var clip = ClipData.NewPlainText("AwAUI", limited);
            _manager.PrimaryClip = clip;
            return Task.FromResult(true);
        }
        catch (Java.Lang.SecurityException)
        {
            return Task.FromResult(false);
        }
    }

    public override Task<string?> GetHtmlAsync()
    {
        if (_manager is null || !_manager.HasPrimaryClip)
            return Task.FromResult<string?>(null);
        try
        {
            var clip = _manager.PrimaryClip;
            if (clip is null || clip.ItemCount == 0) return Task.FromResult<string?>(null);
            var html = clip.GetItemAt(0)?.HtmlText;
            return Task.FromResult(html is null ? null : LimitLength(html));
        }
        catch (Java.Lang.SecurityException)
        {
            return Task.FromResult<string?>(null);
        }
    }

    public override Task<bool> SetHtmlAsync(string html)
    {
        if (html is null) throw new ArgumentNullException(nameof(html));
        if (_manager is null) return Task.FromResult(false);
        try
        {
            var limited = LimitLength(html);
            var clip = ClipData.NewHtmlText("AwAUI", limited, limited);
            _manager.PrimaryClip = clip;
            return Task.FromResult(true);
        }
        catch (Java.Lang.SecurityException)
        {
            return Task.FromResult(false);
        }
    }

    public override Task<bool> ClearAsync()
    {
        if (_manager is null) return Task.FromResult(false);
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(28))
            {
                _manager.ClearPrimaryClip();
                return Task.FromResult(true);
            }
            _manager.PrimaryClip = ClipData.NewPlainText("AwAUI", string.Empty);
            return Task.FromResult(true);
        }
        catch (Java.Lang.SecurityException)
        {
            return Task.FromResult(false);
        }
    }
}

/// <summary>Android 平台系统设置（双击阈值、字体缩放、系统强调色、高对比度、设备形态与指针能力）。</summary>
public sealed class AndroidPlatformSettings : PlatformSettings
{
    readonly int _touchSlop;
    readonly TimeSpan _doubleClickTime;
    double _fontScale;
    bool _highContrast;
    Color? _accentColor;
    DeviceFormFactor _formFactor;
    PointerCapability _primaryPointer;
    PointerCapability _anyPointer;

    public AndroidPlatformSettings(Context context)
    {
        var vc = ViewConfiguration.Get(context);
        double density = AndroidInputMapping.NormalizeScale(context.Resources?.DisplayMetrics?.Density ?? 1.0);
        _touchSlop = vc is not null ? (int)Math.Ceiling(vc.ScaledTouchSlop / density) : 16;
        int tapTimeout = ViewConfiguration.DoubleTapTimeout;
        _doubleClickTime = TimeSpan.FromMilliseconds(tapTimeout > 0 ? tapTimeout : 300);
        var config = context.Resources?.Configuration;
        _fontScale = MobileScreenGeometry.NormalizeFontScale(config?.FontScale ?? 1.0);
        _highContrast = QueryHighContrast(context);
        _accentColor = QueryAccentColor(context);
        (_formFactor, _primaryPointer, _anyPointer) = QueryFormFactorAndPointers(context, config);
    }

    public override DeviceFormFactor FormFactor => _formFactor;

    public override Color? AccentColor => _accentColor;

    public override bool HighContrast => _highContrast;

    public override TimeSpan DoubleClickTime => _doubleClickTime;

    public override double TouchDoubleClickDistance => Math.Max(16, _touchSlop);

    public override PointerCapability PrimaryPointerCapability => _primaryPointer;

    public override PointerCapability AnyPointerCapability => _anyPointer;

    public override double FontScale => _fontScale;

    internal void UpdateFromConfiguration(Context context, Configuration? config)
    {
        var effectiveConfig = config ?? context.Resources?.Configuration;
        _fontScale = MobileScreenGeometry.NormalizeFontScale(effectiveConfig?.FontScale ?? 1.0);
        _highContrast = QueryHighContrast(context);
        _accentColor = QueryAccentColor(context);
        (_formFactor, _primaryPointer, _anyPointer) = QueryFormFactorAndPointers(context, effectiveConfig);
        OnChanged();
    }

    internal void NotifyChanged() => OnChanged();

    static (DeviceFormFactor FormFactor, PointerCapability Primary, PointerCapability Any) QueryFormFactorAndPointers(
        Context context,
        Configuration? config)
    {
        int uiMode = 0;
        try
        {
            if (context.GetSystemService(Context.UiModeService) is UiModeManager uiModeManager)
                uiMode = (int)uiModeManager.CurrentModeType;
        }
        catch
        {
            // 部分精简宿主环境无法访问 UiModeManager，回退到 Configuration.UiMode。
        }
        if ((uiMode & AndroidInputMapping.UiModeTypeMask) == 0 && config is not null)
            uiMode = (int)config.UiMode;

        bool hasLeanback = false;
        bool hasTouchscreen = true;
        try
        {
            if (context.PackageManager is { } pm)
            {
                hasLeanback = pm.HasSystemFeature(PackageManager.FeatureLeanback);
                hasTouchscreen = pm.HasSystemFeature(PackageManager.FeatureTouchscreen);
            }
        }
        catch
        {
            // PackageManager 不可用时保持默认值。
        }

        int smallestWidthDp = config?.SmallestScreenWidthDp ?? 0;
        var formFactor = AndroidInputMapping.ResolveFormFactor(uiMode, hasLeanback, smallestWidthDp);
        bool hasFinePointer = HasFinePointerDevice();
        var (primary, any) = AndroidInputMapping.ResolvePointerCapabilities(formFactor, hasTouchscreen, hasFinePointer);
        return (formFactor, primary, any);
    }

    static bool HasFinePointerDevice()
    {
        try
        {
            var ids = InputDevice.GetDeviceIds();
            if (ids is null) return false;
            for (int i = 0; i < ids.Length; i++)
            {
                using var device = InputDevice.GetDevice(ids[i]);
                if (device is null || device.IsVirtual) continue;
                var sources = device.Sources;
                if ((sources & InputSourceType.Mouse) == InputSourceType.Mouse
                    || (sources & InputSourceType.Touchpad) == InputSourceType.Touchpad
                    || (sources & InputSourceType.Trackball) == InputSourceType.Trackball)
                {
                    return true;
                }
            }
        }
        catch
        {
            // 忽略设备枚举异常，回退为无鼠标。
        }
        return false;
    }

    static bool QueryHighContrast(Context context)
    {
        try
        {
            var resolver = context.ContentResolver;
            if (resolver is null) return false;
            return Settings.Secure.GetInt(resolver, "high_text_contrast_enabled", 0) != 0;
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }

    static Color? QueryAccentColor(Context context)
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                int argb = context.GetColor(global::Android.Resource.Color.SystemAccent1500);
                return ColorFromArgb(argb);
            }
            using var tv = new TypedValue();
            if (context.Theme is { } theme && theme.ResolveAttribute(global::Android.Resource.Attribute.ColorAccent, tv, true)
                && tv.Type is >= DataType.FirstColorInt and <= DataType.LastColorInt)
            {
                return ColorFromArgb(tv.Data);
            }
        }
        catch
        {
            // 部分精简主题未定义 ColorAccent，返回 null。
        }
        return null;
    }

    static Color ColorFromArgb(int argb) =>
        new((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF), (byte)((argb >> 24) & 0xFF));
}

/// <summary>Android 深色模式偏好（<see cref="Configuration.UiMode"/>）。</summary>
public sealed class AndroidAppearancePreference : IAppearancePreference
{
    bool _prefersDark;

    public AndroidAppearancePreference(Context context)
    {
        _prefersDark = IsDark(context.Resources?.Configuration);
    }

    public bool PrefersDark => _prefersDark;
    public event Action<bool>? PrefersDarkChanged;

    internal void UpdateFromConfiguration(Configuration? config)
    {
        bool dark = IsDark(config);
        if (dark == _prefersDark) return;
        _prefersDark = dark;
        PrefersDarkChanged?.Invoke(dark);
    }

    static bool IsDark(Configuration? config) =>
        config is not null && (config.UiMode & UiMode.NightMask) == UiMode.NightYes;
}

/// <summary>Android 减少动态效果偏好（<c>Settings.Global.AnimatorDurationScale == 0</c>）。</summary>
public sealed class AndroidReducedMotionPreference : IReducedMotionPreference, IDisposable
{
    readonly ContentResolver? _resolver;
    bool _prefersReducedMotion;

    public AndroidReducedMotionPreference(Context context)
    {
        _resolver = context.ContentResolver;
        _prefersReducedMotion = Query();
    }

    public bool PrefersReducedMotion => _prefersReducedMotion;
    public event Action<bool>? PrefersReducedMotionChanged;

    internal void Refresh()
    {
        bool next = Query();
        if (next == _prefersReducedMotion) return;
        _prefersReducedMotion = next;
        PrefersReducedMotionChanged?.Invoke(next);
    }

    bool Query()
    {
        if (_resolver is null) return false;
        try
        {
            float scale = Settings.Global.GetFloat(_resolver, Settings.Global.AnimatorDurationScale, 1f);
            return scale <= 0f;
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }

    public void Dispose() { }
}
