using System;
using AwAUI;
using AwAUI.Desktop;
//#if (IncludeDevTools)
using AwAUI.DevTools;
//#endif
//#if (UseFluent)
using AwAUI.Themes.Fluent;
//#endif

namespace AwAUICrossApp.Desktop;

public static class Program
{
    public static int Main(string[] args)
    {
        bool preferGpu = Array.IndexOf(args, "--software") < 0;
//#if (IncludeDevTools)
        bool openDevTools = Array.IndexOf(args, "--devtools") >= 0;
//#endif

        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(preferGpu)
            .UseDefaultTextEngine()
            .ConfigureHost((host, ctx) =>
            {
//#if (UseFluent)
                host.UseFluentTheme();
//#endif
//#if (IncludeDevTools)
                var panel = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
                if (openDevTools) panel.Open();
//#endif
            })
            .RunApplication(() => new App("Desktop"), args);
    }
}
