using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>A single slice in a <see cref="PieChart"/>.</summary>
public sealed class PieSlice
{
    public PieSlice() { }

    public PieSlice(string label, double value, Color? color = null)
    {
        Label = label ?? string.Empty;
        Value = value;
        Color = color;
    }

    public string Label { get; set; } = string.Empty;
    public double Value { get; set; }
    public Color? Color { get; set; }
}

/// <summary>
/// Pure-C# self-drawn pie and donut chart supporting <see cref="InnerRadiusRatio"/>,
/// slice labels, and hover highlight/hit-testing.
/// </summary>
public sealed partial class PieChart : ChartBase
{
    public IReadOnlyList<PieSlice> Slices { get; set; } = Array.Empty<PieSlice>();

    /// <summary>Ratio of inner cutout radius to outer radius (0 = pie, 0.55 = donut).</summary>
    public float InnerRadiusRatio { get; set; }

    /// <summary>Starting angle in degrees (-90 = 12 o'clock).</summary>
    public float StartAngleDegrees { get; set; } = -90f;

    /// <summary>Whether to render slice percentage/name labels.</summary>
    public bool ShowSliceLabels { get; set; } = true;

    /// <summary>Outward radial offset in logical pixels applied to the hovered slice.</summary>
    public float HoverOffset { get; set; } = 6f;

    public readonly struct SliceGeometry
    {
        public SliceGeometry(
            int index,
            PieSlice slice,
            double fraction,
            float startRadians,
            float sweepRadians,
            Point center,
            float outerRadius,
            float innerRadius,
            Color color)
        {
            Index = index;
            Slice = slice;
            Fraction = fraction;
            StartRadians = startRadians;
            SweepRadians = sweepRadians;
            Center = center;
            OuterRadius = outerRadius;
            InnerRadius = innerRadius;
            Color = color;
        }

        public int Index { get; }
        public PieSlice Slice { get; }
        public double Fraction { get; }
        public float StartRadians { get; }
        public float SweepRadians { get; }
        public Point Center { get; }
        public float OuterRadius { get; }
        public float InnerRadius { get; }
        public Color Color { get; }
    }

    public IReadOnlyList<SliceGeometry> ComputeSlices(Rect plotArea)
    {
        var result = new List<SliceGeometry>();
        if (Slices.Count == 0 || plotArea.Width <= 0 || plotArea.Height <= 0)
            return result;

        double total = 0;
        foreach (var s in Slices)
        {
            if (s is not null && s.Value > 0 && !double.IsNaN(s.Value) && !double.IsInfinity(s.Value))
                total += s.Value;
        }
        if (total <= 0) return result;

        var center = new Point(plotArea.X + plotArea.Width * 0.5f, plotArea.Y + plotArea.Height * 0.5f);
        float outerRadius = Math.Max(4f, Math.Min(plotArea.Width, plotArea.Height) * 0.5f - Math.Max(0f, HoverOffset));
        float clampedInner = Math.Max(0f, Math.Min(0.95f, InnerRadiusRatio));
        float innerRadius = outerRadius * clampedInner;

        float angle = StartAngleDegrees * (float)(Math.PI / 180.0);
        for (int i = 0; i < Slices.Count; i++)
        {
            var s = Slices[i];
            if (s is null || s.Value <= 0 || double.IsNaN(s.Value) || double.IsInfinity(s.Value))
                continue;
            double fraction = s.Value / total;
            float sweep = (float)(fraction * 2.0 * Math.PI);
            var color = s.Color ?? ResolveColor(i);
            result.Add(new SliceGeometry(i, s, fraction, angle, sweep, center, outerRadius, innerRadius, color));
            angle += sweep;
        }

        return result;
    }

