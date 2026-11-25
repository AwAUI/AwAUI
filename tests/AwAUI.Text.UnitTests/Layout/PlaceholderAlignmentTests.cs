using AwAUI.Graphics;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>
/// 占位盒的竖直对齐（design/27 §3.4，行内 P1 的 <c>vertical-align</c>）：<see cref="PlaceholderStyle.BaselineShift"/> 与
/// <see cref="PlaceholderAlignment.TextTop"/> / <see cref="PlaceholderAlignment.TextBottom"/>。方块字体：字号 10 时上升 8、下降 2、行高 10。
/// </summary>
public class PlaceholderAlignmentTests
{
    static TextLayout One(PlaceholderStyle p, float width = Inf, TextStyle? span = null)
    {
        var b = Engine.CreateParagraphBuilder(P());
        b.AddText("ab");
        if (span is not null) b.PushStyle(span);
        b.AddPlaceholder(p);
        if (span is not null) b.Pop();
        var l = b.Build();
        l.Layout(width);
        return l;
    }

    [Fact]
    public void Baseline_shift_moves_the_box_and_the_line_box()
    {
        // 不偏移：盒底（基线）在行基线 8 上，行高不变
        var plain = One(new PlaceholderStyle(10, 6));
        Assert.Equal(new Rect(20, 2, 10, 6), plain.GetPlaceholderRect(0));
        Assert.Equal(10, plain.Height);

        // 上移 4：盒顶高出支柱 2，行盒向上增高到 12，基线 10
        var up = One(new PlaceholderStyle(10, 6, PlaceholderAlignment.Baseline, float.NaN, 4));
        Assert.Equal(12, up.Height);
        Assert.Equal(10, up.FirstBaseline);
        Assert.Equal(new Rect(20, 0, 10, 6), up.GetPlaceholderRect(0));

        // 下移 3：盒底低于基线 3，行盒向下增高到 11
        var down = One(new PlaceholderStyle(10, 6, PlaceholderAlignment.Baseline, float.NaN, -3));
        Assert.Equal(11, down.Height);
        Assert.Equal(8, down.FirstBaseline);
        Assert.Equal(new Rect(20, 5, 10, 6), down.GetPlaceholderRect(0));

        // middle 同样以偏移后的基线为参照；top / bottom 不受偏移影响
        var mid = One(new PlaceholderStyle(10, 4, PlaceholderAlignment.Middle, float.NaN, 2));
        Assert.Equal(8 - 2 - 4 - 2, mid.GetPlaceholderRect(0).Y);
        var top = One(new PlaceholderStyle(10, 4, PlaceholderAlignment.Top, float.NaN, 7));
        Assert.Equal(0, top.GetPlaceholderRect(0).Y);
        Assert.Equal(10, top.Height);
    }

    [Fact]
    public void Default_constructor_is_a_zero_shift()
    {
        var a = One(new PlaceholderStyle(10, 30, PlaceholderAlignment.Middle, float.NaN));
        var b = One(new PlaceholderStyle(10, 30, PlaceholderAlignment.Middle, float.NaN, 0));
        LayoutAssert.Same(a, b);
        Assert.Equal(0, new PlaceholderStyle(1, 2).BaselineShift);
    }

    [Fact]
    public void Text_top_and_text_bottom_use_the_enclosing_style_font()
    {
        // 段落字号 10，占位字符处的样式字号 20（上升 16、下降 4）
        var big = Ts(20);
        var top = One(new PlaceholderStyle(10, 30, PlaceholderAlignment.TextTop), span: big);
        // 盒顶与字号 20 的内容区顶部（基线上方 16）对齐：行基线 16，盒向下伸出 14
        Assert.Equal(16, top.FirstBaseline);
        Assert.Equal(30, top.Height);
        Assert.Equal(new Rect(20, 0, 10, 30), top.GetPlaceholderRect(0));

        var bottom = One(new PlaceholderStyle(10, 30, PlaceholderAlignment.TextBottom), span: big);
        // 盒底与内容区底部（基线下方 4）对齐
        Assert.Equal(26, bottom.FirstBaseline);
        Assert.Equal(30, bottom.Height);
        var r = bottom.GetPlaceholderRect(0);
        Assert.Equal(bottom.FirstBaseline + 4, r.Bottom);

        // 没有外层样式时取段落的字体：text-top 的盒顶在基线上方 8 处（行顶）
        var strut = One(new PlaceholderStyle(10, 4, PlaceholderAlignment.TextTop));
        Assert.Equal(new Rect(20, 0, 10, 4), strut.GetPlaceholderRect(0));
        var strutBottom = One(new PlaceholderStyle(10, 4, PlaceholderAlignment.TextBottom));
        Assert.Equal(new Rect(20, 6, 10, 4), strutBottom.GetPlaceholderRect(0));

        // 偏移与 text-top 叠加：参照基线上移 3
        var shifted = One(new PlaceholderStyle(10, 4, PlaceholderAlignment.TextTop, float.NaN, 3));
        Assert.Equal(13, shifted.Height);
        Assert.Equal(0, shifted.GetPlaceholderRect(0).Y);
        Assert.Equal(11, shifted.FirstBaseline);
    }

    [Theory]
    [InlineData(PlaceholderAlignment.Baseline)]
    [InlineData(PlaceholderAlignment.Middle)]
    [InlineData(PlaceholderAlignment.TextTop)]
    [InlineData(PlaceholderAlignment.TextBottom)]
    public void Size_update_keeps_alignment_and_shift(PlaceholderAlignment align)
    {
        var original = One(new PlaceholderStyle(10, 6, align, float.NaN, 5), 40, Ts(16));
        var updated = original.WithPlaceholderSizes(new[] { new PlaceholderSize(30, 22, 15) });
        var fresh = One(new PlaceholderStyle(30, 22, align, 15, 5), 40, Ts(16));
        foreach (float w in new[] { 40f, 20f, Inf })
        {
            updated.Layout(w);
            fresh.Layout(w);
            LayoutAssert.Same(fresh, updated);
        }
    }

    [Fact]
    public void Builder_reuses_shaping_when_only_alignment_or_shift_changes()
    {
        TextLayout Make(PlaceholderAlignment a, float shift, TextLayout? previous)
        {
            var b = Engine.CreateParagraphBuilder(P());
            b.AddText("aa ");
            b.AddPlaceholder(new PlaceholderStyle(10, 20, a, float.NaN, shift));
            b.AddText(" bb");
            var l = b.Build(previous);
            l.Layout(60);
            return l;
        }
        var first = Make(PlaceholderAlignment.Baseline, 0, null);
        var second = Make(PlaceholderAlignment.Baseline, 6, first);
        Assert.True(LayoutAssert.SharesPieces(second, first));
        LayoutAssert.Same(Make(PlaceholderAlignment.Baseline, 6, null), second);
        var third = Make(PlaceholderAlignment.TextBottom, 6, second);
        Assert.True(LayoutAssert.SharesPieces(third, first));
        LayoutAssert.Same(Make(PlaceholderAlignment.TextBottom, 6, null), third);
    }
}
