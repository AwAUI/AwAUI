using System;
using System.Collections.Generic;

namespace AwAUI.Controls.Primitives;

/// <summary>
/// 复用池分配给可见虚拟项的槽位绑定结果（design/39 D88）。
/// 组件可将 <see cref="SlotKey"/> 用作节点 <c>Key</c>，从而在滚动换页时复用既有元素/组件实例，仅更新行数据与视觉偏移。
/// </summary>
public readonly struct RecycledVirtualItem
{
    internal RecycledVirtualItem(VirtualItem item, int slotIndex, object slotKey, bool isRebound)
    {
        Item = item;
        SlotIndex = slotIndex;
        SlotKey = slotKey;
        IsRebound = isRebound;
    }

    /// <summary>对应的虚拟项几何与数据索引。</summary>
    public VirtualItem Item { get; }

    /// <summary>槽位在复用池中的稳定编号（0..N-1）。</summary>
    public int SlotIndex { get; }

    /// <summary>跨帧稳定不变的复用 Key（可直接赋给 <c>Node.Key</c>，零装箱分配）。</summary>
    public object SlotKey { get; }

    /// <summary>该槽位在本轮是否刚从另一个数据索引回收复用（便于组件在换绑数据时重置局部瞬态）。</summary>
    public bool IsRebound { get; }

    public override string ToString() => $"Slot#{SlotIndex} -> {Item}{(IsRebound ? " (rebound)" : "")}";
}

/// <summary>
/// 虚拟化列表的 O(1) 槽位复用池（design/39 D88）：
/// 将不断变化的可见数据索引 <see cref="VirtualItem.Index"/> 映射到固定数量的稳定复用槽位 <see cref="RecycledVirtualItem.SlotKey"/>。
/// <list type="bullet">
/// <item>仍停留在可见窗口内的数据项保留原槽位，不发生重新挂载或换绑；</item>
/// <item>滚出可见窗口的槽位立即压入空闲栈，O(1) 回收分配给新进入的数据项，避免高速滚动下的频繁 Mount/Unmount 与 GC；</item>
/// <item>通过 <see cref="Pin"/> 钉住焦点行或编辑行，防止其滚出视口时被回收导致输入状态丢失。</item>
/// </list>
/// </summary>
public sealed class VirtualizerRecyclingPool
{
    readonly Dictionary<int, int> _indexToSlot = new();
    readonly List<int> _slotToIndex = new();
    readonly List<object> _slotKeys = new();
    readonly Stack<int> _freeSlots = new();
    readonly HashSet<int> _pinned = new();
    readonly HashSet<int> _visibleSet = new();
    readonly List<int> _evictScratch = new();
    readonly List<RecycledVirtualItem> _result = new();

    /// <summary>当前已绑定到数据项（含钉住项）的活跃槽位数。</summary>
    public int ActiveSlotCount => _indexToSlot.Count;

    /// <summary>池中曾分配的总槽位数（高水位线，等于可见窗口峰值 + 钉住项）。</summary>
    public int TotalSlotCount => _slotToIndex.Count;

    /// <summary>当前空闲待复用槽位数。</summary>
    public int FreeSlotCount => _freeSlots.Count;

    /// <summary>累计发生的槽位回收复用次数（供诊断与性能测试断言）。</summary>
    public int RecycleCount { get; private set; }

    /// <summary>钉住指定数据索引（如当前获焦或编辑中的行），在其离开视口时不回收其槽位。</summary>
    public void Pin(int index)
    {
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
        _pinned.Add(index);
    }

    /// <summary>取消钉住指定数据索引。</summary>
    public void Unpin(int index) => _pinned.Remove(index);

    /// <summary>指定数据索引当前是否处于钉住状态。</summary>
    public bool IsPinned(int index) => _pinned.Contains(index);

    /// <summary>清除所有钉住标记。</summary>
    public void ClearPins() => _pinned.Clear();

    /// <summary>尝试查询某数据索引当前占用的槽位编号。</summary>
    public bool TryGetSlotForIndex(int index, out int slotIndex) => _indexToSlot.TryGetValue(index, out slotIndex);

    /// <summary>清空复用池状态与所有已分配槽位。</summary>
    public void Reset()
    {
        _indexToSlot.Clear();
        _slotToIndex.Clear();
        _slotKeys.Clear();
        _freeSlots.Clear();
        _pinned.Clear();
        _visibleSet.Clear();
        _evictScratch.Clear();
        _result.Clear();
        RecycleCount = 0;
    }

    /// <summary>
    /// 将本帧可见虚拟项列表映射到稳定槽位。返回的列表在下次调用时复用（零额外列表分配）。
    /// </summary>
    /// <param name="visibleItems"><see cref="Virtualizer.GetVirtualItems"/> 返回的可见项列表。</param>
    /// <param name="orderBySlot">
    /// 为 <c>false</c>（默认）时按 <paramref name="visibleItems"/> 顺序返回，保持 DOM/无障碍阅读顺序；
    /// 为 <c>true</c> 时按 <see cref="RecycledVirtualItem.SlotIndex"/> 升序返回，连子列表重排都可完全消除。
    /// </param>
    public IReadOnlyList<RecycledVirtualItem> Reconcile(IReadOnlyList<VirtualItem> visibleItems, bool orderBySlot = false)
    {
        if (visibleItems is null) throw new ArgumentNullException(nameof(visibleItems));
        _result.Clear();
        _visibleSet.Clear();
        _evictScratch.Clear();

        for (int i = 0; i < visibleItems.Count; i++)
            _visibleSet.Add(visibleItems[i].Index);

        // 1. 回收已离屏且未被钉住的槽位
        foreach (var kv in _indexToSlot)
        {
            if (!_visibleSet.Contains(kv.Key) && !_pinned.Contains(kv.Key))
                _evictScratch.Add(kv.Key);
        }
        for (int i = 0; i < _evictScratch.Count; i++)
        {
            int oldIndex = _evictScratch[i];
            int slot = _indexToSlot[oldIndex];
            _indexToSlot.Remove(oldIndex);
            _slotToIndex[slot] = -1;
            _freeSlots.Push(slot);
        }

        // 2. 为本帧可见项保留既有槽位，或从空闲栈 O(1) 复用槽位，池空时才按需扩容
        for (int i = 0; i < visibleItems.Count; i++)
        {
            var item = visibleItems[i];
            int slot;
            bool rebound;
            if (_indexToSlot.TryGetValue(item.Index, out slot))
            {
                rebound = false;
            }
            else if (_freeSlots.Count > 0)
            {
                slot = _freeSlots.Pop();
                _slotToIndex[slot] = item.Index;
                _indexToSlot[item.Index] = slot;
                rebound = true;
                RecycleCount++;
            }
            else
            {
                slot = _slotToIndex.Count;
                _slotToIndex.Add(item.Index);
                _slotKeys.Add($"__aw_vslot_{slot}");
                _indexToSlot[item.Index] = slot;
                rebound = false;
            }
            _result.Add(new RecycledVirtualItem(item, slot, _slotKeys[slot], rebound));
        }

        if (orderBySlot && _result.Count > 1)
            _result.Sort(static (a, b) => a.SlotIndex.CompareTo(b.SlotIndex));

        return _result;
    }
}
