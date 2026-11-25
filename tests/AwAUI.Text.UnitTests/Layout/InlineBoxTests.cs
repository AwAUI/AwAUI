using System.Reflection;
using AwAUI.Graphics;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>
/// 行内盒（design/27 §3.3）：<see cref="ParagraphBuilder.PushStyle(TextStyle, InlineBoxEdges)"/> 的起止间距、
/// <see cref="TextLayout.WithPlaceholderSizes"/>、<see cref="TextLayout.GetRangeFragments"/> / <see cref="TextLayout.GetInlineBoxFragments"/>
/// 与 <see cref="TextLayout.LastBaseline"/>。方块字体、字号 10：每个字符宽 10、行高 10、基线 8。
/// </summary>
public class InlineBoxTests
{
    static TextLayout Build(Action<ParagraphBuilder> fill, ParagraphStyle? p = null, float width = Inf)
    {
        var b = Engine.CreateParagraphBuilder(p ?? P());
        fill(b);
        var l = b.Build();
        l.Layout(width);
        return l;
    }

    /// <summary>在一个新的行内盒（新的样式实例）中追加文本。</summary>
    static int Box(ParagraphBuilder b, float start, float end, string text, TextStyle? style = null)
    {
        int index = b.PushStyle(style ?? Ts(), new InlineBoxEdges(start, end));
        b.AddText(text);
        b.Pop();
        return index;
    }

    static List<LineFragment> BoxFragments(TextLayout l, int box)
    {
        var list = new List<LineFragment>();
        l.GetInlineBoxFragments(box, list);
        return list;
    }

    static List<LineFragment> RangeFragments(TextLayout l, int start, int end)
    {
        var list = new List<LineFragment>();
        l.GetRangeFragments(new TextRange(start, end), list);
        return list;
    }

    static (float Left, float Right) H(LineFragment f) => (f.Left, f.Right);

    // ------------------------------------------------------------------ 起止间距

    [Fact]
    public void With_inline_box_edges_matches_a_fresh_build_and_shares_shaping()
    {
        TextLayout Make(float s0, float e0, float s1, float e1) => Build(b =>
        {
            b.AddText("ab ");
            b.PushStyle(Ts(), new InlineBoxEdges(s0, e0));
            b.AddText("cd ");
            b.PushStyle(Ts(), new InlineBoxEdges(s1, e1));
            b.AddText("ef");
            b.Pop();
            b.Pop();
            b.AddText(" gh");
        }, width: 70);
        var a = Make(1, 2, 3, 4);
        var v = a.WithInlineBoxEdges([new InlineBoxEdges(8, 6), new InlineBoxEdges(5, 9)]);
        var r = Make(8, 6, 5, 9);
        Assert.Same(a.Text, v.Text);
        v.Layout(70);
        Assert.Equal(r.LineCount, v.LineCount);
        Assert.Equal(r.MaxIntrinsicWidth, v.MaxIntrinsicWidth);
        Assert.Equal(r.MinIntrinsicWidth, v.MinIntrinsicWidth);
        for (int box = 0; box < 2; box++)
            Assert.Equal(BoxFragments(r, box).Select(f => f.ToString()), BoxFragments(v, box).Select(f => f.ToString()));
        // 原布局不变；间距相同时返回自身
        Assert.Equal(Make(1, 2, 3, 4).MaxIntrinsicWidth, a.MaxIntrinsicWidth);
        Assert.Same(a, a.WithInlineBoxEdges([new InlineBoxEdges(1, 2), new InlineBoxEdges(3, 4)]));
        Assert.Throws<ArgumentException>(() => a.WithInlineBoxEdges([new InlineBoxEdges(1, 2)]));
    }

    [Fact]
    public void Set_inline_box_edges_rewrites_edges_before_build()
    {
        // 压入时还不知道结束侧（CSS 块中行内）：段尾仍未结束的盒去掉结束间距，结果与一开始就给出该间距相同
        var l = Build(b =>
        {
            b.AddText("a");
            int box = b.PushStyle(Ts(), new InlineBoxEdges(5, 7));
            b.AddText("bc");
            b.SetInlineBoxEdges(box, new InlineBoxEdges(5, 0));
        });
        var r = Build(b =>
        {
            b.AddText("a");
            b.PushStyle(Ts(), new InlineBoxEdges(5, 0));
            b.AddText("bc");
        });
        Assert.Equal(35, l.Width);
        Assert.Equal(r.Width, l.Width);
        var f = Assert.Single(BoxFragments(l, 0));
        Assert.Equal((10f, 35f), H(f));
        Assert.Equal(5, f.StartEdge);
        Assert.Equal(0, f.EndEdge);
        Assert.Throws<ArgumentOutOfRangeException>(() => Engine.CreateParagraphBuilder(P()).SetInlineBoxEdges(0, default));
    }

