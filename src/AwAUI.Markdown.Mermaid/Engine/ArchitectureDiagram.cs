using System.Text;

namespace StreamMark.Mermaid.Engine;

internal static class ArchitectureDiagram
{
    private const string Junction = "junction";
    private const double LabelSize = 12.5;
    private const double GroupPadding = 18;
    private const double GroupHeader = 34;

    private sealed record Service(string Id, string Icon, string Label, string? Group);

    /// <summary>One end of an edge: a side of a service, or of the group around it when written as <c>id{group}</c>.</summary>
    private readonly record struct End(string Id, char Side, bool AtGroup);

    private sealed record Link(End From, End To, bool StartArrow, bool EndArrow, string? Label);

    private sealed record Route(int Link, List<(double X, double Y)> Points, double LabelX, double LabelY);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        List<Service> services = [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        List<LayoutSubgraph> groups = [];
        List<Link> links = [];
        var limits = svg.Options.Limits;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) title = MermaidText.CleanLabel(rest);
            else if (MermaidText.TryKeyword(line, "group", out rest))
            {
                var (id, _, label, parent) = ParseDeclaration(rest);
                if (id.Length > 0 && groups.Count < limits.MaxNodes && ids.Add(id)) groups.Add(new LayoutSubgraph { Id = id, Title = label.Length == 0 ? id : label, ParentId = parent });
            }
            else if (MermaidText.TryKeyword(line, "service", out rest))
            {
                var (id, icon, label, parent) = ParseDeclaration(rest);
                if (id.Length > 0 && services.Count < limits.MaxNodes && ids.Add(id)) services.Add(new Service(id, icon, SvgBuilder.WrapText(label.Length == 0 ? id : label, LabelSize, 150), parent));
            }
            else if (MermaidText.TryKeyword(line, "junction", out rest))
            {
                var (id, _, _, parent) = ParseDeclaration(rest);
                if (id.Length > 0 && services.Count < limits.MaxNodes && ids.Add(id)) services.Add(new Service(id, Junction, "", parent));
            }
            else if (links.Count < limits.MaxEdges && ParseLink(line) is { } link)
            {
                links.Add(link);
            }
        }

        List<LayoutNode> nodes = [with(capacity: services.Count)];
        foreach (var s in services)
        {
            var (w, h) = SvgBuilder.MeasureMultiline(s.Label, LabelSize);
            nodes.Add(s.Icon == Junction
                ? new LayoutNode { Id = s.Id, Width = 12, Height = 12, SubgraphId = s.Group }
                : new LayoutNode { Id = s.Id, Width = Math.Max(104, w + 28), Height = 41 + h, SubgraphId = s.Group });
        }
        double pad = svg.Options.Padding, topY = pad + (string.IsNullOrWhiteSpace(title) ? 0 : 28);
        var (routes, width, height) = OnGrid(nodes, groups, links, pad, topY) ?? InLayers(nodes, groups, links, svg, topY - pad);
        svg.Title(width, 22, title);

        foreach (var g in groups)
        {
            if (g.Width > 0) svg.Rect(g.X, g.Y, g.Width, g.Height, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.3, 8, "5,3");
        }
        string arrow = svg.EnsureArrowMarker(svg.Palette.LineHex, "arrow");
        var path = new StringBuilder();
        foreach (var route in routes)
        {
            var link = links[route.Link];
            path.Clear();
            foreach (var (x, y) in route.Points) path.Append(path.Length == 0 ? "M " : " L ").Append($"{SvgBuilder.F(x)} {SvgBuilder.F(y)}");
            svg.Path(path.ToString(), "none", svg.Palette.LineHex, 1.6, null, link.EndArrow ? arrow : null, link.StartArrow ? arrow : null);
        }
        foreach (var route in routes)
        {
            if (links[route.Link].Label is { } label) svg.EdgeLabelPill(route.LabelX, route.LabelY, label, 11);
        }
        svg.ClusterTitles(groups.FindAll(g => g.Width > 0), LabelSize, svg.Palette.TextHex, "700");
        for (int i = 0; i < services.Count; i++)
        {
            var (service, node) = (services[i], nodes[i]);
            if (service.Icon == Junction)
            {
                svg.Circle(node.CenterX, node.CenterY, 4, svg.Palette.LineHex, null, 0);
                continue;
            }
            svg.Rect(node.X, node.Y, node.Width, node.Height, svg.Palette.NodeFillHex, svg.Palette.NodeBorderHex, 1.5, 8);
            DrawIcon(svg, service.Icon, node.CenterX, node.Y + 18);
            svg.MultilineText(node.CenterX, node.Y + 33 + (node.Height - 41) * 0.5, service.Label, LabelSize, svg.Palette.TextHex, "middle", "600");
        }
        return svg.Build(width, height, doc.AccTitle ?? title, doc.AccDescr);
    }

    // ---------------------------------------------------------------- placement by sides

    /// <summary>
    /// Places services on a grid so that <c>a:R -- L:b</c> puts b to the right of a. Returns null when the sides contradict each
    /// other, a group would enclose a foreign service, or a line would run through one; layers handle those.
    /// </summary>
    private static (List<Route>, double, double)? OnGrid(List<LayoutNode> nodes, List<LayoutSubgraph> groups, List<Link> links, double pad, double topY)
    {
        if (links.Count == 0) return null;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++) index[nodes[i].Id] = i;
        var neighbors = new List<(int Node, int DX, int DY)>[nodes.Count];
        for (int i = 0; i < neighbors.Length; i++) neighbors[i] = [];
        foreach (var link in links)
        {
            if (!index.TryGetValue(link.From.Id, out int a) || !index.TryGetValue(link.To.Id, out int b)) continue;
            var (ax, ay) = Outward(link.From.Side);
            var (bx, by) = Outward(link.To.Side);
            int dx = Math.Sign(ax - bx), dy = Math.Sign(ay - by);
            if (a == b || (ax, ay) == (0, 0) || (bx, by) == (0, 0) || (dx, dy) == (0, 0)) return null;
            neighbors[a].Add((b, dx, dy));
            neighbors[b].Add((a, -dx, -dy));
        }

        var cell = new (int X, int Y)[nodes.Count];
        var placed = new bool[nodes.Count];
        var taken = new HashSet<(int, int)>();
        int nextX = 0;
        var queue = new Queue<int>();
        for (int root = 0; root < nodes.Count; root++)
        {
            if (placed[root]) continue;
            List<int> part = [];
            var used = new HashSet<(int, int)> { (0, 0) };
            (cell[root], placed[root]) = ((0, 0), true);
            queue.Enqueue(root);
            while (queue.TryDequeue(out int n))
            {
                part.Add(n);
                foreach (var (other, dx, dy) in neighbors[n])
                {
                    if (placed[other]) continue;
                    var at = (X: cell[n].X + dx, Y: cell[n].Y + dy);
                    // A taken cell moves the service sideways: 1, -1, 2, -2, …
                    for (int k = 1; !used.Add(at); k++)
                    {
                        int shift = k % 2 == 1 ? (k + 1) / 2 : -k / 2;
                        at = dx != 0 ? (cell[n].X + dx, cell[n].Y + dy + shift) : (cell[n].X + shift, cell[n].Y + dy);
                    }
                    (cell[other], placed[other]) = (at, true);
                    queue.Enqueue(other);
                }
            }
            int minX = part.Min(n => cell[n].X), minY = part.Min(n => cell[n].Y);
            foreach (int n in part)
            {
                cell[n] = (cell[n].X - minX + nextX, cell[n].Y - minY);
                taken.Add(cell[n]);
            }
            nextX = part.Max(n => cell[n].X) + 1;
        }
        if (taken.Count != nodes.Count) return null;

        var groupIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int g = 0; g < groups.Count; g++) groupIndex[groups[g].Id] = g;
        var depth = new int[groups.Count];
        for (int g = 0; g < groups.Count; g++)
        {
            for (int p = g; groups[p].ParentId is { } parent && groupIndex.TryGetValue(parent, out p);)
            {
                if (++depth[g] > groups.Count) return null;
            }
        }
        int nesting = groups.Count == 0 ? 0 : depth.Max() + 1;
        var columns = Tracks(cell.Select(c => c.X), nodes.ConvertAll(n => n.Width), 64 + nesting * GroupPadding * 2);
        var rows = Tracks(cell.Select(c => c.Y), nodes.ConvertAll(n => n.Height), 52 + nesting * (GroupPadding + GroupHeader));
        for (int i = 0; i < nodes.Count; i++)
        {
            nodes[i].X = columns[cell[i].X] - nodes[i].Width * 0.5;
            nodes[i].Y = rows[cell[i].Y] - nodes[i].Height * 0.5;
        }

        // Boxes around the members, innermost groups first
        var box = new (double X1, double Y1, double X2, double Y2)[groups.Count];
        Array.Fill(box, (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue));
        foreach (var node in nodes)
        {
            if (node.SubgraphId is { } id && groupIndex.TryGetValue(id, out int g)) Include(g, node.X, node.Y, node.X + node.Width, node.Y + node.Height);
        }
        foreach (int g in Enumerable.Range(0, groups.Count).OrderByDescending(g => depth[g]))
        {
            if (box[g].X1 > box[g].X2) return null;
            ref var b = ref box[g];
            b = (b.X1 - GroupPadding, b.Y1 - GroupHeader, b.X2 + GroupPadding, b.Y2 + GroupPadding);
            b.X2 = Math.Max(b.X2, b.X1 + SvgBuilder.MeasureText(groups[g].Title, LabelSize) + 28);
            if (groups[g].ParentId is { } parent && groupIndex.TryGetValue(parent, out int p)) Include(p, b.X1, b.Y1, b.X2, b.Y2);
        }
        for (int g = 0; g < groups.Count; g++)
        {
            foreach (var node in nodes)
            {
                if (!IsInside(node.SubgraphId, g) && Overlaps(box[g], (node.X, node.Y, node.X + node.Width, node.Y + node.Height))) return null;
            }
            for (int other = g + 1; other < groups.Count; other++)
            {
                if (!IsInside(groups[other].Id, g) && !IsInside(groups[g].Id, other) && Overlaps(box[g], box[other])) return null;
            }
        }

        List<Route> routes = [];
        for (int l = 0; l < links.Count; l++)
        {
            var link = links[l];
            if (!index.TryGetValue(link.From.Id, out int a) || !index.TryGetValue(link.To.Id, out int b)) continue;
            var start = Anchor(nodes[a], link.From);
            var end = Anchor(nodes[b], link.To);
            bool fromSideways = link.From.Side is 'L' or 'R', toSideways = link.To.Side is 'L' or 'R';
            List<(double X, double Y)> points = [start];
            if (fromSideways != toSideways)
            {
                points.Add(fromSideways ? (end.X, start.Y) : (start.X, end.Y));
            }
            else if (Math.Abs(fromSideways ? start.Y - end.Y : start.X - end.X) > 0.5)
            {
                double middle = fromSideways ? (start.X + end.X) * 0.5 : (start.Y + end.Y) * 0.5;
                points.Add(fromSideways ? (middle, start.Y) : (start.X, middle));
                points.Add(fromSideways ? (middle, end.Y) : (end.X, middle));
            }
            points.Add(end);
            // The line has to leave and enter on the sides that were asked for
            if (!Leaves(points[0], points[1], link.From.Side) || !Leaves(points[^1], points[^2], link.To.Side)) return null;
            for (int p = 1; p < points.Count; p++)
            {
                var (u, v) = (points[p - 1], points[p]);
                var span = (Math.Min(u.X, v.X), Math.Min(u.Y, v.Y), Math.Max(u.X, v.X), Math.Max(u.Y, v.Y));
                foreach (var node in nodes)
                {
                    if (Overlaps(span, (node.X + 1, node.Y + 1, node.X + node.Width - 1, node.Y + node.Height - 1))) return null;
                }
            }
            int longest = 1;
            for (int p = 2; p < points.Count; p++) if (Length(p) > Length(longest)) longest = p;
            routes.Add(new Route(l, points, (points[longest - 1].X + points[longest].X) * 0.5, (points[longest - 1].Y + points[longest].Y) * 0.5));

            double Length(int p) => Math.Abs(points[p].X - points[p - 1].X) + Math.Abs(points[p].Y - points[p - 1].Y);
        }

        double left = double.MaxValue, top = double.MaxValue, right = 0, bottom = 0;
        foreach (var node in nodes) Extend(node.X, node.Y, node.X + node.Width, node.Y + node.Height);
        foreach (var b in box) Extend(b.X1, b.Y1, b.X2, b.Y2);
        double moveX = pad - left, moveY = topY - top;
        foreach (var node in nodes) (node.X, node.Y) = (node.X + moveX, node.Y + moveY);
        for (int g = 0; g < groups.Count; g++)
        {
            (groups[g].X, groups[g].Y, groups[g].Width, groups[g].Height) = (box[g].X1 + moveX, box[g].Y1 + moveY, box[g].X2 - box[g].X1, box[g].Y2 - box[g].Y1);
        }
        groups.Sort((a, b) => depth[groupIndex[a.Id]].CompareTo(depth[groupIndex[b.Id]]));
        routes = routes.ConvertAll(r => new Route(r.Link, r.Points.ConvertAll(p => (p.X + moveX, p.Y + moveY)), r.LabelX + moveX, r.LabelY + moveY));
        return (routes, right + moveX + pad, bottom + moveY + pad);

        void Extend(double x1, double y1, double x2, double y2) =>
            (left, top, right, bottom) = (Math.Min(left, x1), Math.Min(top, y1), Math.Max(right, x2), Math.Max(bottom, y2));

        void Include(int g, double x1, double y1, double x2, double y2)
        {
            ref var b = ref box[g];
            b = (Math.Min(b.X1, x1), Math.Min(b.Y1, y1), Math.Max(b.X2, x2), Math.Max(b.Y2, y2));
        }

        bool IsInside(string? group, int g)
        {
            while (group is not null && groupIndex.TryGetValue(group, out int at))
            {
                if (at == g) return true;
                group = groups[at].ParentId;
            }
            return false;
        }

        (double X, double Y) Anchor(LayoutNode node, End end)
        {
            var (x1, y1, x2, y2) = end.AtGroup && node.SubgraphId is { } id && groupIndex.TryGetValue(id, out int g)
                ? box[g] : (node.X, node.Y, node.X + node.Width, node.Y + node.Height);
            return end.Side switch
            {
                'L' => (x1, node.CenterY),
                'R' => (x2, node.CenterY),
                'T' => (node.CenterX, y1),
                _ => (node.CenterX, y2),
            };
        }
    }

    private static bool Leaves((double X, double Y) from, (double X, double Y) to, char side) => side switch
    {
        'L' => to.X < from.X,
        'R' => to.X > from.X,
        'T' => to.Y < from.Y,
        _ => to.Y > from.Y,
    };

    private static bool Overlaps((double X1, double Y1, double X2, double Y2) a, (double X1, double Y1, double X2, double Y2) b) =>
        a.X1 < b.X2 && b.X1 < a.X2 && a.Y1 < b.Y2 && b.Y1 < a.Y2;

    /// <summary>Center of each column or row.</summary>
    private static double[] Tracks(IEnumerable<int> cells, List<double> sizes, double gap)
    {
        int[] at = [.. cells];
        var size = new double[at.Max() + 1];
        for (int i = 0; i < at.Length; i++) size[at[i]] = Math.Max(size[at[i]], sizes[i]);
        double position = 0;
        for (int i = 0; i < size.Length; i++)
        {
            double extent = size[i];
            size[i] = position + extent * 0.5;
            position += extent + gap;
        }
        return size;
    }

    private static (int X, int Y) Outward(char side) => side switch { 'L' => (-1, 0), 'R' => (1, 0), 'T' => (0, -1), 'B' => (0, 1), _ => (0, 0) };

    // ---------------------------------------------------------------- placement in layers

    private static (List<Route>, double, double) InLayers(List<LayoutNode> nodes, List<LayoutSubgraph> groups, List<Link> links, SvgBuilder svg, double topOffset)
    {
        var groupOf = nodes.ToDictionary(n => n.Id, n => n.SubgraphId, StringComparer.Ordinal);
        var reversed = new bool[links.Count];
        List<LayoutEdge> edges = [with(capacity: links.Count)];
        for (int i = 0; i < links.Count; i++)
        {
            var link = links[i];
            string from = Target(link.From, link.To), to = Target(link.To, link.From);
            // What is attached to the left or top comes earlier in the flow
            reversed[i] = link.From.Side is 'L' or 'T' || (link.From.Side == '\0' && link.To.Side is 'R' or 'B');
            edges.Add(new LayoutEdge { SourceId = reversed[i] ? to : from, TargetId = reversed[i] ? from : to, Label = link.Label });
        }
        var layout = LayeredGraphLayout.Compute(nodes, edges, groups, LayoutDirection.LR, svg.Options.Limits, 40, 64, svg.Options.Padding, topOffset, labelFontSize: 11);
        List<Route> routes = [with(capacity: layout.Edges.Count)];
        foreach (var le in layout.Edges)
        {
            List<(double X, double Y)> points = [with(capacity: le.Points.Count * 2)];
            for (int p = 0; p < le.Points.Count; p++)
            {
                if (p > 0 && !le.IsLoop && Math.Abs(le.Points[p].Y - le.Points[p - 1].Y) > 0.5)
                {
                    double middle = (le.Points[p].X + le.Points[p - 1].X) * 0.5;
                    points.Add((middle, le.Points[p - 1].Y));
                    points.Add((middle, le.Points[p].Y));
                }
                points.Add(le.Points[p]);
            }
            if (points.Count < 2) continue;
            if (reversed[le.Index]) points.Reverse();
            routes.Add(new Route(le.Index, points, le.LabelX, le.LabelY));
        }
        return (routes, layout.Width, layout.Height);

        string Target(End end, End other) =>
            end.AtGroup && groupOf.TryGetValue(end.Id, out var group) && group is not null && groupOf.GetValueOrDefault(other.Id) != group ? group : end.Id;
    }

    // ---------------------------------------------------------------- icons

    private static void DrawIcon(SvgBuilder svg, string icon, double cx, double cy)
    {
        string color = svg.Palette.AccentHex, back = svg.Palette.BackgroundHex;
        // Icon packs are not available; their names often still tell what is meant
        string name = icon.ToLowerInvariant();
        if (Has("database", "sql", "dynamo", "aurora", "mongo", "redis", "rds"))
        {
            svg.Path($"M {SvgBuilder.F(cx - 9)} {SvgBuilder.F(cy - 5)} L {SvgBuilder.F(cx - 9)} {SvgBuilder.F(cy + 6)} A 9 3.5 0 0 0 {SvgBuilder.F(cx + 9)} {SvgBuilder.F(cy + 6)} L {SvgBuilder.F(cx + 9)} {SvgBuilder.F(cy - 5)}", back, color, 1.4);
            svg.Ellipse(cx, cy - 5, 9, 3.5, back, color, 1.4);
        }
        else if (Has("cloud"))
        {
            svg.Path($"M {SvgBuilder.F(cx - 7)} {SvgBuilder.F(cy + 6)} A 4.5 4.5 0 0 1 {SvgBuilder.F(cx - 7)} {SvgBuilder.F(cy - 2)} A 6 6 0 0 1 {SvgBuilder.F(cx + 4)} {SvgBuilder.F(cy - 4)} A 5 5 0 0 1 {SvgBuilder.F(cx + 7)} {SvgBuilder.F(cy + 6)} Z", back, color, 1.4);
        }
        else if (Has("internet", "globe", "web", "gateway", "cdn"))
        {
            svg.Circle(cx, cy, 8, back, color, 1.4);
            svg.Ellipse(cx, cy, 3.6, 8, "none", color, 1.1);
            svg.Line(cx - 8, cy, cx + 8, cy, color, 1.1);
        }
        else if (Has("disk", "storage", "s3", "bucket", "glacier"))
        {
            svg.Rect(cx - 9, cy - 8, 18, 16, back, color, 1.4, 2);
            svg.Circle(cx, cy - 1, 5, "none", color, 1.2);
            svg.Circle(cx, cy - 1, 1.3, color, null, 0);
            svg.Line(cx - 6, cy + 6, cx - 3, cy + 6, color, 1.2);
        }
        else
        {
            for (int row = 0; row < 2; row++)
            {
                double y = cy - 8 + row * 8.5;
                svg.Rect(cx - 9, y, 18, 7.5, back, color, 1.4, 1.5);
                svg.Circle(cx - 5.5, y + 3.75, 1.2, color, null, 0);
                svg.Line(cx - 1, y + 3.75, cx + 6, y + 3.75, color, 1.1);
            }
        }

        bool Has(params ReadOnlySpan<string> words)
        {
            foreach (var word in words) if (name.Contains(word, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    // ---------------------------------------------------------------- parsing

    /// <summary><c>id(icon)[Label] in parent</c></summary>
    private static (string Id, string Icon, string Label, string? Parent) ParseDeclaration(string rest)
    {
        string? parent = null;
        int close = rest.LastIndexOf(']');
        int inside = rest.LastIndexOf(" in ", StringComparison.OrdinalIgnoreCase);
        if (inside > 0 && inside > close - 1)
        {
            parent = rest[(inside + 4)..].Trim();
            rest = rest[..inside].TrimEnd();
        }
        string label = string.Empty, icon = "server";
        int open = rest.IndexOf('[');
        if (open >= 0 && close > open)
        {
            label = MermaidText.CleanLabel(rest[(open + 1)..close]);
            rest = rest[..open].TrimEnd();
        }
        int left = rest.IndexOf('('), right = rest.LastIndexOf(')');
        if (left >= 0 && right > left)
        {
            icon = rest[(left + 1)..right].Trim();
            rest = rest[..left];
        }
        return (rest.Trim(), icon, label, parent);
    }

    /// <summary><c>a:R &lt;--> L:b{group}</c>, or with a label <c>a:R -[text]-> L:b</c>.</summary>
    private static Link? ParseLink(string line)
    {
        int plain = line.IndexOf("--", StringComparison.Ordinal), labeled = line.IndexOf("-[", StringComparison.Ordinal);
        string? label = null;
        int start, end;
        if (labeled >= 0 && (plain < 0 || labeled < plain))
        {
            int close = line.IndexOf("]-", labeled, StringComparison.Ordinal);
            if (close < 0) return null;
            label = MermaidText.CleanLabel(line[(labeled + 2)..close]);
            (start, end) = (labeled, close + 2);
        }
        else if (plain >= 0)
        {
            (start, end) = (plain, plain + 2);
        }
        else
        {
            return null;
        }
        string left = line[..start].TrimEnd(), right = line[end..].TrimStart();
        bool startArrow = left.EndsWith('<'), endArrow = right.StartsWith('>');
        var from = ParseEnd(startArrow ? left[..^1] : left, sideFirst: false);
        var to = ParseEnd(endArrow ? right[1..] : right, sideFirst: true);
        return from.Id.Length == 0 || to.Id.Length == 0 ? null : new Link(from, to, startArrow, endArrow, string.IsNullOrEmpty(label) ? null : label);
    }

    private static End ParseEnd(string text, bool sideFirst)
    {
        bool atGroup = text.Contains("{group}", StringComparison.OrdinalIgnoreCase);
        if (atGroup) text = text.Replace("{group}", "", StringComparison.OrdinalIgnoreCase);
        int colon = text.IndexOf(':');
        if (colon < 0) return new End(text.Trim(), '\0', atGroup);
        string left = text[..colon].Trim(), right = text[(colon + 1)..].Trim();
        // "db:L" left of the link and "L:db" right of it. The other way round is accepted when it is unambiguous
        if (!IsSide(sideFirst ? left : right) && IsSide(sideFirst ? right : left)) sideFirst = !sideFirst;
        var (id, side) = sideFirst ? (right, left) : (left, right);
        return new End(id, IsSide(side) ? char.ToUpperInvariant(side[0]) : '\0', atGroup);

        static bool IsSide(string token) => token.Length == 1 && char.ToUpperInvariant(token[0]) is 'L' or 'R' or 'T' or 'B';
    }
}
