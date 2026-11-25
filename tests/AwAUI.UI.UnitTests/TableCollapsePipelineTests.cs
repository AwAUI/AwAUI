using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 表格第 1 期的 UI 接入（RenderPipeline.TableCollapse.cs、BoxPainter.Tables.cs，design/27 §5.2 第 4、5 项）：折叠边框的几何与按格线绘制
/// （冲突解决的颜色、交点、样式映射、圆角不适用）、empty-cells、visibility: collapse、增量绘制与整帧重绘一致、匿名对象的空白切换、
/// HTML 的 width / height 表现提示、隐式 tbody 的 vertical-align，以及开关关闭时不变。
/// TestTextEngine：每字符 1em 的实心方块；字号与行高都是 10px（取样点避开文字）。
/// </summary>
public class TableCollapsePipelineTests
{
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

    static Tag T(string tag, string? id, params Node[] children) => new(tag, id, children);

    static Tag Td(string? id, params Node[] children) => new("td", id, children);

    static Tag Tr(params Node[] children) => new("tr", null, children);

    static Tag TrId(string id, params Node[] children) => new("tr", id, children);

    static Tag With(Tag t, string attr, string value)
    {
        t.Attributes[attr] = value;
        return t;
    }

    static Tag Cls(Tag t, string cls)
    {
        t.Class = cls;
        return t;
    }

    static Tag Styled(Tag t, string style)
    {
        t.Style = style;
        return t;
    }

    const string Base = "root { font-size: 10px; line-height: 10px }";
    const string Collapse = Base + " table { border-collapse: collapse } td, th { padding: 0 }";

    static PipelineHarness Tables(Node node, string css, float width = 200, float height = 120, float scale = 1)
    {
        var h = new PipelineHarness(node, css, width, height, scale, deferMount: true);
        h.Pipeline.TableLayoutEnabled = true;
        h.MountNow();
        h.Frame();
        return h;
    }

    static Rect R(float x, float y, float w, float h) => new(x, y, w, h);

    static Color C(string hex) => Color.Parse(hex);

    static readonly Color White = C("#ffffff");

    /// <summary>2×2 的表格：a "aa"、b "b"、c "c"、d "d"。</summary>
    static Node Grid2() => T("table", "t",
        TrId("r0", Td("a", "aa"), Td("b", "b")),
        TrId("r1", Td("c", "c"), Td("d", "d")));

    // ------------------------------------------------------------ 几何

    [Fact]
    public void Collapsed_borders_split_grid_lines_between_cells_and_table()
    {
        // 表格 4px、单元格 2px：外侧格线 4（表格胜）、内部格线 2
        var h = Tables(Grid2(), Collapse + " table { border: 4px solid #000000; padding: 7px; border-spacing: 5px } td { border: 2px solid #ff0000 }");
        Assert.Equal(R(0, 0, 40, 30), h.Box("t"));
        Assert.Equal(R(2, 2, 23, 13), h.Box("a"));
        Assert.Equal(R(25, 2, 13, 13), h.Box("b"));
        Assert.Equal(R(2, 15, 23, 13), h.Box("c"));
        Assert.Equal(R(25, 15, 13, 13), h.Box("d"));
        var a = RenderBox.Get(h.El("a"));
        // 内容盒在一半格线之内
        Assert.Equal(4, a.ContentX);
        Assert.Equal(4, a.ContentY);
        Assert.Equal(20, a.ContentWidth);
        var table = RenderBox.Get(h.El("t")).Layout!;
        Assert.True(table.Style.BorderCollapse);
        Assert.Equal(new BoxEdges(2, 2, 2, 2), table.Border);
        Assert.NotNull(table.CollapsedBorders);
    }

    // ------------------------------------------------------------ 绘制

