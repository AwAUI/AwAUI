using System;
using System.Collections.Generic;

namespace AwAUI.UI.Accessibility;

/// <summary>
/// A structured semantic-tree event (C# 15 closed hierarchy, design/10).
/// Direct subtypes are <see cref="FocusChangedAccessibilityEvent"/>, <see cref="ValueChangedAccessibilityEvent"/>,
/// <see cref="NameChangedAccessibilityEvent"/>, <see cref="StructureChangedAccessibilityEvent"/>, and
/// <see cref="AnnouncementAccessibilityEvent"/>.
/// </summary>
public closed record class AccessibilityEvent(long Version, string? NodeId)
{
    public sealed override string ToString() => this switch
    {
        FocusChangedAccessibilityEvent f => "FocusChanged " + (f.PreviousNodeId ?? "-") + " -> " + (f.NodeId ?? "-"),
        NameChangedAccessibilityEvent n => "NameChanged " + n.NodeId + " \"" + n.PreviousName + "\" -> \"" + n.Name + "\"",
        ValueChangedAccessibilityEvent v => "ValueChanged " + v.NodeId + " \"" + v.PreviousValue + "\" -> \"" + v.Value + "\"",
        StructureChangedAccessibilityEvent s => "StructureChanged +" + s.AddedNodeIds.Count + " -" + s.RemovedNodeIds.Count,
        AnnouncementAccessibilityEvent a => "Announcement " + a.Politeness + " \"" + a.Text + "\"",
    };
}

/// <summary>Focus moved from <see cref="PreviousNodeId"/> to <see cref="AccessibilityEvent.NodeId"/>.</summary>
public sealed record class FocusChangedAccessibilityEvent(long Version, string? NodeId, string? PreviousNodeId)
    : AccessibilityEvent(Version, NodeId);

/// <summary>A node's value or text selection changed.</summary>
public sealed record class ValueChangedAccessibilityEvent(long Version, string NodeId, string? PreviousValue, string? Value)
    : AccessibilityEvent(Version, NodeId);

/// <summary>A node's accessible name changed.</summary>
public sealed record class NameChangedAccessibilityEvent(long Version, string NodeId, string? PreviousName, string? Name)
    : AccessibilityEvent(Version, NodeId);

/// <summary>Nodes were added/removed or their role/parent relationship changed.</summary>
public sealed record class StructureChangedAccessibilityEvent(
    long Version,
    IReadOnlyList<string> AddedNodeIds,
    IReadOnlyList<string> RemovedNodeIds)
    : AccessibilityEvent(Version, null);

/// <summary>The readable text of a live region changed and should be announced.</summary>
public sealed record class AnnouncementAccessibilityEvent(
    long Version,
    string NodeId,
    AccessibilityLiveRegion Politeness,
    string Text)
    : AccessibilityEvent(Version, NodeId);
