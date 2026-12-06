using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>
/// CSS Box Alignment 3 溢出保护修饰符（<c>safe</c>/<c>unsafe</c>）、基线修饰符（<c>first baseline</c>/<c>last baseline</c>）
/// 与 CSS Grid 2 <c>subgrid [ &lt;line-name-list&gt; ]?</c> 的解析、计算值、序列化与向后兼容性测试。
/// </summary>
public class BoxAlignmentAndSubgridTests
{
    // ================= Box Alignment: safe / unsafe & first / last baseline =================

    [Theory]
    [InlineData("justify-content", "safe center", "safe center")]
    [InlineData("justify-content", "unsafe center", "unsafe center")]
    [InlineData("justify-content", "safe flex-end", "safe flex-end")]
    [InlineData("justify-content", "unsafe flex-start", "unsafe flex-start")]
    [InlineData("justify-content", "safe start", "safe start")]
    [InlineData("justify-content", "safe end", "safe end")]
    [InlineData("justify-content", "safe left", "safe left")]
    [InlineData("justify-content", "unsafe right", "unsafe right")]
    [InlineData("justify-content", "baseline", "baseline")]
    [InlineData("justify-content", "first baseline", "baseline")]
    [InlineData("justify-content", "last baseline", "last baseline")]
    [InlineData("align-content", "safe center", "safe center")]
    [InlineData("align-content", "unsafe end", "unsafe end")]
    [InlineData("align-content", "safe flex-end", "safe flex-end")]
    [InlineData("align-content", "first baseline", "baseline")]
    [InlineData("align-content", "last baseline", "last baseline")]
    [InlineData("align-items", "safe center", "safe center")]
    [InlineData("align-items", "unsafe flex-end", "unsafe flex-end")]
    [InlineData("align-items", "safe self-end", "safe self-end")]
    [InlineData("align-items", "first baseline", "baseline")]
    [InlineData("align-items", "last baseline", "last baseline")]
    [InlineData("align-self", "safe center", "safe center")]
    [InlineData("align-self", "unsafe start", "unsafe start")]
    [InlineData("align-self", "safe self-start", "safe self-start")]
    [InlineData("align-self", "first baseline", "baseline")]
    [InlineData("align-self", "last baseline", "last baseline")]
    [InlineData("justify-items", "safe center", "safe center")]
    [InlineData("justify-items", "safe end", "safe end")]
    [InlineData("justify-items", "unsafe left", "unsafe left")]
    [InlineData("justify-items", "safe right", "safe right")]
    [InlineData("justify-items", "first baseline", "baseline")]
    [InlineData("justify-items", "last baseline", "last baseline")]
    [InlineData("justify-self", "safe center", "safe center")]
    [InlineData("justify-self", "safe flex-end", "safe flex-end")]
    [InlineData("justify-self", "unsafe self-end", "unsafe self-end")]
    [InlineData("justify-self", "first baseline", "baseline")]
    [InlineData("justify-self", "last baseline", "last baseline")]
    public void Alignment_modifiers_parse_and_round_trip(string prop, string value, string expected)
    {
        Assert.True(IsValid(prop, value), $"{prop}: {value}");
        string text = Text(prop, value);
        Assert.Equal(expected, text);
        // 往返解析保持一致
        Assert.Equal(expected, Text(prop, text));
    }

    [Theory]
    [InlineData("justify-content", "safe normal")]
    [InlineData("justify-content", "safe stretch")]
    [InlineData("justify-content", "safe space-between")]
    [InlineData("justify-content", "unsafe space-around")]
    [InlineData("justify-content", "safe space-evenly")]
    [InlineData("justify-content", "safe baseline")]
    [InlineData("justify-content", "safe last baseline")]
    [InlineData("justify-content", "center safe")]
    [InlineData("justify-content", "safe")]
    [InlineData("justify-content", "unsafe")]
    [InlineData("justify-content", "first")]
    [InlineData("justify-content", "last")]
    [InlineData("justify-content", "first center")]
    [InlineData("justify-content", "last end")]
    [InlineData("justify-content", "last-baseline")]
    [InlineData("justify-content", "baseline last")]
    [InlineData("align-content", "safe left")]
    [InlineData("align-content", "safe right")]
    [InlineData("align-content", "safe space-between")]
    [InlineData("align-content", "safe normal")]
    [InlineData("align-items", "safe normal")]
    [InlineData("align-items", "safe stretch")]
    [InlineData("align-items", "safe left")]
    [InlineData("align-items", "safe baseline")]
    [InlineData("align-items", "last-baseline")]
    [InlineData("align-self", "safe auto")]
    [InlineData("align-self", "safe normal")]
    [InlineData("align-self", "safe stretch")]
    [InlineData("justify-items", "safe legacy")]
    [InlineData("justify-items", "safe normal")]
    [InlineData("justify-items", "safe stretch")]
    [InlineData("justify-self", "safe auto")]
    [InlineData("justify-self", "safe normal")]
    [InlineData("justify-self", "safe stretch")]
    public void Invalid_alignment_modifiers_are_rejected(string prop, string value) =>
        Assert.False(IsValid(prop, value), $"{prop}: {value}");