    [Fact]
    public void Grid_lines_paint_with_the_winning_colors_and_joints()
    {
        var h = Tables(Grid2(), Collapse + " table { border: 4px solid #000000 } td { border: 2px solid #ff0000 }");
        using var bmp = h.Render();
        var red = C("#ff0000");
        var black = C("#000000");
        // 外侧格线（表格胜）
        ColorAssert.Near(black, bmp.GetPixel(1, 10));
        ColorAssert.Near(black, bmp.GetPixel(38, 10));
        ColorAssert.Near(black, bmp.GetPixel(10, 1));
        ColorAssert.Near(black, bmp.GetPixel(10, 28));
        // 内部竖线 x ∈ [24, 26)、内部横线 y ∈ [14, 16)
        ColorAssert.Near(red, bmp.GetPixel(24, 8));
        ColorAssert.Near(red, bmp.GetPixel(25, 8));
        ColorAssert.Near(red, bmp.GetPixel(30, 14));
        ColorAssert.Near(red, bmp.GetPixel(30, 15));
        ColorAssert.Near(red, bmp.GetPixel(25, 15));
        // 交点：上边的 4px 横线胜，竖线停在它的下沿（y = 4）
        ColorAssert.Near(black, bmp.GetPixel(24, 3));
        ColorAssert.Near(red, bmp.GetPixel(24, 4));
    }

    [Fact]
    public void Hidden_wider_style_origin_and_position_rules_show_in_pixels()
    {
        const string css = Collapse + " td { width: 20px; height: 20px }";
        // hidden：a 的右边 hidden，b 的左边 6px 也被压制（单元格紧贴）
        var hidden = Tables(T("table", null, Tr(Styled(Td("a"), "border-right: hidden"), Styled(Td("b"), "border-left: 6px solid #ff0000"))), css);
        Assert.Equal(20, hidden.Box("b").X);
        using (var bmp = hidden.Render()) ColorAssert.Near(White, bmp.GetPixel(20, 10));

        // 更宽者胜
        var wider = Tables(T("table", "t", Tr(Styled(Td("a"), "border-right: 2px solid #0000ff"), Styled(Td("b"), "border-left: 4px dotted #00ff00"))), css);
        Assert.Equal(TableBorderStyle.Dotted, RenderBox.Get(wider.El("t")).Layout!.CollapsedBorders!.Vertical(1, 0).Style);
        Assert.Equal(20, wider.Box("b").X);
        Assert.Equal(2, RenderBox.Get(wider.El("a")).Layout!.Border.Right);

        // 同宽：double 胜 solid；3px 的 double 中间一像素是空隙
        var style = Tables(T("table", null, Tr(Styled(Td("a"), "border-right: 3px solid #0000ff"), Styled(Td("b"), "border-left: 3px double #ff0000"))), css);
        using (var bmp = style.Render())
        {
            float x0 = style.Box("b").X - 2; // 线中心 x = b 的左边，前半 2px
            ColorAssert.Near(C("#ff0000"), bmp.GetPixel((int)x0, 10));
            ColorAssert.Near(White, bmp.GetPixel((int)x0 + 1, 10));
            ColorAssert.Near(C("#ff0000"), bmp.GetPixel((int)x0 + 2, 10));
        }

        // 同宽同样式：行胜表格
        var origin = Tables(T("table", null, Styled(Tr(Td("a")), "border-top: 2px solid #00ff00")),
            css + " table { border-top: 2px solid #0000ff }");
        using (var bmp = origin.Render()) ColorAssert.Near(C("#00ff00"), bmp.GetPixel(10, 0));

        // 完全相同：靠左者胜
        var position = Tables(T("table", null, Tr(Styled(Td("a"), "border-right: 2px solid #0000ff"), Styled(Td("b"), "border-left: 2px solid #ff0000"))), css);
        using (var bmp = position.Render())
        {
            int x = (int)position.Box("b").X;
            ColorAssert.Near(C("#0000ff"), bmp.GetPixel(x - 1, 10));
            ColorAssert.Near(C("#0000ff"), bmp.GetPixel(x, 10));
        }
    }

