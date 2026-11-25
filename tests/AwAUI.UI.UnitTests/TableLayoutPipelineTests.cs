using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Layout;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 表格布局的 UI 接入（RenderPipeline.Tables.cs，design/27 §5 第 0 期）：开关、HTML 表格标签的默认样式、匿名表格对象、
/// colspan / rowspan 属性、包装盒（外边距、标题）、单元格纵向对齐的几何与像素，以及开关关闭时行为不变。
/// TestTextEngine：每字符 1em；这里字号与行高都是 10px。
/// </summary>
public class TableLayoutPipelineTests
{
    /// <summary>任意标签的元素（table / tr / td ...），可带属性与内联样式。</summary>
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

    static Tag With(Tag t, string attr, string value)
    {
        t.Attributes[attr] = value;
        return t;
    }

    static Tag Styled(Tag t, string style)
    {
        t.Style = style;
        return t;
    }

    const string Base = "root { font-size: 10px; line-height: 10px }";
    const string Compact = Base + " table { border-spacing: 0 } td, th, caption { padding: 0 }";

    static PipelineHarness Tables(Node node, string css = Base, float width = 400, float height = 300)
    {
        var h = new PipelineHarness(node, css, width, height, deferMount: true);
        h.Pipeline.TableLayoutEnabled = true;
        h.MountNow();
        h.Frame();
        return h;
    }

    static Rect R(float x, float y, float w, float h) => new(x, y, w, h);

    static Color C(string hex) => Color.Parse(hex);

    [Fact]
    public void Markup_table_aligns_columns_across_rows_with_html_defaults()
    {
        // 默认样式：border-spacing 2px、单元格内边距 1px（box-sizing: border-box）
        var h = Tables(T("table", "t",
            Tr(Td("a", "aaaa"), Td("b", "b")),
            Tr(Td("c", "c"), Td("d", "dddddd"))));
        Assert.Equal(R(0, 0, 110, 30), h.Box("t"));
        Assert.Equal(R(2, 2, 42, 12), h.Box("a"));
        Assert.Equal(R(46, 2, 62, 12), h.Box("b"));
        Assert.Equal(R(2, 16, 42, 12), h.Box("c"));
        Assert.Equal(R(46, 16, 62, 12), h.Box("d"));
    }

    [Fact]
    public void Table_internal_boxes_in_a_block_get_an_anonymous_table()
    {
        var h = Tables(new Div
        {
            Id = "host",
            Children =
            [
                Styled(T("div", "c1", "x"), "display: table-cell"),
                Styled(T("div", "c2", "yy"), "display: table-cell"),
                T("div", "after", "z"),
            ],
        });
        Assert.Equal(R(0, 0, 10, 10), h.Box("c1"));
        Assert.Equal(R(10, 0, 20, 10), h.Box("c2"));
        Assert.Equal(R(0, 10, 400, 10), h.Box("after"));
        // 布局树：host 的第一个子节点是匿名包装盒 → 匿名表格 → 匿名行 → 单元格
        var hostNode = RenderBox.Get(h.El("host")).Layout!;
        var wrapper = hostNode.GetChild(0);
        Assert.IsNotType<RenderBox>(wrapper.Owner);
        Assert.Equal(Display.TableWrapper, wrapper.Style.Display);
        Assert.Equal(Display.Table, wrapper.GetChild(0).Style.Display);
        Assert.Equal(Display.TableRow, wrapper.GetChild(0).GetChild(0).Style.Display);
        Assert.Same(RenderBox.Get(h.El("c1")).Layout, wrapper.GetChild(0).GetChild(0).GetChild(0));
    }

    [Fact]
    public void Whitespace_in_rows_is_dropped_and_loose_content_gets_an_anonymous_cell()
    {
        var h = Tables(T("table", "t",
            T("tr", "r", " ", Td("a", "a"), "\n  ", Td("b", "b"), " ")), Compact);
        Assert.Equal(R(0, 0, 20, 10), h.Box("t"));
        Assert.Equal(R(10, 0, 10, 10), h.Box("b"));

        var h2 = Tables(T("table", "t", Tr(Td("a", "a"), "zz")), Compact);
        // 行中的裸文本包进匿名单元格：第二列 20 宽
        Assert.Equal(R(0, 0, 30, 10), h2.Box("t"));
    }

    [Fact]
    public void Cells_directly_in_a_table_get_an_anonymous_row()
    {
        var h = Tables(T("table", "t", Td("a", "aa"), Td("b", "b")), Compact);
        Assert.Equal(R(0, 0, 20, 10), h.Box("a"));
        Assert.Equal(R(20, 0, 10, 10), h.Box("b"));
    }

