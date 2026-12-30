using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// Keeps the last successfully published ARIA model. The tree version also changes
/// on hover and selection, so it cannot identify a change to the browser model.
/// </summary>
internal sealed class BrowserAriaCache
{
    readonly string? _root;
    readonly AccessibilityNodeSnapshot[] _nodes;
    readonly int[] _parents;
    // Reuse scratch space across frames. Only CommitChanges mutates published values.
    readonly List<int> _edits = new();
    readonly List<(int Index, Rect Bounds)> _moves = new();

    BrowserAriaCache(string? root, AccessibilityNodeSnapshot[] nodes, int[] parents)
    {
        _root = root;
        _nodes = nodes;
        _parents = parents;
    }

    public static BrowserAriaCache? Capture(AccessibilitySnapshot snapshot)
    {
        // The public snapshot DTOs and their lists are mutable. Keep our own values
        // so that in-place changes (especially revoked actions) can't be missed.
        if (snapshot.Nodes is not { } source) return null;
        var nodes = new AccessibilityNodeSnapshot[source.Count];
        var indices = new Dictionary<string, int>(source.Count, StringComparer.Ordinal);
        var parents = new int[source.Count];
        for (int i = 0; i < source.Count; i++)
        {
            var n = source[i];
            if (n is null || string.IsNullOrEmpty(n.Id) || indices.ContainsKey(n.Id)) return null;
            indices.Add(n.Id, i);
            parents[i] = -1;
            nodes[i] = new AccessibilityNodeSnapshot
            {
                Id = n.Id, ParentId = n.ParentId, Role = n.Role, Name = n.Name,
                Description = n.Description, Value = n.Value,
                LiveRegion = n.LiveRegion, HeadingLevel = n.HeadingLevel,
                PosInSet = n.PosInSet, SetSize = n.SetSize,
                States = Copy(n.States), Actions = Copy(n.Actions), ChildIds = Copy(n.ChildIds),
                LabelledBy = Copy(n.LabelledBy), Controls = Copy(n.Controls), DescribedBy = Copy(n.DescribedBy),
            };
        }
        // Match the DOM hierarchy in applyA11yModel, including missing parent
        // references and the first parent winning if a child is listed twice.
        for (int i = 0; i < nodes.Length; i++)
        {
            var children = nodes[i].ChildIds;
            for (int j = 0; j < children.Count; j++)
            {
                string child = children[j];
                if (!string.IsNullOrEmpty(child) && indices.TryGetValue(child, out int index) && parents[index] < 0)
                    parents[index] = i;
            }
        }
        var cache = new BrowserAriaCache(snapshot.RootId, nodes, parents);
        for (int i = 0; i < nodes.Length; i++) nodes[i].Bounds = cache.LocalBounds(source, i);
        return cache;
    }

    public string EncodeFull(long version) => BrowserAriaCodec.Encode(
        new AccessibilitySnapshot { Version = version, RootId = _root, Nodes = _nodes });

    // GetBoundingClientRect is relative to the canvas. Each absolute-positioned
    // DOM proxy is relative to its parent. When a group scrolls, most of its
    // children's relative bounds stay unchanged.
    Rect LocalBounds(IReadOnlyList<AccessibilityNodeSnapshot> nodes, int index)
    {
        Rect bounds = nodes[index].Bounds;
        int parent = _parents[index];
        if (parent < 0 || nodes[parent] is not { } container) return bounds;
        Rect origin = container.Bounds;
        return bounds.Offset(-Coordinate(origin.X), -Coordinate(origin.Y));
    }

    static float Coordinate(float value) => float.IsNaN(value) || float.IsInfinity(value) ? 0 : value;

