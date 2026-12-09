using System;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Diagnostics;
using AwAUI.Themes.Fluent;
using ControlCatalog;

bool preferGpu = Array.IndexOf(args, "--software") < 0;
bool openDevTools = Array.IndexOf(args, "--devtools") >= 0;
bool compact = Array.IndexOf(args, "--compact") >= 0;
string? page = Option("--page");
var theme = Option("--theme") switch
{
    "light" => FluentThemeVariant.Light,
    "dark" => FluentThemeVariant.Dark,
    "high-contrast" => FluentThemeVariant.HighContrast,
    _ => FluentThemeVariant.System,
};

var builder = AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(preferGpu)
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme());

if (DiagnosticsFeature.IsEnabled)
{
    builder.ConfigureHost((host, ctx) =>
    {
        var panel = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
        if (openDevTools) panel.Open();
    });
}

return builder.RunApplication(new ControlCatalogApp(page, theme, compact), args);

string? Option(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
