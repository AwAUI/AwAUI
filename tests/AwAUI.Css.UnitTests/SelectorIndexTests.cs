using AwAUI.Css.Selectors;

namespace AwAUI.Css.UnitTests;

public class SelectorIndexTests
{
    [Fact]
    public void Frozen_buckets_check_full_keys_even_when_samples_collide_and_rebuild_after_add()
    {
        // 相同长度、首中尾相同，强制走溢出表；标签和属性值只折叠 ASCII。
        var css = string.Concat(Enumerable.Range(0, 48).Select(i =>
            $".a{i:D2}-common-end {{}} T{i:D2}-common-end {{}} [data-x='V{i:D2}-common-end' i] {{}}"));
        var index = Index(css + " .Case {} Éx {} [data-x=''] {} [data-x='É' i] {}");
        var elements = Enumerable.Range(0, 49).Select(i => new El($"t{i:D2}-COMMON-END", classes: $"a{i:D2}-common-end a{i:D2}-common-end")
            .Attr("data-x", $"v{i:D2}-COMMON-END")).ToList();
        elements.Add(new El("éX", classes: "case").Attr("data-x", "é"));
        elements.Add(new El("ÉX", classes: "Case").Attr("data-x", ""));
        int[] Collect(El el, bool match)
        {
            var results = new List<SelectorIndex<string>.Entry>();
            if (match) index.CollectMatches(el, results);
            else index.CollectCandidates(el, results);
            return results.Select(e => e.Order).ToArray();
        }
        var expected = elements.Select(e => (Candidates: Collect(e, false), Matches: Collect(e, true))).ToArray();
        Assert.Equal(3, expected[47].Matches.Length);
        Assert.Empty(expected[48].Matches);
        Assert.Empty(expected[49].Matches);
        Assert.Equal(3, expected[50].Matches.Length);
        index.Freeze();
        for (int i = 0; i < elements.Count; i++)
        {
            Assert.Equal(expected[i].Candidates, Collect(elements[i], false));
            Assert.Equal(expected[i].Matches, Collect(elements[i], true));
        }
        foreach (var rule in StyleSheet.Parse(".a48-common-end {} [data-x='V48-common-end' i] {}").EnumerateRules().OfType<CssStyleRule>())
            index.Add(rule.Selectors, "new");
        Assert.Equal(2, Collect(elements[48], true).Length);
        index.Freeze();
        Assert.Equal(2, Collect(elements[48], true).Length);
        Assert.Equal(expected[47].Matches, Collect(elements[47], true));
    }

