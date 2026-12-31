using System.Globalization;
using System.Text;

namespace StreamMark.Mermaid.Engine;

internal static class XyChartDiagram
{
    private const double TickSize = 11;
    private const double LabelSize = 11.5;

    private sealed record Series(string Name, double[] Values, bool IsBar);

    private struct Axis
    {
        public string Title;
        public double? Min, Max;
        public List<string>? Categories;
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        bool horizontal = doc.HeaderLine.Contains("horizontal", StringComparison.OrdinalIgnoreCase);
        Axis x = new() { Title = "" }, y = new() { Title = "" };
        List<Series> series = [];
        int maxPoints = svg.Options.Limits.MaxNodes;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) title = MermaidText.CleanLabel(rest);
            else if (MermaidText.TryKeyword(line, "x-axis", out rest)) x = ParseAxis(rest, maxPoints);
            else if (MermaidText.TryKeyword(line, "y-axis", out rest)) y = ParseAxis(rest, maxPoints);
            else if (ParseSeries(line, "bar", maxPoints) is { } bar) series.Add(bar);
            else if (ParseSeries(line, "line", maxPoints) is { } curve) series.Add(curve);
        }

        int count = x.Categories?.Count ?? 0;
        foreach (var s in series) count = Math.Max(count, s.Values.Length);
        if (count == 0) return svg.Build(320, 140, doc.AccTitle ?? title, doc.AccDescr);
        var categories = Categories(x, count);

        var (min, max, step) = Scale(series, y);
        // Only round values are marked; a range given in the source may start or end between them
        double firstTick = Math.Ceiling(min / step - 1e-6) * step;
        int ticks = (int)Math.Floor((max - firstTick) / step + 1e-6);
        var tickText = new string[ticks + 1];
        double tickW = 0;
        for (int t = 0; t <= ticks; t++)
        {
            tickText[t] = FormatTick(firstTick + t * step, step);
            tickW = Math.Max(tickW, SvgBuilder.MeasureText(tickText[t], TickSize));
        }

        // Categories run along one axis and values along the other; "horizontal" swaps the two
        double slot, categoryBand = 0;
        int every = 1;
        if (horizontal)
        {
            slot = 34;
            for (int i = 0; i < count; i++)
            {
                categories[i] = SvgBuilder.WrapText(categories[i], LabelSize, 160);
                var (w, h) = SvgBuilder.MeasureMultiline(categories[i], LabelSize);
                categoryBand = Math.Max(categoryBand, w);
                slot = Math.Max(slot, h + 8);
            }
        }
        else
        {
            slot = Math.Max(count > 60 ? 14 : count > 24 ? 26 : 52, 360.0 / count);
            // Wide enough not to break words
            if (count <= 24) foreach (var label in categories) foreach (var word in label.Split(' ')) slot = Math.Max(slot, Math.Min(110, SvgBuilder.MeasureText(word, LabelSize) + 8));
            // Numeric axes and crowded categories show every n-th label instead of overprinting them
            double widest = 0;
            foreach (var label in categories) widest = Math.Max(widest, SvgBuilder.MeasureText(label, LabelSize));
            if (x.Categories is null || slot < 40) every = Math.Max(1, (int)Math.Ceiling((Math.Min(widest, 90) + 8) / slot));
            for (int i = 0; i < count; i += every)
            {
                categories[i] = SvgBuilder.WrapText(categories[i], LabelSize, slot * every - 6);
                categoryBand = Math.Max(categoryBand, SvgBuilder.MeasureMultiline(categories[i], LabelSize).Height);
            }
        }

        double pad = svg.Options.Padding;
        var named = series.FindAll(s => s.Name.Length > 0);
        string valueTitle = y.Title, categoryTitle = x.Title;
        double plotW = horizontal ? 420 : slot * count;
        double plotH = horizontal ? slot * count : 240;
        double left = pad + (horizontal ? categoryBand : tickW) + 10;
        double canvasW = Math.Max(left + plotW + pad + (horizontal ? tickW * 0.5 : 0), SvgBuilder.MeasureText(title, svg.FontSize + 3) + pad * 2);

        double top = pad + (string.IsNullOrWhiteSpace(title) ? 6 : 34);
        if (named.Count > 0) top = DrawLegend(svg, series, pad, top + 4, canvasW - pad);
        // Titles sit where they need no rotated text: the vertical axis on top, the horizontal one below
        string topTitle = horizontal ? categoryTitle : valueTitle, bottomTitle = horizontal ? valueTitle : categoryTitle;
        if (topTitle.Length > 0)
        {
            svg.Text(pad, top + 2, topTitle, LabelSize, svg.Palette.MutedHex, "start", "600");
            top += 18;
        }
        double bottom = top + plotH;
        double canvasH = bottom + 12 + (horizontal ? TickSize * 1.35 : categoryBand) + (bottomTitle.Length > 0 ? 22 : 0) + pad;

        svg.Title(canvasW, pad + 6, title);
        if (bottomTitle.Length > 0) svg.Text(left + plotW * 0.5, canvasH - pad - 4, bottomTitle, LabelSize, svg.Palette.MutedHex, "middle", "600");

        double Value(double v)
        {
            double share = Math.Clamp((v - min) / (max - min), 0, 1);
            return horizontal ? left + share * plotW : bottom - share * plotH;
        }
        double Center(int i) => (horizontal ? top : left) + (i + 0.5) * slot;

        for (int t = 0; t <= ticks; t++)
        {
            double at = Value(firstTick + t * step);
            const string dash = "3,3";
            if (horizontal)
            {
                svg.Line(at, top, at, bottom, svg.Palette.ClusterBorderHex, 0.9, dash);
                svg.Text(at, bottom + 14, tickText[t], TickSize, svg.Palette.MutedHex, "middle", "500");
            }
            else
            {
                svg.Line(left, at, left + plotW, at, svg.Palette.ClusterBorderHex, 0.9, dash);
                svg.Text(left - 8, at, tickText[t], TickSize, svg.Palette.MutedHex, "end", "500");
            }
        }
        for (int i = 0; i < count; i += every)
        {
            if (horizontal) svg.MultilineText(left - 8, Center(i), categories[i], LabelSize, svg.Palette.TextHex, "end");
            else svg.MultilineText(Center(i), bottom + 9 + SvgBuilder.MeasureMultiline(categories[i], LabelSize).Height * 0.5, categories[i], LabelSize, svg.Palette.TextHex);
        }

        int barCount = series.Count(s => s.IsBar), barIndex = 0;
        double group = slot * 0.68, barW = group / Math.Max(1, barCount), zero = Value(0);
        for (int s = 0; s < series.Count; s++)
        {
            if (!series[s].IsBar) continue;
            string color = svg.Palette.SeriesColor(s);
            for (int i = 0; i < series[s].Values.Length; i++)
            {
                double at = Center(i) - group * 0.5 + barIndex * barW + barW * 0.05, value = Value(series[s].Values[i]);
                double start = Math.Min(value, zero), length = Math.Max(1, Math.Abs(value - zero)), thickness = Math.Max(1, barW * 0.9);
                double radius = Math.Min(3, thickness * 0.25);
                if (horizontal) svg.Rect(start, at, length, thickness, color, null, 0, radius, null, 0.88);
                else svg.Rect(at, start, thickness, length, color, null, 0, radius, null, 0.88);
            }
            barIndex++;
        }
        if (min < 0 && max > 0)
        {
            if (horizontal) svg.Line(zero, top, zero, bottom, svg.Palette.LineHex, 1.3);
            else svg.Line(left, zero, left + plotW, zero, svg.Palette.LineHex, 1.3);
        }
        svg.Line(left, top, left, bottom, svg.Palette.LineHex, 1.3);
        svg.Line(left, bottom, left + plotW, bottom, svg.Palette.LineHex, 1.3);

        for (int s = 0; s < series.Count; s++)
        {
            if (series[s].IsBar) continue;
            string color = svg.Palette.SeriesColor(s);
            var values = series[s].Values;
            var path = new StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                var (px, py) = Point(i);
                path.Append(i == 0 ? "M " : " L ").Append($"{SvgBuilder.F(px)} {SvgBuilder.F(py)}");
            }
            svg.Path(path.ToString(), "none", color, 2.4);
            if (slot < 14) continue;
            for (int i = 0; i < values.Length; i++)
            {
                var (px, py) = Point(i);
                svg.Circle(px, py, 4, color, svg.Palette.BackgroundHex, 1.5);
            }

            (double X, double Y) Point(int i) => horizontal ? (Value(values[i]), Center(i)) : (Center(i), Value(values[i]));
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);
    }

    private static double DrawLegend(SvgBuilder svg, List<Series> series, double left, double y, double right)
    {
        double x = left;
        for (int s = 0; s < series.Count; s++)
        {
            if (series[s].Name.Length == 0) continue;
            double width = SvgBuilder.MeasureText(series[s].Name, LabelSize) + 34;
            if (x > left && x + width > right)
            {
                x = left;
                y += 18;
            }
            string color = svg.Palette.SeriesColor(s);
            if (series[s].IsBar)
            {
                svg.Rect(x, y - 5, 10, 10, color, null, 0, 2);
            }
            else
            {
                svg.Line(x - 1, y, x + 13, y, color, 2.4);
                svg.Circle(x + 6, y, 3, color, null, 0);
            }
            svg.Text(x + 18, y, series[s].Name, LabelSize, svg.Palette.TextHex, "start", "500");
            x += width;
        }
        return y + 18;
    }

    /// <summary><c>"Title" [a, b, c]</c>, <c>"Title" 0 --> 100</c> or just a title.</summary>
    private static Axis ParseAxis(string rest, int maxCount)
    {
        int quote = rest.StartsWith('"') ? rest.IndexOf('"', 1) : -1;
        int open = rest.IndexOf('[', quote + 1), close = rest.LastIndexOf(']');
        if (open >= 0 && close > open)
        {
            var labels = MermaidText.SplitList(rest[(open + 1)..close], maxCount: maxCount).ConvertAll(MermaidText.CleanLabel);
            return new Axis { Title = MermaidText.CleanLabel(rest[..open]), Categories = labels.Count > 0 ? labels : null };
        }
        int arrow = rest.IndexOf("-->", quote + 1, StringComparison.Ordinal);
        if (arrow < 0) return new Axis { Title = MermaidText.CleanLabel(rest) };
        string head = rest[..arrow].TrimEnd();
        int number = head.LastIndexOfAny([' ', '\t', '"']) + 1;
        bool ranged = MermaidText.TryNumber(head.AsSpan(number), out double lo) & MermaidText.TryNumber(rest.AsSpan(arrow + 3), out double hi);
        return new Axis { Title = MermaidText.CleanLabel(ranged ? head[..number] : head), Min = ranged ? Math.Min(lo, hi) : null, Max = ranged ? Math.Max(lo, hi) : null };
    }

    private static Series? ParseSeries(string line, string keyword, int maxCount)
    {
        if (!line.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) return null;
        int open = line.LastIndexOf('['), close = line.LastIndexOf(']');
        if (open < 0 || close < open || (line.Length > keyword.Length && char.IsLetterOrDigit(line[keyword.Length]))) return null;
        List<double> values = [];
        foreach (var token in MermaidText.SplitList(line[(open + 1)..close], maxCount: maxCount))
        {
            if (MermaidText.TryNumber(token, out double v)) values.Add(v);
        }
        return values.Count == 0 ? null : new Series(MermaidText.CleanLabel(line[keyword.Length..open]), [.. values], keyword == "bar");
    }

    private static string[] Categories(Axis axis, int count)
    {
        var labels = new string[count];
        for (int i = 0; i < count; i++)
        {
            labels[i] = axis.Categories is { } given
                ? i < given.Count ? given[i] : string.Empty
                : axis is { Min: { } lo, Max: { } hi } ? FormatTick(count == 1 ? lo : lo + (hi - lo) * i / (count - 1), (hi - lo) / count)
                : (i + 1).ToString(CultureInfo.InvariantCulture);
        }
        return labels;
    }

    /// <summary>Axis range with round steps. A range given in the source is kept as it is.</summary>
    private static (double Min, double Max, double Step) Scale(List<Series> series, Axis axis)
    {
        double lo = 0, hi = double.MinValue;
        foreach (var s in series)
        {
            foreach (double v in s.Values) (lo, hi) = (Math.Min(lo, v), Math.Max(hi, v));
        }
        double min = axis.Min ?? lo, max = axis.Max ?? Math.Max(hi, lo);
        if (max <= min) max = min + Math.Max(1, Math.Abs(min) * 0.1);
        double raw = (max - min) / 6, power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = (raw / power) switch { <= 1 => 1, <= 2 => 2, <= 2.5 => 2.5, <= 5 => 5, _ => 10 } * power;
        if (axis.Min is null) min = Math.Floor(min / step + 1e-9) * step;
        if (axis.Max is null) max = min + Math.Ceiling((max - min) / step - 1e-9) * step;
        return (min, max, step);
    }

    private static string FormatTick(double value, double step)
    {
        double size = Math.Abs(value);
        // Sums of steps miss zero by a rounding error
        if (size < step * 1e-6) return "0";
        if (step < 0.01 && size < 1000) return value.ToString("G6", CultureInfo.InvariantCulture);
        return value.ToString(size >= 1e9 || size < 0.01 ? "0.##e0" : size >= 1000 ? "#,0.##" : "0.##", CultureInfo.InvariantCulture);
    }
}
