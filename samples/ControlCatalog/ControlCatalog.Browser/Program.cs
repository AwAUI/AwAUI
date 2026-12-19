using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Samples.Browser;
using AwAUI.Themes.Fluent;

namespace ControlCatalog.Browser;

public static class Program
{
    // ?renderer=software 强制软件渲染，?dark=1 / ?theme=dark 深色主题，?devtools 随页面打开 DevTools（Debug 构建）
    public static Task<int> Main(string[] args)
    {
        var theme = BrowserSampleSupport.WantsDarkTheme() ? FluentThemeVariant.Dark : FluentThemeVariant.System;
        return BrowserAppBuilder.Create()
#if DEBUG
            // 停靠在画布里的 DevTools：右下角按钮或 Alt+Shift+D 开关
            .UseDevToolsPanel()
#endif
            .RunApplicationAsync(new ControlCatalogApp(initialTheme: theme), args);
    }
}