    protected override void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        var geometries = ComputeSlices(plotArea);
        foreach (var g in geometries)
        {
            if (hovered is not null && hovered.PointIndex == g.Index) continue;
            dc.FillPath(BuildSlicePath(g.Center, g.OuterRadius, g.InnerRadius, g.StartRadians, g.SweepRadians), g.Color);
        }
        // Last, so neighboring slices do not cover its outline.
        DrawHoveredSlice(dc, geometries, hovered);
    }

    /// <summary>
    /// An offset slice leaves its original position, which an overlay cannot erase from the cached data layer,
    /// so the plot is redrawn on hover unless the highlight stays in place.
    /// </summary>
    protected override bool SupportsSplitOverlay => !(HoverOffset > 0);

    protected override int ComputeDataSignature()
    {
        var hc = new HashCode();
        hc.Add(base.ComputeDataSignature());
        hc.Add(InnerRadiusRatio);
        hc.Add(StartAngleDegrees);
        hc.Add(HoverOffset);
        hc.Add(Slices.Count);
        for (int i = 0; i < Slices.Count; i++)
        {
            var s = Slices[i];
            if (s is null) continue;
            hc.Add(s.Value);
            hc.Add(s.Color);
        }
        return hc.ToHashCode();
    }

    protected override void RenderOverlay(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        if (hovered is not null) DrawHoveredSlice(dc, ComputeSlices(plotArea), hovered);
    }

    void DrawHoveredSlice(DrawingContext dc, IReadOnlyList<SliceGeometry> geometries, ChartHitTestResult? hovered)
    {
        if (hovered is null) return;
        for (int i = 0; i < geometries.Count; i++)
        {
            var g = geometries[i];
            if (g.Index != hovered.PointIndex) continue;
            Point c = g.Center;
            if (HoverOffset > 0)
            {
                float mid = g.StartRadians + g.SweepRadians * 0.5f;
                c = new Point(c.X + (float)Math.Cos(mid) * HoverOffset, c.Y + (float)Math.Sin(mid) * HoverOffset);
            }
            var path = BuildSlicePath(c, g.OuterRadius, g.InnerRadius, g.StartRadians, g.SweepRadians);
            dc.FillPath(path, g.Color);
            dc.StrokePath(path, Color.White.WithAlpha(0.85f), new Stroke(2f));
            break;
        }
    }

    public override ChartHitTestResult? HitTest(Point point, Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        var geometries = ComputeSlices(plotArea);
        if (geometries.Count == 0) return null;

        var c = geometries[0].Center;
        float dx = point.X - c.X;
        float dy = point.Y - c.Y;
        float dist = (float)Math.Sqrt(dx * dx + dy * dy);

        if (dist < geometries[0].InnerRadius || dist > geometries[0].OuterRadius)
            return null;

        double twoPi = 2.0 * Math.PI;
        double startBase = StartAngleDegrees * (Math.PI / 180.0);
        double angle = Math.Atan2(dy, dx);
        double rel = ((angle - startBase) % twoPi + twoPi) % twoPi;

        double acc = 0;
        foreach (var g in geometries)
        {
            double next = acc + g.SweepRadians;
            if (rel >= acc && rel <= next + 1e-6)
            {
                float mid = g.StartRadians + g.SweepRadians * 0.5f;
                float rMid = (g.InnerRadius + g.OuterRadius) * 0.5f;
                var anchor = new Point(c.X + (float)Math.Cos(mid) * rMid, c.Y + (float)Math.Sin(mid) * rMid);
                return new ChartHitTestResult(0, g.Index, Title ?? string.Empty, g.Slice.Label, g.Slice.Value, anchor, g.Color);
            }
            acc = next;
        }

        return null;
    }

    protected override IReadOnlyList<ChartHitTestResult> GetDataPoints(Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        var geometries = ComputeSlices(plotArea);
        var result = new List<ChartHitTestResult>(geometries.Count);
        foreach (var g in geometries)
        {
            float mid = g.StartRadians + g.SweepRadians * 0.5f;
            float rMid = (g.InnerRadius + g.OuterRadius) * 0.5f;
            var anchor = new Point(g.Center.X + (float)Math.Cos(mid) * rMid, g.Center.Y + (float)Math.Sin(mid) * rMid);
            result.Add(new ChartHitTestResult(0, g.Index, Title ?? string.Empty, g.Slice.Label, g.Slice.Value, anchor, g.Color));
        }
        return result;
    }

    protected override IReadOnlyList<(string Name, Color Color)> GetLegendItems()
    {
        var list = new List<(string, Color)>();
        for (int i = 0; i < Slices.Count; i++)
        {
            var s = Slices[i];
            if (s is null || s.Value <= 0) continue;
            list.Add((string.IsNullOrEmpty(s.Label) ? $"Slice {i + 1}" : s.Label, s.Color ?? ResolveColor(i)));
        }
        return list;
    }

    protected override void PopulatePlotCanvas(NodeList children, Rect bounds, ChartHitTestResult? hovered)
    {
        var plotArea = ComputePlotArea(bounds);
        var geometries = ComputeSlices(plotArea);
        if (geometries.Count == 0) return;

        var first = geometries[0];
        // The outline would cut through a slice that has moved away from it.
        string visibility = hovered is not null && HoverOffset > 0 ? "visibility:hidden;" : "";
        var ring = new Div
        {
            Style = $"width:{Fmt(first.OuterRadius * 2f)}px;height:{Fmt(first.OuterRadius * 2f)}px;border-radius:9999px;border:1px solid {ToCssHex(AxisColor)};pointer-events:none;{visibility}",
        };
        ring.Attributes["part"] = "pie-ring";
        children.Add(Canvas.SetPosition(ring, left: first.Center.X - first.OuterRadius, top: first.Center.Y - first.OuterRadius));

        if (ShowSliceLabels)
        {
            foreach (var g in geometries)
            {
                float mid = g.StartRadians + g.SweepRadians * 0.5f;
                float rLabel = (g.InnerRadius + g.OuterRadius) * 0.55f;
                float lx = g.Center.X + (float)Math.Cos(mid) * rLabel - 18f;
                float ly = g.Center.Y + (float)Math.Sin(mid) * rLabel - 7f;
                string pct = (g.Fraction * 100.0).ToString("0.#", CultureInfo.InvariantCulture) + "%";
                var label = new Div
                {
                    Style = "font-size:10px;color:#1e293b;font-weight:600;",
                    Children = { new UIText($"{g.Slice.Label} {pct}".Trim()) },
                };
                label.Attributes["part"] = "slice-label";
                children.Add(Canvas.SetPosition(label, left: lx, top: ly));
            }
        }
    }

    static VectorPath BuildSlicePath(Point center, float outerRadius, float innerRadius, float startAngle, float sweepAngle)
    {
        var pb = new PathBuilder();
        float clampedSweep = Math.Min((float)(2.0 * Math.PI - 1e-4), Math.Max(1e-4f, sweepAngle));

        if (innerRadius <= 0.01f)
        {
            pb.MoveTo(center);
            var startPt = PointOnCircle(center, outerRadius, startAngle);
            pb.LineTo(startPt);
            AddArcSegments(pb, center, outerRadius, startAngle, clampedSweep);
            pb.Close();
        }
        else
        {
            var outerStart = PointOnCircle(center, outerRadius, startAngle);
            pb.MoveTo(outerStart);
            AddArcSegments(pb, center, outerRadius, startAngle, clampedSweep);
            var innerEnd = PointOnCircle(center, innerRadius, startAngle + clampedSweep);
            pb.LineTo(innerEnd);
            AddArcSegments(pb, center, innerRadius, startAngle + clampedSweep, -clampedSweep);
            pb.Close();
        }

        return pb.ToPath();
    }

    static void AddArcSegments(PathBuilder pb, Point center, float radius, float startAngle, float sweepAngle)
    {
        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweepAngle) / (Math.PI * 0.5)));
        float step = sweepAngle / segments;

        for (int i = 0; i < segments; i++)
        {
            float a1 = startAngle + i * step;
            float a2 = a1 + step;
            float alpha = (float)(4.0 / 3.0 * Math.Tan(step * 0.25));

            float cos1 = (float)Math.Cos(a1);
            float sin1 = (float)Math.Sin(a1);
            float cos2 = (float)Math.Cos(a2);
            float sin2 = (float)Math.Sin(a2);

            var c1 = new Point(center.X + radius * (cos1 - alpha * sin1), center.Y + radius * (sin1 + alpha * cos1));
            var c2 = new Point(center.X + radius * (cos2 + alpha * sin2), center.Y + radius * (sin2 - alpha * cos2));
            var p2 = new Point(center.X + radius * cos2, center.Y + radius * sin2);
            pb.CubicTo(c1, c2, p2);
        }
    }

    static Point PointOnCircle(Point center, float radius, float angle)
        => new(center.X + radius * (float)Math.Cos(angle), center.Y + radius * (float)Math.Sin(angle));
}
