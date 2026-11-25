using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.RenderTests;

/// <summary>
/// 并行条带光栅（<see cref="SoftwareRenderBackend.RasterThreads"/>）：大区域按行切成条带并行重放，结果必须与串行逐字节相同；
/// 含背景滤镜的帧与小区域退回串行。
/// </summary>
public class ParallelBandTests
{
    static byte[] Render(DisplayList list, PixelSize size, double scale, int threads, out int bands, RenderOptions? options = null,
        Action<BitmapRenderTarget>? before = null)
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, scale);
        before?.Invoke(target);
        target.Render(list, options ?? new RenderOptions(Color.White));
        bands = target.LastFrameBands;
        return target.Bitmap.ToRgbaUnpremultiplied();
    }

    static void AssertSame(byte[] expected, byte[] actual, PixelSize size, string what)
    {
        if (expected.AsSpan().SequenceEqual(actual)) return;
        int i = 0;
        while (expected[i] == actual[i]) i++;
        Assert.Fail($"{what}: first difference at ({i / 4 % size.Width},{i / 4 / size.Width}), channel {i % 4}: {expected[i]} vs {actual[i]}");
    }

    public static IEnumerable<object[]> Seeds => Enumerable.Range(0, 12).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Banded_raster_matches_serial_raster(int seed)
    {
        var rng = new Random(seed * 31 + 5);
        bool effects = seed % 2 == 1;
        double scale = new[] { 2.0, 2.5, 3.0 }[seed % 3];
        var list = new ClipIndependenceTests.SceneGenerator(rng, effects).Build(24 + rng.Next(16));
        var size = new PixelSize((int)Math.Ceiling(220 * scale), (int)Math.Ceiling(160 * scale));
        var serial = Render(list, size, scale, 1, out int serialBands);
        Assert.Equal(1, serialBands);
        foreach (int threads in new[] { 2, 3, 4, 7 })
        {
            var banded = Render(list, size, scale, threads, out int bands);
            Assert.True(bands > 1, $"{threads} threads: expected a banded frame");
            AssertSame(serial, banded, size, $"seed {seed}, {threads} threads");
        }
    }

    public static IEnumerable<object[]> GoldenScenes =>
        Scenes.All.Select(s => new object[] { "scene", s.Name })
            .Concat(TextScenes.All.Select(s => new object[] { "text", s.Name }))
            .Concat(ParagraphScenes.All.Select(s => new object[] { "paragraph", s.Name }))
            .Concat(ImageScenes.All.Select(s => new object[] { "image", s.Name }))
            .Concat(EffectScenes.All.Where(s => !s.Name.Contains("backdrop")).Select(s => new object[] { "effect", s.Name }));

    [Theory]
    [MemberData(nameof(GoldenScenes))]
    public void Golden_scenes_render_identically_with_bands(string kind, string name)
    {
        var (w, h, draw) = kind switch
        {
            "scene" => Scenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            "text" => TextScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            "paragraph" => ParagraphScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            "image" => ImageScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            _ => EffectScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
        };
        var dc = new DrawingContext();
        draw(dc);
        var list = dc.Finish();
        const double scale = 3;
        var size = new PixelSize((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale));
        var serial = Render(list, size, scale, 1, out _);
        var banded = Render(list, size, scale, 4, out int bands);
        Assert.True(bands > 1);
        AssertSame(serial, banded, size, name);
    }

    [Fact]
    public void Backdrop_filters_and_small_areas_stay_serial()
    {
        var dc = new DrawingContext();
        EffectScenes.Backdrop(dc);
        var backdrop = dc.Finish();
        Assert.True(backdrop.HasBackdrop);
        var size = new PixelSize(960, 600);
        Render(backdrop, size, 3, 4, out int bands);
        Assert.Equal(1, bands);

        // 嵌套在子列表里的背景滤镜同样退回串行
        var outer = new DrawingContext();
        outer.FillRect(new Rect(0, 0, 320, 200), Color.Parse("#336699"));
        outer.DrawDisplayList(backdrop);
        var nested = outer.Finish();
        Assert.True(nested.HasBackdrop);
        Render(nested, size, 3, 4, out bands);
        Assert.Equal(1, bands);

        var plain = new DrawingContext();
        Scenes.Shapes(plain);
        var shapes = plain.Finish();
        Assert.False(shapes.HasBackdrop);
        // 损伤区域太小：串行
        Render(shapes, size, 3, 4, out bands, new RenderOptions(Color.White, new PixelRect(10, 10, 200, 100)));
        Assert.Equal(1, bands);
        Render(shapes, size, 3, 4, out bands);
        Assert.True(bands > 1);
    }

    [Fact]
    public void Banded_damage_rects_match_serial()
    {
        var dc = new DrawingContext();
        Scenes.Shapes(dc);
        var list = dc.Finish();
        var size = new PixelSize(720, 480);
        var damage = new[] { new PixelRect(0, 0, 720, 200), new PixelRect(40, 330, 600, 150) };
        var options = new RenderOptions(Color.White, damageRects: damage);
        Action<BitmapRenderTarget> fill = t => t.Bitmap.Clear(Color.Black);
        var serial = Render(list, size, 3, 1, out _, options, fill);
        var banded = Render(list, size, 3, 4, out int bands, options, fill);
        Assert.True(bands > 1);
        AssertSame(serial, banded, size, "damage rects");
    }
}
