using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace StreamMark.Mermaid.Engine;

internal static class SankeyDiagram
{
    private const double NodeW = 16;
    private const double NodeGap = 16;
    private const double LabelSize = 12;

    private sealed class Node(string name)
    {
        public readonly string Name = name;
        public readonly List<int> In = [], Out = [];
        public double InSum, OutSum, X, Y, Height;
        public int Column;
        public double Value => Math.Max(InSum, OutSum);
        public double Middle => Y + Height * 0.5;
    }

    private struct Flow
    {
        public int From, To;
        public double Value, FromY, ToY;
        /// <summary>Closes a cycle and does not take part in assigning columns.</summary>
        public bool Back;
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var limits = svg.Options.Limits;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        List<Node> nodes = [];
        List<Flow> list = [];
        List<string> fields = [];
        for (int i = 1; i < doc.Lines.Count && list.Count < limits.MaxEdges; i++)
        {
            ParseCsv(doc.Lines[i], fields);
            if (fields.Count < 3 || fields[0].Length == 0 || fields[1].Length == 0 || !MermaidText.TryNumber(fields[2], out double value) || value <= 0) continue;
            int from = NodeOf(fields[0]), to = NodeOf(fields[1]);
            if (from < 0 || to < 0 || from == to) continue;
            nodes[from].Out.Add(list.Count);
            nodes[to].In.Add(list.Count);
            nodes[from].OutSum += value;
            nodes[to].InSum += value;
            list.Add(new Flow { From = from, To = to, Value = value });
        }
        if (list.Count == 0) return svg.Build(300, 120, doc.AccTitle ?? doc.Title, doc.AccDescr);

        var flows = CollectionsMarshal.AsSpan(list);
        int columnCount = AssignColumns(nodes, flows);
        var columns = new List<Node>[columnCount];
        for (int c = 0; c < columnCount; c++) columns[c] = [];
        foreach (var node in nodes) columns[node.Column].Add(node);

        // One scale for all columns, so equal amounts look equal everywhere
        int tallest = columns.Max(c => c.Count);
        double chartH = Math.Clamp(tallest * 46, 260, 4000);
        double scale = double.MaxValue;
        foreach (var column in columns)
        {
            double total = 0;
            foreach (var node in column) total += node.Value;
            scale = Math.Min(scale, Math.Max(60, chartH - (column.Count - 1) * NodeGap) / total);
        }
        foreach (var node in nodes) node.Height = Math.Max(3, node.Value * scale);
        Arrange(columns, flows, nodes, chartH);

        var labels = nodes.ConvertAll(n => SvgBuilder.WrapText($"{n.Name} {n.Value.ToString("0.##", CultureInfo.InvariantCulture)}", LabelSize, 150));
        double labelW = 0, firstW = 0;
        for (int n = 0; n < nodes.Count; n++)
        {
            double w = SvgBuilder.MeasureMultiline(labels[n], LabelSize).Width + 8;
            if (nodes[n].Column == 0) firstW = Math.Max(firstW, w);
            else labelW = Math.Max(labelW, w);
        }

        double pad = svg.Options.Padding;
        double topY = pad + (string.IsNullOrWhiteSpace(doc.Title) ? 4 : 34);
        double columnStep = NodeW + Math.Max(140, labelW + 40);
        double left = pad + firstW;
        double bottom = 0, top = double.MaxValue;
        foreach (var node in nodes)
        {
            node.X = left + node.Column * columnStep;
            (top, bottom) = (Math.Min(top, node.Y), Math.Max(bottom, node.Y + node.Height));
        }
        foreach (var node in nodes) node.Y += topY - top + 6;
        double canvasW = left + (columnCount - 1) * columnStep + NodeW + labelW + pad;
        double canvasH = topY + bottom - top + 12 + pad;
        svg.Title(canvasW, pad + 6, doc.Title);

        StackFlows(nodes, flows, scale);
        var path = new StringBuilder();
        foreach (ref readonly var flow in flows)
        {
            double h = Math.Max(1, flow.Value * scale), y1 = flow.FromY, y2 = flow.ToY;
            double x1 = nodes[flow.From].X + NodeW, x2 = nodes[flow.To].X, bend = (x2 - x1) * 0.5;
            // Flows going back leave to the right and arrive from the left all the same
            if (x2 <= x1) bend = 60;
            path.Clear();
            path.Append($"M {SvgBuilder.F(x1)} {SvgBuilder.F(y1)} C {SvgBuilder.F(x1 + bend)} {SvgBuilder.F(y1)}, {SvgBuilder.F(x2 - bend)} {SvgBuilder.F(y2)}, {SvgBuilder.F(x2)} {SvgBuilder.F(y2)}");
            path.Append($" L {SvgBuilder.F(x2)} {SvgBuilder.F(y2 + h)} C {SvgBuilder.F(x2 - bend)} {SvgBuilder.F(y2 + h)}, {SvgBuilder.F(x1 + bend)} {SvgBuilder.F(y1 + h)}, {SvgBuilder.F(x1)} {SvgBuilder.F(y1 + h)} Z");
            svg.Path(path.ToString(), svg.Palette.SeriesColor(flow.From), null, 0, null, null, null, 0.36);
        }
        for (int n = 0; n < nodes.Count; n++)
        {
            var node = nodes[n];
            svg.Rect(node.X, node.Y, NodeW, node.Height, svg.Palette.SeriesColor(n), null, 0, Math.Min(3, node.Height * 0.4));
            bool before = node.Column == 0;
            svg.MultilineText(before ? node.X - 8 : node.X + NodeW + 8, node.Middle, labels[n], LabelSize, svg.Palette.TextHex, before ? "end" : "start", "600");
        }
        return svg.Build(canvasW, canvasH, doc.AccTitle ?? doc.Title, doc.AccDescr);

        int NodeOf(string name)
        {
            if (index.TryGetValue(name, out int at)) return at;
            if (nodes.Count >= limits.MaxNodes) return -1;
            index[name] = nodes.Count;
            nodes.Add(new Node(name));
            return nodes.Count - 1;
        }
    }

    /// <summary>Longest path from the sources; nodes nothing leaves go to the last column. Returns the number of columns.</summary>
    private static int AssignColumns(List<Node> nodes, Span<Flow> flows)
    {
        // Depth-first search: an edge to a node still on the stack closes a cycle. The finishing order reversed is topological
        var state = new byte[nodes.Count];
        var finished = new List<int>(nodes.Count);
        var stack = new Stack<(int Node, int Next)>();
        for (int root = 0; root < nodes.Count; root++)
        {
            if (state[root] != 0) continue;
            state[root] = 1;
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                var (n, next) = stack.Pop();
                if (next == nodes[n].Out.Count)
                {
                    state[n] = 2;
                    finished.Add(n);
                    continue;
                }
                stack.Push((n, next + 1));
                ref var flow = ref flows[nodes[n].Out[next]];
                if (state[flow.To] == 1) flow.Back = true;
                if (state[flow.To] != 0) continue;
                state[flow.To] = 1;
                stack.Push((flow.To, 0));
            }
        }
        int last = 1;
        for (int i = finished.Count - 1; i >= 0; i--)
        {
            var node = nodes[finished[i]];
            foreach (int f in node.Out)
            {
                if (flows[f].Back) continue;
                var target = nodes[flows[f].To];
                target.Column = Math.Max(target.Column, node.Column + 1);
                last = Math.Max(last, target.Column);
            }
        }
        foreach (var node in nodes) if (node.Out.Count == 0) node.Column = last;
        return last + 1;
    }

