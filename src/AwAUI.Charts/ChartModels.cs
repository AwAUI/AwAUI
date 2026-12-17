using System;
using AwAUI.Graphics;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Charts;

/// <summary>A single 2D data point in a <see cref="ChartSeries"/>.</summary>
public readonly struct ChartPoint : IEquatable<ChartPoint>
{
    public ChartPoint(double x, double y, string? label = null, object? tag = null)
    {
        X = x;
        Y = y;
        Label = label;
        Tag = tag;
    }

    public double X { get; }
    public double Y { get; }
    public string? Label { get; }
    public object? Tag { get; }

    public bool Equals(ChartPoint other) =>
        X.Equals(other.X) && Y.Equals(other.Y) && string.Equals(Label, other.Label, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ChartPoint other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = X.GetHashCode();
            h = (h * 397) ^ Y.GetHashCode();
            h = (h * 397) ^ (Label is null ? 0 : StringComparer.Ordinal.GetHashCode(Label));
            return h;
        }
    }

    public static bool operator ==(ChartPoint left, ChartPoint right) => left.Equals(right);
    public static bool operator !=(ChartPoint left, ChartPoint right) => !left.Equals(right);
}

/// <summary>A data series rendered by <see cref="LineChart"/> or <see cref="BarChart"/>.</summary>
public sealed class ChartSeries
{
    public ChartSeries() { }

    public ChartSeries(string name, IEnumerable<double> values, Color? color = null)
    {
        Name = name ?? string.Empty;
        Color = color;
        if (values is not null)
        {
            var list = new List<ChartPoint>();
            int idx = 0;
            foreach (double v in values)
            {
                list.Add(new ChartPoint(idx, v));
                idx++;
            }
            Points = list;
        }
    }

    public ChartSeries(string name, IReadOnlyList<ChartPoint> points, Color? color = null)
    {
        Name = name ?? string.Empty;
        Points = points ?? Array.Empty<ChartPoint>();
        Color = color;
    }

    public string Name { get; set; } = string.Empty;
    public Color? Color { get; set; }
    public IReadOnlyList<ChartPoint> Points { get; set; } = Array.Empty<ChartPoint>();
    public bool IsVisible { get; set; } = true;
    public float StrokeWidth { get; set; } = 2f;

    Stroke? _lineStroke;
    internal Stroke LineStroke => _lineStroke is { } cached && cached.Width == StrokeWidth
        ? cached : _lineStroke = new Stroke(StrokeWidth, StrokeCap.Round, StrokeJoin.Round);
    public bool ShowArea { get; set; }
    public float AreaOpacity { get; set; } = 0.2f;
    public bool ShowMarkers { get; set; } = true;
    public float MarkerRadius { get; set; } = 4f;
}

/// <summary>Padding around the chart plot area in logical pixels.</summary>
public readonly struct ChartPadding : IEquatable<ChartPadding>
{
    public ChartPadding(float all) : this(all, all, all, all) { }

    public ChartPadding(float horizontal, float vertical) : this(horizontal, vertical, horizontal, vertical) { }

    public ChartPadding(float left, float top, float right, float bottom)
    {
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public float Left { get; }
    public float Top { get; }
    public float Right { get; }
    public float Bottom { get; }

    public bool Equals(ChartPadding other) =>
        Left.Equals(other.Left) && Top.Equals(other.Top) && Right.Equals(other.Right) && Bottom.Equals(other.Bottom);

    public override bool Equals(object? obj) => obj is ChartPadding other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = Left.GetHashCode();
            h = (h * 397) ^ Top.GetHashCode();
            h = (h * 397) ^ Right.GetHashCode();
            h = (h * 397) ^ Bottom.GetHashCode();
            return h;
        }
    }

    public static bool operator ==(ChartPadding left, ChartPadding right) => left.Equals(right);
    public static bool operator !=(ChartPadding left, ChartPadding right) => !left.Equals(right);
}

/// <summary>Default color palette for chart series and slices.</summary>
public static class ChartPalette
{
    public static IReadOnlyList<Color> Default { get; } = new[]
    {
        Color.FromRgb(59, 130, 246),   // Blue
        Color.FromRgb(16, 185, 129),   // Emerald
        Color.FromRgb(245, 158, 11),   // Amber
        Color.FromRgb(239, 68, 68),    // Red
        Color.FromRgb(139, 92, 246),   // Violet
        Color.FromRgb(6, 182, 212),    // Cyan
        Color.FromRgb(236, 72, 153),   // Pink
        Color.FromRgb(132, 204, 22),   // Lime
    };

    public static Color GetColor(IReadOnlyList<Color>? palette, int index)
    {
        var list = palette is { Count: > 0 } ? palette : Default;
        int safeIndex = ((index % list.Count) + list.Count) % list.Count;
        return list[safeIndex];
    }
}

