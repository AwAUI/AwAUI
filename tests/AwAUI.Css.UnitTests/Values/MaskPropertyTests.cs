using AwAUI.Css.Cascade;
using AwAUI.Css.Media;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>
/// <c>mask</c> 简写（CSS Masking Level 1 §7.11）：单层/多层、位置 + <c>/ &lt;bg-size&gt;</c>、单值/双值 box 与 <c>no-clip</c>、
/// 省略子属性重置、错误回退，以及 Tailwind <c>mask-image</c> 组合变量解析。
/// </summary>
public class MaskPropertyTests
{
    static ComputedStyle S(string declarations, CssEnvironment? env = null)
    {
        var e = new StyleEngine(env);
        e.AddStyleSheet(StyleSheet.Parse("div { " + declarations + " }"));
        return e.Resolve(new El("div"), null);
    }

    static string T(ComputedStyle s, string property) => s.GetPropertyValueText(property)!;

    [Fact]
    public void Mask_shorthand_is_registered_in_manifest_and_not_planned()
    {
        Assert.True(CssProperties.TryGet("mask", out var p));
        Assert.True(p.IsShorthand);
        Assert.False(CssProperties.TryGetPlannedPhase("mask", out _));
        Assert.Equal(new[]
        {
            CssPropertyId.MaskImage,
            CssPropertyId.MaskPosition,
            CssPropertyId.MaskSize,
            CssPropertyId.MaskRepeat,
            CssPropertyId.MaskOrigin,
            CssPropertyId.MaskClip,
            CssPropertyId.MaskComposite,
            CssPropertyId.MaskMode,
        }, p.Longhands);
    }

    [Fact]
    public void Mask_shorthand_single_layer_sets_all_longhands()
    {
        var s = S("mask: url(a.png) right 10px bottom / 50% auto no-repeat padding-box content-box intersect alpha");
        Assert.Equal("url(\"a.png\")", T(s, "mask-image"));
        Assert.Equal("right 10px bottom", T(s, "mask-position"));
        Assert.Equal("50% auto", T(s, "mask-size"));
        Assert.Equal("no-repeat", T(s, "mask-repeat"));
        Assert.Equal("padding-box", T(s, "mask-origin"));
        Assert.Equal("content-box", T(s, "mask-clip"));
        Assert.Equal("intersect", T(s, "mask-composite"));
        Assert.Equal("alpha", T(s, "mask-mode"));
    }

    [Fact]
    public void Mask_shorthand_multi_layer_expands_each_layer_with_defaults()
    {
        var s = S("mask: url(a.png) center / cover no-repeat content-box, linear-gradient(black, transparent) 10px 20px / 100px 50px space round fill-box no-clip exclude luminance, none");
        Assert.Equal("url(\"a.png\"), linear-gradient(180deg, rgb(0, 0, 0), rgba(0, 0, 0, 0)), none", T(s, "mask-image"));
        Assert.Equal("center, 10px 20px, 0% 0%", T(s, "mask-position"));
        Assert.Equal("cover, 100px 50px, auto", T(s, "mask-size"));
        Assert.Equal("no-repeat, space round, repeat", T(s, "mask-repeat"));
        Assert.Equal("content-box, fill-box, border-box", T(s, "mask-origin"));
        Assert.Equal("content-box, no-clip, border-box", T(s, "mask-clip"));
        Assert.Equal("add, exclude, add", T(s, "mask-composite"));
        Assert.Equal("match-source, luminance, match-source", T(s, "mask-mode"));
    }

