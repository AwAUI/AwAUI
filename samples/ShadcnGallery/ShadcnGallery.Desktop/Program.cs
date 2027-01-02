using System;
using AwAUI.Desktop;
using AwAUI.Diagnostics;
using AwAUI.Platform;
using ShadcnGallery;

bool dark = Array.IndexOf(args, "--dark") >= 0;
bool rtl = Array.IndexOf(args, "--rtl") >= 0;
string? page = Option("--page");

var builder = AwAppBuilder.Create()
    .ConfigureFonts(fonts =>
    {
        if (OperatingSystem.IsWindows())
        {
            // Map Tailwind CSS font stack aliases directly to installed Windows fonts so
            // FontCollection resolves them by filename hint without scanning all of %WINDIR%\Fonts.
            fonts.SetGenericFamily("-apple-system", "Segoe UI");
            fonts.SetGenericFamily("BlinkMacSystemFont", "Segoe UI");
            fonts.SetGenericFamily("ui-sans-serif", "Segoe UI");
            fonts.SetGenericFamily("system-ui", "Segoe UI");
            fonts.SetGenericFamily("sans-serif", "Segoe UI");
            fonts.SetGenericFamily("ui-monospace", "Consolas", "Courier New");
            fonts.SetGenericFamily("monospace", "Consolas", "Courier New");
        }
    })
    // Win32 defaults to classic (always-visible) bars; the docs site shows browser overlay bars.
    .ConfigureHost(host => host.Pipeline.ScrollbarStyle = ScrollbarStyle.Overlay)
    .UseDevToolsPanel();

// Release（诊断关闭）构建在首帧后压缩堆并收缩工作集
if (!DiagnosticsFeature.IsEnabled)
{
    builder.ConfigureHost(host =>
    {
        void OnFirstFrame(AwAUI.UI.UIHost h)
        {
            h.FrameCompleted -= OnFirstFrame;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (OperatingSystem.IsWindows())
                _ = SetProcessWorkingSetSize(new IntPtr(-1), -1, -1);
        }
        host.FrameCompleted += OnFirstFrame;
    });
}

return builder.RunApplication(new ShadcnGalleryApp(page, dark, rtl), args);

[System.Runtime.InteropServices.DllImport("kernel32.dll", ExactSpelling = true)]
static extern int SetProcessWorkingSetSize(IntPtr hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);

string? Option(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
