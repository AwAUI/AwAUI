using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace AwAUI.Render.Raster;

internal sealed unsafe partial class Rasterizer
{
    // One bit per directed edge in each 16-row scan band. The owner refreshes
    // masks before dispatch. Workers read current vertices in contour order;
    // no duplicated edge coordinates or per-worker index construction.
    internal sealed class EdgeIndex
    {
        const int GroupSize = 64;
        const int MaxEdges = 32768, MaxBands = 256;
        Vector2[] _previous = [];
        ulong[] _masks = [];
        int _count, _groups;
        ushort[] _successors = [];
        bool _multiple;
        internal ReadOnlySpan<ushort> Successors => _multiple ? _successors.AsSpan(0, _count) : default;
        internal PixelRect Window { get; private set; }
        internal int ReusedGroups { get; private set; }

        public bool Prepare(PolyList poly, PixelRect win)
        {
            ReusedGroups = 0;
            if (poly.ContourCount != 1 || poly.PointCount is < 128 or > MaxEdges ||
                win.IsEmpty || win.Height > MaxBands * BandHeight) return false;
            var points = poly.Points;
            int bands = (win.Height + BandHeight - 1) / BandHeight;
            int groups = (points.Length + GroupSize - 1) / GroupSize;
            bool reuse = !_multiple && Window.Y == win.Y && Window.Height == win.Height && _groups == groups;
            _multiple = false;
            float closingY = reuse ? _previous[0].Y : 0;
            if (_masks.Length < groups * bands)
                _masks = new ulong[Math.Min(MaxEdges / GroupSize * MaxBands, EdgeCapacity(groups * bands, 64))];
            if (_previous.Length < points.Length)
            {
                _previous = new Vector2[Math.Min(MaxEdges, EdgeCapacity(points.Length, 256))];
                reuse = false;
            }
            // The prefix often contains hundreds of unchanged groups. A
            // single vectorized comparison can skip them, except for the
            // incoming edge of the first changed vertex and the closing edge.
            if (reuse && _count == points.Length)
            {
                int prefix = MemoryMarshal.AsBytes(points).CommonPrefixLength(
                    MemoryMarshal.AsBytes(_previous.AsSpan(0, _count))) / (2 * sizeof(float));
                if (prefix == _count)
                {
                    Window = win;
                    ReusedGroups = groups;
                    return true;
                }
                ReusedGroups = Math.Max(0, prefix - 1) / GroupSize;
            }
            // A group also depends on the next vertex. Walk forward so it is
            // still the previous frame's value; the closing edge uses saved Y.
            for (int g = ReusedGroups; g < groups; g++)
            {
                int first = g * GroupSize;
                int end = Math.Min(first + GroupSize, points.Length);
                if (reuse && (g < groups - 1 || _count == points.Length))
                {
                    int next = end == points.Length ? 0 : end;
                    float previousY = next == 0 ? closingY : _previous[next].Y;
                    if (points[next].Y == previousY &&
                        MemoryMarshal.AsBytes(points[first..end]).SequenceEqual(
                            MemoryMarshal.AsBytes(_previous.AsSpan(first, end - first))))
                    {
                        ReusedGroups++;
                        continue;
                    }
                }
                points[first..end].CopyTo(_previous.AsSpan(first));
                for (int b = 0; b < bands; b++) _masks[b * groups + g] = 0;
                for (int i = first; i < end; i++)
                {
                    float y0 = points[i].Y, y1 = points[i + 1 == points.Length ? 0 : i + 1].Y;
                    if (y0 == y1) continue;
                    float lo = MathF.Min(y0, y1), hi = MathF.Max(y0, y1);
                    if (hi <= win.Y || lo >= win.Bottom) continue;
                    int low = lo <= win.Y ? 0 : ((int)MathF.Floor(lo) - win.Y) / BandHeight;
                    ulong bit = 1UL << (i - first);
                    if ((uint)low >= (uint)bands) continue;
                    _masks[low * groups + g] |= bit;
                    if (hi <= win.Y + (low + 1) * BandHeight) continue;
                    int high = hi >= win.Bottom ? bands - 1 : ((int)MathF.Ceiling(hi) - 1 - win.Y) / BandHeight;
                    for (int b = low + 1; b <= high; b++) _masks[b * groups + g] |= bit;
                }
            }
            Window = win;
            _groups = groups;
            _count = points.Length;
            return true;
        }

        // A marker union has many independent closing edges. Its owner caches
        // the complete geometry, so build only on an actual cache miss. The
        // bit positions preserve original winding and accumulation order.
        public bool PrepareContours(PolyList poly, PixelRect window)
        {
            if (poly.PointCount is < 128 or > MaxEdges ||
                !poly.TryGetBounds(out float l, out float t, out float r, out float b)) return false;
            var win = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)).Intersect(window);
            if (win.IsEmpty || win.Height > MaxBands * BandHeight) return false;
            int bands = (win.Height + BandHeight - 1) / BandHeight;
            int groups = (poly.PointCount + GroupSize - 1) / GroupSize;
            int size = groups * bands;
            _multiple = true;
            if (_successors.Length < poly.PointCount)
                _successors = new ushort[Math.Min(MaxEdges, EdgeCapacity(poly.PointCount, 256))];
            if (_masks.Length < size)
                _masks = new ulong[Math.Min(MaxEdges / GroupSize * MaxBands, EdgeCapacity(size, 64))];
            _masks.AsSpan(0, size).Clear();
            int start = 0;
            var points = poly.Points;
            for (int c = 0; c < poly.ContourCount; c++)
            {
                int end = start + poly.Contour(c).Length;
                for (int i = start; i < end; i++)
                {
                    int next = i + 1 == end ? start : i + 1;
                    _successors[i] = (ushort)next;
                    float y0 = points[i].Y, y1 = points[next].Y;
                    if (!float.IsFinite(y0) || !float.IsFinite(y1)) return false;
                    if (y0 == y1) continue;
                    float lo = MathF.Min(y0, y1), hi = MathF.Max(y0, y1);
                    if (hi <= win.Y || lo >= win.Bottom) continue;
                    int first = lo <= win.Y ? 0 : ((int)MathF.Floor(lo) - win.Y) / BandHeight;
                    int last = hi >= win.Bottom ? bands - 1 : ((int)MathF.Ceiling(hi) - 1 - win.Y) / BandHeight;
                    for (int row = first; row <= last; row++)
                        _masks[row * groups + i / GroupSize] |= 1UL << (i % GroupSize);
                }
                start = end;
            }
            _groups = groups;
            _count = poly.PointCount;
            Window = win;
            return true;
        }

        public ReadOnlySpan<ulong> Band(int top) =>
            _masks.AsSpan((top - Window.Y) / BandHeight * _groups, _groups);
    }

    void AddIndexedEdges(EdgeIndex index, ReadOnlySpan<Vector2> points, int origin, int top, int bottom,
        float* acc, int* rowMin, int* rowMax, ulong* blocks)
    {
        var masks = index.Band(top);
        var successors = index.Successors;
        for (int g = 0; g < masks.Length; g++)
        {
            ulong mask = masks[g];
            while (mask != 0)
            {
                int i = g * 64 + BitOperations.TrailingZeroCount(mask);
                mask &= mask - 1;
                var a = points[i];
                var b = points[successors.IsEmpty ? (i + 1 == points.Length ? 0 : i + 1) : successors[i]];
                AddLine<SparseRows>(a.X - origin, a.Y, b.X - origin, b.Y, top, bottom, acc, rowMin, rowMax, blocks);
            }
        }
    }
}
