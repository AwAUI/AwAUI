using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

public sealed class LcdTextTests
{
    static readonly PixelSize s_size = new(160, 48);
    static readonly GlyphRun s_run = TextScenes.Run("Hamburg 0123", 13);
    static readonly Point s_origin = new(6.25f, 24);

    [Theory]
    [InlineData(false, PixelFormat.Rgba8888)]
    [InlineData(false, PixelFormat.Bgra8888)]
    [InlineData(true, PixelFormat.Rgba8888)]
    [InlineData(true, PixelFormat.Bgra8888)]
    public void Rgb_and_bgr_reverse_subpixel_coverage_without_changing_alpha(bool inline, PixelFormat format)
    {
        var list = Record(dc =>
        {
            if (inline)
                dc.DrawHorizontalGlyphRun(s_run.Face, s_run.Size, s_run.Glyphs, s_run.Positions.ToArray().Select(p => p.X).ToArray(),
                    s_run.Bounds, s_origin, Color.Black);
            else
                DrawText(dc);
        });
        var gray = Render(list, LcdPixelGeometry.Unknown, Color.White, format);
        var rgb = Render(list, LcdPixelGeometry.Rgb, Color.White, format);
        var bgr = Render(list, LcdPixelGeometry.Bgr, Color.White, format);
        Assert.True(HasColorFringes(rgb));
        Assert.False(HasColorFringes(gray));
        for (int i = 0; i < rgb.Length; i += 4)
        {
            Assert.Equal(rgb[i], bgr[i + 2]);
            Assert.Equal(rgb[i + 1], bgr[i + 1]);
            Assert.Equal(rgb[i + 2], bgr[i]);
            Assert.Equal(255, rgb[i + 3]);
            Assert.Equal(255, bgr[i + 3]);
        }
        // 同一面板排列呈现出的颜色不依赖帧缓冲的通道顺序。
        var otherFormat = format == PixelFormat.Rgba8888 ? PixelFormat.Bgra8888 : PixelFormat.Rgba8888;
        Assert.Equal(rgb, Render(list, LcdPixelGeometry.Rgb, Color.White, otherFormat));
    }

    [Fact]
    public void Default_window_setting_and_offscreen_rendering_remain_grayscale()
    {
        Assert.Equal(TextAntialiasingMode.Grayscale, new WindowOptions().TextAntialiasing);
        var list = Record(DrawText);
        var gray = Render(list, LcdPixelGeometry.Unknown, Color.White);
        var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(s_size, 1);
        target.Render(list, new RenderOptions(Color.White));
        var pixels = new byte[s_size.Width * s_size.Height * 4];
        target.ReadPixels(new PixelRect(0, 0, s_size.Width, s_size.Height), pixels, PixelFormat.Rgba8888);
        Assert.Equal(gray, pixels);
        Assert.Contains((byte)0, gray);
    }

    [Fact]
    public void Transparent_clear_disables_lcd_even_if_a_solid_background_is_drawn()
    {
        var list = Record(dc =>
        {
            dc.FillRect(new Rect(0, 0, s_size.Width, s_size.Height), Color.White);
            DrawText(dc);
        });
        var gray = Render(list, LcdPixelGeometry.Unknown, Color.Transparent);
        Assert.False(HasColorFringes(gray));
        Assert.Equal(gray, Render(list, LcdPixelGeometry.Rgb, Color.Transparent));
        Assert.True(HasColorFringes(Render(list, LcdPixelGeometry.Rgb, Color.White)));
    }

    [Fact]
    public void Nonopaque_pixels_in_an_opaque_window_use_the_original_a8_path()
    {
        const int boundary = 40;
        var list = Record(dc =>
        {
            dc.FillRect(new Rect(0, 0, boundary, s_size.Height), new Paint(Color.Transparent, BlendMode.Src));
            DrawText(dc);
        });
        var gray = Render(list, LcdPixelGeometry.Unknown, Color.White);
        var lcd = Render(list, LcdPixelGeometry.Rgb, Color.White);
        Assert.True(HasColorFringes(lcd));
        for (int y = 0; y < s_size.Height; y++)
        {
            int start = y * s_size.Width * 4;
            Assert.True(gray.AsSpan(start, boundary * 4).SequenceEqual(lcd.AsSpan(start, boundary * 4)));
        }
    }

