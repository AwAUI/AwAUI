namespace StreamMark.Mermaid.Engine;

internal sealed class FlowchartNode
{
    public required string Id { get; init; }
    public string Label { get; set; } = string.Empty;
    public FlowchartNodeShape Shape { get; set; } = FlowchartNodeShape.Rectangle;
    public string? SubgraphId { get; set; }
}

internal enum FlowchartLine : byte
{
    Solid,
    Dotted,
    Thick,
    Invisible,
}

internal sealed record FlowchartEdge(string Source, string Target, FlowchartLink Link);

/// <param name="Id">Null for an empty cell.</param>
/// <param name="Linked">Mentioned in a link, which only creates a cell for an unknown id.</param>
/// <param name="Arrow">Directions of a block arrow.</param>
internal readonly record struct BlockCell(string? Id, int Span, bool Linked, string? Arrow);

internal readonly record struct FlowchartLink(FlowchartLine Line, string StartMarker, string EndMarker, int Length, string? Label);

/// <summary>
/// Reads flowchart statements left to right with the token rules of mermaid.js: an id runs until something that can start a
/// link, a shape or a class, so <c>A--text-->B</c>, <c>A ----> B</c> and <c>graph TD; A-->B</c> need no blanks or line breaks.
/// </summary>
internal sealed class FlowchartParser(MermaidResourceLimits limits)
{
    private const int MaxJoinedLines = 20;

    private readonly Dictionary<string, FlowchartNode> _nodeById = new(StringComparer.Ordinal);
    private readonly Stack<LayoutSubgraph> _open = new();
    private readonly HashSet<string> _openIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _edgeIds = new(StringComparer.Ordinal);
    private int _subgraphCount;

    // Per line; both keep malformed input linear
    private string _line = string.Empty;
    private int _lastDottedCloser;
    private bool _unbalanced;
    private bool _cells;

    public LayoutDirection Direction { get; private set; } = LayoutDirection.TD;
    public List<FlowchartNode> Nodes { get; } = [];
    public List<FlowchartEdge> Edges { get; } = [];
    public List<LayoutSubgraph> Subgraphs { get; } = [];
    public DiagramStyles Styles { get; } = new();
    public Dictionary<int, Dictionary<string, string>> LinkStyles { get; } = [];
    public Dictionary<string, string>? DefaultLinkStyle { get; private set; }