    [Fact]
    public void Buckets_by_rightmost_key_and_collects_in_source_order()
    {
        var sheet = StyleSheet.Parse(@"
            .item { }
            #main .item.special { }
            Item { }
            * { }
            .other { }
            #x { }
            .list > :hover { }
            .btn { &:hover { } & .icon { } }
            x::part(label) { }
        ");
        Assert.Empty(sheet.Diagnostics);
        var index = new SelectorIndex<CssStyleRule>();
        foreach (var r in sheet.EnumerateRules().OfType<CssStyleRule>()) index.Add(r.Selectors, r);
        Assert.Equal(11, index.Count);
        Assert.Equal(1, index.UniversalCount); // '*'；'.list > :hover' 归入父级类桶 .list，'&:hover' 借用了父规则的 .btn

        var item = new El("Item", classes: "item special");
        new El("Div", id: "main").Add(new El("Div", classes: "list").Add(item));

        var candidates = new List<SelectorIndex<CssStyleRule>.Entry>();
        index.CollectCandidates(item, candidates);
        Assert.Equal(new[] { ".item", "#main .item.special", "Item", "*", ".list > :hover" }, candidates.Select(c => c.Selector.ToString()));

        var matches = new List<SelectorIndex<CssStyleRule>.Entry>();
        index.CollectMatches(item, matches);
        Assert.Equal(new[] { ".item", "#main .item.special", "Item", "*" }, matches.Select(c => c.Selector.ToString()));
        Assert.True(matches.Select(m => m.Order).SequenceEqual(matches.Select(m => m.Order).OrderBy(o => o)));

        item.State = PseudoStates.Hover;
        matches.Clear();
        index.CollectMatches(item, matches);
        Assert.Contains(matches, m => m.Selector.ToString() == ".list > :hover");
    }

    static SelectorIndex<string> Index(string css)
    {
        var sheet = StyleSheet.Parse(css);
        var index = new SelectorIndex<string>();
        foreach (var r in sheet.EnumerateRules().OfType<CssStyleRule>())
            foreach (var sel in r.Selectors.Selectors) index.Add(sel, sel.ToString());
        return index;
    }

    [Fact]
    public void Single_argument_is_and_where_borrow_the_key_of_their_argument()
    {
        var index = Index(":is(:where(.group):hover .tip) { } :where(.a > .b) { } :is(.x, .y) { } :is(#id) { } :where(span) { } :is(.k *) { }");
        // 多参数的 :is(.x, .y) 与主体为 * 的 :is(.k *) 仍在通配桶
        Assert.Equal(2, index.UniversalCount);

        var tip = new El("div", classes: "tip");
        var group = new El("div", classes: "group").Add(tip);
        group.State = PseudoStates.Hover;
        var matches = new List<SelectorIndex<string>.Entry>();
        index.CollectMatches(tip, matches);
        Assert.Equal(new[] { ":is(:where(.group):hover .tip)" }, matches.Select(m => m.Value));   // 没有 .k 祖先
        var b = new El("p", classes: "b");
        new El("div", classes: "a k").Add(b);
        matches.Clear();
        index.CollectMatches(b, matches);
        Assert.Equal(new[] { ":where(.a > .b)", ":is(.k *)" }, matches.Select(m => m.Value));
    }

    [Fact]
    public void Pseudo_element_selectors_are_only_candidates_for_their_pseudo_element()
    {
        var index = Index("::before { } .a::after { } * { } .a { } ::placeholder { } .a::part(x) { }");
        var el = new El("div", classes: "a");
        var matches = new List<SelectorIndex<string>.Entry>();
        index.CollectMatches(el, matches);
        Assert.Equal(new[] { "*", ".a" }, matches.Select(m => m.Value));
        matches.Clear();
        index.CollectMatches(el, matches, PseudoElementKind.Before);
        Assert.Equal(new[] { "::before" }, matches.Select(m => m.Value));
        matches.Clear();
        index.CollectMatches(el, matches, PseudoElementKind.After);
        Assert.Equal(new[] { ".a::after" }, matches.Select(m => m.Value));
        // 公开的候选收集仍包含两组（.a::part(x) 按 part 名分桶，元素没有这个 part，不是候选）
        var candidates = new List<SelectorIndex<string>.Entry>();
        index.CollectCandidates(el, candidates);
        Assert.Equal(new[] { "::before", ".a::after", "*", ".a", "::placeholder" }, candidates.Select(c => c.Value));
    }

    /// <summary>索引的匹配结果与逐个选择器暴力匹配完全相同（随机元素、随机选择器、普通元素与伪元素）。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Index_matches_agree_with_brute_force(int seed)
    {
        var rng = new Random(seed);
        string[] parts =
        [
            ".a", ".b", "#i", "div", "span", "*", ":hover", "[data-x]", ":first-child", ":is(.a .b)", ":where(.c > span)", ":is(.a, .b)",
            ":is(:where(.g):hover .b)", ":not(.a)", ":where(#i)", ":is(div)", ":has(> .a)", ".g .a", ".a + .b", "::before", "::after",
            ".a::before", ":is(.b)::after", ":where(.a .b)::before",
            "[data-x=a]", "[data-x=A]", "[data-x=B i]", "[data-x][data-y=b]", "[data-y^=a]", "[data-y]:hover", "[class~=a]", "[data-x=a]::before",
            ":is([data-x=a], [data-x=A], [data-x=b])", ":where([data-x=a], .b)", ":is([data-x=a], [data-y=a])::after", ":not([data-x=a])",
            "div[data-x=a]", "span[data-x=A]:hover", "div[data-x][data-y=b]", "div[data-y]", ".a + div[data-x=a]", "div[data-x=b]::before",
            ":is(div[data-x=a], div[data-x=b])", ":is(.a div[data-x=a], span[data-x=b])[data-y=a]",
        ];
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 80; i++)
        {
            string sel = parts[rng.Next(parts.Length)];
            if (!sel.Contains("::") && rng.Next(2) == 0) sel = parts[rng.Next(parts.Length)].Split("::")[0] + " " + sel;
            if (rng.Next(3) == 0 && !sel.Contains("::")) sel += parts[rng.Next(6)];
            sb.Append(sel).Append(" { } ");
        }
        var sheet = StyleSheet.Parse(sb.ToString());
        var all = new List<ComplexSelector>();
        var index = new SelectorIndex<int>();
        foreach (var r in sheet.EnumerateRules().OfType<CssStyleRule>())
            foreach (var sel in r.Selectors.Selectors) { index.Add(sel, all.Count); all.Add(sel); }

        var els = new List<El>();
        El Make(int depth)
        {
            var e = new El(rng.Next(2) == 0 ? "div" : "span", id: rng.Next(6) == 0 ? "i" : null,
                classes: string.Join(" ", new[] { "a", "b", "c", "g" }.Where(_ => rng.Next(3) == 0)));
            if (rng.Next(3) == 0) e.Attr("data-x", new[] { "1", "a", "A", "b" }[rng.Next(4)]);
            if (rng.Next(4) == 0) e.Attr("data-y", new[] { "", "a", "ab", "b" }[rng.Next(4)]);
            if (rng.Next(4) == 0) e.State = PseudoStates.Hover;
            els.Add(e);
            if (depth > 0) for (int i = rng.Next(4); i > 0; i--) e.Add(Make(depth - 1));
            return e;
        }
        Make(4);
        var got = new List<SelectorIndex<int>.Entry>();
        // 冻结前后走不同的查找路径，结果必须相同
        foreach (var (el, last) in els.Select(e => (e, false)).Concat(els.Select(e => (e, true))))
        {
            if (last) index.Freeze();
            foreach (var pe in new[] { PseudoElementKind.None, PseudoElementKind.Before, PseudoElementKind.After })
            {
                got.Clear();
                index.CollectMatches(el, got, pe);
                var expected = Enumerable.Range(0, all.Count).Where(i => SelectorMatcher.Matches(all[i], el, pe));
                Assert.Equal(expected, got.Select(g => g.Value));
            }
        }
    }

