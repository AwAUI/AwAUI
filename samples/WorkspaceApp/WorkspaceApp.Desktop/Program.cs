using System;
using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Diagnostics;
using WorkspaceApp;

bool preferGpu = Array.IndexOf(args, "--software") < 0;
bool openDevTools = Array.IndexOf(args, "--devtools") >= 0;
bool dark = Array.IndexOf(args, "--dark") >= 0;
bool nativeChrome = Array.IndexOf(args, "--native-chrome") >= 0;
string? page = Option("--page");

var builder = AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(preferGpu)
    .UseDefaultTextEngine();

if (DiagnosticsFeature.IsEnabled)
{
    builder.ConfigureHost((host, ctx) =>
    {
        var panel = DevToolsPanel.Attach(host, ctx.Platform, ctx.Renderer, ctx.TextEngine);
        if (openDevTools) panel.Open();
    });
}

return builder.RunApplication(new WorkspaceApplication(page, dark, customChrome: !nativeChrome), args);

string? Option(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