    [Fact]
    public void Alignment_enums_preserve_backward_compatibility_and_expose_flags()
    {
        var jc = Compute("justify-content", "safe center").JustifyContent;
        Assert.Equal(CssJustifyContent.Center | CssJustifyContent.Safe, jc);
        Assert.True(CssAlignment.IsSafe(jc));
        Assert.False(CssAlignment.IsUnsafe(jc));
        Assert.Equal(CssJustifyContent.Center, CssAlignment.Position(jc));

        var jcUnsafe = Compute("justify-content", "unsafe end").JustifyContent;
        Assert.Equal(CssJustifyContent.End | CssJustifyContent.Unsafe, jcUnsafe);
        Assert.True(CssAlignment.IsUnsafe(jcUnsafe));
        Assert.Equal(CssJustifyContent.End, CssAlignment.Position(jcUnsafe));

        var plain = Compute("justify-content", "center").JustifyContent;
        Assert.Equal(CssJustifyContent.Center, plain);
        Assert.Equal(CssAlignmentOverflow.Default, CssAlignment.GetOverflow(plain));

        Assert.Equal(CssAlignItems.Baseline, Compute("align-items", "first baseline").AlignItems);
        Assert.Equal(CssAlignItems.LastBaseline, Compute("align-items", "last baseline").AlignItems);
        Assert.Equal(CssAlignSelf.LastBaseline, Compute("align-self", "last baseline").AlignSelf);
        Assert.Equal(CssJustifyItems.LastBaseline, Compute("justify-items", "last baseline").JustifyItems);
        Assert.Equal(CssJustifySelf.LastBaseline, Compute("justify-self", "last baseline").JustifySelf);
    }

    [Fact]
    public void Place_shorthands_support_safe_unsafe_and_baseline_modifiers()
    {
        var pc1 = Compute("place-content", "safe center");
        Assert.Equal("safe center", pc1.GetPropertyValueText("align-content"));
        Assert.Equal("safe center", pc1.GetPropertyValueText("justify-content"));

        var pc2 = Compute("place-content", "last baseline safe end");
        Assert.Equal("last baseline", pc2.GetPropertyValueText("align-content"));
        Assert.Equal("safe end", pc2.GetPropertyValueText("justify-content"));

        var pi = Compute("place-items", "last baseline unsafe center");
        Assert.Equal(CssAlignItems.LastBaseline, pi.AlignItems);
        Assert.Equal(CssJustifyItems.Center | CssJustifyItems.Unsafe, pi.JustifyItems);

        var ps = Compute("place-self", "safe end");
        Assert.Equal(CssAlignSelf.End | CssAlignSelf.Safe, ps.AlignSelf);
        Assert.Equal(CssJustifySelf.End | CssJustifySelf.Safe, ps.JustifySelf);

        Assert.False(IsValid("place-content", "safe center safe"));
        Assert.False(IsValid("place-items", "safe stretch"));
        Assert.False(IsValid("place-self", "safe auto"));
    }

    [Fact]
    public void Alignment_modifiers_work_with_var_substitution()
    {
        var s = Compute("justify-content", "var(--jc)", extra: "--jc: safe center;");
        Assert.Equal("safe center", s.GetPropertyValueText("justify-content"));
        var a = Compute("align-items", "var(--ai)", extra: "--ai: last baseline;");
        Assert.Equal("last baseline", a.GetPropertyValueText("align-items"));
    }

    // ================= CSS Grid 2: subgrid =================

