using System.Linq;
using System.Threading.Tasks;
using StreamMark.Core.Model;
using StreamMark.Core.Parsing;
using StreamMark.Core.Streaming;

namespace AwAUI.Markdown.UnitTests;

/// <summary>GitHub issue #44：连续脚注定义与自定义行内规则递归解析的回归测试。</summary>
public sealed class StreamMarkParsingRegressionTests
{
    [Theory]
    [InlineData("[^1]: 甲\n[^note]: 乙\n")]
    [InlineData("[^1]: 甲\n[^2]: 乙\n")]
    [InlineData("[^1]: 甲\r\n[^2]: 乙\r\n")]
    [InlineData("[^1]: 甲\n   [^2]: 乙\n")]
    [InlineData("[^1]: > 甲\n[^2]: 乙\n")]
    [InlineData("[^1]: - 甲\n[^2]: 乙\n")]
    public void ConsecutiveFootnoteDefinitions_AreParsedSeparately(string definitions)
    {
        var footnotes = MarkdownParser.Parse("正文[^1]。\n\n" + definitions)
            .OfType<FootnotesBlock>().Single().Footnotes;

        Assert.Equal(2, footnotes.Length);
    }

    [Fact]
    public void FootnoteContinuationLines_StayInTheSameDefinition()
    {
        var footnotes = MarkdownParser.Parse("正文[^1]。\n\n[^1]: first\nlazy\n    indented\n[^2]: second\n")
            .OfType<FootnotesBlock>().Single().Footnotes;

        Assert.Equal(2, footnotes.Length);
        var first = Assert.IsType<ParagraphBlock>(Assert.Single(footnotes[0].Children));
        Assert.Equal("first lazy indented", first.Content.Text);
    }

    [Fact]
    public void FootnoteDefinitionSyntax_DoesNotInterruptAnOrdinaryParagraph()
    {
        var blocks = MarkdownParser.Parse("正文\n[^1]: 不是定义\n");

        Assert.DoesNotContain(blocks, b => b is FootnotesBlock);
    }

    [Fact]
    public async Task ConsecutiveFootnoteDefinitions_StreamedCharByChar_MatchOneShotParse()
    {
        const string markdown = "正文甲[^1]，乙[^note]。\n\n[^1]: 第一条脚注\n[^note]: 带标签脚注\n\n结尾。\n";

        var document = new StreamingDocument();
        foreach (var ch in markdown)
        {
            document.Append(ch.ToString());
        }
        document.Complete();
        await document.WhenIdle();

        var footnotes = Enumerable.Range(0, document.Latest.Count)
            .Select(i => document.Latest[i])
            .OfType<FootnotesBlock>().Single().Footnotes;
        Assert.Equal(["第一条脚注", "带标签脚注"],
            footnotes.Select(f => ((ParagraphBlock)f.Children.Single()).Content.Text));
    }

    [Theory]
    [InlineData("[link ==a]b==", "[link a]b")]
    [InlineData("![img ==a]b==", "![img a]b")]
    [InlineData("[x ==]== y", "[x ] y")]
    public void ParseInlines_UnmatchedCloseBracket_IsLiteralText(string markdown, string expected)
    {
        Assert.Equal(expected, ParseWithHighlight(markdown).Text);
    }

    [Fact]
    public void ParseInlines_UnmatchedCloseBracket_LeavesOuterLinkOpen()
    {
        var content = ParseWithHighlight("[a ==b]c== d](https://example.com)");

        Assert.Equal("a b]c d", content.Text);
        Assert.Equal("https://example.com", Assert.Single(content.Links).Url);
    }

    [Fact]
    public void ParseInlines_LinkInsideSlice_StillDeactivatesOuterBracket()
    {
        var content = ParseWithHighlight("[a ==[b](/inner)== c](/outer)");

        Assert.Equal("/inner", Assert.Single(content.Links).Url);
    }

    [Theory]
    [InlineData("==a ` b== then `code`", "code", InlineStyle.Code)]
    [InlineData("==a `` b== then ``code``", "code", InlineStyle.Code)]
    public void ParseInlines_UnmatchedBacktickInSlice_DoesNotAffectOuterText(string markdown, string styled, InlineStyle style)
    {
        var content = ParseWithHighlight(markdown);

        Assert.Contains(content.Spans, s => s.Style == style && content.Text.Substring(s.Start, s.Length) == styled);
    }

    [Theory]
    [InlineData("==a \\( b== then \\(x\\)")]
    [InlineData("==a \\[ b== then \\[x\\]")]
    public void ParseInlines_UnmatchedMathDelimiterInSlice_DoesNotAffectOuterText(string markdown)
    {
        var content = ParseWithHighlight(markdown);

        Assert.Equal("x", Assert.Single(content.Objects).Value);
    }

    private static InlineContent ParseWithHighlight(string markdown)
    {
        var profile = new MarkdownProfileBuilder().AddInlineRule(new HighlightRule()).Build();
        return Assert.IsType<ParagraphBlock>(Assert.Single(MarkdownParser.Parse(markdown, profile))).Content;
    }

    private sealed class HighlightRule : IInlineSyntaxRule
    {
        public string OpeningCharacters => "=";

        public bool TryMatch(ReadOnlySpan<char> text, InlineSyntaxContext context, out int consumed)
        {
            consumed = 0;
            if (!text.StartsWith("=="))
            {
                return false;
            }
            var close = text[2..].IndexOf("==");
            if (close <= 0)
            {
                return false;
            }
            context.ParseInlines(text.Slice(2, close), InlineStyle.Mark);
            consumed = close + 4;
            return true;
        }
    }
}
