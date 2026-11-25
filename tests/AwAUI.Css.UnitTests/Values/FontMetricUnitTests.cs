using AwAUI.Css.Cascade;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Cascade.CascadeTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>字体相对单位 ex / ch / cap / ic 与 rex / rch / rcap / ric（CSS Values 4 §6.1.1）：按真实字体度量换算、回退、缓存与失效。</summary>
public class FontMetricUnitTests
{
    /// <summary>
    /// 假的度量来源：serif 的 x-height 0.4em、「0」0.6em、cap 0.75em、「水」1.1em；其余族 0.5 / 0.5 / 0.7 / 1（与回退值相同的比例乘以 <see cref="Scale"/>）。
    /// 族名为 nocap 时 cap-height 缺失（回退到 ascent 0.9em），为 empty 时全部缺失。
    /// </summary>
    sealed class FakeMetrics : CssFontMetricsProvider
    {
        public int Calls;
        public double Scale = 1;

        public override CssFontMetrics GetMetrics(FontFamilyList families, float weight, CssFontStyle style, float fontSize)
        {
            Calls++;
            string first = families.Families.Count > 0 ? families.Families[0].Name : "";
            double s = fontSize * Scale * (weight >= 700 ? 1.5 : 1) * (style == CssFontStyle.Italic ? 2 : 1);
            return first switch
            {
                "serif" => new CssFontMetrics(0.4 * s, 0.6 * s, 0.75 * s, 1.1 * s, 0.9 * s),
                "nocap" => new CssFontMetrics(0.4 * s, 0.6 * s, double.NaN, double.NaN, 0.9 * s),
                "empty" => CssFontMetrics.Unknown,
                _ => new CssFontMetrics(0.5 * s, 0.5 * s, 0.7 * s, 1.0 * s, 0.9 * s),
            };
        }
    }

    static (StyleEngine Engine, FakeMetrics Metrics) Setup(string css)
    {
        var metrics = new FakeMetrics();
        var env = new CssEnvironment { FontMetrics = metrics };
        return (Engine(css, env: env), metrics);
    }

