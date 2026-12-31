using System.Globalization;
using System.Text;

namespace StreamMark.Mermaid.Engine;

internal enum FlowchartNodeShape
{
    Rectangle,
    Rounded,
    Stadium,
    Subroutine,
    Cylinder,
    Circle,
    DoubleCircle,
    Asymmetric,
    Diamond,
    Hexagon,
    Parallelogram,
    ParallelogramAlt,
    Trapezoid,
    TrapezoidAlt,
    Note,
}

internal enum NodeSide
{
    Left,
    Top,
    Right,
    Bottom,
}

/// <summary>
/// Zero-dependency, NativeAOT/NetWasm-safe SVG document writer producing AwAUI.Svg-compatible markup
/// with literal hex colors, explicit markers, XML-escaped text, and crisp vector shapes.
/// </summary>
internal sealed class SvgBuilder
{
    private readonly StringBuilder _body = new(4096);
    private readonly StringBuilder _defs = new(512);
    private readonly HashSet<string> _markerIds = new(StringComparer.Ordinal);
    private double _titleWidth;

    private static readonly System.Buffers.SearchValues<char> NeedsEscape = System.Buffers.SearchValues.Create(
        "&<>\"'\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u000B\u000C\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F");

    public MermaidPalette Palette { get; }
    public MermaidRenderOptions Options { get; }
    public double FontSize => Options.FontSize > 0 ? Options.FontSize : 14.0;
    public string FontFamily => string.IsNullOrWhiteSpace(Options.Font) ? "Inter, sans-serif" : Options.Font;
    public string MonoFontFamily => string.IsNullOrWhiteSpace(Options.MonoFont) ? "monospace" : Options.MonoFont;

    /// <summary>Upper bound on emitted markup: a last line of defence against small sources that expand without limit.</summary>
    internal const int MaxMarkupLength = 4 * 1024 * 1024;

    private void EnsureBudget()
    {
        if (_body.Length > MaxMarkupLength) throw new InvalidOperationException("The Mermaid diagram is too large to render.");
    }

    public SvgBuilder(MermaidPalette palette, MermaidRenderOptions options)
    {
        Palette = palette;
        Options = options;
    }

    public static SvgNum F(double v) => new(v);

