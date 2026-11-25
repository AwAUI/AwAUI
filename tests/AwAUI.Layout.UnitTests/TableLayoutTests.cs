using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

/// <summary>
/// 表格布局（LayoutEngine.Table.cs，design/27 §5 第 0 期）：网格、列宽（自动 / 固定、跨列分配、百分比、最小宽度）、行高与跨行、
/// 单元格纵向对齐、border-spacing、标题、表头尾组顺序、固有尺寸。FakeText：每字符 10px，行高 20，基线 16。
/// </summary>
public class TableLayoutTests
{
    static LayoutStyle Tbl(float spacing = 0) =>
        Block with { Display = Display.Table, BorderSpacingX = spacing, BorderSpacingY = spacing };

    static readonly LayoutStyle RowS = Block with { Display = Display.TableRow };
    static readonly LayoutStyle CellS = Block with { Display = Display.TableCell, VerticalAlign = CellVerticalAlign.Top };

    static LayoutNode Row(params LayoutNode[] cells) => N(RowS, cells);

    static LayoutNode Cell(string text, LayoutStyle? style = null) => N(style ?? CellS, Text(text));

    static LayoutNode Group(Display d, params LayoutNode[] rows) => N(Block with { Display = d }, rows);

    /// <summary>以视口宽度布局「根块 → 表格」，返回表格。</summary>
    static LayoutNode Lay(LayoutNode table, float width = 1000)
    {
        Run(N(Block, table), width);
        return table;
    }

    [Fact]
    public void Columns_align_across_rows_and_shrink_to_max_content()
    {
        var a = Cell("aaaa");
        var b = Cell("b");
        var c = Cell("c");
        var d = Cell("dddddd");
        var t = Lay(N(Tbl(), Row(a, b), Row(c, d)));
        // 列宽 = 各列单元格 max 内容宽度的最大值：40、60；表格收缩适应（不撑满 1000）
        Size(t, 100, 40);
        Box(a, 0, 0, 40, 20);
        Box(b, 40, 0, 60, 20);
        Box(c, 0, 0, 40, 20);
        Box(d, 40, 0, 60, 20);
        // 行：覆盖所有列
        Box(t.GetChild(1), 0, 20, 100, 20);
    }

    [Fact]
    public void Table_width_between_min_and_max_interpolates_column_widths()
    {
        // 列 0：min 40 / max 90；列 1：min 20 / max 110。表宽 100：t = (100 - 60) / (200 - 60)
        var a = Cell("aaaa aaaa");
        var b = Cell("bb bb bb bb");
        Lay(N(Tbl() with { Width = 100 }, Row(a, b)));
        float t = 40f / 140f;
        Eq(40 + 50 * t, a.Width);
        Eq(20 + 90 * t, b.Width);
        Eq(a.Width, b.X);
    }

    [Fact]
    public void Table_never_narrower_than_column_minimums()
    {
        var a = Cell("aaaa");
        var b = Cell("bb");
        var t = Lay(N(Tbl() with { Width = 10 }, Row(a, b)));
        Size(t, 60, 20);
        Eq(40, a.Width);
        Eq(20, b.Width);
    }

    [Fact]
    public void Fixed_width_cell_is_a_minimum_and_excess_goes_to_auto_columns()
    {
        var a = Cell("a", CellS with { Width = 100 });
        var b = Cell("bbbbbbbbbb");
        var t = Lay(N(Tbl() with { Width = 300 }, Row(a, b)));
        // max 猜测 = 100 + 100；多出的 100 只分给 auto 列
        Eq(100, a.Width);
        Eq(200, b.Width);
        Size(t, 300, 20);

        // 内容比指定宽度宽：最小宽度取内容
        var c = Cell("cccccccc", CellS with { Width = 30 });
        Lay(N(Tbl(), Row(c)));
        Eq(80, c.Width);
    }

