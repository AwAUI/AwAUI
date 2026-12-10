using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Syntax;
using static AwAUI.Markup.UnitTests.TestUtil;

namespace AwAUI.Markup.UnitTests;

/// <summary>
/// 编辑态保真（design/17）：不完整的成员访问、未闭合的开始标签与细粒度子区间。
/// 这些行为是 IDE 补全、语义着色与格式化在“正在输入”的文档上工作的前提。
/// </summary>
public class EditingFidelityTests
{
    // ---------------------------------------------------------------- 不完整的成员访问

    [Theory]
    [InlineData("@item.", "item.", 5)]
    [InlineData("@item?.", "item?.", 6)]
    [InlineData("@item!.", "item!.", 6)]
    [InlineData("@items[0].", "items[0].", 9)]
    [InlineData("@user.Name.", "user.Name.", 10)]
    public void Incomplete_member_access_stays_in_expression(string text, string code, int dot)
    {
        var tree = MarkupSyntaxTree.Parse(text);
        CheckSpans(tree);
        var expr = Assert.IsType<ExpressionSyntax>(Assert.Single(tree.Root.Items));
        Assert.False(expr.IsExplicit);
        Assert.True(expr.IsIncompleteMemberAccess);
        Assert.Equal(code, expr.Code);
        Assert.Equal(new TextSpan(1, code.Length), expr.CodeSpan);
        Assert.Equal(new TextSpan(0, text.Length), expr.Span);

        // 诊断落在末尾的成员访问符 . 上（由 MarkupValidator 报告）
        var diag = Assert.Single(Diagnose(text), d => d.Code == DiagnosticCodes.IncompleteMemberAccess);
        Assert.Equal(new TextSpan(dot, 1), diag.Span);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Theory]
    [InlineData("@item?.prop")]
    [InlineData("@item!.prop")]
    [InlineData("@item.Name")]
    [InlineData("@items[0].Name")]
    public void Complete_member_access_is_not_incomplete(string text)
    {
        var expr = Assert.IsType<ExpressionSyntax>(Assert.Single(MarkupSyntaxTree.Parse(text).Root.Items));
        Assert.False(expr.IsIncompleteMemberAccess);
        Assert.DoesNotContain(Diagnose(text), d => d.Code == DiagnosticCodes.IncompleteMemberAccess);
    }

    [Fact]
    public void Unclosed_index_after_dot_recovers_before_following_markup()
    {
        // @obj[ 未闭合：表达式在标记开始处截断，后面的 <div/> 仍是独立的元素
        const string text = "@obj[ <div/>";
        var tree = MarkupSyntaxTree.Parse(text);
        CheckSpans(tree);
        var expr = Assert.IsType<ExpressionSyntax>(tree.Root.Items[0]);
        Assert.Equal("obj[ ", expr.Code);
        Assert.Contains(tree.Diagnostics, d => d.Code == DiagnosticCodes.UnbalancedDelimiter);
        var div = Assert.IsType<ElementSyntax>(tree.Root.Items[1]);
        Assert.Equal("div", div.Name);
        Assert.Equal(new TextSpan(6, text.Length - 6), div.Span);
    }

    [Fact]
    public void Incomplete_member_access_followed_by_open_paren_recovers()
    {
        const string text = "@item?.(";
        var tree = MarkupSyntaxTree.Parse(text);
        CheckSpans(tree);
        var expr = Assert.IsType<ExpressionSyntax>(Assert.Single(tree.Root.Items));
        Assert.True(expr.IsIncompleteMemberAccess);
        Assert.Equal("item?.(", expr.Code);
        Assert.Contains(tree.Diagnostics, d => d.Code == DiagnosticCodes.UnbalancedDelimiter);
        Assert.Contains(Diagnose(text), d => d.Code == DiagnosticCodes.IncompleteMemberAccess && d.Span == new TextSpan(6, 1));
    }

    // ---------------------------------------------------------------- 未完成的开始标签

    [Fact]
    public void Open_tag_truncated_at_eof_is_bounded()
    {
        const string text = "<div><Button ";
        var tree = MarkupSyntaxTree.Parse(text);
        CheckSpans(tree);
        var div = Assert.IsType<ElementSyntax>(tree.Root.Items[0]);
        var inc = Assert.IsType<IncompleteElementSyntax>(Assert.Single(div.Children));
        Assert.Equal("Button", inc.Name);
        Assert.Equal(new TextSpan(6, 6), inc.NameSpan);
        Assert.Equal(new TextSpan(5, text.Length - 5), inc.Span);
        Assert.Equal(new TextSpan(text.Length, 0), inc.ReasonSpan);
        Assert.Contains(tree.Diagnostics, d => d.Code == DiagnosticCodes.UnclosedTag);
    }

