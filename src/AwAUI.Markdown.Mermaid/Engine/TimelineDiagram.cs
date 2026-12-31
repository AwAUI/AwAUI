namespace StreamMark.Mermaid.Engine;

internal static class TimelineDiagram
{
    private sealed class PeriodItem
    {
        public required string Period { get; set; }
        public required string Section { get; init; }
        public List<string> Events { get; } = [];
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        string section = string.Empty;
        var periods = new List<PeriodItem>();
        PeriodItem? current = null;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (line.StartsWith("title ", StringComparison.OrdinalIgnoreCase)) { title = line[6..].Trim(); continue; }
            if (line.StartsWith("section ", StringComparison.OrdinalIgnoreCase)) { section = line[8..].Trim(); continue; }

            if (line.StartsWith(':'))
            {
                if (current is not null && current.Events.Count < svg.Options.Limits.MaxNodes) current.Events.Add(line[1..].Trim());
                continue;
            }

            var parts = line.Split(':');
            current = new PeriodItem { Period = parts[0].Trim(), Section = section };
            for (int p = 1; p < parts.Length && p <= svg.Options.Limits.MaxNodes; p++)
            {
                var ev = parts[p].Trim();
                if (ev.Length > 0) current.Events.Add(ev);
            }
            periods.Add(current);
        }

        const double colW = 148;
        const double eventGap = 10;
        double EventHeight(string text) => Math.Max(42, SvgBuilder.MeasureMultiline(text, 12).Height + 14);
        double headH = 34;
        foreach (var p in periods)
        {
            p.Period = SvgBuilder.WrapText(p.Period, 13, colW - 14);
            headH = Math.Max(headH, SvgBuilder.MeasureMultiline(p.Period, 13).Height + 14);
            for (int e = 0; e < p.Events.Count; e++) p.Events[e] = SvgBuilder.WrapText(p.Events[e], 12, colW - 16);
        }

        if (periods.Count == 0) return svg.Build(280, 120, doc.AccTitle ?? title, doc.AccDescr);

        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(title) ? 8 : 34);
        double colGap = 16;
        bool hasSections = periods.Any(p => p.Section.Length > 0);
        double sectionY = topY;
        if (hasSections) topY += 26;
        double axisY = topY + headH + 12;
        double canvasW = pad * 2 + periods.Count * (colW + colGap) - colGap;
        double canvasH = axisY + 22 + periods.Max(p => p.Events.Sum(e => EventHeight(e) + eventGap)) + pad;

        svg.Title(canvasW, pad + 6, title);

        string arrow = svg.EnsureArrowMarker(svg.Palette.LineHex, "arrow");
        svg.Line(pad, axisY, canvasW - pad, axisY, svg.Palette.LineHex, 2, null, arrow);

        var secIndexMap = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < periods.Count; i++)
        {
            var p = periods[i];
            if (!secIndexMap.TryGetValue(p.Section, out int sIdx))
            {
                sIdx = secIndexMap.Count;
                secIndexMap[p.Section] = sIdx;
            }
            string col = svg.Palette.SeriesColor(sIdx);
            double x = pad + i * (colW + colGap);
            double cx = x + colW * 0.5;

            if (p.Section.Length > 0 && (i == 0 || periods[i - 1].Section != p.Section))
            {
                int last = i;
                while (last + 1 < periods.Count && periods[last + 1].Section == p.Section) last++;
                double sectionW = (last - i) * (colW + colGap) + colW;
                string name = SvgBuilder.WrapText(p.Section, 12, sectionW - 8);
                int cut = name.IndexOf('\n');
                svg.Text(x + sectionW * 0.5, sectionY + 9, cut < 0 ? name : name[..cut] + "…", 12, svg.Palette.TextHex, "middle", "700");
                svg.Line(x, sectionY + 20, x + sectionW, sectionY + 20, col, 2);
            }
            svg.Rect(x, topY, colW, headH, col, null, 0, 6);
            svg.MultilineText(cx, topY + headH * 0.5, p.Period, 13, "#ffffff", "middle", "700");
            svg.Circle(cx, axisY, 5.5, col, svg.Palette.BackgroundHex, 2);

            double ey = axisY + 22;
            for (int e = 0; e < p.Events.Count; e++)
            {
                double eventH = EventHeight(p.Events[e]);
                svg.Line(cx, e == 0 ? axisY + 6 : ey - eventGap, cx, ey, svg.Palette.LineHex, 1.1, "3,3");
                svg.Rect(x, ey, colW, eventH, svg.Palette.NodeFillHex, col, 1.3, 6);
                svg.MultilineText(cx, ey + eventH * 0.5, p.Events[e], 12, svg.Palette.TextHex, "middle", "500");
                ey += eventH + eventGap;
            }
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);
    }
}
