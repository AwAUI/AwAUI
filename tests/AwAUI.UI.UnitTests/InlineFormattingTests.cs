using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化上下文第 0 期（design/27 §4 P0）：开关开启时按 display 判定盒的角色，块容器中的行内元素与文字同行（匿名段落），
/// 块级与行内级混排时生成匿名块，块中行内拆分，行内元素可被命中，几何取文字区间的选区矩形。参照对照测试以等价的
/// <c>Text + Span</c> 写法为参照逐像素比较。TestTextEngine：每字符 1em 的方块字形。
/// </summary>
public class InlineFormattingTests
{
    /// <summary>任意标签的元素（b、i、a ...：CSS 初始值 display: inline）。</summary>
    sealed class Tag : ElementNode
    {
        readonly string _tag;

        public Tag(string tag, params Node[] children)
        {
            _tag = tag;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    // 短语元素在这里只是普通的行内元素（见 InlineTestCss）
    const string Base = InlineTestCss.NeutralPhrasing + "root { font-size: 10px; line-height: 10px }";

    static PipelineHarness On(Node node, string css = "", float width = 200, float height = 100) =>
        new(node, Base + css, width, height, inlineFormatting: true);

    static void AssertSamePixels(PipelineHarness a, PipelineHarness b)
    {
        using var x = a.Render();
        using var y = b.Render();
        var pa = x.ToRgbaUnpremultiplied();
        var pb = y.ToRgbaUnpremultiplied();
        Assert.Equal(pa.Length, pb.Length);
        int w = (int)(a.Pipeline.Viewport.Width * a.Pipeline.Scale);
        for (int i = 0; i < pa.Length; i++)
            if (pa[i] != pb[i]) Assert.Fail($"pixel ({i / 4 % w},{i / 4 / w}) differs: {pa[i]} vs {pb[i]}");
    }

    static InlineFlow? FlowOf(PipelineHarness h, string id) => h.El(id).Render?.Flow;

    // ------------------------------------------------------------ 参照对照

    [Fact]
    public void Inline_element_in_div_renders_like_span_in_text()
    {
        const string css = " b, .b { color: #ff0000 }";
        var a = On(new Div { Id = "c", Children = ["a ", new Tag("b", "b") { Id = "b" }, " c"] }, css);
        var r = On(new Text { Children = ["a ", new Span("b") { Class = "b" }, " c"] }, css);
        AssertSamePixels(a, r);
        // 同一行：b 在第三个字符的位置；容器只有一个匿名段落
        Assert.Equal(new Rect(20, 0, 10, 10), a.Box("b"));
        var flow = FlowOf(a, "c");
        Assert.NotNull(flow);
        Assert.IsType<AnonymousBlockElement>(Assert.Single(flow!.Boxes));
        Assert.Equal(1, a.El("c").Render!.Layout!.ChildCount);
        using var bmp = a.Render();
        Assert.Equal(Color.Parse("#ff0000"), bmp.GetPixel(25, 5));
        Assert.Equal(Color.Parse("#1f2328"), bmp.GetPixel(5, 5));
    }

    [Fact]
    public void Nested_inline_elements_generated_content_and_decorations_match_text_reference()
    {
        const string css = " .u { text-decoration: underline; } .g { color: #00aa00; font-size: 14px }"
                           + " .q::before { content: '['; color: #0000ff } .q::after { content: ']' } .s { text-decoration: line-through }";
        var a = On(new Div
        {
            Class = "u",
            Children = ["x ", new Tag("b", "y ", new Tag("i", "z") { Class = "g s" }, "!") { Class = "q" }, " w"],
        }, css);
        var r = On(new Text
        {
            Class = "u",
            Children = ["x ", new Span { Class = "q", Children = ["y ", new Span("z") { Class = "g s" }, "!"] }, " w"],
        }, css);
        AssertSamePixels(a, r);
    }

    [Fact]
    public void Right_to_left_and_bidirectional_text_match_text_reference()
    {
        const string css = " .rtl { direction: rtl } .h { color: #cc0000 }";
        var a = On(new Div { Class = "rtl", Children = ["abc ", new Tag("b", "אב 12") { Class = "h" }, " def ", new Tag("i", "ג") { Class = "h" }] }, css);
        var r = On(new Text { Class = "rtl", Children = ["abc ", new Span("אב 12") { Class = "h" }, " def ", new Span("ג") { Class = "h" }] }, css);
        AssertSamePixels(a, r);
        var ltr = On(new Div { Children = ["אב ", new Tag("b", "xy") { Class = "h" }, " ג"] }, css);
        var ltrRef = On(new Text { Children = ["אב ", new Span("xy") { Class = "h" }, " ג"] }, css);
        AssertSamePixels(ltr, ltrRef);
    }

    [Fact]
    public void Inside_marker_joins_the_first_anonymous_paragraph()
    {
        const string css = " ul { padding-inline-start: 20px; list-style-position: inside } .h { color: #aa00aa }";
        var a = On(new Tag("ul", new Tag("li", "a ", new Tag("b", "b") { Class = "h" }), new Tag("li", "c")), css);
        var r = On(new Tag("ul", new Tag("li", new Text { Children = ["a ", new Span("b") { Class = "h" }] }), new Tag("li", new Text("c"))), css);
        AssertSamePixels(a, r);
    }

    // ------------------------------------------------------------ 匿名块

    [Fact]
    public void Mixed_block_and_inline_content_generates_anonymous_blocks()
    {
        var h = On(new Div
        {
            Id = "c",
            Children = ["aa", new Div { Id = "blk", Children = ["bb"] }, new Span("cc") { Id = "s" }, " ", new Tag("b", "d") { Id = "b" }],
        });
        var flow = FlowOf(h, "c")!;
        Assert.Equal(3, flow.Boxes.Count);
        Assert.IsType<AnonymousBlockElement>(flow.Boxes[0]);
        Assert.Same(h.El("blk"), flow.Boxes[1]);
        Assert.IsType<AnonymousBlockElement>(flow.Boxes[2]);
        Assert.Equal(2, flow.Anonymous.Count);
        // 布局树：匿名段落、块、匿名段落
        var node = h.El("c").Render!.Layout!;
        Assert.Equal(3, node.ChildCount);
        Assert.Same(flow.Boxes[0].Render!.Layout, node.GetChild(0));
        Assert.Same(h.El("blk").Render!.Layout, node.GetChild(1));
        Assert.Equal(new Rect(0, 0, 200, 10), flow.Boxes[0].BoundingRect);
        Assert.Equal(new Rect(0, 10, 200, 10), h.Box("blk"));
        Assert.Equal(new Rect(0, 20, 200, 10), flow.Boxes[2].BoundingRect);
        // 第二段：「cc d」同一行
        Assert.Equal(new Rect(0, 20, 20, 10), h.Box("s"));
        Assert.Equal(new Rect(30, 20, 10, 10), h.Box("b"));
        // 匿名块不在元素树中，父元素是容器
        Assert.Same(h.El("c"), flow.Boxes[0].Parent);
        Assert.DoesNotContain(flow.Boxes[0], h.El("c").Children);
        // 行内元素没有自己的布局盒
        Assert.Equal(BoxKind.Inline, h.El("s").Render!.Kind);
    }

    [Fact]
    public void Whitespace_only_runs_between_blocks_are_dropped()
    {
        var h = On(new Div
        {
            Id = "c",
            Children = ["  ", new Div { Id = "a", Style = "height: 10px" }, "\n  ", new Span(" ") { Id = "s" }, new Div { Id = "b", Style = "height: 10px" }, " "],
        });
        var flow = FlowOf(h, "c")!;
        Assert.Equal(2, flow.Boxes.Count);
        Assert.Empty(flow.Anonymous);
        Assert.Equal(new Rect(0, 0, 200, 10), h.Box("a"));
        Assert.Equal(new Rect(0, 10, 200, 10), h.Box("b"));
        Assert.Equal(20, h.Box("c").Height);
        // white-space: pre 的空白是内容
        var pre = On(new Div { Id = "c", Style = "white-space: pre", Children = [" ", new Div { Id = "a", Style = "height: 10px" }] });
        Assert.Equal(new Rect(0, 10, 200, 10), pre.Box("a"));
    }

    [Fact]
    public void Block_inside_inline_splits_the_inline_box()
    {
        const string css = " .r { color: #ff0000 }";
        var h = On(new Div
        {
            Id = "c",
            Children = [new Span { Id = "s", Class = "r", Children = ["a", new Div { Id = "d", Children = ["b"] }, "c"] }],
        }, css);
        var flow = FlowOf(h, "c")!;
        Assert.Equal(3, flow.Boxes.Count);
        Assert.Same(h.El("d"), flow.Boxes[1]);
        Assert.Equal(new Rect(0, 10, 200, 10), h.Box("d"));
        // 被拆开的行内元素：边界是两段的并
        Assert.Equal(new Rect(0, 0, 10, 30), h.Box("s"));
        // 与手工拆开的写法逐像素相同（块级后代继承行内元素的颜色）
        var r = On(new Div { Children = [new Text("a") { Class = "r" }, new Div { Class = "r", Children = ["b"] }, new Text("c") { Class = "r" }] }, css);
        AssertSamePixels(h, r);
    }

    [Fact]
    public void Atomic_inline_and_out_of_flow_boxes()
    {
        var h = On(new Div
        {
            Id = "c",
            Style = "position: relative",
            Children = ["a ", new Span { Id = "ib", Style = "display: inline-block; width: 30px; height: 10px" }, " b ",
                new Span { Id = "abs", Style = "position: absolute; left: 100px; top: 0; width: 5px; height: 5px" }, " c ",
                new Span { Id = "none", Style = "display: none", Children = ["zzz"] }, "d"],
        });
        var flow = FlowOf(h, "c")!;
        // P1：原子行内盒在段落中是占位（没有基线：下外边距沿落在行基线 8 上，行盒向上增高到 12）；绝对定位与 display: none 不打断
        Assert.Equal(new Rect(20, 0, 30, 10), h.Box("ib"));
        Assert.Equal(new Rect(100, 0, 5, 5), h.Box("abs"));
        Assert.Equal(default, h.Box("none"));
        Assert.Single(flow.Anonymous);
        Assert.Equal(new Rect(0, 0, 200, 12), flow.Anonymous[0].BoundingRect);
        Assert.Equal("a \uFFFC b  c d", flow.Anonymous[0].Render!.Paragraph!.Layout.Text);
    }

    [Fact]
    public void Flex_container_text_keeps_anonymous_item_semantics()
    {
        var h = On(new Div
        {
            Id = "c", Style = "display: flex",
            Children = ["ab", new Span("cd") { Id = "s" }, "e"],
        });
        Assert.Null(FlowOf(h, "c"));
        // 子元素块级化：span 是 flex 项（块容器，内部是行内上下文），文本各自是匿名项
        Assert.Equal(new Rect(20, 0, 20, 10), h.Box("s"));
        Assert.NotNull(FlowOf(h, "s"));
    }

    // ------------------------------------------------------------ 命中与事件

    [Fact]
    public void Hit_test_reaches_inline_element_and_events_route_through_it()
    {
        int clicks = 0, containerClicks = 0;
        var h = On(new Div
        {
            Id = "c",
            OnClick = _ => containerClicks++,
            Children = ["aa ", new Tag("a", "link") { Id = "a", OnClick = _ => clicks++ }, " cc"],
        }, " a { cursor: pointer }");
        Assert.Same(h.El("a"), h.Pipeline.HitTest(new Point(35, 5)));
        Assert.Same(h.El("c"), h.Pipeline.HitTest(new Point(5, 5)));
        // 行尾之后的空白：容器
        Assert.Same(h.El("c"), h.Pipeline.HitTest(new Point(150, 5)));
        h.Click(45, 5);
        Assert.Equal(1, clicks);
        Assert.Equal(1, containerClicks);
        h.Click(5, 5);
        Assert.Equal(1, clicks);
        Assert.Equal(2, containerClicks);
        // text 段落中的 span 也能单独命中
        var t = On(new Text { Id = "t", Children = ["ab", new Span("cd") { Id = "s" }] });
        Assert.Same(t.El("s"), t.Pipeline.HitTest(new Point(25, 5)));
        Assert.Same(t.El("t"), t.Pipeline.HitTest(new Point(5, 5)));
    }

    [Fact]
    public void Pointer_events_none_on_inline_element_falls_through_to_container()
    {
        var h = On(new Div { Id = "c", Children = ["aa", new Span("bb") { Id = "s", Style = "pointer-events: none" }] });
        Assert.Same(h.El("c"), h.Pipeline.HitTest(new Point(25, 5)));
    }

    [Fact]
    public void Hover_on_inline_element_recolors_without_layout()
    {
        // 链接有自己的颜色（与浏览器的 UA 样式一样）：悬停前后段落的样式片段划分相同，只换颜色（复用整形结果，不重排）
        var h = On(new Div { Id = "c", Children = ["aa ", new Tag("a", "link") { Id = "a" }, " cc"] }, " a { color: #0000ee } a:hover { color: #ff0000 }");
        using (var before = h.Render()) Assert.Equal(Color.Parse("#0000ee"), before.GetPixel(35, 5));
        h.Move(35, 5);
        h.Frame();
        Assert.True((h.El("a").States & PseudoStates.Hover) != 0);
        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        Assert.Equal(1, h.Pipeline.LastTimings.ParagraphsBuilt);
        using (var after = h.Render())
        {
            Assert.Equal(Color.Parse("#ff0000"), after.GetPixel(35, 5));
            Assert.Equal(Color.Parse("#1f2328"), after.GetPixel(5, 5));
        }
        h.Move(5, 5);
        h.Frame();
        Assert.True((h.El("a").States & PseudoStates.Hover) == 0);
        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        using var restored = h.Render();
        Assert.Equal(Color.Parse("#0000ee"), restored.GetPixel(35, 5));
    }

    // ------------------------------------------------------------ 几何

    [Fact]
    public void Bounding_rect_of_wrapped_inline_element_is_union_of_its_line_fragments()
    {
        var h = On(new Div { Id = "c", Style = "width: 80px", Children = ["aaaa ", new Span("bb cc") { Id = "s" }] });
        // 「aaaa bb」在第一行，「cc」换到第二行：边界从第一行的 bb 到第二行的 cc
        var s = h.Box("s");
        Assert.Equal(0, s.Left);
        Assert.Equal(0, s.Top);
        Assert.Equal(20, s.Height);
        Assert.True(s.Right >= 70, s.ToString());
        var text = h.El("s").Children[0];
        Assert.Equal(s, text.BoundingRect);
        Assert.Equal(0, h.El("c").Children[0].BoundingRect.Top);
        Assert.Equal(10, h.El("c").Children[0].BoundingRect.Height);
    }

    // ------------------------------------------------------------ 增量

    [Fact]
    public void Inserting_and_removing_blocks_regroups_anonymous_blocks()
    {
        var showBlock = new State<bool>(false);
        var text = new State<string>("a");
        var h = On(new Lambda
        {
            Render = () => new Div
            {
                Id = "c",
                Children = [text.Value, new Span("b") { Id = "s" }, showBlock.Value ? new Div { Id = "d", Children = ["x"] } : null, "c"],
            },
        });
        var flow = FlowOf(h, "c")!;
        Assert.Single(flow.Boxes);
        Assert.Equal("abc", flow.Anonymous[0].Render!.Paragraph!.Layout.Text);
        showBlock.Value = true;
        h.Frame();
        Assert.Equal(3, flow.Boxes.Count);
        Assert.Equal("ab", flow.Anonymous[0].Render!.Paragraph!.Layout.Text);
        Assert.Equal("c", flow.Anonymous[1].Render!.Paragraph!.Layout.Text);
        Assert.Equal(new Rect(0, 20, 200, 10), flow.Anonymous[1].BoundingRect);
        text.Value = "zz";
        h.Frame();
        Assert.Equal("zzb", flow.Anonymous[0].Render!.Paragraph!.Layout.Text);
        Assert.Equal(new Rect(20, 0, 10, 10), h.Box("s"));
        showBlock.Value = false;
        h.Frame();
        Assert.Single(flow.Boxes);
        Assert.Equal("zzbc", flow.Anonymous[0].Render!.Paragraph!.Layout.Text);
        Assert.False(h.Root.NeedsFrame);
    }

    [Fact]
    public void Changing_display_between_inline_and_block_restructures_the_flow()
    {
        var block = new State<bool>(false);
        var h = On(new Lambda
        {
            Render = () => new Div { Id = "c", Children = ["a", new Span("b") { Id = "s", Style = block.Value ? "display: block" : "" }, "c"] },
        });
        Assert.Equal(new Rect(10, 0, 10, 10), h.Box("s"));
        block.Value = true;
        h.Frame();
        Assert.Equal(new Rect(0, 10, 200, 10), h.Box("s"));
        Assert.Equal(3, FlowOf(h, "c")!.Boxes.Count);
        block.Value = false;
        h.Frame();
        Assert.Equal(new Rect(10, 0, 10, 10), h.Box("s"));
        Assert.Single(FlowOf(h, "c")!.Boxes);
    }

    [Fact]
    public void Switch_off_keeps_previous_behavior()
    {
        Node Tree() => new Div { Id = "c", Children = ["a ", new Span("b") { Id = "s" }, " c"] };
        var off = new PipelineHarness(Tree(), Base, 200, 100, inlineFormatting: false, tableLayout: false);
        Assert.Equal(RenderPipeline.NewLayoutFromEnvironment, new PipelineHarness(Tree(), Base, 200, 100).Pipeline.InlineFormattingEnabled);
        // 关闭：span 是独立的段落，与两侧的匿名文本纵向堆叠
        Assert.Equal(new Rect(0, 10, 10, 10), off.Box("s"));
        Assert.Null(FlowOf(off, "c"));
        Assert.Same(off.El("s"), off.Pipeline.HitTest(new Point(5, 15)));
        var on = On(Tree());
        Assert.Equal(new Rect(20, 0, 10, 10), on.Box("s"));
        // 运行中切换开关：整树重建
        on.Pipeline.InlineFormattingEnabled = false;
        on.Frame();
        Assert.Equal(new Rect(0, 10, 10, 10), on.Box("s"));
        Assert.Null(FlowOf(on, "c"));
        AssertSamePixels(on, off);
        on.Pipeline.InlineFormattingEnabled = true;
        on.Frame();
        Assert.Equal(new Rect(20, 0, 10, 10), on.Box("s"));
    }

    [Fact]
    public void Text_selection_works_in_anonymous_paragraphs()
    {
        var h = On(new Div { Id = "c", Children = ["hello ", new Tag("b", "world") { Id = "b" }] });
        var sel = h.Root.Selection;
        // 从 b 中间拖到行首
        h.Root.Input.DispatchPointer(new Platform.RawPointerEvent(Platform.RawPointerEventType.Down, Platform.PointerType.Mouse, 1, new Point(82, 5),
            Platform.PointerButtons.Left, Platform.PointerButtons.Left, Platform.KeyModifiers.None, TimeSpan.Zero));
        h.Root.Input.DispatchPointer(new Platform.RawPointerEvent(Platform.RawPointerEventType.Move, Platform.PointerType.Mouse, 1, new Point(0, 5),
            Platform.PointerButtons.Left, Platform.PointerButtons.Left, Platform.KeyModifiers.None, TimeSpan.Zero));
        h.Root.Input.DispatchPointer(new Platform.RawPointerEvent(Platform.RawPointerEventType.Up, Platform.PointerType.Mouse, 1, new Point(0, 5),
            Platform.PointerButtons.Left, Platform.PointerButtons.None, Platform.KeyModifiers.None, TimeSpan.Zero));
        h.Frame();
        Assert.Equal("hello wo", sel.SelectedText);
    }

    // ------------------------------------------------------------ 随机差分：增量 = 整树重建

    /// <summary>盒树的文字描述（诊断用）：每个元素的盒的种类与边界，行内格式化上下文的根列出匿名段落的文字。</summary>
    static string Dump(PipelineHarness h)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(Element e, int depth)
        {
            var b = e.Render;
            sb.Append(' ', depth * 2).Append(e.IsTextNode ? e.ToString() : e.Id ?? e.Tag);
            if (!e.IsTextNode && e.Classes.Count > 0) sb.Append('.').Append(string.Join(".", e.Classes));
            sb.Append(' ').Append(b?.Kind).Append(' ').Append(e.BoundingRect);
            if (b?.Paragraph is { } p) sb.Append(" '").Append(p.Layout.Text).Append('\'');
            sb.AppendLine();
            if (b?.Flow is { } flow)
                foreach (var x in flow.Boxes)
                    if (x is AnonymousBlockElement a)
                        sb.Append(' ', depth * 2 + 2).Append("[anon] ").Append(a.BoundingRect).Append(" '").Append(a.Render?.Paragraph?.Layout.Text).Append('\'')
                          .Append(a.Render?.Paragraph is { Layout.Text.Length: > 0 } ap ? " deco=" + ap.Layout.GetStyleAt(0).Decoration : "").AppendLine();
                    else sb.Append(' ', depth * 2 + 2).Append("[box] ").Append(x.Id ?? x.Tag).AppendLine();
            foreach (var c in e.Children) Walk(c, depth + 1);
        }
        Walk(h.Root.RootElement, 0);
        return sb.ToString();
    }