    public void Parse(PreprocessedDiagram doc)
    {
        var header = doc.HeaderLine.Split([' ', '\t', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (header.Length >= 2) Direction = MermaidText.ParseDirection(header[1]) ?? LayoutDirection.TD;

        for (int i = 1; i < doc.Lines.Count; i++) ParseLine(JoinContinuation(doc.Lines, ref i));

        // "A --> Group" refers to the subgraph, not to a new node, unless the subgraph itself contains a node of that name
        var groups = Subgraphs.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        Nodes.RemoveAll(n => n.SubgraphId != n.Id && groups.Contains(n.Id));
    }

    /// <summary>
    /// Reads one line of a block diagram. It shares nodes, links and styles with flowcharts, but blanks separate cells, a colon
    /// starts the number of columns, and <c>id&lt;["Label"]>(right)</c> is a block arrow. Links are added to <see cref="Edges"/>.
    /// </summary>
    public List<BlockCell> ReadBlockCells(string line)
    {
        BeginLine(line);
        _cells = true;
        List<BlockCell> cells = [];
        string? previous = null;
        FlowchartLink? link = null;
        int pos = 0;
        while (cells.Count < limits.MaxNodes)
        {
            pos = SkipBlanks(pos);
            if (pos >= line.Length) break;
            if (previous is not null && TryReadLink(ref pos, out var read))
            {
                link = read;
                continue;
            }
            int start = pos;
            if (string.Compare(line, pos, "space", 0, 5, StringComparison.OrdinalIgnoreCase) == 0 && (pos + 5 == line.Length || line[pos + 5] == ':' || char.IsWhiteSpace(line[pos + 5])))
            {
                pos += 5;
                cells.Add(new BlockCell(null, ReadSpan(ref pos), false, null));
                previous = null;
                continue;
            }
            if (ReadNode(ref pos) is not { } id)
            {
                pos = Math.Max(pos, start + 1);
                continue;
            }
            string? arrow = null;
            if (Follows(pos, "<["))
            {
                int close = line.IndexOf("]>", pos, StringComparison.Ordinal);
                string label = close < 0 ? string.Empty : MermaidText.CleanLabel(line[(pos + 2)..close].Replace("&nbsp;", " ", StringComparison.Ordinal));
                pos = close < 0 ? line.Length : close + 2;
                if (_nodeById.TryGetValue(id, out var node)) node.Label = label;
                int end = pos < line.Length && line[pos] == '(' ? line.IndexOf(')', pos) : -1;
                arrow = end < 0 ? "right" : line[(pos + 1)..end];
                if (end >= 0) pos = end + 1;
            }
            cells.Add(new BlockCell(id, ReadSpan(ref pos), link is not null || IsLinkNext(pos), arrow));
            if (link is { } connection && previous is not null && Edges.Count < limits.MaxEdges) Edges.Add(new FlowchartEdge(previous, id, connection));
            (previous, link) = (id, null);
        }
        return cells;

        int ReadSpan(ref int at)
        {
            int end = at + 1;
            if (at >= line.Length || line[at] != ':') return 1;
            while (end < line.Length && char.IsAsciiDigit(line[end])) end++;
            int span = int.TryParse(line.AsSpan(at + 1, end - at - 1), out int parsed) ? Math.Clamp(parsed, 1, 100) : 1;
            at = end;
            return span;
        }

        bool IsLinkNext(int at)
        {
            at = SkipBlanks(at);
            return at < line.Length && (IsLinkAt(at) || StartsWithMark(at));
        }
    }

    /// <summary>Quoted labels and <c>@{ … }</c> blocks may span lines.</summary>
    private static string JoinContinuation(IReadOnlyList<string> lines, ref int index)
    {
        string line = lines[index];
        if (!IsOpen(line)) return line;
        string joined = line;
        for (int next = index + 1; next < lines.Count && next - index <= MaxJoinedLines; next++)
        {
            joined += "\n" + lines[next];
            if (IsOpen(joined)) continue;
            index = next;
            return joined;
        }
        return line;

        static bool IsOpen(string text)
        {
            int quotes = 0;
            foreach (char c in text) if (c == '"') quotes++;
            if (quotes % 2 != 0) return true;
            int attributes = text.LastIndexOf("@{", StringComparison.Ordinal);
            return attributes >= 0 && text.IndexOf('}', attributes) < 0;
        }
    }

    public FlowchartNode? Node(string id) => _nodeById.GetValueOrDefault(id);

    private void BeginLine(string line)
    {
        _line = line;
        _lastDottedCloser = line.LastIndexOf(".-", StringComparison.Ordinal);
        _unbalanced = false;
    }

    private void ParseLine(string line)
    {
        BeginLine(line);
        int pos = 0;
        while (pos < line.Length)
        {
            if (char.IsWhiteSpace(line[pos]) || line[pos] == ';')
            {
                pos++;
                continue;
            }
            if (!TryParseKeyword(ref pos)) ParseChain(ref pos);
            pos = StatementEnd(pos) + 1;
        }
    }

    private int StatementEnd(int from)
    {
        bool quoted = false;
        for (int i = from; i < _line.Length; i++)
        {
            if (_line[i] == '"') quoted = !quoted;
            else if (_line[i] == ';' && !quoted && !MermaidText.IsEntityEnd(_line, i)) return i;
        }
        // An unpaired quote must not swallow the statements after it
        return quoted && _line.IndexOf(';', from) is >= 0 and var end ? end : _line.Length;
    }

    // ---------------------------------------------------------------- statements

    private bool TryParseKeyword(ref int pos)
    {
        int wordEnd = pos;
        while (wordEnd < _line.Length && char.IsAsciiLetter(_line[wordEnd])) wordEnd++;
        if (wordEnd < _line.Length && !char.IsWhiteSpace(_line[wordEnd]) && _line[wordEnd] != ';') return false;
        string word = _line[pos..wordEnd].ToLowerInvariant();
        if (word is not ("subgraph" or "end" or "direction" or "classdef" or "class" or "style" or "linkstyle" or "click" or "href")) return false;

        // "class --> B" is a node that happens to be called like a keyword
        int next = SkipBlanks(wordEnd);
        if (next < _line.Length && (IsLinkAt(next) || StartsWithMark(next))) return false;

        int end = StatementEnd(pos);
        string statement = _line[pos..end].TrimEnd();
        string rest = _line[Math.Min(wordEnd, end)..end].Trim();
        switch (word)
        {
            case "subgraph":
                OpenSubgraph(rest);
                break;
            case "end":
                if (rest.Length > 0) return false;
                if (_open.Count > 0) _openIds.Remove(_open.Pop().Id);
                break;
            case "direction":
                if (MermaidText.ParseDirection(rest) is not { } direction) return false;
                if (_open.Count == 0) Direction = direction;
                else _open.Peek().Direction = direction;
                break;
            case "linkstyle":
                ParseLinkStyle(rest);
                break;
            case "click" or "href":
                break;
            default:
                Styles.TryParse(statement);
                break;
        }
        pos = end;
        return true;
    }

    private void OpenSubgraph(string rest)
    {
        _subgraphCount++;
        string id, title;
        int bracket = rest.StartsWith('"') ? -1 : rest.IndexOf('[');
        if (rest.Length == 0)
        {
            (id, title) = ($"sg_{_subgraphCount}", string.Empty);
        }
        else if (bracket > 0 && rest.LastIndexOf(']') is var close && close > bracket)
        {
            (id, title) = (rest[..bracket].Trim(), MermaidText.CleanLabel(rest[(bracket + 1)..close]));
        }
        else
        {
            title = MermaidText.CleanLabel(rest);
            // Like mermaid.js: a one-word title doubles as the id, so edges can refer to it
            id = title.Any(char.IsWhiteSpace) || title.Length == 0 ? $"sg_{_subgraphCount}_{title}" : title;
        }
        var subgraph = new LayoutSubgraph { Id = id, Title = title, ParentId = _open.Count > 0 ? _open.Peek().Id : null };
        Subgraphs.Add(subgraph);
        _open.Push(subgraph);
        _openIds.Add(id);
    }

    private void ParseLinkStyle(string rest)
    {
        if (!DiagramStyles.SplitTarget(rest, out var target, out var css)) return;
        int interpolate = target.IndexOf("interpolate", StringComparison.OrdinalIgnoreCase);
        if (interpolate >= 0) target = target[..interpolate];
        var properties = DiagramStyles.ParseProperties(css);
        foreach (var token in target.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("default", StringComparison.OrdinalIgnoreCase)) DefaultLinkStyle = properties;
            else if (int.TryParse(token, out int index)) DiagramStyles.Merge(LinkStyles, index, new(properties, StringComparer.OrdinalIgnoreCase));
        }
    }

    // ---------------------------------------------------------------- nodes and links

    private void ParseChain(ref int pos)
    {
        var sources = ParseNodeGroup(ref pos);
        while (sources.Count > 0 && TryReadLink(ref pos, out var link))
        {
            var targets = ParseNodeGroup(ref pos);
            foreach (var source in sources)
            {
                foreach (var target in targets)
                {
                    if (Edges.Count >= limits.MaxEdges) return;
                    Edges.Add(new FlowchartEdge(source, target, link));
                }
            }
            sources = targets;
        }
    }

    private List<string> ParseNodeGroup(ref int pos)
    {
        var ids = new List<string>();
        while (true)
        {
            if (ReadNode(ref pos) is { } id) ids.Add(id);
            pos = SkipBlanks(pos);
            if (pos >= _line.Length || _line[pos] != '&') return ids;
            pos++;
        }
    }

    private string? ReadNode(ref int pos)
    {
        pos = SkipBlanks(pos);
        string id = ReadId(ref pos);
        if (id.Length == 0) return null;

        string? label = null;
        FlowchartNodeShape? shape = null;
        int next = SkipBlanks(pos);
        // "A >" only opens a shape when written without a blank; "A [text]" is tolerated
        if (next < _line.Length && (_line[next] is '[' or '(' or '{' || (_line[next] == '>' && next == pos)))
        {
            pos = next;
            (label, shape) = ReadShape(ref pos);
        }
        while (pos < _line.Length)
        {
            if (Follows(pos, ":::"))
            {
                int start = pos += 3;
                while (pos < _line.Length && (char.IsLetterOrDigit(_line[pos]) || _line[pos] is '_' or ',' || (_line[pos] == '-' && !IsLinkAt(pos)))) pos++;
                foreach (var name in _line[start..pos].Split(',', StringSplitOptions.RemoveEmptyEntries)) Styles.Assign(id, name);
            }
            else if (Follows(pos, "@{"))
            {
                var attributes = ReadAttributes(ref pos);
                if (_edgeIds.Contains(id)) return null;
                if (attributes.TryGetValue("label", out var text)) label = MermaidText.CleanLabel(text);
                if (attributes.TryGetValue("shape", out var name)) shape = ShapeByName(name);
            }
            else
            {
                break;
            }
        }
        EnsureNode(id, label, shape);
        return id;
    }

    private string ReadId(ref int pos)
    {
        int start = pos;
        if (pos < _line.Length && _line[pos] == '"' && _line.IndexOf('"', pos + 1) is > 0 and var quote)
        {
            pos = quote + 1;
            return _line[(start + 1)..quote].Trim();
        }
        int end = pos;
        while (pos < _line.Length)
        {
            char c = _line[pos];
            if (c is '[' or '(' or '{' or '>' or ';' or '|' || IsLinkAt(pos) || Follows(pos, ":::") || Follows(pos, "@{")) break;
            if (_cells && (char.IsWhiteSpace(c) || c == ':' || Follows(pos, "<["))) break;
            if (char.IsWhiteSpace(c))
            {
                // Tolerate ids with blanks, but let "A & B", "A x--x B" and "A e1@--> B" end the id here
                pos = SkipBlanks(pos);
                if (pos < _line.Length && (_line[pos] == '&' || StartsWithMark(pos) || SkipEdgeId(pos) > pos)) break;
                continue;
            }
            if (c == '&' && pos == start) break;
            end = ++pos;
        }
        // Ids repeat with every edge; reuse the string of a known node
        var text = _line.AsSpan(start..end);
        return _nodeById.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out var known) ? known.Id : text.ToString();
    }

