using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化上下文第 1 期（design/27 §4 P1）：原子行内盒（inline-block / inline-flex / inline-table / 替换元素 / text / input / button）在匿名段落中
/// 作为占位参与断行与基线对齐，自身照常布局、绘制、命中；vertical-align；min/max-content；增量（只更新占位尺寸、角色切换、损伤）。
/// TestTextEngine：每字符 1em 的方块字形，字号 10 时上升 8、下降 2、x 高度 8；根的行高 10px。
/// </summary>
public class InlineAtomicTests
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

    const string Base = "root { font-size: 10px; line-height: 10px }";

    static PipelineHarness On(Node node, string css = "", float width = 200, float height = 100, bool tables = false)
    {
        var h = new PipelineHarness(node, Base + css, width, height, deferMount: true, inlineFormatting: true);
        h.Pipeline.TableLayoutEnabled = tables;
        h.MountNow();
        return h;
    }

    // 显式关闭两个开关：AWAUI_NEW_LAYOUT=1 的测试运行中默认是开启的
    static PipelineHarness Off(Node node, string css = "", float width = 200, float height = 100) =>
        new(node, Base + css, width, height, inlineFormatting: false, tableLayout: false);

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

    static InlineFlow FlowOf(PipelineHarness h, string id) => h.El(id).Render!.Flow!;

    static AnonymousBlockElement Anon(PipelineHarness h, string id, int index = 0) => FlowOf(h, id).Anonymous[index];

    static TextParagraph ParagraphOf(PipelineHarness h, string id, int index = 0) => Anon(h, id, index).Render!.Paragraph!;

    static Span Ib(string id, string style, params Node[] children) =>
        new() { Id = id, Style = "display: inline-block; " + style, Children = [.. children] };

    static readonly string SvgSource =
        "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 8 12' width='8' height='12'><rect width='8' height='12' fill='currentColor'/></svg>";

    static readonly AwAUI.Svg.SvgDocument SvgDoc = AwAUI.Svg.SvgDocument.Parse(SvgSource);

    static Bitmap Solid(int w, int h)
    {
        var b = new Bitmap(new PixelSize(w, h));
        for (int y = 0; y < h; y++)
        {
            var row = b.GetRow(y);
            for (int x = 0; x < w; x++)
            {
                row[x * 4] = 200;
                row[x * 4 + 1] = 0;
                row[x * 4 + 2] = 0;
                row[x * 4 + 3] = 255;
            }
        }
        return b;
    }

    // ------------------------------------------------------------ 参照对照

    [Fact]
    public void Inline_block_with_text_renders_like_the_plain_text()
    {
        // 行内块里的文字与外面的文字同字体：行内块的末基线就是行基线，逐像素与不包一层的写法相同
        var a = On(new Div { Id = "c", Children = ["aa ", Ib("ib", "", "bb"), " cc"] });
        var r = On(new Div { Children = ["aa bb cc"] });
        AssertSamePixels(a, r);
        Assert.Equal(new Rect(30, 0, 20, 10), a.Box("ib"));
        // 段落只有一个匿名段落，其中是占位；原子盒的布局节点是匿名段落节点的子节点
        var flow = FlowOf(a, "c");
        Assert.Equal(2, flow.Boxes.Count);
        Assert.IsType<AnonymousBlockElement>(flow.Boxes[0]);
        Assert.Same(a.El("ib"), flow.Boxes[1]);
        var anonNode = flow.Boxes[0].Render!.Layout!;
        Assert.Equal(Layout.Display.InlineContent, anonNode.Style.Display);
        Assert.Equal(1, anonNode.ChildCount);
        Assert.Same(a.El("ib").Render!.Layout, anonNode.GetChild(0));
        Assert.Equal(1, a.El("c").Render!.Layout!.ChildCount);
        Assert.Equal("aa ￼ cc", ParagraphOf(a, "c").Layout.Text);
    }

    [Fact]
    public void Equivalent_atomic_boxes_render_alike()
    {
        // 同尺寸、没有基线的 inline-block 与 inline-flex（空）：都以下外边距沿对齐基线
        const string css = " .x { width: 30px; height: 6px; background-color: #3366ff }";
        var a = On(new Div { Children = ["ab ", new Span { Class = "x", Style = "display: inline-block" }, " cd"] }, css);
        var b = On(new Div { Children = ["ab ", new Span { Class = "x", Style = "display: inline-flex" }, " cd"] }, css);
        AssertSamePixels(a, b);
        // 写成 text 的行内块（text 段落以 display: inline-block 参与）与 span 行内块相同
        var t = On(new Div { Children = ["ab ", new Text("xy") { Style = "display: inline-block; color: #cc0000" }, " cd"] });
        var s = On(new Div { Children = ["ab ", new Span("xy") { Style = "display: inline-block; color: #cc0000" }, " cd"] });
        AssertSamePixels(t, s);
    }

    // ------------------------------------------------------------ 图片、按钮、输入框

    [Fact]
    public void Images_and_svgs_sit_on_the_baseline_and_wrap_with_text()
    {
        var bmp = Solid(6, 6);
        var h = On(new Div
        {
            Id = "c",
            Style = "width: 70px",
            Children = ["aa ", new AwAUI.UI.Svg(SvgDoc) { Id = "svg" }, " ", new Image { Id = "img", Source = ImageSource.FromBitmap(bmp), Width = 16, Height = 16 }, " bb"],
        });
        // 第一行「aa svg img」（64 宽）：图片 16 高，下沿在基线上（基线 16），svg 12 高同样落在基线上
        Assert.Equal(new Rect(30, 4, 8, 12), h.Box("svg"));
        Assert.Equal(new Rect(48, 0, 16, 16), h.Box("img"));
        // 70 宽放不下「aa svg img bb」：bb 换行
        var tl = ParagraphOf(h, "c").Layout;
        Assert.Equal(2, tl.LineCount);
        Assert.Equal(16, tl.FirstBaseline);
        // 再窄（45）：图片换到第二行，bb 换到第三行
        var narrow = On(new Div
        {
            Id = "c",
            Style = "width: 45px",
            Children = ["aa ", new AwAUI.UI.Svg(SvgDoc) { Id = "svg" }, " ", new Image { Id = "img", Source = ImageSource.FromBitmap(bmp), Width = 16, Height = 16 }, " bb"],
        });
        Assert.Equal(new Rect(30, 0, 8, 12), narrow.Box("svg"));
        // 第一行：svg 12 高，下沿在基线上，加上支柱的下降 2，行高 14
        Assert.Equal(new Rect(0, 14, 16, 16), narrow.Box("img"));
    }

    [Fact]
    public void Button_and_input_align_their_text_baselines_with_the_line()
    {
        int clicks = 0;
        var h = On(new Div
        {
            Id = "c",
            Children = ["go ", new Button("ok") { Id = "b", OnClick = _ => clicks++ }, " name ", new Input { Id = "in", Value = "x" }],
        }, width: 400);
        // 按钮：inline-flex，边框 1 + 内边距 6 + 文字上升 8 = 第一条基线 15；输入框同样（边框 1 + 内边距 6 + 8）
        var b = h.Box("b");
        var input = h.Box("in");
        Assert.Equal(0, b.Y);
        Assert.Equal(24, b.Height);
        Assert.Equal(30, b.X);
        Assert.Equal(0, input.Y);
        Assert.Equal(b.Right + 60, input.X);
        // 行基线 15：前面的文字下移到与按钮文字同一基线
        Assert.Equal(15, ParagraphOf(h, "c").Layout.FirstBaseline);
        // 命中与点击：按钮自己接收
        var hit = h.Pipeline.HitTest(new Point(b.X + 5, b.Y + 5));
        Assert.NotNull(hit);
        Assert.True(ReferenceEquals(hit, h.El("b")) || ReferenceEquals(hit!.Parent, h.El("b")));
        h.Click(b.X + 5, b.Y + 5);
        Assert.Equal(1, clicks);
        // 按钮里的文字与外面的文字同一基线（逐像素位置：按钮文字的 x 起点 = 按钮 x + 边框 1 + 内边距 14）
        using var bmp = h.Render();
        Assert.Equal(Color.Parse("#1f2328"), bmp.GetPixel((int)b.X + 15 + 2, 15 - 2));
    }

    [Fact]
    public void Inline_table_participates_in_the_line_when_table_layout_is_on()
    {
        var h = On(new Div
        {
            Id = "c",
            Children = ["ab ", new Span { Id = "t", Style = "display: inline-table; border-spacing: 0", Children = [new Span("xy") { Style = "display: table-cell; padding: 3px" }] }, " cd"],
        }, tables: true);
        // 表格的基线是第一行的基线：内边距 3 + 上升 8 = 11，表格 26×16 与文字同一行
        var t = h.Box("t");
        Assert.Equal(new Rect(30, 0, 26, 16), t);
        Assert.Equal(11, ParagraphOf(h, "c").Layout.FirstBaseline);
        Assert.Equal("ab ￼ cd", ParagraphOf(h, "c").Layout.Text);
    }

    // ------------------------------------------------------------ 基线与 vertical-align

    [Theory]
    [InlineData("baseline", 4, 10)]
    [InlineData("middle", 2, 10)]
    [InlineData("top", 0, 10)]
    [InlineData("bottom", 6, 10)]
    [InlineData("text-top", 0, 10)]
    [InlineData("text-bottom", 6, 10)]
    [InlineData("sub", 6, 10)]
    [InlineData("3px", 1, 10)]
    [InlineData("-1px", 5, 10)]
    [InlineData("50%", 0, 11)]
    public void Vertical_align_positions_the_box_against_the_line(string value, float top, float lineHeight)
    {
        // 4 高的空行内块（没有基线：下外边距沿为基线）。行：上升 8、下降 2；x 高度 8
        var h = On(new Div { Id = "c", Children = ["ab ", Ib("ib", "width: 6px; height: 4px; vertical-align: " + value), " cd"] });
        Assert.Equal(top, h.Box("ib").Y);
        Assert.Equal(6, h.Box("ib").Width);
        Assert.Equal(lineHeight, Anon(h, "c").BoundingRect.Height);
    }

    [Fact]
    public void Super_and_enclosing_shifts_accumulate()
    {
        // super：父元素字号 0.34 倍（3.4）
        var sup = On(new Div { Id = "c", Children = ["ab ", Ib("ib", "width: 6px; height: 4px; vertical-align: super")] });
        Assert.Equal(8 - 3.4f - 4, ParagraphOf(sup, "c").Layout.GetPlaceholderRect(0).Y, 3);
        Assert.Equal(1, sup.Box("ib").Y); // 0.6 对齐到设备像素
        // 外层行内元素的偏移（vertical-align: 3px）叠加到原子盒的基线上
        var nested = On(new Div { Id = "c", Children = ["ab ", new Span { Style = "vertical-align: 3px", Children = [Ib("ib", "width: 6px; height: 4px")] }] });
        Assert.Equal(1, nested.Box("ib").Y);
        // 与直接写在原子盒上的偏移相同
        var direct = On(new Div { Id = "c", Children = ["ab ", Ib("ib", "width: 6px; height: 4px; vertical-align: 3px")] });
        Assert.Equal(direct.Box("ib"), nested.Box("ib"));
    }

    [Fact]
    public void Text_top_follows_the_enclosing_inline_font()
    {
        // 外层 span 字号 20（上升 16）：text-top 的盒顶在基线上方 16 处
        var h = On(new Div { Id = "c", Children = ["ab ", new Span { Style = "font-size: 20px", Children = ["x", Ib("ib", "width: 6px; height: 30px; vertical-align: text-top")] }] });
        var tl = ParagraphOf(h, "c").Layout;
        Assert.Equal(tl.FirstBaseline - 16, h.Box("ib").Y);
    }

    [Fact]
    public void Inline_block_baseline_is_its_last_line_box()
    {
        // 两行文字的行内块（20 宽）：末基线 18；与行基线对齐时行内块顶部与行顶对齐，前面的文字下移到第二行的基线
        var h = On(new Div { Id = "c", Children = ["x ", Ib("ib", "width: 20px", "aa bb")] });
        Assert.Equal(new Rect(20, 0, 20, 20), h.Box("ib"));
        Assert.Equal(18, ParagraphOf(h, "c").Layout.FirstBaseline);
        Assert.Equal(20, Anon(h, "c").BoundingRect.Height);

        // 嵌套块：末基线取最后一个有行盒的块（末尾的空块不算）
        var nested = On(new Div { Id = "c", Children = ["x ", Ib("ib", "", new Div { Children = ["aa"] }, new Div { Children = ["bb"] }, new Div { Style = "height: 5px" })] });
        Assert.Equal(new Rect(20, 0, 20, 25), nested.Box("ib"));
        Assert.Equal(18, ParagraphOf(nested, "c").Layout.FirstBaseline);

        // overflow 不为 visible：下外边距沿（CSS 2.1 §10.8.1）
        var clipped = On(new Div { Id = "c", Children = ["x ", Ib("ib", "width: 20px; overflow: hidden", "aa bb")] });
        Assert.Equal(20, ParagraphOf(clipped, "c").Layout.FirstBaseline);
        // 没有行盒：下外边距沿（外边距计入）
        var empty = On(new Div { Id = "c", Children = ["x ", Ib("ib", "width: 4px; height: 4px; margin-bottom: 3px")] });
        Assert.Equal(1, empty.Box("ib").Y);
    }

    [Fact]
    public void Inline_flex_uses_its_first_baseline()
    {
        // inline-flex 纵向两项：第一条基线 8（第一项文字）
        var h = On(new Div { Id = "c", Children = ["x ", new Span { Id = "f", Style = "display: inline-flex; flex-direction: column", Children = [new Div { Children = ["aa"] }, new Div { Children = ["bb"] }] }] });
        Assert.Equal(new Rect(20, 0, 20, 20), h.Box("f"));
        Assert.Equal(8, ParagraphOf(h, "c").Layout.FirstBaseline);
    }

    [Fact]
    public void Nested_inline_contexts_inside_inline_blocks()
    {
        // 行内块里还有行内上下文（含行内元素与另一个行内块）
        var h = On(new Div
        {
            Id = "c",
            Children = ["a ", Ib("outer", "", "b ", new Tag("b", "c") { Id = "bb" }, " ", Ib("inner", "width: 6px; height: 6px")), " d"],
        });
        Assert.Equal(new Rect(20, 0, 46, 10), h.Box("outer"));
        Assert.Equal(new Rect(40, 0, 10, 10), h.Box("bb"));
        Assert.Equal(new Rect(60, 2, 6, 6), h.Box("inner"));
        Assert.Equal("a ￼ d", ParagraphOf(h, "c").Layout.Text);
        Assert.Equal("b c ￼", ParagraphOf(h, "outer").Layout.Text);
    }

    // ------------------------------------------------------------ 固有尺寸

    [Fact]
    public void Intrinsic_widths_count_atomic_contributions()
    {
        // max-content：一行的总宽 = aa + 空格 + 行内块（max-content 50）+ 空格 + bb
        var max = On(new Div { Id = "c", Style = "width: max-content", Children = ["aa ", Ib("ib", "", "ccc dd"), " bb"] });
        Assert.Equal(20 + 10 + 60 + 10 + 20, max.Box("c").Width);
        Assert.Equal(new Rect(30, 0, 60, 10), max.Box("ib"));
        // min-content：最长的不可断片段 = 行内块的 min-content（30）与单词宽度的最大值；行内块按该宽度收缩适应后换行
        var min = On(new Div { Id = "c", Style = "width: min-content", Children = ["aa ", Ib("ib", "", "ccc dd"), " bb"] });
        Assert.Equal(30, min.Box("c").Width);
        Assert.Equal(new Rect(0, 10, 30, 20), min.Box("ib"));
        // 固定宽度的原子盒按其宽度贡献
        var fixedMin = On(new Div { Id = "c", Style = "width: min-content", Children = ["aa ", Ib("ib", "width: 45px; height: 2px")] });
        Assert.Equal(45, fixedMin.Box("c").Width);
        // 收缩适应的容器（行内块套行内块）
        var shrink = On(new Div { Children = [Ib("o", "", "a ", Ib("i", "width: 12px; height: 5px"))] });
        Assert.Equal(32, shrink.Box("o").Width);
    }

    // ------------------------------------------------------------ 双向文字

    [Fact]
    public void Atomic_boxes_in_right_to_left_and_bidirectional_text()
    {
        // RTL 段落：从右向左「אב 空格 原子盒 空格 גד」，行宽 70 右对齐到 100
        var rtl = On(new Div { Id = "c", Style = "direction: rtl; width: 100px", Children = ["אב ", Ib("ib", "width: 10px; height: 10px"), " גד"] });
        Assert.Equal(new Rect(60, 0, 10, 10), rtl.Box("ib"));
        // LTR 段落中的一段希伯来文：原子盒（中性）随两侧的 RTL 文字反向排列
        var mixed = On(new Div { Id = "c", Children = ["אב ", Ib("ib", "width: 10px; height: 10px"), " גד"] });
        Assert.Equal(new Rect(30, 0, 10, 10), mixed.Box("ib"));
        // LTR 文字中：按逻辑顺序
        var ltr = On(new Div { Id = "c", Style = "direction: rtl; width: 100px", Children = ["ab ", Ib("ib", "width: 10px; height: 10px"), " cd"] });
        Assert.Equal(new Rect(60, 0, 10, 10), ltr.Box("ib"));
    }

    // ------------------------------------------------------------ 开关关闭

    [Fact]
    public void Switch_off_keeps_atomic_boxes_in_block_flow()
    {
        Node Tree() => new Div { Id = "c", Children = ["aa ", Ib("ib", "width: 30px; height: 10px"), " bb"] };
        var off = Off(Tree());
        // 关闭：行内块是收缩适应的盒，与两侧的匿名文本纵向堆叠
        Assert.Equal(new Rect(0, 10, 30, 10), off.Box("ib"));
        Assert.Null(off.El("c").Render!.Flow);
        var on = On(Tree());
        Assert.Equal(new Rect(30, 0, 30, 10), on.Box("ib"));
        // 运行中关闭：与一开始就关闭的结果逐像素相同（布局样式重新映射，原子盒回到块流）
        on.Pipeline.InlineFormattingEnabled = false;
        on.Frame();
        Assert.Equal(new Rect(0, 10, 30, 10), on.Box("ib"));
        AssertSamePixels(on, off);
        on.Pipeline.InlineFormattingEnabled = true;
        on.Frame();
        Assert.Equal(new Rect(30, 0, 30, 10), on.Box("ib"));
    }

    // ------------------------------------------------------------ 增量

    /// <summary>按损伤区域局部光栅化的累积结果与同一棵树整树重建的结果逐像素相同。</summary>
    sealed class Incremental : IDisposable
    {
        readonly PipelineHarness _h;
        readonly BitmapRenderTarget _target;
        long _rendered = -1;

        public Incremental(PipelineHarness h)
        {
            _h = h;
            var backend = new SoftwareRenderBackend();
            _target = (BitmapRenderTarget)backend.CreateOffscreenTarget(PixelSize.FromSize(h.Pipeline.Viewport, h.Pipeline.Scale), h.Pipeline.Scale);
            Present();
        }

        public void Present()
        {
            var p = _h.Pipeline;
            PixelRect? damage = null;
            if (_rendered >= 0 && p.FrameVersion == _rendered + 1 && p.LastDamage is { } d)
            {
                int x0 = Math.Max(0, (int)Math.Floor(d.Left) - 1), y0 = Math.Max(0, (int)Math.Floor(d.Top) - 1);
                int x1 = (int)Math.Ceiling(d.Right) + 1, y1 = (int)Math.Ceiling(d.Bottom) + 1;
                damage = d.Width <= 0 ? new PixelRect(0, 0, 0, 0) : new PixelRect(x0, y0, x1 - x0, y1 - y0);
            }
            if (p.FrameVersion != _rendered && damage is not { IsEmpty: true }) _target.Render(p.Frame, new RenderOptions(Color.White, damage));
            _rendered = p.FrameVersion;
        }

        public void AssertMatches(PipelineHarness fresh)
        {
            Present();
            using var expected = fresh.Render();
            Assert.True(_target.Bitmap.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(expected.ToRgbaUnpremultiplied()), "incremental pixels differ from a fresh build");
        }

        public void Dispose() => _target.Dispose();
    }

    [Fact]
    public void Atomic_size_change_only_updates_placeholder_sizes()
    {
        const string css = " .ib { display: inline-block; height: 6px; background-color: #3366ff } .r { color: #cc0000 }";
        var width = new State<int>(10);
        Node Tree(int w) => new Div { Id = "c", Children = ["aa ", new Span { Id = "ib", Class = "ib", Style = $"width: {w}px" }, " ", new Span("bb") { Id = "s", Class = "r" }] };
        var h = On(new Lambda { Render = () => Tree(width.Value) }, css);
        using var inc = new Incremental(h);
        var before = ParagraphOf(h, "c").Layout;
        Assert.Equal(new Rect(50, 0, 20, 10), h.Box("s"));
        width.Value = 40;
        h.Frame();
        // 容器的匿名段落没有重建（不重新整形）：只有原子盒自己的样式变了，占位尺寸经布局引擎更新、重新断行
        Assert.True(h.Pipeline.LastTimings.LayoutRan);
        Assert.Equal(0, h.Pipeline.LastTimings.ParagraphsBuilt);
        var after = ParagraphOf(h, "c").Layout;
        Assert.NotSame(before, after);
        Assert.Same(before.Text, after.Text);
        Assert.Equal(new Rect(30, 0, 40, 6).X, h.Box("ib").X);
        Assert.Equal(40, h.Box("ib").Width);
        // 后面的行内元素的边界随之更新；损伤覆盖文字的新旧位置
        Assert.Equal(new Rect(80, 0, 20, 10), h.Box("s"));
        inc.AssertMatches(On(Tree(40), css));
        // 放不下时换行：行内块到第二行（6 高，下沿在基线 18 上，行高仍是 10），bb 到第三行
        width.Value = 175;
        h.Frame();
        Assert.Equal(new Rect(0, 12, 175, 6), h.Box("ib"));
        Assert.Equal(new Rect(0, 20, 20, 10), h.Box("s"));
        inc.AssertMatches(On(Tree(175), css));
    }

    [Fact]
    public void Content_change_inside_an_atomic_box_reflows_the_outer_paragraph()
    {
        var text = new State<string>("x");
        Node Tree(string t) => new Div { Id = "c", Children = ["aa ", Ib("ib", "background-color: #eeeeee", new Span(t) { Id = "inner" }), " ", new Span("bb") { Id = "s" }] };
        var h = On(new Lambda { Render = () => Tree(text.Value) });
        using var inc = new Incremental(h);
        Assert.Equal(new Rect(50, 0, 20, 10), h.Box("s"));
        text.Value = "xyz";
        h.Frame();
        // 只重建了行内块自己的段落：外层段落只更新占位尺寸
        Assert.Equal(1, h.Pipeline.LastTimings.ParagraphsBuilt);
        Assert.Equal(new Rect(70, 0, 20, 10), h.Box("s"));
        inc.AssertMatches(On(Tree("xyz")));
        // 行内块变成两行：收缩适应宽度 = max(min-content 300, 可用宽度 200)，它单独成为一行（末基线在第二行），bb 换到第三行
        text.Value = "xyz " + new string('w', 30);
        h.Frame();
        Assert.Equal(new Rect(0, 0, 200, 40), Anon(h, "c").BoundingRect);
        Assert.Equal(new Rect(0, 10, 300, 20), h.Box("ib"));
        inc.AssertMatches(On(Tree("xyz " + new string('w', 30))));
    }

    [Fact]
    public void Vertical_align_change_rebuilds_the_placeholder_style()
    {
        var align = new State<string>("baseline");
        Node Tree(string a) => new Div { Id = "c", Children = ["ab ", Ib("ib", "width: 6px; height: 4px; background-color: #3366ff; vertical-align: " + a), " cd"] };
        var h = On(new Lambda { Render = () => Tree(align.Value) });
        using var inc = new Incremental(h);
        Assert.Equal(4, h.Box("ib").Y);
        foreach (var a in new[] { "top", "middle", "sub", "text-bottom", "baseline" })
        {
            align.Value = a;
            h.Frame();
            var fresh = On(Tree(a));
            Assert.Equal(fresh.Box("ib"), h.Box("ib"));
            inc.AssertMatches(fresh);
        }
    }

    [Fact]
    public void Role_changes_restructure_the_flow()
    {
        var display = new State<string>("inline-block");
        Node Tree(string d) => new Div
        {
            Id = "c",
            Children = ["aa ", new Span { Id = "x", Style = "width: 20px; height: 6px; background-color: #3366ff; display: " + d, Children = ["q"] }, " bb"],
        };
        var h = On(new Lambda { Render = () => Tree(display.Value) });
        using var inc = new Incremental(h);
        Assert.Equal(2, FlowOf(h, "c").Boxes.Count);
        foreach (var d in new[] { "block", "inline", "inline-flex", "none", "inline-block", "inline-grid", "block", "inline-block" })
        {
            display.Value = d;
            h.Frame();
            var fresh = On(Tree(d));
            Assert.Equal(fresh.Box("x"), h.Box("x"));
            Assert.Equal(FlowOf(fresh, "c").Boxes.Count, FlowOf(h, "c").Boxes.Count);
            Assert.Equal(ParagraphOf(fresh, "c").Layout.Text, ParagraphOf(h, "c").Layout.Text);
            inc.AssertMatches(fresh);
        }
        Assert.False(h.Root.NeedsFrame);
    }

    [Fact]
    public void Atomic_boxes_inside_inline_elements_move_with_reflow_and_damage_is_complete()
    {
        var text = new State<string>("a");
        Node Tree(string t) => new Div
        {
            Id = "c",
            Style = "width: 80px",
            Children = [t, " ", new Tag("b", "b ", Ib("ib", "width: 12px; height: 12px; background-color: #3366ff")) { Id = "b" }, " tail"],
        };
        var h = On(new Lambda { Render = () => Tree(text.Value) });
        using var inc = new Incremental(h);
        foreach (var t in new[] { "aaaa", "aaaaaa", "a", "" })
        {
            text.Value = t;
            h.Frame();
            var fresh = On(Tree(t));
            Assert.Equal(fresh.Box("ib"), h.Box("ib"));
            Assert.Equal(fresh.Box("b"), h.Box("b"));
            inc.AssertMatches(fresh);
        }
    }

    [Fact]
    public void Hit_testing_prefers_the_atomic_box_over_the_enclosing_inline_element()
    {
        var h = On(new Div { Id = "c", Children = ["aa ", new Tag("a", "x ", Ib("ib", "width: 10px; height: 10px")) { Id = "a" }, " bb"] });
        var ib = h.Box("ib");
        Assert.Same(h.El("ib"), h.Pipeline.HitTest(new Point(ib.X + 5, ib.Y + 5)));
        Assert.Same(h.El("a"), h.Pipeline.HitTest(new Point(35, 5)));
        Assert.Same(h.El("c"), h.Pipeline.HitTest(new Point(5, 5)));
    }

    // ------------------------------------------------------------ 随机差分中发现的问题（与开关无关）

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Padding_change_on_a_fixed_size_leaf_updates_its_content_box(bool inline)
    {
        // border-box 尺寸固定的绝对定位 svg：内边距变化时边框盒不变、内容盒变了（布局的 GeometryDirty 须覆盖内容盒的内缩）
        var on = new State<bool>(false);
        const string css = Base + " .pa { position: absolute; left: 3px; top: 3px; width: 9px; height: 9px } .p { padding: 2px; background-color: #99cc99 }";
        var h = new PipelineHarness(new Lambda { Render = () => new Div { Children = ["ab", new AwAUI.UI.Svg(SvgDoc) { Id = "s", Class = on.Value ? "pa p" : "pa" }] } }, css, 60, 40, inlineFormatting: inline);
        using var inc = new Incremental(h);
        on.Value = true;
        h.Frame();
        inc.AssertMatches(new PipelineHarness(new Div { Children = ["ab", new AwAUI.UI.Svg(SvgDoc) { Id = "s", Class = "pa p" }] }, css, 60, 40, inlineFormatting: inline));
    }

    [Fact]
    public void Children_are_restyled_when_the_parent_starts_blockifying_them()
    {
        // 父元素变成 flex 容器：子元素的计算 display 被块级化（inline → block），要随之重算样式
        var flex = new State<bool>(false);
        Node Tree(bool f) => new Div { Id = "p", Style = f ? "display: flex" : "", Children = [new Span("ab") { Id = "s" }, new Span("cd")] };
        var h = On(new Lambda { Render = () => Tree(flex.Value) });
        Assert.Equal(AwAUI.Css.Values.CssDisplay.Inline, h.El("s").Render!.Style!.Display);
        flex.Value = true;
        h.Frame();
        Assert.Equal(AwAUI.Css.Values.CssDisplay.Block, h.El("s").Render!.Style!.Display);
        Assert.NotNull(h.El("s").Render!.Flow);
        AssertSamePixels(h, On(Tree(true)));
    }
}