    // 字号与尺寸有意取二进制下不精确的值（14px：上升 11.2、装饰线 0.7；奇数尺寸的原子盒；super）：增量路径把录制好的单元整体
    // 平移复用，与整树重建的平移组合不同，两者仍须逐位相同（段落在局部坐标中录制、设备整数平移精确累加，见 PaintTranslationPrecisionTests）
    const string DiffCss = Base + " root { overflow: clip }"
        + " .r { color: #dd0000 } .g { color: #00aa00; font-size: 14px } .u { text-decoration: underline }"
        + " .blk { display: block } .hid { display: none } .ib { display: inline-block; width: 15px; height: 7px; background-color: #3366ff }"
        + " .pa { position: absolute; left: 3px; top: 3px; width: 9px; height: 9px; background-color: #ffaa00 }"
        + " .bf::before { content: '<'; color: #0000ff } .af::after { content: '>' } .bg { background-color: #eeeeee }"
        + " .w { width: 70px } .rel { position: relative } .hv:hover { color: #ff00ff } .pre { white-space: pre }"
        // 原子行内盒（第 1 期）：收缩适应的行内块、行内 flex、各种 vertical-align、overflow 不为 visible（基线取下外边距沿）
        + " .ia { display: inline-block; padding: 2px; background-color: #99cc99 } .if { display: inline-flex; padding: 2px 4px; background-color: #cc99cc }"
        + " .vm { vertical-align: middle } .vt { vertical-align: top } .vb { vertical-align: bottom } .vs { vertical-align: super }"
        + " .vp { vertical-align: 40% } .vx { vertical-align: text-top } .vy { vertical-align: text-bottom } .vl { vertical-align: -4px }"
        + " .ov { overflow: hidden } .mg { margin: 2px 4px 2px 6px }"
        + DecoDiffCss + P3DiffCss;

