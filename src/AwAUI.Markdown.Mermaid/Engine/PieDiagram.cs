using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal static class PieDiagram
{
    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        bool showData = doc.HeaderLine.Contains("showData", StringComparison.OrdinalIgnoreCase);
        var titleIdx = doc.HeaderLine.IndexOf("title ", StringComparison.OrdinalIgnoreCase);
        if (titleIdx >= 0) title = MermaidText.CleanLabel(doc.HeaderLine[(titleIdx + 6)..]);

        var slices = new List<(string Label, double Value)>();
        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) { title = MermaidText.CleanLabel(rest); continue; }
            if (line.Equals("showData", StringComparison.OrdinalIgnoreCase)) { showData = true; continue; }
            int colon = line.LastIndexOf(':');
            if (colon <= 0) continue;
            string label = MermaidText.CleanLabel(line[..colon]);
            if (slices.Count < svg.Options.Limits.MaxNodes && MermaidText.TryNumber(line.AsSpan(colon + 1), out double v) && v > 0)
            {
                slices.Add((label, v));
            }
        }

        if (slices.Count == 0) return svg.Build(260, 120, doc.AccTitle ?? title, doc.AccDescr);

        double total = slices.Sum(s => s.Value);
        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(title) ? 0 : 28);
        double radius = 110;
        double cx = pad + radius + 12;
        double cy = topY + radius + 12;

        const double legendSize = 12.5, legendGap = 8;
        var legend = slices.ConvertAll(slice => SvgBuilder.WrapText(showData ? $"{slice.Label} ({slice.Value.ToString("0.##", CultureInfo.InvariantCulture)})" : slice.Label, legendSize, 260));
        double legendW = 0, legendH = -legendGap;
        foreach (var text in legend)
        {
            var (w, h) = SvgBuilder.MeasureMultiline(text, legendSize);
            legendW = Math.Max(legendW, w);
            legendH += h + legendGap;
        }
        double legendX = cx + radius + 36;
        double canvasW = Math.Max(legendX + 18 + legendW + pad, SvgBuilder.MeasureText(title, svg.FontSize + 3) + pad * 2);
        double bodyH = Math.Max(radius * 2 + 24, legendH);
        double canvasH = topY + bodyH + pad;
        cy = topY + bodyH * 0.5;
        double legendY = topY + (bodyH - legendH) * 0.5;

        svg.Title(canvasW, pad + 6, title);

        double angle = -Math.PI * 0.5;
        for (int i = 0; i < slices.Count; i++)
        {
            var (label, val) = slices[i];
            double frac = val / total;
            double sweep = frac * Math.PI * 2.0;
            string color = svg.Palette.SeriesColor(i);

            if (slices.Count == 1)
            {
                svg.Circle(cx, cy, radius, color, svg.Palette.BackgroundHex, 2);
            }
            else
            {
                double x1 = cx + radius * Math.Cos(angle);
                double y1 = cy + radius * Math.Sin(angle);
                double endAngle = angle + sweep;
                double x2 = cx + radius * Math.Cos(endAngle);
                double y2 = cy + radius * Math.Sin(endAngle);
                int largeArc = sweep > Math.PI ? 1 : 0;
                string d = $"M {SvgBuilder.F(cx)} {SvgBuilder.F(cy)} L {SvgBuilder.F(x1)} {SvgBuilder.F(y1)} A {SvgBuilder.F(radius)} {SvgBuilder.F(radius)} 0 {largeArc} 1 {SvgBuilder.F(x2)} {SvgBuilder.F(y2)} Z";
                svg.Path(d, color, svg.Palette.BackgroundHex, 1.8);
            }

            if (frac >= 0.06)
            {
                double mid = angle + sweep * 0.5;
                double lx = cx + radius * 0.64 * Math.Cos(mid);
                double ly = slices.Count == 1 ? cy : cy + radius * 0.64 * Math.Sin(mid);
                svg.Text(lx, ly, $"{Math.Round(frac * 100)}%", 12, "#ffffff", "middle", "700");
            }

            double rowH = SvgBuilder.MeasureMultiline(legend[i], legendSize).Height;
            svg.Rect(legendX, legendY + rowH * 0.5 - 6, 12, 12, color, null, 0, 3);
            svg.MultilineText(legendX + 18, legendY + rowH * 0.5, legend[i], legendSize, svg.Palette.TextHex, "start");
            legendY += rowH + legendGap;

            angle += sweep;
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);
    }
}
