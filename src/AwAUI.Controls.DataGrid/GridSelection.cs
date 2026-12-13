using System;
using System.Collections.Generic;
using AwAUI.Controls.Primitives;
using Gesture = AwAUI.Controls.Primitives.SelectionMode;

namespace AwAUI.Controls.DataGrid;

internal static class GridSelection
{
    public static Gesture GestureMode(SelectionMode mode) => mode switch
    {
        SelectionMode.Single => Gesture.Single,
        SelectionMode.Multiple => Gesture.Multiple | Gesture.Toggle,
        _ => Gesture.Multiple,
    };

    // SelectionModel already computes the difference as ranges. Capture just the
    // gesture's final delta, not programmatic selection changes or later remaps.
    public static SelectionModelSelectionChangedEventArgs<int>? Apply(SelectionModel<int> model, Action mutate)
    {
        SelectionModelSelectionChangedEventArgs<int>? delta = null;
        void Capture(object? sender, SelectionModelSelectionChangedEventArgs<int> e) => delta = e;
        model.SelectionChanged += Capture;
        try
        {
            using (model.BatchUpdate()) mutate();
            return delta;
        }
        finally { model.SelectionChanged -= Capture; }
    }
}

// Both cases hold references. Keep the flat source distinct from tree row wrappers
// even if a flat grid happens to display TreeDataGridRowModel objects as data.
internal union GridRows(List<object?>, IReadOnlyList<TreeDataGridRowModel>?)
{
    public IReadOnlyList<object?> Snapshot(IReadOnlyList<int> indexes)
    {
        if (indexes.Count == 0 || Value is null) return [];
        // Model snapshots and deltas are strictly increasing. Matching endpoints
        // prove a contiguous range; GetRange copies it without exposing live rows.
        if (this is List<object?> rows && indexes[0] >= 0 && indexes[^1] < rows.Count
            && indexes[^1] - indexes[0] == indexes.Count - 1)
            return rows.GetRange(indexes[0], indexes.Count);

        List<object?> items = [with(capacity: indexes.Count)];
        switch (this)
        {
            case List<object?> flat:
                foreach (int i in indexes)
                    if ((uint)i < (uint)flat.Count) items.Add(flat[i]);
                break;
            case IReadOnlyList<TreeDataGridRowModel> tree:
                foreach (int i in indexes)
                    if ((uint)i < (uint)tree.Count) items.Add(tree[i].Model);
                break;
        }
        return items;
    }

    public DataGridSelectionChangedEventArgs Event(SelectionModel<int> model, SelectionModelSelectionChangedEventArgs<int> delta) =>
        new(Snapshot(model.SelectedIndexes), Snapshot(delta.SelectedIndexes), Snapshot(delta.DeselectedIndexes), model.SelectedIndex);
}