    [Fact]
    public void Rtl_tables_paint_the_mirror_image()
    {
        // 宽度两两不同（偶数宽度：线的两半相等），冲突与交点都不靠位置决胜，所以 rtl 的像素是 ltr 的镜像
        const string css = Collapse + " table { border: 8px solid #000000 } td { width: 30px; height: 20px }"
            + " #p { border: 2px solid #ff0000 } #q { border: 4px solid #00a000 } #r { border: 6px solid #0000ff }";
        Node Table(string dir) => With(T("table", "t", Tr(Td("p"), Td("q"), Td("r"))), "dir", dir);
        var ltr = Tables(Table("ltr"), css);
        var rtl = Tables(Table("rtl"), css + " table { direction: rtl }");
        var a = ltr.Box("t");
        var b = rtl.Box("t");
        Assert.Equal(a.Size, b.Size);
        Assert.True(rtl.Box("p").X > rtl.Box("r").X);
        using var x = ltr.Render();
        using var y = rtl.Render();
        for (int py = 0; py < (int)a.Height; py++)
        for (int px = 0; px < (int)a.Width; px++)
        {
            var c1 = x.GetPixel((int)a.X + px, (int)a.Y + py);
            var c2 = y.GetPixel((int)b.X + (int)a.Width - 1 - px, (int)b.Y + py);
            Assert.True(c1 == c2, $"({px}, {py}): ltr {c1}, rtl {c2}");
        }
    }

    [Theory]
    [InlineData("inset", "ridge")]
    [InlineData("outset", "groove")]
    public void Inset_and_outset_collapse_to_ridge_and_groove(string style, string equivalent)
    {
        string Css(string s) => Collapse + $" td {{ width: 30px; height: 20px; border: 4px {s} #3080c0 }}";
        var a = Tables(Grid2(), Css(style));
        var b = Tables(Grid2(), Css(equivalent));
        using var x = a.Render();
        using var y = b.Render();
        Assert.True(x.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(y.ToRgbaUnpremultiplied()));
        // 分离模型中 inset 与 ridge 不同
        var c = Tables(Grid2(), Css(style) + " table { border-collapse: separate }");
        var d = Tables(Grid2(), Css(equivalent) + " table { border-collapse: separate }");
        using var z = c.Render();
        using var w = d.Render();
        Assert.False(z.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(w.ToRgbaUnpremultiplied()));
    }

    [Fact]
    public void Border_radius_does_not_apply_in_the_collapsing_model()
    {
        const string css = Base + " table { background-color: #0000ff; border-radius: 10px } td { width: 30px; height: 30px; padding: 0 }";
        var collapse = Tables(T("table", null, Tr(Td("a"))), css + " table { border-collapse: collapse }");
        using (var bmp = collapse.Render()) ColorAssert.Near(C("#0000ff"), bmp.GetPixel(0, 0));
        var separate = Tables(T("table", null, Tr(Td("a"))), css);
        using (var bmp = separate.Render()) ColorAssert.Near(White, bmp.GetPixel(0, 0));
        // 单元格的圆角同样不适用
        var cell = Tables(T("table", null, Tr(Styled(Td("a"), "background-color: #ff0000; border-radius: 10px"))), Collapse + " td { width: 30px; height: 30px }");
        using (var bmp = cell.Render()) ColorAssert.Near(C("#ff0000"), bmp.GetPixel(0, 0));
    }

    [Fact]
    public void Rows_and_columns_have_no_borders_in_the_separated_model()
    {
        var h = Tables(T("table", null, Styled(Tr(Td("a")), "border: 4px solid #ff0000")),
            Base + " table { border-spacing: 0 } td { width: 20px; height: 20px; padding: 0 }");
        using var bmp = h.Render();
        ColorAssert.Near(White, bmp.GetPixel(1, 1));
        // 折叠模型中行的边框参与冲突解决
        var c = Tables(T("table", null, Styled(Tr(Td("a")), "border: 4px solid #ff0000")), Collapse + " td { width: 20px; height: 20px }");
        using var bmp2 = c.Render();
        ColorAssert.Near(C("#ff0000"), bmp2.GetPixel(1, 1));
    }

    [Fact]
    public void Empty_cells_hide_skips_background_and_border_only_in_the_separated_model()
    {
        const string css = Base + " table { border-spacing: 4px } td { width: 20px; height: 20px; padding: 0; background-color: #ff0000; border: 2px solid #0000ff; empty-cells: hide }";
        var h = Tables(T("table", null, Tr(Td("e", " "), Td("f", "x"), Td("g", Styled(T("div", null), "position: absolute")))), css);
        using (var bmp = h.Render())
        {
            var e = h.Box("e");
            var g = h.Box("g");
            ColorAssert.Near(White, bmp.GetPixel((int)e.X + 1, (int)e.Y + 1));
            ColorAssert.Near(White, bmp.GetPixel((int)e.X + 10, (int)e.Bottom - 3));
            // 只含绝对定位元素的单元格也是空的
            ColorAssert.Near(White, bmp.GetPixel((int)g.X + 10, (int)g.Bottom - 3));
            var f = h.Box("f");
            ColorAssert.Near(C("#0000ff"), bmp.GetPixel((int)f.X + 1, (int)f.Y + 1));
            ColorAssert.Near(C("#ff0000"), bmp.GetPixel((int)f.X + 10, (int)f.Bottom - 3));
        }
        // 折叠模型中不生效
        var c = Tables(T("table", null, Tr(Td("e", " "), Td("f", "x"))), css + " table { border-collapse: collapse }");
        using (var bmp = c.Render())
        {
            var e = c.Box("e");
            ColorAssert.Near(C("#ff0000"), bmp.GetPixel((int)e.X + 10, (int)e.Bottom - 3));
        }
    }