    [Fact]
    public void Colspan_and_rowspan_attributes_shape_the_grid_and_react_to_changes()
    {
        var a = With(Td("a", "aaaaaaaa"), "colspan", "2");
        var r = With(Td("r", "r"), "rowspan", "2");
        var h = Tables(T("table", "t",
            Tr(a, r),
            Tr(Td("b", "b"), Td("c", "ccc"))), Compact);
        // 跨列单元格 80 超出 10 + 30：按 max 比例 1:3 分成 +10、+30
        Assert.Equal(R(0, 0, 80, 10), h.Box("a"));
        Assert.Equal(R(0, 10, 20, 10), h.Box("b"));
        Assert.Equal(R(20, 10, 60, 10), h.Box("c"));
        Assert.Equal(R(80, 0, 10, 20), h.Box("r"));

        // 属性变化：重新映射布局样式。a 只占第 0 列，r 占第 1 列的两行，第二行的 c 跳到第 2 列
        h.El("a").SetAttributeOverride("colspan", "1");
        h.Frame();
        Assert.Equal(R(0, 0, 80, 10), h.Box("a"));
        Assert.Equal(R(80, 0, 10, 20), h.Box("r"));
        Assert.Equal(R(0, 10, 80, 10), h.Box("b"));
        Assert.Equal(R(90, 10, 30, 10), h.Box("c"));
    }

    [Fact]
    public void Span_attributes_follow_html_parsing_and_limits()
    {
        Assert.Equal(1000, RenderPipeline.ParseSpan("5000", 1, LayoutEngine.MaxTableColumnSpan, zeroAllowed: false));
        Assert.Equal(1, RenderPipeline.ParseSpan("0", 1, LayoutEngine.MaxTableColumnSpan, zeroAllowed: false));
        Assert.Equal(1, RenderPipeline.ParseSpan("abc", 1, LayoutEngine.MaxTableColumnSpan, zeroAllowed: false));
        Assert.Equal(3, RenderPipeline.ParseSpan("  3px", 1, LayoutEngine.MaxTableColumnSpan, zeroAllowed: false));
        Assert.Equal(0, RenderPipeline.ParseSpan("0", 1, LayoutEngine.MaxTableRowSpan, zeroAllowed: true));
        Assert.Equal(65534, RenderPipeline.ParseSpan("99999999999", 1, LayoutEngine.MaxTableRowSpan, zeroAllowed: true));
        Assert.Equal(1, RenderPipeline.ParseSpan("-2", 1, LayoutEngine.MaxTableRowSpan, zeroAllowed: true));

        var h = Tables(T("table", "t",
            Tr(With(With(Td("a", "a"), "colspan", "5000"), "rowspan", "70000"), With(T("td", "z", "z"), "rowspan", "0")),
            Tr(Td("b", "b"))), Compact);
        var style = RenderBox.Get(h.El("a")).Layout!.Style;
        Assert.Equal(1000, style.ColumnSpan);
        Assert.Equal(65534, style.RowSpan);
        Assert.Equal(0, RenderBox.Get(h.El("z")).Layout!.Style.RowSpan);
        // rowspan 截断到行组末尾：a 与 z 都覆盖两行（第二行的 b 被挤到它们右边的第 1002 列）
        Assert.True(h.Box("a").Height == h.Box("z").Height, $"a {h.Box("a")}, z {h.Box("z")}, b {h.Box("b")}, t {h.Box("t")}");
        Assert.Equal(h.Box("b").Bottom, h.Box("a").Bottom);
    }

    [Fact]
    public void Vertical_align_positions_cell_content_geometry_and_pixels()
    {
        const string css = Compact + " #mi, #bi, #ti { width: 10px; height: 10px; background-color: #ff0000 } #tall { height: 40px; width: 10px }";
        var h = Tables(T("table", "t", Tr(
            Td("tall"),
            Styled(Td("m", T("div", "mi")), "vertical-align: middle"),
            Styled(Td("bt", T("div", "bi")), "vertical-align: bottom"),
            Styled(Td("tp", T("div", "ti")), "vertical-align: top"))), css);
        Assert.Equal(R(10, 0, 10, 40), h.Box("m"));
        Assert.Equal(R(10, 15, 10, 10), h.Box("mi"));
        Assert.Equal(R(20, 30, 10, 10), h.Box("bi"));
        Assert.Equal(R(30, 0, 10, 10), h.Box("ti"));

        using var bmp = h.Render();
        ColorAssert.Near(C("#ff0000"), bmp.GetPixel(15, 20));
        ColorAssert.Near(C("#ffffff"), bmp.GetPixel(15, 5));
        ColorAssert.Near(C("#ff0000"), bmp.GetPixel(25, 35));
        ColorAssert.Near(C("#ffffff"), bmp.GetPixel(25, 20));
        ColorAssert.Near(C("#ff0000"), bmp.GetPixel(35, 5));
    }