    [Fact]
    public void Edges_add_advance_before_first_and_after_last_grapheme()
    {
        int box = -1;
        var l = Build(b =>
        {
            b.AddText("a");
            box = Box(b, 5, 7, "bc");
            b.AddText("d");
        });
        Assert.Equal(0, box);
        Assert.Equal(1, l.InlineBoxCount);
        Assert.Equal(new TextRange(1, 3), l.GetInlineBoxRange(0));
        Assert.Equal(52, l.Width);
        Assert.Equal(52, l.MaxIntrinsicWidth);
        Assert.Equal(52, l.GetLine(0).Width);
        var glyphs = Record(l).Glyphs;
        Assert.Equal(3, glyphs.Count);
        Assert.Equal(new float[] { 0 }, GlyphXs(glyphs[0]));
        Assert.Equal(new float[] { 15, 25 }, GlyphXs(glyphs[1]));
        Assert.Equal(new float[] { 42 }, GlyphXs(glyphs[2]));

        // 插入点在间距之内（盒的内容一侧），命中间距落到相邻的字素簇边界
        Assert.Equal(15, l.GetCaretRect(new TextPosition(1)).X);
        Assert.Equal(42, l.GetCaretRect(new TextPosition(3)).X);
        Assert.Equal(new TextPosition(1), l.HitTest(new Point(12, 5)));

        var f = Assert.Single(BoxFragments(l, 0));
        Assert.Equal((10f, 42f), H(f));
        Assert.Equal(5, f.StartEdge);
        Assert.Equal(7, f.EndEdge);
        Assert.False(f.IsRightToLeft);
        Assert.Equal(5, f.LeftEdge);
        Assert.Equal(7, f.RightEdge);
        Assert.True(f.IsStart && f.IsEnd);
        Assert.Equal(new TextRange(1, 3), f.Range);
    }

    [Fact]
    public void Edges_count_in_line_breaking_at_the_exact_boundary()
    {
        // a a ␣ b b(+10) ␣ c c：「aa bb」恰好 60 宽
        void Fill(ParagraphBuilder b)
        {
            b.AddText("aa ");
            Box(b, 0, 10, "bb");
            b.AddText(" cc");
        }
        Assert.Equal(new[] { "aa bb ", "cc" }, Lines(Build(Fill, width: 60)));
        Assert.Equal(new[] { "aa ", "bb ", "cc" }, Lines(Build(Fill, width: 59.9f)));
        // 不带间距时 50 就够
        Assert.Equal(new[] { "aa bb ", "cc" }, Lines(Lay("aa bb cc", width: 50)));
        var l = Build(Fill, width: 60);
        Assert.Equal(60, l.GetLine(0).Width);
    }

    [Fact]
    public void No_break_between_an_edge_and_its_grapheme()
    {
        // 起始间距胶合在 b 上：断在空格之后时随 b 到下一行
        var l = Build(b =>
        {
            b.AddText("aa ");
            Box(b, 15, 0, "bb");
        }, width: 40);
        Assert.Equal(new[] { "aa ", "bb" }, Lines(l));
        Assert.Equal(20, l.GetLine(0).Width);
        Assert.Equal(35, l.GetLine(1).Width);
        Assert.Equal(new float[] { 15, 25 }, GlyphXs(Record(l).Glyphs[1]));

        // 结束间距胶合在第二个 a 上：留在上一行
        l = Build(b =>
        {
            Box(b, 0, 15, "aa");
            b.AddText(" bb");
        }, width: 40);
        Assert.Equal(new[] { "aa ", "bb" }, Lines(l));
        Assert.Equal(35, l.GetLine(0).Width);
        Assert.Equal(20, l.GetLine(1).Width);

        // 中日文每个字之间都可断：带间距的字与间距不分开，放不下时整体溢出
        l = Build(b =>
        {
            b.AddText("一二");
            Box(b, 10, 10, "三");
            b.AddText("四");
        }, width: 25);
        Assert.Equal(new[] { "一二", "三", "四" }, Lines(l));
        Assert.Equal(30, l.GetLine(1).Width);
        Assert.Equal(new float[] { 10 }, GlyphXs(Record(l).Glyphs[1]));
        Assert.Equal(30, l.MinIntrinsicWidth);
    }

    [Fact]
    public void Edges_slice_across_lines()
    {
        // x ␣ [5]a a a ␣ b b b[7] ␣ y
        int box = -1;
        var l = Build(b =>
        {
            b.AddText("x ");
            box = Box(b, 5, 7, "aaa bbb");
            b.AddText(" y");
        }, width: 70);
        Assert.Equal(new[] { "x aaa ", "bbb y" }, Lines(l));
        Assert.Equal(55, l.GetLine(0).Width);
        Assert.Equal(57, l.GetLine(1).Width);
        var g = Record(l).Glyphs;
        Assert.Equal(new float[] { 25, 35, 45, 55 }, GlyphXs(g[1]));   // 第一行：起始间距之后（含悬挂的空格）
        Assert.Equal(new float[] { 0, 10, 20 }, GlyphXs(g[2]));        // 第二行：没有起始间距

        var frags = BoxFragments(l, box);
        Assert.Equal(2, frags.Count);
        Assert.Equal(0, frags[0].Line);
        Assert.Equal((20f, 55f), H(frags[0]));   // 行尾悬挂的空格不计入
        Assert.Equal(5, frags[0].StartEdge);
        Assert.Equal(0, frags[0].EndEdge);
        Assert.True(frags[0].IsStart);
        Assert.False(frags[0].IsEnd);
        Assert.Equal((0f, 0f, 10f), (frags[0].LineTop, frags[0].Top, frags[0].LineBottom));
        Assert.Equal(1, frags[1].Line);
        Assert.Equal((0f, 37f), H(frags[1]));
        Assert.Equal(0, frags[1].StartEdge);
        Assert.Equal(7, frags[1].EndEdge);
        Assert.False(frags[1].IsStart);
        Assert.True(frags[1].IsEnd);
        Assert.Equal((10f, 20f), (frags[1].LineTop, frags[1].LineBottom));
    }

