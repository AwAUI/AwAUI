using System;
using AwAUI.iOS;
using AwAUI.Platform;

namespace AwAUI.Samples.MobileServices.iOS;

/// <summary>
/// iOS 入口：与 awaui-ios-app 模板相同的 <see cref="IosAppBuilder"/> 写法。
/// <c>SIMCTL_CHILD_AWAUI_SERVICES_SCENARIO=&lt;场景&gt; xcrun simctl launch ...</c> 在启动后自动运行一个场景。
/// </summary>
public static class Program
{
    public static void Main(string[] args) =>
        IosAppBuilder.Create()
            .UseStyleSheet(ServicesPage.Styles)
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent))
            .ConfigureHost(host => host.ClearColor = new Color(15, 23, 42, 255))
            .Run(args, _ => new ServicesPage(Console.WriteLine, Environment.GetEnvironmentVariable("AWAUI_SERVICES_SCENARIO")));
}
