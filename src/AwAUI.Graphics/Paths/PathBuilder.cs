using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AwAUI.Graphics;

/// <summary>可变的路径构建器。</summary>
public sealed class PathBuilder
{
    /// <summary>用三次贝塞尔近似四分之一圆弧的控制点系数。</summary>
    internal const float Kappa = 0.5522847498f;

    // 用数组而不是 List：ToPathShared 可以把数组直接交给 VectorPath（共享视图），避免每条命令复制两份数组。
    PathVerb[] _verbs = new PathVerb[16];
    Point[] _points = new Point[32];
    int _verbCount;
    int _pointCount;
    Point _current;
    Point _subpathStart;
    bool _hasSubpath;

    public FillRule FillRule { get; set; }

    /// <summary>清空内容并保留已分配的缓冲，供下一次构建复用。</summary>
    /// <summary>Current verbs, including any trailing move. Consume before mutating the builder.</summary>
    public ReadOnlySpan<PathVerb> WrittenVerbs => _verbs.AsSpan(0, _verbCount);

    /// <summary>Current control points. Consume before mutating the builder.</summary>
    public ReadOnlySpan<Point> WrittenPoints => _points.AsSpan(0, _pointCount);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public PathBuilder Clear()
    {
        _verbCount = 0;
        _pointCount = 0;
        _current = default;
        _subpathStart = default;
        _hasSubpath = false;
        return this;
    }

    void AddVerb(PathVerb verb)
    {
        if (_verbCount == _verbs.Length) Array.Resize(ref _verbs, _verbs.Length * 2);
        _verbs[_verbCount++] = verb;
    }

