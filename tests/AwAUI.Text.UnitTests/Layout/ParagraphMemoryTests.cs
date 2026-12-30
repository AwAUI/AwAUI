using System.Reflection;
using AwAUI.Graphics;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>
/// 段落构建的分配与常驻内存：构造期的临时缓冲按线程复用、单样式段落共享样式信息、行数组按行数分配、整形文本与工作文本相同时共用、
/// 构建器可 <see cref="ParagraphBuilder.Reset"/> 复用。这些只改变内存的复用方式，结果必须与独立构建完全相同。
/// </summary>
public class ParagraphMemoryTests
{
    static object? Field(object target, string name) =>
        typeof(TextLayout).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target);

    static int Capacity(object valueList) => (int)valueList.GetType().GetProperty("Capacity")!.GetValue(valueList)!;

    static (string[] Lines, List<DrawOp> Ops, float[][] Xs, ushort[][] Glyphs, float Width, float Height) Snapshot(TextLayout l)
    {
        var rec = Record(l);
        return (Lines(l), rec.Ops, rec.Glyphs.Select(GlyphXs).ToArray(), rec.Glyphs.Select(g => g.Run.Glyphs.ToArray()).ToArray(), l.Width, l.Height);
    }

    static void AssertSame((string[] Lines, List<DrawOp> Ops, float[][] Xs, ushort[][] Glyphs, float Width, float Height) a,
        (string[] Lines, List<DrawOp> Ops, float[][] Xs, ushort[][] Glyphs, float Width, float Height) b)
    {
        Assert.Equal(a.Lines, b.Lines);
        Assert.Equal(a.Ops, b.Ops);
        Assert.Equal(a.Xs.Length, b.Xs.Length);
        for (int i = 0; i < a.Xs.Length; i++)
        {
            Assert.Equal(a.Xs[i], b.Xs[i]);
            Assert.Equal(a.Glyphs[i], b.Glyphs[i]);
        }
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
    }

    /// <summary>折叠空白、制表符、换行、从右到左的镜像字符、多个样式片段与占位盒：用尽各个临时缓冲。</summary>
    static TextLayout Busy(TextEngine engine)
    {
        var b = engine.CreateParagraphBuilder(P(ws: WhiteSpace.PreWrap));
        b.AddText("  lots\tof   space\nand (אבג [x]) ");
        b.PushStyle(new TextStyle { FontSize = 14, TextTransform = TextTransform.Uppercase });
        b.AddText("upper case words that keep going and going");
        b.Pop();
        b.AddPlaceholder(new PlaceholderStyle(12, 12, PlaceholderAlignment.Baseline));
        b.AddText(" tail​" + new string('w', 300));
        var l = b.Build();
        l.Layout(120);
        return l;
    }

    static TextLayout Simple(TextEngine engine, string text, float width)
    {
        var l = engine.CreateLayout(text, P(), width);
        return l;
    }

    [Fact]
    public void Repeated_wrap_widths_reuse_immutable_geometry_and_keep_recordings_intact()
    {
        const string text = "alpha beta gamma delta epsilon zeta eta theta iota kappa lambda";
        var style = P(align: TextAlign.Center);
        var layout = Lay(text, style, 110);
        var original = Record(layout).Glyphs;
        var positions = original.Select(g => g.Run.Positions.ToArray()).ToArray();
        var ids = original.Select(g => g.Run.Glyphs.ToArray()).ToArray();
        layout.Layout(160);
        Assert.NotSame(original[0].Run, Record(layout).Glyphs[0].Run);
        layout.Layout(110);
        Assert.Same(original[0].Run, Record(layout).Glyphs[0].Run);
        foreach (float width in new[] { 80f, 151f, 90f, 175f, 110f })
        {
            layout.Layout(width);
            var fresh = Lay(text, style, width);
            AssertSame(Snapshot(fresh), Snapshot(layout));
            Assert.Equal(Record(fresh).Glyphs.Select(g => g.Origin), Record(layout).Glyphs.Select(g => g.Origin));
        }
        for (int i = 0; i < original.Count; i++)
        {
            Assert.Equal(positions[i], original[i].Run.Positions.ToArray());
            Assert.Equal(ids[i], original[i].Run.Glyphs.ToArray());
        }
    }

    [Fact]
    public void Rich_reflow_with_fewer_runs_keeps_only_current_glyphs_and_decorations()
    {
        static TextLayout Build(float width)
        {
            var builder = Engine.CreateParagraphBuilder(P());
            builder.AddText("a plain start ");
            builder.PushStyle(new TextStyle { FontSize = 12, Decoration = TextDecorationLine.Underline });
            builder.AddText("several words in a link");
            builder.Pop();
            builder.AddText(" and more plain words after it");
            var layout = builder.Build();
            layout.Layout(width);
            return layout;
        }

        var layout = Build(90);
        var old = Record(layout);
        var positions = old.Glyphs.Select(g => g.Run.Positions.ToArray()).ToArray();
        foreach (float width in new[] { 120f, 160f, 130f, 75f, 210f, 90f })
        {
            layout.Layout(width);
            var fresh = Build(width);
            AssertSame(Snapshot(fresh), Snapshot(layout));
            var actual = Record(layout);
            var expected = Record(fresh);
            Assert.Equal(expected.Rects, actual.Rects);
            Assert.Equal(expected.Glyphs.Select(g => g.Origin), actual.Glyphs.Select(g => g.Origin));
        }
        for (int i = 0; i < old.Glyphs.Count; i++)
            Assert.Equal(positions[i], old.Glyphs[i].Run.Positions.ToArray());
    }

    [Fact]
    public void A_tail_edit_invalidates_cached_breaks_with_the_same_offsets()
    {
        string text = string.Concat(Enumerable.Repeat("alpha beta gamma ", 9)) + "last";
        var layout = Lay(text, width: 110);
        _ = Record(layout);
        layout.Layout(145);
        _ = Record(layout);
        string changed = text[..^4] + "next";
        Assert.True(layout.TryUpdateTextTail(changed, out _));
        foreach (float width in new[] { 145f, 110f, 175f, 145f })
        {
            layout.Layout(width);
            AssertSame(Snapshot(Lay(changed, width: width)), Snapshot(layout));
        }
    }

    [Fact]
    public void Reused_build_buffers_do_not_leak_between_paragraphs()
    {
        var engine = new Testing.TestTextEngine();
        var first = Snapshot(Simple(engine, "ab  cd ef", 35));
        var busyFirst = Snapshot(Busy(engine));
        // 一个更长、更复杂的段落用过缓冲之后，短段落与它自己的结果都不变
        var again = Snapshot(Simple(engine, "ab  cd ef", 35));
        var busyAgain = Snapshot(Busy(engine));
        AssertSame(first, again);
        AssertSame(busyFirst, busyAgain);
        // 与另一个引擎（另一份整形缓存）上的独立构建相同
        AssertSame(first, Snapshot(Simple(new Testing.TestTextEngine(), "ab  cd ef", 35)));
    }

    [Fact]
    public void Line_arrays_shrink_to_the_final_line_count()
    {
        var l = Simple(Engine, "one two three four five six seven", 30);
        Assert.True(l.LineCount > 4);
        // 先按很窄的宽度断成多行（固有尺寸测量），最终宽度下只有一行：常驻的行数组缩到恰好
        l.Layout(Inf);
        Assert.Equal(1, l.LineCount);
        Assert.Equal(1, Capacity(Field(l, "_lines")!));
        Assert.Equal(1, Capacity(Field(l, "_frags")!));
        // 断行区间不随段落常驻（不再是 TextLayout 的实例字段）
        Assert.Null(typeof(TextLayout).GetField("_ranges", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
        Assert.Equal(new[] { "one two three four five six seven" }, Lines(l));
    }

    [Fact]
    public void Single_style_paragraphs_share_style_info()
    {
        var style = P();
        var a = Engine.CreateLayout("alpha", style);
        var b = Engine.CreateLayout("beta gamma", style);
        Assert.Same(Field(a, "_strutStyle"), Field(b, "_strutStyle"));
        Assert.Same(Field(a, "_styles"), Field(b, "_styles"));
        // 不同的文本样式不共享
        var c = Engine.CreateLayout("beta gamma", P(style: Ts(12)));
        Assert.NotSame(Field(a, "_strutStyle"), Field(c, "_strutStyle"));
        // 另一个引擎（字体管理器不同）不共享
        var d = new Testing.TestTextEngine().CreateLayout("alpha", style);
        Assert.NotSame(Field(a, "_strutStyle"), Field(d, "_strutStyle"));
    }

    [Fact]
    public void Shape_text_shares_the_working_text_only_when_nothing_is_replaced()
    {
        var plain = Engine.CreateLayout("plain words", P());
        Assert.Same(Field(plain, "_text"), Field(plain, "_shapeText"));
        // 保留的制表符整形时换成空格：两者不同
        var tab = Engine.CreateLayout("a\tb", P(ws: WhiteSpace.Pre));
        Assert.NotSame(Field(tab, "_text"), Field(tab, "_shapeText"));
        // 从右到左的镜像字符
        var rtl = Engine.CreateLayout("א(ב)", P(dir: ParagraphDirection.RightToLeft));
        Assert.NotSame(Field(rtl, "_text"), Field(rtl, "_shapeText"));
    }

    [Fact]
    public void Reset_builder_builds_the_same_layout_as_a_new_one()
    {
        var reused = Engine.CreateParagraphBuilder(P(style: Ts(14)));
        reused.AddText("leftover ");
        reused.PushStyle(Ts(20), new InlineBoxEdges(4, 4));
        reused.AddText("box");
        reused.AddPlaceholder(new PlaceholderStyle(10, 10, PlaceholderAlignment.Baseline));
        reused.Build().Layout(50);

        var style = P(align: TextAlign.Center);
        reused.Reset(style);
        var fresh = Engine.CreateParagraphBuilder(style);
        foreach (var b in new[] { reused, fresh })
        {
            b.AddText("hello ");
            b.PushStyle(Ts(12));
            b.AddText("world");
            b.Pop();
        }
        Assert.Equal(0, reused.PlaceholderCount);
        Assert.Equal(0, reused.InlineBoxCount);
        var a = reused.Build();
        var c = fresh.Build();
        a.Layout(70);
        c.Layout(70);
        Assert.Same(style, a.Style);
        AssertSame(Snapshot(c), Snapshot(a));
    }

    [Fact]
    public void Building_short_paragraphs_stays_within_the_allocation_budget()
    {
        var engine = new Testing.TestTextEngine();
        var style = P();
        void Run(int count)
        {
            for (int i = 0; i < count; i++)
            {
                var l = engine.CreateLayout("Item number " + i + " — the quick brown fox", style);
                l.Layout(l.MinIntrinsicWidth);
                l.Layout(400);
            }
        }
        Run(200);
        const int n = 1000;
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run(n);
        long perParagraph = (GC.GetAllocatedBytesForCurrentThread() - before) / n;
        // 含构建器、原文与按 min-content 断成多行的那次布局。优化前每段约 8.4 KB（构造期临时数组、每段的样式信息与画笔、
        // 8 项起步的行数组等）；现在约 5.4 KB。上限留出余量，避免运行时版本带来的波动
        Assert.True(perParagraph < 6600, perParagraph + " B per paragraph");
    }
}
