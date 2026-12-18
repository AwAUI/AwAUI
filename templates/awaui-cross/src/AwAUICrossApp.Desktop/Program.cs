using AwAUI.Desktop;
//#if (IncludeDevTools)
using AwAUI.DevTools;
//#endif

namespace AwAUICrossApp.Desktop;

public static class Program
{
    public static int Main(string[] args) =>
        AwAppBuilder.Create()
//#if (IncludeDevTools)
            // F12 拾取元素，Ctrl+Shift+I / Cmd+Option+I 开关面板；启动参数 --devtools 直接打开
            .ConfigureHost((host, ctx) => DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine))
//#endif
            .RunApplication(new App("Desktop"), args);
}
