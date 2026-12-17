using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>
/// Fixed-capacity ring buffer for high-frequency streaming telemetry and real-time waveforms with zero per-sample allocations.
/// Implements <see cref="IReadOnlyList{T}"/> directly so decimation and binary search operate in-place with zero copies.
/// </summary>
public sealed class RingBufferSeries : IReadOnlyList<ChartPoint>
{
    readonly ChartPoint[] _buffer;
    int _head;
    int _count;
    int _version;

    public RingBufferSeries(string name, int capacity, Color? color = null)
    {
        if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least 2.");
        Name = name ?? string.Empty;
        Color = color;
        _buffer = new ChartPoint[capacity];
    }

    public string Name { get; }
    public Color? Color { get; set; }
    public float StrokeWidth { get; set; } = 1.75f;

    Stroke? _lineStroke;
    internal Stroke LineStroke => _lineStroke is { } cached && cached.Width == StrokeWidth
        ? cached : _lineStroke = new Stroke(StrokeWidth, StrokeCap.Round, StrokeJoin.Round);
    public int Capacity => _buffer.Length;
    public int Count => _count;
    public int Version => _version;

    public ChartPoint this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            // Both operands are less than Capacity, so the index wraps at most once.
            int physical = _head + index;
            return _buffer[physical < _buffer.Length ? physical : physical - _buffer.Length];
        }
    }

    public void Add(double x, double y, string? label = null)
    {
        if (_count < _buffer.Length)
        {
            _buffer[(_head + _count) % _buffer.Length] = new ChartPoint(x, y, label);
            _count++;
        }
        else
        {
            _buffer[_head] = new ChartPoint(x, y, label);
            _head = (_head + 1) % _buffer.Length;
        }
        _version++;
    }

    public void Clear()
    {
        _head = 0;
        _count = 0;
        _version++;
    }

    public IEnumerator<ChartPoint> GetEnumerator()
    {
        for (int i = 0; i < _count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// High-frequency streaming line chart backed by <see cref="RingBufferSeries"/> and Min-Max envelope decimation.
/// </summary>
public sealed partial class StreamingLineChart : ChartBase
{
    readonly List<ChartPoint> _scratchDecimated = new();
    Point[] _mappedPoints = [];

    public IReadOnlyList<RingBufferSeries> Series { get; set; } = Array.Empty<RingBufferSeries>();
    public bool ShowGridLines { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public int YTickCount { get; set; } = 5;
    public double? YMin { get; set; }
    public double? YMax { get; set; }

    ChartScale.AxisRange _lastYRange;
    protected override bool SupportsSplitOverlay => true;

    protected override int ComputeDataSignature()
    {
        var hc = new HashCode();
        hc.Add(base.ComputeDataSignature());
        hc.Add(ShowGridLines);
        hc.Add(ShowAxes);
        hc.Add(YMin);
        hc.Add(YMax);
        hc.Add(Series.Count);
        for (int i = 0; i < Series.Count; i++)
        {
            if (Series[i] is { } s) hc.Add(s.Version);
        }
        return hc.ToHashCode();
    }

    (double XMin, double XMax, ChartScale.AxisRange YRange) ComputeRanges()
    {
        double xMin = double.PositiveInfinity, xMax = double.NegativeInfinity;
        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        bool hasAny = false;

        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null) continue;
            for (int i = 0; i < s.Count; i++)
            {
                var p = s[i];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
                hasAny = true;
                if (p.X < xMin) xMin = p.X;
                if (p.X > xMax) xMax = p.X;
                if (p.Y < yMin) yMin = p.Y;
                if (p.Y > yMax) yMax = p.Y;
            }
        }

        if (!hasAny) { xMin = 0; xMax = 1; yMin = 0; yMax = 1; }
        else if (Math.Abs(xMax - xMin) < 1e-12) { xMin -= 0.5; xMax += 0.5; }
        if (YMin.HasValue) yMin = YMin.Value;
        if (YMax.HasValue) yMax = YMax.Value;
        return (xMin, xMax, _lastYRange = ChartScale.ComputeNiceRange(yMin, yMax, YTickCount, _lastYRange));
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

        int buckets = Math.Max(32, (int)MathF.Ceiling(plotArea.Width));

        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null || s.Count < 2) continue;
            SeriesDecimator.DecimateMinMax(s, buckets, _scratchDecimated);
            if (_scratchDecimated.Count < 2) continue;

            int count = _scratchDecimated.Count;
            if (_mappedPoints.Length < count)
                _mappedPoints = new Point[Math.Max(count, _mappedPoints.Length * 2)];
            var points = _mappedPoints.AsSpan(0, count);
            bool finite = true;
            for (int i = 0; i < points.Length; i++)
            {
                var pt = _scratchDecimated[i];
                points[i] = new Point(ChartScale.MapX(pt.X, xMin, xMax, plotArea),
                    ChartScale.MapY(pt.Y, yRange.Min, yRange.Max, plotArea));
                finite &= float.IsFinite(points[i].X) && float.IsFinite(points[i].Y);
            }
            var color = s.Color ?? ResolveColor(si);
            if (finite) dc.DrawPolyline(points, color, s.LineStroke);
            else dc.StrokePath(new PathBuilder().AddPolyline(points).ToPath(), color, s.LineStroke);
        }
    }

    public override ChartHitTestResult? HitTest(Point point, Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0 || point.X < plotArea.Left || point.X > plotArea.Right)
            return null;

        var (xMin, xMax, yRange) = ComputeRanges();
        double targetX = xMin + (point.X - plotArea.Left) / plotArea.Width * (xMax - xMin);

        double bestDistSq = 256.0;
        ChartHitTestResult? best = null;
        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is null || s.Count == 0) continue;
            int idx = ChartSpatialIndex.FindNearestSortedX(s, targetX);
            if (idx < 0) continue;
            var p = s[idx];
            float px = ChartScale.MapX(p.X, xMin, xMax, plotArea);
            float py = ChartScale.MapY(p.Y, yRange.Min, yRange.Max, plotArea);
            double d2 = (px - point.X) * (px - point.X) + (py - point.Y) * (py - point.Y);
            if (d2 <= bestDistSq)
            {
                bestDistSq = d2;
                best = new ChartHitTestResult(si, idx, s.Name, p.Label ?? p.X.ToString("0.##", CultureInfo.InvariantCulture), p.Y, new Point(px, py), s.Color ?? ResolveColor(si), p.X);
            }
        }
        return best;
    }

    protected override float? MapCrosshairXToPixel(double xValue, Rect plotArea)
    {
        var (xMin, xMax, _) = ComputeRanges();
        return ChartScale.MapX(xValue, xMin, xMax, plotArea);
    }

    protected override IReadOnlyList<(string Name, Color Color)> GetLegendItems()
    {
        var list = new List<(string, Color)>(Series.Count);
        for (int i = 0; i < Series.Count; i++)
        {
            if (Series[i] is { } s)
                list.Add((s.Name, s.Color ?? ResolveColor(i)));
        }
        return list;
    }

    protected override void PopulatePlotCanvas(NodeList children, Rect bounds, ChartHitTestResult? hovered)
    {
        var plotArea = ComputePlotArea(bounds);
        var (_, _, yRange) = ComputeRanges();
        foreach (double tick in yRange.Ticks)
        {
            float y = ChartScale.MapY(tick, yRange.Min, yRange.Max, plotArea);
            var label = new Div
            {
                Style = "font-size:10px;color:#64748b;text-align:right;width:36px;pointer-events:none;",
                Children = { new UIText(tick.ToString("0.##", CultureInfo.InvariantCulture)) },
            };
            children.Add(Canvas.SetPosition(label, left: Math.Max(0f, plotArea.Left - 40f), top: y - 7f));
        }
    }
}