    [Fact]
    public void Percent_columns_resolve_against_the_table_and_auto_columns_take_the_rest()
    {
        var a = Cell("a", CellS with { Width = Dimension.Percent(25) });
        var b = Cell("b");
        Lay(N(Tbl() with { Width = 400 }, Row(a, b)));
        Eq(100, a.Width);
        Eq(300, b.Width);
    }

    [Fact]
    public void Percent_column_widens_a_shrink_to_fit_table()
    {
        // 50% 列的 max 为 100：表格至少 200（max / 50%）
        var a = Cell("aaaaaaaaaa", CellS with { Width = Dimension.Percent(50) });
        var b = Cell("b");
        var t = Lay(N(Tbl(), Row(a, b)));
        Eq(200, t.Width);
        Eq(100, a.Width);
        Eq(100, b.Width);
    }

    [Fact]
    public void Spanning_cell_excess_is_distributed_in_proportion_to_column_max_widths()
    {
        var span = Cell("aaaaaaaaaaaaaaaaaaaa", CellS with { ColumnSpan = 2 }); // 200
        var c0 = Cell("aa");     // 20
        var c1 = Cell("aaaaaa"); // 60
        var t = Lay(N(Tbl(), Row(span), Row(c0, c1)));
        // 超出 200 - 80 = 120，按 20 : 60 分：+30、+90
        Eq(50, c0.Width);
        Eq(150, c1.Width);
        Eq(50, c1.X);
        Eq(200, span.Width);
        Eq(200, t.Width);
    }

    [Fact]
    public void Spanning_cell_width_includes_inner_border_spacing()
    {
        var span = Cell("a", CellS with { ColumnSpan = 2 });
        var c0 = Cell("aa");
        var c1 = Cell("aaa");
        var t = Lay(N(Tbl(10), Row(span), Row(c0, c1)));
        // 列 20、30，间距 10：表格 = 10 + 20 + 10 + 30 + 10
        Eq(80, t.Width);
        Box(c0, 0, 0, 20, 20);
        Box(c1, 30, 0, 30, 20);
        Box(span, 0, 0, 60, 20);
        // 行在间距之内：第二行 y = 10 + 20 + 10
        Box(t.GetChild(1), 10, 40, 60, 20);
        Eq(70, t.Height);
    }

    [Fact]
    public void Border_spacing_horizontal_and_vertical_are_independent()
    {
        var a = Cell("aa");
        var b = Cell("aa");
        var c = Cell("aa");
        var t = Lay(N(Tbl() with { BorderSpacingX = 5, BorderSpacingY = 3 }, Row(a, b), Row(c)));
        Size(t, 55, 49);
        // 单元格相对行；行从第一列的左边缘开始
        Box(t.GetChild(0), 5, 3, 45, 20);
        Eq(0, a.X);
        Eq(25, b.X);
        Eq(26, t.GetChild(1).Y);
    }

    [Fact]
    public void Table_padding_and_border_surround_the_spacing()
    {
        var a = Cell("aa");
        var t = Lay(N(Tbl(2) with { Padding = new(3), Border = new(1f) }, Row(a)));
        Size(t, 1 + 3 + 2 + 20 + 2 + 3 + 1, 1 + 3 + 2 + 20 + 2 + 3 + 1);
        var row = t.GetChild(0);
        Box(row, 6, 6, 20, 20);
    }

    [Fact]
    public void Rowspan_excess_goes_to_the_last_spanned_row()
    {
        var tall = N(CellS with { Height = 100, RowSpan = 2 });
        var r1 = Cell("x");
        var r2 = Cell("y");
        var t = Lay(N(Tbl(), Row(tall, r1), Row(r2)));
        var row1 = t.GetChild(0);
        var row2 = t.GetChild(1);
        Eq(20, row1.Height);
        Eq(80, row2.Height);
        Eq(100, tall.Height);
        // 第二行的单元格放在跨行单元格占用的列之后
        Eq(r1.X, r2.X);
        Eq(100, t.Height);
    }

