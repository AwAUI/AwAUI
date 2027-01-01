using AwAUI.Css.Cascade;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.UnitTests;

public class DeclarationScanTests
{
    [Fact]
    public void Inline_variants_require_the_same_base_and_exact_declaration()
    {
        var engine = new StyleEngine();
        var basis = ComputedStyle.Initial;
        var other = Cascade.CascadeTestHelper.One("x { height: 5px }", new El("x"));
        using var batch = engine.BeginRecalcBatch();
        for (int i = 0; i < 256; ++i)
            Assert.True(engine.TryApplySimpleInlineFast(basis, "width:1px", out _));
        Assert.True(engine.TryApplySimpleInlineFast(basis, "width:1px", out var first));
        Assert.True(engine.TryApplySimpleInlineFast(basis, new string("width:1px".AsSpan()), out var again));
        Assert.Same(first, again);
        Assert.True(engine.TryApplySimpleInlineFast(other, "width:1px", out var second));
        Assert.Equal(other.Height, second.Height);
        Assert.True(engine.TryApplySimpleInlineFast(basis, "width:2px", out var third));
        Assert.NotEqual(first.Width, third.Width);
        Assert.False(engine.TryApplySimpleInlineFast(basis, "width:1px!important", out var fallback));
        Assert.Same(basis, fallback);
    }

    [Fact]
    public void Inline_variant_collisions_never_return_another_width()
    {
        var engine = new StyleEngine();
        using var batch = engine.BeginRecalcBatch();
        var basis = ComputedStyle.Initial;
        var builder = new StyleBuilder();
        for (int i = 1; i <= 9000; ++i)
        {
            string text = $"width:{i % 5003 + 1}px";
            Assert.True(CssInlineStyle.TryApplySimpleFast(basis, text, builder, out var expected));
            Assert.True(engine.TryApplySimpleInlineFast(basis, text, out var actual));
            Assert.Equal(expected.Width, actual.Width);
        }
    }

    [Theory]
    [InlineData(".one .two", "\r\n  ")]
    [InlineData("a > #id", "")]
    [InlineData(@".\31 st:hover", "\t\f")]
    [InlineData(".a, .b", " /**/ ")]
    public void Style_block_preserves_selector_and_nested_ranges(string selector, string gap)
    {
        string css = "\uFEFF\r\n" + selector + gap + "{ color:red; & .child\r\n { width: 2px } }";
        var sheet = StyleSheet.Parse(css);
        Assert.Empty(sheet.Diagnostics);
        var rule = Assert.IsType<CssStyleRule>(Assert.Single(sheet.Rules));
        Assert.Equal(selector, rule.SelectorText);
        Assert.Equal(new SourcePosition(3, 2, 1), rule.PreludeRange.Start);
        Assert.Equal(3 + selector.Length, rule.PreludeRange.End.Offset);
        Assert.Equal(css.Length, rule.Range.End.Offset);
        var child = Assert.IsType<CssStyleRule>(Assert.Single(rule.ChildRules));
        Assert.Equal("& .child", child.SelectorText);
        Assert.Equal(css.IndexOf('&'), child.Range.Start.Offset);
        Assert.Equal(css.IndexOf('}') + 1, child.Range.End.Offset);
    }

    [Theory]
    [InlineData("#123")]
    [InlineData(":unsupported")]
    [InlineData("a,")]
    public void Invalid_selector_still_consumes_the_block_and_preserves_diagnostics(string selector)
    {
        const string tail = "{ b{color:green} } .ok{color:red}";
        var compact = StyleSheet.Parse(selector + "    " + tail);
        var general = StyleSheet.Parse(selector + "/**/" + tail);
        Assert.NotEmpty(compact.Diagnostics);
        Assert.Equal(general.Diagnostics.Select(d => d.Code), compact.Diagnostics.Select(d => d.Code));
        Assert.Equal(".ok", Assert.IsType<CssStyleRule>(Assert.Single(compact.Rules)).SelectorText);
        Assert.Equal(general.Rules[0].Range, compact.Rules[0].Range);
    }

