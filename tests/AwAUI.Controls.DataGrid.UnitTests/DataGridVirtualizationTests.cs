using AwAUI.Controls.UnitTests.Integration;
using AwAUI.UI;

namespace AwAUI.Controls.DataGrid.UnitTests;

public class DataGridVirtualizationTests
{
    sealed class Row
    {
        public string Name { get; set; } = "";
    }

    static DataGrid Grid(int count, int columns = 2)
    {
        var items = Enumerable.Range(0, count).Select(i => new Row { Name = "row-" + i }).ToList();
        var grid = new DataGrid
        {
            Style = "height:100px;width:400px;",
            ItemsSource = items,
            RowHeight = 20,
            HeaderHeight = 20,
            Overscan = 0,
        };
        for (int i = 0; i < columns; i++)
            grid.Columns.Add(new DataGridTextColumn { Header = "Col" + i, Binding = nameof(Row.Name), Width = DataGridLength.Pixel(100) });
        return grid;
    }

    [Fact]
    public void Only_the_rows_in_the_viewport_are_instantiated()
    {
        var h = new UIHarness(() => Grid(1_000));

        var rows = GridTest.Rows(h);
        Assert.InRange(rows.Count, 1, 10);
        Assert.Equal(0, GridTest.RowIndex(rows[0]));
        Assert.DoesNotContain(rows, r => GridTest.RowIndex(r) == 999);
        // 定高：总高度一次算出（表头 20 + 1000 × 20），不实例化其余行
        Assert.Equal(20 + 20_000, GridTest.Extent(h).GetBoundingClientRect().Height, 1);
    }

    [Fact]
    public void Scrolling_realizes_the_rows_that_come_into_view()
    {
        var h = new UIHarness(() => Grid(1_000));
        var root = GridTest.GridRoot(h);
        h.Wheel(root.GetBoundingClientRect().Center, -500);

        var rows = GridTest.Rows(h);
        Assert.All(rows, r => Assert.InRange(GridTest.RowIndex(r), 20, 35));
        Assert.Contains(rows, r => GridTest.RowIndex(r) > 25);
        Assert.True(root.ScrollController!.OffsetY > 0);
    }