    public static string Escape(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (text.AsSpan().IndexOfAny(NeedsEscape) < 0) return text;
        var sb = new StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&#39;"); break;
                default:
                    if (c >= 0x20 || c == '\t' || c == '\n' || c == '\r')
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Sanitizes a CSS color token to allow only safe hex/rgb/rgba/named values.</summary>
    public static string SafeColor(string? color, string fallback)
    {
        if (string.IsNullOrWhiteSpace(color)) return fallback;
        var s = color.Trim();
        if (s.Equals("none", StringComparison.OrdinalIgnoreCase) || s.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            return "none";
        if (s[0] == '#' && s.Length is 4 or 5 or 7 or 9)
        {
            for (int i = 1; i < s.Length; i++)
            {
                if (!Uri.IsHexDigit(s[i])) return fallback;
            }
            return s;
        }
        int paren = s.IndexOf('(');
        if (paren is 3 or 4 && s.Length <= 64 && s[^1] == ')'
            && s[..paren].ToLowerInvariant() is "rgb" or "rgba" or "hsl" or "hsla")
        {
            foreach (char c in s.AsSpan(paren + 1, s.Length - paren - 2))
            {
                if (!char.IsAsciiDigit(c) && c is not (' ' or ',' or '.' or '%' or '/' or '-')) return fallback;
            }
            return s.Length > paren + 2 ? s : fallback;
        }
        return IsNamedColor(s) ? s : fallback;
    }

    public static bool IsNamedColor(string name) => NamedColors.Contains(name);

    private static readonly HashSet<string> NamedColors = new((
        "aliceblue antiquewhite aqua aquamarine azure beige bisque black blanchedalmond blue blueviolet brown burlywood " +
        "cadetblue chartreuse chocolate coral cornflowerblue cornsilk crimson cyan darkblue darkcyan darkgoldenrod " +
        "darkgray darkgreen darkgrey darkkhaki darkmagenta darkolivegreen darkorange darkorchid darkred darksalmon " +
        "darkseagreen darkslateblue darkslategray darkslategrey darkturquoise darkviolet deeppink deepskyblue dimgray " +
        "dimgrey dodgerblue firebrick floralwhite forestgreen fuchsia gainsboro ghostwhite gold goldenrod gray green " +
        "greenyellow grey honeydew hotpink indianred indigo ivory khaki lavender lavenderblush lawngreen lemonchiffon " +
        "lightblue lightcoral lightcyan lightgoldenrodyellow lightgray lightgreen lightgrey lightpink lightsalmon " +
        "lightseagreen lightskyblue lightslategray lightslategrey lightsteelblue lightyellow lime limegreen linen " +
        "magenta maroon mediumaquamarine mediumblue mediumorchid mediumpurple mediumseagreen mediumslateblue " +
        "mediumspringgreen mediumturquoise mediumvioletred midnightblue mintcream mistyrose moccasin navajowhite navy " +
        "oldlace olive olivedrab orange orangered orchid palegoldenrod palegreen paleturquoise palevioletred papayawhip " +
        "peachpuff peru pink plum powderblue purple rebeccapurple red rosybrown royalblue saddlebrown salmon sandybrown " +
        "seagreen seashell sienna silver skyblue slateblue slategray slategrey snow springgreen steelblue tan teal " +
        "thistle tomato turquoise violet wheat white whitesmoke yellow yellowgreen").Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Estimates horizontal text width in pixels, accounting for CJK double-width glyphs.</summary>
    public static double MeasureText(string? text, double fontSize)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return MeasureDecodedText(MermaidText.Decode(text), fontSize);
    }

    private static double MeasureDecodedText(ReadOnlySpan<char> text, double fontSize)
    {
        double units = 0;
        foreach (char c in text) units += GlyphUnits(c);
        return units * fontSize;
    }

    private static bool IsWide(char c) => c >= 0x2E80 && c <= 0x9FFF || c >= 0xAC00 && c <= 0xD7AF || c >= 0xFF00 && c <= 0xFFEF;

    private static bool IsNoLineStart(char c) => c is '，' or '。' or '、' or '：' or '；' or '！' or '？' or '）' or '】' or '」' or '》' or ')' or ']' or '}' or ',' or '.' or ':' or ';' or '!' or '?';

    private static bool IsNoLineEnd(char c) => c is '（' or '【' or '「' or '《' or '(' or '[' or '{';

    private static double GlyphUnits(char c)
    {
        if (IsWide(c)) return 1.05;
        if (c is 'i' or 'l' or 'I' or '!' or '.' or ',' or ':' or ';' or '|' or ' ') return 0.36;
        if (c is 'm' or 'w' or 'M' or 'W') return 0.85;
        return char.IsUpper(c) ? 0.68 : 0.56;
    }

    /// <summary>Breaks a label into lines no wider than <paramref name="maxWidth"/>: at blanks, between CJK glyphs, at path/hyphen boundaries, or inside an overlong word.</summary>
    public static string WrapText(string? label, double fontSize, double maxWidth)
    {
        var rawLines = SplitLabelLines(label);
        if (rawLines.Length == 0) return string.Empty;
        var result = new StringBuilder(label!.Length + 8);
        for (int idx = 0; idx < rawLines.Length; idx++)
        {
            if (idx > 0) result.Append('\n');
            AppendWrappedLine(result, MermaidText.Decode(rawLines[idx].Trim()), fontSize, maxWidth);
        }
        return result.ToString();
    }

    /// <summary>Resolves tags, entities, explicit line breaks, and optional auto-wrapping into decoded display lines.</summary>
    public static string[] LayoutLabelLines(string? label, double fontSize, double maxWidth)
    {
        var rawLines = SplitLabelLines(label);
        if (rawLines.Length == 0) return [];
        bool wrap = maxWidth > 0 && double.IsFinite(maxWidth);
        List<string> lines = [with(capacity: rawLines.Length)];
        foreach (var raw in rawLines)
        {
            string decoded = MermaidText.Decode(raw.Trim());
            if (!wrap || decoded.Length == 0 || MeasureDecodedText(decoded, fontSize) <= maxWidth)
            {
                lines.Add(decoded);
                continue;
            }
            AppendWrappedLines(lines, decoded, fontSize, maxWidth);
        }
        return [.. lines];
    }

    public static (double Width, double Height) MeasureLines(string[] lines, double fontSize, double lineHeightFactor = 1.35)
    {
        if (lines.Length == 0) return (0, fontSize * lineHeightFactor);
        double maxW = 0;
        foreach (var line in lines)
        {
            double w = MeasureDecodedText(line, fontSize);
            if (w > maxW) maxW = w;
        }
        return (maxW, lines.Length * fontSize * lineHeightFactor);
    }

    private static void AppendWrappedLine(StringBuilder result, string line, double fontSize, double maxWidth)
    {
        if (line.Length == 0 || !(maxWidth > 0 && double.IsFinite(maxWidth)))
        {
            result.Append(line);
            return;
        }
        int start = 0, breakAt = -1;
        double width = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (CanBreakBefore(line, start, i)) breakAt = i;
            width += GlyphUnits(line[i]) * fontSize;
            if (width <= maxWidth || i == start || line[i] == ' ') continue;
            int end = breakAt > start ? breakAt : char.IsLowSurrogate(line[i]) && i - 1 > start ? i - 1 : i;
            result.Append(line.AsSpan(start, end - start).TrimEnd()).Append('\n');
            start = end;
            while (start < line.Length && line[start] == ' ') start++;
            width = 0;
            breakAt = -1;
            i = start - 1;
        }
        result.Append(line.AsSpan(start));
    }

    private static void AppendWrappedLines(List<string> lines, string line, double fontSize, double maxWidth)
    {
        int start = 0, breakAt = -1;
        double width = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (CanBreakBefore(line, start, i)) breakAt = i;
            width += GlyphUnits(line[i]) * fontSize;
            if (width <= maxWidth || i == start || line[i] == ' ') continue;
            int end = breakAt > start ? breakAt : char.IsLowSurrogate(line[i]) && i - 1 > start ? i - 1 : i;
            lines.Add(line.AsSpan(start, end - start).TrimEnd().ToString());
            start = end;
            while (start < line.Length && line[start] == ' ') start++;
            width = 0;
            breakAt = -1;
            i = start - 1;
        }
        lines.Add(line[start..]);
    }

