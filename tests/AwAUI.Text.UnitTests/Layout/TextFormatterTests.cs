using AwAUI.Graphics;
using AwAUI.Text.OpenType;
using AwAUI.Text.Testing;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>行级排版（<see cref="TextFormatter"/> / <see cref="TextLine"/>）：固定宽度下与 <see cref="TextLayout"/> 逐行一致，以及逐行独有的行为。</summary>
public class TextFormatterTests
{
    static readonly float[] s_widths = { 0, 5, 10, 25, 37.5f, 60, 95, 130, 250, 1000 };

    static readonly string[] s_texts =
    {
        "",
        "a",
        "The quick brown fox jumps over the lazy dog, again and again.",
        "中文排版测试，包含标点。日本語のテキストと한국어 텍스트。",
        "abc אבגד def مرحبا بالعالم 123 (xyz) שלום.",
        "אבג abc דהו",
        "office affine ﬁn difficult waffle",
        "👨‍👩‍👧‍👦 family 🏳️‍🌈 and é combining",
        "one\ntwo\r\n\r\nthree\u2028four\n",
        "trailing   spaces      and then more   ",
        "supercalifragilisticexpialidocious short https://example.com/a/very/long/path",
        "  leading\tand\ttabs  ",
        "\n",
    };

    static readonly WhiteSpace[] s_whiteSpaces = { WhiteSpace.Normal, WhiteSpace.PreWrap, WhiteSpace.BreakSpaces, WhiteSpace.NoWrap };

    static List<TextLine> Format(TextFormatter f, float width)
    {
        var lines = new List<TextLine>();
        int position = 0;
        while (true)
        {
            var line = f.FormatLine(position, width);
            Assert.Equal(position, line.StartOffset);
            lines.Add(line);
            if (line.IsLastLine) return lines;
            Assert.True(line.EndOffset > position, "no forward progress");
            position = line.EndOffset;
        }
    }

    /// <summary>逐行比较两套 API 的断行、度量、命中测试、光标、选区与绘制命令。</summary>
    static void AssertEquivalent(TextEngine engine, string text, ParagraphStyle style, float width)
    {
        var layout = engine.CreateLayout(text, style, width);
        var lines = Format(engine.CreateFormatter(text, style), width);
        string where = $"'{text}' width={width} ws={style.WhiteSpace} align={style.TextAlign}";
        Assert.True(layout.LineCount == lines.Count, $"{where}: {layout.LineCount} lines vs {lines.Count}");

        var drawn = Record(layout);
        var drawnByLine = new List<GlyphOp>();
        for (int i = 0; i < lines.Count; i++)
        {
            var expected = layout.GetLine(i);
            var line = lines[i];
            var actual = line.Metrics;
            var at = new Point(0, expected.Top);
            Assert.Equal(
                (expected.StartOffset, expected.EndOffset, expected.EndExcludingBreak, expected.HardBreak, expected.Left, expected.Width),
                (actual.StartOffset, actual.EndOffset, actual.EndExcludingBreak, actual.HardBreak, actual.Left, actual.Width));
            Assert.Equal(expected.Height, actual.Height, 3);
            Assert.Equal(expected.Ascent, actual.Ascent, 3);
            Assert.Equal(expected.Descent, actual.Descent, 3);
            Assert.Equal(expected.Baseline - expected.Top, actual.Baseline, 3);

            float end = expected.Left + expected.Width;
            for (float x = Math.Min(0, expected.Left) - 7; x <= end + 30; x += 2.5f)
                Assert.True(layout.HitTestLine(i, x) == line.HitTest(x), $"{where}: line {i} hit x={x}: {layout.HitTestLine(i, x)} vs {line.HitTest(x)}");

            for (int o = expected.StartOffset; o <= expected.EndOffset; o++)
                foreach (var affinity in new[] { TextAffinity.Downstream, TextAffinity.Upstream })
                {
                    var position = new TextPosition(o, affinity);
                    var caret = layout.GetCaretRect(position);
                    // 段落布局把软换行处的另一种亲和性放在相邻行：只比较落在本行的
                    bool onThisLine = o > expected.StartOffset && o < expected.EndOffset
                        || o == expected.StartOffset && (affinity == TextAffinity.Downstream || i == 0 || layout.GetLine(i - 1).HardBreak)
                        || o == expected.EndOffset && !expected.HardBreak && (affinity == TextAffinity.Upstream && o > expected.StartOffset || i == lines.Count - 1);
                    if (!onThisLine) continue;
                    var mine = line.GetCaretRect(position);
                    Assert.True(Math.Abs(caret.X - mine.X) < 1e-3f, $"{where}: line {i} caret {position}: {caret.X} vs {mine.X}");
                    Assert.Equal(caret.Height, mine.Height, 3);
                }

            foreach (var range in new[] { new TextRange(0, text.Length), new TextRange(text.Length / 3, text.Length * 2 / 3) })
            {
                var whole = new List<Rect>();
                layout.GetSelectionRects(range, whole);
                var mine = new List<Rect>();
                line.GetSelectionRects(range, mine);
                var onLine = whole.Where(r => Math.Abs(r.Top - expected.Top) < 1e-3f).ToList();
                Assert.Equal(onLine.Select(r => (r.Left, r.Right)), mine.Select(r => (r.Left, r.Right)));
            }

            drawnByLine.AddRange(Record(dc => line.Paint(dc, at)).Glyphs);
        }

        Assert.Equal(drawn.Glyphs.Count, drawnByLine.Count);
        for (int i = 0; i < drawnByLine.Count; i++)
        {
            Assert.Equal(drawn.Glyphs[i].Run.Glyphs.ToArray(), drawnByLine[i].Run.Glyphs.ToArray());
            Assert.Equal(GlyphXs(drawn.Glyphs[i]), GlyphXs(drawnByLine[i]));
            Assert.Equal(drawn.Glyphs[i].Origin.Y, drawnByLine[i].Origin.Y, 3);
        }
    }

