using System;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using PureCSharpTodo;

bool preferGpu = Array.IndexOf(args, "--software") < 0;

return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(preferGpu)
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme())
    .Run<PureCSharpApplication>(args);

namespace PureCSharpTodo
{
    /// <summary>桌面与浏览器共用的应用入口；根视图就是一个普通的 C# 组件。</summary>
    public sealed class PureCSharpApplication : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            switch (Lifetime)
            {
                case DesktopApplicationLifetime desktop:
                    desktop.MainWindow = new Window(new WindowOptions
                    {
                        Title = "AwAUI · PureCSharpTodo (100% C#)",
                        Size = new Size(700, 640),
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
