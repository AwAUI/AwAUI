namespace StreamMark.Mermaid.Engine;

/// <summary>Sequence diagrams. Columns are as wide as the texts between them need, so nothing is clipped or drawn over a neighbor.</summary>
internal static class SequenceDiagram
{
    private const double ActivationHalf = 5;
    private const double LoopWidth = 42;

    private sealed class Participant
    {
        public required string Id { get; init; }
        public required string Label { get; set; }
        public bool IsActor { get; set; }
        public int Index { get; init; }
        public ParticipantGroup? Group { get; set; }
        public double X { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        /// <summary>Start positions of the bars open at the current event.</summary>
        public List<double> Active { get; } = [];
    }

    private sealed class ParticipantGroup
    {
        public required string Title { get; init; }
        public string? Color { get; init; }
    }

    private enum EventKind : byte
    {
        Message,
        Note,
        BlockStart,
        BlockElse,
        BlockEnd,
        Activate,
        Deactivate,
    }

    private enum NoteSide : byte
    {
        Right,
        Left,
        Over,
    }

    private sealed class SequenceEvent
    {
        public required EventKind Kind { get; init; }
        public Participant? From { get; init; }
        public Participant? To { get; init; }
        public string Text { get; init; } = string.Empty;
        public string Arrow { get; init; } = "->>";
        public NoteSide Side { get; init; }
        public string BlockKind { get; init; } = string.Empty;
        public (double Width, double Height) Size { get; set; }
    }

    private sealed class Block
    {
        public required string Kind { get; init; }
        public required string Label { get; init; }
        public double Top { get; init; }
        public double Bottom { get; set; }
        public double Left { get; set; } = double.MaxValue;
        public double Right { get; set; } = double.MinValue;
        public List<(double Y, string Label)> Dividers { get; } = [];

        public void Include(double left, double right)
        {
            Left = Math.Min(Left, left);
            Right = Math.Max(Right, right);
        }
    }

    private readonly record struct PlacedMessage(SequenceEvent Event, double Y, double FromX, double ToX);

    private readonly record struct PlacedNote(SequenceEvent Event, double X, double Y, double Width, double Height);

    private readonly record struct Activation(double X, double Top, double Bottom);

    private sealed class Model
    {
        public string? Title;
        public readonly List<Participant> Participants = [];
        public readonly List<SequenceEvent> Events = [];
    }

    public static string Render(PreprocessedDiagram doc, SvgBuilder svg)
    {
        var model = Parse(doc, svg.Options.Limits);
        if (model.Participants.Count == 0) return svg.Build(200, 80, doc.AccTitle ?? model.Title, doc.AccDescr);

        double fontSize = svg.FontSize - 1;
        AssignColumns(model, svg, fontSize);
        return Draw(model, doc, svg, fontSize);
    }

    // ---------------------------------------------------------------- parsing

