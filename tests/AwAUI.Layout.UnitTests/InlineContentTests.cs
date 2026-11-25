using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

/// <summary>
/// 行内内容节点（<see cref="Display.InlineContent"/>，design/27 §3.4）与行内块（<see cref="Display.InlineBlock"/>）、最后基线。
/// 用一个极简的「行内排版」测量对象（单词宽 = 字符数 × 10、词间距 10、支柱上升 16 / 下降 4、原子盒按最后基线对齐）驱动引擎的协议。
/// </summary>
public class InlineContentTests
{
    /// <summary>极简的行内排版：项目为单词或原子子节点（按出现顺序对应布局子节点），贪心断行，原子盒的基线（最后基线，没有时为下外边距沿）与行基线对齐。</summary>
    sealed class FakeInline : InlineContentMeasure
    {
        const float Space = 10, Ascent = 16, Descent = 4;

        readonly object[] _items; // string：单词；int：子节点序号
        public int Calls, Arranges;
        public bool UseFirstBaseline;

        public FakeInline(params object[] items) => _items = items;

        readonly record struct Placed(int Child, float X, float Y);

        (float Width, float Height, float First, float Last, List<Placed> Placed) Run(InlineLayoutContext ctx, float limit)
        {
            var avail = AvailableSpace.Definite(limit);
            var placed = new List<Placed>();
            float y = 0, maxW = 0, first = float.NaN, last = float.NaN;
            var line = new List<(float W, int Child, InlineChildMetrics M)>();
            float lineW = 0;
            void Flush()
            {
                float above = Ascent, below = Descent;
                foreach (var it in line)
                {
                    if (it.Child < 0) continue;
                    float b = Base(it.M);
                    above = Math.Max(above, b);
                    below = Math.Max(below, it.M.OuterHeight - b);
                }
                float x = 0;
                foreach (var it in line)
                {
                    if (it.Child >= 0) placed.Add(new Placed(it.Child, x, y + above - Base(it.M)));
                    x += it.W + Space;
                }
                if (float.IsNaN(first)) first = y + above;
                last = y + above;
                maxW = Math.Max(maxW, lineW);
                y += above + below;
                line.Clear();
                lineW = 0;
            }
            foreach (var item in _items)
            {
                float w;
                int child = -1;
                InlineChildMetrics m = default;
                if (item is string s) w = s.Length * 10;
                else
                {
                    child = (int)item;
                    m = ctx.MeasureChild(child, avail, lastBaseline: !UseFirstBaseline);
                    w = m.OuterWidth;
                }
                float next = line.Count == 0 ? w : lineW + Space + w;
                if (line.Count > 0 && next > limit + 0.001f)
                {
                    Flush();
                    next = w;
                }
                line.Add((w, child, m));
                lineW = next;
            }
            if (line.Count > 0) Flush();
            return (maxW, y, first, last, placed);
        }

        float Base(InlineChildMetrics m)
        {
            float b = UseFirstBaseline ? m.Baseline : m.LastBaseline;
            return float.IsNaN(b) ? m.OuterHeight : b + m.Margin.Top;
        }

        float Intrinsic(InlineLayoutContext ctx, AvailableSpace kind)
        {
            float max = 0, sum = 0;
            int n = 0;
            foreach (var item in _items)
            {
                float w = item is string s ? s.Length * 10 : ctx.MeasureChild((int)item, kind, widthOnly: true).OuterWidth;
                max = Math.Max(max, w);
                sum += (n++ > 0 ? Space : 0) + w;
            }
            return kind.Kind == AvailableSpaceKind.MinContent ? max : sum;
        }

        public override Size Measure(LayoutNode node, in MeasureConstraints constraints) => throw new InvalidOperationException("not a plain leaf");

        public override Size MeasureInline(LayoutNode node, in MeasureConstraints constraints, InlineLayoutContext context)
        {
            Calls++;
            float limit;
            if (constraints.Width.IsDefinite) limit = constraints.Width.Value;
            else
            {
                limit = Intrinsic(context, constraints.Width);
                if (context.WidthOnly) return new Size(limit, 0);
            }
            var r = Run(context, limit);
            return new Size(constraints.Width.IsDefinite ? Math.Min(r.Width, limit) : limit, r.Height);
        }

