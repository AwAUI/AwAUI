using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

/// <summary>
/// 表格第 1 期（LayoutEngine.TableCollapse.cs，design/27 §5.2 第 4、5 项）：折叠边框的冲突解决（CSS 2.1 §17.6.2.1 的各条规则）、
/// 折叠边框模型的几何（单元格边框为格线的一半、表格边框取外侧格线的一半、内边距与间距不生效），以及 visibility: collapse 的行 / 列。
/// FakeText：每字符 10px，行高 20。
/// </summary>
public class TableCollapseTests
{
    static readonly LayoutStyle CellS = Block with { Display = Display.TableCell, VerticalAlign = CellVerticalAlign.Top };
    static readonly LayoutStyle RowS = Block with { Display = Display.TableRow };

    static LayoutStyle Collapse() => Block with { Display = Display.Table, BorderCollapse = true };

    /// <summary>四边同宽同样式的边框。</summary>
    static LayoutStyle Bordered(LayoutStyle s, float width, TableBorderStyle style) =>
        s with { Border = new Edges<float>(width), TableBorderStyles = new TableBorderStyles(style, style, style, style) };

    /// <summary>只设一条边。</summary>
    static LayoutStyle Side(LayoutStyle s, TableBorderSide side, float width, TableBorderStyle style)
    {
        var b = s.Border;
        var st = s.TableBorderStyles;
        return side switch
        {
            TableBorderSide.Top => s with { Border = b with { Top = width }, TableBorderStyles = st with { Top = style } },
            TableBorderSide.Right => s with { Border = b with { Right = width }, TableBorderStyles = st with { Right = style } },
            TableBorderSide.Bottom => s with { Border = b with { Bottom = width }, TableBorderStyles = st with { Bottom = style } },
            _ => s with { Border = b with { Left = width }, TableBorderStyles = st with { Left = style } },
        };
    }

    static LayoutNode Cell(string text, LayoutStyle? style = null) => N(style ?? CellS, Text(text));

    static LayoutNode Row(params LayoutNode[] cells) => N(RowS, cells);

    static LayoutNode Lay(LayoutNode table, float width = 1000)
    {
        Run(N(Block, table), width);
        return table;
    }

    /// <summary>一行两个单元格之间的竖线（第 1 条）。</summary>
    static CollapsedBorderSegment Middle(LayoutStyle a, LayoutStyle b, out LayoutNode na, out LayoutNode nb, LayoutStyle? table = null)
    {
        na = Cell("a", a);
        nb = Cell("b", b);
        var t = Lay(N(table ?? Collapse(), Row(na, nb)));
        Assert.NotNull(t.CollapsedBorders);
        return t.CollapsedBorders!.Vertical(1, 0);
    }

    // ------------------------------------------------------------ 冲突解决

    [Fact]
    public void Hidden_suppresses_every_other_border()
    {
        var seg = Middle(Side(CellS, TableBorderSide.Right, 10, TableBorderStyle.Solid), Side(CellS, TableBorderSide.Left, 1, TableBorderStyle.Hidden),
            out var a, out var b);
        Assert.Equal(TableBorderStyle.Hidden, seg.Style);
        Assert.Equal(0, seg.Width);
        Assert.False(seg.IsVisible);
        // 两侧单元格在这条线上的布局边框都是 0
        Eq(0, a.Border.Right);
        Eq(0, b.Border.Left);
    }

    [Fact]
    public void Wider_border_wins()
    {
        var seg = Middle(Side(CellS, TableBorderSide.Right, 2, TableBorderStyle.Double), Side(CellS, TableBorderSide.Left, 4, TableBorderStyle.Dotted),
            out _, out var b);
        Assert.Same(b, seg.Source);
        Assert.Equal(TableBorderSide.Left, seg.Side);
        Assert.Equal(TableBorderStyle.Dotted, seg.Style);
        Eq(4, seg.Width);
    }

    [Theory]
    [InlineData(TableBorderStyle.Double, TableBorderStyle.Solid)]
    [InlineData(TableBorderStyle.Solid, TableBorderStyle.Dashed)]
    [InlineData(TableBorderStyle.Dashed, TableBorderStyle.Dotted)]
    [InlineData(TableBorderStyle.Dotted, TableBorderStyle.Ridge)]
    [InlineData(TableBorderStyle.Ridge, TableBorderStyle.Outset)]
    [InlineData(TableBorderStyle.Outset, TableBorderStyle.Groove)]
    [InlineData(TableBorderStyle.Groove, TableBorderStyle.Inset)]
    public void Equal_widths_resolve_by_style_priority(TableBorderStyle strong, TableBorderStyle weak)
    {
        // 优者放在右侧（位置规则偏向左侧），确认是样式而不是位置决定胜负
        var seg = Middle(Side(CellS, TableBorderSide.Right, 3, weak), Side(CellS, TableBorderSide.Left, 3, strong), out _, out var b);
        Assert.Same(b, seg.Source);
        Assert.Equal(strong, seg.Style);
    }

