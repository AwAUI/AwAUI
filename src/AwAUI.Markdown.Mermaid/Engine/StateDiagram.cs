namespace StreamMark.Mermaid.Engine;

internal static class StateDiagram
{
    private enum StateKind : byte
    {
        Normal,
        Start,
        End,
        Choice,
        Fork,
        Note,
    }

    private sealed class StateInfo
    {
        public required string Id { get; init; }
        public string? Label { get; set; }
        public string? Description { get; set; }
        public StateKind Kind { get; set; }
        public string? ParentId { get; init; }
        public string Text => Label is null ? Description ?? Id : Description is null ? Label : $"{Label}\n{Description}";
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var states = new Dictionary<string, StateInfo>(StringComparer.Ordinal);
        var order = new List<StateInfo>();
        var edges = new List<LayoutEdge>();
        var noteEdges = new HashSet<int>();
        var subgraphs = new List<LayoutSubgraph>();
        var sgStack = new Stack<LayoutSubgraph>();
        var styles = new DiagramStyles();
        var direction = LayoutDirection.TD;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            string line = doc.Lines[i].TrimEnd(';').TrimEnd();
            if (line.Length == 0 || line == "--") continue;
            if (line[0] == '}')
            {
                if (sgStack.Count > 0) sgStack.Pop();
                continue;
            }

            int arrow = line.IndexOf("-->", StringComparison.Ordinal);
            int colon = LabelColon(line, arrow > 0 ? arrow : 0);
            if (arrow > 0 && (colon < 0 || arrow < colon))
            {
                string target = line[(arrow + 3)..(colon < 0 ? line.Length : colon)];
                string? label = colon < 0 ? null : MermaidText.CleanLabel(line[(colon + 1)..]);
                if (Endpoint(line[..arrow], isSource: true) is not { } from || Endpoint(target, isSource: false) is not { } to) continue;
                edges.Add(new LayoutEdge { SourceId = from, TargetId = to, Label = string.IsNullOrEmpty(label) ? null : label });
                continue;
            }

            if (MermaidText.TryKeyword(line, "direction", out var rest) && MermaidText.ParseDirection(rest) is { } parsed)
            {
                if (sgStack.Count == 0) direction = parsed;
                else sgStack.Peek().Direction = parsed;
                continue;
            }
            if (MermaidText.TryKeyword(line, "note", out rest))
            {
                ParseNote(rest, ref i);
                continue;
            }
            if (MermaidText.TryKeyword(line, "state", out rest) && rest.Length > 0)
            {
                DeclareState(rest);
                continue;
            }
            if (styles.TryParse(line) || MermaidText.TryKeyword(line, "hide", out _) || MermaidText.TryKeyword(line, "scale", out _) || MermaidText.TryKeyword(line, "click", out _))
            {
                continue;
            }
            if (colon > 0)
            {
                Describe(EnsureState(line[..colon]), MermaidText.CleanLabel(line[(colon + 1)..]));
            }
            else if (!line.Any(char.IsWhiteSpace))
            {
                EnsureState(line);
            }
        }

        StateInfo EnsureState(string raw)
        {
            string id = raw.Trim();
            int css = id.IndexOf(":::", StringComparison.Ordinal);
            if (css > 0)
            {
                string className = id[(css + 3)..].Trim();
                id = id[..css].Trim();
                styles.Assign(id, className);
            }
            if (!states.TryGetValue(id, out var info))
            {
                info = new StateInfo { Id = id, ParentId = sgStack.Count > 0 ? sgStack.Peek().Id : null };
                states[id] = info;
                order.Add(info);
            }
            return info;
        }

        // Each scope has one start and one end, however often [*] is written
        string? Endpoint(string raw, bool isSource)
        {
            string id = raw.Trim();
            if (id.Length == 0) return null;
            if (!id.StartsWith("[*]", StringComparison.Ordinal)) return EnsureState(id).Id;
            string scope = sgStack.Count > 0 ? sgStack.Peek().Id : string.Empty;
            var state = EnsureState((isSource ? "\0start/" : "\0end/") + scope);
            state.Kind = isSource ? StateKind.Start : StateKind.End;
            return state.Id;
        }

        static void Describe(StateInfo state, string text)
        {
            if (text.Length == 0) return;
            state.Description = state.Description is null ? text : $"{state.Description}\n{text}";
        }

