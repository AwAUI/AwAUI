namespace StreamMark.Mermaid.Engine;

internal static class C4Diagram
{
    private const double NameSize = 13.5;
    private const double KindSize = 10.5;
    private const double TextSize = 11;
    private const double TextW = 210;

    private sealed class Element
    {
        public required string Id { get; init; }
        public required string Kind { get; init; }
        public required string Label { get; init; }
        public required string KindText { get; init; }
        public required string Description { get; init; }
        public string? Boundary { get; init; }
        public bool IsPerson => Kind.StartsWith("person", StringComparison.Ordinal);
        public bool IsExternal => Kind.EndsWith("_ext", StringComparison.Ordinal);
        public bool IsDatabase => Kind.Contains("db", StringComparison.Ordinal);
        public bool IsQueue => Kind.Contains("queue", StringComparison.Ordinal);
    }

    private sealed record Relation(string From, string To, string Label, bool Start, bool End);

    /// <summary>Arguments of a call. Named ones such as <c>$tags="v1"</c> do not count as positions.</summary>
    private sealed class Arguments
    {
        public readonly List<string> Positional = [];
        public readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase);

        public string Get(int index, string name) =>
            Named.TryGetValue(name, out var named) ? named : index < Positional.Count ? Positional[index] : string.Empty;
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        List<Element> elements = [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        List<LayoutSubgraph> boundaries = [];
        var open = new Stack<string>();
        List<Relation> relations = [];
        var styles = new Dictionary<string, Arguments>(StringComparer.Ordinal);
        var relationStyles = new Dictionary<(string, string), Arguments>();
        var limits = svg.Options.Limits;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) { title = MermaidText.CleanLabel(rest); continue; }
            if (line[0] == '}')
            {
                if (open.Count > 0) open.Pop();
                continue;
            }
            int start = line.IndexOf('('), end = line.LastIndexOf(')');
            if (start <= 0 || end <= start) continue;
            string call = line[..start].Trim().ToLowerInvariant();
            var args = ParseArguments(line[(start + 1)..end]);
            string id = args.Get(0, "$alias");

