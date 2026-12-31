using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal static class TreemapDiagram
{
    private const double LabelSize = 11.5;
    private const double HeaderH = 22;

    private sealed class TmNode
    {
        public required string Label { get; init; }
        public required int Indent { get; init; }
        public string? Class { get; init; }
        public double Value { get; init; }
        public double Total { get; set; }
        public List<TmNode> Children { get; } = [];
    }

    private readonly record struct Area(double X, double Y, double W, double H);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        List<TmNode> roots = [], all = [];
        var stack = new Stack<TmNode>();
        var styles = new DiagramStyles();

        for (int i = 1; i < doc.RawIndentedLines.Count && all.Count < svg.Options.Limits.MaxNodes; i++)
        {
            var raw = doc.RawIndentedLines[i];
            var line = raw.Trim();
            if (line.Length == 0 || styles.TryParse(line)) continue;
            if (MermaidText.TryKeyword(line, "title", out var rest)) { title = MermaidText.CleanLabel(rest); continue; }
            int indent = MermaidPreprocessor.LeadingIndent(raw);
            var node = ParseNode(line, indent);
            while (stack.Count > 0 && stack.Peek().Indent >= indent) stack.Pop();
            (stack.Count == 0 ? roots : stack.Peek().Children).Add(node);
            stack.Push(node);
            all.Add(node);
        }
        if (roots.Count == 0) return svg.Build(320, 140, doc.AccTitle ?? title, doc.AccDescr);

        // Children come after their parent, so going backwards sums from the leaves up
        for (int i = all.Count - 1; i >= 0; i--)
        {
            var node = all[i];
            node.Total = 0;
            foreach (var child in node.Children) node.Total += child.Total;
            if (node.Children.Count == 0) node.Total = Math.Max(1e-6, node.Value);
            node.Children.Sort(static (a, b) => b.Total.CompareTo(a.Total));
        }
        roots.Sort(static (a, b) => b.Total.CompareTo(a.Total));

        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(title) ? 0 : 28);
        double w = Math.Clamp(420 + all.Count * 6, 520, 1100), h = w * 0.6;
        svg.Title(w + pad * 2, pad + 6, title);
        Draw(roots, new Area(pad, topY, w, h), -1);
        return svg.Build(w + pad * 2, topY + h + pad, doc.AccTitle ?? title, doc.AccDescr);

        void Draw(List<TmNode> items, Area area, int seed)
        {
            var places = new Area[items.Count];
            Squarify(items, area, places);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var (x, y, iw, ih) = places[i];
                (x, y, iw, ih) = (x + 1.5, y + 1.5, iw - 3, ih - 3);
                if (iw < 1 || ih < 1) continue;
                int color = seed < 0 ? i : seed;
                string hue = svg.Palette.SeriesColor(color);
                bool isLeaf = item.Children.Count == 0;
                var style = new ShapeStyle { Fill = hue, Stroke = isLeaf ? svg.Palette.BackgroundHex : hue, Text = isLeaf ? "#ffffff" : svg.Palette.TextHex, StrokeWidth = 1.3 };
                bool styled = false;
                if (item.Class is not null)
                {
                    styles.Assign(item.Class, item.Class);
                    styled = styles.Apply(item.Class, ref style, useDefault: false);
                }
                svg.Rect(x, y, iw, ih, style.Fill, style.Stroke, style.StrokeWidth, Math.Min(4, Math.Min(iw, ih) * 0.2), style.Dash, styled ? 1 : isLeaf ? 0.78 : 0.16);
                string value = item.Total.ToString("#,0.##", CultureInfo.InvariantCulture);
                if (isLeaf)
                {
                    LeafText(item, value, x, y, iw, ih, style.Text);
                    continue;
                }
                bool header = ih > HeaderH + 14 && iw > 30;
                if (header)
                {
                    double valueW = SvgBuilder.MeasureText(value, 10.5);
                    bool both = iw > SvgBuilder.MeasureText(item.Label, LabelSize) + valueW + 26;
                    svg.Text(x + 8, y + HeaderH * 0.5 + 1, Fit(item.Label, LabelSize, iw - 14), LabelSize, style.Text, "start", "700");
                    if (both) svg.Text(x + iw - 8, y + HeaderH * 0.5 + 1, value, 10.5, styled ? style.Text : svg.Palette.MutedHex, "end", "500");
                }
                double head = header ? HeaderH : 3;
                Draw(item.Children, new Area(x + 3, y + head, Math.Max(0, iw - 6), Math.Max(0, ih - head - 3)), color);
            }
        }

        void LeafText(TmNode item, string value, double x, double y, double w, double h, string color)
        {
            double cx = x + w * 0.5, cy = y + h * 0.5;
            // As much as fits: wrapped label with value, label alone, a smaller label, then nothing
            ReadOnlySpan<(double Size, bool WithValue)> options = [(LabelSize, true), (LabelSize, false), (9, false)];
            foreach (var (size, withValue) in options)
            {
                string text = SvgBuilder.WrapText(item.Label, size, w - 8);
                var (tw, th) = SvgBuilder.MeasureMultiline(text, size);
                if (tw > w - 6 || th + (withValue ? 15 : 0) > h - 4 || BreaksWords(text, item.Label)) continue;
                svg.MultilineText(cx, cy - (withValue ? 7 : 0), text, size, color, "middle", "600");
                if (withValue) svg.Text(cx, cy + th * 0.5 + 1, value, 10.5, color, "middle", "500");
                return;
            }
            if (h > 14 && w > 30) svg.Text(cx, cy, Fit(item.Label, 9, w - 6), 9, color, "middle", "600");
        }
    }

    /// <summary>Whether wrapping had to cut a word, which leaves more line breaks than there were blanks.</summary>
    private static bool BreaksWords(string wrapped, string label) =>
        wrapped.Contains('\n') && wrapped.AsSpan().Count('\n') > label.AsSpan().Count(' ') + label.AsSpan().Count('\n') && !label.AsSpan().ContainsAnyInRange('\u2E80', '\u9FFF');

    private static string Fit(string label, double size, double width)
    {
        if (SvgBuilder.MeasureText(label, size) <= width) return label;
        string line = SvgBuilder.WrapText(label.ReplaceLineEndings(" "), size, width - size * 0.9);
        int end = line.IndexOf('\n');
        return (end < 0 ? line : line[..end]) + "…";
    }

    /// <summary><c>"Label": 12:::class</c></summary>
    private static TmNode ParseNode(string line, int indent)
    {
        string? cssClass = null;
        int quoteEnd = line.StartsWith('"') ? line.IndexOf('"', 1) : -1;
        int css = line.LastIndexOf(":::", StringComparison.Ordinal);
        if (css > quoteEnd && css > 0)
        {
            cssClass = line[(css + 3)..].Trim();
            line = line[..css].TrimEnd();
        }
        int split = line.LastIndexOfAny([':', ',']);
        double value = 0;
        if (split > quoteEnd && split > 0 && MermaidText.TryNumber(line.AsSpan(split + 1), out double parsed))
        {
            value = parsed;
            line = line[..split];
        }
        return new TmNode { Label = MermaidText.CleanLabel(line), Indent = indent, Class = cssClass, Value = value };
    }

    /// <summary>Squarified layout: fills the shorter side row by row and closes a row before its rectangles get narrower again.</summary>
    private static void Squarify(List<TmNode> items, Area area, Area[] places)
    {
        double total = 0;
        foreach (var item in items) total += item.Total;
        double scale = Math.Max(0, area.W) * Math.Max(0, area.H) / total;
        for (int start = 0; start < items.Count;)
        {
            double side = Math.Min(area.W, area.H);
            double sum = 0, worst = double.MaxValue, largest = items[start].Total * scale;
            int end = start;
            while (end < items.Count)
            {
                double next = items[end].Total * scale, candidate = sum + next;
                double ratio = side <= 0 ? 1 : Math.Max(side * side * largest / (candidate * candidate), candidate * candidate / (side * side * next));
                if (end > start && ratio > worst) break;
                (sum, worst) = (candidate, ratio);
                end++;
            }
            double thickness = side > 0 ? sum / side : 0, at = 0;
            bool column = area.W >= area.H;
            for (int i = start; i < end; i++)
            {
                double length = sum > 0 ? side * (items[i].Total * scale / sum) : 0;
                places[i] = column ? new Area(area.X, area.Y + at, thickness, length) : new Area(area.X + at, area.Y, length, thickness);
                at += length;
            }
            area = column ? area with { X = area.X + thickness, W = Math.Max(0, area.W - thickness) } : area with { Y = area.Y + thickness, H = Math.Max(0, area.H - thickness) };
            start = end;
        }
    }
}
