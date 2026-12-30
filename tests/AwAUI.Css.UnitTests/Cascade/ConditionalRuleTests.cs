using AwAUI.Css.Cascade;
using AwAUI.Css.Media;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Cascade;

/// <summary><c>@supports</c>、<c>@starting-style</c>、<c>@container</c> 与新的媒体特性。</summary>
public class ConditionalRuleTests
{
    static bool Supports(string condition)
    {
        var s = StyleSheet.Parse($"@supports {condition} {{ a {{ color: red }} }}");
        return Assert.IsType<CssSupportsRule>(Assert.Single(s.Rules)).Matches;
    }

    [Theory]
    [InlineData("(display: grid)", true)]
    [InlineData("(display: grid !important)", true)]
    [InlineData("(display: foo)", false)]
    [InlineData("(float: left)", false)]
    [InlineData("(--x: anything at all)", true)]
    [InlineData("(color: oklch(0.5 0.1 120))", true)]
    [InlineData("(color: rgb(from red r g b))", true)]
    [InlineData("(background-image: linear-gradient(in lab, red, red))", true)]
    [InlineData("(-webkit-hyphens: none)", true)]
    [InlineData("(margin-trim: inline)", false)]
    [InlineData("not (margin-trim: inline)", true)]
    [InlineData("(display: grid) and (not (display: inline-grid))", false)]
    [InlineData("(display: grid) or (foo: bar)", true)]
    [InlineData("((display: grid) and (color: red)) or (x: y)", true)]
    [InlineData("selector(:has(> img))", true)]
    [InlineData("selector(a:hover::before)", true)]
    [InlineData("selector(:foo)", false)]
    [InlineData("selector(a, b)", false)]
    [InlineData("font-tech(color-COLRv1)", false)]
    [InlineData("(foo bar)", false)]
    public void Supports_conditions(string condition, bool expected) => Assert.Equal(expected, Supports(condition));

    [Fact]
    public void Tailwind_property_fallback_condition_is_evaluated_like_chrome()
    {
        // Tailwind v4 的 @layer properties 回退：Chrome 中前半成立（支持 -webkit-hyphens、不支持 margin-trim）
        Assert.True(Supports("((-webkit-hyphens: none) and (not (margin-trim: inline))) or ((-moz-orient: inline) and (not (color:rgb(from red r g b))))"));
    }

    [Fact]
    public void Invalid_supports_condition_never_applies()
    {
        var s = StyleSheet.Parse("@supports (a: b) and (c: d) or (e: f) { a { color: red } }");
        var rule = Assert.IsType<CssSupportsRule>(Assert.Single(s.Rules));
        Assert.False(rule.Matches);
        Assert.Contains(s.Diagnostics, d => d.Code == CssDiagnosticCodes.InvalidAtRule);
    }

    [Fact]
    public void Supports_rules_gate_the_cascade_including_nested()
    {
        var engine = CascadeTestHelper.Engine("@supports (display: grid) { .a { color: red } } @supports (display: nope) { .a { color: blue } }"
            + " .b { color: green; @supports (display: flex) { color: purple } @supports not (display: flex) { color: orange } }");
        var root = new El("div").Add(new El("p", null, "a"), new El("p", null, "b"));
        var map = CascadeTestHelper.ResolveTree(engine, root);
        Assert.Equal("rgb(255, 0, 0)", map[(El)root[0]].GetPropertyValueText("color"));
        Assert.Equal("rgb(128, 0, 128)", map[(El)root[1]].GetPropertyValueText("color"));
        Assert.Empty(StyleSheet.Parse("@supports (display: grid) { .a { color: red } }").Diagnostics);
    }

    [Fact]
    public void Import_supports_condition_controls_layer_registration()
    {
        var s = StyleSheet.Parse("@import 'a.css' layer(x) supports(display: nope); @import 'b.css' supports(selector(:has(a)));");
        Assert.False(((CssImportRule)s.Rules[0]).SupportsMatches);
        Assert.True(((CssImportRule)s.Rules[1]).SupportsMatches);
    }

