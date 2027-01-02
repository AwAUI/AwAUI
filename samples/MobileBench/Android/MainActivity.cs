using System;
using System.IO;
using Android.App;
using Android.Content.PM;
using Android.Hardware.Display;
using Android.OS;
using Android.Util;
using AwAUI.Android;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Rhi.Gles;
using AwAUI.Text;

namespace AwAUI.Samples.MobileBench.Android;

[Activity(
    Label = "AwAUI MobileBench",
    MainLauncher = true,
    Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.UiMode | ConfigChanges.FontScale)]
public sealed class MainActivity : AwAUIAndroidActivity
{
    const string Tag = "AwAUIBench";

    protected override IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState)
    {
        string requested = string.Equals(Intent?.GetStringExtra("backend")?.Trim(), "software", StringComparison.OrdinalIgnoreCase)
            ? "software" : "gpu";
        // Attach 时 DecorView 可能尚未挂上 Display，且空闲刷新率可能只有 60 Hz。
        // 默认预算与 AndroidWindow 对同分辨率最高刷新模式的投票一致，不把它当作实测频率。
        var display = Window?.DecorView.Display
            ?? (GetSystemService(DisplayService) as DisplayManager)?.GetDisplay(global::Android.Views.Display.DefaultDisplay);
        var current = display?.GetMode();
        float maxHz = current?.RefreshRate ?? 60;
        if (current is not null && display?.GetSupportedModes() is { } modes)
            foreach (var mode in modes)
                if (mode.PhysicalWidth == current.PhysicalWidth && mode.PhysicalHeight == current.PhysicalHeight)
                    maxHz = Math.Max(maxHz, mode.RefreshRate);
        int displayHz = (int)Math.Round(maxHz);
        RenderBackend backend = requested == "software"
            ? new SoftwareRenderBackend()
            : GlesRenderer.Create(preferGpu: true);

        platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent);

        var runner = new MobileBenchRunner(
            platform,
            backend,
            SystemFonts.Default,
            platformLabel: $"Android-API{(int)Build.VERSION.SdkInt}",
            requestedBackend: requested,
            targetHz: Intent?.GetIntExtra("hz", displayHz) ?? displayHz,
            measureFrames: Intent?.GetIntExtra("frames", 360) ?? 360,
            fastOnly: Intent?.GetBooleanExtra("fastOnly", false) ?? false,
            counterOnly: Intent?.GetBooleanExtra("counterOnly", false) ?? false,
            includeSamples: Intent?.GetBooleanExtra("includeSamples", false) ?? false,
            log: msg => Log.Info(Tag, msg),
            onCompleteJson: json =>
            {
                try
                {
                    var dir = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir?.AbsolutePath;
                    if (!string.IsNullOrEmpty(dir))
                    {
                        var path = Path.Combine(dir, $"bench-{requested}.json");
                        File.WriteAllText(path + ".tmp", json);
                        File.Move(path + ".tmp", path, overwrite: true);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn(Tag, "Failed writing bench json: " + ex.Message);
                }
            });
        var host = runner.Start();
        host.FrameCompleted += OnInitializingFrame;
        return runner;
    }

    static void OnInitializingFrame(global::AwAUI.UI.UIHost host)
    {
        if (!host.LastFrame.Rendered) return;
        host.FrameCompleted -= OnInitializingFrame;
        // 第一帧是 Initializing 占位页。Runner 已经切入实际场景，等待其内容成功提交。
        if (host.Window is AndroidWindow window) window.ReportFullyDrawnOnNextPresent();
    }
}
