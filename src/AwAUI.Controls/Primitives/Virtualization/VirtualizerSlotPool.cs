using System;
using System.Collections.Generic;

namespace AwAUI.Controls.Primitives;

/// <summary>
/// Stable slot-key recycler for virtualized lists and grids (#295).
/// Rows that remain visible keep their existing slot key so the reconciler skips them;
/// rows that scroll out return their slot to a free list; rows that scroll in take a freed
/// slot key so their live components and elements are reused in place instead of allocated anew.
/// Pinned indices (such as an editing, focused, or pointer-captured row) keep their slots reserved.
/// </summary>
public sealed class VirtualizerSlotPool
{
    readonly Dictionary<int, int> _indexToSlot = new();
    readonly List<int> _freeSlots = new();
    readonly HashSet<int> _keepIndices = new();
    readonly List<int> _toRelease = new();
    int _nextSlot;

    /// <summary>Updates slot assignments for the currently visible <paramref name="visibleIndices"/>.</summary>
    public void Prepare(ReadOnlySpan<int> visibleIndices, int pinnedIndex1 = -1, int pinnedIndex2 = -1)
    {
        _keepIndices.Clear();
        for (int i = 0; i < visibleIndices.Length; i++)
            _keepIndices.Add(visibleIndices[i]);
        if (pinnedIndex1 >= 0) _keepIndices.Add(pinnedIndex1);
        if (pinnedIndex2 >= 0) _keepIndices.Add(pinnedIndex2);

        _toRelease.Clear();
        foreach (var kv in _indexToSlot)
        {
            if (!_keepIndices.Contains(kv.Key))
                _toRelease.Add(kv.Key);
        }
        for (int i = 0; i < _toRelease.Count; i++)
        {
            int idx = _toRelease[i];
            int slot = _indexToSlot[idx];
            _indexToSlot.Remove(idx);
            _freeSlots.Add(slot);
        }

        for (int i = 0; i < visibleIndices.Length; i++)
        {
            int idx = visibleIndices[i];
            if (_indexToSlot.ContainsKey(idx)) continue;
            int slot;
            if (_freeSlots.Count > 0)
            {
                int last = _freeSlots.Count - 1;
                slot = _freeSlots[last];
                _freeSlots.RemoveAt(last);
            }
            else
            {
                slot = _nextSlot++;
            }
            _indexToSlot[idx] = slot;
        }
    }

    /// <summary>Returns the assigned recycled slot key for <paramref name="index"/>, or <paramref name="index"/> if unassigned.</summary>
    public int GetSlot(int index) => _indexToSlot.TryGetValue(index, out int slot) ? slot : index;

    /// <summary>Clears all slot assignments and resets the slot counter.</summary>
    public void Reset()
    {
        _indexToSlot.Clear();
        _freeSlots.Clear();
        _keepIndices.Clear();
        _toRelease.Clear();
        _nextSlot = 0;
    }
}
