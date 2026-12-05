using System.Diagnostics;
using System.Text;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.UnitTests.Cascade;
using AwAUI.Css.Values;
using Xunit.Abstractions;

namespace AwAUI.Css.UnitTests;

public class AncestorBloomFilterTests
{
    readonly ITestOutputHelper _output;

    public AncestorBloomFilterTests(ITestOutputHelper output) => _output = output;

    // ================= 1. 哈希与布隆过滤器核心 =================

    [Fact]
    public void Hash_case_sensitivity_and_domain_separation()
    {
        // Tag: ASCII 大小写不敏感
        Assert.Equal(AncestorBloomFilter.HashTag("div"), AncestorBloomFilter.HashTag("DIV"));
        Assert.Equal(AncestorBloomFilter.HashTag("Button"), AncestorBloomFilter.HashTag("button"));
        // 非 ASCII 字符不折叠（与 AsciiCase 一致）
        Assert.NotEqual(AncestorBloomFilter.HashTag("Élement"), AncestorBloomFilter.HashTag("élement"));

        // Class 与 Id：大小写敏感
        Assert.NotEqual(AncestorBloomFilter.HashClass("Card"), AncestorBloomFilter.HashClass("card"));
        Assert.NotEqual(AncestorBloomFilter.HashId("Main"), AncestorBloomFilter.HashId("main"));

        // 域隔离：同名 Tag / Class / Id 哈希不同且均非零
        uint ht = AncestorBloomFilter.HashTag("header");
        uint hc = AncestorBloomFilter.HashClass("header");
        uint hi = AncestorBloomFilter.HashId("header");
        Assert.NotEqual(0u, ht);
        Assert.NotEqual(0u, hc);
        Assert.NotEqual(0u, hi);
        Assert.NotEqual(ht, hc);
        Assert.NotEqual(ht, hi);
        Assert.NotEqual(hc, hi);
    }

    [Fact]
    public void Push_pop_reset_and_build_from_ancestors()
    {
        var filter = new AncestorBloomFilter();
        var root = new El("HTML", id: "app", classes: "theme-dark");
        var mid = new El("Section", classes: "panel active");
        var leaf = new El("Span", classes: "label");
        root.Add(mid.Add(leaf));

        Assert.Equal(0, filter.Depth);
        Assert.False(filter.MayContain(AncestorBloomFilter.HashClass("theme-dark")));

        filter.Push(root);
        Assert.Equal(1, filter.Depth);
        Assert.True(filter.MayContain(AncestorBloomFilter.HashTag("html")));
        Assert.True(filter.MayContain(AncestorBloomFilter.HashId("app")));
        Assert.True(filter.MayContain(AncestorBloomFilter.HashClass("theme-dark")));
        Assert.False(filter.MayContain(AncestorBloomFilter.HashClass("panel")));

        filter.Push(mid);
        Assert.Equal(2, filter.Depth);
        Assert.True(filter.MayContain(AncestorBloomFilter.HashTag("section")));
        Assert.True(filter.MayContain(AncestorBloomFilter.HashClass("panel")));
        Assert.True(filter.MayContain(AncestorBloomFilter.HashClass("active")));

        filter.Pop(mid);
        Assert.Equal(1, filter.Depth);
        Assert.True(filter.MayContain(AncestorBloomFilter.HashClass("theme-dark")));
        Assert.False(filter.MayContain(AncestorBloomFilter.HashClass("panel")));

        filter.BuildFromAncestors(leaf);
        Assert.Equal(2, filter.Depth);
        Assert.True(filter.MayContain(AncestorBloomFilter.HashId("app")));
        Assert.True(filter.MayContain(AncestorBloomFilter.HashClass("panel")));
        // 严格祖先：不包含 leaf 自身
        Assert.False(filter.MayContain(AncestorBloomFilter.HashClass("label")));

        filter.Reset();
        Assert.Equal(0, filter.Depth);
        Assert.False(filter.MayContain(AncestorBloomFilter.HashId("app")));
    }

