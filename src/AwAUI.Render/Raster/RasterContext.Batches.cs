using System;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // 整像素平移不改变覆盖率。只在批次内部持有归一化模板，避免每个圆重复查表。
    bool FillCircleBatch(scoped ReadOnlySpan<Point> centers, int radius, in PaintData paint, bool aa)
    {
        int size = 2 * radius;
        RoundRectMask? mask = null;
        FillSink? sink = null;
        for (int i = 0; i < centers.Length; i++)
        {
            if (i != 0 && !ConsumeDrawBudget()) return false;
            var p = centers[i];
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
    const int BatchMaskSize = 64;
    const int BatchMaskSlots = 64;
    struct BatchMask
    {
        public RoundClipKey Key;
        public float[]? Rows;
        public int TopEnd, BotStart;
        public bool OpaqueMiddle;
    }
    BatchMask[]? _batchMasks;

    void EmitSmallBatchMask(in RoundClipKey key, in RoundRect shape, in Matrix3x2 transform,
        PixelRect bounds, PixelRect area, int topEnd, int botStart, in PaintData paint, bool aa)
    {
        var sink = PrepareSink(paint, null);
        if (sink is null) return;
        var masks = _batchMasks ??= new BatchMask[BatchMaskSlots];
        ref var entry = ref masks[key.GetHashCode() & (BatchMaskSlots - 1)];
        int width = bounds.Width;
        if (entry.Rows is null || entry.TopEnd != topEnd || entry.BotStart != botStart || !entry.Key.Equals(key))
        {
            var buffer = entry.Rows ??= new float[BatchMaskSize];
            entry.Key = default;
            Array.Clear(buffer);
            var builder = _pathScratch.Clear().AddRoundRect(shape);
            _poly.Clear();
            var window = new PixelRect(0, 0, width, bounds.Height);
            Flattener.FlattenToPolygons(builder.WrittenVerbs, builder.WrittenPoints, transform,
                Flattener.DefaultTolerance, _poly, CullRect.FromPixels(window, 1));
            // Store the top, then the bottom, then a single repeating middle scanline.
            if (topEnd > 0)
                _rasterizer.Fill(_poly, FillRule.NonZero, aa, new PixelRect(0, 0, width, topEnd), window,
                    _roundSink.Reset(buffer, window));
            if (botStart < bounds.Height)
                _rasterizer.Fill(_poly, FillRule.NonZero, aa, new PixelRect(0, botStart, width, bounds.Height - botStart), window,
                    _roundSink.Reset(buffer, new PixelRect(0, botStart - topEnd, width, bounds.Height)));
            if (topEnd < botStart)
            {
                int mid = topEnd + bounds.Height - botStart;
                _rasterizer.Fill(_poly, FillRule.NonZero, aa, new PixelRect(0, topEnd, width, 1), window,
                    _roundSink.Reset(buffer, new PixelRect(0, topEnd - mid, width, bounds.Height)));
                entry.OpaqueMiddle = !buffer.AsSpan(mid * width, width).ContainsAnyExcept(1f);
            }
            entry.TopEnd = topEnd;
            entry.BotStart = botStart;
            entry.Key = key;
        }
        int offset = area.X - bounds.X;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            int row = y - bounds.Y;
            if (row >= botStart) row -= botStart - topEnd;
            else if (row >= topEnd)
            {
                if (entry.OpaqueMiddle) { sink.Run(y, area.X, area.Width, 1f); continue; }
                row = topEnd + bounds.Height - botStart;
            }
            sink.Row(y, area.X, entry.Rows.AsSpan(row * width + offset, area.Width));
        }
    }

    bool FillRectBatch(scoped ReadOnlySpan<Rect> rects, in PaintData paint)
    {
        var sink = PrepareSink(paint, null);
        if (sink is null) return true;
        Span<float> horizontal = stackalloc float[32];
        Span<float> scaled = stackalloc float[32];
        var lanes = MemoryMarshal.Cast<float, Vector4>(horizontal);
        for (int i = 0; i < rects.Length; i++)
        {
            if (i != 0 && !ConsumeDrawBudget()) return false;
            if (!RectArea(rects[i], true, out var dev, out var area)) continue;
            if (area.Width > horizontal.Length || IsInt(dev.Left) && IsInt(dev.Right))
            {
                FillRect(rects[i], paint, null, true);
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
                if (vy == 1f) sink.Row(y, area.X, row);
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
