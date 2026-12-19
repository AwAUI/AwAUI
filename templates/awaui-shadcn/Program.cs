using AwAUI;
using AwAUI.Desktop;
using AwAUI.Shadcn;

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
            // 注册 shadcn/ui 样式并声明为应用主题，构建器因此不再套用默认的 Fluent
            .UseShadcnTheme()
            .Run<MainPage>(args, window =>
            {
                window.Title = "AwAUIShadcnApp";
                window.Size = new Size(1120, 740);
            });
}