    [Fact]
    public void SyncToParentOf_handles_dfs_siblings_unwinds_and_random_jumps()
    {
        var rootA = new El("div", id: "rootA", classes: "rA");
        var b1 = new El("section", classes: "b1");
        var b2 = new El("article", classes: "b2");
        var c1 = new El("ul", classes: "c1");
        var c2 = new El("ol", classes: "c2");
        var d1 = new El("li", classes: "d1");
        var d2 = new El("li", classes: "d2");
        var e1 = new El("span", classes: "e1");
        rootA.Add(b1.Add(c1.Add(d1.Add(e1), d2)), b2.Add(c2));

        var rootB = new El("main", id: "rootB", classes: "rB");
        var x1 = new El("p", classes: "x1");
        rootB.Add(x1);

        var allNodes = new[] { rootA, b1, c1, d1, e1, d2, b2, c2, rootB, x1 };
        var probeHashes = new[]
        {
            AncestorBloomFilter.HashTag("div"), AncestorBloomFilter.HashTag("section"), AncestorBloomFilter.HashTag("article"),
            AncestorBloomFilter.HashTag("ul"), AncestorBloomFilter.HashTag("ol"), AncestorBloomFilter.HashTag("li"),
            AncestorBloomFilter.HashTag("main"), AncestorBloomFilter.HashId("rootA"), AncestorBloomFilter.HashId("rootB"),
            AncestorBloomFilter.HashClass("rA"), AncestorBloomFilter.HashClass("rB"), AncestorBloomFilter.HashClass("b1"),
            AncestorBloomFilter.HashClass("b2"), AncestorBloomFilter.HashClass("c1"), AncestorBloomFilter.HashClass("c2"),
            AncestorBloomFilter.HashClass("d1"), AncestorBloomFilter.HashClass("d2"), AncestorBloomFilter.HashClass("e1"),
            AncestorBloomFilter.HashClass("x1"),
        };

        var synced = new AncestorBloomFilter();
        var reference = new AncestorBloomFilter();

        void VerifySync(El target)
        {
            synced.SyncToParentOf(target);
            reference.BuildFromAncestors(target);
            Assert.Equal(reference.Depth, synced.Depth);
            foreach (uint h in probeHashes)
                Assert.Equal(reference.MayContain(h), synced.MayContain(h));
        }

        // 1. 顺序 DFS（含同级兄弟、深入、回退、跨树）
        foreach (var node in allNodes) VerifySync(node);
        // 2. 反向遍历
        for (int i = allNodes.Length - 1; i >= 0; i--) VerifySync(allNodes[i]);
        // 3. 200 次随机跳转
        var rng = new Random(42);
        for (int i = 0; i < 200; i++) VerifySync(allNodes[rng.Next(allNodes.Length)]);
    }

    // ================= 2. 编译期祖先哈希提取 =================

    static AncestorFilterHashes Extract(string selector)
    {
        var list = SelectorParser.Parse(selector);
        Assert.NotNull(list);
        return AncestorFilterHashes.Extract(list![0]);
    }

    static uint[] ToArray(AncestorFilterHashes h)
    {
        var list = new List<uint>();
        if (h.H0 != 0) list.Add(h.H0);
        if (h.H1 != 0) list.Add(h.H1);
        if (h.H2 != 0) list.Add(h.H2);
        if (h.H3 != 0) list.Add(h.H3);
        return list.ToArray();
    }

