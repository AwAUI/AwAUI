using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 背景图层（CSS Backgrounds 3）：<c>url()</c> 图片经图片缓存加载与重绘、<c>background-size / position / repeat / clip / origin</c> 的铺放，
/// 渐变图层遵守同样的铺放规则，小图块的命令数有界，增量绘制与整帧绘制逐字节一致。
/// </summary>
public class BackgroundImageTests
{
    static bool IsRed(Color c) => c.R > 0.9f && c.G < 0.1f && c.B < 0.1f && c.A > 0.9f;

    static bool IsBlue(Color c) => c.B > 0.9f && c.R < 0.1f && c.G < 0.1f && c.A > 0.9f;

    static bool IsWhite(Color c) => c.R > 0.95f && c.G > 0.95f && c.B > 0.95f;

    static byte[] PngBytes(int w, int h, Func<int, int, bool> red)
    {
        var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4;
            bool r = red(x, y);
            rgba[i] = (byte)(r ? 255 : 0);
            rgba[i + 2] = (byte)(r ? 0 : 255);
            rgba[i + 3] = 255;
        }
        using var bmp = Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(w, h));
        return AwAUI.Imaging.PngCodec.Encode(bmp);
    }

    /// <summary>PNG 的 data: URI：<paramref name="red"/> 为 true 的像素为红色，其余为蓝色。</summary>
    static string Png(int w, int h, Func<int, int, bool> red) => "data:image/png;base64," + Convert.ToBase64String(PngBytes(w, h, red));

    static readonly string Red10 = Png(10, 10, (_, _) => true);
    static readonly string Red20x10 = Png(20, 10, (_, _) => true);
    static readonly string Blue10 = Png(10, 10, (_, _) => false);

    /// <summary>左半红、右半蓝。</summary>
    static readonly string Halves10 = Png(10, 10, (x, _) => x < 5);

    static PipelineHarness Box(string style, float width = 200, float height = 150, float scale = 1) =>
        new(new Div { Id = "box", Style = "position: absolute; left: 0; top: 0; " + style }, width: width, height: height, scale: scale);

    static Color Px(Bitmap b, int x, int y) => b.GetPixel(x, y);

    [Fact]
    public void Url_layer_is_loaded_through_the_image_cache_and_painted()
    {
        var h = Box($"width: 100px; height: 100px; background: url(\"{Red20x10}\") no-repeat");
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, 5, 5)));
        Assert.True(IsRed(Px(bmp, 18, 8)));
        Assert.True(IsWhite(Px(bmp, 25, 5)));
        Assert.True(IsWhite(Px(bmp, 5, 15)));
        Assert.Equal(1, h.Root.Images.Count);
        Assert.Equal(1, h.El("box").BackgroundImages!.Count);
    }

    [Fact]
    public void Image_set_paints_the_candidate_for_the_device_pixel_ratio_at_its_resolution()
    {
        string css = $"width: 100px; height: 100px; background: image-set(url(\"{Red20x10}\") 1x, url(\"{Blue10}\") 2x) no-repeat";
        // 1x：红色 20×10 按固有尺寸
        using (var bmp = Box(css).Render())
        {
            Assert.True(IsRed(Px(bmp, 18, 8)));
            Assert.True(IsWhite(Px(bmp, 25, 5)));
        }
        // 2x：蓝色 10×10 的图按分辨率换算为 5×5 CSS 像素（设备像素 10×10）
        var h2 = Box(css, scale: 2);
        using (var bmp = h2.Render())
        {
            Assert.True(IsBlue(Px(bmp, 8, 8)));
            Assert.True(IsWhite(Px(bmp, 12, 4)));
            Assert.True(IsWhite(Px(bmp, 4, 12)));
        }
        Assert.Equal(1, h2.El("box").BackgroundImages!.Count);
    }

    [Fact]
    public void Cover_and_contain_keep_the_natural_ratio()
    {
        // 20×10 放进 100×100：contain = 100×50 居中，cover = 200×100 居中
        var contain = Box($"width: 100px; height: 100px; background: url(\"{Red20x10}\") center / contain no-repeat");
        using (var bmp = contain.Render())
        {
            Assert.True(IsWhite(Px(bmp, 50, 20)));
            Assert.True(IsRed(Px(bmp, 50, 30)));
            Assert.True(IsRed(Px(bmp, 2, 70)));
            Assert.True(IsWhite(Px(bmp, 50, 80)));
        }
        var cover = Box($"width: 100px; height: 100px; background: url(\"{Red20x10}\") center / cover no-repeat");
        using (var bmp = cover.Render())
        {
            Assert.True(IsRed(Px(bmp, 1, 1)));
            Assert.True(IsRed(Px(bmp, 98, 98)));
            Assert.True(IsWhite(Px(bmp, 101, 50)));
        }
    }

    [Fact]
    public void Size_with_one_auto_component_uses_the_natural_ratio()
    {
        // 20×10，宽 50% = 50px → 高 25px
        var h = Box($"width: 100px; height: 100px; background: url(\"{Red20x10}\") no-repeat; background-size: 50% auto");
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, 45, 20)));
        Assert.True(IsWhite(Px(bmp, 55, 20)));
        Assert.True(IsWhite(Px(bmp, 45, 30)));
    }

    [Theory]
    [InlineData("50% 100%", 50, 95, 50, 85)]                 // 百分比相对「定位区 − 图像」：(45, 90)
    [InlineData("right 10px top 20px", 85, 25, 95, 25)]     // (80, 20)
    [InlineData("center", 50, 50, 40, 40)]                  // (45, 45)
    [InlineData("bottom right", 95, 95, 85, 85)]
    [InlineData("left 30% bottom 10%", 30, 85, 30, 75)]     // x = 27，y = 81
    public void Position_keywords_offsets_and_percentages(string position, int inX, int inY, int outX, int outY)
    {
        var h = Box($"width: 100px; height: 100px; background: url(\"{Red10}\") {position} no-repeat");
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, inX, inY)), position);
        Assert.True(IsWhite(Px(bmp, outX, outY)), position);
    }

    [Fact]
    public void Repeat_tiles_extend_in_both_directions_from_the_position()
    {
        // 图块从 x = 3 开始，向左也铺：[-7, 3) 的右半（蓝）覆盖 x = 1
        var h = Box($"width: 35px; height: 10px; background: url(\"{Halves10}\") 3px 0 repeat-x");
        using var bmp = h.Render();
        Assert.True(IsBlue(Px(bmp, 1, 5)));
        Assert.True(IsRed(Px(bmp, 5, 5)));
        Assert.True(IsBlue(Px(bmp, 10, 5)));
        Assert.True(IsRed(Px(bmp, 15, 5)));
        Assert.True(IsBlue(Px(bmp, 31, 5)));
    }

    [Fact]
    public void Space_distributes_whole_tiles_and_ignores_the_position()
    {
        // 35px 放 3 块 10px，间隙 2.5px：[0,10) [12.5,22.5)→[13,23) [25,35)
        var h = Box($"width: 35px; height: 10px; background: url(\"{Halves10}\") right space no-repeat");
        using (var bmp = h.Render())
        {
            Assert.True(IsRed(Px(bmp, 1, 5)));
            Assert.True(IsWhite(Px(bmp, 11, 5)));
            Assert.True(IsRed(Px(bmp, 14, 5)));
            Assert.True(IsBlue(Px(bmp, 21, 5)));
            Assert.True(IsWhite(Px(bmp, 24, 5)));
            Assert.True(IsRed(Px(bmp, 26, 5)));
            Assert.True(IsBlue(Px(bmp, 33, 5)));
        }
        // 只放得下一块：不重复，按 background-position 放置
        var one = Box($"width: 15px; height: 10px; background: url(\"{Halves10}\") right space no-repeat");
        using (var bmp = one.Render())
        {
            Assert.True(IsWhite(Px(bmp, 2, 5)));
            Assert.True(IsRed(Px(bmp, 7, 5)));
            Assert.True(IsBlue(Px(bmp, 13, 5)));
        }
    }

    [Fact]
    public void Round_rescales_tiles_to_fit_a_whole_number_and_keeps_the_ratio_for_an_auto_axis()
    {
        // 35 / 10 = 3.5 → 4 块，宽 8.75；高度为 auto，按宽高比同样缩放为 8.75
        var h = Box($"width: 35px; height: 20px; background: url(\"{Halves10}\") round no-repeat");
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, 2, 4)));
        Assert.True(IsBlue(Px(bmp, 6, 4)));
        Assert.True(IsRed(Px(bmp, 10, 4)));
        Assert.True(IsBlue(Px(bmp, 16, 4)));
        Assert.True(IsRed(Px(bmp, 27, 4)));
        Assert.True(IsBlue(Px(bmp, 33, 4)));
        Assert.True(IsWhite(Px(bmp, 2, 12)));
    }

    [Fact]
    public void First_layer_is_on_top_and_the_color_is_below_every_layer()
    {
        var h = Box($"width: 50px; height: 50px; background: url(\"{Blue10}\") no-repeat, linear-gradient(red, red) 0 0 / 30px 30px no-repeat, white");
        using var bmp = h.Render();
        Assert.True(IsBlue(Px(bmp, 5, 5)));
        Assert.True(IsRed(Px(bmp, 20, 20)));
        Assert.True(IsWhite(Px(bmp, 40, 40)));
    }

    const string Boxed = "box-sizing: content-box; width: 40px; height: 40px; padding: 10px; border: 10px solid transparent; ";

    [Fact]
    public void Clip_selects_the_painting_area()
    {
        using (var bmp = Box(Boxed + "background: linear-gradient(red, red) content-box").Render())
        {
            Assert.True(IsWhite(Px(bmp, 5, 5)));
            Assert.True(IsWhite(Px(bmp, 15, 15)));
            Assert.True(IsRed(Px(bmp, 21, 21)));
            Assert.True(IsRed(Px(bmp, 58, 58)));
            Assert.True(IsWhite(Px(bmp, 65, 40)));
        }
        // 背景色按最底层图层的 clip 裁剪
        using (var bmp = Box(Boxed + "background-color: red; background-clip: padding-box").Render())
        {
            Assert.True(IsWhite(Px(bmp, 5, 5)));
            Assert.True(IsRed(Px(bmp, 15, 15)));
            Assert.True(IsWhite(Px(bmp, 75, 40)));
        }
        using (var bmp = Box(Boxed + "background: linear-gradient(red, red) border-box").Render())
            Assert.True(IsRed(Px(bmp, 5, 5)));
        // text 不支持：该图层与背景色都不画
        using (var bmp = Box(Boxed + "background: linear-gradient(red, red) text red").Render())
            Assert.True(IsWhite(Px(bmp, 40, 40)));
    }

    [Fact]
    public void Clip_follows_rounded_corners()
    {
        var h = Box($"width: 40px; height: 40px; border-radius: 20px; background: url(\"{Red10}\")");
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, 20, 20)));
        Assert.True(IsWhite(Px(bmp, 1, 1)));
        Assert.True(IsWhite(Px(bmp, 38, 38)));
    }

    [Fact]
    public void Origin_positions_the_image_in_the_chosen_box()
    {
        using (var bmp = Box(Boxed + $"background: url(\"{Red10}\") no-repeat; background-origin: content-box").Render())
        {
            Assert.True(IsRed(Px(bmp, 25, 25)));
            Assert.True(IsWhite(Px(bmp, 15, 15)));
            Assert.True(IsWhite(Px(bmp, 35, 25)));
        }
        using (var bmp = Box(Boxed + $"background: url(\"{Red10}\") no-repeat border-box").Render())
        {
            Assert.True(IsRed(Px(bmp, 5, 5)));
            Assert.True(IsWhite(Px(bmp, 15, 15)));
        }
    }

    [Fact]
    public void Gradients_follow_size_position_and_repeat()
    {
        using (var bmp = Box("width: 60px; height: 40px; background: linear-gradient(to right, red 50%, blue 50%) 0 0 / 20px 20px").Render())
        {
            Assert.True(IsRed(Px(bmp, 5, 5)));
            Assert.True(IsBlue(Px(bmp, 15, 5)));
            Assert.True(IsRed(Px(bmp, 25, 25)));
            Assert.True(IsBlue(Px(bmp, 35, 25)));
            Assert.True(IsBlue(Px(bmp, 55, 35)));
        }
        using (var bmp = Box("width: 60px; height: 40px; background: linear-gradient(to right, red 50%, blue 50%) right bottom / 20px 20px no-repeat").Render())
        {
            Assert.True(IsWhite(Px(bmp, 5, 5)));
            Assert.True(IsRed(Px(bmp, 45, 25)));
            Assert.True(IsBlue(Px(bmp, 55, 35)));
        }
        // 默认图像尺寸为定位区（内边距盒），repeat 时铺进边框区：上边框露出上一块的下半（蓝）
        using (var bmp = Box(Boxed + "background-image: linear-gradient(red 50%, blue 50%)").Render())
        {
            Assert.True(IsBlue(Px(bmp, 40, 5)));
            Assert.True(IsRed(Px(bmp, 40, 15)));
            Assert.True(IsBlue(Px(bmp, 40, 65)));
            Assert.True(IsRed(Px(bmp, 40, 75)));
        }
    }

    [Fact]
    public void Svg_layers_are_tiled()
    {
        const string svg = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='10' height='10'%3E%3Crect width='5' height='10' fill='%23ff0000'/%3E%3C/svg%3E";
        var h = Box($"width: 30px; height: 10px; background: url(\"{svg}\") repeat-x");
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, 2, 5)));
        Assert.True(IsWhite(Px(bmp, 7, 5)));
        Assert.True(IsRed(Px(bmp, 22, 5)));
        Assert.True(IsWhite(Px(bmp, 27, 5)));
    }

    [Fact]
    public void Tiny_tiles_are_drawn_with_a_bounded_number_of_commands()
    {
        // 2×2 棋盘铺满 400×300：拼贴成大块绘制，命令数远小于图块数（30000），像素仍逐个正确
        var checker = Png(2, 2, (x, y) => (x + y) % 2 == 0);
        var h = Box($"width: 400px; height: 300px; background: url(\"{checker}\")", width: 400, height: 300);
        int images = FrameWalker.Ops(h.Pipeline.Frame).Count(op => op == DrawOp.DrawImage);
        Assert.InRange(images, 1, 64);
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, 100, 100)));
        Assert.True(IsBlue(Px(bmp, 101, 100)));
        Assert.True(IsBlue(Px(bmp, 100, 101)));
        Assert.True(IsRed(Px(bmp, 399, 299)));

        // 渐变的小图块：只录制可见的图块（视口 400×300，元素 4000 高）
        var g = Box("width: 400px; height: 4000px; background: linear-gradient(red, blue) 0 0 / 20px 20px", width: 400, height: 300);
        int fills = FrameWalker.Ops(g.Pipeline.Frame).Count(op => op == DrawOp.FillRect);
        Assert.InRange(fills, 300, 400);
    }

    [Fact]
    public void Async_loads_repaint_only_the_element_when_ready()
    {
        var previous = Reactive.CurrentThreadDispatcher;
        try
        {
            var dispatcher = new TestDispatcher();
            var pipeline = new RenderPipeline(new AwAUI.Text.Testing.TestTextEngine());
            pipeline.SetViewport(new Size(100, 100), 1);
            var root = new UIRoot(dispatcher) { Pipeline = pipeline };
            var png = PngBytes(10, 10, (_, _) => true);
            root.Images.ResourceResolver = name => name == "tile" ? new MemoryStream(png) : null;
            root.Mount(new Lambda { Render = () => new Div { Id = "box", Style = "position: absolute; left: 0; top: 0; width: 50px; height: 50px; background: url(tile)" } });
            Assert.Equal(1, root.Images.PendingLoads);
            using (var bmp = Render(pipeline)) Assert.True(IsWhite(Px(bmp, 25, 25)));

            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (dispatcher.Pending < 1 && DateTime.UtcNow < deadline) Thread.Sleep(5);
            dispatcher.Pump();
            Assert.Equal(0, root.Images.PendingLoads);
            Assert.True(root.NeedsFrame);
            root.RunFrame();
            using (var bmp = Render(pipeline))
            {
                Assert.True(IsRed(Px(bmp, 25, 25)));
                Assert.True(IsRed(Px(bmp, 49, 49)));
            }
        }
        finally
        {
            Reactive.CurrentThreadDispatcher = previous;
        }

        static Bitmap Render(RenderPipeline pipeline)
        {
            var backend = new AwAUI.Render.SoftwareRenderBackend();
            var px = PixelSize.FromSize(pipeline.Viewport, pipeline.Scale);
            using var target = (AwAUI.Render.BitmapRenderTarget)backend.CreateOffscreenTarget(px, pipeline.Scale);
            target.Render(pipeline.Frame, new RenderOptions(Color.White));
            var copy = new Bitmap(px);
            target.Bitmap.CopyTo(copy);
            return copy;
        }
    }

    [Fact]
    public void Registrations_follow_the_style_and_are_released_with_the_element()
    {
        var show = new State<bool>(true);
        var url = new State<string>(Red10);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Children = show.Value ? [new Div { Id = "box", Style = $"width: 20px; height: 20px; background: url(\"{url.Value}\"), url(\"{Red10}\")" }] : [],
            },
        });
        h.Frame();
        Assert.Equal(1, h.Root.Images.Count);

        url.Value = Blue10;
        h.Frame();
        Assert.Equal(2, h.Root.Images.Count);
        Assert.Equal(2, h.El("box").BackgroundImages!.Count);

        show.Value = false;
        h.Frame();
        Assert.Equal(0, h.Root.Images.Count);
    }

    [Fact]
    public void Pseudo_element_backgrounds_are_painted_and_released()
    {
        var on = new State<bool>(true);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div { Id = "box", Class = on.Value ? "deco" : null, Style = "position: absolute; left: 0; top: 0; width: 40px; height: 40px" },
        }, $".deco::before {{ content: \"\"; display: block; width: 20px; height: 20px; background: url(\"{Red10}\") }}");
        using (var bmp = h.Render())
        {
            Assert.True(IsRed(Px(bmp, 15, 15)));
            Assert.True(IsWhite(Px(bmp, 25, 25)));
        }
        Assert.Equal(1, h.Root.Images.Count);
        on.Value = false;
        h.Frame();
        Assert.Equal(0, h.Root.Images.Count);
    }

    [Fact]
    public void Size_changes_repaint_the_background_geometry()
    {
        var width = new State<int>(50);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div { Id = "box", Style = $"position: absolute; left: 0; top: 0; width: {width.Value}px; height: 50px; background: url(\"{Red10}\") right bottom no-repeat" },
        }, width: 100, height: 100);
        using (var bmp = h.Render())
        {
            Assert.True(IsRed(Px(bmp, 45, 45)));
            Assert.True(IsWhite(Px(bmp, 75, 45)));
        }
        width.Value = 80;
        h.Frame();
        using (var bmp = h.Render())
        {
            Assert.True(IsWhite(Px(bmp, 45, 45)));
            Assert.True(IsRed(Px(bmp, 75, 45)));
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void Incremental_scrolling_matches_a_full_render(double scale)
    {
        var checker = Png(3, 3, (x, y) => (x + y) % 2 == 0);
        string css = ScrollSupport.Css + $$"""
            .scroller { background: url("{{Halves10}}") 3px 4px / 7px 7px, #fff; }
            .row { background: url("{{checker}}") right 2px top 1px / 6px 6px repeat-x, linear-gradient(90deg, #f00 30%, #00f 30%) 0 0 / 13px 100%, #eef2ff; }
            .row:nth-child(3n) { background: radial-gradient(circle, #000 2px, transparent 3px) center / 9px 9px space, #fde68a; }
            """;
        var a = Make();
        var b = Make();
        b.Host.Pipeline.IncrementalPaint = false;
        b.Host.PartialRaster = false;
        var rnd = new Random(7);
        for (int step = 0; step < 25; step++)
        {
            var p = new Point(rnd.Next(30, 210), rnd.Next(40, 170));
            float notches = (float)Math.Round(rnd.NextDouble() * 3 - 1, 2);
            a.Window.WheelNotches(p, notches);
            b.Window.WheelNotches(p, notches);
            Step(a.Host, a.Clock);
            Step(b.Host, b.Clock);
            Assert.True(Pixels(a.Window).AsSpan().SequenceEqual(Pixels(b.Window)), $"scale {scale} step {step}: pixels differ");
        }

        (UIHost Host, HeadlessWindow Window, ManualUIClock Clock) Make() =>
            Create(new ListApp { Rows = 30 }, scale: scale, css: css, smooth: false);
    }
}
