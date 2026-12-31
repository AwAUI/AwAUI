namespace StreamMark.Mermaid.Engine;

internal static class MindmapDiagram
{
    private sealed class MindNode
    {
        public required string Label { get; set; }
        public FlowchartNodeShape Shape { get; init; } = FlowchartNodeShape.Rounded;
        public int Indent { get; init; }
        public List<MindNode> Children { get; } = [];
        public double Width { get; set; }
        public double Height { get; set; }
        public double SubtreeHeight { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public int BranchIndex { get; set; }
        public string? Class { get; set; }
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        MindNode? root = null;
        var stack = new Stack<MindNode>();
        var styles = new DiagramStyles();
        int count = 0;

        for (int i = 1; i < doc.RawIndentedLines.Count; i++)
        {
            var raw = doc.RawIndentedLines[i];
            var trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("::icon(", StringComparison.OrdinalIgnoreCase)) continue;
            // On a line of its own a class belongs to the node above
            if (trimmed.StartsWith(":::", StringComparison.Ordinal))
            {
                if (stack.Count > 0) stack.Peek().Class = trimmed[3..].Trim();
                continue;
            }
            if (root is not null && styles.TryParse(trimmed)) continue;
            if (count++ >= svg.Options.Limits.MaxNodes) break;
            // A quoted label may contain line breaks
            for (int last = i; last + 1 < doc.RawIndentedLines.Count && last - i < 20 && trimmed.AsSpan().Count('"') % 2 != 0;)
            {
                trimmed += "\n" + doc.RawIndentedLines[++last].Trim();
                if (trimmed.AsSpan().Count('"') % 2 == 0) i = last;
            }
            string? cssClass = null;
            int css = trimmed.LastIndexOf(":::", StringComparison.Ordinal);
            if (css > 0 && !trimmed.AsSpan(css).ContainsAny('"', ']', ')'))
            {
                cssClass = trimmed[(css + 3)..].Trim();
                trimmed = trimmed[..css].TrimEnd();
            }
            int indent = MermaidPreprocessor.LeadingIndent(raw);
            var (label, shape) = ParseMindLabel(trimmed);
            var node = new MindNode { Label = label, Shape = shape, Indent = indent, Class = cssClass };

            if (root is null)
            {
                root = node;
                stack.Push(node);
            }
            else
            {
                while (stack.Count > 1 && stack.Peek().Indent >= indent) stack.Pop();
                stack.Peek().Children.Add(node);
                stack.Push(node);
            }
        }

        if (root is null) return svg.Build(240, 100, doc.AccTitle ?? doc.Title, doc.AccDescr);

        // Assign branch colors
        for (int b = 0; b < root.Children.Count; b++)
        {
            void Mark(MindNode n, int idx)
            {
                n.BranchIndex = idx;
                foreach (var c in n.Children) Mark(c, idx);
            }
            Mark(root.Children[b], b);
        }

        // Measure sizes
        double vGap = 14;
        double hGap = 42;
        void Measure(MindNode n, int depth)
        {
            double fs = depth == 0 ? svg.FontSize + 1 : Math.Max(12, svg.FontSize - (depth > 1 ? 1 : 0));
            n.Label = SvgBuilder.WrapText(n.Label, fs, 200);
            var (tw, th) = SvgBuilder.MeasureMultiline(n.Label, fs);
            n.Width = Math.Max(depth == 0 ? 100 : 64, tw + (n.Shape == FlowchartNodeShape.Hexagon ? 44 : 28));
            n.Height = Math.Max(34, th + 16);
            if (n.Shape == FlowchartNodeShape.Circle) n.Width = n.Height = Math.Max(n.Width, n.Height);
            if (n.Shape is FlowchartNodeShape.DoubleCircle or FlowchartNodeShape.Note) (n.Width, n.Height) = (n.Width + 20, n.Height + 16);
            if (n.Children.Count == 0)
            {
                n.SubtreeHeight = n.Height;
            }
            else
            {
                double sum = 0;
                foreach (var c in n.Children)
                {
                    Measure(c, depth + 1);
                    sum += c.SubtreeHeight;
                }
                sum += (n.Children.Count - 1) * vGap;
                n.SubtreeHeight = Math.Max(n.Height, sum);
            }
        }
        Measure(root, 0);

