using System;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Diagnostics;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using TodoApp;

bool preferGpu = Array.IndexOf(args, "--software") < 0;
bool openDevTools = Array.IndexOf(args, "--devtools") >= 0;

var builder = AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(preferGpu)
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme());

if (DiagnosticsFeature.IsEnabled)
{
    builder.ConfigureHost((host, ctx) =>
    {
        // F12 自动打开内嵌检查器窗口；传 --devtools 启动时立即打开。
        var panel = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
        if (openDevTools) panel.Open();
    });
}

return builder.Run<TodoApplication>(args);

namespace TodoApp
{
    public sealed class TodoApplication : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            switch (Lifetime)
            {
                case DesktopApplicationLifetime desktop:
                    desktop.MainWindow = new Window(new WindowOptions
                    {
                        Title = "AwAUI · TodoApp (F12 for DevTools)",
                        Size = new Size(640, 560),
                    })
                    {
                        Content = new App(),
                    };
                    break;
                case SingleViewApplicationLifetime singleView:
                    singleView.MainView = new App();
                    break;
            }
        }
    }
}