    [Fact]
    public void Nested_edges_accumulate()
    {
        int outer = -1, inner = -1;
        var l = Build(b =>
        {
            outer = b.PushStyle(Ts(), new InlineBoxEdges(3, 4));
            inner = Box(b, 5, 6, "ab");
            b.Pop();
            b.AddText("c");
        });
        Assert.Equal((0, 1), (outer, inner));
        Assert.Equal(48, l.Width);
        var g = Record(l).Glyphs;
        Assert.Equal(new float[] { 8, 18 }, GlyphXs(g[0]));
        Assert.Equal(new float[] { 38 }, GlyphXs(g[1]));

        var fi = Assert.Single(BoxFragments(l, inner));
        Assert.Equal((3f, 34f), H(fi));
        Assert.Equal((5f, 6f), (fi.StartEdge, fi.EndEdge));
        var fo = Assert.Single(BoxFragments(l, outer));
        Assert.Equal((0f, 38f), H(fo));
        Assert.Equal((3f, 4f), (fo.StartEdge, fo.EndEdge));
        // 区间查询：范围在区间内的盒都算，起止间距叠加
        var fr = Assert.Single(RangeFragments(l, 0, 2));
        Assert.Equal((0f, 38f), H(fr));
        Assert.Equal((8f, 10f), (fr.StartEdge, fr.EndEdge));
    }

    [Fact]
    public void Rtl_paragraph_places_logical_start_edge_on_the_right()
    {
        // 逻辑：[5] א ב [7] ג → 视觉：ג [7] ב א [5]
        int box = -1;
        var l = Build(b =>
        {
            box = Box(b, 5, 7, Alef + Bet);
            b.AddText(Gimel);
        }, P(dir: ParagraphDirection.RightToLeft));
        Assert.True(l.IsRightToLeft);
        Assert.Equal(42, l.Width);
        var g = Record(l).Glyphs;
        Assert.Equal(2, g.Count);
        Assert.Equal(new float[] { 0 }, GlyphXs(g[0]));
        Assert.Equal(new float[] { 17, 27 }, GlyphXs(g[1]).OrderBy(x => x).ToArray());
        var f = Assert.Single(BoxFragments(l, box));
        Assert.Equal((10f, 42f), H(f));
        Assert.True(f.IsRightToLeft);
        Assert.Equal((5f, 7f), (f.RightEdge, f.LeftEdge));
    }

    [Fact]
    public void Mixed_direction_edges_follow_the_embedding_direction()
    {
        // 从左到右的段落中的希伯来文盒：a ␣ [5] ב א [7] ␣ c
        int box = -1;
        var l = Build(b =>
        {
            b.AddText("a ");
            box = Box(b, 5, 7, Alef + Bet);
            b.AddText(" c");
        });
        Assert.Equal(72, l.Width);
        var f = Assert.Single(BoxFragments(l, box));
        Assert.Equal((20f, 52f), H(f));
        Assert.False(f.IsRightToLeft);
        Assert.Equal(5, f.LeftEdge);
        Assert.Equal(new float[] { 25, 35 }, GlyphXs(Record(l).Glyphs[1]).OrderBy(x => x).ToArray());

        // 从右到左的段落中的拉丁文盒：ב ␣ [7] a b [5] ␣ א（起始间距在右，与 rtl 盒的 CSS 行为一致）
        l = Build(b =>
        {
            b.AddText(Alef + " ");
            box = Box(b, 5, 7, "ab");
            b.AddText(" " + Bet);
        }, P(dir: ParagraphDirection.RightToLeft));
        f = Assert.Single(BoxFragments(l, box));
        Assert.Equal((20f, 52f), H(f));
        Assert.True(f.IsRightToLeft);
        Assert.Equal((5f, 7f), (f.RightEdge, f.LeftEdge));
        var g = Record(l).Glyphs;
        var ab = g.Single(o => GlyphXs(o).Contains(27f));
        Assert.Equal(new float[] { 27, 37 }, GlyphXs(ab));

        // 希伯来文内部的盒：间距随从右到左的片段重排（逻辑起始侧在视觉右侧）
        l = Build(b =>
        {
            b.AddText(Alef);
            box = Box(b, 5, 7, Bet);
            b.AddText(Gimel);
        });
        f = Assert.Single(BoxFragments(l, box));
        Assert.Equal((10f, 32f), H(f));   // ג [7] ב [5] א
        Assert.True(f.IsRightToLeft);
        Assert.Equal(5, f.RightEdge);
    }

    [Fact]
    public void Range_fragments_split_by_bidi_on_one_line()
    {
        // a0 b1 c2 ␣3 א4 ב5 ג6 ␣7 d8 e9 f10 → 视觉：a b c ␣ ג ב א ␣ d e f
        var l = Lay("abc " + Hebrew + " def");
        var frags = RangeFragments(l, 2, 6);
        Assert.Equal(2, frags.Count);
        Assert.Equal((20f, 40f), H(frags[0]));
        Assert.Equal((50f, 70f), H(frags[1]));
        Assert.Equal(new TextRange(2, 4), frags[0].Range);
        Assert.Equal(new TextRange(4, 6), frags[1].Range);
        Assert.True(frags[0].IsStart);
        Assert.False(frags[0].IsEnd);
        Assert.True(frags[1].IsEnd);
        Assert.False(frags[1].IsStart);
        Assert.False(frags[0].IsRightToLeft);
        Assert.True(frags[1].IsRightToLeft);
        Assert.All(frags, f => Assert.Equal((0f, 10f, 8f), (f.LineTop, f.LineBottom, f.Baseline)));
    }

