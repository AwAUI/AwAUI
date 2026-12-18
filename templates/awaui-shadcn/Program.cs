using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace AwAUIShadcnApp;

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
            .Run<ShadcnApp>(args);
}

public sealed class ShadcnApp : Application
{
    public override void Initialize() => ShadcnTheme.Register();

    // 主视图：桌面端放进主窗口，浏览器 / 移动端直接作为整个视图
    protected override Node CreateMainView() => new MainPage();

    // 只在桌面端生效；窗口默认居中
    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "AwAUIShadcnApp";
        options.Size = new Size(1120, 740);
    }
}
