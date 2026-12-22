using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AwAUI.UI;

internal enum FiberKind : byte
{
    Root,
    Element,
    Text,
    Component,
    Fragment,

    /// <summary>传送门：宿主是覆盖层中的一层（<see cref="UIRoot.Overlay"/>），不向父宿主贡献元素。</summary>
    Portal,
}

/// <summary>
/// <see cref="Fiber"/> 按种类互斥持有的节点描述或存活组件实例（C# 15 纯引用联合：底层仅占单个 8B 引用，零装箱，相比独立字段每个节点节省 32B）。
/// </summary>
internal union FiberPayload(ElementNode, TextNode, Fragment, Portal, Component);

/// <summary>
/// <see cref="Fiber"/> 子节点紧凑存储（0 子节点为 default，单子节点直接内联 <see cref="Fiber"/> 引用免分配 List+数组，多子节点为 <see cref="List{T}"/>）。
/// </summary>
internal union FiberChildren(Fiber, List<Fiber>);

/// <summary>
/// 协调用的内部实例记录，镜像描述树的结构：元素、文本、组件、片段各一种。
/// 组件与片段不产生元素，它们的元素放在最近的宿主（元素或根）下。
/// </summary>
internal sealed class Fiber
{
    public FiberKind Kind;
    public bool HadDuplicateKeys;
    public Type? Type;
    public object? Key;
    public Fiber? Parent;
    public FiberChildren ChildrenStore;

    public int ChildCount
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ChildrenStore.Value is List<Fiber> list ? list.Count : ChildrenStore.Value is Fiber ? 1 : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Fiber GetChild(int index) => ChildrenStore.Value is List<Fiber> list ? list[index] : (Fiber)ChildrenStore.Value!;

    /// <summary>元素 / 文本 / 根 / 传送门：对应的存活元素。</summary>
    public Element? Element;

    /// <summary>按 <see cref="Kind"/> 互斥存放的描述或存活组件实例。</summary>
    public FiberPayload Payload;

    /// <summary>元素：上一次的描述（供 Diff 比较）。</summary>
    public ElementNode? ElementNode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Payload.Value as ElementNode;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (value is not null) Payload = value; else Payload = default; }
    }

    /// <summary>文本：上一次的描述。</summary>
    public TextNode? TextNode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Payload.Value as TextNode;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (value is not null) Payload = value; else Payload = default; }
    }

    /// <summary>片段：上一次的描述。</summary>
    public Fragment? FragmentNode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Payload.Value as Fragment;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (value is not null) Payload = value; else Payload = default; }
    }

    /// <summary>传送门：上一次的描述。</summary>
    public Portal? PortalNode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Payload.Value as Portal;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (value is not null) Payload = value; else Payload = default; }
    }

    /// <summary>组件：存活实例。</summary>
    public Component? Component
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Payload.Value as Component;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (value is not null) Payload = value; else Payload = default; }
    }

    /// <summary>匹配过程中的临时标记。</summary>
    public long Stamp;

    public bool IsHost => Kind == FiberKind.Element || Kind == FiberKind.Text || Kind == FiberKind.Root || Kind == FiberKind.Portal;

    public override string ToString() => Kind + ":" + (Type?.Name ?? "") + (Key is null ? "" : "#" + Key);
}

/// <summary>最长递增子序列：找出相对顺序不变、无需移动的最大集合（O(n log n)）。</summary>
internal static class Lis
{
    /// <summary>
    /// <paramref name="positions"/> 中 &lt; 0 的项不参与；返回的 <paramref name="keep"/>[i] 为 true 表示第 i 项在 LIS 中（不需要移动）。
    /// 零堆分配（小序列用 stackalloc，大序列单次 ArrayPool 租借拆分 tails/prev）。
    /// </summary>
    public static void Compute(ReadOnlySpan<int> positions, Span<bool> keep)
    {
        int count = positions.Length;
        keep.Slice(0, count).Clear();
        if (count == 0) return;

        int[]? rented = null;
        Span<int> buf = count <= 128
            ? stackalloc int[count * 2]
            : (rented = System.Buffers.ArrayPool<int>.Shared.Rent(count * 2)).AsSpan(0, count * 2);
        try
        {
            Span<int> tails = buf.Slice(0, count);
            Span<int> prev = buf.Slice(count, count);
            int len = 0;
            for (int i = 0; i < count; i++)
            {
                int p = positions[i];
                if (p < 0) continue;
                int lo = 0, hi = len;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (positions[tails[mid]] < p) lo = mid + 1;
                    else hi = mid;
                }
                prev[i] = lo > 0 ? tails[lo - 1] : -1;
                tails[lo] = i;
                if (lo == len) len++;
            }
            if (len == 0) return;
            for (int i = tails[len - 1]; i >= 0; i = prev[i]) keep[i] = true;
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<int>.Shared.Return(rented);
        }
    }
}