    [Fact]
    public void Nested_selectors_and_parts_are_found()
    {
        var sheet = StyleSheet.Parse(".btn { &:hover { a: 1 } & .icon { b: 2 } } x::part(label) { c: 3 }");
        var index = new SelectorIndex<string>();
        foreach (var r in sheet.EnumerateRules().OfType<CssStyleRule>()) index.Add(r.Selectors, r.SelectorText);

        var icon = new El("Span", classes: "icon");
        var btn = new El("Button", classes: "btn") { State = PseudoStates.Hover }.Add(icon);
        var host = new El("X");
        var label = new El("Span").Part("label");
        label.Host = host;
        host.Add(label);

        var m = new List<SelectorIndex<string>.Entry>();
        index.CollectMatches(btn, m);
        Assert.Equal(new[] { ".btn", "&:hover" }, m.Select(e => e.Value));
        m.Clear();
        index.CollectMatches(icon, m);
        Assert.Equal(new[] { "& .icon" }, m.Select(e => e.Value));
        m.Clear();
        index.CollectMatches(label, m);
        Assert.Equal(new[] { "x::part(label)" }, m.Select(e => e.Value));
    }

    /// <summary>组件库的 <c>[data-slot=…]</c> / <c>[part=…]</c> 规则按属性值分桶，不能让每个元素逐条检查。</summary>
    [Fact]
    public void Attribute_selectors_are_bucketed_by_name_and_value()
    {
        var index = Index("[data-slot=card] { } [data-slot=button]:hover { } :is([data-slot=card], [data-slot=menu]) { } [hidden] { } "
            + "[data-slot=card]::before { } [class~=x] { } :not([data-slot=card]) { }");
        Assert.Equal(2, index.UniversalCount);   // [class~=x] 与 :not(…)：普通元素也可能命中

        string[] Candidates(El el)
        {
            var result = new List<SelectorIndex<string>.Entry>();
            index.CollectCandidates(el, result);
            return result.Select(e => e.Value).ToArray();
        }
        Assert.Equal(new[] { "[data-slot=\"card\"]", ":is([data-slot=\"card\"], [data-slot=\"menu\"])", "[data-slot=\"card\"]::before", "[class~=\"x\"]", ":not([data-slot=\"card\"])" },
            Candidates(new El("div").Attr("data-slot", "card")));
        Assert.Equal(new[] { "[hidden]", "[class~=\"x\"]", ":not([data-slot=\"card\"])" }, Candidates(new El("div").Attr("hidden", "")));
        Assert.Equal(new[] { "[class~=\"x\"]", ":not([data-slot=\"card\"])" }, Candidates(new El("div")));
    }

