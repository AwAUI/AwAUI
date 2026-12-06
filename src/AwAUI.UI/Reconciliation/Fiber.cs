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
    public List<Fiber>? Children;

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
    public int Ordinal;

    public bool IsHost => Kind == FiberKind.Element || Kind == FiberKind.Text || Kind == FiberKind.Root || Kind == FiberKind.Portal;

    public override string ToString() => Kind + ":" + (Type?.Name ?? "") + (Key is null ? "" : "#" + Key);
}

/// <summary>最长递增子序列：找出相对顺序不变、无需移动的最大集合（O(n log n)）。</summary>
internal static class Lis
{
    /// <summary>
    /// <paramref name="positions"/> 中 &lt; 0 的项不参与；返回的 <paramref name="keep"/>[i] 为 true 表示第 i 项在 LIS 中（不需要移动）。
    /// </summary>
    public static void Compute(int[] positions, int count, bool[] keep)
    {
        Array.Clear(keep, 0, count);
        if (count == 0) return;
        var tails = new int[count];      // tails[k] = 长度为 k+1 的递增子序列末尾元素在 positions 中的下标
        var prev = new int[count];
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
}
