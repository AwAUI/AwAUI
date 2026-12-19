using Android.App;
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
        | ConfigChanges.FontScale)]
public sealed class MainActivity : AwAUIActivity
{
    // OpenGL ES 渲染、系统字体与主题都是默认值
    protected override Application CreateApplication(AppHostContext context) =>
        new App("Android · " + context.Renderer.Name);

    protected override void Configure(AndroidAppBuilder builder) =>
        builder.ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.Default));
}
