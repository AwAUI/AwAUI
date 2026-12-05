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
using AwAUI.UI;

namespace AwAUIAndroidApp;

/// <summary>
/// Android 主入口 Activity：继承 <see cref="AwAUIAndroidActivity"/> 自动接管生命周期、安全区、
/// 返回键与配置变更，并在 <see cref="OnAttachPlatform"/> 中装配 <see cref="GlesRenderer"/> 与 <see cref="AwApp.CreateHost"/>。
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
public sealed class MainActivity : AwAUIAndroidActivity
{
    protected override IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState)
    {
        RenderBackend renderer = GlesRenderer.Create(preferGpu: true);
        platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent);

        var fonts = new FontCollection { SystemFonts = SystemFonts.Default };
        var textEngine = new DefaultTextEngine(fonts);

        var options = new WindowOptions
        {
            Title = "AwAUIAndroidApp",
        };

        var root = new MainPage(platform, renderer.Name);
        UIHost host = AwApp.CreateHost(platform, options, renderer, textEngine, root, MainPage.Styles);
        host.ClearColor = new Color(15, 23, 42, 255);
        host.RequestFrame();

        return new AppSession(host, renderer);
    }

    sealed class AppSession : IDisposable
    {
        readonly UIHost _host;
        readonly RenderBackend _renderer;
        bool _disposed;

        public AppSession(UIHost host, RenderBackend renderer)
        {
            _host = host;
            _renderer = renderer;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _host.Dispose();
            _renderer.Dispose();
        }
    }
}
