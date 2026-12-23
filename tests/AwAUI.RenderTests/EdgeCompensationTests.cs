using AwAUI.Graphics;
using AwAUI.Imaging;

namespace AwAUI.RenderTests;

/// <summary><see cref="EdgeCompensation"/>（issue #57）：默认关闭逐像素不变；开启后只有部分覆盖像素向线性光参考值靠近。</summary>
public class EdgeCompensationTests
{
    const int Size = 40;

    static VectorPath Ring => VectorPath.FromEllipse(new Rect(3.3f, 3.6f, 19f, 19f));

    static byte[] Render(Color ink, Color background, EdgeCompensation edges, bool stroke, double scale = 1.5, Brush? brush = null)
    {
        using var dc = new DrawingContext();
        var paint = brush is null ? new Paint(ink) : new Paint(brush);
        if (stroke) dc.StrokePath(Ring, paint, new Stroke(1.9f, StrokeCap.Round, StrokeJoin.Round), edges);
        else dc.FillPath(Ring, paint, edges);
        using var bitmap = Golden.Render(dc.Finish(), Size, Size, scale, background);
        return bitmap.ToRgbaUnpremultiplied();
    }

    static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    static double Encode(double l) => l <= 0.0031308 ? 12.92 * l : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;

    [Theory]
    [InlineData("#4e5261", "#ebe1e9", EdgeCompensation.DarkOnLight, true)]
    [InlineData("#4e5261", "#ebe1e9", EdgeCompensation.DarkOnLight, false)]
    [InlineData("#e4e4e7", "#18181b", EdgeCompensation.LightOnDark, true)]
    [InlineData("#e4e4e7", "#18181b", EdgeCompensation.LightOnDark, false)]
    public void Partial_pixels_move_toward_linear_light_and_others_are_unchanged(string ink, string background, EdgeCompensation edges, bool stroke)
    {
        var fg = Color.Parse(ink);
        var bg = Color.Parse(background);
        var off = Render(fg, bg, EdgeCompensation.None, stroke);
        var on = Render(fg, bg, edges, stroke);
        // 覆盖度取自同一几何的黑底白字渲染
        var mask = Render(Color.White, Color.Black, EdgeCompensation.None, stroke);

        double before = 0, after = 0;
        int partial = 0;
        for (int i = 0; i < off.Length; i += 4)
        {
            double coverage = mask[i] / 255.0;
            if (coverage is 0 or 1)
            {
                Assert.Equal(off.AsSpan(i, 4).ToArray(), on.AsSpan(i, 4).ToArray());
                continue;
            }
            partial++;
            double reference = 255 * Encode(Linear(bg.R) + coverage * (Linear(fg.R) - Linear(bg.R)));
            before += Math.Abs(off[i] - reference);
            after += Math.Abs(on[i] - reference);
        }
        Assert.True(partial > 50);
        Assert.True(after < before * 0.65, $"mean distance to the linear-light reference: {before / partial:F1} -> {after / partial:F1}");
    }

    [Theory]
    [InlineData("#4e5261", EdgeCompensation.DarkOnLight)]
    [InlineData("#000000", EdgeCompensation.DarkOnLight)]
    [InlineData("#e4e4e7", EdgeCompensation.LightOnDark)]
    [InlineData("#ffffff", EdgeCompensation.LightOnDark)]
    [InlineData("#8a8a8a", EdgeCompensation.None)]
    public void Auto_picks_the_direction_from_the_foreground(string ink, EdgeCompensation expected)
    {
        var fg = Color.Parse(ink);
        var bg = Color.Parse("#7f1d1d");
        Assert.Equal(Render(fg, bg, expected, stroke: true), Render(fg, bg, EdgeCompensation.Auto, stroke: true));
    }

    [Fact]
    public void Auto_leaves_gradients_alone()
    {
        var gradient = new LinearGradientBrush(new Point(0, 0), new Point(24, 24),
            new[] { new GradientStop(0, Color.Black), new GradientStop(1, Color.Parse("#222222")) });
        Assert.Equal(Render(default, Color.White, EdgeCompensation.None, stroke: true, brush: gradient),
            Render(default, Color.White, EdgeCompensation.Auto, stroke: true, brush: gradient));
    }

    [Fact]
    public void Compensation_applies_under_a_clip()
    {
        byte[] Clipped(EdgeCompensation edges)
        {
            using var dc = new DrawingContext();
            dc.ClipRect(new Rect(0, 0, 13, 40));
            dc.StrokePath(Ring, Color.Black, new Stroke(1.9f), edges);
            using var bitmap = Golden.Render(dc.Finish(), Size, Size, 1, Color.White);
            return bitmap.ToRgbaUnpremultiplied();
        }
        var off = Clipped(EdgeCompensation.None);
        var on = Clipped(EdgeCompensation.DarkOnLight);
        Assert.NotEqual(off, on);
        for (int i = 0; i < off.Length; i += 4)
        {
            Assert.True(on[i] >= off[i]);
            if (i / 4 % Size >= 13) Assert.Equal(255, on[i]);
        }
    }
}
