using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // 整像素平移不改变覆盖率。只在批次内部持有归一化模板，避免每个圆重复查表。
    bool FillCircleBatch(scoped ReadOnlySpan<Point> centers, int radius, in PaintData paint, bool aa,
        scoped ReadOnlySpan<ushort> indices)
    {
        int size = 2 * radius;
        RoundRectMask? mask = null;
        FillSink? sink = null;
        int length = indices.IsEmpty ? centers.Length : indices.Length;
        for (int i = 0; i < length; i++)
        {
            if (i != 0 && !ConsumeDrawBudget()) return false;
            var p = centers[indices.IsEmpty ? i : indices[i]];
            float x = p.X - radius, y = p.Y - radius;
            if (x != MathF.Floor(x) || y != MathF.Floor(y) || x < _window.X || y < _window.Y
                || x + size > _window.Right || y + size > _window.Bottom)
            {
                FillEllipse(new Rect(x, y, size, size), paint, null, aa, batch: true);
                continue;
            }
            int tx = (int)x, ty = (int)y;
            var area = new PixelRect(tx, ty, size, size).Intersect(_state.Clip.Bounds);
            if (area.IsEmpty) continue;
            if (mask is null)
            {
                var bounds = new Rect(0, 0, size, size);
                var shape = RoundRect.FromEllipse(bounds);
                var key = new RoundClipKey(shape, Matrix3x2.Identity, size, size, aa);
                int split = radius + 1;
                mask = _roundClips.TryGet(in key) ?? BuildRoundFill(key, shape, Matrix3x2.Identity,
                    size, size, split, split, aa, false, default, bounds, false);
                if (mask is null) continue;
                sink = PrepareSink(paint, null);
                if (sink is null) return true;
            }
            int stop = Math.Min(area.Bottom, ty + mask.TopEnd);
            int begin = Math.Max(area.Y, ty + mask.BotStart);
            if (mask.TopStrip is { } top)
                for (int row = area.Y; row < stop; row++)
                    top.EmitRow(row - ty, row, tx, area.X - tx, area.Width, sink!);
            if (mask.BotStrip is { } bottom)
                for (int row = begin; row < area.Bottom; row++)
                    bottom.EmitRow(row - ty - mask.BotStart, row, tx, area.X - tx, area.Width, sink!);
        }
        return true;
    }

    // 窄柱状图的每行通常需要左端、内部、右端三次混合。以四个像素为一组计算
    // 水平覆盖率，整根柱子复用；每个扫描行只提交一次（包括部分覆盖的上下边）。
    // A bounded direct-mapped cache per raster worker. No locks, dictionary nodes, path
    // wrappers or per-strip arrays. A collision costs a rasterization, never a false hit.
    const int BatchMaskWidth = 32;
    const int BatchMaskSize = 256;
    const int BatchMaskSlots = 64;
    struct BatchMask
    {
        public RoundClipKey Key;
        public int TopEnd, BotStart;
        public bool OpaqueMiddle;
    }
    BatchMask[]? _batchMasks;
    float[] _batchRows = [];

    // Small circles and round columns share a fixed-size, direct-mapped
    // cache. Reserve the common 64-sample tier only, before publishing work.
    void ReserveSmallMasks()
    {
        _batchMasks ??= new BatchMask[BatchMaskSlots];
        if (_batchRows.Length == 0) _batchRows = new float[BatchMaskSlots * 64];
    }

    void EmitSmallBatchMask(in RoundClipKey key, in RoundRect shape, in Matrix3x2 transform,
        PixelRect bounds, PixelRect area, int topEnd, int botStart, in PaintData paint, bool aa)
    {
        var sink = PrepareSink(paint, null);
        if (sink is null) return;
        var masks = _batchMasks ??= new BatchMask[BatchMaskSlots];
        int width = bounds.Width;
        int size = width * (topEnd + bounds.Height - botStart + 1);
        // A worker may get a different column on every frame. Reserve all
        // slots together, rather than allocating a row array on a late miss.
        if (_batchRows.Length < size * BatchMaskSlots)
        {
            _batchRows = new float[BatchMaskSlots * (size <= 64 ? 64 : BatchMaskSize)];
            Array.Clear(masks);
        }
        int slot = key.GetHashCode() & (BatchMaskSlots - 1);
        ref var entry = ref masks[slot];
        int start = slot * (_batchRows.Length / BatchMaskSlots);
        var buffer = _batchRows;
        var rows = buffer.AsSpan(start, size);
        if (entry.TopEnd != topEnd || entry.BotStart != botStart || !entry.Key.Equals(key))
        {
            entry.Key = default;
            rows.Clear();
            var builder = _pathScratch.Clear().AddRoundRect(shape);
            _poly.Clear();
            var window = new PixelRect(0, 0, width, bounds.Height);
            Flattener.FlattenToPolygons(builder.WrittenVerbs, builder.WrittenPoints, transform,
                Flattener.DefaultTolerance, _poly, CullRect.FromPixels(window, 1));
            // Store the top, then the bottom, then a single repeating middle scanline.
            // Adjacent strips can share one pass and one contiguous mask.
            int topRows = topEnd == botStart ? bounds.Height : topEnd;
            if (topRows > 0)
                _rasterizer.FillMask(_poly, FillRule.NonZero, aa, new PixelRect(0, 0, width, topRows), window, buffer, window, start);
            if (topEnd < botStart && botStart < bounds.Height)
                _rasterizer.FillMask(_poly, FillRule.NonZero, aa, new PixelRect(0, botStart, width, bounds.Height - botStart), window,
                    buffer, new PixelRect(0, botStart - topEnd, width, bounds.Height), start);
            if (topEnd < botStart)
            {
                int mid = topEnd + bounds.Height - botStart;
                _rasterizer.FillMask(_poly, FillRule.NonZero, aa, new PixelRect(0, topEnd, width, 1), window,
                    buffer, new PixelRect(0, topEnd - mid, width, bounds.Height), start);
                entry.OpaqueMiddle = !rows.Slice(mid * width, width).ContainsAnyExcept(1f);
            }
            entry.TopEnd = topEnd;
            entry.BotStart = botStart;
            entry.Key = key;
        }
        int offset = area.X - bounds.X;
        int midFrom = Math.Max(area.Y, bounds.Y + topEnd);
        int midTo = Math.Min(area.Bottom, bounds.Y + botStart);
        // Only the caps change from row to row. Never include a rounded row in the body.
        for (int y = area.Y; y < Math.Min(area.Bottom, midFrom); y++)
            sink.Row(y, area.X, rows.Slice((y - bounds.Y) * width + offset, area.Width));
        if (midFrom < midTo)
        {
            int row = topEnd + bounds.Height - botStart;
            sink.RepeatSolidScanline(midFrom, midTo, area.X,
                rows.Slice(row * width + offset, area.Width), entry.OpaqueMiddle);
        }
        for (int y = Math.Max(area.Y, midTo); y < area.Bottom; y++)
        {
            int row = y - bounds.Y - botStart + topEnd;
            sink.Row(y, area.X, rows.Slice(row * width + offset, area.Width));
        }
    }

    sealed partial class FillSink
    {
        // Already clipped to the target and the band. Called only for mask-free solid SrcOver.
        // Each scanline has identical coverage; reblend on any destination change (grid lines,
        // a translucent neighbor, a different background). The exact existing kernels handle misses.
        public void RepeatSolidScanline(int top, int bottom, int x, ReadOnlySpan<float> coverage, bool allOne)
        {
            int height = bottom - top;
            Pixels += height * coverage.Length;
            int first = 0, last = coverage.Length;
            while (first < last && coverage[first] <= 0) first++;
            while (last > first && coverage[last - 1] <= 0) last--;
            if (first == last) return;
            coverage = coverage[first..last];
            int left = x + first - _ox;
            int width = coverage.Length;
            top -= _oy;
            bottom -= _oy;
            RasterPixels += width * height;
            _surface.MarkContent(left, top, width, height);
            bool bgra = _target.Format == PixelFormat.Bgra8888;
            if (allOne && _solid.W >= 1f)
            {
                uint pixel = ScalarKernels.Pack(ScalarKernels.ToByte(bgra ? _solid.Z : _solid.X),
                    ScalarKernels.ToByte(_solid.Y), ScalarKernels.ToByte(bgra ? _solid.X : _solid.Z), 255);
                if (!BitConverter.IsLittleEndian) pixel = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(pixel);
                for (int y = top; y < bottom; y++)
                    MemoryMarshal.Cast<byte, uint>(_target.GetRow(y).Slice(left * 4, width * 4)).Fill(pixel);
                return;
            }
            switch (width)
            {
                case 1: RepeatNarrow<uint>(top, bottom, left * 4, bgra, coverage, allOne); break;
                case 2: RepeatNarrow<ulong>(top, bottom, left * 4, bgra, coverage, allOne); break;
                default:
                    // Only the active byte range is compared, including alpha and subpixel edges.
                    Span<byte> previous = stackalloc byte[BatchMaskWidth * 4];
                    Span<byte> result = stackalloc byte[BatchMaskWidth * 4];
                    previous = previous[..(width * 4)];
                    result = result[..(width * 4)];
                    for (int y = top; y < bottom; y++)
                    {
                        var dst = _target.GetRow(y).Slice(left * 4, width * 4);
                        if (y != top && dst.SequenceEqual(previous))
                        {
                            result.CopyTo(dst);
                            continue;
                        }
                        dst.CopyTo(previous);
                        if (allOne) Kernels.SrcOverSolidConst(dst, bgra, _solid, 1f);
                        else Kernels.SrcOverSolid(dst, bgra, _solid, coverage);
                        dst.CopyTo(result);
                    }
                    break;
            }
        }

        void RepeatNarrow<T>(int top, int bottom, int offset, bool bgra, ReadOnlySpan<float> coverage, bool allOne)
            where T : unmanaged, IEquatable<T>
        {
            // Already clipped. Advance by the bitmap's actual (possibly padded
            // or negative) stride, not Width * 4. Two adjacent pixels need not
            // be aligned to sizeof(ulong). Keep the unmanaged owner alive.
            var target = _target;
            int stride = target.RowBytes;
            int bytes = Unsafe.SizeOf<T>();
            ref byte first = ref MemoryMarshal.GetReference(target.GetRow(top).Slice(offset, bytes));
            T previous = default, result = default;
            for (int y = 0; y < bottom - top; y++)
            {
                ref byte pixel = ref Unsafe.Add(ref first, (nint)y * stride);
                T input = Unsafe.ReadUnaligned<T>(ref pixel);
                if (y != 0 && input.Equals(previous)) Unsafe.WriteUnaligned(ref pixel, result);
                else
                {
                    previous = input;
                    var dst = MemoryMarshal.CreateSpan(ref pixel, bytes);
                    if (allOne) Kernels.SrcOverSolidConst(dst, bgra, _solid, 1f);
                    else Kernels.SrcOverSolid(dst, bgra, _solid, coverage);
                    result = Unsafe.ReadUnaligned<T>(ref pixel);
                }
            }
            GC.KeepAlive(target);
        }
    }

    // Common body of sixteen narrow bars (16..20 pixels). The final vector
    // overlaps the fourth for non-multiple widths, so we never read padding or
    // touch a neighbouring worker's clip. Only identical source rows are copied.
    internal static int RepeatArmRows(ref byte first, int stride, int rows,
        scoped ReadOnlySpan<byte> input, scoped ReadOnlySpan<byte> output)
    {
        if (!AdvSimd.Arm64.IsSupported || input.Length is < 64 or > 80 || output.Length != input.Length) return 0;
        nuint last = (nuint)(input.Length - 16);
        ref byte a = ref MemoryMarshal.GetReference(input);
        ref byte b = ref MemoryMarshal.GetReference(output);
        var a0 = Vector128.LoadUnsafe(ref a);
        var a1 = Vector128.LoadUnsafe(ref a, 16);
        var a2 = Vector128.LoadUnsafe(ref a, 32);
        var a3 = Vector128.LoadUnsafe(ref a, 48);
        var a4 = Vector128.LoadUnsafe(ref a, last);
        var b0 = Vector128.LoadUnsafe(ref b);
        var b1 = Vector128.LoadUnsafe(ref b, 16);
        var b2 = Vector128.LoadUnsafe(ref b, 32);
        var b3 = Vector128.LoadUnsafe(ref b, 48);
        var b4 = Vector128.LoadUnsafe(ref b, last);
        int y = 0;
        for (; y < rows; y++)
        {
            ref byte p = ref Unsafe.Add(ref first, (nint)y * stride);
            var lo = (Vector128.LoadUnsafe(ref p) ^ a0) | (Vector128.LoadUnsafe(ref p, 16) ^ a1);
            var hi = (Vector128.LoadUnsafe(ref p, 32) ^ a2) | (Vector128.LoadUnsafe(ref p, 48) ^ a3);
            var diff = lo | hi | (Vector128.LoadUnsafe(ref p, last) ^ a4);
            if (AdvSimd.Arm64.MaxAcross(diff).ToScalar() != 0) break;
            b0.StoreUnsafe(ref p);
            b1.StoreUnsafe(ref p, 16);
            b2.StoreUnsafe(ref p, 32);
            b3.StoreUnsafe(ref p, 48);
            b4.StoreUnsafe(ref p, last);
        }
        return y;
    }

    const int ColumnBlock = 16;

    // The middle of adjacent thin bars often covers hundreds of rows. Walk
    // those pixels in scanline order instead of making sixteen strided passes.
    // Only the common, fully covered Y interval is reordered. Compositing in
    // each row still visits every contributing rectangle in command order.
    bool TryColumnBlock(scoped ReadOnlySpan<Rect> rects, FillSink sink)
    {
        Span<PixelRect> areas = stackalloc PixelRect[ColumnBlock];
        areas = areas[..rects.Length];
        Span<Rect> device = stackalloc Rect[ColumnBlock];
        Span<float> masks = stackalloc float[ColumnBlock * 2];
        int top = 0, bottom = int.MaxValue, left = int.MaxValue, right = 0;
        for (int i = 0; i < rects.Length; i++)
        {
            if (!RectArea(rects[i], true, out var dev, out var a) || a.Width is < 1 or > 2 ||
                a.Height < 24 || !dev.IsFinite || IsInt(dev.Left) && IsInt(dev.Right)) return false;
            top = Math.Max(top, a.Y + (dev.Top > a.Y ? 1 : 0));
            bottom = Math.Min(bottom, a.Bottom - (dev.Bottom < a.Bottom ? 1 : 0));
            left = Math.Min(left, a.X);
            right = Math.Max(right, a.Right);
            if (bottom - top < 24 || right - left > 32) return false;
            areas[i] = a;
            device[i] = dev;
            for (int x = 0; x < a.Width; x++)
            {
                float coverage = Overlap(a.X + x, a.X + x + 1, dev.Left, dev.Right);
                if (!(coverage > 0)) return false;
                masks[2 * i + x] = coverage;
            }
        }
        Span<float> edge = stackalloc float[2];
        for (int i = 0; i < rects.Length; i++)
        {
            var a = areas[i];
            var dev = device[i];
            var row = masks.Slice(i * 2, a.Width);
            int from = a.Y, to = a.Bottom;
            if (dev.Top > from)
            {
                Kernels.Scale(row, Overlap(from, from + 1, dev.Top, dev.Bottom), edge[..a.Width]);
                sink.Row(from++, a.X, edge[..a.Width]);
            }
            if (dev.Bottom < to)
            {
                Kernels.Scale(row, Overlap(to - 1, to, dev.Top, dev.Bottom), edge[..a.Width]);
                sink.Row(--to, a.X, edge[..a.Width]);
            }
            if (from < top) sink.RepeatSolidScanline(from, top, a.X, row, false);
            if (to > bottom) sink.RepeatSolidScanline(bottom, to, a.X, row, false);
        }
        sink.ColumnRows(areas, masks, left, right, top, bottom);
        return true;
    }

    sealed partial class FillSink
    {
        public void ColumnRows(scoped ReadOnlySpan<PixelRect> areas, scoped ReadOnlySpan<float> masks,
            int left, int right, int top, int bottom)
        {
            int bytes = 4 * (right - left);
            Span<byte> previous = stackalloc byte[128];
            Span<byte> output = stackalloc byte[128];
            previous = previous[..bytes];
            output = output[..bytes];
            bool bgra = _target.Format == PixelFormat.Bgra8888;
            foreach (var area in areas)
            {
                _surface.MarkContent(area.X - _ox, top - _oy, area.Width, bottom - top);
                Pixels += (bottom - top) * area.Width;
                RasterPixels += (bottom - top) * area.Width;
            }
            // The first row may itself be an antialiased edge. Keep a
            // repeated input across isolated grid rows, but relearn it
            // promptly when the background actually changes.
            int matches = 0;
            // As in RepeatNarrow, validate the clipped span once. The bitmap's
            // signed stride also handles bottom-up and padded row layouts.
            var target = _target;
            int stride = target.RowBytes;
            ref byte first = ref MemoryMarshal.GetReference(target.GetRow(top - _oy).Slice((left - _ox) * 4, bytes));
            for (int y = top; y < bottom; y++)
            {
                bool compared = AdvSimd.Arm64.IsSupported && bytes is >= 64 and <= 80 && y != top && bottom - y >= 4;
                if (compared)
                {
                    int repeat = RepeatArmRows(ref Unsafe.Add(ref first, (nint)(y - top) * stride), stride,
                        bottom - y, previous, output);
                    if (repeat > 0) matches = 2;
                    y += repeat;
                    if (y == bottom) break;
                }
                var dst = MemoryMarshal.CreateSpan(ref Unsafe.Add(ref first, (nint)(y - top) * stride), bytes);
                if (!compared && y != top && dst.SequenceEqual(previous))
                {
                    output.CopyTo(dst);
                    matches = 2;
                    continue;
                }
                bool replace = matches == 0;
                if (replace) dst.CopyTo(previous);
                else matches--;
                for (int i = 0; i < areas.Length; i++)
                {
                    var a = areas[i];
                    Kernels.SrcOverSolid(dst.Slice((a.X - left) * 4, a.Width * 4), bgra, _solid, masks.Slice(2 * i, a.Width));
                }
                if (replace) dst.CopyTo(output);
            }
            GC.KeepAlive(target);
        }
    }

    // Adjacent thin bars are walked in scanline order instead of making one
    // strided pass per bar. Each row still visits its rectangles in command
    // order, with the same per-row coverage as the single-rectangle loop
    // below, so every pixel receives the same blends in the same order.
    bool TryColumnSweep(scoped ReadOnlySpan<Rect> rects, FillSink sink)
    {
        Span<PixelRect> areas = stackalloc PixelRect[ColumnBlock];
        // Per bar: top edge row, first and end interior row, bottom edge row (int.MinValue: none).
        Span<int> rows = stackalloc int[ColumnBlock * 4];
        Span<float> masks = stackalloc float[ColumnBlock * 2];
        Span<float> edges = stackalloc float[ColumnBlock * 4];
        Span<int> events = stackalloc int[ColumnBlock * 4];
        areas = areas[..rects.Length];
        int left = int.MaxValue, right = int.MinValue, eventCount = 0;
        for (int i = 0; i < rects.Length; i++)
        {
            if (!RectArea(rects[i], true, out var dev, out var a) || a.Width is < 1 or > 2 ||
                !dev.IsFinite || IsInt(dev.Left) && IsInt(dev.Right)) return false;
            left = Math.Min(left, a.X);
            right = Math.Max(right, a.Right);
            if (right - left > BatchMaskWidth) return false;
            areas[i] = a;
            var row = masks.Slice(2 * i, a.Width);
            for (int x = 0; x < a.Width; x++)
            {
                float coverage = Overlap(a.X + x, a.X + x + 1, dev.Left, dev.Right);
                if (!(coverage > 0)) return false;
                row[x] = coverage;
            }
            // Rows with partial vertical coverage scale the horizontal mask,
            // exactly as the per-rectangle loop does; all others are interior.
            int from = a.Y, to = a.Bottom, top = int.MinValue, bottom = int.MinValue;
            float vy = Overlap(from, from + 1, dev.Top, dev.Bottom);
            if (!(vy > 0)) return false;
            if (vy != 1f)
            {
                Kernels.Scale(row, vy, edges.Slice(4 * i, a.Width));
                top = from++;
            }
            if (to > from)
            {
                vy = Overlap(to - 1, to, dev.Top, dev.Bottom);
                if (!(vy > 0)) return false;
                if (vy != 1f)
                {
                    Kernels.Scale(row, vy, edges.Slice(4 * i + 2, a.Width));
                    bottom = --to;
                }
            }
            rows[4 * i] = top;
            rows[4 * i + 1] = from;
            rows[4 * i + 2] = to;
            rows[4 * i + 3] = bottom;
            events[eventCount++] = a.Y;
            events[eventCount++] = from;
            events[eventCount++] = to;
            events[eventCount++] = a.Bottom;
        }
        events = events[..eventCount];
        events.Sort();
        sink.ColumnSweep(areas, rows, masks, edges, left, right, events);
        return true;
    }

    sealed partial class FillSink
    {
        public void ColumnSweep(scoped ReadOnlySpan<PixelRect> areas, scoped ReadOnlySpan<int> rows,
            scoped ReadOnlySpan<float> masks, scoped Span<float> edges, int left, int right, scoped ReadOnlySpan<int> events)
        {
            bool bgra = _target.Format == PixelFormat.Bgra8888;
            for (int i = 0; i < areas.Length; i++)
            {
                var area = areas[i];
                int height = rows[4 * i + 2] - rows[4 * i + 1];
                if (height <= 0) continue;
                _surface.MarkContent(area.X - _ox, rows[4 * i + 1] - _oy, area.Width, height);
                Pixels += height * area.Width;
                RasterPixels += height * area.Width;
            }
            Span<byte> previous = stackalloc byte[BatchMaskWidth * 4];
            Span<byte> output = stackalloc byte[BatchMaskWidth * 4];
            // Interior rows of a bar always use the same coverage: its last
            // input and result stay valid across spans (edge rows bypass them).
            Span<ulong> last = stackalloc ulong[ColumnBlock];
            Span<ulong> blended = stackalloc ulong[ColumnBlock];
            Span<bool> cached = stackalloc bool[ColumnBlock];
            Span<byte> active = stackalloc byte[ColumnBlock];
            cached.Clear();
            // As in RepeatNarrow, validate the clipped span once. The bitmap's
            // signed stride also handles bottom-up and padded row layouts.
            var target = _target;
            int stride = target.RowBytes;
            int topRow = events[0];
            ref byte origin = ref MemoryMarshal.GetReference(target.GetRow(topRow - _oy).Slice((left - _ox) * 4, 4 * (right - left)));
            for (int e = 0; e + 1 < events.Length; e++)
            {
                int y0 = events[e], y1 = events[e + 1];
                if (y0 == y1) continue;
                // The same rectangles are active, with the same coverage, on every row of [y0, y1).
                int spanLeft = int.MaxValue, spanRight = int.MinValue;
                bool edge = false;
                for (int i = 0; i < areas.Length; i++)
                {
                    if (rows[4 * i] == y0 || rows[4 * i + 3] == y0) edge = true;
                    else if (rows[4 * i + 1] <= y0 && y0 < rows[4 * i + 2])
                    {
                        spanLeft = Math.Min(spanLeft, areas[i].X);
                        spanRight = Math.Max(spanRight, areas[i].Right);
                    }
                }
                if (edge)
                {
                    // Partial rows are a single row each: blend every rectangle in order.
                    for (int y = y0; y < y1; y++)
                    {
                        ref byte line = ref Unsafe.Add(ref origin, (nint)(y - topRow) * stride);
                        for (int i = 0; i < areas.Length; i++)
                        {
                            var a = areas[i];
                            if (rows[4 * i] == y) Row(y, a.X, edges.Slice(4 * i, a.Width));
                            else if (rows[4 * i + 3] == y) Row(y, a.X, edges.Slice(4 * i + 2, a.Width));
                            else if (rows[4 * i + 1] <= y && y < rows[4 * i + 2])
                                Kernels.SrcOverSolid(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref line, (a.X - left) * 4), a.Width * 4),
                                    bgra, _solid, masks.Slice(2 * i, a.Width));
                        }
                    }
                    continue;
                }
                if (spanLeft >= spanRight) continue;
                int activeCount = 0;
                for (int i = 0; i < areas.Length; i++)
                    if (rows[4 * i + 1] <= y0 && y0 < rows[4 * i + 2]) active[activeCount++] = (byte)i;
                int bytes = 4 * (spanRight - spanLeft);
                var input = previous[..bytes];
                var result = output[..bytes];
                ref byte first = ref Unsafe.Add(ref origin, (nint)(y0 - topRow) * stride + (spanLeft - left) * 4);
                // A destination row equal to the last blended input gets the
                // same output. Keep that input across isolated grid rows, but
                // relearn it promptly when the background actually changes.
                int matches = 0;
                for (int y = y0; y < y1; y++)
                {
                    bool compared = AdvSimd.Arm64.IsSupported && bytes is >= 64 and <= 80 && y != y0 && y1 - y >= 4;
                    if (compared)
                    {
                        int repeat = RepeatArmRows(ref Unsafe.Add(ref first, (nint)(y - y0) * stride), stride, y1 - y, input, result);
                        if (repeat > 0) matches = 2;
                        y += repeat;
                        if (y == y1) break;
                    }
                    ref byte line = ref Unsafe.Add(ref first, (nint)(y - y0) * stride);
                    var dst = MemoryMarshal.CreateSpan(ref line, bytes);
                    if (!compared && y != y0 && dst.SequenceEqual(input))
                    {
                        result.CopyTo(dst);
                        matches = 2;
                        continue;
                    }
                    bool replace = matches == 0;
                    if (replace) dst.CopyTo(input);
                    else matches--;
                    // Otherwise each bar reuses its own last result for an
                    // unchanged destination, as RepeatNarrow does per column.
                    for (int k = 0; k < activeCount; k++)
                    {
                        int i = active[k];
                        var a = areas[i];
                        ref byte pixel = ref Unsafe.Add(ref line, (a.X - spanLeft) * 4);
                        ulong value = a.Width == 1 ? Unsafe.ReadUnaligned<uint>(ref pixel) : Unsafe.ReadUnaligned<ulong>(ref pixel);
                        if (cached[i] && value == last[i])
                        {
                            if (a.Width == 1) Unsafe.WriteUnaligned(ref pixel, (uint)blended[i]);
                            else Unsafe.WriteUnaligned(ref pixel, blended[i]);
                            continue;
                        }
                        Kernels.SrcOverSolid(MemoryMarshal.CreateSpan(ref pixel, a.Width * 4), bgra, _solid, masks.Slice(2 * i, a.Width));
                        last[i] = value;
                        blended[i] = a.Width == 1 ? Unsafe.ReadUnaligned<uint>(ref pixel) : Unsafe.ReadUnaligned<ulong>(ref pixel);
                        cached[i] = true;
                    }
                    if (replace) dst.CopyTo(result);
                }
            }
            GC.KeepAlive(target);
        }
    }

    bool FillRectBatch(scoped ReadOnlySpan<Rect> rects, in PaintData paint, scoped ReadOnlySpan<ushort> ordinals)
    {
        var sink = PrepareSink(paint, null);
        if (sink is null) return true;
        Span<float> horizontal = stackalloc float[32];
        Span<float> scaled = stackalloc float[32];
        var lanes = MemoryMarshal.Cast<float, Vector4>(horizontal);
        int length = ordinals.IsEmpty ? rects.Length : ordinals.Length;
        for (int i = 0; i < length; i++)
        {
            if (i != 0 && !ConsumeDrawBudget()) return false;
            // A worst-case bound ensures the grouped loop cannot cross either
            // work budget. Indirect or tiny runs keep the ordinary loop.
            int block = Math.Min(length - i, ColumnBlock);
            // Column-indexed jobs keep the shared-interval block: its long spans
            // suit their short, column-split work. Elsewhere sweep all rows.
            if ((i & (ColumnBlock - 1)) == 0 && block >= 4 && ordinals.IsEmpty &&
                _commandBudget >= block - 1 &&
                _workBudget - FrameWork >= 2L * block * _state.Clip.Bounds.Height &&
                (_scheduledBatch is { IndexedColumns: true }
                    ? TryColumnBlock(rects.Slice(i, block), sink)
                    : TryColumnSweep(rects.Slice(i, block), sink)))
            {
                _commandBudget -= block - 1;
                i += block - 1;
                continue;
            }
            ref readonly var rect = ref rects[ordinals.IsEmpty ? i : ordinals[i]];
            if (!RectArea(rect, true, out var dev, out var area)) continue;
            if (area.Width > horizontal.Length || IsInt(dev.Left) && IsInt(dev.Right))
            {
                FillRect(rect, paint, null, true);
                continue;
            }
            var left = new Vector4(dev.Left);
            var right = new Vector4(dev.Right);
            var px = new Vector4(area.X) + new Vector4(0, 1, 2, 3);
            for (int k = 0; k < area.Width; k += 4)
            {
                lanes[k / 4] = Vector4.Max(Vector4.Zero,
                    Vector4.Min(px + Vector4.One, right) - Vector4.Max(px, left));
                px += new Vector4(4);
            }
            var row = horizontal[..area.Width];
            for (int y = area.Y; y < area.Bottom; y++)
            {
                float vy = Overlap(y, y + 1, dev.Top, dev.Bottom);
                if (vy <= 0) continue;
                if (vy == 1f && area.Width <= 2 && area.Bottom - y >= 5)
                {
                    // Preserve fractional end rows; between them the horizontal
                    // mask is constant. Destination checks keep overlaps ordered.
                    int end = area.Bottom - (dev.Bottom < area.Bottom ? 1 : 0);
                    sink.RepeatSolidScanline(y, end, area.X, row, false);
                    y = end - 1;
                }
                else if (vy == 1f) sink.Row(y, area.X, row);
                else
                {
                    var coverage = scaled[..area.Width];
                    Kernels.Scale(row, vy, coverage);
                    sink.Row(y, area.X, coverage);
                }
            }
        }
        return true;
    }
}