    private static Model Parse(PreprocessedDiagram doc, MermaidResourceLimits limits)
    {
        var model = new Model { Title = doc.Title };
        var byId = new Dictionary<string, Participant>(StringComparer.Ordinal);
        var open = new Stack<bool>(); // true for "box", false for blocks: both close with "end"
        ParticipantGroup? group = null;
        int number = 0, step = 1;
        bool numbered = false;

        for (int i = 1; i < doc.Lines.Count; i++)
        {
            string line = doc.Lines[i].TrimEnd(';').TrimEnd();
            if (line.Length == 0) continue;

            // A participant may be called "option" or "end": a keyword is a whole word that is not followed by an arrow
            int wordEnd = 0;
            while (wordEnd < line.Length && char.IsAsciiLetter(line[wordEnd])) wordEnd++;
            string word = line[..wordEnd].ToLowerInvariant();
            string rest = line[wordEnd..].Trim();
            bool isWord = wordEnd == line.Length || char.IsWhiteSpace(line[wordEnd]) || (word == "title" && line[wordEnd] == ':');
            bool isKeyword = isWord && Keywords.Contains(word) && !Arrows.Any(a => rest.StartsWith(a, StringComparison.Ordinal));
            if (!isKeyword && TryParseMessage(line, out var message))
            {
                if (Ensure(message.From) is not { } from || Ensure(message.To) is not { } to) continue;
                string text = numbered ? $"{number}. {message.Text}" : message.Text;
                if (numbered) number += step;
                Add(new SequenceEvent { Kind = EventKind.Message, From = from, To = to, Arrow = message.Arrow, Text = text });
                if (message.Activation == '+') Add(new SequenceEvent { Kind = EventKind.Activate, From = to });
                else if (message.Activation == '-') Add(new SequenceEvent { Kind = EventKind.Deactivate, From = from });
                continue;
            }

            switch (isKeyword ? word : string.Empty)
            {
                case "title":
                    model.Title = rest.TrimStart(':').Trim();
                    break;
                case "autonumber":
                    var numbers = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    numbered = !rest.Equals("off", StringComparison.OrdinalIgnoreCase);
                    if (number == 0 || numbers.Length > 0) number = numbers.Length > 0 && int.TryParse(numbers[0], out int first) ? Math.Clamp(first, 0, 1_000_000) : Math.Max(1, number);
                    if (numbers.Length > 1 && int.TryParse(numbers[1], out int increment)) step = Math.Clamp(increment, 1, 10_000);
                    break;
                case "create" when MermaidText.TryKeyword(rest, "participant", out var created) || MermaidText.TryKeyword(rest, "actor", out created):
                    Declare(created, rest.StartsWith("actor", StringComparison.OrdinalIgnoreCase));
                    break;
                case "participant" or "actor" when rest.Length > 0:
                    Declare(rest, word == "actor");
                    break;
                case "activate" or "deactivate":
                    if (Ensure(rest) is { } target) Add(new SequenceEvent { Kind = word == "activate" ? EventKind.Activate : EventKind.Deactivate, From = target });
                    break;
                case "box":
                    open.Push(true);
                    group = ParseGroup(rest);
                    break;
                case "loop" or "alt" or "opt" or "par" or "critical" or "break" or "rect":
                    open.Push(false);
                    Add(new SequenceEvent { Kind = EventKind.BlockStart, BlockKind = word, Text = SingleLine(rest) });
                    break;
                case "else" or "and" or "option":
                    Add(new SequenceEvent { Kind = EventKind.BlockElse, Text = SingleLine(rest) });
                    break;
                case "end":
                    if (open.Count == 0) break;
                    if (open.Pop()) group = null;
                    else Add(new SequenceEvent { Kind = EventKind.BlockEnd });
                    break;
                case "note":
                    ParseNote(rest);
                    break;
            }
        }
        return model;

        void Add(SequenceEvent e) => model.Events.Add(e);

        Participant? Ensure(string id)
        {
            if (byId.TryGetValue(id, out var p)) return p;
            if (id.Length == 0 || model.Participants.Count >= limits.MaxNodes) return null;
            p = new Participant { Id = id, Label = MermaidPreprocessor.Unquote(id), Index = model.Participants.Count, Group = group };
            byId[id] = p;
            model.Participants.Add(p);
            return p;
        }

        void Declare(string rest, bool isActor)
        {
            // participant API@{ "type": "database" } as Public API
            int attributes = rest.IndexOf("@{", StringComparison.Ordinal);
            if (attributes > 0)
            {
                int close = rest.IndexOf('}', attributes);
                rest = (rest[..attributes] + (close > 0 ? rest[(close + 1)..] : string.Empty)).Trim();
            }
            int alias = rest.IndexOf(" as ", StringComparison.OrdinalIgnoreCase);
            if (Ensure((alias > 0 ? rest[..alias] : rest).Trim()) is not { } p) return;
            if (alias > 0) p.Label = MermaidText.CleanLabel(rest[(alias + 4)..]);
            p.IsActor = isActor;
            p.Group ??= group;
        }

        void ParseNote(string rest)
        {
            int colon = rest.IndexOf(':');
            if (colon < 0) return;
            string target = rest[..colon].Trim();
            NoteSide side;
            if (MermaidText.TryKeyword(target, "left of", out var names)) side = NoteSide.Left;
            else if (MermaidText.TryKeyword(target, "right of", out names)) side = NoteSide.Right;
            else if (MermaidText.TryKeyword(target, "over", out names)) side = NoteSide.Over;
            else return;
            var ids = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (ids.Length == 0 || Ensure(ids[0]) is not { } first) return;
            Add(new SequenceEvent
            {
                Kind = EventKind.Note,
                Side = side,
                From = first,
                To = side == NoteSide.Over && ids.Length > 1 ? Ensure(ids[^1]) : null,
                Text = StripWrap(rest[(colon + 1)..].Trim()),
            });
        }
    }

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "title", "autonumber", "create", "destroy", "participant", "actor", "activate", "deactivate", "box", "loop", "alt", "opt", "par",
        "critical", "break", "rect", "else", "and", "option", "end", "note", "link", "links", "properties", "details",
    };

