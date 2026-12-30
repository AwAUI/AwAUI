using AwAUI.Css.Syntax;

namespace AwAUI.Css.UnitTests;

public class DeclarationScanTests
{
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