    static float Px(ComputedStyle s, string property) => float.Parse(s.Text(property).Replace("px", ""), System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2ex", 16)]
    [InlineData("2ch", 16)]
    [InlineData("1cap", 11.2)]
    [InlineData("1ic", 16)]
    [InlineData("1rex", 8)]
    [InlineData("calc(1ch + 1rch)", 16)]
    public void Without_metrics_units_use_spec_fallbacks(string value, double expected)
    {
        var s = ValueTestHelper.Compute("width", value);
        Assert.Equal(expected, Px(s, "width"), 3);
        Assert.Equal(ComputedStyleFlags.DependsOnFontMetrics, s.Flags & ComputedStyleFlags.DependsOnFontMetrics);
    }

    [Theory]
    [InlineData("width: 1ex", "width", 6.4)]                // serif x-height 0.4 × 16
    [InlineData("width: 1ch", "width", 9.6)]
    [InlineData("width: 1cap", "width", 12)]
    [InlineData("width: 1ic", "width", 17.6)]
    [InlineData("width: 2rex", "width", 16)]              // 根元素（未设字体族）按默认族：0.5 × 16 × 2
    [InlineData("line-height: 2ex", "line-height", 12.8)]  // line-height 也按本元素的字体
    [InlineData("letter-spacing: 1cap", "letter-spacing", 12)]
    public void Units_use_the_elements_first_available_font(string decl, string property, double expected)
    {
        var (engine, _) = Setup($"p {{ font-family: serif; {decl} }}");
        var p = new El("p");
        var map = ResolveTree(engine, new El("div").Add(p));
        Assert.Equal(expected, Px(map[p], property), 3);
        Assert.True((map[p].Flags & ComputedStyleFlags.DependsOnFontMetrics) != 0);
    }

    [Fact]
    public void Font_size_in_ex_uses_the_parent_font()
    {
        var (engine, _) = Setup("div { font-family: serif } p { font-family: sans; font-size: 2ex; width: 1ex }");
        var p = new El("p");
        var map = ResolveTree(engine, new El("div").Add(p));
        Assert.Equal(12.8f, map[p].FontSize, 3);            // 父元素 serif：0.4 × 16 × 2
        Assert.Equal(6.4, Px(map[p], "width"), 3);          // 本元素 sans：0.5 × 12.8
    }

    [Fact]
    public void Weight_and_style_select_the_metrics()
    {
        var (engine, _) = Setup("p { font-weight: bold; font-style: italic; width: 1ex }");
        var p = new El("p");
        var map = ResolveTree(engine, new El("div").Add(p));
        Assert.Equal(0.5 * 16 * 1.5 * 2, Px(map[p], "width"), 3);
    }

    [Fact]
    public void Root_units_use_the_root_font()
    {
        var (engine, _) = Setup(":root { font-family: serif; font-size: 20px; width: 1rex; height: 1ex } p { font-family: sans; width: 1rch; height: 1ch }");
        var p = new El("p");
        var root = new El("div").Add(p);
        var map = ResolveTree(engine, root);
        Assert.Equal(8, Px(map[root], "width"), 3);         // 根元素上非 font-size 的 rex 按自身字体：0.4 × 20
        Assert.Equal(12, Px(map[p], "width"), 3);           // 后代的 rch 按根字体 serif：0.6 × 20
        Assert.Equal(10, Px(map[p], "height"), 3);          // 自身 sans：0.5 × 20
    }

    [Fact]
    public void Root_units_in_root_font_size_use_the_initial_font()
    {
        var (engine, _) = Setup(":root { font-family: serif; font-size: 2rex }");
        var root = new El("div");
        Assert.Equal(16f, engine.Resolve(root, null).FontSize, 3);   // 初始字体（默认族）：0.5 × 16 × 2
    }

    [Fact]
    public void Missing_metrics_fall_back()
    {
        var (engine, _) = Setup(".a { font-family: nocap; width: 1cap; height: 1ic } .b { font-family: empty; width: 1ex; height: 1cap }");
        var a = new El("p", classes: "a");
        var b = new El("p", classes: "b");
        var map = ResolveTree(engine, new El("div").Add(a, b));
        Assert.Equal(0.9 * 16, Px(map[a], "width"), 3);     // cap 缺失：ascent
        Assert.Equal(16, Px(map[a], "height"), 3);          // ic 缺失：1em
        Assert.Equal(8, Px(map[b], "width"), 3);
        Assert.Equal(0.7 * 16, Px(map[b], "height"), 3);
    }

    [Fact]
    public void Metrics_are_cached_per_font_and_size()
    {
        var (engine, metrics) = Setup("p { width: 1ex } .big { font-size: 20px }");
        var root = new El("div");
        for (int i = 0; i < 40; i++) root.Add(new El("p", classes: i % 2 == 0 ? "big" : null));
        engine.MatchedCacheEnabled = false;
        ResolveTree(engine, root);
        Assert.Equal(2, metrics.Calls);
    }

    [Fact]
    public void Styles_without_metric_units_are_not_flagged_and_do_not_query_metrics()
    {
        var (engine, metrics) = Setup("p { width: 2em; font-family: serif }");
        var p = new El("p");
        var map = ResolveTree(engine, new El("div").Add(p));
        Assert.Equal(ComputedStyleFlags.None, map[p].Flags & ComputedStyleFlags.DependsOnFontMetrics);
        Assert.Equal(0, metrics.Calls);
        Assert.False(engine.FontMetricsChanged());
    }

    [Fact]
    public void Font_metrics_changes_invalidate_caches()
    {
        var (engine, metrics) = Setup(".row { width: 2ex }");
        var a = new El("p", classes: "row");
        var b = new El("p", classes: "row");
        var root = new El("div").Add(a, b);
        var rs = engine.Resolve(root, null);
        Assert.Equal(16, Px(engine.Resolve(a, rs), "width"), 3);
        // 字体加载后度量改变：缓存的度量与匹配结果都要作废
        metrics.Scale = 2;
        Assert.True(engine.FontMetricsChanged());
        long hits = engine.MatchedCacheHits;
        Assert.Equal(32, Px(engine.Resolve(b, rs), "width"), 3);
        Assert.Equal(hits, engine.MatchedCacheHits);
        Assert.Equal(32, Px(engine.Resolve(a, rs), "width"), 3);
    }

    [Fact]
    public void Root_font_change_requests_a_full_restyle_when_root_units_are_used()
    {
        var (engine, _) = Setup(":root.s { font-family: serif } p { width: 1rex }");
        var p = new El("p");
        var root = new El("div").Add(p);
        ResolveTree(engine, root);
        int generation = engine.InputGeneration;
        root.SetClasses("s");
        var rs = engine.Resolve(root, null);
        Assert.NotEqual(generation, engine.InputGeneration);
        Assert.Equal(6.4, Px(engine.Resolve(p, rs), "width"), 3);
    }

    [Theory]
    [InlineData("3cap", CssLengthUnit.Cap)]
    [InlineData("1.5IC", CssLengthUnit.Ic)]
    [InlineData("calc(1rex + 1px)", CssLengthUnit.Rex)]
    [InlineData("2rch", CssLengthUnit.Rch)]
    [InlineData("2rcap", CssLengthUnit.Rcap)]
    [InlineData("-1ric", CssLengthUnit.Ric)]
    public void New_units_parse_and_serialize(string value, CssLengthUnit unit)
    {
        Assert.True(ValueTestHelper.IsValid("margin-left", value), value);
        var text = CssLength.UnitText(unit);
        Assert.True(CssLength.TryParseUnit(text.ToUpperInvariant(), out var parsed));
        Assert.Equal(unit, parsed);
        Assert.True(new CssLength(1, unit).IsFontMetricRelative);
        Assert.True(new CssLength(1, unit).IsFontRelative);
        Assert.False(new CssLength(1, unit).IsAbsolute);
        Assert.Equal("2" + text, new CssLength(2, unit).ToString());
        Assert.False(new CssLength(1, CssLengthUnit.Em).IsFontMetricRelative);
    }
}
