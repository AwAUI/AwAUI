using System.Text;
using AwAUI.Css.Animation;
using AwAUI.Css.Cascade;
using AwAUI.Css.Media;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Cascade;

/// <summary>
/// 匹配结果缓存（StyleEngine.MatchedCache）：开启缓存与关闭缓存的计算结果必须完全相同。
/// 随机的树与样式表覆盖结构伪类、兄弟组合子、:has()、属性选择器、状态、内联样式、dir 属性、content: attr()、
/// 自定义属性、!important、@layer、@media、视口单位与 env()，以及 @scope（作用域近似度）、attr()（非 content 属性、自定义属性）、
/// 字体度量单位（ex / ch / cap / ic / rex）与系统颜色，并在两遍之间改变类名、状态、属性、环境、强调色、强制颜色与字体度量。
/// </summary>
public class MatchedCacheTests
{
    [Fact]
    public void Saturated_sets_preserve_the_correct_declarations_across_eviction_and_invalidation()
    {
        const int count = 4608; // 超过最大表；从正、反两个方向经过满组和溢出槽。
        var css = new StringBuilder();
        var root = new El("body");
        var items = new El[count];
        for (int i = 0; i < count; i++)
        {
            css.Append(".c").Append(i).Append("{width:").Append(i + 1).Append("px}");
            items[i] = new El("div", classes: "c" + i);
            root.Add(items[i]);
        }
        var engine = CascadeTestHelper.Engine(css.ToString());
        var parent = engine.Resolve(root, null);
        for (int i = 0; i < count; i++) Assert.Equal(i + 1f, engine.Resolve(items[i], parent).Width.Value.Length);
        long hits = engine.MatchedCacheHits;
        for (int i = count - 1; i >= 0; i--) Assert.Equal(i + 1f, engine.Resolve(items[i], parent).Width.Value.Length);
        Assert.True(engine.MatchedCacheHits > hits);
        engine.AddStyleSheet(StyleSheet.Parse("div { width: 37px !important }"));
        for (int i = 0; i < count; i++) Assert.Equal(37f, engine.Resolve(items[i], parent).Width.Value.Length);
    }

    static readonly string[] Selectors =
    [
        ".a", ".b", ".c", "div", "span", "li", "*", ".a > .b", ".a .c", ".b + .c", ".a ~ .d", ":first-child", "li:nth-child(2n)",
        ".c:has(> .a)", ":has(.d)", "[data-x]", "[data-x=\"1\"]", ":hover", ".d:last-child", ":empty", ":dir(rtl)", ":not(.a)",
        "div:is(.b, .c)", ".a:focus", "span.b", ".x",
    ];

    static readonly string[] Declarations =
    [
        "color: red", "color: blue", "width: 10px", "width: 5vw", "padding: 1em", "font-size: 120%", "font-size: 2rem",
        "--x: 3px", "--y: var(--x)", "margin-left: var(--x, 1px)", "margin-top: env(safe-area-inset-top, 2px)",
        "content: attr(data-x)", "direction: rtl", "padding-inline-start: 4px", "border: 1px solid", "background-color: inherit",
        "display: flex", "color: green !important", "line-height: 2", "opacity: .5", "--z: calc(var(--x) * 2)", "height: var(--z)",
        "font-size: var(--fs, 13px)", "--fs: 17px", "transition: color 1s", "margin-right: 2vh", "letter-spacing: .1em",
        "background-color: light-dark(red, blue)", "color: light-dark(currentColor, green)", "color-scheme: dark", "color-scheme: light dark",
        "--ld: light-dark(teal, navy)", "border-top-color: var(--ld)",
        "width: attr(data-x px, 3px)", "--ax: attr(data-x)", "margin-bottom: attr(data-x type(<length>), 2px)", "z-index: attr(data-x integer, 4)",
        "padding-left: 2ex", "margin-bottom: 1rch", "letter-spacing: 1cap", "text-indent: 1ic", "--fx: 1ch", "border-left-width: var(--fx)",
        "color: CanvasText", "background-color: color-mix(in srgb, Canvas, red)", "outline-color: AccentColor", "--sc: light-dark(Mark, Field)",
    ];

