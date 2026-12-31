using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal static class BlockDiagram
{
    private const int MaxNesting = 32;
    private const double GroupPadding = 12;

    /// <summary>A block, an empty cell, or a group holding a grid of its own.</summary>
    private sealed class Block
    {
        public string? Id;
        public string? Title;
        public int Span = 1;
        public bool Implicit;
        public string? Arrow;
        public FlowchartNode? Node;
        public List<Block>? Children;
        /// <summary>0: a single row.</summary>
        public int Columns;
        public double X, Y, W, H, NaturalW, NaturalH;
        public double[] RowHeights = [];
        public double CenterX => X + W * 0.5;
        public double CenterY => Y + H * 0.5;
        public double Header => string.IsNullOrEmpty(Title) ? 0 : 22;
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var parser = new FlowchartParser(svg.Options.Limits);
        var root = new Block { Children = [] };
        var open = new Stack<Block>([root]);
        var known = new Dictionary<string, (Block Block, Block Parent)>(StringComparer.Ordinal);
        int ignored = 0, total = 0;

        for (int i = 1; i < doc.Lines.Count && total < svg.Options.Limits.MaxNodes; i++)
        {
            var line = doc.Lines[i];
            var parent = open.Peek();
            if (MermaidText.TryKeyword(line, "columns", out var rest))
            {
                parent.Columns = int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out int columns) && columns > 0 ? Math.Min(columns, 100) : 0;
                continue;
            }
            if (line.Equals("end", StringComparison.OrdinalIgnoreCase))
            {
                if (ignored > 0) ignored--;
                else if (open.Count > 1) open.Pop();
                continue;
            }
            if (line.Equals("block", StringComparison.OrdinalIgnoreCase) || line.StartsWith("block:", StringComparison.OrdinalIgnoreCase))
            {
                if (open.Count > MaxNesting)
                {
                    ignored++;
                    continue;
                }
                var header = line.Length > 6 ? parser.ReadBlockCells(line[6..]) : [];
                var group = new Block { Id = header.Count > 0 ? header[0].Id : null, Span = header.Count > 0 ? header[0].Span : 1, Children = [] };
                if (group.Id is not null)
                {
                    if (parser.Node(group.Id) is { } node && node.Label != group.Id) group.Title = node.Label;
                    if (known.TryGetValue(group.Id, out var earlier) && earlier.Block.Implicit) earlier.Parent.Children!.Remove(earlier.Block);
                    known[group.Id] = (group, parent);
                }
                parent.Children!.Add(group);
                open.Push(group);
                total++;
                continue;
            }
            if (parser.Styles.TryParse(line)) continue;

            foreach (var cell in parser.ReadBlockCells(line))
            {
                if (total >= svg.Options.Limits.MaxNodes) break;
                if (cell.Id is not null && known.TryGetValue(cell.Id, out var existing))
                {
                    if (!cell.Linked && existing.Block.Implicit && existing.Block.Children is null)
                    {
                        // Declared after a link mentioned it: this is where it belongs
                        existing.Parent.Children!.Remove(existing.Block);
                        existing.Block.Implicit = false;
                        existing.Block.Span = cell.Span;
                        parent.Children!.Add(existing.Block);
                        known[cell.Id] = (existing.Block, parent);
                    }
                    continue;
                }
                var block = new Block { Id = cell.Id, Span = cell.Span, Implicit = cell.Linked, Arrow = cell.Arrow, Node = cell.Id is null ? null : parser.Node(cell.Id) };
                parent.Children!.Add(block);
                if (cell.Id is not null) known[cell.Id] = (block, parent);
                total++;
            }
        }
        if (root.Children.Count == 0) return svg.Build(280, 100, doc.AccTitle ?? doc.Title, doc.AccDescr);

        // Links need room to be seen between their blocks
        double gap = parser.Edges.Count > 0 ? 30 : 12;
        Measure(root);
        double pad = svg.Options.Padding, topY = pad + (string.IsNullOrWhiteSpace(doc.Title) ? 0 : 28);
        (root.X, root.Y, root.W, root.H) = (pad, topY, root.NaturalW, root.NaturalH);
        Arrange(root);
        double canvasW = root.W + pad * 2;
        svg.Title(canvasW, pad + 6, doc.Title);

        DrawGroups(root);
        List<(double X, double Y, string Label, string Color)> labels = [];
        foreach (var edge in parser.Edges)
        {
            if (edge.Link.Line == FlowchartLine.Invisible || !known.TryGetValue(edge.Source, out var a) || !known.TryGetValue(edge.Target, out var b) || a.Block == b.Block) continue;
            var (x1, y1) = Border(a.Block, b.Block.CenterX, b.Block.CenterY);
            var (x2, y2) = Border(b.Block, a.Block.CenterX, a.Block.CenterY);
            string color = svg.Palette.LineHex;
            double width = edge.Link.Line == FlowchartLine.Thick ? 2.6 : 1.5;
            string? start = edge.Link.StartMarker != "none" ? svg.EnsureArrowMarker(color, edge.Link.StartMarker, width) : null;
            string? end = edge.Link.EndMarker != "none" ? svg.EnsureArrowMarker(color, edge.Link.EndMarker, width) : null;
            svg.Line(x1, y1, x2, y2, color, width, edge.Link.Line == FlowchartLine.Dotted ? "5,4" : null, end, start);
            if (edge.Link.Label is { } label) labels.Add(((x1 + x2) * 0.5, (y1 + y2) * 0.5, label, svg.Palette.TextHex));
        }
        DrawBlocks(root);
        foreach (var (x, y, label, color) in labels) svg.EdgeLabelPill(x, y, label, color: color);
        return svg.Build(canvasW, topY + root.H + pad, doc.AccTitle ?? doc.Title, doc.AccDescr);

        void Measure(Block group)
        {
            var children = group.Children!;
            int columns = ColumnsOf(group), column = 0;
            double columnW = 40, rowH = 0;
            List<double> rows = [];
            foreach (var child in children)
            {
                if (child.Children is not null) Measure(child);
                else if (child.Node is { } node) (child.NaturalW, child.NaturalH) = Size(child, node);
                int span = Math.Min(child.Span, columns);
                if (column + span > columns) CloseRow();
                columnW = Math.Max(columnW, (child.NaturalW - (span - 1) * gap) / span);
                rowH = Math.Max(rowH, child.NaturalH);
                column += span;
            }
            if (column > 0 || rows.Count == 0) CloseRow();
            double inset = group == root ? 0 : GroupPadding;
            group.RowHeights = [.. rows];
            group.NaturalW = Math.Max(columns * columnW + (columns - 1) * gap + inset * 2, SvgBuilder.MeasureText(group.Title, 12) + 24);
            group.NaturalH = rows.Sum() + (rows.Count - 1) * gap + inset * 2 + group.Header;

            void CloseRow()
            {
                rows.Add(Math.Max(38, rowH));
                (column, rowH) = (0, 0);
            }
        }

        (double Width, double Height) Size(Block block, FlowchartNode node)
        {
            var (w, h) = FlowchartDiagram.NodeSize(node.Shape, node.Label, svg.FontSize);
            return block.Arrow is null ? (w, h) : (w + 30, h + 28);
        }

        void Arrange(Block group)
        {
            int columns = ColumnsOf(group), column = 0, row = 0;
            double inset = group == root ? 0 : GroupPadding;
            double columnW = (group.W - inset * 2 - (columns - 1) * gap) / columns;
            double extra = Math.Max(0, group.H - group.NaturalH) / group.RowHeights.Length;
            double y = group.Y + inset + group.Header;
            foreach (var child in group.Children!)
            {
                int span = Math.Min(child.Span, columns);
                if (column + span > columns)
                {
                    y += group.RowHeights[row++] + extra + gap;
                    column = 0;
                }
                child.X = group.X + inset + column * (columnW + gap);
                child.Y = y;
                child.W = span * columnW + (span - 1) * gap;
                child.H = group.RowHeights[row] + extra;
                column += span;
                if (child.Children is not null) Arrange(child);
            }
        }

        void DrawGroups(Block group)
        {
            foreach (var child in group.Children!)
            {
                if (child.Children is null) continue;
                var style = new ShapeStyle { Fill = svg.Palette.ClusterFillHex, Stroke = svg.Palette.ClusterBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.3 };
                if (child.Id is not null) parser.Styles.Apply(child.Id, ref style, useDefault: false);
                svg.Rect(child.X, child.Y, child.W, child.H, style.Fill, style.Stroke, style.StrokeWidth, 8, style.Dash);
                if (child.Header > 0) svg.Text(child.CenterX, child.Y + 16, child.Title!, 12, style.Text, "middle", "600");
                DrawGroups(child);
            }
        }

        void DrawBlocks(Block group)
        {
            foreach (var child in group.Children!)
            {
                if (child.Children is not null)
                {
                    DrawBlocks(child);
                    continue;
                }
                if (child.Node is not { } node) continue;
                var style = new ShapeStyle { Fill = svg.Palette.NodeFillHex, Stroke = svg.Palette.NodeBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.5 };
                parser.Styles.Apply(node.Id, ref style);
                if (child.Arrow is not null)
                {
                    DrawArrow(svg, child, style);
                }
                else
                {
                    var (x, y, w, h) = Outline(child);
                    svg.DrawNodeShape(node.Shape, x, y, w, h, style.Fill, style.Stroke, style.StrokeWidth, style.Dash);
                }
                svg.MultilineText(child.CenterX, child.CenterY, node.Label, svg.FontSize, style.Text);
            }
        }
    }

    private static int ColumnsOf(Block group)
    {
        if (group.Columns > 0) return group.Columns;
        int sum = 0;
        foreach (var child in group.Children!) sum += child.Span;
        return Math.Max(1, sum);
    }

    /// <summary>Blocks fill their cell, except that circles stay round.</summary>
    private static (double X, double Y, double W, double H) Outline(Block block)
    {
        if (block.Node?.Shape is not (FlowchartNodeShape.Circle or FlowchartNodeShape.DoubleCircle)) return (block.X, block.Y, block.W, block.H);
        double d = Math.Min(block.W, block.H);
        return (block.CenterX - d * 0.5, block.CenterY - d * 0.5, d, d);
    }

    /// <summary>Where the line from the center towards a point leaves the outline.</summary>
    private static (double X, double Y) Border(Block block, double toX, double toY)
    {
        var (_, _, w, h) = Outline(block);
        double cx = block.CenterX, cy = block.CenterY, dx = toX - cx, dy = toY - cy;
        double x = Math.Abs(dx) / (w * 0.5), y = Math.Abs(dy) / (h * 0.5);
        double scale = block.Node?.Shape switch
        {
            FlowchartNodeShape.Circle or FlowchartNodeShape.DoubleCircle => Math.Sqrt(x * x + y * y),
            FlowchartNodeShape.Diamond => x + y,
            _ => Math.Max(x, y),
        };
        return scale <= 1 ? (cx, cy) : (cx + dx / scale, cy + dy / scale);
    }

    private static void DrawArrow(SvgBuilder svg, Block block, ShapeStyle style)
    {
        string to = block.Arrow!.ToLowerInvariant();
        bool horizontal = to.Contains('x'), vertical = to.Contains('y');
        bool left = horizontal || to.Contains("left", StringComparison.Ordinal), right = horizontal || to.Contains("right", StringComparison.Ordinal);
        bool up = vertical || to.Contains("up", StringComparison.Ordinal), down = vertical || to.Contains("down", StringComparison.Ordinal);
        if (!(left || right || up || down)) right = true;

        // The shaft is narrower than the heads. Pointing up or down only, a wide cell would flatten the head
        const double head = 14, shoulder = 9;
        bool upright = !left && !right;
        double x = upright ? block.CenterX - Math.Min(block.W, block.NaturalW) * 0.5 : block.X, w = upright ? Math.Min(block.W, block.NaturalW) : block.W;
        double x1 = x + (left ? head : up || down ? shoulder : 0), x2 = x + w - (right ? head : up || down ? shoulder : 0);
        double y1 = block.Y + (up ? head : left || right ? shoulder : 0), y2 = block.Y + block.H - (down ? head : left || right ? shoulder : 0);
        // Where two heads meet at a corner they share it instead of overlapping
        double leftEar = left ? 0 : shoulder, rightEar = right ? 0 : shoulder, upEar = up ? 0 : shoulder, downEar = down ? 0 : shoulder;
        List<(double X, double Y)> points = [(x1, y1)];
        if (up) points.AddRange([(x1 - leftEar, y1), (block.CenterX, block.Y), (x2 + rightEar, y1)]);
        points.Add((x2, y1));
        if (right) points.AddRange([(x2, y1 - upEar), (x + w, block.CenterY), (x2, y2 + downEar)]);
        points.Add((x2, y2));
        if (down) points.AddRange([(x2 + rightEar, y2), (block.CenterX, block.Y + block.H), (x1 - leftEar, y2)]);
        points.Add((x1, y2));
        if (left) points.AddRange([(x1, y2 + downEar), (x, block.CenterY), (x1, y1 - upEar)]);
        svg.Polygon(points.ToArray(), style.Fill, style.Stroke, style.StrokeWidth);
    }
}