        // Split top-level children left/right for balanced mindmap
        var rightKids = new List<MindNode>();
        var leftKids = new List<MindNode>();
        double rightLoad = 0, leftLoad = 0;
        foreach (var child in root.Children)
        {
            bool toRight = rightLoad <= leftLoad;
            (toRight ? rightKids : leftKids).Add(child);
            if (toRight) rightLoad += child.SubtreeHeight + vGap;
            else leftLoad += child.SubtreeHeight + vGap;
        }

        double maxRightW = 0;
        double maxLeftW = 0;
        double MeasureDepthW(MindNode n) => n.Children.Count == 0 ? n.Width : n.Width + hGap + n.Children.Max(MeasureDepthW);
        if (rightKids.Count > 0) maxRightW = hGap + rightKids.Max(MeasureDepthW);
        if (leftKids.Count > 0) maxLeftW = hGap + leftKids.Max(MeasureDepthW);

        double rightH = rightKids.Count > 0 ? rightKids.Sum(c => c.SubtreeHeight) + (rightKids.Count - 1) * vGap : root.Height;
        double leftH = leftKids.Count > 0 ? leftKids.Sum(c => c.SubtreeHeight) + (leftKids.Count - 1) * vGap : root.Height;
        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(doc.Title) ? 0 : 28);
        double totalH = Math.Max(root.Height, Math.Max(rightH, leftH)) + topY + pad;
        double canvasW = pad * 2 + maxLeftW + root.Width + maxRightW;

        root.X = pad + maxLeftW;
        root.Y = topY + (totalH - topY - pad - root.Height) * 0.5;

        void LayoutSide(List<MindNode> list, double anchorX, double sideH, bool isRight)
        {
            double cy = topY + (totalH - topY - pad - sideH) * 0.5;
            foreach (var c in list)
            {
                PlaceSubtree(c, anchorX, cy, isRight);
                cy += c.SubtreeHeight + vGap;
            }
        }

        void PlaceSubtree(MindNode n, double startX, double startY, bool isRight)
        {
            n.X = isRight ? startX : startX - n.Width;
            n.Y = startY + (n.SubtreeHeight - n.Height) * 0.5;
            if (n.Children.Count == 0) return;

            double kidsH = n.Children.Sum(k => k.SubtreeHeight) + (n.Children.Count - 1) * vGap;
            double cy = startY + (n.SubtreeHeight - kidsH) * 0.5;
            double nextX = isRight ? n.X + n.Width + hGap : n.X - hGap;
            foreach (var k in n.Children)
            {
                PlaceSubtree(k, nextX, cy, isRight);
                cy += k.SubtreeHeight + vGap;
            }
        }

        LayoutSide(rightKids, root.X + root.Width + hGap, rightH, isRight: true);
        LayoutSide(leftKids, root.X - hGap, leftH, isRight: false);

        svg.Title(canvasW, pad + 6, doc.Title);

        void DrawTree(MindNode n, int depth)
        {
            foreach (var c in n.Children)
            {
                bool isRight = c.X >= n.X;
                double x1 = isRight ? n.X + n.Width : n.X;
                double y1 = n.Y + n.Height * 0.5;
                double x2 = isRight ? c.X : c.X + c.Width;
                double y2 = c.Y + c.Height * 0.5;
                double mx = (x1 + x2) * 0.5;
                string col = svg.Palette.SeriesColor(c.BranchIndex);
                svg.Path($"M {SvgBuilder.F(x1)} {SvgBuilder.F(y1)} C {SvgBuilder.F(mx)} {SvgBuilder.F(y1)}, {SvgBuilder.F(mx)} {SvgBuilder.F(y2)}, {SvgBuilder.F(x2)} {SvgBuilder.F(y2)}", "none", col, depth == 0 ? 2.4 : 1.6);
                DrawTree(c, depth + 1);
            }

            string stroke = depth == 0 ? svg.Palette.AccentHex : svg.Palette.SeriesColor(n.BranchIndex);
            string fill = depth == 0 ? svg.Palette.AccentHex : svg.Palette.NodeFillHex;
            var style = new ShapeStyle { Fill = fill, Stroke = stroke, Text = depth == 0 ? "#ffffff" : svg.Palette.TextHex, StrokeWidth = depth == 0 ? 2 : 1.5 };
            if (n.Class is not null)
            {
                styles.Assign(n.Class, n.Class);
                styles.Apply(n.Class, ref style, useDefault: false);
            }
            if (n.Shape == FlowchartNodeShape.DoubleCircle) DrawBang(svg, n, style);
            else if (n.Shape == FlowchartNodeShape.Note) DrawCloud(svg, n, style);
            else svg.DrawNodeShape(n.Shape, n.X, n.Y, n.Width, n.Height, style.Fill, style.Stroke, style.StrokeWidth, style.Dash);
            svg.MultilineText(n.X + n.Width * 0.5, n.Y + n.Height * 0.5, n.Label, depth == 0 ? svg.FontSize + 0.5 : svg.FontSize - 0.5, style.Text, "middle", depth == 0 ? "700" : "500");
        }

