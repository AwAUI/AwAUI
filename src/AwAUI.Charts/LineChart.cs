using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>
/// Pure-C# self-drawn line/area chart supporting multiple <see cref="ChartSeries"/>,
/// linear or smooth cubic polylines, optional area fill, data point markers, gridlines, and axis labels.
/// </summary>
public sealed partial class LineChart : ChartBase
{
    public IReadOnlyList<ChartSeries> Series { get; set; } = Array.Empty<ChartSeries>();
    public IReadOnlyList<string>? XLabels { get; set; }
    public bool Smooth { get; set; }
    public bool ShowGridLines { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public int YTickCount { get; set; } = 5;
    public double? YMin { get; set; }
    public double? YMax { get; set; }
    public float HitTestRadius { get; set; } = 12f;

    public (double XMin, double XMax, ChartScale.AxisRange YRange) ComputeRanges()
    {
        double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity;
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        bool hasAny = false;

        foreach (var s in Series)
        {
            if (s is null || !s.IsVisible) continue;
            foreach (var p in s.Points)
            {
                if (double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y))
                    continue;
                hasAny = true;
                if (p.X < xMin) xMin = p.X;
                if (p.X > xMax) xMax = p.X;
                if (p.Y < yMin) yMin = p.Y;
                if (p.Y > yMax) yMax = p.Y;
            }
        }

        if (!hasAny)
        {
            xMin = 0;
            xMax = 1;
            yMin = 0;
            yMax = 1;
        }
        else if (Math.Abs(xMax - xMin) < 1e-12)
        {
            xMin -= 0.5;
            xMax += 0.5;
        }

        if (YMin.HasValue) yMin = YMin.Value;
        if (YMax.HasValue) yMax = YMax.Value;

        var yRange = ChartScale.ComputeNiceRange(yMin, yMax, YTickCount);
        return (xMin, xMax, yRange);
    }

    public IReadOnlyList<Point> MapSeriesPoints(ChartSeries series, Rect plotArea, double xMin, double xMax, double yMin, double yMax)
    {
        if (series is null || series.Points.Count == 0) return Array.Empty<Point>();
        var pts = new List<Point>(series.Points.Count);
        foreach (var p in series.Points)
        {
            float px = ChartScale.MapX(p.X, xMin, xMax, plotArea);
            float py = ChartScale.MapY(p.Y, yMin, yMax, plotArea);
            pts.Add(new Point(px, py));
        }
        return pts;
    }

    protected override void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        var (xMin, xMax, yRange) = ComputeRanges();

        if (ShowGridLines)
        {
            var gridStroke = new Stroke(1f);
            foreach (double tick in yRange.Ticks)
            {
                float y = ChartScale.MapY(tick, yRange.Min, yRange.Max, plotArea);
                dc.DrawLine(new Point(plotArea.Left, y), new Point(plotArea.Right, y), GridColor, gridStroke);
            }
        }

        if (ShowAxes)
        {
            var axisStroke = new Stroke(1f);
            dc.DrawLine(new Point(plotArea.Left, plotArea.Top), new Point(plotArea.Left, plotArea.Bottom), AxisColor, axisStroke);
            dc.DrawLine(new Point(plotArea.Left, plotArea.Bottom), new Point(plotArea.Right, plotArea.Bottom), AxisColor, axisStroke);
        }

