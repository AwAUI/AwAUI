using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

public class DirectAsciiReflowTests
{
    [Fact]
    public void Zero_line_height_cannot_round_below_zero()
    {
        var face = TestFonts.Load(TestFonts.Abel);
        var fonts = new FontCollection();
        fonts.Register(face);
        var engine = new DefaultTextEngine(fonts, defaultFontFamilies: [face.Descriptor.FamilyName]);
        var style = P(style: Ts(1.4f), lineHeight: LineHeight.Pixels(0));
        var layout = Lay("AV AV AV AV AV AV", style, 5f, engine);
        Assert.True(layout.LineCount > 1);
        Assert.Equal(0f, layout.Height);
        for (int i = 0; i < layout.LineCount; i++)
            Assert.Equal(0f, layout.GetLine(i).Height);
    }

    [Theory]
    [InlineData("window AV render update cursor shadow button ", WhiteSpace.Normal, TextAlign.Start)]
    [InlineData("AV   memory   scroll    render   ", WhiteSpace.PreWrap, TextAlign.Center)]
    [InlineData("   AV color   update   AV   ", WhiteSpace.PreWrap, TextAlign.End)]
    public void Direct_ascii_preserves_fragments_and_carets_across_reflow(string text, WhiteSpace spaces, TextAlign align)
    {
        var face = TestFonts.Load(TestFonts.Abel);
        var fonts = new FontCollection();
        fonts.Register(face);
        var engine = new DefaultTextEngine(fonts, defaultFontFamilies: [face.Descriptor.FamilyName]);
        var style = new TextStyle { FontSize = 13.125f, LetterSpacing = 0.17f, WordSpacing = 0.25f };
        var paragraph = P(spaces, align, style: style);
        var direct = Lay(text, paragraph, engine: engine);
        Assert.True(direct.TryUpdateFastSingleAscii(engine, paragraph, text, []));

        // 设置省略号强制经通用片段构造。行宽均能容纳最长单词，实际没有截断。
        var reference = Lay(text, P(spaces, align, ellipsis: "…", style: style), engine: engine);
        foreach (float width in new[] { 70.25f, 119.5f, 61.75f, 70.25f })
        {
            direct.Layout(width);
            reference.Layout(width);
            Assert.True(direct.LineCount > 1);
            Assert.Equal(reference.LineCount, direct.LineCount);
            for (int i = 0; i < reference.LineCount; i++)
                Assert.Equal(reference.GetLine(i), direct.GetLine(i));
            var expected = new List<Rect>();
            var actual = new List<Rect>();
            for (int i = 0; i <= text.Length; i++)
            {
                var pos = new TextPosition(i);
                var caret = reference.GetCaretRect(pos);
                Assert.Equal(caret, direct.GetCaretRect(pos));
                Assert.Equal(reference.HitTest(caret.Center), direct.HitTest(caret.Center));
                expected.Clear();
                actual.Clear();
                reference.GetSelectionRects(new TextRange(i, text.Length), expected);
                direct.GetSelectionRects(new TextRange(i, text.Length), actual);
                Assert.Equal(expected, actual);
            }
            var runs = Record(direct).Glyphs;
            var control = Record(reference).Glyphs;
            Assert.NotEmpty(runs);
            Assert.Equal(control.Count, runs.Count);
            for (int i = 0; i < runs.Count; i++)
            {
                Assert.Equal(control[i].Origin, runs[i].Origin);
                Assert.Equal(control[i].Run.Glyphs.ToArray(), runs[i].Run.Glyphs.ToArray());
                Assert.Equal(GlyphXs(control[i]), GlyphXs(runs[i]));
            }
        }
    }
}
