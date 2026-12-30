using System;
using System.Collections.Generic;
using AWSelectionMode = AwAUI.Controls.Primitives.SelectionMode;

namespace AwAUI.Controls.DataGrid;

public sealed partial class DataGrid
{
    /// <summary>
    /// Optional stable identity for non-null rows replaced by new instances. Surviving references
    /// are matched first; remaining rows match by this key (by value when omitted), in occurrence
    /// order for ties. Return immutable keys with consistent equality and hash codes.
    /// </summary>
    public Func<object?, object?>? RowKey
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            ResetItemLookup();
            Invalidate();
        }
    }

    object? _requestedSelectionItem;
    int _requestedSelectionIndex = -1;
    bool _hasRequestedSelectionItem;
    bool _hasRequestedSelectionIndex;

    /// <summary>
    /// When true, <see cref="SelectedItem"/> / <see cref="SelectedIndex"/> are applied on every build, including an
    /// empty selection. Otherwise the first non-null value is applied once and the grid manages the selection itself.
    /// </summary>
    public bool IsSelectionControlled { get; set; }

    /// <summary>
    /// The selected row object, or null. Assigning a non-null object selects that row (once, unless
    /// <see cref="IsSelectionControlled"/> is set); the getter always reports the current selection.
    /// </summary>
    public object? SelectedItem
    {
        get => _hasRequestedSelectionItem ? _requestedSelectionItem : CurrentSelectedItem;
        set
        {
            if (value is null && !IsSelectionControlled) return;
            _requestedSelectionIndex = -1;
            _requestedSelectionItem = value;
            _hasRequestedSelectionItem = true;
            // SelectedIndex and SelectedItem are two views of the same selection; the item wins when both are supplied.
            _hasRequestedSelectionIndex = false;
            InvalidateRowState();
        }
    }

    /// <summary>
    /// The primary selected row index (display order), or -1. Assigning a non-negative index selects that row;
    /// the getter always reports the current selection.
    /// </summary>
    public int SelectedIndex
    {
        get => _hasRequestedSelectionIndex ? _requestedSelectionIndex : _selection.SelectedIndex;
        set
        {
            if (value < 0 && !IsSelectionControlled) return;
            _requestedSelectionItem = null;
            _requestedSelectionIndex = value;
            _hasRequestedSelectionIndex = true;
            _hasRequestedSelectionItem = false;
            InvalidateRowState();
        }
    }

    /// <summary>The selected row objects, in display order.</summary>
    public IReadOnlyList<object?> SelectedItems => new GridRows(_displayItems).Snapshot(_selection.SelectedIndexes);

    /// <summary>The primary selected row index, or -1 (read-only view of <see cref="SelectedIndex"/>).</summary>
    public int CurrentSelectedIndex => _selection.SelectedIndex;

    /// <summary>The primary selected row object, or null (read-only view of <see cref="SelectedItem"/>).</summary>
    public object? CurrentSelectedItem
    {
        get
        {
            int index = _selection.SelectedIndex;
            return index >= 0 && index < _displayItems.Count ? _displayItems[index] : null;
        }
    }

    /// <summary>Reports a change to the primary selected row index.</summary>
    public Action<int>? SelectedIndexChanged { get; set; }

    /// <summary>Reports every selection change caused by pointer or keyboard gestures.</summary>
    public Action<DataGridSelectionChangedEventArgs>? SelectionChanged { get; set; }

    /// <summary>Clears the selection (also usable in uncontrolled mode, where assigning -1 is a no-op).</summary>
    public void ClearSelection() => ChangeSelection(() => _selection.Clear());

    /// <summary>Selects every row in the multi-select modes; does nothing in <see cref="SelectionMode.Single"/>.</summary>
    public void SelectAll()
    {
        if (SelectionMode == SelectionMode.Single || RowCount == 0) return;
        ChangeSelection(() =>
        {
            _selection.SingleSelect = false;
            _selection.SelectAll();
        });
    }

    AWSelectionMode PrimitiveSelectionMode => GridSelection.GestureMode(SelectionMode);

    void ApplySelectionProps()
    {
        if (IsSelectionControlled)
        {
            if (_requestedSelectionItem is not null)
            {
                int index = IndexOfItem(_requestedSelectionItem);
                if (index >= 0) SelectSingle(index);
                else _selection.Clear();
            }
            else if (_requestedSelectionIndex >= 0 && _requestedSelectionIndex < RowCount)
            {
                SelectSingle(_requestedSelectionIndex);
            }
            else
            {
                _selection.Clear();
            }
            if (_hasRequestedSelectionItem || _hasRequestedSelectionIndex)
                _currentRow = _selection.SelectedIndex;
        }
        else
        {
            if (_hasRequestedSelectionItem)
            {
                int index = _requestedSelectionItem is null ? -1 : IndexOfItem(_requestedSelectionItem);
                if (index >= 0) SelectSingle(index);
            }
            else if (_hasRequestedSelectionIndex && _requestedSelectionIndex >= 0 && _requestedSelectionIndex < RowCount)
            {
                SelectSingle(_requestedSelectionIndex);
            }
        }
        _hasRequestedSelectionItem = false;
        _hasRequestedSelectionIndex = false;
    }

    void SelectSingle(int index)
    {
        if (index < 0 || index >= RowCount) return;
        _selection.SingleSelect = SelectionMode == SelectionMode.Single;
        _selection.SelectedIndex = index;
        _currentRow = index;
    }

    // Construct these only for item-based selection, not index/gesture selection.
    static readonly object NullKey = new();
    Dictionary<object, int>? _byReference;
    Dictionary<object, int>? _byValue;

    void ResetItemLookup()
    {
        _byReference = null;
        _byValue = null;
    }

    object ValueKey(object? item) => item is null ? NullKey :
        RowKey is { } selector ? selector(item) ?? NullKey : item;

    int IndexOfItem(object item)
    {
        if (_byReference is null)
        {
            _byReference = new Dictionary<object, int>(RowCount, ReferenceEqualityComparer.Instance);
            for (int i = 0; i < RowCount; i++) _byReference.TryAdd(_displayItems[i] ?? NullKey, i);
        }
        if (_byReference.TryGetValue(item, out int index)) return index;
        if (_byValue is null)
        {
            _byValue = new Dictionary<object, int>(RowCount);
            for (int i = 0; i < RowCount; i++) _byValue.TryAdd(ValueKey(_displayItems[i]), i);
        }
        return _byValue.TryGetValue(ValueKey(item), out index) ? index : -1;
    }

    bool ChangeSelection(Action change)
    {
        int beforePrimary = _selection.SelectedIndex;
        if (GridSelection.Apply(_selection, change) is not { } delta) return false;
        SelectionChanged?.Invoke(new GridRows(_displayItems).Event(_selection, delta));
        if (beforePrimary != _selection.SelectedIndex) SelectedIndexChanged?.Invoke(_selection.SelectedIndex);
        InvalidateRowState();
        return true;
    }

    // No selection or anchor: most refreshes only need to follow the current row.
    // Match its occurrence without allocating an index for the entire table.
    bool TryMoveCurrent(List<object?> previous, List<object?> display)
    {
        if (_currentRow < 0) return true;
        if (_currentRow >= previous.Count) return false;
        var item = previous[_currentRow];
        int occurrence = 0;
        for (int i = 0; i < _currentRow; i++)
            if (ReferenceEquals(previous[i], item)) occurrence++;
        for (int i = 0; i < display.Count; i++)
        {
            if (!ReferenceEquals(display[i], item) || occurrence-- > 0) continue;
            _currentRow = i;
            return true;
        }
        return false;
    }

    /// <summary>Re-selects the same row objects after a sort (indices move with the rows, not with positions).</summary>
    void RemapSelectionAfterReorder(List<object?> oldDisplay, List<object?> newDisplay)
    {
        if (oldDisplay.Count == 0) return;
        if (_selection.Count == 0 && _selection.AnchorIndex < 0 && !_isEditing
            && TryMoveCurrent(oldDisplay, newDisplay)) return;
        var map = MapOccurrences(oldDisplay, newDisplay);
        int Move(int index) => (uint)index < (uint)map.Length ? map[index] : -1;

        int primary = Move(_selection.SelectedIndex);
        int anchor = Move(_selection.AnchorIndex);
        _currentRow = Move(_currentRow);
        if (_isEditing)
        {
            int target = Move(_editRow);
            if (target < 0 || !ReferenceEquals(oldDisplay[_editRow], newDisplay[target])) CancelEdit();
            else _editRow = target;
        }

        // Seed the original primary first, then add contiguous runs in display order.
        // A per-item Select would snapshot the entire selection on every insertion.
        var selected = new bool[newDisplay.Count];
        foreach (int oldIndex in _selection.SelectedIndexes)
        {
            int index = Move(oldIndex);
            if (index >= 0) selected[index] = true;
        }
        using var batch = _selection.BatchUpdate();
        _selection.SingleSelect = false;
        _selection.Clear();
        if (primary >= 0) _selection.Select(primary);
        for (int i = 0; i < selected.Length; i++)
        {
            if (!selected[i]) continue;
            int start = i;
            while (i + 1 < selected.Length && selected[i + 1]) i++;
            _selection.SelectRange(start, i);
        }
        _selection.AnchorIndex = anchor >= 0 ? anchor : _selection.SelectedIndex;
    }

    // Reserve *all* surviving references before matching replacements by key/value.
    // Otherwise a removed row could steal an equal, unselected survivor's position.
    int[] MapOccurrences(List<object?> oldDisplay, List<object?> newDisplay)
    {
        var map = new int[oldDisplay.Count];
        Array.Fill(map, -1);
        var next = new int[newDisplay.Count];
        var claimed = new bool[newDisplay.Count];
        int matched = 0;
        Match(byReference: true);
        if (matched < Math.Min(map.Length, next.Length)) Match(byReference: false);
        return map;

        void Match(bool byReference)
        {
            object Key(object? row) => byReference ? row ?? NullKey : ValueKey(row);
            var heads = new Dictionary<object, int>(newDisplay.Count - matched,
                byReference ? ReferenceEqualityComparer.Instance : EqualityComparer<object>.Default);
            // Prepend in reverse to get FIFO matching for repeated references, keys and nulls.
            for (int i = newDisplay.Count - 1; i >= 0; i--)
            {
                if (claimed[i]) continue;
                object key = Key(newDisplay[i]);
                next[i] = heads.TryGetValue(key, out int head) ? head : -1;
                heads[key] = i;
            }
            for (int i = 0; i < oldDisplay.Count; i++)
            {
                if (map[i] >= 0) continue;
                object key = Key(oldDisplay[i]);
                if (!heads.TryGetValue(key, out int index) || index < 0) continue;
                map[i] = index;
                claimed[index] = true;
                heads[key] = next[index];
                matched++;
            }
        }
    }
}
