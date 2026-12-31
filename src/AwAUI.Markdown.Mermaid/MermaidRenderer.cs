using StreamMark.Mermaid.Engine;

namespace StreamMark.Mermaid;

/// <summary>
/// Standalone pure-managed Mermaid-to-SVG renderer supporting 24 Mermaid diagram types
/// with zero third-party dependencies, zero reflection, and full NativeAOT / NetWasm compatibility.
/// </summary>
public static class MermaidRenderer
{
    public static MermaidDiagramType DetectDiagramType(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return MermaidDiagramType.Unknown;
        var doc = MermaidPreprocessor.Process(source, MermaidResourceLimits.Default);
        return doc.Kind;
    }

    public static string RenderSvg(string source, MermaidRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var opts = options ?? new MermaidRenderOptions();
        if (opts.Limits is null) opts = opts with { Limits = MermaidResourceLimits.Default };
        var doc = MermaidPreprocessor.Process(source, opts.Limits);
        var palette = MermaidPalette.Resolve(opts);
        var svg = new SvgBuilder(palette, opts);

        return doc.Kind switch
        {
            MermaidDiagramType.Flowchart => FlowchartDiagram.Render(doc, svg),
            MermaidDiagramType.Sequence => SequenceDiagram.Render(doc, svg),
            MermaidDiagramType.Class => ClassDiagram.Render(doc, svg),
            MermaidDiagramType.State => StateDiagram.Render(doc, svg),
            MermaidDiagramType.Er => ErDiagram.Render(doc, svg),
            MermaidDiagramType.Gantt => GanttDiagram.Render(doc, svg),
            MermaidDiagramType.Pie => PieDiagram.Render(doc, svg),
            MermaidDiagramType.GitGraph => GitGraphDiagram.Render(doc, svg),
            MermaidDiagramType.Journey => JourneyDiagram.Render(doc, svg),
            MermaidDiagramType.Mindmap => MindmapDiagram.Render(doc, svg),
            MermaidDiagramType.Timeline => TimelineDiagram.Render(doc, svg),
            MermaidDiagramType.Quadrant => QuadrantDiagram.Render(doc, svg),
            MermaidDiagramType.XyChart => XyChartDiagram.Render(doc, svg),
            MermaidDiagramType.Sankey => SankeyDiagram.Render(doc, svg),
            MermaidDiagramType.Block => BlockDiagram.Render(doc, svg),
            MermaidDiagramType.Packet => PacketDiagram.Render(doc, svg),
            MermaidDiagramType.Kanban => KanbanDiagram.Render(doc, svg),
            MermaidDiagramType.Architecture => ArchitectureDiagram.Render(doc, svg),
            MermaidDiagramType.C4 => C4Diagram.Render(doc, svg),
            MermaidDiagramType.Requirement => RequirementDiagram.Render(doc, svg),
            MermaidDiagramType.Radar => RadarDiagram.Render(doc, svg),
            MermaidDiagramType.Treemap => TreemapDiagram.Render(doc, svg),
            MermaidDiagramType.Venn => VennDiagram.Render(doc, svg),
            MermaidDiagramType.TreeView => TreeViewDiagram.Render(doc, svg),
            _ => RenderFallback(doc, svg),
        };
    }

    private static string RenderFallback(PreprocessedDiagram doc, SvgBuilder svg)
    {
        if (doc.Lines.Count == 0)
        {
            return svg.Build(240, 64, doc.AccTitle ?? doc.Title, doc.AccDescr);
        }

        // Attempt flowchart parsing if arrows exist in unknown headerless input
        foreach (var line in doc.Lines)
        {
            if (line.Contains("-->", StringComparison.Ordinal) || line.Contains("---", StringComparison.Ordinal))
            {
                var synthetic = doc with
                {
                    Kind = MermaidDiagramType.Flowchart,
                    HeaderLine = "flowchart TD",
                    Lines = ["flowchart TD", .. doc.Lines],
                };
                return FlowchartDiagram.Render(synthetic, svg);
            }
        }

        double pad = svg.Options.Padding;
        string msg = $"Unsupported Mermaid diagram: {doc.HeaderLine}";
        double w = Math.Max(260, SvgBuilder.MeasureText(msg, 13) + pad * 2 + 24);
        double h = 68 + pad;
        svg.Rect(pad, pad, w - pad * 2, 44, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2, 6);
        svg.Text(w * 0.5, pad + 22, msg, 13, svg.Palette.MutedHex, "middle", "500");
        return svg.Build(w, h, doc.AccTitle ?? doc.Title, doc.AccDescr);
    }
}
