using System;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUIMvvmApp;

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
            .Run<MvvmApp>(args);
    }
}

public sealed class MvvmApp : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "AwAUIMvvmApp",
                    Size = new Size(980, 680),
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