    [Fact]
    public void Range_fragments_span_lines()
    {
        var l = Lay("aaaa bbbb cccc", width: 50);
        var frags = RangeFragments(l, 2, 12);
        Assert.Equal(3, frags.Count);
        Assert.Equal(new[] { 0, 1, 2 }, frags.Select(f => f.Line).ToArray());
        Assert.Equal((20f, 40f), H(frags[0]));
        Assert.Equal((0f, 40f), H(frags[1]));
        Assert.Equal((0f, 20f), H(frags[2]));
        Assert.Equal(new[] { true, false, false }, frags.Select(f => f.IsStart).ToArray());
        Assert.Equal(new[] { false, false, true }, frags.Select(f => f.IsEnd).ToArray());
        Assert.Equal(new[] { 0f, 10f, 20f }, frags.Select(f => f.LineTop).ToArray());
        Assert.All(frags, f => Assert.Equal(0, f.StartEdge + f.EndEdge));
        Assert.Empty(RangeFragments(l, 3, 3));
    }

    [Fact]
    public void Fragment_vertical_extent_uses_the_box_font_and_half_leading()
    {
        // 字号 20 的盒：上升 16、下降 4；行高 30 时半行距 5
        var big = new TextStyle { FontSize = 20, LineHeight = LineHeight.Pixels(30) };
        int box = -1;
        var l = Build(b =>
        {
            b.AddText("a");
            box = Box(b, 0, 0, "b", big);
        });
        Assert.Equal(30, l.Height);
        Assert.Equal(21, l.FirstBaseline);
        var f = Assert.Single(BoxFragments(l, box));
        Assert.Equal((0f, 30f), (f.LineTop, f.LineBottom));
        Assert.Equal((0f, 30f), (f.Top, f.Bottom));
        Assert.Equal((5f, 25f), (f.ContentTop, f.ContentBottom));

        // 普通文字的区间：上升 8、下降 2，没有半行距
        var r = Assert.Single(RangeFragments(l, 0, 1));
        Assert.Equal((13f, 23f), (r.Top, r.Bottom));
        Assert.Equal((13f, 23f), (r.ContentTop, r.ContentBottom));

        // 基线偏移（vertical-align）随之移动
        var raised = new TextStyle { FontSize = 10, BaselineShift = 4 };
        l = Build(b =>
        {
            b.AddText("a");
            box = Box(b, 0, 0, "b", raised);
        });
        f = Assert.Single(BoxFragments(l, box));
        Assert.Equal(12, l.FirstBaseline);
        Assert.Equal((0f, 10f), (f.Top, f.Bottom));
    }

    [Fact]
    public void Empty_box_takes_space()
    {
        int box = -1;
        var l = Build(b =>
        {
            b.AddText("a");
            box = Box(b, 5, 7, "");
            b.AddText("b");
        });
        Assert.Equal(32, l.Width);
        Assert.Equal(new float[] { 0, 22 }, GlyphXs(Assert.Single(Record(l).Glyphs)));   // 空盒不切分文字的样式片段
        var f = Assert.Single(BoxFragments(l, box));
        Assert.Equal((10f, 22f), H(f));
        Assert.True(f.IsStart && f.IsEnd);
        Assert.Equal((5f, 7f), (f.StartEdge, f.EndEdge));

        // 只有空盒的段落
        l = Build(b => Box(b, 5, 7, ""));
        Assert.Equal(1, l.LineCount);
        Assert.Equal(12, l.Width);
        Assert.Equal(12, l.MaxIntrinsicWidth);
        Assert.Equal(12, l.MinIntrinsicWidth);
        f = Assert.Single(BoxFragments(l, 0));
        Assert.Equal((0f, 12f), H(f));

        // 强制换行之后的空行
        l = Build(b =>
        {
            b.AddText("abc\n");
            Box(b, 5, 7, "");
        }, P(WhiteSpace.Pre));
        Assert.Equal(2, l.LineCount);
        Assert.Equal(12, l.GetLine(1).Width);
        Assert.Equal(30, l.MaxIntrinsicWidth);
        f = Assert.Single(BoxFragments(l, 0));
        Assert.Equal(1, f.Line);

        // 空盒在外层盒的末尾：随外层盒的结束间距留在前一个字上，保持嵌套顺序
        int outer = -1, inner = -1;
        l = Build(b =>
        {
            outer = b.PushStyle(Ts(), new InlineBoxEdges(0, 4));
            b.AddText("x");
            inner = Box(b, 1, 2, "");
            b.Pop();
            b.AddText(" y");
        }, width: 20);
        Assert.Equal(new[] { "x ", "y" }, Lines(l));
        Assert.Equal(17, l.GetLine(0).Width);
        Assert.Equal((10f, 13f), H(Assert.Single(BoxFragments(l, inner))));
        Assert.Equal((0f, 17f), H(Assert.Single(BoxFragments(l, outer))));

        // 没有间距的空盒：在其位置给出零宽片段
        l = Build(b =>
        {
            b.AddText("ab");
            box = Box(b, 0, 0, "");
        });
        f = Assert.Single(BoxFragments(l, box));
        Assert.Equal((20f, 20f), H(f));
    }

