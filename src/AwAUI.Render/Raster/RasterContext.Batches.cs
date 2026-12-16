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
                FillEllipse(new Rect(x, y, size, size), paint, null, aa);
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