    // 第 3 期：行内元素上的图层（opacity / filter / mix-blend-mode；transform 对非替换行内盒无效）、::first-line 与 ::first-letter
    const string P3DiffCss = " .op { opacity: 0.6 } .blr { filter: blur(1px) } .gry { filter: grayscale(1) } .mbm { mix-blend-mode: multiply }"
        + " .tfm { transform: translateX(5px) } .fl::first-line { color: #0066aa; font-size: 13px; background-color: #ffffcc }"
        + " .fle::first-letter { color: #aa0066; font-size: 15px; padding: 0 2px; background-color: #ccffcc }";

    static readonly string[] P3DiffClasses = ["op", "blr", "gry", "mbm", "tfm", "fl", "fle", "op", "fl", "fle"];

    // 行内盒装饰（第 2 期）：背景 / 渐变、边框（含 double 与圆角）、纵向内边距、阴影、outline、百分比内边距、负外边距。
    // 数值不必二进制精确：平移的累加与段落的局部坐标录制已经保证增量与整树重建逐位相同（见 TranslationPrecisionTests）。
    const string DecoDiffCss = " .ip { padding: 2px 3px; background-color: #ffcccc } .ibd { border: 3px solid #3333cc; border-radius: 3px }"
        + " .idb { border: 5px double #008800 } .ish { box-shadow: 1px 1px 0 2px #888888 } .iol { outline: 3px dashed #cc6600; outline-offset: 1px }"
        + " .nm { margin-left: -4px }"
        + " .ipc { padding: 0 10% } .grd { background-image: linear-gradient(to right, #ff0000, #0000ff) }";

