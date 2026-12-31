namespace StreamMark.Mermaid.Engine;

internal sealed record PreprocessedDiagram(
    MermaidDiagramType Kind,
    string HeaderLine,
    IReadOnlyList<string> Lines,
    IReadOnlyList<string> RawIndentedLines,
    string? Title,
    string? AccTitle,
    string? AccDescr);

internal static class MermaidPreprocessor
{
    public static PreprocessedDiagram Process(string source, MermaidResourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > limits.MaxInputLength)
        {
            source = source[..limits.MaxInputLength];
        }

        var rawLines = SplitLines(source, limits.MaxLines);
        string? title = null;
        string? accTitle = null;
        string? accDescr = null;

        int i = 0;
        // Skip leading blank lines
        while (i < rawLines.Count && string.IsNullOrWhiteSpace(rawLines[i])) i++;

        // Optional YAML frontmatter --- ... ---
        if (i < rawLines.Count && rawLines[i].Trim() == "---")
        {
            i++;
            while (i < rawLines.Count && rawLines[i].Trim() != "---")
            {
                var fmLine = rawLines[i].Trim();
                if (fmLine.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
                {
                    title = Unquote(fmLine[6..].Trim());
                }
                i++;
            }
            if (i < rawLines.Count && rawLines[i].Trim() == "---") i++;
        }

        var cleanLines = new List<string>(rawLines.Count);
        var indentedLines = new List<string>(rawLines.Count);
        bool inMultilineDirective = false;

        for (; i < rawLines.Count; i++)
        {
            var raw = rawLines[i];
            var trimmed = raw.Trim();

            if (inMultilineDirective)
            {
                if (trimmed.Contains("}%%", StringComparison.Ordinal))
                {
                    inMultilineDirective = false;
                }
                continue;
            }

            if (trimmed.StartsWith("%%{", StringComparison.Ordinal))
            {
                int close = trimmed.IndexOf("}%%", StringComparison.Ordinal);
                if (close < 0)
                {
                    inMultilineDirective = true;
                    continue;
                }
                // "%%{init: …}%% flowchart LR" is valid on one line
                raw = trimmed = trimmed[(close + 3)..].Trim();
                if (trimmed.Length == 0) continue;
            }

            if (trimmed.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            // Strip inline %% comment (outside quotes)
            raw = StripInlineComment(raw);
            trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (trimmed.StartsWith("accTitle:", StringComparison.OrdinalIgnoreCase))
            {
                accTitle = trimmed[9..].Trim();
                continue;
            }
            if (trimmed.StartsWith("accDescr:", StringComparison.OrdinalIgnoreCase))
            {
                accDescr = trimmed[9..].Trim();
                continue;
            }

            if (trimmed.StartsWith("accDescr", StringComparison.OrdinalIgnoreCase) && trimmed.AsSpan(8).TrimStart().StartsWith("{"))
            {
                // accDescr { … } usually spans lines; without a closing brace only this line belongs to it
                string text = trimmed[(trimmed.IndexOf('{') + 1)..];
                int last = i;
                while (!rawLines[last].Contains('}') && last + 1 < rawLines.Count) last++;
                if (rawLines[last].Contains('}'))
                {
                    for (; i < last; i++) text += " " + rawLines[i + 1].Trim();
                    text = text[..text.LastIndexOf('}')];
                }
                accDescr = text.Trim();
                continue;
            }

            if (cleanLines.Count == 0 && SplitsHeader(trimmed, out int semicolon))
            {
                // "graph TD; A-->B; B-->C": what follows the header is a line of its own
                cleanLines.Add(trimmed[..semicolon].TrimEnd());
                indentedLines.Add(cleanLines[0]);
                raw = trimmed = trimmed[(semicolon + 1)..].Trim();
                if (trimmed.Length == 0) continue;
            }

            cleanLines.Add(trimmed);
            indentedLines.Add(raw);
        }

        if (cleanLines.Count == 0)
        {
            return new PreprocessedDiagram(MermaidDiagramType.Unknown, string.Empty, [], [], title, accTitle, accDescr);
        }

        string header = cleanLines[0];
        var kind = DetectKind(header);
        return new PreprocessedDiagram(kind, header, cleanLines, indentedLines, title, accTitle, accDescr);
    }

    private static bool SplitsHeader(string header, out int semicolon)
    {
        semicolon = header.IndexOf(';');
        return semicolon > 0 && DetectKind(header) is MermaidDiagramType.Flowchart or MermaidDiagramType.Sequence
            or MermaidDiagramType.Class or MermaidDiagramType.State or MermaidDiagramType.Er;
    }

    public static MermaidDiagramType DetectKind(string headerLine)
    {
        var s = headerLine.Trim();
        if (s.Length == 0) return MermaidDiagramType.Unknown;

        // First token (whitespace or punctuation separated)
        int end = 0;
        while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] != ':' && s[end] != ';') end++;
        var tok = s[..end];

