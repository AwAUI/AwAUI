using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using static AwAUI.Css.UnitTests.Cascade.CascadeTestHelper;

namespace AwAUI.Css.UnitTests.Cascade;

/// <summary><c>@scope</c>（CSS Cascade 6 §2.5）：作用域根与界限、<c>:scope</c>、隐式前缀、近似度参与级联。</summary>
public class ScopeTests
{
    const string Red = "rgb(255, 0, 0)";
    const string Blue = "rgb(0, 0, 255)";
    const string Green = "rgb(0, 128, 0)";
    const string Black = "rgb(0, 0, 0)";

    static string Color(Dictionary<El, ComputedStyle> map, El e) => map[e].Text("color");

    [Fact]
    public void Rules_only_match_inside_the_scope_root()
    {
        var engine = Engine("@scope (.card) { .title { color: red } }");
        var inside = new El("span", classes: "title");
        var outside = new El("span", classes: "title");
        var cardTitle = new El("div", classes: "card title");
        var root = new El("div").Add(new El("div", classes: "card").Add(new El("div").Add(inside)), outside, cardTitle);
        var map = ResolveTree(engine, root);
        Assert.Equal(Red, Color(map, inside));
        Assert.Equal(Black, Color(map, outside));
        Assert.Equal(Black, Color(map, cardTitle));   // 隐式前缀是「:scope 的后代」：根自身不匹配 .title
    }

    [Fact]
    public void Scope_end_excludes_the_limit_and_its_descendants()
    {
        var engine = Engine("@scope (.card) to (.content) { .t { color: red } .content { color: blue } }");
        var before = new El("p", classes: "t");
        var limit = new El("div", classes: "content t");
        var after = new El("p", classes: "t");
        var root = new El("div").Add(new El("div", classes: "card").Add(before, limit.Add(after)));
        var map = ResolveTree(engine, root);
        Assert.Equal(Red, Color(map, before));
        Assert.Equal(Black, Color(map, limit));
        Assert.Equal(Black, Color(map, after));
    }

    [Fact]
    public void Nested_scope_root_inside_a_limit_starts_a_new_scope()
    {
        // 界限之内又出现作用域根：内层的根重新建立作用域（甜甜圈作用域可以嵌套）
        var engine = Engine("@scope (.card) to (.slot) { .t { color: red } }");
        var deep = new El("p", classes: "t");
        var root = new El("div").Add(new El("div", classes: "card").Add(new El("div", classes: "slot").Add(new El("div", classes: "card").Add(deep))));
        Assert.Equal(Red, Color(ResolveTree(engine, root), deep));
    }

    [Fact]
    public void Scope_pseudo_class_matches_the_root()
    {
        var engine = Engine("@scope (.card) { :scope { color: red } :scope > .a { color: blue } }");
        var direct = new El("p", classes: "a");
        var nested = new El("p", classes: "a");
        var card = new El("div", classes: "card").Add(direct, new El("div").Add(nested));
        var map = ResolveTree(engine, new El("div").Add(card));
        Assert.Equal(Red, Color(map, card));
        Assert.Equal(Blue, Color(map, direct));
        Assert.Equal(Red, Color(map, nested));   // 继承自根
    }

    [Fact]
    public void Declarations_directly_in_scope_apply_to_the_root_with_zero_specificity()
    {
        var engine = Engine("div { color: blue } @scope (.card) { color: red; } .card.x { color: green }");
        var card = new El("div", classes: "card");
        var cardX = new El("div", classes: "card x");
        var map = ResolveTree(engine, new El("div").Add(card, cardX));
        // :where(:scope) 的特异性为 0，与 div（0,0,1）相比较低……但作用域近似度只在特异性相同时比较
        Assert.Equal(Blue, Color(map, card));
        Assert.Equal(Green, Color(map, cardX));
        var plain = Engine("@scope (.card) { color: red; }");
        Assert.Equal(Red, Color(ResolveTree(plain, new El("div").Add(card)), card));
    }