    private static string SingleLine(string text) => string.Join(' ', SvgBuilder.SplitLabelLines(text));

    private static string StripWrap(string text)
    {
        if (text.StartsWith("wrap:", StringComparison.OrdinalIgnoreCase)) return text[5..].Trim();
        return text.StartsWith("nowrap:", StringComparison.OrdinalIgnoreCase) ? text[7..].Trim() : text;
    }

    private static ParticipantGroup ParseGroup(string rest)
    {
        int end = rest.IndexOf('(') is > 0 and var paren && paren <= 4 && rest.IndexOf(')') is > 0 and var close ? close + 1 : rest.IndexOf(' ');
        string first = end > 0 ? rest[..end] : rest;
        string? color = SvgBuilder.SafeColor(first, string.Empty);
        if (color.Length == 0) return new ParticipantGroup { Title = SingleLine(rest) };
        return new ParticipantGroup { Title = SingleLine(rest[first.Length..].Trim()), Color = color == "none" ? null : color };
    }

    private readonly record struct Message(string From, string Arrow, string To, char Activation, string Text);

    // Longest first, so that a match is never the tail of a longer arrow
    private static readonly string[] Arrows = ["<<-->>", "<<->>", "-->>", "->>", "-->", "->", "--)", "-)"];
    private static readonly string[] CrossArrows = ["--x", "-x"];

    private static bool TryParseMessage(string line, out Message message)
    {
        message = default;
        int colon = line.IndexOf(':');
        string head = colon >= 0 ? line[..colon] : line;
        // Crosses last: "proxy-x1->>B" contains one by accident
        if (!Find(head, Arrows, out int at, out var arrow) && !Find(head, CrossArrows, out at, out arrow)) return false;

        string from = head[..at].Trim();
        string to = head[(at + arrow.Length)..].Trim();
        char activation = to.Length > 0 && to[0] is '+' or '-' ? to[0] : '\0';
        if (activation != '\0') to = to[1..].Trim();
        if (from.Length == 0 || to.Length == 0) return false;
        message = new Message(from, arrow, to, activation, colon >= 0 ? StripWrap(line[(colon + 1)..].Trim()) : string.Empty);
        return true;

        static bool Find(string head, string[] arrows, out int at, out string arrow)
        {
            (at, arrow) = (-1, string.Empty);
            foreach (var candidate in arrows)
            {
                int index = head.IndexOf(candidate, 1 <= head.Length ? 1 : 0, StringComparison.Ordinal);
                if (index > 0 && (at < 0 || index < at)) (at, arrow) = (index, candidate);
            }
            return at > 0;
        }
    }

    // ---------------------------------------------------------------- columns

    private static (double Width, double Height) MeasureNote(string text, double fontSize)
    {
        var (w, h) = SvgBuilder.MeasureMultiline(text, fontSize);
        return (Math.Max(90, w + 22), Math.Max(30, h + 14));
    }