    [Fact]
    public void Rowspan_zero_extends_to_the_end_of_the_group_and_spans_are_truncated()
    {
        var a = N(CellS with { RowSpan = 0 }, Text("a"));
        var b = N(CellS with { RowSpan = 9 }, Text("b"));
        var c = Cell("c");
        var d = Cell("d");
        var body = Group(Display.TableRowGroup, Row(a, b), Row(c), Row(d));
        var t = Lay(N(Tbl(), body));
        // 两个单元格都跨到行组末尾（b 的 9 被截断为 3）；第一行没有单格单元格，高度为 0，跨行的超出量加到最后一行
        Eq(40, a.Height);
        Eq(40, b.Height);
        Eq(40, t.Height);
        Eq(20, c.X);
        Eq(20, d.X);
        Eq(30, t.Width);
    }

    [Fact]
    public void Row_height_is_a_minimum()
    {
        var a = Cell("a");
        var row = N(RowS with { Height = 50 }, a);
        Lay(N(Tbl(), row));
        Eq(50, row.Height);
        Eq(50, a.Height);
    }

    [Fact]
    public void Vertical_align_offsets_cell_content_within_the_row()
    {
        var tall = N(CellS with { Height = 100 });
        var top = Cell("t", CellS);
        var middle = Cell("m", CellS with { VerticalAlign = CellVerticalAlign.Middle });
        var bottom = Cell("b", CellS with { VerticalAlign = CellVerticalAlign.Bottom });
        Lay(N(Tbl(), Row(tall, top, middle, bottom)));
        Eq(100, top.Height);
        Eq(0, top.GetChild(0).Y);
        Eq(40, middle.GetChild(0).Y);
        Eq(80, bottom.GetChild(0).Y);
    }

    [Fact]
    public void Middle_alignment_uses_content_height_not_the_specified_height()
    {
        var cell = Cell("m", CellS with { Height = 100, VerticalAlign = CellVerticalAlign.Middle });
        Lay(N(Tbl(), Row(cell)));
        Eq(100, cell.Height);
        Eq(40, cell.GetChild(0).Y);
    }

    [Fact]
    public void Baseline_cells_align_their_first_baselines()
    {
        var baseS = CellS with { VerticalAlign = CellVerticalAlign.Baseline };
        var padded = Cell("a", baseS with { Padding = new(10, 0, 0, 0) });
        var plain = Cell("b", baseS);
        var t = Lay(N(Tbl(), Row(padded, plain)));
        // 行基线 = 10 + 16；plain 的内容下移 10
        Eq(10, plain.GetChild(0).Y);
        Eq(30, plain.Height);
        Eq(26, t.Baseline);
    }

    [Fact]
    public void Header_group_first_and_footer_group_last_regardless_of_document_order()
    {
        var f = Cell("f");
        var b = Cell("b");
        var h = Cell("h");
        var foot = Group(Display.TableFooterGroup, Row(f));
        var body = Group(Display.TableRowGroup, Row(b));
        var head = Group(Display.TableHeaderGroup, Row(h));
        Lay(N(Tbl(), foot, body, head));
        Eq(0, head.Y);
        Eq(20, body.Y);
        Eq(40, foot.Y);
        // 行组覆盖它的行；行相对行组
        Box(body.GetChild(0), 0, 0, 10, 20);
    }

    [Fact]
    public void Second_header_group_is_treated_as_a_body()
    {
        var h1 = Group(Display.TableHeaderGroup, Row(Cell("a")));
        var h2 = Group(Display.TableHeaderGroup, Row(Cell("b")));
        var body = Group(Display.TableRowGroup, Row(Cell("c")));
        Lay(N(Tbl(), body, h2, h1));
        // 文档顺序中的第一个表头组（h2）排在最前，其余的按表体处理
        Eq(0, h2.Y);
        Eq(20, body.Y);
        Eq(40, h1.Y);
    }

