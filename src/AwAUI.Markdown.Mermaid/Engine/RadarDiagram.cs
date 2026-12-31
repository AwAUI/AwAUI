using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal static class RadarDiagram
{
    private const double Radius = 120;
    private const double LabelSize = 12;

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        List<(string Id, string Label)> axes = [];
        List<(string Label, string Values)> raw = [];
        double min = 0;
        double? givenMax = null;
        int rings = 4;
        bool circles = false, showLegend = true;
        int maxNodes = svg.Options.Limits.MaxNodes;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) title = MermaidText.CleanLabel(rest);
            else if (MermaidText.TryKeyword(line, "min", out rest)) min = MermaidText.TryNumber(rest, out double lo) ? lo : min;
            else if (MermaidText.TryKeyword(line, "max", out rest)) givenMax = MermaidText.TryNumber(rest, out double hi) ? hi : givenMax;
            else if (MermaidText.TryKeyword(line, "ticks", out rest)) rings = int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, 20) : rings;
            else if (MermaidText.TryKeyword(line, "graticule", out rest)) circles = rest.StartsWith("circle", StringComparison.OrdinalIgnoreCase);
            else if (MermaidText.TryKeyword(line, "showLegend", out rest)) showLegend = !rest.Equals("false", StringComparison.OrdinalIgnoreCase);
            else if (MermaidText.TryKeyword(line, "axis", out rest))
            {
                foreach (var axis in MermaidText.SplitList(rest, maxCount: maxNodes - axes.Count)) axes.Add(MermaidText.ParseIdLabel(axis));
            }
            else if (MermaidText.TryKeyword(line, "curve", out rest))
            {
                // The values may be spread over lines
                int last = i;
                while (!doc.Lines[last].Contains('}') && last + 1 < doc.Lines.Count) last++;
                if (rest.Contains('{') && doc.Lines[last].Contains('}'))
                {
                    rest = string.Join(' ', [rest, .. doc.Lines.Skip(i + 1).Take(last - i)]);
                    i = last;
                }
                foreach (var curve in MermaidText.SplitList(rest, maxCount: maxNodes - raw.Count))
                {
                    int open = curve.IndexOf('{'), close = curve.LastIndexOf('}');
                    if (open >= 0 && close > open) raw.Add((MermaidText.ParseIdLabel(curve[..open]).Label, curve[(open + 1)..close]));
                }
            }
        }

        if (axes.Count < 3) return svg.Build(280, 140, doc.AccTitle ?? title, doc.AccDescr);

        // Axes may be declared after the curves, so values are matched to them here
        var axisIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int a = 0; a < axes.Count; a++) axisIndex.TryAdd(axes[a].Id, a);
        var curves = raw.ConvertAll(c => (c.Label, Values: ParseValues(c.Values, axisIndex, axes.Count, min)));
        double max = givenMax ?? double.MinValue;
        if (givenMax is null)
        {
            foreach (var c in curves) foreach (double v in c.Values) max = Math.Max(max, v);
        }
        if (max <= min) max = min + 1;

        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(title) ? 0 : 30);
        var labels = axes.ConvertAll(a => SvgBuilder.WrapText(a.Label, LabelSize, 130));
        // Room for the axis labels on each side, measured from the center
        double leftW = Radius, rightW = Radius, upH = Radius, downH = Radius;
        for (int a = 0; a < axes.Count; a++)
        {
            var (x, y, w, h) = LabelBox(a);
            (leftW, rightW) = (Math.Max(leftW, -x), Math.Max(rightW, x + w));
            (upH, downH) = (Math.Max(upH, -y), Math.Max(downH, y + h));
        }

        var legend = showLegend ? curves.ConvertAll(c => SvgBuilder.WrapText(c.Label, LabelSize, 200)) : [];
        double legendW = 0, legendH = 0;
        foreach (var text in legend)
        {
            var (w, h) = SvgBuilder.MeasureMultiline(text, LabelSize);
            legendW = Math.Max(legendW, w + 18);
            legendH += h + 6;
        }
        double cx = pad + leftW, cy = topY + upH;
        double legendX = cx + rightW + 28;
        double canvasW = Math.Max((legend.Count > 0 ? legendX + legendW : cx + rightW) + pad, SvgBuilder.MeasureText(title, svg.FontSize + 3) + pad * 2);
        double canvasH = Math.Max(cy + downH, topY + legendH) + pad;
        svg.Title(canvasW, pad + 6, title);

        var shape = new (double X, double Y)[axes.Count];
        for (int ring = 1; ring <= rings; ring++)
        {
            double r = Radius * ring / rings;
            if (circles)
            {
                svg.Circle(cx, cy, r, "none", svg.Palette.ClusterBorderHex, 0.9);
                continue;
            }
            for (int a = 0; a < shape.Length; a++) shape[a] = At(a, r);
            svg.Polygon(shape, "none", svg.Palette.ClusterBorderHex, 0.9);
        }
        for (int a = 0; a < axes.Count; a++)
        {
            var (x, y) = At(a, Radius);
            svg.Line(cx, cy, x, y, svg.Palette.ClusterBorderHex, 0.9);
        }

        double legendY = topY;
        for (int c = 0; c < curves.Count; c++)
        {
            string color = svg.Palette.SeriesColor(c);
            for (int a = 0; a < shape.Length; a++) shape[a] = At(a, Radius * Math.Clamp((curves[c].Values[a] - min) / (max - min), 0, 1));
            svg.Polygon(shape, color, color, 2.0, 0.22);
            foreach (var (x, y) in shape) svg.Circle(x, y, 3.5, color, svg.Palette.BackgroundHex, 1.2);

            if (legend.Count == 0) continue;
            double h = SvgBuilder.MeasureMultiline(legend[c], LabelSize).Height;
            svg.Rect(legendX, legendY + h * 0.5 - 5, 10, 10, color, null, 0, 2);
            svg.MultilineText(legendX + 18, legendY + h * 0.5, legend[c], LabelSize, svg.Palette.TextHex, "start");
            legendY += h + 6;
        }
        // Scale along the first axis, then the axis names on top of everything
        for (int ring = 1; ring <= rings; ring++)
        {
            svg.Text(cx + 4, cy - Radius * ring / rings + 6, (min + (max - min) * ring / rings).ToString("0.##", CultureInfo.InvariantCulture), 9, svg.Palette.MutedHex, "start", "500");
        }
        for (int a = 0; a < axes.Count; a++)
        {
            var (x, y, w, h) = LabelBox(a);
            svg.MultilineText(cx + x + w * 0.5, cy + y + h * 0.5, labels[a], LabelSize, svg.Palette.TextHex, "middle", "600");
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);

        double Angle(int axis) => -Math.PI * 0.5 + axis * Math.PI * 2 / axes.Count;
        (double X, double Y) At(int axis, double r) => (cx + r * Math.Cos(Angle(axis)), cy + r * Math.Sin(Angle(axis)));

        // The box touches a circle around the chart with the side or corner that faces it. Relative to the center
        (double X, double Y, double W, double H) LabelBox(int axis)
        {
            var (w, h) = SvgBuilder.MeasureMultiline(labels[axis], LabelSize);
            double cos = Math.Cos(Angle(axis)), sin = Math.Sin(Angle(axis));
            return ((Radius + 10) * cos + (cos - 1) * w * 0.5, (Radius + 10) * sin + (sin - 1) * h * 0.5, w, h);
        }
    }

    /// <summary>Values in axis order, or named as in <c>{ math: 85, art: 90 }</c>. Missing ones are at the minimum.</summary>
    private static double[] ParseValues(string text, Dictionary<string, int> axisIndex, int count, double min)
    {
        var values = new double[count];
        Array.Fill(values, min);
        int next = 0;
        foreach (var token in MermaidText.SplitList(text, maxCount: count * 2))
        {
            int colon = token.LastIndexOf(':');
            int at = next++;
            if (colon >= 0 && !axisIndex.TryGetValue(MermaidPreprocessor.Unquote(token[..colon].Trim()), out at)) continue;
            if (at < count && MermaidText.TryNumber(token.AsSpan(colon + 1), out double v)) values[at] = v;
        }
        return values;
    }
}
