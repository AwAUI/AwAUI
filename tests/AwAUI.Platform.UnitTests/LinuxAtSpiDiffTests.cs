using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

/// <summary>按 Version 比较两版语义快照，产出 AT-SPI 事件（X11 / Wayland 共用），以及事件信号体的布局。</summary>
public class LinuxAtSpiDiffTests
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

    static T Single<T>(IReadOnlyList<LinuxAtSpiEvent> events) where T : LinuxAtSpiEvent =>
        Assert.Single(events.OfType<T>());

    [Fact]
    public void First_snapshot_or_same_version_produces_no_events()
    {
        var snapshot = Snapshot(1, Node("root", "root", children: "a"), Node("a", parent: "root"));
        Assert.Empty(LinuxAtSpiDiff.Compute(null, snapshot));
        Assert.Empty(LinuxAtSpiDiff.Compute(snapshot, snapshot));
    }

    [Fact]
    public void State_transition_emits_state_changed_and_focus_event()
    {
        var before = Snapshot(1, Node("root", "root", children: "a"), Node("a", parent: "root", states: new[] { "focused" }));
        var after = Snapshot(2, Node("root", "root", children: "a"),
            Node("a", parent: "root", states: new[] { "focused", "checked" }));

        var events = LinuxAtSpiDiff.Compute(before, after);
        var stateEvents = events.OfType<LinuxAtSpiStateChangedEvent>().ToList();
        Assert.Contains(stateEvents, e => e.StateBit == LinuxAtSpiStates.Checked && e.StateValue);
        Assert.Contains(stateEvents, e => e.StateBit == LinuxAtSpiStates.Checkable && e.StateValue);
        Assert.DoesNotContain(events, e => e is LinuxAtSpiFocusEvent);

        var unfocused = Snapshot(3, Node("root", "root", children: "a"), Node("a", parent: "root"));
        var focused = Snapshot(4, Node("root", "root", children: "a"), Node("a", parent: "root", states: new[] { "focused" }));
        var focusEvents = LinuxAtSpiDiff.Compute(unfocused, focused);
        Assert.Single(focusEvents.OfType<LinuxAtSpiFocusEvent>());
        Assert.Contains(focusEvents.OfType<LinuxAtSpiStateChangedEvent>(), e => e.StateBit == LinuxAtSpiStates.Focused && e.StateValue);
    }

    [Fact]
    public void Child_additions_and_removals_target_the_parent()
    {
        var before = Snapshot(1, Node("root", "root", children: new[] { "a" }), Node("a", parent: "root"));
        var after = Snapshot(2, Node("root", "root", children: new[] { "a", "b" }),
            Node("a", parent: "root"), Node("b", parent: "root"));

        var add = Single<LinuxAtSpiChildrenChangedEvent>(LinuxAtSpiDiff.Compute(before, after));
        Assert.Equal("root", add.NodeId);
        Assert.Equal("b", add.ChildId);
        Assert.True(add.Added);
        Assert.Equal(1, add.Index);

        var remove = Single<LinuxAtSpiChildrenChangedEvent>(LinuxAtSpiDiff.Compute(after, before));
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

        var children = LinuxAtSpiDiff.Compute(before, after)
            .OfType<LinuxAtSpiChildrenChangedEvent>().ToList();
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
        var events = LinuxAtSpiDiff.Compute(before, after);
        Assert.Contains(events.OfType<LinuxAtSpiPropertyChangedEvent>(), e => e.Property == "accessible-name" && e.Value == "New");
        Assert.Contains(events.OfType<LinuxAtSpiPropertyChangedEvent>(), e => e.Property == "accessible-value" && e.Value == "2");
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

        var events = LinuxAtSpiDiff.Compute(before, after);
        // "abc" → "abd"：先删除 "c"，再插入 "d"，都在偏移 2
        var changes = events.OfType<LinuxAtSpiTextChangedEvent>().ToList();
        Assert.Equal(2, changes.Count);
        Assert.Equal(new LinuxAtSpiTextChangedEvent("edit", false, 2, "c"), changes[0]);
        Assert.Equal(new LinuxAtSpiTextChangedEvent("edit", true, 2, "d"), changes[1]);

        var caret = Single<LinuxAtSpiTextCaretMovedEvent>(events);
        Assert.Equal(3, caret.Index);
    }

    [Theory]
    [InlineData("hello", "hello world", 5, "", " world")]   // 末尾插入
    [InlineData("hello world", "hello", 5, " world", "")]   // 末尾删除
    [InlineData("abcdef", "abXYef", 2, "cd", "XY")]         // 中间替换
    [InlineData("aaa", "aa", 2, "a", "")]                   // 重复字符：前缀优先，后缀不与前缀重叠
    [InlineData("", "new", 0, "", "new")]
    [InlineData("x\U0001F600y", "x\U0001F601y", 1, "\U0001F600", "\U0001F601")] // 只差低代理：整个代理对都算改动
    [InlineData("x\U0001F600", "x\U00010600", 1, "\U0001F600", "\U00010600")]   // 低代理相同、高代理不同
    [InlineData("\U0001F600ab", "\U0001F600ac", 2, "b", "c")]                    // 起点按码位计：代理对算一个字符（UTF-16 下标为 3）
    [InlineData("\U0001F600\U0001F601x", "\U0001F600x", 1, "\U0001F601", "")]     // 删除整个代理对
    public void Text_edit_is_the_replaced_span_between_common_prefix_and_suffix(
        string before, string after, int start, string removed, string inserted)
    {
        Assert.Equal((start, removed, inserted), LinuxAtSpiDiff.TextEdit(before, after));
    }

    [Fact]
    public void Text_and_caret_events_use_code_point_offsets()
    {
        // "\U0001F600ab|" → "\U0001F600abc|"：插入点与光标都按码位计（UTF-16 下标分别是 4 和 5）
        var before = Snapshot(1, Node("root", "root", children: "edit"),
            Node("edit", "textbox", parent: "root",
                text: new AccessibilityTextSnapshot { Value = "\U0001F600ab", SelectionFocus = 4 }));
        var after = Snapshot(2, Node("root", "root", children: "edit"),
            Node("edit", "textbox", parent: "root",
                text: new AccessibilityTextSnapshot { Value = "\U0001F600abc", SelectionFocus = 5 }));

        var events = LinuxAtSpiDiff.Compute(before, after);
        Assert.Equal(new LinuxAtSpiTextChangedEvent("edit", true, 3, "c"), Single<LinuxAtSpiTextChangedEvent>(events));
        Assert.Equal(4, Single<LinuxAtSpiTextCaretMovedEvent>(events).Index);
    }

    [Fact]
    public void Live_region_changes_emit_an_announcement_with_politeness()
    {
        var before = Snapshot(1, Node("root", "root", children: "status"),
            Node("status", "status", parent: "root", name: "Ready", live: AccessibilityPoliteness.Polite));
        var after = Snapshot(2, Node("root", "root", children: "status"),
            Node("status", "status", parent: "root", name: "Done", live: AccessibilityPoliteness.Assertive));

        var events = LinuxAtSpiDiff.Compute(before, after);
        var announcement = Single<LinuxAtSpiAnnouncementEvent>(events);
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
        Assert.Empty(LinuxAtSpiDiff.Compute(before, after));
    }

    [Fact]
    public void New_nodes_in_an_existing_tree_report_focus_and_live_content()
    {
        var before = Snapshot(1, Node("root", "root", children: "a"), Node("a", parent: "root"));
        var after = Snapshot(2, Node("root", "root", children: new[] { "a", "dlg" }), Node("a", parent: "root"),
            Node("dlg", "dialog", parent: "root", children: "ok"),
            Node("ok", parent: "dlg", states: new[] { "focused" }),
            Node("toast", "alert", parent: "dlg", name: "Saved", live: AccessibilityPoliteness.Assertive));

        var events = LinuxAtSpiDiff.Compute(before, after);
        Assert.Equal("ok", Single<LinuxAtSpiFocusEvent>(events).NodeId);
        var announcement = Single<LinuxAtSpiAnnouncementEvent>(events);
        Assert.Equal("Saved", announcement.Value);
        Assert.Equal(AccessibilityPoliteness.Assertive, announcement.Politeness);
        // 新子树只在顶层报一次结构变化
        Assert.Equal("dlg", Single<LinuxAtSpiChildrenChangedEvent>(events).ChildId);
    }

    [Fact]
    public void Event_signals_put_state_values_and_indices_in_detail1()
    {
        static (string Minor, int Detail1, int Detail2, LinuxDBusValue Any) Body(LinuxDBusMessage m)
        {
            m.Serial = 1;
            var decoded = LinuxDBusWire.Decode(LinuxDBusWire.Encode(m));
            Assert.Equal("siiva{sv}", decoded.BodySignature);
            return (decoded.Body[0].AsString(), decoded.Body[1].AsInt32(), decoded.Body[2].AsInt32(), decoded.Body[3].Inner!);
        }

        var state = LinuxAtSpiSignals.Build(new LinuxAtSpiStateChangedEvent("b", LinuxAtSpiStates.Checked, true), "root", ":1.5");
        Assert.Equal(LinuxAtSpiInterfaces.EventObject, state.Interface);
        Assert.Equal("StateChanged", state.Member);
        Assert.Equal(LinuxAtSpiPaths.ForNode("b", "root"), state.Path);
        var sb = Body(state);
        Assert.Equal(("checked", 1, 0), (sb.Minor, sb.Detail1, sb.Detail2));

        var children = Body(LinuxAtSpiSignals.Build(new LinuxAtSpiChildrenChangedEvent("root", "c", true, 2), "root", ":1.5"));
        Assert.Equal(("add", 2, 0), (children.Minor, children.Detail1, children.Detail2));
        Assert.Equal(":1.5", children.Any.Items[0].AsString());
        Assert.Equal(LinuxAtSpiPaths.ForNode("c", "root"), children.Any.Items[1].AsString());

        var caret = Body(LinuxAtSpiSignals.Build(new LinuxAtSpiTextCaretMovedEvent("t", 4), "root", ":1.5"));
        Assert.Equal(4, caret.Detail1);
        var inserted = Body(LinuxAtSpiSignals.Build(new LinuxAtSpiTextChangedEvent("t", true, 2, "abc"), "root", ":1.5"));
        Assert.Equal(("insert", 2, 3, "abc"), (inserted.Minor, inserted.Detail1, inserted.Detail2, inserted.Any.AsString()));
        var deleted = Body(LinuxAtSpiSignals.Build(new LinuxAtSpiTextChangedEvent("t", false, 0, "xy"), "root", ":1.5"));
        Assert.Equal(("delete", 0, 2, "xy"), (deleted.Minor, deleted.Detail1, deleted.Detail2, deleted.Any.AsString()));
        // detail2 是码位数：两个 emoji 占 4 个 UTF-16 码元，但只是 2 个字符
        var emoji = Body(LinuxAtSpiSignals.Build(new LinuxAtSpiTextChangedEvent("t", true, 1, "\U0001F600\U0001F601"), "root", ":1.5"));
        Assert.Equal(("insert", 1, 2), (emoji.Minor, emoji.Detail1, emoji.Detail2));
        var prop = Body(LinuxAtSpiSignals.Build(new LinuxAtSpiPropertyChangedEvent("t", "accessible-name", "N"), "root", ":1.5"));
        Assert.Equal(("accessible-name", "N"), (prop.Minor, prop.Any.AsString()));
        var announce = Body(LinuxAtSpiSignals.Build(new LinuxAtSpiAnnouncementEvent("t", "Hi", AccessibilityPoliteness.Polite), "root", ":1.5"));
        Assert.Equal(("polite", "Hi"), (announce.Minor, announce.Any.AsString()));

        var focus = LinuxAtSpiSignals.Build(new LinuxAtSpiFocusEvent("root"), "root", ":1.5");
        Assert.Equal(LinuxAtSpiInterfaces.EventFocus, focus.Interface);
        Assert.Equal(LinuxAtSpiPaths.Window, focus.Path);
    }
}