    private static void AssignColumns(Model model, SvgBuilder svg, double fontSize)
    {
        var participants = model.Participants;
        foreach (var p in participants)
        {
            var (w, h) = SvgBuilder.MeasureMultiline(p.Label, svg.FontSize);
            p.Width = Math.Max(96, w + 28);
            p.Height = p.IsActor ? 42 + h : Math.Max(40, h + 20);
        }

        // Widest requirement per pair of columns
        var required = new Dictionary<(int From, int To), double>();
        for (int i = 0; i + 1 < participants.Count; i++)
        {
            var (a, b) = (participants[i], participants[i + 1]);
            double gap = a.Group != b.Group ? 72 : 44;
            Require(i, i + 1, Math.Max(150, (a.Width + b.Width) * 0.5 + gap));
        }
        foreach (var e in model.Events)
        {
            if (e.Kind == EventKind.Message)
            {
                e.Size = e.Text.Length == 0 ? (0, 0) : SvgBuilder.MeasureMultiline(e.Text, fontSize, 1.25);
                int from = e.From!.Index, to = e.To!.Index;
                if (from == to) Require(from, from + 1, LoopWidth + 24 + e.Size.Width);
                else Require(Math.Min(from, to), Math.Max(from, to), e.Size.Width + 32);
            }
            else if (e.Kind == EventKind.Note)
            {
                e.Size = MeasureNote(e.Text, fontSize);
                int at = e.From!.Index;
                if (e.Side == NoteSide.Right) Require(at, at + 1, e.Size.Width + 28);
                else if (e.Side == NoteSide.Left) Require(at - 1, at, e.Size.Width + 28);
                else if (e.To is null || e.To == e.From)
                {
                    Require(at - 1, at, e.Size.Width * 0.5 + 14);
                    Require(at, at + 1, e.Size.Width * 0.5 + 14);
                }
                else
                {
                    Require(Math.Min(at, e.To.Index), Math.Max(at, e.To.Index), e.Size.Width - 40);
                }
            }
        }

        // Short spans first; what a longer span still lacks is spread evenly over its gaps
        var gaps = new double[participants.Count];
        foreach (var ((from, to), width) in required.OrderBy(r => r.Key.To - r.Key.From))
        {
            double have = 0;
            for (int i = from; i < to; i++) have += gaps[i];
            if (have >= width) continue;
            for (int i = from; i < to; i++) gaps[i] += (width - have) / (to - from);
        }
        double x = 0;
        for (int i = 0; i < participants.Count; i++)
        {
            participants[i].X = x;
            x += gaps[i];
        }

        void Require(int from, int to, double width)
        {
            if (from < 0 || to >= participants.Count) return;
            if (!required.TryGetValue((from, to), out double known) || known < width) required[(from, to)] = width;
        }
    }

    // ---------------------------------------------------------------- drawing

