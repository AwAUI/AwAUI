using System;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Extensions.DependencyInjection;

/// <summary>
/// 把平台服务注册进内置容器（design/59 §3）：ViewModel 与服务可以直接构造函数注入 <see cref="Clipboard"/>、
/// <see cref="StorageProvider"/>、<see cref="DialogService"/> 等。<see cref="Hosting.AwAuiHostBuilder"/> 构建内置容器时默认调用。
/// </summary>
public static class PlatformServiceCollectionExtensions
{
    /// <summary>
    /// 以瞬态工厂注册 <see cref="PlatformServices"/> 及其全部服务类型（已注册的类型保留原注册）。每次解析都取
    /// <c>Application.Current.Platform</c> 的当前值：服务跟随当前活动窗口（对话框挂在活动窗口上），应用尚未运行时为
    /// <see cref="PlatformServices.Detached"/> 的占位实现。
    /// </summary>
    public static AwAuiServiceCollection AddPlatformServices(this AwAuiServiceCollection services)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        TryAdd(services, static p => p);
        TryAdd(services, static p => p.Clipboard);
        TryAdd(services, static p => p.Files);
        TryAdd(services, static p => p.Launcher);
        TryAdd(services, static p => p.Notifications);
        TryAdd(services, static p => p.Screens);
        TryAdd(services, static p => p.HotKeys);
        TryAdd(services, static p => p.Tray);
        TryAdd(services, static p => p.MenuBar);
        TryAdd(services, static p => p.Preferences);
        TryAdd(services, static p => p.SecureStorage);
        TryAdd(services, static p => p.Share);
        TryAdd(services, static p => p.Haptics);
        TryAdd(services, static p => p.Dialogs);
        TryAdd(services, static p => p.Paths);
        return services;
    }

    static PlatformServices Current => Application.Current?.Platform ?? PlatformServices.Detached;

    static void TryAdd<TService>(AwAuiServiceCollection services, Func<PlatformServices, TService> select) where TService : class
    {
        if (services.Contains<TService>()) return;
        services.AddTransient<TService>(_ => select(Current));
    }
}
