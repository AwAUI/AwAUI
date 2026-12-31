using System.Globalization;

namespace StreamMark.Mermaid.Engine;

internal struct ShapeStyle
{
    public string Fill;
    public string Stroke;
    public string Text;
    public double StrokeWidth;
    public string? Dash;
}

/// <summary><c>classDef</c>, <c>class</c>, <c>:::</c> and <c>style</c>. Resolved when drawing, so statements may precede the elements they name.</summary>
internal sealed class DiagramStyles
{
    private readonly Dictionary<string, Dictionary<string, string>> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _inline = new(StringComparer.Ordinal);

    /// <summary>Consumes a styling statement. Class diagrams assign classes with <c>cssClass</c>, everything else with <c>class</c>.</summary>
    public bool TryParse(string line, string assignKeyword = "class")
    {
        if (MermaidText.TryKeyword(line, "classDef", out var rest))
        {
            if (SplitTarget(rest, out var names, out var css))
            {
                foreach (var name in SplitNames(names)) Merge(_definitions, name, ParseProperties(css));
            }
            return true;
        }
        if (MermaidText.TryKeyword(line, "style", out rest))
        {
            if (SplitTarget(rest, out var ids, out var css))
            {
                foreach (var id in SplitNames(ids)) Merge(_inline, id, ParseProperties(css));
            }
            return true;
        }
        if (MermaidText.TryKeyword(line, assignKeyword, out rest))
        {
            rest = rest.TrimEnd(';').Trim();
            int split = rest.LastIndexOf(' ');
            if (split > 0)
            {
                foreach (var id in SplitNames(rest[..split].Trim().Trim('"'))) Assign(id, rest[(split + 1)..]);
            }
            return true;
        }
        return false;
    }

    public void Assign(string id, string className)
    {
        if (className.Length == 0) return;
        if (!_classes.TryGetValue(id, out var list)) _classes[id] = list = [];
        if (list.Count < 32) list.Add(className);
    }

    /// <summary>Applies what is styled for <paramref name="id"/>; false when nothing is.</summary>
    public bool Apply(string id, ref ShapeStyle style, bool useDefault = true)
    {
        bool styled = false;
        if (useDefault && _definitions.TryGetValue("default", out var fallback)) Use(fallback, ref style);
        if (_classes.TryGetValue(id, out var classes))
        {
            foreach (var name in classes)
            {
                if (_definitions.TryGetValue(name, out var definition)) Use(definition, ref style);
            }
        }
        if (_inline.TryGetValue(id, out var inline)) Use(inline, ref style);
        return styled;

        void Use(Dictionary<string, string> properties, ref ShapeStyle target)
        {
            styled = true;
            ApplyProperties(properties, ref target);
        }
    }

    public static void ApplyProperties(Dictionary<string, string> properties, ref ShapeStyle style)
    {
        if (properties.TryGetValue("fill", out var fill))
        {
            style.Fill = SvgBuilder.SafeColor(fill, style.Fill);
            // Diagrams are styled for a light page; keep the text legible when only the fill is given
            if (!properties.ContainsKey("color")) style.Text = ReadableOn(style.Fill, style.Text);
        }
        if (properties.TryGetValue("stroke", out var stroke)) style.Stroke = SvgBuilder.SafeColor(stroke, style.Stroke);
        if (properties.TryGetValue("color", out var color)) style.Text = SvgBuilder.SafeColor(color, style.Text);
        if (properties.TryGetValue("stroke-dasharray", out var dash)) style.Dash = SafeDash(dash);
        if (properties.TryGetValue("stroke-width", out var width)
            && double.TryParse(width.Replace("px", "", StringComparison.OrdinalIgnoreCase).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            && double.IsFinite(parsed))
        {
            style.StrokeWidth = Math.Clamp(parsed, 0, 8);
        }
    }

    public static Dictionary<string, string> ParseProperties(string css)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int depth = 0, start = 0;
        for (int i = 0; i <= css.Length; i++)
        {
            if (i < css.Length)
            {
                if (css[i] == '(') depth++;
                else if (css[i] == ')' && depth > 0) depth--;
                bool separator = css[i] == ';' || (css[i] == ',' && depth == 0 && (i == 0 || css[i - 1] != '\\'));
                if (!separator) continue;
            }
            string pair = css[start..i];
            start = i + 1;
            int colon = pair.IndexOf(':');
            if (colon <= 0) continue;
            string value = pair[(colon + 1)..].Replace("\\,", ",", StringComparison.Ordinal).Replace("!important", "", StringComparison.OrdinalIgnoreCase).Trim();
            map[pair[..colon].Trim()] = value;
        }
        return map;
    }

    public static bool SplitTarget(string rest, out string target, out string css)
    {
        // "a, b fill:#fff": the names end at the last blank before the first property
        int colon = rest.IndexOf(':');
        int split = colon < 0 ? -1 : rest[..colon].TrimEnd().LastIndexOf(' ');
        (target, css) = split > 0 ? (rest[..split].Trim(), rest[(split + 1)..]) : (string.Empty, string.Empty);
        return split > 0;
    }

    public static void Merge<TKey>(Dictionary<TKey, Dictionary<string, string>> into, TKey key, Dictionary<string, string> properties) where TKey : notnull
    {
        if (!into.TryGetValue(key, out var existing)) into[key] = properties;
        else foreach (var (name, value) in properties) existing[name] = value;
    }

    private static string[] SplitNames(string names) => names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? SafeDash(string dash)
    {
        foreach (char c in dash)
        {
            if (!char.IsAsciiDigit(c) && c is not (' ' or ',' or '.' or 'p' or 'x')) return null;
        }
        string value = dash.Replace("px", "", StringComparison.Ordinal).Replace('p', ' ').Replace('x', ' ').Trim();
        return value.Length is 0 or > 64 || value == "0" ? null : value;
    }

    private static string ReadableOn(string fill, string text)
    {
        if (Luminance(fill) is not { } background || Luminance(text) is not { } foreground || Math.Abs(background - foreground) > 0.4) return text;
        return background > 0.5 ? "#18181b" : "#fafafa";
    }

    private static double? Luminance(string color)
    {
        if (color.Length is not (4 or 7) || color[0] != '#' || !uint.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return null;
        var (r, g, b) = color.Length == 4
            ? ((v >> 8 & 15) * 17, (v >> 4 & 15) * 17, (v & 15) * 17)
            : (v >> 16 & 255, v >> 8 & 255, v & 255);
        return (r * 0.299 + g * 0.587 + b * 0.114) / 255;
    }
}