    [Fact]
    public void Extract_handles_combinators_uncles_logical_part_and_priority()
    {
        // 单个复合选择器与兄弟组合器：无祖先哈希
        Assert.True(Extract(".btn").IsEmpty);
        Assert.True(Extract(".a + .b").IsEmpty);
        Assert.True(Extract(".a ~ .b").IsEmpty);

        // 后代与子组合器
        Assert.Equal([AncestorBloomFilter.HashClass("a")], ToArray(Extract(".a .b")));
        Assert.Equal([AncestorBloomFilter.HashId("root"), AncestorBloomFilter.HashClass("card")],
            ToArray(Extract("#root > .card > span")));

        // 关键边界：.a + .b .c 中 .a 是叔伯节点而非祖先，只能提取 .b！
        Assert.Equal([AncestorBloomFilter.HashClass("b")], ToArray(Extract(".a + .b .c")));
        Assert.Equal([AncestorBloomFilter.HashClass("b")], ToArray(Extract(".a ~ .b > .c")));

        // 关键边界：.a .b + .c 中 .b 是兄弟（不提取），.a 是共同祖先（可提取）！
        Assert.Equal([AncestorBloomFilter.HashClass("a")], ToArray(Extract(".a .b + .c")));
        Assert.Equal([AncestorBloomFilter.HashClass("a"), AncestorBloomFilter.HashClass("z")],
            ToArray(Extract(".z .x + .a .b + .c")));

        // 绝不从 :not / 多参数 :is / :where / :has / ::part() 提取
        Assert.True(Extract(":not(.a .b) .c").IsEmpty);
        Assert.True(Extract(":is(.a, .b) .c").IsEmpty);
        Assert.True(Extract(":where(.a, .b) .c").IsEmpty);
        Assert.True(Extract(":has(.a .b) .c").IsEmpty);
        Assert.True(Extract("x::part(label)").IsEmpty);
        Assert.True(Extract(".a x::part(label)").IsEmpty);
        Assert.True(Extract(".a > x::part(label)").IsEmpty);

        // 单参数 :is() / :where() 精确提取
        Assert.Equal([AncestorBloomFilter.HashClass("group")], ToArray(Extract(":is(:where(.group):hover .tip)")));
        Assert.Equal([AncestorBloomFilter.HashClass("b")], ToArray(Extract(":is(.a + .b) .c")));
        Assert.Equal([AncestorBloomFilter.HashClass("a")], ToArray(Extract(".a:has(.x) .b")));
        Assert.Equal([AncestorBloomFilter.HashClass("a")], ToArray(Extract(".a .b:has(.x)")));

        // 优先级：ID > Class > Tag，且去重、至多 4 个
        Assert.Equal(
            [
                AncestorBloomFilter.HashId("app"),
                AncestorBloomFilter.HashClass("card"),
                AncestorBloomFilter.HashClass("theme"),
                AncestorBloomFilter.HashTag("section"),
            ],
            ToArray(Extract("html body div section #app .theme .card span")));
        Assert.Equal([AncestorBloomFilter.HashClass("dup")], ToArray(Extract(".dup .dup .dup .leaf")));
    }