    [Fact]
    public void Type_selectors_with_an_attribute_value_are_bucketed_by_the_value()
    {
        // 组件库的规则形式：每个带属性的 div 不应都成为全部组件规则的候选
        var index = Index("div { } div[data-slot=card] { } div[data-slot=menu][data-side=top] { } [dir=rtl] div[data-slot=card] { } div[data-open] { } "
            + ":is(div[data-slot=card], div[data-slot=menu])[data-side=top] { } .x + div[data-slot=card] { }");

        string[] Candidates(El el)
        {
            var result = new List<SelectorIndex<string>.Entry>();
            index.CollectCandidates(el, result);
            return result.Select(e => e.Value).ToArray();
        }
        // div[data-open] 没有等值属性，仍在标签桶
        Assert.Equal(new[] { "div", "div[data-open]" }, Candidates(new El("div").Attr("data-slot", "other")).Where(c => !c.Contains('+')));
        Assert.Equal(new[] { "div", "div[data-slot=\"card\"]", "[dir=\"rtl\"] div[data-slot=\"card\"]", "div[data-open]" },
            Candidates(new El("div").Attr("data-slot", "card")).Where(c => !c.Contains('+')));
    }

    [Fact]
    public void Pseudo_element_rules_are_collected_separately()
    {
        var index = new SelectorIndex<int>();
        index.Add(SelectorParser.Parse(".a::before")!, 1);
        index.Add(SelectorParser.Parse(".a")!, 2);
        var el = new El("Div", classes: "a a"); // 重复 class 不产生重复候选
        var m = new List<SelectorIndex<int>.Entry>();
        index.CollectMatches(el, m);
        Assert.Equal(new[] { 2 }, m.Select(e => e.Value));
        m.Clear();
        index.CollectMatches(el, m, PseudoElementKind.Before);
        Assert.Equal(new[] { 1 }, m.Select(e => e.Value));
    }

    sealed class ExactAttrEl : StyleElement
    {
        readonly string _tag;
        readonly string[] _classes;
        readonly Dictionary<string, string> _attrs = new(StringComparer.OrdinalIgnoreCase);
        readonly List<ExactAttrEl> _children = new();
        StyleElement? _parent;
        ulong _filter;
        readonly bool _unknownFilter;

        public ExactAttrEl(string tag, string? classes = null, bool unknownFilter = false)
        {
            _tag = tag;
            _classes = classes is null ? Array.Empty<string>() : classes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _unknownFilter = unknownFilter;
            if (_classes.Length > 0) _filter |= AttributeNameBit("class");
        }

        public ExactAttrEl Attr(string name, string value)
        {
            _attrs[name] = value;
            _filter |= AttributeNameBit(name);
            return this;
        }

        public ExactAttrEl Add(params ExactAttrEl[] children)
        {
            foreach (var c in children)
            {
                c._parent = this;
                _children.Add(c);
            }
            return this;
        }

        public override string Tag => _tag;
        public override string? Id => null;
        public override IReadOnlyList<string> Classes => _classes;
        public override string? GetAttribute(string name) => _attrs.TryGetValue(name, out var v) ? v : null;
        public override ulong AttributeNameFilter => _unknownFilter ? ulong.MaxValue : _filter;
        public override StyleElement? Parent => _parent;
        public override StyleElement? PreviousSibling => null;
        public override StyleElement? NextSibling => null;
        public override PseudoStates States => PseudoStates.None;
        public override bool IsEmpty => _children.Count == 0;
    }