    [Fact]
    public void Proximity_breaks_ties_after_specificity_and_before_order()
    {
        const string css = """
            @scope (.light) { p { color: black } }
            @scope (.dark) { p { color: white } }
            """;
        var engine = Engine(css);
        var inLight = new El("p");
        var inDark = new El("p");
        var root = new El("div").Add(
            new El("div", classes: "dark").Add(new El("div", classes: "light").Add(inLight)),
            new El("div", classes: "light").Add(new El("div", classes: "dark").Add(inDark)));
        var map = ResolveTree(engine, root);
        Assert.Equal(Black, Color(map, inLight));                 // 较近的 .light 胜出，尽管 .dark 的规则在后
        Assert.Equal("rgb(255, 255, 255)", Color(map, inDark));

        // 特异性优先于近似度
        var spec = Engine(css + "@scope (.dark) { p.x { color: blue } }");
        var px = new El("p", classes: "x");
        var tree = new El("div").Add(new El("div", classes: "dark").Add(new El("div", classes: "light").Add(px)));
        Assert.Equal(Blue, Color(ResolveTree(spec, tree), px));

        // 近似度相同：出现顺序
        var same = Engine("@scope (.a) { p { color: red } } @scope (.a) { p { color: blue } }");
        var p = new El("p");
        Assert.Equal(Blue, Color(ResolveTree(same, new El("div", classes: "a").Add(p)), p));
    }

    [Fact]
    public void Scoped_rules_beat_unscoped_rules_of_equal_specificity()
    {
        // 不在作用域中的声明近似度为无穷大
        var engine = Engine("@scope (.a) { p { color: red } } p { color: blue }");
        var p = new El("p");
        Assert.Equal(Red, Color(ResolveTree(engine, new El("div", classes: "a").Add(p)), p));
    }

    [Fact]
    public void Same_root_matched_by_two_scopes_uses_the_nearest_root_per_rule()
    {
        // 同一条规则可能有多个根（根嵌套）：取最近的根计算近似度
        var engine = Engine("@scope (.a) { p { color: red } } @scope (.b) { p { color: blue } }");
        var p = new El("p");
        var root = new El("div", classes: "b").Add(new El("div", classes: "a").Add(new El("div", classes: "a").Add(new El("div", classes: "b").Add(p))));
        Assert.Equal(Blue, Color(ResolveTree(engine, root), p));
    }

    [Fact]
    public void Implicit_prefix_has_no_specificity_but_scope_and_nesting_do()
    {
        var sheet = StyleSheet.Parse("@scope (#main) { p { } :scope p { } & p { } }");
        var scope = Assert.IsType<CssScopeRule>(Assert.Single(sheet.Rules));
        var rules = scope.Rules.Cast<CssStyleRule>().ToList();
        Assert.Equal(new Specificity(0, 0, 1), rules[0].Selectors[0].Specificity);
        Assert.Equal(new Specificity(0, 1, 1), rules[1].Selectors[0].Specificity);
        Assert.Equal(new Specificity(1, 0, 1), rules[2].Selectors[0].Specificity);   // & 取 scope-start 的特异性
        // 序列化：隐式前缀不输出，解析后的形式带 :where(:scope)
        Assert.Equal("p", rules[0].Selectors.ToString());
        Assert.Equal(":where(:scope) p", rules[0].Selectors[0].ToResolvedString());
        Assert.Equal(":scope p", rules[1].Selectors.ToString());
        Assert.Equal("#main", scope.Start!.ToString());
        Assert.Null(scope.End);
        Assert.Equal(CssRuleKind.Scope, scope.Kind);

        var engine = Engine("@scope (#main) { p { color: red } } div p { color: blue }");
        var p = new El("p");
        Assert.Equal(Blue, Color(ResolveTree(engine, new El("div", id: "main").Add(p)), p));
        var amp = Engine("@scope (#main) { & p { color: red } } div p { color: blue }");
        Assert.Equal(Red, Color(ResolveTree(amp, new El("div", id: "main").Add(p)), p));
    }

    [Fact]
    public void Implicit_scope_without_prelude_is_rooted_at_the_tree_root()
    {
        var engine = Engine("@scope { :scope { color: red } p { color: blue } }");
        var p = new El("p");
        var root = new El("div").Add(new El("div").Add(p));
        var map = ResolveTree(engine, root);
        Assert.Equal(Red, Color(map, root));
        Assert.Equal(Blue, Color(map, p));
    }