    [Fact]
    public void Mask_shorthand_resets_omitted_longhands_without_touching_mask_type()
    {
        var s = S("mask-image: url(old.png); mask-position: center; mask-size: cover; mask-repeat: no-repeat;"
            + " mask-origin: content-box; mask-clip: no-clip; mask-composite: subtract; mask-mode: alpha;"
            + " mask-type: alpha; mask: url(new.png)");
        Assert.Equal("url(\"new.png\")", T(s, "mask-image"));
        Assert.Equal("0% 0%", T(s, "mask-position"));
        Assert.Equal("auto", T(s, "mask-size"));
        Assert.Equal("repeat", T(s, "mask-repeat"));
        Assert.Equal("border-box", T(s, "mask-origin"));
        Assert.Equal("border-box", T(s, "mask-clip"));
        Assert.Equal("add", T(s, "mask-composite"));
        Assert.Equal("match-source", T(s, "mask-mode"));
        // mask-type 不是 mask 简写的长属性，不应被重置
        Assert.Equal("alpha", T(s, "mask-type"));

        // mask: none 重置所有层长属性
        var none = S("mask: url(a.png) center / cover no-repeat intersect alpha; mask: none");
        Assert.True(none.MaskImage.IsNone);
        Assert.Equal("0% 0%", T(none, "mask-position"));
        Assert.Equal("auto", T(none, "mask-size"));
        Assert.Equal("repeat", T(none, "mask-repeat"));
        Assert.Equal("add", T(none, "mask-composite"));
        Assert.Equal("match-source", T(none, "mask-mode"));

        // 简写之后的长属性覆盖对应部分
        var overridden = S("mask: url(a.png) no-repeat alpha; mask-size: contain; mask-mode: luminance");
        Assert.Equal("contain", T(overridden, "mask-size"));
        Assert.Equal("no-repeat", T(overridden, "mask-repeat"));
        Assert.Equal("luminance", T(overridden, "mask-mode"));
    }

    [Theory]
    [InlineData("url(a.png) content-box", "content-box", "content-box")]
    [InlineData("url(a.png) padding-box", "padding-box", "padding-box")]
    [InlineData("url(a.png) margin-box", "margin-box", "margin-box")]
    [InlineData("url(a.png) fill-box", "fill-box", "fill-box")]
    [InlineData("url(a.png) stroke-box", "stroke-box", "stroke-box")]
    [InlineData("url(a.png) view-box", "view-box", "view-box")]
    [InlineData("url(a.png) no-clip", "border-box", "no-clip")]
    [InlineData("url(a.png) content-box padding-box", "content-box", "padding-box")]
    [InlineData("url(a.png) fill-box view-box", "fill-box", "view-box")]
    [InlineData("url(a.png) padding-box no-clip", "padding-box", "no-clip")]
    [InlineData("url(a.png) no-clip padding-box", "padding-box", "no-clip")]
    [InlineData("content-box no-repeat view-box url(a.png)", "content-box", "view-box")]
    public void Mask_shorthand_origin_and_clip_box_keywords(string value, string expectedOrigin, string expectedClip)
    {
        var s = S("mask: " + value);
        Assert.Equal(expectedOrigin, T(s, "mask-origin"));
        Assert.Equal(expectedClip, T(s, "mask-clip"));
    }

    [Theory]
    [InlineData("url(a.png) center / cover", "center", "cover")]
    [InlineData("url(a.png) top left / contain", "top left", "contain")]
    [InlineData("url(a.png) 10px / 50%", "10px", "50%")]
    [InlineData("url(a.png) left 10px top / calc(50% - 4px) 20px", "left 10px top", "calc(50% - 4px) 20px")]
    [InlineData("url(a.png) right 8px bottom 12px / auto 100%", "right 8px bottom 12px", "auto 100%")]
    [InlineData("repeat-x 25% 75% / 10px 20px luminance subtract url(b.png)", "25% 75%", "10px 20px")]
    public void Mask_shorthand_position_and_size(string value, string expectedPos, string expectedSize)
    {
        var s = S("mask: " + value);
        Assert.Equal(expectedPos, T(s, "mask-position"));
        Assert.Equal(expectedSize, T(s, "mask-size"));
    }