    private void EnsureNode(string id, string? label, FlowchartNodeShape? shape)
    {
        string? group = _open.Count > 0 ? _open.Peek().Id : null;
        if (!_nodeById.TryGetValue(id, out var node))
        {
            if (Nodes.Count >= limits.MaxNodes) return;
            node = new FlowchartNode { Id = id, Label = id, SubgraphId = group };
            _nodeById[id] = node;
            Nodes.Add(node);
        }
        else if (group is not null && (node.SubgraphId is null || (node.SubgraphId != group && _openIds.Contains(node.SubgraphId))))
        {
            // The innermost subgraph mentioning a node owns it, as nested subgraphs close first
            node.SubgraphId = group;
        }
        if (!string.IsNullOrEmpty(label)) node.Label = label;
        if (shape.HasValue) node.Shape = shape.Value;
    }

    // ---------------------------------------------------------------- links

    /// <summary>A link without its optional start marker: <c>--</c>, <c>==</c>, <c>-.</c>, <c>~~~</c>, or the lenient <c>-></c> / <c>=></c>.</summary>
    private bool IsLinkAt(int pos)
    {
        if (pos + 1 >= _line.Length) return false;
        char next = _line[pos + 1];
        return _line[pos] switch
        {
            '-' => next is '-' or '.' or '>',
            '=' => next is '=' or '>',
            '~' => next == '~' && pos + 2 < _line.Length && _line[pos + 2] == '~',
            '<' => next is '-' or '=',
            _ => false,
        };
    }

