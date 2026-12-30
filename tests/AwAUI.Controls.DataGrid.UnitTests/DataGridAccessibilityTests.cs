using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.UI.Accessibility;

namespace AwAUI.Controls.DataGrid.UnitTests;

public class DataGridAccessibilityTests
{
    sealed record Person(string Name, int Age, string Role);

    static List<Person> People() =>
    [
        new("Alice", 30, "Engineer"),
        new("Bob", 25, "Designer"),
        new("Cara", 41, "Manager"),
    ];

    static DataGrid CreateGrid(List<Person> people, Func<object?, string?>? rowAriaLabel = null) => new()
    {
        Style = "height:200px;width:500px;",
        ItemsSource = people,
        RowHeight = 24,
        HeaderHeight = 24,
        IsReadOnly = true,
        RowAriaLabel = rowAriaLabel,
        Columns =
        [
            DataGridTextColumn.Create<Person, string>("Name", p => p.Name),
            DataGridTextColumn.Create<Person, int>("Age", p => p.Age),
            DataGridTextColumn.Create<Person, string>("Role", p => p.Role),
        ],
    };

    static AccessibilityNode? FocusedNode(AccessibilityTree tree) =>
        tree.Nodes.FirstOrDefault(n => (n.State & AccessibilityState.Focused) != 0);

    [Fact]
    public void Current_row_receives_accessibility_focus_and_cells_and_rows_expose_names()
    {
        // Issue #321: screen readers see the current row as the focused accessibility node via aria-activedescendant,
        // and both rows and cells expose meaningful accessible names.
        var grid = CreateGrid(People());
        var h = new UIHarness(() => grid);
        var tree = h.Root.Accessibility;
        _ = tree.Root;
        tree.ClearEvents();

        h.Click(GridTest.RowCells(h, 0)[0]);

        var gridEl = GridTest.GridRoot(h);
        var row0El = GridTest.Rows(h)[0];
        string row0Id = row0El.Id!;
        Assert.Same(gridEl, h.Focused);
        Assert.False(string.IsNullOrEmpty(row0Id));
        Assert.Equal(row0Id, gridEl.GetAttribute("aria-activedescendant"));

        var focused0 = FocusedNode(tree);
        Assert.NotNull(focused0);
        Assert.Equal(row0Id, focused0!.Id);
        Assert.Equal("row", focused0.Role);
        Assert.True(focused0.State.HasFlag(AccessibilityState.Focused));
        Assert.True(focused0.State.HasFlag(AccessibilityState.Selected));
        Assert.Contains("Alice", focused0.Name);
        Assert.Contains("30", focused0.Name);
        Assert.Contains("Engineer", focused0.Name);

        // Cells expose their text as their accessible name.
        var row0Cells = focused0.Children.Where(c => c.Role == "gridcell").ToList();
        Assert.Equal(new[] { "Alice", "30", "Engineer" }, row0Cells.Select(c => c.Name).ToArray());

        // Grid itself does not shadow the active descendant's accessibility focus.
        var gridNode = tree.FindByRole("grid").Single();
        Assert.False(gridNode.State.HasFlag(AccessibilityState.Focused));
        Assert.Equal(row0Id, gridNode.ActiveDescendant);

        // ArrowDown moves accessibility focus to row 1 and emits FocusChangedAccessibilityEvent.
        tree.ClearEvents();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");

        var row1El = GridTest.Rows(h)[1];
        Assert.Equal(row1El.Id, gridEl.GetAttribute("aria-activedescendant"));
        var focusEvent = Assert.Single(tree.RecentEvents.OfType<FocusChangedAccessibilityEvent>());
        Assert.Equal(row0Id, focusEvent.PreviousNodeId);
        Assert.Equal(row1El.Id, focusEvent.NodeId);

        var focused1 = FocusedNode(tree);
        Assert.NotNull(focused1);
        Assert.Equal(row1El.Id, focused1!.Id);
        Assert.Equal("row", focused1.Role);
        Assert.Contains("Bob", focused1.Name);
        Assert.True(focused1.State.HasFlag(AccessibilityState.Selected));
    }

    [Fact]
    public void RowAriaLabel_customizes_the_accessible_name_of_each_row()
    {
        var grid = CreateGrid(People(), item => item is Person p ? $"{p.Name}, {p.Role} ({p.Age})" : null);
        var h = new UIHarness(() => grid);

        h.Click(GridTest.RowCells(h, 1)[0]);

        var tree = h.Root.Accessibility;
        var focused = FocusedNode(tree);
        Assert.NotNull(focused);
        Assert.Equal("row", focused!.Role);
        Assert.Equal("Bob, Designer (25)", focused.Name);

        var cells = focused.Children.Where(c => c.Role == "gridcell").ToList();
        Assert.Equal(new[] { "Bob", "25", "Designer" }, cells.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void Tab_leaving_grid_preserves_325_and_moves_accessibility_focus_to_next_control()
    {
        var grid = CreateGrid(People());
        var h = new UIHarness(() => new Div
        {
            Children =
            {
                new Button { Id = "before", Children = ["Before"] },
                grid,
                new Button { Id = "after", Children = ["After"] },
            },
        });
        var tree = h.Root.Accessibility;

        h.Root.FocusManager.Focus(h.ById("before"));
        h.Tab();
        Assert.Same(GridTest.GridRoot(h), h.Focused);

        // Jump to the last cell (row 2, col 2): row 2 has accessibility focus.
        h.Key(PhysicalKey.End, "End", Shortcuts.PrimaryModifier);
        Assert.Equal(2, grid.CurrentRowIndex);
        Assert.Equal(2, grid.CurrentColumnIndex);
        Assert.Equal(GridTest.Rows(h)[2].Id, FocusedNode(tree)?.Id);

        // Pressing Tab at the last cell leaves the grid (#325) and moves accessibility focus to #after.
        h.Tab();
        Assert.Equal("after", h.Focused?.Id);
        Assert.Equal("after", FocusedNode(tree)?.Id);
    }

    [Fact]
    public void Virtualized_grid_clears_dangling_activedescendant_when_current_row_scrolls_away()
    {
        var people = Enumerable.Range(0, 200).Select(i => new Person($"User {i}", 20 + (i % 50), "Member")).ToList();
        var grid = CreateGrid(people);
        grid.Overscan = 0;
        grid.RecycleRows = true;
        var h = new UIHarness(() => grid);

        h.Click(GridTest.RowCells(h, 0)[0]);
        var gridEl = GridTest.GridRoot(h);
        var tree = h.Root.Accessibility;
        Assert.Equal("row", FocusedNode(tree)?.Role);
        Assert.Contains("User 0", FocusedNode(tree)?.Name);

        // Scroll far enough that row 0 is recycled away.
        gridEl.ScrollController!.JumpTo(new Point(0, 24 * 60));
        h.Frame();

        // No dangling aria-activedescendant; focus falls back cleanly to the grid container.
        Assert.Null(gridEl.GetAttribute("aria-activedescendant"));
        Assert.Equal("grid", FocusedNode(tree)?.Role);

        // Clicking a newly realized row transfers accessibility focus to that row.
        var visibleRow = GridTest.Rows(h)[1];
        int visibleIdx = GridTest.RowIndex(visibleRow);
        h.Click(GridTest.RowCells(h, 1)[0]);

        var focused = FocusedNode(tree);
        Assert.NotNull(focused);
        Assert.Equal("row", focused!.Role);
        Assert.Contains($"User {visibleIdx}", focused.Name);
        Assert.Equal(visibleRow.Id, gridEl.GetAttribute("aria-activedescendant"));
    }
}
