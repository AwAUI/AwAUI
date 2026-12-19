using Android.App;
using Android.Content.PM;
using Android.Util;
using AwAUI.Android;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Samples.MobileServices.Android;

/// <summary>
/// Android 入口：与 awaui-android-app 模板相同的 <see cref="AwAUIActivity"/> 写法。
/// <c>adb shell am start -n com.awaui.mobileservices/... --es scenario &lt;场景&gt;</c> 在启动后自动运行一个场景，结果见 logcat 标签 AwAUIServices。
/// </summary>
[Activity(
    Label = "AwAUI Services",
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
    const string Tag = "AwAUIServices";

    protected override Node CreateMainView(AppHostContext context) =>
        new ServicesPage(msg => Log.Info(Tag, msg), Intent?.GetStringExtra("scenario"));

    protected override void Configure(AndroidAppBuilder builder) =>
        builder
            .UseStyleSheet(ServicesPage.Styles)
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent))
            .ConfigureHost(host => host.ClearColor = new Color(15, 23, 42, 255));
}