    /// <summary>Orders and places the nodes of each column near the flows they are connected to.</summary>
    private static void Arrange(List<Node>[] columns, Span<Flow> flows, List<Node> nodes, double height)
    {
        foreach (var column in columns)
        {
            double y = 0;
            foreach (var node in column)
            {
                node.Y = y;
                y += node.Height + NodeGap;
            }
            foreach (var node in column) node.Y += (height - y + NodeGap) * 0.5;
        }
        for (int sweep = 0; sweep < 12; sweep++)
        {
            bool down = sweep % 2 == 0;
            for (int i = 0; i < columns.Length; i++)
            {
                var column = columns[down ? i : columns.Length - 1 - i];
                foreach (var node in column)
                {
                    double sum = 0, weight = 0;
                    foreach (int f in down ? node.In : node.Out)
                    {
                        sum += nodes[down ? flows[f].From : flows[f].To].Middle * flows[f].Value;
                        weight += flows[f].Value;
                    }
                    if (weight > 0) node.Y = sum / weight - node.Height * 0.5;
                }
                column.Sort(static (a, b) => a.Middle.CompareTo(b.Middle));
                double floor = 0;
                foreach (var node in column)
                {
                    node.Y = Math.Max(node.Y, floor);
                    floor = node.Y + node.Height + NodeGap;
                }
                double ceiling = height;
                for (int n = column.Count - 1; n >= 0; n--)
                {
                    column[n].Y = Math.Min(column[n].Y, ceiling - column[n].Height);
                    ceiling = column[n].Y - NodeGap;
                }
            }
        }
    }

    /// <summary>Stacks the flows at each node in the order of their other ends, so they do not cross right at the node.</summary>
    private static void StackFlows(List<Node> nodes, Span<Flow> flows, double scale)
    {
        var ends = new double[flows.Length];
        for (int f = 0; f < ends.Length; f++) ends[f] = nodes[flows[f].To].Middle;
        foreach (var node in nodes)
        {
            node.Out.Sort((a, b) => ends[a].CompareTo(ends[b]));
            double y = node.Y;
            foreach (int f in node.Out)
            {
                flows[f].FromY = y;
                y += flows[f].Value * scale;
            }
        }
        for (int f = 0; f < ends.Length; f++) ends[f] = nodes[flows[f].From].Middle;
        foreach (var node in nodes)
        {
            node.In.Sort((a, b) => ends[a].CompareTo(ends[b]));
            double y = node.Y;
            foreach (int f in node.In)
            {
                flows[f].ToY = y;
                y += flows[f].Value * scale;
            }
        }
    }

    /// <summary>Fields may be quoted to contain commas; a quote inside of them is doubled.</summary>
    private static void ParseCsv(string line, List<string> fields)
    {
        fields.Clear();
        var field = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i <= line.Length; i++)
        {
            if (i == line.Length || (line[i] == ',' && !quoted))
            {
                fields.Add(field.ToString().Trim());
                field.Clear();
            }
            else if (line[i] != '"')
            {
                field.Append(line[i]);
            }
            else if (quoted && i + 1 < line.Length && line[i + 1] == '"')
            {
                field.Append('"');
                i++;
            }
            else
            {
                quoted = !quoted;
            }
        }
    }
}