    [Fact]
    public void Visibility_collapse_removes_rows_and_columns()
    {
        const string css = Base + " table { border-spacing: 0 } td { padding: 0; background-color: #ff0000 }";
        var h = Tables(T("table", "t",
            T("colgroup", null, T("col", null), Styled(T("col", "c1"), "visibility: collapse")),
            TrId("r0", Td("a", "aa"), Td("b", "bbb")),
            Styled(TrId("r1", Td("c", "c"), Td("d", "d")), "visibility: collapse"),
            TrId("r2", Td("e", "e"), Td("f", "f"))), css);
        // 列 1 与行 1 折叠：表格 20 × 20
        Assert.Equal(R(0, 0, 20, 20), h.Box("t"));
        Assert.Equal(R(0, 10, 20, 0), h.Box("r1"));
        Assert.Equal(R(0, 10, 20, 10), h.Box("e"));
        Assert.Equal(0, h.Box("b").Width);
        using var bmp = h.Render();
        ColorAssert.Near(White, bmp.GetPixel(25, 5));

        // 切换：恢复后与从未折叠的表格相同
        h.El("r1").SetStyleOverride("visibility", "visible");
        h.El("c1").SetStyleOverride("visibility", "visible");
        h.Frame();
        Assert.Equal(R(0, 0, 50, 30), h.Box("t"));
        Assert.Equal(R(0, 10, 50, 10), h.Box("r1"));
    }

    [Fact]
    public void Anonymous_tables_inherit_the_collapsing_model_and_paint_their_lines()
    {
        var h = Tables(Styled(T("div", "host",
            Styled(T("div", "x", "x"), "display: table-cell; border: 2px solid #ff0000; width: 20px; height: 20px"),
            Styled(T("div", "y", "y"), "display: table-cell; border: 2px solid #ff0000; width: 20px; height: 20px")), "border-collapse: collapse"), Base);
        // 单元格之间一条 2px 的线
        Assert.Equal(R(1, 1, 20, 20), h.Box("x"));
        Assert.Equal(R(21, 1, 20, 20), h.Box("y"));
        using var bmp = h.Render();
        ColorAssert.Near(C("#ff0000"), bmp.GetPixel(20, 15));
        ColorAssert.Near(C("#ff0000"), bmp.GetPixel(21, 15));
        ColorAssert.Near(C("#ff0000"), bmp.GetPixel(0, 15));
    }

    // ------------------------------------------------------------ 黄金图

    const string GoldenCss = """
        root { font-size: 10px; line-height: 10px; background-color: #ffffff; padding: 8px; color: #1f2937 }
        .row { display: flex; gap: 12px; align-items: flex-start }
        table { border-collapse: collapse; border: 3px solid #1e3a8a; background-color: #eef2ff }
        td, th { width: 26px; height: 18px; padding: 2px; border: 1px solid #94a3b8 }
        th { background-color: #c7d2fe }
        .thick { border: 5px solid #dc2626 }
        .dashed { border: 2px dashed #059669 }
        .dotted { border: 3px dotted #7c3aed }
        .double { border: 5px double #0f172a }
        .hidden { border-right: hidden }
        .hl { background-color: #fde68a }
        .rowb { border-bottom: 4px solid #f59e0b }
        .colb { border-left: 4px solid #0891b2; border-right: 4px solid #0891b2 }
        .styles td { width: 30px; height: 22px; border-width: 6px; border-color: #60a5fa }
        .groove { border-style: groove } .ridge { border-style: ridge } .inset { border-style: inset } .outset { border-style: outset }
        .sep { border-collapse: separate; border-spacing: 3px; empty-cells: hide; border-radius: 6px }
        .sep td { background-color: #bbf7d0; border: 2px solid #16a34a }
        """;

