using System;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.iOS;
using AwAUI.Platform;
using AwAUI.Rhi.Metal;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUIIosApp;

/// <summary>
/// iOS 应用入口（组合根）：使用 <see cref="IosApplication.Run"/> 启动 UIKit 消息循环，
/// 并在场景/应用就绪后装配 <see cref="IosPlatform"/>、<see cref="MetalRenderer"/>、
/// 系统字体提供者与 <see cref="AwApp.CreateHost"/>。
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        IosApplication.Run(args, platform =>
        {
            RenderBackend renderer = MetalRenderer.Create(preferGpu: true);
            platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent);

            SystemFontProvider fontProvider = platform.GetService<SystemFontProvider>() ?? SystemFonts.Default;
            var fonts = new FontCollection { SystemFonts = fontProvider };
            var textEngine = new DefaultTextEngine(fonts);

            var options = new WindowOptions
            {
                Title = "AwAUIIosApp",
            };

            var root = new MainPage(platform, renderer.Name);
            UIHost host = AwApp.CreateHost(platform, options, renderer, textEngine, root, MainPage.Styles);
            host.ClearColor = new Color(15, 23, 42, 255);
            host.RequestFrame();

            return new AppSession(host, renderer);
        });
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
