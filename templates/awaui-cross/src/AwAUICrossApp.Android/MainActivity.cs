using System;
using Android.App;
using Android.Content.PM;
using Android.OS;
using AwAUI;
using AwAUI.Android;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Rhi.Gles;
using AwAUI.Text;
//#if (UseFluent)
using AwAUI.Themes.Fluent;
//#endif
using AwAUI.UI;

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
public sealed class MainActivity : AwAUIAndroidActivity
{
    protected override IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState)
    {
        RenderBackend renderer = GlesRenderer.Create(preferGpu: true);
        platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.Default);

        var textEngine = new DefaultTextEngine(new FontCollection { SystemFonts = SystemFonts.Default });
        WindowImpl window = platform.CreateWindow(new WindowOptions { Title = "AwAUICrossApp" });

        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, textEngine)
        {
//#if (UseFluent)
            HostConfiguring = host => host.UseFluentTheme(),
//#endif
        };
        IDisposable session = lifetime.Attach(new App("Android · " + renderer.Name), Array.Empty<string>());
        return new CompositeDisposable(session, renderer);
    }

    sealed class CompositeDisposable(IDisposable session, RenderBackend renderer) : IDisposable
    {
        public void Dispose()
        {
            session.Dispose();
            renderer.Dispose();
        }
    }
}
