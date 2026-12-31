using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal static class PacketDiagram
{
    private const int BitsPerRow = 32;
    private const double BitW = 22;

    /// <summary>The part of a field within one row.</summary>
    private readonly record struct Cell(int Row, int Start, int End, int Field, string Label, double Size);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        var fields = new List<(int Start, int End, string Label)>();
        // Every 32 bits become a row, so an unchecked range would expand into millions of shapes
        long maxBits = svg.Options.Limits.MaxNodes * (long)BitsPerRow;
        int nextBit = 0;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) { title = MermaidText.CleanLabel(rest); continue; }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string range = line[..colon].Trim();
            string label = MermaidText.CleanLabel(line[(colon + 1)..]);

            if (range.StartsWith('+') && int.TryParse(range[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int bits) && bits > 0)
            {
                if (nextBit + (long)bits > maxBits) continue;
                fields.Add((nextBit, nextBit + bits - 1, label));
                nextBit += bits;
            }
            else if (range.Contains('-'))
            {
                var p = range.Split('-');
                if (p.Length == 2
                    && int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)
                    && int.TryParse(p[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int e) && e >= s)
                {
                    if (e >= maxBits) continue;
                    fields.Add((s, e, label));
                    nextBit = e + 1;
                }
            }
            else if (int.TryParse(range, NumberStyles.Integer, CultureInfo.InvariantCulture, out int single) && single >= 0)
            {
                if (single >= maxBits) continue;
                fields.Add((single, single, label));
                nextBit = single + 1;
            }
        }

        if (fields.Count == 0) return svg.Build(320, 100, doc.AccTitle ?? title, doc.AccDescr);

        int rows = fields.Max(f => f.End) / BitsPerRow + 1;
        List<Cell> cells = [with(capacity: fields.Count + rows)];
        var rowHeights = new double[rows];
        Array.Fill(rowHeights, 34);
        for (int f = 0; f < fields.Count; f++)
        {
            var (start, end, label) = fields[f];
            for (int bit = start; bit <= end;)
            {
                int row = bit / BitsPerRow, last = Math.Min(end, (row + 1) * BitsPerRow - 1);
                double width = (last - bit + 1) * BitW;
                // Flags are one bit wide: a smaller size and more lines rather than text running into the neighbors
                double size = width >= SvgBuilder.MeasureText(label, 11.5) + 8 ? 11.5 : width < 60 ? 9 : 10.5;
                string text = SvgBuilder.WrapText(label, size, width - 2);
                rowHeights[row] = Math.Max(rowHeights[row], SvgBuilder.MeasureMultiline(text, size, 1.2).Height + 12);
                cells.Add(new Cell(row, bit, last, f, text, size));
                bit = last + 1;
            }
        }

        double pad = svg.Options.Padding;
        const double numbersH = 16;
        double y = pad + (string.IsNullOrWhiteSpace(title) ? 0 : 30) + numbersH;
        var rowY = new double[rows];
        for (int row = 0; row < rows; row++)
        {
            rowY[row] = y;
            y += rowHeights[row] + numbersH + 2;
        }
        double canvasW = pad * 2 + BitsPerRow * BitW;
        svg.Title(canvasW, pad + 6, title);

        foreach (var cell in cells)
        {
            string color = svg.Palette.SeriesColor(cell.Field);
            double x = pad + cell.Start % BitsPerRow * BitW, w = (cell.End - cell.Start + 1) * BitW, h = rowHeights[cell.Row], top = rowY[cell.Row];
            svg.Rect(x, top, w, h, svg.Palette.NodeFillHex, color, 1.4, 3);
            svg.Rect(x, top, w, 4, color, null, 0, 1);
            svg.MultilineText(x + w * 0.5, top + h * 0.5 + 2, cell.Label, cell.Size, svg.Palette.TextHex, "middle", "500", 1.2);

            if (cell.Start == cell.End)
            {
                Number(x + w * 0.5, cell.Start, "middle");
                continue;
            }
            Number(x + 1, cell.Start, "start");
            Number(x + w - 1, cell.End, "end");

            void Number(double at, int bit, string anchor) =>
                svg.Text(at, top - 7, bit.ToString(CultureInfo.InvariantCulture), 9, svg.Palette.MutedHex, anchor, "500", svg.MonoFontFamily);
        }

        return svg.Build(canvasW, y - numbersH - 2 + pad, doc.AccTitle ?? title, doc.AccDescr);
    }
}