    [Fact]
    public void Mask_shorthand_supports_wide_keywords_var_and_context_dependent_images()
    {
        // var() 替换（有效）
        var s = S("--m: url(a.png) center / cover no-repeat intersect alpha; mask: var(--m)");
        Assert.Equal("url(\"a.png\")", T(s, "mask-image"));
        Assert.Equal("center", T(s, "mask-position"));
        Assert.Equal("cover", T(s, "mask-size"));
        Assert.Equal("no-repeat", T(s, "mask-repeat"));
        Assert.Equal("intersect", T(s, "mask-composite"));
        Assert.Equal("alpha", T(s, "mask-mode"));

        // var() 替换后无效：按计算值时无效回退为 unset（初始值）
        var bad = S("--m: url(a.png) / cover; mask-mode: alpha; mask-composite: subtract; mask: var(--m)");
        Assert.True(bad.MaskImage.IsNone);
        Assert.Equal("match-source", T(bad, "mask-mode"));
        Assert.Equal("add", T(bad, "mask-composite"));

        // 依赖上下文的渐变与 image-set
        var grad = S("font-size: 20px; mask: linear-gradient(black 1em, transparent) no-repeat");
        var lg = Assert.IsType<LinearGradient>(grad.MaskImage.Layers[0]);
        Assert.Equal(20f, lg.Stops[0].Position!.Value.Length);
        Assert.Equal("no-repeat", T(grad, "mask-repeat"));

        var imgSet = S("mask: image-set(\"m1.png\" 1x, \"m2.png\" 2x)", new CssEnvironment(new MediaEnvironment { Resolution = 2 }));
        var set = Assert.IsType<ImageSet>(imgSet.MaskImage.Layers[0]);
        Assert.Equal(1, set.SelectedIndex);
    }

    [Theory]
    [InlineData("")]
    [InlineData("url(a.png) / cover")]                   // 尺寸必须紧跟在位置之后
    [InlineData("center / cover / contain")]
    [InlineData("center /")]
    [InlineData("center / -10px")]
    [InlineData("url(a.png) url(b.png)")]
    [InlineData("none url(a.png)")]
    [InlineData("no-repeat repeat-x")]
    [InlineData("add subtract")]
    [InlineData("alpha luminance")]
    [InlineData("border-box padding-box content-box")]
    [InlineData("no-clip no-clip")]
    [InlineData("left top center")]
    [InlineData("url(a.png), ")]
    [InlineData(", url(a.png)")]
    [InlineData("url(a.png),, url(b.png)")]
    [InlineData("red")]
    [InlineData("unknown-keyword")]
    public void Invalid_mask_shorthands_are_rejected(string value)
    {
        Assert.False(IsValid("mask", value), "mask: " + value);
        // 无效声明被忽略，先前有效的声明保留
        var s = S("mask: url(keep.png) alpha; mask: " + value);
        Assert.Equal("url(\"keep.png\")", T(s, "mask-image"));
        Assert.Equal("alpha", T(s, "mask-mode"));
    }

