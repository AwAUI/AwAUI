using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Icons.Lucide;
using AwAUI.Tailwind;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn;

/// <summary>
/// A bordered code block with an optional file header (file name, language badge, copy button), an optional line-number
/// gutter and monospace code lines. Copy writes <see cref="Code"/> to <c>Root.Input.Clipboard</c> and shows
/// "Copied" for a short time when the root has a clock. Code lines are ordinary read-only text: they can be selected
/// with the mouse (the gutter is <c>select-none</c>) and copied with the primary shortcut.
/// </summary>
public sealed partial class CodeBlock : Component
{
    const string BlockClass = "relative overflow-hidden rounded-lg border bg-muted/40 text-sm";
    const string HeaderClass = "flex items-center justify-between gap-2 border-b bg-muted/40 px-4 py-2 text-xs";
    const string CopyClass =
        "inline-flex h-6 items-center gap-1 rounded-sm px-2 text-xs text-muted-foreground transition-colors " +
        "hover:bg-accent hover:text-accent-foreground focus-visible:border-ring focus-visible:ring-[3px] " +
        "focus-visible:ring-ring/50";
    const string LineNumberClass = "w-8 shrink-0 select-none pr-4 text-right text-muted-foreground";
    const string CodeClass = "font-mono";

    readonly State<bool> _copied = new(false);
    IDisposable? _timer;
    string? _cachedCode;
    string? _cachedLang;
    bool _cachedHighlight;
    (string? Class, string Text)[][]? _cachedTokenLines;

    public string? Code { get; set; }
    public string? Language { get; set; }
    public string? FileName { get; set; }
    public bool ShowLineNumbers { get; set; } = true;
    public bool ShowCopy { get; set; } = true;
    public bool Wrap { get; set; }
    /// <summary>Enables built-in lightweight syntax highlighting when <see cref="Language"/> is recognized. Defaults to true.</summary>
    public bool SyntaxHighlight { get; set; } = true;
    /// <summary>Optional 1-based line numbers to highlight.</summary>
    public IReadOnlySet<int>? HighlightLines { get; set; }
    /// <summary>Optional callback invoked when the user clicks the copy button.</summary>
    public Action<string>? OnCopy { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        bool copied = _copied.Value;
        var block = new Div();
        if (FileName is not null || Language is not null || ShowCopy) block.Children.Add(BuildHeader(copied));
        block.Children.Add(BuildLines());
        return StaticParts.Style(block, "code-block", BlockClass, Class, Rest);
    }

    protected override void OnUnmount()
    {
        _timer?.Dispose();
        _timer = null;
    }

    Div BuildHeader(bool copied)
    {
        var header = new Div { Class = HeaderClass };
        header.Attributes["data-slot"] = "code-block-header";

        var info = new Div { Class = "flex min-w-0 items-center gap-2" };
        if (FileName is not null)
        {
            var name = new Span(FileName) { Class = "truncate font-medium text-foreground" };
            name.Attributes["data-slot"] = "code-block-filename";
            info.Children.Add(name);
        }
        if (Language is not null)
        {
            var language = new Span(Language)
            {
                Class = "rounded-sm bg-muted px-1.5 py-0.5 font-mono text-[10px] tracking-wide text-muted-foreground uppercase",
            };
            language.Attributes["data-slot"] = "code-block-language";
            info.Children.Add(language);
        }
        header.Children.Add(info);
        if (ShowCopy) header.Children.Add(BuildCopy(copied));
        return header;
    }

    UIButton BuildCopy(bool copied)
    {
        var children = new NodeList();
        var glyph = StaticParts.Glyph(copied ? LucideIcons.Check : LucideIcons.Copy, "size-3.5 transition-transform duration-150");
        glyph.Attributes["data-slot"] = "code-block-copy-icon";
        children.Add(glyph);
        children.Add(new UIText(copied ? "Copied" : "Copy"));

        var button = new UIButton { Children = children };
        button.Class = s_copyButtonClass;
        button.Attributes["type"] = "button";
        button.Attributes["data-slot"] = "code-block-copy";
        button.Attributes["data-copied"] = TabsParts.Bool(copied);
        button.Attributes["aria-label"] = copied ? "Copied" : "Copy code";
        button.OnClick = EventComposition.Compose(button.OnClick, e =>
        {
            if (!e.DefaultPrevented) Copy();
        });
        return button;
    }

