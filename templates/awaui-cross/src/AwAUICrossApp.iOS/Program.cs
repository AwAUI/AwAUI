using System;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.iOS;
using AwAUI.Platform;
using AwAUI.Rhi.Metal;
using AwAUI.Text;
//#if (UseFluent)
using AwAUI.Themes.Fluent;
//#endif
using AwAUI.UI;

namespace AwAUICrossApp.iOS;

public static class Program
{
    public static void Main(string[] args)
    {
        IosApplication.Run(args, platform =>
        {
            RenderBackend renderer = MetalRenderer.Create(preferGpu: true);
            platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.Default);

            SystemFontProvider fontProvider = platform.GetService<SystemFontProvider>() ?? SystemFonts.Default;
            var textEngine = new DefaultTextEngine(new FontCollection { SystemFonts = fontProvider });
            WindowImpl window = platform.CreateWindow(new WindowOptions { Title = "AwAUICrossApp" });

            var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, textEngine)
            {
//#if (UseFluent)
                HostConfiguring = host => host.UseFluentTheme(),
//#endif
            };
            IDisposable session = lifetime.Attach(new App("iOS · " + renderer.Name), args);
            return new CompositeDisposable(session, renderer);
        });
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
