using AwAUI;
using AwAUI.Desktop;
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
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj），Release 与发布输出里没有它：
            // F12 拾取元素，Ctrl+Shift+I / Cmd+Option+I 开关面板，--devtools 启动即打开
            .UseDevToolsPanel()
#endif
//+:cnd:noEmit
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
    // 主视图：桌面端放进主窗口，浏览器 / 移动端直接作为整个视图
    protected override Node CreateMainView() => new MainPage();

    // 只在桌面端生效；窗口默认居中
    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "AwAUIApp";
        options.Size = new Size(920, 620);
    }
}
