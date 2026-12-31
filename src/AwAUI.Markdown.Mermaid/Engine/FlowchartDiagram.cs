namespace StreamMark.Mermaid.Engine;

internal static class FlowchartDiagram
{
    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var chart = new FlowchartParser(svg.Options.Limits);
        chart.Parse(doc);
        var nodeOrder = chart.Nodes;
        var edges = chart.Edges;

        // Build layout nodes (wrapping long labels once for consistent measurement and drawing)
        var nodeLines = new string[nodeOrder.Count][];
        List<LayoutNode> layoutNodes = [with(capacity: nodeOrder.Count)];
        for (int i = 0; i < nodeOrder.Count; i++)
        {
            var n = nodeOrder[i];
            var lines = SvgBuilder.LayoutLabelLines(n.Label, svg.FontSize, svg.Options.MaxNodeLabelWidth);
            nodeLines[i] = lines;
            var (w, h) = NodeSize(n.Shape, lines, svg.FontSize);
            layoutNodes.Add(new LayoutNode { Id = n.Id, Width = w, Height = h, SubgraphId = n.SubgraphId, Shape = n.Shape });
        }

        List<LayoutEdge> layoutEdges = [with(capacity: edges.Count)];
        foreach (var e in edges)
        {
            layoutEdges.Add(new LayoutEdge { SourceId = e.Source, TargetId = e.Target, Label = e.Link.Label, MinLength = e.Link.Length });
        }

        double topOffset = string.IsNullOrWhiteSpace(doc.Title) ? 0 : 32;
        var layout = LayeredGraphLayout.Compute(
            layoutNodes,
            layoutEdges,
            chart.Subgraphs,
            chart.Direction,
            svg.Options.Limits,
            svg.Options.NodeSpacing,
            svg.Options.LayerSpacing,
            svg.Options.Padding,
            topOffset,
            svg.EdgeLabelFontSize);

        svg.Title(layout.Width, 22, doc.Title);

        // Draw subgraphs
        foreach (var sg in layout.Subgraphs)
        {
            if (sg.Width <= 0 || sg.Height <= 0) continue;
            var style = new ShapeStyle { Fill = svg.Palette.ClusterFillHex, Stroke = svg.Palette.ClusterBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.3 };
            chart.Styles.Apply(sg.Id, ref style, useDefault: false);
            svg.Rect(sg.X, sg.Y, sg.Width, sg.Height, style.Fill, style.Stroke, style.StrokeWidth, 8, style.Dash);
        }

        // Draw edges
        foreach (var le in layout.Edges)
        {
            var link = edges[le.Index].Link;
            if (link.Line == FlowchartLine.Invisible) continue;

            var style = new ShapeStyle
            {
                Fill = "none",
                Stroke = svg.Palette.LineHex,
                Text = svg.Palette.EdgeLabelTextHex,
                StrokeWidth = link.Line == FlowchartLine.Thick ? 2.6 : 1.5,
                Dash = link.Line == FlowchartLine.Dotted ? "5,4" : null,
            };
            if (chart.DefaultLinkStyle is { } common) DiagramStyles.ApplyProperties(common, ref style);
            if (chart.LinkStyles.TryGetValue(le.Index, out var own)) DiagramStyles.ApplyProperties(own, ref style);
            string? mStart = link.StartMarker != "none" ? svg.EnsureArrowMarker(style.Stroke, link.StartMarker, style.StrokeWidth) : null;
            string? mEnd = link.EndMarker != "none" ? svg.EnsureArrowMarker(style.Stroke, link.EndMarker, style.StrokeWidth) : null;
            svg.EdgePath(le, style.Stroke, style.StrokeWidth, style.Dash, mEnd, mStart);
            if (link.Label is not null) svg.EdgeLabelPill(le.LabelX, le.LabelY, link.Label, color: style.Text);
        }

        svg.ClusterTitles(layout.Subgraphs, Math.Max(12, svg.FontSize - 1), svg.Palette.TextHex, centered: true, styles: chart.Styles);

        // Draw nodes
        for (int i = 0; i < nodeOrder.Count; i++)
        {
            var n = nodeOrder[i];
            if (!layout.Nodes.TryGetValue(n.Id, out var ln)) continue;

            var style = new ShapeStyle { Fill = svg.Palette.NodeFillHex, Stroke = svg.Palette.NodeBorderHex, Text = svg.Palette.TextHex, StrokeWidth = 1.5 };
            chart.Styles.Apply(n.Id, ref style);

            svg.OpenGroup("node");
            svg.DrawNodeShape(n.Shape, ln.X, ln.Y, ln.Width, ln.Height, style.Fill, style.Stroke, style.StrokeWidth, style.Dash);
            svg.DrawDecodedLines(ln.CenterX, ln.CenterY, nodeLines[i], svg.FontSize, style.Text, "middle", "500");
            svg.CloseGroup();
        }

        return svg.Build(layout.Width, layout.Height, doc.AccTitle ?? doc.Title, doc.AccDescr);
    }

    /// <summary>Size of a node so that its label fits inside of the outline.</summary>
    public static (double Width, double Height) NodeSize(FlowchartNodeShape shape, string label, double fontSize)
    {
        var (tw, th) = SvgBuilder.MeasureMultiline(label, fontSize);
        return NodeSizeForText(shape, tw, th);
    }

    private static (double Width, double Height) NodeSize(FlowchartNodeShape shape, string[] lines, double fontSize)
    {
        var (tw, th) = SvgBuilder.MeasureLines(lines, fontSize);
        return NodeSizeForText(shape, tw, th);
    }

    private static (double Width, double Height) NodeSizeForText(FlowchartNodeShape shape, double tw, double th)
    {
        double w = Math.Max(76, tw + 28), h = Math.Max(38, th + 20);
        switch (shape)
        {
            case FlowchartNodeShape.Diamond:
                return (Math.Max(90, tw + 48), Math.Max(56, th + 36));
            case FlowchartNodeShape.Circle or FlowchartNodeShape.DoubleCircle:
                double d = Math.Max(52, Math.Max(tw, th) + 28);
                return (d, d);
            case FlowchartNodeShape.Hexagon or FlowchartNodeShape.Parallelogram or FlowchartNodeShape.ParallelogramAlt or FlowchartNodeShape.Trapezoid or FlowchartNodeShape.TrapezoidAlt:
                return (w + 22, h);
            case FlowchartNodeShape.Cylinder:
                return (w, h + 14);
            default:
                return (w, h);
        }
    }
}
