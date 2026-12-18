using AwAUI;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Diagnostics;
using AwAUI.Platform;
using AwAUI.UI;
using TodoApp;

var builder = AwAppBuilder.Create();

if (DiagnosticsFeature.IsEnabled)
{
    builder.ConfigureHost((host, ctx) =>
    {
        // F12 自动打开内嵌检查器窗口；传 --devtools 启动时立即打开。
        DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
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
