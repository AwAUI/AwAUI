using System;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUICSharpApp;

public static class Program
{
    public static int Main(string[] args)
    {
        bool preferGpu = Array.IndexOf(args, "--software") < 0;
        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(preferGpu)
            .UseDefaultTextEngine()
            .ConfigureHost(host => host.UseFluentTheme())
            .Run<CodeFirstApp>(args);
    }
}

public sealed class CodeFirstApp : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "AwAUICSharpApp",
                    Size = new Size(760, 520),
                })
                {
                    Content = new MainView(),
                };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new MainView();
                break;
        }
    }
}
