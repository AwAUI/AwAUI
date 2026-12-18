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
/// 跨端共享 <see cref="Application"/>：<see cref="CreateMainView"/> 返回唯一的主视图，桌面 / 浏览器 / iOS / Android / HarmonyOS / 无头测试共用。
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

    // 每端的入口构建器把主视图放到合适的位置：桌面端放进主窗口，浏览器 / 移动端 / 无头测试直接作为整个视图
    protected override Node CreateMainView() => new MainPage { PlatformLabel = PlatformLabel };

    // 只在桌面端生效；未设置的标题默认取程序集名，窗口默认居中
    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "AwAUICrossApp";
        options.Size = new Size(1040, 700);
    }
}