    // null means a full update is required, "" means no observable changes.
    // A patch cannot change focus, action permissions, structure or relationships.
    public string? EncodeChanges(AccessibilitySnapshot snapshot, bool supportsPatches = true)
    {
        _edits.Clear();
        _moves.Clear();
        if (snapshot.RootId != _root || snapshot.Nodes is not { } nodes || nodes.Count != _nodes.Length)
            return null;

        for (int i = 0; i < _nodes.Length; i++)
        {
            var a = _nodes[i];
            var b = nodes[i];
            if (b is null || a.Id != b.Id || a.ParentId != b.ParentId || a.Role != b.Role ||
                a.LiveRegion != b.LiveRegion || a.HeadingLevel != b.HeadingLevel ||
                a.PosInSet != b.PosInSet || a.SetSize != b.SetSize ||
                !EqualBrowserActions(a.Actions, b.Actions) ||
                !Equal(a.ChildIds, b.ChildIds) || !Equal(a.LabelledBy, b.LabelledBy) ||
                !Equal(a.Controls, b.Controls) || !Equal(a.DescribedBy, b.DescribedBy))
                return null;

            if (a.Name != b.Name || a.Description != b.Description || a.Value != b.Value ||
                !Equal(a.States, b.States))
            {
                if (!supportsPatches || !EqualExceptSelected(a.States, b.States) ||
                    BrowserAriaCodec.HasState(b.States, "password")) return null;
                _edits.Add(i);
            }

            Rect bounds = LocalBounds(nodes, i);
            if (a.Bounds.Equals(bounds)) continue;
            if (!supportsPatches) return null;
            _moves.Add((i, bounds));
        }

        if (_moves.Count == 0 && _edits.Count == 0) return string.Empty;
        var sb = new StringBuilder(512).Append("{\"v\":").Append(BrowserAriaCodec.FormatVersion);
        if (_edits.Count != 0)
        {
            // Older JS recognizes "bounds" without checking for edits. A distinct
            // shape makes it reject a mixed patch and request the complete model.
            sb.Append(",\"edits\":[");
            for (int i = 0; i < _edits.Count; i++)
            {
                if (i != 0) sb.Append(',');
                var node = nodes[_edits[i]];
                sb.Append('[');
                BrowserAriaCodec.AppendString(sb, node.Id);
                AppendText(sb, node.Name);
                AppendText(sb, node.Description);
                AppendText(sb, node.Value);
                sb.Append(BrowserAriaCodec.HasState(node.States, "selected") ? ",true]" : ",false]");
            }
            sb.Append("],\"moves\":[");
        }
        else sb.Append(",\"bounds\":[");
        for (int i = 0; i < _moves.Count; i++)
        {
            if (i != 0) sb.Append(',');
            var move = _moves[i];
            sb.Append('[');
            BrowserAriaCodec.AppendString(sb, _nodes[move.Index].Id);
            sb.Append(',');
            BrowserAriaCodec.AppendBounds(sb, move.Bounds);
            sb.Append(']');
        }
        return sb.Append("]}").ToString();

        static void AppendText(StringBuilder output, string? value)
        {
            output.Append(',');
            if (string.IsNullOrEmpty(value)) output.Append("null");
            else BrowserAriaCodec.AppendString(output, value!);
        }
    }

    public void CommitChanges(AccessibilitySnapshot snapshot)
    {
        foreach (var move in _moves) _nodes[move.Index].Bounds = move.Bounds;
        foreach (int index in _edits)
        {
            var a = _nodes[index];
            var b = snapshot.Nodes[index];
            a.Name = b.Name;
            a.Description = b.Description;
            a.Value = b.Value;
            a.States = Copy(b.States);
        }
    }

    static bool EqualExceptSelected(IReadOnlyList<string> previous, IReadOnlyList<string>? current)
    {
        int j = 0;
        current ??= Array.Empty<string>();
        for (int i = 0; i < previous.Count; i++)
        {
            if (previous[i] == "selected") continue;
            while (j < current.Count && current[j] == "selected") j++;
            if (j == current.Count || previous[i] != current[j++]) return false;
        }
        while (j < current.Count && current[j] == "selected") j++;
        return j == current.Count;
    }

    static T[] Copy<T>(IReadOnlyList<T>? source)
    {
        if (source is null || source.Count == 0) return Array.Empty<T>();
        var result = new T[source.Count];
        for (int i = 0; i < result.Length; i++) result[i] = source[i];
        return result;
    }

    static bool EqualBrowserActions(IReadOnlyList<AccessibilityActionKind> previous,
        IReadOnlyList<AccessibilityActionKind>? current)
    {
        if (Equal(previous, current)) return true;

        // The first wheel tick adds ScrollBackward, the last removes ScrollForward.
        // Neither is exposed by AppendNode or accepted by TryParseAction. Compare
        // the actual wire sequence so an edge crossing can remain a bounds patch.
        int i = 0, j = 0;
        while (true)
        {
            int code = NextCode(previous, ref i);
            if (code != NextCode(current, ref j)) return false;
            if (code < 0) return true;
        }

        static int NextCode(IReadOnlyList<AccessibilityActionKind>? actions, ref int index)
        {
            while (actions is not null && index < actions.Count)
            {
                int code = BrowserAriaCodec.ActionCode(actions[index++]);
                if (code >= 0) return code;
            }
            return -1;
        }
    }

    static bool Equal<T>(IReadOnlyList<T> previous, IReadOnlyList<T>? current)
    {
        if (ReferenceEquals(previous, current)) return true;
        int count = previous.Count;
        if (count != (current?.Count ?? 0)) return false;
        for (int i = 0; i < count; i++)
            if (!EqualityComparer<T>.Default.Equals(previous[i], current![i])) return false;
        return true;
    }
}
