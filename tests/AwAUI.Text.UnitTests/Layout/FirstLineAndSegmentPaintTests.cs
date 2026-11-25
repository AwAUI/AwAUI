using AwAUI.Graphics;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>
/// 行内格式化第 3 期（design/27 P3）的 TextLayout 扩展：按断点分段绘制（行内元素的图层组）、按前缀换样式（::first-line）与前缀探测布局。
/// 方块字体、字号 10：每个字符宽 10。
/// </summary>
public class FirstLineAndSegmentPaintTests
{
    static TextLayout Build(Action<ParagraphBuilder> fill, float width = Inf)
    {
        var b = Engine.CreateParagraphBuilder(P());
        fill(b);
        var l = b.Build();
        l.Layout(width);
        return l;
    }

    static float[] Xs(List<GlyphOp> glyphs) => glyphs.SelectMany(GlyphXs).OrderBy(x => x).ToArray();

    [Fact]
    public void Segmented_paint_splits_runs_at_breaks_and_keeps_every_glyph_position()
    {
        var shared = Ts();
        var under = new TextStyle { FontSize = 10, Decoration = TextDecorationLine.Underline };
        // 同一个样式实例跨越断点（构建器合并为一个片段、一个字形串）
        var l = Build(b =>
        {
            b.PushStyle(shared);
            b.AddText("aaa bbb ");
            b.Pop();
            b.PushStyle(under);
            b.AddText("ccc ddd");
            b.Pop();
        }, 50);
        var whole = Record(l);
        int[] breaks = [2, 5, 10];
        var parts = new List<GlyphOp>();
        var rects = new List<RectOp>();
        int[] labels = [0, 1, 0, 2];
        for (int label = 0; label < 3; label++)
        {
            var p = Record(dc => l.Paint(dc, default, breaks, labels, label));
            parts.AddRange(p.Glyphs);
            rects.AddRange(p.Rects);
        }
        // 所有字形的位置与整体绘制相同；装饰线总长度相同
        Assert.Equal(Xs(whole.Glyphs), Xs(parts));
        Assert.Equal(whole.Rects.Sum(r => r.Rect.Width), rects.Sum(r => r.Rect.Width), 3);
        // 标签 1 只有 [2, 5) 的三个字符：第一行的「a」「 」（x 20、30）与第二行开头的「b」（x 0）
        var one = Record(dc => l.Paint(dc, default, breaks, labels, 1));
        Assert.Equal(new float[] { 0, 20, 30 }, Xs(one.Glyphs));
    }

    [Fact]
    public void Glyph_mask_for_a_range_draws_only_its_glyphs_at_the_same_positions()
    {
        // 行内元素的 background-clip: text：遮罩只含该元素文字区间的字形，位置与整段绘制相同
        var shared = Ts();
        var l = Build(b =>
        {
            b.PushStyle(shared);
            b.AddText("aaa bbb ccc");
            b.Pop();
        }, 50);
        var whole = Record(l);
        var paint = new Paint(Color.Parse("#000000"));
        // [2, 6) 是第一行的「a」「 」（x 20、30）与第二行开头的「bb」（x 0、10）
        var part = Record(dc => l.PaintGlyphMask(dc, default, paint, new TextRange(2, 6)));
        Assert.Equal(new float[] { 0, 10, 20, 30 }, Xs(part.Glyphs));
        var all = Record(dc => l.PaintGlyphMask(dc, default, paint, new TextRange(0, l.Text.Length)));
        Assert.Equal(Xs(whole.Glyphs), Xs(all.Glyphs));
        // 空区间不录制任何命令；换一个区间重新切分（缓存按区间）
        Assert.Empty(Record(dc => l.PaintGlyphMask(dc, default, paint, new TextRange(4, 4))).Glyphs);
        Assert.Equal(new float[] { 0, 10, 20 }, Xs(Record(dc => l.PaintGlyphMask(dc, default, paint, new TextRange(8, 11))).Glyphs));
    }

    [Fact]
    public void Prefix_styles_restyle_only_the_prefix()
    {
        var big = new TextStyle { FontSize = 20 };
        var l = Build(b => b.AddText("aa bb cc dd"));
        var styled = l.WithPrefixStyles(6, _ => big);
        styled.Layout(Inf);
        Assert.Equal(20, styled.GetStyleAt(0).FontSize);
        Assert.Equal(20, styled.GetStyleAt(5).FontSize);
        Assert.Equal(10, styled.GetStyleAt(6).FontSize);
        Assert.Equal(6 * 20 + 5 * 10, styled.Width);
        // 原布局不变
        Assert.Equal(10, l.GetStyleAt(0).FontSize);
        // 只换颜色时复用上一次的整形结果
        var red = new TextStyle { FontSize = 20, Color = Color.Parse("#ff0000") };
        var recolored = l.WithPrefixStyles(6, _ => red, styled);
        recolored.Layout(Inf);
        Assert.Equal(styled.Width, recolored.Width);
        Assert.Equal(Color.Parse("#ff0000"), recolored.GetStyleAt(0).Color);
    }

    [Fact]
    public void Prefix_probe_finds_the_same_first_line_break_as_the_whole_paragraph()
    {
        var big = new TextStyle { FontSize = 20 };
        var text = string.Join(" ", Enumerable.Range(0, 200).Select(i => "w" + (i % 7)));
        var l = Build(b => b.AddText(text));
        var all = l.WithPrefixStyles(int.MaxValue, _ => big);
        foreach (float width in new[] { 70f, 130f, 333f })
        {
            all.Layout(width);
            var probe = l.PrefixWithStyles(64, _ => big);
            probe.Layout(width);
            Assert.True(probe.LineCount >= 3);
            Assert.Equal(all.GetLine(0).EndOffset, probe.GetLine(0).EndOffset);
        }
        Assert.Equal(64, l.PrefixWithStyles(64, _ => big).Text.Length);
    }
}
