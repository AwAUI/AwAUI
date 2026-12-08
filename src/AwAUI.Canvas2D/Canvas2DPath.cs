using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Canvas2D;

/// <summary>
/// Reusable 2D path matching HTML5 <c>Path2D</c>, backed by <see cref="PathBuilder"/> / <see cref="VectorPath"/>,
/// with cached flattened polyline acceleration for zero-allocation <see cref="ContainsPoint"/> and
/// <see cref="IsPointOnStroke"/> hit-testing (ZRender &amp; Canvas 2D picking).
/// </summary>
public sealed class Canvas2DPath
{
    static readonly VectorPath s_emptyPath = new PathBuilder().ToPath();
    readonly PathBuilder _builder = new();
    bool _hasCurrentPoint;
    bool _hasAnyVerb;
    Point _currentPoint;
    Point _subpathStart;
    VectorPath? _cachedNonZero;
    VectorPath? _cachedEvenOdd;

    // Lazily cached flattened segments for repeated hit tests (zero allocations per ContainsPoint / IsPointOnStroke)
    Point[]? _flatPoints;
    int[]? _flatRanges; // pairs of (start, count) per subpath
    int _flatRangeCount;
    bool _flatClosedMode;
    bool _hasFlattened;

    public Canvas2DPath() { }

    public Canvas2DPath(Canvas2DPath other)
    {
        if (other is not null) AddPath(other);
    }

    public bool IsEmpty => !_hasAnyVerb;

    internal Point CurrentPoint => _currentPoint;
    internal bool HasCurrentPoint => _hasCurrentPoint;

    internal void Clear()
    {
        _builder.Clear();
        _hasCurrentPoint = false;
        _hasAnyVerb = false;
        _currentPoint = default;
        _subpathStart = default;
        InvalidateCache();
    }

    public void MoveTo(float x, float y) => MoveTo(new Point(x, y));

    internal void MoveTo(Point p)
    {
        if (!IsFinite(p)) return;
        _builder.MoveTo(p);
        _currentPoint = _subpathStart = p;
        _hasCurrentPoint = true;
        _hasAnyVerb = true;
        InvalidateCache();
    }

    public void LineTo(float x, float y) => LineTo(new Point(x, y));

    internal void LineTo(Point p)
    {
        if (!IsFinite(p)) return;
        if (!_hasCurrentPoint)
        {
            MoveTo(p);
            return;
        }
        _builder.LineTo(p);
        _currentPoint = p;
        _hasAnyVerb = true;
        InvalidateCache();
    }

    public void QuadraticCurveTo(float cpx, float cpy, float x, float y) =>
        QuadraticCurveTo(new Point(cpx, cpy), new Point(x, y));

    internal void QuadraticCurveTo(Point cp, Point p)
    {
        if (!IsFinite(cp) || !IsFinite(p)) return;
        if (!_hasCurrentPoint) MoveTo(cp);
        _builder.QuadTo(cp, p);
        _currentPoint = p;
        _hasAnyVerb = true;
        InvalidateCache();
    }

    public void BezierCurveTo(float cp1x, float cp1y, float cp2x, float cp2y, float x, float y) =>
        BezierCurveTo(new Point(cp1x, cp1y), new Point(cp2x, cp2y), new Point(x, y));

    internal void BezierCurveTo(Point cp1, Point cp2, Point p)
    {
        if (!IsFinite(cp1) || !IsFinite(cp2) || !IsFinite(p)) return;
        if (!_hasCurrentPoint) MoveTo(cp1);
        _builder.CubicTo(cp1, cp2, p);
        _currentPoint = p;
        _hasAnyVerb = true;
        InvalidateCache();
    }

    public void ClosePath()
    {
        if (!_hasCurrentPoint) return;
        _builder.Close();
        _currentPoint = _subpathStart;
        InvalidateCache();
    }

