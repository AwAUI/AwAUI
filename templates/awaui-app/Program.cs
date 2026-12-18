using AwAUI;
using AwAUI.Desktop;
//#if (IncludeDevTools)
using AwAUI.DevTools;
//#endif
using AwAUI.Platform;
//#if (UseShadcn)
using AwAUI.Shadcn;
//#endif
//#if (UseArc)
using AwA.Arc;
//#endif
using AwAUI.UI;

namespace AwAUIApp;

/// <summary>
/// 应用入口（组合根）。默认值已经覆盖平台、GPU 渲染（<c>--software</c> 回退软件渲染）、文本引擎与主题，
/// 只有需要偏离默认值时才在这里调用 <c>Use*</c> 方法。
/// </summary>
public static class Program
{
    public static int Main(string[] args) =>
        AwAppBuilder.Create()
//#if (IncludeDevTools)
            // F12 拾取元素，Ctrl+Shift+I / Cmd+Option+I 开关面板；启动参数 --devtools 直接打开
            .ConfigureHost((host, ctx) => DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine))
//#endif
            .Run<App>(args);
}

public sealed class App : Application
{
//#if (UseTailwind)
    public override void Initialize()
    {
//#if (UseShadcn)
        ShadcnTheme.Register();
//#endif
//#if (UseArc)
        ArcControls.Register();
        ArcTheme.Register();
        // Arc 接管应用外观，桌面构建器因此不再套用默认的 Fluent 主题
        AppTheme.Use("arc");
//#endif
    }

//#endif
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