/// <summary>Result of hit-testing a pointer position against rendered chart geometry.</summary>
public sealed class ChartHitTestResult
{
    public ChartHitTestResult(
        int seriesIndex,
        int pointIndex,
        string seriesName,
        string label,
        double value,
        Point anchor,
        Color color,
        double? xValue = null)
    {
        SeriesIndex = seriesIndex;
        PointIndex = pointIndex;
        SeriesName = seriesName;
        Label = label;
        Value = value;
        Anchor = anchor;
        Color = color;
        XValue = xValue;
    }

    public int SeriesIndex { get; }
    public int PointIndex { get; }
    public string SeriesName { get; }
    public string Label { get; }
    public double Value { get; }
    public double? XValue { get; }
    public Point Anchor { get; }
    public Color Color { get; }

    public string TooltipText
    {
        get
        {
            string val = Value.ToString("0.##", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(SeriesName) && !string.IsNullOrEmpty(Label))
                return $"{SeriesName} · {Label}: {val}";
            if (!string.IsNullOrEmpty(Label))
                return $"{Label}: {val}";
            if (!string.IsNullOrEmpty(SeriesName))
                return $"{SeriesName}: {val}";
            return val;
        }
    }
}

/// <summary>Data scaling and nice axis tick calculation helpers.</summary>
public static class ChartScale
{
    public readonly struct AxisRange
    {
        public AxisRange(double min, double max, double step, IReadOnlyList<double> ticks)
        {
            Min = min;
            Max = max;
            Step = step;
            Ticks = ticks;
        }

        public double Min { get; }
        public double Max { get; }
        public double Step { get; }
        public IReadOnlyList<double> Ticks { get; }
    }

    public static AxisRange ComputeNiceRange(double min, double max, int targetTicks = 5) =>
        ComputeNiceRange(min, max, targetTicks, default);

    internal static AxisRange ComputeNiceRange(double min, double max, int targetTicks, AxisRange previous)
    {
        if (double.IsNaN(min) || double.IsInfinity(min)) min = 0;
        if (double.IsNaN(max) || double.IsInfinity(max)) max = 1;
        if (targetTicks < 2) targetTicks = 2;

        if (min > max) (min, max) = (max, min);

        if (Math.Abs(max - min) < 1e-12)
        {
            double center = min;
            if (Math.Abs(center) < 1e-12)
            {
                min = 0;
                max = 1;
            }
            else if (center > 0)
            {
                min = 0;
                max = NiceNumber(center * 1.2, round: false);
            }
            else
            {
                min = -NiceNumber(-center * 1.2, round: false);
                max = 0;
            }
        }

        double range = NiceNumber(max - min, round: false);
        double step = NiceNumber(range / (targetTicks - 1), round: true);
        if (step <= 0) step = 1;

        double niceMin = Math.Floor(min / step) * step;
        double niceMax = Math.Ceiling(max / step) * step;
        if (niceMax <= niceMin) niceMax = niceMin + step;

        // Tick generation depends only on the rounded bounds and step, even when raw samples change.
        if (previous.Ticks is not null && previous.Min == niceMin && previous.Max == niceMax && previous.Step == step)
            return previous;

        var ticks = new List<double>();
        for (double v = niceMin; v <= niceMax + step * 0.5; v += step)
        {
            double cleaned = Math.Abs(v) < step * 1e-9 ? 0 : Math.Round(v, 10);
            ticks.Add(cleaned);
        }

        return new AxisRange(niceMin, niceMax, step, ticks.AsReadOnly());
    }

    public static float MapX(double value, double min, double max, Rect plotArea)
    {
        double span = max - min;
        if (Math.Abs(span) < 1e-12) return plotArea.X + plotArea.Width * 0.5f;
        double t = (value - min) / span;
        return (float)(plotArea.X + t * plotArea.Width);
    }

    public static float MapY(double value, double min, double max, Rect plotArea)
    {
        double span = max - min;
        if (Math.Abs(span) < 1e-12) return plotArea.Bottom - plotArea.Height * 0.5f;
        double t = (value - min) / span;
        return (float)(plotArea.Bottom - t * plotArea.Height);
    }

    static double NiceNumber(double value, bool round)
    {
        if (value <= 0) return 1;
        double exponent = Math.Floor(Math.Log10(value));
        double fraction = value / Math.Pow(10, exponent);
        double niceFraction;

        if (round)
        {
            if (fraction < 1.5) niceFraction = 1;
            else if (fraction < 3) niceFraction = 2;
            else if (fraction < 7) niceFraction = 5;
            else niceFraction = 10;
        }
        else
        {
            if (fraction <= 1) niceFraction = 1;
            else if (fraction <= 2) niceFraction = 2;
            else if (fraction <= 5) niceFraction = 5;
            else niceFraction = 10;
        }

        return niceFraction * Math.Pow(10, exponent);
    }
}
