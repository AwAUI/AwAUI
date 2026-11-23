using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary>AT-SPI 事件的种类（桥据此选择接口 / 成员 / 载荷）。</summary>
internal enum X11AccessibilityEventKind
{
    StateChanged,
    ChildrenChanged,
    PropertyChanged,
    TextChanged,
    TextCaretMoved,
    Focus,
    Announcement,
}

/// <summary>一版快照相对上一版产生的一条 AT-SPI 事件。</summary>
internal sealed class X11AccessibilityEvent
{
    public X11AccessibilityEventKind Kind { get; set; }

    /// <summary>事件源节点（ChildrenChanged 时是父节点）。</summary>
    public string NodeId { get; set; } = "";

    /// <summary>ChildrenChanged 时新增 / 移除的子节点。</summary>
    public string? ChildId { get; set; }

    /// <summary>ChildrenChanged 是新增（true）还是移除。</summary>
    public bool Added { get; set; }

    /// <summary>ChildrenChanged 的子节点下标；TextChanged / TextCaretMoved 的偏移。</summary>
    public int Index { get; set; }

    /// <summary>StateChanged 的状态位（<see cref="X11AccessibilityStates"/>）。</summary>
    public int StateBit { get; set; }

    /// <summary>StateChanged 后的位值（<c>enabled</c> 的变体用它表达 true/false）。</summary>
    public bool StateValue { get; set; }

    /// <summary>PropertyChanged 的属性名（<c>accessible-name</c> 等）。</summary>
    public string? Property { get; set; }

    /// <summary>属性新值 / 播报文本 / 变化后的文本。</summary>
    public string? Value { get; set; }

    /// <summary>实时区域播报优先级。</summary>
    public AccessibilityPoliteness Politeness { get; set; }
}

/// <summary>
/// 按 <see cref="AccessibilitySnapshot.Version"/> 比较两版快照，产出 AT-SPI 事件：
/// 结构增删、状态位、名称 / 描述 / 值、文本与光标、焦点、实时区域播报。纯逻辑，单测覆盖。
/// </summary>
internal static class X11AccessibilityDiff
{
    public static IReadOnlyList<X11AccessibilityEvent> Compute(AccessibilitySnapshot? previous,
        AccessibilitySnapshot? current)
    {
        var events = new List<X11AccessibilityEvent>();
        if (current is null) return events;
        if (previous is null || previous.Version == current.Version) return events;

        var before = new Dictionary<string, AccessibilityNodeSnapshot>(StringComparer.Ordinal);
        for (int i = 0; i < previous.Nodes.Count; i++)
            before[previous.Nodes[i].Id] = previous.Nodes[i];
        var after = new Dictionary<string, AccessibilityNodeSnapshot>(StringComparer.Ordinal);
        for (int i = 0; i < current.Nodes.Count; i++)
            after[current.Nodes[i].Id] = current.Nodes[i];

        AddChildrenChanged(events, before, after, added: true);
        AddChildrenChanged(events, before, after, added: false);

        for (int i = 0; i < current.Nodes.Count; i++)
        {
            var node = current.Nodes[i];
            if (!before.TryGetValue(node.Id, out var old)) continue;
            AddStateChanges(events, old, node);
            AddPropertyChanges(events, old, node);
            AddTextEvents(events, old, node);
            AddAnnouncement(events, old, node);
        }
        return events;
    }

    static void AddChildrenChanged(List<X11AccessibilityEvent> events,
        Dictionary<string, AccessibilityNodeSnapshot> before,
        Dictionary<string, AccessibilityNodeSnapshot> after, bool added)
    {
        var source = added ? after : before;
        foreach (var pair in source)
        {
            if (added ? before.ContainsKey(pair.Key) : after.ContainsKey(pair.Key)) continue;
            var node = pair.Value;
            if (node.ParentId is not string parentId) continue;
            if (added && !before.ContainsKey(parentId)) continue; // 整棵新子树的顶层事件已覆盖
            if (!after.ContainsKey(parentId)) continue;          // 父节点也一起消失：顶层事件已覆盖
            var parent = added ? after[parentId] : before[parentId];
            int index = IndexOf(parent.ChildIds, node.Id);
            if (index < 0) continue;
            events.Add(new X11AccessibilityEvent
            {
                Kind = X11AccessibilityEventKind.ChildrenChanged,
                NodeId = parentId,
                ChildId = node.Id,
                Added = added,
                Index = index,
            });
        }
    }