    [Fact]
    public void Cells_directly_in_the_table_form_an_anonymous_row()
    {
        var a = N(CellS, Text("aa"));
        var b = N(CellS, Text("bbb"));
        var t = Lay(N(Tbl(), a, b));
        Box(a, 0, 0, 20, 20);
        Box(b, 20, 0, 30, 20);
        Size(t, 50, 20);
    }

    [Fact]
    public void Caption_sides_place_captions_above_and_below_the_table_box()
    {
        var top = N(Block with { Display = Display.TableCaption }, Text("top"));
        var bottom = N(Block with { Display = Display.TableCaption, CaptionSide = CaptionSide.Bottom }, Text("bottom"));
        var table = N(Tbl(), Row(Cell("aaaaaaaaaa")));
        var wrapper = N(Block with { Display = Display.TableWrapper, Margin = Margin(5) }, bottom, table, top);
        Run(N(Block, wrapper), 1000);
        Box(wrapper, 5, 5, 100, 60);
        Box(top, 0, 0, 100, 20);
        Box(table, 0, 20, 100, 20);
        Box(bottom, 0, 40, 100, 20);
    }

    [Fact]
    public void Caption_min_content_widens_the_table()
    {
        var caption = N(Block with { Display = Display.TableCaption }, Text("wideeeeeeeeeeeeee"));
        var a = Cell("a");
        var table = N(Tbl(), Row(a));
        var wrapper = N(Block with { Display = Display.TableWrapper }, caption, table);
        Run(N(Block, wrapper), 1000);
        Eq(170, wrapper.Width);
        Eq(170, table.Width);
        Eq(170, a.Width);
    }

    [Fact]
    public void Wrapper_passes_percentage_width_to_the_table()
    {
        var table = N(Tbl() with { Width = Dimension.Percent(50) }, Row(Cell("a")));
        var wrapper = N(Block with { Display = Display.TableWrapper }, table);
        Run(N(Block, wrapper), 800);
        Eq(400, table.Width);
        Eq(400, wrapper.Width);
    }

    [Fact]
    public void Fixed_layout_uses_first_row_and_ignores_later_content()
    {
        var a = Cell("a", CellS with { Width = 100 });
        var b = Cell("b");
        var c = Cell("cccccccccccccccccccccccccccccc"); // 300 宽的内容
        var d = Cell("d");
        var t = Lay(N(Tbl() with { Width = 300, TableLayout = TableLayout.Fixed }, Row(a, b), Row(c, d)));
        Eq(300, t.Width);
        Eq(100, a.Width);
        Eq(200, b.Width);
        Eq(100, c.Width);
    }

    [Fact]
    public void Fixed_layout_column_elements_set_widths()
    {
        var col = N(Block with { Display = Display.TableColumn, Width = 50 });
        var col2 = N(Block with { Display = Display.TableColumn, Width = Dimension.Percent(25) });
        var a = Cell("a");
        var b = Cell("b");
        var c = Cell("c");
        var t = Lay(N(Tbl() with { Width = 400, TableLayout = TableLayout.Fixed }, col, col2, Row(a, b, c)));
        Eq(50, a.Width);
        Eq(100, b.Width);
        Eq(250, c.Width);
        // 列盒覆盖它的列与所有行
        Box(col, 0, 0, 50, 20);
        Box(col2, 50, 0, 100, 20);
    }

    [Fact]
    public void Column_group_span_and_column_width_in_auto_layout()
    {
        var col = N(Block with { Display = Display.TableColumn, Width = 80, ColumnSpan = 2 });
        var group = N(Block with { Display = Display.TableColumnGroup }, col);
        var a = Cell("a");
        var b = Cell("b");
        var c = Cell("c");
        Lay(N(Tbl(), group, Row(a, b, c)));
        Eq(80, a.Width);
        Eq(80, b.Width);
        Eq(10, c.Width);
        Box(group, 0, 0, 160, 20);
        Box(col, 0, 0, 160, 20);
    }