    [Fact]
    public void Extract_handles_nested_selectors()
    {
        var sheet = StyleSheet.Parse(@"
            .a { .b { .c { color: red; } } }
            .x, .y { .z { color: blue; } }
            .outer .inner { &:hover { color: green; } }
        ");
        Assert.Empty(sheet.Diagnostics);
        var rules = sheet.EnumerateRules().OfType<CssStyleRule>().ToArray();

        // .a -> .b -> .c
        var cRule = rules.Single(r => r.SelectorText == ".c");
        Assert.Equal([AncestorBloomFilter.HashClass("b"), AncestorBloomFilter.HashClass("a")],
            ToArray(cRule.Selectors[0].AncestorHashes));

        // .x, .y -> .z（多分支父选择器不可提取）
        var zRule = rules.Single(r => r.SelectorText == ".z");
        Assert.True(zRule.Selectors[0].AncestorHashes.IsEmpty);

        // .outer .inner { &:hover }（父选择器含后代 .outer）
        var hoverRule = rules.Single(r => r.SelectorText == "&:hover");
        Assert.Equal([AncestorBloomFilter.HashClass("outer")],
            ToArray(hoverRule.Selectors[0].AncestorHashes));
    }

    // ================= 3. 正确性等价验证（零假阴性） =================

    static string Customs(ComputedStyle s)
        => string.Join(";", s.CustomProperties.Enumerate().Select(kv => kv.Key + ":" + kv.Value));

    static void AssertComputedStyleEqual(ComputedStyle expected, ComputedStyle actual, string context)
    {
        var diff = ComputedStyle.Diff(expected, actual) & ~StyleDifference.CustomProperties;
        Assert.True(diff == StyleDifference.None, $"{context}: style differs ({diff})");
        Assert.Equal(Customs(expected), Customs(actual));
        Assert.Equal(expected.RootFontSize, actual.RootFontSize);
    }

    [Fact]
    public void Complex_stylesheet_parity_with_all_css_features_and_part_and_scope()
    {
        const string css = @"
            /* 后代、子、兄弟、叔伯混合 */
            DIV.Root .Card > .Title { color: #112233; font-size: 20px; }
            .uncle + .parent .target { padding-left: 12px; }
            .grand .uncle + .parent .target { padding-right: 14px; }
            .outer .prev + .target { margin-top: 7px; }
            .outer .prev ~ .target { margin-bottom: 9px; }

            /* 逻辑伪类 */
            :not(.forbidden) .target { opacity: 0.9; }
            :is(.alpha, .beta) .target { letter-spacing: 2px; }
            :where(.gamma, .parent) > .target { line-height: 1.8; }
            :is(:where(.group):hover .tip) { color: #aa1122; }
            :is(.uncle + .parent) .target { z-index: 5; }

            /* :has() */
            .Card:has(.Badge) .Title { font-weight: 700; }
            :has(.Badge) .target { border-top-width: 2px; border-top-style: solid; }
            .Root .target:has(> .inner) { border-bottom-width: 3px; border-bottom-style: solid; }

            /* 大小写混合：Tag 不敏感，Class / ID 敏感 */
            section#MainPanel .CaseClass { margin-left: 11px; }
            section#mainpanel .CaseClass { margin-left: 99px; }
            section#MainPanel .caseclass { margin-left: 88px; }

            /* CSS 嵌套 */
            .Root {
                .NestedParent {
                    > .NestedChild { width: 123px; }
                }
            }

            /* @scope */
            @scope (.ScopeRoot) to (.ScopeStop) {
                .ScopeMid .ScopeLeaf { background-color: #224466; }
                .ScopeLeaf { padding-top: 6px; }
            }

            /* ::part()（宿主可能不在 Parent 链上！） */
            .HostAncestor .CustomHost::part(label) { color: #556677; font-size: 15px; }
            .CustomHost::part(label):hover { opacity: 0.5; }

            /* 伪元素 */
            .Root .Card .Title::before { content: 'hi'; color: #334455; }

            /* @starting-style */
            @starting-style {
                .Root .Card { opacity: 0; }
            }
        ";

        // 构造覆盖全部规则的树（含 PartHost 不在 Parent 链上的部件节点）
        var root = new El("div", classes: "Root grand outer");
        var uncle = new El("div", classes: "uncle");
        var parent = new El("div", classes: "parent beta");
        var prev = new El("div", classes: "prev");
        var target = new El("span", classes: "target");
        target.Add(new El("i", classes: "inner"));
        parent.Add(prev, target);

        var card = new El("div", classes: "Card");
        var title = new El("h1", classes: "Title");
        var badge = new El("span", classes: "Badge");
        card.Add(title, badge);

        var group = new El("div", classes: "group") { State = PseudoStates.Hover };
        var tip = new El("span", classes: "tip");
        group.Add(tip);

        var section = new El("SECTION", id: "MainPanel");
        var caseMatch = new El("div", classes: "CaseClass");
        var caseMiss = new El("div", classes: "caseclass");
        section.Add(caseMatch, caseMiss);

        var nestedParent = new El("div", classes: "NestedParent");
        var nestedChild = new El("div", classes: "NestedChild");
        nestedParent.Add(nestedChild);

        var scopeRoot = new El("div", classes: "ScopeRoot");
        var scopeMid = new El("div", classes: "ScopeMid");
        var scopeLeaf = new El("div", classes: "ScopeLeaf");
        var scopeStop = new El("div", classes: "ScopeStop");
        var scopeBlockedLeaf = new El("div", classes: "ScopeLeaf");
        scopeRoot.Add(scopeMid.Add(scopeLeaf, scopeStop.Add(scopeBlockedLeaf)));

        // ::part()：把 partLabel 放在独立的子树下，而它的 PartHost 在 .HostAncestor 之下！
        var hostAncestor = new El("div", classes: "HostAncestor");
        var customHost = new El("div", classes: "CustomHost");
        hostAncestor.Add(customHost);
        var unrelatedBranch = new El("div", classes: "Unrelated");
        var partLabel = new El("span").Part("label").With(PseudoStates.Hover);
        partLabel.Host = customHost;
        unrelatedBranch.Add(partLabel);

        root.Add(uncle, parent, card, group, section, nestedParent, scopeRoot, hostAncestor, unrelatedBranch);

        var sheet = StyleSheet.Parse(css);
        Assert.Empty(sheet.Diagnostics);

        var withBloom = new StyleEngine { MatchedCacheEnabled = false, AncestorBloomEnabled = true };
        var withoutBloom = new StyleEngine { MatchedCacheEnabled = false, AncestorBloomEnabled = false };
        withBloom.AddStyleSheet(sheet);
        withoutBloom.AddStyleSheet(sheet);

        // 1. 批次内 DFS 全量对比（普通元素 + ::before + @starting-style）
        var allEls = new List<El>();
        void Collect(El e) { allEls.Add(e); foreach (var c in e.Children) Collect(c); }
        Collect(root);

        Dictionary<El, ComputedStyle> bloomMap, plainMap;
        using (withBloom.BeginRecalcBatch())
            bloomMap = CascadeTestHelper.ResolveTree(withBloom, root);
        using (withoutBloom.BeginRecalcBatch())
            plainMap = CascadeTestHelper.ResolveTree(withoutBloom, root);

        foreach (var el in allEls)
        {
            AssertComputedStyleEqual(plainMap[el], bloomMap[el], $"DFS element {el}");
            var parentStyle = el.Parent is El p ? plainMap[p] : null;
            AssertComputedStyleEqual(
                withoutBloom.Resolve(el, bloomMap[el], PseudoElementKind.Before, null),
                withBloom.Resolve(el, bloomMap[el], PseudoElementKind.Before, null),
                $"Before {el}");
            AssertComputedStyleEqual(
                withoutBloom.ResolveStartingStyle(el, parentStyle),
                withBloom.ResolveStartingStyle(el, parentStyle),
                $"Starting {el}");
            Assert.Equal(withoutBloom.HasStartingStyle(el), withBloom.HasStartingStyle(el));
        }

        // 确认几个关键规则确实被命中（防止空匹配通过测试）
        Assert.Equal("12px", bloomMap[target].Text("padding-left"));
        Assert.Equal("14px", bloomMap[target].Text("padding-right"));
        Assert.Equal("7px", bloomMap[target].Text("margin-top"));
        Assert.Equal("5", bloomMap[target].Text("z-index"));
        Assert.Equal("11px", bloomMap[caseMatch].Text("margin-left"));
        Assert.Equal("88px", bloomMap[caseMiss].Text("margin-left"));
        Assert.Equal("123px", bloomMap[nestedChild].Text("width"));
        Assert.Equal("15px", bloomMap[partLabel].Text("font-size"));
        Assert.Equal("0.5", bloomMap[partLabel].Text("opacity"));
        Assert.Equal("6px", bloomMap[scopeLeaf].Text("padding-top"));
        Assert.Equal("0px", bloomMap[scopeBlockedLeaf].Text("padding-top"));
        Assert.True(withBloom.BloomChecks > 0);
        Assert.True(withBloom.BloomRejections > 0);

        // 2. 批次内随机顺序解析（验证 LCA 增量同步无错）
        var rng = new Random(123);
        var shuffled = allEls.OrderBy(_ => rng.Next()).ToArray();
        using (withBloom.BeginRecalcBatch())
        {
            foreach (var el in shuffled)
            {
                var ps = el.Parent is El p ? plainMap[p] : null;
                AssertComputedStyleEqual(plainMap[el], withBloom.Resolve(el, ps), $"Shuffled {el}");
            }
        }

        // 3. 批次外动态修改祖先类（不得因陈旧栈状态产生假阴性！）
        var dynRoot = new El("div");
        var dynChild = new El("span", classes: "Title");
        dynRoot.Add(dynChild);
        var sBefore = withBloom.Resolve(dynChild, ComputedStyle.Initial);
        Assert.NotEqual("20px", sBefore.Text("font-size"));
        dynRoot.SetClasses("Root");
        var dynCard = new El("div", classes: "Card");
        dynRoot.Remove(dynChild);
        dynRoot.Add(dynCard.Add(dynChild));
        var sAfter = withBloom.Resolve(dynChild, ComputedStyle.Initial);
        Assert.Equal("20px", sAfter.Text("font-size"));
        // 原地修改同一对象引用（相同 Parent 指针、新增类）
        var mutParent = new El("div");
        var mutLeaf = new El("span", classes: "target");
        mutParent.Add(mutLeaf);
        var mEngine = new StyleEngine { MatchedCacheEnabled = false };
        mEngine.AddStyleSheet(StyleSheet.Parse(".active-theme .target { margin-top: 33px; }"));
        Assert.Equal("0px", mEngine.Resolve(mutLeaf, ComputedStyle.Initial).Text("margin-top"));
        mutParent.SetClasses("active-theme");
        Assert.Equal("33px", mEngine.Resolve(mutLeaf, ComputedStyle.Initial).Text("margin-top"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Randomized_selector_index_with_bloom_matches_brute_force_with_zero_false_negatives(int seed)
    {
        var rng = new Random(seed * 997 + 13);
        string[] compounds =
        [
            ".a", ".b", ".c", ".d", "#id1", "#id2", "div", "span", "DIV", "section", "*",
            ":not(.a)", ":is(.a, .b)", ":where(.c > .d)", ":is(.a .b)", ":is(.a + .b)",
            ":hover", ":first-child", ":has(> .d)", ".a.b", "div.c",
        ];
        string[] combinators = [" ", " > ", " + ", " ~ "];

        var sb = new StringBuilder();
        for (int i = 0; i < 120; i++)
        {
            int len = 1 + rng.Next(4);
            for (int k = 0; k < len; k++)
            {
                if (k > 0) sb.Append(combinators[rng.Next(combinators.Length)]);
                sb.Append(compounds[rng.Next(compounds.Length)]);
            }
            sb.Append(" { }\n");
        }
        var sheet = StyleSheet.Parse(sb.ToString());
        var all = new List<ComplexSelector>();
        var index = new SelectorIndex<int>();
        foreach (var r in sheet.EnumerateRules().OfType<CssStyleRule>())
            foreach (var sel in r.Selectors.Selectors) { index.Add(sel, all.Count); all.Add(sel); }

        var els = new List<El>();
        string[] tags = ["div", "span", "section", "DIV", "Span"];
        string[] clsPool = ["a", "b", "c", "d"];
        El Make(int depth)
        {
            var e = new El(
                tags[rng.Next(tags.Length)],
                id: rng.Next(5) == 0 ? (rng.Next(2) == 0 ? "id1" : "id2") : null,
                classes: string.Join(" ", clsPool.Where(_ => rng.Next(3) == 0)));
            if (rng.Next(4) == 0) e.State = PseudoStates.Hover;
            els.Add(e);
            if (depth > 0) for (int i = rng.Next(4); i > 0; i--) e.Add(Make(depth - 1));
            return e;
        }
        Make(5);

        // 测试 DFS 顺序与随机打乱顺序两种同步模式
        var bloom = new AncestorBloomFilter();
        var got = new List<SelectorIndex<int>.Entry>();
        foreach (var order in new[] { els, els.OrderBy(_ => rng.Next()).ToList() })
        {
            bloom.Reset();
            foreach (var el in order)
            {
                bloom.SyncToParentOf(el);
                got.Clear();
                index.CollectMatches(el, got, PseudoElementKind.None, null, bloom, out _);
                var expected = Enumerable.Range(0, all.Count).Where(i => SelectorMatcher.Matches(all[i], el));
                Assert.Equal(expected, got.Select(g => g.Value));
            }
        }
        Assert.True(bloom.BloomChecks > 0);
        Assert.True(bloom.BloomRejections > 0);
    }

    // ================= 4. 字节计数器饱和测试（>260 层嵌套） =================

    [Fact]
    public void Deep_tree_counter_saturation_never_causes_false_negatives()
    {
        const int depth = 280; // > byte.MaxValue (255)
        var filter = new AncestorBloomFilter();
        var chain = new List<El>(depth);
        for (int i = 0; i < depth; i++)
        {
            var el = new El("div", id: i == 5 ? "deep-anchor" : null, classes: i == 270 ? "nested near-leaf" : "nested");
            if (i > 0) chain[i - 1].Add(el);
            chain.Add(el);
        }

        // 1. 直接测试 Push/Pop 饱和：压入 280 次 .nested，再弹出 260 次（栈中仍剩 20 个 .nested），绝不能回绕为 0！
        for (int i = 0; i < depth; i++) filter.Push(chain[i]);
        Assert.Equal(depth, filter.Depth);
        uint hNested = AncestorBloomFilter.HashClass("nested");
        uint hDiv = AncestorBloomFilter.HashTag("div");
        Assert.True(filter.MayContain(hNested));
        Assert.True(filter.MayContain(hDiv));

        for (int i = depth - 1; i >= 20; i--)
        {
            filter.Pop(chain[i]);
            Assert.True(filter.MayContain(hNested), $"False negative at remaining depth {i}");
            Assert.True(filter.MayContain(hDiv), $"False negative for tag at remaining depth {i}");
        }
        // 全部弹出后，饱和缓冲应被清空恢复干净状态
        while (filter.Depth > 0) filter.Pop();
        Assert.Equal(0, filter.Depth);
        Assert.False(filter.MayContain(hNested));

        // 2. 端到端 StyleEngine 测试：在 280 层深树上挂载不同深度的侧支，先深入最底端再逐层回退解析侧支
        var sideTargets = new List<El>();
        foreach (int d in new[] { 275, 260, 200, 100, 20, 6 })
        {
            var side = new El("span", classes: "probe");
            chain[d].Add(side);
            sideTargets.Add(side);
        }
        var leaf = new El("span", classes: "probe");
        chain[depth - 1].Add(leaf);

        const string css = @"
            .nested .probe { color: #123456; }
            #deep-anchor .nested .probe { padding-left: 16px; }
            .near-leaf .probe { margin-top: 8px; }
            .nonexistent .probe { margin-bottom: 99px; }
        ";
        var sheet = StyleSheet.Parse(css);
        var withBloom = new StyleEngine { MatchedCacheEnabled = false, AncestorBloomEnabled = true };
        var withoutBloom = new StyleEngine { MatchedCacheEnabled = false, AncestorBloomEnabled = false };
        withBloom.AddStyleSheet(sheet);
        withoutBloom.AddStyleSheet(sheet);

        // 先走到最深叶子触发饱和，再反向回退解析所有侧支
        var visitOrder = new List<El> { leaf };
        visitOrder.AddRange(sideTargets);

        using (withBloom.BeginRecalcBatch())
        using (withoutBloom.BeginRecalcBatch())
        {
            foreach (var el in visitOrder)
            {
                var expected = withoutBloom.Resolve(el, ComputedStyle.Initial);
                var actual = withBloom.Resolve(el, ComputedStyle.Initial);
                AssertComputedStyleEqual(expected, actual, $"Saturation probe depth");
                Assert.Equal("16px", actual.Text("padding-left"));
                Assert.Equal("0px", actual.Text("margin-bottom"));
            }
        }
    }

    // ================= 5. 深树拒绝率与性能测试 =================

    [Fact]
    public void Deep_tree_with_many_scoped_descendant_rules_achieves_high_rejection_rate()
    {
        // 300 条带祖先约束的规则（主题 / 面板 / 弹窗 / 组件作用域），均以常见 .item / .label / span 结尾
        var sb = new StringBuilder();
        for (int i = 0; i < 300; i++)
        {
            string subject = (i % 3) switch { 0 => ".item", 1 => ".label", _ => "span" };
            string ancestor = (i % 4) switch
            {
                0 => $".theme-{i} .panel-{i % 40}",
                1 => $"#modal-{i} > .body",
                2 => $".sidebar-{i} .nav",
                _ => $".dialog-{i} .section-{i % 30}",
            };
            sb.Append(ancestor).Append(' ').Append(subject)
              .Append(" { padding-left: ").Append((i % 20) + 1).Append("px; }\n");
        }
        // 少数真正命中的规则
        sb.Append(".app-shell .workspace .item { color: #223344; }\n");
        sb.Append("#main-view .card > .label { font-weight: 700; }\n");
        var sheet = StyleSheet.Parse(sb.ToString());
        Assert.Empty(sheet.Diagnostics);

        // 构造深度 16、约 1000+ 节点的深树
        var root = new El("div", id: "main-view", classes: "app-shell");
        var allEls = new List<El> { root };
        void BuildBranch(El parent, int depth, int maxDepth, int branchId)
        {
            if (depth == maxDepth)
            {
                for (int k = 0; k < 4; k++)
                {
                    var leaf = new El("span", classes: k % 2 == 0 ? "item" : "label");
                    parent.Add(leaf);
                    allEls.Add(leaf);
                }
                return;
            }
            string cls = depth == 2 ? "workspace" : depth == maxDepth - 1 ? "card" : $"lvl-{depth}";
            var node = new El("div", classes: cls);
            parent.Add(node);
            allEls.Add(node);
            if (depth < 7 && depth % 2 == 0)
            {
                BuildBranch(node, depth + 1, maxDepth, branchId * 2);
                BuildBranch(node, depth + 1, maxDepth, branchId * 2 + 1);
            }
            else
            {
                BuildBranch(node, depth + 1, maxDepth, branchId);
            }
        }
        for (int b = 0; b < 8; b++) BuildBranch(root, 1, 16, b);

        var bloomEngine = new StyleEngine { MatchedCacheEnabled = false, AncestorBloomEnabled = true };
        var plainEngine = new StyleEngine { MatchedCacheEnabled = false, AncestorBloomEnabled = false };
        bloomEngine.AddStyleSheet(sheet);
        plainEngine.AddStyleSheet(sheet);

        // 预热
        using (bloomEngine.BeginRecalcBatch()) CascadeTestHelper.ResolveTree(bloomEngine, root);
        using (plainEngine.BeginRecalcBatch()) CascadeTestHelper.ResolveTree(plainEngine, root);

        bloomEngine.ResetBloomStats();
        var swBloom = Stopwatch.StartNew();
        Dictionary<El, ComputedStyle> bloomStyles;
        using (bloomEngine.BeginRecalcBatch())
            bloomStyles = CascadeTestHelper.ResolveTree(bloomEngine, root);
        swBloom.Stop();

        var swPlain = Stopwatch.StartNew();
        Dictionary<El, ComputedStyle> plainStyles;
        using (plainEngine.BeginRecalcBatch())
            plainStyles = CascadeTestHelper.ResolveTree(plainEngine, root);
        swPlain.Stop();

        // 100% 样式一致
        foreach (var el in allEls)
            AssertComputedStyleEqual(plainStyles[el], bloomStyles[el], $"Deep tree element {el}");

        double rejectionRate = (double)bloomEngine.BloomRejections / bloomEngine.BloomChecks;
        double speedup = swPlain.Elapsed.TotalMilliseconds / Math.Max(0.001, swBloom.Elapsed.TotalMilliseconds);
        _output.WriteLine(
            $"Elements={allEls.Count}, BloomChecks={bloomEngine.BloomChecks}, BloomRejections={bloomEngine.BloomRejections}, " +
            $"RejectionRate={rejectionRate:P2}, WithBloom={swBloom.Elapsed.TotalMilliseconds:F2}ms, " +
            $"WithoutBloom={swPlain.Elapsed.TotalMilliseconds:F2}ms, Speedup={speedup:F2}x");

        Assert.True(bloomEngine.BloomChecks > 10_000, $"Expected many bloom checks, got {bloomEngine.BloomChecks}");
        Assert.True(rejectionRate > 0.80, $"Expected >80% rejection rate, got {rejectionRate:P2}");
    }
}