    static Node GoldenScene() => Styled(T("div", null,
        T("table", null,
            T("colgroup", null, T("col", null), Cls(T("col", null), "colb"), T("col", null)),
            T("thead", null, Tr(T("th", null, "a"), T("th", null, "b"), T("th", null, "c"))),
            T("tbody", null,
                Cls(Tr(Td(null, "1"), Cls(Td(null, "2"), "thick"), Td(null, "3")), "rowb"),
                Tr(Cls(With(Td(null, "4"), "rowspan", "2"), "dashed hl"), Cls(Td(null, "5"), "hidden"), Cls(Td(null, "6"), "dotted")),
                Tr(Cls(With(Td(null, "78"), "colspan", "2"), "double")))),
        Cls(T("table", null,
            Tr(Cls(Td(null), "groove"), Cls(Td(null), "ridge")),
            Tr(Cls(Td(null), "inset"), Cls(Td(null), "outset"))), "styles"),
        Cls(T("table", null, Tr(Td(null, "x"), Td(null)), Tr(Td(null), Td(null, "y"))), "sep")), "display: flex; gap: 12px; align-items: flex-start");

    [Theory]
    [InlineData(1f, "ui-table-collapse")]
    [InlineData(2f, "ui-table-collapse@2x")]
    public void Collapsed_borders_golden(float scale, string name)
    {
        var h = Tables(GoldenScene(), GoldenCss, 300, 150, scale);
        using var bmp = h.Render();
        PipelineGoldenTests.AssertMatches(name, bmp);
    }

    // ------------------------------------------------------------ 增量绘制

    /// <summary>把每帧按损伤矩形画到同一张位图上（同宿主的局部重绘），与整帧光栅化比较。</summary>
    sealed class Presenter : IDisposable
    {
        readonly PipelineHarness _h;
        readonly BitmapRenderTarget _target;
        readonly float _scale;
        long _rendered = -1;

        public Presenter(PipelineHarness h)
        {
            _h = h;
            _scale = h.Pipeline.Scale;
            var px = PixelSize.FromSize(h.Pipeline.Viewport, _scale);
            _target = (BitmapRenderTarget)new SoftwareRenderBackend().CreateOffscreenTarget(px, _scale);
            Present();
        }

        public void Present()
        {
            var p = _h.Pipeline;
            PixelRect? damage = null;
            if (_rendered >= 0 && p.FrameVersion == _rendered + 1 && p.LastDamage is { } d)
            {
                int x0 = Math.Max(0, (int)Math.Floor(d.Left * _scale) - 1), y0 = Math.Max(0, (int)Math.Floor(d.Top * _scale) - 1);
                int x1 = (int)Math.Ceiling(d.Right * _scale) + 1, y1 = (int)Math.Ceiling(d.Bottom * _scale) + 1;
                damage = d.Width <= 0 ? new PixelRect(0, 0, 0, 0) : new PixelRect(x0, y0, x1 - x0, y1 - y0);
            }
            if (p.FrameVersion != _rendered && damage is not { IsEmpty: true }) _target.Render(p.Frame, new RenderOptions(Color.White, damage));
            _rendered = p.FrameVersion;
        }

        public void AssertMatches(Bitmap expected, string what)
        {
            var a = _target.Bitmap.ToRgbaUnpremultiplied();
            var b = expected.ToRgbaUnpremultiplied();
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) diff++;
            Assert.True(diff == 0, $"{what}: {diff} bytes differ from the full repaint (damage {_h.Pipeline.LastDamage})");
        }

