using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>
/// 锥形渐变的转数区间与扩展模式（CSS conic-gradient / repeating-conic-gradient）：t = (转数 − SweepStart) / (SweepEnd − SweepStart)
/// 再按扩展模式映射。默认区间 [0, 1] 与原先的语义逐字节相同；行缓存的键区分区间与扩展模式；局部光栅与整帧光栅逐字节一致。
/// 三档 SIMD 的一致性由 gradients-conic 场景（SimdTierTests 遍历全部场景）与随机绘制覆盖。
/// </summary>
public class ConicGradientTests
{
    static Color C(string hex) => Color.Parse(hex);

    static Bitmap Render(DisplayList list, int w, int h, PixelRect? damage = null, RasterContext? ctx = null, Bitmap? into = null)
    {
        var bitmap = into ?? new Bitmap(new PixelSize(w, h));
        (ctx ?? new RasterContext()).Render(list, bitmap, 1, new RenderOptions(Color.White, damage));
        return bitmap;
    }

    static DisplayList Fill(Brush brush, int w = 100, int h = 100)
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, w, h), brush);
        return dc.Finish();
    }

    static bool Near(Color a, Color b, float tol = 0.03f) =>
        Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol && Math.Abs(a.B - b.B) <= tol && Math.Abs(a.A - b.A) <= tol;

    /// <summary>圆心 (50, 50) 处、自 +x 顺时针转过 <paramref name="turns"/> 圈、半径 30 的像素。</summary>
    static Color At(Bitmap b, double turns)
    {
        double a = turns * 2 * Math.PI;
        return b.GetPixel((int)Math.Floor(50 + 30 * Math.Cos(a)), (int)Math.Floor(50 + 30 * Math.Sin(a)));
    }

    static readonly GradientStop[] RedToBlue = { new(0, C("#ff0000")), new(1, C("#0000ff")) };

    [Fact]
    public void Repeat_wraps_the_sweep_range()
    {
        // 周期 1/4 圈：每个象限都是从红到蓝
        using var bmp = Render(Fill(new ConicGradientBrush(new Point(50, 50), 0, RedToBlue, SpreadMode.Repeat, 0, 0.25f)), 100, 100);
        foreach (double q in new[] { 0.0, 0.25, 0.5, 0.75 })
        {
            Assert.True(At(bmp, q + 0.01).R > 0.85f, $"quadrant {q} start");
            Assert.True(At(bmp, q + 0.24).B > 0.85f, $"quadrant {q} end");
        }
    }

    [Fact]
    public void Pad_clamps_outside_the_sweep_range()
    {
        // 区间 [0.25, 0.5]：之前是红，之后是蓝，中间渐变
        using var bmp = Render(Fill(new ConicGradientBrush(new Point(50, 50), 0, RedToBlue, SpreadMode.Pad, 0.25f, 0.5f)), 100, 100);
        Assert.True(Near(At(bmp, 0.1), C("#ff0000")));
        Assert.True(Near(At(bmp, 0.8), C("#0000ff")));
        var mid = At(bmp, 0.375);
        Assert.InRange(mid.R, 0.35f, 0.65f);
        Assert.InRange(mid.B, 0.35f, 0.65f);
    }

    [Fact]
    public void Default_range_is_byte_identical_to_the_legacy_constructor()
    {
        var stops = new[] { new GradientStop(0, C("#e91e63")), new GradientStop(0.4f, C("#ffeb3b")), new GradientStop(1, C("#2196f3")) };
        var m = Matrix3x2.CreateRotation(0.3f, new Vector2(50, 50));
        using var a = Render(Fill(new ConicGradientBrush(new Point(50, 50), 0.7f, stops, m)), 100, 100);
        using var b = Render(Fill(new ConicGradientBrush(new Point(50, 50), 0.7f, stops, SpreadMode.Pad, 0, 1, m)), 100, 100);
        for (int y = 0; y < 100; y++) Assert.True(a.GetRow(y).SequenceEqual(b.GetRow(y)), $"row {y}");
    }

    [Fact]
    public void Degenerate_range_paints_the_first_stop()
    {
        using var bmp = Render(Fill(new ConicGradientBrush(new Point(50, 50), 0, RedToBlue, SpreadMode.Repeat, 0.3f, 0.3f)), 100, 100);
        Assert.True(Near(At(bmp, 0.6), C("#ff0000")));
    }

    [Fact]
    public void Row_cache_keys_distinguish_range_and_spread()
    {
        // 同一个渲染上下文先后画两个只差区间 / 扩展模式的画刷：行缓存命中会把前一个的颜色带过来
        var ctx = new RasterContext();
        var pad = Fill(new ConicGradientBrush(new Point(50, 50), 0, RedToBlue, SpreadMode.Pad, 0, 1));
        var rep = Fill(new ConicGradientBrush(new Point(50, 50), 0, RedToBlue, SpreadMode.Repeat, 0, 0.5f));
        var shifted = Fill(new ConicGradientBrush(new Point(50, 50), 0, RedToBlue, SpreadMode.Pad, 0.2f, 1));
        foreach (var list in new[] { pad, rep, shifted, pad, rep, shifted })
        {
            using var cached = Render(list, 100, 100, ctx: ctx);
            using var fresh = Render(list, 100, 100, ctx: new RasterContext { GradientRowCacheEnabled = false });
            for (int y = 0; y < 100; y++) Assert.True(cached.GetRow(y).SequenceEqual(fresh.GetRow(y)), $"row {y}");
        }
    }

    [Fact]
    public void Partial_raster_matches_full_raster()
    {
        var dc = new DrawingContext();
        Scenes.ConicGradients(dc);
        var list = dc.Finish();
        using var full = Render(list, 300, 160);
        var rng = new Random(7);
        for (int i = 0; i < 12; i++)
        {
            int x = rng.Next(280), y = rng.Next(150);
            var damage = new PixelRect(x, y, 1 + rng.Next(300 - x), 1 + rng.Next(160 - y));
            // 先画一张别的内容，再只按损伤重画：损伤内必须与整帧相同
            using var partial = Render(Fill(new SolidColorBrush(C("#123456")), 300, 160), 300, 160);
            Render(list, 300, 160, damage, into: partial);
            for (int py = damage.Y; py < damage.Bottom; py++)
            for (int px = damage.X; px < damage.Right; px++)
                Assert.True(full.GetPixel(px, py).Equals(partial.GetPixel(px, py)), $"damage {damage} pixel ({px}, {py})");
        }
    }
}