    [Fact]
    public void Subject_and_ancestor_attribute_prefilters_match_exact_matcher_and_handle_non_ascii_and_unknown_filters()
    {
        var index = Index(
            ".btn[aria-invalid=\"true\"] { } "
            + ".btn[data-ñ=\"1\"] { } "
            + "[data-collapsible=\"icon\"] [data-slot=\"sidebar-menu-button\"] > :not(:first-child) { } "
            + ":root[data-aw-reduced-motion=\"true\"] :is([data-slot=\"button\"], [data-slot=\"input\"]) { }");
        index.Freeze();
        Assert.True(index.HasAncestorHashes);

        // 1. 主体属性过滤：有/无 aria-invalid，以及非 ASCII 属性名（不可误拒）
        var plainBtn = new ExactAttrEl("button", "btn");
        var invalidBtn = new ExactAttrEl("button", "btn").Attr("aria-invalid", "true");
        var nonAsciiBtn = new ExactAttrEl("button", "btn").Attr("data-ñ", "1");

        // 2. 祖先属性过滤：无属性祖先、带属性祖先、以及未知指纹（ulong.MaxValue）祖先
        var normalRoot = new ExactAttrEl("div");
        var normalChild = new ExactAttrEl("button", "btn").Attr("data-slot", "button");
        normalRoot.Add(normalChild);

        var reducedRoot = new ExactAttrEl("div").Attr("data-aw-reduced-motion", "true");
        var reducedChild = new ExactAttrEl("button", "btn").Attr("data-slot", "button");
        reducedRoot.Add(reducedChild);

        var unknownRoot = new ExactAttrEl("div", unknownFilter: true).Attr("data-aw-reduced-motion", "true");
        var unknownChild = new ExactAttrEl("button", "btn").Attr("data-slot", "button");
        unknownRoot.Add(unknownChild);

        var sidebar = new ExactAttrEl("div").Attr("data-collapsible", "icon");
        var menuBtn = new ExactAttrEl("div").Attr("data-slot", "sidebar-menu-button");
        var firstItem = new ExactAttrEl("span");
        var secondItem = new ExactAttrEl("span");
        sidebar.Add(menuBtn.Add(firstItem, secondItem));

        var bloom = new AncestorBloomFilter();
        var got = new List<SelectorIndex<string>.Entry>();
        StyleElement[] cases = [plainBtn, invalidBtn, nonAsciiBtn, normalChild, reducedChild, unknownChild, firstItem, secondItem];

        foreach (var el in cases)
        {
            // 带 bloom filter 的路径
            bloom.SyncToParentOf(el);
            got.Clear();
            index.CollectMatches(el, got, PseudoElementKind.None, null, bloom, out _);
            var withBloom = got.Select(e => e.Value).ToArray();

            // 不带 bloom filter 的路径（ancestorBloom == null 时绝不可误拒）
            got.Clear();
            index.CollectMatches(el, got, PseudoElementKind.None, null, null, out _);
            var withoutBloom = got.Select(e => e.Value).ToArray();

            Assert.Equal(withoutBloom, withBloom);
        }

        // 明确验证关键命中
        bloom.SyncToParentOf(nonAsciiBtn);
        got.Clear();
        index.CollectMatches(nonAsciiBtn, got, PseudoElementKind.None, null, bloom, out _);
        Assert.Contains(".btn[data-ñ=\"1\"]", got.Select(e => e.Value));

        bloom.SyncToParentOf(reducedChild);
        got.Clear();
        index.CollectMatches(reducedChild, got, PseudoElementKind.None, null, bloom, out _);
        Assert.Contains(":root[data-aw-reduced-motion=\"true\"] :is([data-slot=\"button\"], [data-slot=\"input\"])", got.Select(e => e.Value));

        bloom.SyncToParentOf(unknownChild);
        got.Clear();
        index.CollectMatches(unknownChild, got, PseudoElementKind.None, null, bloom, out _);
        Assert.Contains(":root[data-aw-reduced-motion=\"true\"] :is([data-slot=\"button\"], [data-slot=\"input\"])", got.Select(e => e.Value));

        // 测试 bloom.Reset() 与 Pop 后属性掩码完整归零
        bloom.Reset();
        Assert.Equal(0UL, bloom.AncestorAttributeMask);
        bloom.Push(unknownRoot);
        Assert.Equal(ulong.MaxValue, bloom.AncestorAttributeMask);
        bloom.Pop(unknownRoot);
        Assert.Equal(0UL, bloom.AncestorAttributeMask);
    }

    [Fact]
    public void Universal_direct_parent_attribute_breaker_only_blocks_children_of_matching_parent()
    {
        var index = Index("[data-collapsible=\"icon\"] [data-slot=\"sidebar-menu-button\"] > :not(:first-child) { }");
        index.Freeze();

        var plainParent = new ExactAttrEl("div");
        var plainChild = new ExactAttrEl("span");
        plainParent.Add(plainChild);

        var slotParent = new ExactAttrEl("div").Attr("data-slot", "sidebar-menu-button");
        var slotChild = new ExactAttrEl("span");
        slotParent.Add(slotChild);

        var unknownParent = new ExactAttrEl("div", unknownFilter: true);
        var unknownChild = new ExactAttrEl("span");
        unknownParent.Add(unknownChild);

        // 根元素与普通父级下的元素仍可共享样式；带对应属性或未知指纹的父级下保守禁止共享
        Assert.True(index.CanShareStyle(plainParent));
        Assert.True(index.CanShareStyle(plainChild));
        Assert.False(index.CanShareStyle(slotChild));
        Assert.False(index.CanShareStyle(unknownChild));
    }
}