    public void Rect(float x, float y, float w, float h)
    {
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(w) || !IsFinite(h)) return;
        MoveTo(x, y);
        LineTo(x + w, y);
        LineTo(x + w, y + h);
        LineTo(x, y + h);
        ClosePath();
    }

    public void RoundRect(float x, float y, float w, float h, float radius)
    {
        Span<float> r = stackalloc float[1];
        r[0] = radius;
        RoundRect(x, y, w, h, r);
    }

    public void RoundRect(float x, float y, float w, float h, ReadOnlySpan<float> radii)
    {
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(w) || !IsFinite(h)) return;
        if (w < 0) { x += w; w = -w; }
        if (h < 0) { y += h; h = -h; }

        float tl, tr, br, bl;
        switch (radii.Length)
        {
            case 0:
                tl = tr = br = bl = 0f;
                break;
            case 1:
                tl = tr = br = bl = Math.Max(0f, radii[0]);
                break;
            case 2:
                tl = br = Math.Max(0f, radii[0]);
                tr = bl = Math.Max(0f, radii[1]);
                break;
            case 3:
                tl = Math.Max(0f, radii[0]);
                tr = bl = Math.Max(0f, radii[1]);
                br = Math.Max(0f, radii[2]);
                break;
            default:
                tl = Math.Max(0f, radii[0]);
                tr = Math.Max(0f, radii[1]);
                br = Math.Max(0f, radii[2]);
                bl = Math.Max(0f, radii[3]);
                break;
        }

        var rr = new RoundRect(
            new Rect(x, y, w, h),
            new Size(tl, tl),
            new Size(tr, tr),
            new Size(br, br),
            new Size(bl, bl));
        _builder.AddRoundRect(rr);
        _currentPoint = _subpathStart = new Point(x + tl, y);
        _hasCurrentPoint = true;
        _hasAnyVerb = true;
        InvalidateCache();
    }

    public void Arc(float x, float y, float radius, float startAngle, float endAngle, bool counterclockwise = false)
    {
        if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius), "Arc radius cannot be negative.");
        Ellipse(x, y, radius, radius, 0f, startAngle, endAngle, counterclockwise);
    }

    public void ArcTo(float x1, float y1, float x2, float y2, float radius)
    {
        if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius), "ArcTo radius cannot be negative.");
        if (!IsFinite(x1) || !IsFinite(y1) || !IsFinite(x2) || !IsFinite(y2) || !IsFinite(radius)) return;
        if (!_hasCurrentPoint)
        {
            MoveTo(x1, y1);
            return;
        }

        Point p0 = _currentPoint;
        Point p1 = new(x1, y1);
        Point p2 = new(x2, y2);

        float ax = p0.X - p1.X, ay = p0.Y - p1.Y;
        float bx = p2.X - p1.X, by = p2.Y - p1.Y;
        float lenA = MathF.Sqrt(ax * ax + ay * ay);
        float lenB = MathF.Sqrt(bx * bx + by * by);
        if (radius <= 1e-6f || lenA <= 1e-6f || lenB <= 1e-6f)
        {
            LineTo(p1);
            return;
        }

        ax /= lenA; ay /= lenA;
        bx /= lenB; by /= lenB;
        float cross = ax * by - ay * bx;
        if (MathF.Abs(cross) <= 1e-6f)
        {
            LineTo(p1);
            return;
        }

        float dot = Math.Clamp(ax * bx + ay * by, -1f, 1f);
        float halfAngle = MathF.Acos(dot) * 0.5f;
        float tangentDist = radius / MathF.Tan(halfAngle);

        Point t1 = new(p1.X + ax * tangentDist, p1.Y + ay * tangentDist);
        Point t2 = new(p1.X + bx * tangentDist, p1.Y + by * tangentDist);

        float bisX = ax + bx, bisY = ay + by;
        float bisLen = MathF.Sqrt(bisX * bisX + bisY * bisY);
        float centerDist = radius / MathF.Sin(halfAngle);
        Point center = new(p1.X + bisX / bisLen * centerDist, p1.Y + bisY / bisLen * centerDist);

        float startAngle = MathF.Atan2(t1.Y - center.Y, t1.X - center.X);
        float endAngle = MathF.Atan2(t2.Y - center.Y, t2.X - center.X);
        bool ccw = cross > 0;

        LineTo(t1);
        Ellipse(center.X, center.Y, radius, radius, 0f, startAngle, endAngle, ccw);
    }

    public void Ellipse(
        float x,
        float y,
        float radiusX,
        float radiusY,
        float rotation,
        float startAngle,
        float endAngle,
        bool counterclockwise = false)
    {
        if (radiusX < 0 || radiusY < 0)
            throw new ArgumentOutOfRangeException(nameof(radiusX), "Ellipse radii cannot be negative.");
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(radiusX) || !IsFinite(radiusY)
            || !IsFinite(rotation) || !IsFinite(startAngle) || !IsFinite(endAngle))
            return;

        float sweep = ComputeSweepAngle(startAngle, endAngle, counterclockwise);
        int segments = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(sweep) / (MathF.PI * 0.5f) - 1e-4f));
        float step = sweep / segments;

        bool rotated = rotation != 0f;
        float cosR = rotated ? MathF.Cos(rotation) : 1f;
        float sinR = rotated ? MathF.Sin(rotation) : 0f;

        Point Eval(float angle)
        {
            float lx = radiusX * MathF.Cos(angle);
            float ly = radiusY * MathF.Sin(angle);
            return rotated
                ? new Point(x + lx * cosR - ly * sinR, y + lx * sinR + ly * cosR)
                : new Point(x + lx, y + ly);
        }

        Point EvalDeriv(float angle)
        {
            float dx = -radiusX * MathF.Sin(angle);
            float dy = radiusY * MathF.Cos(angle);
            return rotated
                ? new Point(dx * cosR - dy * sinR, dx * sinR + dy * cosR)
                : new Point(dx, dy);
        }

        var startPt = Eval(startAngle);
        if (_hasCurrentPoint) LineTo(startPt);
        else MoveTo(startPt);

        float a0 = startAngle;
        var p0 = startPt;
        var d0 = EvalDeriv(a0);
        for (int i = 0; i < segments; i++)
        {
            float a1 = a0 + step;
            float alpha = 4f / 3f * MathF.Tan((a1 - a0) * 0.25f);
            var p1 = Eval(a1);
            var d1 = EvalDeriv(a1);
            var c1 = new Point(p0.X + alpha * d0.X, p0.Y + alpha * d0.Y);
            var c2 = new Point(p1.X - alpha * d1.X, p1.Y - alpha * d1.Y);
            _builder.CubicTo(c1, c2, p1);
            _currentPoint = p1;
            p0 = p1;
            d0 = d1;
            a0 = a1;
        }
        _hasAnyVerb = true;
        InvalidateCache();
    }

    public void AddPath(Canvas2DPath other, Matrix3x2? transform = null)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        if (other.IsEmpty) return;
        var vp = other.ToVectorPath(CanvasFillRule.NonZero);
        if (vp.IsEmpty) return;

        var m = transform ?? Matrix3x2.Identity;
        bool hasTransform = !m.IsIdentity;
        var pts = vp.Points;
        int pi = 0;
        foreach (var v in vp.Verbs)
        {
            switch (v)
            {
                case PathVerb.Move:
                    MoveTo(TransformPoint(pts[pi++], m, hasTransform));
                    break;
                case PathVerb.Line:
                    LineTo(TransformPoint(pts[pi++], m, hasTransform));
                    break;
                case PathVerb.Quad:
                    QuadraticCurveTo(
                        TransformPoint(pts[pi++], m, hasTransform),
                        TransformPoint(pts[pi++], m, hasTransform));
                    break;
                case PathVerb.Cubic:
                    BezierCurveTo(
                        TransformPoint(pts[pi++], m, hasTransform),
                        TransformPoint(pts[pi++], m, hasTransform),
                        TransformPoint(pts[pi++], m, hasTransform));
                    break;
                case PathVerb.Close:
                    ClosePath();
                    break;
            }
        }
    }

    /// <summary>Converts this path into an immutable <see cref="VectorPath"/> with the specified fill rule.</summary>
    public VectorPath ToVectorPath(CanvasFillRule fillRule = CanvasFillRule.NonZero)
    {
        if (!_hasAnyVerb) return s_emptyPath;
        if (fillRule == CanvasFillRule.EvenOdd)
        {
            if (_cachedEvenOdd is not null) return _cachedEvenOdd;
            _builder.FillRule = FillRule.EvenOdd;
            return _cachedEvenOdd = _builder.ToPath();
        }
        if (_cachedNonZero is not null) return _cachedNonZero;
        _builder.FillRule = FillRule.NonZero;
        return _cachedNonZero = _builder.ToPath();
    }

    /// <summary>
    /// Pure-C# hit-test matching HTML5 <c>isPointInPath</c> (supports NonZero winding and EvenOdd parity).
    /// Cached flattened segments keep repeated queries zero-allocation.
    /// </summary>
    public bool ContainsPoint(Point point, CanvasFillRule fillRule = CanvasFillRule.NonZero)
    {
        if (!_hasAnyVerb) return false;
        var vp = ToVectorPath(fillRule);
        if (vp.IsEmpty || !vp.Bounds.Contains(point)) return false;

        EnsureFlattened(vp, closeImplicitly: true);
        var pts = _flatPoints!;
        var ranges = _flatRanges!;
        int winding = 0;

        for (int r = 0; r < _flatRangeCount; r += 2)
        {
            int start = ranges[r];
            int end = start + ranges[r + 1];
            for (int i = start; i + 1 < end; i++)
            {
                var p0 = pts[i];
                var p1 = pts[i + 1];
                if (p0.Y <= point.Y)
                {
                    if (p1.Y > point.Y && Cross(p0, p1, point) > 0f)
                        winding++;
                }
                else
                {
                    if (p1.Y <= point.Y && Cross(p0, p1, point) < 0f)
                        winding--;
                }
            }
        }

        return fillRule == CanvasFillRule.EvenOdd ? (winding & 1) != 0 : winding != 0;
    }

    /// <summary>
    /// Pure-C# stroke hit-test matching HTML5 <c>isPointInStroke</c> using distance to cached flattened curve segments.
    /// </summary>
    public bool IsPointOnStroke(Point point, float lineWidth)
    {
        if (!_hasAnyVerb || lineWidth <= 0f) return false;
        var vp = ToVectorPath(CanvasFillRule.NonZero);
        if (vp.IsEmpty) return false;

        float half = lineWidth * 0.5f;
        if (!vp.Bounds.Inflate(half + 1f).Contains(point)) return false;

        EnsureFlattened(vp, closeImplicitly: false);
        var pts = _flatPoints!;
        var ranges = _flatRanges!;
        float halfSq = half * half;

        for (int r = 0; r < _flatRangeCount; r += 2)
        {
            int start = ranges[r];
            int end = start + ranges[r + 1];
            for (int i = start; i + 1 < end; i++)
            {
                if (DistanceToSegmentSq(point, pts[i], pts[i + 1]) <= halfSq)
                    return true;
            }
        }
        return false;
    }

    void EnsureFlattened(VectorPath vp, bool closeImplicitly)
    {
        if (_hasFlattened && _flatClosedMode == closeImplicitly)
            return;

        var ptsBuf = new List<Point>(64);
        var rangesBuf = new List<int>(8);
        var srcPts = vp.Points;
        int pi = 0;
        Point cur = default;
        Point start = default;
        int subStart = 0;
        bool hasSubpath = false;

        void Flush(bool forceClose)
        {
            if (!hasSubpath) return;
            int count = ptsBuf.Count - subStart;
            if (count >= 2)
            {
                if ((forceClose || closeImplicitly) && ptsBuf[ptsBuf.Count - 1] != start)
                {
                    ptsBuf.Add(start);
                    count++;
                }
                rangesBuf.Add(subStart);
                rangesBuf.Add(count);
            }
            else
            {
                ptsBuf.RemoveRange(subStart, count);
            }
            hasSubpath = false;
        }

        foreach (var v in vp.Verbs)
        {
            switch (v)
            {
                case PathVerb.Move:
                    Flush(false);
                    subStart = ptsBuf.Count;
                    cur = start = srcPts[pi++];
                    ptsBuf.Add(cur);
                    hasSubpath = true;
                    break;
                case PathVerb.Line:
                    cur = srcPts[pi++];
                    ptsBuf.Add(cur);
                    break;
                case PathVerb.Quad:
                {
                    var c = srcPts[pi++];
                    var p = srcPts[pi++];
                    FlattenQuad(cur, c, p, ptsBuf, depth: 0);
                    cur = p;
                    break;
                }
                case PathVerb.Cubic:
                {
                    var c1 = srcPts[pi++];
                    var c2 = srcPts[pi++];
                    var p = srcPts[pi++];
                    FlattenCubic(cur, c1, c2, p, ptsBuf, depth: 0);
                    cur = p;
                    break;
                }
                case PathVerb.Close:
                    Flush(true);
                    cur = start;
                    break;
            }
        }
        Flush(false);

        _flatPoints = ptsBuf.ToArray();
        _flatRanges = rangesBuf.ToArray();
        _flatRangeCount = _flatRanges.Length;
        _flatClosedMode = closeImplicitly;
        _hasFlattened = true;
    }

    internal static float ComputeSweepAngle(float startAngle, float endAngle, bool counterclockwise)
    {
        const float TwoPi = MathF.PI * 2f;
        float delta = endAngle - startAngle;
        if (!counterclockwise)
        {
            if (delta >= TwoPi) return TwoPi;
            while (delta < 0f) delta += TwoPi;
            return delta;
        }
        else
        {
            if (-delta >= TwoPi) return -TwoPi;
            while (delta > 0f) delta -= TwoPi;
            return delta;
        }
    }

    static void FlattenQuad(Point p0, Point p1, Point p2, List<Point> output, int depth)
    {
        if (depth >= 6 || DistanceToSegmentSq(p1, p0, p2) <= 0.25f)
        {
            output.Add(p2);
            return;
        }
        var p01 = Mid(p0, p1);
        var p12 = Mid(p1, p2);
        var p012 = Mid(p01, p12);
        FlattenQuad(p0, p01, p012, output, depth + 1);
        FlattenQuad(p012, p12, p2, output, depth + 1);
    }

    static void FlattenCubic(Point p0, Point p1, Point p2, Point p3, List<Point> output, int depth)
    {
        if (depth >= 6 || (DistanceToSegmentSq(p1, p0, p3) <= 0.25f && DistanceToSegmentSq(p2, p0, p3) <= 0.25f))
        {
            output.Add(p3);
            return;
        }
        var p01 = Mid(p0, p1);
        var p12 = Mid(p1, p2);
        var p23 = Mid(p2, p3);
        var p012 = Mid(p01, p12);
        var p123 = Mid(p12, p23);
        var p0123 = Mid(p012, p123);
        FlattenCubic(p0, p01, p012, p0123, output, depth + 1);
        FlattenCubic(p0123, p123, p23, p3, output, depth + 1);
    }

    static Point Mid(Point a, Point b) => new((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f);

    static float Cross(Point a, Point b, Point p) =>
        (b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y);

    static float DistanceToSegmentSq(Point p, Point a, Point b)
    {
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        float lenSq = dx * dx + dy * dy;
        if (lenSq <= 1e-10f)
        {
            float ex = p.X - a.X;
            float ey = p.Y - a.Y;
            return ex * ex + ey * ey;
        }
        float t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0f, 1f);
        float px = a.X + t * dx;
        float py = a.Y + t * dy;
        float rx = p.X - px;
        float ry = p.Y - py;
        return rx * rx + ry * ry;
    }

    static Point TransformPoint(Point p, in Matrix3x2 m, bool apply)
    {
        if (!apply) return p;
        var v = Vector2.Transform(new Vector2(p.X, p.Y), m);
        return new Point(v.X, v.Y);
    }

    static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    static bool IsFinite(Point p) => IsFinite(p.X) && IsFinite(p.Y);

    void InvalidateCache()
    {
        _cachedNonZero = null;
        _cachedEvenOdd = null;
        _hasFlattened = false;
    }
}
