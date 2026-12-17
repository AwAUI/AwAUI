using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

/// <summary>
/// One bitmap target's previous smooth area. Only the owner mutates it, before band
/// dispatch. Workers read the two contours and write disjoint checkpoint rows.
/// </summary>
internal sealed class RetainedCurve
{
    const int MaxKnots = 4096;
    const int MaxSamples = 16384;
    const int MaxBytes = 64 * 1024;
    readonly List<Vector2> _line = [with(capacity: 128)];
    // One edited knot can add over 128 samples when the adjacent cubics
    // become steep, even after many nearly flat updates.
    readonly List<Vector2> _patch = [with(capacity: 256)];
    int[] _forward = [], _reverse = [];
    PolyList _nextOutline = new();
    // The display list and its bytes can be overwritten by ResetForFrame. Copy
    // the compact commands, never a reference to the caller's borrowed buffer.
    byte[] _commands = [];
    int[] _ends = [];
    Stroke[] _resources = [];
    int _length, _count, _pointOffset, _resourceCount;
    long _version;
    Color _clear;
    bool _valid;

    // A rolling column of scanline checkpoints. Each worker owns distinct rows.
    // Never infer the winding on the far side of an edit from geometry alone:
    // tiny differences in accumulated coverage can survive to the next edge.
    const int TileWidth = 64;
    int _column, _top, _bottom;
    bool _compare;
    int _missCooldown;
    float[] _oldFill = [], _oldStroke = [];
    public float[]? FillCarry { get; private set; }
    public float[]? StrokeCarry { get; private set; }
    public int Column => _column;

    PixelRect Tiles(PixelRect window, Vector2 lo, Vector2 hi, float pad)
    {
        // One extra sparse block on each side keeps changes in touched blocks
        // away from the cached prefix/suffix. The scan conversion origin stays put.
        int left = Math.Max(0, (int)MathF.Floor(lo.X - pad - 16) / TileWidth * TileWidth);
        int right = Math.Min(window.Width, ((int)MathF.Ceiling(hi.X + pad + 16) + TileWidth - 1) / TileWidth * TileWidth);
        // Keep the vertical fringe exact; rounding a short edit out to a second
        // 16-row band can double the number of edges that must be rasterized.
        int top = Math.Clamp((int)MathF.Floor(lo.Y - pad), 0, window.Height);
        int bottom = Math.Clamp((int)MathF.Ceiling(hi.Y + pad), 0, window.Height);
        if (_missCooldown > 0 || right == window.Width || window.Height > 4096 || bottom - top < 24)
        {
            if (_missCooldown > 0) _missCooldown--;
            _column = 0;
            return PixelRect.FromLTRB(left, top, window.Width, bottom);
        }
        _compare = _column == right && top >= _top && bottom <= _bottom;
        _column = right;
        _top = top;
        _bottom = bottom;
        if (_oldFill.Length < window.Height)
        {
            _oldFill = new float[window.Height];
            _oldStroke = new float[window.Height];
            FillCarry = new float[window.Height];
            StrokeCarry = new float[window.Height];
        }
        FillCarry.AsSpan(top, bottom - top).Clear();
        StrokeCarry.AsSpan(top, bottom - top).Clear();
        return PixelRect.FromLTRB(left, top, _compare ? right : window.Width, bottom);
    }

    // Called after the band join. A changed carry requires a second, disjoint
    // replay to the right, but only for rows that can see the changed prefix.
    public PixelRect FinishTiles(int width)
    {
        if (_column == 0) return default;
        int top = _bottom, bottom = _top;
        if (_compare)
        {
            for (int y = _top; y < _bottom; y++)
            {
                if (_oldFill[y] == FillCarry![y] && _oldStroke[y] == StrokeCarry![y]) continue;
                top = Math.Min(top, y);
                bottom = y + 1;
            }
        }
        (_oldFill, FillCarry) = (FillCarry!, _oldFill);
        (_oldStroke, StrokeCarry) = (StrokeCarry!, _oldStroke);
        // Noisy crossings can require two whole passes repeatedly. Back off
        // for a short time and consume the suffix in the first pass instead.
        if (top < bottom) _missCooldown = 16;
        return top < bottom ? PixelRect.FromLTRB(_column, top, width, bottom) : default;
    }

