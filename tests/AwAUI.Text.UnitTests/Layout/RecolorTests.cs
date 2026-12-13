using System.Reflection;
using AwAUI.Graphics;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>
/// <see cref="ParagraphBuilder.Build(TextLayout?)"/>：只有绘制属性（颜色、装饰、阴影）变化时复用上一次的整形结果，
/// 绘制输出与完整重建完全相同；原文、片段边界或影响布局的样式变化时完整重建。
/// </summary>
public class RecolorTests
{
    static readonly TextStyle Plain = Ts();

    static TextLayout Build(string a, TextStyle second, string b, TextLayout? previous = null, ParagraphStyle? p = null)
    {
        var builder = Engine.CreateParagraphBuilder(p ?? P(style: Plain));
        builder.AddText(a);
        builder.PushStyle(second);
        builder.AddText(b);
        builder.Pop();
        var layout = builder.Build(previous);
        layout.Layout(55);
        return layout;
    }

    /// <summary>整形结果（单元数组）是否与 <paramref name="other"/> 共享。</summary>
    static bool SharesShaping(TextLayout a, TextLayout other)
    {
        var f = typeof(TextLayout).GetField("_units", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return ReferenceEquals(f.GetValue(a), f.GetValue(other));
    }

    [Fact]
    public void Color_decoration_and_shadow_changes_reuse_shaping_and_paint_like_a_full_rebuild()
    {
        var red = new TextStyle { FontSize = 10, Color = Color.Parse("#ff0000") };
        var blue = new TextStyle
        {
            FontSize = 10, Color = Color.Parse("#0000ff"), Decoration = TextDecorationLine.Underline,
            Shadows = [new TextShadow(1, 1, 0, Color.Parse("#00ff00"))],
        };
        var first = Build("hello ", red, "world wide", null);
        var recolored = Build("hello ", blue, "world wide", first);
        var fresh = Build("hello ", blue, "world wide", null);

        Assert.NotSame(first, recolored);
        Assert.True(SharesShaping(recolored, first));
        Assert.False(SharesShaping(fresh, first));
        Assert.Equal(Lines(fresh), Lines(recolored));

        var a = Record(recolored);
        var b = Record(fresh);
        Assert.Equal(b.Ops, a.Ops);
        Assert.Equal(b.Rects.Select(r => r.Rect), a.Rects.Select(r => r.Rect));
        Assert.Equal(b.Glyphs.Count, a.Glyphs.Count);
        for (int i = 0; i < a.Glyphs.Count; i++)
        {
            Assert.Equal(b.Glyphs[i].Paint.Color, a.Glyphs[i].Paint.Color);
            Assert.Equal(GlyphXs(b.Glyphs[i]), GlyphXs(a.Glyphs[i]));
            Assert.Equal(b.Glyphs[i].Run.Glyphs.ToArray(), a.Glyphs[i].Run.Glyphs.ToArray());
        }
        // 旧布局不受影响
        Assert.Equal(Color.Parse("#ff0000"), Record(first).Glyphs.Last().Paint.Color);
    }

    [Fact]
    public void Exclusive_plain_layout_reuses_lines_and_refreshes_paint_without_mutating_peers()
    {
        const string sample = "中文 mixed 123";
        var red = new TextStyle { FontSize = 10, Color = Color.Parse("#f00") };
        var blue = new TextStyle { FontSize = 10, Color = Color.Parse("#00f"), Decoration = TextDecorationLine.Underline };
        var builder = Engine.CreateParagraphBuilder(P(style: red));
        builder.AddText(sample);
        var peer = builder.Build();
        var layout = builder.Build();
        peer.Layout(55);
        layout.Layout(55);
        Assert.Equal(red.Color, Record(layout).Glyphs[0].Paint.Color);
        int[] breaks = [2];
        Color FirstSegment() => Record(dc => layout.Paint(dc, default, breaks, [0, 1], 0)).Glyphs[0].Paint.Color;
        Assert.Equal(red.Color, FirstSegment());
        foreach (var style in new[] { blue, red, blue })
        {
            builder.Reset(P(style: style));
            builder.AddText(sample);
            Assert.Same(layout, builder.BuildOrUpdateInPlace(layout));
            var fresh = builder.Build();
            fresh.Layout(55);
            Assert.Equal(Lines(fresh), Lines(layout));
            Assert.Same(style, layout.GetStyleAt(1));
            Assert.Equal(style.Color, FirstSegment());
            var paint = Record(layout);
            Assert.Equal(Record(fresh).Ops, paint.Ops);
            Assert.All(paint.Glyphs, g => Assert.Equal(style.Color, g.Paint.Color));
            Assert.Equal(red.Color, Record(peer).Glyphs[0].Paint.Color);
        }
        peer.MarkShared();
        Assert.NotSame(peer, builder.BuildOrUpdateInPlace(peer));
        Assert.Equal(red.Color, Record(peer).Glyphs[0].Paint.Color);
    }

    [Fact]
    public void Paragraph_default_color_change_reuses_shaping()
    {
        var red = new TextStyle { FontSize = 10, Color = Color.Parse("#ff0000") };
        var first = Build("hello ", red, "world", null, P(style: Plain));
        var dark = new TextStyle { FontSize = 10, Color = Color.Parse("#333333") };
        var second = Build("hello ", red, "world", first, P(style: dark));
        Assert.True(SharesShaping(second, first));
        Assert.Equal(Color.Parse("#333333"), Record(second).Glyphs[0].Paint.Color);
    }

    [Fact]
    public void Layout_affecting_changes_rebuild()
    {
        var red = new TextStyle { FontSize = 10, Color = Color.Parse("#ff0000") };
        var first = Build("hello ", red, "world", null);
        Assert.False(SharesShaping(Build("hello ", new TextStyle { FontSize = 12, Color = Color.Parse("#ff0000") }, "world", first), first));
        Assert.False(SharesShaping(Build("hello ", new TextStyle { FontSize = 10, LetterSpacing = 1 }, "world", first), first));
        Assert.False(SharesShaping(Build("hello ", red, "world!", first), first));
        Assert.False(SharesShaping(Build("hello", red, " world", first), first));   // 片段边界变化
        Assert.False(SharesShaping(Build("hello ", red, "world", first, P(WhiteSpace.Pre, style: Plain)), first));
    }
}
