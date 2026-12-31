namespace StreamMark.Mermaid.Engine;

internal static class VennDiagram
{
    private const double LargestRadius = 92;
    private const double Gap = 14;

    private sealed class SetItem
    {
        public required string Id { get; init; }
        public required string Label { get; set; }
        public double? Size { get; set; }
        public double X, Y, R;
    }

    private sealed record Union(int[] Sets, string Label, double? Size);

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        string? title = doc.Title;
        List<SetItem> sets = [];
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        List<(string[] Ids, string Label, double? Size)> declared = [];
        var styles = new DiagramStyles();

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (MermaidText.TryKeyword(line, "title", out var rest)) title = MermaidText.CleanLabel(rest);
            else if (MermaidText.TryKeyword(line, "set", out rest))
            {
                var (target, label, size) = ParseItem(rest);
                string id = MermaidPreprocessor.Unquote(target);
                if (id.Length == 0) continue;
                if (index.TryGetValue(id, out int known))
                {
                    sets[known].Label = label ?? sets[known].Label;
                    sets[known].Size = size ?? sets[known].Size;
                }
                else if (sets.Count < svg.Options.Limits.MaxNodes)
                {
                    index[id] = sets.Count;
                    sets.Add(new SetItem { Id = id, Label = label ?? id, Size = size });
                }
            }
            else if (MermaidText.TryKeyword(line, "union", out rest) && declared.Count < svg.Options.Limits.MaxEdges)
            {
                var (target, label, size) = ParseItem(rest);
                declared.Add(([.. MermaidText.SplitList(target).Select(MermaidPreprocessor.Unquote)], label ?? string.Empty, size));
            }
            else
            {
                styles.TryParse(line);
            }
        }
        if (sets.Count == 0) return svg.Build(280, 140, doc.AccTitle ?? title, doc.AccDescr);

        List<Union> unions = [];
        foreach (var (ids, label, size) in declared)
        {
            int[] members = [.. ids.Where(index.ContainsKey).Select(id => index[id]).Distinct().Take(32)];
            if (members.Length >= 2) unions.Add(new Union(members, label, size));
        }

        double largest = sets.Max(s => s.Size ?? 0);
        foreach (var set in sets) set.R = Math.Max(34, LargestRadius * Math.Sqrt((set.Size ?? (largest > 0 ? largest : 1)) / (largest > 0 ? largest : 1)));
        Place(sets, unions, largest);

        double minX = sets.Min(s => s.X - s.R), minY = sets.Min(s => s.Y - s.R);
        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(title) ? 0 : 32);
        double chartW = sets.Max(s => s.X + s.R) - minX;
        double canvasW = Math.Max(chartW, SvgBuilder.MeasureText(title, svg.FontSize + 3)) + pad * 2;
        double shiftX = (canvasW - chartW) * 0.5 - minX;
        double canvasH = topY + sets.Max(s => s.Y + s.R) - minY + pad;
        svg.Title(canvasW, pad + 6, title);

        for (int i = 0; i < sets.Count; i++)
        {
            var set = sets[i];
            set.X += shiftX;
            set.Y += topY - minY;
            var style = new ShapeStyle { Fill = svg.Palette.SeriesColor(i), Stroke = svg.Palette.SeriesColor(i), StrokeWidth = 1.8, Text = svg.Palette.TextHex };
            styles.Apply(set.Id, ref style, useDefault: false);
            svg.Circle(set.X, set.Y, set.R, style.Fill, style.Stroke, style.StrokeWidth, 0.24);
        }
        for (int i = 0; i < sets.Count; i++) Label([i], sets[i].Label, 13, "700");
        foreach (var union in unions)
        {
            if (!string.IsNullOrWhiteSpace(union.Label)) Label(union.Sets, union.Label, 11.5, "600");
        }
        return svg.Build(canvasW, canvasH, doc.AccTitle ?? title, doc.AccDescr);

        void Label(ReadOnlySpan<int> members, string text, double size, string weight)
        {
            var (x, y, room) = Roomiest(sets, members);
            string wrapped = SvgBuilder.WrapText(text, size, Math.Max(56, room * 1.9));
            svg.MultilineText(x, y, wrapped, size, svg.Palette.TextHex, "middle", weight);
        }
    }

    /// <summary><c>A["Label"]:20</c></summary>
    private static (string Target, string? Label, double? Size) ParseItem(string rest)
    {
        double? size = null;
        int colon = rest.LastIndexOf(':');
        if (colon > rest.LastIndexOf(']') && MermaidText.TryNumber(rest.AsSpan(colon + 1), out double parsed))
        {
            size = parsed > 0 ? parsed : null;
            rest = rest[..colon];
        }
        int open = rest.IndexOf('['), close = rest.LastIndexOf(']');
        string? label = open >= 0 && close > open ? MermaidText.CleanLabel(rest[(open + 1)..close]) : null;
        return ((open >= 0 ? rest[..open] : rest).Trim(), string.IsNullOrEmpty(label) ? null : label, size);
    }

    /// <summary>
    /// Circles overlap exactly where a union says so. The wanted distance of each pair follows from the size of its union, and
    /// the positions from repeatedly moving every pair towards that distance.
    /// </summary>
    private static void Place(List<SetItem> sets, List<Union> unions, double largest)
    {
        int n = sets.Count;
        // Indexed by the smaller set, then the larger; zero where no union asks for a distance. Read for every pair in every round
        var wanted = new double[n * n];
        foreach (var union in unions)
        {
            for (int a = 0; a < union.Sets.Length; a++)
            {
                for (int b = a + 1; b < union.Sets.Length; b++)
                {
                    int first = Math.Min(union.Sets[a], union.Sets[b]), second = Math.Max(union.Sets[a], union.Sets[b]);
                    ref double known = ref wanted[first * n + second];
                    if (union.Sets.Length > 2 && known > 0) continue;
                    double r1 = sets[first].R, r2 = sets[second].R, small = Math.Min(r1, r2);
                    double distance = r1 + r2 - small * 0.75;
                    if (union.Sets.Length == 2 && union.Size is { } size && largest > 0)
                    {
                        // Keep the overlap and what is left of either circle wide enough for a label
                        double area = size / largest * Math.PI * LargestRadius * LargestRadius;
                        distance = Math.Clamp(DistanceForOverlap(r1, r2, area), Math.Abs(r1 - r2) + small * 0.5, r1 + r2 - small * 0.6);
                    }
                    known = distance;
                }
            }
        }

        double ring = n == 1 ? 0 : Math.Max(LargestRadius * 0.7, n * LargestRadius * 0.35);
        for (int i = 0; i < n; i++)
        {
            // Two sets side by side, otherwise the first on top
            double angle = i * Math.PI * 2 / n - (n == 2 ? Math.PI : Math.PI * 0.5);
            (sets[i].X, sets[i].Y) = (ring * Math.Cos(angle), ring * Math.Sin(angle));
        }
        int rounds = Math.Clamp(4_000_000 / Math.Max(1, n * n), 20, 400);
        for (int round = 0; round < rounds; round++)
        {
            double moved = 0;
            for (int a = 0; a < n; a++)
            {
                for (int b = a + 1; b < n; b++)
                {
                    var (p, q) = (sets[a], sets[b]);
                    double dx = q.X - p.X, dy = q.Y - p.Y, distance = Math.Max(0.01, Math.Sqrt(dx * dx + dy * dy));
                    double error;
                    if (wanted[a * n + b] is > 0 and var target) error = distance - target;
                    else if (distance < p.R + q.R + Gap) error = distance - p.R - q.R - Gap;
                    // Unrelated circles drift together slowly to keep the picture compact
                    else error = Math.Min(distance - p.R - q.R - Gap, 40) * 0.02;
                    double step = error * 0.25 / distance;
                    p.X += dx * step;
                    p.Y += dy * step;
                    q.X -= dx * step;
                    q.Y -= dy * step;
                    moved = Math.Max(moved, Math.Abs(error));
                }
            }
            if (moved < 0.2) break;
        }
    }

    private static double DistanceForOverlap(double r1, double r2, double area)
    {
        double near = Math.Abs(r1 - r2), far = r1 + r2;
        for (int i = 0; i < 30; i++)
        {
            double d = (near + far) * 0.5;
            if (Overlap(d) > area) near = d;
            else far = d;
        }
        return near;

        double Overlap(double d)
        {
            double a = Math.Acos(Math.Clamp((d * d + r1 * r1 - r2 * r2) / (2 * d * r1), -1, 1));
            double b = Math.Acos(Math.Clamp((d * d + r2 * r2 - r1 * r1) / (2 * d * r2), -1, 1));
            return r1 * r1 * (a - Math.Sin(2 * a) * 0.5) + r2 * r2 * (b - Math.Sin(2 * b) * 0.5);
        }
    }

    /// <summary>The point inside all <paramref name="members"/> farthest from their borders and from all other circles.</summary>
    private static (double X, double Y, double Room) Roomiest(List<SetItem> sets, ReadOnlySpan<int> members)
    {
        var first = sets[members[0]];
        foreach (int m in members) if (sets[m].R < first.R) first = sets[m];
        // The room is at most the radius of the first circle, so circles farther away than that never limit it
        List<(double X, double Y, double R, bool Inside)> near = [];
        for (int s = 0; s < sets.Count; s++)
        {
            var set = sets[s];
            bool inside = members.Contains(s);
            double reach = first.R * 2 + set.R, dx = set.X - first.X, dy = set.Y - first.Y;
            if (inside || dx * dx + dy * dy < reach * reach) near.Add((set.X, set.Y, set.R, inside));
        }
        int steps = sets.Count > 24 ? 6 : 14;
        (double X, double Y, double Room) best = (first.X, first.Y, double.MinValue);
        for (int i = -steps; i <= steps; i++)
        {
            for (int j = -steps; j <= steps; j++)
            {
                double x = first.X + first.R * j / steps, y = first.Y + first.R * i / steps, room = double.MaxValue;
                foreach (var circle in near)
                {
                    double distance = Math.Sqrt((x - circle.X) * (x - circle.X) + (y - circle.Y) * (y - circle.Y));
                    room = Math.Min(room, circle.Inside ? circle.R - distance : distance - circle.R);
                    if (room <= best.Room) break;
                }
                // Prefer the middle among equally good points
                if (room > best.Room + 0.5) best = (x, y, room);
            }
        }
        return best;
    }
}