    [Fact]
    public void Open_tag_with_attribute_truncated_at_eof_keeps_attribute()
    {
        const string text = "<Tag attr=\"x\"";
        var tree = MarkupSyntaxTree.Parse(text);
        CheckSpans(tree);
        var inc = Assert.IsType<IncompleteElementSyntax>(Assert.Single(tree.Root.Items));
        Assert.Equal("Tag", inc.Name);
        Assert.Equal(new TextSpan(0, text.Length), inc.Span);
        var attr = Assert.Single(inc.Attributes);
        Assert.Equal("attr", attr.Name);
        Assert.Equal(new TextSpan(5, 8), attr.Span);
        Assert.Contains(tree.Diagnostics, d => d.Code == DiagnosticCodes.UnclosedTag);
    }

    [Fact]
    public void Unclosed_generic_type_arguments_do_not_swallow_following_markup()
    {
        var tree = MarkupSyntaxTree.Parse("<Gen< <div/>");
        CheckSpans(tree);
        var inc = Assert.IsType<IncompleteElementSyntax>(tree.Root.Items[0]);
        Assert.Equal("Gen", inc.Name);
        Assert.Equal(new TextSpan(0, 5), inc.Span);
        Assert.Equal(new TextSpan(4, 1), inc.ReasonSpan);
        var div = Assert.IsType<ElementSyntax>(tree.Root.Items[2]);
        Assert.Equal("div", div.Name);
        Assert.Contains(tree.Diagnostics, d => d.Code == DiagnosticCodes.UnclosedTag);

        var eof = MarkupSyntaxTree.Parse("<Gen<");
        CheckSpans(eof);
        var inc2 = Assert.IsType<IncompleteElementSyntax>(Assert.Single(eof.Root.Items));
        Assert.Equal("Gen", inc2.Name);
        Assert.Equal(new TextSpan(0, 5), inc2.Span);
    }

    [Fact]
    public void Lone_angle_bracket_is_text_and_does_not_throw()
    {
        var tree = MarkupSyntaxTree.Parse("<");
        CheckSpans(tree);
        Assert.Equal("<", Assert.IsType<TextSyntax>(Assert.Single(tree.Root.Items)).Text);
        Assert.Contains(tree.Diagnostics, d => d.Code == DiagnosticCodes.UnclosedTag);
    }

    // ---------------------------------------------------------------- 子区间

    [Fact]
    public void Sub_spans_are_exact()
    {
        const string text = """
            <Grid<int>></Grid>
            <div @bind:event="change">x</div>
            @if (a) { <text>y</text> } else if (b) { <text>n</text> } else { <text>z</text> }
            @foreach (var x in xs) { <Row @key="x" /> }
            @switch (k) { case 1: <A/> break; default: break; }
            """;
        var tree = MarkupSyntaxTree.Parse(text);
        CheckSpans(tree);
        var all = tree.Root.DescendantNodes().ToList();

        var grid = all.OfType<ElementSyntax>().Single(e => e.Name == "Grid");
        int gridOpen = text.IndexOf("<Grid<", StringComparison.Ordinal);
        Assert.Equal(new TextSpan(gridOpen + 1, 4), grid.NameSpan);
        Assert.Equal(grid.NameSpan, grid.OpenTagNameSpan);
        Assert.Equal("int", grid.TypeArguments);
        Assert.Equal(new TextSpan(gridOpen + 6, 3), grid.TypeArgumentsSpan);
        Assert.Equal(new TextSpan(text.IndexOf("</Grid>", StringComparison.Ordinal) + 2, 4), grid.EndTagNameSpan);

        var div = all.OfType<ElementSyntax>().Single(e => e.Name == "div");
        var bind = Assert.Single(div.Attributes);
        Assert.Equal(new TextSpan(text.IndexOf("@bind:event", StringComparison.Ordinal), 11), bind.NameSpan);
        Assert.Equal("event", bind.Parameter);
        Assert.Equal(new TextSpan(text.IndexOf(":event", StringComparison.Ordinal) + 1, 5), bind.ParameterSpan);

        var ifs = all.OfType<IfSyntax>().Single();
        Assert.Equal(3, ifs.Branches.Count);
        int ifStart = text.IndexOf("@if", StringComparison.Ordinal);
        int elseIfStart = text.IndexOf("else if", StringComparison.Ordinal);
        int elseStart = text.IndexOf("else", elseIfStart + "else if".Length, StringComparison.Ordinal);
        Assert.Equal(new TextSpan(ifStart, 3), ifs.Branches[0].KeywordSpan);
        Assert.Equal(new TextSpan(elseIfStart, 7), ifs.Branches[1].KeywordSpan);
        Assert.Equal(new TextSpan(elseStart, 4), ifs.Branches[2].KeywordSpan);
        Assert.Equal("@if", text.Substring(ifs.Branches[0].KeywordSpan!.Value.Start, ifs.Branches[0].KeywordSpan!.Value.Length));
        Assert.Equal("else if", text.Substring(ifs.Branches[1].KeywordSpan!.Value.Start, ifs.Branches[1].KeywordSpan!.Value.Length));

        var loop = all.OfType<LoopSyntax>().Single();
        int foreachStart = text.IndexOf("@foreach", StringComparison.Ordinal);
        Assert.Equal(new TextSpan(foreachStart, 8), loop.KeywordSpan);

        var sw = all.OfType<SwitchSyntax>().Single();
        int switchStart = text.IndexOf("@switch", StringComparison.Ordinal);
        Assert.Equal(new TextSpan(switchStart, 7), sw.KeywordSpan);
        Assert.Equal(new TextSpan(text.IndexOf('{', switchStart), 1), sw.BraceSpan);
        Assert.Equal("@switch", text.Substring(sw.KeywordSpan!.Value.Start, sw.KeywordSpan!.Value.Length));
    }

