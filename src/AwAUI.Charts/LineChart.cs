using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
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
    static readonly Stroke s_ringStroke = new(1.5f);

    readonly List<ChartPoint> _decimateScratch = new();
    readonly List<Point> _pointsScratch = new();
    readonly PathBuilder _pathBuilder = new();
    (double XMin, double XMax, ChartScale.AxisRange YRange) _cachedRanges;
    int _cachedRangesSignature;
    bool _hasCachedRanges;

    public IReadOnlyList<ChartSeries> Series { get; set; } = Array.Empty<ChartSeries>();
    public IReadOnlyList<string>? XLabels { get; set; }
    public bool Smooth { get; set; }
    public bool ShowGridLines { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public int YTickCount { get; set; } = 5;
    public double? YMin { get; set; }
    public double? YMax { get; set; }
    public float HitTestRadius { get; set; } = 12f;

    /// <summary>Maximum keyboard-focusable data point targets materialized in the UI tree (protects 100k+ series from DOM bloat).</summary>
    public int MaxKeyboardDataPoints { get; set; } = 256;

    /// <summary>
    /// Optional automatic Min-Max decimation budget per series (0 disables decimation).
    /// Set e.g. to 1000 for 100k+ point time series to keep frame recording sub-millisecond while preserving spikes.
    /// </summary>
    public int MaxRenderPoints { get; set; }

    /// <summary>Optional reactive viewport controller for zoom/pan windowing.</summary>
    public ChartViewportController? Viewport { get; set; }

    protected override bool SupportsSplitOverlay => true;

    protected override int ComputeDataSignature()
    {
        var hc = new HashCode();
        hc.Add(base.ComputeDataSignature());
        hc.Add(Smooth);
        hc.Add(ShowGridLines);
        hc.Add(ShowAxes);
        hc.Add(YTickCount);
        hc.Add(YMin);
        hc.Add(YMax);
        hc.Add(MaxRenderPoints);
        hc.Add(Viewport?.XRange.Value);
        hc.Add(Viewport?.YRange.Value);
        hc.Add(SyncGroup?.SharedXRange.Value);
        hc.Add(Series.Count);
        for (int i = 0; i < Series.Count; i++)
        {
            var s = Series[i];
            if (s is null) continue;
            hc.Add(s.IsVisible);
            hc.Add(s.Color);
            hc.Add(s.StrokeWidth);
            hc.Add(s.ShowArea);
            hc.Add(s.AreaOpacity);
            hc.Add(s.ShowMarkers);
            hc.Add(s.MarkerRadius);
            hc.Add(s.Points.Count);
            if (s.Points.Count > 0)
            {
                hc.Add(s.Points[0]);
                hc.Add(s.Points[s.Points.Count - 1]);
            }
        }
        return hc.ToHashCode();
    }

    public (double XMin, double XMax, ChartScale.AxisRange YRange) ComputeRanges()
    {
        int sig = ComputeDataSignature();
        if (_hasCachedRanges && sig == _cachedRangesSignature)
            return _cachedRanges;

        double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity;
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        bool hasAny = false;

        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null || !s.IsVisible) continue;
            var pts = s.Points;
            for (int pi = 0; pi < pts.Count; pi++)
            {
                var p = pts[pi];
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

        if (Viewport is not null)
        {
            Viewport.FullXBounds = new ChartRange(xMin, xMax);
            Viewport.FullYBounds = new ChartRange(yMin, yMax);
        }

        var overrideX = Viewport?.XRange.Value ?? SyncGroup?.SharedXRange.Value;
        if (overrideX is { IsDegenerate: false } xr)
        {
            xMin = xr.Min;
            xMax = xr.Max;
        }
        if (Viewport?.YRange.Value is { IsDegenerate: false } yr)
        {
            yMin = yr.Min;
            yMax = yr.Max;
        }

        var yRange = ChartScale.ComputeNiceRange(yMin, yMax, YTickCount);
        _cachedRanges = (xMin, xMax, yRange);
        _cachedRangesSignature = sig;
        _hasCachedRanges = true;
        return _cachedRanges;
    }

    public IReadOnlyList<Point> MapSeriesPoints(ChartSeries series, Rect plotArea, double xMin, double xMax, double yMin, double yMax)
    {
        if (series is null || series.Points.Count == 0) return Array.Empty<Point>();
        var list = new List<Point>(Math.Min(series.Points.Count, MaxRenderPoints > 0 ? MaxRenderPoints : series.Points.Count));
        FillMappedPoints(series, plotArea, xMin, xMax, yMin, yMax, list);
        return list;
    }

    bool FillMappedPoints(ChartSeries series, Rect plotArea, double xMin, double xMax, double yMin, double yMax, List<Point> output)
    {
        output.Clear();
        bool finite = true;
        IReadOnlyList<ChartPoint> source = series.Points;
        if (MaxRenderPoints > 0 && source.Count > MaxRenderPoints)
        {
            SeriesDecimator.DecimateMinMax(source, Math.Max(2, MaxRenderPoints / 2), _decimateScratch);
            source = _decimateScratch;
        }
        if (output.Capacity < source.Count) output.Capacity = source.Count;
        for (int i = 0; i < source.Count; i++)
        {
            var p = source[i];
            float px = ChartScale.MapX(p.X, xMin, xMax, plotArea);
            float py = ChartScale.MapY(p.Y, yMin, yMax, plotArea);
            output.Add(new Point(px, py));
            finite &= float.IsFinite(px) && float.IsFinite(py);
        }
        return finite;
    }

    protected override void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        var (xMin, xMax, yRange) = ComputeRanges();

        if (ShowGridLines)
        {
            var yTicks = yRange.Ticks;
            for (int i = 0; i < yTicks.Count; i++)
            {
                double tick = yTicks[i];
                float y = ChartScale.MapY(tick, yRange.Min, yRange.Max, plotArea);
                dc.DrawLine(new Point(plotArea.Left, y), new Point(plotArea.Right, y), GridColor, GridStroke);
            }
        }

        if (ShowAxes)
        {
            dc.DrawLine(new Point(plotArea.Left, plotArea.Top), new Point(plotArea.Left, plotArea.Bottom), AxisColor, GridStroke);
            dc.DrawLine(new Point(plotArea.Left, plotArea.Bottom), new Point(plotArea.Right, plotArea.Bottom), AxisColor, GridStroke);
        }

        for (int si = 0; si < Series.Count; si++)
        {
            var series = Series[si];
            if (series is null || !series.IsVisible || series.Points.Count == 0) continue;

            var color = series.Color ?? ResolveColor(si);
            bool finite = FillMappedPoints(series, plotArea, xMin, xMax, yRange.Min, yRange.Max, _pointsScratch);
            var points = CollectionsMarshal.AsSpan(_pointsScratch);
            bool area = series.ShowArea && points.Length >= 2;
            bool curve = Smooth && points.Length > 2;
            bool markers = series.ShowMarkers && points.Length is > 0 and <= 2000;
            // DrawPolyline rejects the entire input on a non-finite point. Keep the original path semantics there.
            bool pathStroke = points.Length >= 2 && (curve || !finite);
            var geometry = GetGeometry(si, points, area, curve, pathStroke, markers, plotArea.Bottom, series.MarkerRadius);
            if (geometry.Area is { } fill)
                dc.FillPath(fill, color.WithAlpha(Math.Clamp(series.AreaOpacity, 0f, 1f)));
            if (geometry.Line is { } line)
                dc.StrokePath(line, color, series.LineStroke);
            else if (points.Length >= 2)
                dc.DrawPolyline(points, color, series.LineStroke);
            if (geometry.Markers is { } dots) dc.FillPath(dots, color);
        }
    }

    // Retain only small compound paths. Markers share a single nonzero fill: overlapping
    // translucent circles would darken if drawn as separate FillCircles primitives.
    const int CachedSeries = 4;
    GeometryCache?[]? _geometry;

    sealed class GeometryCache
    {
        public Point[] Points = [];
        public (bool Area, bool Curve, bool PathStroke, bool Markers, float Bottom, float Radius) Key;
        public (VectorPath? Area, VectorPath? Line, VectorPath? Markers) Paths;
    }

    (VectorPath? Area, VectorPath? Line, VectorPath? Markers) GetGeometry(int index, ReadOnlySpan<Point> points,
        bool area, bool curve, bool pathStroke, bool markers, float bottom, float radius)
    {
        if (!area && !pathStroke && !markers) return default;
        var key = (area, curve, pathStroke, markers, area ? bottom : 0f, markers ? radius : 0f);
        GeometryCache? cached = null;
        if (index < CachedSeries && points.Length <= 2048)
        {
            _geometry ??= new GeometryCache?[CachedSeries];
            cached = _geometry[index] ??= new GeometryCache();
            // Compare every mapped point: the series may have been mutated in place.
            if (cached.Key == key && points.SequenceEqual(cached.Points)) return cached.Paths;
        }

        VectorPath? fill = area ? BuildLinePathInto(_pathBuilder, points, curve, bottom) : null;
        VectorPath? line = pathStroke ? BuildLinePathInto(_pathBuilder, points, curve, null) : null;
        VectorPath? dots = null;
        if (markers)
        {
            _pathBuilder.Clear();
            foreach (var point in points) _pathBuilder.AddCircle(point, radius);
            dots = _pathBuilder.ToPath();
        }
        if (cached is not null)
        {
            if (cached.Points.Length != points.Length) cached.Points = new Point[points.Length];
            points.CopyTo(cached.Points);
            cached.Key = key;
            cached.Paths = (fill, line, dots);
        }
        return (fill, line, dots);
    }

    protected override void RenderOverlay(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        base.RenderOverlay(dc, plotArea, hovered);
        if (hovered is null) return;
        float radius = hovered.SeriesIndex >= 0 && hovered.SeriesIndex < Series.Count && Series[hovered.SeriesIndex] is { } s
            ? Math.Max(4f, s.MarkerRadius * 1.5f)
            : 6f;
        dc.FillCircle(hovered.Anchor, radius, hovered.Color);
        float ring = radius + 1.5f;
        dc.StrokePath(VectorPath.FromEllipse(new Rect(hovered.Anchor.X - ring, hovered.Anchor.Y - ring, ring * 2f, ring * 2f)), Color.White, s_ringStroke);
    }

    protected override float? MapCrosshairXToPixel(double xValue, Rect plotArea)
    {
        var (xMin, xMax, _) = ComputeRanges();
        return ChartScale.MapX(xValue, xMin, xMax, plotArea);
    }

    public override ChartHitTestResult? HitTest(Point point, Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return null;

        var (xMin, xMax, yRange) = ComputeRanges();
        double maxDistSq = HitTestRadius * HitTestRadius;
        double bestDistSq = maxDistSq;
        int bestSi = -1, bestPi = -1;
        float bestPx = 0f, bestPy = 0f;
        double targetX = xMin + (point.X - plotArea.Left) / plotArea.Width * (xMax - xMin);
        double xToleranceData = Math.Abs(xMax - xMin) * (HitTestRadius / plotArea.Width);

        for (int si = 0; si < Series.Count; si++)
        {
            var series = Series[si];
            if (series is null || !series.IsVisible || series.Points.Count == 0) continue;
            var rawPts = series.Points;
            int n = rawPts.Count;

            // Fast O(log N) binary search for monotonic-X series (zero allocations during search)
            if (n > 32 && IsLikelyMonotonicX(rawPts))
            {
                int center = ChartSpatialIndex.FindNearestSortedX(rawPts, targetX);
                if (center >= 0)
                {
                    int lo = center;
                    while (lo > 0 && Math.Abs(rawPts[lo - 1].X - targetX) <= xToleranceData) lo--;
                    int hi = center;
                    while (hi + 1 < n && Math.Abs(rawPts[hi + 1].X - targetX) <= xToleranceData) hi++;

                    for (int pi = lo; pi <= hi; pi++)
                    {
                        var raw = rawPts[pi];
                        float px = ChartScale.MapX(raw.X, xMin, xMax, plotArea);
                        float py = ChartScale.MapY(raw.Y, yRange.Min, yRange.Max, plotArea);
                        double dx = px - point.X;
                        double dy = py - point.Y;
                        double d2 = dx * dx + dy * dy;
                        if (d2 <= bestDistSq)
                        {
                            bestDistSq = d2;
                            bestSi = si;
                            bestPi = pi;
                            bestPx = px;
                            bestPy = py;
                        }
                    }
                }
            }
            else
            {
                for (int pi = 0; pi < n; pi++)
                {
                    var raw = rawPts[pi];
                    float px = ChartScale.MapX(raw.X, xMin, xMax, plotArea);
                    float py = ChartScale.MapY(raw.Y, yRange.Min, yRange.Max, plotArea);
                    double dx = px - point.X;
                    double dy = py - point.Y;
                    double d2 = dx * dx + dy * dy;
                    if (d2 <= bestDistSq)
                    {
                        bestDistSq = d2;
                        bestSi = si;
                        bestPi = pi;
                        bestPx = px;
                        bestPy = py;
                    }
                }
            }
        }

        if (bestSi < 0) return null;
        var winSeries = Series[bestSi];
        var winRaw = winSeries.Points[bestPi];
        string label = winRaw.Label
            ?? (XLabels is not null && bestPi < XLabels.Count ? XLabels[bestPi] : winRaw.X.ToString("0.##", CultureInfo.InvariantCulture));
        return new ChartHitTestResult(bestSi, bestPi, winSeries.Name, label, winRaw.Y, new Point(bestPx, bestPy), winSeries.Color ?? ResolveColor(bestSi), winRaw.X);
    }

    static bool IsLikelyMonotonicX(IReadOnlyList<ChartPoint> pts)
    {
        int n = pts.Count;
        if (n < 2) return true;
        int q1 = n >> 2, mid = n >> 1, q3 = (n * 3) >> 2;
        return pts[0].X <= pts[q1].X && pts[q1].X <= pts[mid].X && pts[mid].X <= pts[q3].X && pts[q3].X <= pts[n - 1].X;
    }

    protected override IReadOnlyList<ChartHitTestResult> GetDataPoints(Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return Array.Empty<ChartHitTestResult>();

        var (xMin, xMax, yRange) = ComputeRanges();
        int cap = MaxKeyboardDataPoints > 0 ? MaxKeyboardDataPoints : int.MaxValue;
        var result = new List<ChartHitTestResult>(Math.Min(cap, 64));

        for (int si = 0; si < Series.Count && result.Count < cap; si++)
        {
            var series = Series[si];
            if (series is null || !series.IsVisible || series.Points.Count == 0) continue;
            var rawPts = series.Points;
            int remaining = cap - result.Count;
            int stride = rawPts.Count > remaining ? (int)Math.Ceiling(rawPts.Count / (double)remaining) : 1;
            var color = series.Color ?? ResolveColor(si);

            for (int pi = 0; pi < rawPts.Count && result.Count < cap; pi += stride)
            {
                var raw = rawPts[pi];
                if (double.IsNaN(raw.X) || double.IsNaN(raw.Y) || double.IsInfinity(raw.X) || double.IsInfinity(raw.Y))
                    continue;
                float px = ChartScale.MapX(raw.X, xMin, xMax, plotArea);
                float py = ChartScale.MapY(raw.Y, yRange.Min, yRange.Max, plotArea);
                string label = raw.Label
                    ?? (XLabels is not null && pi < XLabels.Count ? XLabels[pi] : raw.X.ToString("0.##", CultureInfo.InvariantCulture));
                result.Add(new ChartHitTestResult(si, pi, series.Name, label, raw.Y, new Point(px, py), color, raw.X));
            }
        }
        return result;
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
                var tickLabel = new Div
                {
                    Style = "font-size:10px;color:#64748b;text-align:right;width:36px;",
                    Children = { new UIText(tick.ToString("0.##", CultureInfo.InvariantCulture)) },
                };
                tickLabel.Attributes["part"] = "y-tick";
                children.Add(Canvas.SetPosition(tickLabel, left: Math.Max(0f, plotArea.Left - 40f), top: y - 6f));
            }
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
    }

    static VectorPath BuildLinePathInto(PathBuilder pb, ReadOnlySpan<Point> pts, bool smooth, float? closeToBottom)
    {
        pb.Clear();
        pb.MoveTo(pts[0]);

        if (!smooth || pts.Length < 3)
        {
            for (int i = 1; i < pts.Length; i++)
                pb.LineTo(pts[i]);
        }
        else
        {
            for (int i = 0; i < pts.Length - 1; i++)
            {
                Point p0 = i > 0 ? pts[i - 1] : pts[i];
                Point p1 = pts[i];
                Point p2 = pts[i + 1];
                Point p3 = i + 2 < pts.Length ? pts[i + 2] : pts[i + 1];

                var c1 = new Point(p1.X + (p2.X - p0.X) / 6f, p1.Y + (p2.Y - p0.Y) / 6f);
                var c2 = new Point(p2.X - (p3.X - p1.X) / 6f, p2.Y - (p3.Y - p1.Y) / 6f);
                pb.CubicTo(c1, c2, p2);
            }
        }

        if (closeToBottom is float bottom)
        {
            pb.LineTo(pts[pts.Length - 1].X, bottom);
            pb.LineTo(pts[0].X, bottom);
            pb.Close();
        }

        return pb.ToPath();
    }
}
