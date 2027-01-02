using AwAUI.Graphics;
using AwAUI.Svg.Rendering;

namespace AwAUI.Svg.UnitTests;

/// <summary>SVG &lt;filter&gt; 元素图与 CSS 滤镜函数渲染测试（Issue #375）。</summary>
public sealed class FilterTests
{
    const string Ns = "xmlns=\"http://www.w3.org/2000/svg\"";

    static SvgDocument Doc(string body, string attrs = "viewBox=\"0 0 40 40\"") =>
        SvgDocument.Parse($"<svg {Ns} {attrs}>{body}</svg>");

    static IEnumerable<RenderNode> AllNodes(RenderNode? root)
    {
        if (root is null) yield break;
        yield return root;
        if (root is RenderGroup g)
        {
            foreach (var c in g.Children)
                foreach (var n in AllNodes(c))
                    yield return n;
        }
    }

    static Filter FindFilter(SvgDocument doc) =>
        AllNodes(doc.Root).Select(n => n.Filter).First(f => f is not null)!;

    // ---------------------------------------------------------------- Fluent UI / Figma 多层投影

    [Fact]
    public void Fluent_ui_calendar_multi_shadow_filter_renders_drop_shadows_without_diagnostics()
    {
        // 匹配 Microsoft Fluent UI System Icons ic_fluent_calendar_20_color.svg 的真实 Figma 双层投影结构
        var svg = $"""
            <svg width="20" height="20" viewBox="0 0 20 20" fill="none" {Ns}>
              <defs>
                <filter id="filter0_dd_72095_8942" x="4" y="6" width="12" height="12" filterUnits="userSpaceOnUse" color-interpolation-filters="sRGB">
                  <feFlood flood-opacity="0" result="BackgroundImageFix"/>
                  <feColorMatrix in="SourceAlpha" type="matrix" values="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 127 0" result="hardAlpha"/>
                  <feOffset dy="0.5"/>
                  <feGaussianBlur stdDeviation="0.5"/>
                  <feComposite in2="hardAlpha" operator="out"/>
                  <feColorMatrix type="matrix" values="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0.25 0"/>
                  <feBlend mode="normal" in2="BackgroundImageFix" result="effect1_dropShadow_72095_8942"/>
                  <feColorMatrix in="SourceAlpha" type="matrix" values="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 127 0" result="hardAlpha"/>
                  <feOffset dy="1.5"/>
                  <feGaussianBlur stdDeviation="1"/>
                  <feComposite in2="hardAlpha" operator="out"/>
                  <feColorMatrix type="matrix" values="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0.35 0"/>
                  <feBlend mode="normal" in2="effect1_dropShadow_72095_8942" result="effect2_dropShadow_72095_8942"/>
                  <feBlend mode="normal" in="SourceGraphic" in2="effect2_dropShadow_72095_8942" result="shape"/>
                </filter>
              </defs>
              <g filter="url(#filter0_dd_72095_8942)">
                <rect x="6" y="6" width="8" height="6" rx="1" fill="#ffffff"/>
              </g>
            </svg>
            """;

        var doc = SvgDocument.Parse(svg);
        Assert.Empty(doc.Diagnostics);

        var filter = FindFilter(doc);
        Assert.Equal(2, filter.Operations.Count);

        var s1 = Assert.IsType<DropShadowFilterOperation>(filter.Operations[0]);
        Assert.Equal(0f, s1.OffsetX, 4);
        Assert.Equal(0.5f, s1.OffsetY, 4);
        Assert.Equal(0.5f, s1.StdDeviationX, 4);
        Assert.Equal(0.5f, s1.StdDeviationY, 4);
        Assert.Equal(0.25f, s1.Color.A, 3);

        var s2 = Assert.IsType<DropShadowFilterOperation>(filter.Operations[1]);
        Assert.Equal(0f, s2.OffsetX, 4);
        Assert.Equal(1.5f, s2.OffsetY, 4);
        Assert.Equal(1f, s2.StdDeviationX, 4);
        Assert.Equal(1f, s2.StdDeviationY, 4);
        Assert.Equal(0.35f, s2.Color.A, 3);

        // 4× 放大渲染到 80×80：白矩形在 x=[24,56), y=[24,48)，下方投影应延伸至 y=52..58 之外
        using var bmp = SvgGolden.Render(doc, 80, 80, null, Color.Transparent);
        var inside = SvgGolden.Pixel(bmp, 40, 36);
        Assert.True(inside.R > 250 && inside.G > 250 && inside.B > 250 && inside.A > 250, $"Shape interior should be white, got {inside}");

        // 形状正下方（offset +Y 方向）应有可见的黑色半透明投影像素
        var below = SvgGolden.Pixel(bmp, 40, 52);
        Assert.True(below.A > 20, $"Expected visible shadow below shape, got {below}");
        Assert.True(below.R < 30 && below.G < 30 && below.B < 30, $"Shadow should be dark, got {below}");

        // 形状上方远离区域仍应完全透明
        var farAbove = SvgGolden.Pixel(bmp, 40, 6);
        Assert.Equal(0, farAbove.A);
    }

