namespace StreamMark.Mermaid.Engine;

internal static class ClassDiagram
{
    private sealed class ClassInfo
    {
        public required string Name { get; init; }
        public required string Label { get; set; }
        public string? Stereotype { get; set; }
        public string? Namespace { get; set; }
        public List<string> Fields { get; } = [];
        public List<string> Methods { get; } = [];
        /// <summary>Set for <c>note</c> statements, which take part in the layout like a class.</summary>
        public string? Note { get; init; }

        public void AddMember(string line)
        {
            if (line.Length == 0) return;
            if (line.StartsWith("<<", StringComparison.Ordinal) && line.EndsWith(">>", StringComparison.Ordinal)) Stereotype = line;
            else (line.Contains('(') ? Methods : Fields).Add(FormatGenerics(line));
        }
    }

    private sealed record ClassRelation(string Source, string Target, string? Label, RelationOp Op, string? SourceCard, string? TargetCard);

    private readonly record struct RelationOp(bool Dotted, string Start, string End);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var classes = new Dictionary<string, ClassInfo>(StringComparer.Ordinal);
        var order = new List<ClassInfo>();
        var relations = new List<ClassRelation>();
        var subgraphs = new List<LayoutSubgraph>();
        var namespaces = new Stack<string>();
        var styles = new DiagramStyles();
        var direction = LayoutDirection.TD;
        ClassInfo? currentClass = null;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (currentClass is not null)
            {
                int close = line.LastIndexOf('}');
                // "}" also ends members such as "+map{K}"; only a closing brace without an opening one ends the class
                if (close >= 0 && line.IndexOf('{') < 0)
                {
                    currentClass.AddMember(line[..close].Trim());
                    currentClass = null;
                }
                else
                {
                    currentClass.AddMember(line);
                }
                continue;
            }