    // ---------------------------------------------------------------- 未闭合的结构保留已解析内容

    [Fact]
    public void Unclosed_code_body_keeps_parsed_markup()
    {
        var tree = MarkupSyntaxTree.Parse("@{ <div/>");
        CheckSpans(tree);
        var block = Assert.IsType<StatementBlockSyntax>(Assert.Single(tree.Root.Items));
        Assert.False(block.Body.IsClosed);
        Assert.Equal("div", Assert.Single(block.Body.Nodes.OfType<ElementSyntax>()).Name);
    }

    [Fact]
    public void Unclosed_control_flow_body_keeps_parsed_markup()
    {
        var tree = MarkupSyntaxTree.Parse("@if (x) { <span/>");
        CheckSpans(tree);
        var branch = Assert.Single(Assert.IsType<IfSyntax>(Assert.Single(tree.Root.Items)).Branches);
        Assert.False(branch.Body.IsClosed);
        Assert.Equal("span", Assert.Single(branch.Body.Nodes.OfType<ElementSyntax>()).Name);
    }

    [Fact]
    public void Unclosed_style_block_keeps_content()
    {
        const string text = "<style>.a { color: red; }";
        var tree = MarkupSyntaxTree.Parse(text);
        CheckSpans(tree);
        var style = Assert.IsType<StyleBlockSyntax>(Assert.Single(tree.Root.Items));
        Assert.False(style.IsClosed);
        Assert.Equal(".a { color: red; }", style.Content);
        Assert.Equal(new TextSpan(7, text.Length - 7), style.ContentSpan);
    }

    // ---------------------------------------------------------------- 任意截断都不抛异常、区间合法

    [Fact]
    public void Every_prefix_of_a_realistic_document_parses_within_bounds()
    {
        const string document = """
            <Grid<int> Items="@items">
              @if (items.Count > 0) {
                @foreach (var item in items) {
                  <Row @key="item.Id" Title="@item.Name.">
                    @switch (item.Kind) { case Kind.A: <text>A</text> break; default: <text>?</text> break; }
                  </Row>
                }
              } else {
                <text>empty</text>
              }
            </Grid>
            @code {
              int Count => items.Count;
            }
            <style>
              .a { color: red; }
            </style>
            """;
        for (int i = 0; i <= document.Length; i++)
        {
            string text = document.Substring(0, i);
            var tree = MarkupSyntaxTree.Parse(text);
            CheckSpans(tree);
            foreach (var d in tree.Diagnostics)
            {
                Assert.InRange(d.Span.Start, 0, text.Length);
                Assert.InRange(d.Span.End, d.Span.Start, text.Length);
            }
            // 检查器（AW4013 等）与结果树同样不能抛异常
            foreach (var d in MarkupCompiler.Analyze(text).Diagnostics)
            {
                Assert.InRange(d.Span.Start, 0, text.Length);
                Assert.InRange(d.Span.End, d.Span.Start, text.Length);
            }
        }
    }

    [Fact]
    public void Crlf_and_lf_produce_the_same_expression_code()
    {
        foreach (string newline in new[] { "\n", "\r\n" })
        {
            string text = "<div>" + newline + "  @item." + newline + "</div>";
            var expr = Assert.Single(((ElementSyntax)MarkupSyntaxTree.Parse(text).Root.Items[0]).Children.OfType<ExpressionSyntax>());
            Assert.Equal("item.", expr.Code);
            Assert.True(expr.IsIncompleteMemberAccess);
        }
    }
}
