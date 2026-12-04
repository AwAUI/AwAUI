using System;
using System.IO;
using Android.App;
using Android.Content.PM;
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
        string requested = Intent?.GetStringExtra("backend")?.Trim().ToLowerInvariant() ?? "gpu";
        RenderBackend backend = requested == "software"
            ? new SoftwareRenderBackend()
            : GlesRenderer.Create(preferGpu: true);

        platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent);

        var runner = new MobileBenchRunner(
            platform,
            backend,
            SystemFonts.Default,
            platformLabel: "Android-Emulator-API35",
            requestedBackend: requested,
            log: msg => Log.Info(Tag, msg),
            onCompleteJson: json =>
            {
                try
                {
                    var dir = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir?.AbsolutePath;
                    if (!string.IsNullOrEmpty(dir))
                        File.WriteAllText(Path.Combine(dir!, $"bench-{requested}.json"), json);
                }
                catch (Exception ex)
                {
                    Log.Warn(Tag, "Failed writing bench json: " + ex.Message);
                }
            });
        runner.Start();
        return runner;
    }
}