    static void AddStateChanges(List<X11AccessibilityEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        var oldStates = X11AccessibilityMapping.States(before);
        var newStates = X11AccessibilityMapping.States(after);
        if (oldStates == newStates) return;
        for (int bit = 1; bit < 64; bit++)
        {
            if (!X11AccessibilityStates.IsValid(bit)) continue;
            bool was = oldStates.IsSet(bit);
            bool now = newStates.IsSet(bit);
            if (was == now) continue;
            events.Add(new X11AccessibilityEvent
            {
                Kind = X11AccessibilityEventKind.StateChanged,
                NodeId = after.Id,
                StateBit = bit,
                StateValue = now,
            });
        }
        if (!oldStates.IsSet(X11AccessibilityStates.Focused) && newStates.IsSet(X11AccessibilityStates.Focused))
        {
            events.Add(new X11AccessibilityEvent
            {
                Kind = X11AccessibilityEventKind.Focus,
                NodeId = after.Id,
            });
        }
    }

    static void AddPropertyChanges(List<X11AccessibilityEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        if (!string.Equals(before.Name ?? "", after.Name ?? "", StringComparison.Ordinal))
            AddProperty(events, after.Id, "accessible-name", after.Name ?? "");
        if (!string.Equals(before.Description ?? "", after.Description ?? "", StringComparison.Ordinal))
            AddProperty(events, after.Id, "accessible-description", after.Description ?? "");
        string oldValue = X11AccessibilityMapping.TextValue(before);
        string newValue = X11AccessibilityMapping.TextValue(after);
        if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            AddProperty(events, after.Id, "accessible-value", newValue);
    }

    static void AddTextEvents(List<X11AccessibilityEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        if (after.Text is null) return;
        string oldText = before.Text?.Value ?? "";
        string newText = after.Text.Value;
        if (!string.Equals(oldText, newText, StringComparison.Ordinal))
        {
            int offset = 0;
            int common = Math.Min(oldText.Length, newText.Length);
            while (offset < common && oldText[offset] == newText[offset]) offset++;
            events.Add(new X11AccessibilityEvent
            {
                Kind = X11AccessibilityEventKind.TextChanged,
                NodeId = after.Id,
                Index = offset,
                Value = newText,
            });
        }
        int oldCaret = CaretOffset(before.Text);
        int newCaret = CaretOffset(after.Text);
        if (oldCaret != newCaret)
        {
            events.Add(new X11AccessibilityEvent
            {
                Kind = X11AccessibilityEventKind.TextCaretMoved,
                NodeId = after.Id,
                Index = newCaret,
            });
        }
    }

    static void AddAnnouncement(List<X11AccessibilityEvent> events, AccessibilityNodeSnapshot before,
        AccessibilityNodeSnapshot after)
    {
        if (after.LiveRegion == AccessibilityPoliteness.Off) return;
        bool changed = !string.Equals(before.Name ?? "", after.Name ?? "", StringComparison.Ordinal)
            || !string.Equals(X11AccessibilityMapping.TextValue(before),
                X11AccessibilityMapping.TextValue(after), StringComparison.Ordinal);
        if (!changed) return;
        string text = after.Name ?? "";
        if (text.Length == 0) text = X11AccessibilityMapping.TextValue(after);
        if (text.Length == 0) return;
        events.Add(new X11AccessibilityEvent
        {
            Kind = X11AccessibilityEventKind.Announcement,
            NodeId = after.Id,
            Value = text,
            Politeness = after.LiveRegion,
        });
    }

    static void AddProperty(List<X11AccessibilityEvent> events, string nodeId, string property, string value)
    {
        events.Add(new X11AccessibilityEvent
        {
            Kind = X11AccessibilityEventKind.PropertyChanged,
            NodeId = nodeId,
            Property = property,
            Value = value,
        });
    }

    static int CaretOffset(AccessibilityTextSnapshot? text) =>
        text is null ? 0 : Math.Max(0, Math.Min(text.SelectionFocus, text.Value.Length));

    static int IndexOf(IReadOnlyList<string>? ids, string id)
    {
        if (ids is null) return -1;
        for (int i = 0; i < ids.Count; i++)
            if (string.Equals(ids[i], id, StringComparison.Ordinal)) return i;
        return -1;
    }
}