            if (call == "updateelementstyle")
            {
                styles[id] = args;
            }
            else if (call == "updaterelstyle")
            {
                relationStyles[(id, args.Get(1, "$to"))] = args;
            }
            else if (call.StartsWith("rel", StringComparison.Ordinal) || call.StartsWith("birel", StringComparison.Ordinal))
            {
                // RelIndex has the position in a sequence as an additional first argument
                int shift = call == "relindex" ? 1 : 0;
                string from = args.Get(shift, "$from"), to = args.Get(shift + 1, "$to"), technology = args.Get(shift + 3, "$techn");
                if (from.Length == 0 || to.Length == 0 || relations.Count >= limits.MaxEdges) continue;
                string label = SvgBuilder.WrapText((shift > 0 ? $"{args.Get(0, "$index")}: " : "") + args.Get(shift + 2, "$label"), TextSize, 170);
                if (technology.Length > 0) label += $"\n[{technology}]";
                bool back = call is "rel_back" or "rel_b", both = call.StartsWith("bi", StringComparison.Ordinal);
                relations.Add(new Relation(from, to, label, back || both, !back));
            }
            else if (id.Length > 0 && !call.StartsWith("update", StringComparison.Ordinal))
            {
                string label = MermaidText.CleanLabel(args.Get(1, "$label") is { Length: > 0 } given ? given : id);
                bool deployment = call is "node" or "node_l" or "node_r" or "deployment_node";
                if (deployment || call.EndsWith("boundary", StringComparison.Ordinal))
                {
                    string type = args.Get(2, deployment ? "$techn" : "$type");
                    if (type.Length == 0) type = call switch { "enterprise_boundary" => "Enterprise", "system_boundary" => "System", "container_boundary" => "Container", _ => "" };
                    // A closing brace on the same line means that nothing is inside
                    bool opens = line.IndexOf('{', end) is var brace && (brace < 0 ? i + 1 < doc.Lines.Count && doc.Lines[i + 1][0] == '{' : line.IndexOf('}', brace) < 0);
                    if (ids.Add(id) && boundaries.Count < limits.MaxNodes)
                    {
                        boundaries.Add(new LayoutSubgraph { Id = id, Title = type.Length > 0 ? $"{label} [{type}]" : label, ParentId = open.TryPeek(out var parent) ? parent : null });
                    }
                    if (opens) open.Push(id);
                }
                else if (KindName(call) is { } kind && ids.Add(id) && elements.Count < limits.MaxNodes)
                {
                    bool technical = call.StartsWith("container", StringComparison.Ordinal) || call.StartsWith("component", StringComparison.Ordinal);
                    string technology = technical ? args.Get(2, "$techn") : string.Empty;
                    elements.Add(new Element
                    {
                        Id = id,
                        Kind = call,
                        Label = SvgBuilder.WrapText(label, NameSize, TextW),
                        KindText = SvgBuilder.WrapText(technology.Length > 0 ? $"[{kind}: {technology}]" : $"[{kind}]", KindSize, TextW),
                        Description = SvgBuilder.WrapText(MermaidText.CleanLabel(args.Get(technical ? 3 : 2, "$descr")), TextSize, TextW),
                        Boundary = open.TryPeek(out var inside) ? inside : null,
                    });
                }
            }
        }

        List<LayoutNode> layoutNodes = [with(capacity: elements.Count)];
        foreach (var e in elements)
        {
            var (nameW, nameH) = SvgBuilder.MeasureMultiline(e.Label, NameSize);
            var (kindW, kindH) = SvgBuilder.MeasureMultiline(e.KindText, KindSize);
            double w = Math.Max(nameW * 1.06, kindW), h = nameH + kindH + 4;
            if (e.Description.Length > 0)
            {
                var (textW, textH) = SvgBuilder.MeasureMultiline(e.Description, TextSize);
                (w, h) = (Math.Max(w, textW), h + textH + 8);
            }
            layoutNodes.Add(new LayoutNode
            {
                Id = e.Id,
                Width = Math.Max(156, w + (e.IsQueue ? 52 : 32)),
                Height = h + 24 + HeadRoom(e) + (e.IsDatabase ? 10 : 0),
                SubgraphId = e.Boundary,
                Shape = e.IsDatabase ? FlowchartNodeShape.Cylinder : FlowchartNodeShape.Rectangle,
            });
        }

        var layoutEdges = relations.ConvertAll(r => new LayoutEdge { SourceId = r.From, TargetId = r.To, Label = r.Label });
        var layout = LayeredGraphLayout.Compute(layoutNodes, layoutEdges, boundaries, LayoutDirection.TD, limits, 44, 68, svg.Options.Padding, string.IsNullOrWhiteSpace(title) ? 0 : 30, labelFontSize: TextSize);
        svg.Title(layout.Width, 22, title);

        foreach (var b in layout.Subgraphs)
        {
            if (b.Width <= 0) continue;
            var style = Style(b.Id, new ShapeStyle { Fill = svg.Palette.ClusterFillHex, Stroke = svg.Palette.ClusterBorderHex });
            svg.Rect(b.X, b.Y, b.Width, b.Height, style.Fill, style.Stroke, 1.3, 8, "6,4");
        }
        foreach (var le in layout.Edges)
        {
            var relation = relations[le.Index];
            string line = svg.Palette.LineHex, text = svg.Palette.TextHex;
            if (relationStyles.TryGetValue((relation.From, relation.To), out var given))
            {
                line = SvgBuilder.SafeColor(given.Get(3, "$lineColor"), line);
                text = SvgBuilder.SafeColor(given.Get(2, "$textColor"), text);
            }
            string arrow = svg.EnsureArrowMarker(line, "arrow");
            svg.EdgePath(le, line, 1.5, null, relation.End ? arrow : null, relation.Start ? arrow : null);
            if (!string.IsNullOrWhiteSpace(le.Label)) svg.EdgeLabelPill(le.LabelX, le.LabelY, le.Label, TextSize, text);
        }
        svg.ClusterTitles(layout.Subgraphs, 12.5, svg.Palette.TextHex, "700");

        foreach (var e in elements)
        {
            if (!layout.Nodes.TryGetValue(e.Id, out var ln)) continue;
            var style = Style(e.Id, new ShapeStyle
            {
                Fill = e.IsExternal ? "#64748b" : e.IsPerson ? "#08427b" : "#1168bd",
                Stroke = e.IsExternal ? "#475569" : "#0b4884",
                Text = "#ffffff",
            });
            DrawOutline(svg, e, ln, style);

            double y = ln.Y + 12 + HeadRoom(e) + (e.IsDatabase ? 10 : 0);
            Row(e.Label, NameSize, "700", 0);
            Row(e.KindText, KindSize, "400", 4);
            if (e.Description.Length > 0) Row(e.Description, TextSize, "400", 8);

            void Row(string text, double size, string weight, double gap)
            {
                double h = SvgBuilder.MeasureMultiline(text, size).Height;
                svg.MultilineText(ln.CenterX, y + gap + h * 0.5, text, size, style.Text, "middle", weight);
                y += gap + h;
            }
        }
        return svg.Build(layout.Width, layout.Height, doc.AccTitle ?? title, doc.AccDescr);

        ShapeStyle Style(string id, ShapeStyle style)
        {
            if (!styles.TryGetValue(id, out var given)) return style;
            style.Fill = SvgBuilder.SafeColor(given.Get(1, "$bgColor"), style.Fill);
            style.Text = SvgBuilder.SafeColor(given.Get(2, "$fontColor"), style.Text);
            style.Stroke = SvgBuilder.SafeColor(given.Get(3, "$borderColor"), style.Stroke);
            return style;
        }
    }

    private static double HeadRoom(Element e) => e.IsPerson ? 24 : 0;

    private static void DrawOutline(SvgBuilder svg, Element e, LayoutNode ln, ShapeStyle style)
    {
        double x = ln.X, y = ln.Y, w = ln.Width, h = ln.Height;
        if (e.IsQueue)
        {
            const double cap = 10;
            string from = $"{SvgBuilder.F(x + w - cap)} {SvgBuilder.F(y)}", to = $"{SvgBuilder.F(x + w - cap)} {SvgBuilder.F(y + h)}", arc = $"A {SvgBuilder.F(cap)} {SvgBuilder.F(h * 0.5)} 0 0";
            svg.Path($"M {SvgBuilder.F(x + cap)} {SvgBuilder.F(y)} L {from} {arc} 1 {to} L {SvgBuilder.F(x + cap)} {SvgBuilder.F(y + h)} {arc} 1 {SvgBuilder.F(x + cap)} {SvgBuilder.F(y)} Z", style.Fill, style.Stroke, 1.5);
            svg.Path($"M {from} {arc} 0 {to}", "none", style.Text, 1);
            return;
        }
        svg.DrawNodeShape(e.IsDatabase ? FlowchartNodeShape.Cylinder : FlowchartNodeShape.Rounded, x, y, w, h, style.Fill, style.Stroke, 1.5);
        if (!e.IsPerson) return;
        double cx = ln.CenterX;
        svg.Circle(cx, y + 13, 5, style.Text, null, 0);
        svg.Path($"M {SvgBuilder.F(cx - 9)} {SvgBuilder.F(y + 30)} A 9 9 0 0 1 {SvgBuilder.F(cx + 9)} {SvgBuilder.F(y + 30)} Z", style.Text);
    }

    private static string? KindName(string call)
    {
        bool external = call.EndsWith("_ext", StringComparison.Ordinal);
        string name = (external ? call[..^4] : call) switch
        {
            "person" => "Person",
            "system" or "systemdb" or "systemqueue" => "Software System",
            "container" or "containerdb" or "containerqueue" => "Container",
            "component" or "componentdb" or "componentqueue" => "Component",
            _ => string.Empty,
        };
        return name.Length == 0 ? null : external ? $"External {name}" : name;
    }

    private static Arguments ParseArguments(string inner)
    {
        var result = new Arguments();
        bool quoted = false;
        int start = 0;
        for (int i = 0; i <= inner.Length; i++)
        {
            if (i < inner.Length && inner[i] == '"') quoted = !quoted;
            if (i < inner.Length && (quoted || inner[i] != ',')) continue;
            // Empty arguments keep their position: Container(a, "A", , "text")
            string raw = inner[start..i].Trim();
            int equals = raw.StartsWith('$') ? raw.IndexOf('=') : -1;
            if (equals > 0) result.Named[raw[..equals].Trim()] = MermaidPreprocessor.Unquote(raw[(equals + 1)..].Trim());
            else result.Positional.Add(MermaidPreprocessor.Unquote(raw));
            start = i + 1;
        }
        return result;
    }
}
