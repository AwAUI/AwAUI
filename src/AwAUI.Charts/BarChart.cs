using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>Layout mode for <see cref="BarChart"/>.</summary>
public enum BarChartMode : byte
{
    Grouped,
    Stacked,
}

/// <summary>
/// Pure-C# self-drawn vertical bar chart supporting grouped and stacked modes,
/// axis ticks, gridlines, value labels, and hover hit-testing.
/// </summary>
public sealed partial class BarChart : ChartBase
{
    readonly List<BarSegment> _segments = [];
    readonly List<int> _visibleIndices = [];
    static readonly Stroke s_highlightStroke = new(2f);

    public IReadOnlyList<ChartSeries> Series { get; set; } = Array.Empty<ChartSeries>();
    public IReadOnlyList<string> Categories { get; set; } = Array.Empty<string>();
    public BarChartMode Mode { get; set; } = BarChartMode.Grouped;
    public bool ShowGridLines { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public bool ShowValueLabels { get; set; } = true;
    public int YTickCount { get; set; } = 5;
    public double? YMin { get; set; }
    public double? YMax { get; set; }
    public float CategoryGapRatio { get; set; } = 0.2f;
    public float BarGapRatio { get; set; } = 0.1f;
    public float CornerRadius { get; set; } = 2f;

    public readonly struct BarSegment
    {
        public BarSegment(int seriesIndex, int categoryIndex, double value, Rect rect, Color color)
        {
            SeriesIndex = seriesIndex;
            CategoryIndex = categoryIndex;
            Value = value;
            Rect = rect;
            Color = color;
        }

        public int SeriesIndex { get; }
        public int CategoryIndex { get; }
        public double Value { get; }
        public Rect Rect { get; }
        public Color Color { get; }
    }

    public ChartScale.AxisRange ComputeYRange()
    {
        int categoryCount = GetCategoryCount();
        double min = 0;
        double max = 0;
        bool hasAny = false;

        if (Mode == BarChartMode.Grouped)
        {
            for (int si = 0; si < Series.Count; si++)
            {
                var s = Series[si];
                if (s is null || !s.IsVisible) continue;
                for (int c = 0; c < s.Points.Count; c++)
                {
                    double v = s.Points[c].Y;
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    hasAny = true;
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }
        }
        else
        {
            for (int c = 0; c < categoryCount; c++)
            {
                double posSum = 0;
                double negSum = 0;
                for (int si = 0; si < Series.Count; si++)
                {
                    var s = Series[si];
                    if (s is null || !s.IsVisible || c >= s.Points.Count) continue;
                    double v = s.Points[c].Y;
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    hasAny = true;
                    if (v >= 0) posSum += v;
                    else negSum += v;
                }
                if (posSum > max) max = posSum;
                if (negSum < min) min = negSum;
            }
        }

        if (!hasAny) max = 1;
        if (YMin.HasValue) min = YMin.Value;
        if (YMax.HasValue) max = YMax.Value;
        return _lastYRange = ChartScale.ComputeNiceRange(min, max, YTickCount, _lastYRange);
    }

    public IReadOnlyList<BarSegment> ComputeBars(Rect plotArea, ChartScale.AxisRange yRange) =>
        BuildBars(plotArea, yRange, [], []);

    // Public callers own their snapshot. Internal consumers only use these segments until the next call.
    List<BarSegment> GetBars(Rect plotArea, ChartScale.AxisRange yRange) =>
        BuildBars(plotArea, yRange, _segments, _visibleIndices);

    List<BarSegment> BuildBars(Rect plotArea, ChartScale.AxisRange yRange, List<BarSegment> segments, List<int> visibleSeries)
    {
        segments.Clear();
        visibleSeries.Clear();
        int categoryCount = GetCategoryCount();
        if (categoryCount == 0 || plotArea.Width <= 0 || plotArea.Height <= 0)
            return segments;

        for (int i = 0; i < Series.Count; i++)
        {
            if (Series[i] is { IsVisible: true })
                visibleSeries.Add(i);
        }
        if (visibleSeries.Count == 0) return segments;

        float catSlot = plotArea.Width / categoryCount;
        float catGap = catSlot * Math.Max(0f, Math.Min(0.8f, CategoryGapRatio));
        float catWidth = Math.Max(1f, catSlot - catGap);
        float baselineY = ChartScale.MapY(0, yRange.Min, yRange.Max, plotArea);
        baselineY = Math.Max(plotArea.Top, Math.Min(plotArea.Bottom, baselineY));

        if (Mode == BarChartMode.Grouped)
        {
            int n = visibleSeries.Count;
            float totalInnerGap = catWidth * Math.Max(0f, Math.Min(0.5f, BarGapRatio));
            float singleGap = n > 1 ? totalInnerGap / (n - 1) : 0f;
            float barWidth = Math.Max(1f, (catWidth - totalInnerGap) / n);

            for (int c = 0; c < categoryCount; c++)
            {
                float catLeft = plotArea.Left + c * catSlot + catGap * 0.5f;
                for (int vi = 0; vi < n; vi++)
                {
                    int si = visibleSeries[vi];
                    var series = Series[si];
                    if (c >= series.Points.Count) continue;
                    double value = series.Points[c].Y;
                    if (double.IsNaN(value) || double.IsInfinity(value)) continue;

                    float vy = ChartScale.MapY(value, yRange.Min, yRange.Max, plotArea);
                    float left = catLeft + vi * (barWidth + singleGap);
                    var color = series.Color ?? ResolveColor(si);
                    segments.Add(new BarSegment(si, c, value, BarRect(left, barWidth, value, baselineY, vy), color));
                }
            }
        }
        else
        {
            for (int c = 0; c < categoryCount; c++)
            {
                float left = plotArea.Left + c * catSlot + catGap * 0.5f;
                double posAcc = 0;
                double negAcc = 0;

                for (int vi = 0; vi < visibleSeries.Count; vi++)
                {
                    int si = visibleSeries[vi];
                    var series = Series[si];
                    if (c >= series.Points.Count) continue;
                    double value = series.Points[c].Y;
                    if (double.IsNaN(value) || double.IsInfinity(value)) continue;

                    double startVal, endVal;
                    if (value >= 0)
                    {
                        startVal = posAcc;
                        endVal = posAcc + value;
                        posAcc = endVal;
                    }
                    else
                    {
                        startVal = negAcc;
                        endVal = negAcc + value;
                        negAcc = endVal;
                    }

                    float y0 = ChartScale.MapY(startVal, yRange.Min, yRange.Max, plotArea);
                    float y1 = ChartScale.MapY(endVal, yRange.Min, yRange.Max, plotArea);
                    var color = series.Color ?? ResolveColor(si);
                    segments.Add(new BarSegment(si, c, value, BarRect(left, catWidth, value, y0, y1), color));
                }
            }
        }

        return segments;
    }

    /// <summary>
    /// Anchors the bar at <paramref name="startY"/> and grows it up for positive and down for negative values, at least 1px tall.
    /// A zero value keeps its segment for data points and labels, but has no height and is not painted.
    /// </summary>
    static Rect BarRect(float left, float width, double value, float startY, float endY)
    {
        if (value == 0) return new Rect(left, startY, width, 0f);
        if (value < 0) return new Rect(left, startY, width, Math.Max(1f, endY - startY));
        float height = Math.Max(1f, startY - endY);
        return new Rect(left, startY - height, width, height);
    }

    protected override void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        var yRange = ComputeYRange();

        if (ShowGridLines) DrawGrid(dc, plotArea, yRange);
        if (ShowAxes) DrawAxes(dc, plotArea);

        var bars = GetBars(plotArea, yRange);
        float radius = CornerRadius;
        Span<Rect> run = stackalloc Rect[128];
        for (int i = 0; i < bars.Count;)
        {
            var bar = bars[i++];
            if (bar.Rect.Height <= 0) continue;
            if (i == bars.Count || bars[i].Color != bar.Color)
            {
                if (radius > 0) dc.FillRoundRect(new RoundRect(bar.Rect, radius), bar.Color);
                else dc.FillRect(bar.Rect, bar.Color);
                continue;
            }
            run[0] = bar.Rect;
            int count = 1;
            for (; count < run.Length && i < bars.Count && bars[i].Color == bar.Color; i++)
                if (bars[i].Rect.Height > 0) run[count++] = bars[i].Rect;
            if (radius > 0) dc.FillRoundRects(run[..count], radius, bar.Color);
            else dc.FillRects(run[..count], bar.Color);
        }
    }

    ChartScale.AxisRange _lastYRange;
    protected override bool SupportsSplitOverlay => true;

    protected override int ComputeDataSignature()
    {
        var hc = new HashCode();
        hc.Add(base.ComputeDataSignature());
        hc.Add(Mode);
        hc.Add(ShowGridLines);
        hc.Add(ShowAxes);
        hc.Add(YTickCount);
        hc.Add(CategoryGapRatio);
        hc.Add(BarGapRatio);
        hc.Add(CornerRadius);
        hc.Add(Categories.Count);
        hc.Add(Series.Count);
        for (int i = 0; i < Series.Count; i++)
        {
            var s = Series[i];
            if (s is null) continue;
            hc.Add(s.IsVisible);
            hc.Add(s.Color);
            hc.Add(s.Points.Count);
            if (s.Points.Count > 0)
            {
                hc.Add(s.Points[0]);
                hc.Add(s.Points[s.Points.Count - 1]);
            }
        }
        return hc.ToHashCode();
    }

    protected override void RenderOverlay(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        base.RenderOverlay(dc, plotArea, hovered);
        if (hovered is null) return;
        var yRange = ComputeYRange();
        var bars = GetBars(plotArea, yRange);
        for (int i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            if (bar.SeriesIndex == hovered.SeriesIndex && bar.CategoryIndex == hovered.PointIndex)
            {
                if (bar.Rect.Height <= 0) break;
                if (CornerRadius > 0)
                    dc.StrokeRoundRect(new RoundRect(bar.Rect, CornerRadius), Color.White.WithAlpha(0.85f), s_highlightStroke);
                else
                    dc.StrokeRect(bar.Rect, Color.White.WithAlpha(0.85f), s_highlightStroke);
                break;
            }
        }
    }

    public override ChartHitTestResult? HitTest(Point point, Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return null;

        var yRange = ComputeYRange();
        var bars = GetBars(plotArea, yRange);

        for (int i = bars.Count - 1; i >= 0; i--)
        {
            var bar = bars[i];
            if (bar.Rect.Height > 0 && point.X >= bar.Rect.Left && point.X <= bar.Rect.Right
                && point.Y >= bar.Rect.Top && point.Y <= bar.Rect.Bottom)
            {
                string seriesName = bar.SeriesIndex < Series.Count ? Series[bar.SeriesIndex].Name : string.Empty;
                string label = bar.CategoryIndex < Categories.Count
                    ? Categories[bar.CategoryIndex]
                    : (bar.CategoryIndex + 1).ToString(CultureInfo.InvariantCulture);
                var anchor = new Point(bar.Rect.X + bar.Rect.Width * 0.5f, bar.Rect.Top);
                return new ChartHitTestResult(bar.SeriesIndex, bar.CategoryIndex, seriesName, label, bar.Value, anchor, bar.Color);
            }
        }

        return null;
    }

    protected override IReadOnlyList<ChartHitTestResult> GetDataPoints(Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return Array.Empty<ChartHitTestResult>();

        var bars = GetBars(plotArea, ComputeYRange());
        var result = new List<ChartHitTestResult>(bars.Count);
        foreach (var bar in bars)
        {
            string seriesName = bar.SeriesIndex < Series.Count ? Series[bar.SeriesIndex].Name : string.Empty;
            string label = bar.CategoryIndex < Categories.Count
                ? Categories[bar.CategoryIndex]
                : (bar.CategoryIndex + 1).ToString(CultureInfo.InvariantCulture);
            var anchor = new Point(bar.Rect.X + bar.Rect.Width * 0.5f, bar.Rect.Top);
            result.Add(new ChartHitTestResult(bar.SeriesIndex, bar.CategoryIndex, seriesName, label, bar.Value, anchor, bar.Color));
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

        var yRange = ComputeYRange();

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

        var bars = GetBars(plotArea, yRange);
        foreach (var bar in bars)
        {
            // A stacked zero has no height, so its label would cover the label of the segment below.
            if (ShowValueLabels && (bar.Value != 0 || Mode == BarChartMode.Grouped))
            {
                var valLabel = new Div
                {
                    Style = "font-size:10px;color:#475569;text-align:center;",
                    Children = { new UIText(bar.Value.ToString("0.##", CultureInfo.InvariantCulture)) },
                };
                valLabel.Attributes["part"] = "value-label";
                children.Add(Canvas.SetPosition(valLabel, left: bar.Rect.Left, top: Math.Max(0f, bar.Rect.Top - 14f)));
            }
        }

        int categoryCount = GetCategoryCount();
        if (categoryCount > 0 && Categories.Count > 0)
        {
            float catSlot = plotArea.Width / categoryCount;
            for (int c = 0; c < Math.Min(categoryCount, Categories.Count); c++)
            {
                float cx = plotArea.Left + c * catSlot + catSlot * 0.5f;
                var catLabel = new Div
                {
                    Style = "font-size:10px;color:#64748b;text-align:center;",
                    Children = { new UIText(Categories[c]) },
                };
                catLabel.Attributes["part"] = "x-tick";
                children.Add(Canvas.SetPosition(catLabel, left: Math.Max(0f, cx - 16f), top: plotArea.Bottom + 6f));
            }
        }
    }

    int GetCategoryCount()
    {
        int count = Categories.Count;
        for (int si = 0; si < Series.Count; si++)
        {
            var s = Series[si];
            if (s is not null && s.IsVisible && s.Points.Count > count)
                count = s.Points.Count;
        }
        return count;
    }
}
