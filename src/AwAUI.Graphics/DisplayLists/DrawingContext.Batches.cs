using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics;

/// <summary>一个独立混合的实色圆。批内允许不同颜色、透明度及半径。</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct CircleInstance(Point Center, float Radius, Color Color)
{
    public Rect Bounds => new(Center.X - Radius, Center.Y - Radius, 2 * Radius, 2 * Radius);
}

/// <summary>独立线段；与相邻线段不共享连接点或虚线相位。</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct LineSegment(Point P0, Point P1)
{
    public Rect Bounds => Rect.FromLTRB(MathF.Min(P0.X, P1.X), MathF.Min(P0.Y, P1.Y),
        MathF.Max(P0.X, P1.X), MathF.Max(P0.Y, P1.Y));
}

public sealed partial class DrawingContext
{
    /// <summary>按输入顺序填充矩形。录制时复制几何数据，调用方可立即复用输入。</summary>
    public void FillRects(scoped ReadOnlySpan<Rect> rects, Paint paint) => FillRectBatch(rects, 0, paint);

    /// <summary>按输入顺序逐个填充共享圆角半径的矩形。非正半径按直角矩形处理。</summary>
    public void FillRoundRects(scoped ReadOnlySpan<Rect> rects, float radius, Paint paint)
    {
        if (float.IsFinite(radius)) FillRectBatch(rects, MathF.Max(0, radius), paint);
    }

    void FillRectBatch(scoped ReadOnlySpan<Rect> rects, float radius, Paint paint)
    {
        if (rects.IsEmpty || IsInvisible(paint)) return;
        int max = MaxItems<FillBatchCmd, Rect>();
        bool local = _state.Clip is null && _state.Ctm.IsIdentity;
        bool encoded = false;
        FillBatchCmd cmd = new() { Radius = radius };
        var op = radius > 0 ? DrawOp.FillRoundRects : DrawOp.FillRects;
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
                WriteBatch(op, Flags(paint), cmd, rects[..count]);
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
    /// <summary>依次使用 SrcOver 和抗锯齿填充实色圆。忽略无效、透明的实例。</summary>
    public void FillCircles(scoped ReadOnlySpan<CircleInstance> circles)
    {
        int max = MaxItems<PaintData, CircleInstance>();
        bool local = _state.Clip is null && _state.Ctm.IsIdentity;
        var paint = new PaintData(default, -1, BlendMode.SrcOver);
        while (!circles.IsEmpty)
        {
            int count = 0, limit = Math.Min(max, circles.Length);
            var lo = new Vector2(float.PositiveInfinity);
            var hi = new Vector2(float.NegativeInfinity);
            while (count < limit)
            {
                ref readonly var item = ref circles[count];
                var rect = item.Bounds;
                if (!(item.Radius > 0) || !rect.IsFinite || item.Color.IsTransparent) break;
                if (local)
                {
                    lo = Vector2.Min(lo, rect.TopLeft);
                    hi = Vector2.Max(hi, rect.BottomRight);
                }
                else Include(rect);
                count++;
            }
            if (count != 0)
            {
                if (local) _bounds = _bounds.Union(Rect.FromLTRB(lo.X, lo.Y, hi.X, hi.Y));
                WriteBatch(DrawOp.FillCircleInstances, DrawFlags.AntiAlias, paint, circles[..count]);
            }
            circles = circles[(count < limit ? count + 1 : count)..];
        }
    }

    /// <summary>等价于对所有圆执行一次 AddCircle + 非零规则填充；重叠区域只混合一次。</summary>
    public void FillCircleUnion(scoped ReadOnlySpan<Point> centers, float radius, Paint paint)
    {
        if (centers.IsEmpty || !(radius > 0) || !float.IsFinite(2 * radius) || IsInvisible(paint)) return;
        var lo = new Vector2(float.PositiveInfinity);
        var hi = new Vector2(float.NegativeInfinity);
        var extent = new Vector2(radius);
        foreach (var p in centers)
        {
            // Match AddEllipse's reconstructed center, including single-precision rounding.
            Vector2 center = (Vector2)p - extent + extent;
            if (!float.IsFinite(center.X) || !float.IsFinite(center.Y)) return;
            lo = Vector2.Min(lo, center);
            hi = Vector2.Max(hi, center);
        }
        lo -= extent;
        hi += extent;
        var bounds = Rect.FromLTRB(lo.X, lo.Y, hi.X, hi.Y);
        if (!bounds.IsFinite) return;
        if (centers.Length > MaxItems<FillBatchCmd, Point>())
        {
            // Never split a compound fill at a command boundary. This builder is not reused.
            var builder = new PathBuilder();
            foreach (var p in centers) builder.AddCircle(p, radius);
            FillPath(builder.ToPathShared(), paint);
            return;
        }
        Include(bounds);
        WriteBatch(DrawOp.FillCircleUnion, Flags(paint), new FillBatchCmd { Paint = Encode(paint), Radius = radius }, centers);
    }

    /// <summary>逐条描边，保留每条线段各自的端帽和虚线起点。</summary>
    public void DrawLines(scoped ReadOnlySpan<LineSegment> lines, Paint paint, Stroke stroke)
    {
        if (lines.IsEmpty || !IsDrawable(stroke) || IsInvisible(paint)) return;
        int max = MaxItems<DrawPolylineCmd, LineSegment>();
        bool encoded = false;
        DrawPolylineCmd cmd = default;
        while (!lines.IsEmpty)
        {
            int count = 0, limit = Math.Min(max, lines.Length);
            while (count < limit)
            {
                var line = lines[count];
                if (!IsFinite(line.P0.X) || !IsFinite(line.P0.Y) || !IsFinite(line.P1.X) || !IsFinite(line.P1.Y) ||
                    (line.P0 == line.P1 && stroke.Cap == StrokeCap.Butt)) break;
                Include(line.Bounds.Inflate(stroke.Outset));
                count++;
            }
            if (count != 0)
            {
                if (!encoded)
                {
                    cmd = new DrawPolylineCmd { Paint = Encode(paint), StrokeRef = AddResource(stroke) };
                    encoded = true;
                }
                WriteBatch(DrawOp.DrawLines, Flags(paint), cmd, lines[..count]);
            }
            lines = lines[(count < limit ? count + 1 : count)..];
        }
    }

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
