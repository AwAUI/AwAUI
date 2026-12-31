using AwAUI;
using StreamMark.AwAUI.Extensions;

namespace StreamMark.Mermaid;

/// <summary>
/// Resolved color palette used directly during SVG emission (no runtime CSS variable expansion required).
/// Supports mermaid.js <c>default</c> / <c>dark</c> / <c>neutral</c> themes and host-derived <see cref="MermaidTheme.Native"/>.
/// </summary>
internal sealed record MermaidPalette(
    Color Text,
    Color MutedText,
    Color Line,
    Color NodeFill,
    Color NodeBorder,
    Color ClusterFill,
    Color ClusterBorder,
    Color EdgeLabel,
    Color EdgeLabelBorder,
    Color EdgeLabelText,
    Color Accent,
    Color Surface,
    Color Background,
    string[] Series)
{
    public static MermaidPalette Resolve(MermaidRenderOptions options)
    {
        var basePalette = options.Theme switch
        {
            MermaidTheme.Native => BuildNative(options),
            MermaidTheme.MermaidJsNeutral => options.IsDark ? DarkPalette : NeutralPalette,
            _ => options.IsDark ? DarkPalette : DefaultPalette,
        };

        var text = ParseOr(options.Fg, basePalette.Text);
        var bg = ParseOr(options.Bg, basePalette.Background);
        var line = ParseOr(options.Line, basePalette.Line);
        var accent = ParseOr(options.Accent, basePalette.Accent);
        var nodeFill = ParseOr(options.Surface, basePalette.NodeFill);
        var nodeBorder = ParseOr(options.Border, basePalette.NodeBorder);
        var clusterFill = ParseOr(options.ClusterFill, basePalette.ClusterFill);
        var clusterBorder = ParseOr(options.ClusterBorder, basePalette.ClusterBorder);
        var edgeLabel = ParseOr(options.EdgeLabelBg, basePalette.EdgeLabel);
        var edgeLabelBorder = ParseOr(options.EdgeLabelBorder, basePalette.EdgeLabelBorder);
        var edgeLabelText = ParseOr(options.EdgeLabelText, options.Fg is not null ? text : basePalette.EdgeLabelText);
        var muted = ParseOr(options.Muted, basePalette.MutedText);
        var series = options.DataPalette is { Count: > 0 } dp
            ? dp.ToArray()
            : basePalette.Series;

        return new MermaidPalette(
            Text: text,
            MutedText: muted,
            Line: line,
            NodeFill: nodeFill,
            NodeBorder: nodeBorder,
            ClusterFill: clusterFill,
            ClusterBorder: clusterBorder,
            EdgeLabel: edgeLabel,
            EdgeLabelBorder: edgeLabelBorder,
            EdgeLabelText: edgeLabelText,
            Accent: accent,
            Surface: nodeFill,
            Background: bg,
            Series: series);
    }

    private static MermaidPalette BuildNative(MermaidRenderOptions options)
    {
        var isDark = options.IsDark;
        var bg = ParseOr(options.Bg, isDark ? Color.FromRgb(0x16, 0x1B, 0x22) : Color.White);
        var fg = ParseOr(options.Fg, isDark ? Color.FromRgb(0xE6, 0xED, 0xF3) : Color.FromRgb(0x18, 0x18, 0x1B));
        var accent = ParseOr(options.Accent, isDark ? Color.FromRgb(0x58, 0xA6, 0xFF) : Color.FromRgb(0x63, 0x66, 0xF1));
        var nodeFill = Mix(bg, fg, isDark ? 0.07f : 0.025f);
        var nodeBorder = Mix(Mix(bg, fg, isDark ? 0.26f : 0.24f), accent, isDark ? 0.42f : 0.35f);
        var clusterFill = Mix(bg, fg, 0.035f);
        var clusterBorder = Mix(bg, fg, isDark ? 0.22f : 0.18f);
        var line = Mix(bg, fg, isDark ? 0.52f : 0.45f);
        var muted = Mix(bg, fg, isDark ? 0.56f : 0.52f);
        var edgeLabel = isDark ? Mix(bg, fg, 0.11f) : bg;
        var edgeLabelBorder = Mix(bg, fg, isDark ? 0.26f : 0.18f);
        var edgeLabelText = Mix(bg, fg, isDark ? 0.90f : 0.80f);
        return new MermaidPalette(
            Text: fg,
            MutedText: muted,
            Line: line,
            NodeFill: nodeFill,
            NodeBorder: nodeBorder,
            ClusterFill: clusterFill,
            ClusterBorder: clusterBorder,
            EdgeLabel: edgeLabel,
            EdgeLabelBorder: edgeLabelBorder,
            EdgeLabelText: edgeLabelText,
            Accent: accent,
            Surface: nodeFill,
            Background: bg,
            Series: isDark ? DarkSeries : LightSeries);
    }

    internal static Color Mix(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Color(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    }

    private static Color ParseOr(string? value, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var s = value.AsSpan().Trim();
        if (s.Length == 7 && s[0] == '#'
            && byte.TryParse(s.Slice(1, 2), System.Globalization.NumberStyles.HexNumber, null, out byte r)
            && byte.TryParse(s.Slice(3, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g)
            && byte.TryParse(s.Slice(5, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return Color.FromRgb(r, g, b);
        }
        if (s.Length == 4 && s[0] == '#'
            && byte.TryParse(s.Slice(1, 1), System.Globalization.NumberStyles.HexNumber, null, out byte r4)
            && byte.TryParse(s.Slice(2, 1), System.Globalization.NumberStyles.HexNumber, null, out byte g4)
            && byte.TryParse(s.Slice(3, 1), System.Globalization.NumberStyles.HexNumber, null, out byte b4))
        {
            return Color.FromRgb((byte)(r4 * 17), (byte)(g4 * 17), (byte)(b4 * 17));
        }
        return fallback;
    }

    private static readonly string[] LightSeries =
    [
        "#6366f1", "#0ea5e9", "#10b981", "#f59e0b",
        "#ec4899", "#8b5cf6", "#14b8a6", "#f97316",
        "#ef4444", "#06b6d4", "#84cc16", "#a855f7",
    ];

    private static readonly string[] DarkSeries =
    [
        "#818cf8", "#38bdf8", "#34d399", "#fbbf24",
        "#f472b6", "#a78bfa", "#2dd4bf", "#fb923c",
        "#f87171", "#22d3ee", "#a3e635", "#c084fc",
    ];

    internal static readonly MermaidPalette DarkPalette = new(
        Text: Color.FromRgb(0xE2, 0xE8, 0xF0),
        MutedText: Color.FromRgb(0x94, 0xA3, 0xB8),
        Line: Color.FromRgb(0x94, 0xA3, 0xB8),
        NodeFill: Color.FromRgb(0x1E, 0x24, 0x30),
        NodeBorder: Color.FromRgb(0x7B, 0x87, 0xE8),
        ClusterFill: Color.FromRgb(0x24, 0x2B, 0x38),
        ClusterBorder: Color.FromRgb(0x47, 0x55, 0x69),
        EdgeLabel: Color.FromRgb(0x26, 0x2E, 0x3D),
        EdgeLabelBorder: Color.FromRgb(0x47, 0x55, 0x69),
        EdgeLabelText: Color.FromRgb(0xE2, 0xE8, 0xF0),
        Accent: Color.FromRgb(0x81, 0x8C, 0xF8),
        Surface: Color.FromRgb(0x1E, 0x24, 0x30),
        Background: Color.FromRgb(0x16, 0x1B, 0x22),
        Series: DarkSeries);

    internal static readonly MermaidPalette DefaultPalette = new(
        Text: Color.FromRgb(0x1F, 0x29, 0x37),
        MutedText: Color.FromRgb(0x6B, 0x72, 0x80),
        Line: Color.FromRgb(0x52, 0x52, 0x5B),
        NodeFill: Color.FromRgb(0xEC, 0xEC, 0xFF),
        NodeBorder: Color.FromRgb(0x93, 0x70, 0xDB),
        ClusterFill: Color.FromRgb(0xFF, 0xFF, 0xDE),
        ClusterBorder: Color.FromRgb(0xAA, 0xAA, 0x33),
        EdgeLabel: Color.White,
        EdgeLabelBorder: Color.FromRgb(0xD4, 0xD4, 0xD8),
        EdgeLabelText: Color.FromRgb(0x37, 0x41, 0x51),
        Accent: Color.FromRgb(0x7C, 0x3A, 0xED),
        Surface: Color.FromRgb(0xEC, 0xEC, 0xFF),
        Background: Color.White,
        Series: LightSeries);

    internal static readonly MermaidPalette NeutralPalette = new(
        Text: Color.FromRgb(0x18, 0x18, 0x1B),
        MutedText: Color.FromRgb(0x71, 0x71, 0x7A),
        Line: Color.FromRgb(0x52, 0x52, 0x5B),
        NodeFill: Color.FromRgb(0xF4, 0xF4, 0xF5),
        NodeBorder: Color.FromRgb(0xA1, 0xA1, 0xAA),
        ClusterFill: Color.FromRgb(0xFA, 0xFA, 0xFA),
        ClusterBorder: Color.FromRgb(0xD4, 0xD4, 0xD8),
        EdgeLabel: Color.White,
        EdgeLabelBorder: Color.FromRgb(0xD4, 0xD4, 0xD8),
        EdgeLabelText: Color.FromRgb(0x3F, 0x3F, 0x46),
        Accent: Color.FromRgb(0x3F, 0x3F, 0x46),
        Surface: Color.FromRgb(0xF4, 0xF4, 0xF5),
        Background: Color.White,
        Series: LightSeries);

    public string TextHex => field ??= Hex(Text);
    public string MutedHex => field ??= Hex(MutedText);
    public string LineHex => field ??= Hex(Line);
    public string NodeFillHex => field ??= Hex(NodeFill);
    public string NodeBorderHex => field ??= Hex(NodeBorder);
    public string ClusterFillHex => field ??= Hex(ClusterFill);
    public string ClusterBorderHex => field ??= Hex(ClusterBorder);
    public string EdgeLabelHex => field ??= Hex(EdgeLabel);
    public string EdgeLabelBorderHex => field ??= Hex(EdgeLabelBorder);
    public string EdgeLabelTextHex => field ??= Hex(EdgeLabelText);
    public string AccentHex => field ??= Hex(Accent);
    public string BackgroundHex => field ??= Hex(Background);

    public string SeriesColor(int index) => Series[((index % Series.Length) + Series.Length) % Series.Length];

    /// <summary>Formats a color as <c>#rrggbb</c>. <see cref="Color"/> channels are 0..1 floats, not bytes.</summary>
    public static string Hex(Color c) => $"#{ToByte(c.R):x2}{ToByte(c.G):x2}{ToByte(c.B):x2}";

    private static byte ToByte(float channel) => (byte)Math.Clamp(MathF.Round(channel * 255f), 0f, 255f);
}