    PixelRect _areaBounds, _outlineBounds;
    readonly Rasterizer.EdgeIndex _areaIndex = new(), _outlineIndex = new();
    public Rasterizer.EdgeIndex? AreaIndex { get; private set; }
    public Rasterizer.EdgeIndex? OutlineIndex { get; private set; }
    public readonly PolyList Area = new();
    public PolyList Outline { get; private set; } = new();

    public void Invalidate() => _valid = false;

    public void Commit(long version)
    {
        _version = version;
        _valid = true;
    }

    // Restrict automatic damage to a self-contained, untransformed solid scene.
    // A visual slot, external resource, dash phase or filter can change without
    // changing the command bytes or can affect pixels outside the local edit.
    public static bool TryFind(DisplayList list, PixelRect window, out DrawCurveCmd curve, out int offset, out int count)
    {
        curve = default;
        offset = count = 0;
        if (list.CommandCount > 64 || list.CommandBytes.Length > MaxBytes || list.Resources.Count > 16) return false;
        var reader = list.GetReader();
        int pos = 0;
        while (reader.MoveNext())
        {
            int bytes = 4 + reader.Payload.Length;
            switch (reader.Op)
            {
                case DrawOp.DrawLines:
                    if (!reader.Read<DrawPolylineCmd>().Paint.IsSolid) return false;
                    break;
                case DrawOp.FillRect:
                    if (!reader.Read<FillRectCmd>().Paint.IsSolid) return false;
                    break;
                case DrawOp.DrawCurve:
                    if (count != 0) return false;
                    curve = reader.Read<DrawCurveCmd>();
                    const CurveFlags required = CurveFlags.Fill | CurveFlags.Smooth;
                    if ((curve.Parts & required) != required || !curve.Fill.IsSolid ||
                        curve.Bounds.Left < 0 || curve.Bounds.Top < 0 || curve.Bounds.Right > window.Width ||
                        curve.Bounds.Bottom > window.Height || curve.Baseline < 0 || curve.Baseline > window.Height) return false;
                    if ((curve.Parts & CurveFlags.Stroke) != 0)
                    {
                        var stroke = reader.GetResource<Stroke>(curve.StrokeRef);
                        if (!curve.Line.IsSolid || stroke.Width > 16 || stroke.Cap != StrokeCap.Round || stroke.Join != StrokeJoin.Round) return false;
                    }
                    count = reader.GetPoints().Length;
                    if (count is < 3 or > MaxKnots) return false;
                    offset = pos + bytes - count * Unsafe.SizeOf<Point>();
                    break;
                default: return false;
            }
            pos += bytes;
        }
        if (count == 0) return false;
        for (int i = 0; i < list.Resources.Count; i++)
            if (list.Resources[i] is not Stroke { Dashes: null }) return false;
        return true;
    }

    bool SameScene(DisplayList list, Color clear, long version, int offset, int count)
    {
        if (!_valid || _version != version || _clear != clear || _length != list.CommandBytes.Length ||
            _count != count || _pointOffset != offset || _resourceCount != list.Resources.Count) return false;
        for (int i = 0; i < _resourceCount; i++)
            if (!ReferenceEquals(list.Resources[i], _resources[i])) return false;
        int end = offset + count * Unsafe.SizeOf<Point>();
        return list.CommandBytes[..offset].SequenceEqual(_commands.AsSpan(0, offset)) &&
            list.CommandBytes[end..].SequenceEqual(_commands.AsSpan(end, _length - end));
    }