    private static bool CanBreakBefore(string line, int start, int i)
    {
        if (i <= start) return false;
        char c = line[i], prev = line[i - 1];
        if (c == ' ') return true;
        if (IsNoLineStart(c) || IsNoLineEnd(prev)) return false;
        return IsWide(c) || IsWide(prev) || prev is '/' or '-' or '_' or ',';
    }

    /// <summary>Most labels have no breaks, tags or outer blanks and can be used as they are.</summary>
    private static bool IsSingleLine(string label) =>
        label.AsSpan().IndexOfAny('\n', '<', '\\') < 0 && !char.IsWhiteSpace(label[0]) && !char.IsWhiteSpace(label[^1]);

    public static string[] SplitLabelLines(string? label)
    {
        if (string.IsNullOrEmpty(label)) return [];
        return MermaidText.ReplaceTags(label).Replace("\\n", "\n", StringComparison.Ordinal).Split('\n');
    }

    public static (double Width, double Height) MeasureMultiline(string? label, double fontSize, double lineHeightFactor = 1.35)
    {
        if (string.IsNullOrEmpty(label)) return (0, fontSize * lineHeightFactor);
        if (IsSingleLine(label)) return (MeasureText(label, fontSize), fontSize * lineHeightFactor);
        var lines = SplitLabelLines(label);
        double maxW = 0;
        foreach (var line in lines)
        {
            double w = MeasureText(line.Trim(), fontSize);
            if (w > maxW) maxW = w;
        }
        return (maxW, lines.Length * fontSize * lineHeightFactor);
    }

    public string EnsureArrowMarker(string color, string kind = "arrow", double strokeWidth = 1.5)
    {
        string safeColor = SafeColor(color, Palette.LineHex);
        string id = $"m-{kind}-{MarkerIdPart(safeColor)}";
        // Markers scale with the line; heads of thick lines grow with the square root only
        double scale = strokeWidth <= 1.6 ? 1 : Math.Sqrt(1.5 / strokeWidth);
        if (scale < 1) id += $"-{(int)(scale * 100)}";
        if (!_markerIds.Add(id)) return id;

        switch (kind)
        {
            case "arrow-open":
                _defs.Append($"""<marker id="{id}" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="{F(8 * scale)}" markerHeight="{F(8 * scale)}" orient="auto-start-reverse"><path d="M 1 1.5 L 9 5 L 1 8.5" fill="none" stroke="{safeColor}" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"/></marker>""");
                break;
            case "circle":
                _defs.Append($"""<marker id="{id}" viewBox="0 0 10 10" refX="5" refY="5" markerWidth="{F(7 * scale)}" markerHeight="{F(7 * scale)}" orient="auto"><circle cx="5" cy="5" r="3.2" fill="{Palette.BackgroundHex}" stroke="{safeColor}" stroke-width="1.5"/></marker>""");
                break;
            case "cross":
                _defs.Append($"""<marker id="{id}" viewBox="0 0 10 10" refX="5" refY="5" markerWidth="{F(8 * scale)}" markerHeight="{F(8 * scale)}" orient="auto"><path d="M 2 2 L 8 8 M 8 2 L 2 8" fill="none" stroke="{safeColor}" stroke-width="1.6" stroke-linecap="round"/></marker>""");
                break;
            case "triangle-open":
                _defs.Append($"""<marker id="{id}" viewBox="0 0 12 12" refX="11" refY="6" markerWidth="{F(10 * scale)}" markerHeight="{F(10 * scale)}" orient="auto-start-reverse"><path d="M 1 1.5 L 11 6 L 1 10.5 Z" fill="{Palette.BackgroundHex}" stroke="{safeColor}" stroke-width="1.4" stroke-linejoin="round"/></marker>""");
                break;
            case "diamond-filled":
                _defs.Append($"""<marker id="{id}" viewBox="0 0 14 10" refX="13" refY="5" markerWidth="{F(11 * scale)}" markerHeight="{F(9 * scale)}" orient="auto-start-reverse"><path d="M 1 5 L 7 1 L 13 5 L 7 9 Z" fill="{safeColor}" stroke="{safeColor}" stroke-width="1"/></marker>""");
                break;
            case "diamond-open":
                _defs.Append($"""<marker id="{id}" viewBox="0 0 14 10" refX="13" refY="5" markerWidth="{F(11 * scale)}" markerHeight="{F(9 * scale)}" orient="auto-start-reverse"><path d="M 1 5 L 7 1 L 13 5 L 7 9 Z" fill="{Palette.BackgroundHex}" stroke="{safeColor}" stroke-width="1.3"/></marker>""");
                break;
            default:
                _defs.Append($"""<marker id="{id}" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="{F(8 * scale)}" markerHeight="{F(8 * scale)}" orient="auto-start-reverse"><path d="M 1 1.5 L 9 5 L 1 8.5 Z" fill="{safeColor}"/></marker>""");
                break;
        }
        return id;
    }