    [Fact]
    public void Tailwind_mask_image_variable_composition_resolves_cleanly()
    {
        // Tailwind v4 遮罩工具类组合：@property 初始值 + 多层 var() 嵌套替换
        const string css = """
            :root {
              --spacing: 0.25rem;
              --color-red-500: oklch(63.7% 0.237 25.331);
              --color-black: #000;
            }
            @property --tw-mask-linear { syntax: "*"; inherits: false; initial-value: linear-gradient(#fff, #fff); }
            @property --tw-mask-radial { syntax: "*"; inherits: false; initial-value: linear-gradient(#fff, #fff); }
            @property --tw-mask-conic { syntax: "*"; inherits: false; initial-value: linear-gradient(#fff, #fff); }
            @property --tw-mask-left { syntax: "*"; inherits: false; initial-value: linear-gradient(#fff, #fff); }
            @property --tw-mask-right { syntax: "*"; inherits: false; initial-value: linear-gradient(#fff, #fff); }
            @property --tw-mask-bottom { syntax: "*"; inherits: false; initial-value: linear-gradient(#fff, #fff); }
            @property --tw-mask-top { syntax: "*"; inherits: false; initial-value: linear-gradient(#fff, #fff); }
            @property --tw-mask-left-from-position { syntax: "*"; inherits: false; initial-value: 0%; }
            @property --tw-mask-left-to-position { syntax: "*"; inherits: false; initial-value: 100%; }
            @property --tw-mask-left-from-color { syntax: "*"; inherits: false; initial-value: black; }
            @property --tw-mask-left-to-color { syntax: "*"; inherits: false; initial-value: transparent; }
            @property --tw-mask-right-from-position { syntax: "*"; inherits: false; initial-value: 0%; }
            @property --tw-mask-right-to-position { syntax: "*"; inherits: false; initial-value: 100%; }
            @property --tw-mask-right-from-color { syntax: "*"; inherits: false; initial-value: black; }
            @property --tw-mask-right-to-color { syntax: "*"; inherits: false; initial-value: transparent; }
            @property --tw-mask-linear-position { syntax: "*"; inherits: false; initial-value: 0deg; }
            @property --tw-mask-linear-from-position { syntax: "*"; inherits: false; initial-value: 0%; }
            @property --tw-mask-linear-to-position { syntax: "*"; inherits: false; initial-value: 100%; }
            @property --tw-mask-linear-from-color { syntax: "*"; inherits: false; initial-value: black; }
            @property --tw-mask-linear-to-color { syntax: "*"; inherits: false; initial-value: transparent; }
            @property --tw-mask-radial-from-position { syntax: "*"; inherits: false; initial-value: 0%; }
            @property --tw-mask-radial-to-position { syntax: "*"; inherits: false; initial-value: 100%; }
            @property --tw-mask-radial-from-color { syntax: "*"; inherits: false; initial-value: black; }
            @property --tw-mask-radial-to-color { syntax: "*"; inherits: false; initial-value: transparent; }
            @property --tw-mask-radial-shape { syntax: "*"; inherits: false; initial-value: ellipse; }
            @property --tw-mask-radial-size { syntax: "*"; inherits: false; initial-value: farthest-corner; }
            @property --tw-mask-radial-position { syntax: "*"; inherits: false; initial-value: center; }
            @property --tw-mask-conic-position { syntax: "*"; inherits: false; initial-value: 0deg; }
            @property --tw-mask-conic-from-position { syntax: "*"; inherits: false; initial-value: 0%; }
            @property --tw-mask-conic-to-position { syntax: "*"; inherits: false; initial-value: 100%; }
            @property --tw-mask-conic-from-color { syntax: "*"; inherits: false; initial-value: black; }
            @property --tw-mask-conic-to-color { syntax: "*"; inherits: false; initial-value: transparent; }

            .mask-x {
              mask-image: var(--tw-mask-linear), var(--tw-mask-radial), var(--tw-mask-conic);
              mask-composite: intersect;
              --tw-mask-linear: var(--tw-mask-left), var(--tw-mask-right), var(--tw-mask-bottom), var(--tw-mask-top);
              --tw-mask-left: linear-gradient(to left, var(--tw-mask-left-from-color) var(--tw-mask-left-from-position), var(--tw-mask-left-to-color) var(--tw-mask-left-to-position));
              --tw-mask-left-from-color: var(--color-red-500);
              --tw-mask-right: linear-gradient(to right, var(--tw-mask-right-from-color) var(--tw-mask-right-from-position), var(--tw-mask-right-to-color) var(--tw-mask-right-to-position));
              --tw-mask-right-from-color: var(--color-red-500);
            }
            .mask-lin {
              mask-image: var(--tw-mask-linear), var(--tw-mask-radial), var(--tw-mask-conic);
              --tw-mask-linear-stops: var(--tw-mask-linear-position), var(--tw-mask-linear-from-color) var(--tw-mask-linear-from-position), var(--tw-mask-linear-to-color) var(--tw-mask-linear-to-position);
              --tw-mask-linear: linear-gradient(var(--tw-mask-linear-stops));
              --tw-mask-linear-position: calc(1deg * -12);
              --tw-mask-linear-from-position: 20%;
            }
            .mask-rad-ellipse {
              mask-image: var(--tw-mask-linear), var(--tw-mask-radial), var(--tw-mask-conic);
              --tw-mask-radial-stops: var(--tw-mask-radial-shape) var(--tw-mask-radial-size) at var(--tw-mask-radial-position), var(--tw-mask-radial-from-color) var(--tw-mask-radial-from-position), var(--tw-mask-radial-to-color) var(--tw-mask-radial-to-position);
              --tw-mask-radial: radial-gradient(var(--tw-mask-radial-stops));
              --tw-mask-radial-size: 100% 100%;
              --tw-mask-radial-from-position: calc(var(--spacing) * 10);
            }
            .mask-rad-circle {
              mask-image: var(--tw-mask-linear), var(--tw-mask-radial), var(--tw-mask-conic);
              --tw-mask-radial-stops: var(--tw-mask-radial-shape) var(--tw-mask-radial-size) at var(--tw-mask-radial-position), var(--tw-mask-radial-from-color) var(--tw-mask-radial-from-position), var(--tw-mask-radial-to-color) var(--tw-mask-radial-to-position);
              --tw-mask-radial: radial-gradient(var(--tw-mask-radial-stops));
              --tw-mask-radial-shape: circle;
              --tw-mask-radial-position: top;
            }
            .mask-con {
              mask-image: var(--tw-mask-linear), var(--tw-mask-radial), var(--tw-mask-conic);
              --tw-mask-conic-stops: from var(--tw-mask-conic-position), var(--tw-mask-conic-from-color) var(--tw-mask-conic-from-position), var(--tw-mask-conic-to-color) var(--tw-mask-conic-to-position);
              --tw-mask-conic: conic-gradient(var(--tw-mask-conic-stops));
              --tw-mask-conic-position: calc(1deg * 90);
              --tw-mask-conic-from-color: var(--color-black);
            }
            """;

        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(css));
        var root = new El("html");
        var edge = new El("div", classes: "mask-x");
        var lin = new El("div", classes: "mask-lin");
        var radEllipse = new El("div", classes: "mask-rad-ellipse");
        var radCircle = new El("div", classes: "mask-rad-circle");
        var con = new El("div", classes: "mask-con");
        root.Add(edge, lin, radEllipse, radCircle, con);

