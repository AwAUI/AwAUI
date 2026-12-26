using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Controls.DataGrid.UnitTests;

public class DataGridSelectionTests
{
    sealed class Row
    {
        public string Name { get; set; } = "";
    }

    static (DataGrid Grid, List<Row> Items) Create(SelectionMode mode = SelectionMode.Extended)
    {
        var items = new List<Row> { new() { Name = "A" }, new() { Name = "B" }, new() { Name = "C" }, new() { Name = "D" } };
        var grid = new DataGrid
        {
            Style = "height:300px;width:300px;",
            ItemsSource = items,
            RowHeight = 24,
            SelectionMode = mode,
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = nameof(Row.Name) });
        return (grid, items);
    }

    [Fact]
    public void Batch_delta_is_in_display_order_and_survives_reentrant_clear()
    {
        var (grid, items) = Create();
        var h = new UIHarness(() => grid);
        h.Click(GridTest.RowCells(h, 1)[0]);
        var events = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged = e =>
        {
            events.Add(e);
            if (events.Count == 1) grid.ClearSelection();
        };
        grid.SelectAll();
        grid.ClearSelection();
        Assert.Equal(2, events.Count);
        Assert.Equal(items, events[0].SelectedItems);
        Assert.Equal(new[] { items[0], items[2], items[3] }, events[0].AddedItems);
        Assert.Empty(events[0].RemovedItems);
        Assert.Equal(items, events[1].RemovedItems);
        Assert.Empty(events[1].SelectedItems);
        Assert.Empty(grid.SelectedItems);
    }

    [Fact]
    public void Equal_count_replacement_emits_one_delta_and_repeated_select_all_is_silent()
    {
        var (grid, items) = Create();
        var h = new UIHarness(() => grid);
        var events = new List<DataGridSelectionChangedEventArgs>();
        grid.SelectionChanged = events.Add;
        h.Click(GridTest.RowCells(h, 2)[0]);
        h.Click(GridTest.RowCells(h, 0)[0]);
        grid.SelectAll();
        grid.SelectAll();
        Assert.Equal(3, events.Count);
        Assert.Same(items[0], Assert.Single(events[1].AddedItems));
        Assert.Same(items[2], Assert.Single(events[1].RemovedItems));
        Assert.Equal(items, events[2].SelectedItems);
    }

    [Fact]
    public void Nonzero_range_and_sparse_selection_keep_independent_snapshots()
    {
        var (grid, items) = Create(SelectionMode.Multiple);
        var h = new UIHarness(() => grid);
        h.Click(GridTest.RowCells(h, 1)[0]);
        h.Click(GridTest.RowCells(h, 2)[0]);
        var range = grid.SelectedItems;
        h.Click(GridTest.RowCells(h, 3)[0]);
        h.Click(GridTest.RowCells(h, 2)[0]);
        var sparse = grid.SelectedItems;
        DataGridSelectionChangedEventArgs? removal = null;
        grid.SelectionChanged = e => removal = e;
        grid.ClearSelection();
        grid.ItemsSource = Array.Empty<Row>();
        h.Frame();

        Assert.Equal(new[] { items[1], items[2] }, range);
        Assert.Equal(new[] { items[1], items[3] }, sparse);
        Assert.Equal(sparse, removal!.RemovedItems);
        Assert.Empty(grid.SelectedItems);
    }

    [Fact]
    public void Select_all_and_clear_without_listeners_does_not_expand_the_range()
    {
        var (grid, _) = Create();
        grid.ItemsSource = Enumerable.Repeat(new Row(), 10_000).ToArray();
        var h = new UIHarness(() => grid);
        grid.SelectAll();
        grid.ClearSelection();
        long start = GC.GetAllocatedBytesForCurrentThread();
        grid.SelectAll();
        int selected = grid.CurrentSelectedIndex;
        grid.ClearSelection();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, selected);
        Assert.Equal(-1, grid.CurrentSelectedIndex);
        Assert.True(allocated < 32_768, $"Selection allocated {allocated} bytes");
        GC.KeepAlive(h);
    }

    [Fact]
    public void Clicking_a_row_selects_it_and_reports_the_change()
    {
        var (grid, items) = Create();
        var h = new UIHarness(() => grid);
        DataGridSelectionChangedEventArgs? changed = null;
        grid.SelectionChanged = args => changed = args;

        h.Click(GridTest.RowCells(h, 2)[0]);

        Assert.Equal(2, grid.SelectedIndex);
        Assert.Equal(items[2], grid.SelectedItem);
        Assert.Equal(new[] { items[2] }, grid.SelectedItems);
        Assert.NotNull(changed);
        Assert.Equal(new[] { items[2] }, changed!.AddedItems);
        Assert.Equal("true", GridTest.Rows(h)[2].GetAttribute("data-selected"));
    }

    [Fact]
    public void Shift_arrow_extends_the_row_range()
    {
        var (grid, items) = Create();
        var h = new UIHarness(() => grid);
        h.Tab();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal(1, grid.SelectedIndex);

        h.Key(PhysicalKey.ArrowDown, "ArrowDown", KeyModifiers.Shift);
        Assert.Equal(1, grid.SelectedIndex);
        Assert.Equal(new[] { items[1], items[2] }, grid.SelectedItems);

        h.Key(PhysicalKey.ArrowUp, "ArrowUp", KeyModifiers.Shift);
        Assert.Single(grid.SelectedItems);
    }

    [Fact]
    public void Extended_plain_arrow_selects_only_the_focused_row()
    {
        var (grid, items) = Create();
        var h = new UIHarness(() => grid);
        h.Tab();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal(new[] { items[2] }, grid.SelectedItems);
    }

    [Fact]
    public void Multiple_mode_clicking_toggles_rows()
    {
        var (grid, items) = Create(SelectionMode.Multiple);
        var h = new UIHarness(() => grid);

        h.Click(GridTest.RowCells(h, 0)[0]);
        h.Click(GridTest.RowCells(h, 1)[0]);
        Assert.Equal(new[] { items[0], items[1] }, grid.SelectedItems);

        h.Click(GridTest.RowCells(h, 0)[0]);
        Assert.Equal(new[] { items[1] }, grid.SelectedItems);
    }

    [Fact]
    public void Primary_modifier_click_toggles_in_extended_mode()
    {
        var (grid, items) = Create();
        var h = new UIHarness(() => grid);
        h.Click(GridTest.RowCells(h, 0)[0]);

        var cell = GridTest.RowCells(h, 2)[0];
        var center = cell.GetBoundingClientRect().Center;
        h.PointerDown(center, PointerButtons.Left, Shortcuts.PrimaryModifier);
        h.PointerUp(center, PointerButtons.Left, Shortcuts.PrimaryModifier);

        Assert.Equal(new[] { items[0], items[2] }, grid.SelectedItems);
    }

    [Fact]
    public void Primary_A_selects_every_row_in_multi_select_modes()
    {
        var (grid, items) = Create();
        var h = new UIHarness(() => grid);
        h.Tab();
        h.Key(PhysicalKey.KeyA, "a", Shortcuts.PrimaryModifier);

        Assert.Equal(4, grid.SelectedItems.Count);
        Assert.Equal(items, grid.SelectedItems);
    }

    [Fact]
    public void Single_mode_replaces_the_selection()
    {
        var (grid, items) = Create(SelectionMode.Single);
        var h = new UIHarness(() => grid);
        h.Click(GridTest.RowCells(h, 0)[0]);
        h.Click(GridTest.RowCells(h, 3)[0]);

        Assert.Equal(new[] { items[3] }, grid.SelectedItems);
        Assert.Equal(3, grid.SelectedIndex);
    }

    [Fact]
    public void A_declarative_selected_index_applies_once()
    {
        var (grid, _) = Create();
        grid.SelectedIndex = 2;
        var h = new UIHarness(() => grid);
        Assert.Equal(2, grid.SelectedIndex);

        h.Click(GridTest.RowCells(h, 0)[0]);
        h.Frame();
        Assert.Equal(0, grid.SelectedIndex);
    }

    [Fact]
    public void Page_down_moves_by_a_visible_page()
    {
        var items = Enumerable.Range(0, 100).Select(i => new Row { Name = i.ToString() }).ToList();
        var grid = new DataGrid
        {
            Style = "height:120px;width:300px;",
            ItemsSource = items,
            RowHeight = 20,
            HeaderHeight = 20,
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = nameof(Row.Name) });
        var h = new UIHarness(() => grid);
        h.Tab();
        h.Key(PhysicalKey.PageDown, "PageDown");

        Assert.True(grid.SelectedIndex >= 4, "selected " + grid.SelectedIndex);
    }

    [Fact]
    public void Controlled_SelectedItem_survives_parent_rebuild_AdoptProps()
    {
        var rows = new[] { new Row { Name = "A" }, new Row { Name = "B" }, new Row { Name = "C" } };
        var columns = new List<DataGridColumn>
        {
            new DataGridTextColumn { Header = "Name", Binding = nameof(Row.Name) },
        };
        var selected = new State<Row>(rows[1]);
        var tick = new State<int>(0);
        DataGrid? liveGrid = null;

        var host = new UIHarness(() =>
        {
            _ = tick.Value;
            var grid = new DataGrid
            {
                Style = "height:300px;width:300px;",
                ItemsSource = rows,
                Columns = columns,
                IsSelectionControlled = true,
                SelectedItem = selected.Value,
            };
            liveGrid ??= grid;
            return grid;
        });

        Assert.NotNull(liveGrid);
        Assert.Equal(1, liveGrid!.SelectedIndex);
        Assert.Same(rows[1], liveGrid.SelectedItem);

        // Trigger parent rebuild -> DataGrid.AdoptProps runs with SelectedItem = rows[2] (SelectedIndex left at default -1)
        selected.Value = rows[2];
        tick.Value = 1;
        host.Frame();

        Assert.Equal(2, liveGrid.SelectedIndex);
        Assert.Same(rows[2], liveGrid.SelectedItem);
    }
}