    static readonly string[] DecoDiffClasses = ["ip", "ibd", "idb", "ish", "iol", "ipc", "nm", "grd", "ip", "ibd"];

    static readonly string[] DiffClasses = ["r", "g", "u", "blk", "hid", "ib", "pa", "bf", "af", "bg", "w", "rel", "hv", "pre", "r", "g",
        "ia", "if", "ia", "vm", "vt", "vb", "vs", "vp", "vx", "vy", "vl", "ov", "mg", .. DecoDiffClasses, .. P3DiffClasses];

    const string DiffSvg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 10' width='7' height='11'><rect x='1' y='1' width='8' height='8' fill='currentColor'/></svg>";
    static readonly AwAUI.Svg.SvgDocument DiffSvgDoc = AwAUI.Svg.SvgDocument.Parse(DiffSvg);

    sealed class Spec
    {
        public int Id;
        public int Kind; // 0 div，1 行内元素（b / span），2 文本节点，3 text 段落，4 内联 svg（替换元素，默认 inline-block）
        public string Text = "";
        public HashSet<string> Classes = new();
        public List<Spec> Children = new();
    }

    sealed class Model
    {
        public readonly Spec Root = new() { Id = 0, Kind = 0 };
        public readonly Random Rng;
        int _next = 1;

        public Model(int seed)
        {
            Rng = new Random(seed);
            for (int i = 0; i < 16; i++) Add();
        }

