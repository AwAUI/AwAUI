using System;
using System.Numerics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics;

public sealed partial class DrawingContext
{
    /// <summary>Draw an open Catmull-Rom spline. Two knots produce a straight line.</summary>
    public void DrawSmoothCurve(scoped ReadOnlySpan<Point> points, Paint paint, Stroke stroke) =>
        RecordCurve(points, true, 0, default, paint, stroke);

    /// <summary>Fill to a horizontal baseline, then stroke just the open spline. Knots are stored once.</summary>
    public void DrawSmoothCurve(scoped ReadOnlySpan<Point> points, Paint paint, Stroke stroke, float baseline, Paint areaPaint) =>
        RecordCurve(points, true, baseline, areaPaint, paint, stroke);

    /// <summary>Fill the nonzero area from an open polyline or interpolating spline to a horizontal baseline.</summary>
    public void FillArea(scoped ReadOnlySpan<Point> points, float baseline, Paint paint, bool smooth = false) =>
        RecordCurve(points, smooth, baseline, paint, default, null);

    void RecordCurve(scoped ReadOnlySpan<Point> points, bool smooth, float baseline, Paint fill, Paint line, Stroke? stroke)
    {
        bool hasFill = !IsInvisible(fill) && float.IsFinite(baseline);
        bool hasLine = stroke is not null && IsDrawable(stroke) && !IsInvisible(line);
        if (points.Length < 2 || !(hasFill || hasLine)) return;
        smooth &= points.Length > 2;
        if (!smooth && !hasFill)
        {
            DrawPolyline(points, line, stroke!);
            return;
        }

        // Include cubic handles as well as knots: extrema can overshoot the sampled range.
        var lo = new Vector2(float.PositiveInfinity);
        var hi = new Vector2(float.NegativeInfinity);
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) return;
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
            if (!smooth || i == 0) continue;
            var (c1, c2) = PathBuilder.SmoothControls(points, i - 1);
            lo = Vector2.Min(lo, Vector2.Min(c1, c2));
            hi = Vector2.Max(hi, Vector2.Max(c1, c2));
        }
        var bounds = Rect.FromLTRB(lo.X, lo.Y, hi.X, hi.Y);
        if (!bounds.IsFinite) return;
        if (points.Length > MaxItems<DrawCurveCmd, Point>())
        {
            // Splitting would change end tangents, joins, dash phase and translucent overlaps.
            var builder = new PathBuilder();
            if (smooth) builder.AddSmoothCurve(points);
            else builder.AddPolyline(points);
            var open = hasLine ? builder.ToPathShared() : null;
            if (hasFill)
            {
                builder.LineTo(points[^1].X, baseline).LineTo(points[0].X, baseline).Close();
                FillPath(builder.ToPathShared(), fill);
            }
            if (open is not null) StrokePath(open, line, stroke!);
            return;
        }
        DrawCurveCmd cmd = new() { Bounds = bounds, StrokeRef = -1, Parts = smooth ? CurveFlags.Smooth : CurveFlags.None };
        if (hasFill)
        {
            var area = Rect.FromLTRB(lo.X, MathF.Min(lo.Y, baseline), hi.X, MathF.Max(hi.Y, baseline));
            if (!area.IsFinite) return;
            Include(area);
            cmd.Baseline = baseline;
            cmd.Fill = Encode(fill);
            cmd.Parts |= CurveFlags.Fill;
            if (fill.AntiAlias) cmd.Parts |= CurveFlags.FillAntiAlias;
        }
        if (hasLine)
        {
            Include(bounds.Inflate(stroke!.Outset));
            cmd.Line = Encode(line);
            cmd.StrokeRef = AddResource(stroke);
            cmd.Parts |= CurveFlags.Stroke;
            if (line.AntiAlias) cmd.Parts |= CurveFlags.StrokeAntiAlias;
        }
        WriteBatch(DrawOp.DrawCurve, Flags(hasLine ? line : fill), cmd, points);
    }
}
