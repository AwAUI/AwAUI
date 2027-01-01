using Android.App;
//#if (AndroidTv)
using Android.Content;
//#endif
using Android.Content.PM;
using AwAUI;
using AwAUI.Android;
using AwAUI.Platform;
using AwAUI.UI;
using Application = AwAUI.UI.Application;

namespace AwAUICrossApp.Android;

[Activity(
    Label = "AwAUICrossApp",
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
    // OpenGL ES 渲染、系统字体与主题都是默认值
    protected override Application CreateApplication(AppHostContext context) =>
        new App("Android · " + context.Renderer.Name);

    protected override void Configure(AndroidAppBuilder builder) =>
        builder
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj）：面板停靠在应用视图里，右下角按钮或三指轻触开关；
            // UseRemoteDevTools：电脑上先运行 adb forward tcp:9230 tcp:9230，再连 ws://127.0.0.1:9230/devtools
            .UseDevToolsPanel()
            .UseRemoteDevTools()
#endif
//+:cnd:noEmit
//#endif
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.Default));
}