    /// <summary>A link with a leading <c>x</c>, <c>o</c> or <c>&lt;</c>. Letters only count where an id cannot contain them.</summary>
    private bool StartsWithMark(int pos) =>
        _line[pos] is 'x' or 'o' or '<' && pos + 2 < _line.Length
        && ((_line[pos + 1] == '-' && _line[pos + 2] is '-' or '.') || (_line[pos + 1] == '=' && _line[pos + 2] == '='));

    /// <summary>Position after an edge id such as <c>e1@</c>, or <paramref name="pos"/> when there is none.</summary>
    private int SkipEdgeId(int pos)
    {
        int end = pos;
        while (end < _line.Length && (char.IsLetterOrDigit(_line[end]) || _line[end] == '_')) end++;
        return end > pos && end + 1 < _line.Length && _line[end] == '@' && (IsLinkAt(end + 1) || StartsWithMark(end + 1)) ? end + 1 : pos;
    }

    private bool TryReadLink(ref int pos, out FlowchartLink link)
    {
        link = default;
        int p = SkipBlanks(pos);
        int afterId = SkipEdgeId(p);
        if (afterId > p) _edgeIds.Add(_line[p..(afterId - 1)]);
        p = afterId;
        if (p >= _line.Length || (!IsLinkAt(p) && !StartsWithMark(p))) return false;

        string startMarker = "none";
        if (_line[p] is 'x' or 'o' or '<') startMarker = Marker(_line[p++]);
        char stroke = _line[p];
        string endMarker = "none";
        string? label = null;
        int length = 1;
        FlowchartLine kind;

        if (stroke == '~')
        {
            kind = FlowchartLine.Invisible;
            int count = CountRun(p, '~');
            p += count;
            length = count - 2;
        }
        else if (stroke == '-' && _line[p + 1] == '.')
        {
            kind = FlowchartLine.Dotted;
            p++;
            int dots = CountRun(p, '.');
            p += dots;
            if (p < _line.Length && _line[p] == '-')
            {
                length = dots;
                p++;
                endMarker = ReadEndMarker(ref p);
            }
            else if (p < _lastDottedCloser)
            {
                int close = FindAfterQuote(p, ".-");
                label = _line[p..close].TrimEnd('.');
                p = close + 2;
                endMarker = ReadEndMarker(ref p);
            }
        }
        else
        {
            kind = stroke == '=' ? FlowchartLine.Thick : FlowchartLine.Solid;
            int count = CountRun(p, stroke);
            p += count;
            endMarker = ReadEndMarker(ref p);
            if (endMarker != "none")
            {
                length = count - 1;
            }
            else if (count >= 3)
            {
                length = count - 2;
            }
            else
            {
                int close = FindAfterQuote(p, stroke == '=' ? "==" : "--");
                if (close >= 0 && close < StatementEnd(p))
                {
                    label = _line[p..close];
                    if (label.Length >= 2 && label[^1] is 'x' or 'o' or '<' && char.IsWhiteSpace(label[^2])) label = label[..^2];
                    count = CountRun(close, stroke);
                    p = close + count;
                    endMarker = ReadEndMarker(ref p);
                    length = endMarker != "none" ? count - 1 : count - 2;
                }
            }
        }

        // Optional |label| after the link
        int bar = SkipBlanks(p);
        if (bar < _line.Length && _line[bar] == '|')
        {
            int close = FindAfterQuote(bar + 1, "|");
            if (close > bar)
            {
                label = _line[(bar + 1)..close];
                p = close + 1;
            }
        }
        pos = p;
        label = string.IsNullOrWhiteSpace(label) ? null : MermaidText.CleanLabel(label);
        link = new FlowchartLink(kind, startMarker, endMarker, Math.Clamp(length, 1, 10), label);
        return true;
    }

