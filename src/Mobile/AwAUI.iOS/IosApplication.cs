using System;
using AwAUI.Platform;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

/// <summary>
/// iOS 应用启动入口（design/24 §3.2）：封装 <see cref="UIApplication.Main(string[], string?, Type?)"/>、
/// <see cref="AwAUIAppDelegate"/> 与 <see cref="AwAUISceneDelegate"/>，自动接线前后台、激活状态与内存压力回调。
/// </summary>
public static class IosApplication
{
    static Func<IosPlatform, IDisposable?>? s_configure;

    /// <summary>配置平台挂载委托（供自定义 Info.plist 场景代理或显式启动前注册）。</summary>
    public static void Configure(Func<IosPlatform, IDisposable?> configure)
    {
        s_configure = configure ?? throw new ArgumentNullException(nameof(configure));
    }

    /// <summary>启动 iOS 应用消息循环，并在 UIKit 就绪后调用 <paramref name="configure"/> 挂载 UI 根。</summary>
    public static void Run(string[] args, Func<IosPlatform, IDisposable?> configure)
    {
        Configure(configure);
        UIApplication.Main(args ?? Array.Empty<string>(), null, typeof(AwAUIAppDelegate));
    }

    internal static IDisposable? Attach(IosPlatform platform) => s_configure?.Invoke(platform);
}

/// <summary>
/// AwAUI 默认 <see cref="UIApplicationDelegate"/>：管理单窗口 iOS 生命周期并把系统事件转发给 <see cref="IosWindow"/>。
/// </summary>
[Preserve(AllMembers = true)]
[Register("AwAUIAppDelegate")]
public class AwAUIAppDelegate : UIApplicationDelegate
{
    IosPlatform? _platform;
    IDisposable? _session;

    public override UIWindow? Window { get; set; }

    /// <summary>当前应用绑定的 <see cref="IosPlatform"/>。</summary>
    protected IosPlatform? Platform => _platform;

    /// <summary>子类可重写以替代 <see cref="IosApplication.Run"/> 传入的静态工厂。</summary>
    protected virtual IDisposable? OnAttachPlatform(IosPlatform platform) => IosApplication.Attach(platform);

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        // iOS 27+ Scene 生命周期模式下由 AwAUISceneDelegate.WillConnect 负责创建平台与窗口
        if (NSBundle.MainBundle.ObjectForInfoDictionary("UIApplicationSceneManifest") is not null)
            return true;

        _platform = new IosPlatform();
        _session = OnAttachPlatform(_platform);
        Window = _platform.CurrentWindow?.NativeWindow;
        return true;
    }

    public override void OnActivated(UIApplication application) =>
        _platform?.CurrentWindow?.NotifyActivated(true);

    public override void OnResignActivation(UIApplication application) =>
        _platform?.CurrentWindow?.NotifyActivated(false);

    public override void DidEnterBackground(UIApplication application) =>
        _platform?.CurrentWindow?.NotifyLifecycle(AppLifecycle.Background);

    public override void WillEnterForeground(UIApplication application) =>
        _platform?.CurrentWindow?.NotifyLifecycle(AppLifecycle.Foreground);

    public override void ReceiveMemoryWarning(UIApplication application) =>
        _platform?.CurrentWindow?.NotifyMemoryPressure();

    public override bool OpenUrl(UIApplication application, NSUrl url, NSDictionary options)
    {
        _platform?.HandleOpenUrl(url);
        return true;
    }

    public override bool ContinueUserActivity(UIApplication application, NSUserActivity userActivity, UIApplicationRestorationHandler completionHandler) =>
        _platform?.HandleUserActivity(userActivity) ?? false;

    public override void WillTerminate(UIApplication application)
    {
        try
        {
            _session?.Dispose();
        }
        finally
        {
            _session = null;
            _platform?.Dispose();
            _platform = null;
        }
    }
}

/// <summary>
/// AwAUI 默认 <see cref="UIWindowSceneDelegate"/>（支持 iPadOS 多 Scene 与 Stage Manager）：
/// 为每个 <see cref="UIWindowScene"/> 创建独立的 <see cref="IosPlatform"/> 并转发场景生命周期事件。
/// </summary>
[Preserve(AllMembers = true)]
[Register("AwAUISceneDelegate")]
public class AwAUISceneDelegate : UIWindowSceneDelegate
{
    IosPlatform? _platform;
    IDisposable? _session;

    public override UIWindow? Window { get; set; }

    protected IosPlatform? Platform => _platform;

    protected virtual IDisposable? OnAttachPlatform(IosPlatform platform) => IosApplication.Attach(platform);

    public override void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        if (scene is not UIWindowScene windowScene) return;
        _platform = new IosPlatform(windowScene);
        _session = OnAttachPlatform(_platform);
        Window = _platform.CurrentWindow?.NativeWindow;

        if (connectionOptions.UrlContexts is { Count: > 0 } urlContexts)
        {
            foreach (UIOpenUrlContext ctx in urlContexts)
                _platform.HandleOpenUrl(ctx.Url);
        }
        if (connectionOptions.UserActivities is { Count: > 0 } activities)
        {
            foreach (NSUserActivity activity in activities)
                _platform.HandleUserActivity(activity);
        }
    }

    public override void OpenUrlContexts(UIScene scene, NSSet<UIOpenUrlContext> urlContexts)
    {
        if (_platform is null || urlContexts is null) return;
        foreach (UIOpenUrlContext ctx in urlContexts)
            _platform.HandleOpenUrl(ctx.Url);
    }

    public override void ContinueUserActivity(UIScene scene, NSUserActivity userActivity) =>
        _platform?.HandleUserActivity(userActivity);

    public override void DidBecomeActive(UIScene scene) =>
        _platform?.CurrentWindow?.NotifyActivated(true);

    public override void WillResignActive(UIScene scene) =>
        _platform?.CurrentWindow?.NotifyActivated(false);

    public override void DidEnterBackground(UIScene scene) =>
        _platform?.CurrentWindow?.NotifyLifecycle(AppLifecycle.Background);

    public override void WillEnterForeground(UIScene scene) =>
        _platform?.CurrentWindow?.NotifyLifecycle(AppLifecycle.Foreground);

    public override void DidDisconnect(UIScene scene)
    {
        try
        {
            _session?.Dispose();
        }
        finally
        {
            _session = null;
            _platform?.Dispose();
            _platform = null;
            Window = null;
        }
    }
}