        var rootStyle = engine.Resolve(root, null);

        var sEdge = engine.Resolve(edge, rootStyle);
        Assert.False(sEdge.MaskImage.IsNone);
        Assert.Equal(6, sEdge.MaskImage.Layers.Count); // 4 边线性渐变 + radial + conic

        var sLin = engine.Resolve(lin, rootStyle);
        Assert.Equal(3, sLin.MaskImage.Layers.Count);
        var lg = Assert.IsType<LinearGradient>(sLin.MaskImage.Layers[0]);
        Assert.Equal(-12, lg.AngleDegrees);

        var sRadEllipse = engine.Resolve(radEllipse, rootStyle);
        Assert.Equal(3, sRadEllipse.MaskImage.Layers.Count);
        var rgE = Assert.IsType<RadialGradient>(sRadEllipse.MaskImage.Layers[1]);
        Assert.Equal(RadialShape.Ellipse, rgE.Shape);
        Assert.Equal(RadialSizeKeyword.Explicit, rgE.Size);
        Assert.Equal(40f, rgE.Stops[0].Position!.Value.Length);

        var sRadCircle = engine.Resolve(radCircle, rootStyle);
        Assert.Equal(3, sRadCircle.MaskImage.Layers.Count);
        var rgC = Assert.IsType<RadialGradient>(sRadCircle.MaskImage.Layers[1]);
        Assert.Equal(RadialShape.Circle, rgC.Shape);
        Assert.Equal(RadialSizeKeyword.FarthestCorner, rgC.Size);

        var sCon = engine.Resolve(con, rootStyle);
        Assert.Equal(3, sCon.MaskImage.Layers.Count);
        var cg = Assert.IsType<ConicGradient>(sCon.MaskImage.Layers[2]);
        Assert.Equal(90, cg.FromDegrees);

        // 规范边界：circle 不能带两个百分比半径（这是 CssGapReportTests 此前把 .mask-circle 与 .mask-radial-[100%_100%] 混用导致的非法值）
        Assert.False(IsValid("mask-image", "radial-gradient(circle 100% 100% at top, black 0%, transparent 100%)"));
    }
}
