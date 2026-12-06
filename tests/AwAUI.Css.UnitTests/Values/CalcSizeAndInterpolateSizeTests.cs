using AwAUI.Css.Animation;
using AwAUI.Css.Cascade;
using AwAUI.Css.UnitTests.Animation;
using AwAUI.Css.UnitTests.Cascade;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>CSS Values 5：<c>interpolate-size</c> 继承、<c>calc-size()</c> 解析/计算/序列化/插值，以及关键词尺寸过渡与关键帧动画。</summary>
public class CalcSizeAndInterpolateSizeTests
{
    static string ComputedText(string property, string value, string extraCss = "")
    {
        var el = new El("div");
        var style = CascadeTestHelper.One($"div {{ {extraCss} {property}: {value}; }}", el);
        return style.GetPropertyValueText(property)!;
    }

    // ================================================================ interpolate-size

    [Fact]
    public void Interpolate_size_initial_is_numeric_only_and_inherits()
    {
        Assert.Equal(CssInterpolateSize.NumericOnly, ComputedStyle.Initial.InterpolateSize);
        Assert.Equal("numeric-only", ComputedStyle.Initial.GetPropertyValueText("interpolate-size"));
        Assert.True(CssProperties.Get(CssPropertyId.InterpolateSize).Inherited);

        var root = new El("html");
        var mid = new El("div");
        var leaf = new El("span");
        var overrideEl = new El("p");
        root.Add(mid);
        mid.Add(leaf);
        mid.Add(overrideEl);

        const string css = """
            html { interpolate-size: allow-keywords; }
            p { interpolate-size: numeric-only; }
            """;
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(css));
        var rootStyle = engine.Resolve(root, null);
        var midStyle = engine.Resolve(mid, rootStyle);
        var leafStyle = engine.Resolve(leaf, midStyle);
        var overrideStyle = engine.Resolve(overrideEl, midStyle);

