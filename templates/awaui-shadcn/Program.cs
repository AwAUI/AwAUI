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
    public static int Main(string[] args) =>
        AwAppBuilder.Create()
//#if (IncludeDevTools)
            // F12 拾取元素，Ctrl+Shift+I / Cmd+Option+I 开关面板；启动参数 --devtools 直接打开
            .ConfigureHost((host, ctx) => DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine))
//#endif
            .Run<ShadcnApp>(args);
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