        // state "Long name" as s1 <<choice>> { / state s1 : description
        void DeclareState(string text)
        {
            bool opens = text.EndsWith('{');
            text = text.TrimEnd('{').Trim();
            if (text.EndsWith("{}", StringComparison.Ordinal)) text = text[..^2].Trim();
            var kind = StateKind.Normal;
            foreach (var (marker, special) in Stereotypes)
            {
                int at = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                kind = special;
                text = text[..at].Trim();
                break;
            }
            string id = text;
            string? label = null;
            int alias = text.LastIndexOf(" as ", StringComparison.OrdinalIgnoreCase);
            if (alias > 0)
            {
                label = MermaidText.CleanLabel(text[..alias]);
                id = text[(alias + 4)..].Trim();
            }
            else if (LabelColon(text, 0) is > 0 and var colon)
            {
                label = MermaidText.CleanLabel(text[(colon + 1)..]);
                id = text[..colon].Trim();
            }
            else
            {
                id = MermaidPreprocessor.Unquote(id);
            }
            if (id.Length == 0) return;
            if (opens)
            {
                string? parent = sgStack.Count > 0 ? sgStack.Peek().Id : null;
                int css = id.IndexOf(":::", StringComparison.Ordinal);
                if (css > 0)
                {
                    styles.Assign(id[..css].Trim(), id[(css + 3)..].Trim());
                    id = id[..css].Trim();
                }
                var subgraph = new LayoutSubgraph { Id = id, Title = label ?? id, ParentId = parent };
                subgraphs.Add(subgraph);
                sgStack.Push(subgraph);
                return;
            }
            var state = EnsureState(id);
            if (label is not null) state.Label = label;
            if (kind != StateKind.Normal) state.Kind = kind;
        }

        // note right of X : text / note right of X … end note / note "text" as N
        void ParseNote(string text, ref int index)
        {
            int colon = LabelColon(text, 0);
            string head = (colon >= 0 ? text[..colon] : text).Trim();
            bool anchored = MermaidText.TryKeyword(head, "right of", out var owner) || MermaidText.TryKeyword(head, "left of", out owner);
            string body;
            if (colon >= 0)
            {
                body = MermaidText.CleanLabel(text[(colon + 1)..]);
            }
            else if (anchored)
            {
                var lines = new List<string>();
                int next = index + 1;
                while (next < doc.Lines.Count && !doc.Lines[next].Equals("end note", StringComparison.OrdinalIgnoreCase)) lines.Add(doc.Lines[next++]);
                // Without "end note" the following lines are statements, not text
                if (next == doc.Lines.Count) return;
                index = next;
                body = string.Join('\n', lines);
            }
            else
            {
                int alias = head.LastIndexOf(" as ", StringComparison.OrdinalIgnoreCase);
                body = MermaidText.CleanLabel(alias > 0 ? head[..alias] : head);
            }
            if (body.Length == 0 || (anchored && owner.Length == 0)) return;
            var target = anchored ? EnsureState(owner) : null;
            var note = new StateInfo { Id = $"\0note/{order.Count}", Label = body, Kind = StateKind.Note, ParentId = target?.ParentId ?? (sgStack.Count > 0 ? sgStack.Peek().Id : null) };
            order.Add(note);
            if (target is null) return;
            noteEdges.Add(edges.Count);
            edges.Add(new LayoutEdge { SourceId = target.Id, TargetId = note.Id });
        }

        foreach (var sg in subgraphs)
        {
            // "Composite : text" names the box
            if (states.TryGetValue(sg.Id, out var described) && (described.Label ?? described.Description) is not null) sg.Title = described.Text.Replace('\n', ' ');
        }

        // A transition to a composite state refers to its box, not to a second state of the same name
        var composites = subgraphs.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        order.RemoveAll(s => s.ParentId != s.Id && composites.Contains(s.Id));

        var layoutNodes = new List<LayoutNode>(order.Count);
        foreach (var s in order)
        {
            var flow = s.ParentId is null ? direction : subgraphs.FirstOrDefault(g => g.Id == s.ParentId)?.Direction ?? direction;
            bool horizontal = flow is LayoutDirection.LR or LayoutDirection.RL;
            var (tw, th) = s.Kind is StateKind.Normal or StateKind.Note ? SvgBuilder.MeasureMultiline(s.Text, svg.FontSize) : (0, 0);
            var (width, height, shape) = s.Kind switch
            {
                StateKind.Start or StateKind.End => (20, 20, FlowchartNodeShape.Circle),
                StateKind.Choice => (34, 34, FlowchartNodeShape.Diamond),
                StateKind.Fork => horizontal ? (10, 72, FlowchartNodeShape.Rectangle) : (72, 10, FlowchartNodeShape.Rectangle),
                _ => (Math.Max(s.Kind == StateKind.Note ? 60 : 88, tw + 28), Math.Max(38, th + 18), FlowchartNodeShape.Rectangle),
            };
            layoutNodes.Add(new LayoutNode { Id = s.Id, Width = width, Height = height, SubgraphId = s.ParentId, Shape = shape });
        }

