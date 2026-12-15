using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>
/// 液态玻璃滤镜（<see cref="RefractFilterOperation"/>、<see cref="SpecularFilterOperation"/>，issue #41）在软件后端的行为：
/// 折射按形状的距离场位移采样（正位移从形状之外取样）、均匀背景折射后不变、形状之外不变、高光随光源方向、
/// 变换下按局部坐标计算，以及恶意参数的边界。
/// </summary>
public class LiquidGlassTests
{
    static readonly Color Red = Color.Parse("#ff0000");
    static readonly Color White = Color.Parse("#ffffff");
    static readonly Color Black = Color.Parse("#000000");

    static Bitmap Render(Action<DrawingContext> draw, int w, int h, List<string>? degraded = null, double scale = 1)
    {
        var dc = new DrawingContext();
        draw(dc);
        var list = dc.Finish();
        using var backend = new SoftwareRenderBackend();
        if (degraded is not null) backend.Degraded += degraded.Add;
        var size = new PixelSize((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale));
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, scale);
        target.Render(list, new RenderOptions(Color.White));
        var copy = new Bitmap(size);
        target.Bitmap.CopyTo(copy);
        return copy;
    }

    static void AssertColor(Color expected, Color actual, float tol = 0.02f, string? because = null)
    {
        bool ok = Math.Abs(expected.R - actual.R) <= tol && Math.Abs(expected.G - actual.G) <= tol
                  && Math.Abs(expected.B - actual.B) <= tol && Math.Abs(expected.A - actual.A) <= tol;
        Assert.True(ok, $"{because}: expected {expected}, got {actual}");
    }

    /// <summary>x &lt; 30 为红色，其余为白色；玻璃形状在 [40, 160] × [20, 80]。</summary>
    static void SplitBackground(DrawingContext dc)
    {
        dc.FillRect(new Rect(0, 0, 200, 100), White);
        dc.FillRect(new Rect(0, 0, 30, 100), Red);
    }

    static readonly RoundRect Glass = new(new Rect(40, 20, 120, 60), 0f);

    // ---------------------------------------------------------------- 模型

    [Fact]
    public void Operations_sanitize_and_report_shape_dependence()
    {
        var r = FilterOperation.Refract(-4, float.NaN, 7);
        Assert.Equal(0, r.BezelWidth);
        Assert.Equal(0, r.Displacement);
        Assert.Equal(1, r.Dispersion);
        Assert.False(r.IsEffective);
        var big = FilterOperation.Refract(1e9f, -1e9f);
        Assert.Equal(4096f, big.BezelWidth);
        Assert.Equal(-4096f, big.Displacement);
        var s = FilterOperation.Specular(3, float.PositiveInfinity, -1);
        Assert.Equal(1, s.Intensity);
        Assert.Equal(0, s.AngleDegrees);
        Assert.Equal(0, s.Width);
        Assert.False(s.IsEffective);

        Assert.True(new Filter(FilterOperation.Blur(2), r).IsShapeDependent);
        Assert.False(new Filter(FilterOperation.Blur(2)).IsShapeDependent);
    }

    [Fact]
    public void With_shape_binds_only_unbound_glass_operations()
    {
        var own = new RoundRect(new Rect(0, 0, 5, 5), 1);
        var f = new Filter(FilterOperation.Blur(1), FilterOperation.Refract(10, 12), FilterOperation.Specular(0.5f, shape: own));
        var bound = f.WithShape(Glass);
        Assert.Same(f.Operations[0], bound.Operations[0]);
        Assert.Equal(Glass, ((RefractFilterOperation)bound.Operations[1]).Shape);
        Assert.Equal(own, ((SpecularFilterOperation)bound.Operations[2]).Shape);
        Assert.Same(bound, bound.WithShape(own));
        var plain = new Filter(FilterOperation.Blur(1));
        Assert.Same(plain, plain.WithShape(Glass));
        // 形状参与相等性：不同形状的玻璃不能共享结果
        Assert.NotEqual(f.WithShape(Glass), f.WithShape(own));
        Assert.Equal(f.WithShape(Glass), f.WithShape(Glass));
    }

    [Fact]
    public void Outset_covers_the_maximum_displacement_including_dispersion()
    {
        new Filter(FilterOperation.Refract(20, 10, 0.5f)).GetOutset(out float l, out float t, out float r, out float b);
        Assert.Equal(16f, l); // 10 × 1.5 + 1（双线性）
        Assert.Equal(l, t);
        Assert.Equal(l, r);
        Assert.Equal(l, b);
        new Filter(FilterOperation.Specular(1)).GetOutset(out l, out _, out _, out _);
        Assert.Equal(0f, l);
    }

    // ---------------------------------------------------------------- 折射

    [Fact]
    public void Positive_displacement_pulls_outside_content_into_the_rim()
    {
        using var bmp = Render(dc =>
        {
            SplitBackground(dc);
            dc.DrawBackdrop(Glass, new Filter(FilterOperation.Refract(20, 16)));
        }, 200, 100);
        // 左缘内侧向左（形状之外）取样到红色；中心平坦区不位移；形状之外不受影响
        AssertColor(Red, bmp.GetPixel(40, 50), because: "rim samples outside the glass");
        AssertColor(White, bmp.GetPixel(100, 50), because: "flat centre is not displaced");
        AssertColor(White, bmp.GetPixel(35, 50), because: "outside the shape is untouched");
        AssertColor(Red, bmp.GetPixel(10, 50), because: "outside the shape is untouched");
    }

    [Fact]
    public void Negative_displacement_samples_inward()
    {
        using var bmp = Render(dc =>
        {
            dc.FillRect(new Rect(0, 0, 200, 100), Red);
            dc.FillRect(new Rect(50, 0, 150, 100), White);
            dc.DrawBackdrop(Glass, new Filter(FilterOperation.Refract(20, -20)));
        }, 200, 100);
        // 左缘内侧 x = 40..49 本是红色，负位移向内（右）约 14 像素（像素中心 s = 0.5 处剖面 f ≈ 0.71）取样到白色
        AssertColor(White, bmp.GetPixel(40, 50), because: "inward refraction");
        AssertColor(Red, bmp.GetPixel(30, 50), because: "outside the shape is untouched");
    }

    [Fact]
    public void Uniform_backdrop_is_unchanged_by_refraction_and_dispersion()
    {
        var bg = Color.Parse("#336699");
        using var bmp = Render(dc =>
        {
            dc.FillRect(new Rect(0, 0, 200, 100), bg);
            dc.DrawBackdrop(new RoundRect(Glass.Rect, 18), new Filter(FilterOperation.Refract(20, 30, 0.6f)));
        }, 200, 100);
        for (int y = 22; y < 78; y += 5)
            for (int x = 42; x < 158; x += 7)
                AssertColor(bg, bmp.GetPixel(x, y), 0.01f, $"({x}, {y})");
    }

    [Fact]
    public void Screen_edges_are_clamped_instead_of_sampling_transparent_black()
    {
        // 玻璃贴着目标左上角：位移指向目标之外时钳制到边缘像素，不会出现黑边
        using var bmp = Render(dc =>
        {
            dc.FillRect(new Rect(0, 0, 100, 100), White);
            dc.DrawBackdrop(new RoundRect(new Rect(0, 0, 60, 60), 12), new Filter(FilterOperation.Refract(16, 24)));
        }, 100, 100);
        AssertColor(White, bmp.GetPixel(1, 1), because: "corner");
        AssertColor(White, bmp.GetPixel(0, 30), because: "left edge");
    }

    [Fact]
    public void Dispersion_splits_channels_at_the_rim()
    {
        using var plain = Render(dc =>
        {
            SplitBackground(dc);
            dc.DrawBackdrop(Glass, new Filter(FilterOperation.Refract(20, 10)));
        }, 200, 100);
        using var split = Render(dc =>
        {
            SplitBackground(dc);
            dc.DrawBackdrop(Glass, new Filter(FilterOperation.Refract(20, 10, 1)));
        }, 200, 100);
        // 色散时 R 位移为 0、B 位移加倍：边缘某处 R 与 B 分别取到不同的背景，出现彩边
        bool fringe = false;
        for (int x = 40; x < 60; x++)
        {
            var c = split.GetPixel(x, 50);
            if (Math.Abs(c.R - c.B) > 0.2f) fringe = true;
            var p = plain.GetPixel(x, 50);
            Assert.True(Math.Abs(p.G - p.B) < 0.02f, "without dispersion G and B stay together");
        }
        Assert.True(fringe, "dispersion produces a colour fringe at the rim");
    }

    [Fact]
    public void Cropped_backdrop_capture_keeps_dispersion_halo()
    {
        var source = new PixelRect(0, 0, 1200, 800);
        var visible = new PixelRect(40, 350, 16, 24);
        var shape = new RoundRect(new Rect(40, 40, 1100, 720), 24);
        var filter = new Filter(FilterOperation.Refract(24, 18, 0.5f), FilterOperation.Specular(0.5f));
        var images = new List<FilterImage>();
        var passes = new List<FilterPass>();
        int result = FilterPlan.Build(filter, Matrix3x2.Identity, source, source, images, passes,
            null, visible, shape, pruneInput: true);

        // The blue channel can read 27px away; retain the extra bilinear texel on all sides.
        Assert.Equal(new PixelRect(12, 322, 72, 80), images[0].Rect);
        Assert.Equal(visible, images[result].Rect);
        Assert.Single(passes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Cropping_the_backdrop_capture_does_not_change_visible_pixels(int sigma)
    {
        var clip = new Rect(40, 42, 8, 15);
        var shape = new RoundRect(Glass.Rect, 12);
        var filter = new Filter(FilterOperation.Blur(sigma), FilterOperation.Refract(24, 22, 0.35f), FilterOperation.Specular(0.8f));
        using var full = Render(dc => Draw(dc, false), 200, 100);
        using var clipped = Render(dc => Draw(dc, true), 200, 100);
        for (int y = (int)clip.Top; y < clip.Bottom; y++)
            for (int x = (int)clip.Left; x < clip.Right; x++)
                AssertColor(full.GetPixel(x, y), clipped.GetPixel(x, y), tol: 1 / 255f, because: $"pixel ({x}, {y})");

        void Draw(DrawingContext dc, bool cropped)
        {
            SplitBackground(dc);
            for (int i = 0; i < 10; i++)
                dc.FillRect(new Rect(i * 19, i * 6, 8, 85), Color.Parse("#3b82f6"));
            if (cropped) dc.ClipRect(clip);
            dc.DrawBackdrop(shape, filter);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Flat_copy_span_excludes_rim_with_elliptical_corners_and_fractional_transform(bool reflected)
    {
        var shape = new RoundRect(new Rect(0, 0, 380, 240),
            new Size(41, 10), new Size(19, 38), new Size(48, 23), new Size(12, 31));
        var ctm = new Matrix3x2(reflected ? -1.25f : 1.25f, 0, 0, 1.1f, reflected ? 498.4f : 23.4f, -12.7f);
        var overlap = new PixelRect(48, 19, 410, 201);
        var prm = new float[GlassMath.Count];
        const float band = 24f;
        Assert.True(GlassMath.Fill(prm, ctm, shape, FilterOperation.Refract(band, 18), FilterOperation.Specular(0.6f)));
        Assert.True(Matrix3x2.Invert(ctm, out var inv));
        var geometry = new GlassMath.Shape(prm);
        var flat = geometry.FlatInterior(overlap, band, inv.M11, inv.M22, inv.M31, inv.M32);
        Assert.Equal(flat, flat.Intersect(overlap));
        Assert.True(flat.Width > 250 && flat.Height > 150);
        for (int y = flat.Y; y < flat.Bottom; y++)
        for (int x = flat.X; x < flat.Right; x++)
        {
            float ux = (x + 0.5f) * inv.M11 + inv.M31, uy = (y + 0.5f) * inv.M22 + inv.M32;
            GlassMath.Sdf(geometry, ux, uy, out float distance, out _, out _);
            if (!(distance >= band)) Assert.Fail($"({x}, {y}) was copied but is inside the rim: {distance}");
        }
    }

    [Theory]
    [InlineData(PixelFormat.Rgba8888, 0, 1, false)]
    [InlineData(PixelFormat.Bgra8888, 17, 1, false)]
    [InlineData(PixelFormat.Bgra8888, 17, 0.64f, true)]
    public void Streamed_backdrop_coverage_matches_src_fill(PixelFormat format, float radius, float opacity, bool clipped)
    {
        var background = new Color(0.82f, 0.58f, 0.24f, 0.76f);
        var shape = new RoundRect(new Rect(10.25f, 10.5f, 138.5f, 79.25f), radius);
        var clip = new RoundRect(new Rect(21.3f, 19.7f, 119.5f, 64.5f), 9);
        var filter = new Filter(FilterOperation.Brightness(0.5f), FilterOperation.Refract(16, 8, 0.25f));
        using var expected = Draw(false);
        using var actual = Draw(true);
        for (int y = 0; y < actual.Height; y++)
        {
            var a = actual.GetRow(y);
            var b = expected.GetRow(y);
            for (int i = 0; i < a.Length; i++)
                // The filter quantizes to bytes before compositing; the solid reference only quantizes at writeback.
                if (Math.Abs(a[i] - b[i]) > 1) Assert.Fail($"({i / 4}, {y}) channel {i % 4}: {a[i]} vs {b[i]}");
        }

        Bitmap Draw(bool backdrop)
        {
            var dc = new DrawingContext();
            if (clipped) dc.ClipRoundRect(clip);
            if (backdrop) dc.DrawBackdrop(shape, filter, opacity);
            else
            {
                // Uniform input never bends: only the half-brightness result, weighted by opacity, should show.
                float k = 1 - 0.5f * opacity;
                dc.FillRoundRect(shape, new Paint(new Color(background.R * k, background.G * k, background.B * k, background.A), BlendMode.Src));
            }
            var bmp = new Bitmap(new PixelSize(165, 100), format);
            var context = new RasterContext();
            try { context.Render(dc.Finish(), bmp, 1, new RenderOptions(background)); }
            finally { context.ReleasePooledResources(); }
            return bmp;
        }
    }

    [Fact]
    public void Transform_is_applied_in_local_space()
    {
        // 2× 缩放：局部位移 16 在设备像素中为 32
        using var bmp = Render(dc =>
        {
            SplitBackground(dc);
            dc.DrawBackdrop(Glass, new Filter(FilterOperation.Refract(20, 16)));
        }, 200, 100, scale: 2);
        AssertColor(Red, bmp.GetPixel(80, 100), because: "rim at device x = 80");
        AssertColor(White, bmp.GetPixel(200, 100), because: "centre");

        // 旋转 90°：玻璃的「左缘」在设备坐标中变成上缘，取样方向随之旋转
        using var rotated = Render(dc =>
        {
            dc.FillRect(new Rect(0, 0, 200, 200), White);
            dc.FillRect(new Rect(0, 0, 200, 30), Red);
            dc.Save();
            dc.Transform(Matrix3x2.CreateRotation(MathF.PI / 2, new Vector2(100, 100)));
            // 局部 x ∈ [40, 160] 经旋转映射到设备 y ∈ [40, 160]
            dc.DrawBackdrop(new RoundRect(new Rect(40, 60, 120, 80), 0), new Filter(FilterOperation.Refract(20, 16)));
            dc.Restore();
        }, 200, 200);
        AssertColor(Red, rotated.GetPixel(100, 40), because: "rotated rim samples above the glass");
        AssertColor(White, rotated.GetPixel(100, 100), because: "rotated centre");
    }

    [Fact]
    public void Filter_layer_refracts_its_own_content_with_an_explicit_shape()
    {
        var shape = new RoundRect(new Rect(40, 20, 120, 60), 0);
        using var bmp = Render(dc =>
        {
            dc.FillRect(new Rect(0, 0, 200, 100), White);
            dc.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, new Rect(0, 0, 200, 100),
                new Filter(FilterOperation.Refract(20, 16, shape: shape))));
            dc.FillRect(new Rect(0, 0, 30, 100), Red);
            dc.FillRect(new Rect(30, 0, 170, 100), White);
            dc.PopLayer();
        }, 200, 100);
        AssertColor(Red, bmp.GetPixel(40, 50), because: "rim of the content layer");
        AssertColor(White, bmp.GetPixel(100, 50), because: "centre");
        AssertColor(White, bmp.GetPixel(35, 50), because: "outside the shape");
    }

    // ---------------------------------------------------------------- 高光

    [Fact]
    public void Specular_lights_the_rim_facing_the_light()
    {
        using var bmp = Render(dc =>
        {
            dc.FillRect(new Rect(0, 0, 200, 100), Black);
            dc.DrawBackdrop(new RoundRect(Glass.Rect, 16), new Filter(FilterOperation.Specular(1, 0, 4)));
        }, 200, 100);
        var top = bmp.GetPixel(100, 20);
        var bottom = bmp.GetPixel(100, 79);
        var centre = bmp.GetPixel(100, 50);
        // 光从上方来（0°）：上缘最亮，下缘次之（背光面系数更小），中心不变
        Assert.True(top.R > 0.6f, $"top rim {top}");
        Assert.True(bottom.R > 0.05f && bottom.R < top.R, $"bottom rim {bottom} vs top {top}");
        AssertColor(Black, centre, because: "centre");
        AssertColor(Black, bmp.GetPixel(30, 50), because: "outside");
    }

    [Fact]
    public void Refract_and_specular_fuse_and_keep_alpha()
    {
        using var bmp = Render(dc =>
        {
            SplitBackground(dc);
            dc.DrawBackdrop(new RoundRect(Glass.Rect, 20), new Filter(
                FilterOperation.Blur(1), FilterOperation.Saturate(1.5f), FilterOperation.Refract(20, 16, 0.2f), FilterOperation.Specular(0.6f)));
        }, 200, 100);
        for (int y = 20; y < 80; y += 3)
            for (int x = 40; x < 160; x += 3)
                Assert.Equal(1f, bmp.GetPixel(x, y).A, 3);
    }

    // ---------------------------------------------------------------- 边界

    [Fact]
    public void Hostile_parameters_are_bounded()
    {
        var degraded = new List<string>();
        using var bmp = Render(dc =>
        {
            SplitBackground(dc);
            dc.DrawBackdrop(Glass, new Filter(FilterOperation.Refract(float.MaxValue, float.MaxValue, float.PositiveInfinity),
                FilterOperation.Specular(float.NaN, float.NaN, float.MaxValue)));
            dc.DrawBackdrop(new RoundRect(new Rect(10, 10, 0, 0), 0), new Filter(FilterOperation.Refract(10, 10)));
            dc.DrawBackdrop(new RoundRect(new Rect(10, 10, 20, 20), 1e9f), new Filter(FilterOperation.Refract(10, 10)));
            dc.Save();
            dc.Transform(Matrix3x2.CreateScale(0, 1));
            dc.DrawBackdrop(Glass, new Filter(FilterOperation.Refract(10, 10)));
            dc.Restore();
        }, 200, 100, degraded);
        Assert.Equal(200, bmp.Width);
    }
}