    [Theory]
    [InlineData(LcdPixelGeometry.Rgb, PixelFormat.Bgra8888)]
    [InlineData(LcdPixelGeometry.Bgr, PixelFormat.Rgba8888)]
    public void Alternating_alpha_spans_match_independent_a8_and_lcd_renders_byte_for_byte(LcdPixelGeometry geometry, PixelFormat format)
    {
        var glyph = TextScenes.Run("W", 22);
        var paint = new Color(0.7f, 0.79f, 0.9f); // 非灰色、使用亮前景 gamma 分档。
        var clear = new RenderOptions(new Color(0.17f, 0.13f, 0.11f));
        void PaintGlyph(DrawingContext dc)
        {
            dc.ClipRect(new Rect(6, 10, 25, 16));
            dc.DrawGlyphRun(glyph, new Point(6.25f, 24), paint);
        }
        static void PaintHoles(DrawingContext dc)
        {
            dc.FillRect(new Rect(7, 0, 3, 32), new Paint(Color.Transparent, BlendMode.Src));
            dc.FillRect(new Rect(12, 0, 4, 17), new Paint(Color.FromRgba(15, 80, 46, 254), BlendMode.Src));
            dc.FillRect(new Rect(18, 12, 3, 20), new Paint(Color.FromRgba(100, 28, 4, 101), BlendMode.Src));
            dc.FillRect(new Rect(23, 0, 6, 32), new Paint(Color.Transparent, BlendMode.Src));
        }

        byte[] Pixels(DisplayList list, LcdPixelGeometry mode)
        {
            using var bitmap = new Bitmap(s_size, format);
            new RasterContext().Render(list, bitmap, 1, clear, mode);
            return RawPixels(bitmap);
        }

        var mixed = Record(dc => { PaintHoles(dc); PaintGlyph(dc); });
        var backdrop = Pixels(Record(PaintHoles), LcdPixelGeometry.Unknown);
        var gray = Pixels(mixed, LcdPixelGeometry.Unknown);
        var lcd = Pixels(Record(PaintGlyph), geometry);
        var expected = new byte[backdrop.Length];
        bool usedGray = false, usedLcd = false;
        for (int i = 0; i < expected.Length; i += 4)
        {
            bool opaque = backdrop[i + 3] == 255;
            var pixel = (opaque ? lcd : gray).AsSpan(i, 4);
            if (!pixel.SequenceEqual(backdrop.AsSpan(i, 4)))
            {
                usedLcd |= opaque;
                usedGray |= !opaque;
            }
            pixel.CopyTo(expected.AsSpan(i, 4));
        }
        Assert.True(usedGray && usedLcd);
        Assert.Equal(expected, Pixels(mixed, geometry));
    }

