using System;
using System.Buffers;
using AwAUI.Platform;

namespace AwAUI.Wayland;

internal static class WaylandInputRegion
{
    // 矩形可重排、重复、拆分或重叠，不能只比较外接框或面积。空区域与默认命中不同。
    internal static bool Equivalent(WindowInputRegion? first, WindowInputRegion? second)
    {
        if (ReferenceEquals(first, second)) return true;
        if (first is null || second is null) return false;
        var a = first.Rectangles;
        var b = second.Rectangles;
        if (a.Length == 1 && b.Length == 1) return PixelRect.RoundOut(a[0]) == PixelRect.RoundOut(b[0]);
        if (a.SequenceEqual(b)) return true;
        var bounds = Bounds(a);
        if (bounds != Bounds(b)) return false;
        if (bounds.IsEmpty) return true;

        int count = checked(2 * (a.Length + b.Length));
        const int Inline = 32;
        Edge[]? edges = null;
        int[]? coordinates = null;
        Coverage[]? tree = null;
        try
        {
            Span<Edge> events = count <= Inline ? stackalloc Edge[count] : (edges = ArrayPool<Edge>.Shared.Rent(count));
            Span<int> x = count <= Inline ? stackalloc int[count] : (coordinates = ArrayPool<int>.Shared.Rent(count));
            int used = AddEdges(a, true, events, x);
            used += AddEdges(b, false, events[used..], x[used..]);
            events = events[..used];
            events.Sort();
            x = x[..used];
            x.Sort();
            int distinct = 1;
            for (int i = 1; i < x.Length; i++)
                if (x[i] != x[distinct - 1]) x[distinct++] = x[i];
            x = x[..distinct];

            // 同一水平线上的所有进入/离开事件处理完后，根节点给出下一条带上的覆盖是否一致。
            int length = checked(4 * (distinct - 1));
            Span<Coverage> nodes = length <= 4 * Inline ? stackalloc Coverage[length]
                : (tree = ArrayPool<Coverage>.Shared.Rent(length));
            nodes[..length].Clear();
            for (int i = 0; i < events.Length; i++)
            {
                ref readonly var edge = ref events[i];
                Update(nodes, 1, 0, distinct - 1, x.BinarySearch(edge.Left), x.BinarySearch(edge.Right), edge);
                if (nodes[1].Different && (i + 1 == events.Length || edge.Y != events[i + 1].Y)) return false;
            }
            return true;
        }
        finally
        {
            if (edges is not null) ArrayPool<Edge>.Shared.Return(edges);
            if (coordinates is not null) ArrayPool<int>.Shared.Return(coordinates);
            if (tree is not null) ArrayPool<Coverage>.Shared.Return(tree);
        }
    }

    static PixelRect Bounds(ReadOnlySpan<Rect> rectangles)
    {
        PixelRect bounds = default;
        foreach (var rect in rectangles)
            bounds = bounds.Union(PixelRect.RoundOut(rect));
        return bounds;
    }

    readonly record struct Edge(int Y, int Left, int Right, int Delta, bool First) : IComparable<Edge>
    {
        public int CompareTo(Edge other) => Y.CompareTo(other.Y);
    }

    static int AddEdges(ReadOnlySpan<Rect> rectangles, bool first, Span<Edge> events, Span<int> x)
    {
        int index = 0;
        foreach (var rect in rectangles)
        {
            var r = PixelRect.RoundOut(rect);
            if (r.IsEmpty) continue;
            x[index] = r.X;
            events[index++] = new Edge(r.Y, r.X, r.Right, 1, first);
            x[index] = r.Right;
            events[index++] = new Edge(r.Bottom, r.X, r.Right, -1, first);
        }
        return index;
    }

    struct Coverage
    {
        public int First, Second;
        public bool FullFirst, FullSecond, Different;
    }

    // 区间树只随矩形边界数增长，与坐标范围无关。计数保留被其他矩形遮住的子区间。
    static void Update(Span<Coverage> nodes, int index, int lo, int hi, int start, int end, in Edge edge)
    {
        ref var node = ref nodes[index];
        if (start <= lo && end >= hi)
        {
            if (edge.First) node.First += edge.Delta;
            else node.Second += edge.Delta;
        }
        else
        {
            int mid = lo + (hi - lo) / 2;
            if (start < mid) Update(nodes, 2 * index, lo, mid, start, end, edge);
            if (end > mid) Update(nodes, 2 * index + 1, mid, hi, start, end, edge);
        }

        node.FullFirst = node.First > 0;
        node.FullSecond = node.Second > 0;
        bool different = false;
        if (hi - lo > 1)
        {
            ref readonly var left = ref nodes[2 * index];
            ref readonly var right = ref nodes[2 * index + 1];
            node.FullFirst |= left.FullFirst && right.FullFirst;
            node.FullSecond |= left.FullSecond && right.FullSecond;
            different = left.Different || right.Different;
        }
        node.Different = node.FullFirst || node.FullSecond ? node.FullFirst != node.FullSecond : different;
    }
}