    [Fact]
    public void Intrinsic_sizes_of_a_table_are_its_grid_minimum_and_maximum()
    {
        var t1 = N(Tbl(), Row(Cell("aaa bbbbb"), Cell("cc dd")));
        var minBox = N(Block with { Width = Dimension.MinContent }, t1);
        Run(N(Block, minBox), 1000);
        // min：50 + 20
        Eq(70, minBox.Width);
        Eq(70, t1.Width);

        var t2 = N(Tbl(), Row(Cell("aaa bbbbb"), Cell("cc dd")));
        var maxBox = N(Block with { Width = Dimension.MaxContent }, t2);
        Run(N(Block, maxBox), 1000);
        Eq(140, maxBox.Width);

        // 在 flex 行中与兄弟分享空间：表格按 fit-content 收缩（不小于 min）
        var t3 = N(Tbl(), Row(Cell("aaa bbbbb"), Cell("cc dd")));
        var sibling = N(Block with { Width = 950, FlexShrink = 0 });
        Run(N(T.Row, t3, sibling), 1000);
        Eq(70, t3.Width);
        Eq(70 + 950, sibling.X + sibling.Width);
    }

    [Fact]
    public void Table_height_larger_than_content_grows_rows_proportionally()
    {
        var r1 = Row(Cell("a"));
        var r2 = N(RowS with { Height = 60 }, Cell("b"));
        var t = Lay(N(Tbl() with { Height = 160 }, r1, r2));
        Eq(160, t.Height);
        Eq(40, r1.Height);
        Eq(120, r2.Height);
    }

    [Fact]
    public void Rtl_tables_place_the_first_column_on_the_right()
    {
        var a = Cell("aa");
        var b = Cell("bbb");
        var t = Lay(N(Tbl(5) with { Direction = Direction.Rtl }, Row(a, b)));
        Eq(65, t.Width);
        // 行从 x = 5 开始：a（第一列）在右，b 在左
        Box(t.GetChild(0), 5, 5, 55, 20);
        Eq(35, a.X);
        Eq(0, b.X);
    }

    [Fact]
    public void Colspan_is_clamped_to_the_html_limit()
    {
        var a = N(CellS with { ColumnSpan = 5000 });
        var b = Cell("b");
        var t = Lay(N(Tbl(), Row(a), Row(b)));
        // 1000 列（空列宽 0）；b 在第 0 列
        Eq(10, t.Width);
        Eq(0, b.X);
    }

    [Fact]
    public void Wide_table_in_narrow_container_overflows_rather_than_crushing_columns()
    {
        var a = Cell("aaaaaaaaaa");
        var b = Cell("bbbbbbbbbb");
        var t = Lay(N(Tbl(), Row(a, b)), 150);
        Eq(200, t.Width);
    }

    [Fact]
    public void Relayout_after_content_change_is_consistent_and_cached_when_clean()
    {
        var text = Text("aa", out var measure);
        var a = N(CellS, text);
        var b = Cell("bbbb");
        var t = N(Tbl(), Row(a, b));
        var root = N(Block, t);
        var engine = new LayoutEngine();
        engine.Compute(root, new Size(1000, 1000));
        Eq(60, t.Width);
        long runs = engine.AlgorithmRuns;
        engine.Compute(root, new Size(1000, 1000));
        Assert.Equal(runs, engine.AlgorithmRuns);

        // 改变内容：标脏后重新布局，列宽随之变化
        a.ReplaceText(text, "aaaaaa");
        engine.Compute(root, new Size(1000, 1000));
        Eq(100, t.Width);
        Eq(60, b.X);
    }
}

static class TableTestExtensions
{
    /// <summary>把单元格的文本叶子换成新的文本（模拟内容变化：结构变化会标脏）。</summary>
    public static void ReplaceText(this LayoutNode cell, LayoutNode old, string text)
    {
        cell.RemoveChild(old);
        cell.AddChild(T.Text(text));
    }
}