    [Fact]
    public void Fixed_width_matches_TextLayout_with_box_font()
    {
        foreach (var text in s_texts)
            foreach (var ws in s_whiteSpaces)
                foreach (var wrap in new[] { OverflowWrap.Normal, OverflowWrap.Anywhere })
                    foreach (var width in s_widths)
                        AssertEquivalent(Engine, text, P(ws: ws, overflowWrap: wrap, dir: ParagraphDirection.Auto), width);
    }

    [Theory]
    [InlineData(TextAlign.Center)]
    [InlineData(TextAlign.End)]
    [InlineData(TextAlign.Right)]
    public void Alignment_and_right_to_left_match_TextLayout(TextAlign align)
    {
        foreach (var text in s_texts)
            foreach (var direction in new[] { ParagraphDirection.LeftToRight, ParagraphDirection.RightToLeft })
                foreach (var width in new[] { 10f, 60, 130, 1000 })
                    AssertEquivalent(Engine, text, P(align: align, dir: direction, overflowWrap: OverflowWrap.BreakWord), width);
    }

    [Fact]
    public void Real_font_shaping_and_ligatures_match_TextLayout()
    {
        var engine = NotoLayoutTests.CreateEngine();
        var spaced = new TextStyle { FontSize = 13.3f, LetterSpacing = 0.7f, WordSpacing = 1.1f };
        foreach (var text in s_texts.Append("AVAVA To. Wa, ffi ffl office-office fi fi"))
            foreach (var style in new[] { new TextStyle { FontSize = 16 }, spaced })
                foreach (var width in new[] { 0f, 12, 41.7f, 83, 160, 420 })
                    AssertEquivalent(engine, text, P(style: style, overflowWrap: OverflowWrap.BreakWord, dir: ParagraphDirection.Auto), width);
    }

