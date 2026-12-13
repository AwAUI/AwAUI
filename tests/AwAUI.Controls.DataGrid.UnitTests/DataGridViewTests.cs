using System.Collections;
using System.Collections.ObjectModel;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;

namespace AwAUI.Controls.DataGrid.UnitTests;

public class DataGridViewTests
{
    sealed record Row(int Id)
    {
        public int Rank { get; set; } = Id;
    }

    sealed class CountedRows(IEnumerable items) : IEnumerable, IComparer
    {
        public int Enumerations { get; private set; }
        public int Comparisons { get; private set; }

        public IEnumerator GetEnumerator()
        {
            Enumerations++;
            return items.GetEnumerator();
        }

        public int Compare(object? x, object? y)
        {
            Comparisons++;
            return ((int)x!).CompareTo((int)y!);
        }
    }

    static DataGrid Grid(IEnumerable items, DataGridColumn? column = null) => new()
    {
        ItemsSource = items,
        Columns = new[] { column ?? new DataGridTextColumn { Binding = nameof(Row.Id) } },
        Style = "width:320px;height:180px;",
        SelectionMode = SelectionMode.Multiple,
        RowHeight = 24,
    };

    [Fact]
    public void Viewport_and_selection_do_not_read_or_sort_the_source_again()
    {
        var rows = new CountedRows(Enumerable.Range(1, 1000).Reverse().Select(i => new Row(i)));
        var column = new DataGridTextColumn
        {
            Binding = nameof(Row.Id), SortDirection = DataGridSortDirection.Ascending, Comparer = rows,
        };
        var grid = Grid(rows, column);
        var h = new UIHarness(() => grid);
        int comparisons = rows.Comparisons;
        Assert.True(comparisons > 0);
        grid.SelectedIndex = 3;
        h.Frame();
        Assert.Equal(4, Assert.IsType<Row>(grid.SelectedItem).Id);
        h.Wheel(GridTest.GridRoot(h).GetBoundingClientRect().Center, -500);
        Assert.True(GridTest.RowIndex(GridTest.Rows(h)[0]) > 0);
        column.Width = DataGridLength.Pixel(160);
        grid.Overscan++;
        h.Frame();
        Assert.Equal(1, rows.Enumerations);
        Assert.Equal(comparisons, rows.Comparisons);

        column.SortDirection = DataGridSortDirection.Descending;
        h.Frame();
        Assert.True(rows.Comparisons > comparisons);
        Assert.Equal(996, grid.SelectedIndex);
        column.SortDirection = DataGridSortDirection.None;
        h.Frame();
        Assert.Equal(1, rows.Enumerations);
        grid.Refresh();
        h.Frame();
        Assert.Equal(2, rows.Enumerations);
    }

    sealed class CountedKey(int id)
    {
        public int Id => id;
        public int Reads { get; private set; }
        public int SortKey { get { Reads++; return -id; } }
    }

    [Fact]
    public void Sort_reads_each_key_once_and_tracks_column_changes()
    {
        var rows = Enumerable.Range(0, 100).Select(i => new CountedKey(i)).ToArray();
        var column = new DataGridTextColumn
        {
            Binding = nameof(CountedKey.Id), SortMemberPath = nameof(CountedKey.SortKey),
            SortDirection = DataGridSortDirection.Ascending,
        };
        var grid = Grid(rows, column);
        var h = new UIHarness(() => grid);
        Assert.All(rows, row => Assert.Equal(1, row.Reads));
        grid.SelectedIndex = 0;
        h.Frame();
        Assert.Same(rows[^1], grid.SelectedItem);
        column.SortMemberPath = null;
        h.Frame();
        Assert.Equal(99, grid.SelectedIndex);
        column.Comparer = Comparer<int>.Create((x, y) => y.CompareTo(x));
        h.Frame();
        Assert.Equal(0, grid.SelectedIndex);
        grid.Columns = new[] { new DataGridTextColumn { Binding = nameof(CountedKey.Id) } };
        h.Frame();
        Assert.Equal(99, grid.SelectedIndex);
    }

    [Fact]
    public void Collection_changes_and_replacement_invalidate_only_the_active_source()
    {
        var items = new ObservableCollection<Row> { new(4), new(2) };
        var grid = Grid(items, new DataGridTextColumn
        {
            Binding = nameof(Row.Id), SortDirection = DataGridSortDirection.Ascending,
        });
        var h = new UIHarness(() => grid);
        items.Add(new Row(1));
        items[0] = new Row(3);
        h.Frame();
        Assert.Equal(new[] { "1", "2", "3" }, GridTest.ColumnTexts(h, 0));
        var next = new CountedRows(new[] { new Row(7) });
        grid.ItemsSource = next;
        h.Frame();
        items.Clear();
        h.Frame();
        Assert.Equal(1, next.Enumerations);
        Assert.Equal("7", Assert.Single(GridTest.ColumnTexts(h, 0)));
    }

