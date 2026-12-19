using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Samples.Browser;
using AwAUI.Themes.Fluent;

namespace ControlCatalog.Browser;

public static class Program
{
    // ?renderer=software 强制软件渲染，?dark=1 / ?theme=dark 深色主题
    public static Task<int> Main(string[] args)
    {
        var theme = BrowserSampleSupport.WantsDarkTheme() ? FluentThemeVariant.Dark : FluentThemeVariant.System;
        return BrowserAppBuilder.Create().RunApplicationAsync(new ControlCatalogApp(initialTheme: theme), args);
    }
}
