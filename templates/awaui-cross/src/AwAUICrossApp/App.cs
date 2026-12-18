using AwAUI;
using AwAUI.Platform;
//#if (UseShadcn)
using AwAUI.Shadcn;
//#endif
//#if (UseArc)
using AwA.Arc;
//#endif
using AwAUI.UI;
using AwAUICrossApp.Pages;

namespace AwAUICrossApp;

/// <summary>
/// 跨端共享 <see cref="Application"/>：桌面端创建原生窗口，浏览器 / iOS / Android / HarmonyOS / 无头测试复用同一主视图。
/// </summary>
public sealed class App : Application
{
    public string PlatformLabel { get; }

    public App(string platformLabel = "Cross-Platform") => PlatformLabel = platformLabel;

    public App() : this("Cross-Platform")
    {
    }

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

    public override void OnFrameworkInitializationCompleted()
    {
        var page = new MainPage { PlatformLabel = PlatformLabel };
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "AwAUICrossApp",
                    Size = new Size(1040, 700),
                })
                {
                    Content = page,
                };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = page;
                break;
        }
    }
}
