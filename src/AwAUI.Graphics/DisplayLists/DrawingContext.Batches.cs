using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics;

public sealed partial class DrawingContext
{
    /// <summary>按输入顺序填充矩形。录制时复制几何数据，调用方可立即复用输入。</summary>
    public void FillRects(scoped ReadOnlySpan<Rect> rects, Paint paint)
    {
        if (rects.IsEmpty || IsInvisible(paint)) return;
        int max = MaxItems<FillBatchCmd, Rect>();
        bool local = _state.Clip is null && _state.Ctm.IsIdentity;
        bool encoded = false;
        FillBatchCmd cmd = default;
        while (!rects.IsEmpty)
        {
            int count = 0, limit = Math.Min(max, rects.Length);
            var lo = new Vector2(float.PositiveInfinity);
            var hi = new Vector2(float.NegativeInfinity);
            while (count < limit)
            {
                var r = rects[count];
                if (r.IsEmpty || !r.IsFinite) break;
                if (local)
                {
                    lo = Vector2.Min(lo, r.TopLeft);
                    hi = Vector2.Max(hi, r.BottomRight);
                }
                else Include(r);
                count++;
            }
            if (count != 0)
            {
                if (local) _bounds = _bounds.Union(Rect.FromLTRB(lo.X, lo.Y, hi.X, hi.Y));
                if (!encoded) { cmd.Paint = Encode(paint); encoded = true; }
                WriteBatch(DrawOp.FillRects, Flags(paint), cmd, rects[..count]);
            }
            rects = rects[(count < limit ? count + 1 : count)..];
        }
    }

    /// <summary>按输入顺序填充同半径的圆，重叠区域逐个混合。</summary>
    public void FillCircles(scoped ReadOnlySpan<Point> centers, float radius, Paint paint)
    {
        float diameter = 2 * radius;
        if (centers.IsEmpty || !(radius > 0) || !float.IsFinite(diameter) || IsInvisible(paint)) return;
        int max = MaxItems<FillBatchCmd, Point>();
        bool local = _state.Clip is null && _state.Ctm.IsIdentity;
        bool encoded = false;
        FillBatchCmd cmd = new() { Radius = radius };
        while (!centers.IsEmpty)
        {
            int count = 0, limit = Math.Min(max, centers.Length);
            var lo = new Vector2(float.PositiveInfinity);
            var hi = new Vector2(float.NegativeInfinity);
            while (count < limit)
            {
                var p = centers[count];
                var r = new Rect(p.X - radius, p.Y - radius, diameter, diameter);
                if (!r.IsFinite) break;
                if (local)
                {
                    lo = Vector2.Min(lo, r.TopLeft);
                    hi = Vector2.Max(hi, r.BottomRight);
                }
                else Include(r);
                count++;
            }
            if (count != 0)
            {
                if (local) _bounds = _bounds.Union(Rect.FromLTRB(lo.X, lo.Y, hi.X, hi.Y));
                if (!encoded) { cmd.Paint = Encode(paint); encoded = true; }
                WriteBatch(DrawOp.FillCircles, Flags(paint), cmd, centers[..count]);
            }
            centers = centers[(count < limit ? count + 1 : count)..];
        }
    }

    /// <summary>绘制一条连续的开放折线。少于两个点或包含非有限点时忽略整条折线。</summary>
    public void DrawPolyline(scoped ReadOnlySpan<Point> points, Paint paint, Stroke stroke)
    {
        if (points.Length < 2 || !IsDrawable(stroke) || IsInvisible(paint)) return;
        float l = points[0].X, t = points[0].Y, r = l, b = t;
        foreach (var p in points)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) return;
            l = MathF.Min(l, p.X); t = MathF.Min(t, p.Y);
            r = MathF.Max(r, p.X); b = MathF.Max(b, p.Y);
        }
        // 不能分段：连接样式、虚线相位和端帽必须在整条折线上计算。
        if (points.Length > MaxItems<DrawPolylineCmd, Point>())
        {
            StrokePath(new PathBuilder().AddPolyline(points).ToPath(), paint, stroke);
            return;
        }
        Include(Rect.FromLTRB(l, t, r, b).Inflate(stroke.Outset));
        var cmd = new DrawPolylineCmd { Paint = Encode(paint), StrokeRef = AddResource(stroke) };
        WriteBatch(DrawOp.DrawPolyline, Flags(paint), cmd, points);
    }

    // 命令头以 4 字节为单位；以上固定头和元素的大小都是 4 的倍数。
    static int MaxItems<THeader, T>() where THeader : unmanaged where T : unmanaged =>
        (ushort.MaxValue * 4 - 4 - Unsafe.SizeOf<THeader>()) / Unsafe.SizeOf<T>();

    void WriteBatch<THeader, T>(DrawOp op, DrawFlags flags, THeader header, scoped ReadOnlySpan<T> items)
        where THeader : unmanaged where T : unmanaged
    {
        if (_finished) throw new InvalidOperationException("DrawingContext has already been finished.");
        int prefix = 4 + Unsafe.SizeOf<THeader>();
        var data = MemoryMarshal.AsBytes(items);
        int size = prefix + data.Length;
        EnsureCapacity(size);
        var dst = _buffer.AsSpan(_length, size);
        var command = new CommandHeader { Op = op, Flags = flags, Size4 = checked((ushort)(size / 4)) };
        MemoryMarshal.Write(dst, in command);
        MemoryMarshal.Write(dst[4..], in header);
        data.CopyTo(dst[prefix..]);
        _length += size;
        _commandCount++;
    }
}
