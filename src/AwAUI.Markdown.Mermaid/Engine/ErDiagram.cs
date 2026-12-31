namespace StreamMark.Mermaid.Engine;

internal static class ErDiagram
{
    private sealed class EntityInfo
    {
        public required string Name { get; init; }
        public required string Label { get; set; }
        public List<(string Type, string Name, string Keys)> Attributes { get; } = [];
    }

    private sealed record ErRel(string Left, string Right, string LeftCard, string RightCard, bool Dotted, string Label);

    /// <summary><c>type name PK, FK "comment"</c></summary>
    private static void AddAttribute(EntityInfo entity, string line)
    {
        line = line.Trim();
        string comment = string.Empty;
        int quote = line.IndexOf('"');
        if (quote >= 0)
        {
            comment = line[quote..].Trim().Trim('"');
            line = line[..quote];
        }
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return;
        string keys = string.Join(' ', parts[2..]);
        entity.Attributes.Add((parts[0], parts[1], $"{keys} {comment}".Trim()));
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var entities = new Dictionary<string, EntityInfo>(StringComparer.Ordinal);
        var order = new List<EntityInfo>();
        var rels = new List<ErRel>();
        EntityInfo? current = null;

        var direction = LayoutDirection.LR;
        var styles = new DiagramStyles();

        // NAME, "Quoted name", id[Alias], id["Quoted alias"], each with an optional :::class
        EntityInfo? EnsureEntity(string raw)
        {
            string name = raw.Trim();
            int css = name.IndexOf(":::", StringComparison.Ordinal);
            string? cssClass = css > 0 ? name[(css + 3)..].Trim() : null;
            if (css > 0) name = name[..css].Trim();
            string? label = null;
            int open = name.StartsWith('"') ? -1 : name.IndexOf('[');
            if (open > 0 && name.EndsWith(']'))
            {
                label = MermaidText.CleanLabel(name[(open + 1)..^1]);
                name = name[..open].Trim();
            }
            name = MermaidPreprocessor.Unquote(name);
            if (name.Length == 0) return null;
            if (!entities.TryGetValue(name, out var e))
            {
                e = new EntityInfo { Name = name, Label = name };
                entities[name] = e;
                order.Add(e);
            }
            if (!string.IsNullOrEmpty(label)) e.Label = label;
            if (cssClass is not null) styles.Assign(name, cssClass);
            return e;
        }

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (current is not null)
            {
                bool closes = line.EndsWith('}');
                AddAttribute(current, closes ? line[..^1] : line);
                if (closes) current = null;
                continue;
            }
            if (MermaidText.TryKeyword(line, "direction", out var rest) && MermaidText.ParseDirection(rest) is { } parsed)
            {
                direction = parsed;
                continue;
            }
            if (TryParseRel(line, out var rel))
            {
                if (EnsureEntity(rel!.Left) is { } left && EnsureEntity(rel.Right) is { } right) rels.Add(rel with { Left = left.Name, Right = right.Name });
                continue;
            }
            if (styles.TryParse(line) || line[0] == '}') continue;

            int brace = line.IndexOf('{');
            if (brace > 0)
            {
                var entity = EnsureEntity(line[..brace]);
                string body = line[(brace + 1)..].Trim();
                bool closes = body.EndsWith('}');
                if (entity is null) continue;
                AddAttribute(entity, closes ? body[..^1] : body);
                if (!closes) current = entity;
            }
            else if (line[0] == '"' || line.Contains('[') || !line.Any(char.IsWhiteSpace))
            {
                EnsureEntity(line);
            }
        }

        double fs = Math.Max(12, svg.FontSize - 1.5);
        double rowH = fs * 1.5;
        var layoutNodes = new List<LayoutNode>(order.Count);
        foreach (var e in order)
        {
            double w = SvgBuilder.MeasureText(e.Label, svg.FontSize) * 1.06 + 32;
            foreach (var a in e.Attributes)
            {
                w = Math.Max(w, TypeWidth(a.Type, fs) + SvgBuilder.MeasureText(a.Name, fs) + (a.Keys.Length > 0 ? SvgBuilder.MeasureText(a.Keys, fs - 1) + 16 : 0) + 20);
            }
            double h = 32 + (e.Attributes.Count > 0 ? e.Attributes.Count * rowH + 8 : 6);
            layoutNodes.Add(new LayoutNode { Id = e.Name, Width = Math.Max(120, w), Height = h });
        }

        var layoutEdges = rels.Select(r => new LayoutEdge { SourceId = r.Left, TargetId = r.Right, Label = $"{CardText(r.LeftCard)} {r.Label} {CardText(r.RightCard)}".Trim() }).ToList();
        var layout = LayeredGraphLayout.Compute(layoutNodes, layoutEdges, null, direction, svg.Options.Limits, 44, 72, svg.Options.Padding, string.IsNullOrWhiteSpace(doc.Title) ? 0 : 28, labelFontSize: 11.5);
        svg.Title(layout.Width, 22, doc.Title);

        foreach (var le in layout.Edges)
        {
            var rel = rels[le.Index];
            svg.EdgePath(le, svg.Palette.LineHex, 1.5, rel.Dotted ? "5,4" : null);
            if (!string.IsNullOrWhiteSpace(le.Label))
            {
                svg.EdgeLabelPill(le.LabelX, le.LabelY, le.Label, 11.5);
            }
        }