    void AddPoint(Point p)
    {
        if (_pointCount == _points.Length) Array.Resize(ref _points, _points.Length * 2);
        _points[_pointCount++] = p;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public PathBuilder MoveTo(float x, float y) => MoveTo(new Point(x, y));
    [MethodImpl(MethodImplOptions.NoInlining)]
    public PathBuilder LineTo(float x, float y) => LineTo(new Point(x, y));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public PathBuilder MoveTo(Point p)
    {
        // 连续的 MoveTo 只保留最后一个
        if (_verbCount > 0 && _verbs[_verbCount - 1] == PathVerb.Move)
            _points[_pointCount - 1] = p;
        else
        {
            AddVerb(PathVerb.Move);
            AddPoint(p);
        }
        _current = _subpathStart = p;
        _hasSubpath = true;
        return this;
    }

    void EnsureSubpath()
    {
        if (!_hasSubpath) MoveTo(_current);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public PathBuilder LineTo(Point p)
    {
        EnsureSubpath();
        AddVerb(PathVerb.Line);
        AddPoint(p);
        _current = p;
        return this;
    }

    public PathBuilder QuadTo(Point c, Point p)
    {
        EnsureSubpath();
        AddVerb(PathVerb.Quad);
        AddPoint(c);
        AddPoint(p);
        _current = p;
        return this;
    }

    public PathBuilder CubicTo(Point c1, Point c2, Point p)
    {
        EnsureSubpath();
        AddVerb(PathVerb.Cubic);
        AddPoint(c1);
        AddPoint(c2);
        AddPoint(p);
        _current = p;
        return this;
    }

    public PathBuilder Close()
    {
        if (_hasSubpath && _verbCount > 0 && _verbs[_verbCount - 1] != PathVerb.Close)
            AddVerb(PathVerb.Close);
        _current = _subpathStart;
        _hasSubpath = false;
        return this;
    }

    public PathBuilder AddRect(Rect r)
    {
        MoveTo(r.Left, r.Top).LineTo(r.Right, r.Top).LineTo(r.Right, r.Bottom).LineTo(r.Left, r.Bottom);
        return Close();
    }

    public PathBuilder AddRoundRect(in RoundRect rr)
    {
        if (rr.IsRect) return AddRect(rr.Rect);
        var r = rr.Rect;
        Size tl = rr.TopLeft, tr = rr.TopRight, br = rr.BottomRight, bl = rr.BottomLeft;
        float k = Kappa;
        MoveTo(r.Left + tl.Width, r.Top);
        LineTo(r.Right - tr.Width, r.Top);
        if (!tr.IsEmpty)
            CubicTo(new Point(r.Right - tr.Width * (1 - k), r.Top), new Point(r.Right, r.Top + tr.Height * (1 - k)), new Point(r.Right, r.Top + tr.Height));
        LineTo(r.Right, r.Bottom - br.Height);
        if (!br.IsEmpty)
            CubicTo(new Point(r.Right, r.Bottom - br.Height * (1 - k)), new Point(r.Right - br.Width * (1 - k), r.Bottom), new Point(r.Right - br.Width, r.Bottom));
        LineTo(r.Left + bl.Width, r.Bottom);
        if (!bl.IsEmpty)
            CubicTo(new Point(r.Left + bl.Width * (1 - k), r.Bottom), new Point(r.Left, r.Bottom - bl.Height * (1 - k)), new Point(r.Left, r.Bottom - bl.Height));
        LineTo(r.Left, r.Top + tl.Height);
        if (!tl.IsEmpty)
            CubicTo(new Point(r.Left, r.Top + tl.Height * (1 - k)), new Point(r.Left + tl.Width * (1 - k), r.Top), new Point(r.Left + tl.Width, r.Top));
        return Close();
    }

    public PathBuilder AddSmoothCurve(scoped ReadOnlySpan<Point> points)
    {
        if (points.Length < 3) return AddPolyline(points);
        MoveTo(points[0]);
        for (int i = 0; i < points.Length - 1; i++)
        {
            var (c1, c2) = SmoothControls(points, i);
            CubicTo(c1, c2, points[i + 1]);
        }
        return this;
    }

    /// <summary>Catmull-Rom control points for the cubic from knot i to knot i + 1.</summary>
    public static (Point C1, Point C2) SmoothControls(scoped ReadOnlySpan<Point> points, int i)
    {
        var a = points[i];
        var b = points[i + 1];
        var prev = i == 0 ? a : points[i - 1];
        var next = i + 2 == points.Length ? b : points[i + 2];
        return (new Point(a.X + (b.X - prev.X) / 6f, a.Y + (b.Y - prev.Y) / 6f),
            new Point(b.X - (next.X - a.X) / 6f, b.Y - (next.Y - a.Y) / 6f));
    }

    public PathBuilder AddPolyline(scoped ReadOnlySpan<Point> points)
    {
        if (points.IsEmpty) return this;
        MoveTo(points[0]);
        for (int i = 1; i < points.Length; i++) LineTo(points[i]);
        return this;
    }

    public PathBuilder AddEllipse(Rect r)
    {
        Span<Point> points = stackalloc Point[EllipsePointCount];
        WriteEllipsePoints(r, points);
        MoveTo(points[0]);
        for (int i = 1; i < points.Length; i += 3)
            CubicTo(points[i], points[i + 1], points[i + 2]);
        return Close();
    }

    internal const int EllipsePointCount = 13;

    // 与 VectorPath.FromEllipse 共用同一组控制点，保持曲线方向和舍入一致。
    internal static void WriteEllipsePoints(Rect r, Span<Point> points)
    {
        float cx = r.Center.X, cy = r.Center.Y, rx = r.Width / 2, ry = r.Height / 2;
        float kx = rx * Kappa, ky = ry * Kappa;
        points[0] = new(cx + rx, cy);
        points[1] = new(cx + rx, cy + ky);
        points[2] = new(cx + kx, cy + ry);
        points[3] = new(cx, cy + ry);
        points[4] = new(cx - kx, cy + ry);
        points[5] = new(cx - rx, cy + ky);
        points[6] = new(cx - rx, cy);
        points[7] = new(cx - rx, cy - ky);
        points[8] = new(cx - kx, cy - ry);
        points[9] = new(cx, cy - ry);
        points[10] = new(cx + kx, cy - ry);
        points[11] = new(cx + rx, cy - ky);
        points[12] = points[0];
    }

    public PathBuilder AddCircle(Point center, float radius) =>
        AddEllipse(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2));

    /// <summary>
    /// 添加一段椭圆弧（角度为弧度，顺时针为正，即 y 向下坐标系中的视觉顺时针）。
    /// <paramref name="connect"/> 为 true 时用直线连接当前点，否则开始新子路径。
    /// </summary>
    public PathBuilder AddArc(Point center, float rx, float ry, float startAngle, float sweepAngle, bool connect = false)
    {
        var start = new Point(center.X + rx * MathF.Cos(startAngle), center.Y + ry * MathF.Sin(startAngle));
        if (connect && _hasSubpath) LineTo(start); else MoveTo(start);
        int segments = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(sweepAngle) / (MathF.PI / 2) - 1e-4f));
        float step = sweepAngle / segments;
        float a0 = startAngle;
        for (int i = 0; i < segments; i++)
        {
            float a1 = a0 + step;
            float h = 4f / 3f * MathF.Tan((a1 - a0) / 4);
            float c0 = MathF.Cos(a0), s0 = MathF.Sin(a0), c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
            CubicTo(
                new Point(center.X + rx * (c0 - h * s0), center.Y + ry * (s0 + h * c0)),
                new Point(center.X + rx * (c1 + h * s1), center.Y + ry * (s1 - h * c1)),
                new Point(center.X + rx * c1, center.Y + ry * s1));
            a0 = a1;
        }
        return this;
    }

    public PathBuilder AddPath(VectorPath path)
    {
        int pi = 0;
        var pts = path.Points;
        foreach (var v in path.Verbs)
        {
            switch (v)
            {
                case PathVerb.Move: MoveTo(pts[pi++]); break;
                case PathVerb.Line: LineTo(pts[pi++]); break;
                case PathVerb.Quad: QuadTo(pts[pi], pts[pi + 1]); pi += 2; break;
                case PathVerb.Cubic: CubicTo(pts[pi], pts[pi + 1], pts[pi + 2]); pi += 3; break;
                case PathVerb.Close: Close(); break;
            }
        }
        return this;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public VectorPath ToPath()
    {
        // 去掉末尾孤立的 MoveTo
        int verbs = _verbCount, points = _pointCount;
        if (verbs > 0 && _verbs[verbs - 1] == PathVerb.Move)
        {
            verbs--;
            points--;
        }
        var copiedVerbs = new PathVerb[verbs];
        var copiedPoints = new Point[points];
        Array.Copy(_verbs, copiedVerbs, verbs);
        Array.Copy(_points, copiedPoints, points);
        return new VectorPath(copiedVerbs, verbs, copiedPoints, points, FillRule);
    }

    /// <summary>
    /// 返回共享当前缓冲的路径视图（不复制数组）。只在下次修改 / <see cref="Clear"/> 之前有效，
    /// 供逐命令复用同一个构建器的渲染循环使用。调用方不得保存该路径。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public VectorPath ToPathShared()
    {
        // 去掉末尾孤立的 MoveTo（只缩短视图长度，不修改缓冲）
        int verbs = _verbCount, points = _pointCount;
        if (verbs > 0 && _verbs[verbs - 1] == PathVerb.Move)
        {
            verbs--;
            points--;
        }
        return new VectorPath(_verbs, verbs, _points, points, FillRule, shared: true);
    }
}
