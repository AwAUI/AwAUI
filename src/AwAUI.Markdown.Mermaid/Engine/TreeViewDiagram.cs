namespace StreamMark.Mermaid.Engine;

internal static class TreeViewDiagram
{
    private sealed record TreeRow(string Label, int Depth, bool HasChildren);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        var rawItems = new List<(string Label, int Indent)>();
        for (int i = 1; i < doc.RawIndentedLines.Count; i++)
        {
            var raw = doc.RawIndentedLines[i];
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;
            if (MermaidText.TryKeyword(trimmed, "title", out var rest) && rest.Length > 0 && rawItems.Count == 0) { title = MermaidText.CleanLabel(rest); continue; }
            if (rawItems.Count >= svg.Options.Limits.MaxNodes) break;
            rawItems.Add((MermaidText.CleanLabel(trimmed), MermaidPreprocessor.LeadingIndent(raw)));
        }

        if (rawItems.Count == 0) return svg.Build(260, 100, doc.AccTitle ?? title, doc.AccDescr);

        // Normalize indentation levels
        var indentStack = new List<int>();
        var rows = new List<TreeRow>(rawItems.Count);
        for (int i = 0; i < rawItems.Count; i++)
        {
            int ind = rawItems[i].Indent;
            while (indentStack.Count > 0 && indentStack[^1] >= ind) indentStack.RemoveAt(indentStack.Count - 1);
            int depth = indentStack.Count;
            indentStack.Add(ind);
            bool hasChild = rawItems[i].Label.EndsWith('/') || (i + 1 < rawItems.Count && rawItems[i + 1].Indent > ind);
            rows.Add(new TreeRow(rawItems[i].Label, depth, hasChild));
        }

        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(title) ? 4 : 30);
        double rowH = 26;
        double indentStep = 24;
        double maxW = rows.Max(r => r.Depth * indentStep + 34 + SvgBuilder.MeasureText(r.Label, 13));
        double canvasW = Math.Max(260, pad * 2 + maxW + 16);
        double canvasH = topY + rows.Count * rowH + pad;

        svg.Title(canvasW, pad + 6, title);

        var lastYAtDepth = new Dictionary<int, double>();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            double x = pad + r.Depth * indentStep;
            double cy = topY + i * rowH + rowH * 0.5;

            if (r.Depth > 0 && lastYAtDepth.TryGetValue(r.Depth - 1, out double parentY))
            {
                double px = pad + (r.Depth - 1) * indentStep + 7;
                svg.Line(px, parentY + 7, px, cy, svg.Palette.ClusterBorderHex, 1.2);
                svg.Line(px, cy, x - 2, cy, svg.Palette.ClusterBorderHex, 1.2);
            }

            if (r.HasChildren)
            {
                svg.Rect(x, cy - 6, 14, 12, svg.Palette.AccentHex, null, 0, 2.5, null, 0.85);
            }
            else
            {
                svg.Circle(x + 7, cy, 4, svg.Palette.NodeBorderHex, null, 0);
            }
            svg.Text(x + 22, cy, r.Label, 13, svg.Palette.TextHex, "start", r.HasChildren ? "600" : "400", svg.MonoFontFamily);
            lastYAtDepth[r.Depth] = cy;
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);
    }
}