    [Theory]
    [InlineData("var(--Accent)")]
    [InlineData("var(--a-2)")]
    [InlineData("var(--a, rgb(2 3 4))")]
    [InlineData("var( --a )")]
    [InlineData(@"var(--\61 bc)")]
    [InlineData("var(--é)")]
    [InlineData("VAR(--A)")]
    public void Variable_argument_text_and_offsets_match_general_tokenization(string value)
    {
        const string prefix = "\uFEFF\r\ncolor: ";
        var d = Assert.Single(StyleSheet.ParseDeclarations(prefix + value + " !important;"));
        var fn = Assert.IsType<CssFunction>(Assert.Single(d.Value));
        var reference = Assert.IsType<CssFunction>(Assert.Single(CssComponentValue.ParseList(value)));
        Assert.True(d.Important);
        Assert.True(fn.IsClosed);
        Assert.Equal(value, d.ValueText);
        Assert.Equal(reference.Name, fn.Name);
        Assert.Equal(reference.ToCss(), fn.ToCss());
        Assert.Equal(new SourcePosition(prefix.Length, 2, 8), fn.Range.Start);
        Assert.Equal(prefix.Length + value.Length, fn.Range.End.Offset);
        Assert.Equal(reference.Arguments.Count, fn.Arguments.Count);
        for (int i = 0; i < fn.Arguments.Count; i++)
        {
            Assert.Equal(prefix.Length + reference.Arguments[i].Range.Start.Offset, fn.Arguments[i].Range.Start.Offset);
            Assert.Equal(prefix.Length + reference.Arguments[i].Range.End.Offset, fn.Arguments[i].Range.End.Offset);
        }
    }

    [Theory]
    [InlineData("width: 1px; height: 3px; opacity: 200%; top: -2px")]
    [InlineData("; MiN-WiDth: 25%; bottom: 0; left: 9.5px; opacity: -.1")]
    [InlineData("top: 2px; top: 3px; RIGHT: -5%; max-height: 14px")]
    public void Simple_inline_writes_match_the_full_cascade(string text)
    {
        // 快路径以已经级联的样式为基础；根元素的 display 此时已经块级化。
        var basis = Cascade.CascadeTestHelper.One("x {}", new El("x"));
        Assert.True(CssInlineStyle.TryApplySimpleFast(basis, text, new StyleBuilder(), out var fast));
        var full = Cascade.CascadeTestHelper.One("x { " + text + " }", new El("x"));
        Assert.Equal(full.BoxGroup, fast.BoxGroup);
        Assert.Equal(full.PositionGroup, fast.PositionGroup);
        Assert.Equal(full.EffectsGroup, fast.EffectsGroup);
        Assert.Equal(CssInlineStyle.ParseDeclarations(text).Select(d => d.ValueText), CssInlineStyle.Parse(text).Declarations.Select(d => d.ValueText));
    }

    [Theory]
    [InlineData("width: 20px !important")]
    [InlineData("top: 2px; left: 3/**/px")]
    [InlineData(@"width: 2p\78")]
    [InlineData("opacity: var(--opacity)")]
    [InlineData("width: 1px; top: 2px; height: 3px; left: 4px; right: 5px")]
    public void Non_simple_inline_falls_back_without_writing(string text)
    {
        var basis = ComputedStyle.Initial;
        var builder = new StyleBuilder();
        Assert.False(CssInlineStyle.TryApplySimpleFast(basis, text, builder, out var result));
        Assert.Same(basis, result);
        Assert.False(builder.AnyGroupOwned);
    }

