using Android.App;
//#if (AndroidTv)
using Android.Content;
//#endif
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
//#if (AndroidTv)
        | ConfigChanges.Navigation
//#endif
        | ConfigChanges.FontScale)]
//#if (AndroidTv)
[IntentFilter(
    new[] { Intent.ActionMain },
    Categories = new[] { Intent.CategoryLeanbackLauncher })]
//#endif
public sealed class MainActivity : AwAUIActivity
{
    // 页面用平台服务做触觉反馈与状态栏切换，所以从上下文取平台
    protected override Node CreateMainView(AppHostContext context) =>
        new MainPage(context.Platform, context.Renderer.Name);

    protected override void Configure(AndroidAppBuilder builder) =>
        builder
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj），Release 与发布输出里没有它：
            // 面板停靠在应用视图里，右下角按钮或三指轻触开关；UseRemoteDevTools 让电脑上的 DevTools 经端口转发连进来（见 README）
            // 电脑上先运行 adb forward tcp:9230 tcp:9230，再连 ws://127.0.0.1:9230/devtools
            .UseDevToolsPanel()
            .UseRemoteDevTools()
#endif
//+:cnd:noEmit
//#endif
            .UseStyleSheet(MainPage.Styles)
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent))
            .ConfigureHost(host => host.ClearColor = new Color(15, 23, 42, 255));
}
