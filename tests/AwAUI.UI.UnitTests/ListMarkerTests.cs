using AwAUI.Graphics;
using AwAUI.Imaging;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// CSS 计数器（counter-reset / counter-increment / counter-set、counter() / counters()）与列表标记（::marker）的 UI 接入：
/// 作用域与继承、嵌套列表、ol 的 start / reversed 与 li 的 value、增删元素后的更新、outside / inside 标记的位置（含 RTL）、
/// ::marker 的样式、命中测试与绘制。TestTextEngine：每字符 1em。
/// </summary>
public class ListMarkerTests
{
    /// <summary>任意标签的元素（ul / ol / li ...）。</summary>
    sealed class Tag : ElementNode
    {
        readonly string _tag;

        public Tag(string tag, string? id = null, params Node[] children)
        {
            _tag = tag;
            Id = id;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    static Tag Li(string id, params Node[] children) => new("li", id, children);

    static string? MarkerText(PipelineHarness h, string id) => h.Pipeline.GetMarker(h.El(id))?.Text;

    static string? BeforeText(PipelineHarness h, string id) => h.Pipeline.GetGenerated(h.El(id)).Before?.Text;

    const string Base = "root { font-size: 10px; line-height: 10px }";

    [Fact]
    public void Nested_ordered_and_unordered_lists_number_their_items()
    {
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Tag("ol", "o", Li("a", "A"), Li("b", "B", new Tag("ol", null, Li("b1", "x"), Li("b2", "y"))), Li("c", "C")),
                new Tag("ul", "u", Li("u1", "p", new Tag("ul", null, Li("u2", "q", new Tag("ul", null, Li("u3", "r")))))),
            ],
        }, Base);
        Assert.Equal("1. ", MarkerText(h, "a"));
        Assert.Equal("2. ", MarkerText(h, "b"));
        Assert.Equal("1. ", MarkerText(h, "b1"));
        Assert.Equal("2. ", MarkerText(h, "b2"));
        Assert.Equal("3. ", MarkerText(h, "c"));
        Assert.Equal("• ", MarkerText(h, "u1"));
        Assert.Equal("◦ ", MarkerText(h, "u2"));
        Assert.Equal("▪ ", MarkerText(h, "u3"));
    }

    [Fact]
    public void Counters_function_joins_nested_counters_with_separator()
    {
        var h = new PipelineHarness(new Tag("ol", "o",
                Li("a", "A"),
                Li("b", "B", new Tag("ol", null, Li("b1", "x"), Li("b2", "y", new Tag("ol", null, Li("b21", "z"))))),
                Li("c", "C")),
            Base + " ol { counter-reset: item; list-style-type: none } li { counter-increment: item }"
                 + " li::before { content: counters(item, \".\") \" \" } #b21::before { content: counters(item, \"-\", upper-roman) }");
        Assert.Equal("1 ", BeforeText(h, "a"));
        Assert.Equal("2 ", BeforeText(h, "b"));
        Assert.Equal("2.1 ", BeforeText(h, "b1"));
        Assert.Equal("2.2 ", BeforeText(h, "b2"));
        Assert.Equal("II-II-I", BeforeText(h, "b21"));
        Assert.Equal("3 ", BeforeText(h, "c"));
        // list-style-type: none：没有标记
        Assert.Null(h.Pipeline.GetMarker(h.El("a")));
    }

    [Fact]
    public void Counter_scope_reaches_following_siblings_and_their_descendants()
    {
        // 经典的章节编号：h1 重置 section，后面的兄弟 h2 继承它
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Div { Id = "c1", Class = "h1" },
                new Div { Id = "s11", Class = "h2" },
                new Div { Children = [new Div { Id = "s12", Class = "h2" }] },
                new Div { Id = "c2", Class = "h1" },
                new Div { Id = "s21", Class = "h2" },
            ],
        }, Base + " .h1 { counter-increment: chapter; counter-reset: section } .h2 { counter-increment: section }"
              + " .h1::before { content: counter(chapter, upper-alpha) } .h2::before { content: counter(chapter) \".\" counter(section) }");
        Assert.Equal("A", BeforeText(h, "c1"));
        Assert.Equal("1.1", BeforeText(h, "s11"));
        // 前一个兄弟的后代递增的是同一个计数器
        Assert.Equal("1.2", BeforeText(h, "s12"));
        Assert.Equal("B", BeforeText(h, "c2"));
        // 后一个 h1 的 counter-reset 替换前一个兄弟创建的计数器（而不是嵌套）
        Assert.Equal("2.1", BeforeText(h, "s21"));
    }

    [Fact]
    public void Nested_reset_creates_a_new_scope_that_ends_with_the_parent()
    {
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Div
                {
                    Class = "scope",
                    Children =
                    [
                        new Div { Id = "x1", Class = "i" },
                        new Div { Class = "scope", Children = [new Div { Id = "y1", Class = "i" }, new Div { Id = "y2", Class = "i" }] },
                        new Div { Id = "x2", Class = "i" },
                    ],
                },
                new Div { Id = "z", Class = "i" },
            ],
        }, Base + " .scope { counter-reset: n 10 } .i { counter-increment: n } .i::before { content: counters(n, '/') }"
              + " #x2 { counter-set: n 100 }");
        Assert.Equal("11", BeforeText(h, "x1"));
        Assert.Equal("11/11", BeforeText(h, "y1"));
        Assert.Equal("11/12", BeforeText(h, "y2"));
        // 内层重置对它后面的兄弟同样可见；counter-set 在递增之后
        Assert.Equal("11/100", BeforeText(h, "x2"));
        // 内层计数器的作用域随它的父元素（外层 .scope）结束
        Assert.Equal("12", BeforeText(h, "z"));
    }

    [Fact]
    public void Changing_an_earlier_reset_updates_descendants_of_following_siblings()
    {
        var start = new State<int>(0);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Children =
                [
                    new Div { Id = "r", Style = "counter-reset: n " + start.Value },
                    new Div { Children = [new Div { Children = [new Div { Id = "deep", Class = "i" }] }] },
                    new Text("t") { Id = "t", Class = "i" },
                ],
            },
        }, Base + " .i { counter-increment: n } .i::after { content: '#' counter(n) }");
        Assert.Equal("#1", h.Pipeline.GetGenerated(h.El("deep")).After!.Text);
        Assert.Equal("#2", h.Pipeline.GetGenerated(h.El("t")).After!.Text);
        start.Value = 40;
        h.Frame();
        Assert.Equal("#41", h.Pipeline.GetGenerated(h.El("deep")).After!.Text);
        // 段落中的 ::after：文字并入段落并重建
        Assert.Equal("#42", h.Pipeline.GetGenerated(h.El("t")).After!.Text);
        Assert.Equal("t#42", RenderBox.Get(h.El("t")).Paragraph!.Layout.Text);
    }

    [Fact]
    public void Undeclared_counter_is_instantiated_with_zero()
    {
        var h = new PipelineHarness(new Div { Id = "d", Class = "d" }, Base + " .d::before { content: \"[\" counter(nothing) \"]\" counter(x, lower-roman) }"
                                                                       + " .d { counter-increment: x 4 }");
        Assert.Equal("[0]iv", BeforeText(h, "d"));
    }

    [Fact]
    public void Ol_start_reversed_and_li_value_attributes()
    {
        Tag Ol(string id, string? start, bool reversed, params Node[] items)
        {
            var t = new Tag("ol", id, items);
            if (start is not null) t.Attributes["start"] = start;
            if (reversed) t.Attributes["reversed"] = "";
            return t;
        }
        var v = Li("v1", "a");
        v.Attributes["value"] = "10";
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                Ol("o1", "5", false, Li("a1", "a"), Li("a2", "b")),
                Ol("o2", null, true, Li("r1", "a"), Li("r2", "b"), Li("r3", "c")),
                Ol("o3", "10", true, Li("s1", "a"), Li("s2", "b")),
                Ol("o4", null, false, Li("t1", "a"), v, Li("t3", "c")),
            ],
        }, Base);
        Assert.Equal("5. ", MarkerText(h, "a1"));
        Assert.Equal("6. ", MarkerText(h, "a2"));
        Assert.Equal("3. ", MarkerText(h, "r1"));
        Assert.Equal("2. ", MarkerText(h, "r2"));
        Assert.Equal("1. ", MarkerText(h, "r3"));
        Assert.Equal("10. ", MarkerText(h, "s1"));
        Assert.Equal("9. ", MarkerText(h, "s2"));
        Assert.Equal("1. ", MarkerText(h, "t1"));
        Assert.Equal("10. ", MarkerText(h, "v1"));
        Assert.Equal("11. ", MarkerText(h, "t3"));
    }

    [Fact]
    public void Reversed_counter_skips_nested_scopes_when_counting_items()
    {
        var o = new Tag("ol", "o", Li("a", "a", new Tag("ol", null, Li("n1", "x"), Li("n2", "y"), Li("n3", "z"))), Li("b", "b"));
        o.Attributes["reversed"] = "";
        var h = new PipelineHarness(o, Base);
        // 外层只有两项（嵌套列表的项属于内层 list-item 计数器）
        Assert.Equal("2. ", MarkerText(h, "a"));
        Assert.Equal("1. ", MarkerText(h, "b"));
        Assert.Equal("1. ", MarkerText(h, "n1"));
        Assert.Equal("3. ", MarkerText(h, "n3"));
    }

    [Fact]
    public void Inserting_and_removing_items_renumbers_following_siblings()
    {
        var items = new State<string[]>(new[] { "a", "b", "c" });
        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                var ol = new Tag("ol", "o");
                foreach (var id in items.Value) ol.Children.Add(new Tag("li", id, new Div { Children = [id] }) { Key = id });
                return new Div { Children = [ol, new Div { Id = "other" }] };
            },
        }, Base);
        Assert.Equal("3. ", MarkerText(h, "c"));
        items.Value = new[] { "z", "a", "b", "c" };
        h.Frame();
        Assert.Equal("1. ", MarkerText(h, "z"));
        Assert.Equal("2. ", MarkerText(h, "a"));
        Assert.Equal("4. ", MarkerText(h, "c"));
        items.Value = new[] { "z", "c" };
        h.Frame();
        Assert.Equal("2. ", MarkerText(h, "c"));
        // 重排
        items.Value = new[] { "c", "z" };
        h.Frame();
        Assert.Equal("1. ", MarkerText(h, "c"));
        Assert.Equal("2. ", MarkerText(h, "z"));
    }

    [Fact]
    public void Style_and_display_changes_update_counters_and_unrelated_frames_do_not_evaluate()
    {
        var hidden = new State<bool>(false);
        var type = new State<string>("decimal");
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Tag("ol", "o",
                Li("a", "a"),
                new Tag("li", "b", "b") { Style = hidden.Value ? "display: none" : "" },
                new Tag("li", "c", "c") { Style = "list-style-type: " + type.Value }),
        }, Base + " .x { color: red }");
        Assert.Equal("3. ", MarkerText(h, "c"));
        hidden.Value = true;
        h.Frame();
        // display: none 的元素不参与计数器
        Assert.Equal("2. ", MarkerText(h, "c"));
        type.Value = "lower-alpha";
        h.Frame();
        Assert.Equal("b. ", MarkerText(h, "c"));
        int before = h.Pipeline.CounterEvaluations;
        h.El("a").SetAttributeOverride("data-x", "1");
        h.Frame();
        Assert.Equal(before, h.Pipeline.CounterEvaluations);
    }

    [Fact]
    public void Outside_marker_sits_left_of_the_border_box_on_the_first_baseline()
    {
        var h = new PipelineHarness(new Tag("ul", "u", Li("a", "Item"), Li("b", "Two")), Base + " li { padding-left: 5px }");
        var li = h.Box("a");
        Assert.Equal(40, li.X);
        var marker = h.Pipeline.GetMarker(h.El("a"))!;
        // "• " 两个字符 = 20px，右边缘贴着列表项边框盒的左边缘
        Assert.Equal(new Rect(20, li.Y, 20, 10), marker.BoundingRect);
        Assert.Equal(new Rect(20, h.Box("b").Y, 20, 10), h.Pipeline.GetMarker(h.El("b"))!.BoundingRect);
        // 标记不影响布局：文字从内边距之后开始
        Assert.Equal(400 - 40, li.Width);
        using var bmp = h.Render();
        Assert.NotEqual(Color.White, bmp.GetPixel(25, (int)li.Y + 5));
        // 标记后的空格不绘制
        Assert.Equal(Color.White, bmp.GetPixel(35, (int)li.Y + 5));
    }

    [Fact]
    public void Outside_marker_aligns_with_baseline_of_larger_first_line()
    {
        var h = new PipelineHarness(new Tag("ol", "o", Li("a", new Text("Big") { Style = "font-size: 30px; line-height: 30px" })), Base);
        var li = h.Box("a");
        var marker = h.Pipeline.GetMarker(h.El("a"))!;
        // 标记 10px 高；第一行 30px 高、基线在 0.8em 处：两条基线对齐
        float textBaseline = li.Y + 24, markerBaseline = marker.BoundingRect.Y + 8;
        Assert.Equal(textBaseline, markerBaseline, 0.5f);
    }

    [Fact]
    public void Rtl_outside_marker_is_mirrored_to_the_right()
    {
        var u = new Tag("ul", "u", Li("a", "Item"));
        u.Attributes["dir"] = "rtl";
        var h = new PipelineHarness(u, Base);
        var li = h.Box("a");
        Assert.Equal(0, li.X);
        Assert.Equal(360, li.Right);
        Assert.Equal(new Rect(360, li.Y, 20, 10), h.Pipeline.GetMarker(h.El("a"))!.BoundingRect);
    }

    [Fact]
    public void Inside_marker_is_the_first_inline_content_or_its_own_line()
    {
        var h = new PipelineHarness(new Tag("ol", "o", Li("a", "Item"), Li("b", new Div { Id = "blk", Style = "height: 20px" })),
            Base + " ol { list-style-position: inside; padding: 0 }");
        var text = h.El("a").Children[0];
        Assert.StartsWith("1. Item", Paragraphs.Containing(text)!.Layout.Text);
        Assert.Equal(70, Paragraphs.Containing(text)!.Layout.MaxIntrinsicWidth);
        // 段落中的标记没有自己的盒
        Assert.False(RenderBox.Get(h.Pipeline.GetMarker(h.El("a"))!).HasBox);
        // 第一个子节点是块级盒：标记单独成行
        var marker = h.Pipeline.GetMarker(h.El("b"))!;
        Assert.Equal(h.Box("b").Y, marker.BoundingRect.Y);
        Assert.Equal(30, marker.BoundingRect.Width);
        Assert.Equal(h.Box("b").Y + 10, h.Box("blk").Y);
    }

    [Fact]
    public void Switching_position_moves_the_marker_between_outside_and_inside()
    {
        var inside = new State<bool>(false);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Tag("ul", "u", Li("a", "Item")) { Style = inside.Value ? "list-style-position: inside" : "" },
        }, Base);
        var text = h.El("a").Children[0];
        Assert.Equal("Item", Paragraphs.Containing(text)!.Layout.Text);
        inside.Value = true;
        h.Frame();
        Assert.Equal("• Item", Paragraphs.Containing(text)!.Layout.Text);
        inside.Value = false;
        h.Frame();
        Assert.Equal("Item", Paragraphs.Containing(text)!.Layout.Text);
        Assert.True(RenderBox.Get(h.Pipeline.GetMarker(h.El("a"))!).HasBox);
    }

    [Fact]
    public void Marker_pseudo_element_styles_apply_only_supported_properties()
    {
        var h = new PipelineHarness(new Tag("ol", "o", Li("a", "Item")),
            Base + " li::marker { color: #ff0000; font-size: 20px; content: '(' counter(list-item, lower-roman) ')'; background-color: #0000ff; padding-left: 50px }");
        var marker = h.Pipeline.GetMarker(h.El("a"))!;
        Assert.Equal("(i)", marker.Text);
        var ms = marker.ComputedStyle!;
        Assert.Equal(Color.Parse("#ff0000"), ms.ResolveColor(ms.Color));
        Assert.Equal(20f, ms.FontSize);
        Assert.True(ms.ResolveColor(ms.BackgroundColor).IsTransparent);
        Assert.Equal(0f, ms.PaddingLeft.Resolve(0));
        Assert.Equal(60, marker.BoundingRect.Width);
        using var bmp = h.Render();
        var li = h.Box("a");
        ColorAssert.Near(Color.Parse("#ff0000"), bmp.GetPixel(15, (int)li.Y + 5));
    }

    [Fact]
    public void Marker_content_none_and_list_style_string()
    {
        var h = new PipelineHarness(new Tag("ul", "u", Li("a", "x"), Li("b", "y")),
            Base + " ul { list-style-type: '-> ' } #b::marker { content: none }");
        Assert.Equal("-> ", MarkerText(h, "a"));
        Assert.Null(h.Pipeline.GetMarker(h.El("b")));
    }

    [Fact]
    public void Hit_test_on_outside_marker_reports_the_list_item()
    {
        var h = new PipelineHarness(new Tag("ul", "u", Li("a", "Item")), Base);
        var li = h.Box("a");
        Assert.Same(h.El("a"), h.Pipeline.HitTester.HitTest(new Point(25, li.Y + 5)));
    }

    [Fact]
    public void Removed_list_item_drops_its_marker()
    {
        var show = new State<bool>(true);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => show.Value ? new Tag("ul", "u", Li("a", "Item")) : new Div(),
        }, Base);
        Assert.Equal(1, h.Pipeline.MarkerCount);
        show.Value = false;
        h.Frame();
        h.Frame();
        Assert.Equal(0, h.Pipeline.MarkerCount);
        Assert.Equal(0, h.Pipeline.CounterNodeCount);
    }
}