    /// <summary>带计数模板列的网格：<paramref name="built"/> 记录每次构建的行（单元格模板的调用）。</summary>
    static DataGrid CountingGrid(int count, List<string> built)
    {
        var items = Enumerable.Range(0, count).Select(i => new Row { Name = "row-" + i }).ToList();
        var grid = new DataGrid { Style = "height:100px;width:400px;", ItemsSource = items, RowHeight = 20, HeaderHeight = 20, Overscan = 0 };
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Name", Width = DataGridLength.Pixel(100),
            CellTemplate = item => { built.Add(((Row)item!).Name); return new AwAUI.UI.Text(((Row)item!).Name); },
        });
        return grid;
    }

    [Fact]
    public void Retained_cell_exposes_geometry_and_live_selection_without_rebuilding_content()
    {
        var grid = Grid(10);
        grid.Columns[1] = new DataGridTemplateColumn
        {
            Width = DataGridLength.Pixel(100),
            CellTemplate = _ => new Div { Children = { new AwAUI.UI.Text("value") } },
        };
        var h = new UIHarness(() => grid);
        var element = GridTest.RowCells(h, 1)[1];
        var cell = Assert.IsType<DataGridCell>(element.Children[0].Owner);
        Assert.Equal(100d, cell.Left);
        Assert.Equal(100d, cell.Width);
        h.Click(element);
        Assert.True(cell.IsCurrent);
        Assert.True(cell.IsSelected);
        h.Click(GridTest.RowCells(h, 2)[0]);
        Assert.False(cell.IsCurrent);
        Assert.False(cell.IsSelected);
        Assert.Same(cell, GridTest.RowCells(h, 1)[1].Children[0].Owner);
    }

    [Fact]
    public void Vertical_scrolling_builds_only_the_rows_that_come_into_view()
    {
        var built = new List<string>();
        var h = new UIHarness(() => CountingGrid(1_000, built));
        var root = GridTest.GridRoot(h);
        var before = GridTest.Rows(h).Select(GridTest.RowIndex).ToHashSet();
        built.Clear();

        root.ScrollController!.JumpTo(new Point(0, 40));   // 两行
        h.Frame();

        var after = GridTest.Rows(h).Select(GridTest.RowIndex).ToList();
        var entering = after.Where(i => !before.Contains(i)).Select(i => "row-" + i).ToList();
        Assert.NotEmpty(entering);
        // 原来就可见的行 Props 不变：不重建，只构建新进入视口的行
        Assert.Equal(entering.OrderBy(x => x), built.OrderBy(x => x));
        // 每个可见行显示的仍是自己的数据
        foreach (var row in GridTest.Rows(h))
            Assert.Equal("row-" + GridTest.RowIndex(row), row.TextContent.Trim());
    }

    [Fact]
    public void Selection_and_refresh_still_rebuild_every_visible_row()
    {
        var built = new List<string>();
        DataGrid? grid = null;
        var h = new UIHarness(() => grid = CountingGrid(100, built));
        int visible = GridTest.Rows(h).Count;
        built.Clear();
        grid!.Refresh();
        h.Frame();
        Assert.Equal(visible, built.Count);
    }

    [Fact]
    public void Keyboard_navigation_scrolls_to_an_unrealized_row()
    {
        var h = new UIHarness(() => Grid(1_000));
        h.Tab();
        h.Key(AwAUI.Platform.PhysicalKey.End, "End", AwAUI.UI.Shortcuts.PrimaryModifier);

        var rows = GridTest.Rows(h);
        Assert.Contains(rows, r => GridTest.RowIndex(r) == 999);
        var root = GridTest.GridRoot(h);
        Assert.Equal(root.ScrollController!.MaxOffset.Y, root.ScrollController.OffsetY, 1);
    }

    [Fact]
    public void Horizontal_scrolling_clips_the_columns_that_are_rendered()
    {
        var h = new UIHarness(() => Grid(10, columns: 20));
        var firstRowCells = GridTest.RowCells(h, 0);
        Assert.InRange(firstRowCells.Count, 1, 12);
        Assert.DoesNotContain(firstRowCells, c => c.GetAttribute("aria-colindex") == "20");

        var root = GridTest.GridRoot(h);
        root.ScrollController!.JumpTo(new Point(root.ScrollController.MaxOffset.X, 0));
        h.Frame();

        var scrolled = GridTest.RowCells(h, 0);
        Assert.Contains(scrolled, c => c.GetAttribute("aria-colindex") == "20");
        Assert.DoesNotContain(scrolled, c => c.GetAttribute("aria-colindex") == "1");
    }

    [Fact]
    public void Row_and_column_indices_follow_the_window_not_the_source()
    {
        var h = new UIHarness(() => Grid(100));
        var root = GridTest.GridRoot(h);
        root.ScrollController!.JumpTo(new Point(0, 500));
        h.Frame();

        var rows = GridTest.Rows(h);
        Assert.All(rows, r => Assert.True(GridTest.RowIndex(r) >= 20));
        foreach (var row in rows)
            Assert.Equal((GridTest.RowIndex(row) + 2).ToString(), row.GetAttribute("aria-rowindex"));
    }

    [Fact]
    public void Virtualization_can_be_turned_off_to_mount_every_row()
    {
        var grid = Grid(50);
        grid.IsVirtualized = false;
        var h = new UIHarness(() => grid);
        Assert.Equal(50, GridTest.Rows(h).Count);
    }

    [Fact]
    public void Row_headers_are_rendered_when_requested()
    {
        var grid = Grid(3);
        grid.HeadersVisibility = DataGridHeadersVisibility.All;
        var h = new UIHarness(() => grid);
        var rowHeaders = h.FindAll(e => e.GetAttribute("role") == "rowheader");
        Assert.Equal(3, rowHeaders.Count);
        Assert.Equal("1", rowHeaders[0].TextContent.Trim());
        // 数据列从行头之后开始
        Assert.True(GridTest.RowCells(h, 0)[0].GetBoundingClientRect().Left > 0);
    }

    [Fact]
    public void RecycleRows_reuses_row_elements_and_caches_header_while_scrolling()
    {
        // Issue #295: 开启 RecycleRows 后，滚动进入视口的新行应复用离开视口行的 DOM 元素（0 个新行元素），
        // 且纯纵向滚动时表头元素实例保持不变。
        var grid = Grid(200, columns: 5);
        grid.RowHeight = 32;
        grid.Overscan = 0;
        grid.RecycleRows = true;
        var h = new UIHarness(() => grid);

        var scroll = GridTest.GridRoot(h).ScrollController!;
        scroll.JumpTo(new Point(0, 32 * 20));
        h.Frame();

        var headerBefore = h.FindAll(e => e.GetAttribute("part") == "header").Single();
        var rowsBefore = new HashSet<Element>(GridTest.Rows(h), ReferenceEqualityComparer.Instance);
        Assert.NotEmpty(rowsBefore);

        for (int step = 1; step <= 5; step++)
        {
            scroll.JumpTo(new Point(0, 32 * (20 + step)));
            h.Frame();
        }

        var headerAfter = h.FindAll(e => e.GetAttribute("part") == "header").Single();
        var rowsAfter = GridTest.Rows(h);
        Assert.Same(headerBefore, headerAfter);
        Assert.Equal(rowsBefore.Count, rowsAfter.Count);
        Assert.Equal(0, rowsAfter.Count(e => !rowsBefore.Contains(e)));

        foreach (var row in rowsAfter)
        {
            int idx = GridTest.RowIndex(row);
            Assert.True(idx >= 24);
            Assert.Contains("row-" + idx, row.TextContent);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Clicking_selected_row_rebuilds_nothing_and_selecting_another_row_does_not_reread_cells(bool recycleRows)
    {
        // Issue #332: clicking the already-selected current row builds nothing;
        // selecting another row or moving current cell updates only the affected rows without re-reading cell values.
        int reads = 0;
        var items = Enumerable.Range(0, 50).Select(i => new Row { Name = "row-" + i }).ToList();
        var grid = new DataGrid
        {
            Style = "height:220px;width:500px;",
            ItemsSource = items,
            RowHeight = 20,
            HeaderHeight = 20,
            Overscan = 0,
            IsReadOnly = true,
            RecycleRows = recycleRows,
            Columns = Enumerable.Range(0, 5)
                .Select(c => (DataGridColumn)DataGridTextColumn.Create<Row, string>($"C{c}", r => { reads++; return $"{r.Name}-{c}"; }))
                .ToList(),
        };
        var h = new UIHarness(() => grid);
        int visible = GridTest.Rows(h).Count;
        Assert.Equal(10, visible);

        // Initial click selects row 0 col 0.
        h.Click(GridTest.RowCells(h, 0)[0]);
        Assert.Equal(0, grid.SelectedIndex);
        Assert.Equal(0, grid.CurrentRowIndex);
        Assert.Equal(0, grid.CurrentColumnIndex);

        // Clicking the already-selected current cell reads nothing.
        reads = 0;
        h.Click(GridTest.RowCells(h, 0)[0]);
        Assert.Equal(0, reads);
        Assert.Equal(0, grid.SelectedIndex);

        // Clicking another row updates selection/current attributes without re-reading cells.
        h.Click(GridTest.RowCells(h, 3)[0]);
        Assert.Equal(0, reads);
        Assert.Equal(3, grid.SelectedIndex);
        Assert.Equal("false", GridTest.Rows(h)[0].GetAttribute("data-selected"));
        Assert.Equal("true", GridTest.Rows(h)[3].GetAttribute("data-selected"));
        Assert.Null(GridTest.RowCells(h, 0)[0].GetAttribute("data-current"));
        Assert.Equal("true", GridTest.RowCells(h, 3)[0].GetAttribute("data-current"));

        // Clicking another column in the same row moves data-current without re-reading cells.
        h.Click(GridTest.RowCells(h, 3)[2]);
        Assert.Equal(0, reads);
        Assert.Equal(2, grid.CurrentColumnIndex);
        Assert.Null(GridTest.RowCells(h, 3)[0].GetAttribute("data-current"));
        Assert.Equal("true", GridTest.RowCells(h, 3)[2].GetAttribute("data-current"));

        // Keyboard navigation within the viewport also updates without re-reading cells.
        h.Key(AwAUI.Platform.PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal(0, reads);
        Assert.Equal(4, grid.CurrentRowIndex);
        Assert.Equal("true", GridTest.Rows(h)[4].GetAttribute("data-selected"));

        // Refresh still performs a full rebuild of all visible cells.
        grid.Refresh();
        h.Frame();
        Assert.Equal(visible * 5, reads);
    }

    [Fact]
    public void Reactive_state_inside_template_cell_survives_row_selection_changes()
    {
        var suffix = new State<string>("v1");
        var items = new[] { new Row { Name = "A" }, new Row { Name = "B" } };
        var grid = new DataGrid
        {
            Style = "height:120px;width:300px;",
            ItemsSource = items,
            RowHeight = 24,
            HeaderHeight = 24,
            Columns =
            [
                new DataGridTemplateColumn
                {
                    Header = "Name",
                    CellTemplate = item => new AwAUI.UI.Text(((Row)item!).Name + ":" + suffix.Value),
                },
            ],
        };
        var h = new UIHarness(() => grid);
        Assert.Equal(new[] { "A:v1", "B:v1" }, GridTest.ColumnTexts(h, 0));

        h.Click(GridTest.RowCells(h, 0)[0]);
        h.Click(GridTest.RowCells(h, 1)[0]);

        suffix.Value = "v2";
        h.Frame();
        Assert.Equal(new[] { "A:v2", "B:v2" }, GridTest.ColumnTexts(h, 0));
    }

    [Fact]
    public void Recycled_rows_use_fast_path_styles_and_shared_click_handler_resolves_recycled_coordinates()
    {
        // Issue #317: static positioning/box-sizing live in GlobalStyleSheet so row/cell inline styles hit
        // CssInlineStyle's fast path, layout remains accurate without FluentTheme, and clicking a recycled cell
        // resolves its updated logical row/column coordinates.
        var grid = Grid(300, columns: 5);
        grid.RowHeight = 30;
        grid.HeaderHeight = 20;
        grid.Overscan = 0;
        grid.RecycleRows = true;
        var h = new UIHarness(() => grid);

        var row0 = GridTest.Rows(h)[0];
        string? rowStyle = row0.GetAttribute("style");
        Assert.NotNull(rowStyle);
        Assert.StartsWith("top:", rowStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("position:", rowStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("box-sizing:", rowStyle, StringComparison.Ordinal);

        var cell0 = GridTest.RowCells(h, 0)[1];
        string? cellStyle = cell0.GetAttribute("style");
        Assert.NotNull(cellStyle);
        Assert.StartsWith("left:", cellStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("position:", cellStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("box-sizing:", cellStyle, StringComparison.Ordinal);
        Assert.Equal(100, cell0.GetBoundingClientRect().Left - row0.GetBoundingClientRect().Left, 1);
        Assert.Equal(100, cell0.GetBoundingClientRect().Width, 1);

        var scroll = GridTest.GridRoot(h).ScrollController!;
        for (int step = 1; step <= 8; step++)
        {
            scroll.JumpTo(new Point(0, step * 30 * 5));
            h.Frame();
        }

        // Click a recycled row/cell after scrolling and verify hit-testing + shared click handler pick the right row/col.
        var visibleRows = GridTest.Rows(h);
        var targetRow = visibleRows[1];
        int expectedRowIndex = GridTest.RowIndex(targetRow);
        Assert.True(expectedRowIndex >= 35);
        var targetCell = GridTest.RowCells(h, 1)[3];
        h.Click(targetCell);

        Assert.Equal(expectedRowIndex, grid.SelectedIndex);
        Assert.Equal(expectedRowIndex, grid.CurrentRowIndex);
        Assert.Equal(3, grid.CurrentColumnIndex);
    }
}
