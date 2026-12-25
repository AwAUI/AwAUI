using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>An OHLC (Open / High / Low / Close) financial candle.</summary>
public readonly struct OhlcCandle
{
    public OhlcCandle(double x, double open, double high, double low, double close, string? label = null)
    {
        X = x;
        Open = open;
        High = high;
        Low = low;
        Close = close;
        Label = label;
    }

    public double X { get; }
    public double Open { get; }
    public double High { get; }
    public double Low { get; }
    public double Close { get; }
    public string? Label { get; }
    public bool IsBullish => Close >= Open;
}

/// <summary>
/// Pure-C# financial OHLC candlestick chart with dual-layer incremental rendering,
/// <see cref="ChartViewportController"/> zoom/pan support, and <see cref="ChartSyncGroup"/> crosshair sync.
/// </summary>
public sealed partial class CandlestickChart : ChartBase
{
    public IReadOnlyList<OhlcCandle> Candles { get; set; } = Array.Empty<OhlcCandle>();
    public string SeriesName { get; set; } = "Price";
    public Color BullishColor { get; set; } = Color.FromRgb(16, 185, 129);
    public Color BearishColor { get; set; } = Color.FromRgb(239, 68, 68);
    public float CandleWidthRatio { get; set; } = 0.65f;
    public bool ShowGridLines { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public int YTickCount { get; set; } = 5;
    public ChartViewportController? Viewport { get; set; }

    protected override bool SupportsSplitOverlay => true;

    public (int Start, int Count, ChartScale.AxisRange YRange) ComputeVisibleWindow()
    {
        if (Candles.Count == 0)
            return (0, 0, ChartScale.ComputeNiceRange(0, 1, YTickCount));

        double fullMinX = Candles[0].X;
        double fullMaxX = Candles[Candles.Count - 1].X;
        if (Viewport is not null)
            Viewport.FullXBounds = new ChartRange(fullMinX, Math.Max(fullMinX + 1, fullMaxX));

        int start = 0;
        int endExclusive = Candles.Count;
        var activeX = Viewport?.XRange.Value ?? SyncGroup?.SharedXRange.Value;
        if (activeX is { IsDegenerate: false } xr)
        {
            while (start < Candles.Count && Candles[start].X < xr.Min) start++;
            endExclusive = start;
            while (endExclusive < Candles.Count && Candles[endExclusive].X <= xr.Max) endExclusive++;
            if (endExclusive <= start) { start = 0; endExclusive = Candles.Count; }
        }

        double yMin = double.PositiveInfinity, yMax = double.NegativeInfinity;
        for (int i = start; i < endExclusive; i++)
        {
            var c = Candles[i];
            if (c.Low < yMin) yMin = c.Low;
            if (c.High > yMax) yMax = c.High;
        }
        if (!double.IsFinite(yMin) || !double.IsFinite(yMax)) { yMin = 0; yMax = 1; }
        if (Viewport is not null) Viewport.FullYBounds = new ChartRange(yMin, yMax);
        if (Viewport?.YRange.Value is { IsDegenerate: false } yr)
        {
            yMin = yr.Min;
            yMax = yr.Max;
        }

        return (start, endExclusive - start, ChartScale.ComputeNiceRange(yMin, yMax, YTickCount));
    }

    protected override int ComputeDataSignature()
    {
        var hc = new HashCode();
        hc.Add(base.ComputeDataSignature());
        hc.Add(BullishColor);
        hc.Add(BearishColor);
        hc.Add(CandleWidthRatio);
        hc.Add(ShowGridLines);
        hc.Add(ShowAxes);
        hc.Add(YTickCount);
        hc.Add(Viewport?.XRange.Value);
        hc.Add(Viewport?.YRange.Value);
        hc.Add(SyncGroup?.SharedXRange.Value);
        hc.Add(Candles.Count);
        if (Candles.Count > 0)
        {
            hc.Add(Candles[0].Close);
            hc.Add(Candles[Candles.Count - 1].Close);
        }
        return hc.ToHashCode();
    }

    protected override void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        var (start, count, yRange) = ComputeVisibleWindow();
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

        if (count <= 0) return;

        float slot = plotArea.Width / count;
        float bodyWidth = Math.Max(2f, slot * Math.Clamp(CandleWidthRatio, 0.2f, 0.9f));
        var wickStroke = new Stroke(1.25f);

        for (int i = 0; i < count; i++)
        {
            var c = Candles[start + i];
            float cx = plotArea.Left + (i + 0.5f) * slot;
            float highY = ChartScale.MapY(c.High, yRange.Min, yRange.Max, plotArea);
            float lowY = ChartScale.MapY(c.Low, yRange.Min, yRange.Max, plotArea);
            float openY = ChartScale.MapY(c.Open, yRange.Min, yRange.Max, plotArea);
            float closeY = ChartScale.MapY(c.Close, yRange.Min, yRange.Max, plotArea);
            var color = c.IsBullish ? BullishColor : BearishColor;

            dc.DrawLine(new Point(cx, highY), new Point(cx, lowY), color, wickStroke);
            float top = Math.Min(openY, closeY);
            float height = Math.Max(1.5f, Math.Abs(closeY - openY));
            dc.FillRect(new Rect(cx - bodyWidth * 0.5f, top, bodyWidth, height), color);
        }
    }