    [Theory]
    [InlineData("a\nb\n\nc\n")]
    [InlineData("\uFEFFa\r\nb\r\n\fc\n")]
    public void Range_line_hint_handles_forward_and_backward_lookups(string text)
    {
        var source = new CssSourceText(text);
        var reference = new CssSourceText(text);
        for (int start = source.Text.Length; start >= 0; start--)
            for (int end = start; end <= source.Text.Length; end++)
                Assert.Equal(new SourceRange(reference.GetPosition(start), reference.GetPosition(end)), source.GetRange(start, end));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")]
    public void Single_line_inline_ranges_count_the_bom_only_in_offsets(string bom)
    {
        const string body = "color: red; margin: 2px 4px !important; width: bad";
        var diagnostics = new List<CssDiagnostic>();
        var style = CssInlineStyle.Parse(bom + body, diagnostics);
        var margin = style.Declarations[1];
        int start = body.IndexOf("2px", StringComparison.Ordinal);
        Assert.Equal(new SourcePosition(start + bom.Length, 1, start + 1), margin.ValueRange.Start);
        Assert.Equal(new SourcePosition(start + bom.Length + 7, 1, start + 8), margin.ValueRange.End);
        Assert.Equal(4, style.Block.ImportantDeclarations.Count);
        Assert.All(style.Block.ImportantDeclarations, d => Assert.Same(margin, d.Source));
        Assert.Equal(style.Declarations[2].ValueRange, Assert.Single(diagnostics).Range);
    }

    [Fact]
    public void Top_level_braces_must_stand_alone_except_in_custom_properties()
    {
        var only = Assert.Single(StyleSheet.ParseDeclarations("x: /**/ {a:b}  !important;"));
        Assert.True(only.Important);
        Assert.Equal("{a:b}", only.ValueText);
        Assert.Empty(StyleSheet.ParseDeclarations("x: {a:b} tail;"));
        Assert.Empty(StyleSheet.ParseDeclarations("x: head {a:b};"));
        Assert.Equal("{a:b} tail", Assert.Single(StyleSheet.ParseDeclarations("--x: {a:b} tail;")).ValueText);
    }

    [Fact]
    public void Declaration_boundaries_keep_original_offsets_and_custom_property_case()
    {
        const string css = "\uFEFF\r\nCoLoR:red!important;\r\n--My-Var: ;\r\nwidth:!important;";
        var diagnostics = new List<CssDiagnostic>();
        var declarations = StyleSheet.ParseDeclarations(css, diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal(3, declarations.Count);
        var color = declarations[0];
        Assert.Equal("color", color.Name);
        Assert.Equal(new SourceRange(new(3, 2, 1), new(8, 2, 6)), color.NameRange);
        Assert.Equal(new SourceRange(new(9, 2, 7), new(12, 2, 10)), color.ValueRange);
        Assert.Equal(css.IndexOf(';'), color.Range.End.Offset);
        Assert.True(color.Important);
        var custom = declarations[1];
        Assert.Equal("--My-Var", custom.Name);
        Assert.True(custom.ValueRange.IsEmpty);
        Assert.Equal(new SourcePosition(css.IndexOf(" ;", StringComparison.Ordinal), 3, 10), custom.ValueRange.Start);
        Assert.Equal(custom.ValueRange.End, custom.Range.End);
        Assert.True(declarations[2].Important);
        Assert.True(declarations[2].ValueRange.IsEmpty);
        Assert.Equal(7, declarations[2].ValueRange.Start.Column);
    }

    [Theory]
    [InlineData("color:")]
    [InlineData("COLOR /**/:")]
    [InlineData(@"c\6f lor:")]
    public void Discarded_separators_do_not_change_component_values(string head)
    {
        const string value = "fn([a;b],{x:y},';'/**/)";
        string css = head + value + ";--变量:blue";
        var declarations = StyleSheet.ParseDeclarations(css);
        Assert.Equal(2, declarations.Count);
        Assert.Equal("color", declarations[0].Name);
        Assert.Equal(value, declarations[0].ValueText);
        var function = Assert.IsType<CssFunction>(Assert.Single(declarations[0].Value));
        Assert.True(function.IsClosed);
        Assert.Equal(head.Length + value.Length, function.Range.End.Offset);
        var square = Assert.IsType<CssSimpleBlock>(function.Arguments[0]);
        Assert.True(square.IsClosed);
        Assert.Equal(3, square.Values.Count);
        Assert.Equal("--变量", declarations[1].Name);
        Assert.Equal("blue", declarations[1].ValueText);
    }

    [Fact]
    public void Nested_selector_rewind_and_sibling_rules_own_their_results()
    {
        const string css = ".p{color:red;a:hover{opacity:1;&:focus{width:2px}}color:green} .q{opacity:0}";
        var sheet = StyleSheet.Parse(css);
        Assert.Empty(sheet.Diagnostics);
        Assert.Equal(2, sheet.Rules.Count);
        var parent = Assert.IsType<CssStyleRule>(sheet.Rules[0]);
        Assert.Equal("red", Assert.Single(parent.Declarations).ValueText);
        var hover = Assert.IsType<CssStyleRule>(parent.ChildRules[0]);
        Assert.Equal("a:hover", hover.SelectorText);
        Assert.Equal(css.IndexOf("a:hover", StringComparison.Ordinal), hover.Range.Start.Offset);
        Assert.Equal("1", Assert.Single(hover.Declarations).ValueText);
        var focus = Assert.IsType<CssStyleRule>(Assert.Single(hover.ChildRules));
        Assert.Same(hover, focus.Parent);
        Assert.Equal("2px", Assert.Single(focus.Declarations).ValueText);
        var trailing = Assert.IsType<CssNestedDeclarationsRule>(parent.ChildRules[1]);
        Assert.Equal("green", Assert.Single(trailing.Declarations).ValueText);
        Assert.Equal("0", Assert.Single(Assert.IsType<CssStyleRule>(sheet.Rules[1]).Declarations).ValueText);
    }
}