    [Fact]
    public void Figma_colored_drop_shadow_without_composite_out_preserves_rgb_tint()
    {
        var doc = Doc("""
            <defs>
              <filter id="f" filterUnits="userSpaceOnUse">
                <feFlood flood-opacity="0" result="BackgroundImageFix"/>
                <feColorMatrix in="SourceAlpha" type="matrix" values="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 127 0" result="hardAlpha"/>
                <feOffset dx="4" dy="4"/>
                <feGaussianBlur stdDeviation="1"/>
                <feColorMatrix type="matrix" values="0 0 0 0 0.2 0 0 0 0 0.4 0 0 0 0 0.8 0 0 0 0.9 0"/>
                <feBlend mode="normal" in2="BackgroundImageFix" result="effect1_dropShadow"/>
                <feBlend mode="normal" in="SourceGraphic" in2="effect1_dropShadow" result="shape"/>
              </filter>
            </defs>
            <rect x="8" y="8" width="12" height="12" fill="#ffffff" filter="url(#f)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var s = Assert.IsType<DropShadowFilterOperation>(Assert.Single(FindFilter(doc).Operations));
        Assert.Equal(4f, s.OffsetX, 4);
        Assert.Equal(4f, s.OffsetY, 4);
        Assert.Equal(1f, s.StdDeviationX, 4);
        Assert.Equal(0.2f, s.Color.R, 3);
        Assert.Equal(0.4f, s.Color.G, 3);
        Assert.Equal(0.8f, s.Color.B, 3);
        Assert.Equal(0.9f, s.Color.A, 3);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        // 矩形范围 [8,20)×[8,20)，右下方 (22, 22) 应呈现偏蓝色的阴影
        var shadowPx = SvgGolden.Pixel(bmp, 22, 22);
        Assert.True(shadowPx.A > 100 && shadowPx.B > shadowPx.G && shadowPx.G > shadowPx.R, $"Expected bluish shadow, got {shadowPx}");
    }

    // ---------------------------------------------------------------- <feDropShadow>

    [Fact]
    public void FeDropShadow_applies_offset_blur_and_flood_color_opacity()
    {
        var doc = Doc("""
            <defs>
              <filter id="ds">
                <feDropShadow dx="5" dy="6" stdDeviation="1 2" flood-color="#e11d48" flood-opacity="0.8"/>
              </filter>
            </defs>
            <rect x="6" y="6" width="12" height="12" fill="#ffffff" filter="url(#ds)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var s = Assert.IsType<DropShadowFilterOperation>(Assert.Single(FindFilter(doc).Operations));
        Assert.Equal(5f, s.OffsetX, 4);
        Assert.Equal(6f, s.OffsetY, 4);
        Assert.Equal(1f, s.StdDeviationX, 4);
        Assert.Equal(2f, s.StdDeviationY, 4);
        Assert.InRange(s.Color.R, 0.85f, 0.90f);
        Assert.Equal(0.8f, s.Color.A, 3);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        // 矩形在 [6,18)×[6,18)，偏移 (+5,+6) 后阴影覆盖 (20, 21)
        var shadowPx = SvgGolden.Pixel(bmp, 20, 21);
        Assert.True(shadowPx.A > 80 && shadowPx.R > 180 && shadowPx.G < 80, $"Expected reddish shadow, got {shadowPx}");
    }

    [Fact]
    public void FeDropShadow_uses_spec_defaults_and_supports_multiple_chained()
    {
        var doc = Doc("""
            <defs>
              <filter id="multi">
                <feDropShadow/>
                <feDropShadow dx="0" dy="4" stdDeviation="0" flood-color="#00ff00" flood-opacity="1"/>
              </filter>
            </defs>
            <rect x="10" y="10" width="10" height="10" fill="#ffffff" filter="url(#multi)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var ops = FindFilter(doc).Operations;
        Assert.Equal(2, ops.Count);

        var first = Assert.IsType<DropShadowFilterOperation>(ops[0]);
        Assert.Equal(2f, first.OffsetX, 4);
        Assert.Equal(2f, first.OffsetY, 4);
        Assert.Equal(2f, first.StdDeviationX, 4);
        Assert.Equal(Color.Black, first.Color);

        var second = Assert.IsType<DropShadowFilterOperation>(ops[1]);
        Assert.Equal(0f, second.OffsetX, 4);
        Assert.Equal(4f, second.OffsetY, 4);
        Assert.Equal(0f, second.StdDeviationX, 4);
        Assert.Equal(Color.FromRgb(0, 255, 0), second.Color);
    }

    // ---------------------------------------------------------------- <feGaussianBlur> & <feColorMatrix>

    [Fact]
    public void FeGaussianBlur_supports_one_and_two_arg_stdDeviation_and_blurs_pixels()
    {
        var doc = Doc("""
            <defs>
              <filter id="b1"><feGaussianBlur stdDeviation="2"/></filter>
              <filter id="b2"><feGaussianBlur stdDeviation="3 1"/></filter>
            </defs>
            <rect x="8" y="8" width="10" height="10" fill="#ff0000" filter="url(#b1)"/>
            <rect x="24" y="8" width="8" height="10" fill="#0000ff" filter="url(#b2)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var filters = AllNodes(doc.Root).Where(n => n.Filter is not null).Select(n => n.Filter!).ToList();
        Assert.Equal(2, filters.Count);

        var blur1 = Assert.IsType<BlurFilterOperation>(Assert.Single(filters[0].Operations));
        Assert.Equal(2f, blur1.StdDeviationX, 4);
        Assert.Equal(2f, blur1.StdDeviationY, 4);

        var blur2 = Assert.IsType<BlurFilterOperation>(Assert.Single(filters[1].Operations));
        Assert.Equal(3f, blur2.StdDeviationX, 4);
        Assert.Equal(1f, blur2.StdDeviationY, 4);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        // 红色矩形左边界在 x=8，模糊后 x=6 处应有纯红半透明光晕（远离右侧蓝色矩形）
        var halo = SvgGolden.Pixel(bmp, 6, 13);
        Assert.True(halo.A is > 10 and < 245 && halo.R > 240 && halo.B < 10, $"Expected blurred red halo outside edge, got {halo}");
        // 蓝色矩形在 [24,32)×[8,18) 使用各向异性模糊 stdDeviation="3 1"：水平延伸比垂直更远
        var horizHalo = SvgGolden.Pixel(bmp, 35, 13);
        var vertHalo = SvgGolden.Pixel(bmp, 28, 21);
        Assert.True(horizHalo.A > vertHalo.A, $"Anisotropic blur (3,1) should spread further horizontally ({horizHalo}) than vertically ({vertHalo})");
    }

    [Fact]
    public void FeColorMatrix_supports_matrix_saturate_hueRotate_and_luminanceToAlpha()
    {
        // 1. type="matrix"：交换 R 与 B 通道
        var swapDoc = Doc("""
            <defs>
              <filter id="swap">
                <feColorMatrix type="matrix" values="0 0 1 0 0  0 1 0 0 0  1 0 0 0 0  0 0 0 1 0"/>
              </filter>
            </defs>
            <rect x="0" y="0" width="40" height="40" fill="#ff0000" filter="url(#swap)"/>
            """);
        Assert.Empty(swapDoc.Diagnostics);
        Assert.IsType<ColorMatrixFilterOperation>(Assert.Single(FindFilter(swapDoc).Operations));
        using (var bmp = SvgGolden.Render(swapDoc, 40, 40, null, Color.Transparent))
        {
            var px = SvgGolden.Pixel(bmp, 20, 20);
            Assert.True(px.R < 5 && px.G < 5 && px.B > 250 && px.A > 250, $"Expected red->blue swap, got {px}");
        }

        // 2. type="saturate"：saturate(0) 将纯红转为灰度
        var satDoc = Doc("""
            <defs><filter id="gray"><feColorMatrix type="saturate" values="0"/></filter></defs>
            <rect x="0" y="0" width="40" height="40" fill="#ff0000" filter="url(#gray)"/>
            """);
        Assert.Empty(satDoc.Diagnostics);
        using (var bmp = SvgGolden.Render(satDoc, 40, 40, null, Color.Transparent))
        {
            var px = SvgGolden.Pixel(bmp, 20, 20);
            Assert.True(Math.Abs(px.R - px.G) <= 2 && Math.Abs(px.G - px.B) <= 2 && px.R is > 45 and < 65,
                $"Expected grayscale ~54 from #ff0000, got {px}");
        }

        // 3. type="hueRotate"：旋转 120 度，红偏绿
        var hueDoc = Doc("""
            <defs><filter id="hue"><feColorMatrix type="hueRotate" values="120"/></filter></defs>
            <rect x="0" y="0" width="40" height="40" fill="#ff0000" filter="url(#hue)"/>
            """);
        Assert.Empty(hueDoc.Diagnostics);
        using (var bmp = SvgGolden.Render(hueDoc, 40, 40, null, Color.Transparent))
        {
            var px = SvgGolden.Pixel(bmp, 20, 20);
            Assert.True(px.G > px.R && px.G > px.B, $"Expected hue-rotated red to become greenish, got {px}");
        }

        // 4. type="luminanceToAlpha"：纯白转为不透明黑，纯黑转为全透明
        var lumDoc = Doc("""
            <defs><filter id="lum"><feColorMatrix type="luminanceToAlpha"/></filter></defs>
            <rect x="0" y="0" width="20" height="40" fill="#ffffff" filter="url(#lum)"/>
            <rect x="20" y="0" width="20" height="40" fill="#000000" filter="url(#lum)"/>
            """);
        Assert.Empty(lumDoc.Diagnostics);
        using (var bmp = SvgGolden.Render(lumDoc, 40, 40, null, Color.Transparent))
        {
            var whiteSide = SvgGolden.Pixel(bmp, 10, 20);
            var blackSide = SvgGolden.Pixel(bmp, 30, 20);
            Assert.True(whiteSide.A > 250 && whiteSide.R < 5 && whiteSide.G < 5 && whiteSide.B < 5, $"Expected opaque black, got {whiteSide}");
            Assert.Equal(0, blackSide.A);
        }
    }

    [Fact]
    public void Chained_blur_and_color_matrix_preserve_operation_order()
    {
        var doc = Doc("""
            <defs>
              <filter id="combo">
                <feGaussianBlur stdDeviation="2"/>
                <feColorMatrix type="saturate" values="0.25"/>
                <feColorMatrix type="hueRotate" values="45"/>
              </filter>
            </defs>
            <rect x="8" y="8" width="20" height="20" fill="#ff0000" filter="url(#combo)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var ops = FindFilter(doc).Operations;
        Assert.Equal(3, ops.Count);
        Assert.IsType<BlurFilterOperation>(ops[0]);
        Assert.IsType<ColorMatrixFilterOperation>(ops[1]);
        Assert.IsType<ColorMatrixFilterOperation>(ops[2]);
    }

    // ---------------------------------------------------------------- <feMerge> & <feFlood> + <feComposite> 投影链

    [Fact]
    public void FeMerge_drop_shadow_chain_with_flood_and_composite_in_renders_colored_shadow()
    {
        var doc = Doc("""
            <defs>
              <filter id="mergeShadow">
                <feGaussianBlur in="SourceAlpha" stdDeviation="1.5" result="blur"/>
                <feOffset in="blur" dx="4" dy="5" result="offsetBlur"/>
                <feFlood flood-color="#0080ff" flood-opacity="0.75" result="tint"/>
                <feComposite in="tint" in2="offsetBlur" operator="in" result="coloredShadow"/>
                <feMerge>
                  <feMergeNode in="coloredShadow"/>
                  <feMergeNode in="SourceGraphic"/>
                </feMerge>
              </filter>
            </defs>
            <rect x="6" y="6" width="12" height="12" fill="#ffffff" filter="url(#mergeShadow)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var s = Assert.IsType<DropShadowFilterOperation>(Assert.Single(FindFilter(doc).Operations));
        Assert.Equal(4f, s.OffsetX, 4);
        Assert.Equal(5f, s.OffsetY, 4);
        Assert.Equal(1.5f, s.StdDeviationX, 4);
        Assert.Equal(0.75f, s.Color.A, 3);
        Assert.True(s.Color.B > 0.95f && s.Color.R < 0.05f);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        var shadowPx = SvgGolden.Pixel(bmp, 20, 21);
        Assert.True(shadowPx.A > 60 && shadowPx.B > 180 && shadowPx.R < 30, $"Expected blue shadow from feMerge, got {shadowPx}");
    }

    [Fact]
    public void FeMerge_basic_source_alpha_drop_shadow_defaults_to_black()
    {
        var doc = Doc("""
            <defs>
              <filter id="basic">
                <feGaussianBlur in="SourceAlpha" stdDeviation="1" result="blur"/>
                <feOffset in="blur" dx="0" dy="4" result="off"/>
                <feMerge>
                  <feMergeNode in="off"/>
                  <feMergeNode in="SourceGraphic"/>
                </feMerge>
              </filter>
            </defs>
            <rect x="10" y="8" width="12" height="10" fill="#ff0000" filter="url(#basic)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var s = Assert.IsType<DropShadowFilterOperation>(Assert.Single(FindFilter(doc).Operations));
        Assert.Equal(0f, s.OffsetX, 4);
        Assert.Equal(4f, s.OffsetY, 4);
        Assert.Equal(1f, s.StdDeviationX, 4);
        Assert.Equal(Color.Black, s.Color);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        var shadowPx = SvgGolden.Pixel(bmp, 16, 20);
        Assert.True(shadowPx.A > 180 && shadowPx.R < 20, $"Expected black shadow below rect, got {shadowPx}");
    }

    // ---------------------------------------------------------------- CSS 滤镜函数与坐标/包围盒语义

    [Fact]
    public void Css_filter_functions_are_parsed_and_rendered()
    {
        var doc = Doc("""
            <rect x="6" y="6" width="12" height="12" fill="#ffffff"
                  style="filter: drop-shadow(0px 4px 2px rgba(0, 0, 255, 0.8)) brightness(1.0) contrast(100%)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var ops = FindFilter(doc).Operations;
        Assert.Equal(3, ops.Count);

        var ds = Assert.IsType<DropShadowFilterOperation>(ops[0]);
        Assert.Equal(0f, ds.OffsetX, 4);
        Assert.Equal(4f, ds.OffsetY, 4);
        Assert.Equal(1f, ds.StdDeviationX, 4); // CSS blur radius 2px → stdDeviation 1
        Assert.Equal(0.8f, ds.Color.A, 3);
        Assert.Equal(1f, ds.Color.B, 3);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        var shadowPx = SvgGolden.Pixel(bmp, 12, 20);
        Assert.True(shadowPx.A > 100 && shadowPx.B > 200, $"Expected blue CSS drop-shadow below rect, got {shadowPx}");
    }

    [Fact]
    public void Filter_bounds_expand_parent_opacity_layer_so_shadow_is_not_clipped()
    {
        var doc = Doc("""
            <defs>
              <filter id="ds"><feDropShadow dx="0" dy="6" stdDeviation="1" flood-color="#000000" flood-opacity="1"/></filter>
            </defs>
            <g opacity="0.8">
              <rect x="10" y="6" width="12" height="10" fill="#ffffff" filter="url(#ds)"/>
            </g>
            """);

        Assert.Empty(doc.Diagnostics);
        // 矩形在 y=[6,16)，阴影向 +Y 偏移 6 + 3σ = 9，父组 Bounds.Bottom 必须包含阴影
        Assert.True(doc.Root!.Bounds.Bottom >= 24f, $"Parent bounds should include shadow outset, got {doc.Root.Bounds}");

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        var shadowPx = SvgGolden.Pixel(bmp, 16, 20);
        Assert.True(shadowPx.A > 120, $"Shadow inside opacity group should not be clipped, got {shadowPx}");
    }

    [Fact]
    public void PrimitiveUnits_objectBoundingBox_scales_offset_and_stdDeviation()
    {
        var doc = Doc("""
            <defs>
              <filter id="obb" primitiveUnits="objectBoundingBox">
                <feDropShadow dx="0.25" dy="0.5" stdDeviation="0.1" flood-color="black"/>
              </filter>
            </defs>
            <rect x="5" y="5" width="20" height="10" fill="red" filter="url(#obb)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var s = Assert.IsType<DropShadowFilterOperation>(Assert.Single(FindFilter(doc).Operations));
        Assert.Equal(5f, s.OffsetX, 4);   // 0.25 * 20
        Assert.Equal(5f, s.OffsetY, 4);   // 0.50 * 10
        Assert.Equal(2f, s.StdDeviationX, 4); // 0.1 * 20
        Assert.Equal(1f, s.StdDeviationY, 4); // 0.1 * 10
    }

    [Fact]
    public void CurrentColor_in_filter_tracks_caller_render_options()
    {
        var doc = Doc("""
            <defs>
              <filter id="cc"><feDropShadow dx="0" dy="5" stdDeviation="0" flood-color="currentColor" flood-opacity="1"/></filter>
            </defs>
            <rect x="10" y="6" width="12" height="10" fill="#ffffff" filter="url(#cc)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        Assert.True(doc.UsesCurrentColor);

        using var bmp = SvgGolden.Render(doc, 40, 40, new SvgRenderOptions { CurrentColor = Color.FromRgb(0, 200, 0) }, Color.Transparent);
        var shadowPx = SvgGolden.Pixel(bmp, 16, 19);
        Assert.True(shadowPx.A > 240 && shadowPx.G > 190 && shadowPx.R < 10, $"Expected green currentColor shadow, got {shadowPx}");
    }

    // ---------------------------------------------------------------- 错误处理与降级诊断

    [Fact]
    public void Missing_filter_reference_reports_MissingReference_and_renders_element()
    {
        var doc = Doc("""<rect x="5" y="5" width="20" height="20" fill="#00ff00" filter="url(#does-not-exist)"/>""");

        Assert.Contains(doc.Diagnostics, d => d.Code == SvgDiagnosticCode.MissingReference && d.Message.Contains("does-not-exist"));
        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        var px = SvgGolden.Pixel(bmp, 15, 15);
        Assert.True(px.G > 250 && px.A > 250, $"Element should still render cleanly, got {px}");
    }

    [Fact]
    public void Unsupported_filter_primitive_reports_UnsupportedFeature_without_crashing()
    {
        var doc = Doc("""
            <defs>
              <filter id="turb">
                <feTurbulence type="fractalNoise" baseFrequency="0.05" numOctaves="2"/>
              </filter>
              <filter id="inner">
                <feColorMatrix in="SourceAlpha" type="matrix" values="0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 127 0" result="hardAlpha"/>
                <feOffset dy="2"/>
                <feGaussianBlur stdDeviation="2"/>
                <feComposite in2="hardAlpha" operator="arithmetic" k2="-1" k3="1"/>
                <feBlend mode="normal" in2="SourceGraphic"/>
              </filter>
            </defs>
            <rect x="2" y="2" width="12" height="12" fill="#ff0000" filter="url(#turb)"/>
            <rect x="20" y="2" width="12" height="12" fill="#0000ff" filter="url(#inner)"/>
            """);

        Assert.Contains(doc.Diagnostics, d => d.Code == SvgDiagnosticCode.UnsupportedFeature && d.Message.Contains("feTurbulence"));
        Assert.Contains(doc.Diagnostics, d => d.Code == SvgDiagnosticCode.UnsupportedFeature && d.Message.Contains("arithmetic"));

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        Assert.True(SvgGolden.Pixel(bmp, 8, 8).R > 250);
        Assert.True(SvgGolden.Pixel(bmp, 26, 8).B > 250);
    }

    [Fact]
    public void Circular_filter_href_reports_CircularReference_and_does_not_loop()
    {
        var doc = Doc("""
            <defs>
              <filter id="a" href="#b"/>
              <filter id="b" href="#a"/>
            </defs>
            <rect x="5" y="5" width="20" height="20" fill="#ff0000" filter="url(#a)"/>
            """);

        Assert.Contains(doc.Diagnostics, d => d.Code == SvgDiagnosticCode.CircularReference);
        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        Assert.True(SvgGolden.Pixel(bmp, 15, 15).R > 250);
    }

    [Fact]
    public void Filter_href_inheritance_and_figma_foreground_blur_work()
    {
        var doc = Doc("""
            <defs>
              <filter id="base">
                <feFlood flood-opacity="0" result="BackgroundImageFix"/>
                <feBlend mode="normal" in="SourceGraphic" in2="BackgroundImageFix" result="shape"/>
                <feGaussianBlur stdDeviation="2" result="effect1_foregroundBlur"/>
              </filter>
              <filter id="derived" href="#base"/>
            </defs>
            <rect x="10" y="10" width="16" height="16" fill="#00ff00" filter="url(#derived)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var blur = Assert.IsType<BlurFilterOperation>(Assert.Single(FindFilter(doc).Operations));
        Assert.Equal(2f, blur.StdDeviationX, 4);

        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        var edge = SvgGolden.Pixel(bmp, 8, 18);
        Assert.True(edge.A is > 10 and < 245 && edge.G > 240, $"Expected blurred green halo, got {edge}");
    }

    [Fact]
    public void Transform_on_filtered_element_scales_filter_in_local_space()
    {
        // scale(2) 后局部 dy=3 在设备像素中应为 6 像素（矩形在局部 [4,10) → 设备 [8,20)，阴影延伸到 y=26）
        var doc = Doc("""
            <defs>
              <filter id="ds"><feDropShadow dx="0" dy="3" stdDeviation="0" flood-color="#0000ff" flood-opacity="1"/></filter>
            </defs>
            <rect x="4" y="4" width="6" height="6" fill="#ffffff" transform="scale(2)" filter="url(#ds)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        using var bmp = SvgGolden.Render(doc, 40, 40, null, Color.Transparent);
        var shadowPx = SvgGolden.Pixel(bmp, 14, 24);
        Assert.True(shadowPx.A > 240 && shadowPx.B > 240 && shadowPx.R < 10, $"Expected scaled blue shadow at y=24, got {shadowPx}");
    }

    [Fact]
    public void All_css_filter_functions_and_mixed_url_chain_parse_without_diagnostics()
    {
        var doc = Doc("""
            <defs>
              <filter id="f"><feGaussianBlur stdDeviation="1"/></filter>
            </defs>
            <rect x="4" y="4" width="20" height="20" fill="#ff0000"
                  filter="url(#f) blur(1px) brightness(1.1) contrast(90%) grayscale(0.2) sepia(10%) saturate(1.2) hue-rotate(45deg) invert(0%) opacity(0.9)"/>
            """);

        Assert.Empty(doc.Diagnostics);
        var ops = FindFilter(doc).Operations;
        Assert.Equal(10, ops.Count);
        Assert.IsType<BlurFilterOperation>(ops[0]);
        Assert.IsType<BlurFilterOperation>(ops[1]);
        for (int i = 2; i < 10; i++)
            Assert.IsType<ColorMatrixFilterOperation>(ops[i]);
    }
}
