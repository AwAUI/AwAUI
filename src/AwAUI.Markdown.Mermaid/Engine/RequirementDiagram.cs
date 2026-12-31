namespace StreamMark.Mermaid.Engine;

internal static class RequirementDiagram
{
    private const double RowSize = 12;
    private const double NameSize = 13;

    private sealed class ReqNode
    {
        public required string Name { get; init; }
        public string Kind { get; set; } = "requirement";
        public List<string> Rows { get; } = [];
        public double HeaderH { get; set; }
        public string Title { get; set; } = "";
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var nodes = new Dictionary<string, ReqNode>(StringComparer.Ordinal);
        List<ReqNode> order = [];
        List<LayoutEdge> edges = [];
        var styles = new DiagramStyles();
        var direction = LayoutDirection.TD;
        ReqNode? current = null;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (current is not null)
            {
                bool closes = line.EndsWith('}');
                AddRow(current, closes ? line[..^1] : line);
                if (closes) current = null;
                continue;
            }
            if (MermaidText.TryKeyword(line, "direction", out var rest))
            {
                direction = MermaidText.ParseDirection(rest) ?? direction;
                continue;
            }
            if (TryRelation(line, out var from, out var relation, out var to))
            {
                if (Ensure(from) is { } source && Ensure(to) is { } target && edges.Count < svg.Options.Limits.MaxEdges)
                {
                    edges.Add(new LayoutEdge { SourceId = source.Name, TargetId = target.Name, Label = $"<<{relation}>>" });
                }
                continue;
            }
            int brace = line.IndexOf('{');
            if (brace <= 0)
            {
                styles.TryParse(line);
                continue;
            }

            string head = line[..brace].Trim(), body = line[(brace + 1)..].Trim();
            int space = head.IndexOfAny([' ', '\t']);
            var node = space < 0 ? null : Ensure(head[space..]);
            if (node is not null)
            {
                node.Kind = head[..space];
                bool closes = body.EndsWith('}');
                foreach (var row in MermaidText.SplitList(closes ? body[..^1] : body, ';')) AddRow(node, row);
                if (!closes) current = node;
            }
        }

        List<LayoutNode> layoutNodes = [with(capacity: order.Count)];
        foreach (var n in order)
        {
            n.Title = SvgBuilder.WrapText(n.Name, NameSize, 250);
            var (w, h) = SvgBuilder.MeasureMultiline(n.Title, NameSize);
            n.HeaderH = 24 + h;
            w = Math.Max(w * 1.06, SvgBuilder.MeasureText(KindText(n.Kind), 11));
            double rowsH = 0;
            for (int r = 0; r < n.Rows.Count; r++)
            {
                n.Rows[r] = SvgBuilder.WrapText(n.Rows[r], RowSize, 250);
                var (rw, rh) = SvgBuilder.MeasureMultiline(n.Rows[r], RowSize);
                w = Math.Max(w, rw);
                rowsH += rh + 3;
            }
            layoutNodes.Add(new LayoutNode { Id = n.Name, Width = Math.Max(148, w + 26), Height = n.HeaderH + (rowsH > 0 ? rowsH + 12 : 4) });
        }

        var layout = LayeredGraphLayout.Compute(layoutNodes, edges, null, direction, svg.Options.Limits, 44, 68, svg.Options.Padding, string.IsNullOrWhiteSpace(doc.Title) ? 0 : 28, labelFontSize: 11);
        svg.Title(layout.Width, 22, doc.Title);

        string arrow = svg.EnsureArrowMarker(svg.Palette.LineHex, "arrow");
        foreach (var le in layout.Edges)
        {
            svg.EdgePath(le, svg.Palette.LineHex, 1.5, "5,3", arrow);
            if (!string.IsNullOrWhiteSpace(le.Label)) svg.EdgeLabelPill(le.LabelX, le.LabelY, le.Label, 11);
        }