    [Theory]
    [InlineData("subgrid", "subgrid")]
    [InlineData("SUBGRID", "subgrid")]
    [InlineData("subgrid [a] [b] [c]", "subgrid [a] [b] [c]")]
    [InlineData("subgrid [] [b c] []", "subgrid [] [b c] []")]
    [InlineData("subgrid [start] repeat(2, [a] [b]) [end]", "subgrid [start] repeat(2, [a] [b]) [end]")]
    [InlineData("subgrid repeat(auto-fill, [col])", "subgrid repeat(auto-fill, [col])")]
    [InlineData("subgrid [s] repeat(auto-fill, [x] [y]) [e]", "subgrid [s] repeat(auto-fill, [x] [y]) [e]")]
    [InlineData("subgrid repeat(1000000, [a])", "subgrid repeat(10000, [a])")]
    public void Subgrid_track_list_parses_and_round_trips(string value, string expected)
    {
        foreach (var prop in new[] { "grid-template-columns", "grid-template-rows" })
        {
            Assert.True(IsValid(prop, value), $"{prop}: {value}");
            string text = Text(prop, value);
            Assert.Equal(expected, text);
            Assert.Equal(expected, Text(prop, text));
        }
    }

    [Theory]
    [InlineData("subgrid 100px")]
    [InlineData("subgrid auto")]
    [InlineData("subgrid [a] 1fr")]
    [InlineData("subgrid repeat(2, 100px)")]
    [InlineData("subgrid repeat(auto-fit, [a])")]
    [InlineData("subgrid repeat(auto-fill, [a]) repeat(auto-fill, [b])")]
    [InlineData("subgrid repeat(0, [a])")]
    [InlineData("subgrid repeat(-1, [a])")]
    [InlineData("subgrid repeat(2, )")]
    [InlineData("subgrid repeat(2, repeat(2, [a]))")]
    [InlineData("subgrid [span]")]
    [InlineData("subgrid [auto]")]
    [InlineData("subgrid none")]
    public void Invalid_subgrid_values_are_rejected(string value)
    {
        Assert.False(IsValid("grid-template-columns", value), value);
        Assert.False(IsValid("grid-template-rows", value), value);
    }

    [Fact]
    public void Subgrid_computed_value_equality_and_shorthands()
    {
        var s = Compute("grid-template-columns", "subgrid");
        Assert.True(s.GridTemplateColumns.IsSubgrid);
        Assert.False(s.GridTemplateColumns.IsNone);
        Assert.NotEqual(CssGridTrackList.None, s.GridTemplateColumns);
        Assert.Equal(CssGridTrackList.Subgrid, s.GridTemplateColumns);

        var named1 = Compute("grid-template-columns", "subgrid [a] repeat(auto-fill, [b] [c])").GridTemplateColumns;
        var named2 = Compute("grid-template-columns", "subgrid [a] repeat(auto-fill, [b] [c])").GridTemplateColumns;
        Assert.True(named1.IsSubgrid);
        Assert.Equal(named1, named2);
        Assert.Equal(named1.GetHashCode(), named2.GetHashCode());
        Assert.NotEqual(CssGridTrackList.Subgrid, named1);

        // grid-template / grid 简写
        var gt = Compute("grid-template", "subgrid [r1] [r2] / subgrid [c1]");
        Assert.Equal("subgrid [r1] [r2]", gt.GetPropertyValueText("grid-template-rows"));
        Assert.Equal("subgrid [c1]", gt.GetPropertyValueText("grid-template-columns"));

        var g = Compute("grid", "subgrid / 100px 1fr");
        Assert.Equal("subgrid", g.GetPropertyValueText("grid-template-rows"));
        Assert.Equal("100px 1fr", g.GetPropertyValueText("grid-template-columns"));

        // grid-auto-* 与 grid: auto-flow 拒绝 subgrid
        Assert.False(IsValid("grid-auto-columns", "subgrid"));
        Assert.False(IsValid("grid-auto-rows", "subgrid"));
        Assert.False(IsValid("grid", "auto-flow / subgrid"));
        Assert.False(IsValid("grid", "subgrid / auto-flow"));

        // var() 代入
        var sv = Compute("grid-template-columns", "var(--sub)", extra: "--sub: subgrid [a] [b];");
        Assert.Equal("subgrid [a] [b]", sv.GetPropertyValueText("grid-template-columns"));
    }
}