        foreach (var e in order)
        {
            if (!layout.Nodes.TryGetValue(e.Name, out var ln)) continue;
            var style = new ShapeStyle { Fill = svg.Palette.NodeFillHex, Stroke = svg.Palette.NodeBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.5 };
            styles.Apply(e.Name, ref style);
            svg.Rect(ln.X, ln.Y, ln.Width, ln.Height, style.Fill, style.Stroke, style.StrokeWidth, 6, style.Dash);
            svg.Rect(ln.X, ln.Y, ln.Width, 30, svg.Palette.ClusterFillHex, svg.Palette.NodeBorderHex, 1.0, 6);
            svg.Text(ln.CenterX, ln.Y + 15, e.Label, svg.FontSize, svg.Palette.TextHex, "middle", "700");

            double y = ln.Y + 34;
            foreach (var a in e.Attributes)
            {
                svg.Text(ln.X + 10, y + rowH * 0.5, a.Type, fs, svg.Palette.MutedHex, "start", "500", svg.MonoFontFamily);
                svg.Text(ln.X + 10 + TypeWidth(a.Type, fs), y + rowH * 0.5, a.Name, fs, style.Text, "start", "500");
                if (!string.IsNullOrEmpty(a.Keys))
                {
                    svg.Text(ln.X + ln.Width - 10, y + rowH * 0.5, a.Keys, fs - 1, svg.Palette.AccentHex, "end", "600");
                }
                y += rowH;
            }
        }

        return svg.Build(layout.Width, layout.Height, doc.AccTitle ?? doc.Title, doc.AccDescr);
    }

    private static string CardText(string card) => card switch
    {
        "||" => "1",
        "|o" or "o|" => "0..1",
        "}|" or "|{" or "|}" or "{|" => "1..*",
        "}o" or "o{" or "o}" or "{o" => "0..*",
        _ => "",
    };

    /// <summary>The type column is monospaced (0.6 em per glyph).</summary>
    private static double TypeWidth(string type, double fontSize) => type.Length * 0.61 * fontSize + 10;

    private static bool TryParseRel(string line, out ErRel? rel)
    {
        rel = null;
        // The label starts at the first colon outside quotes, not counting ":::"
        int colon = -1, link = -1;
        bool quoted = false;
        for (int i = 0; i < line.Length && colon < 0; i++)
        {
            char c = line[i];
            if (c == '"') quoted = !quoted;
            if (quoted) continue;
            if (c == ':')
            {
                if (i + 2 < line.Length && line[i + 1] == ':' && line[i + 2] == ':') i += 2;
                else colon = i;
            }
            else if (link < 0 && c is '-' or '.' && i >= 2 && i + 3 < line.Length && line[i + 1] == c
                && IsCard(line.AsSpan(i - 2, 2)) && IsCard(line.AsSpan(i + 2, 2)))
            {
                link = i;
            }
        }
        string head = colon >= 0 ? line[..colon] : line;
        string label = colon >= 0 ? MermaidText.CleanLabel(line[(colon + 1)..]) : string.Empty;
        if (link > 0 && link + 4 <= head.Length)
        {
            string left = head[..(link - 2)].Trim(), right = head[(link + 4)..].Trim();
            if (left.Length == 0 || right.Length == 0) return false;
            rel = new ErRel(left, right, line[(link - 2)..link], line[(link + 2)..(link + 4)], line[link] == '.', label);
            return true;
        }
        return TryParseWords(head, label, out rel);
    }

    private static bool IsCard(ReadOnlySpan<char> token) => token is "||" or "|o" or "o|" or "}|" or "|{" or "}o" or "o{" or "o}" or "{o" or "|}" or "{|";

    /// <summary><c>CAR one or more to zero or one PERSON : drives</c></summary>
    private static bool TryParseWords(string head, string label, out ErRel? rel)
    {
        rel = null;
        int to = head.IndexOf(" to ", StringComparison.OrdinalIgnoreCase);
        if (to < 0) return false;
        string left = head[..to].Trim(), right = head[(to + 4)..].Trim();
        bool dotted = left.EndsWith(" optionally", StringComparison.OrdinalIgnoreCase);
        if (dotted) left = left[..^11].TrimEnd();
        foreach (var (leftWords, leftCard) in CardWords)
        {
            if (!left.EndsWith(" " + leftWords, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (rightWords, rightCard) in CardWords)
            {
                if (!right.StartsWith(rightWords + " ", StringComparison.OrdinalIgnoreCase)) continue;
                rel = new ErRel(left[..^(leftWords.Length + 1)].Trim(), right[(rightWords.Length + 1)..].Trim(), leftCard, rightCard, dotted, label);
                return rel.Left.Length > 0 && rel.Right.Length > 0;
            }
        }
        return false;
    }

    // Longer phrases first: "one or more" ends with neither "one" nor "more" on its own
    private static readonly (string Words, string Card)[] CardWords =
    [
        ("zero or more", "}o"), ("zero or many", "}o"), ("many(0)", "}o"), ("0+", "}o"),
        ("one or more", "}|"), ("one or many", "}|"), ("many(1)", "}|"), ("1+", "}|"),
        ("one or zero", "|o"), ("zero or one", "|o"), ("only one", "||"), ("many", "}o"), ("one", "||"), ("1", "||"),
    ];
}