        public override float GetInlineBaseline(LayoutNode node, Size contentSize, InlineLayoutContext context, bool last)
        {
            var r = Run(context, contentSize.Width);
            return last ? r.Last : r.First;
        }

        public override void ArrangeInline(LayoutNode node, Size contentSize, InlineLayoutContext context)
        {
            Arranges++;
            foreach (var p in Run(context, contentSize.Width).Placed) context.PlaceChild(p.Child, p.X, p.Y);
        }
    }

    static readonly LayoutStyle InlineContent = LayoutStyle.Default with { Display = Display.InlineContent };
    static readonly LayoutStyle InlineBlock = LayoutStyle.Default with { Display = Display.InlineBlock };

    static LayoutNode Para(FakeInline m, params LayoutNode[] atomics)
    {
        var n = N(InlineContent, atomics);
        n.Measure = m;
        return n;
    }

    [Fact]
    public void Atomic_children_flow_with_words_and_wrap()
    {
        // 「aa [ib: bbb] cc」：行内块收缩适应（30 宽，一行文字高 20），与单词同一行
        var ib = N(InlineBlock, Text("bbb"));
        var m = new FakeInline("aa", 0, "cc");
        var p = Para(m, ib);
        var root = N(Block, p);
        Run(root, 300);
        Size(p, 300, 20);
        Box(ib, 30, 0, 30, 20);

        // 窄到 50：行内块换到第二行，cc 换到第三行
        Run(root, 50);
        Size(p, 50, 60);
        Box(ib, 0, 20, 30, 20);
    }

    [Fact]
    public void Inline_block_baseline_is_its_last_line()
    {
        // 行内块里两个块（各一行文字）：最后基线 20 + 16 = 36。与行基线对齐时行内块向上伸出 20
        var ib = N(InlineBlock, Text("x"), Text("y"));
        var p = Para(new FakeInline("aa", 0), ib);
        Run(N(Block, p), 300);
        Box(ib, 30, 0, 10, 40);
        Size(p, 300, 40);
        Eq(36, p.Baseline);

        // 按第一条基线对齐（inline-flex / grid 的做法）：行内块顶部与行顶对齐、下方伸出
        var ib2 = N(InlineBlock, Text("x"), Text("y"));
        var p2 = Para(new FakeInline("aa", 0) { UseFirstBaseline = true }, ib2);
        Run(N(Block, p2), 300);
        Box(ib2, 30, 0, 10, 40);
        Size(p2, 300, 40);
        Eq(16, p2.Baseline);
    }

    [Fact]
    public void Last_baseline_recurses_into_nested_blocks_and_skips_children_without_baselines()
    {
        // 末尾的空块没有基线：最后基线取前一个块中的最后一行（嵌套块的最后基线）
        var inner = N(Block, Text("a"), Text("b c"));
        var ib = N(InlineBlock with { Padding = new Edges<LengthPercentage>(LengthPercentage.Px(5)) }, inner, N(Block with { Height = 7 }));
        var p = Para(new FakeInline(0), ib);
        Run(N(Block, p), 300);
        // 内容 30 宽（b c 一行），padding 5：外框 40×(40+7+10)
        Size(ib, 40, 57);
        // 最后基线 = 5（padding）+ 20 + 16 = 41：行基线 41
        Eq(41, p.Baseline);
        Box(ib, 0, 0, 40, 57);
    }

    [Fact]
    public void Intrinsic_widths_include_atomic_contributions()
    {
        // 容器收缩适应：max-content = aa + ib(max 50) + c 的总和，min-content = 行内块的 min-content（最长单词 30）
        var ib = N(InlineBlock, Text("bbb cc"));
        var p = Para(new FakeInline("aa", 0, "c"), ib);
        var shrink = N(InlineBlock, p);
        Run(N(Block, shrink), 1000);
        Size(shrink, 20 + 10 + 60 + 10 + 10, 20);
        var minC = N(InlineBlock with { Width = Dimension.MinContent }, Para(new FakeInline("aa", 0, "c"), N(InlineBlock, Text("bbb cc"))));
        Run(N(Block, minC), 1000);
        Size(minC, 30, 20 + 40 + 20);
    }