        Assert.Equal(CssInterpolateSize.AllowKeywords, rootStyle.InterpolateSize);
        Assert.Equal(CssInterpolateSize.AllowKeywords, midStyle.InterpolateSize);
        Assert.Equal(CssInterpolateSize.AllowKeywords, leafStyle.InterpolateSize);
        Assert.Equal("allow-keywords", leafStyle.GetPropertyValueText("interpolate-size"));
        Assert.Equal(CssInterpolateSize.NumericOnly, overrideStyle.InterpolateSize);
        Assert.Equal("numeric-only", overrideStyle.GetPropertyValueText("interpolate-size"));
    }

    [Fact]
    public void Interpolate_size_rejects_invalid_values_and_supports_feature_query()
    {
        Assert.Equal("numeric-only", ComputedText("interpolate-size", "invalid-keyword"));
        Assert.Equal("numeric-only", ComputedText("interpolate-size", "10px"));

        var el = new El("div");
        var style = CascadeTestHelper.One("""
            @supports (interpolate-size: allow-keywords) { div { opacity: 0.5; } }
            @supports (interpolate-size: bogus) { div { opacity: 0.1; } }
            @supports (height: calc-size(auto, size + 10px)) { div { z-index: 7; } }
            """, el);
        Assert.Equal(0.5f, style.Opacity);
        Assert.Equal(7, style.ZIndex.Value);
    }

    // ================================================================ calc-size() parsing & computation

    [Theory]
    [InlineData("height", "calc-size(auto, size)", "calc-size(auto, size)")]
    [InlineData("height", "calc-size(auto)", "calc-size(auto, size)")]
    [InlineData("height", "calc-size(auto, size + 10px)", "calc-size(auto, size + 10px)")]
    [InlineData("height", "calc-size(auto, size - 20px)", "calc-size(auto, size - 20px)")]
    [InlineData("height", "calc-size(auto, size * 0.5)", "calc-size(auto, size * 0.5)")]
    [InlineData("height", "calc-size(auto, size / 2)", "calc-size(auto, size * 0.5)")]
    [InlineData("width", "calc-size(min-content, size * 2)", "calc-size(min-content, size * 2)")]
    [InlineData("width", "calc-size(max-content)", "calc-size(max-content, size)")]
    [InlineData("width", "calc-size(fit-content, size + 10px)", "calc-size(fit-content, size + 10px)")]
    [InlineData("min-width", "calc-size(min-content, size + 5px)", "calc-size(min-content, size + 5px)")]
    [InlineData("min-height", "calc-size(auto, size * 0.5)", "calc-size(auto, size * 0.5)")]
    [InlineData("max-width", "calc-size(max-content, size - 10px)", "calc-size(max-content, size - 10px)")]
    [InlineData("max-height", "calc-size(fit-content, size + 20px)", "calc-size(fit-content, size + 20px)")]
    [InlineData("flex-basis", "calc-size(content, size + 10px)", "calc-size(content, size + 10px)")]
    [InlineData("flex-basis", "calc-size(auto, size * 0.5)", "calc-size(auto, size * 0.5)")]
    [InlineData("width", "calc-size(100px, size + 20px)", "calc-size(100px, size + 20px)")]
    [InlineData("width", "calc-size(50%, size * 0.5)", "calc-size(50%, size * 0.5)")]
    [InlineData("width", "calc-size(any, 120px)", "calc-size(any, 120px)")]
    [InlineData("width", "calc-size(any, 50% + 10px)", "calc-size(any, 50% + 10px)")]
    [InlineData("height", "calc-size(calc-size(auto, size + 10px), size * 0.5)", "calc-size(auto, size * 0.5 + 5px)")]
    [InlineData("height", "calc-size(auto, min(size, 200px))", "calc-size(auto, min(size, 200px))")]
    [InlineData("height", "calc-size(auto, clamp(20px, size, 200px))", "calc-size(auto, clamp(20px, size, 200px))")]
    public void Calc_size_parses_computes_and_serializes(string property, string input, string expected)
    {
        var actual = ComputedText(property, input);
        Assert.Equal(expected, actual);
        // Round-trip: re-parsing computed text yields the exact same computed text
        Assert.Equal(expected, ComputedText(property, actual));
    }

    [Fact]
    public void Calc_size_resolves_relative_units_and_marks_viewport_dependency()
    {
        Assert.Equal("calc-size(auto, size + 40px)", ComputedText("height", "calc-size(auto, size + 2em)", "font-size: 20px;"));
        Assert.Equal("calc-size(40px, size + 10px)", ComputedText("width", "calc-size(2em, size + 10px)", "font-size: 20px;"));

        var el = new El("div");
        var style = CascadeTestHelper.One("div { width: calc-size(auto, size + 10vw); }", el);
        Assert.True((style.Flags & ComputedStyleFlags.DependsOnViewport) != 0);
    }

    [Fact]
    public void Calc_size_works_in_flex_and_logical_shorthands()
    {
        var el = new El("div");
        var style = CascadeTestHelper.One("div { flex: 1 0 calc-size(auto, size + 16px); block-size: calc-size(auto, size * 0.5); }", el);
        Assert.Equal("calc-size(auto, size + 16px)", style.GetPropertyValueText("flex-basis"));
        Assert.Equal("calc-size(auto, size * 0.5)", style.GetPropertyValueText("height"));
    }

    [Theory]
    [InlineData("width", "calc-size(any, size)", "auto")]
    [InlineData("width", "calc-size(any, size + 10px)", "auto")]
    [InlineData("width", "calc-size(any)", "auto")]
    [InlineData("max-width", "calc-size(auto, size)", "none")]
    [InlineData("max-height", "calc-size(none, size)", "none")]
    [InlineData("width", "calc-size(content, size)", "auto")]
    [InlineData("margin-left", "calc-size(auto, size + 10px)", "0px")]
    [InlineData("top", "calc-size(auto, size)", "auto")]
    [InlineData("width", "calc(size + 10px)", "auto")]
    [InlineData("width", "calc-size(auto, calc-size(auto, size))", "auto")]
    [InlineData("width", "calc-size(auto, 2)", "auto")]
    [InlineData("width", "calc-size(auto, size * size)", "auto")]
    [InlineData("width", "calc-size(auto, size, 10px)", "auto")]
    public void Calc_size_rejects_invalid_syntax_and_disallowed_properties(string property, string invalidValue, string expectedInitial)
    {
        Assert.Equal(expectedInitial, ComputedText(property, invalidValue));
    }

    // ================================================================ Interpolation

    [Fact]
    public void Keyword_interpolation_requires_allow_keywords_unless_calc_size_is_used()
    {
        var zero = AnimationTestHelper.Computed("height", "0px");
        var auto = AnimationTestHelper.Computed("height", "auto");
        var calcAuto = AnimationTestHelper.Computed("height", "calc-size(auto, size)");
        var calcAnyZero = AnimationTestHelper.Computed("height", "calc-size(any, 0px)");

        // Default numeric-only: 0px <-> auto is NOT smooth (backwards compatible)
        Assert.False(CssInterpolation.Interpolate(CssPropertyId.Height, zero, auto, 0.5, CssInterpolateSize.NumericOnly, out _));

        // allow-keywords: 0px <-> auto interpolates smoothly via calc-size(auto, size * 0.5)
        Assert.True(CssInterpolation.Interpolate(CssPropertyId.Height, zero, auto, 0.5, CssInterpolateSize.AllowKeywords, out var mid));
        Assert.Equal("calc-size(auto, size * 0.5)", AnimationTestHelper.Text("height", mid));

        // Explicit calc-size(): interpolates even with numeric-only
        Assert.True(CssInterpolation.Interpolate(CssPropertyId.Height, zero, calcAuto, 0.25, CssInterpolateSize.NumericOnly, out var q));
        Assert.Equal("calc-size(auto, size * 0.25)", AnimationTestHelper.Text("height", q));

        Assert.True(CssInterpolation.Interpolate(CssPropertyId.Height, calcAnyZero, auto, 0.75, CssInterpolateSize.NumericOnly, out var tq));
        Assert.Equal("calc-size(auto, size * 0.75)", AnimationTestHelper.Text("height", tq));
    }

    [Fact]
    public void Keyword_interpolation_handles_length_percentage_and_rejects_incompatible_pairs()
    {
        var len = AnimationTestHelper.Computed("width", "40px");
        var pct = AnimationTestHelper.Computed("width", "50%");
        var minC = AnimationTestHelper.Computed("width", "min-content");
        var maxC = AnimationTestHelper.Computed("width", "max-content");
        var fitC = AnimationTestHelper.Computed("width", "fit-content");
        var calcLen = AnimationTestHelper.Computed("width", "calc-size(100px, size)");
        var calcAuto = AnimationTestHelper.Computed("width", "calc-size(auto, size)");

        Assert.True(CssInterpolation.Interpolate(CssPropertyId.Width, len, maxC, 0.5, CssInterpolateSize.AllowKeywords, out var r1));
        Assert.Equal("calc-size(max-content, size * 0.5 + 20px)", AnimationTestHelper.Text("width", r1));

        Assert.True(CssInterpolation.Interpolate(CssPropertyId.Width, pct, minC, 0.5, CssInterpolateSize.AllowKeywords, out var r2));
        Assert.Equal("calc-size(min-content, size * 0.5 + 25%)", AnimationTestHelper.Text("width", r2));

        Assert.True(CssInterpolation.Interpolate(CssPropertyId.Width, len, fitC, 0.5, CssInterpolateSize.AllowKeywords, out var r3));
        Assert.Equal("calc-size(fit-content, size * 0.5 + 20px)", AnimationTestHelper.Text("width", r3));

        // Length basis calc-size canonicalizes to any and interpolates with auto basis
        Assert.True(CssInterpolation.Interpolate(CssPropertyId.Width, calcLen, calcAuto, 0.5, CssInterpolateSize.NumericOnly, out var r4));
        Assert.Equal("calc-size(auto, size * 0.5 + 50px)", AnimationTestHelper.Text("width", r4));

        // Different intrinsic keywords cannot interpolate
        Assert.False(CssInterpolation.Interpolate(CssPropertyId.Width, minC, maxC, 0.5, CssInterpolateSize.AllowKeywords, out _));

        // max-height: none is not a sizing keyword
        var none = AnimationTestHelper.Computed("max-height", "none");
        var mhZero = AnimationTestHelper.Computed("max-height", "0px");
        Assert.False(CssInterpolation.Interpolate(CssPropertyId.MaxHeight, mhZero, none, 0.5, CssInterpolateSize.AllowKeywords, out _));

        // margin-left: auto does not participate in interpolate-size
        var mZero = AnimationTestHelper.Computed("margin-left", "0px");
        var mAuto = AnimationTestHelper.Computed("margin-left", "auto");
        Assert.False(CssInterpolation.Interpolate(CssPropertyId.MarginLeft, mZero, mAuto, 0.5, CssInterpolateSize.AllowKeywords, out _));
    }

    // ================================================================ Transitions & @keyframes

    [Fact]
    public void Transition_height_zero_to_auto_with_inherited_allow_keywords_and_reversal()
    {
        const string css = """
            html { interpolate-size: allow-keywords; }
            .box { height: 0px; transition: height 1s linear; }
            .box.open { height: auto; }
            """;
        var h = new AnimationHarness(css, "box");
        h.Resolve(0);
        Assert.Equal("0px", h.Text("height"));

        h.SetClasses("box open", 0);
        Assert.Equal("0px", h.Text("height"));
        Assert.NotNull(h.State);

        h.Tick(0.5);
        Assert.Equal("calc-size(auto, size * 0.5)", h.Text("height"));

        // Reverse mid-way: shortened duration 0.5s, flat expression without nesting
        h.SetClasses("box", 0.5);
        Assert.Equal("calc-size(auto, size * 0.5)", h.Text("height"));
        h.Tick(0.75);
        Assert.Equal("calc-size(auto, size * 0.25)", h.Text("height"));
        h.Tick(1.0);
        Assert.Equal("0px", h.Text("height"));
        Assert.True(h.State!.IsEmpty);
    }

    [Fact]
    public void Transition_height_zero_to_auto_stays_discrete_under_default_numeric_only()
    {
        const string css = """
            .box { height: 0px; transition: height 1s linear; }
            .box.open { height: auto; }
            """;
        var h = new AnimationHarness(css, "box");
        h.Resolve(0);
        h.SetClasses("box open", 0);
        Assert.Equal("auto", h.Text("height"));
        Assert.Null(h.State);
    }

    [Fact]
    public void Transition_explicit_calc_size_works_under_default_numeric_only()
    {
        const string css = """
            .box { height: 0px; transition: height 1s linear; }
            .box.open { height: calc-size(auto, size); }
            """;
        var h = new AnimationHarness(css, "box");
        h.Resolve(0);
        h.SetClasses("box open", 0);
        h.Tick(0.5);
        Assert.Equal("calc-size(auto, size * 0.5)", h.Text("height"));
        h.Tick(1.0);
        Assert.Equal("calc-size(auto, size)", h.Text("height"));
    }

    [Fact]
    public void Keyframes_animation_interpolates_height_zero_to_auto_when_allow_keywords()
    {
        const string css = """
            @keyframes expand { from { height: 0px; } to { height: auto; } }
            .anim { interpolate-size: allow-keywords; animation: expand 1s linear; }
            .numeric { animation: expand 1s linear; }
            """;
        var h = new AnimationHarness(css, "anim");
        h.Resolve(0);
        Assert.Equal("0px", h.Text("height"));
        h.Tick(0.5);
        Assert.Equal("calc-size(auto, size * 0.5)", h.Text("height"));
        h.Tick(1.0);
        Assert.Equal("auto", h.Text("height"));

        // Without allow-keywords, keyframes fall back to discrete (0.25 -> 0px, 0.75 -> auto)
        var h2 = new AnimationHarness(css, "numeric");
        h2.Resolve(0);
        h2.Tick(0.25);
        Assert.Equal("0px", h2.Text("height"));
        h2.Tick(0.75);
        Assert.Equal("auto", h2.Text("height"));
    }
}
