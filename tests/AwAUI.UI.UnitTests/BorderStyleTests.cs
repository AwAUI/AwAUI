using System.Reflection;
using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// double / groove / ridge / inset / outset 边框与轮廓（BoxPainter.BorderStyles.cs）：配色按 Chromium 的明暗变体，
/// 几何按设备像素取整的色带；分边不同样式时沿对角线相接；直角盒上分边的 dashed / dotted 逐边描边。
/// </summary>
public class BorderStyleTests
{
    static Color C(string hex) => Color.Parse(hex);

    /// <summary>页面（根元素）红色、盒子白色背景：色带之间的空隙露出白色（背景铺到边框盒），边框之外是红色。</summary>
    static readonly Color Page = C("#ff0000");
    static readonly Color Bg = C("#ffffff");

    const string Box = "width:40px;height:30px;margin:10px;background:#ffffff;";

    static (PipelineHarness H, Bitmap Px, Rect Box) Render(string style, float scale = 1, float width = 80, float height = 70)
    {
        var h = new PipelineHarness(new Div { Id = "box", Style = style }, "root { background-color: #ff0000; }", width: width, height: height, scale: scale);
        h.Frame();
        return (h, h.Render(Page), h.El("box").BoundingRect);
    }

    /// <summary>逻辑坐标 (x, y)（相对盒子左上角）所在的设备像素。</summary>
    static Color At(Bitmap px, Rect box, float x, float y, float scale = 1) =>
        px.GetPixel((int)MathF.Floor((box.X + x) * scale), (int)MathF.Floor((box.Y + y) * scale));

    static void Is(Color expected, Color actual, string where, float tolerance = 0.02f)
    {
        bool ok = Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance
                  && Math.Abs(expected.B - actual.B) <= tolerance && Math.Abs(expected.A - actual.A) <= tolerance;
        Assert.True(ok, $"{where}: expected {expected}, actual {actual}");
    }

    // ------------------------------------------------------------ 配色

    [Theory]
    [InlineData("#ffffff", true, "#ababab")]   // Chromium kDarkenedWhite
    [InlineData("#ffffff", false, "#ffffff")]  // 已足够亮：不变
    [InlineData("#000000", false, "#545454")]  // Chromium kLightenedBlack
    [InlineData("#000000", true, "#000000")]   // 已足够暗：不变
    [InlineData("#202020", true, "#202020")]   // 阈值上（不超过 #202020 的距离）不变
    [InlineData("#212121", true, "#000000")]   // 超过阈值：v − 0.33 < 0，截到黑色
    [InlineData("#808080", true, "#2c2c2c")]
    [InlineData("#808080", false, "#d4d4d4")]
    [InlineData("#ff0000", true, "#ab0000")]
    [InlineData("#ff0000", false, "#ff0000")]  // 最大分量已为 1：变亮后不变
    [InlineData("#336699", true, "#172e45")]
    [InlineData("#336699", false, "#4f9eee")]
    public void Shade_variants_follow_chromium(string input, bool darken, string expected)
    {
        var actual = BoxPainter.ShadeBorderColor(C(input), darken);
        Is(C(expected), actual, $"{input} {(darken ? "dark" : "light")}", tolerance: 0.5f / 255);
    }

    [Fact]
    public void Shade_variants_keep_alpha()
    {
        var c = BoxPainter.ShadeBorderColor(C("#80808080"), darken: true);
        Assert.Equal(0x80 / 255f, c.A, 3);
        Is(C("#2c2c2c80"), c, "alpha", tolerance: 0.5f / 255);
    }

    // ------------------------------------------------------------ double

    [Fact]
    public void Double_paints_two_lines_with_a_gap()
    {
        var (_, px, box) = Render(Box + "border:6px double #000000;");
        var black = C("#000000");
        // 6px：外线 [0, 2)、空隙 [2, 4)、内线 [4, 6)
        foreach (var (y, expect) in new[] { (0.5f, black), (1.5f, black), (2.5f, Bg), (3.5f, Bg), (4.5f, black), (5.5f, black), (6.5f, Bg) })
        {
            Is(expect, At(px, box, 20, y), $"top y={y}");
            Is(expect, At(px, box, 20, box.Height - y), $"bottom y={y}");
            Is(expect, At(px, box, y, 15), $"left x={y}");
            Is(expect, At(px, box, box.Width - y, 15), $"right x={y}");
        }
        // 角：两条线在角上闭合成 L 形，角方块中间是空隙
        Is(black, At(px, box, 0.5f, 0.5f), "outer corner");
        Is(Bg, At(px, box, 3, 3), "corner gap");
        Is(black, At(px, box, 5, 5), "inner corner");
        Is(Page, At(px, box, -0.5f, 0.5f), "outside");
    }