    [Theory]
    [InlineData(ParagraphDirection.LeftToRight)]
    [InlineData(ParagraphDirection.RightToLeft)]
    public void Arabic_ligatures_and_joining_match_TextLayout(ParagraphDirection direction)
    {
        var face = OpenTypeShaperTests.Face("AwATest-Layout.ttf");
        var fonts = new FontCollection();
        fonts.Register(face);
        var engine = new DefaultTextEngine(fonts, defaultFontFamilies: new[] { face.Descriptor.FamilyName });
        foreach (var width in new[] { 0f, 500, 1500, 3200, 20000 })
            AssertEquivalent(engine, "لا لالا بببب سلام لا", P(style: Ts(1000), dir: direction, overflowWrap: OverflowWrap.Anywhere), width);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Text_indent_is_derived_from_the_line_start(bool hanging, bool eachLine)
    {
        var style = new ParagraphStyle
        {
            TextStyle = Ts(), WhiteSpace = WhiteSpace.PreWrap, TextIndent = 15, TextIndentPercent = 0.1f,
            HangingIndent = hanging, IndentEachLine = eachLine,
        };
        foreach (var width in s_widths)
            AssertEquivalent(Engine, "one two three four\nfive six seven eight\n", style, width);
    }

    [Fact]
    public void Rich_text_placeholders_and_inline_boxes_match_TextLayout()
    {
        ParagraphBuilder Build()
        {
            var b = Engine.CreateParagraphBuilder(P());
            b.AddText("plain ");
            b.PushStyle(new TextStyle { FontSize = 20, Decoration = TextDecorationLine.Underline }, new InlineBoxEdges(4, 6));
            b.AddText("big boxed words ");
            b.AddPlaceholder(new PlaceholderStyle(18, 30));
            b.Pop();
            b.AddText(" tail ");
            b.AddPlaceholder(new PlaceholderStyle(25, 8, PlaceholderAlignment.Top));
            b.AddText(" end");
            return b;
        }
        foreach (var width in new[] { 0f, 30, 75, 140, 600 })
        {
            var layout = Build().Build();
            layout.Layout(width);
            var lines = Format(Build().BuildFormatter(), width);
            Assert.Equal(layout.LineCount, lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                var expected = layout.GetLine(i);
                var actual = lines[i].Metrics;
                Assert.Equal((expected.Range, expected.Width, expected.Height), (actual.Range, actual.Width, actual.Height));
                for (int p = 0; p < layout.PlaceholderCount; p++)
                {
                    var whole = layout.GetPlaceholderRect(p);
                    var mine = lines[i].GetPlaceholderRect(p);
                    if (whole.Top >= expected.Top && whole.Top < expected.Top + expected.Height)
                        Assert.Equal((whole.X, whole.Width, whole.Height), (mine.X, mine.Width, mine.Height));
                    else Assert.Equal(default, mine);
                }
            }
        }
    }

    [Fact]
    public void Each_line_can_have_its_own_width()
    {
        var f = Engine.CreateFormatter("aaa bbb ccc ddd eee fff", P());
        var first = f.FormatLine(0, 30);
        var second = f.FormatLine(first.EndOffset, 70);
        var third = f.FormatLine(second.EndOffset, Inf);
        Assert.Equal(new TextRange(0, 4), first.Metrics.Range);
        Assert.Equal(new TextRange(4, 12), second.Metrics.Range);
        Assert.Equal(new TextRange(12, 23), third.Metrics.Range);
        Assert.Equal((30f, 70f, Inf), (first.MaxWidth, second.MaxWidth, third.MaxWidth));
        Assert.False(second.IsLastLine);
        Assert.True(third.IsLastLine);
    }

    [Fact]
    public void Formatting_can_start_at_any_grapheme_boundary()
    {
        var f = Engine.CreateFormatter("abcdef ghij", P(overflowWrap: OverflowWrap.Anywhere));
        Assert.Equal(new TextRange(2, 5), f.FormatLine(2, 30).Metrics.Range);
        // 长词中间开始、放得下余下部分
        Assert.Equal(new TextRange(3, 7), f.FormatLine(3, 45).Metrics.Range);
        // 之前排过别的位置不影响结果
        Assert.Equal(new TextRange(0, 3), f.FormatLine(0, 30).Metrics.Range);
    }

    [Fact]
    public void Invalid_start_positions_are_rejected()
    {
        var f = Engine.CreateFormatter("a😀b", P());
        Assert.Throws<ArgumentOutOfRangeException>(() => f.FormatLine(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.FormatLine(5, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.FormatLine(4, 10));   // 末尾没有空行
        Assert.Throws<ArgumentException>(() => f.FormatLine(2, 10));
        var trailing = Engine.CreateFormatter("a\n", P(ws: WhiteSpace.Pre)).FormatLine(2, 10);
        Assert.True(trailing.IsLastLine);

        var face = OpenTypeShaperTests.Face("AwATest-Layout.ttf");
        var fonts = new FontCollection();
        fonts.Register(face);
        var ligature = new DefaultTextEngine(fonts, defaultFontFamilies: new[] { face.Descriptor.FamilyName })
            .CreateFormatter("لا", P(style: Ts(1000)));
        var e = Assert.Throws<ArgumentException>(() => ligature.FormatLine(1, 1000));
        Assert.Contains("ligature", e.Message);
    }

    [Fact]
    public void Every_width_makes_progress()
    {
        foreach (var text in s_texts)
            foreach (var width in new[] { 0f, -5, float.NaN, 0.001f, float.MaxValue })
                foreach (var wrap in new[] { OverflowWrap.Normal, OverflowWrap.Anywhere })
                    Assert.Equal(text.Length, Format(Engine.CreateFormatter(text, P(overflowWrap: wrap)), width)[^1].EndOffset);
    }

    [Fact]
    public void Lines_outlive_the_formatter_and_builder_reuse()
    {
        var engine = new TestTextEngine();
        var builder = engine.CreateParagraphBuilder(P());
        builder.AddText("keep this line alive");
        var (line, before) = FirstLine(builder.BuildFormatter());

        builder.Reset(P());
        builder.AddText("completely different content here");
        var other = builder.BuildFormatter();
        for (int i = 0; i < 3; i++) Format(other, 40);
        engine.ClearCaches();
        GC.Collect();

        Assert.Equal(before, Snapshot(line));

        static (TextLine, string) FirstLine(TextFormatter f)
        {
            var line = f.FormatLine(0, 100);
            var snapshot = Snapshot(line);
            // 同一格式化器继续排版也不影响已返回的行
            for (int i = 0; i < 4; i++) f.FormatLine(i, 15);
            Assert.Equal(snapshot, Snapshot(line));
            return (line, snapshot);
        }

        static string Snapshot(TextLine line)
        {
            var glyphs = Record(dc => line.Paint(dc, default)).Glyphs;
            return $"{line.Metrics} {line.HitTest(42)} {line.GetCaretRect(new TextPosition(3))} "
                + string.Join(";", glyphs.Select(g => string.Join(",", GlyphXs(g))));
        }
    }

    [Fact]
    public void Lines_can_be_read_concurrently()
    {
        var line = Engine.CreateFormatter("abc אבג def", P()).FormatLine(0, 1000);
        var expected = (line.HitTest(55), line.GetCaretRect(new TextPosition(5)));
        Parallel.For(0, 200, _ =>
        {
            Assert.Equal(expected, (line.HitTest(55), line.GetCaretRect(new TextPosition(5))));
            Assert.NotEmpty(Record(dc => line.Paint(dc, default)).Glyphs);
        });
    }

    [Fact]
    public void Shaping_happens_once_per_formatter()
    {
        var shaper = new CountingShaper();
        var f = new TestTextEngine(shaper, shapeCacheEntries: 0).CreateFormatter("some words to wrap over several lines", P());
        int calls = shaper.Calls;
        Format(f, 40);
        Format(f, 90);
        Assert.Equal(calls, shaper.Calls);
    }

    [Fact]
    public void Caret_outside_the_line_is_rejected()
    {
        var line = Engine.CreateFormatter("aaa bbb", P()).FormatLine(0, 30);
        Assert.Throws<ArgumentOutOfRangeException>(() => line.GetCaretRect(new TextPosition(5)));
    }

    [Fact]
    public void Unsupported_paragraph_styles_throw()
    {
        foreach (var style in new[]
        {
            P(ellipsis: "…"), P(align: TextAlign.Justify), P(maxLines: 2),
            new ParagraphStyle { TextStyle = Ts(), TextWrapStyle = TextWrapStyle.Balance },
        })
            Assert.Throws<NotSupportedException>(() => Engine.CreateFormatter("text", style));
    }
}