    [Fact]
    public void Html_default_vertical_align_middle_comes_from_tbody()
    {
        var h = Tables(T("table", null, T("tbody", null, Tr(
            Styled(Td("tall"), "height: 40px"),
            Td("c", T("div", "ci", "x"))))), Compact);
        Assert.Equal(15, h.Box("ci").Y);
    }

    [Fact]
    public void Captions_sit_outside_the_table_box_and_margins_belong_to_the_wrapper()
    {
        const string css = Compact + " table { margin: 5px }";
        var h = Tables(T("table", "t", T("caption", "cap", "cap"), Tr(Td("a", "aaaaa"))), css);
        Assert.Equal(R(5, 5, 50, 10), h.Box("cap"));
        Assert.Equal(R(5, 15, 50, 10), h.Box("t"));
        Assert.Equal(R(5, 15, 50, 10), h.Box("a"));

        var h2 = Tables(T("table", "t", T("caption", "cap", "cap"), Tr(Td("a", "aaaaa"))), css + " caption { caption-side: bottom }");
        Assert.Equal(R(5, 5, 50, 10), h2.Box("t"));
        Assert.Equal(R(5, 15, 50, 10), h2.Box("cap"));
    }

    [Fact]
    public void Auto_margins_center_a_fixed_width_table()
    {
        var h = Tables(T("table", "t", Tr(Td("a", "a"))), Compact + " table { width: 100px; margin: 0 auto }");
        Assert.Equal(R(150, 0, 100, 10), h.Box("t"));
        Assert.Equal(R(150, 0, 100, 10), h.Box("a"));
    }

    [Fact]
    public void Table_in_a_flex_row_uses_its_max_content_width()
    {
        var h = Tables(Styled(T("div", "row",
            T("table", "t", Tr(Td("a", "aaa"))),
            Styled(T("div", "f"), "flex: 1")), "display: flex"), Compact);
        Assert.Equal(R(0, 0, 30, 10), h.Box("t"));
        Assert.Equal(R(30, 0, 370, 10), h.Box("f"));
    }

    [Fact]
    public void Header_and_footer_groups_are_ordered_first_and_last()
    {
        var h = Tables(T("table", null,
            T("tfoot", "foot", Tr(Td("f", "f"))),
            T("tbody", "body", Tr(Td("b", "b"))),
            T("thead", "head", Tr(Td("hd", "h")))), Compact);
        Assert.Equal(0, h.Box("hd").Y);
        Assert.Equal(10, h.Box("b").Y);
        Assert.Equal(20, h.Box("f").Y);
        Assert.Equal(R(0, 10, 10, 10), h.Box("body"));
    }

    [Fact]
    public void Column_width_and_background_cover_the_column()
    {
        var h = Tables(T("table", "t",
            T("colgroup", null, Styled(T("col", "c0"), "width: 50px; background-color: #0000ff")),
            Tr(Td("a", "a"), Td("b", "b")),
            Tr(Td("c", "c"), Td("d", "d"))), Compact);
        Assert.Equal(R(0, 0, 50, 20), h.Box("c0"));
        Assert.Equal(R(50, 0, 10, 10), h.Box("b"));
        using var bmp = h.Render();
        // 列背景画在单元格之下（单元格透明；TestTextEngine 的字形是实心方块，取样点避开文字）
        ColorAssert.Near(C("#0000ff"), bmp.GetPixel(45, 15));
        ColorAssert.Near(C("#ffffff"), bmp.GetPixel(45, 25));
    }

    [Fact]
    public void Row_and_cell_backgrounds_paint_in_table_order()
    {
        var h = Tables(T("table", null,
            Styled(Tr(Styled(Td("a"), "width: 20px; height: 10px; background-color: #ff0000"), Styled(Td("b"), "width: 20px")),
                "background-color: #00ff00")), Compact);
        using var bmp = h.Render();
        // 行背景在下，单元格背景在上；透明单元格处露出行背景
        ColorAssert.Near(C("#ff0000"), bmp.GetPixel(5, 5));
        ColorAssert.Near(C("#00ff00"), bmp.GetPixel(30, 5));
        ColorAssert.Near(C("#ffffff"), bmp.GetPixel(45, 5));
    }