    private static string Draw(Model model, PreprocessedDiagram doc, SvgBuilder svg, double fontSize)
    {
        var participants = model.Participants;
        double pad = svg.Options.Padding;
        bool hasGroups = participants.Any(p => p.Group is not null);
        bool hasGroupTitles = participants.Any(p => !string.IsNullOrEmpty(p.Group?.Title));
        double groupTop = pad + (string.IsNullOrWhiteSpace(model.Title) ? 0 : 28);
        double top = groupTop + (hasGroupTitles ? 28 : hasGroups ? 10 : 0);
        double headerHeight = participants.Max(p => p.Height);
        double left = participants.Min(p => p.X - p.Width * 0.5) - (hasGroups ? 10 : 0);
        double right = participants.Max(p => p.X + p.Width * 0.5) + (hasGroups ? 10 : 0);

        var messages = new List<PlacedMessage>();
        var notes = new List<PlacedNote>();
        var activations = new List<Activation>();
        var blocks = new List<Block>();
        var open = new Stack<Block>();
        double y = top + headerHeight + 18;
        double lastMessageY = y;

        foreach (var e in model.Events)
        {
            switch (e.Kind)
            {
                case EventKind.Message:
                    PlaceMessage(e);
                    break;
                case EventKind.Note:
                    PlaceNote(e);
                    break;
                case EventKind.BlockStart:
                    var block = new Block { Kind = e.BlockKind, Label = e.Text, Top = y };
                    blocks.Add(block);
                    open.Push(block);
                    y += e.BlockKind == "rect" ? 10 : 28;
                    break;
                case EventKind.BlockElse:
                    if (open.Count == 0) break;
                    open.Peek().Dividers.Add((y, e.Text));
                    y += e.Text.Length > 0 ? 24 : 10;
                    break;
                case EventKind.BlockEnd:
                    CloseBlock();
                    break;
                case EventKind.Activate:
                    e.From!.Active.Add(lastMessageY);
                    break;
                case EventKind.Deactivate:
                    CloseActivation(e.From!, lastMessageY);
                    break;
            }
        }
        while (open.Count > 0) CloseBlock();
        foreach (var p in participants)
        {
            while (p.Active.Count > 0) CloseActivation(p, y);
        }

        double bottom = y + 6;
        double titleWidth = string.IsNullOrWhiteSpace(model.Title) ? 0 : SvgBuilder.MeasureText(model.Title, svg.FontSize + 3);
        double width = Math.Max(Math.Max(right - left, titleWidth) + pad * 2, 200);
        double shift = (width - (right - left)) * 0.5 - left;
        double height = bottom + headerHeight + (hasGroups ? 10 : 0) + pad;

        svg.Title(width, pad + 6, model.Title);
        DrawGroups();
        DrawBlocks();
        foreach (var p in participants)
        {
            svg.Line(p.X + shift, top + headerHeight, p.X + shift, bottom, svg.Palette.LineHex, 1.2, "5,4");
            DrawHeader(p, top + headerHeight - p.Height);
            DrawHeader(p, bottom);
        }
        foreach (var a in activations)
        {
            svg.Rect(a.X - ActivationHalf + shift, a.Top, ActivationHalf * 2, Math.Max(8, a.Bottom - a.Top), svg.Palette.NodeFillHex, svg.Palette.NodeBorderHex, 1.2, 2);
        }
        DrawBlockTitles();
        foreach (var n in notes)
        {
            svg.DrawNodeShape(FlowchartNodeShape.Note, n.X + shift, n.Y, n.Width, n.Height, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2);
            svg.MultilineText(n.X + n.Width * 0.5 + shift, n.Y + n.Height * 0.5, n.Event.Text, fontSize, svg.Palette.TextHex);
        }
        foreach (var m in messages) DrawMessage(m);
        return svg.Build(width, height, doc.AccTitle ?? model.Title, doc.AccDescr);

        void Include(double from, double to)
        {
            left = Math.Min(left, from);
            right = Math.Max(right, to);
            if (open.Count > 0) open.Peek().Include(from - 10, to + 10);
        }

        void PlaceMessage(SequenceEvent e)
        {
            var (from, to) = (e.From!, e.To!);
            if (from == to)
            {
                double start = from.X + BarEdge(from);
                double textHeight = Math.Max(24, e.Size.Height);
                double lineY = y + 6 + (textHeight - 24) * 0.5;
                messages.Add(new PlacedMessage(e, lineY, start, start));
                Include(from.X - 10, start + LoopWidth + (e.Size.Width > 0 ? e.Size.Width + 10 : 0));
                lastMessageY = lineY + 24;
                y += textHeight + 22;
                return;
            }
            double at = y + (e.Size.Height > 0 ? e.Size.Height + 6 : 12);
            double direction = to.X > from.X ? 1 : -1;
            messages.Add(new PlacedMessage(e, at, from.X + direction * BarEdge(from), to.X - direction * BarEdge(to)));
            double middle = (from.X + to.X) * 0.5;
            Include(Math.Min(Math.Min(from.X, to.X), middle - e.Size.Width * 0.5), Math.Max(Math.Max(from.X, to.X), middle + e.Size.Width * 0.5));
            lastMessageY = at;
            y = at + 18;
        }

        static double BarEdge(Participant p) => p.Active.Count == 0 ? 0 : ActivationHalf + (p.Active.Count - 1) * 3;

        void PlaceNote(SequenceEvent e)
        {
            var (w, h) = e.Size;
            double from = e.From!.X;
            double x = from + 14;
            if (e.Side == NoteSide.Left)
            {
                x = from - 14 - w;
            }
            else if (e.Side == NoteSide.Over)
            {
                double other = e.To?.X ?? from;
                w = other == from ? w : Math.Max(w, Math.Abs(other - from) + 40);
                x = (from + other - w) * 0.5;
            }
            notes.Add(new PlacedNote(e, x, y, w, h));
            Include(x, x + w);
            y += h + 14;
            lastMessageY = y - 8;
        }

        void CloseBlock()
        {
            if (open.Count == 0) return;
            var block = open.Pop();
            if (block.Left > block.Right) block.Include(participants[0].X - 10, participants[^1].X + 10);
            if (block.Kind != "rect")
            {
                double tag = TagWidth(block.Kind);
                block.Right = Math.Max(block.Right, block.Left + tag + (block.Label.Length > 0 ? SvgBuilder.MeasureText(block.Label, 12) + 32 : 0));
                foreach (var (_, label) in block.Dividers) block.Right = Math.Max(block.Right, block.Left + SvgBuilder.MeasureText(label, 11.5) + 32);
            }
            block.Bottom = y;
            y += 12;
            Include(block.Left, block.Right);
        }

        void CloseActivation(Participant p, double end)
        {
            if (p.Active.Count == 0) return;
            double start = p.Active[^1];
            p.Active.RemoveAt(p.Active.Count - 1);
            activations.Add(new Activation(p.X + p.Active.Count * 3, start, end));
        }

        static double TagWidth(string kind) => Math.Max(46, SvgBuilder.MeasureText(kind, 11) + 16);

        void DrawGroups()
        {
            for (int i = 0; i < participants.Count;)
            {
                int j = i + 1;
                while (j < participants.Count && participants[j].Group == participants[i].Group) j++;
                if (participants[i].Group is { } group)
                {
                    double x = participants[i].X - participants[i].Width * 0.5 - 10 + shift;
                    double w = participants[j - 1].X + participants[j - 1].Width * 0.5 + 10 + shift - x;
                    svg.Rect(x, groupTop, w, bottom + headerHeight + 10 - groupTop, group.Color ?? svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2, 6, null, 0.45);
                    svg.Text(x + w * 0.5, groupTop + 14, group.Title, 12.5, svg.Palette.TextHex, "middle", "600");
                }
                i = j;
            }
        }

        // Blocks are listed in source order, so outer frames are painted before the ones they contain
        void DrawBlocks()
        {
            foreach (var b in blocks)
            {
                double x = b.Left + shift, w = b.Right - b.Left;
                if (b.Kind == "rect")
                {
                    svg.Rect(x, b.Top, w, b.Bottom - b.Top, SvgBuilder.SafeColor(b.Label, svg.Palette.ClusterFillHex), null, 0, 4, null, 0.55);
                    continue;
                }
                svg.Rect(x, b.Top, w, b.Bottom - b.Top, svg.Palette.ClusterFillHex, svg.Palette.ClusterBorderHex, 1.2, 4, null, 0.45);
                foreach (var (dividerY, _) in b.Dividers) svg.Line(x, dividerY, x + w, dividerY, svg.Palette.ClusterBorderHex, 1.1, "5,4");
            }
        }

        // Above the lifelines, on a backing of their own
        void DrawBlockTitles()
        {
            foreach (var b in blocks)
            {
                if (b.Kind == "rect") continue;
                double x = b.Left + shift, tag = TagWidth(b.Kind);
                svg.Rect(x, b.Top, tag, 20, svg.Palette.ClusterBorderHex, null, 0, 3);
                svg.Text(x + tag * 0.5, b.Top + 10, b.Kind, 11, svg.Palette.BackgroundHex, "middle", "700");
                Condition(x + tag + 8, b.Top + 11, b.Label, 12, svg.Palette.TextHex, "600");
                foreach (var (dividerY, label) in b.Dividers) Condition(x + 10, dividerY + 12, label, 11.5, svg.Palette.MutedHex, "500");
            }
        }

        void Condition(double x, double middle, string label, double size, string color, string weight)
        {
            if (label.Length == 0) return;
            string text = $"[{label}]";
            svg.Rect(x - 3, middle - 8, SvgBuilder.MeasureText(text, size) + 6, 16, svg.Palette.ClusterFillHex, null, 0, 3, null, 0.85);
            svg.Text(x, middle, text, size, color, "start", weight);
        }

        void DrawHeader(Participant p, double headerY)
        {
            double x = p.X + shift;
            if (!p.IsActor)
            {
                svg.Rect(x - p.Width * 0.5, headerY, p.Width, p.Height, svg.Palette.NodeFillHex, svg.Palette.NodeBorderHex, 1.5, 6);
                svg.MultilineText(x, headerY + p.Height * 0.5, p.Label, svg.FontSize, svg.Palette.TextHex, "middle", "600");
                return;
            }
            string line = svg.Palette.NodeBorderHex;
            svg.Circle(x, headerY + 8, 7, svg.Palette.NodeFillHex, line, 1.5);
            svg.Line(x, headerY + 15, x, headerY + 28, line, 1.5);
            svg.Line(x - 10, headerY + 20, x + 10, headerY + 20, line, 1.5);
            svg.Line(x, headerY + 28, x - 8, headerY + 37, line, 1.5);
            svg.Line(x, headerY + 28, x + 8, headerY + 37, line, 1.5);
            svg.MultilineText(x, headerY + 40 + (p.Height - 42) * 0.5, p.Label, svg.FontSize, svg.Palette.TextHex, "middle", "600");
        }

        void DrawMessage(PlacedMessage m)
        {
            string arrow = m.Event.Arrow;
            string? dash = arrow.Contains("--", StringComparison.Ordinal) ? "6,4" : null;
            string? head = arrow[^1] == 'x' ? "cross" : arrow[^1] == ')' ? "arrow-open" : arrow.EndsWith(">>", StringComparison.Ordinal) ? "arrow" : null;
            string? marker = head is null ? null : svg.EnsureArrowMarker(svg.Palette.LineHex, head);
            string? markerStart = arrow[0] == '<' ? marker : null;
            var (from, to, size) = (m.FromX + shift, m.ToX + shift, m.Event.Size);
            if (m.Event.From == m.Event.To)
            {
                string path = $"M {SvgBuilder.F(from)} {SvgBuilder.F(m.Y)} L {SvgBuilder.F(from + LoopWidth)} {SvgBuilder.F(m.Y)} L {SvgBuilder.F(from + LoopWidth)} {SvgBuilder.F(m.Y + 24)} L {SvgBuilder.F(from + 1)} {SvgBuilder.F(m.Y + 24)}";
                svg.Path(path, "none", svg.Palette.LineHex, 1.5, dash, marker, markerStart);
                svg.MultilineText(from + LoopWidth + 8, m.Y + 12, m.Event.Text, fontSize, svg.Palette.TextHex, "start", "500", 1.25);
                return;
            }
            svg.Line(from, m.Y, to, m.Y, svg.Palette.LineHex, 1.5, dash, marker, markerStart);
            svg.MultilineText((m.Event.From!.X + m.Event.To!.X) * 0.5 + shift, m.Y - 5 - size.Height * 0.5, m.Event.Text, fontSize, svg.Palette.TextHex, "middle", "500", 1.25);
        }
    }
}
