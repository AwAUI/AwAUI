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
        hc.Add(YMin.HasValue);
        hc.Add(YMin.GetValueOrDefault());
        hc.Add(YMax.HasValue);
        hc.Add(YMax.GetValueOrDefault());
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
            // HashCode.Add<Color?> boxes a present value on the rendering hot path.
            hc.Add(s.Color.GetHashCode());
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

        var yRange = ChartScale.ComputeNiceRange(yMin, yMax, YTickCount, _cachedRanges.YRange);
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

        if (ShowGridLines) DrawGrid(dc, plotArea, yRange);
        if (ShowAxes) DrawAxes(dc, plotArea);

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
            if (points.Length >= 2)
            {
                Paint fill = area ? new Paint(color.WithAlpha(Math.Clamp(series.AreaOpacity, 0f, 1f))) : default;
                if (!finite)
                {
                    // Preserve the legacy path semantics for missing samples.
                    var builder = _pathBuilder.Clear();
                    if (curve) builder.AddSmoothCurve(points);
                    else builder.AddPolyline(points);
                    var open = builder.ToPath();
                    if (area)
                    {
                        builder.LineTo(points[^1].X, plotArea.Bottom).LineTo(points[0].X, plotArea.Bottom).Close();
                        dc.FillPath(builder.ToPath(), fill);
                    }
                    dc.StrokePath(open, color, series.LineStroke);
                }
                else if (curve) dc.DrawSmoothCurve(points, color, series.LineStroke, plotArea.Bottom, fill);
                else
                {
                    if (area) dc.FillArea(points, plotArea.Bottom, fill);
                    dc.DrawPolyline(points, color, series.LineStroke);
                }
            }
            // One nonzero fill keeps overlapping translucent markers at the same opacity.
            if (!markers) continue;
            if (!finite)
            {
                // The line and area already own their geometry. Compact only the marker input,
                // since an invalid center would otherwise suppress the entire compound fill.
                int n = 0;
                foreach (var point in points)
                    if (float.IsFinite(point.X) && float.IsFinite(point.Y)) points[n++] = point;
                points = points[..n];
            }
            dc.FillCircleUnion(points, series.MarkerRadius, color);
        }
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

}
