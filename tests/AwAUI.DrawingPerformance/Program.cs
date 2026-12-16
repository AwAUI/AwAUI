using System.Diagnostics;
using System.Security.Cryptography;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Rhi.Metal;
using AwAUI.Text.Testing;
using AwAUI.UI;

// No presentation pacing. Timing starts before the data update and ends at CPU/GPU completion.
const int width = 1536, height = 1024, warmup = 32;
int frames = args.Length == 0 ? 120 : int.Parse(args[0]);
ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
if (OperatingSystem.IsMacOS() && MetalDevice.IsSupported)
{
    using var metal = new GpuRenderBackend(MetalDevice.Create());
    Console.WriteLine(metal.Device.Name);
    Measure(metal, "scatter");
    Measure(metal, "heatmap");
}
using var cpu = new SoftwareRenderBackend();
Measure(cpu, "bars");
Measure(cpu, "scatter");
Measure(cpu, "heatmap");

void Measure(RenderBackend backend, string scene)
{
    using var target = backend.CreateOffscreenTarget(new PixelSize(width, height), 1);
    var gpu = target as GpuRenderTarget;
    var pipeline = new RenderPipeline(new TestTextEngine());
    pipeline.SetViewport(new Size(width, height), 1);
    var root = new UIRoot { Pipeline = pipeline };
    var reference = new Ref<Element>();
    var centers = new Point[16384];
    var bars = new Rect[2048];
    var colors = new Color[256];
    for (int i = 0; i < colors.Length; i++) colors[i] = Color.FromRgb((byte)i, (byte)(255 - i), 120);
    int tick = 0, calls = 0;
    var surface = new DrawingSurface
    {
        Style = $"width: {width}px; height: {height}px;",
        Ref = reference,
        Draw = ctx => Draw(ctx, ctx.ContentBox),
    };
#if !DRAWING_BASELINE
    if (scene == "heatmap") { surface.DrawTile = Draw; surface.TileSize = 128; }
#endif
    root.Mount(surface);
    var element = (DrawingSurfaceElement)reference.Current!;
    var options = new RenderOptions(Color.White, visualSlots: pipeline.VisualSlots);
    var samples = new double[frames];
    long bytes = 0, gpuTicks = 0, uploaded = 0;
    var image = new byte[width * height * 4];
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (int i = -warmup; i < frames; i++)
    {
        if (i == 0) calls = 0;
        long a = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        tick = i + warmup;
        if (scene == "scatter")
        {
            for (int j = 0; j < centers.Length; j++)
                centers[j] = new Point(4 + (j * 73 + tick * 3) % (width - 8), 4 + (j * 131 + tick) % (height - 8));
        }
        else if (scene == "bars")
        {
            for (int j = 0; j < bars.Length; j++)
            {
                float h = 2.25f + (j * 13 + tick) % 52;
                bars[j] = new Rect(j % 128 * 12 + 0.25f, j / 128 * 64 + 60 - h, 9.5f, h);
            }
        }
#if !DRAWING_BASELINE
        if (scene == "heatmap") element.InvalidatePaint(new Rect(256, 384, 128, 128));
        else
#endif
            element.InvalidatePaint();
        root.RunFrame();
        target.Render(pipeline.Frame, options);
        gpu?.WaitForGpu();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (i < 0) continue;
        bytes += GC.GetTotalAllocatedBytes(true) - a;
        samples[i] = ms;
        gpuTicks += gpu?.LastFrameStats?.GpuTime?.Ticks ?? 0;
        uploaded += gpu?.LastFrameStats?.UploadBytes ?? 0;
        if (i == 0 || i == frames / 2 || i == frames - 1)
        {
            target.ReadPixels(new PixelRect(0, 0, width, height), image, PixelFormat.Rgba8888);
            hash.AppendData(image);
        }
    }
    if (calls < frames || image.All(x => x == 255)) throw new InvalidOperationException("Scene did not paint.");
    if (args.Length >= 2)
        File.AppendAllText(args[1], $"{(gpu is null ? "cpu" : "metal")}/{scene} " +
            string.Join(' ', samples.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + Environment.NewLine);
    Array.Sort(samples);
    double mean = samples.Average();
    Console.WriteLine($"{(gpu is null ? "cpu" : "metal")}/{scene} n={frames} mean={mean:F4} p95={samples[(int)Math.Ceiling(frames * .95) - 1]:F4} fps={1000 / mean:F1} B={bytes/(double)frames:F1} gpu={TimeSpan.FromTicks(gpuTicks).TotalMilliseconds/frames:F4} upload={uploaded/frames} calls={calls} sha={Convert.ToHexString(hash.GetHashAndReset())}");
    root.Unmount();

    void Draw(DrawingSurfacePaintContext ctx, Rect region)
    {
        calls++;
        var dc = ctx.DrawingContext;
        if (scene == "scatter") dc.FillCircles(centers, 3, Color.FromRgb(26, 114, 216));
        else if (scene == "bars") dc.FillRects(bars, Color.FromRgb(11, 148, 136));
        else
        {
            for (int y = (int)region.Top; y < region.Bottom; y += 8)
            for (int x = (int)region.Left; x < region.Right; x += 8)
            {
                int change = x is >= 256 and < 384 && y is >= 384 and < 512 ? tick : 0;
                dc.FillRect(new Rect(x, y, 7, 7), colors[(x * 7 + y * 3 + change) & 255]);
            }
        }
    }
}