    [Fact]
    public void Margins_resolve_against_the_content_width_and_relative_offset_applies()
    {
        var ib = N(InlineBlock with
        {
            Width = 20,
            Height = 10,
            Margin = Margin(LengthPercentageAuto.Percent(10), LengthPercentageAuto.Px(3), LengthPercentageAuto.Px(2), LengthPercentageAuto.Auto),
            Position = Position.Relative,
            Inset = new Edges<LengthPercentageAuto>(LengthPercentageAuto.Px(1), LengthPercentageAuto.Auto, LengthPercentageAuto.Auto, LengthPercentageAuto.Px(4)),
        });
        var p = Para(new FakeInline(0), ib);
        Run(N(Block, p), 200);
        // 上外边距 10% × 200 = 20，左 auto = 0；外边距盒高 32，底沿对齐基线 16：外边距盒顶 = -16 → 行上升 32
        Box(ib, 0 + 4, 20 + 1, 20, 10);
        Size(p, 200, 36);
    }

    [Fact]
    public void Clean_subtrees_hit_the_cache_and_child_changes_remeasure()
    {
        var text = Text("bbb", out var tm);
        var ib = N(InlineBlock, text);
        var m = new FakeInline("aa", 0);
        var p = Para(m, ib);
        var root = N(Block, p);
        var engine = Run(root, 300);
        int calls = m.Calls, textCalls = tm.Calls, arranges = m.Arranges;
        engine.Compute(root, new Size(300, 1000));
        Assert.Equal(calls, m.Calls);
        Assert.Equal(textCalls, tm.Calls);
        Assert.Equal(arranges, m.Arranges);

        // 原子子节点变化：行内内容重新测量与放置
        ib.Style = InlineBlock with { Width = 70 };
        engine.Compute(root, new Size(300, 1000));
        Assert.True(m.Calls > calls);
        Assert.Equal(arranges + 1, m.Arranges);
        Box(ib, 30, 0, 70, 20);
    }

    [Fact]
    public void Absolute_descendants_of_atomic_children_reach_their_containing_block()
    {
        // 行内块里的绝对定位后代越过行内块与行内内容节点，以已定位的外层容器为包含块
        var abs = N(Block with { Position = Position.Absolute, Width = 9, Height = 9, Inset = new Edges<LengthPercentageAuto>(LengthPercentageAuto.Px(3), LengthPercentageAuto.Auto, LengthPercentageAuto.Auto, LengthPercentageAuto.Px(5)) });
        var ib = N(InlineBlock, Text("x"), abs);
        var p = Para(new FakeInline("aa", 0), ib);
        var root = N(Block with { Position = Position.Relative }, p);
        Run(root, 200);
        // abs 相对 ib 的位置 = 包含块坐标 (5, 3) 减去 ib 与段落的偏移
        Assert.Equal(5, abs.X + ib.X + p.X);
        Assert.Equal(3, abs.Y + ib.Y + p.Y);
        Size(abs, 9, 9);
    }

    [Fact]
    public void Unplaced_children_are_hidden()
    {
        var a = N(InlineBlock with { Width = 10, Height = 10 });
        var b = N(InlineBlock with { Width = 10, Height = 10 });
        var p = Para(new FakeInline(0), a, b);
        Run(N(Block, p), 100);
        Box(a, 0, 6, 10, 10);
        Size(b, 0, 0);
    }

    [Fact]
    public void Inline_block_in_block_flow_shrinks_to_fit()
    {
        var ib = N(InlineBlock, Text("ab cd"));
        var root = N(Block, ib);
        Run(root, 300);
        Box(ib, 0, 0, 50, 20);
        Run(root, 30);
        Box(ib, 0, 0, 30, 40);
    }

    [Fact]
    public void Non_inline_measure_on_inline_content_style_is_a_plain_leaf()
    {
        // 测量对象不是 InlineContentMeasure：按普通叶子处理，子节点被忽略
        var child = N(Block with { Width = 10, Height = 10 });
        var n = N(InlineContent, child);
        n.Measure = new FixedMeasure(40, 12);
        Run(N(Block, n), 100);
        Size(n, 100, 12);
        Size(child, 0, 0);
    }
}