    [Fact]
    public void None_is_the_lowest_and_all_none_means_no_border()
    {
        var seg = Middle(Side(CellS, TableBorderSide.Right, 0, TableBorderStyle.None), Side(CellS, TableBorderSide.Left, 1, TableBorderStyle.Inset),
            out _, out var b);
        Assert.Same(b, seg.Source);
        var none = Middle(CellS, CellS, out var na, out _);
        Assert.False(none.IsVisible);
        Eq(0, na.Border.Right);
    }

    [Fact]
    public void Same_style_resolves_by_origin_cell_row_rowgroup_column_columngroup_table()
    {
        // 横线 0（表格上边）：表格、列组、列、行组、行、单元格都给出 2px solid，逐个去掉最高者，胜者依次降级
        var origins = new[] { TableBorderOrigin.Cell, TableBorderOrigin.Row, TableBorderOrigin.RowGroup, TableBorderOrigin.Column, TableBorderOrigin.ColumnGroup, TableBorderOrigin.Table };
        for (int drop = 0; drop < origins.Length; drop++)
        {
            LayoutStyle Top(TableBorderOrigin o, LayoutStyle s) =>
                Array.IndexOf(origins, o) >= drop ? Side(s, TableBorderSide.Top, 2, TableBorderStyle.Solid) : s;
            var cell = Cell("a", Top(TableBorderOrigin.Cell, CellS));
            var row = N(Top(TableBorderOrigin.Row, RowS), cell);
            var group = N(Top(TableBorderOrigin.RowGroup, Block with { Display = Display.TableRowGroup }), row);
            var col = N(Top(TableBorderOrigin.Column, Block with { Display = Display.TableColumn }));
            var colGroup = N(Top(TableBorderOrigin.ColumnGroup, Block with { Display = Display.TableColumnGroup }), col);
            var t = Lay(N(Top(TableBorderOrigin.Table, Collapse()), colGroup, group));
            var seg = t.CollapsedBorders!.Horizontal(0, 0);
            Assert.Equal(origins[drop], seg.Origin);
            var expected = origins[drop] switch
            {
                TableBorderOrigin.Cell => cell,
                TableBorderOrigin.Row => row,
                TableBorderOrigin.RowGroup => group,
                TableBorderOrigin.Column => col,
                TableBorderOrigin.ColumnGroup => colGroup,
                _ => t,
            };
            Assert.Same(expected, seg.Source);
        }
    }

    [Fact]
    public void Origin_only_breaks_ties_after_width_and_style()
    {
        // 表格的 3px 边框比单元格的 2px 宽：表格胜
        var cell = Cell("a", Side(CellS, TableBorderSide.Top, 2, TableBorderStyle.Double));
        var t = Lay(N(Side(Collapse(), TableBorderSide.Top, 3, TableBorderStyle.Dotted), Row(cell)));
        Assert.Same(t, t.CollapsedBorders!.Horizontal(0, 0).Source);
    }

    [Fact]
    public void Identical_borders_prefer_the_left_and_top_one()
    {
        var seg = Middle(Bordered(CellS, 2, TableBorderStyle.Solid), Bordered(CellS, 2, TableBorderStyle.Solid), out var a, out _);
        Assert.Same(a, seg.Source);
        Assert.Equal(TableBorderSide.Right, seg.Side);

        var top = Cell("a", Bordered(CellS, 2, TableBorderStyle.Solid));
        var bottom = Cell("b", Bordered(CellS, 2, TableBorderStyle.Solid));
        var t = Lay(N(Collapse(), Row(top), Row(bottom)));
        var h = t.CollapsedBorders!.Horizontal(1, 0);
        Assert.Same(top, h.Source);
        Assert.Equal(TableBorderSide.Bottom, h.Side);
    }

    [Fact]
    public void Rtl_tables_prefer_the_right_one_and_use_logical_sides()
    {
        // rtl：第一个单元格在右；两者之间的线是它的左边（末端）与第二个单元格的右边（起始）
        var seg = Middle(Bordered(CellS, 2, TableBorderStyle.Solid), Bordered(CellS, 2, TableBorderStyle.Solid), out var a, out var b,
            Collapse() with { Direction = Direction.Rtl });
        Assert.Same(a, seg.Source);
        Assert.Equal(TableBorderSide.Left, seg.Side);
        Assert.True(a.X > b.X);
    }