    [Fact]
    public void Collapsed_space_at_box_start_does_not_carry_the_edge()
    {
        // 「a ␣b」：盒内开头的空格被折叠，起始间距胶合在 b 上，断行后随 b 到下一行
        int box = -1;
        var l = Build(b =>
        {
            b.AddText("aaa ");
            box = Box(b, 8, 0, " bb");
        }, width: 40);
        Assert.Equal(2, l.LineCount);
        Assert.Equal(30, l.GetLine(0).Width);
        Assert.Equal(28, l.GetLine(1).Width);
        var f = Assert.Single(BoxFragments(l, box));
        Assert.Equal(1, f.Line);
        Assert.Equal((0f, 28f), H(f));
        Assert.True(f.IsStart && f.IsEnd);
    }

    [Fact]
    public void Intrinsic_widths_include_edges()
    {
        void Fill(ParagraphBuilder b)
        {
            b.AddText("aa ");
            Box(b, 5, 5, "bb");
            b.AddText(" cc");
        }
        var l = Build(Fill);
        Assert.Equal(30, l.MinIntrinsicWidth);
        Assert.Equal(90, l.MaxIntrinsicWidth);
        var anywhere = Build(Fill, P(overflowWrap: OverflowWrap.Anywhere));
        Assert.Equal(15, anywhere.MinIntrinsicWidth);
        var nowrap = Build(Fill, P(WhiteSpace.NoWrap));
        Assert.Equal(90, nowrap.MinIntrinsicWidth);
        // 断行宽度取最小固有宽度时每个不可断片段各占一行，不溢出
        l.Layout(l.MinIntrinsicWidth);
        Assert.Equal(new[] { "aa ", "bb ", "cc" }, Lines(l));
        Assert.True(l.Width <= l.MinIntrinsicWidth);
    }

    [Fact]
    public void Edges_do_not_hang_with_trailing_space()
    {
        // 盒以空格结束：空格悬挂，结束间距不悬挂（计入行宽，参与是否放得下）
        void Fill(ParagraphBuilder b)
        {
            Box(b, 0, 10, "aa ");
            b.AddText("bb");
        }
        var l = Build(Fill, width: 30);
        Assert.Equal(new[] { "aa ", "bb" }, Lines(l));
        Assert.Equal(30, l.GetLine(0).Width);
        Assert.Equal(new[] { "aa ", "bb" }, Lines(Build(Fill, width: 29)));   // 放不下时溢出（没有更早的断点）
        Assert.Equal(30, Build(Fill).MinIntrinsicWidth);
    }

    [Fact]
    public void Decorations_cover_text_but_not_edges()
    {
        var u = new TextStyle { FontSize = 10, Decoration = TextDecorationLine.Underline };
        var l = Build(b =>
        {
            b.AddText("a");
            Box(b, 5, 7, "bc", u);
            b.AddText("d");
        });
        var rect = Assert.Single(Record(l).Rects).Rect;
        Assert.Equal(15, rect.X);
        Assert.Equal(20, rect.Width);
    }

    [Fact]
    public void Zero_edges_and_no_boxes_produce_identical_output()
    {
        var p = P(align: TextAlign.Justify);
        var plain = Build(b =>
        {
            b.AddText("aa ");
            b.PushStyle(Ts());
            b.AddText("bb cc dd");
            b.Pop();
            b.AddText(" " + Hebrew + " ee");
        }, p, 55);
        var boxed = Build(b =>
        {
            b.AddText("aa ");
            b.PushStyle(Ts(), InlineBoxEdges.None);
            b.AddText("bb cc dd");
            b.Pop();
            b.AddText(" " + Hebrew + " ee");
        }, p, 55);
        LayoutAssert.Same(plain, boxed);
        Assert.Equal(0, plain.InlineBoxCount);
        Assert.Equal(1, boxed.InlineBoxCount);
    }

    [Fact]
    public void Ellipsis_truncation_with_edges()
    {
        var l = Build(b =>
        {
            b.AddText("ab");
            Box(b, 5, 5, "cdef");
        }, P(WhiteSpace.NoWrap, ellipsis: "…"), 45);
        Assert.Equal(1, l.LineCount);
        Assert.True(l.GetLine(0).Width <= 45);
        Assert.Single(BoxFragments(l, 0));
    }