        public List<Spec> All()
        {
            var list = new List<Spec>();
            var stack = new Stack<Spec>();
            stack.Push(Root);
            while (stack.Count > 0)
            {
                var s = stack.Pop();
                list.Add(s);
                foreach (var c in s.Children) stack.Push(c);
            }
            return list;
        }

        string RandomText() => Rng.Next(6) switch { 0 => "", 1 => " ", 2 => "ab cd", 3 => "אב x", _ => new string('w', Rng.Next(1, 12)) + (Rng.Next(2) == 0 ? " " : "") };

        public void Add()
        {
            var parents = All().Where(s => s.Kind is 0 or 1).ToList();
            var parent = parents[Rng.Next(parents.Count)];
            int kind = Rng.Next(11) switch { < 3 => 0, < 6 => 1, < 9 => 2, 9 => 3, _ => 4 };
            var s = new Spec { Id = _next++, Kind = kind, Text = RandomText() };
            if (kind != 2 && Rng.Next(3) == 0) s.Classes.Add(DiffClasses[Rng.Next(DiffClasses.Length)]);
            parent.Children.Insert(Rng.Next(parent.Children.Count + 1), s);
        }

        public string Mutate()
        {
            var all = All();
            var target = all[Rng.Next(all.Count)];
            switch (Rng.Next(7))
            {
                case 0:
                case 1:
                {
                    if (target.Kind == 2) goto case 2;
                    var c = DiffClasses[Rng.Next(DiffClasses.Length)];
                    if (!target.Classes.Remove(c)) target.Classes.Add(c);
                    return "toggle ." + c + " on n" + target.Id;
                }
                case 2:
                    target.Text = RandomText();
                    return "text n" + target.Id + " = '" + target.Text + "'";
                case 3:
                    if (all.Count < 45)
                    {
                        Add();
                        return "add";
                    }
                    goto case 4;
                case 4:
                {
                    if (target == Root) return "noop";
                    all.First(p => p.Children.Contains(target)).Children.Remove(target);
                    return "remove n" + target.Id;
                }
                case 5:
                {
                    if (target.Children.Count < 2) return "noop";
                    var x = target.Children[Rng.Next(target.Children.Count)];
                    target.Children.Remove(x);
                    target.Children.Insert(Rng.Next(target.Children.Count + 1), x);
                    return "move n" + x.Id + " in n" + target.Id;
                }
                default:
                {
                    if (target == Root) return "noop";
                    var dests = all.Where(p => p.Kind is 0 or 1 && !Contains(target, p)).ToList();
                    if (dests.Count == 0) return "noop";
                    var dest = dests[Rng.Next(dests.Count)];
                    all.First(p => p.Children.Contains(target)).Children.Remove(target);
                    dest.Children.Insert(Rng.Next(dest.Children.Count + 1), target);
                    return "reparent n" + target.Id + " to n" + dest.Id;
                }
            }
        }

