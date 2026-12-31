namespace StreamMark.Mermaid;

/// <summary>Supported Mermaid diagram kinds.</summary>
public enum MermaidDiagramType
{
    Unknown,
    Flowchart,
    Sequence,
    Class,
    State,
    Er,
    Gantt,
    Pie,
    GitGraph,
    Journey,
    Mindmap,
    Timeline,
    Quadrant,
    XyChart,
    Sankey,
    Block,
    Packet,
    Kanban,
    Architecture,
    C4,
    Requirement,
    Radar,
    Treemap,
    Venn,
    TreeView,
}

/// <summary>Safety limits applied while parsing and laying out untrusted Mermaid source.</summary>
public sealed record MermaidResourceLimits
{
    public static MermaidResourceLimits Default { get; } = new();

    public int MaxInputLength { get; init; } = 256 * 1024;
    public int MaxLines { get; init; } = 4096;
    public int MaxNodes { get; init; } = 512;
    public int MaxEdges { get; init; } = 1024;
}

/// <summary>Options controlling native pure-managed Mermaid SVG rendering.</summary>
public sealed record MermaidRenderOptions
{
    public bool IsDark { get; init; }
    public MermaidTheme Theme { get; init; } = MermaidTheme.MermaidJs;

    public string? Bg { get; init; }
    public string? Fg { get; init; }
    public string? Line { get; init; }
    public string? Accent { get; init; }
    public string? Muted { get; init; }
    public string? Surface { get; init; }
    public string? Border { get; init; }
    public string? ClusterFill { get; init; }
    public string? ClusterBorder { get; init; }
    public string? EdgeLabelBg { get; init; }
    public string? EdgeLabelBorder { get; init; }
    public string? EdgeLabelText { get; init; }

    public string Font { get; init; } = "Inter, -apple-system, BlinkMacSystemFont, sans-serif";
    public string MonoFont { get; init; } = "JetBrains Mono, ui-monospace, monospace";
    public double FontSize { get; init; } = 14.0;
    public double Padding { get; init; } = 24.0;
    public double NodeSpacing { get; init; } = 36.0;
    public double LayerSpacing { get; init; } = 56.0;
    /// <summary>Maximum width in pixels for auto-wrapped flowchart node labels. Values &lt;= 0 disable auto-wrapping.</summary>
    public double MaxNodeLabelWidth { get; init; } = 200.0;
    public bool RoundedEdges { get; init; } = true;
    public bool Transparent { get; init; } = true;

    public IReadOnlyList<string>? DataPalette { get; init; }
    public MermaidResourceLimits Limits { get; init; } = MermaidResourceLimits.Default;
}