    /// <summary>User styles may name a color as <c>rgb(1, 2, 3)</c>, which cannot appear in an id or a <c>url(#…)</c> reference.</summary>
    private static string MarkerIdPart(string color)
    {
        if (color[0] == '#') return color[1..];
        return string.Concat(color.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : $"-{(int)c}"));
    }

    public void OpenGroup(string? cssClass = null)
    {
        if (string.IsNullOrEmpty(cssClass)) _body.Append("<g>");
        else _body.Append($"""<g class="{Escape(cssClass)}">""");
    }

    public void CloseGroup() => _body.Append("</g>");

    public void Rect(double x, double y, double w, double h, string fill, string? stroke = null, double strokeWidth = 1.5, double rx = 0, string? dashArray = null, double opacity = 1.0)
    {
        EnsureBudget();
        _body.Append($"""<rect x="{F(x)}" y="{F(y)}" width="{F(Math.Max(0, w))}" height="{F(Math.Max(0, h))}" """);
        if (rx > 0) _body.Append($"""rx="{F(rx)}" ry="{F(rx)}" """);
        _body.Append($"""fill="{SafeColor(fill, "none")}" """);
        if (!string.IsNullOrEmpty(stroke) && stroke != "none")
        {
            _body.Append($"""stroke="{SafeColor(stroke, Palette.LineHex)}" stroke-width="{F(strokeWidth)}" """);
            if (!string.IsNullOrEmpty(dashArray)) _body.Append($"""stroke-dasharray="{Escape(dashArray)}" """);
        }
        if (opacity < 0.999) _body.Append($"""fill-opacity="{F(opacity)}" """);
        _body.Append("/>");
    }

    public void Circle(double cx, double cy, double r, string fill, string? stroke = null, double strokeWidth = 1.5, double fillOpacity = 1.0)
    {
        EnsureBudget();
        _body.Append($"""<circle cx="{F(cx)}" cy="{F(cy)}" r="{F(Math.Max(0, r))}" fill="{SafeColor(fill, "none")}" """);
        if (fillOpacity < 0.999) _body.Append($"""fill-opacity="{F(fillOpacity)}" """);
        if (!string.IsNullOrEmpty(stroke) && stroke != "none")
            _body.Append($"""stroke="{SafeColor(stroke, Palette.LineHex)}" stroke-width="{F(strokeWidth)}" """);
        _body.Append("/>");
    }

    public void Ellipse(double cx, double cy, double rx, double ry, string fill, string? stroke = null, double strokeWidth = 1.5)
    {
        EnsureBudget();
        _body.Append($"""<ellipse cx="{F(cx)}" cy="{F(cy)}" rx="{F(Math.Max(0, rx))}" ry="{F(Math.Max(0, ry))}" fill="{SafeColor(fill, "none")}" """);
        if (!string.IsNullOrEmpty(stroke) && stroke != "none")
            _body.Append($"""stroke="{SafeColor(stroke, Palette.LineHex)}" stroke-width="{F(strokeWidth)}" """);
        _body.Append("/>");
    }

    public void Line(double x1, double y1, double x2, double y2, string stroke, double strokeWidth = 1.5, string? dashArray = null, string? markerEnd = null, string? markerStart = null)
    {
        EnsureBudget();
        _body.Append($"""<line x1="{F(x1)}" y1="{F(y1)}" x2="{F(x2)}" y2="{F(y2)}" stroke="{SafeColor(stroke, Palette.LineHex)}" stroke-width="{F(strokeWidth)}" """);
        if (!string.IsNullOrEmpty(dashArray)) _body.Append($"""stroke-dasharray="{Escape(dashArray)}" """);
        if (!string.IsNullOrEmpty(markerStart)) _body.Append($"""marker-start="url(#{markerStart})" """);
        if (!string.IsNullOrEmpty(markerEnd)) _body.Append($"""marker-end="url(#{markerEnd})" """);
        _body.Append("/>");
    }

    public void Polygon(ReadOnlySpan<(double X, double Y)> points, string fill, string? stroke = null, double strokeWidth = 1.5, double fillOpacity = 1.0)
    {
        EnsureBudget();
        _body.Append("<polygon points=\"");
        for (int i = 0; i < points.Length; i++)
        {
            if (i > 0) _body.Append(' ');
            _body.Append($"{F(points[i].X)}").Append(',').Append($"{F(points[i].Y)}");
        }
        _body.Append($""" " fill="{SafeColor(fill, "none")}" """);
        if (fillOpacity < 0.999) _body.Append($"""fill-opacity="{F(fillOpacity)}" """);
        if (!string.IsNullOrEmpty(stroke) && stroke != "none")
            _body.Append($"""stroke="{SafeColor(stroke, Palette.LineHex)}" stroke-width="{F(strokeWidth)}" stroke-linejoin="round" """);
        _body.Append("/>");
    }

    public void Path(string d, string fill, string? stroke = null, double strokeWidth = 1.5, string? dashArray = null, string? markerEnd = null, string? markerStart = null, double fillOpacity = 1.0, double strokeOpacity = 1.0)
    {
        EnsureBudget();
        _body.Append("<path d=\"").Append(d);
        FinishPath(fill, stroke, strokeWidth, dashArray, markerEnd, markerStart, fillOpacity, strokeOpacity);
    }

    /// <summary>Draws a laid out edge, writing its route straight into the document.</summary>
    public void EdgePath(LayoutEdge edge, string stroke, double strokeWidth = 1.5, string? dashArray = null, string? markerEnd = null, string? markerStart = null)
    {
        EnsureBudget();
        _body.Append("<path d=\"");
        LayeredGraphLayout.AppendEdgePath(_body, edge, Options.RoundedEdges);
        FinishPath("none", stroke, strokeWidth, dashArray, markerEnd, markerStart, 1, 1);
    }

    private void FinishPath(string fill, string? stroke, double strokeWidth, string? dashArray, string? markerEnd, string? markerStart, double fillOpacity, double strokeOpacity)
    {
        _body.Append('"').Append($""" fill="{SafeColor(fill, "none")}" """);
        if (fillOpacity < 0.999) _body.Append($"""fill-opacity="{F(fillOpacity)}" """);
        if (!string.IsNullOrEmpty(stroke) && stroke != "none")
        {
            _body.Append($"""stroke="{SafeColor(stroke, Palette.LineHex)}" stroke-width="{F(strokeWidth)}" stroke-linecap="round" stroke-linejoin="round" """);
            if (strokeOpacity < 0.999) _body.Append($"""stroke-opacity="{F(strokeOpacity)}" """);
            if (!string.IsNullOrEmpty(dashArray)) _body.Append($"""stroke-dasharray="{Escape(dashArray)}" """);
        }
        if (!string.IsNullOrEmpty(markerStart)) _body.Append($"""marker-start="url(#{markerStart})" """);
        if (!string.IsNullOrEmpty(markerEnd)) _body.Append($"""marker-end="url(#{markerEnd})" """);
        _body.Append("/>");
    }

    public void Text(double x, double y, string text, double? size = null, string? fill = null, string anchor = "middle", string weight = "400", string? fontFamily = null, string? fontStyle = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        TextDecoded(x, y, MermaidText.Decode(text), size, fill, anchor, weight, fontFamily, fontStyle);
    }

    private void TextDecoded(double x, double y, string text, double? size = null, string? fill = null, string anchor = "middle", string weight = "400", string? fontFamily = null, string? fontStyle = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        EnsureBudget();
        double fs = size ?? FontSize;
        string col = SafeColor(fill, Palette.TextHex);
        _body.Append($"""<text x="{F(x)}" y="{F(y)}" fill="{col}" font-size="{F(fs)}" """);
        if (weight != "500") _body.Append($"""font-weight="{weight}" """);
        if (anchor != "middle") _body.Append($"""text-anchor="{anchor}" """);
        if (fontFamily is not null && fontFamily != FontFamily) _body.Append($"""font-family="{Escape(fontFamily)}" """);
        if (!string.IsNullOrEmpty(fontStyle)) _body.Append($"""font-style="{fontStyle}" """);
        _body.Append('>').Append(Escape(text)).Append("</text>");
    }

    public void DrawDecodedLines(double cx, double cy, string[] lines, double? size = null, string? fill = null, string anchor = "middle", string weight = "500", double lineHeightFactor = 1.35)
    {
        if (lines.Length == 0) return;
        double fs = size ?? FontSize;
        if (lines.Length == 1)
        {
            TextDecoded(cx, cy, lines[0], fs, fill, anchor, weight);
            return;
        }
        double lh = fs * lineHeightFactor;
        double startY = cy - (lines.Length - 1) * lh * 0.5;
        for (int i = 0; i < lines.Length; i++)
        {
            TextDecoded(cx, startY + i * lh, lines[i], fs, fill, anchor, weight);
        }
    }

    public void MultilineText(double cx, double cy, string? label, double? size = null, string? fill = null, string anchor = "middle", string weight = "500", double lineHeightFactor = 1.35)
    {
        if (string.IsNullOrEmpty(label)) return;
        double fs = size ?? FontSize;
        if (IsSingleLine(label))
        {
            Text(cx, cy, label, fs, fill, anchor, weight);
            return;
        }
        var lines = SplitLabelLines(label);
        double lh = fs * lineHeightFactor;
        double startY = cy - (lines.Length - 1) * lh * 0.5;
        for (int i = 0; i < lines.Length; i++)
        {
            Text(cx, startY + i * lh, lines[i].Trim(), fs, fill, anchor, weight);
        }
    }

    public void Title(double canvasWidth, double y, string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        title = MermaidText.CleanLabel(title);
        _titleWidth = MeasureText(title, FontSize + 3) + 16;
        Text(canvasWidth * 0.5, y, title, FontSize + 3, Palette.TextHex, "middle", "700");
    }

    /// <summary>Titles of subgraph boxes. Call after the edges: the backing keeps a title readable where an edge enters below it.</summary>
    public void ClusterTitles(List<LayoutSubgraph> subgraphs, double fontSize, string color, string weight = "600", bool centered = false, DiagramStyles? styles = null)
    {
        foreach (var sg in subgraphs)
        {
            if (string.IsNullOrWhiteSpace(sg.Title)) continue;
            var style = new ShapeStyle { Fill = Palette.ClusterFillHex, Text = color, Stroke = Palette.ClusterBorderHex };
            styles?.Apply(sg.Id, ref style, useDefault: false);
            double width = MeasureText(sg.Title, fontSize) + 8;
            double x = centered ? sg.X + sg.Width * 0.5 : sg.X + 12;
            Rect(centered ? x - width * 0.5 : x - 4, sg.Y + 16 - fontSize * 0.7, width, fontSize * 1.4, style.Fill, null, 0, 3);
            Text(x, sg.Y + 16, sg.Title, fontSize, style.Text, centered ? "middle" : "start", weight);
        }
    }

    public double EdgeLabelFontSize => Math.Max(11, FontSize - 2);

    /// <summary>Size of the pill drawn by <see cref="EdgeLabelPill"/>; the layout reserves exactly this room.</summary>
    public static (double Width, double Height) MeasureEdgeLabel(string? label, double fontSize)
    {
        var (w, h) = MeasureMultiline(label, fontSize, 1.25);
        return (w + 14, h + 6);
    }

    /// <summary>
    /// Distance from a side of the bounding box to the outline drawn by <see cref="DrawNodeShape"/>, <paramref name="offset"/>
    /// away from the middle of that side, so edges end on the shape.
    /// </summary>
    public static double BorderInset(FlowchartNodeShape shape, double w, double h, NodeSide side, double offset)
    {
        bool vertical = side is NodeSide.Top or NodeSide.Bottom;
        double half = Math.Max(1, (vertical ? w : h) * 0.5);
        double t = Math.Clamp(offset / half, -1, 1);
        double slant = Math.Min(16, w * 0.2);
        switch (shape)
        {
            case FlowchartNodeShape.Diamond:
                return (vertical ? h : w) * 0.5 * Math.Abs(t);
            case FlowchartNodeShape.Circle or FlowchartNodeShape.DoubleCircle:
                return half * (1 - Math.Sqrt(1 - t * t));
            case FlowchartNodeShape.Stadium when !vertical && h <= w:
                return half * (1 - Math.Sqrt(1 - t * t));
            case FlowchartNodeShape.Cylinder when vertical:
                return Math.Min(10, h * 0.22) * (1 - Math.Sqrt(1 - t * t));
            case FlowchartNodeShape.Hexagon when !vertical:
                return slant * Math.Abs(t);
            case FlowchartNodeShape.Asymmetric when side == NodeSide.Left:
                return Math.Min(14, w * 0.18) * (1 - Math.Abs(t));
            case FlowchartNodeShape.Parallelogram when !vertical:
                return slant * 0.5 * (side == NodeSide.Left ? 1 - t : 1 + t);
            case FlowchartNodeShape.ParallelogramAlt when !vertical:
                return slant * 0.5 * (side == NodeSide.Left ? 1 + t : 1 - t);
            case FlowchartNodeShape.Trapezoid when !vertical:
                return slant * 0.5 * (1 - t);
            case FlowchartNodeShape.TrapezoidAlt when !vertical:
                return slant * 0.5 * (1 + t);
            default:
                return 0;
        }
    }

    public void EdgeLabelPill(double cx, double cy, string label, double? fontSize = null, string? color = null)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        double fs = fontSize ?? EdgeLabelFontSize;
        var (pw, ph) = MeasureEdgeLabel(label, fs);
        Rect(cx - pw * 0.5, cy - ph * 0.5, pw, ph, Palette.EdgeLabelHex, Palette.EdgeLabelBorderHex, 1.0, 5);
        MultilineText(cx, cy, label, fs, color ?? Palette.EdgeLabelTextHex, "middle", "500", 1.25);
    }

    public void DrawNodeShape(FlowchartNodeShape shape, double x, double y, double w, double h, string fill, string stroke, double strokeWidth = 1.5, string? dashArray = null)
    {
        double cx = x + w * 0.5;
        double cy = y + h * 0.5;

        switch (shape)
        {
            case FlowchartNodeShape.Rounded:
                Rect(x, y, w, h, fill, stroke, strokeWidth, 8, dashArray);
                break;
            case FlowchartNodeShape.Stadium:
                Rect(x, y, w, h, fill, stroke, strokeWidth, Math.Min(w, h) * 0.5, dashArray);
                break;
            case FlowchartNodeShape.Subroutine:
                Rect(x, y, w, h, fill, stroke, strokeWidth, 2, dashArray);
                Line(x + 8, y, x + 8, y + h, stroke, strokeWidth);
                Line(x + w - 8, y, x + w - 8, y + h, stroke, strokeWidth);
                break;
            case FlowchartNodeShape.Cylinder:
            {
                double ry = Math.Min(10, h * 0.22);
                double rx = w * 0.5;
                string d = $"M {F(x)} {F(y + ry)} A {F(rx)} {F(ry)} 0 0 1 {F(x + w)} {F(y + ry)} L {F(x + w)} {F(y + h - ry)} A {F(rx)} {F(ry)} 0 0 1 {F(x)} {F(y + h - ry)} Z";
                Path(d, fill, stroke, strokeWidth, dashArray);
                string topArc = $"M {F(x)} {F(y + ry)} A {F(rx)} {F(ry)} 0 0 0 {F(x + w)} {F(y + ry)}";
                Path(topArc, "none", stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.Circle:
                Circle(cx, cy, Math.Max(w, h) * 0.5, fill, stroke, strokeWidth);
                break;
            case FlowchartNodeShape.DoubleCircle:
            {
                double r = Math.Max(w, h) * 0.5;
                Circle(cx, cy, r, fill, stroke, strokeWidth);
                Circle(cx, cy, Math.Max(2, r - 5), "none", stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.Diamond:
                Polygon([(cx, y), (x + w, cy), (cx, y + h), (x, cy)], fill, stroke, strokeWidth);
                break;
            case FlowchartNodeShape.Hexagon:
            {
                double dx = Math.Min(16, w * 0.2);
                Polygon([(x + dx, y), (x + w - dx, y), (x + w, cy), (x + w - dx, y + h), (x + dx, y + h), (x, cy)], fill, stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.Asymmetric:
            {
                double dx = Math.Min(14, w * 0.18);
                Polygon([(x, y), (x + w, y), (x + w, y + h), (x, y + h), (x + dx, cy)], fill, stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.Parallelogram:
            {
                double dx = Math.Min(16, w * 0.2);
                Polygon([(x + dx, y), (x + w, y), (x + w - dx, y + h), (x, y + h)], fill, stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.ParallelogramAlt:
            {
                double dx = Math.Min(16, w * 0.2);
                Polygon([(x, y), (x + w - dx, y), (x + w, y + h), (x + dx, y + h)], fill, stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.Trapezoid:
            {
                double dx = Math.Min(16, w * 0.2);
                Polygon([(x + dx, y), (x + w - dx, y), (x + w, y + h), (x, y + h)], fill, stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.TrapezoidAlt:
            {
                double dx = Math.Min(16, w * 0.2);
                Polygon([(x, y), (x + w, y), (x + w - dx, y + h), (x + dx, y + h)], fill, stroke, strokeWidth);
                break;
            }
            case FlowchartNodeShape.Note:
            {
                double fold = 10;
                Polygon([(x, y), (x + w - fold, y), (x + w, y + fold), (x + w, y + h), (x, y + h)], fill, stroke, strokeWidth);
                Path($"M {F(x + w - fold)} {F(y)} L {F(x + w - fold)} {F(y + fold)} L {F(x + w)} {F(y + fold)}", "none", stroke, strokeWidth);
                break;
            }
            default:
                Rect(x, y, w, h, fill, stroke, strokeWidth, 6, dashArray);
                break;
        }
    }

    public string Build(double width, double height, string? accTitle = null, string? accDescr = null)
    {
        double w = Math.Max(1, Math.Ceiling(width));
        double h = Math.Max(1, Math.Ceiling(height));
        // A title wider than the diagram extends the canvas evenly to both sides of it
        double left = Math.Max(0, Math.Ceiling((_titleWidth - w) * 0.5));
        w += left * 2;
        var sb = new StringBuilder(_defs.Length + 512);
        sb.Append($"""<svg xmlns="http://www.w3.org/2000/svg" width="{F(w)}" height="{F(h)}" viewBox="{F(-left)} 0 {F(w)} {F(h)}" font-family="{Escape(FontFamily)}" font-weight="500" text-anchor="middle" dominant-baseline="central">""");
        if (!string.IsNullOrWhiteSpace(accTitle))
            sb.Append("<title>").Append(Escape(accTitle)).Append("</title>");
        if (!string.IsNullOrWhiteSpace(accDescr))
            sb.Append("<desc>").Append(Escape(accDescr)).Append("</desc>");
        if (_defs.Length > 0)
            sb.Append("<defs>").Append(_defs).Append("</defs>");
        if (!Options.Transparent)
            sb.Append($"""<rect x="{F(-left)}" y="0" width="{F(w)}" height="{F(h)}" fill="{Palette.BackgroundHex}"/>""");
        // The body can be megabytes long, so copy it once, straight into the result
        const string end = "</svg>";
        return string.Create(sb.Length + _body.Length + end.Length, (Head: sb, Body: _body), static (target, parts) =>
        {
            parts.Head.CopyTo(0, target, parts.Head.Length);
            parts.Body.CopyTo(0, target[parts.Head.Length..], parts.Body.Length);
            end.CopyTo(target[^end.Length..]);
        });
    }
}

/// <summary>
/// A coordinate written with at most two decimals. Formats straight into the destination of an interpolated
/// <see cref="StringBuilder"/> append, so emitting numbers allocates nothing.
/// </summary>
internal readonly struct SvgNum(double value) : ISpanFormattable
{
    private const int MaxLength = 20;

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        // Out-of-range and non-finite values take the general path
        if (!(Math.Abs(value) < 1e12)) return value.TryFormat(destination, out charsWritten, "0.##", CultureInfo.InvariantCulture);

        charsWritten = 0;
        if (destination.Length < MaxLength) return false;
        long hundredths = (long)Math.Round(value * 100.0, MidpointRounding.AwayFromZero);
        if (hundredths < 0)
        {
            destination[charsWritten++] = '-';
            hundredths = -hundredths;
        }
        (hundredths / 100).TryFormat(destination[charsWritten..], out int digits, default, CultureInfo.InvariantCulture);
        charsWritten += digits;
        int fraction = (int)(hundredths % 100);
        if (fraction != 0)
        {
            destination[charsWritten++] = '.';
            destination[charsWritten++] = (char)('0' + fraction / 10);
            if (fraction % 10 != 0) destination[charsWritten++] = (char)('0' + fraction % 10);
        }
        return true;
    }

    public string ToString(string? format, IFormatProvider? formatProvider) => ToString();

    public override string ToString()
    {
        Span<char> buffer = stackalloc char[MaxLength];
        return TryFormat(buffer, out int written, default, null)
            ? new string(buffer[..written])
            : value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
