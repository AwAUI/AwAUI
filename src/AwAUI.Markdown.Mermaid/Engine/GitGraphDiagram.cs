namespace StreamMark.Mermaid.Engine;

internal static class GitGraphDiagram
{
    private const double IdSize = 11;
    private const double TagSize = 10.5;
    private const double Turn = 34;

    private sealed record Commit(string Id, string Label, int Branch, int Step, string Type, List<string> Tags, Commit? Parent, Commit? Merged);

    private struct Attributes
    {
        public string? Id, Message, Type, Order;
        public List<string> Tags;
        /// <summary>The first bare word or quoted text, which is a branch name or a message.</summary>
        public string? Text;
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var direction = LayoutDirection.LR;
        foreach (var token in doc.HeaderLine.Split([' ', '\t', ':'], StringSplitOptions.RemoveEmptyEntries).Skip(1)) direction = MermaidText.ParseDirection(token) ?? direction;

        List<string> branches = [];
        List<double> order = [];
        var branchIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        List<Commit?> heads = [];
        List<Commit> commits = [];
        int current = Branch("main", null);

        for (int i = 1; i < doc.Lines.Count && commits.Count < svg.Options.Limits.MaxNodes; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "commit", out var rest))
            {
                var a = Parse(rest);
                string id = a.Id ?? $"c{commits.Count + 1}";
                AddCommit(id, a.Message ?? a.Text ?? id, a.Type?.ToUpperInvariant() ?? "NORMAL", a.Tags, null);
            }
            else if (MermaidText.TryKeyword(line, "branch", out rest))
            {
                var a = Parse(rest);
                if (a.Text is null || branches.Count >= svg.Options.Limits.MaxNodes) continue;
                var head = heads[current];
                bool isNew = !branchIndex.ContainsKey(a.Text);
                current = Branch(a.Text, a.Order);
                if (isNew) heads[current] = head;
            }
            else if (MermaidText.TryKeyword(line, "checkout", out rest) || MermaidText.TryKeyword(line, "switch", out rest))
            {
                if (Parse(rest).Text is { } name && (branchIndex.ContainsKey(name) || branches.Count < svg.Options.Limits.MaxNodes)) current = Branch(name, null);
            }
            else if (MermaidText.TryKeyword(line, "merge", out rest))
            {
                var a = Parse(rest);
                if (a.Text is null) continue;
                var merged = branchIndex.TryGetValue(a.Text, out int from) ? heads[from] : null;
                string id = a.Id ?? $"merge {a.Text}";
                AddCommit(id, id, a.Type is null ? "MERGE" : a.Type.ToUpperInvariant(), a.Tags, merged);
            }
            else if (MermaidText.TryKeyword(line, "cherry-pick", out rest))
            {
                var a = Parse(rest);
                if (a.Id is null) continue;
                if (a.Tags.Count == 0) a.Tags.Add($"cherry-pick: {a.Id}");
                AddCommit(a.Id, a.Id, "CHERRY", a.Tags, null);
            }
        }

        // Lanes: unordered branches first, in the order they were created
        var laneOf = new int[branches.Count];
        int lane = 0;
        foreach (int b in Enumerable.Range(0, branches.Count).OrderBy(b => order[b])) laneOf[b] = lane++;

        bool horizontal = direction is LayoutDirection.LR or LayoutDirection.RL;
        bool reversed = direction is LayoutDirection.BT or LayoutDirection.RL;
        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(doc.Title) ? 0 : 30);

        var labels = commits.ConvertAll(c => SvgBuilder.WrapText(c.Label, IdSize, 110));
        double branchW = 0, labelW = 0, labelH = 0, tagW = 0;
        int tagRows = 0;
        foreach (var name in branches) branchW = Math.Max(branchW, SvgBuilder.MeasureText(name, 12) + 18);
        var slot = new double[commits.Count];
        for (int i = 0; i < slot.Length; i++)
        {
            var (w, h) = SvgBuilder.MeasureMultiline(labels[i], IdSize);
            double tags = 0;
            foreach (var tag in commits[i].Tags) tags = Math.Max(tags, SvgBuilder.MeasureText(tag, TagSize) + 12);
            (labelW, labelH, tagW) = (Math.Max(labelW, w), Math.Max(labelH, h), Math.Max(tagW, tags));
            tagRows = Math.Max(tagRows, commits[i].Tags.Count);
            slot[i] = horizontal ? Math.Max(58, Math.Max(w, tags) + 14) : Math.Max(46, Math.Max(h, commits[i].Tags.Count * 19) + 12);
        }

        // "Along" is the axis commits are laid out on and "across" the one of the lanes
        double above = horizontal ? 14 + tagRows * 19 : Math.Max(12 + tagW, branchW * 0.5);
        double laneSize = horizontal ? Math.Max(48, above + labelH + 18) : Math.Max(branchW + 14, above + labelW + 30);
        double alongStart = horizontal ? pad + branchW + 14 : topY + 34, alongEnd = alongStart;
        var along = new double[commits.Count];
        for (int i = 0; i < slot.Length; i++)
        {
            along[i] = alongEnd + slot[i] * 0.5;
            alongEnd += slot[i];
        }
        alongEnd = Math.Max(alongEnd, alongStart + 60);
        if (reversed)
        {
            // The start, where the branch names are, moves to the other end
            double length = alongEnd - alongStart, first = horizontal ? pad : topY;
            for (int i = 0; i < along.Length; i++) along[i] = first + length - (along[i] - alongStart);
        }
        double acrossStart = (horizontal ? topY : pad) + above;
        double Lane(int branch) => acrossStart + laneOf[branch] * laneSize;

        double acrossEnd = acrossStart + (branches.Count - 1) * laneSize + (horizontal ? labelH + 16 : Math.Max(labelW + 16, branchW * 0.5));
        double canvasW = Math.Max((horizontal ? alongEnd : acrossEnd) + pad, SvgBuilder.MeasureText(doc.Title, svg.FontSize + 3) + pad * 2);
        double canvasH = (horizontal ? acrossEnd : alongEnd) + pad;
        svg.Title(canvasW, pad + 6, doc.Title);

        for (int b = 0; b < branches.Count; b++)
        {
            string color = svg.Palette.SeriesColor(b);
            double w = SvgBuilder.MeasureText(branches[b], 12) + 18, across = Lane(b);
            if (horizontal)
            {
                double x = reversed ? alongEnd - branchW : pad + branchW - w;
                svg.Line(reversed ? pad : alongStart - 8, across, reversed ? x - 6 : alongEnd, across, svg.Palette.ClusterBorderHex, 1.0, "3,4");
                svg.Rect(x, across - 11, w, 22, color, null, 0, 5);
                svg.Text(x + w * 0.5, across, branches[b], 12, "#ffffff", "middle", "600");
            }
            else
            {
                double y = reversed ? alongEnd - 22 : topY;
                svg.Line(across, reversed ? topY : topY + 22, across, reversed ? y : alongEnd, svg.Palette.ClusterBorderHex, 1.0, "3,4");
                svg.Rect(across - w * 0.5, y, w, 22, color, null, 0, 5);
                svg.Text(across, y + 11, branches[b], 12, "#ffffff", "middle", "600");
            }
        }

        foreach (var c in commits)
        {
            if (c.Parent is { } parent) Connect(parent, c, svg.Palette.SeriesColor(c.Branch), turnAtStart: true);
            if (c.Merged is { } merged) Connect(merged, c, svg.Palette.SeriesColor(merged.Branch), turnAtStart: false);
        }
        for (int i = 0; i < commits.Count; i++)
        {
            var c = commits[i];
            string color = svg.Palette.SeriesColor(c.Branch);
            var (x, y) = At(along[i], Lane(c.Branch));
            DrawCommit(svg, c.Type, x, y, color);

            var (w, h) = SvgBuilder.MeasureMultiline(labels[i], IdSize);
            var (lx, ly) = horizontal ? (x - w * 0.5, y + 13) : (x + 15, y - h * 0.5);
            svg.Rect(lx - 2, ly, w + 4, h, svg.Palette.EdgeLabelHex, null, 0, 3, null, 0.85);
            svg.MultilineText(lx + w * 0.5, ly + h * 0.5, labels[i], IdSize, svg.Palette.MutedHex);
            for (int t = 0; t < c.Tags.Count; t++)
            {
                double tw = SvgBuilder.MeasureText(c.Tags[t], TagSize) + 12;
                var (tx, ty) = horizontal ? (x - tw * 0.5, y - 30 - t * 19) : (x - 14 - tw, y - c.Tags.Count * 9.5 + t * 19);
                svg.Rect(tx, ty, tw, 17, svg.Palette.ClusterFillHex, color, 1.2, 4);
                svg.Text(tx + tw * 0.5, ty + 8.5, c.Tags[t], TagSize, svg.Palette.TextHex, "middle", "600");
            }
        }
        return svg.Build(canvasW, canvasH, doc.AccTitle ?? doc.Title, doc.AccDescr);

        (double X, double Y) At(double a, double across) => horizontal ? (a, across) : (across, a);

        int Branch(string name, string? orderText)
        {
            if (branchIndex.TryGetValue(name, out int index)) return index;
            index = branches.Count;
            branchIndex[name] = index;
            branches.Add(name);
            heads.Add(null);
            order.Add(orderText is not null && MermaidText.TryNumber(orderText, out double given) ? given : index / 10_000.0);
            return index;
        }

        void AddCommit(string id, string label, string type, List<string> tags, Commit? merged)
        {
            var commit = new Commit(id, label, current, commits.Count, type, tags, heads[current], merged);
            commits.Add(commit);
            heads[current] = commit;
        }

        // Changes lanes next to one end and runs along a lane otherwise, so long connections do not cut through other commits
        void Connect(Commit from, Commit to, string color, bool turnAtStart)
        {
            double a1 = along[from.Step], a2 = along[to.Step], c1 = Lane(from.Branch), c2 = Lane(to.Branch);
            var (x1, y1) = At(a1, c1);
            var (x2, y2) = At(a2, c2);
            if (Math.Abs(c1 - c2) < 1)
            {
                svg.Line(x1, y1, x2, y2, color, 2.4);
                return;
            }
            double turn = Math.CopySign(Math.Min(Turn, Math.Abs(a2 - a1)), a2 - a1);
            double start = turnAtStart ? a1 : a2 - turn, end = turnAtStart ? a1 + turn : a2;
            var (sx, sy) = At(start, c1);
            var (p1x, p1y) = At((start + end) * 0.5, c1);
            var (p2x, p2y) = At((start + end) * 0.5, c2);
            var (ex, ey) = At(end, c2);
            svg.Path($"M {SvgBuilder.F(x1)} {SvgBuilder.F(y1)} L {SvgBuilder.F(sx)} {SvgBuilder.F(sy)} C {SvgBuilder.F(p1x)} {SvgBuilder.F(p1y)}, {SvgBuilder.F(p2x)} {SvgBuilder.F(p2y)}, {SvgBuilder.F(ex)} {SvgBuilder.F(ey)} L {SvgBuilder.F(x2)} {SvgBuilder.F(y2)}", "none", color, 2.4);
        }
    }

    private static void DrawCommit(SvgBuilder svg, string type, double x, double y, string color)
    {
        string back = svg.Palette.BackgroundHex;
        switch (type)
        {
            case "HIGHLIGHT":
                svg.Rect(x - 9, y - 9, 18, 18, color, back, 2, 3);
                svg.Rect(x - 4, y - 4, 8, 8, back, null, 0, 1);
                break;
            case "REVERSE":
                svg.Circle(x, y, 8, back, color, 2.5);
                svg.Line(x - 4, y - 4, x + 4, y + 4, color, 1.8);
                svg.Line(x + 4, y - 4, x - 4, y + 4, color, 1.8);
                break;
            case "MERGE":
                svg.Circle(x, y, 9, color, back, 2);
                svg.Circle(x, y, 4.5, back, null, 0);
                break;
            case "CHERRY":
                svg.Circle(x, y, 9, color, back, 2);
                svg.Circle(x - 3, y + 2, 2.3, back, null, 0);
                svg.Circle(x + 3, y + 2, 2.3, back, null, 0);
                svg.Line(x - 3, y, x, y - 5, back, 1);
                svg.Line(x + 3, y, x, y - 5, back, 1);
                break;
            default:
                svg.Circle(x, y, 7.5, color, back, 2);
                break;
        }
    }

    /// <summary>Reads <c>name id: "a: b" tag: "v1" type: HIGHLIGHT</c>. Keys inside quotes are text.</summary>
    private static Attributes Parse(string text)
    {
        var result = new Attributes { Tags = [] };
        string? key = null;
        for (int i = 0; i < text.Length;)
        {
            if (char.IsWhiteSpace(text[i]) || text[i] == ',')
            {
                i++;
                continue;
            }
            string token;
            bool quoted = text[i] == '"';
            int end;
            if (quoted)
            {
                end = text.IndexOf('"', i + 1);
                if (end < 0) end = text.Length;
                token = text[(i + 1)..end];
                i = Math.Min(text.Length, end + 1);
            }
            else
            {
                end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('"' or ',')) end++;
                token = text[i..end];
                i = end;
                // "id:x" and "id: x" are both fine
                int colon = token.IndexOf(':');
                if (key is null && colon > 0 && token[..colon].ToLowerInvariant() is "id" or "tag" or "type" or "msg" or "order" or "parent")
                {
                    key = token[..colon].ToLowerInvariant();
                    token = token[(colon + 1)..];
                    if (token.Length == 0) continue;
                }
            }
            switch (key)
            {
                case "id": result.Id = token; break;
                case "msg": result.Message = token; break;
                case "type": result.Type = token; break;
                case "order": result.Order = token; break;
                case "tag": if (token.Length > 0) result.Tags.Add(token); break;
                case null when token.Length > 0: result.Text ??= token; break;
            }
            key = null;
        }
        return result;
    }
}
