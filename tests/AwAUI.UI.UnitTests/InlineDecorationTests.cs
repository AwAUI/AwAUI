using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化上下文第 2 期（design/27 §4 P2）：行内元素在行内方向的外边距 / 边框 / 内边距参与断行与定位（含 RTL 与双向文本），
/// 背景 / 边框 / 阴影 / outline 按行片段绘制（box-decoration-break: slice），命中测试与 BoundingRect 计入内边距与边框，
/// 只换颜色不重排，开关关闭时不变。TestTextEngine：每字符 1em 的方块字形；字号 10、行高 10 时内容区即行盒（上升 8、下降 2）。
/// </summary>
public class InlineDecorationTests
{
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
    const string Base = InlineTestCss.NeutralPhrasing + "root { font-size: 10px; line-height: 10px; color: #000000 }";

    static PipelineHarness On(Node node, string css = "", float width = 200, float height = 100, float scale = 1, bool inline = true) =>
        new(node, Base + css, width, height, scale, inlineFormatting: inline);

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

    static void AssertNear(Rect expected, Rect actual)
    {
        bool ok = Math.Abs(expected.X - actual.X) < 0.05f && Math.Abs(expected.Y - actual.Y) < 0.05f
                  && Math.Abs(expected.Width - actual.Width) < 0.05f && Math.Abs(expected.Height - actual.Height) < 0.05f;
        Assert.True(ok, $"expected {expected}, actual {actual}");
    }

    static readonly Color Red = Color.Parse("#ff0000"), Blue = Color.Parse("#0000ff"), Green = Color.Parse("#00ff00"), White = Color.Parse("#ffffff");

    // ------------------------------------------------------------ 排版

    [Fact]
    public void Inline_edges_offset_the_content_and_take_part_in_line_breaking()
    {
        // 起始侧 3 + 1 + 5 = 9，结束侧 5 + 1 + 3 = 9；纵向内边距不影响行高
        const string css = " .p { margin: 7px 3px; border: 1px solid #0000ff; padding: 4px 5px }";
        var h = On(new Div { Id = "c", Children = ["aa ", new Tag("b", "bb") { Id = "b", Class = "p" }, " cc"] }, css);
        Assert.Equal(new Rect(33, -5, 32, 20), h.Box("b"));
        Assert.Equal(10, h.Box("c").Height);
        // 文字随起始间距后移：「cc」从 30 + 9 + 20 + 9 + 10 = 78 开始
        using (var bmp = h.Render())
        {
            Assert.Equal(Color.Parse("#000000"), bmp.GetPixel(80, 5));
            Assert.Equal(White, bmp.GetPixel(70, 5));
        }

        // 不带间距时「aa bb」恰好放得下 60px，带间距时 b 换到下一行
        var narrow = On(new Div { Id = "c", Style = "width: 60px", Children = ["aa ", new Tag("b", "bb") { Id = "b", Class = "p" }, " cc"] }, css);
        Assert.Equal(new Rect(3, 5, 32, 20), narrow.Box("b"));
        var plain = On(new Div { Id = "c", Style = "width: 60px", Children = ["aa ", new Tag("b", "bb") { Id = "b" }, " cc"] }, css);
        Assert.Equal(0, plain.Box("b").Y);

        // 固有宽度计入间距：收缩适应的容器宽 30 + 38 + 30
        var shrink = On(new Div { Id = "c", Style = "display: inline-block", Children = ["aa ", new Tag("b", "bb") { Class = "p" }, " cc"] }, css);
        Assert.Equal(98, shrink.Box("c").Width);
    }

    [Fact]
    public void Right_to_left_edges_mirror_by_the_element_direction()
    {
        // rtl：逻辑起始侧是右侧（padding-right 8），结束侧是左侧（margin-left 2 + padding-left 4）
        const string css = " .rtl { direction: rtl } .e { margin-left: 2px; padding-left: 4px; padding-right: 8px; background-color: #ff0000 }";
        var h = On(new Div { Class = "rtl", Children = ["א ", new Tag("b", "בב") { Id = "b", Class = "e" }, " ג"] }, css);
        // 自右向左：א 190–200、空格 180–190、b 的边框盒 [148, 180]、外边距 2、空格、ג 126–136
        // 右对齐的行按断行余量（TextParagraph.WidthSlack）偏移 0.01
        AssertNear(new Rect(148, 0, 32, 10), h.Box("b"));
        using var bmp = h.Render();
        Assert.Equal(Red, bmp.GetPixel(150, 5));
        Assert.Equal(Red, bmp.GetPixel(177, 5));
        Assert.Equal(White, bmp.GetPixel(147, 5));
        Assert.Equal(Color.Parse("#000000"), bmp.GetPixel(130, 5));

        // 与等价的 text + span 写法逐像素相同
        var r = On(new Text { Class = "rtl", Children = ["א ", new Span("בב") { Class = "e" }, " ג"] }, css);
        AssertSamePixels(h, r);
    }