    private string ReadEndMarker(ref int pos)
    {
        if (pos >= _line.Length || _line[pos] is not ('>' or 'x' or 'o')) return "none";
        return Marker(_line[pos++]);
    }

    private static string Marker(char c) => c switch
    {
        'x' => "cross",
        'o' => "circle",
        _ => "arrow",
    };

    private int CountRun(int pos, char c)
    {
        int end = pos;
        while (end < _line.Length && _line[end] == c) end++;
        return end - pos;
    }

    /// <summary>First <paramref name="token"/> from <paramref name="pos"/> on, not counting a quoted label right at the start.</summary>
    private int FindAfterQuote(int pos, string token)
    {
        int start = SkipBlanks(pos);
        if (start < _line.Length && _line[start] == '"' && _line.IndexOf('"', start + 1) is > 0 and var quote)
        {
            int close = _line.IndexOf(token, quote + 1, StringComparison.Ordinal);
            if (close >= 0) return close;
        }
        return _line.IndexOf(token, pos, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- shapes

    private (string Label, FlowchartNodeShape Shape) ReadShape(ref int pos)
    {
        int start = pos;
        char open = _line[pos];
        char close = open switch { '(' => ')', '{' => '}', _ => ']' };
        int end = FindShapeEnd(start, open == '>' ? '[' : open, close);
        string body = _line[start..end];
        pos = end;

        foreach (var (prefix, suffix, shape) in Delimiters)
        {
            if (body.Length >= prefix.Length + suffix.Length && body.StartsWith(prefix, StringComparison.Ordinal) && body.EndsWith(suffix, StringComparison.Ordinal))
                return (MermaidText.CleanLabel(body[prefix.Length..^suffix.Length]), shape);
        }
        return (MermaidText.CleanLabel(body[1..]), FlowchartNodeShape.Rectangle);
    }

    private int FindShapeEnd(int start, char open, char close)
    {
        int text = start + 1;
        while (text < _line.Length && (_line[text] is '[' or '(' or '{' || char.IsWhiteSpace(_line[text]))) text++;
        int quoteStart = text < _line.Length && _line[text] == '"' ? text : -1;
        int quoteEnd = quoteStart >= 0 ? _line.IndexOf('"', quoteStart + 1) : -1;

        // Text may contain balanced brackets of the same kind. When the brackets do not balance, the first closer ends the shape
        if (!_unbalanced)
        {
            int depth = 1;
            for (int i = start + 1; i < _line.Length; i++)
            {
                if (i == quoteStart && quoteEnd > 0) i = quoteEnd;
                else if (_line[i] == open) depth++;
                else if (_line[i] == close && --depth == 0) return i + 1;
            }
            _unbalanced = true;
        }
        int first = _line.IndexOf(close, quoteEnd > 0 ? quoteEnd : start + 1);
        return first >= 0 ? first + 1 : _line.Length;
    }

    private static readonly (string Prefix, string Suffix, FlowchartNodeShape Shape)[] Delimiters =
    [
        ("(((", ")))", FlowchartNodeShape.DoubleCircle),
        ("((", "))", FlowchartNodeShape.Circle),
        ("([", "])", FlowchartNodeShape.Stadium),
        ("(-", "-)", FlowchartNodeShape.Stadium),
        ("[(", ")]", FlowchartNodeShape.Cylinder),
        ("[[", "]]", FlowchartNodeShape.Subroutine),
        ("{{", "}}", FlowchartNodeShape.Hexagon),
        ("[/", "/]", FlowchartNodeShape.Parallelogram),
        ("[\\", "\\]", FlowchartNodeShape.ParallelogramAlt),
        ("[/", "\\]", FlowchartNodeShape.Trapezoid),
        ("[\\", "/]", FlowchartNodeShape.TrapezoidAlt),
        ("[", "]", FlowchartNodeShape.Rectangle),
        ("(", ")", FlowchartNodeShape.Rounded),
        ("{", "}", FlowchartNodeShape.Diamond),
        (">", "]", FlowchartNodeShape.Asymmetric),
    ];

    /// <summary>Reads <c>@{ shape: cyl, label: "Text" }</c>.</summary>
    private Dictionary<string, string> ReadAttributes(ref int pos)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int start = pos + 2, i = start;
        bool quoted = false;
        for (; i < _line.Length; i++)
        {
            char c = _line[i];
            if (c == '"') quoted = !quoted;
            if (quoted || c is not (',' or '\n' or '}')) continue;
            Add(_line[start..i]);
            start = i + 1;
            if (c == '}') break;
        }
        if (i >= _line.Length && start < _line.Length) Add(_line[start..]);
        pos = Math.Min(i + 1, _line.Length);
        return attributes;

        void Add(string pair)
        {
            int colon = pair.IndexOf(':');
            if (colon > 0) attributes[pair[..colon].Trim()] = pair[(colon + 1)..].Trim();
        }
    }

    private static FlowchartNodeShape ShapeByName(string name) => MermaidPreprocessor.Unquote(name).ToLowerInvariant() switch
    {
        "rounded" or "event" => FlowchartNodeShape.Rounded,
        "stadium" or "pill" or "terminal" => FlowchartNodeShape.Stadium,
        "fr-rect" or "framed-rectangle" or "subprocess" or "subproc" or "subroutine" => FlowchartNodeShape.Subroutine,
        "cyl" or "cylinder" or "database" or "db" or "h-cyl" or "das" or "horizontal-cylinder" or "lin-cyl" or "disk" or "lined-cylinder" => FlowchartNodeShape.Cylinder,
        "circle" or "circ" or "sm-circ" or "small-circle" or "start" or "f-circ" or "filled-circle" or "junction" => FlowchartNodeShape.Circle,
        "dbl-circ" or "double-circle" or "fr-circ" or "framed-circle" or "stop" => FlowchartNodeShape.DoubleCircle,
        "odd" => FlowchartNodeShape.Asymmetric,
        "diam" or "diamond" or "decision" or "question" => FlowchartNodeShape.Diamond,
        "hex" or "hexagon" or "prepare" => FlowchartNodeShape.Hexagon,
        "lean-r" or "lean-right" or "in-out" => FlowchartNodeShape.Parallelogram,
        "lean-l" or "lean-left" or "out-in" => FlowchartNodeShape.ParallelogramAlt,
        "trap-b" or "trapezoid" or "trapezoid-bottom" or "priority" => FlowchartNodeShape.Trapezoid,
        "trap-t" or "inv-trapezoid" or "trapezoid-top" or "manual" => FlowchartNodeShape.TrapezoidAlt,
        "doc" or "document" or "docs" or "documents" or "lin-doc" or "tag-doc" or "notch-rect" or "card" or "comment" => FlowchartNodeShape.Note,
        _ => FlowchartNodeShape.Rectangle,
    };

    private int SkipBlanks(int pos)
    {
        while (pos < _line.Length && char.IsWhiteSpace(_line[pos])) pos++;
        return pos;
    }

    private bool Follows(int pos, string token) => string.CompareOrdinal(_line, pos, token, 0, token.Length) == 0;
}