    [Fact]
    public void Equal_rows_retain_independent_selection_primary_and_current_after_reversal()
    {
        var a = new Row(1);
        var b = new Row(1);
        var c = new Row(2);
        Row[] rows = [a, b, c];
        var grid = Grid(rows);
        var h = new UIHarness(() => grid);
        grid.SelectAll();
        h.Frame();
        Array.Reverse(rows);
        grid.Refresh();
        h.Frame();
        Assert.Collection(grid.SelectedItems, x => Assert.Same(c, x), x => Assert.Same(b, x), x => Assert.Same(a, x));
        Assert.Same(a, grid.SelectedItem);
        Assert.Equal(2, grid.CurrentRowIndex);
    }

    [Fact]
    public void Swapping_only_equal_objects_and_deleting_one_does_not_steal_selection()
    {
        var a = new Row(1);
        var b = new Row(1);
        Row[] rows = [a, b];
        var grid = Grid(rows);
        grid.SelectedItem = b;
        var h = new UIHarness(() => grid);
        Assert.Equal(1, grid.SelectedIndex);
        Array.Reverse(rows);
        grid.Refresh();
        h.Frame();
        Assert.Equal(0, grid.SelectedIndex);
        Assert.Same(b, grid.SelectedItem);
        grid.ItemsSource = new[] { a };
        h.Frame();
        Assert.Empty(grid.SelectedItems);
    }

    [Fact]
    public void Repeated_references_and_nulls_preserve_occurrence_and_selection_on_growth()
    {
        var r = new Row(7);
        var grid = Grid(new Row?[] { r, null, r, null });
        var h = new UIHarness(() => grid);
        grid.SelectedIndex = 2;
        h.Frame();
        grid.ItemsSource = new Row?[] { null, r, null, new Row(5), r };
        h.Frame();
        Assert.Equal(4, grid.SelectedIndex);
        grid.SelectAll();
        h.Frame();
        grid.ItemsSource = new Row?[] { r, null, r, null, new Row(5) };
        h.Frame();
        Assert.Equal(5, grid.SelectedItems.Count);
        Assert.Equal(2, grid.SelectedIndex);
    }

    [Fact]
    public void Editing_a_sort_key_reorders_once_without_reading_the_source_again()
    {
        var row = new Row(2);
        var data = new CountedRows(new[] { new Row(1), row, new Row(3) });
        var grid = Grid(data, new DataGridTextColumn
        {
            Binding = nameof(Row.Rank), SortDirection = DataGridSortDirection.Ascending,
        });
        grid.SelectedItem = row;
        var h = new UIHarness(() => grid);
        Assert.True(grid.BeginEdit(1, 0));
        grid.SetEditText("4");
        Assert.True(grid.CommitEdit());
        h.Frame();
        Assert.Equal(new[] { "1", "3", "4" }, GridTest.ColumnTexts(h, 0));
        Assert.Same(row, grid.SelectedItem);
        Assert.Equal(2, grid.CurrentRowIndex);
        Assert.Equal(1, data.Enumerations);
    }

    [Fact]
    public void Stable_key_matches_replacement_instances_and_preserves_primary()
    {
        var grid = Grid(new[] { new Row(1), new Row(2), new Row(3) });
        grid.RowKey = item => ((Row)item!).Id;
        grid.SelectedIndex = 1;
        var h = new UIHarness(() => grid);
        grid.SelectAll();
        h.Frame();
        var replacement = new Row(2) { Rank = 99 };
        grid.ItemsSource = new[] { new Row(3), new Row(4), replacement };
        h.Frame();
        Assert.Equal(2, grid.SelectedItems.Count);
        Assert.Equal(2, grid.SelectedIndex);
        Assert.Same(replacement, grid.SelectedItem);
        Assert.Equal(2, grid.CurrentRowIndex);
    }

    [Fact]
    public void Controlled_item_and_index_use_the_last_request_across_reorders()
    {
        var a = new Row(1);
        var b = new Row(1);
        var grid = Grid(new[] { a, b });
        grid.IsSelectionControlled = true;
        grid.SelectedItem = b;
        var h = new UIHarness(() => grid);
        Assert.Same(b, grid.SelectedItem);
        grid.ItemsSource = new[] { b, a };
        h.Frame();
        Assert.Equal(0, grid.SelectedIndex);
        grid.SelectedIndex = 1;
        h.Frame();
        Assert.Same(a, grid.SelectedItem);
        grid.SelectedItem = null;
        h.Frame();
        Assert.Empty(grid.SelectedItems);
    }

