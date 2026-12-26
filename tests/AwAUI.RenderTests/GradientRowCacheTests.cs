using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>
/// 渐变行颜色的跨帧缓存：静态渐变第二帧直接复用第一帧的整行预乘字节，输出必须与关闭缓存时逐字节相同；
/// 缓存总量有上限，目标尺寸或缩放变化时整批作废。
/// </summary>
public class GradientRowCacheTests
{
    static DisplayList Scene()
    {
        var dc = new DrawingContext();
        // 不透明线性渐变 + 像素对齐：走矩形快路径（整行缓存）。设备宽度 400 ≥ MinSpan
        dc.FillRect(new Rect(0, 0, 200, 80), new LinearGradientBrush(new Point(0, 0), new Point(200, 80),
            new[] { new GradientStop(0, C("#ff5722")), new GradientStop(0.5f, C("#ffeb3b")), new GradientStop(1, C("#3f51b5")) }));
        // 圆角矩形渐变：通用路径，边缘覆盖率 < 1；命中时那些像素必须回退到逐像素着色
        dc.FillRoundRect(new RoundRect(new Rect(20, 20, 160, 70), 24), new LinearGradientBrush(
            new Point(20, 20), new Point(180, 90),
            new[] { new GradientStop(0, C("#00bcd4")), new GradientStop(1, C("#ff4081")) }));
        // 半透明渐变：alpha < 1，永远不进入缓存，但仍必须与关闭缓存时逐字节相同
        dc.FillRect(new Rect(0, 0, 200, 30), new LinearGradientBrush(new Point(0, 0), new Point(200, 0),
            new[] { new GradientStop(0, new Color(1f, 0f, 0f, 0.5f)), new GradientStop(1, new Color(0f, 0f, 1f, 0.25f)) }));
        return dc.Finish();
    }

    static Color C(string hex) => Color.Parse(hex);

    static Bitmap Render(RasterContext context, DisplayList list, PixelSize size, double scale = 2)
    {
        var bitmap = new Bitmap(size);
        context.Render(list, bitmap, scale, new RenderOptions(Color.White));
        return bitmap;
    }

    static void AssertSame(Bitmap a, Bitmap b)
    {
        Assert.Equal(a.Size, b.Size);
        for (int y = 0; y < a.Height; y++)
            Assert.True(a.GetRow(y).SequenceEqual(b.GetRow(y)), $"row {y} differs");
    }

    [Fact]
    public void Cached_rows_are_byte_identical_and_hit_on_the_second_frame()
    {
        var list = Scene();
        var size = new PixelSize(440, 220);
        var enabled = new RasterContext();
        var disabled = new RasterContext { GradientRowCacheEnabled = false };

        using var e1 = Render(enabled, list, size);
        using var d1 = Render(disabled, list, size);
        AssertSame(e1, d1);
        Assert.Equal(0, enabled.GradientRows.Hits);   // 第一帧全部未命中

        using var e2 = Render(enabled, list, size);
        using var d2 = Render(disabled, list, size);
        AssertSame(e2, d2);
        AssertSame(e1, e2);   // 静态场景两帧结果相同
        Assert.True(enabled.GradientRows.Hits > 0, "second frame should hit the row cache");
        Assert.True(enabled.GradientRows.CachedPixels > 0);
        Assert.Equal(0, disabled.GradientRows.Hits);
        Assert.Equal(0, disabled.GradientRows.CachedPixels);
        Console.WriteLine($"[gradient-row-cache] hits={enabled.GradientRows.Hits} misses={enabled.GradientRows.Misses} " +
            $"pixels={enabled.GradientRows.CachedPixels} entries={enabled.GradientRows.Entries}");
    }

    [Fact]
    public void Row_cache_stays_within_its_budget()
    {
        var context = new RasterContext();
        using var target = new Bitmap(new PixelSize(1024, 200));
        // 25 组内容互不相同的渐变 × 每帧 200 行 × 1024 像素 ≈ 5.1M 像素 > 4M 上限：必须发生淘汰
        for (int i = 0; i < 25; i++)
        {
            var stops = new[]
            {
                new GradientStop(0, new Color((i + 1) / 40f, 0.2f, 0.3f, 1f)),
                new GradientStop(1, new Color(0.1f, 0.2f, (i + 1) / 40f, 1f)),
            };
            var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, 1024, 200), new LinearGradientBrush(new Point(0, 0), new Point(1024, 0), stops));
            context.Render(dc.Finish(), target, 1, new RenderOptions(Color.White));
            Assert.InRange(context.GradientRows.CachedPixels, 0, GradientRowCache.MaxPixels);
            Assert.InRange(context.GradientRows.CachedBytes, 0, GradientRowCache.MaxBytes);
        }
        Assert.True(context.GradientRows.Evictions > 0);
        Assert.True(context.GradientRows.Entries > 0);
    }

    [Fact]
    public void Low_memory_budget_is_applied_to_gradient_rows()
    {
        var context = new RasterContext();
        context.GradientRows.SetMaxBytes(8 * 1024);
        using var target = new Bitmap(new PixelSize(440, 220));
        context.Render(Scene(), target, 2, new RenderOptions(Color.White));
        Assert.Equal(8 * 1024, context.GradientRows.MaxBytesBudget);
        Assert.InRange(context.GradientRows.CachedBytes, 0, 8 * 1024);
    }

    [Fact]
    public void Oversized_single_gradient_does_not_thrash_the_cache()
    {
        var context = new RasterContext();
        // 一条渐变本身就超过 4M 像素预算（例如 4K 全屏背景）：装得下的行留下，其余不再流入
        using var target = new Bitmap(new PixelSize(1024, 4200));
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 1024, 4200), new LinearGradientBrush(new Point(0, 0), new Point(1024, 0),
            new[] { new GradientStop(0, C("#ff5722")), new GradientStop(1, C("#3f51b5")) }));
        var list = dc.Finish();

        context.Render(list, target, 1, new RenderOptions(Color.White));
        Assert.InRange(context.GradientRows.CachedPixels, 0, GradientRowCache.MaxPixels);
        Assert.Equal(0, context.GradientRows.Evictions);

        context.Render(list, target, 1, new RenderOptions(Color.White));
        Assert.True(context.GradientRows.Hits > 0, "rows that fit should be reused");
        Assert.InRange(context.GradientRows.CachedPixels, 0, GradientRowCache.MaxPixels);
        // 关键：第二轮不应逐行把整条缓存换一遍（否则每帧都要重新装箱全部行、零命中）
        Assert.Equal(0, context.GradientRows.Evictions);
    }

    [Fact]
    public void Cache_is_dropped_when_the_target_size_or_scale_changes()
    {
        var context = new RasterContext();
        var list = Scene();
        using var big = new Bitmap(new PixelSize(440, 220));
        context.Render(list, big, 2, new RenderOptions(Color.White));
        Assert.True(context.GradientRows.CachedPixels > 0);

        // 尺寸与缩放都变了：旧条目必须整批作废。缩小到 200 设备像素宽（< MinSpan）后不再产生新条目
        using var small = new Bitmap(new PixelSize(300, 60));
        context.Render(list, small, 1, new RenderOptions(Color.White));
        Assert.Equal(0, context.GradientRows.CachedPixels);
        Assert.Equal(0, context.GradientRows.Entries);
    }
}