        if (tok.Equals("flowchart", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("flowchart-v2", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("flowchart-elk", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("graph", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Flowchart;

        if (tok.Equals("sequenceDiagram", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Sequence;

        if (tok.Equals("classDiagram", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("classDiagram-v2", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Class;

        if (tok.Equals("stateDiagram", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("stateDiagram-v2", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.State;

        if (tok.Equals("erDiagram", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Er;

        if (tok.Equals("gantt", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Gantt;

        if (tok.Equals("pie", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Pie;

        if (tok.Equals("gitGraph", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.GitGraph;

        if (tok.Equals("journey", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Journey;

        if (tok.Equals("mindmap", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Mindmap;

        if (tok.Equals("timeline", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Timeline;

        if (tok.Equals("quadrantChart", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Quadrant;

        if (tok.Equals("xychart-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("xychart", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.XyChart;

        if (tok.Equals("sankey-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("sankey", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Sankey;

        if (tok.Equals("block-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("block", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Block;

        if (tok.Equals("packet-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("packet", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Packet;

        if (tok.Equals("kanban", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Kanban;

        if (tok.Equals("architecture-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("architecture", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Architecture;

        if (tok.Equals("C4Context", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("C4Container", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("C4Component", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("C4Dynamic", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("C4Deployment", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.C4;

        if (tok.Equals("requirementDiagram", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Requirement;

        if (tok.Equals("radar-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("radar", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Radar;

        if (tok.Equals("treemap-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("treemap", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Treemap;

        if (tok.Equals("venn-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("venn", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.Venn;

        if (tok.Equals("treeView-beta", StringComparison.OrdinalIgnoreCase)
            || tok.Equals("treeView", StringComparison.OrdinalIgnoreCase))
            return MermaidDiagramType.TreeView;

        return MermaidDiagramType.Unknown;
    }

    internal static List<string> SplitLines(string source, int maxLines)
    {
        var list = new List<string>();
        int start = 0;
        for (int i = 0; i <= source.Length; i++)
        {
            if (i == source.Length || source[i] == '\n')
            {
                int len = i - start;
                if (len > 0 && source[start + len - 1] == '\r') len--;
                list.Add(source.Substring(start, len));
                start = i + 1;
                if (list.Count >= maxLines) break;
            }
        }
        return list;
    }

    internal static string StripInlineComment(string line)
    {
        bool inDouble = false;
        bool inSingle = false;
        for (int i = 0; i < line.Length - 1; i++)
        {
            char c = line[i];
            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (!inDouble && !inSingle && c == '%' && line[i + 1] == '%')
            {
                return line[..i];
            }
        }
        return line;
    }

    internal static string Unquote(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }
        return value;
    }

    internal static int LeadingIndent(string line)
    {
        int n = 0;
        foreach (char c in line)
        {
            if (c == ' ') n++;
            else if (c == '\t') n += 4;
            else break;
        }
        return n;
    }
}
