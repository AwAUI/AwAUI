using System;
using AwAUI;
using AwAUI.Desktop;
//#if (IncludeDevTools)
using AwAUI.DevTools;
//#endif
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace AwAUIShadcnApp;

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
                var panel = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
                if (openDevTools) panel.Open();
            })
//#endif
            .Run<ShadcnApp>(args);
    }
}

public sealed class ShadcnApp : Application
{
    public override void Initialize() => ShadcnTheme.Register();

    public override void OnFrameworkInitializationCompleted()
    {
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "AwAUIShadcnApp",
                    Size = new Size(1120, 740),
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
