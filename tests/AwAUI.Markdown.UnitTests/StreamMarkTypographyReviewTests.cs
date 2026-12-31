using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI;
using StreamMark.AwAUI;
using StreamMark.AwAUI.Rendering;
using StreamMark.AwAUI.Themes;
using Xunit;

namespace AwAUI.Markdown.UnitTests;

public sealed class StreamMarkTypographyReviewTests : IDisposable
{
    private const string Document = "## ForegroundHeading\n\n### FullRuleHeading\n\n#### ChipHeading\n\nBody paragraph.\n\n> Quoted text\n";

    private readonly CultureInfo _originalCulture;

    public StreamMarkTypographyReviewTests()
    {
        _originalCulture = CultureInfo.CurrentCulture;
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _originalCulture;
    }

    private static MarkdownStyle BuildReviewStyle() => new()
    {
        HeadingRules = new Dictionary<int, MarkdownStyle.HeadingRule>
        {
            [2] = new()
            {
                Foreground = Color.FromRgb(0x0A, 0x7F, 0x66),
            },
            [3] = new()
            {
                Foreground = Color.FromRgb(0x7C, 0x3A, 0xED),
                BorderColor = Color.FromRgb(0x11, 0x22, 0x33),
                BorderThickness = 2,
                BorderBottomPadding = 12,
                BackgroundColor = Color.FromRgb(0xEE, 0xF2, 0xFF),
                BackgroundPaddingX = 10,
                BackgroundPaddingY = 6,
                BackgroundCornerRadius = 0.5f,
            },
            [4] = new()
            {
                BackgroundColor = Color.FromRgb(0xF0, 0xFD, 0xF4),
                BackgroundPaddingX = 10,
                BackgroundPaddingY = 6,
                BackgroundCornerRadius = 4f,
            },
        },
        QuoteBackgroundColor = Color.FromRgb(0xF6, 0xF8, 0xFA),
        QuoteCornerRadius = 0.5f,
        ParagraphTextIndent = 24,
    };

    private static List<string> CollectStyles(MarkdownTestHost host, string marker)
    {
        var found = new List<string>();
        foreach (var element in host.FindAll(e => true))
        {
            var style = element.GetAttribute("style");
            if (style is not null && style.Contains(marker, StringComparison.Ordinal)) found.Add(style);
        }
        return found;
    }

    [Fact]
    public void ToMarkdownStyle_ParamlessCallsShareCache_AndParamCallsStayIsolated()
    {
        var theme = StreamMarkTheme.Light;
        var first = theme.ToMarkdownStyle();
        var second = theme.ToMarkdownStyle();
        Assert.Same(first, second);

        var rules = new Dictionary<int, MarkdownStyle.HeadingRule>
        {
            [1] = new() { Foreground = Color.FromRgb(0x01, 0x02, 0x03) },
        };
        var custom = theme.ToMarkdownStyle(rules, Color.FromRgb(0x10, 0x20, 0x30), 3.5f, 32);
        Assert.NotSame(first, custom);
        Assert.Same(rules, custom.HeadingRules);
        Assert.Equal(Color.FromRgb(0x10, 0x20, 0x30), custom.QuoteBackgroundColor);
        Assert.Equal(3.5f, custom.QuoteCornerRadius);
        Assert.Equal(32, custom.ParagraphTextIndent);

        var after = theme.ToMarkdownStyle();
        Assert.Same(first, after);
        Assert.Null(after.HeadingRules);
        Assert.Null(after.QuoteBackgroundColor);
        Assert.Null(after.ParagraphTextIndent);
    }

    [Fact]
    public void Heading_ForegroundOnlyRule_KeepsDefaultUnderline()
    {
        using var host = new MarkdownTestHost(900, 640);
        host.Mount(new MarkdownView { Markdown = Document, Style = BuildReviewStyle() });
        var underlined = CollectStyles(host, "border-bottom");
        Assert.NotEmpty(underlined);
        Assert.Contains(underlined, style => style.Contains("border-bottom:1px solid", StringComparison.Ordinal));
    }

    [Fact]
    public void Heading_FullRule_EmitsFourSidedPaddingPreservingBottom()
    {
        using var host = new MarkdownTestHost(900, 640);
        host.Mount(new MarkdownView { Markdown = Document, Style = BuildReviewStyle() });
        var styled = CollectStyles(host, "padding:6.00px 10.00px 12.00px 10.00px;");
        Assert.NotEmpty(styled);
        Assert.All(styled, style => Assert.Contains("border-bottom:2.00px solid", style, StringComparison.Ordinal));
        Assert.DoesNotContain(styled, style => style.Contains("padding:6.00px 10.00px;", StringComparison.Ordinal));
    }

    [Fact]
    public void Heading_BackgroundOnlyChip_PreservesBottomPadding()
    {
        using var host = new MarkdownTestHost(900, 640);
        host.Mount(new MarkdownView { Markdown = Document, Style = BuildReviewStyle() });
        var chips = CollectStyles(host, "padding:6.00px 10.00px 6.00px 10.00px;");
        Assert.NotEmpty(chips);
        Assert.All(chips, style => Assert.DoesNotContain("padding-bottom:", style, StringComparison.Ordinal));
    }

    [Fact]
    public void Quote_RadiusAndPadding_StayInvariantUnderCommaCulture()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        using var host = new MarkdownTestHost(900, 640);
        host.Mount(new MarkdownView { Markdown = Document, Style = BuildReviewStyle() });
        var radiusStyles = CollectStyles(host, "border-radius");
        Assert.NotEmpty(radiusStyles);
        Assert.Contains(radiusStyles, style => style.Contains("border-radius:0.5px;", StringComparison.Ordinal));
        Assert.DoesNotContain(radiusStyles, style => style.Contains("0,5", StringComparison.Ordinal));
        var borderStyles = CollectStyles(host, "border-bottom");
        Assert.Contains(borderStyles, style => style.Contains("border-bottom:2.00px solid", StringComparison.Ordinal));
        Assert.DoesNotContain(borderStyles, style => style.Contains("2,00", StringComparison.Ordinal));
    }
}