    static readonly string s_copyButtonClass = TailwindMerge.Cn(CopyClass);
    static readonly string s_linesWrapClass = TailwindMerge.Cn("overflow-x-auto p-4 text-sm", "whitespace-pre-wrap break-words");
    static readonly string s_linesNoWrapClass = TailwindMerge.Cn("overflow-x-auto p-4 text-sm", "whitespace-pre");
    static readonly string s_codeWrapClass = TailwindMerge.Cn(CodeClass, "whitespace-pre-wrap break-words");
    static readonly string s_codeNoWrapClass = TailwindMerge.Cn(CodeClass, "whitespace-pre");

    Div BuildLines()
    {
        bool wrap = Wrap;
        var lines = new Div
        {
            Class = wrap ? s_linesWrapClass : s_linesNoWrapClass,
        };
        lines.Attributes["data-slot"] = "code-block-lines";

        string codeClass = wrap ? s_codeWrapClass : s_codeNoWrapClass;
        bool highlight = SyntaxHighlight && !string.IsNullOrWhiteSpace(Language);
        string rawCode = Code ?? "";
        string lang = highlight ? (Language ?? "").Trim().ToLowerInvariant() : "";
        var tokenLines = GetOrTokenizeLines(rawCode, lang, highlight);
        for (int index = 0; index < tokenLines.Length; index++)
        {
            bool highlightedLine = HighlightLines is not null && HighlightLines.Contains(index + 1);
            var line = new Div
            {
                Key = Node.BoxKey(index),
                Class = highlightedLine
                    ? "flex min-h-[1.25rem] -mx-4 border-l-2 border-primary bg-primary/10 px-4"
                    : "flex min-h-[1.25rem]",
            };
            line.Attributes["data-slot"] = "code-block-line";
            if (highlightedLine) line.Attributes["data-highlighted"] = "true";
            if (ShowLineNumbers)
            {
                var number = new Span((index + 1).ToString(CultureInfo.InvariantCulture)) { Class = LineNumberClass };
                number.Attributes["data-slot"] = "code-block-line-number";
                number.Attributes["aria-hidden"] = "true";
                line.Children.Add(number);
            }
            var code = new Span { Class = codeClass };
            code.Attributes["data-slot"] = "code-block-code";
            var tokens = tokenLines[index];
            for (int t = 0; t < tokens.Length; t++)
            {
                var tok = tokens[t];
                if (tok.Class is null) code.Children.Add(new TextNode(tok.Text));
                else code.Children.Add(new Span(tok.Text) { Class = tok.Class });
            }
            line.Children.Add(code);
            lines.Children.Add(line);
        }
        if (Children is not null) lines.Children.AddRange(Children);
        return lines;
    }

    (string? Class, string Text)[][] GetOrTokenizeLines(string rawCode, string lang, bool highlight)
    {
        if (_cachedTokenLines is not null
            && _cachedHighlight == highlight
            && string.Equals(_cachedCode, rawCode, StringComparison.Ordinal)
            && string.Equals(_cachedLang, lang, StringComparison.Ordinal))
        {
            return _cachedTokenLines;
        }

        string[] source = rawCode.Split(new[] { '\n' }, StringSplitOptions.None);
        var result = new (string? Class, string Text)[source.Length][];
        var scratch = highlight ? new List<(string? Class, string Text)>(16) : null;
        for (int i = 0; i < source.Length; i++)
        {
            if (!highlight || source[i].Length == 0)
            {
                result[i] = [(null, source[i])];
                continue;
            }
            scratch!.Clear();
            TokenizeLine(scratch, source[i], lang);
            result[i] = scratch.ToArray();
        }
        _cachedCode = rawCode;
        _cachedLang = lang;
        _cachedHighlight = highlight;
        _cachedTokenLines = result;
        return result;
    }

    static readonly HashSet<string> s_codeKeywords = new(StringComparer.Ordinal)
    {
        "using", "namespace", "public", "private", "internal", "protected", "static", "readonly", "sealed", "partial",
        "class", "struct", "record", "enum", "interface", "void", "bool", "int", "float", "double", "string", "var",
        "new", "return", "if", "else", "for", "foreach", "while", "switch", "case", "break", "continue", "true", "false",
        "null", "async", "await", "override", "virtual", "const", "get", "set", "in", "out", "ref", "this", "base",
        "import", "export", "from", "function", "let", "type", "default", "extends", "implements", "typeof", "try", "catch",
    };

#if NET9_0_OR_GREATER
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_keywordSpanLookup =
        s_codeKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
#endif