        foreach (var n in order)
        {
            if (!layout.Nodes.TryGetValue(n.Name, out var ln)) continue;
            var style = new ShapeStyle { Fill = svg.Palette.NodeFillHex, Stroke = svg.Palette.NodeBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.5 };
            bool styled = styles.Apply(n.Name, ref style);
            svg.Rect(ln.X, ln.Y, ln.Width, ln.Height, style.Fill, style.Stroke, style.StrokeWidth, 6, style.Dash);
            svg.Text(ln.CenterX, ln.Y + 13, KindText(n.Kind), 11, styled ? style.Text : svg.Palette.MutedHex, "middle", "500", null, "italic");
            svg.MultilineText(ln.CenterX, ln.Y + 21 + (n.HeaderH - 24) * 0.5, n.Title, NameSize, style.Text, "middle", "700");
            if (n.Rows.Count == 0) continue;
            svg.Line(ln.X, ln.Y + n.HeaderH, ln.X + ln.Width, ln.Y + n.HeaderH, style.Stroke, 1.0);
            double y = ln.Y + n.HeaderH + 7;
            foreach (var row in n.Rows)
            {
                double h = SvgBuilder.MeasureMultiline(row, RowSize).Height;
                svg.MultilineText(ln.X + 12, y + h * 0.5, row, RowSize, style.Text, "start", "400");
                y += h + 3;
            }
        }
        return svg.Build(layout.Width, layout.Height, doc.AccTitle ?? doc.Title, doc.AccDescr);

        ReqNode? Ensure(string raw)
        {
            string name = raw.Trim();
            int css = name.LastIndexOf(":::", StringComparison.Ordinal);
            string? cssClass = css > 0 ? name[(css + 3)..].Trim() : null;
            if (css > 0) name = name[..css].Trim();
            name = MermaidPreprocessor.Unquote(name);
            if (name.Length == 0) return null;
            if (!nodes.TryGetValue(name, out var node))
            {
                if (order.Count >= svg.Options.Limits.MaxNodes) return null;
                nodes[name] = node = new ReqNode { Name = name };
                order.Add(node);
            }
            if (cssClass is not null) styles.Assign(name, cssClass);
            return node;
        }
    }

    private static string KindText(string kind) => $"<<{kind}>>";

    private static void AddRow(ReqNode node, string line)
    {
        line = line.Trim();
        if (line.Length == 0) return;
        int colon = line.IndexOf(':');
        if (colon <= 0)
        {
            node.Rows.Add(line);
            return;
        }
        string key = line[..colon].Trim();
        string label = key.ToLowerInvariant() switch
        {
            "id" => "ID",
            "text" => "Text",
            "risk" => "Risk",
            "verifymethod" => "Verification",
            "type" => "Type",
            "docref" => "Doc Ref",
            _ => key,
        };
        node.Rows.Add($"{label}: {MermaidText.CleanLabel(line[(colon + 1)..])}");
    }

    /// <summary><c>a - satisfies -> b</c> or <c>b &lt;- satisfies - a</c>. Names may be quoted and contain either token.</summary>
    private static bool TryRelation(string line, out string from, out string relation, out string to)
    {
        (from, relation, to) = (string.Empty, string.Empty, string.Empty);
        int left = Find(line, "<-", 0), dash;
        if (left > 0 && (dash = Find(line, " - ", left + 2)) > 0)
        {
            (to, relation, from) = (line[..left], line[(left + 2)..dash], line[(dash + 3)..]);
        }
        else if ((dash = Find(line, " - ", 0)) > 0 && Find(line, "->", dash + 3) is > 0 and var right)
        {
            (from, relation, to) = (line[..dash], line[(dash + 3)..right], line[(right + 2)..]);
        }
        relation = relation.Trim(' ', '-', '\t');
        return relation.Length > 0;

        static int Find(string text, string token, int start)
        {
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '"') quoted = !quoted;
                else if (i >= start && !quoted && string.CompareOrdinal(text, i, token, 0, token.Length) == 0) return i;
            }
            return -1;
        }
    }
}
