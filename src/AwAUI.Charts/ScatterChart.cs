using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>A single 2D scatter or bubble data point.</summary>
public readonly struct ScatterPoint
{
    public ScatterPoint(double x, double y, float radius = 4.5f, string? label = null, Color? color = null)
    {
        X = x;
        Y = y;
        Radius = radius > 0 ? radius : 4.5f;
        Label = label;
        Color = color;
    }

    public double X { get; }
    public double Y { get; }
    public float Radius { get; }
    public string? Label { get; }
    public Color? Color { get; }
}

/// <summary>A scatter/bubble data series.</summary>
public sealed class ScatterSeries
{
    public ScatterSeries() { }

    public ScatterSeries(string name, IReadOnlyList<ScatterPoint> points, Color? color = null)
    {
        Name = name ?? string.Empty;
        Points = points ?? Array.Empty<ScatterPoint>();
        Color = color;
    }

    public string Name { get; set; } = string.Empty;
    public Color? Color { get; set; }
    public IReadOnlyList<ScatterPoint> Points { get; set; } = Array.Empty<ScatterPoint>();
    public bool IsVisible { get; set; } = true;
    public float PointOpacity { get; set; } = 0.85f;
}

/// <summary>
/// Pure-C# scatter and bubble chart with dual-layer incremental rendering and O(1) <see cref="ChartSpatialIndex"/> hit-testing.
/// </summary>
public sealed partial class ScatterChart : ChartBase
{
    Point[] _centers = [];
    CircleInstance[] _mixed = [];
    const int MaxMixed = 1024;
    readonly ChartSpatialIndex _spatialIndex = new(24f);
    Rect _indexedPlotArea;
    int _indexedSignature;
    bool _hasIndex;

    public IReadOnlyList<ScatterSeries> Series { get; set; } = Array.Empty<ScatterSeries>();
    public bool ShowGridLines { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public int XTickCount { get; set; } = 5;
    public int YTickCount { get; set; } = 5;
    public float HitTestRadius { get; set; } = 14f;
    public ChartViewportController? Viewport { get; set; }

    ChartScale.AxisRange _lastYRange;
    ChartScale.AxisRange _lastXRange;
    protected override bool SupportsSplitOverlay => true;

    public (ChartScale.AxisRange XRange, ChartScale.AxisRange YRange) ComputeRanges()
    {
        double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity;
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        bool hasAny = false;

        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null || !s.IsVisible) continue;
            for (int pi = 0; pi < s.Points.Count; pi++)
            {
                var p = s.Points[pi];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
                hasAny = true;
                if (p.X < xMin) xMin = p.X;
                if (p.X > xMax) xMax = p.X;
                if (p.Y < yMin) yMin = p.Y;
                if (p.Y > yMax) yMax = p.Y;
            }
        }

        if (!hasAny) { xMin = 0; xMax = 1; yMin = 0; yMax = 1; }

        if (Viewport is not null)
        {
            Viewport.FullXBounds = new ChartRange(xMin, xMax);
            Viewport.FullYBounds = new ChartRange(yMin, yMax);
        }

        if ((Viewport?.XRange.Value ?? SyncGroup?.SharedXRange.Value) is { IsDegenerate: false } xr)
        {
            xMin = xr.Min;
            xMax = xr.Max;
        }
        if (Viewport?.YRange.Value is { IsDegenerate: false } yr)
        {
            yMin = yr.Min;
            yMax = yr.Max;
        }