    [Theory]
    [InlineData(3, new[] { 1, 0, 1 })]             // 外 1、空 1、内 1
    [InlineData(4, new[] { 1, 0, 0, 1 })]          // ⌊5/3⌋ = 1，⌊9/3⌋ = 3
    [InlineData(5, new[] { 1, 1, 0, 1, 1 })]       // ⌊6/3⌋ = 2，⌊11/3⌋ = 3
    [InlineData(9, new[] { 1, 1, 1, 0, 0, 0, 1, 1, 1 })]
    public void Double_stripes_snap_to_device_pixels(int width, int[] pattern)
    {
        var (_, px, box) = Render(Box + $"border:{width}px double #000000;");
        for (int y = 0; y < pattern.Length; y++)
            Is(pattern[y] == 1 ? C("#000000") : Bg, At(px, box, 20, y + 0.5f), $"{width}px row {y}", tolerance: 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Double_narrower_than_three_device_pixels_is_solid(int width)
    {
        var (_, px, box) = Render(Box + $"border:{width}px double #0000ff;");
        for (int y = 0; y < width; y++)
        {
            Is(C("#0000ff"), At(px, box, 20, y + 0.5f), $"top row {y}", tolerance: 0);
            Is(C("#0000ff"), At(px, box, y + 0.5f, 15), $"left column {y}", tolerance: 0);
        }
        Is(Bg, At(px, box, 20, width + 0.5f), "padding");
    }

    [Fact]
    public void Double_width_counts_device_pixels()
    {
        // 2x 下 2px = 4 个设备像素：外线 1、空隙 2、内线 1（浏览器在缩放后的宽度上判断）
        var (_, px, box) = Render(Box + "border:2px double #000000;", scale: 2);
        int x = (int)((box.X + 20) * 2), y0 = (int)(box.Y * 2);
        Is(C("#000000"), px.GetPixel(x, y0), "row 0", tolerance: 0);
        Is(Bg, px.GetPixel(x, y0 + 1), "row 1", tolerance: 0);
        Is(Bg, px.GetPixel(x, y0 + 2), "row 2", tolerance: 0);
        Is(C("#000000"), px.GetPixel(x, y0 + 3), "row 3", tolerance: 0);
    }

    [Fact]
    public void Rounded_double_follows_the_corner_arcs()
    {
        var (_, px, box) = Render(Box + "border:6px double #000000;border-radius:12px;", scale: 2);
        // 沿左上角 45° 对角线，距弧心 (12, 12) 的距离 d：外线 d ∈ (10, 12)、空隙 (8, 10)、内线 (6, 8)、内部 < 6
        Color AtDistance(float d) => At(px, box, 12 - d / MathF.Sqrt(2), 12 - d / MathF.Sqrt(2), 2);
        Is(C("#000000"), AtDistance(11), "outer line", tolerance: 0.1f);
        Is(Bg, AtDistance(9), "gap", tolerance: 0.1f);
        Is(C("#000000"), AtDistance(7), "inner line", tolerance: 0.1f);
        Is(Bg, AtDistance(5), "padding", tolerance: 0.1f);
        Is(Page, AtDistance(13.5f), "outside the arc", tolerance: 0.1f);
    }

    // ------------------------------------------------------------ groove / ridge / inset / outset

    [Theory]
    [InlineData("groove", "#2c2c2c", "#d4d4d4")]
    [InlineData("ridge", "#d4d4d4", "#2c2c2c")]
    public void Groove_and_ridge_split_each_side_into_two_halves(string style, string topOuter, string topInner)
    {
        var (_, px, box) = Render(Box + $"border:4px {style} #808080;");
        Color outer = C(topOuter), inner = C(topInner);
        // 上、左：外半 topOuter、内半 topInner；下、右：颜色互换（groove 的外半按 inset 着色，内半按 outset）
        Is(outer, At(px, box, 20, 0.5f), "top outer", 0);
        Is(outer, At(px, box, 20, 1.5f), "top outer", 0);
        Is(inner, At(px, box, 20, 2.5f), "top inner", 0);
        Is(inner, At(px, box, 20, 3.5f), "top inner", 0);
        Is(outer, At(px, box, 0.5f, 15), "left outer", 0);
        Is(inner, At(px, box, 3.5f, 15), "left inner", 0);
        Is(inner, At(px, box, 20, box.Height - 0.5f), "bottom outer", 0);
        Is(outer, At(px, box, 20, box.Height - 3.5f), "bottom inner", 0);
        Is(inner, At(px, box, box.Width - 0.5f, 15), "right outer", 0);
        Is(outer, At(px, box, box.Width - 3.5f, 15), "right inner", 0);
    }

    [Fact]
    public void Groove_of_one_device_pixel_paints_only_the_inner_half()
    {
        // ⌊1/2⌋ = 0：只有内半（按 outset 着色：上边亮）
        var (_, px, box) = Render(Box + "border:1px groove #808080;");
        Is(C("#d4d4d4"), At(px, box, 20, 0.5f), "top", 0);
        Is(C("#2c2c2c"), At(px, box, 20, box.Height - 0.5f), "bottom", 0);
    }

    [Theory]
    [InlineData("inset", "#2c2c2c", "#d4d4d4")]
    [InlineData("outset", "#d4d4d4", "#2c2c2c")]
    public void Inset_and_outset_shade_top_left_against_bottom_right(string style, string topLeft, string bottomRight)
    {
        var (_, px, box) = Render(Box + $"border:4px {style} #808080;");
        Color tl = C(topLeft), br = C(bottomRight);
        Is(tl, At(px, box, 20, 1.5f), "top", 0);
        Is(tl, At(px, box, 1.5f, 15), "left", 0);
        Is(br, At(px, box, 20, box.Height - 1.5f), "bottom", 0);
        Is(br, At(px, box, box.Width - 1.5f, 15), "right", 0);
        // 右上角：对角线上方属于上边，下方属于右边
        Is(tl, At(px, box, box.Width - 3.5f, 0.5f), "top-right corner, top side", 0);
        Is(br, At(px, box, box.Width - 0.5f, 3.5f), "top-right corner, right side", 0);
        // 左下角
        Is(tl, At(px, box, 0.5f, box.Height - 3.5f), "bottom-left corner, left side", 0);
        Is(br, At(px, box, 3.5f, box.Height - 0.5f), "bottom-left corner, bottom side", 0);
    }

    [Fact]
    public void Rounded_inset_keeps_the_corner_arcs_covered()
    {
        // 圆角时按经过弧心的对角线分角（与 solid 多色边框相同），四个角都画到
        var (_, px, box) = Render(Box + "border:4px inset #808080;border-radius:10px;", scale: 2);
        Color AtCorner(bool left, bool top)
        {
            float d = (10 - 2) / MathF.Sqrt(2);
            float x = left ? 10 - d : box.Width - 10 + d, y = top ? 10 - d : box.Height - 10 + d;
            return At(px, box, x, y, 2);
        }
        Is(C("#2c2c2c"), AtCorner(true, true), "top-left", 0.03f);
        Is(C("#d4d4d4"), AtCorner(false, false), "bottom-right", 0.03f);
        // 右上与左下角跨两色：沿对角线两侧各一种颜色，像素是二者之一或其混合，但不能露出页面红色
        foreach (var (l, t) in new[] { (false, true), (true, false) })
        {
            var c = AtCorner(l, t);
            Assert.True(Math.Abs(c.R - c.G) < 0.03f && Math.Abs(c.G - c.B) < 0.03f, $"corner ({l}, {t}) shows the page: {c}");
        }
    }

    [Fact]
    public void Translucent_colors_keep_their_alpha()
    {
        var (_, px, box) = Render(Box + "border:4px outset rgba(0, 0, 255, 0.5);");
        // 上边变亮：#0000ff 的 v = 1，加 0.33 后仍为 1 → 不变；下边变暗为 #0000ab。各以 50% 叠在白色背景上。
        Is(new Color(0.5f, 0.5f, 1f), At(px, box, 20, 1.5f), "top");
        Is(new Color(0.5f, 0.5f, (0xab / 255f + 1) / 2), At(px, box, 20, box.Height - 1.5f), "bottom");
    }

    // ------------------------------------------------------------ 分边不同样式

    [Fact]
    public void Mixed_styles_meet_on_the_corner_diagonal()
    {
        var (_, px, box) = Render(Box + "border:6px solid #0000ff;border-top:6px double #00aa00;");
        var green = C("#00aa00");
        var blue = C("#0000ff");
        // 上边：双线（空隙露出白色背景），左边：实线；左上角沿对角线分开
        Is(green, At(px, box, 20, 1), "top outer");
        Is(Bg, At(px, box, 20, 3), "top gap");
        Is(green, At(px, box, 20, 5), "top inner");
        Is(green, At(px, box, 3.5f, 1), "corner above the diagonal, outer line");
        Is(Bg, At(px, box, 4.5f, 3), "corner above the diagonal, gap");
        Is(blue, At(px, box, 1, 3.5f), "corner below the diagonal");
        Is(blue, At(px, box, 1, 15), "left");
        Is(blue, At(px, box, 20, box.Height - 3), "bottom");
    }

    [Fact]
    public void Mixed_widths_and_colors_with_rounded_corners()
    {
        // 各边不同宽度、颜色、样式与圆角同时出现：四角不露出页面
        var (_, px, box) = Render(Box + "border-style:double groove ridge inset;border-width:9px 6px 4px 3px;"
            + "border-color:#000 #808080 #3366cc #808080;border-radius:12px;", scale: 2);
        foreach (var (x, y) in new[] { (4f, 4f), (box.Width - 4, 4f), (box.Width - 4, box.Height - 4), (4f, box.Height - 4) })
        {
            var c = At(px, box, x, y, 2);
            Assert.False(c.R > 0.9f && c.G < 0.1f && c.B < 0.1f, $"corner ({x}, {y}) shows the page: {c}");
        }
    }

    [Fact]
    public void Per_side_dashed_on_a_square_box_has_dashes_at_both_ends()
    {
        // 只有上边是虚线（其余为 none）：40px 长、2px 宽 → 段长 6、4 段、间隔 (40 − 24) / 3
        var (_, px, box) = Render(Box + "border-top:2px dashed #0000ff;");
        var blue = C("#0000ff");
        Is(blue, At(px, box, 0.5f, 1), "first dash");
        Is(blue, At(px, box, 5.5f, 1), "first dash end");
        Is(Bg, At(px, box, 8.5f, 1), "first gap");
        Is(blue, At(px, box, 12, 1), "second dash");
        Is(blue, At(px, box, 39.5f, 1), "last dash");
        Is(Bg, At(px, box, 20, 2.5f), "below the border");
    }

    [Fact]
    public void Per_side_colors_keep_dashed_instead_of_falling_back_to_solid()
    {
        var (_, px, box) = Render(Box + "border:2px dashed #0000ff;border-left-color:#00aa00;");
        // 上边：第一段在左上角，与左边沿对角线相接；中间有间隔
        Is(C("#0000ff"), At(px, box, 3, 1), "top first dash");
        int gaps = 0;
        for (int x = 2; x < 38; x++) if (At(px, box, x + 0.5f, 1).R > 0.9f) gaps++;
        Assert.True(gaps >= 6, $"top border has no gaps ({gaps})");
        Is(C("#00aa00"), At(px, box, 1, 15), "left dash or gap");
    }

    [Fact]
    public void Per_side_dotted_paints_round_dots()
    {
        var (_, px, box) = Render(Box + "border:4px dotted #0000ff;border-bottom-color:#00aa00;", scale: 2);
        // 圆点中心在角方块中心 (2, 2)，上边与左边沿对角线各画半个；取对角线上方、点内的像素
        Is(C("#0000ff"), At(px, box, 2.5f, 1.5f, 2), "corner dot, top half", 0.1f);
        Is(C("#0000ff"), At(px, box, 1.5f, 2.5f, 2), "corner dot, left half", 0.1f);
        int bg = 0;
        for (float x = 4; x < 36; x += 0.5f) if (At(px, box, x, 2, 2).R > 0.9f) bg++;
        Assert.True(bg > 10, "dots are separated by gaps");
        Is(C("#00aa00"), At(px, box, 20, box.Height - 2, 2), "bottom", 0.6f);
    }

    // ------------------------------------------------------------ outline

    [Fact]
    public void Outline_double_paints_two_lines_outside_the_border_box()
    {
        var (_, px, box) = Render(Box + "outline:6px double #000000;");
        var black = C("#000000");
        // 轮廓外缘在盒外 6px：外线 [−6, −4)、空隙 [−4, −2) 露出页面、内线 [−2, 0)
        Is(black, At(px, box, 20, -5.5f), "outer line");
        Is(Page, At(px, box, 20, -3.5f), "gap");
        Is(black, At(px, box, 20, -0.5f), "inner line");
        Is(Bg, At(px, box, 20, 0.5f), "box");
        Is(black, At(px, box, -5.5f, 15), "left outer line");
        Is(Page, At(px, box, -3.5f, 15), "left gap");
    }

    [Theory]
    [InlineData("inset", "#2c2c2c", "#d4d4d4")]
    [InlineData("outset", "#d4d4d4", "#2c2c2c")]
    [InlineData("groove", "#2c2c2c", "#d4d4d4")]
    [InlineData("ridge", "#d4d4d4", "#2c2c2c")]
    public void Outline_styles_shade_like_borders(string style, string topOuter, string bottomOuter)
    {
        var (_, px, box) = Render(Box + $"outline:4px {style} #808080;outline-offset:2px;");
        // 偏移 2px：轮廓占 [−6, −2)，外半 [−6, −4)
        Is(C(topOuter), At(px, box, 20, -5.5f), "top outer", 0);
        Is(C(bottomOuter), At(px, box, 20, box.Height + 5.5f), "bottom outer", 0);
        Is(Page, At(px, box, 20, -1.5f), "offset gap");
    }

    [Fact]
    public void Rounded_outline_ridge_covers_its_corners()
    {
        var (_, px, box) = Render(Box + "outline:6px ridge #808080;border-radius:8px;", scale: 2);
        // 轮廓外缘半径 8 + 6 = 14；沿右上角对角线取轮廓环中间（距弧心 8 + 3）
        float d = 11 / MathF.Sqrt(2);
        var c = At(px, box, box.Width - 8 + d, 8 - d, 2);
        Assert.True(Math.Abs(c.R - c.G) < 0.03f && Math.Abs(c.G - c.B) < 0.03f, $"outline corner shows the page: {c}");
    }

    // ------------------------------------------------------------ 黄金图与渲染器不变式

    internal const string GalleryCss = """
        root { background-color: #f4f6fa; padding: 8px; }
        .grid { display: flex; flex-wrap: wrap; gap: 10px; width: 400px; }
        .grid > div { width: 56px; height: 40px; background-color: #ffffff; }
        .double { border: 6px double #1f2937; }
        .double3 { border: 3px double #1f2937; }
        .double2 { border: 2px double #1f2937; }
        .groove { border: 8px groove #9ca3af; }
        .ridge { border: 8px ridge #9ca3af; }
        .inset { border: 5px inset #3b82f6; }
        .outset { border: 5px outset #3b82f6; }
        .r { border-radius: 14px; }
        .ell { border-radius: 24px / 14px; }
        .mixed { border-style: double groove ridge inset; border-width: 9px 6px 6px 4px;
                 border-color: #ef4444 #22c55e #3b82f6 #eab308; }
        .mixed2 { border-style: solid double; border-width: 6px; border-color: #0f766e #a21caf; }
        .black { border: 6px outset #000000; }
        .white { border: 6px groove #ffffff; }
        .alpha { border: 6px ridge rgba(220, 38, 38, 0.6); }
        .dash { border: 4px dashed #6366f1; border-top-color: #f97316; }
        .dot { border-style: dotted solid; border-width: 5px 3px; border-color: #0ea5e9; }
        .o-double { outline: 6px double #1f2937; outline-offset: 2px; margin: 8px; }
        .o-groove { outline: 6px groove #9ca3af; border-radius: 10px; margin: 6px; }
        .o-inset { outline: 4px inset #3b82f6; outline-offset: -2px; margin: 4px; }
        """;

    static Node Gallery() => new Div
    {
        Class = "grid", Children =
        [
            new Div { Class = "double" }, new Div { Class = "double3" }, new Div { Class = "double2" }, new Div { Class = "double r" },
            new Div { Class = "double ell" }, new Div { Class = "groove" }, new Div { Class = "groove r" },
            new Div { Class = "ridge" }, new Div { Class = "ridge ell" }, new Div { Class = "inset" }, new Div { Class = "inset r" },
            new Div { Class = "outset" }, new Div { Class = "outset r" }, new Div { Class = "mixed" }, new Div { Class = "mixed r" },
            new Div { Class = "mixed2" }, new Div { Class = "mixed2 r" }, new Div { Class = "black" }, new Div { Class = "white" },
            new Div { Class = "alpha r" }, new Div { Class = "dash" }, new Div { Class = "dot" },
            new Div { Class = "o-double" }, new Div { Class = "o-groove" }, new Div { Class = "o-inset" },
        ],
    };

    [Fact]
    public void Border_style_gallery()
    {
        var h = new PipelineHarness(Gallery(), GalleryCss, width: 420, height: 290, scale: 1);
        using var bmp = h.Render();
        GoldenImage.AssertMatches("ui-border-styles", bmp);
    }

    [Fact]
    public void Border_style_gallery_at_2x()
    {
        var h = new PipelineHarness(Gallery(), GalleryCss, width: 420, height: 290, scale: 2);
        using var bmp = h.Render();
        GoldenImage.AssertMatches("ui-border-styles@2x", bmp);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Partial_raster_matches_full_raster(float scale)
    {
        // UIHost.PartialRaster 的前提：只光栅化损伤矩形时，矩形内的像素与整帧光栅化逐字节相同
        var h = new PipelineHarness(Gallery(), GalleryCss, width: 420, height: 290, scale: scale);
        h.Frame();
        var size = PixelSize.FromSize(h.Pipeline.Viewport, scale);
        using var backend = new SoftwareRenderBackend();
        using var full = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, scale);
        full.Render(h.Pipeline.Frame, new RenderOptions(Color.White));
        var expected = full.Bitmap.ToRgbaUnpremultiplied();
        using var partial = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, scale);
        var rng = new Random(1234 + (int)(scale * 10));
        for (int n = 0; n < 12; n++)
        {
            int x0 = rng.Next(size.Width - 1), y0 = rng.Next(size.Height - 1);
            var damage = new PixelRect(x0, y0, 1 + rng.Next(Math.Min(140, size.Width - x0)), 1 + rng.Next(Math.Min(100, size.Height - y0)));
            partial.Bitmap.Clear(Color.Black);
            partial.Render(h.Pipeline.Frame, new RenderOptions(Color.White, damage));
            var actual = partial.Bitmap.ToRgbaUnpremultiplied();
            for (int y = damage.Y; y < damage.Bottom; y++)
                for (int x = damage.X; x < damage.Right; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int i = (y * size.Width + x) * 4 + c;
                        if (expected[i] != actual[i]) Assert.Fail($"damage {damage}: pixel ({x}, {y}) channel {c} differs: {expected[i]} vs {actual[i]}");
                    }
        }
    }
}

/// <summary>强制 SIMD 档位是进程级开关：不与其他测试并行。</summary>
[CollectionDefinition(nameof(BorderStyleSimdCollection), DisableParallelization = true)]
public class BorderStyleSimdCollection { }

/// <summary>
/// 三档光栅内核（标量 / Vector&lt;T&gt; / Vector128）对边框样式画廊逐字节一致。档位开关是 AwAUI.Render 的内部 API
/// （RenderTests 经 InternalsVisibleTo 使用），这里通过反射设置，不为 UI 测试扩大可见性。
/// </summary>
[Collection(nameof(BorderStyleSimdCollection))]
public class BorderStyleSimdTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    [InlineData(1.37f)]
    public void Gallery_is_identical_across_simd_tiers(float scale)
    {
        var kernels = typeof(SoftwareRenderBackend).Assembly.GetType("AwAUI.Render.Raster.Kernels", throwOnError: true)!;
        var forced = kernels.GetProperty("ForcedTier", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        var tierType = Nullable.GetUnderlyingType(forced.PropertyType)!;
        var h = new PipelineHarness(new Div
        {
            Class = "grid", Children = [new Div { Class = "double r" }, new Div { Class = "mixed r" }, new Div { Class = "alpha r" }, new Div { Class = "dash" }, new Div { Class = "dot" }, new Div { Class = "o-groove" }],
        }, BorderStyleTests.GalleryCss, width: 420, height: 120, scale: scale);
        h.Frame();
        var old = forced.GetValue(null);
        try
        {
            byte[]? scalar = null;
            foreach (var name in new[] { "Scalar", "Vector", "Vector128" })
            {
                forced.SetValue(null, Enum.Parse(tierType, name));
                using var bmp = h.Render();
                var bytes = bmp.ToRgbaUnpremultiplied();
                if (scalar is null) { scalar = bytes; continue; }
                Assert.Equal(scalar.Length, bytes.Length);
                for (int i = 0; i < bytes.Length; i++)
                    if (scalar[i] != bytes[i]) Assert.Fail($"tier {name} @{scale}x: byte {i} differs ({scalar[i]} vs {bytes[i]})");
            }
        }
        finally
        {
            forced.SetValue(null, old);
        }
    }
}
