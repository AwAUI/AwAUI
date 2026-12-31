using System.Globalization;
using System.Net;
using System.Text;

namespace StreamMark.Mermaid.Engine;

/// <summary>Label text conventions shared by all diagrams: entities, the HTML subset authors use in labels, and markdown strings.</summary>
internal static class MermaidText
{
    private const int MaxEntityLength = 10;
    private const int MaxTagLength = 200;

    private static readonly HashSet<string> FormattingTags = new(StringComparer.Ordinal)
    {
        "b", "strong", "i", "em", "u", "s", "small", "big", "sub", "sup", "code", "span", "div", "p", "font", "center", "a", "h1", "h2", "h3", "h4", "pre",
    };

    /// <summary>Resolves <c>#quot;</c>, <c>#35;</c>, <c>&amp;lt;</c> and the like. Mermaid writes entities with either prefix.</summary>
    public static string Decode(string text)
    {
        int at = text.AsSpan().IndexOfAny('#', '&');
        if (at < 0 || text.IndexOf(';', at) < 0) return text;

        StringBuilder? sb = null;
        int copied = 0;
        for (int i = at; i < text.Length; i++)
        {
            if (text[i] is not ('#' or '&') || !TryGetEntityEnd(text, i, out int end)) continue;
            string name = text[(i + 1)..end];
            string entity = text[i] == '#' && char.IsAsciiDigit(name[0]) ? $"&#{name};" : $"&{name};";
            string decoded = WebUtility.HtmlDecode(entity);
            if (decoded == entity) continue;
            sb ??= new StringBuilder(text.Length);
            sb.Append(text, copied, i - copied).Append(decoded == "\u00A0" ? " " : decoded);
            i = end;
            copied = end + 1;
        }
        return sb is null ? text : sb.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>Whether the semicolon at <paramref name="index"/> ends an entity rather than a statement.</summary>
    public static bool IsEntityEnd(string text, int index)
    {
        for (int i = index - 1; i >= 0 && index - i <= MaxEntityLength + 1; i--)
        {
            if (text[i] is '#' or '&') return TryGetEntityEnd(text, i, out int end) && end == index;
            if (!char.IsAsciiLetterOrDigit(text[i])) return false;
        }
        return false;
    }

    private static bool TryGetEntityEnd(string text, int start, out int end)
    {
        end = start + 1;
        if (end < text.Length && text[start] == '&' && text[end] == '#') end++;
        int first = end;
        while (end < text.Length && end - first < MaxEntityLength && char.IsAsciiLetterOrDigit(text[end])) end++;
        return end > first && end < text.Length && text[end] == ';';
    }

    /// <summary>Turns <c>&lt;br&gt;</c> into line breaks and drops formatting tags; anything else in angle brackets is text.</summary>
    public static string ReplaceTags(string text)
    {
        int at = text.IndexOf('<');
        if (at < 0) return text;
        StringBuilder? sb = null;
        int copied = 0;
        for (int i = at; i < text.Length; i++)
        {
            if (text[i] != '<') continue;
            int name = i + 1;
            if (name < text.Length && text[name] == '/') name++;
            int nameEnd = name;
            while (nameEnd < text.Length && nameEnd - name < 8 && char.IsAsciiLetterOrDigit(text[nameEnd])) nameEnd++;
            if (nameEnd == name) continue;
            int close = text.IndexOf('>', nameEnd, Math.Min(MaxTagLength, text.Length - nameEnd));
            if (close < 0 || (close > nameEnd && text[nameEnd] is not (' ' or '/' or '\t'))) continue;
            bool isBreak = nameEnd - name == 2 && text.AsSpan(name, 2).Equals("br", StringComparison.OrdinalIgnoreCase);
            if (!isBreak && !FormattingTags.Contains(text[name..nameEnd])) continue;
            sb ??= new StringBuilder(text.Length);
            sb.Append(text, copied, i - copied);
            if (isBreak) sb.Append('\n');
            i = close;
            copied = close + 1;
        }
        return sb is null ? text : sb.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>Label as written in the source to label as shown: quotes, markdown strings and icon references removed.</summary>
    public static string CleanLabel(string raw)
    {
        string text = MermaidPreprocessor.Unquote(raw.Trim()).Trim();
        if (text.Length >= 2 && text[0] == '`' && text[^1] == '`')
        {
            text = text[1..^1].Replace("**", "", StringComparison.Ordinal).Replace("__", "", StringComparison.Ordinal);
            text = StripEmphasis(text).Trim();
        }
        return text.Contains(":fa-", StringComparison.Ordinal) ? StripIcons(text) : text;
    }

    /// <summary>Removes <c>*word*</c> markers but keeps free-standing asterisks such as in <c>2 * 3</c>.</summary>
    private static string StripEmphasis(string text)
    {
        if (!text.Contains('*')) return text;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            bool spaceBefore = i == 0 || char.IsWhiteSpace(text[i - 1]);
            bool spaceAfter = i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]);
            if (text[i] != '*' || (spaceBefore && spaceAfter)) sb.Append(text[i]);
        }
        return sb.ToString();
    }

    /// <summary>Icon fonts are not available, so <c>fa:fa-car Drive</c> is shown as its text.</summary>
    private static string StripIcons(string text)
    {
        var words = text.Split(' ');
        var kept = words.Where(w => !(w.StartsWith("fa", StringComparison.Ordinal) && w.IndexOf(":fa-", StringComparison.Ordinal) is > 0 and < 5)).ToArray();
        return kept.Length == 0 ? text : string.Join(' ', kept);
    }

    /// <summary>Whether <paramref name="line"/> starts with the keyword as a whole word; <paramref name="rest"/> is what follows it.</summary>
    public static bool TryKeyword(string line, string keyword, out string rest)
    {
        rest = string.Empty;
        if (!line.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) return false;
        if (line.Length == keyword.Length) return true;
        if (!char.IsWhiteSpace(line[keyword.Length])) return false;
        rest = line[keyword.Length..].Trim();
        return true;
    }

    /// <summary>Parses a finite number. Infinity and NaN would end up as invalid coordinates.</summary>
    public static bool TryNumber(ReadOnlySpan<char> text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && Math.Abs(value) < 1e100;

    /// <summary>Splits at <paramref name="separator"/> outside of quotes and brackets. Entries are trimmed and empty ones dropped.</summary>
    public static List<string> SplitList(string text, char separator = ',', int maxCount = int.MaxValue)
    {
        List<string> parts = [];
        bool quoted = false;
        int depth = 0, start = 0;
        for (int i = 0; i <= text.Length && parts.Count < maxCount; i++)
        {
            if (i < text.Length)
            {
                char c = text[i];
                if (c == '"') quoted = !quoted;
                else if (!quoted && c is '[' or '(' or '{') depth++;
                else if (!quoted && c is ']' or ')' or '}' && depth > 0) depth--;
                if (c != separator || quoted || depth > 0) continue;
            }
            var part = text.AsSpan(start, i - start).Trim();
            if (part.Length > 0) parts.Add(part.ToString());
            start = i + 1;
        }
        return parts;
    }

    /// <summary>Splits <c>id["Label"]</c> into its parts; the label is the id when there is none.</summary>
    public static (string Id, string Label) ParseIdLabel(string text)
    {
        text = text.Trim();
        int open = text.StartsWith('"') ? -1 : text.IndexOf('[');
        int close = text.LastIndexOf(']');
        if (open < 0 || close < open)
        {
            string id = CleanLabel(text);
            return (id, id);
        }
        string name = text[..open].Trim(), label = CleanLabel(text[(open + 1)..close]);
        return name.Length == 0 ? (label, label) : (name, label.Length == 0 ? name : label);
    }

    public static LayoutDirection? ParseDirection(string token) => token.Trim().TrimEnd(';').ToUpperInvariant() switch
    {
        "LR" or ">" => LayoutDirection.LR,
        "RL" or "<" => LayoutDirection.RL,
        "BT" or "^" => LayoutDirection.BT,
        "TD" or "TB" or "V" => LayoutDirection.TD,
        _ => null,
    };
}