    [Fact]
    public void Starting_style_applies_only_to_starting_style_resolution()
    {
        var engine = CascadeTestHelper.Engine(".a { opacity: 1; @starting-style { opacity: 0 } } @starting-style { .b { color: red } } .b { color: blue }");
        var a = new El("div", null, "a");
        var b = new El("div", null, "b");
        var root = new El("body").Add(a, b);
        var rs = engine.Resolve(root, null);
        Assert.Equal(1f, engine.Resolve(a, rs).Opacity);
        Assert.Equal(0f, engine.ResolveStartingStyle(a, rs).Opacity);
        // @starting-style 中的规则按其原有的级联位置：.b 的 blue 在后，胜出
        Assert.Equal("rgb(0, 0, 255)", engine.ResolveStartingStyle(b, rs).GetPropertyValueText("color"));
        Assert.True(engine.HasStartingStyle(a));
        Assert.False(engine.HasStartingStyle(root));
        var rule = StyleSheet.Parse("@starting-style { .x { color: red } }").Rules[0];
        Assert.IsType<CssStartingStyleRule>(rule);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_declarations_keep_media_and_diagnostics_local_to_each_registration(bool preparse)
    {
        const string prefix = ".row { opacity: .75 } ";
        const string media = "@media print, (min-width: 600px) and (orientation: landscape) { .row { opacity: .5 } }";
        var sheet = StyleSheet.Parse(prefix + media);
        if (preparse) sheet.PreparseDeclarations();
        var item = new El("div", null, "row");
        var wide = new StyleEngine(new CssEnvironment(new MediaEnvironment { Width = 800 }));
        var narrow = new StyleEngine(new CssEnvironment(new MediaEnvironment { Width = 400 }));
        var first = wide.AddStyleSheet(sheet);
        Assert.True(sheet.DeclarationBlocksReady);
        Assert.Empty(narrow.AddStyleSheet(sheet).Diagnostics);
        Assert.Equal(.75f, narrow.Resolve(item, null).Opacity);
        Assert.Equal(.5f, wide.Resolve(item, null).Opacity);

        const string edited = prefix + "@media (min-width: 600px) { .row { width: wrong; opacity: .25 } } .unused { color: red }";
        var update = StyleSheet.ParseIncremental(edited, null, sheet, prefix.Length);
        if (preparse) update.PreparseDeclarations();
        var second = wide.ReplaceStyleSheet(first, update)!;
        var other = narrow.AddStyleSheet(update);
        Assert.Single(second.Diagnostics);
        Assert.Single(other.Diagnostics);
        Assert.False(update.DeclarationBlocksReady);
        Assert.Empty(first.Diagnostics);
        Assert.Equal(.25f, wide.Resolve(item, null).Opacity);
        Assert.Equal(.75f, narrow.Resolve(item, null).Opacity);
    }

    [Fact]
    public void Conditional_selector_lists_index_every_branch_and_keep_all_has_dependencies()
    {
        var env = new CssEnvironment(new MediaEnvironment { Width = 400 });
        var engine = CascadeTestHelper.Engine("""
            @media (min-width: 600px) {
                .lead:has(+ .next), .plain, .tail:has(> .badge) { opacity: .5 }
            }
            """, env: env);
        var item = new El("div", null, "plain");
        var tail = new El("div", null, "tail").Add(new El("div", null, "badge"));
        Assert.Equal(1f, engine.Resolve(item, null).Opacity);
        Assert.True(engine.HasInvalidation.IsRelevantClass("next"));
        Assert.True(engine.HasInvalidation.IsRelevantClass("badge"));
        Assert.True(engine.HasInvalidation.HasSiblingRelative);
        env.Media.Width = 800;
        Assert.True(engine.EnvironmentChanged());
        Assert.Equal(.5f, engine.Resolve(item, null).Opacity);
        Assert.Equal(.5f, engine.Resolve(tail, null).Opacity);
    }

    [Theory]
    [InlineData(800, 400, true)]
    [InlineData(800, 900, false)]
    [InlineData(400, 800, true)]
    [InlineData(400, 500, false)]
    public void Media_changes_compare_with_the_compiled_environment_even_before_a_rule_matches(int initial, int next, bool changed)
    {
        var env = new CssEnvironment(new MediaEnvironment { Width = initial, Height = 720 });
        var engine = CascadeTestHelper.Engine("""
            @media (min-width: 600px) {
                @media (min-height: 300px) {
                    .late { opacity: .5 }
                    @starting-style { .late { opacity: .25 } }
                }
            }
            """, env: env);
        var item = new El("div", null, "late");
        // 先编译样式表，但在切换环境前没有任何元素命中 .late 的常规规则。
        Assert.Equal(1f, engine.Resolve(new El("div"), null).Opacity);
        Assert.True(engine.HasStartingStyle(item));
        env.Media.Width = next;
        Assert.Equal(changed, engine.EnvironmentChanged());
        Assert.False(engine.EnvironmentChanged());
        Assert.Equal(next >= 600 ? .5f : 1f, engine.Resolve(item, null).Opacity);
        Assert.Equal(next >= 600 ? .25f : 1f, engine.ResolveStartingStyle(item, null).Opacity);
        env.Media.Height = 200;
        Assert.Equal(next >= 600, engine.EnvironmentChanged());
        Assert.Equal(1f, engine.ResolveStartingStyle(item, null).Opacity);
    }

    [Fact]
    public void Starting_style_probe_preserves_media_candidates_but_the_cascade_checks_the_current_environment()
    {
        var env = new CssEnvironment(new MediaEnvironment { Width = 400 });
        var engine = CascadeTestHelper.Engine("""
            .item { opacity: 1 }
            @media (min-width: 600px) {
                .item { opacity: .75 }
                @starting-style { .item { opacity: .5 } .item { opacity: .25 } }
            }
            """, env: env);
        var item = new El("div", null, "item");
        foreach (int width in new[] { 400, 800, 400 })
        {
            env.Media.Width = width;
            engine.EnvironmentChanged();
            Assert.True(engine.HasStartingStyle(item));
            Assert.Equal(width < 600 ? 1f : .75f, engine.Resolve(item, null).Opacity);
            Assert.Equal(width < 600 ? 1f : .25f, engine.ResolveStartingStyle(item, null).Opacity);
            Assert.True(engine.HasStartingStyle(item));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Starting_style_probes_keep_regular_pseudo_and_relational_matches_separate(bool batch)
    {
        var engine = CascadeTestHelper.Engine("""
            .row { opacity: .75 }
            @starting-style {
                .rows > .row:has(~ .end) { opacity: .25 }
                .rows > .end::before { opacity: .5 }
            }
            """);
        var first = new El("div", null, "row");
        var last = new El("div", null, "row end");
        var root = new El("section", null, "rows").Add(first, last);
        using var scope = batch ? engine.BeginRecalcBatch() : null;
        var parent = engine.Resolve(root, null);
        var style = engine.Resolve(last, parent);
        Assert.Equal(.75f, style.Opacity);
        Assert.False(engine.HasStartingStyle(last));
        Assert.True(engine.HasStartingStyle(first));
        Assert.False(engine.HasStartingStyle(first, PseudoElementKind.Before));
        Assert.True(engine.HasStartingStyle(last, PseudoElementKind.Before));
        Assert.False(engine.HasStartingStyle(last, PseudoElementKind.After));
        Assert.Equal(.5f, engine.ResolveStartingStyle(last, style, PseudoElementKind.Before).Opacity);
        Assert.False(engine.HasStartingStyle(last));
        Assert.Equal(.25f, engine.ResolveStartingStyle(first, parent).Opacity);
        Assert.Equal(.75f, engine.Resolve(first, parent).Opacity);
    }

    [Fact]
    public void Scoped_starting_style_candidates_are_conservative_after_unrelated_matches()
    {
        var engine = CascadeTestHelper.Engine("""
            .item { opacity: .75 }
            @scope (.panel) { @starting-style { .item { opacity: .25 } } }
            """);
        var inside = new El("p", null, "item");
        var outside = new El("p", null, "item");
        var panel = new El("div", null, "panel").Add(inside);
        var parent = engine.Resolve(panel, null);
        Assert.Equal(.75f, engine.Resolve(inside, parent).Opacity);
        Assert.True(engine.HasStartingStyle(inside));
        Assert.Equal(.25f, engine.ResolveStartingStyle(inside, parent).Opacity);
        Assert.True(engine.HasStartingStyle(outside));
        Assert.Equal(.75f, engine.ResolveStartingStyle(outside, null).Opacity);
        Assert.False(engine.HasStartingStyle(panel));
    }

    // ---------------- @container ----------------

    static (StyleEngine Engine, El Root, El Container, El Item) ContainerTree(string css, (float, float)? size, string containerCss = "")
    {
        var engine = CascadeTestHelper.Engine(".c { container-type: inline-size } .s { container-type: size } .n { container-name: card } " + containerCss + " " + css);
        var item = new El("p", null, "item");
        var container = new El("div", null, "c n").Add(new El("div").Add(item));
        var root = new El("body").Add(container);
        container.ContainerSize = size;
        return (engine, root, container, item);
    }

    static ComputedStyle Restyle(StyleEngine engine, El root)
    {
        // 两遍：第一遍得到容器的计算样式（宿主保存为 CurrentStyle），第二遍求值容器查询
        ComputedStyle? last = null;
        for (int pass = 0; pass < 2; pass++)
        {
            void Walk(El e, ComputedStyle? parent)
            {
                var s = engine.Resolve(e, parent);
                e.Style0 = s;
                last = s;
                foreach (var c in e.Children) Walk(c, s);
            }
            Walk(root, null);
        }
        return last!;
    }

    [Theory]
    [InlineData("(width > 400px)", 500, true)]
    [InlineData("(width > 400px)", 300, false)]
    [InlineData("(400px <= width <= 600px)", 500, true)]
    [InlineData("(min-width: 30em)", 500, true)]
    [InlineData("(inline-size < 25rem)", 300, true)]
    [InlineData("not (width < 100px)", 300, true)]
    [InlineData("(width > 100px) and (width < 200px)", 150, true)]
    [InlineData("(width > 1000px) or (width < 200px)", 150, true)]
    [InlineData("card (width > 100px)", 150, true)]
    [InlineData("other (width > 100px)", 150, false)]
    [InlineData("(height > 10px)", 150, false)]
    [InlineData("style(--x: 1)", 150, false)]
    public void Container_size_queries(string query, float width, bool matches)
    {
        var (engine, root, _, _) = ContainerTree($"@container {query} {{ .item {{ color: red }} }}", (width, 100));
        var s = Restyle(engine, root);
        Assert.Equal(matches ? "rgb(255, 0, 0)" : "rgb(0, 0, 0)", s.GetPropertyValueText("color"));
        Assert.NotEqual(0, (int)(s.Flags & ComputedStyleFlags.DependsOnContainer));
    }

    [Fact]
    public void Size_container_supports_block_queries_and_unknown_size_never_matches()
    {
        var (engine, root, container, _) = ContainerTree("@container (height >= 100px) and (orientation: landscape) { .item { color: red } }", (300, 100), ".c { container-type: size }");
        Assert.Equal("rgb(255, 0, 0)", Restyle(engine, root).GetPropertyValueText("color"));
        container.ContainerSize = null; // 尚未布局
        Assert.Equal("rgb(0, 0, 0)", Restyle(engine, root).GetPropertyValueText("color"));
        Assert.True(engine.HasContainerQueries);
    }

    [Fact]
    public void Nested_container_rules_and_nesting_inside_style_rules()
    {
        var (engine, root, _, _) = ContainerTree("@container (width > 100px) { @container card (width < 400px) { .item { color: red } } }"
            + " .item { @container (width > 1px) { font-size: 20px } }", (200, 0));
        var s = Restyle(engine, root);
        Assert.Equal("rgb(255, 0, 0)", s.GetPropertyValueText("color"));
        Assert.Equal("20px", s.GetPropertyValueText("font-size"));
    }

    [Fact]
    public void Container_units_resolve_against_the_nearest_container()
    {
        var (engine, root, _, item) = ContainerTree(".item { width: 50cqw; height: 10cqh; min-width: 10cqmin; padding-left: 1cqi }", (400, 300), ".c { container-type: size }");
        var s = Restyle(engine, root);
        Assert.Equal("200px", s.GetPropertyValueText("width"));
        Assert.Equal("30px", s.GetPropertyValueText("height"));
        Assert.Equal("30px", s.GetPropertyValueText("min-width"));
        Assert.Equal("4px", s.GetPropertyValueText("padding-left"));
        Assert.NotEqual(0, (int)(s.Flags & ComputedStyleFlags.DependsOnContainer));
        // 没有容器时按小视口
        var engine2 = CascadeTestHelper.Engine("p { width: 10cqw }", env: new CssEnvironment { SmallViewportWidthOverride = 500 });
        Assert.Equal("50px", engine2.Resolve(new El("p"), null).GetPropertyValueText("width"));
        Assert.True(item.Style0 is not null);
    }

    [Theory]
    [InlineData("@container { }")]
    [InlineData("@container none (width > 1px) { }")]
    [InlineData("@container card { }")]
    [InlineData("@container (width > 1px) and (width > 2px) or (width > 3px) { }")]
    public void Invalid_container_rules_are_dropped(string css)
    {
        var s = StyleSheet.Parse(css);
        Assert.Empty(s.Rules);
        Assert.Contains(s.Diagnostics, d => d.Code == CssDiagnosticCodes.InvalidAtRule);
    }

    [Fact]
    public void Shadcn_card_header_container_variant()
    {
        // shadcn 的 CardHeader：@container/card-header + @[...]:
        var (engine, _, _, _) = ContainerTree(".\\@container\\/card-header { container-type: inline-size; container-name: card-header }"
            + " @container card-header (width >= 20rem) { .item { display: grid } }", (400, 0));
        var e2 = new El("div", null, "@container/card-header") { ContainerSize = (400, 0) };
        var it = new El("p", null, "item");
        e2.Add(it);
        var r2 = new El("body").Add(e2);
        Assert.Equal(CssDisplay.Grid, Restyle(engine, r2).Display);
    }

    // ---------------- @container style(...) ----------------

    [Fact]
    public void Container_style_equality_queries_work_without_size_container_or_layout()
    {
        // 不需要 container-type: size/inline-size，也不需要布局尺寸；普通祖先即样式容器
        var engine = CascadeTestHelper.Engine("""
            .host { --theme: dark; --border: 1px  solid  red; --compact: 1; --case: Dark; }
            .item { color: black; }
            @container style(--theme: dark) { .item { color: red; } }
            @container style(--border: 1px solid red) { .item { background-color: blue; } }
            @container style(--compact: 1) { .item { padding-left: 8px; } }
            @container style(--case: dark) { .item { opacity: 0.2; } }
            """);
        var item = new El("p", null, "item");
        var host = new El("div", null, "host").Add(item);
        var root = new El("body").Add(host);

        // 单遍 ResolveTree 即可生效（无需预设 Style0 或 ContainerSize）
        var map = CascadeTestHelper.ResolveTree(engine, root);
        var s = map[item];
        Assert.Equal("rgb(255, 0, 0)", s.GetPropertyValueText("color"));
        Assert.Equal("rgb(0, 0, 255)", s.GetPropertyValueText("background-color"));
        Assert.Equal("8px", s.GetPropertyValueText("padding-left"));
        // 自定义属性值区分大小写：Dark != dark
        Assert.Equal(1f, s.Opacity);
        Assert.NotEqual(0, (int)(s.Flags & ComputedStyleFlags.DependsOnContainer));
        // 规则不会匹配自身：host 自身声明了 --theme: dark，但其祖先 body 未声明
        Assert.Equal("rgb(0, 0, 0)", map[host].GetPropertyValueText("color"));
    }

    [Fact]
    public void Container_style_boolean_queries_and_registered_properties()
    {
        var engine = CascadeTestHelper.Engine("""
            @property --accent { syntax: "<color>"; inherits: true; initial-value: red; }
            @property --gap { syntax: "<length>"; inherits: true; initial-value: 0px; }
            .default-box { font-size: 16px; }
            .custom-box { font-size: 16px; --accent: #0000ff; --gap: 2em; --flag: 0; }
            .reset-box { --flag: initial; }
            @container style(--flag) { .item { color: red; } }
            @container style(--accent) { .item { background-color: green; } }
            @container style(--accent: red) { .item { border-top-color: yellow; } }
            @container style(--accent: blue) { .item { border-bottom-color: purple; } }
            @container style(--gap: 32px) { .item { padding-left: 10px; } }
            @container style(--gap: 2em) { .item { padding-right: 12px; } }
            @container style(--flag: initial) { .item { margin-left: 4px; } }
            """);

        var itemDef = new El("span", null, "item");
        var itemCustom = new El("span", null, "item");
        var itemReset = new El("span", null, "item");
        var defBox = new El("div", null, "default-box").Add(itemDef);
        var customBox = new El("div", null, "custom-box").Add(itemCustom);
        var resetBox = new El("div", null, "reset-box").Add(itemReset);
        var root = new El("body").Add(defBox, customBox, resetBox);

        var map = CascadeTestHelper.ResolveTree(engine, root);

        // default-box：--accent 处于初始值 red，--flag 未定义
        Assert.Equal("rgb(0, 0, 0)", map[itemDef].GetPropertyValueText("color"));
        Assert.Equal("rgba(0, 0, 0, 0)", map[itemDef].GetPropertyValueText("background-color"));
        Assert.Equal("rgb(255, 255, 0)", map[itemDef].GetPropertyValueText("border-top-color"));
        Assert.Equal("4px", map[itemDef].GetPropertyValueText("margin-left"));

        // custom-box：--flag 为 0（非初始），--accent 为 #0000ff（匹配 blue），--gap 为 2em（32px）
        Assert.Equal("rgb(255, 0, 0)", map[itemCustom].GetPropertyValueText("color"));
        Assert.Equal("rgb(0, 128, 0)", map[itemCustom].GetPropertyValueText("background-color"));
        Assert.Equal("rgb(128, 0, 128)", map[itemCustom].GetPropertyValueText("border-bottom-color"));
        Assert.Equal("10px", map[itemCustom].GetPropertyValueText("padding-left"));
        Assert.Equal("12px", map[itemCustom].GetPropertyValueText("padding-right"));
        Assert.Equal("0px", map[itemCustom].GetPropertyValueText("margin-left"));

        // reset-box：--flag: initial 回到初始值
        Assert.Equal("rgb(0, 0, 0)", map[itemReset].GetPropertyValueText("color"));
        Assert.Equal("4px", map[itemReset].GetPropertyValueText("margin-left"));
    }

    [Fact]
    public void Container_style_named_containers_and_non_inherited_properties()
    {
        var engine = CascadeTestHelper.Engine("""
            @property --variant { syntax: "*"; inherits: false; initial-value: solid; }
            .card { container-name: card; --variant: outline; }
            .inner { --variant: ghost; }
            @container card style(--variant: outline) { .item { color: red; } }
            @container style(--variant: outline) { .item { background-color: blue; } }
            @container missing style(--variant: outline) { .item { opacity: 0.5; } }
            """);

        var item = new El("p", null, "item");
        var inner = new El("div", null, "inner").Add(item);
        var card = new El("div", null, "card").Add(inner);
        var root = new El("body").Add(card);

        var s = Restyle(engine, root);
        // 命名容器 card（即便 container-type: normal）跨过 inner 命中 card 上的 --variant: outline
        Assert.Equal("rgb(255, 0, 0)", s.GetPropertyValueText("color"));
        // 未命名查询只看最近祖先 inner（--variant: ghost），不命中 outline
        Assert.Equal("rgba(0, 0, 0, 0)", s.GetPropertyValueText("background-color"));
        // 不存在的容器名不命中
        Assert.Equal(1f, s.Opacity);
    }

    [Fact]
    public void Container_style_logical_combinators_var_and_size_mix()
    {
        var engine = CascadeTestHelper.Engine("""
            .sized { container-type: inline-size; container-name: card; --compact: 1; --theme: dark; --expected: dark; }
            .plain { --compact: 0; }
            @container (width > 400px) and style(--compact: 1) { .item { color: red; } }
            @container card (width >= 300px) and style(--theme: var(--expected)) { .item { background-color: green; } }
            @container not style(--compact: 1) { .item { padding-left: 6px; } }
            @container style((--theme: dark) and (not (--compact: 1))) { .item { padding-right: 8px; } }
            @container style((--theme: dark) and not (--compact: 1)) { .item { margin-left: 99px; } }
            @container style((--compact: 99) or (--theme: dark)) { .item { margin-top: 10px; } }
            @container (width > 400px) or style(--compact: 1) { .item { margin-bottom: 12px; } }
            @container style(color: red) or style(--theme: dark) { .item { border-top-width: 2px; border-top-style: solid; } }
            @container not style(color: red) { .item { opacity: 0.3; } }
            """);

        var item = new El("p", null, "item");
        var plain = new El("div", null, "plain").Add(item);
        var sized = new El("div", null, "sized") { ContainerSize = (500, 100) }.Add(plain);
        var root = new El("body").Add(sized);

        var s = Restyle(engine, root);
        // 组合尺寸查询时跳过了普通祖先 plain，直接查尺寸容器 sized（width=500, --compact=1）
        Assert.Equal("rgb(255, 0, 0)", s.GetPropertyValueText("color"));
        // var() 在 style() 内按容器自定义属性替换
        Assert.Equal("rgb(0, 128, 0)", s.GetPropertyValueText("background-color"));
        // 纯样式查询看最近祖先 plain（--compact=0, 继承 --theme=dark）
        Assert.Equal("6px", s.GetPropertyValueText("padding-left"));
        Assert.Equal("8px", s.GetPropertyValueText("padding-right"));
        // 缺少括号的 `and not (...)` 按规范无效（视为未知，不成立）
        Assert.Equal("0px", s.GetPropertyValueText("margin-left"));
        Assert.Equal("10px", s.GetPropertyValueText("margin-top"));
        // 未知特性 color: red 为 Unknown：Unknown or True = True，not Unknown = Unknown（不成立）
        Assert.Equal("2px", s.GetPropertyValueText("border-top-width"));
        Assert.Equal(1f, s.Opacity);

        // 容器尚未布局（ContainerSize = null）：(width > 400px) 为 Unknown
        // Unknown and True = Unknown（不成立）；Unknown or True = True（成立）
        sized.ContainerSize = null;
        var unlaid = Restyle(engine, root);
        Assert.Equal("rgb(0, 0, 0)", unlaid.GetPropertyValueText("color"));
        Assert.Equal("12px", unlaid.GetPropertyValueText("margin-bottom"));
    }

    [Fact]
    public void Container_style_nested_rules_and_pseudo_elements()
    {
        var engine = CascadeTestHelper.Engine("""
            .outer { --theme: dark; }
            .inner { --compact: 1; }
            @container style(--theme: dark) {
              @container style(--compact: 1) {
                .item { color: red; }
              }
            }
            .item {
              --badge: on;
              @container style(--theme: dark) {
                font-size: 20px;
              }
            }
            @container style(--badge: on) {
              .item::before { content: "!"; color: blue; }
            }
            """);

        var item = new El("div", null, "item");
        var inner = new El("div", null, "inner").Add(item);
        var outer = new El("div", null, "outer").Add(inner);
        var root = new El("body").Add(outer);

        var s = Restyle(engine, root);
        Assert.Equal("rgb(255, 0, 0)", s.GetPropertyValueText("color"));
        Assert.Equal("20px", s.GetPropertyValueText("font-size"));

        // 伪元素以原始元素本身为查询容器
        var before = engine.Resolve(item, s, PseudoElementKind.Before, null);
        Assert.Equal("rgb(0, 0, 255)", before.GetPropertyValueText("color"));
        Assert.NotEqual(0, (int)(before.Flags & ComputedStyleFlags.DependsOnContainer));
    }

    [Fact]
    public void Container_style_dynamic_toggle_and_matched_cache_isolation()
    {
        var engine = CascadeTestHelper.Engine("""
            .card { container-name: card; }
            .card.outline { --variant: outline; }
            .card.solid { --variant: solid; }
            .wrap { --variant: initial; }
            @container card style(--variant: outline) { .item { color: red; } }
            """);

        // 两个兄弟子树：card1(--variant: outline) 与 card2(--variant: solid)。
        // 各自的 .wrap 都把 --variant 重置为 initial，因此 wrap1 与 wrap2 经 MatchedCache 共享完全相同的 ComputedStyle 引用；
        // 但 item1 与 item2 的命名祖先 card 不同，MatchedCache 绝不能让 item2 误命中 item1 的结果。
        var item1 = new El("p", null, "item");
        var wrap1 = new El("div", null, "wrap").Add(item1);
        var card1 = new El("div", null, "card outline").Add(wrap1);

        var item2 = new El("p", null, "item");
        var wrap2 = new El("div", null, "wrap").Add(item2);
        var card2 = new El("div", null, "card solid").Add(wrap2);

        var root = new El("body").Add(card1, card2);

        void ResolveAll()
        {
            void Walk(El e, ComputedStyle? p)
            {
                var st = engine.Resolve(e, p);
                e.Style0 = st;
                foreach (var ch in e.Children) Walk(ch, st);
            }
            Walk(root, null);
        }

        ResolveAll();
        Assert.Equal("rgb(255, 0, 0)", item1.Style0!.GetPropertyValueText("color"));
        Assert.Equal("rgb(0, 0, 0)", item2.Style0!.GetPropertyValueText("color"));
        Assert.NotEqual(0, (int)(item1.Style0!.Flags & ComputedStyleFlags.DependsOnContainer));
        Assert.NotEqual(0, (int)(item2.Style0!.Flags & ComputedStyleFlags.DependsOnContainer));

        // 即使 item1 与 item2 传入完全相同的 parentStyle 引用，MatchedCache 也绝不能让 item2 误命中 item1 的结果
        long hitsBefore = engine.MatchedCacheHits;
        var sharedParent = wrap1.Style0!;
        Assert.Equal("rgb(255, 0, 0)", engine.Resolve(item1, sharedParent).GetPropertyValueText("color"));
        Assert.Equal("rgb(0, 0, 0)", engine.Resolve(item2, sharedParent).GetPropertyValueText("color"));
        Assert.Equal(hitsBefore, engine.MatchedCacheHits);

        // 动态切换：card1 改为 solid，card2 改为 outline
        card1.SetClasses("card solid");
        card2.SetClasses("card outline");
        ResolveAll();
        Assert.Equal("rgb(0, 0, 0)", item1.Style0!.GetPropertyValueText("color"));
        Assert.Equal("rgb(255, 0, 0)", item2.Style0!.GetPropertyValueText("color"));

        // 通过内联样式动态切回
        card1.Style("--variant: outline");
        ResolveAll();
        Assert.Equal("rgb(255, 0, 0)", item1.Style0!.GetPropertyValueText("color"));
    }

    // ---------------- 媒体特性 ----------------

    [Theory]
    [InlineData("(forced-colors: active)", false)]
    [InlineData("(forced-colors: none)", true)]
    [InlineData("(prefers-contrast: more)", false)]
    [InlineData("(prefers-contrast)", false)]
    [InlineData("(inverted-colors: none)", true)]
    [InlineData("(scripting: enabled)", true)]
    [InlineData("(scripting: none)", false)]
    [InlineData("(prefers-reduced-transparency: no-preference)", true)]
    [InlineData("(color-gamut: srgb)", true)]
    [InlineData("(color-gamut: p3)", false)]
    [InlineData("(dynamic-range: standard)", true)]
    [InlineData("(update: fast)", true)]
    [InlineData("(display-mode: standalone)", true)]
    public void New_media_features_default_environment(string query, bool expected)
    {
        var diags = new List<CssDiagnostic>();
        var mq = MediaQueryList.Parse(query, diags);
        Assert.Empty(diags);
        Assert.Equal(expected, mq.Matches(new MediaEnvironment()));
    }

    [Fact]
    public void New_media_features_follow_the_environment()
    {
        var env = new MediaEnvironment
        {
            ForcedColors = true, PrefersContrast = MediaContrastPreference.More, InvertedColors = true, Scripting = MediaScripting.None,
            PrefersReducedTransparency = true, ColorGamut = MediaColorGamut.P3, HighDynamicRange = true,
        };
        foreach (var q in new[] { "(forced-colors: active)", "(prefers-contrast: more)", "(prefers-contrast)", "(inverted-colors)", "(scripting: none)",
                     "(prefers-reduced-transparency)", "(color-gamut: p3)", "(color-gamut: srgb)", "(dynamic-range: high)" })
            Assert.True(MediaQueryList.Parse(q).Matches(env), q);
        Assert.False(MediaQueryList.Parse("(color-gamut: rec2020)").Matches(env));
        Assert.False(MediaQueryList.Parse("(scripting)").Matches(env));
    }

    [Fact]
    public void Forced_colors_rule_toggles_with_environment_changes()
    {
        var css = new CssEnvironment();
        var engine = CascadeTestHelper.Engine("a { color: red } @media (forced-colors: active) { a { color: blue } }", env: css);
        var a = new El("a");
        Assert.Equal("rgb(255, 0, 0)", engine.Resolve(a, null).GetPropertyValueText("color"));
        css.Media.ForcedColors = true;
        Assert.True(engine.EnvironmentChanged());
        Assert.Equal("rgb(0, 0, 255)", engine.Resolve(a, null).GetPropertyValueText("color"));
    }
}
