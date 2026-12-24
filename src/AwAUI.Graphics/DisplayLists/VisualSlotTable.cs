using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.Graphics;

/// <summary>合成槽当前帧的有效特征位（design/39 D82）。</summary>
[Flags]
public enum VisualSlotFlags : uint
{
    None = 0,
    HasTransform = 1 << 0,
    HasOpacity = 1 << 1,
    HasClipRect = 1 << 2,
    Invisible = 1 << 3,
    AffineOnly = 1 << 4,
}

/// <summary>
/// 单个间接合成槽的当前帧参数（72 字节 blittable 值类型，紧凑连续存放，L1 Cache 友好）。
/// 由 UI 管线原地更新，渲染后端在回放 <see cref="DrawOp.PushVisualSlot"/> 时按槽位下标 O(1) 读取。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct VisualSlotData
{
    public Matrix3x2 Transform;
    public Rect ClipRect;
    public float Opacity;
    public uint Generation;
    public VisualSlotFlags Flags;
    public int LayerHint;
    /// <summary>
    /// 半透明时离屏图层的范围（槽变换之内的局部坐标）：须含阴影、轮廓与溢出内容，由 UI 管线随墨迹更新。
    /// 放在槽里而不是录制的命令里，因为后代的槽可以在不重录的帧里移动。为空时使用 <see cref="PushVisualSlotCmd.LocalBounds"/>。
    /// </summary>
    public Rect LayerBounds;

    public static VisualSlotData Identity(uint generation = 0) => new()
    {
        Transform = Matrix3x2.Identity,
        ClipRect = default,
        Opacity = 1f,
        Generation = generation,
        Flags = VisualSlotFlags.AffineOnly,
        LayerHint = 0,
        LayerBounds = default,
    };
}

/// <summary>
/// 归属单个 <c>RenderPipeline</c> / <c>UIRoot</c> 的紧凑间接合成槽表（design/39 D82）。
/// 单线程无锁写入；槽位释放时递增 <see cref="VisualSlotData.Generation"/> 防止旧 <see cref="DisplayList"/> 快照的 ABA 误读。
/// </summary>
public sealed class VisualSlotTable
{
    VisualSlotData[] _slots;
    int _count;
    long _version;
    readonly Stack<uint> _free = new();

    public VisualSlotTable(int initialCapacity = 32)
    {
        int cap = Math.Max(4, initialCapacity);
        _slots = new VisualSlotData[cap];
        // 下标 0 保留为恒等哨兵槽
        _slots[0] = VisualSlotData.Identity(0);
        _count = 1;
    }

    /// <summary>任意槽位变化时递增的版本号；宿主与保留层缓存可据此判定纯合成帧变化。</summary>
    public long Version => _version;

    /// <summary>已分配槽位范围上界（含 0 号哨兵）。</summary>
    public int Count => _count;

    /// <summary>当前容量。</summary>
    public int Capacity => _slots.Length;

    /// <summary>分配一个新的合成槽并返回其下标与代数。</summary>
    public uint Allocate(out uint generation)
    {
        uint id;
        if (_free.Count > 0)
        {
            id = _free.Pop();
            generation = _slots[id].Generation + 1;
            if (generation == 0) generation = 1;
            _slots[id] = VisualSlotData.Identity(generation);
            return id;
        }
        if (_count == _slots.Length)
            Array.Resize(ref _slots, _slots.Length * 2);
        id = (uint)_count++;
        generation = 1;
        _slots[id] = VisualSlotData.Identity(generation);
        return id;
    }

    /// <summary>释放槽位并递增其代数，使仍引用旧代数的快照自动退化为恒等变换。</summary>
    public void Free(uint slotId)
    {
        if (slotId == 0 || slotId >= (uint)_count) return;
        uint nextGen = _slots[slotId].Generation + 1;
        if (nextGen == 0) nextGen = 1;
        _slots[slotId] = VisualSlotData.Identity(nextGen);
        _free.Push(slotId);
    }

    /// <summary>直接取得槽位的可写引用（热路径零拷贝）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref VisualSlotData GetRef(uint slotId) => ref _slots[slotId];

    /// <summary>按下标与录制代数安全读取槽位；越界或代数不匹配时返回 false。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(uint slotId, uint generation, out VisualSlotData data)
    {
        var slots = _slots;
        if (slotId != 0 && slotId < (uint)_count)
        {
            ref readonly var s = ref slots[slotId];
            if (s.Generation == generation)
            {
                data = s;
                return true;
            }
        }
        data = default;
        return false;
    }

    /// <summary>连续只读视图（用于后端高频查表）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<VisualSlotData> AsSpan() => _slots.AsSpan(0, _count);

    /// <summary>标记本帧表内至少有一个槽位发生变化。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void TouchVersion() => _version++;
}