    [Fact]
    public void Column_span_attribute_borders_apply_to_every_covered_column()
    {
        var col = N(Side(Block with { Display = Display.TableColumn, ColumnSpan = 2 }, TableBorderSide.Left, 3, TableBorderStyle.Solid));
        var t = Lay(N(Collapse(), col, Row(Cell("a"), Cell("b"))));
        var cb = t.CollapsedBorders!;
        Assert.Same(col, cb.Vertical(0, 0).Source);
        Assert.Same(col, cb.Vertical(1, 0).Source);
        Assert.False(cb.Vertical(2, 0).IsVisible);
    }

    [Fact]
    public void Segments_inside_spanning_cells_do_not_exist()
    {
        var span = Cell("aaaa", Bordered(CellS, 2, TableBorderStyle.Solid) with { ColumnSpan = 2, RowSpan = 2 });
        var t = Lay(N(Collapse(), Row(span, Cell("x", Bordered(CellS, 2, TableBorderStyle.Solid))),
            Row(Cell("y", Bordered(CellS, 2, TableBorderStyle.Solid)))));
        var cb = t.CollapsedBorders!;
        Assert.Equal(2, cb.RowCount);
        Assert.Equal(3, cb.ColumnCount);
        Assert.False(cb.Vertical(1, 0).IsVisible);
        Assert.False(cb.Vertical(1, 1).IsVisible);
        Assert.False(cb.Horizontal(1, 0).IsVisible);
        Assert.False(cb.Horizontal(1, 1).IsVisible);
        Assert.True(cb.Horizontal(1, 2).IsVisible);
        Assert.True(cb.Vertical(2, 1).IsVisible);
    }

    // ------------------------------------------------------------ 几何

    [Fact]
    public void Cells_take_half_of_each_grid_line_and_the_table_half_of_the_outer_lines()
    {
        // 单元格 2px，表格 4px：外侧格线 4、内部格线 2
        var cs = Bordered(CellS, 2, TableBorderStyle.Solid);
        var a = Cell("aa", cs);
        var b = Cell("b", cs);
        var c = Cell("c", cs);
        var d = Cell("d", cs);
        var t = Lay(N(Bordered(Collapse(), 4, TableBorderStyle.Solid) with { Padding = new(10, 10, 10, 10), BorderSpacingX = 5, BorderSpacingY = 5 },
            Row(a, b), Row(c, d)));
        // 表格边框为外侧格线的一半；内边距与 border-spacing 不生效
        Assert.Equal(new BoxEdges(2, 2, 2, 2), t.Border);
        Assert.Equal(default, t.Padding);
        // a：左 2、上 2、右 1、下 1；宽 = 20 + 3，高 = 20 + 3
        Assert.Equal(new BoxEdges(2, 2, 1, 1), a.Border);
        Assert.Equal(new BoxEdges(1, 2, 2, 1), b.Border);
        Assert.Equal(new BoxEdges(2, 1, 1, 2), c.Border);
        Size(a, 23, 23);
        Size(b, 13, 23);
        // 单元格边框盒的边在格线中心
        // 行从第 0 条竖线（x = 2）起，单元格相对行
        Box(t.GetChild(0), 2, 2, 36, 23);
        Box(a, 0, 0, 23, 23);
        Box(b, 23, 0, 13, 23);
        Size(t, 40, 50);
        var cb = t.CollapsedBorders!;
        Eq(2, cb.ColumnLine(0));
        Eq(25, cb.ColumnLine(1));
        Eq(38, cb.ColumnLine(2));
        Eq(2, cb.RowLine(0));
        Eq(25, cb.RowLine(1));
        Eq(48, cb.RowLine(2));
        Eq(4, cb.MaxWidth);
    }

    [Fact]
    public void Wider_side_lines_in_later_rows_spill_outside_the_table()
    {
        // 表格的左边框只看第一行（2px 格线 → 1）；第二行 8px 的左格线溢出到外边距区域
        var a = Cell("a", Bordered(CellS, 2, TableBorderStyle.Solid));
        var c = Cell("c", Bordered(CellS, 2, TableBorderStyle.Solid) with { Border = new Edges<float>(2, 2, 2, 8) });
        var t = Lay(N(Collapse(), Row(a), Row(c)));
        Eq(1, t.Border.Left);
        Eq(4, c.Border.Left);
        Eq(1, a.Border.Left);
        Eq(8, t.CollapsedBorders!.MaxWidth);
        // 列宽取两行中较宽的贡献：c = 10 + 4 + 1
        Size(c, 15, c.Height);
        Size(a, 15, a.Height);
    }