    protected override void RenderOverlay(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        base.RenderOverlay(dc, plotArea, hovered);
        if (hovered is null) return;
        float cx = Math.Clamp(hovered.Anchor.X, plotArea.Left, plotArea.Right);
        float cy = Math.Clamp(hovered.Anchor.Y, plotArea.Top, plotArea.Bottom);
        dc.DrawLine(
            new Point(plotArea.Left, cy),
            new Point(plotArea.Right, cy),
            CrosshairColor,
            new Stroke(1f, StrokeCap.Butt, StrokeJoin.Miter, 4f, new[] { 4f, 3f }));
        dc.FillCircle(new Point(cx, cy), 4.5f, hovered.Color);
    }

    public override ChartHitTestResult? HitTest(Point point, Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        var (start, count, yRange) = ComputeVisibleWindow();
        if (count <= 0 || point.X < plotArea.Left || point.X > plotArea.Right || point.Y < plotArea.Top || point.Y > plotArea.Bottom)
            return null;

        float slot = plotArea.Width / count;
        int localIdx = Math.Clamp((int)((point.X - plotArea.Left) / slot), 0, count - 1);
        int idx = start + localIdx;
        var c = Candles[idx];
        float cx = plotArea.Left + (localIdx + 0.5f) * slot;
        float closeY = ChartScale.MapY(c.Close, yRange.Min, yRange.Max, plotArea);
        string label = c.Label ?? c.X.ToString("0.##", CultureInfo.InvariantCulture);
        return new ChartHitTestResult(0, idx, SeriesName, label, c.Close, new Point(cx, closeY), c.IsBullish ? BullishColor : BearishColor, c.X);
    }

    protected override float? MapCrosshairXToPixel(double xValue, Rect plotArea)
    {
        var (start, count, _) = ComputeVisibleWindow();
        if (count <= 0) return null;
        float slot = plotArea.Width / count;
        int bestLocal = 0;
        double bestDist = double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            double d = Math.Abs(Candles[start + i].X - xValue);
            if (d < bestDist) { bestDist = d; bestLocal = i; }
        }
        return plotArea.Left + (bestLocal + 0.5f) * slot;
    }

    protected override IReadOnlyList<(string Name, Color Color)> GetLegendItems() =>
        [(SeriesName + " (Up)", BullishColor), (SeriesName + " (Down)", BearishColor)];

    protected override void PopulatePlotCanvas(NodeList children, Rect bounds, ChartHitTestResult? hovered)
    {
        var plotArea = ComputePlotArea(bounds);
        var (_, _, yRange) = ComputeVisibleWindow();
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
    }

    protected override IReadOnlyList<ChartHitTestResult> GetDataPoints(Rect bounds)
    {
        var plotArea = ComputePlotArea(bounds);
        var (start, count, yRange) = ComputeVisibleWindow();
        if (count <= 0 || plotArea.Width <= 0 || plotArea.Height <= 0) return Array.Empty<ChartHitTestResult>();

        float slot = plotArea.Width / count;
        var list = new List<ChartHitTestResult>(Math.Min(count, 200));
        int stride = count > 200 ? (int)Math.Ceiling(count / 200.0) : 1;
        for (int i = 0; i < count; i += stride)
        {
            var c = Candles[start + i];
            float cx = plotArea.Left + (i + 0.5f) * slot;
            float cy = ChartScale.MapY(c.Close, yRange.Min, yRange.Max, plotArea);
            string label = c.Label ?? c.X.ToString("0.##", CultureInfo.InvariantCulture);
            list.Add(new ChartHitTestResult(0, start + i, SeriesName, label, c.Close, new Point(cx, cy), c.IsBullish ? BullishColor : BearishColor, c.X));
        }
        return list;
    }
}