    [Fact]
    public void Shift_selection_keeps_the_anchor_and_current_row_after_reverse()
    {
        var rows = Enumerable.Range(1, 4).Select(i => new Row(i)).ToArray();
        var grid = Grid(rows);
        grid.SelectionMode = SelectionMode.Extended;
        var h = new UIHarness(() => grid);
        h.Tab();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        h.Key(PhysicalKey.ArrowDown, "ArrowDown", KeyModifiers.Shift);
        Assert.Equal(2, grid.CurrentRowIndex);
        Array.Reverse(rows);
        grid.Refresh();
        h.Frame();
        Assert.Equal(1, grid.CurrentRowIndex);
        Assert.Same(rows[2], grid.SelectedItem);
        h.Key(PhysicalKey.ArrowUp, "ArrowUp", KeyModifiers.Shift);
        Assert.Equal(rows.Take(3), grid.SelectedItems.Cast<Row>());
    }

    sealed class TrackedRow(int id, Action compared)
    {
        public int Id => id;
        public override bool Equals(object? obj)
        {
            compared();
            return obj is TrackedRow row && row.Id == Id;
        }
        public override int GetHashCode() => Id;
    }

    [Fact]
    public void Full_selection_remap_does_not_perform_a_search_per_row()
    {
        const int n = 2000;
        int comparisons = 0;
        TrackedRow[] Rows() => Enumerable.Range(0, n).Select(i => new TrackedRow(i, () => comparisons++)).ToArray();
        var grid = Grid(Rows());
        var h = new UIHarness(() => grid);
        grid.SelectAll();
        h.Frame();
        grid.ItemsSource = Rows().Reverse().ToArray();
        comparisons = 0;
        h.Frame();
        Assert.Equal(n, grid.SelectedItems.Count);
        Assert.Equal(n - 1, grid.SelectedIndex);
        Assert.InRange(comparisons, 0, 8 * n);
    }

    [Fact]
    public void Auto_width_is_cached_across_viewport_updates_but_not_format_or_data_changes()
    {
        int calls = 0;
        var col = new DataGridTextColumn
        {
            Binding = nameof(Row.Id), Width = DataGridLength.Auto,
            Formatter = value => { calls++; return value!.ToString(); },
        };
        var grid = Grid(Enumerable.Range(1, 1000).Select(i => new Row(i)), col);
        var h = new UIHarness(() => grid);
        Assert.True(calls >= 1000);
        calls = 0;
        grid.SelectedIndex = 1;
        h.Frame();
        h.Wheel(GridTest.GridRoot(h).GetBoundingClientRect().Center, -500);
        Assert.InRange(calls, 0, 100);
        double previousWidth = col.ActualWidth;
        col.Formatter = value => "a much longer value: " + value;
        h.Frame();
        Assert.True(col.ActualWidth > previousWidth);
        double formattedWidth = col.ActualWidth;
        grid.ItemsSource = new[] { new Row(1) };
        h.Frame();
        Assert.True(col.ActualWidth < formattedWidth);
    }

    [Fact]
    public void Moving_an_edited_row_keeps_the_target_and_removing_it_cancels_editing()
    {
        var row = new Row(1);
        var items = new ObservableCollection<Row> { row, new(2) };
        var grid = Grid(items, new DataGridTextColumn { Binding = nameof(Row.Rank) });
        var h = new UIHarness(() => grid);
        Assert.True(grid.BeginEdit(0, 0));
        grid.SetEditText("5");
        items.Move(0, 1);
        h.Frame();
        Assert.Equal(1, grid.EditRowIndex);
        Assert.True(grid.CommitEdit());
        Assert.Equal(5, row.Rank);
        Assert.True(grid.BeginEdit(1, 0));
        items.RemoveAt(1);
        h.Frame();
        Assert.False(grid.IsEditing);
        Assert.False(grid.CommitEdit());
        Assert.Equal(2, items[0].Rank);
    }

    [Fact]
    public void Unselected_current_row_tracks_its_occurrence_and_falls_back_to_key()
    {
        var a = new Row(1);
        var b = new Row(2);
        var grid = Grid(new[] { a, a, b });
        grid.RowKey = item => ((Row)item!).Id;
        var h = new UIHarness(() => grid);
        h.Tab();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Empty(grid.SelectedItems);
        Assert.Equal(1, grid.CurrentRowIndex);
        grid.ItemsSource = new[] { b, a, a };
        h.Frame();
        Assert.Equal(2, grid.CurrentRowIndex);
        grid.ItemsSource = new[] { new Row(1), new Row(1), b };
        h.Frame();
        Assert.Equal(1, grid.CurrentRowIndex);
        Assert.Empty(grid.SelectedItems);
    }
}
