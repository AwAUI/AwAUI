using Android.App;
using Android.Content.PM;
using AwAUI;
using AwAUI.Android;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUIAndroidApp;

/// <summary>
/// Android 主入口 Activity：<see cref="AwAUIActivity"/> 接管生命周期、安全区、返回键与配置变更，
/// 默认 OpenGL ES GPU 渲染（不可用时自动回退软件渲染）、系统字体与 Fluent 主题。
/// </summary>
[Activity(
    Label = "AwAUIAndroidApp",
    MainLauncher = true,
    Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.KeyboardHidden
        | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.UiMode
        | ConfigChanges.FontScale)]
public sealed class MainActivity : AwAUIActivity
{
    // 页面用平台服务做触觉反馈与状态栏切换，所以从上下文取平台
    protected override Node CreateMainView(AppHostContext context) =>
        new MainPage(context.Platform, context.Renderer.Name);

    protected override void Configure(AndroidAppBuilder builder) =>
        builder
            .UseStyleSheet(MainPage.Styles)
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent))
            .ConfigureHost(host => host.ClearColor = new Color(15, 23, 42, 255));
}