        static bool Contains(Spec ancestor, Spec x)
        {
            if (ancestor == x) return true;
            foreach (var c in ancestor.Children)
                if (Contains(c, x)) return true;
            return false;
        }

        public Node Build() => Build(Root)!;

        Node Build(Spec s)
        {
            string cls = string.Join(" ", s.Classes.OrderBy(c => c, StringComparer.Ordinal));
            if (s.Kind == 2) return s.Text;
            if (s.Kind == 3) return new Text(s.Text.Length > 0 ? s.Text : "t") { Key = s.Id, Id = "n" + s.Id, Class = cls };
            if (s.Kind == 4) return new AwAUI.UI.Svg(DiffSvgDoc) { Key = s.Id, Id = "n" + s.Id, Class = cls };
            var children = new NodeList();
            if (s.Text.Length > 0) children.Add(s.Text);
            foreach (var c in s.Children) children.Add(Build(c));
            if (s.Kind == 1)
            {
                var span = new Tag(s.Id % 2 == 0 ? "b" : "span") { Key = s.Id, Id = "n" + s.Id, Class = cls };
                foreach (var c in children) span.Children.Add(c);
                return span;
            }
            return new Div { Key = s.Id, Id = "n" + s.Id, Class = cls, Children = children };
        }
    }

    // 种子轮流取 1、1.5、1.25 倍缩放：后两者的设备像素边界（k / 1.5、k / 1.25）在逻辑坐标里不是二进制精确的值
    static float ScaleOf(int seed) => (seed % 3) switch { 0 => 1f, 1 => 1.5f, _ => 1.25f };