        for (int si = 0; si < Series.Count; si++)
        {
            var series = Series[si];
            if (series is null || !series.IsVisible || series.Points.Count == 0) continue;

            var color = series.Color ?? ResolveColor(si);
            var pts = MapSeriesPoints(series, plotArea, xMin, xMax, yRange.Min, yRange.Max);

            if (series.ShowArea && pts.Count >= 2)
            {
                var areaPath = BuildLinePath(pts, Smooth, closeToBottom: plotArea.Bottom);
                dc.FillPath(areaPath, color.WithAlpha(Math.Max(0f, Math.Min(1f, series.AreaOpacity))));
            }

            if (pts.Count >= 2)
            {
                var linePath = BuildLinePath(pts, Smooth, closeToBottom: null);
                dc.StrokePath(linePath, color, new Stroke(series.StrokeWidth, StrokeCap.Round, StrokeJoin.Round));
            }

            if (series.ShowMarkers)
            {
                for (int pi = 0; pi < pts.Count; pi++)
                {
                    bool isHovered = hovered is not null && hovered.SeriesIndex == si && hovered.PointIndex == pi;
                    float radius = isHovered ? series.MarkerRadius * 1.5f : series.MarkerRadius;
                    dc.FillCircle(pts[pi], radius, color);
                }
            }
        }
    }

    public override ChartHitTestResult? HitTest(Point point, Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return null;

        var (xMin, xMax, yRange) = ComputeRanges();
        double maxDistSq = HitTestRadius * HitTestRadius;
        double bestDistSq = maxDistSq;
        ChartHitTestResult? best = null;

        for (int si = 0; si < Series.Count; si++)
        {
            var series = Series[si];
            if (series is null || !series.IsVisible) continue;
            var pts = MapSeriesPoints(series, plotArea, xMin, xMax, yRange.Min, yRange.Max);
            for (int pi = 0; pi < pts.Count; pi++)
            {
                double dx = pts[pi].X - point.X;
                double dy = pts[pi].Y - point.Y;
                double d2 = dx * dx + dy * dy;
                if (d2 <= bestDistSq)
                {
                    bestDistSq = d2;
                    var raw = series.Points[pi];
                    string label = raw.Label
                        ?? (XLabels is not null && pi < XLabels.Count ? XLabels[pi] : raw.X.ToString("0.##", CultureInfo.InvariantCulture));
                    var color = series.Color ?? ResolveColor(si);
                    best = new ChartHitTestResult(si, pi, series.Name, label, raw.Y, pts[pi], color, raw.X);
                }
            }
        }

        return best;
    }

    protected override IReadOnlyList<(string Name, Color Color)> GetLegendItems()
    {
        var list = new List<(string, Color)>();
        for (int i = 0; i < Series.Count; i++)
        {
            var s = Series[i];
            if (s is null || !s.IsVisible) continue;
            list.Add((string.IsNullOrEmpty(s.Name) ? $"Series {i + 1}" : s.Name, s.Color ?? ResolveColor(i)));
        }
        return list;
    }

    protected override void PopulatePlotCanvas(NodeList children, Rect bounds, ChartHitTestResult? hovered)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return;

        var (xMin, xMax, yRange) = ComputeRanges();

        if (ShowGridLines)
        {
            foreach (double tick in yRange.Ticks)
            {
                float y = ChartScale.MapY(tick, yRange.Min, yRange.Max, plotArea);
                var gridLine = new Div
                {
                    Style = $"width:{Fmt(plotArea.Width)}px;height:1px;background-color:{ToCssHex(GridColor)};",
                };
                children.Add(Canvas.SetPosition(gridLine, left: plotArea.Left, top: y));

                var tickLabel = new Div
                {
                    Style = "font-size:10px;color:#64748b;text-align:right;width:36px;",
                    Children = { new UIText(tick.ToString("0.##", CultureInfo.InvariantCulture)) },
                };
                tickLabel.Attributes["part"] = "y-tick";
                children.Add(Canvas.SetPosition(tickLabel, left: Math.Max(0f, plotArea.Left - 40f), top: y - 6f));
            }
        }

        if (ShowAxes)
        {
            var yAxis = new Div { Style = $"width:1px;height:{Fmt(plotArea.Height)}px;background-color:{ToCssHex(AxisColor)};" };
            var xAxis = new Div { Style = $"width:{Fmt(plotArea.Width)}px;height:1px;background-color:{ToCssHex(AxisColor)};" };
            children.Add(Canvas.SetPosition(yAxis, left: plotArea.Left, top: plotArea.Top));
            children.Add(Canvas.SetPosition(xAxis, left: plotArea.Left, top: plotArea.Bottom));
        }

        if (XLabels is { Count: > 0 })
        {
            for (int i = 0; i < XLabels.Count; i++)
            {
                float x = XLabels.Count == 1
                    ? plotArea.Left + plotArea.Width * 0.5f
                    : plotArea.Left + (float)i / (XLabels.Count - 1) * plotArea.Width;
                var xLabel = new Div
                {
                    Style = "font-size:10px;color:#64748b;",
                    Children = { new UIText(XLabels[i]) },
                };
                xLabel.Attributes["part"] = "x-tick";
                children.Add(Canvas.SetPosition(xLabel, left: Math.Max(0f, x - 12f), top: plotArea.Bottom + 6f));
            }
        }

        for (int si = 0; si < Series.Count; si++)
        {
            var series = Series[si];
            if (series is null || !series.IsVisible || !series.ShowMarkers) continue;
            var color = series.Color ?? ResolveColor(si);
            string hex = ToCssHex(color);
            var pts = MapSeriesPoints(series, plotArea, xMin, xMax, yRange.Min, yRange.Max);
            for (int pi = 0; pi < pts.Count; pi++)
            {
                bool isHovered = hovered is not null && hovered.SeriesIndex == si && hovered.PointIndex == pi;
                float r = isHovered ? series.MarkerRadius * 1.5f : series.MarkerRadius;
                var marker = new Div
                {
                    Style = $"width:{Fmt(r * 2f)}px;height:{Fmt(r * 2f)}px;border-radius:9999px;background-color:{hex};",
                };
                marker.Attributes["part"] = "marker";
                children.Add(Canvas.SetPosition(marker, left: pts[pi].X - r, top: pts[pi].Y - r));
            }
        }
    }

    static VectorPath BuildLinePath(IReadOnlyList<Point> pts, bool smooth, float? closeToBottom)
    {
        var pb = new PathBuilder();
        pb.MoveTo(pts[0]);

        if (!smooth || pts.Count < 3)
        {
            for (int i = 1; i < pts.Count; i++)
                pb.LineTo(pts[i]);
        }
        else
        {
            for (int i = 0; i < pts.Count - 1; i++)
            {
                Point p0 = i > 0 ? pts[i - 1] : pts[i];
                Point p1 = pts[i];
                Point p2 = pts[i + 1];
                Point p3 = i + 2 < pts.Count ? pts[i + 2] : pts[i + 1];

                var c1 = new Point(p1.X + (p2.X - p0.X) / 6f, p1.Y + (p2.Y - p0.Y) / 6f);
                var c2 = new Point(p2.X - (p3.X - p1.X) / 6f, p2.Y - (p3.Y - p1.Y) / 6f);
                pb.CubicTo(c1, c2, p2);
            }
        }

        if (closeToBottom is float bottom)
        {
            pb.LineTo(pts[pts.Count - 1].X, bottom);
            pb.LineTo(pts[0].X, bottom);
            pb.Close();
        }

        return pb.ToPath();
    }
}