    public bool Prepare(DisplayList list, in DrawCurveCmd curve, int offset, int count, Color clear,
        long version, PixelRect window, out PixelRect damage)
    {
        damage = window;
        bool same = SameScene(list, clear, version, offset, count);
        _valid = false; // no reuse if preparation or any band fails
        var knots = MemoryMarshal.Cast<byte, Point>(list.CommandBytes.Slice(offset, count * Unsafe.SizeOf<Point>()));
        int first = 0, last = count - 1;
        if (same)
        {
            var old = MemoryMarshal.Cast<byte, Point>(_commands.AsSpan(offset, count * Unsafe.SizeOf<Point>()));
            while (first < count && knots[first] == old[first]) first++;
            if (first == count) { damage = default; return true; }
            while (last > first && knots[last] == old[last]) last--;
        }
        var line = _line;
        int firstJoin = 0, endJoin = count;
        int checkFrom = 1, checkTo = int.MaxValue;
        if (_ends.Length < count) _ends = new int[count];
        var stroke = (curve.Parts & CurveFlags.Stroke) != 0 ? (Stroke)list.Resources[curve.StrokeRef] : null;
        bool local = same && first > 0 && last < count - 1 && last - first < count / 4;
        var lo = new Vector2(float.PositiveInfinity);
        var hi = new Vector2(float.NegativeInfinity);
        var oldArea = local ? (AreaIndex is null ? PixelBounds(Area) : _areaBounds) : default;
        var oldOutline = local ? (OutlineIndex is null ? PixelBounds(Outline) : _outlineBounds) : default;
        if (!local)
        {
            line.Clear();
            line.EnsureCapacity(count * 2);
            line.Add(knots[0]);
            _ends[0] = 1;
            if (!Flattener.TryFlattenRange(knots, 0, count - 1, line, _ends, 0, MaxSamples)) return false;
        }
        else
        {
            // A segment i depends on knots i-1 through i+2, inclusive.
            int a = Math.Max(0, first - 2), b = Math.Min(count - 1, last + 2);
            int start = _ends[a], stop = _ends[b];
            firstJoin = a;
            endJoin = b + 1;
            IncludeSamples(line, start, stop, ref lo, ref hi);
            _patch.Clear();
            if (!Flattener.TryFlattenRange(knots, a, b, _patch, _ends, start, MaxSamples)) return false;
            // The retained line already passed the duplicate guard. Recheck
            // the edited samples and both edges connecting to unchanged data.
            checkFrom = Math.Max(1, start);
            checkTo = _ends[b] + 1;
            int delta = _ends[b] - stop;
            int length = line.Count;
            if (length + delta > MaxSamples) return false;
            if (delta > 0) CollectionsMarshal.SetCount(line, length + delta);
            var points = CollectionsMarshal.AsSpan(line);
            points[stop..length].CopyTo(points[(stop + delta)..]);
            CollectionsMarshal.AsSpan(_patch).CopyTo(points[start..]);
            if (delta < 0) CollectionsMarshal.SetCount(line, length + delta);
            if (delta != 0)
                for (int i = b + 1; i < count; i++) _ends[i] += delta;
            IncludeSamples(line, start, _ends[b], ref lo, ref hi);
        }
        Area.Clear();
        Area.BeginContour();
        Area.AppendPoints(CollectionsMarshal.AsSpan(line));
        Area.Add(new Vector2(knots[^1].X, curve.Baseline));
        Area.Add(new Vector2(knots[0].X, curve.Baseline));
        if (stroke is null) Outline.Clear();
        else
        {
            // The stroker removes coincident samples. A changed duplicate run can
            // move a join outside the edited interval, so use ordinary replay there.
            int stopCheck = Math.Min(line.Count, checkTo);
            for (int i = checkFrom; i < stopCheck; i++)
                if (Vector2.DistanceSquared(line[i - 1], line[i]) <= 1e-12f) return false;
            UpdateOutline(stroke, firstJoin, endJoin, count);
        }
        // Rasterizer uses polygon bounds as the scan conversion origin. Any
        // movement of that origin can affect rounding outside the changed rows.
        AreaIndex = OutlineIndex = null;
        if (local && oldArea == PixelBounds(Area) && oldOutline == PixelBounds(Outline))
        {
            _areaBounds = oldArea;
            _outlineBounds = oldOutline;
            damage = Tiles(window, lo, hi, (stroke?.Outset ?? 0f) + 2);
            if (_areaIndex.Prepare(Area, oldArea.Intersect(window))) AreaIndex = _areaIndex;
            if (_outlineIndex.Prepare(Outline, oldOutline.Intersect(window))) OutlineIndex = _outlineIndex;
        }
        else _column = 0;
        if (_commands.Length < list.CommandBytes.Length) _commands = new byte[list.CommandBytes.Length];
        if (_resources.Length < list.Resources.Count) _resources = new Stroke[list.Resources.Count];
        for (int i = 0; i < list.Resources.Count; i++) _resources[i] = (Stroke)list.Resources[i];
        _resourceCount = list.Resources.Count;
        list.CommandBytes.CopyTo(_commands);
        _length = list.CommandBytes.Length;
        _count = count;
        _pointOffset = offset;
        _clear = clear;
        return true;
    }