        return (
            _lastXRange = ChartScale.ComputeNiceRange(xMin, xMax, XTickCount, _lastXRange),
            _lastYRange = ChartScale.ComputeNiceRange(yMin, yMax, YTickCount, _lastYRange));
    }

    protected override int ComputeDataSignature()
    {
        var hc = new HashCode();
        hc.Add(base.ComputeDataSignature());
        hc.Add(ShowGridLines);
        hc.Add(ShowAxes);
        hc.Add(XTickCount);
        hc.Add(YTickCount);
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
            hc.Add(s.PointOpacity);
            hc.Add(s.Points.Count);
        }
        return hc.ToHashCode();
    }

    protected override void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        var (xRange, yRange) = ComputeRanges();

        if (ShowGridLines) DrawGrid(dc, plotArea, yRange, xRange);
        if (ShowAxes) DrawAxes(dc, plotArea);

        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null || !s.IsVisible) continue;
            var seriesColor = s.Color ?? ResolveColor(si);
            float alpha = Math.Clamp(s.PointOpacity, 0.05f, 1f);
            int capacity = Math.Min(4096, s.Points.Count);
            if (_centers.Length < capacity) _centers = new Point[Math.Min(4096, Math.Max(capacity, _centers.Length * 2))];
            // Few, large instance commands: replay cost and identical-frame reuse
            // both depend on the command count, not on how the runs are packed.
            int pack = Math.Clamp(capacity, 128, MaxMixed);
            if (_mixed.Length < pack) _mixed = new CircleInstance[Math.Min(MaxMixed, Math.Max(pack, _mixed.Length * 2))];
            var centers = _centers;
            Span<CircleInstance> mixed = _mixed;
            var baseColor = seriesColor.WithAlpha(alpha);
            var runColor = baseColor;
            float runRadius = 0;
            int count = 0, pending = 0;
            for (int pi = 0; pi < s.Points.Count; pi++)
            {
                var p = s.Points[pi];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
                float px = ChartScale.MapX(p.X, xRange.Min, xRange.Max, plotArea);
                float py = ChartScale.MapY(p.Y, yRange.Min, yRange.Max, plotArea);
                if (px < plotArea.Left - p.Radius || px > plotArea.Right + p.Radius || py < plotArea.Top - p.Radius || py > plotArea.Bottom + p.Radius)
                    continue;
                // Preserve paint order, especially for overlapping translucent markers.
                var color = p.Color is { } custom ? custom.WithAlpha(alpha) : baseColor;
                if (count != 0 && (count == centers.Length || p.Radius != runRadius || color != runColor))
                {
                    AppendRun(dc, centers.AsSpan(0, count), runRadius, runColor, mixed, ref pending);
                    count = 0;
                }
                runRadius = p.Radius;
                runColor = color;
                centers[count++] = new Point(px, py);
            }
            if (count != 0) AppendRun(dc, centers.AsSpan(0, count), runRadius, runColor, mixed, ref pending);
            if (pending != 0) FlushMixed(dc, mixed[..pending]);
        }
    }

    // Keep long runs on the compact shared-paint path. Pack only adjacent short runs;
    // sorting by color would change SrcOver at overlapping points.
    static void AppendRun(DrawingContext dc, ReadOnlySpan<Point> centers, float radius, Color color,
        Span<CircleInstance> mixed, ref int pending)
    {
        if (centers.Length >= 8)
        {
            if (pending != 0) FlushMixed(dc, mixed[..pending]);
            pending = 0;
            dc.FillCircles(centers, radius, color);
            return;
        }
        foreach (var center in centers)
        {
            mixed[pending++] = new(center, radius, color);
            if (pending < mixed.Length) continue;
            dc.FillCircles(mixed);
            pending = 0;
        }
    }

    static void FlushMixed(DrawingContext dc, ReadOnlySpan<CircleInstance> mixed)
    {
        if (mixed.Length > 2) dc.FillCircles(mixed);
        else foreach (var item in mixed) dc.FillCircle(item.Center, item.Radius, item.Color);
    }

    protected override void RenderOverlay(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        base.RenderOverlay(dc, plotArea, hovered);
        if (hovered is null) return;
        float r = 6.5f;
        if (hovered.SeriesIndex >= 0 && hovered.SeriesIndex < Series.Count
            && hovered.PointIndex >= 0 && hovered.PointIndex < Series[hovered.SeriesIndex].Points.Count)
        {
            r = Series[hovered.SeriesIndex].Points[hovered.PointIndex].Radius + 2f;
        }
        dc.FillCircle(hovered.Anchor, r, hovered.Color);
        dc.StrokePath(
            VectorPath.FromEllipse(new Rect(hovered.Anchor.X - r - 1.5f, hovered.Anchor.Y - r - 1.5f, (r + 1.5f) * 2f, (r + 1.5f) * 2f)),
            Color.White,
            new Stroke(1.5f));
    }

    public override ChartHitTestResult? HitTest(Point point, Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return null;

        EnsureSpatialIndex(plotArea);
        if (!_spatialIndex.TryFindNearest(point, HitTestRadius, out var entry))
            return null;

        var s = Series[entry.SeriesIndex];
        var p = s.Points[entry.PointIndex];
        string label = p.Label ?? $"({p.X.ToString("0.##", CultureInfo.InvariantCulture)}, {p.Y.ToString("0.##", CultureInfo.InvariantCulture)})";
        var color = p.Color ?? s.Color ?? ResolveColor(entry.SeriesIndex);
        return new ChartHitTestResult(entry.SeriesIndex, entry.PointIndex, s.Name, label, p.Y, entry.Position, color, p.X);
    }

    protected override float? MapCrosshairXToPixel(double xValue, Rect plotArea)
    {
        var (xRange, _) = ComputeRanges();
        return ChartScale.MapX(xValue, xRange.Min, xRange.Max, plotArea);
    }

    protected override IReadOnlyList<(string Name, Color Color)> GetLegendItems()
    {
        var list = new List<(string, Color)>(Series.Count);
        for (int i = 0; i < Series.Count; i++)
        {
            var s = Series[i];
            if (s is not null && s.IsVisible)
                list.Add((s.Name, s.Color ?? ResolveColor(i)));
        }
        return list;
    }

    protected override void PopulatePlotCanvas(NodeList children, Rect bounds, ChartHitTestResult? hovered)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return;

        var (xRange, yRange) = ComputeRanges();
        float labelWidth = Math.Max(36f, plotArea.Left - 4f);
        float labelLeft = Math.Max(0f, plotArea.Left - labelWidth - 4f);
        foreach (double tick in yRange.Ticks)
        {
            float y = ChartScale.MapY(tick, yRange.Min, yRange.Max, plotArea);
            var label = new Div
            {
                Style = $"font-size:10px;color:#64748b;text-align:right;width:{Fmt(labelWidth)}px;white-space:nowrap;pointer-events:none;",
                Children = { new UIText(FormatYAxisLabel(tick)) },
            };
            label.Attributes["part"] = "y-tick";
            children.Add(Canvas.SetPosition(label, left: labelLeft, top: y - 7f));
        }

        foreach (double tick in xRange.Ticks)
        {
            float x = ChartScale.MapX(tick, xRange.Min, xRange.Max, plotArea);
            var label = new Div
            {
                Style = "font-size:10px;color:#64748b;pointer-events:none;",
                Children = { new UIText(tick.ToString("0.##", CultureInfo.InvariantCulture)) },
            };
            children.Add(Canvas.SetPosition(label, left: Math.Max(0f, x - 14f), top: plotArea.Bottom + 6f));
        }
    }

    protected override IReadOnlyList<ChartHitTestResult> GetDataPoints(Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return Array.Empty<ChartHitTestResult>();

        var (xRange, yRange) = ComputeRanges();
        var list = new List<ChartHitTestResult>();
        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null || !s.IsVisible) continue;
            var seriesColor = s.Color ?? ResolveColor(si);
            int limit = Math.Min(s.Points.Count, 200);
            for (int pi = 0; pi < limit; pi++)
            {
                var p = s.Points[pi];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
                float px = ChartScale.MapX(p.X, xRange.Min, xRange.Max, plotArea);
                float py = ChartScale.MapY(p.Y, yRange.Min, yRange.Max, plotArea);
                string label = p.Label ?? p.X.ToString("0.##", CultureInfo.InvariantCulture);
                list.Add(new ChartHitTestResult(si, pi, s.Name, label, p.Y, new Point(px, py), p.Color ?? seriesColor, p.X));
            }
        }
        return list;
    }

    void EnsureSpatialIndex(Rect plotArea)
    {
        int sig = ComputeDataSignature();
        if (_hasIndex && _indexedSignature == sig && _indexedPlotArea.Equals(plotArea))
            return;

        _spatialIndex.Clear();
        var (xRange, yRange) = ComputeRanges();
        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null || !s.IsVisible) continue;
            for (int pi = 0; pi < s.Points.Count; pi++)
            {
                var p = s.Points[pi];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
                float px = ChartScale.MapX(p.X, xRange.Min, xRange.Max, plotArea);
                float py = ChartScale.MapY(p.Y, yRange.Min, yRange.Max, plotArea);
                _spatialIndex.Add(si, pi, new Point(px, py));
            }
        }
        _indexedPlotArea = plotArea;
        _indexedSignature = sig;
        _hasIndex = true;
    }
}
