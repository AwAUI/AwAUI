using System;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

bool extended = Array.IndexOf(args, "--system") < 0;
bool preferGpu = Array.IndexOf(args, "--software") < 0;

return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(preferGpu)
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme())
    .RunApplication(new TitleBarApplication(extended), args);

sealed class TitleBarApplication(bool extended) : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop) return;

        desktop.MainWindow = new Window(new WindowOptions
        {
            Title = extended ? "Title bar demo · Extended client area" : "Title bar demo · System",
            Size = new Size(720, 340),
            // Microsoft recommends <= 330 epx minimum width so Windows 11 Snap Layouts can snap into narrow zones.
            MinWidth = 330,
            MinHeight = 250,
            Decorations = extended ? WindowDecorations.ExtendClientArea : WindowDecorations.System,
        })
        {
            Content = new TitleBarDemo.App
            {
                Extended = extended,
                // AppKit still owns its traffic-light buttons in this mode.
                ShowAppButtons = extended && !OperatingSystem.IsMacOS(),
            },
        };
    }
}