    static bool IsKeyword(string line, int start, int length)
    {
#if NET9_0_OR_GREATER
        return s_keywordSpanLookup.Contains(line.AsSpan(start, length));
#else
        return s_codeKeywords.Contains(line.Substring(start, length));
#endif
    }

    static void TokenizeLine(List<(string? Class, string Text)> target, string line, string lang)
    {
        int i = 0;
        int len = line.Length;
        int plainStart = 0;

        void FlushPlain(int end)
        {
            if (end > plainStart) target.Add((null, line.Substring(plainStart, end - plainStart)));
        }

        void Emit(string text, string cls)
        {
            target.Add((cls, text));
        }

        while (i < len)
        {
            char c = line[i];

            // Line comments (// or # in bash/css/yaml)
            if ((c == '/' && i + 1 < len && line[i + 1] == '/')
                || (c == '#' && lang is "bash" or "sh" or "shell" or "yaml" or "yml"))
            {
                FlushPlain(i);
                Emit(line.Substring(i), "text-muted-foreground italic");
                return;
            }

            // Strings ("..." or '...')
            if (c is '"' or '\'')
            {
                FlushPlain(i);
                int start = i++;
                while (i < len && line[i] != c)
                {
                    if (line[i] == '\\' && i + 1 < len) i++;
                    i++;
                }
                if (i < len) i++;
                Emit(line.Substring(start, i - start), "text-emerald-600 dark:text-emerald-400");
                plainStart = i;
                continue;
            }

            // XML / AwAUI tags (<TagName or </TagName)
            if (c == '<' && lang is "awaui" or "html" or "xml" or "tsx" or "jsx")
            {
                int tagStart = i + 1;
                if (tagStart < len && line[tagStart] == '/') tagStart++;
                if (tagStart < len && (char.IsLetter(line[tagStart]) || line[tagStart] == '_'))
                {
                    int tagEnd = tagStart;
                    while (tagEnd < len && (char.IsLetterOrDigit(line[tagEnd]) || line[tagEnd] is '-' or '_' or '.')) tagEnd++;
                    FlushPlain(tagStart);
                    Emit(line.Substring(tagStart, tagEnd - tagStart), "text-sky-600 dark:text-sky-400 font-medium");
                    i = tagEnd;
                    plainStart = i;
                    continue;
                }
            }

            // Razor / AwAUI directives (@code, @if, @foreach, @using) or CSS @rules
            if (c == '@' && i + 1 < len && char.IsLetter(line[i + 1]))
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(line[i]) || line[i] == '-')) i++;
                FlushPlain(start);
                Emit(line.Substring(start, i - start), "text-violet-600 dark:text-violet-400 font-medium");
                plainStart = i;
                continue;
            }

            // Identifiers / Keywords (zero-allocation span lookup on .NET 9+)
            if (char.IsLetter(c) || c == '_')
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                int wordLen = i - start;
                if (IsKeyword(line, start, wordLen))
                {
                    FlushPlain(start);
                    Emit(line.Substring(start, wordLen), "text-sky-600 dark:text-sky-400");
                    plainStart = i;
                }
                continue;
            }

            // Numbers
            if (char.IsDigit(c) && (i == 0 || !char.IsLetterOrDigit(line[i - 1])))
            {
                int start = i++;
                while (i < len && (char.IsDigit(line[i]) || line[i] == '.')) i++;
                FlushPlain(start);
                Emit(line.Substring(start, i - start), "text-amber-600 dark:text-amber-400");
                plainStart = i;
                continue;
            }

            i++;
        }
        FlushPlain(len);
    }

    void Copy()
    {
        string code = Code ?? "";
        if (Root?.Input.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(code);
        OnCopy?.Invoke(code);
        if (Root?.Clock is not { } clock) return;
        _timer?.Dispose();
        _copied.Value = true;
        _timer = clock.Schedule(TimeSpan.FromMilliseconds(1500), () =>
        {
            _timer = null;
            _copied.Value = false;
        });
    }
}