    [Theory]
    [InlineData("rotation")]
    [InlineData("non-uniform scale")]
    [InlineData("opacity layer")]
    [InlineData("filter layer")]
    [InlineData("backdrop")]
    [InlineData("translucent paint")]
    [InlineData("gradient")]
    [InlineData("blend mode")]
    [InlineData("aliased paint")]
    [InlineData("synthetic oblique")]
    public void Unsupported_draws_match_grayscale_bit_for_bit(string scenario)
    {
        var list = Record(dc =>
        {
            var run = s_run;
            Paint paint = Color.Black;
            var blur = new Filter(FilterOperation.Blur(1));
            switch (scenario)
            {
                case "rotation": dc.Transform(Matrix3x2.CreateRotation(0.1f)); break;
                case "non-uniform scale": dc.Transform(Matrix3x2.CreateScale(1.2f, 1)); break;
                case "opacity layer": dc.PushLayer(new LayerOptions(0.6f)); break;
                case "filter layer": dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, null, blur)); break;
                case "translucent paint": paint = new Color(0, 0, 0, 0.6f); break;
                case "gradient":
                    paint = new LinearGradientBrush(new Point(0, 0), new Point(70, 0),
                        [new GradientStop(0, Color.Black), new GradientStop(1, new Color(0.4f, 0.4f, 0.4f, 1))]);
                    break;
                case "blend mode": paint = new Paint(Color.Black, BlendMode.Multiply); break;
                case "aliased paint": paint = new Paint(Color.Black, antiAlias: false); break;
                case "synthetic oblique": run = TextScenes.Run("Hamburg 0123", 13, GlyphRunFlags.SyntheticOblique); break;
            }
            dc.DrawGlyphRun(run, s_origin, paint);
            if (scenario is "opacity layer" or "filter layer") dc.PopLayer();
            if (scenario == "backdrop") dc.DrawBackdrop(new RoundRect(new Rect(0, 0, 90, 30), 0), blur);
        });
        var gray = Render(list, LcdPixelGeometry.Unknown, Color.White);
        Assert.Contains(gray, b => b < 255); // 验证测试确实画出了字。
        Assert.Equal(gray, Render(list, LcdPixelGeometry.Rgb, Color.White));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Synthetic_bold_uses_lcd_and_covers_at_least_the_regular_strokes(bool light)
    {
        // #228：没有粗体字重的字体用合成粗体，它也要走 LCD，且每个子像素都不比常规字重更细。
        var (text, back) = light ? (Color.White, Color.Black) : (Color.Black, Color.White);
        var boldRun = TextScenes.Run("Hamburg 0123", 13, GlyphRunFlags.SyntheticBold);
        var regular = Render(Record(dc => dc.DrawGlyphRun(s_run, s_origin, text)), LcdPixelGeometry.Rgb, back);
        var list = Record(dc => dc.DrawGlyphRun(boldRun, s_origin, text));
        var bold = Render(list, LcdPixelGeometry.Rgb, back);
        var bgr = Render(list, LcdPixelGeometry.Bgr, back);
        Assert.True(HasColorFringes(bold));
        long boldInk = 0, grayInk = 0;
        var gray = Render(list, LcdPixelGeometry.Unknown, back);
        for (int i = 0; i < bold.Length; i += 4)
        {
            for (int c = 0; c < 3; c++)
            {
                int ink = light ? bold[i + c] : 255 - bold[i + c];
                if (!OperatingSystem.IsWindows()) // Windows 的常规字重由 DirectWrite 做网格对齐，轮廓不同。
                    Assert.True(ink >= (light ? regular[i + c] : 255 - regular[i + c]) - 1);
                boldInk += ink;
                grayInk += light ? gray[i + c] : 255 - gray[i + c];
                Assert.Equal(bold[i + c], bgr[i + 2 - c]);
            }
            Assert.Equal(255, bold[i + 3]);
        }
        // 与灰度粗体的字重一致：只是换了抗锯齿方式，不能变得更粗或更细。
        Assert.InRange(boldInk / (double)grayInk, 0.95, 1.05);
    }

    [Theory]
    [InlineData("rounded")]
    [InlineData("nested")]
    [InlineData("path")]
    public void Mask_clips_scale_lcd_coverage_instead_of_disabling_it(string clip)
    {
        // #228：圆角容器（border-radius + overflow: hidden）里的文字，包括被圆角切到的字形，都保持 LCD。
        var text = Color.FromRgb(22, 64, 158);
        var plain = Render(Record(dc => dc.DrawGlyphRun(s_run, s_origin, text)), LcdPixelGeometry.Rgb, Color.White);
        var clipped = Render(Record(dc => { Clip(dc, clip); dc.DrawGlyphRun(s_run, s_origin, text); }), LcdPixelGeometry.Rgb, Color.White);
        // 同一裁剪画实心黑色，得到每个像素的裁剪覆盖率。
        var mask = Render(Record(dc => { Clip(dc, clip); dc.FillRect(new Rect(0, 0, s_size.Width, s_size.Height), Color.Black); }), LcdPixelGeometry.Unknown, Color.White);
        bool cut = false;
        for (int i = 0; i < plain.Length; i += 4)
        {
            float cover = (255 - mask[i]) / 255f;
            for (int c = 0; c < 3; c++)
            {
                float expected = 255 - (255 - plain[i + c]) * cover;
                Assert.InRange(clipped[i + c], expected - 1.5f, expected + 1.5f);
            }
            if (cover == 1f) Assert.True(plain.AsSpan(i, 4).SequenceEqual(clipped.AsSpan(i, 4)));
            if (cover is > 0f and < 1f && plain[i] != plain[i + 2]) cut = true;
            Assert.Equal(255, clipped[i + 3]);
        }
        Assert.True(HasColorFringes(clipped));
        Assert.True(cut); // 裁剪边缘确实切到了带彩边的字形。
    }

    static void Clip(DrawingContext dc, string clip)
    {
        switch (clip)
        {
            case "rounded": dc.ClipRoundRect(new RoundRect(new Rect(7, 12, 80, 15), 7)); break;
            case "nested":
                dc.ClipRoundRect(new RoundRect(new Rect(7, 12, 90, 15), 7));
                dc.ClipRoundRect(new RoundRect(new Rect(12, 10, 72, 16), 7));
                break;
            default:
                var path = new PathBuilder();
                path.MoveTo(new Point(8, 26));
                path.LineTo(new Point(40, 8));
                path.LineTo(new Point(96, 27));
                path.Close();
                dc.ClipPath(path.ToPath());
                break;
        }
    }

    [Fact]
    public void Geometry_switch_repaints_pixels_outside_the_damage_rect()
    {
        var list = Record(DrawText);
        var backend = new SoftwareRenderBackend();
        using var surface = new TestSurface(s_size, PixelFormat.Bgra8888, LcdPixelGeometry.Rgb);
        using var target = backend.CreateRenderTarget(surface);
        var partial = new RenderOptions(Color.White, damage: new PixelRect(0, 0, 1, 1));
        // 即使第一次渲染也携带局部损伤，几何从 Unknown 变成 RGB 后仍须整帧初始化。
        target.Render(list, partial);
        Assert.Equal(Render(list, LcdPixelGeometry.Rgb, Color.White), surface.Pixels());

        foreach (var geometry in new[] { LcdPixelGeometry.Bgr, LcdPixelGeometry.Unknown })
        {
            surface.LcdPixelGeometry = geometry;
            target.Render(list, partial);
            Assert.Equal(Render(list, geometry, Color.White), surface.Pixels());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Banded_and_partial_replay_match_serial_for_a_stable_geometry(bool mixedAlpha)
    {
        var size = new PixelSize(640, 320);
        using var serial = new Bitmap(size, PixelFormat.Bgra8888);
        using var banded = new Bitmap(size, PixelFormat.Bgra8888);
        var list = Record(dc =>
        {
            if (mixedAlpha)
            {
                dc.FillRect(new Rect(14, 28, 12, 212), new Paint(Color.Transparent, BlendMode.Src));
                dc.FillRect(new Rect(31, 63, 13, 131), new Paint(Color.FromRgba(38, 38, 38, 170), BlendMode.Src));
            }
            for (int y = 12; y <= 320; y += 14)
                dc.DrawGlyphRun(s_run, new Point(s_origin.X, y), Color.Black);
        });
        var context = new RasterContext { MaxThreads = 4 };
        var full = new RenderOptions(Color.White);
        new RasterContext { MaxThreads = 1 }.Render(list, serial, 1, full, LcdPixelGeometry.Rgb);
        context.Render(list, banded, 1, full, LcdPixelGeometry.Rgb);
        Assert.True(context.LastFrameBands > 1);
        var expected = RawPixels(serial);
        Assert.True(HasColorFringes(expected));
        Assert.Equal(expected, RawPixels(banded));

        var damage = new PixelRect(13, 67, 25, 143);
        for (int y = damage.Y; y < damage.Bottom; y++) banded.GetRow(y).Slice(damage.X * 4, damage.Width * 4).Clear();
        context.Render(list, banded, 1, new RenderOptions(Color.White, damage), LcdPixelGeometry.Rgb);
        Assert.Equal(expected, RawPixels(banded));
    }

    static byte[] RawPixels(Bitmap bitmap)
    {
        var bytes = new byte[bitmap.Width * 4 * bitmap.Height];
        for (int y = 0; y < bitmap.Height; y++) bitmap.GetRow(y).CopyTo(bytes.AsSpan(y * bitmap.Width * 4));
        return bytes;
    }

    static void DrawText(DrawingContext dc) => dc.DrawGlyphRun(s_run, s_origin, Color.Black);

    static DisplayList Record(Action<DrawingContext> draw)
    {
        var dc = new DrawingContext();
        draw(dc);
        return dc.Finish();
    }

    static byte[] Render(DisplayList list, LcdPixelGeometry geometry, Color clear, PixelFormat format = PixelFormat.Bgra8888)
    {
        var backend = new SoftwareRenderBackend();
        using var surface = new TestSurface(s_size, format, geometry);
        using var target = backend.CreateRenderTarget(surface);
        target.Render(list, new RenderOptions(clear));
        return surface.Pixels();
    }

    static bool HasColorFringes(byte[] pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] != pixels[i + 1] || pixels[i + 1] != pixels[i + 2]) return true;
        return false;
    }

    sealed class TestSurface(PixelSize size, PixelFormat format, LcdPixelGeometry geometry)
        : NativeSurface, IFramebufferSurface, ISoftwareLcdTextSurface, IDisposable
    {
        readonly Bitmap _bitmap = new(size, format);
        public override PixelSize Size => _bitmap.Size;
        public override double Scale => 1;
        public LcdPixelGeometry LcdPixelGeometry { get; set; } = geometry;
        public ILockedFramebuffer Lock() => new Locked(_bitmap);
        public byte[] Pixels() => _bitmap.ToRgbaUnpremultiplied();
        public void Dispose() => _bitmap.Dispose();

        sealed class Locked(Bitmap bitmap) : ILockedFramebuffer
        {
            public IntPtr Address => bitmap.Address;
            public PixelSize Size => bitmap.Size;
            public int RowBytes => bitmap.RowBytes;
            public PixelFormat Format => bitmap.Format;
            public void Dispose() { }
        }
    }
}