        public void Dispose() => _target.Dispose();
    }

    const string IncrementalCss = Collapse + " table { border: 3px solid #000000 } td { width: 24px; height: 16px; border: 2px solid #ff0000; background-color: #f0f0f0 }";

    static Node Grid3() => T("table", "t",
        TrId("r0", Td("a", "a"), Td("b", "b"), Td("c", "c")),
        TrId("r1", Td("d", "d"), Td("e"), Td("f", "f")),
        TrId("r2", Td("g", "g"), Td("h", "h"), Td("i", "i")));

    /// <summary>在增量管线上执行一次修改，局部重绘的结果与同一帧的整帧光栅化、以及按最终状态新建的管线逐字节相同。</summary>
    static void CheckIncremental(string css, Action<PipelineHarness> mutate, Action<PipelineHarness> sameOnFresh, float scale, string what)
    {
        var h = Tables(Grid3(), css, 160, 100, scale);
        using var presenter = new Presenter(h);
        mutate(h);
        h.Frame();
        presenter.Present();
        using (var full = h.Render()) presenter.AssertMatches(full, what + " (same frame)");
        var fresh = Tables(Grid3(), css, 160, 100, scale);
        fresh.Pipeline.IncrementalPaint = false;
        sameOnFresh(fresh);
        fresh.Frame();
        using var expected = fresh.Render();
        presenter.AssertMatches(expected, what + " (fresh pipeline)");
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    [InlineData(1.5f)]
    public void Partial_repaints_match_full_repaints(float scale)
    {
        // 只改颜色（绘制变化）：e 的右边胜出（e 在左），线的一半落在 f 上
        void Color(PipelineHarness p) => p.El("e").SetStyleOverride("border-right-color", "#0000ff");
        CheckIncremental(IncrementalCss, Color, Color, scale, "border color");
        // 改样式（同宽）：胜者易主，交点归属变化
        void Style(PipelineHarness p) => p.El("e").SetStyleOverride("border-style", "double");
        CheckIncremental(IncrementalCss + " td { border-width: 3px }", Style, Style, scale, "border style");
        // 改宽度（布局变化）
        void Width(PipelineHarness p) => p.El("e").SetStyleOverride("border-width", "6px");
        CheckIncremental(IncrementalCss, Width, Width, scale, "border width");
        // 行的边框参与冲突（行胜表格）
        void Row(PipelineHarness p) => p.El("r1").SetStyleOverride("border", "4px dashed #00a000");
        CheckIncremental(IncrementalCss, Row, Row, scale, "row border");
        // 折叠 / 恢复一行
        void Hide(PipelineHarness p) => p.El("r1").SetStyleOverride("visibility", "collapse");
        CheckIncremental(IncrementalCss, Hide, Hide, scale, "visibility collapse");
        // 切换到分离模型
        void Separate(PipelineHarness p) => p.El("t").SetStyleOverride("border-collapse", "separate");
        CheckIncremental(IncrementalCss, Separate, Separate, scale, "separate");
        // empty-cells：分离模型中 e 从空变为隐藏、再出现
        void Empty(PipelineHarness p) => p.El("t").SetStyleOverride("empty-cells", "hide");
        CheckIncremental(IncrementalCss + " table { border-collapse: separate }", Empty, Empty, scale, "empty-cells");
    }

    [Fact]
    public void Empty_cell_gaining_content_repaints_its_background()
    {
        // 顶端对齐：文字盒只覆盖单元格上半部分，下半部分的背景只能由单元格自身的损伤带出
        var text = new State<string>(" ");
        Node Build() => T("table", "t", Tr(Td("a", "a"), Td("e", text.Value)));
        const string css = Base + " table { border-spacing: 4px } td { width: 30px; height: 20px; padding: 0; background-color: #ff0000; empty-cells: hide; vertical-align: top }";
        var h = new PipelineHarness(new Lambda { Render = Build }, css, 160, 60, deferMount: true);
        h.Pipeline.TableLayoutEnabled = true;
        h.MountNow();
        h.Frame();
        using var presenter = new Presenter(h);
        var e = h.Box("e");
        using (var bmp = h.Render()) ColorAssert.Near(White, bmp.GetPixel((int)e.X + 15, (int)e.Bottom - 3));
        text.Value = "x";
        h.Frame();
        presenter.Present();
        using (var bmp = h.Render())
        {
            ColorAssert.Near(C("#ff0000"), bmp.GetPixel((int)e.X + 15, (int)e.Bottom - 3));
            presenter.AssertMatches(bmp, "gained content");
        }
        text.Value = "  ";
        h.Frame();
        presenter.Present();
        using (var bmp = h.Render())
        {
            ColorAssert.Near(White, bmp.GetPixel((int)e.X + 15, (int)e.Bottom - 3));
            presenter.AssertMatches(bmp, "whitespace again");
        }
    }

    // ------------------------------------------------------------ 第 0 期遗留

    [Fact]
    public void Text_switching_between_whitespace_and_content_rebuilds_anonymous_cells()
    {
        var text = new State<string>(" ");
        Node Build() => T("table", "t", T("tr", "r", Td("a", "a"), text.Value, Td("b", "b")));
        const string css = Base + " table { border-spacing: 0 } td { padding: 0 }";
        var h = new PipelineHarness(new Lambda { Render = Build }, css, 200, 60, deferMount: true);
        h.Pipeline.TableLayoutEnabled = true;
        h.MountNow();
        h.Frame();
        Assert.Equal(10, h.Box("b").X);
        // 空白变成文字：包进匿名单元格，b 移到第 2 列
        text.Value = "zz";
        h.Frame();
        Assert.Equal(30, h.Box("b").X);
        text.Value = "\n  ";
        h.Frame();
        Assert.Equal(10, h.Box("b").X);
    }

    [Fact]
    public void Html_width_and_height_attributes_are_presentational_hints()
    {
        const string css = Base + " table { border-spacing: 0 } td { padding: 0 }";
        var h = Tables(With(T("table", "t",
            T("colgroup", null, With(T("col", "c0"), "width", "40")),
            Tr(With(Td("a", "a"), "height", "30"), With(Td("b", "b"), "width", "0")),
            With(Tr(Td("c", "c"), Td("d", "d")), "height", "25")), "width", "100"), css);
        Assert.Equal(100, h.Box("t").Width);
        Assert.Equal(30, h.Box("a").Height);
        Assert.Equal(25, h.Box("c").Height);
        // 0 对单元格无效（忽略零）；列宽 40 由 col 给出
        Assert.Equal(40, h.Box("c0").Width);

        // 作者样式优先；百分比
        var h2 = Tables(With(T("table", "t", Tr(Td("a", "a"))), "width", "50%"), css);
        Assert.Equal(100, h2.Box("t").Width);
        var h3 = Tables(With(T("table", "t", Tr(Td("a", "a"))), "width", "50%"), css + " table { width: 60px }");
        Assert.Equal(60, h3.Box("t").Width);

        // 属性变化
        h.El("t").SetAttributeOverride("width", "120");
        h.Frame();
        Assert.Equal(120, h.Box("t").Width);

        // 开关关闭时不是表现提示
        var off = new PipelineHarness(With(T("table", "t", Tr(Td("a", "a"))), "width", "100"), css, 200, 120, inlineFormatting: false, tableLayout: false);
        Assert.Equal(10, off.Box("t").Width);
    }

    [Fact]
    public void Rows_directly_in_a_table_center_their_cells_like_an_implicit_tbody()
    {
        var h = Tables(T("table", null, Tr(Styled(Td("tall"), "height: 40px"), Td("c", T("div", "ci", "x")))),
            Base + " table { border-spacing: 0 } td { padding: 0 }");
        Assert.Equal(15, h.Box("ci").Y);
        // 作者样式仍可覆盖
        var top = Tables(T("table", null, Tr(Styled(Td("tall"), "height: 40px"), Td("c", T("div", "ci", "x")))),
            Base + " table { border-spacing: 0 } td { padding: 0 } tr { vertical-align: top }");
        Assert.Equal(0, top.Box("ci").Y);
    }

    // ------------------------------------------------------------ 开关关闭

    [Fact]
    public void Table_layout_off_ignores_the_collapsing_model()
    {
        var off = new PipelineHarness(Grid2(), Collapse + " table { display: table } tr { display: table-row } td { display: table-cell; border: 2px solid #ff0000 }",
            inlineFormatting: false, tableLayout: false);
        Assert.False(off.Pipeline.TableLayoutEnabled);
        var cell = RenderBox.Get(off.El("a")).Layout!;
        // 单元格保留自己的整条边框；表格没有格线
        Assert.Equal(new BoxEdges(2, 2, 2, 2), cell.Border);
        Assert.Null(RenderBox.Get(off.El("t")).Layout!.CollapsedBorders);
        Assert.False(RenderBox.Get(off.El("t")).Layout!.Style.BorderCollapse);
    }
}
