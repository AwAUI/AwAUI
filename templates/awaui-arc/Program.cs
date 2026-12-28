using AwA.Arc;
using AwAUI;
using AwAUI.Desktop;

namespace AwAUIArcApp;

public static class Program
{
    public static int Main(string[] args)
    {
        ArcControls.Register();
        return AwAppBuilder.Create()
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj），Release 与发布输出里没有它：
            // F12 拾取元素，Ctrl+Shift+I / Cmd+Option+I 开关面板，--devtools 启动即打开
            .UseDevToolsPanel()
#endif
//+:cnd:noEmit
//#endif
            // 注册 AwA.Arc 主题并自动绑定到窗口根元素，构建器不再套用默认的 Fluent 主题
            .UseArcTheme()
            .Run<MainPage>(args, window =>
            {
                window.Title = "AwAUIArcApp";
                window.Size = new Size(1120, 740);
            });
    }
}