    [Fact]
    public void Bidirectional_content_keeps_the_edges_on_the_box()
    {
        // LTR 段落中的希伯来文行内元素：起止间距随盒走（左侧起始 6、右侧结束 4）
        const string css = " .e { padding-left: 6px; padding-right: 4px; background-color: #ff0000 }";
        var h = On(new Div { Children = ["ab ", new Tag("b", "אב") { Id = "b", Class = "e" }, " cd"] }, css);
        Assert.Equal(new Rect(30, 0, 30, 10), h.Box("b"));
        var r = On(new Text { Children = ["ab ", new Span("אב") { Class = "e" }, " cd"] }, css);
        AssertSamePixels(h, r);
    }

    [Fact]
    public void Percentage_edges_resolve_against_the_containing_block_width()
    {
        const string css = " .p { padding: 0 10% }";
        var width = new State<int>(200);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div { Id = "c", Style = $"width: {width.Value}px", Children = ["a", new Tag("b", "bb") { Id = "b", Class = "p" }] },
        }, Base + css, 300, 100, inlineFormatting: true);
        Assert.Equal(new Rect(10, 0, 60, 10), h.Box("b"));
        width.Value = 100;
        h.Frame();
        Assert.Equal(new Rect(10, 0, 40, 10), h.Box("b"));
        // 与按该宽度整树重建的结果相同
        var fresh = On(new Div { Id = "c", Style = "width: 100px", Children = ["a", new Tag("b", "bb") { Id = "b", Class = "p" }] }, css, 300);
        Assert.Equal(fresh.Box("b"), h.Box("b"));
    }

    [Fact]
    public void Percentage_edges_count_as_zero_for_intrinsic_sizes()
    {
        // 收缩适应的容器：固有宽度按 0 解析百分比（20），排版时按最终宽度解析（各 2px），内容溢出（与 Chromium 相同）
        const string css = " .p { padding: 0 10%; background-color: #ff0000 } .s { display: inline-block }";
        var h = On(new Div { Children = [new Div { Id = "c", Class = "s", Children = [new Tag("b", "bb") { Id = "b", Class = "p" }] }] }, css);
        Assert.Equal(20, h.Box("c").Width);
        Assert.Equal(new Rect(0, 0, 24, 10), h.Box("b"));
        using var bmp = h.Render();
        Assert.Equal(Red, bmp.GetPixel(23, 5));
    }

    // ------------------------------------------------------------ 绘制

    [Fact]
    public void Background_and_border_follow_the_line_fragments()
    {
        // 「aaa bbb」在 b 中跨两行：第一片段左侧闭合（左边框），第二片段右侧闭合（右边框）；中间两侧开口
        const string css = " .c { width: 60px } .k { background-color: #00ff00; border: 2px solid #0000ff; padding: 0 3px }";
        var h = On(new Div { Class = "c", Children = ["x ", new Tag("b", "aaa bbb") { Id = "b", Class = "k" }] }, css);
        using var bmp = h.Render();
        // 第一行：左边框在 20–22，内边距 22–25，文字 25–55（「aaa」），行尾空白悬挂，片段右侧开口：没有内边距与右边框
        Assert.Equal(Blue, bmp.GetPixel(20, 5));
        Assert.Equal(Green, bmp.GetPixel(23, 5));
        Assert.Equal(White, bmp.GetPixel(56, 5));
        Assert.Equal(Blue, bmp.GetPixel(45, 11));  // 下边框（内容区外扩 2）伸进第二行
        // 第二行：「bbb」0–30，内边距 30–33，右边框 33–35；左侧开口
        Assert.Equal(Color.Parse("#000000"), bmp.GetPixel(1, 15));
        Assert.Equal(Green, bmp.GetPixel(31, 15));
        Assert.Equal(Blue, bmp.GetPixel(34, 15));
        Assert.Equal(White, bmp.GetPixel(36, 15));
        // BoundingRect：片段边框盒之并
        Assert.Equal(Rect.FromLTRB(0, -2, 55, 22), h.Box("b"));
    }

    [Fact]
    public void Nested_boxes_paint_in_tree_order_below_the_text()
    {
        const string css = " .o { background-color: #ff0000; padding: 0 4px } .i { background-color: #00ff00; padding: 0 2px }";
        var h = On(new Div { Children = ["a", new Tag("b", "b", new Tag("i", "c") { Id = "i", Class = "i" }, "d") { Id = "b", Class = "o" }] }, css);
        Assert.Equal(new Rect(10, 0, 42, 10), h.Box("b"));
        Assert.Equal(new Rect(24, 0, 14, 10), h.Box("i"));
        using var bmp = h.Render();
        Assert.Equal(Red, bmp.GetPixel(12, 5));
        Assert.Equal(Green, bmp.GetPixel(25, 5));   // 内层的背景盖住外层的
        Assert.Equal(Color.Parse("#000000"), bmp.GetPixel(30, 5));   // 文字在所有背景之上
        Assert.Equal(Green, bmp.GetPixel(37, 5));
        Assert.Equal(Red, bmp.GetPixel(50, 5));
    }

    [Fact]
    public void Inline_box_decorations_match_the_text_and_span_reference()
    {
        const string css = " .k { background-color: #ffcc00; border: 3px double #3366ff; border-radius: 6px; padding: 2px 4px; margin: 0 2px;"
                           + " box-shadow: 1px 1px 2px rgba(0,0,0,0.5) } .w { width: 80px }";
        var a = On(new Div { Class = "w", Children = ["x ", new Tag("b", "aa bb cc dd") { Class = "k" }, " y"] }, css);
        var r = On(new Text { Class = "w", Children = ["x ", new Span("aa bb cc dd") { Class = "k" }, " y"] }, css);
        AssertSamePixels(a, r);
    }

    [Fact]
    public void Block_inside_inline_opens_the_split_sides()
    {
        const string css = " .k { border: 2px solid #0000ff; padding: 0 3px }";
        var h = On(new Div { Children = [new Tag("b", "aa", new Div { Children = ["x"] }, "bb") { Id = "b", Class = "k" }] }, css);
        using var bmp = h.Render();
        // 第一段：左边框 0–2，内边距 2–5，「aa」5–25，没有结束间距与右边框
        Assert.Equal(Blue, bmp.GetPixel(1, 5));
        Assert.Equal(White, bmp.GetPixel(26, 5));
        // 第三段（续段）：没有起始间距，「bb」0–20，内边距、右边框 23–25
        Assert.Equal(Color.Parse("#000000"), bmp.GetPixel(1, 25));
        Assert.Equal(Blue, bmp.GetPixel(24, 25));
        Assert.Equal(Rect.FromLTRB(0, -2, 25, 32), h.Box("b"));
    }

    // ------------------------------------------------------------ 交互与几何

    [Fact]
    public void Hit_testing_covers_padding_and_border_but_not_margin()
    {
 const string css = " .c { padding: 10px 0 } .k { margin: 0 6px; border: 1px solid #0000ff; padding: 4px 5px }";
        var h = On(new Div { Id = "c", Class = "c", Children = ["aa", new Tag("b", "bb") { Id = "b", Class = "k" }, "cc"] }, css);
        // b 的边框盒：x [26, 58)，y [10 - 5, 20 + 5)
        Assert.Equal(new Rect(26, 5, 32, 20), h.Box("b"));
        Assert.Equal("b", h.Pipeline.HitTest(new Point(28, 15))?.Id);   // 起始侧的内边距
        Assert.Equal("b", h.Pipeline.HitTest(new Point(40, 7))?.Id);    // 上内边距（伸出行盒，仍在容器内）
        Assert.Equal("b", h.Pipeline.HitTest(new Point(57, 23))?.Id);   // 下边框
        Assert.Equal("c", h.Pipeline.HitTest(new Point(23, 15))?.Id);   // 外边距不属于盒
        Assert.Equal("c", h.Pipeline.HitTest(new Point(40, 3))?.Id);
    }

    [Fact]
    public void Devtools_fragments_list_each_line_fragment()
    {
        const string css = " .c { width: 60px } .k { padding: 0 3px }";
        var h = On(new Div { Class = "c", Children = ["x ", new Tag("b", "aaa bbb") { Id = "b", Class = "k" }] }, css);
        var rects = new List<Rect>();
        h.Pipeline.GetInlineFragmentRects(h.El("b"), rects);
        Assert.Equal([new Rect(20, 0, 33, 10), new Rect(0, 10, 33, 10)], rects);
    }

    [Fact]
    public void Focus_ring_is_drawn_around_each_fragment()
    {
        const string css = " .c { width: 60px; padding: 4px } a:focus-visible { outline: 2px solid #ff0000 }";
        var h = On(new Div { Class = "c", Children = ["x ", new Tag("a", "aaa bbb") { Id = "a", TabIndex = 0 }] }, css, width: 120, height: 60);
        h.Root.Press(Platform.PhysicalKey.Tab);
        h.Frame();
        Assert.True(h.El("a").IsFocused);
        using var bmp = h.Render();
        // 第一片段 [24, 54) × [4, 14)，第二片段 [4, 34) × [14, 24)：outline 在边框盒外 2px
        Assert.Equal(Red, bmp.GetPixel(23, 8));
        Assert.Equal(Red, bmp.GetPixel(40, 3));
        Assert.Equal(Red, bmp.GetPixel(3, 18));
        Assert.Equal(Red, bmp.GetPixel(35, 18));
        Assert.Equal(White, bmp.GetPixel(45, 19));
    }

    [Fact]
    public void Shadow_and_outline_extend_the_ink_and_damage()
    {
        const string css = " .c { padding: 20px } .k { box-shadow: 0 0 0 6px #ff0000 } .o { outline: 3px solid #0000ff; outline-offset: 2px }";
        var cls = new State<string>("");
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div { Id = "c", Class = "c", Children = ["aa ", new Tag("b", "bb") { Id = "b", Class = cls.Value }] },
        }, Base + css, 200, 100, inlineFormatting: true);
        cls.Value = "k";
        h.Frame();
        var damage = h.Pipeline.LastDamage!.Value;
        Assert.True(damage.Left <= 50 - 6 && damage.Right >= 70 + 6 && damage.Top <= 20 - 6 && damage.Bottom >= 30 + 6, damage.ToString());
        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        cls.Value = "o";
        h.Frame();
        damage = h.Pipeline.LastDamage!.Value;
        // 旧的阴影与新的 outline 都在损伤内
        Assert.True(damage.Left <= 50 - 6 && damage.Right >= 70 + 6 && damage.Top <= 20 - 6 && damage.Bottom >= 30 + 6, damage.ToString());
        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        using var bmp = h.Render();
        Assert.Equal(Blue, bmp.GetPixel(46, 25));
        Assert.Equal(White, bmp.GetPixel(48, 25));
    }

    [Fact]
    public void Color_change_repaints_without_layout_but_spacing_change_relayouts()
    {
        const string css = " .k { background-color: #ff0000; padding: 0 2px } .k2 { background-color: #00ff00; padding: 0 2px } .k3 { background-color: #00ff00; padding: 0 6px }";
        var cls = new State<string>("k");
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div { Id = "c", Children = ["aa ", new Tag("b", "bb") { Id = "b", Class = cls.Value }, " cc"] },
        }, Base + css, 200, 100, inlineFormatting: true);
        var paragraph = h.El("c").Render!.Flow!.Boxes[0].Render!.Paragraph!.Layout;
        cls.Value = "k2";
        h.Frame();
        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        // 只换颜色：复用整形结果（原文对象不变）
        Assert.Same(paragraph.Text, h.El("c").Render!.Flow!.Boxes[0].Render!.Paragraph!.Layout.Text);
        using (var bmp = h.Render()) Assert.Equal(Green, bmp.GetPixel(31, 5));
        Assert.Equal(new Rect(30, 0, 24, 10), h.Box("b"));
        cls.Value = "k3";
        h.Frame();
        Assert.True(h.Pipeline.LastTimings.LayoutRan);
        Assert.Equal(new Rect(30, 0, 32, 10), h.Box("b"));
    }

    [Fact]
    public void Vertical_padding_change_updates_bounds_without_reflow()
    {
        var cls = new State<string>("");
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div { Children = ["aa ", new Tag("b", "bb") { Id = "b", Class = cls.Value }] },
        }, Base + " .v { padding-top: 3px; padding-bottom: 5px }", 200, 100, inlineFormatting: true);
        Assert.Equal(new Rect(30, 0, 20, 10), h.Box("b"));
        cls.Value = "v";
        h.Frame();
        Assert.Equal(new Rect(30, -3, 20, 18), h.Box("b"));
    }

    [Fact]
    public void Inline_pseudo_elements_are_decorated_inline_boxes()
    {
        const string css = " .t::after { content: 'new'; background-color: #ff0000; padding: 0 4px; margin-left: 3px }";
        var h = On(new Div { Children = ["a", new Tag("b", "b") { Id = "b", Class = "t" }, "c"] }, css);
        using var bmp = h.Render();
        // 「a」0–10，「b」10–20，伪元素：外边距 3、内边距 4、「new」27–57、内边距到 61，「c」61–71
        Assert.Equal(Red, bmp.GetPixel(24, 5));
        Assert.Equal(White, bmp.GetPixel(21, 5));
        Assert.Equal(Red, bmp.GetPixel(59, 5));
        Assert.Equal(Color.Parse("#000000"), bmp.GetPixel(65, 5));
        // 伪元素的盒命中原始元素
        Assert.Equal("b", h.Pipeline.HitTest(new Point(24, 5))?.Id);
    }

    [Fact]
    public void Switch_off_ignores_inline_box_properties()
    {
        // 关闭开关：text 内的 span 只是样式片段，盒属性不参与排版、不绘制（与之前的行为相同）
        const string css = " .k { padding: 0 8px; margin: 0 5px; border: 2px solid #0000ff; background-color: #ff0000 }";
        var a = On(new Text { Children = ["aa ", new Span("bb") { Class = "k" }, " cc"] }, css, inline: false);
        var r = On(new Text { Children = ["aa ", new Span("bb"), " cc"] }, css, inline: false);
        AssertSamePixels(a, r);
    }

    // ------------------------------------------------------------ 黄金图

    // TestTextEngine 的字形填满内容区：背景只在内边距、空白与纵向内边距处可见，所以各例都带纵向内边距
    const string GoldenCss = InlineTestCss.NeutralPhrasing + """
        root { font-size: 10px; line-height: 20px; color: #1f2328; background-color: #ffffff; padding: 8px }
        .row { width: 230px; margin-bottom: 4px }
        .mark { background-color: #fde68a; padding: 2px 2px; color: #92400e }
        .code { background-color: #f3f4f6; border: 1px solid #9ca3af; border-radius: 4px; padding: 2px 4px; color: #b91c1c }
        .badge { background-color: #4f46e5; color: #c7d2fe; border-radius: 8px; padding: 3px 6px; margin: 0 3px }
        .dbl { border: 4px double #0f766e; padding: 1px 3px; color: #64748b }
        .grad { background-image: linear-gradient(to right, #f97316, #0ea5e9); color: #ffffff; padding: 3px 4px; border-radius: 5px }
        .shadow { box-shadow: 0 2px 4px rgba(0, 0, 0, 0.45); background-color: #ecfccb; padding: 2px 3px; color: #3f6212 }
        .outer { background-color: #fee2e2; border: 1px solid #ef4444; padding: 3px 4px; color: #7f1d1d }
        .inner { background-color: #dbeafe; border: 1px dashed #2563eb; padding: 1px 2px; color: #1e3a8a }
        .rtl { direction: rtl }
        .link { color: #1d4ed8; text-decoration: underline }
        .link:focus-visible { outline: 2px solid #f59e0b; outline-offset: 1px }
        """;

    static Node GoldenScene() => new Div
    {
        Children =
        [
            new Div { Class = "row", Children = ["Plain ", new Tag("mark", "highlighted text that wraps across lines") { Class = "mark" }, " end."] },
            new Div { Class = "row", Children = ["Call ", new Tag("code", "format(x)") { Class = "code" }, " then ", new Tag("span", "new") { Class = "badge" }, new Tag("span", "9+") { Class = "badge" }, " ok"] },
            new Div { Class = "row", Children = ["Double ", new Tag("b", "border box broken over two lines") { Class = "dbl" }, "."] },
            new Div { Class = "row", Children = [new Tag("span", "gradient slice spanning lines here") { Class = "grad" }, " and ", new Tag("i", "shadow") { Class = "shadow" }] },
            new Div { Class = "row", Children = ["n ", new Tag("span", "outer ", new Tag("span", "inner box") { Class = "inner" }, " tail") { Class = "outer" }, " z"] },
            new Div { Class = "row rtl", Children = ["אבג ", new Tag("span", "דהו זחט יכל") { Class = "code" }, " מנס ", new Tag("span", "עפ") { Class = "badge" }] },
            new Div { Class = "row", Children = ["See ", new Tag("a", "the focused link over lines") { Class = "link", TabIndex = 0 }, "!"] },
        ],
    };

    [Theory]
    [InlineData(1f, "ui-inline-decorations")]
    [InlineData(2f, "ui-inline-decorations@2x")]
    public void Golden_inline_box_decorations(float scale, string name)
    {
        var h = new PipelineHarness(GoldenScene(), GoldenCss, 260, 370, scale, inlineFormatting: true);
        h.Root.Press(Platform.PhysicalKey.Tab);
        h.Frame();
        using var bmp = h.Render();
        PipelineGoldenTests.AssertMatches(name, bmp);
    }
}
