using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>按 Version 比较两版语义快照，产出 AT-SPI 事件。</summary>
public class X11AccessibilityDiffTests
{
    static AccessibilityNodeSnapshot Node(string id, string role = "button", string? parent = null,
        string? name = null, string[]? states = null, string? value = null,
        AccessibilityTextSnapshot? text = null, AccessibilityPoliteness live = AccessibilityPoliteness.Off,
        params string[] children) =>
        new AccessibilityNodeSnapshot
        {
            Id = id,
            Role = role,
            ParentId = parent,
            Name = name,
            Value = value,
            States = states ?? Array.Empty<string>(),
            Text = text,
            LiveRegion = live,
            ChildIds = children,
        };

    static AccessibilitySnapshot Snapshot(long version, params AccessibilityNodeSnapshot[] nodes) =>
        new AccessibilitySnapshot
        {
            Version = version,
            RootId = "root",
            Nodes = nodes,
        };

    static X11AccessibilityEvent Single(IReadOnlyList<X11AccessibilityEvent> events, X11AccessibilityEventKind kind) =>
        Assert.Single(events, e => e.Kind == kind);

    [Fact]
    public void First_snapshot_or_same_version_produces_no_events()
    {
        var snapshot = Snapshot(1, Node("root", "root", children: "a"), Node("a", parent: "root"));
        Assert.Empty(X11AccessibilityDiff.Compute(null, snapshot));
        Assert.Empty(X11AccessibilityDiff.Compute(snapshot, snapshot));
    }

    [Fact]
    public void State_transition_emits_state_changed_and_focus_event()
    {
        var before = Snapshot(1, Node("root", "root", children: "a"), Node("a", parent: "root", states: new[] { "focused" }));
        var after = Snapshot(2, Node("root", "root", children: "a"),
            Node("a", parent: "root", states: new[] { "focused", "checked" }));

        var events = X11AccessibilityDiff.Compute(before, after);
        var stateEvents = events.Where(e => e.Kind == X11AccessibilityEventKind.StateChanged).ToList();
        Assert.Contains(stateEvents, e => e.StateBit == X11AccessibilityStates.Checked && e.StateValue);
        Assert.Contains(stateEvents, e => e.StateBit == X11AccessibilityStates.Checkable && e.StateValue);
        Assert.DoesNotContain(events, e => e.Kind == X11AccessibilityEventKind.Focus);

        var unfocused = Snapshot(3, Node("root", "root", children: "a"), Node("a", parent: "root"));
        var focused = Snapshot(4, Node("root", "root", children: "a"), Node("a", parent: "root", states: new[] { "focused" }));
        var focusEvents = X11AccessibilityDiff.Compute(unfocused, focused);
        Assert.Single(focusEvents, e => e.Kind == X11AccessibilityEventKind.Focus);
        Assert.Contains(focusEvents, e => e.Kind == X11AccessibilityEventKind.StateChanged
            && e.StateBit == X11AccessibilityStates.Focused && e.StateValue);
    }

    [Fact]
    public void Child_additions_and_removals_target_the_parent()
    {
        var before = Snapshot(1, Node("root", "root", children: new[] { "a" }), Node("a", parent: "root"));
        var after = Snapshot(2, Node("root", "root", children: new[] { "a", "b" }),
            Node("a", parent: "root"), Node("b", parent: "root"));

        var add = Single(X11AccessibilityDiff.Compute(before, after), X11AccessibilityEventKind.ChildrenChanged);
        Assert.Equal("root", add.NodeId);
        Assert.Equal("b", add.ChildId);
        Assert.True(add.Added);
        Assert.Equal(1, add.Index);

        var remove = Single(X11AccessibilityDiff.Compute(after, before), X11AccessibilityEventKind.ChildrenChanged);
        Assert.Equal("root", remove.NodeId);
        Assert.Equal("b", remove.ChildId);
        Assert.False(remove.Added);
        Assert.Equal(1, remove.Index);
    }

    [Fact]
    public void Children_of_a_new_parent_do_not_duplicate_the_subtree_event()
    {
        var before = Snapshot(1, Node("root", "root", children: "a"), Node("a", parent: "root"));
        var after = Snapshot(2, Node("root", "root", children: new[] { "a", "panel" }),
            Node("a", parent: "root"), Node("panel", "group", parent: "root", children: "child"),
            Node("child", parent: "panel"));

        var children = X11AccessibilityDiff.Compute(before, after)
            .Where(e => e.Kind == X11AccessibilityEventKind.ChildrenChanged).ToList();
        Assert.Single(children);
        Assert.Equal("panel", children[0].ChildId);
    }

    [Fact]
    public void Name_description_and_value_changes_emit_property_change()
    {
        var before = Snapshot(1, Node("root", "root", children: "a"),
            Node("a", parent: "root", name: "Old", value: "1"));
        var after = Snapshot(2, Node("root", "root", children: "a"),
            Node("a", parent: "root", name: "New", value: "2"));
        var events = X11AccessibilityDiff.Compute(before, after);
        Assert.Contains(events, e => e.Kind == X11AccessibilityEventKind.PropertyChanged
            && e.Property == "accessible-name" && e.Value == "New");
        Assert.Contains(events, e => e.Kind == X11AccessibilityEventKind.PropertyChanged
            && e.Property == "accessible-value" && e.Value == "2");
    }

    [Fact]
    public void Text_content_and_caret_changes_emit_text_events()
    {
        var before = Snapshot(1, Node("root", "root", children: "edit"),
            Node("edit", "textbox", parent: "root",
                text: new AccessibilityTextSnapshot { Value = "abc", SelectionFocus = 1 }));
        var after = Snapshot(2, Node("root", "root", children: "edit"),
            Node("edit", "textbox", parent: "root",
                text: new AccessibilityTextSnapshot { Value = "abd", SelectionFocus = 3 }));

        var events = X11AccessibilityDiff.Compute(before, after);
        var changed = Single(events, X11AccessibilityEventKind.TextChanged);
        Assert.Equal("edit", changed.NodeId);
        Assert.Equal(2, changed.Index);
        Assert.Equal("abd", changed.Value);

        var caret = Single(events, X11AccessibilityEventKind.TextCaretMoved);
        Assert.Equal(3, caret.Index);
    }

    [Fact]
    public void Live_region_changes_emit_an_announcement_with_politeness()
    {
        var before = Snapshot(1, Node("root", "root", children: "status"),
            Node("status", "status", parent: "root", name: "Ready", live: AccessibilityPoliteness.Polite));
        var after = Snapshot(2, Node("root", "root", children: "status"),
            Node("status", "status", parent: "root", name: "Done", live: AccessibilityPoliteness.Assertive));

        var events = X11AccessibilityDiff.Compute(before, after);
        var announcement = Single(events, X11AccessibilityEventKind.Announcement);
        Assert.Equal("Done", announcement.Value);
        Assert.Equal(AccessibilityPoliteness.Assertive, announcement.Politeness);
    }

    [Fact]
    public void Live_region_without_content_changes_stays_silent()
    {
        var before = Snapshot(1, Node("root", "root", children: "status"),
            Node("status", "status", parent: "root", name: "Ready", live: AccessibilityPoliteness.Polite));
        var after = Snapshot(2, Node("root", "root", children: "status"),
            Node("status", "status", parent: "root", name: "Ready", live: AccessibilityPoliteness.Polite));
        Assert.Empty(X11AccessibilityDiff.Compute(before, after));
    }
}
