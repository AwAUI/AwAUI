using AwAUI.Graphics;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// CSS mask（css-masking-1 §7）的绘制级测试：alpha / luminance 图像遮罩、线性 / 径向渐变遮罩、
/// position / size / repeat / origin / clip 几何与多层的 add / subtract / intersect 合成。
/// </summary>
public class MaskTests
{
    static bool IsRed(Color c) => c.R > 0.85f && c.G < 0.25f && c.B < 0.25f && c.A > 0.9f;
    static bool IsWhite(Color c) => c.R > 0.95f && c.G > 0.95f && c.B > 0.95f;
    static bool IsPink(Color c) => c.R > 0.9f && c.G is > 0.25f and < 0.8f && c.B is > 0.25f and < 0.8f;

    static byte[] PngBytes(int w, int h, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var rgba = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4;
            var p = pixel(x, y);
            rgba[i] = p.R;
            rgba[i + 1] = p.G;
            rgba[i + 2] = p.B;
            rgba[i + 3] = p.A;
        }
        using var bmp = Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(w, h));
        return AwAUI.Imaging.PngCodec.Encode(bmp);
    }

    static string Png(int w, int h, Func<int, int, (byte, byte, byte, byte)> pixel) =>
        "data:image/png;base64," + Convert.ToBase64String(PngBytes(w, h, pixel));

    /// <summary>左半不透明白、右半透明。</summary>
    static readonly string AlphaHalves10 = Png(10, 10, (x, _) => x < 5 ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)0));

    /// <summary>整张不透明白。</summary>
    static readonly string OpaqueWhite10 = Png(10, 10, (_, _) => ((byte)255, (byte)255, (byte)255, (byte)255));

    /// <summary>左半黑、右半白（都 opaque；用于区分 alpha 与 luminance）。</summary>
    static readonly string LuminanceHalves10 = Png(10, 10, (x, _) => x < 5 ? ((byte)0, (byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255));

    static PipelineHarness Box(string style, float width = 160, float height = 120) =>
        new(new Div { Id = "box", Style = "position: absolute; left: 0; top: 0; background-color: red; " + style }, width: width, height: height);

    static Color Px(Bitmap b, int x, int y) => b.GetPixel(x, y);

    [Fact]
    public void Linear_gradient_alpha_mask_fades_the_whole_element()
    {
        using var bmp = Box("width: 100px; height: 40px; mask-image: linear-gradient(to right, black, transparent)").Render();
        Assert.True(IsRed(Px(bmp, 2, 20)));
        Assert.True(IsPink(Px(bmp, 50, 20)));
        Assert.True(IsWhite(Px(bmp, 98, 20)));
    }

    [Fact]
    public void Radial_gradient_mask_uses_the_tile_geometry()
    {
        using var bmp = Box("width: 100px; height: 100px; mask-image: radial-gradient(circle 20px at 50% 50%, black 99%, transparent 100%)").Render();
        Assert.True(IsRed(Px(bmp, 50, 50)));
        Assert.True(IsWhite(Px(bmp, 5, 5)));
    }

    [Fact]
    public void Bitmap_alpha_mask_honors_position_size_and_no_repeat()
    {
        var css = $"width: 80px; height: 60px; mask-image: url(\"{AlphaHalves10}\"); mask-repeat: no-repeat; mask-position: 10px 10px; mask-size: 20px 20px";
        using var bmp = Box(css).Render();
        // 20×20 图块从 (10,10) 开始；源图左半 opaque，放大后 x ∈ [10,20) 可见
        Assert.True(IsRed(Px(bmp, 15, 15)));
        Assert.True(IsWhite(Px(bmp, 25, 15)));
        Assert.True(IsWhite(Px(bmp, 15, 35)));
        Assert.True(IsWhite(Px(bmp, 5, 15)));
        Assert.Equal(1, Box(css).El("box").BackgroundImages!.Count);
    }

    [Fact]
    public void Bitmap_alpha_mask_tiles_with_repeat()
    {
        var css = $"width: 35px; height: 10px; mask-image: url(\"{AlphaHalves10}\"); mask-repeat: repeat-x; mask-position: 3px 0";
        using var bmp = Box(css).Render();
        // 10px 图块的左 5px 可见；锚点 x=3，向左也平铺
        Assert.True(IsWhite(Px(bmp, 1, 5)));
        Assert.True(IsRed(Px(bmp, 5, 5)));
        Assert.True(IsWhite(Px(bmp, 10, 5)));
        Assert.True(IsRed(Px(bmp, 15, 5)));
    }

    [Fact]
    public void Luminance_bitmap_mask_uses_color_brightness()
    {
        var css = $"width: 30px; height: 10px; mask-image: url(\"{LuminanceHalves10}\"); mask-repeat: no-repeat; mask-mode: luminance";
        using var bmp = Box(css).Render();
        Assert.True(IsWhite(Px(bmp, 2, 5)));
        Assert.True(IsRed(Px(bmp, 7, 5)));
    }

    [Fact]
    public void Alpha_bitmap_mask_ignores_color_brightness()
    {
        var css = $"width: 30px; height: 10px; mask-image: url(\"{LuminanceHalves10}\"); mask-repeat: no-repeat; mask-mode: alpha";
        using var bmp = Box(css).Render();
        Assert.True(IsRed(Px(bmp, 2, 5)));
        Assert.True(IsRed(Px(bmp, 7, 5)));
    }

    [Fact]
    public void Mask_origin_content_box_leaves_the_border_unmasked_out()
    {
        var css = $"width: 60px; height: 60px; border: 10px solid red; mask-image: url(\"{AlphaHalves10}\"); mask-repeat: no-repeat; mask-origin: content-box; mask-size: 100% 100%";
        using var bmp = Box(css).Render();
        // 源图左半 opaque：内容盒左半可见；边框区域没有被 repeat 覆盖，是透明黑遮罩
        Assert.True(IsWhite(Px(bmp, 5, 30)));
        Assert.True(IsRed(Px(bmp, 15, 30)));
    }

    [Fact]
    public void Intersect_composite_multiplies_layer_alpha()
    {
        const string horizontal = "linear-gradient(to right, black 50%, transparent 50%)";
        const string vertical = "linear-gradient(to bottom, black 50%, transparent 50%)";
        using var bmp = Box($"width: 100px; height: 100px; mask-image: {horizontal}, {vertical}; mask-composite: intersect").Render();
        Assert.True(IsRed(Px(bmp, 25, 25)));
        Assert.True(IsWhite(Px(bmp, 75, 25)));
        Assert.True(IsWhite(Px(bmp, 25, 75)));
        Assert.True(IsWhite(Px(bmp, 75, 75)));
    }

    [Fact]
    public void Add_composite_unions_layer_alpha()
    {
        const string horizontal = "linear-gradient(to right, black 50%, transparent 50%)";
        const string vertical = "linear-gradient(to bottom, black 50%, transparent 50%)";
        using var bmp = Box($"width: 100px; height: 100px; mask-image: {horizontal}, {vertical}; mask-composite: add").Render();
        Assert.True(IsRed(Px(bmp, 25, 25)));
        Assert.True(IsWhite(Px(bmp, 75, 75)));
        Assert.True(IsRed(Px(bmp, 25, 75))); // horizontal 是第一层（上）：左半黑
        Assert.True(IsRed(Px(bmp, 75, 25))); // vertical 是第二层（下）：上半黑
    }

    [Fact]
    public void Subtract_composite_removes_lower_mask_from_the_source_layer()
    {
        const string horizontal = "linear-gradient(to right, black 50%, transparent 50%)";
        const string vertical = "linear-gradient(to bottom, black 50%, transparent 50%)";
        using var bmp = Box($"width: 100px; height: 100px; mask-image: {horizontal}, {vertical}; mask-composite: subtract").Render();
        // source = 左半；destination = 上半。只剩左下。
        Assert.True(IsWhite(Px(bmp, 25, 25)));
        Assert.True(IsWhite(Px(bmp, 75, 25)));
        Assert.True(IsRed(Px(bmp, 25, 75)));
        Assert.True(IsWhite(Px(bmp, 75, 75)));
    }
    [Fact]
    public void Exclude_composite_keeps_only_the_non_overlapping_parts()
    {
        const string horizontal = "linear-gradient(to right, black 50%, transparent 50%)";
        const string vertical = "linear-gradient(to bottom, black 50%, transparent 50%)";
        using var bmp = Box($"width: 100px; height: 100px; mask-image: {horizontal}, {vertical}; mask-composite: exclude").Render();
        Assert.True(IsWhite(Px(bmp, 25, 25)));   // 两半重叠，xor 后为 0
        Assert.True(IsRed(Px(bmp, 25, 75)));     // 只在水平层中
        Assert.True(IsRed(Px(bmp, 75, 25)));     // 只在垂直层中
        Assert.True(IsWhite(Px(bmp, 75, 75)));
    }

    [Fact]
    public void Position_supports_edge_offsets_and_calc()
    {
        var css = $"width: 100px; height: 100px; mask-image: url(\"{AlphaHalves10}\"); mask-repeat: no-repeat; mask-size: 10px 10px; mask-position: right 10px bottom calc(10px + 5px)";
        using var bmp = Box(css).Render();
        // 右边缘留 10px、下边缘留 15px：图块 x ∈ [80,90)，y ∈ [75,85)，源左半 x ∈ [80,85) 可见
        Assert.True(IsRed(Px(bmp, 82, 78)));
        Assert.True(IsWhite(Px(bmp, 88, 78)));
        Assert.True(IsWhite(Px(bmp, 82, 88)));
    }

    [Fact]
    public void Mask_applies_to_descendant_content_as_one_group()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "box",
            Style = "position: absolute; left: 0; top: 0; width: 100px; height: 50px; mask-image: linear-gradient(to right, black, transparent)",
            Children = [new Div { Style = "width: 100px; height: 50px; background-color: red" }],
        }, width: 160, height: 80);
        using var bmp = h.Render();
        Assert.True(IsRed(Px(bmp, 2, 25)));
        Assert.True(IsPink(Px(bmp, 50, 25)));
        Assert.True(IsWhite(Px(bmp, 98, 25)));
    }

    [Fact]
    public void No_clip_allows_repeating_mask_to_cover_overflowing_content()
    {
        const string prefix = "position: absolute; left: 0; top: 0; width: 50px; height: 30px; overflow: visible; ";
        string image = $"mask-image: url(\"{OpaqueWhite10}\"); mask-repeat: repeat; mask-size: 10px 10px";
        var clipped = new PipelineHarness(new Div
        {
            Id = "box", Style = prefix + image,
            Children = [new Div { Style = "position: absolute; left: 0; top: 0; width: 100px; height: 30px; background-color: red" }],
        }, width: 130, height: 50);
        using (var bmp = clipped.Render())
        {
            Assert.True(IsRed(Px(bmp, 20, 15)));
            Assert.True(IsWhite(Px(bmp, 70, 15)));
        }
        var noClip = new PipelineHarness(new Div
        {
            Id = "box", Style = prefix + image + "; mask-clip: no-clip",
            Children = [new Div { Style = "position: absolute; left: 0; top: 0; width: 100px; height: 30px; background-color: red" }],
        }, width: 130, height: 50);
        using (var bmp = noClip.Render())
        {
            Assert.True(IsRed(Px(bmp, 20, 15)));
            Assert.True(IsRed(Px(bmp, 70, 15)));
        }
    }

    [Fact]
    public void Moving_a_masked_element_matches_a_fresh_full_repaint()
    {
        const string mask = "mask-image: linear-gradient(to right, black 30%, transparent 90%)";
        var h = Box($"width: 70px; height: 30px; {mask}", width: 130, height: 60);
        using (h.Render()) { }
        h.El("box").SetStyleOverride("left", "20px");
        h.Frame();
        using var incremental = h.Render();

        var fresh = Box($"left: 20px; width: 70px; height: 30px; {mask}", width: 130, height: 60);
        fresh.Pipeline.IncrementalPaint = false;
        fresh.Root.RootElement.MarkDirty(ElementDirtyFlags.Paint);
        fresh.Frame();
        using var full = fresh.Render();
        Assert.True(incremental.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(full.ToRgbaUnpremultiplied()));
    }

}