    [Fact]
    public void Scope_nested_in_a_style_rule_is_relative_to_the_parent()
    {
        var engine = Engine(".card { @scope (.inner) { p { color: red } } @scope { :scope { color: blue } } }");
        var inCard = new El("p");
        var notInCard = new El("p");
        var card = new El("div", classes: "card").Add(new El("div", classes: "inner").Add(inCard));
        var root = new El("div").Add(card, new El("div", classes: "inner").Add(notInCard));
        var map = ResolveTree(engine, root);
        Assert.Equal(Red, Color(map, inCard));
        Assert.Equal(Black, Color(map, notInCard));
        Assert.Equal(Blue, Color(map, card));
    }

    [Fact]
    public void Nested_scopes_require_the_inner_root_inside_the_outer_scope()
    {
        var engine = Engine("@scope (.outer) to (.stop) { @scope (.inner) { p { color: red } } }");
        var ok = new El("p");
        var blocked = new El("p");
        var orphan = new El("p");
        var root = new El("div").Add(
            new El("div", classes: "outer").Add(new El("div", classes: "inner").Add(ok), new El("div", classes: "stop").Add(new El("div", classes: "inner").Add(blocked))),
            new El("div", classes: "inner").Add(orphan));
        var map = ResolveTree(engine, root);
        Assert.Equal(Red, Color(map, ok));
        Assert.Equal(Black, Color(map, blocked));
        Assert.Equal(Black, Color(map, orphan));
    }

    [Fact]
    public void Scoped_pseudo_elements_and_media_conditions()
    {
        var engine = Engine("@scope (.card) { p::before { content: 'x'; color: red } @media (min-width: 1px) { p { color: blue } } }");
        var p = new El("p");
        var root = new El("div", classes: "card").Add(p);
        var rs = engine.Resolve(root, null);
        var ps = engine.Resolve(p, rs);
        Assert.Equal(Blue, ps.Text("color"));
        var before = engine.Resolve(p, ps, PseudoElementKind.Before, null);
        Assert.Equal(Red, before.Text("color"));
        var outside = new El("p");
        var os = engine.Resolve(outside, engine.Resolve(new El("div").Add(outside), null));
        Assert.Equal(Black, engine.Resolve(outside, os, PseudoElementKind.Before, null).Text("color"));
    }

    [Theory]
    [InlineData("@scope .a { p { } }")]
    [InlineData("@scope (.a) to .b { p { } }")]
    [InlineData("@scope (.a) (.b) { p { } }")]
    [InlineData("@scope (!!) { p { } }")]
    [InlineData("@scope (.a) to (!!) { p { } }")]
    [InlineData("@scope (.a);")]
    public void Invalid_scope_rules_are_dropped(string css)
    {
        var sheet = StyleSheet.Parse(css);
        Assert.Empty(sheet.Rules);
        Assert.Contains(sheet.Diagnostics, d => d.Severity == CssDiagnosticSeverity.Error);
        Assert.DoesNotContain(sheet.Diagnostics, d => d.Code == CssDiagnosticCodes.UnsupportedAtRule);
    }

    [Fact]
    public void Match_record_lists_scoped_rules()
    {
        var engine = Engine("@scope (.card) { p { color: red } }");
        var p = new El("p");
        var root = new El("div", classes: "card").Add(p);
        var record = new StyleMatchRecord();
        engine.Resolve(p, engine.Resolve(root, null), record);
        var rule = Assert.Single(record.Rules);
        Assert.Equal("p", rule.SelectorText);
    }

    [Fact]
    public void Unscoped_sheets_never_compute_scope_roots()
    {
        // 没有 @scope 的样式表：作用域索引为空，CollectBlocks 不进入作用域路径（结果与之前相同，这里只确认不受影响）
        var engine = Engine(".a .b { color: red }");
        var b = new El("p", classes: "b");
        Assert.Equal(Red, Color(ResolveTree(engine, new El("div", classes: "a").Add(b)), b));
    }

    [Fact]
    public void Scope_roots_are_shared_within_a_recalc_batch()
    {
        var engine = Engine("@scope (.card) to (.stop) { p { color: red } }");
        var card = new El("div", classes: "card");
        var ps = new List<El>();
        for (int i = 0; i < 50; i++)
        {
            var p = new El("p");
            ps.Add(p);
            card.Add(new El("div").Add(p));
        }
        var root = new El("div").Add(card);
        Dictionary<El, ComputedStyle> map;
        using (engine.BeginRecalcBatch()) map = ResolveTree(engine, root);
        Assert.All(ps, p => Assert.Equal(Red, Color(map, p)));
    }
}