    void UpdateOutline(Stroke stroke, int first, int end, int count)
    {
        if (_forward.Length < count)
        {
            _forward = new int[count];
            _reverse = new int[count];
        }
        var line = CollectionsMarshal.AsSpan(_line);
        var ends = _ends.AsSpan(0, count);
        // Each knot owns a forward range and a reverse range. The unchanged
        // middle includes the far cap, and the suffix includes the near cap.
        // Rebuild the two dirty intervals in the original winding order.
        var output = _nextOutline;
        output.Clear();
        output.BeginContour();
        var old = Outline.Points;
        if (first > 0) output.AppendPoints(old[.._forward[first]]);
        int suffix = first == 0 ? old.Length : _reverse[first];
        Stroker.AppendOpenSide(line, ends, first, end, stroke, false, output, _forward);
        if (end < count)
        {
            int shift = output.PointCount - _forward[end];
            output.AppendPoints(old[_forward[end].._reverse[end]]);
            for (int i = end; i < count; i++)
            {
                _forward[i] += shift;
                _reverse[i] += shift;
            }
        }
        Stroker.AppendOpenSide(line, ends, first, end, stroke, true, output, _reverse);
        if (first > 0)
        {
            int shift = output.PointCount - suffix;
            output.AppendPoints(old[suffix..]);
            for (int i = 0; i < first; i++) _reverse[i] += shift;
        }
        _nextOutline = Outline;
        Outline = output;
    }

    // Full updates have no dirty-tile index. Build it once on the submitting
    // thread, before any helper can pick up a previously unseen scan band.
    public void PrepareParallelIndexes(PixelRect window)
    {
        if (AreaIndex is null && Area.PointCount >= 128)
        {
            _areaBounds = PixelBounds(Area);
            if (_areaIndex.Prepare(Area, _areaBounds.Intersect(window))) AreaIndex = _areaIndex;
        }
        if (OutlineIndex is null && Outline.PointCount >= 128)
        {
            _outlineBounds = PixelBounds(Outline);
            if (_outlineIndex.Prepare(Outline, _outlineBounds.Intersect(window))) OutlineIndex = _outlineIndex;
        }
    }

    static PixelRect PixelBounds(PolyList poly) => poly.TryGetBounds(out var l, out var t, out var r, out var b)
        ? PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)) : default;

    static void IncludeSamples(List<Vector2> points, int start, int stop, ref Vector2 lo, ref Vector2 hi)
    {
        // Include both changed end joins and the segments connecting them to their neighbors.
        for (int i = Math.Max(0, start - 2); i < Math.Min(points.Count, stop + 1); i++)
        {
            lo = Vector2.Min(lo, points[i]);
            hi = Vector2.Max(hi, points[i]);
        }
    }
}