        var layout = LayeredGraphLayout.Compute(layoutNodes, edges, subgraphs, direction, svg.Options.Limits, 38, 56, svg.Options.Padding, string.IsNullOrWhiteSpace(doc.Title) ? 0 : 28, labelFontSize: svg.EdgeLabelFontSize);
        svg.Title(layout.Width, 22, doc.Title);

        foreach (var sg in layout.Subgraphs)
        {
            if (sg.Width <= 0) continue;
            var style = new ShapeStyle { Fill = svg.Palette.ClusterFillHex, Stroke = svg.Palette.ClusterBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.3 };
            styles.Apply(sg.Id, ref style, useDefault: false);
            svg.Rect(sg.X, sg.Y, sg.Width, sg.Height, style.Fill, style.Stroke, style.StrokeWidth, 10, style.Dash);
        }

        string mEnd = svg.EnsureArrowMarker(svg.Palette.LineHex, "arrow");
        foreach (var le in layout.Edges)
        {
            bool isNote = noteEdges.Contains(le.Index);
            svg.EdgePath(le, svg.Palette.LineHex, isNote ? 1.2 : 1.5, isNote ? "4,4" : null, isNote ? null : mEnd);
            if (!string.IsNullOrWhiteSpace(le.Label)) svg.EdgeLabelPill(le.LabelX, le.LabelY, le.Label);
        }

        svg.ClusterTitles(layout.Subgraphs, svg.FontSize - 1, svg.Palette.TextHex, styles: styles);

        foreach (var s in order)
        {
            if (!layout.Nodes.TryGetValue(s.Id, out var ln)) continue;
            var style = new ShapeStyle { Fill = svg.Palette.NodeFillHex, Stroke = svg.Palette.NodeBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.5 };
            if (s.Kind is StateKind.Normal or StateKind.Choice) styles.Apply(s.Id, ref style);
            switch (s.Kind)
            {
                case StateKind.Start:
                    svg.Circle(ln.CenterX, ln.CenterY, 9, svg.Palette.LineHex, null, 0);
                    break;
                case StateKind.End:
                    svg.Circle(ln.CenterX, ln.CenterY, 10, svg.Palette.BackgroundHex, svg.Palette.LineHex, 1.8);
                    svg.Circle(ln.CenterX, ln.CenterY, 6, svg.Palette.LineHex, null, 0);
                    break;
                case StateKind.Choice:
                    svg.DrawNodeShape(FlowchartNodeShape.Diamond, ln.X, ln.Y, ln.Width, ln.Height, style.Fill, style.Stroke, style.StrokeWidth, style.Dash);
                    break;
                case StateKind.Fork:
                    svg.Rect(ln.X, ln.Y, ln.Width, ln.Height, svg.Palette.LineHex, null, 0, 3);
                    break;
                case StateKind.Note:
                    svg.DrawNodeShape(FlowchartNodeShape.Note, ln.X, ln.Y, ln.Width, ln.Height, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2);
                    svg.MultilineText(ln.CenterX, ln.CenterY, s.Text, svg.FontSize, svg.Palette.TextHex);
                    break;
                default:
                    svg.Rect(ln.X, ln.Y, ln.Width, ln.Height, style.Fill, style.Stroke, style.StrokeWidth, 10, style.Dash);
                    svg.MultilineText(ln.CenterX, ln.CenterY, s.Text, svg.FontSize, style.Text, "middle", "500");
                    break;
            }
        }

        return svg.Build(layout.Width, layout.Height, doc.AccTitle ?? doc.Title, doc.AccDescr);
    }

    private static readonly (string Marker, StateKind Kind)[] Stereotypes =
    [
        ("<<choice>>", StateKind.Choice), ("[[choice]]", StateKind.Choice),
        ("<<fork>>", StateKind.Fork), ("[[fork]]", StateKind.Fork),
        ("<<join>>", StateKind.Fork), ("[[join]]", StateKind.Fork),
    ];

    /// <summary>The first colon that is not part of <c>:::</c>.</summary>
    private static int LabelColon(string line, int from)
    {
        for (int i = from; i < line.Length; i++)
        {
            if (line[i] != ':') continue;
            if (i + 2 < line.Length && line[i + 1] == ':' && line[i + 2] == ':') i += 2;
            else return i;
        }
        return -1;
    }
}
