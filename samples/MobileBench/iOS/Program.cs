using System;
using System.IO;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.iOS;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Rhi.Metal;
using AwAUI.Text;

namespace AwAUI.Samples.MobileBench.iOS;

public static class Program
{
    public static void Main(string[] args)
    {
        string requested = ResolveBackend(args);
        IosApplication.Run(args, platform =>
        {
            RenderBackend backend = CreateBackend(requested);
            platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent);

            var fontProvider = platform.GetService<SystemFontProvider>() ?? SystemFonts.Default;
            var runner = new MobileBenchRunner(
                platform,
                backend,
                fontProvider,
                platformLabel: "iOS-" + (Environment.GetEnvironmentVariable("SIMULATOR_MODEL_IDENTIFIER") ?? "device"),
                requestedBackend: requested,
                targetHz: int.TryParse(Environment.GetEnvironmentVariable("AWAUI_BENCH_HZ"), out int hz)
                    ? hz : (int)(platform.WindowScene?.Screen.MaximumFramesPerSecond ?? 60),
                measureFrames: int.TryParse(Environment.GetEnvironmentVariable("AWAUI_BENCH_FRAMES"), out int frames) ? frames : 360,
                log: msg => Console.WriteLine(msg),
                onCompleteJson: json =>
                {
                    try
                    {
                        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                        File.WriteAllText(Path.Combine(docs, $"bench-{requested}.json"), json);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[AWAUI_MOBILE_BENCH] Failed writing json: " + ex.Message);
                    }
                });
            runner.Start();
            return runner;
        });
    }

    static string ResolveBackend(string[] args)
    {
        string? env = Environment.GetEnvironmentVariable("AWAUI_BENCH_BACKEND");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim().Equals("software", StringComparison.OrdinalIgnoreCase) ? "software" : "gpu";
        if (args is not null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--software", StringComparison.OrdinalIgnoreCase))
                    return "software";
                if (string.Equals(args[i], "--gpu", StringComparison.OrdinalIgnoreCase))
                    return "gpu";
            }
        }
        return "gpu";
    }

    static RenderBackend CreateBackend(string requested)
    {
        if (requested == "software")
            return new SoftwareRenderBackend();

        var metal = MetalDevice.TryCreate();
        if (metal is not null)
            return new GpuRenderBackend(metal, ownsDevice: true);

        return new SoftwareRenderBackend();
    }
}
