using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;
using Xunit.Abstractions;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>Opt-in GPU timings. Measures Metal command-buffer execution, not submission or readback.</summary>
public sealed class MetalGlassBenchmarkFactAttribute : FactAttribute
{
    public MetalGlassBenchmarkFactAttribute() => Skip = MetalTestSupport.SkipReason
        ?? (Environment.GetEnvironmentVariable("AWAUI_BENCH_GPU_GLASS") == "1" ? null : "Set AWAUI_BENCH_GPU_GLASS=1 to run GPU timings.");
}

public sealed class LiquidGlassGpuBenchmarks(ITestOutputHelper output)
{
    const int Width = 2560, Height = 1440, Warmup = 48, Samples = 100;
    static readonly PixelRect Window = new(0, 0, Width, Height);

    [MetalGlassBenchmarkFact]
    public void Measure_glass_pass_and_backdrop_frame()
    {
        lock (MetalTestSupport.Lock)
        {
            var device = MetalTestSupport.Backend.Device;
            using var backend = new GpuRenderBackend(device, ownsDevice: false);
            using var target = (GpuRenderTarget)backend.CreateOffscreenTarget(Window.Size, 1);
            var options = new RenderOptions(Color.White);
            output.WriteLine($"{device.Name}, {Width}x{Height}, {Warmup} warmup + {Samples} GPU timestamps per case");
            foreach (var (name, filter) in Cases())
            {
                var list = MakeScene(filter);
                var atlas = new MaskAtlas(null);
                var luts = new GradientLuts(null);
                var graph = new FrameGraph();
                var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities);
                atlas.BeginFrame(1);
                luts.BeginFrame(1);
                recorder.Record(list, graph, Window, Window, 1, 1, null);
                atlas.EndFrame();
                var q = Assert.Single(graph.Instances.ToArray(), i => i.Kinds.Shape == QuadShape.Filter && i.Kinds.Reserved == QuadFilterOp.Glass);
                var size = new PixelSize((int)(q.Bounds.Z - q.Bounds.X), (int)(q.Bounds.W - q.Bounds.Y));
                int srcW = (int)q.RadiiY.Z, srcH = (int)q.RadiiY.W;
                using var src = device.CreateTexture(new GpuTextureDesc(srcW, srcH, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
                using var dst = device.CreateTexture(new GpuTextureDesc(size.Width, size.Height, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget));
                var pixels = new byte[srcW * srcH * 4];
                new Random(41).NextBytes(pixels);
                using (var upload = device.BeginCommands())
                {
                    upload.UploadTexture(src, new PixelRect(0, 0, srcW, srcH), pixels, srcW * 4);
                    upload.Submit().Wait();
                }
                var instances = new[] { q };
                var uniforms = new[] { new GpuQuadUniforms { Target = new Vector4(q.Bounds.X, q.Bounds.Y, 2f / size.Width, 2f / size.Height) } };
                var passTime = new double[Samples];
                var frameTime = new double[Samples];
                for (int i = -Warmup; i < Samples; i++)
                {
                    using var commands = device.BeginCommands();
                    var range = commands.Upload(MemoryMarshal.AsBytes(instances.AsSpan()));
                    var pass = commands.BeginRenderPass(new GpuRenderPassDesc(dst, GpuLoadAction.DontCare, default));
                    pass.SetPipeline(GpuPipelineKind.QuadGlass, GpuBlendState.Replace);
                    pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                    pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(uniforms.AsSpan()));
                    pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, src);
                    pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                    pass.End();
                    var fence = commands.Submit();
                    fence.Wait();
                    target.Render(list, options);
                    target.WaitForGpu();
                    if (i < 0) continue;
                    passTime[i] = Assert.IsType<TimeSpan>(fence.GpuTime).TotalMilliseconds;
                    frameTime[i] = Assert.IsType<TimeSpan>(target.LastFrameStats?.GpuTime).TotalMilliseconds;
                }
                Print(name, $"pass {size.Width}x{size.Height}", passTime);
                Print(name, "full frame", frameTime);
            }
        }
    }

    [MetalGlassBenchmarkFact]
    public void Measure_backdrop_frame_stages()
    {
        lock (MetalTestSupport.Lock)
        {
            var device = (MetalDevice)MetalTestSupport.Backend.Device;
            if (!MetalPassTimestamps.IsSupported(device))
            {
                output.WriteLine("This Metal device does not support stage-boundary counters.");
                return;
            }
            using var timestamps = new MetalPassTimestamps(device);
            using var target = device.CreateTexture(new GpuTextureDesc(Width, Height, GpuTextureFormat.Bgra8Unorm, GpuTextureUsage.RenderTarget));
            using var pool = new TexturePool(device);
            using var encoder = new FrameEncoder(device, pool);
            using var atlas = new MaskAtlas(device);
            using var luts = new GradientLuts(device);
            var graph = new FrameGraph();
            var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities);
            long frame = 0;
            var labels = new[] { "mask upload", "background fragment", "capture blit", "glass fragment", "composite fragment", "encoder span", "command buffer" };
            output.WriteLine($"{device.Name}, {Width}x{Height} BGRA8, {Warmup} warmup + {Samples} paired samples per case");
            foreach (var (name, filter) in Cases().Take(2))
            {
                var list = MakeScene(filter);
                var times = new double[2, Samples, labels.Length];
                for (int i = -Warmup; i < Samples; i++)
                for (int j = 0; j < 2; j++)
                {
                    int variant = (i + j) & 1;
                    frame++;
                    atlas.BeginFrame(frame);
                    luts.BeginFrame(frame);
                    recorder.Record(list, graph, Window, Window, 1, frame, null, targetOpaque: true);
                    // Keep the capture rectangle, matrices, render targets, and all other uniforms identical.
                    if (variant == 1)
                    {
                        for (int q = 0; q < graph.InstanceCount; q++)
                            if (graph.At(q).Kinds.Shape == QuadShape.Filter && graph.At(q).Kinds.Reserved == QuadFilterOp.Glass)
                                graph.At(q).Extra.X = 0;
                    }
                    if (i == 0 && j == 0)
                        output.WriteLine($"{name} / capture {Assert.Single(graph.Main.Ops.OfType<CopyToLayerFrameOp>()).CopyRect}");
                    using var commands = (MetalCommandList)device.BeginCommands();
                    if (i >= 0) timestamps.Begin(commands);
                    encoder.Encode(commands, graph, target, GpuLoadAction.Clear, Color.White, atlas, luts, frame);
                    var fence = commands.Submit();
                    atlas.EndFrame();
                    pool.ReturnAll();
                    fence.Wait();
                    if (i < 0) continue;
                    var passes = timestamps.Resolve();
                    int upload = passes.Length == 5 ? 1 : 0;
                    if (upload == 1) Assert.False(passes[0].Render);
                    Assert.Equal(new[] { true, false, true, true }, passes.Skip(upload).Select(p => p.Render));
                    for (int k = 0; k < passes.Length; k++) times[variant, i, 1 - upload + k] = passes[k].Milliseconds;
                    times[variant, i, 5] = (passes.Max(p => p.End) - passes.Min(p => p.FirstStageStart)) / 1e6;
                    times[variant, i, 6] = Assert.IsType<TimeSpan>(fence.GpuTime).TotalMilliseconds;
                }
                for (int variant = 0; variant < 2; variant++)
                for (int k = 0; k < labels.Length; k++)
                    Print(variant == 0 ? name : $"{name} (dispersion off, same capture)", labels[k],
                        Enumerable.Range(0, Samples).Select(i => times[variant, i, k]).ToArray());
                Print(name, "dispersion increment (paired glass pass delta)",
                    Enumerable.Range(0, Samples).Select(i => times[0, i, 3] - times[1, i, 3]).ToArray());
            }
        }
    }

    void Print(string name, string scope, double[] times)
    {
        Array.Sort(times);
        output.WriteLine($"{name} / {scope}: p50 {(times[Samples / 2 - 1] + times[Samples / 2]) * 0.5:F3} ms; p90 {times[Samples * 9 / 10 - 1]:F3} ms");
    }

    static (string Name, Filter Filter)[] Cases() =>
    [
        ("narrow + dispersion", new Filter(FilterOperation.Refract(24, 18, 0.2f), FilterOperation.Specular(0.7f, -39, 3))),
        ("wide + dispersion", new Filter(FilterOperation.Refract(360, 28, 0.2f), FilterOperation.Specular(0.7f, -39, 3))),
        ("wide + no dispersion", new Filter(FilterOperation.Refract(360, 28), FilterOperation.Specular(0.7f, -39, 3))),
        ("highlight only", new Filter(FilterOperation.Specular(0.7f, -39, 48))),
    ];

    static DisplayList MakeScene(Filter filter)
    {
        var dc = new DrawingContext();
        for (int i = 0; i < 80; i++)
            dc.FillRect(new Rect(i * 32, 0, 13, Height), new Color(i / 80f, 0.28f, 0.8f, 1));
        dc.Transform(Matrix3x2.CreateRotation(0.031f, new Vector2(Width / 2f, Height / 2f)));
        dc.DrawBackdrop(new RoundRect(new Rect(92, 68, Width - 184, Height - 136), 60), filter);
        return dc.Finish();
    }
}