    [Fact]
    public void Changing_display_rebuilds_anonymous_objects()
    {
        var h = Tables(new Div
        {
            Id = "host",
            Children =
            [
                Styled(T("div", "c1", "x"), "display: table-cell"),
                Styled(T("div", "c2", "yy"), "display: table-cell"),
            ],
        });
        Assert.Equal(R(10, 0, 20, 10), h.Box("c2"));
        h.El("c2").SetStyleOverride("display", "block");
        h.Frame();
        Assert.Equal(R(0, 0, 10, 10), h.Box("c1"));
        Assert.Equal(R(0, 10, 400, 10), h.Box("c2"));
        h.El("c2").SetStyleOverride("display", null);
        h.Frame();
        Assert.Equal(R(10, 0, 20, 10), h.Box("c2"));
    }

    [Fact]
    public void Table_layout_is_off_by_default_and_keeps_the_previous_approximation()
    {
        Node Markup() => T("table", "t",
            T("tr", "r1", Td("a", "aaaa"), Td("b", "b")),
            T("tr", "r2", Td("c", "c"), Td("d", "dddddd")));
        Assert.Equal(RenderPipeline.NewLayoutFromEnvironment, new PipelineHarness(Markup(), Base).Pipeline.TableLayoutEnabled);
        // 以下显式关闭两个开关（AWAUI_NEW_LAYOUT=1 的测试运行中默认开启；行内格式化开启时 inline 的 table / tr / td 会与文字同行）
        var h = new PipelineHarness(Markup(), Base, inlineFormatting: false, tableLayout: false);
        // 没有表格的默认样式：table / tr / td 是 inline（收缩适应的盒、纵向堆叠）
        Assert.Equal(0, h.Box("a").Y);
        Assert.Equal(0, h.Box("b").X);
        Assert.Equal(10, h.Box("b").Y);

        // CSS 写的 table-row 近似为横向 flex：列不跨行对齐
        const string css = Base + " table { display: table } tr { display: table-row } td { display: table-cell }";
        var off = new PipelineHarness(Markup(), css, inlineFormatting: false, tableLayout: false);
        Assert.Equal(40, off.Box("b").X);
        Assert.Equal(10, off.Box("d").X);
        Assert.Equal(Display.Flex, RenderBox.Get(off.El("r1")).Layout!.Style.Display);
        var on = new PipelineHarness(Markup(), css, inlineFormatting: false, tableLayout: true);
        // 开启：列跨行对齐（另有表格默认样式的间距 2 与内边距 1）
        Assert.Equal(46, on.Box("b").X);
        Assert.Equal(46, on.Box("d").X);

        // 运行中关闭：几何与从未开启的管线相同
        on.Pipeline.TableLayoutEnabled = false;
        on.Frame();
        foreach (var id in new[] { "t", "r1", "r2", "a", "b", "c", "d" })
            Assert.Equal(off.Box(id), on.Box(id));
    }

    [Fact]
    public void Incremental_relayout_matches_a_fresh_pipeline()
    {
        // 包装盒、标题、匿名表格中的元素：修改一个单元格的宽度后，增量几何（只遍历变化的子树）与全新管线的结果相同
        Node Markup(string? width) => new Div
        {
            Id = "host",
            Children =
            [
                T("table", "t", T("caption", "cap", "caption"),
                    Tr(width is null ? Td("a", "a") : Styled(Td("a", "a"), "width: " + width), Td("b", "bb")),
                    Tr(Td("c", "c"), With(Td("d", "d"), "rowspan", "2")),
                    Tr(Td("e", "eee"))),
                Styled(T("div", "x1", "x"), "display: table-cell"),
                Styled(T("div", "x2", "yy"), "display: table-cell"),
                T("div", "after", "z"),
            ],
        };
        var h = Tables(Markup(null));
        h.El("a").SetStyleOverride("width", "50px");
        h.Frame();
        var fresh = Tables(Markup("50px"));
        foreach (var id in new[] { "host", "t", "cap", "a", "b", "c", "d", "e", "x1", "x2", "after" })
            Assert.True(fresh.Box(id) == h.Box(id), $"{id}: fresh {fresh.Box(id)}, incremental {h.Box(id)}");
        Assert.Equal(50, h.Box("a").Width);
        Assert.Equal(h.Box("a").Right + 2, h.Box("b").X);
        Assert.Equal(h.Box("t").Bottom, h.Box("x1").Y);
    }

    [Fact]
    public void Hit_testing_finds_cells_through_anonymous_boxes()
    {
        var h = Tables(new Div
        {
            Id = "host",
            Children =
            [
                Styled(T("div", "c1", "x"), "display: table-cell"),
                Styled(T("div", "c2", "yy"), "display: table-cell; background-color: #eeeeee"),
            ],
        });
        var hit = h.Pipeline.HitTest(new Point(15, 5));
        Assert.NotNull(hit);
        Assert.True(ReferenceEquals(hit, h.El("c2")) || ReferenceEquals(hit!.Parent, h.El("c2")));
    }
}