/// <summary>渐变快路径（不透明、像素对齐的矩形）与通用路径必须逐字节相同，缓存与焦散展开模式也不能串键。</summary>
public class GradientFastPathEquivalenceTests
{
    static Color C(string hex) => Color.Parse(hex);

    static DisplayList Scene()
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 200, 80), new LinearGradientBrush(new Point(0, 0), new Point(200, 80),
            new[] { new GradientStop(0, C("#ff5722")), new GradientStop(0.5f, C("#ffeb3b")), new GradientStop(1, C("#3f51b5")) }));
        dc.FillRoundRect(new RoundRect(new Rect(20, 20, 160, 70), 24), new LinearGradientBrush(
            new Point(20, 20), new Point(180, 90),
            new[] { new GradientStop(0, C("#00bcd4")), new GradientStop(1, C("#ff4081")) }));
        dc.FillRect(new Rect(0, 0, 200, 30), new LinearGradientBrush(new Point(0, 0), new Point(200, 0),
            new[] { new GradientStop(0, new Color(1f, 0f, 0f, 0.5f)), new GradientStop(1, new Color(0f, 0f, 1f, 0.25f)) }));
        return dc.Finish();
    }

    static Bitmap Render(RasterContext context, DisplayList list, PixelSize size)
    {
        var bitmap = new Bitmap(size);
        context.Render(list, bitmap, 2, new RenderOptions(Color.White));
        return bitmap;
    }

    static void AssertSame(Bitmap a, Bitmap b)
    {
        Assert.Equal(a.Size, b.Size);
        for (int y = 0; y < a.Height; y++)
            Assert.True(a.GetRow(y).SequenceEqual(b.GetRow(y)), $"row {y} differs");
    }

    [Fact]
    public void Fast_path_matches_the_generic_path_byte_for_byte()
    {
        var list = Scene();
        var size = new PixelSize(440, 220);
        var fast = new RasterContext();
        var generic = new RasterContext { GradientFastPathEnabled = false, GradientRowCacheEnabled = false };

        using var fastFrame = Render(fast, list, size);
        using var genericFrame = Render(generic, list, size);
        AssertSame(fastFrame, genericFrame);
        Assert.True(fast.GradientRows.CachedPixels > 0, "the pixel-aligned opaque gradient should use the fast path");
        Assert.Equal(0, generic.GradientRows.CachedPixels);
    }

    [Fact]
    public void Focal_radial_spread_modes_do_not_share_cached_rows()
    {
        var stops = new[]
        {
            new GradientStop(0, C("#ff5722")),
            new GradientStop(1, C("#3f51b5")),
        };
        DisplayList Make(SpreadMode spread)
        {
            var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, 200, 80), new RadialGradientBrush(
                new Point(120, 60), 70, new Point(90, 40), 8, stops, spread));
            return dc.Finish();
        }

        var pad = Make(SpreadMode.Pad);
        var repeat = Make(SpreadMode.Repeat);
        var size = new PixelSize(440, 220);

        // 同一个上下文先画 Pad 再画 Repeat：行键若漏掉展开模式，Repeat 会命中 Pad 的缓存行。
        var mixed = new RasterContext();
        using var padFresh = Render(new RasterContext(), pad, size);
        using var repeatFresh = Render(new RasterContext(), repeat, size);
        using var padMixed = Render(mixed, pad, size);
        using var repeatMixed = Render(mixed, repeat, size);

        AssertSame(padFresh, padMixed);
        AssertSame(repeatFresh, repeatMixed);
        Assert.False(padFresh.GetRow(10).SequenceEqual(repeatFresh.GetRow(10)), "Pad and Repeat must differ for this scene");
        Assert.True(mixed.GradientRows.CachedPixels > 0);
    }
}