        DrawTree(root, 0);
        return svg.Build(canvasW, totalH, doc.AccTitle ?? doc.Title, doc.AccDescr);
    }

    /// <summary><c>id))Bang((</c></summary>
    private static void DrawBang(SvgBuilder svg, MindNode n, ShapeStyle style)
    {
        const int spikes = 18;
        var points = new (double X, double Y)[spikes * 2];
        for (int i = 0; i < points.Length; i++)
        {
            double angle = i * Math.PI / spikes, reach = i % 2 == 0 ? 0.5 : 0.42;
            // A superellipse stays close to the text box, so the spikes do not eat into the label
            double c = Math.Cos(angle), s = Math.Sin(angle), round = Math.Pow(c * c * c * c + s * s * s * s, -0.25);
            points[i] = (n.X + n.Width * (0.5 + reach * c * round), n.Y + n.Height * (0.5 + reach * s * round));
        }
        svg.Polygon(points, style.Fill, style.Stroke, style.StrokeWidth);
    }

    /// <summary><c>id)Cloud(</c></summary>
    private static void DrawCloud(SvgBuilder svg, MindNode n, ShapeStyle style)
    {
        const double inset = 7;
        double x = n.X + inset, y = n.Y + inset, w = n.Width - inset * 2, h = n.Height - inset * 2;
        int across = Math.Max(2, (int)Math.Round(w / 26)), down = Math.Max(1, (int)Math.Round(h / 22));
        double stepX = w / across, stepY = h / down;
        var path = new System.Text.StringBuilder().Append($"M {SvgBuilder.F(x)} {SvgBuilder.F(y)}");
        for (int i = 1; i <= across; i++) Puff(x + i * stepX, y, stepX);
        for (int i = 1; i <= down; i++) Puff(x + w, y + i * stepY, stepY);
        for (int i = across - 1; i >= 0; i--) Puff(x + i * stepX, y + h, stepX);
        for (int i = down - 1; i >= 0; i--) Puff(x, y + i * stepY, stepY);
        svg.Path(path.Append(" Z").ToString(), style.Fill, style.Stroke, style.StrokeWidth);

        void Puff(double toX, double toY, double chord) =>
            path.Append($" A {SvgBuilder.F(chord * 0.6)} {SvgBuilder.F(chord * 0.6)} 0 0 1 {SvgBuilder.F(toX)} {SvgBuilder.F(toY)}");
    }

    // Bang and cloud have no counterpart in flowcharts; the two shapes mindmaps lack stand in for them
    private static readonly (string Open, string Close, FlowchartNodeShape Shape)[] Delimiters =
    [
        ("((", "))", FlowchartNodeShape.Circle),
        ("))", "((", FlowchartNodeShape.DoubleCircle),
        ("{{", "}}", FlowchartNodeShape.Hexagon),
        ("([", "])", FlowchartNodeShape.Stadium),
        ("[", "]", FlowchartNodeShape.Rectangle),
        ("(", ")", FlowchartNodeShape.Rounded),
        (")", "(", FlowchartNodeShape.Note),
    ];

    /// <summary>A label, optionally as <c>id[Label]</c>. The brackets that open first decide, so those in the label are text.</summary>
    private static (string Label, FlowchartNodeShape Shape) ParseMindLabel(string text)
    {
        int open = text.StartsWith('"') ? -1 : text.AsSpan().IndexOfAny("[({)");
        if (open >= 0)
        {
            foreach (var (prefix, suffix, shape) in Delimiters)
            {
                if (string.CompareOrdinal(text, open, prefix, 0, prefix.Length) != 0 || !text.EndsWith(suffix, StringComparison.Ordinal)) continue;
                int start = open + prefix.Length, end = text.Length - suffix.Length;
                if (end > start && MermaidText.CleanLabel(text[start..end]) is { Length: > 0 } label) return (label, shape);
            }
        }
        return (MermaidText.CleanLabel(text), FlowchartNodeShape.Rounded);
    }
}
