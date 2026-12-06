using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Scene;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// <c>background-blend-mode</c>（CSS Compositing 1 §5）与 <c>background-attachment</c>（CSS Backgrounds 3 §3.5 / §3.6）：
/// 背景隔离混合、多图层层序与重复索引、normal 零开销快路径、local 随滚动内容偏移并裁剪于内边距盒、
/// fixed 相对视口固定且滚动/视口变化不复用失效缓存、以及增量与层树一致性。
/// </summary>
public class BackgroundBlendAndAttachmentTests
{
    static Color Px(Bitmap b, int x, int y) => b.GetPixel(x, y);

    static bool Close(Color c, float r, float g, float b, float tol = 0.04f) =>
        MathF.Abs(c.R - r) <= tol && MathF.Abs(c.G - g) <= tol && MathF.Abs(c.B - b) <= tol && c.A > 0.95f;

    static string SolidPng(byte r, byte g, byte b, int w = 10, int h = 10)
    {
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = 255;
        }
        using var bmp = Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(w, h));
        return "data:image/png;base64," + Convert.ToBase64String(AwAUI.Imaging.PngCodec.Encode(bmp));
    }

    static readonly string Red10 = SolidPng(255, 0, 0);
    static readonly string Green10 = SolidPng(0, 255, 0);
    static readonly string Blue10 = SolidPng(0, 0, 255);

    static PipelineHarness Box(string style, float width = 200, float height = 150, float scale = 1) =>
        new(new Div { Id = "box", Style = "position: absolute; left: 0; top: 0; " + style }, width: width, height: height, scale: scale);

    // ------------------------------------------------------------ background-blend-mode

    [Fact]
    public void Blend_mode_blends_image_layer_with_background_color()
    {
        // screen(red, green) = yellow (1, 1, 0)
        using (var bmp = Box("width: 60px; height: 60px; background-color: #ff0000; background-image: linear-gradient(#00ff00, #00ff00); background-blend-mode: screen;").Render())
            Assert.True(Close(Px(bmp, 30, 30), 1, 1, 0), $"screen: {Px(bmp, 30, 30)}");

        // multiply((1, 0.5, 0.5), (0.5, 1, 0.5)) = (0.5, 0.5, 0.25)
        using (var bmp = Box("width: 60px; height: 60px; background-color: rgb(255, 128, 128); background-image: linear-gradient(rgb(128, 255, 128), rgb(128, 255, 128)); background-blend-mode: multiply;").Render())
            Assert.True(Close(Px(bmp, 30, 30), 0.5f, 0.5f, 0.25f), $"multiply: {Px(bmp, 30, 30)}");

        // difference(white, red) = cyan (0, 1, 1)
        using (var bmp = Box("width: 60px; height: 60px; background-color: #ffffff; background-image: linear-gradient(#ff0000, #ff0000); background-blend-mode: difference;").Render())
            Assert.True(Close(Px(bmp, 30, 30), 0, 1, 1), $"difference: {Px(bmp, 30, 30)}");
    }

    [Fact]
    public void Blend_mode_is_isolated_from_parent_canvas()
    {
        // 父元素是亮绿；子元素背景色透明、背景图是红色、混合模式 multiply / difference。
        // 按规范背景混合必须在元素自己的背景隔离组内进行，不能与父元素的绿色混合，所以子元素仍为纯红。
        var h = new PipelineHarness(new Div
        {
            Style = "width: 120px; height: 120px; background-color: #00ff00; padding: 20px;",
            Children =
            {
                new Div
                {
                    Id = "mul",
                    Style = "width: 80px; height: 35px; background-image: linear-gradient(#ff0000, #ff0000); background-blend-mode: multiply;",
                },
                new Div
                {
                    Id = "diff",
                    Style = "width: 80px; height: 35px; margin-top: 10px; background-image: linear-gradient(#ff0000, #ff0000); background-blend-mode: difference;",
                },
            },
        }, width: 140, height: 140);

        using var bmp = h.Render();
        Assert.True(Close(Px(bmp, 5, 5), 0, 1, 0), $"parent: {Px(bmp, 5, 5)}");
        Assert.True(Close(Px(bmp, 50, 35), 1, 0, 0), $"isolated multiply: {Px(bmp, 50, 35)}");
        Assert.True(Close(Px(bmp, 50, 80), 1, 0, 0), $"isolated difference: {Px(bmp, 50, 80)}");
    }

    [Fact]
    public void Multi_layer_blend_modes_apply_bottom_to_top_and_repeat_list()
    {
        // 3 个图层 + background-color，background-blend-mode 只有 2 项（difference, screen）：
        // index 2 (最底图像层，蓝色) → mode[2 % 2 = 0] = difference，与红色背景色混合：difference(red, blue) = magenta (1, 0, 1)
        // index 1 (中间层，绿色) → mode[1 % 2 = 1] = screen，与品红混合：screen(magenta, green) = white (1, 1, 1)
        // index 0 (顶层，蓝色位图 10x10 居中) → mode[0 % 2 = 0] = difference，与白色混合：difference(white, blue) = yellow (1, 1, 0)
        var h = Box($"width: 60px; height: 60px; background-color: #ff0000; "
                    + $"background-image: url(\"{Blue10}\"), linear-gradient(#00ff00, #00ff00), linear-gradient(#0000ff, #0000ff); "
                    + "background-repeat: no-repeat, no-repeat, no-repeat; "
                    + "background-position: 25px 25px, 0 0, 0 0; "
                    + "background-blend-mode: difference, screen;");
        using var bmp = h.Render();
        Assert.True(Close(Px(bmp, 10, 10), 1, 1, 1), $"outer two layers: {Px(bmp, 10, 10)}");
        Assert.True(Close(Px(bmp, 30, 30), 1, 1, 0), $"top layer over white: {Px(bmp, 30, 30)}");
    }

    [Fact]
    public void Normal_blend_mode_uses_zero_overhead_fast_path_without_push_layer()
    {
        var normal = Box("width: 60px; height: 60px; background-color: #ff0000; background-image: linear-gradient(#00ff00, #0000ff);");
        normal.Frame();
        Assert.DoesNotContain(DrawOp.PushLayer, FrameWalker.Ops(normal.Pipeline.Frame));

        var blended = Box("width: 60px; height: 60px; background-color: #ff0000; background-image: linear-gradient(#00ff00, #0000ff); background-blend-mode: multiply;");
        blended.Frame();
        Assert.Contains(DrawOp.PushLayer, FrameWalker.Ops(blended.Pipeline.Frame));
    }

    [Fact]
    public void Root_canvas_background_blends_with_root_background_color()
    {
        var h = new PipelineHarness(
            new Div(),
            css: ":root { width: 80px; height: 80px; background-color: #ff0000; background-image: linear-gradient(#00ff00, #00ff00); background-blend-mode: screen; }",
            width: 120, height: 120);
        using var bmp = h.Render();
        Assert.True(Close(Px(bmp, 20, 20), 1, 1, 0), $"root inside box: {Px(bmp, 20, 20)}");
        Assert.True(Close(Px(bmp, 100, 100), 1, 1, 0), $"root canvas propagation: {Px(bmp, 100, 100)}");
    }

    [Fact]
    public void Background_blend_mode_combines_with_background_clip_text()
    {
        // 背景色为红色（border-box），背景图像为绿色并按 text 裁剪且 screen 混合：
        // 字形之外保持背景色纯红，字形之内为 screen(red, green) = 黄色。
        var h = new PipelineHarness(new Div
        {
            Id = "box",
            Style = "position: absolute; left: 0; top: 0; width: 100px; height: 60px; font-size: 40px; line-height: 40px; "
                    + "color: transparent; background-color: #ff0000; background-image: linear-gradient(#00ff00, #00ff00); "
                    + "background-clip: text; background-blend-mode: screen;",
            Children = { new Text("A") },
        }, width: 120, height: 80);

        // background-clip: text + border-box 混合：单值 text 会同时把背景色也裁进字形（字形外为白、字形内为黄）
        using (var bmp = h.Render())
        {
            Assert.True(Close(Px(bmp, 20, 20), 1, 1, 0), $"glyph blended yellow: {Px(bmp, 20, 20)}");
            Assert.True(Close(Px(bmp, 80, 50), 1, 1, 1), $"outside glyph white: {Px(bmp, 80, 50)}");
        }

        // 双图层：顶层 text + screen，底层 border-box + normal（背景色按最底层 clip = border-box 绘制）
        var h2 = new PipelineHarness(new Div
        {
            Id = "box",
            Style = "position: absolute; left: 0; top: 0; width: 100px; height: 60px; font-size: 40px; line-height: 40px; "
                    + "color: transparent; background-color: #ff0000; "
                    + "background-image: linear-gradient(#00ff00, #00ff00), linear-gradient(transparent, transparent); "
                    + "background-clip: text, border-box; background-blend-mode: screen, normal;",
            Children = { new Text("A") },
        }, width: 120, height: 80);

        using (var bmp = h2.Render())
        {
            Assert.True(Close(Px(bmp, 20, 20), 1, 1, 0), $"glyph blended over border-box red: {Px(bmp, 20, 20)}");
            Assert.True(Close(Px(bmp, 80, 50), 1, 0, 0), $"outside glyph stays border-box red: {Px(bmp, 80, 50)}");
        }
    }

    [Fact]
    public void Dynamic_blend_mode_change_repaints_incrementally()
    {
        var mode = new State<string>("normal");
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Id = "box",
                Style = $"position: absolute; left: 0; top: 0; width: 60px; height: 60px; background-color: #ff0000; background-image: linear-gradient(#00ff00, #00ff00); background-blend-mode: {mode.Value};",
            },
        }, width: 80, height: 80);

        using (var bmp = h.Render())
            Assert.True(Close(Px(bmp, 30, 30), 0, 1, 0), $"normal: {Px(bmp, 30, 30)}");

        mode.Value = "screen";
        h.Frame();
        using (var bmp = h.Render())
            Assert.True(Close(Px(bmp, 30, 30), 1, 1, 0), $"screen: {Px(bmp, 30, 30)}");

        mode.Value = "multiply";
        h.Frame();
        using (var bmp = h.Render())
            Assert.True(Close(Px(bmp, 30, 30), 0, 0, 0), $"multiply: {Px(bmp, 30, 30)}");
    }

    // ------------------------------------------------------------ background-attachment

    [Fact]
    public void Local_attachment_scrolls_with_content_and_clips_to_padding_box()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "position: absolute; left: 0; top: 0; box-sizing: content-box; width: 100px; height: 100px; border: 10px solid transparent; overflow: auto; scrollbar-width: none; "
                    + "background-image: linear-gradient(#ff0000, #ff0000); background-size: 40px 40px; background-position: 0 0; background-repeat: no-repeat; background-attachment: local;",
            Children = { new Div { Style = "width: 100px; height: 300px;" } },
        }, width: 140, height: 140);

        // 未滚动：padding-box 在 [10, 110)，红色块在 [10, 50)
        using (var bmp = h.Render())
        {
            Assert.True(Close(Px(bmp, 25, 5), 1, 1, 1), $"top border clipped: {Px(bmp, 25, 5)}");
            Assert.True(Close(Px(bmp, 25, 25), 1, 0, 0), $"inside local tile: {Px(bmp, 25, 25)}");
            Assert.True(Close(Px(bmp, 25, 45), 1, 0, 0), $"bottom of local tile: {Px(bmp, 25, 45)}");
            Assert.True(Close(Px(bmp, 25, 60), 1, 1, 1), $"below local tile: {Px(bmp, 25, 60)}");
        }

        // 向下滚动 25px：定位原点随内容上移 25px，红色块移到 [-15, 25)，裁剪到 padding-box [10, 25)
        h.El("scroller").ScrollController.JumpTo(0, 25);
        h.Frame();
        using (var bmp = h.Render())
        {
            Assert.True(Close(Px(bmp, 25, 5), 1, 1, 1), $"top border stays clipped after scroll: {Px(bmp, 25, 5)}");
            Assert.True(Close(Px(bmp, 25, 18), 1, 0, 0), $"remaining visible local tile: {Px(bmp, 25, 18)}");
            Assert.True(Close(Px(bmp, 25, 35), 1, 1, 1), $"old position now empty: {Px(bmp, 25, 35)}");
        }
    }

    [Fact]
    public void Scroll_attachment_stays_anchored_to_element_when_container_scrolls()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "position: absolute; left: 0; top: 0; width: 100px; height: 100px; overflow: auto; scrollbar-width: none; "
                    + "background-image: linear-gradient(#ff0000, #ff0000); background-size: 40px 40px; background-position: 0 0; background-repeat: no-repeat; background-attachment: scroll;",
            Children = { new Div { Style = "width: 100px; height: 300px;" } },
        }, width: 120, height: 120);

        h.El("scroller").ScrollController.JumpTo(0, 30);
        h.Frame();
        using var bmp = h.Render();
        Assert.True(Close(Px(bmp, 20, 20), 1, 0, 0), $"scroll attachment stays put: {Px(bmp, 20, 20)}");
        Assert.True(Close(Px(bmp, 20, 35), 1, 0, 0), $"scroll attachment stays put: {Px(bmp, 20, 35)}");
    }

    [Fact]
    public void Local_attachment_horizontal_scroll_shifts_x_origin()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "position: absolute; left: 0; top: 0; width: 100px; height: 60px; overflow: auto; scrollbar-width: none; "
                    + "background-image: linear-gradient(#0000ff, #0000ff); background-size: 40px 40px; background-position: 20px 0; background-repeat: no-repeat; background-attachment: local;",
            Children = { new Div { Style = "width: 300px; height: 40px;" } },
        }, width: 120, height: 80);

        using (var bmp = h.Render())
        {
            Assert.True(Close(Px(bmp, 10, 20), 1, 1, 1));
            Assert.True(Close(Px(bmp, 35, 20), 0, 0, 1));
            Assert.True(Close(Px(bmp, 55, 20), 0, 0, 1));
        }

        h.El("scroller").ScrollController.JumpTo(20, 0);
        h.Frame();
        using (var bmp = h.Render())
        {
            Assert.True(Close(Px(bmp, 10, 20), 0, 0, 1), $"shifted left to [0, 40): {Px(bmp, 10, 20)}");
            Assert.True(Close(Px(bmp, 50, 20), 1, 1, 1), $"old right area now empty: {Px(bmp, 50, 20)}");
        }
    }

    [Fact]
    public void Fixed_attachment_stays_anchored_to_viewport_on_scroll_and_resizes_with_viewport()
    {
        // 中间多包一层 wrapper，验证 CacheFixedBackground 沿父录制单元传播，滚动时不会平移复用过期缓存
        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "position: absolute; left: 0; top: 0; width: 200px; height: 150px; overflow: auto; scrollbar-width: none;",
            Children =
            {
                new Div
                {
                    Id = "wrapper",
                    Style = "padding-top: 20px;",
                    Children =
                    {
                        new Div
                        {
                            Id = "fixedBox",
                            Style = "width: 200px; height: 300px; background-color: #0000ff; "
                                    + "background-image: linear-gradient(#ff0000, #ff0000); background-size: 40px 40px; "
                                    + "background-position: 30px 60px; background-repeat: no-repeat; background-attachment: fixed;",
                        },
                    },
                },
            },
        }, width: 200, height: 150);

        // 未滚动：fixedBox 覆盖 y = [20, 150)，fixed 红色块位于视口 [30..70, 60..100)
        using (var bmp = h.Render())
        {
            Assert.True(Close(Px(bmp, 50, 35), 0, 0, 1));
            Assert.True(Close(Px(bmp, 50, 80), 1, 0, 0));
            Assert.True(Close(Px(bmp, 50, 115), 0, 0, 1));
        }

        // 向下滚动 50px：fixedBox 上移到 y = [-30, 270)，fixed 红色块必须仍固定在视口 [30..70, 60..100)
        h.El("scroller").ScrollController.JumpTo(0, 50);
        h.Frame();
        using (var bmp = h.Render())
        {
            Assert.True(Close(Px(bmp, 50, 30), 0, 0, 1), $"must not shift upward: {Px(bmp, 50, 30)}");
            Assert.True(Close(Px(bmp, 50, 80), 1, 0, 0), $"must stay fixed at viewport (50, 80): {Px(bmp, 50, 80)}");
            Assert.True(Close(Px(bmp, 50, 115), 0, 0, 1));
        }

        // 视口尺寸变化时使用百分比定位的 fixed 背景也要重绘（不复用旧视口尺寸下的缓存）
        var hResize = new PipelineHarness(new Div
        {
            Id = "box",
            Style = "position: absolute; left: 0; top: 0; width: 180px; height: 120px; background-color: #0000ff; "
                    + "background-image: linear-gradient(#ff0000, #ff0000); background-size: 20px 20px; "
                    + "background-position: 50% 50%; background-repeat: no-repeat; background-attachment: fixed;",
        }, width: 100, height: 100);

        // 视口 100x100 → 50% 50% 居中在 [40..60, 40..60)
        using (var bmp = hResize.Render())
        {
            Assert.True(Close(Px(bmp, 50, 50), 1, 0, 0));
            Assert.True(Close(Px(bmp, 90, 50), 0, 0, 1));
        }

        // 视口扩大到 200x100 → 50% 50% 居中在 [90..110, 40..60)（元素自身边框盒未变，但缓存必须随视口失效重录）
        hResize.Pipeline.SetViewport(new Size(200, 100), 1);
        hResize.Frame();
        using (var bmp = hResize.Render())
        {
            Assert.True(Close(Px(bmp, 50, 50), 0, 0, 1), $"old center should now be blue: {Px(bmp, 50, 50)}");
            Assert.True(Close(Px(bmp, 100, 50), 1, 0, 0), $"new viewport center should be red: {Px(bmp, 100, 50)}");
        }
    }

    [Fact]
    public void Multi_layer_attachments_repeat_indices_correctly()
    {
        // 3 个图层，background-attachment 只有 2 项（local, scroll）：
        // index 0 (红，x=10) → local（随滚动上移）
        // index 1 (绿，x=40) → scroll（固定在容器内）
        // index 2 (蓝，x=70) → local（重复取 index 0，随滚动上移）
        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "position: absolute; left: 0; top: 0; width: 120px; height: 100px; overflow: auto; scrollbar-width: none; "
                    + $"background-image: url(\"{Red10}\"), url(\"{Green10}\"), url(\"{Blue10}\"); "
                    + "background-size: 20px 20px; "
                    + "background-position: 10px 40px, 40px 40px, 70px 40px; "
                    + "background-repeat: no-repeat; "
                    + "background-attachment: local, scroll;",
            Children = { new Div { Style = "width: 120px; height: 240px;" } },
        }, width: 140, height: 120);

        h.El("scroller").ScrollController.JumpTo(0, 30);
        h.Frame();
        using var bmp = h.Render();
        // layer 0 (local): y = 40 - 30 = 10..30
        Assert.True(Close(Px(bmp, 20, 20), 1, 0, 0), $"layer 0 local moved to y=20: {Px(bmp, 20, 20)}");
        Assert.True(Close(Px(bmp, 20, 50), 1, 1, 1), $"layer 0 local left y=50: {Px(bmp, 20, 50)}");
        // layer 1 (scroll): stays at y = 40..60
        Assert.True(Close(Px(bmp, 50, 20), 1, 1, 1), $"layer 1 scroll not at y=20: {Px(bmp, 50, 20)}");
        Assert.True(Close(Px(bmp, 50, 50), 0, 1, 0), $"layer 1 scroll stayed at y=50: {Px(bmp, 50, 50)}");
        // layer 2 (local via GetRepeated): y = 40 - 30 = 10..30
        Assert.True(Close(Px(bmp, 80, 20), 0, 0, 1), $"layer 2 local moved to y=20: {Px(bmp, 80, 20)}");
        Assert.True(Close(Px(bmp, 80, 50), 1, 1, 1), $"layer 2 local left y=50: {Px(bmp, 80, 50)}");
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void Incremental_scrolling_with_local_fixed_and_blend_matches_full_render(double scale)
    {
        // 同时测试：
        // 1) 滚动容器自身无背景图（原本允许 ScrollShiftOptimization 搬移像素），但其子项有 background-attachment: fixed，
        //    必须禁用像素搬移并在每步滚动后与整帧重绘逐字节一致；
        // 2) 另一滚动容器自身有 local + scroll 多层混合背景，滚动后与整帧重绘逐字节一致。
        string css = $$"""
            * { box-sizing: border-box; }
            .root { display: flex; flex-direction: row; width: 100%; height: 100%; background: #ffffff; }
            .s-fixed { width: 120px; height: 150px; overflow: auto; scrollbar-width: none; background: #ffffff; }
            .fixed-child {
                width: 120px; height: 420px;
                background-color: #224488;
                background-image: linear-gradient(45deg, #ff4444 25%, transparent 25%), url("{{Green10}}");
                background-size: 30px 30px, 20px 20px;
                background-position: 10px 20px, 40px 50px;
                background-repeat: repeat, no-repeat;
                background-attachment: fixed, scroll;
                background-blend-mode: screen, multiply;
            }
            .s-local {
                width: 120px; height: 150px; overflow: auto; scrollbar-width: none;
                border: 6px solid #333333;
                background-color: #ffeeaa;
                background-image: linear-gradient(180deg, #ff0000 50%, #0000ff 50%), url("{{Red10}}");
                background-size: 40px 40px, 16px 16px;
                background-position: 5px 10px, 30px 20px;
                background-repeat: repeat, no-repeat;
                background-attachment: local, scroll;
                background-blend-mode: multiply, difference;
            }
            .spacer { width: 100px; height: 450px; }
            """;

        var inc = Make();
        var full = Make();
        full.Host.Pipeline.IncrementalPaint = false;
        full.Host.PartialRaster = false;

        int[] offsets = [13, 37, 81, 140, 62, 0, 95];
        for (int step = 0; step < offsets.Length; step++)
        {
            inc.Host.Root.RootElement.ById("sf").ScrollController.JumpTo(0, offsets[step]);
            full.Host.Root.RootElement.ById("sf").ScrollController.JumpTo(0, offsets[step]);
            inc.Host.Root.RootElement.ById("sl").ScrollController.JumpTo(0, offsets[step]);
            full.Host.Root.RootElement.ById("sl").ScrollController.JumpTo(0, offsets[step]);
            Step(inc.Host, inc.Clock);
            Step(full.Host, full.Clock);
            Assert.Null(inc.Host.Pipeline.LastScrollShift);
            Assert.True(Pixels(inc.Window).AsSpan().SequenceEqual(Pixels(full.Window)),
                $"scale {scale} step {step} (offset={offsets[step]}): incremental pixels differ from full render");
        }

        (UIHost Host, HeadlessWindow Window, ManualUIClock Clock) Make() => Create(new Lambda
        {
            Render = () => new Div
            {
                Class = "root",
                Children =
                {
                    new Div { Id = "sf", Class = "s-fixed", Children = { new Div { Class = "fixed-child" } } },
                    new Div { Id = "sl", Class = "s-local", Children = { new Div { Class = "spacer" } } },
                },
            },
        }, w: 240, h: 150, scale: scale, css: css, smooth: false);
    }

    [Fact]
    public void Layer_tree_renders_identically_with_background_blend_and_attachments()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "position: absolute; left: 0; top: 0; width: 160px; height: 120px; overflow: auto; scrollbar-width: none; "
                    + "background-color: #ff8888; background-image: linear-gradient(#88ff88, #8888ff); background-size: 60px 60px; "
                    + "background-attachment: local; background-blend-mode: multiply;",
            Children =
            {
                new Div
                {
                    Style = "width: 100px; height: 240px; margin: 15px; background-color: #224488; "
                            + "background-image: linear-gradient(#ff0000, #00ff00); background-size: 50px 50px; "
                            + "background-attachment: fixed; background-blend-mode: screen;",
                },
            },
        }, width: 180, height: 140);

        h.El("scroller").ScrollController.JumpTo(0, 35);
        h.Frame();

        var backend = new SoftwareRenderBackend();
        var px = PixelSize.FromSize(h.Pipeline.Viewport, h.Pipeline.Scale);
        using var frameTarget = (BitmapRenderTarget)backend.CreateOffscreenTarget(px, h.Pipeline.Scale);
        frameTarget.Render(h.Pipeline.Frame, new RenderOptions(Color.White));

        Assert.NotNull(h.Pipeline.SceneFrame);
        var flattened = SceneFlattener.Flatten(h.Pipeline.SceneFrame!.Root);
        using var layerTarget = (BitmapRenderTarget)backend.CreateOffscreenTarget(px, h.Pipeline.Scale);
        layerTarget.Render(flattened, new RenderOptions(Color.White));

        Assert.True(frameTarget.Bitmap.ToRgbaUnpremultiplied().SequenceEqual(layerTarget.Bitmap.ToRgbaUnpremultiplied()));
    }
}