    [Fact]
    public void Top_and_bottom_table_borders_are_half_of_the_widest_segment()
    {
        var a = Cell("a", Side(CellS, TableBorderSide.Top, 6, TableBorderStyle.Solid));
        var b = Cell("b", Side(CellS, TableBorderSide.Bottom, 4, TableBorderStyle.Solid));
        var t = Lay(N(Collapse(), Row(a, b)));
        Eq(3, t.Border.Top);
        Eq(2, t.Border.Bottom);
        Eq(0, t.Border.Left);
    }

    [Fact]
    public void Switching_back_to_separate_restores_the_cell_borders()
    {
        var a = Cell("a", Bordered(CellS, 2, TableBorderStyle.Solid));
        var t = N(Collapse(), Row(a, Cell("b", Bordered(CellS, 4, TableBorderStyle.Solid))));
        var root = N(Block, t);
        var e = new LayoutEngine();
        e.Compute(root, new Size(1000, 1000));
        Eq(2, a.Border.Right);
        Eq(1, a.Border.Left);
        t.Style = t.Style with { BorderCollapse = false };
        e.Compute(root, new Size(1000, 1000));
        Assert.Null(t.CollapsedBorders);
        Assert.Equal(new BoxEdges(2, 2, 2, 2), a.Border);
        // 宽 10 + 2 + 2；行高随 b（20 + 4 + 4）
        Size(a, 14, 28);
    }

    [Fact]
    public void Neighbor_border_change_updates_the_cached_cell()
    {
        // 只改 b 的样式：a 的布局边框随之变化，a 的缓存不能沿用
        var a = Cell("a", Bordered(CellS, 2, TableBorderStyle.Solid));
        var b = Cell("b", Bordered(CellS, 2, TableBorderStyle.Solid));
        var root = N(Block, N(Collapse(), Row(a, b)));
        var e = new LayoutEngine();
        e.Compute(root, new Size(1000, 1000));
        Size(a, 12, 22);
        b.Style = Bordered(CellS, 6, TableBorderStyle.Solid);
        e.Compute(root, new Size(1000, 1000));
        Eq(3, a.Border.Right);
        // 宽 10 + 1 + 3；行高随 b（20 + 3 + 3）
        Size(a, 14, 26);
    }

    // ------------------------------------------------------------ visibility: collapse

    [Fact]
    public void Collapsed_row_takes_no_space_and_shortens_spanning_cells()
    {
        var span = Cell("s", CellS with { RowSpan = 3 });
        var r1 = Row(span, Cell("a"));
        var r2 = N(RowS with { VisibilityCollapse = true }, Cell("b"));
        var r3 = Row(Cell("c"));
        var t = Lay(N(Block with { Display = Display.Table, BorderSpacingX = 2, BorderSpacingY = 2 }, r1, r2, r3));
        // 行高 20；折叠的行高 0 且不占间距：2 + 20 + 2 + 20 + 2
        Size(t, t.Width, 46);
        Box(r2, 2, 24, t.Width - 4, 0);
        Assert.Equal(24, r3.Y);
        // 跨行单元格：20 + 2 + 20（折叠的行不算），需要裁剪
        Size(span, span.Width, 42);
        Assert.True(span.TableCellClipped);
        Assert.False(r3.GetChild(0).TableCellClipped);
    }

    [Fact]
    public void Collapsed_column_takes_no_width_and_no_spacing()
    {
        var col = N(Block with { Display = Display.TableColumn, VisibilityCollapse = true });
        var a = Cell("aaa");
        var b = Cell("bb");
        var span = Cell("cccc", CellS with { ColumnSpan = 2 });
        var t = Lay(N(Block with { Display = Display.Table, BorderSpacingX = 2 }, N(Block with { Display = Display.TableColumn }), col,
            Row(a, b), Row(span)));
        // 列 1 折叠：宽 0、不参与列宽，也没有它的间距；跨列单元格（40）的贡献只分给第 0 列。表格 = 2 + 40 + 2
        Size(b, 0, b.Height);
        Size(t, 44, t.Height);
        Assert.True(b.TableCellClipped);
        Size(a, 40, a.Height);
        Size(span, 40, span.Height);
        Assert.True(span.TableCellClipped);
        Assert.False(a.TableCellClipped);
    }

    [Fact]
    public void Collapsed_row_group_collapses_its_rows()
    {
        var group = N(Block with { Display = Display.TableRowGroup, VisibilityCollapse = true }, Row(Cell("x")), Row(Cell("y")));
        var t = Lay(N(Block with { Display = Display.Table }, Row(Cell("a")), group));
        Size(t, t.Width, 20);
        Size(group, group.Width, 0);
    }
}