    public static IEnumerable<object[]> Seeds()
    {
        // AWAUI_UI_INLINE_SEED=n 只跑一个种子（复现）
        if (int.TryParse(Environment.GetEnvironmentVariable("AWAUI_UI_INLINE_SEED"), out int only) && only > 0)
        {
            yield return [only, ScaleOf(only)];
            yield break;
        }
        int count = int.TryParse(Environment.GetEnvironmentVariable("AWAUI_UI_DIFF_SEEDS"), out int n) && n > 0 ? n : 16;
        for (int seed = 1; seed <= count; seed++) yield return [seed, ScaleOf(seed)];
        // 回归：行内元素切换为绝对定位时，它被块中行内拆出去的块级后代的旧墨迹要计入损伤（RenderPipeline.DamageInlineDescendants）
        if (count < 2048) yield return [2048, 1f];
    }

    /// <summary>
    /// 随机的行内树（嵌套行内元素、块中行内、空白、双向文字、原子 / 隐藏 / 绝对定位的盒、伪元素、悬停）随机修改后：
    /// 增量路径（按损伤区域局部光栅化的累积结果）与同一棵树整树重建的结果逐像素相同，元素几何与命中测试也相同。
    /// </summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_inline_mutations_match_full_rebuild(int seed, float scale)
    {
        const float W = 180, H = 150;
        var model = new Model(seed);
        var version = new State<int>(0);
        var h = new PipelineHarness(new Lambda { Render = () => { _ = version.Value; return model.Build(); } }, DiffCss, W, H, scale, inlineFormatting: true);
        // 整树重建的参照没有滚动历史：关闭视口的滚动锚定，两边的滚动偏移都保持为 0
        h.Root.RootElement.ScrollController.ScrollAnchoring = false;
        var backend = new SoftwareRenderBackend();
        var px = PixelSize.FromSize(h.Pipeline.Viewport, h.Pipeline.Scale);
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(px, scale);
        long rendered = -1;
        var log = new List<string>();
        Point? pointer = null;

        void Present()
        {
            var p = h.Pipeline;
            PixelRect? damage = null;
            if (rendered >= 0 && p.FrameVersion == rendered + 1 && p.LastDamage is { } d)
            {
                int x0 = Math.Max(0, (int)Math.Floor(d.Left * scale) - 1), y0 = Math.Max(0, (int)Math.Floor(d.Top * scale) - 1);
                int x1 = (int)Math.Ceiling(d.Right * scale) + 1, y1 = (int)Math.Ceiling(d.Bottom * scale) + 1;
                damage = d.Width <= 0 ? new PixelRect(0, 0, 0, 0) : new PixelRect(x0, y0, x1 - x0, y1 - y0);
            }
            if (p.FrameVersion != rendered && damage is not { IsEmpty: true }) target.Render(p.Frame, new RenderOptions(Color.White, damage));
            rendered = p.FrameVersion;
        }

        void Check(string what)
        {
            var fresh = new PipelineHarness(model.Build(), DiffCss, W, H, scale, inlineFormatting: true);
            if (pointer is { } pt)
            {
                fresh.Move(pt.X, pt.Y);
                fresh.Frame();
            }
            string Where() => $"seed {seed} scale {scale} step '{what}'\n" + string.Join("\n", log) + "\n--- incremental\n" + Dump(h) + "--- fresh\n" + Dump(fresh);
            using var expected = fresh.Render();
            var a = target.Bitmap.ToRgbaUnpremultiplied();
            var b = expected.ToRgbaUnpremultiplied();
            if (!a.AsSpan().SequenceEqual(b))
            {
                using var full = h.Render();
                bool stale = !full.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b);
                int first = 0;
                while (a[first] == b[first]) first++;
                var fa = full.ToRgbaUnpremultiplied();
                int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
                for (int i = 0; i < b.Length; i += 4)
                {
                    if (fa[i] == b[i] && fa[i + 1] == b[i + 1] && fa[i + 2] == b[i + 2]) continue;
                    int xx = i / 4 % px.Width, yy = i / 4 / px.Width;
                    x0 = Math.Min(x0, xx); y0 = Math.Min(y0, yy); x1 = Math.Max(x1, xx); y1 = Math.Max(y1, yy);
                }
                string sample = x1 >= 0 ? $" diff box ({x0},{y0})-({x1},{y1}) inc rgb {fa[(y0 * px.Width + x0) * 4]},{fa[(y0 * px.Width + x0) * 4 + 1]},{fa[(y0 * px.Width + x0) * 4 + 2]} fresh {b[(y0 * px.Width + x0) * 4]},{b[(y0 * px.Width + x0) * 4 + 1]},{b[(y0 * px.Width + x0) * 4 + 2]}" : "";
                static string Ops(DisplayList list)
                {
                    var sb = new System.Text.StringBuilder();
                    FrameWalker.Walk(list, (DrawOp op, Point o, ref Graphics.DisplayListReader r) =>
                    {
                        sb.Append(op);
                        if (op == DrawOp.FillRect) { var c = r.Read<Graphics.Commands.FillRectCmd>(); sb.Append(FrameWalker.Offset(c.Rect, o)); }
                        else if (op == DrawOp.ClipRect) { var c = r.Read<Graphics.Commands.ClipRectCmd>(); sb.Append(FrameWalker.Offset(c.Rect, o)); }
                        else if (op == DrawOp.DrawGlyphRun) { var c = r.Read<Graphics.Commands.DrawGlyphRunCmd>(); sb.Append('@').Append(c.Origin.X + o.X).Append(',').Append(c.Origin.Y + o.Y).Append(' ').Append(c.Paint.Color); }
                        sb.Append("; ");
                    });
                    return sb.ToString();
                }
                string ops = "\nops inc: " + Ops(h.Pipeline.Frame) + "\nops fresh: " + Ops(fresh.Pipeline.Frame);
                Assert.Fail($"pixels differ at ({first / 4 % px.Width},{first / 4 / px.Width}) ({(stale ? "incremental result differs" : "damage too small")}){sample} damage {h.Pipeline.LastDamage}: " + Where() + ops);
            }
            foreach (var s in model.All())
            {
                if (s.Kind == 2 || s == model.Root) continue;
                var id = "n" + s.Id;
                var ra = h.Root.RootElement.ById(id).BoundingRect;
                var rb = fresh.Root.RootElement.ById(id).BoundingRect;
                if (ra != rb) Assert.Fail($"bounds of {id}: {ra} vs {rb}: " + Where());
            }
            for (int y = 2; y < H; y += 7)
            for (int x = 2; x < W; x += 9)
            {
                var p = new Point(x, y);
                var hi = h.Pipeline.HitTest(p)?.Id;
                var hr = fresh.Pipeline.HitTest(p)?.Id;
                if (hi != hr) Assert.Fail($"hit test at {p}: {hi} vs {hr}: " + Where());
            }
        }

        Present();
        Check("mount");
        for (int step = 0; step < 50; step++)
        {
            string what;
            if (model.Rng.Next(6) == 0)
            {
                var p = new Point(model.Rng.Next((int)W), model.Rng.Next((int)H));
                pointer = p;
                h.Move(p.X, p.Y);
                what = $"hover {p.X},{p.Y}";
            }
            else
            {
                what = model.Mutate();
                version.Value++;
            }
            log.Add(what);
            h.Frame();
            // 悬停目标随布局变化：两边都按当前指针位置重新命中
            if (pointer is { } q)
            {
                h.Move(q.X, q.Y);
                h.Frame();
            }
            Assert.False(h.Root.NeedsFrame, "frame did not settle: " + what);
            Present();
            Check(what);
        }
    }
}