    /// <summary>字体度量来源：族名决定比例，<see cref="Scale"/> 模拟字体加载后度量变化。</summary>
    sealed class FakeMetrics : CssFontMetricsProvider
    {
        public double Scale = 1;

        public override CssFontMetrics GetMetrics(FontFamilyList families, float weight, CssFontStyle style, float fontSize)
        {
            double s = fontSize * Scale * (families.Families.Count > 0 && families.Families[0].Name == "serif" ? 0.8 : 1);
            return new CssFontMetrics(0.45 * s, 0.55 * s, 0.7 * s, 1.05 * s, 0.9 * s);
        }
    }

    static string RandomCss(Random rng)
    {
        var sb = new StringBuilder();
        int rules = 8 + rng.Next(14);
        for (int i = 0; i < rules; i++)
        {
            string sel = Selectors[rng.Next(Selectors.Length)];
            if (rng.Next(4) == 0) sel += ", " + Selectors[rng.Next(Selectors.Length)];
            var decls = string.Join("; ", Enumerable.Range(0, 1 + rng.Next(4)).Select(_ => Declarations[rng.Next(Declarations.Length)]));
            string rule = $"{sel} {{ {decls} }}";
            rule = rng.Next(11) switch
            {
                0 => $"@layer l{rng.Next(2)} {{ {rule} }}",
                1 => $"@media (min-width: {rng.Next(2) * 500}px) {{ {rule} }}",
                2 => $"@scope (.{(char)('a' + rng.Next(4))}) {{ {rule} }}",
                3 => $"@scope (.a, .b) to (.{(char)('c' + rng.Next(2))}) {{ {rule} }}",
                4 => $"@scope (.c) {{ {decls}; :scope > * {{ {decls} }} }}",
                _ => rule,
            };
            sb.AppendLine(rule);
        }
        return sb.ToString();
    }

    static El RandomTree(Random rng, int depth)
    {
        var tags = new[] { "div", "span", "li", "p" };
        var classes = new[] { "a", "b", "c", "d", "x" };
        var el = new El(tags[rng.Next(tags.Length)], classes: string.Join(" ", classes.Where(_ => rng.Next(3) == 0)));
        if (rng.Next(5) == 0) el.Attr("data-x", rng.Next(2).ToString());
        if (rng.Next(6) == 0) el.Style(rng.Next(2) == 0 ? "font-family: serif" : "font-size: 11px");
        if (rng.Next(12) == 0) el.Attr("dir", rng.Next(2) == 0 ? "rtl" : "ltr");
        if (rng.Next(10) == 0) el.Style(rng.Next(2) == 0 ? "color: purple" : "--x: 9px");
        if (rng.Next(6) == 0) el.State = PseudoStates.Hover;
        if (rng.Next(4) == 0) el.Text = "t";
        if (depth > 0)
        {
            int n = rng.Next(5);
            for (int i = 0; i < n; i++) el.Add(RandomTree(new Random(rng.Next()), depth - 1));
        }
        return el;
    }

    static IEnumerable<El> Walk(El root)
    {
        yield return root;
        foreach (var c in root.Children)
            foreach (var d in Walk(c)) yield return d;
    }

    /// <summary>自顶向下解析（像 UI 那样把结果存为元素的当前样式）；<paramref name="levels"/> 时走动画引擎的入口并收集层级。</summary>
    static List<(ComputedStyle Style, string Levels)> ResolveAll(StyleEngine engine, El root, bool levels)
    {
        var result = new List<(ComputedStyle, string)>();
        var sink = new CascadeLevelSink();
        void Visit(El el, ComputedStyle? parent)
        {
            var s = levels ? engine.ResolveForAnimation(el, parent, PseudoElementKind.None, false, sink, null) : engine.Resolve(el, parent);
            el.Style0 = s;
            result.Add((s, levels ? string.Join(",", sink.AboveAnimation) + "|" + string.Join(",", sink.AboveTransition) : ""));
            foreach (var c in el.Children) Visit(c, s);
        }
        Visit(root, null);
        return result;
    }

