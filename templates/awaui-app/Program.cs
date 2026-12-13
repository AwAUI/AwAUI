using System;
using AwAUI;
using AwAUI.Desktop;
//#if (IncludeDevTools)
using AwAUI.DevTools;
//#endif
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUIApp;

/// <summary>
/// 应用入口（组合根）：默认启用 GPU 硬件渲染（可用 <c>--software</c> 回退到软件光栅），
/// 并通过 <see cref="Application"/> 统一桌面与单视图生命周期。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        bool preferGpu = Array.IndexOf(args, "--software") < 0;
//#if (IncludeDevTools)
        bool openDevTools = Array.IndexOf(args, "--devtools") >= 0;
//#endif

        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(preferGpu)
            .UseDefaultTextEngine()
//#if (IncludeDevTools)
            .ConfigureHost((host, ctx) =>
            {
                host.UseFluentTheme();
                var panel = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
                if (openDevTools) panel.Open();
            })
//#else
            .ConfigureHost(host => host.UseFluentTheme())
//#endif
            .Run<App>(args);
    }
}

public sealed class App : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "AwAUIApp",
                    Size = new Size(920, 620),
                })
                {
                    Content = new MainPage(),
                };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new MainPage();
                break;
        }
    }
}