            if (MermaidText.TryKeyword(line, "direction", out var rest) && MermaidText.ParseDirection(rest) is { } parsed)
            {
                direction = parsed;
                continue;
            }
            if (line[0] == '}')
            {
                if (namespaces.Count > 0) namespaces.Pop();
                continue;
            }
            if (MermaidText.TryKeyword(line, "namespace", out rest))
            {
                string name = rest.TrimEnd('{').Trim();
                if (name.Length == 0) continue;
                subgraphs.Add(new LayoutSubgraph { Id = name, Title = name, ParentId = namespaces.Count > 0 ? namespaces.Peek() : null });
                if (rest.EndsWith('{')) namespaces.Push(name);
                continue;
            }
            if (MermaidText.TryKeyword(line, "note", out rest))
            {
                AddNote(rest);
                continue;
            }
            if (TryParseRelation(line, out var relation, out var source, out var target))
            {
                relations.Add(relation with { Source = EnsureClass(source).Name, Target = EnsureClass(target).Name });
                continue;
            }
            if (MermaidText.TryKeyword(line, "class", out rest))
            {
                DeclareClass(rest);
                continue;
            }
            if (styles.TryParse(line, "cssClass")
                || MermaidText.TryKeyword(line, "click", out _) || MermaidText.TryKeyword(line, "link", out _) || MermaidText.TryKeyword(line, "callback", out _))
            {
                continue;
            }
            if (line.StartsWith("<<", StringComparison.Ordinal))
            {
                int close = line.IndexOf(">>", StringComparison.Ordinal);
                if (close > 0 && line[(close + 2)..].Trim() is { Length: > 0 } name) EnsureClass(name).Stereotype = line[..(close + 2)];
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon > 0 && !line.AsSpan(colon).StartsWith(":::")) EnsureClass(line[..colon]).AddMember(line[(colon + 1)..].Trim());
        }

        ClassInfo EnsureClass(string raw)
        {
            // Relations refer to "List" when the class was declared as "List~T~", so the type parameters are not part of the name
            raw = raw.Trim();
            int css = raw.IndexOf(":::", StringComparison.Ordinal);
            string? cssClass = css > 0 ? raw[(css + 3)..].Trim() : null;
            if (css > 0) raw = raw[..css].Trim();
            int generic = raw.IndexOf('~');
            string name = (generic > 0 ? raw[..generic] : raw).Trim('`', ' ');
            if (!classes.TryGetValue(name, out var info))
            {
                info = new ClassInfo { Name = name, Label = name };
                classes[name] = info;
                order.Add(info);
            }
            if (generic > 0) info.Label = FormatGenerics(raw.Replace("`", "", StringComparison.Ordinal));
            if (info.Namespace is null && namespaces.Count > 0) info.Namespace = namespaces.Peek();
            if (cssClass is not null) styles.Assign(name, cssClass);
            return info;
        }

        // class Name~T~["Label"]:::style <<interface>> { member }
        void DeclareClass(string text)
        {
            int brace = text.IndexOf('{');
            string header = (brace >= 0 ? text[..brace] : text).Trim();
            string? stereotype = null;
            int annotation = header.IndexOf("<<", StringComparison.Ordinal);
            if (annotation >= 0 && header.IndexOf(">>", annotation, StringComparison.Ordinal) is > 0 and var end)
            {
                stereotype = header[annotation..(end + 2)];
                header = header[..annotation] + header[(end + 2)..];
            }
            string? label = null;
            int open = header.IndexOf('[');
            if (open > 0 && header.LastIndexOf(']') is var close && close > open)
            {
                label = MermaidText.CleanLabel(header[(open + 1)..close]);
                header = header[..open] + header[(close + 1)..];
            }
            if (header.Trim().Length == 0) return;
            var info = EnsureClass(header);
            if (!string.IsNullOrEmpty(label)) info.Label = label;
            if (stereotype is not null) info.Stereotype = stereotype;
            if (brace < 0) return;
            string body = text[(brace + 1)..].Trim();
            if (!body.EndsWith('}'))
            {
                info.AddMember(body);
                currentClass = info;
                return;
            }
            foreach (var member in body[..^1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) info.AddMember(member);
        }

        void AddNote(string text)
        {
            int quote = text.IndexOf('"');
            if (quote < 0) return;
            var note = new ClassInfo { Name = $"\0note{order.Count}", Label = string.Empty, Note = MermaidText.CleanLabel(text[quote..]) };
            if (MermaidText.TryKeyword(text[..quote].Trim(), "for", out var target) && target.Length > 0)
            {
                var owner = EnsureClass(target);
                note.Namespace = owner.Namespace;
                relations.Add(new ClassRelation(note.Name, owner.Name, null, new RelationOp(true, "none", "none"), null, null));
            }
            order.Add(note);
        }

        // Measure each class box
        double fs = Math.Max(12, svg.FontSize - 1);
        double rowH = fs * 1.45;
        var layoutNodes = new List<LayoutNode>(order.Count);
        foreach (var c in order)
        {
            if (c.Note is not null)
            {
                var (noteW, noteH) = SvgBuilder.MeasureMultiline(c.Note, fs);
                layoutNodes.Add(new LayoutNode { Id = c.Name, Width = Math.Max(76, noteW + 28), Height = Math.Max(34, noteH + 16), SubgraphId = c.Namespace });
                continue;
            }
            // Members are set in the monospaced font, whose glyphs are wider than the estimate for text
            double maxW = SvgBuilder.MeasureText(c.Label, svg.FontSize) * 1.06 + 28;
            if (c.Stereotype is not null) maxW = Math.Max(maxW, SvgBuilder.MeasureText(c.Stereotype, fs - 1) + 24);
            foreach (var f in c.Fields) maxW = Math.Max(maxW, MeasureMember(f, fs) + 24);
            foreach (var m in c.Methods) maxW = Math.Max(maxW, MeasureMember(m, fs) + 24);

            double headerH = c.Stereotype is not null ? 44 : 30;
            double fieldsH = c.Fields.Count > 0 ? c.Fields.Count * rowH + 10 : 8;
            double methodsH = c.Methods.Count > 0 ? c.Methods.Count * rowH + 10 : 8;
            layoutNodes.Add(new LayoutNode { Id = c.Name, Width = Math.Max(110, maxW), Height = headerH + fieldsH + methodsH, SubgraphId = c.Namespace });
        }

        var layoutEdges = relations.Select(r => new LayoutEdge { SourceId = r.Source, TargetId = r.Target, Label = r.Label }).ToList();
        var layout = LayeredGraphLayout.Compute(layoutNodes, layoutEdges, subgraphs, direction, svg.Options.Limits, 44, 68, svg.Options.Padding, string.IsNullOrWhiteSpace(doc.Title) ? 0 : 28, labelFontSize: svg.EdgeLabelFontSize);
        svg.Title(layout.Width, 22, doc.Title);

        foreach (var sg in layout.Subgraphs)
        {
            if (sg.Width <= 0) continue;
            svg.Rect(sg.X, sg.Y, sg.Width, sg.Height, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2, 6, "5,3");
        }

        foreach (var le in layout.Edges)
        {
            var rel = relations[le.Index];
            string? mStart = rel.Op.Start != "none" ? svg.EnsureArrowMarker(svg.Palette.LineHex, rel.Op.Start) : null;
            string? mEnd = rel.Op.End != "none" ? svg.EnsureArrowMarker(svg.Palette.LineHex, rel.Op.End) : null;
            svg.EdgePath(le, svg.Palette.LineHex, 1.5, rel.Op.Dotted ? "5,4" : null, mEnd, mStart);
            if (rel.Label is not null) svg.EdgeLabelPill(le.LabelX, le.LabelY, rel.Label);
            DrawCardinality(svg, le, rel.SourceCard, atStart: true);
            DrawCardinality(svg, le, rel.TargetCard, atStart: false);
        }

        svg.ClusterTitles(layout.Subgraphs, fs, svg.Palette.MutedHex);

        foreach (var c in order)
        {
            if (!layout.Nodes.TryGetValue(c.Name, out var ln)) continue;
            if (c.Note is not null)
            {
                svg.DrawNodeShape(FlowchartNodeShape.Note, ln.X, ln.Y, ln.Width, ln.Height, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2);
                svg.MultilineText(ln.CenterX, ln.CenterY, c.Note, fs, svg.Palette.TextHex);
                continue;
            }
            var style = new ShapeStyle { Fill = svg.Palette.NodeFillHex, Stroke = svg.Palette.NodeBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.5 };
            styles.Apply(c.Name, ref style);
            double headerH = c.Stereotype is not null ? 44 : 30;
            svg.OpenGroup("class-box");
            svg.Rect(ln.X, ln.Y, ln.Width, ln.Height, style.Fill, style.Stroke, style.StrokeWidth, 6, style.Dash);

            if (c.Stereotype is not null)
            {
                svg.Text(ln.CenterX, ln.Y + 13, c.Stereotype, fs - 1.5, svg.Palette.MutedHex, "middle", "500", null, "italic");
                svg.Text(ln.CenterX, ln.Y + 30, c.Label, svg.FontSize, style.Text, "middle", "700");
            }
            else
            {
                svg.Text(ln.CenterX, ln.Y + 15, c.Label, svg.FontSize, style.Text, "middle", "700");
            }

            double y = ln.Y + headerH;
            svg.Line(ln.X, y, ln.X + ln.Width, y, style.Stroke, 1.0);
            double fy = y + 5;
            foreach (var f in c.Fields)
            {
                DrawMember(svg, ln.X + 10, fy + rowH * 0.5, f, fs, style.Text);
                fy += rowH;
            }
            y += c.Fields.Count > 0 ? c.Fields.Count * rowH + 10 : 8;
            svg.Line(ln.X, y, ln.X + ln.Width, y, style.Stroke, 1.0);
            double my = y + 5;
            foreach (var m in c.Methods)
            {
                DrawMember(svg, ln.X + 10, my + rowH * 0.5, m, fs, style.Text);
                my += rowH;
            }
            svg.CloseGroup();
        }

        return svg.Build(layout.Width, layout.Height, doc.AccTitle ?? doc.Title, doc.AccDescr);
    }

    private static double MeasureMember(string member, double fontSize)
    {
        // Advance of common monospaced fonts is 0.6 em; wide glyphs keep the general estimate
        double units = 0;
        foreach (char c in MermaidText.Decode(member)) units += c < 0x2E80 ? 0.61 : 1.05;
        return units * fontSize;
    }

    /// <summary>A trailing <c>*</c> marks an abstract member (italic) and <c>$</c> a static one, which is shown as in UML text notation.</summary>
    private static void DrawMember(SvgBuilder svg, double x, double y, string member, double fontSize, string color)
    {
        // The mark follows the parentheses or the return type: "find()* T" or "find() T*"
        int mark = member.IndexOf(")*", StringComparison.Ordinal) is >= 0 and var a ? a + 1
            : member.IndexOf(")$", StringComparison.Ordinal) is >= 0 and var b ? b + 1
            : member[^1] is '*' or '$' ? member.Length - 1 : -1;
        bool isAbstract = mark >= 0 && member[mark] == '*', isStatic = mark >= 0 && member[mark] == '$';
        string text = mark >= 0 ? (member[..mark] + member[(mark + 1)..]).TrimEnd() : member;
        svg.Text(x, y, text, fontSize, color, "start", isStatic ? "700" : "400", svg.MonoFontFamily, isAbstract ? "italic" : null);
    }

    private static void DrawCardinality(SvgBuilder svg, LayoutEdge edge, string? text, bool atStart)
    {
        if (string.IsNullOrEmpty(text) || edge.Points.Count < 2) return;
        const double size = 11.5;
        var (x, y) = atStart ? edge.Points[0] : edge.Points[^1];
        var next = atStart ? edge.Points[1] : edge.Points[^2];
        double width = SvgBuilder.MeasureText(text, size);
        // Beside the line, just clear of the box and its arrow head
        bool alongX = edge.IsLoop ? !edge.Horizontal : edge.Horizontal;
        if (alongX) (x, y) = (x + (next.X >= x ? 1 : -1) * (14 + width * 0.5), y - 9);
        else (x, y) = (x + 8 + width * 0.5, y + (next.Y >= y ? 1 : -1) * 16);
        svg.Text(x, y, text, size, svg.Palette.TextHex, "middle", "500");
    }

    /// <summary>Writes <c>List~Map~K, V~~</c> as <c>List&lt;Map&lt;K, V&gt;&gt;</c>. A leading <c>~</c> is the package visibility marker.</summary>
    internal static string FormatGenerics(string text)
    {
        int remaining = text.AsSpan(Math.Min(1, text.Length)).Count('~');
        if (remaining < 2) return text;
        var sb = new System.Text.StringBuilder(text.Length);
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '~' || i == 0)
            {
                sb.Append(text[i]);
                continue;
            }
            bool opens = remaining > depth && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] is '_' or '[' or '(');
            if (depth == 0 && (!opens || remaining == 1))
            {
                sb.Append('~');
            }
            else
            {
                sb.Append(opens ? '<' : '>');
                depth += opens ? 1 : -1;
            }
            remaining--;
        }
        return sb.ToString();
    }

    /// <summary>
    /// <c>A "1" o--> "0..*" B : label</c>: the line (<c>--</c> or <c>..</c>) is located first and each end is read outwards from it,
    /// so every combination of ends works and blanks are optional.
    /// </summary>
    private static bool TryParseRelation(string line, out ClassRelation relation, out string source, out string target)
    {
        relation = null!;
        source = target = string.Empty;
        int at = FindLine(line, out int labelColon);
        if (at <= 0) return false;
        bool dotted = line[at] == '.';

        int left = at;
        string start = "none";
        if (EndsWith(line, at, "<|")) (start, left) = ("triangle-open", at - 2);
        else if (EndsWith(line, at, "()")) (start, left) = ("circle", at - 2);
        else if (line[at - 1] == '<') (start, left) = ("arrow-open", at - 1);
        else if (line[at - 1] == '*') (start, left) = ("diamond-filled", at - 1);
        else if (line[at - 1] == 'o' && at >= 2 && (char.IsWhiteSpace(line[at - 2]) || line[at - 2] is '"' or '`' or '~')) (start, left) = ("diamond-open", at - 1);

        int right = at + 2;
        while (right < line.Length && line[right] == line[at]) right++;
        string end = "none";
        var tail = line.AsSpan(right);
        if (tail.StartsWith("|>")) (end, right) = ("triangle-open", right + 2);
        else if (tail.StartsWith("()")) (end, right) = ("circle", right + 2);
        else if (tail.StartsWith(">")) (end, right) = ("arrow-open", right + 1);
        else if (tail.StartsWith("*")) (end, right) = ("diamond-filled", right + 1);
        else if (tail.Length > 1 && tail[0] == 'o' && (char.IsWhiteSpace(tail[1]) || tail[1] is '"' or '`')) (end, right) = ("diamond-open", right + 1);

        int stop = labelColon < 0 ? line.Length : labelColon;
        if (right > stop) return false;
        source = line[..left].Trim();
        target = line[right..stop].Trim();
        string? sourceCard = null, targetCard = null;
        if (source.EndsWith('"') && source.IndexOf('"') is var open && open < source.Length - 1)
        {
            sourceCard = source[(open + 1)..^1].Trim();
            source = source[..open].Trim();
        }
        if (target.StartsWith('"') && target.IndexOf('"', 1) is > 0 and var close)
        {
            targetCard = target[1..close].Trim();
            target = target[(close + 1)..].Trim();
        }
        if (source.Trim('`').Length == 0 || target.Trim('`').Length == 0) return false;
        // Names have no blanks unless quoted: "+run() -- see docs" is a member, not a relation
        if ((source.Any(char.IsWhiteSpace) && source[0] != '`' && !source.Contains('~')) || source.Contains('(')) return false;
        string? label = labelColon < 0 ? null : MermaidText.CleanLabel(line[(labelColon + 1)..]);
        relation = new ClassRelation(source, target, string.IsNullOrEmpty(label) ? null : label, new RelationOp(dotted, start, end), sourceCard, targetCard);
        return true;

        static bool EndsWith(string line, int end, string token) => end > token.Length && string.CompareOrdinal(line, end - token.Length, token, 0, token.Length) == 0;
    }

    /// <summary>Position of the relation line outside quotes, and of the colon that starts the label (skipping <c>:::</c>).</summary>
    private static int FindLine(string line, out int labelColon)
    {
        labelColon = -1;
        int at = -1;
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c is '"' or '`')
            {
                quote = c;
            }
            else if (c == ':')
            {
                if (i + 2 < line.Length && line[i + 1] == ':' && line[i + 2] == ':') { i += 2; continue; }
                if (at < 0) return -1;
                labelColon = i;
                return at;
            }
            else if (at < 0 && c is '-' or '.' && at < 0 && i + 1 < line.Length && line[i + 1] == c)
            {
                at = i;
            }
        }
        return at;
    }
}
