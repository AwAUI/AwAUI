using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Controls.UnitTests.Integration;

public sealed class ReorderTests
{
    [Fact]
    public void List_reorders_only_on_drop_and_clears_the_insertion_marker_on_escape()
    {
        var changes = new List<ReorderRequest<int>>();
        var h = new UIHarness(() => new ListBox { ItemsSource = new[] { "One", "Two", "Three" }, OnReorder = changes.Add },
            ".aw-listbox-item { height: 40px; width: 200px; }");
        var rows = h.FindAll(e => e.Role == Role.Option);
        var first = rows[0].GetBoundingClientRect().Center;
        var last = rows[2].GetBoundingClientRect();
        var after = new Point(last.Center.X, last.Bottom - 4);
        h.Click(rows[0]);
        Assert.Empty(changes);
        h.PointerDown(first);
        h.PointerMove(after);
        Assert.Equal("bottom", rows[2].GetAttribute("data-drop-position"));
        h.Key(PhysicalKey.Escape);
        Assert.Null(rows[2].GetAttribute("data-drop-position"));
        h.PointerUp(after);
        Assert.Empty(changes);
        h.PointerDown(first);
        h.PointerMove(after);
        h.PointerUp(after);
        Assert.Equal(new ReorderRequest<int>(0, 2, DropPosition.After), Assert.Single(changes));
        Assert.Null(rows[2].GetAttribute("data-drop-position"));
    }

    [Fact]
    public void Tree_can_reparent_but_cannot_drop_on_a_descendant()
    {
        var changes = new List<ReorderRequest<object>>();
        var h = new UIHarness(() => new TreeView
        {
            Items = [new("a", "A", [new("b", "B")]), new("c", "C")],
            DefaultExpandedKeys = ["a"], OnReorder = changes.Add,
        }, "[part=row] { height: 40px; width: 200px; display: flex; }");
        var rows = h.FindAll(e => e.GetAttribute("part") == "row");
        var a = rows[0].GetBoundingClientRect().Center;
        var b = rows[1].GetBoundingClientRect().Center;
        var c = rows[2].GetBoundingClientRect().Center;
        h.PointerDown(a);
        h.PointerMove(b);
        h.PointerUp(b);
        Assert.Empty(changes);
        h.PointerDown(c);
        h.PointerMove(b);
        h.PointerUp(b);
        Assert.Equal(new ReorderRequest<object>("c", "b", DropPosition.Inside), Assert.Single(changes));
    }

    [Fact]
    public void Tabs_distinguish_reordering_detach_and_cancellation()
    {
        var moves = new List<ReorderRequest<int>>();
        var detached = new List<int>();
        var h = new UIHarness(() => new TabControl
        {
            Items = [new("A", null), new("B", null)],
            OnReorder = moves.Add, OnTabDetachRequested = (i, _) => detached.Add(i),
        }, "[part=tab-list] { display:flex; height:40px; } [part=tab] { width:120px; height:40px; }");
        var tabs = h.FindAll(e => e.Role == Role.Tab);
        var a = tabs[0].GetBoundingClientRect().Center;
        var b = tabs[1].GetBoundingClientRect().Center;
        var outside = new Point(a.X, 160);
        h.PointerDown(a);
        h.PointerMove(b);
        h.PointerUp(b);
        Assert.Equal(new ReorderRequest<int>(0, 1, DropPosition.After), Assert.Single(moves));
        h.PointerDown(b);
        h.PointerMove(outside);
        h.Key(PhysicalKey.Escape);
        h.PointerUp(outside);
        Assert.Empty(detached);
        h.PointerDown(b);
        h.PointerMove(outside);
        h.PointerUp(outside);
        Assert.Equal(1, Assert.Single(detached));
        var beyondWindow = new Point(-30, 80);
        h.PointerDown(a);
        h.PointerMove(outside);
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Leave, PointerType.Mouse, 1,
            beyondWindow, PointerButtons.None, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromSeconds(1)));
        Assert.Single(detached);
        h.PointerUp(beyondWindow);
        Assert.Equal(new[] { 1, 0 }, detached);
        Assert.False(h.Root.Input.HasActivePointers);
    }
}
