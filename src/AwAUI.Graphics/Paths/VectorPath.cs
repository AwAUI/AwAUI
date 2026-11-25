using System;
using System.Collections.Generic;

namespace AwAUI.Graphics;

public enum PathVerb : byte { Move, Line, Quad, Cubic, Close }

public enum FillRule : byte { NonZero, EvenOdd }

/// <summary>
/// 不可变的矢量路径：动词序列 + 控制点。由 <see cref="PathBuilder"/> 构建，可跨线程共享。
/// </summary>
public sealed class VectorPath
{
    readonly PathVerb[] _verbs;
    readonly Point[] _points;
    readonly int _verbCount;
    readonly int _pointCount;

    internal VectorPath(PathVerb[] verbs, Point[] points, FillRule fillRule)
        : this(verbs, verbs.Length, points, points.Length, fillRule)
    {
    }

    /// <summary>
    /// 用数组的前 <paramref name="verbCount"/>/<paramref name="pointCount"/> 项构建路径（数组可大于实际长度）。
    /// 只在数组不会再被修改时使用；<see cref="PathBuilder.ToPathShared"/> 会故意共享可复用缓冲，调用方负责生命周期。
    /// </summary>
    internal VectorPath(PathVerb[] verbs, int verbCount, Point[] points, int pointCount, FillRule fillRule)
    {
        _verbs = verbs;
        _points = points;
        _verbCount = verbCount;
        _pointCount = pointCount;
        FillRule = fillRule;
        Bounds = ComputeBounds(points, pointCount);
    }

    public FillRule FillRule { get; }

    /// <summary>控制点的包围盒（对贝塞尔曲线是保守的）。</summary>
    public Rect Bounds { get; }

    public ReadOnlySpan<PathVerb> Verbs => new(_verbs, 0, _verbCount);
    public ReadOnlySpan<Point> Points => new(_points, 0, _pointCount);
    public bool IsEmpty => _verbCount == 0;

    /// <summary>得到一个只改变填充规则的副本（共享数据）。</summary>
    public VectorPath WithFillRule(FillRule rule) => rule == FillRule ? this : new VectorPath(_verbs, _verbCount, _points, _pointCount, rule);

    static Rect ComputeBounds(Point[] pts, int count)
    {
        if (count == 0) return Rect.Empty;
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            var p = pts[i];
            if (p.X < l) l = p.X;
            if (p.X > r) r = p.X;
            if (p.Y < t) t = p.Y;
            if (p.Y > b) b = p.Y;
        }
        return Rect.FromLTRB(l, t, r, b);
    }

    public static VectorPath FromRect(Rect r) => new PathBuilder().AddRect(r).ToPath();
    public static VectorPath FromRoundRect(in RoundRect rr) => new PathBuilder().AddRoundRect(rr).ToPath();
    public static VectorPath FromEllipse(Rect r) => new PathBuilder().AddEllipse(r).ToPath();

    /// <summary>逐段枚举（每个 Move 开始一个子路径）。</summary>
    public IEnumerable<(PathVerb Verb, Point[] Points)> Segments()
    {
        int pi = 0;
        for (int vi = 0; vi < _verbCount; vi++)
        {
            var v = _verbs[vi];
            int n = v switch { PathVerb.Move => 1, PathVerb.Line => 1, PathVerb.Quad => 2, PathVerb.Cubic => 3, _ => 0 };
            var seg = new Point[n];
            Array.Copy(_points, pi, seg, 0, n);
            pi += n;
            yield return (v, seg);
        }
    }
}