    [Fact]
    public void Unclosed_box_ends_at_build_and_builder_can_continue()
    {
        var b = Engine.CreateParagraphBuilder(P());
        b.AddText("a");
        b.PushStyle(Ts(), new InlineBoxEdges(5, 5));
        b.AddText("b");
        var first = b.Build();
        Assert.Equal(new TextRange(1, 2), first.GetInlineBoxRange(0));
        Assert.Equal(30, first.Width);
        b.AddText("c");
        b.Pop();
        b.AddText("d");
        var second = b.Build();
        Assert.Equal(new TextRange(1, 3), second.GetInlineBoxRange(0));
        Assert.Equal(50, second.Width);
        Assert.Throws<ArgumentOutOfRangeException>(() => second.GetInlineBoxRange(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BoxFragments(second, -1));
    }

    [Fact]
    public void Recolor_keeps_edges_and_edge_changes_rebuild()
    {
        var red = new TextStyle { FontSize = 10, Color = Color.Parse("#ff0000") };
        var blue = new TextStyle { FontSize = 10, Color = Color.Parse("#0000ff") };
        TextLayout Make(TextStyle s, float edge, TextLayout? previous)
        {
            var b = Engine.CreateParagraphBuilder(P());
            b.AddText("a ");
            b.PushStyle(s, new InlineBoxEdges(edge, edge));
            b.AddText("bc");
            b.Pop();
            b.AddText(" d");
            var l = b.Build(previous);
            l.Layout(45);
            return l;
        }
        var first = Make(red, 5, null);
        var recolored = Make(blue, 5, first);
        Assert.True(LayoutAssert.SharesShaping(recolored, first));
        LayoutAssert.Same(Make(blue, 5, null), recolored, compareColors: true);
        Assert.False(LayoutAssert.SharesShaping(Make(blue, 6, first), first));
    }

    // ------------------------------------------------------------------ 占位尺寸更新

    static TextLayout WithPlaceholders(PlaceholderStyle p0, PlaceholderStyle p1, float width, bool edges = false)
    {
        var b = Engine.CreateParagraphBuilder(P());
        b.AddText("aa ");
        b.AddPlaceholder(p0);
        b.AddText(" bb ");
        if (edges) b.PushStyle(Ts(), new InlineBoxEdges(3, 4));
        b.AddPlaceholder(p1);
        if (edges) b.Pop();
        b.AddText(" cc dd " + Hebrew);
        var l = b.Build();
        l.Layout(width);
        return l;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Placeholder_size_update_equals_a_fresh_build(bool edges)
    {
        var original = WithPlaceholders(new PlaceholderStyle(20, 20), new PlaceholderStyle(10, 30, PlaceholderAlignment.Middle), 80, edges);
        var originalRects = new[] { original.GetPlaceholderRect(0), original.GetPlaceholderRect(1) };
        var originalLines = Lines(original);

        var sizes = new[] { new PlaceholderSize(45, 12, 9), new PlaceholderSize(25, 40) };
        var updated = original.WithPlaceholderSizes(sizes);
        Assert.NotSame(original, updated);
        Assert.True(LayoutAssert.SharesPieces(updated, original));
        var fresh = WithPlaceholders(new PlaceholderStyle(45, 12, baseline: 9), new PlaceholderStyle(25, 40, PlaceholderAlignment.Middle), 80, edges);
        foreach (float w in new[] { 80f, 35f, 120f, Inf, 0f })
        {
            updated.Layout(w);
            fresh.Layout(w);
            LayoutAssert.Same(fresh, updated);
        }
        Assert.NotEqual(Lines(fresh), originalLines);

        // 原对象不变
        original.Layout(80);
        Assert.Equal(originalLines, Lines(original));
        Assert.Equal(originalRects, new[] { original.GetPlaceholderRect(0), original.GetPlaceholderRect(1) });
        Assert.Equal(20, original.GetPlaceholderRect(0).Width);

        // 再换回原尺寸：与原布局相同
        var back = updated.WithPlaceholderSizes(new[] { new PlaceholderSize(20, 20), new PlaceholderSize(10, 30) });
        back.Layout(80);
        LayoutAssert.Same(original, back);
    }

    [Fact]
    public void Placeholder_size_update_validates_count()
    {
        var l = WithPlaceholders(new PlaceholderStyle(20, 20), new PlaceholderStyle(10, 30), 80);
        Assert.Throws<ArgumentException>(() => l.WithPlaceholderSizes(new[] { new PlaceholderSize(1, 1) }));
        Assert.Equal(0, Lay("abc").WithPlaceholderSizes(ReadOnlySpan<PlaceholderSize>.Empty).PlaceholderCount);
    }

    [Fact]
    public void Builder_reuses_shaping_when_only_placeholder_sizes_change()
    {
        TextLayout Make(float w, TextLayout? previous)
        {
            var b = Engine.CreateParagraphBuilder(P());
            b.AddText("aa ");
            b.AddPlaceholder(new PlaceholderStyle(w, 20));
            b.AddText(" bb");
            var l = b.Build(previous);
            l.Layout(60);
            return l;
        }
        var first = Make(10, null);
        var second = Make(40, first);
        Assert.True(LayoutAssert.SharesPieces(second, first));
        LayoutAssert.Same(Make(40, null), second);
        Assert.Equal(10, first.GetPlaceholderRect(0).Width);
    }

    // ------------------------------------------------------------------ 末行基线

    [Fact]
    public void Last_baseline()
    {
        var empty = Lay("");
        Assert.Equal(8, empty.FirstBaseline);
        Assert.Equal(empty.FirstBaseline, empty.LastBaseline);

        var wrapped = Lay("aaaa bbbb cccc", width: 50);
        Assert.Equal(8, wrapped.FirstBaseline);
        Assert.Equal(28, wrapped.LastBaseline);

        var trailing = Lay("ab\n", P(WhiteSpace.Pre));
        Assert.Equal(2, trailing.LineCount);
        Assert.Equal(18, trailing.LastBaseline);

        // 末行有更高的占位盒：末行基线随之下移；占位尺寸更新后与从头构建一致
        var b = Engine.CreateParagraphBuilder(P());
        b.AddText("aaaa ");
        b.AddPlaceholder(new PlaceholderStyle(10, 30));
        var l = b.Build();
        l.Layout(50);
        Assert.Equal(2, l.LineCount);
        Assert.Equal(8, l.FirstBaseline);
        Assert.Equal(40, l.LastBaseline);
        var small = l.WithPlaceholderSizes(new[] { new PlaceholderSize(10, 5) });
        small.Layout(50);
        Assert.Equal(18, small.LastBaseline);
        Assert.Equal(40, l.LastBaseline);
    }
}

/// <summary>两个布局逐项相等：断行、行度量、固有宽度、占位矩形、行内盒片段与绘制命令。</summary>
static class LayoutAssert
{
    public static void Same(TextLayout expected, TextLayout actual, bool compareColors = false)
    {
        Assert.Equal(expected.LineCount, actual.LineCount);
        for (int i = 0; i < expected.LineCount; i++) Assert.Equal(expected.GetLine(i).ToString(), actual.GetLine(i).ToString());
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.Equal((expected.FirstBaseline, expected.LastBaseline), (actual.FirstBaseline, actual.LastBaseline));
        Assert.Equal((expected.MinIntrinsicWidth, expected.MaxIntrinsicWidth), (actual.MinIntrinsicWidth, actual.MaxIntrinsicWidth));
        Assert.Equal(expected.DidExceedMaxLines, actual.DidExceedMaxLines);
        Assert.Equal(expected.PlaceholderCount, actual.PlaceholderCount);
        for (int i = 0; i < expected.PlaceholderCount; i++) Assert.Equal(expected.GetPlaceholderRect(i), actual.GetPlaceholderRect(i));
        if (expected.InlineBoxCount == actual.InlineBoxCount)
            for (int i = 0; i < expected.InlineBoxCount; i++)
            {
                var a = new List<LineFragment>();
                var b = new List<LineFragment>();
                expected.GetInlineBoxFragments(i, a);
                actual.GetInlineBoxFragments(i, b);
                Assert.Equal(a.Select(f => f.ToString()), b.Select(f => f.ToString()));
            }
        var ra = new List<LineFragment>();
        var rb = new List<LineFragment>();
        expected.GetRangeFragments(new TextRange(0, expected.Text.Length), ra);
        actual.GetRangeFragments(new TextRange(0, actual.Text.Length), rb);
        Assert.Equal(ra.Select(f => f.ToString()), rb.Select(f => f.ToString()));

        var x = Record(expected);
        var y = Record(actual);
        Assert.Equal(x.Ops, y.Ops);
        Assert.Equal(x.Rects.Select(r => r.Rect), y.Rects.Select(r => r.Rect));
        Assert.Equal(x.Glyphs.Count, y.Glyphs.Count);
        for (int i = 0; i < x.Glyphs.Count; i++)
        {
            Assert.Equal(x.Glyphs[i].Origin, y.Glyphs[i].Origin);
            Assert.Equal(x.Glyphs[i].Run.Glyphs.ToArray(), y.Glyphs[i].Run.Glyphs.ToArray());
            Assert.Equal(x.Glyphs[i].Run.Positions.ToArray(), y.Glyphs[i].Run.Positions.ToArray());
            Assert.Equal(x.Glyphs[i].Run.Size, y.Glyphs[i].Run.Size);
            if (compareColors) Assert.Equal(x.Glyphs[i].Paint.Color, y.Glyphs[i].Paint.Color);
        }
        // 命中测试与插入点
        for (int o = 0; o <= expected.Text.Length; o++)
            Assert.Equal(expected.GetCaretRect(new TextPosition(o)), actual.GetCaretRect(new TextPosition(o)));
    }

    static bool SharesField(TextLayout a, TextLayout b, string name)
    {
        var f = typeof(TextLayout).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
        return ReferenceEquals(f.GetValue(a), f.GetValue(b));
    }

    /// <summary>整形结果（单元数组）共享。</summary>
    public static bool SharesShaping(TextLayout a, TextLayout b) => SharesField(a, b, "_units");

    /// <summary>整形后的词片（含字形串）共享：占位尺寸更新会复制单元数组，但词片与字形不变。</summary>
    public static bool SharesPieces(TextLayout a, TextLayout b) => SharesField(a, b, "_pieces");
}

/// <summary>
/// 随机差分：随机的行内盒树（嵌套、空盒、负间距）、双向文字、占位盒与段落样式下，
/// 占位尺寸更新与从头构建逐项相等、间距为 0 的行内盒与普通样式片段逐项相等，片段查询不抛异常且满足基本不变式。
/// </summary>
public class InlineBoxDifferentialTests
{
    sealed record Op(int Kind, string Text = "", float A = 0, float B = 0, PlaceholderAlignment Align = PlaceholderAlignment.Baseline);

    static readonly string[] Words = ["ab", "hello", "x-y", "שלום", Alef + Bet, "مرحبا", "一二三", "12", "  ", " ", "\n", "á"];

    static List<Op> RandomOps(Random r)
    {
        var ops = new List<Op>();
        int depth = 0, count = r.Next(1, 30);
        for (int i = 0; i < count; i++)
        {
            switch (r.Next(7))
            {
                case 0:
                case 1:
                    ops.Add(new Op(0, Words[r.Next(Words.Length)]));
                    break;
                case 2:
                case 3:
                    if (depth < 4)
                    {
                        ops.Add(new Op(1, A: r.Next(-3, 13), B: r.Next(-3, 13), Text: r.Next(3) == 0 ? "big" : ""));
                        depth++;
                    }
                    break;
                case 4:
                    if (depth > 0)
                    {
                        ops.Add(new Op(2));
                        depth--;
                    }
                    break;
                default:
                    ops.Add(new Op(3, A: r.Next(0, 40), B: r.Next(0, 40), Align: (PlaceholderAlignment)r.Next(4)));
                    break;
            }
        }
        return ops;
    }

    static readonly TextStyle Big = new() { FontSize = 16, LineHeight = LineHeight.Multiple(1.5f) };

    /// <param name="sizes">第 i 个占位盒的尺寸（null：用操作里的尺寸）。</param>
    /// <param name="mode">0：带间距的行内盒；1：间距为 0 的行内盒；2：普通样式片段。</param>
    static TextLayout Replay(List<Op> ops, ParagraphStyle p, Func<int, Op, PlaceholderStyle> placeholder, int mode)
    {
        var b = Engine.CreateParagraphBuilder(p);
        int ph = 0;
        foreach (var op in ops)
        {
            switch (op.Kind)
            {
                case 0:
                    b.AddText(op.Text);
                    break;
                case 1:
                {
                    var style = op.Text == "big" ? Big : Ts();
                    if (mode == 2) b.PushStyle(style);
                    else b.PushStyle(style, mode == 0 ? new InlineBoxEdges(op.A, op.B) : InlineBoxEdges.None);
                    break;
                }
                case 2:
                    b.Pop();
                    break;
                default:
                    b.AddPlaceholder(placeholder(ph++, op));
                    break;
            }
        }
        return b.Build();
    }

    static ParagraphStyle RandomParagraph(Random r) => new()
    {
        TextStyle = Ts(),
        WhiteSpace = new[] { WhiteSpace.Normal, WhiteSpace.PreWrap, WhiteSpace.Pre, WhiteSpace.BreakSpaces }[r.Next(4)],
        Direction = (ParagraphDirection)r.Next(3),
        TextAlign = new[] { TextAlign.Start, TextAlign.Center, TextAlign.Justify, TextAlign.End }[r.Next(4)],
        MaxLines = r.Next(4) == 0 ? 2 : 0,
        Ellipsis = r.Next(3) == 0 ? "…" : null,
        OverflowWrap = r.Next(3) == 0 ? OverflowWrap.Anywhere : OverflowWrap.Normal,
    };

    [Fact]
    public void Random_inline_trees()
    {
        float[] widths = [Inf, 0, 23, 47, 95, 160];
        for (int seed = 0; seed < 300; seed++)
        {
            var r = new Random(seed);
            var ops = RandomOps(r);
            var p = RandomParagraph(r);
            static PlaceholderStyle Original(int i, Op op) => new(op.A, op.B, op.Align, op.Align == PlaceholderAlignment.Baseline ? op.B * 0.7f : float.NaN);
            PlaceholderStyle Resized(int i, Op op) => new(op.B + 3 * i, op.A / 2 + 1, op.Align, op.Align == PlaceholderAlignment.Baseline ? (op.A / 2 + 1) * 0.5f : float.NaN);

            var original = Replay(ops, p, Original, 0);
            var sizes = new PlaceholderSize[original.PlaceholderCount];
            int k = 0;
            foreach (var op in ops)
                if (op.Kind == 3)
                {
                    var s = Resized(k, op);
                    sizes[k++] = new PlaceholderSize(s.Width, s.Height, op.Align == PlaceholderAlignment.Baseline ? s.Baseline : float.NaN);
                }
            var updated = original.WithPlaceholderSizes(sizes);
            var fresh = Replay(ops, p, Resized, 0);
            var zero = Replay(ops, p, Original, 1);
            var plain = Replay(ops, p, Original, 2);
            foreach (float w in widths)
            {
                try
                {
                    updated.Layout(w);
                    fresh.Layout(w);
                    LayoutAssert.Same(fresh, updated);
                    zero.Layout(w);
                    plain.Layout(w);
                    LayoutAssert.Same(plain, zero);
                    original.Layout(w);
                    CheckFragments(original);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    throw new Xunit.Sdk.XunitException($"seed {seed}, width {w}, text \"{original.Text}\": {e}");
                }
            }
        }
    }

    /// <summary>片段的基本不变式：片段在行内、左不大于右、每个盒至多一个起始片段与一个结束片段、行号非降。</summary>
    static void CheckFragments(TextLayout l)
    {
        var list = new List<LineFragment>();
        for (int b = 0; b < l.InlineBoxCount; b++)
        {
            list.Clear();
            l.GetInlineBoxFragments(b, list);
            Assert.True(list.Count(f => f.IsStart) <= 1);
            Assert.True(list.Count(f => f.IsEnd) <= 1);
            for (int i = 0; i < list.Count; i++)
            {
                var f = list[i];
                Assert.True(f.Left <= f.Right);
                Assert.InRange(f.Line, 0, l.LineCount - 1);
                if (i > 0) Assert.True(list[i - 1].Line <= f.Line);
                Assert.Equal(l.GetLine(f.Line).Top, f.LineTop);
            }
        }
        list.Clear();
        l.GetRangeFragments(new TextRange(0, l.Text.Length), list);
        l.GetRangeFragments(new TextRange(l.Text.Length / 2, l.Text.Length / 3), list);
    }
}
