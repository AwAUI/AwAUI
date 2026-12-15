using AwAUI.Graphics;
using AwAUI.Render;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

/// <summary>One large glass pane over a patterned backdrop, including capture, refraction and writeback.</summary>
public class LiquidGlassBenchmarks
{
    readonly RenderOptions _options = new(Color.White);
    SoftwareRenderBackend _backend = null!;
    BitmapRenderTarget _target = null!;
    DisplayList _list = null!;

    [Params(24, 400)] public int Bezel { get; set; }
    [Params(1f, 0.65f)] public float Opacity { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _backend = new SoftwareRenderBackend { RasterThreads = 1 };
        _target = (BitmapRenderTarget)_backend.CreateOffscreenTarget(new PixelSize(1200, 800), 1);
        var dc = new DrawingContext();
        for (int i = 0; i < 38; i++)
            dc.FillRect(new Rect(i * 32 + 4, 0, 6, 800), new Color(i / 38f, 0.28f, 0.8f, 0.75f));
        dc.DrawBackdrop(new RoundRect(new Rect(41.25f, 27.5f, 1112, 726), 28), new Filter(
            FilterOperation.Refract(Bezel, 18, 0.24f), FilterOperation.Specular(0.6f)), Opacity);
        _list = dc.Finish();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _target.Dispose();
        _backend.Dispose();
    }

    [Benchmark] public void LiquidGlassFrame() => _target.Render(_list, _options);
}
