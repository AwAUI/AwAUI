namespace StreamMark.Mermaid.Engine;

internal static class KanbanDiagram
{
    private sealed class Column
    {
        public required string Title { get; init; }
        public int Indent { get; init; }
        public List<(string Title, string? Meta)> Cards { get; } = [];
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var cols = new List<Column>();
        int? colIndent = null;

        for (int i = 1; i < doc.RawIndentedLines.Count; i++)
        {
            var raw = doc.RawIndentedLines[i];
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;
            int indent = MermaidPreprocessor.LeadingIndent(raw);
            colIndent ??= indent;

            if (indent <= colIndent.Value)
            {
                cols.Add(new Column { Title = StripBrackets(trimmed), Indent = indent });
            }
            else if (cols.Count > 0)
            {
                string? meta = null;
                int atIdx = trimmed.IndexOf("@{", StringComparison.Ordinal);
                string main = atIdx > 0 ? trimmed[..atIdx].Trim() : trimmed;
                if (atIdx > 0)
                {
                    int close = trimmed.LastIndexOf('}');
                    if (close > atIdx) meta = trimmed[(atIdx + 2)..close].Trim();
                }
                cols[^1].Cards.Add((StripBrackets(main), meta));
            }
        }

        if (cols.Count == 0) return svg.Build(280, 120, doc.AccTitle ?? doc.Title, doc.AccDescr);

        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(doc.Title) ? 0 : 28);
        double colW = 196;
        double colGap = 16;
        double cardGap = 10;
        double textW = colW - 38;
        foreach (var col in cols)
        {
            for (int c = 0; c < col.Cards.Count; c++)
            {
                var (cardTitle, meta) = col.Cards[c];
                col.Cards[c] = (SvgBuilder.WrapText(cardTitle, 12, textW), string.IsNullOrEmpty(meta) ? null : SvgBuilder.WrapText(FormatMeta(meta), 10.5, textW));
            }
        }
        double CardHeight((string Title, string? Meta) card) => Math.Max(44, 20
            + SvgBuilder.MeasureMultiline(card.Title, 12).Height
            + (card.Meta is null ? 0 : SvgBuilder.MeasureMultiline(card.Meta, 10.5).Height + 4));
        double colH = 44 + Math.Max(64, cols.Max(c => c.Cards.Sum(card => CardHeight(card) + cardGap))) + 8;
        double canvasW = pad * 2 + cols.Count * (colW + colGap) - colGap;
        double canvasH = topY + colH + pad;

        svg.Title(canvasW, pad + 6, doc.Title);

        for (int i = 0; i < cols.Count; i++)
        {
            var col = cols[i];
            double x = pad + i * (colW + colGap);
            string accent = svg.Palette.SeriesColor(i);
            svg.Rect(x, topY, colW, colH, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2, 8);
            svg.Rect(x, topY, colW, 5, accent, null, 0, 2);
            svg.Text(x + 12, topY + 22, col.Title, 13, svg.Palette.TextHex, "start", "700");
            svg.Text(x + colW - 12, topY + 22, col.Cards.Count.ToString(), 11.5, svg.Palette.MutedHex, "end", "600");

            double cy = topY + 42;
            foreach (var card in col.Cards)
            {
                double cardH = CardHeight(card);
                double titleH = SvgBuilder.MeasureMultiline(card.Title, 12).Height;
                svg.Rect(x + 10, cy, colW - 20, cardH, svg.Palette.NodeFillHex, svg.Palette.NodeBorderHex, 1.1, 6);
                svg.MultilineText(x + 18, card.Meta is null ? cy + cardH * 0.5 : cy + 10 + titleH * 0.5, card.Title, 12, svg.Palette.TextHex, "start", "500");
                if (card.Meta is not null)
                {
                    svg.MultilineText(x + 18, cy + cardH - 10 - SvgBuilder.MeasureMultiline(card.Meta, 10.5).Height * 0.5, card.Meta, 10.5, svg.Palette.MutedHex, "start", "400");
                }
                cy += cardH + cardGap;
            }
        }

        return svg.Build(canvasW, canvasH, doc.AccTitle ?? doc.Title, doc.AccDescr);
    }

    /// <summary><c>assigned: 'knsv', priority: 'High'</c> without the quotes of its values.</summary>
    private static string FormatMeta(string meta) => string.Join(", ", meta.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(pair =>
        pair.IndexOf(':') is > 0 and var colon ? $"{pair[..colon].Trim()}: {MermaidPreprocessor.Unquote(pair[(colon + 1)..].Trim())}" : pair));

    private static string StripBrackets(string s)
    {
        int lb = s.IndexOf('[');
        int rb = s.LastIndexOf(']');
        if (lb >= 0 && rb > lb) return MermaidPreprocessor.Unquote(s[(lb + 1)..rb].Trim());
        return MermaidPreprocessor.Unquote(s);
    }
}
