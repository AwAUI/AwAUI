namespace StreamMark.Mermaid.Engine;

internal static class QuadrantDiagram
{
    private const double GridW = 420;
    private const double GridH = 340;
    private const double LabelSize = 11.5;

    private sealed record DataPoint(string Label, double X, double Y, string? Class, Dictionary<string, string> Style);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        string xLow = "", xHigh = "", yLow = "", yHigh = "";
        var names = new string[4];
        List<DataPoint> points = [];
        var classes = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) title = MermaidText.CleanLabel(rest);
            else if (MermaidText.TryKeyword(line, "x-axis", out rest)) (xLow, xHigh) = ParseAxis(rest);
            else if (MermaidText.TryKeyword(line, "y-axis", out rest)) (yLow, yHigh) = ParseAxis(rest);
            else if (MermaidText.TryKeyword(line, "classDef", out rest))
            {
                if (DiagramStyles.SplitTarget(rest, out var name, out var css)) DiagramStyles.Merge(classes, name, DiagramStyles.ParseProperties(css));
            }
            else if (line.StartsWith("quadrant-", StringComparison.OrdinalIgnoreCase) && line.Length > 10 && line[9] is >= '1' and <= '4' && char.IsWhiteSpace(line[10]))
            {
                names[line[9] - '1'] = MermaidText.CleanLabel(line[11..]);
            }
            else if (points.Count < svg.Options.Limits.MaxNodes && ParsePoint(line) is { } point)
            {
                points.Add(point);
            }
        }

        double pad = svg.Options.Padding;
        string yLowText = SvgBuilder.WrapText(yLow, LabelSize, 96), yHighText = SvgBuilder.WrapText(yHigh, LabelSize, 96);
        var (lowW, lowH) = SvgBuilder.MeasureMultiline(yLowText, LabelSize);
        var (highW, highH) = SvgBuilder.MeasureMultiline(yHighText, LabelSize);
        double gx = pad + Math.Max(lowW, highW) + (yLow.Length + yHigh.Length > 0 ? 10 : 0);
        double gy = pad + (string.IsNullOrWhiteSpace(title) ? 4 : 34);
        double halfW = GridW * 0.5, halfH = GridH * 0.5;
        string xLowText = SvgBuilder.WrapText(xLow, 12, halfW - 12), xHighText = SvgBuilder.WrapText(xHigh, 12, halfW - 12);
        double xAxisH = xLow.Length + xHigh.Length == 0 ? 0 : 10 + Math.Max(SvgBuilder.MeasureMultiline(xLowText, 12).Height, SvgBuilder.MeasureMultiline(xHighText, 12).Height);
        double canvasW = gx + GridW + pad;
        double canvasH = gy + GridH + xAxisH + pad;

        svg.Title(canvasW, pad + 6, title);

        // Numbered as in mathematics: 1 top right, then counter-clockwise
        ReadOnlySpan<(double X, double Y, int Color, double Opacity)> areas = [(halfW, 0, 2, 0.14), (0, 0, 1, 0.12), (0, halfH, 3, 0.10), (halfW, halfH, 0, 0.12)];
        for (int q = 0; q < areas.Length; q++)
        {
            var (x, y, color, opacity) = areas[q];
            svg.Rect(gx + x, gy + y, halfW, halfH, svg.Palette.SeriesColor(color), svg.Palette.ClusterBorderHex, 1, 0, null, opacity);
        }
        svg.Rect(gx, gy, GridW, GridH, "none", svg.Palette.NodeBorderHex, 1.5, 4);

        List<(double X, double Y, double W, double H)> taken = [with(capacity: points.Count * 2 + 4)];
        for (int q = 0; q < areas.Length; q++)
        {
            if (string.IsNullOrEmpty(names[q])) continue;
            string text = SvgBuilder.WrapText(names[q], 12, halfW - 20);
            var (w, h) = SvgBuilder.MeasureMultiline(text, 12);
            double x = gx + areas[q].X + halfW * 0.5;
            double y = areas[q].Y == 0 ? gy + 10 + h * 0.5 : gy + GridH - 8 - h * 0.5;
            svg.MultilineText(x, y, text, 12, svg.Palette.MutedHex, "middle", "600");
            taken.Add((x - w * 0.5, y - h * 0.5, w, h));
        }

        if (xLow.Length > 0) AxisText(xLowText, 12, gx + 2, "start");
        if (xHigh.Length > 0) AxisText(xHighText, 12, gx + GridW - 2, "end");
        if (yHigh.Length > 0) svg.MultilineText(gx - 10, gy + 2 + highH * 0.5, yHighText, LabelSize, svg.Palette.TextHex, "end", "600");
        if (yLow.Length > 0) svg.MultilineText(gx - 10, gy + GridH - 2 - lowH * 0.5, yLowText, LabelSize, svg.Palette.TextHex, "end", "600");

        var drawn = new (double X, double Y, double R, ShapeStyle Style)[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var style = new ShapeStyle { Fill = svg.Palette.SeriesColor(i), Stroke = svg.Palette.BackgroundHex, StrokeWidth = 1.5, Text = svg.Palette.TextHex };
            double radius = 6.5;
            if (p.Class is not null && classes.TryGetValue(p.Class, out var shared)) Apply(shared, ref style, ref radius);
            Apply(p.Style, ref style, ref radius);
            drawn[i] = (gx + p.X * GridW, gy + (1 - p.Y) * GridH, radius, style);
            taken.Add((drawn[i].X - radius, drawn[i].Y - radius, radius * 2, radius * 2));
        }
        foreach (var (x, y, radius, style) in drawn) svg.Circle(x, y, radius, style.Fill, style.Stroke, style.StrokeWidth);
        for (int i = 0; i < points.Count; i++)
        {
            var (x, y, radius, _) = drawn[i];
            string text = SvgBuilder.WrapText(points[i].Label, LabelSize, 140);
            var (w, h) = SvgBuilder.MeasureMultiline(text, LabelSize);
            var (bx, by) = PlaceLabel(x, y, radius, w, h);
            taken.Add((bx, by, w, h));
            svg.MultilineText(bx + w * 0.5, by + h * 0.5, text, LabelSize, svg.Palette.TextHex, "middle", "600");
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);

        void AxisText(string text, double size, double x, string anchor) =>
            svg.MultilineText(x, gy + GridH + 8 + SvgBuilder.MeasureMultiline(text, size).Height * 0.5, text, size, svg.Palette.TextHex, anchor, "600");

        // Above, below, right or left of the point, then a little farther away: the first place inside the chart that covers the least
        (double X, double Y) PlaceLabel(double x, double y, double radius, double w, double h)
        {
            double gap = radius + 3, best = double.MaxValue;
            (double X, double Y) chosen = default;
            ReadOnlySpan<(double X, double Y)> places = [(x - w * 0.5, y - gap - h), (x - w * 0.5, y + gap), (x + gap, y - h * 0.5), (x - gap - w, y - h * 0.5),
                (x - w * 0.5, y + gap + 16), (x - w * 0.5, y - gap - h - 16)];
            foreach (var place in places)
            {
                double px = Math.Clamp(place.X, gx + 3, gx + GridW - w - 3), py = Math.Clamp(place.Y, gy + 2, gy + GridH - h - 2);
                double covered = 0;
                foreach (var t in taken)
                {
                    covered += Math.Max(0, Math.Min(px + w, t.X + t.W) - Math.Max(px, t.X)) * Math.Max(0, Math.Min(py + h, t.Y + t.H) - Math.Max(py, t.Y));
                }
                if (covered >= best - 0.01) continue;
                (best, chosen) = (covered, (px, py));
            }
            return chosen;
        }
    }

    private static (string Low, string High) ParseAxis(string rest)
    {
        int arrow = rest.IndexOf("-->", StringComparison.Ordinal);
        return arrow < 0 ? (MermaidText.CleanLabel(rest), "") : (MermaidText.CleanLabel(rest[..arrow]), MermaidText.CleanLabel(rest[(arrow + 3)..]));
    }

    /// <summary><c>Label:::class: [0.3, 0.6] radius: 12, color: #ff3300</c></summary>
    private static DataPoint? ParsePoint(string line)
    {
        int close = line.LastIndexOf(']');
        int open = close < 0 ? -1 : line.LastIndexOf('[', close);
        if (open <= 0) return null;
        string head = line[..open].TrimEnd();
        if (!head.EndsWith(':')) return null;
        head = head[..^1].TrimEnd();
        int css = head.LastIndexOf(":::", StringComparison.Ordinal);
        string? cssClass = css > 0 ? head[(css + 3)..].Trim() : null;
        string label = MermaidText.CleanLabel(css > 0 ? head[..css] : head);
        int comma = line.IndexOf(',', open);
        if (label.Length == 0 || comma < 0 || comma > close
            || !MermaidText.TryNumber(line.AsSpan(open + 1, comma - open - 1), out double x)
            || !MermaidText.TryNumber(line.AsSpan(comma + 1, close - comma - 1), out double y))
        {
            return null;
        }
        return new DataPoint(label, Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1), cssClass, DiagramStyles.ParseProperties(line[(close + 1)..]));
    }

    private static void Apply(Dictionary<string, string> css, ref ShapeStyle style, ref double radius)
    {
        if (css.TryGetValue("radius", out var r) && MermaidText.TryNumber(r.Replace("px", "", StringComparison.Ordinal), out double parsed)) radius = Math.Clamp(parsed, 1, 40);
        if (css.TryGetValue("color", out var fill)) style.Fill = SvgBuilder.SafeColor(fill, style.Fill);
        if (css.TryGetValue("stroke-color", out var stroke)) style.Stroke = SvgBuilder.SafeColor(stroke, style.Stroke);
        if (css.TryGetValue("stroke-width", out var width) && MermaidText.TryNumber(width.Replace("px", "", StringComparison.Ordinal), out parsed)) style.StrokeWidth = Math.Clamp(parsed, 0, 10);
    }
}