    static string Customs(ComputedStyle s) => string.Join(";", s.CustomProperties.Enumerate().Select(kv => kv.Key + ":" + kv.Value));

    static void AssertSameStyles(List<(ComputedStyle Style, string Levels)> expected, List<(ComputedStyle Style, string Levels)> actual, string what)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            var (e, el) = expected[i];
            var (a, al) = actual[i];
            var diff = ComputedStyle.Diff(e, a) & ~StyleDifference.CustomProperties;
            Assert.True(diff == StyleDifference.None, $"{what}: element {i} differs ({diff})");
            Assert.Equal(Customs(e), Customs(a));
            Assert.Equal(e.Flags, a.Flags);
            Assert.Equal(e.RootFontSize, a.RootFontSize);
            Assert.Equal(el, al);
        }
    }

    public static IEnumerable<object[]> Seeds => Enumerable.Range(0, 150).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Cached_results_match_uncached_results(int seed)
    {
        var rng = new Random(seed * 131 + 7);
        string css = RandomCss(rng);
        int treeSeed = rng.Next();
        bool levels = seed % 2 == 0;
        var cachedMetrics = new FakeMetrics();
        var plainMetrics = new FakeMetrics();
        var cachedEnv = new CssEnvironment(new MediaEnvironment { Width = 800, Height = 600 }) { FontMetrics = cachedMetrics };
        var plainEnv = new CssEnvironment(new MediaEnvironment { Width = 800, Height = 600 }) { FontMetrics = plainMetrics };
        var cached = new StyleEngine(cachedEnv);
        var plain = new StyleEngine(plainEnv) { MatchedCacheEnabled = false };
        cached.AddStyleSheet(StyleSheet.Parse(css));
        plain.AddStyleSheet(StyleSheet.Parse(css));
        var t1 = RandomTree(new Random(treeSeed), 4);
        var t2 = RandomTree(new Random(treeSeed), 4);

        AssertSameStyles(ResolveAll(plain, t1, levels), ResolveAll(cached, t2, levels), $"seed {seed} pass 1\n{css}");

        // 第二遍：改变类名、状态、内联样式与环境（视口、安全区、prefers-color-scheme）
        var m = new Random(seed);
        var e1 = Walk(t1).ToList();
        var e2 = Walk(t2).ToList();
        for (int k = 0; k < 3; k++)
        {
            int i = m.Next(e1.Count);
            switch (m.Next(4))
            {
                case 0: e1[i].SetClasses("a c"); e2[i].SetClasses("a c"); break;
                case 1: e1[i].State ^= PseudoStates.Hover; e2[i].State ^= PseudoStates.Hover; break;
                case 2: e1[i].Attr("data-x", "7"); e2[i].Attr("data-x", "7"); break;
                default: e1[i].Style("--x: 1px"); e2[i].Style("--x: 1px"); break;
            }
        }
        foreach (var env in new[] { cachedEnv, plainEnv })
        {
            env.SafeAreaInsetTop = 7;
            env.Media.Width = 1000;
            env.Media.ColorScheme = MediaColorScheme.Dark;
            env.Media.ForcedColors = seed % 3 == 0;
            env.AccentColor = new Color(0.2f, 0.4f, 0.6f);
        }
        // 字体加载：度量变化，两个引擎都收到通知
        cachedMetrics.Scale = plainMetrics.Scale = 1.5;
        cached.FontMetricsChanged();
        plain.FontMetricsChanged();
        cached.EnvironmentChanged();
        plain.EnvironmentChanged();
        AssertSameStyles(ResolveAll(plain, t1, levels), ResolveAll(cached, t2, levels), $"seed {seed} pass 2\n{css}");
    }

    [Fact]
    public void Structurally_identical_rows_share_one_computed_style()
    {
        var engine = CascadeTestHelper.Engine(".row { padding: 4px; color: red } .row > .cell { width: 10px }");
        var root = new El("div");
        for (int i = 0; i < 20; i++) root.Add(new El("div", classes: "row").Add(new El("span", classes: "cell"), new El("span", classes: "cell")));
        var map = CascadeTestHelper.ResolveTree(engine, root);
        var row = map[root[0]];
        var cell = map[root[0][0]];
        foreach (var r in root.Children)
        {
            Assert.Same(row, map[r]);
            foreach (var c in r.Children) Assert.Same(cell, map[c]);
        }
        Assert.True(engine.MatchedCacheHits >= 19 + 39);
    }

    [Fact]
    public void Animation_levels_are_reported_on_cache_hits()
    {
        // 作者与 UA 的 !important 都高于动画、低于过渡（过渡之上只有 DevTools 层级）
        var engine = CascadeTestHelper.Engine(".row { color: red !important; width: 3px }", uaCss: ".row { height: 1px !important }");
        var root = new El("div");
        for (int i = 0; i < 3; i++) root.Add(new El("div", classes: "row"));
        var ps = engine.Resolve(root, null);
        var sink = new CascadeLevelSink();
        long hits = engine.MatchedCacheHits;
        foreach (var row in root.Children)
        {
            engine.ResolveForAnimation(row, ps, PseudoElementKind.None, false, sink, null);
            Assert.Equal(new[] { CssPropertyId.Color, CssPropertyId.Height }.OrderBy(x => x), sink.AboveAnimation.OrderBy(x => x));
            Assert.Empty(sink.AboveTransition);
        }
        Assert.Equal(hits + 2, engine.MatchedCacheHits);
    }

    [Fact]
    public void An_element_keeps_its_own_instance_when_the_cached_result_is_equal()
    {
        var engine = CascadeTestHelper.Engine(".row { padding: 4px }");
        var a = new El("div", classes: "row");
        var b = new El("div", classes: "row");
        var root = new El("div").Add(a, b);
        var ps = engine.Resolve(root, null);
        engine.MatchedCacheEnabled = false;
        b.Style0 = engine.Resolve(b, ps);          // b 有自己的实例
        engine.MatchedCacheEnabled = true;
        var sa = engine.Resolve(a, ps);            // 存入缓存
        Assert.NotSame(sa, b.Style0);
        Assert.Same(b.Style0, engine.Resolve(b, ps));   // 命中缓存，但内容与 b 当前的样式相同：返回 b 自己的实例
    }

    [Fact]
    public void Root_theme_and_dir_toggles_reuse_cached_subtree_styles()
    {
        var engine = CascadeTestHelper.Engine("""
            :root { --bg: #ffffff; --fg: #111111; background-color: var(--bg); color: var(--fg); }
            :root[data-theme="dark"] { --bg: #111111; --fg: #eeeeee; }
            .card { background-color: var(--bg); color: var(--fg); padding-inline-start: 8px; }
            """);
        var card = new El("div", classes: "card");
        var root = new El("root").Attr("dir", "ltr").Add(card);

        var lightRoot1 = engine.Resolve(root, null);
        root.Style0 = lightRoot1;
        var lightCard1 = engine.Resolve(card, lightRoot1);
        card.Style0 = lightCard1;

        root.Attr("data-theme", "dark");
        var darkRoot1 = engine.Resolve(root, null);
        root.Style0 = darkRoot1;
        var darkCard1 = engine.Resolve(card, darkRoot1);
        card.Style0 = darkCard1;
        Assert.NotSame(lightRoot1, darkRoot1);
        Assert.NotSame(lightCard1, darkCard1);

        // 切回浅色与再切深色：根元素与整棵子树直接命中缓存并复用同一 ComputedStyle 实例
        root.Attr("data-theme", "light");
        var lightRoot2 = engine.Resolve(root, null);
        root.Style0 = lightRoot2;
        var lightCard2 = engine.Resolve(card, lightRoot2);
        card.Style0 = lightCard2;
        Assert.Same(lightRoot1, lightRoot2);
        Assert.Same(lightCard1, lightCard2);

        root.Attr("data-theme", "dark");
        var darkRoot2 = engine.Resolve(root, null);
        root.Style0 = darkRoot2;
        var darkCard2 = engine.Resolve(card, darkRoot2);
        Assert.Same(darkRoot1, darkRoot2);
        Assert.Same(darkCard1, darkCard2);

        // 切换 dir="rtl"：dir 提示纳入缓存键，方向与逻辑属性正确切换且切回 ltr 后仍复用原实例
        root.Attr("dir", "rtl");
        var darkRtlRoot = engine.Resolve(root, null);
        root.Style0 = darkRtlRoot;
        var darkRtlCard = engine.Resolve(card, darkRtlRoot);
        Assert.Equal(CssDirection.Rtl, darkRtlRoot.Direction);
        Assert.Equal(8f, darkRtlCard.PaddingRight.Resolve(0));
        Assert.Equal(0f, darkRtlCard.PaddingLeft.Resolve(0));

        root.Attr("dir", "ltr");
        var darkLtrAgain = engine.Resolve(root, null);
        Assert.Same(darkRoot1, darkLtrAgain);
    }

    [Fact]
    public void Style_sharing_does_not_share_across_first_and_last_child_when_selector_has_attribute()
    {
        const string css = """
            .seg[data-spacing="0"] { border-radius: 0; border-left: 0 solid black; }
            .seg[data-spacing="0"]:first-child { border-top-left-radius: 6px; border-left-width: 1px; }
            .seg[data-spacing="0"]:last-child { border-top-right-radius: 6px; }
            [data-kind="pill"]:first-child { padding-left: 12px; }
            [data-kind="pill"]:last-child { padding-right: 12px; }
            .plain { color: rgb(1, 2, 3); }
            """;
        var engine = CascadeTestHelper.Engine(css);
        var group = new El("div");
        var first = new El("button", classes: "seg").Attr("data-spacing", "0").Attr("data-state", "off");
        var middle = new El("button", classes: "seg").Attr("data-spacing", "0").Attr("data-state", "on");
        var last = new El("button", classes: "seg").Attr("data-spacing", "0").Attr("data-state", "off");
        group.Add(first, middle, last);

        var pills = new El("div");
        var p1 = new El("span").Attr("data-kind", "pill");
        var p2 = new El("span").Attr("data-kind", "pill");
        pills.Add(p1, p2);

        var plains = new El("div");
        var pl1 = new El("div", classes: "plain");
        var pl2 = new El("div", classes: "plain");
        plains.Add(pl1, pl2);

        var root = new El("div").Add(group, pills, plains);
        using (engine.BeginRecalcBatch())
        {
            var map = CascadeTestHelper.ResolveTree(engine, root);
            Assert.Equal(6f, map[first].BorderTopLeftRadius.Horizontal.Resolve(0));
            Assert.Equal(0f, map[first].BorderTopRightRadius.Horizontal.Resolve(0));
            Assert.Equal(1f, map[first].BorderLeftWidth);

            Assert.Equal(0f, map[middle].BorderTopLeftRadius.Horizontal.Resolve(0));
            Assert.Equal(0f, map[middle].BorderTopRightRadius.Horizontal.Resolve(0));
            Assert.Equal(0f, map[middle].BorderLeftWidth);

            Assert.Equal(0f, map[last].BorderTopLeftRadius.Horizontal.Resolve(0));
            Assert.Equal(6f, map[last].BorderTopRightRadius.Horizontal.Resolve(0));
            Assert.Equal(0f, map[last].BorderLeftWidth);

            Assert.Equal(12f, map[p1].PaddingLeft.Resolve(0));
            Assert.Equal(0f, map[p1].PaddingRight.Resolve(0));
            Assert.Equal(0f, map[p2].PaddingLeft.Resolve(0));
            Assert.Equal(12f, map[p2].PaddingRight.Resolve(0));

            // Attribute-bucketed breakers must not disable style sharing for plain elements.
            Assert.Same(map[pl1], map[pl2]);
        }
    }
}
