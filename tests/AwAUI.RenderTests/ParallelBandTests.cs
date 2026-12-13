using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.RenderTests;

/// <summary>
/// 并行条带光栅（<see cref="SoftwareRenderBackend.RasterThreads"/>）：大区域按行切成条带并行重放，结果必须与串行逐字节相同；
/// 含背景滤镜的帧与小区域退回串行。
/// </summary>
public class ParallelBandTests
{
    [Fact]
    public void Retained_fill_run_revalidates_slots_and_replays_its_suffix()
    {
        var table = new VisualSlotTable();
        using var dc = new DrawingContext();
        var ids = new uint[40];
        for (int i = 0; i < ids.Length; ++i)
        {
            var bounds = new Rect(i * 16, 5, 14, 12);
            uint id = ids[i] = table.Allocate(out var generation);
            ref var slot = ref table.GetRef(id);
            slot.Transform = Matrix3x2.CreateTranslation(0, 50);
            slot.Flags = VisualSlotFlags.AffineOnly | VisualSlotFlags.HasTransform;
            dc.PushVisualSlot(id, generation, bounds, canNeedLayer: false);
            dc.FillRoundRect(new RoundRect(bounds, 3), Color.Black);
            dc.PopVisualSlot();
        }
        dc.FillRect(new Rect(8, 208, 20, 12), Color.Black);
        var list = dc.Finish();
        using var backend = new SoftwareRenderBackend { RasterThreads = 4 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(660, 360), 1);
        void Check(Color original, Color translated)
        {
            table.TouchVersion();
            target.Render(list, new RenderOptions(Color.White, visualSlots: table));
            Assert.True(target.LastFrameBands > 1);
            Assert.Equal(original, target.Bitmap.GetPixel(279, 11));
            Assert.Equal(translated, target.Bitmap.GetPixel(279, 61));
            Assert.Equal(Color.Black, target.Bitmap.GetPixel(18, 214));
            Assert.Equal(Color.Black, target.Bitmap.GetPixel(263, 61));
        }
        Check(Color.White, Color.Black);
        table.GetRef(ids[17]).Flags |= VisualSlotFlags.Invisible;
        Check(Color.White, Color.White);
        table.GetRef(ids[17]).Flags &= ~VisualSlotFlags.Invisible;
        Check(Color.White, Color.Black);
        table.Free(ids[17]);
        Assert.Equal(ids[17], table.Allocate(out _));
        Check(Color.Black, Color.White);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Animated_round_fills_match_explicit_matrices_across_frames_and_damage(int threads)
    {
        const int count = 32;
        var size = new PixelSize(800, 540);
        var slots = new VisualSlotTable();
        var ids = new uint[count];
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 2);
        using var referenceBackend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var expected = (BitmapRenderTarget)referenceBackend.CreateOffscreenTarget(size, 2);
        using var recording = new DrawingContext();
        var colors = new[] { Color.Parse("#047a92"), new Color(.7f, .2f, .5f, .65f) };
        var shapes = new RoundRect[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = slots.Allocate(out uint generation);
            shapes[i] = new RoundRect(new Rect(i % 8 * 46, i / 8 * 62, 11 + i % 7 * 6, 21 + i % 3 * 14), 2 + i % 9);
            recording.PushVisualSlot(ids[i], generation, shapes[i].Rect, canNeedLayer: false);
            recording.FillRoundRect(shapes[i], colors[i % 2]);
            recording.PopVisualSlot();
        }
        var list = recording.Finish();
        for (int frame = 0; frame < 28; frame++)
        {
            using var dc = new DrawingContext();
            for (int i = 0; i < count; i++)
            {
                var transform = Matrix3x2.CreateTranslation((frame * 17 + i * 3) % 11 * .37f - 1, (frame * 7 + i) % 13 * .19f);
                ref var slot = ref slots.GetRef(ids[i]);
                slot.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;
                slot.Transform = transform;
                dc.Save();
                dc.Transform(transform);
                dc.FillRoundRect(shapes[i], colors[i % 2]);
                dc.Restore();
            }
            slots.TouchVersion();
            PixelRect? damage = frame % 3 == 2 ? new PixelRect(95, 87, 519, 367) : null;
            expected.Render(dc.Finish(), new RenderOptions(Color.White, damage));
            target.Render(list, new RenderOptions(Color.White, damage, visualSlots: slots));
            if (threads > 1) Assert.True(target.LastFrameBands > 1);
            AssertSame(expected.Bitmap.ToRgbaUnpremultiplied(), target.Bitmap.ToRgbaUnpremultiplied(), size, $"{threads} threads frame {frame}");
        }
    }

    [Fact]
    public void Slot_probe_does_not_consume_following_ops_when_generation_or_clip_changes()
    {
        var table = new VisualSlotTable();
        uint id = table.Allocate(out var generation);
        var bounds = new Rect(1, 1, 24, 24);
        using var dc = new DrawingContext();
        dc.PushVisualSlot(id, generation, bounds, canNeedLayer: false);
        dc.FillRoundRect(new RoundRect(bounds, 3), Color.Black);
        dc.PopVisualSlot();
        dc.FillRect(new Rect(51, 10, 5, 5), Color.Black);
        var list = dc.Finish();
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 32), 1);
        ref var slot = ref table.GetRef(id);
        slot.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;
        slot.Transform = Matrix3x2.CreateTranslation(20, 0);
        void Verify(Color first, Color middle, Color last)
        {
            table.TouchVersion();
            target.Render(list, new RenderOptions(Color.White, visualSlots: table));
            Assert.Equal(first, target.Bitmap.GetPixel(8, 12));
            Assert.Equal(middle, target.Bitmap.GetPixel(27, 12));
            Assert.Equal(last, target.Bitmap.GetPixel(40, 12));
            Assert.Equal(Color.Black, target.Bitmap.GetPixel(53, 12));
        }
        Verify(Color.White, Color.Black, Color.Black);
        slot.Flags |= VisualSlotFlags.HasClipRect;
        slot.ClipRect = new Rect(0, 0, 10, 20);
        Verify(Color.White, Color.Black, Color.White);
        slot.Flags = VisualSlotFlags.Invisible;
        Verify(Color.White, Color.White, Color.White);
        table.Free(id);
        Assert.Equal(id, table.Allocate(out _));
        Verify(Color.Black, Color.White, Color.White);
    }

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
