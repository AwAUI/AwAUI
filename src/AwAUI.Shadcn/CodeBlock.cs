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
    /// <summary>First line number shown in the gutter (and used for <see cref="HighlightLines"/>). Defaults to 1.</summary>
    public int StartingLineNumber { get; set; } = 1;
    /// <summary>Optional CSS max-height for the code viewport (e.g. <c>"300px"</c> or <c>"24rem"</c>); enables vertical scrolling when exceeded.</summary>
    public string? MaxHeight { get; set; }
    public bool ShowCopy { get; set; } = true;
    /// <summary>Extra controls inserted before the built-in copy action.</summary>
    public NodeList? Actions { get; set; }
    /// <summary>Overlay actions at the top of the code viewport instead of placing them in the header.</summary>
    public bool FloatingActions { get; set; }
    /// <summary>Controls typography and spacing of the scrollable code viewport.</summary>
    public string? LinesClass { get; set; }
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
        bool hasActions = ShowCopy || Actions is { Count: > 0 };
        if (FileName is not null || Language is not null || (hasActions && !FloatingActions))
            block.Children.Add(BuildHeader(copied));
        block.Children.Add(BuildLines());
        if (hasActions && FloatingActions) block.Children.Add(BuildActions(copied));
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
        if (!FloatingActions && (ShowCopy || Actions is { Count: > 0 })) header.Children.Add(BuildActions(copied));
        return header;
    }

    Div BuildActions(bool copied)
    {
        var actions = new Div
        {
            Class = FloatingActions
                ? "absolute top-2 right-2 z-10 flex items-center gap-1 rounded-md border bg-background p-1 text-xs"
                : "flex shrink-0 items-center gap-1",
        };
        actions.Attributes["data-slot"] = "code-block-actions";
        if (Actions is not null) actions.Children.AddRange(Actions);
        if (ShowCopy) actions.Children.Add(BuildCopy(copied));
        return actions;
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
    static readonly string s_codeWrapClass = TailwindMerge.Cn(CodeClass, "min-w-0 flex-1 whitespace-pre-wrap break-words");
    static readonly string s_codeNoWrapClass = TailwindMerge.Cn(CodeClass, "whitespace-pre");

    Div BuildLines()
    {
        bool wrap = Wrap;
        var lines = new Div
        {
            Class = TailwindMerge.Cn(wrap ? s_linesWrapClass : s_linesNoWrapClass, LinesClass),
            Style = string.IsNullOrWhiteSpace(MaxHeight) ? null : "max-height: " + MaxHeight!.Trim() + "; overflow-y: auto",
        };
        lines.Attributes["data-slot"] = "code-block-lines";

        string codeClass = wrap ? s_codeWrapClass : s_codeNoWrapClass;
        bool highlight = SyntaxHighlight && !string.IsNullOrWhiteSpace(Language);
        string rawCode = Code ?? "";
        string lang = highlight ? (Language ?? "").Trim().ToLowerInvariant() : "";
        var tokenLines = GetOrTokenizeLines(rawCode, lang, highlight);
        int startLine = StartingLineNumber;
        for (int index = 0; index < tokenLines.Length; index++)
        {
            int lineNumber = startLine + index;
            bool highlightedLine = HighlightLines is not null && HighlightLines.Contains(lineNumber);
            var line = new Div
            {
                Key = Node.BoxKey(index),
                Class = highlightedLine
                    ? "flex min-h-[1.25rem] -mx-4 border-l-2 border-primary bg-primary/10 px-4"
                    : "flex min-h-[1.25rem]",
            };
            line.Attributes["data-slot"] = "code-block-line";
            if (lang == "diff" && tokenLines[index][0].Text is { Length: > 0 } change && change[0] is '+' or '-')
            {
                bool added = change[0] == '+';
                line.Attributes["data-diff"] = added ? "added" : "removed";
                line.Class = added
                    ? "flex min-h-[1.25rem] -mx-4 bg-green-500/10 px-4 text-green-700 dark:text-green-400"
                    : "flex min-h-[1.25rem] -mx-4 bg-red-500/10 px-4 text-red-700 dark:text-red-400";
            }
            if (highlightedLine) line.Attributes["data-highlighted"] = "true";
            if (ShowLineNumbers)
            {
                var number = new Span(lineNumber.ToString(CultureInfo.InvariantCulture)) { Class = LineNumberClass };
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

        string normalized = rawCode.IndexOf('\r') >= 0
            ? rawCode.Replace("\r\n", "\n").Replace('\r', '\n')
            : rawCode;
        string[] source = normalized.Split(new[] { '\n' }, StringSplitOptions.None);
        var result = new (string? Class, string Text)[source.Length][];
        var scratch = highlight ? new List<(string? Class, string Text)>(16) : null;
        bool inBlockComment = false;
        AnsiStyle ansi = default;
        for (int i = 0; i < source.Length; i++)
        {
            if (!highlight || source[i].Length == 0 || lang == "diff")
            {
                result[i] = [(null, source[i])];
                continue;
            }
            scratch!.Clear();
            if (lang == "ansi") ansi.Tokenize(source[i], scratch);
            else TokenizeLine(scratch, source[i], lang, ref inBlockComment);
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
        "finally", "throw", "yield", "where", "select", "abstract", "params", "object", "decimal", "long", "short", "byte",
    };

    static readonly HashSet<string> s_pythonKeywords = new(StringComparer.Ordinal)
    {
        "def", "class", "return", "if", "elif", "else", "for", "while", "break", "continue", "pass", "in", "not", "and",
        "or", "is", "None", "True", "False", "import", "from", "as", "with", "try", "except", "finally", "raise", "lambda",
        "yield", "async", "await", "global", "nonlocal", "assert", "del", "match", "case",
    };

    static readonly HashSet<string> s_sqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "TABLE", "DROP",
        "ALTER", "JOIN", "LEFT", "RIGHT", "INNER", "OUTER", "FULL", "CROSS", "ON", "AS", "AND", "OR", "NOT", "NULL",
        "IS", "ORDER", "BY", "GROUP", "HAVING", "LIMIT", "OFFSET", "DISTINCT", "UNION", "ALL", "PRIMARY", "KEY",
        "FOREIGN", "REFERENCES", "INDEX", "BEGIN", "COMMIT", "ROLLBACK", "ASC", "DESC", "CASE", "WHEN", "THEN", "ELSE",
        "END", "IN", "LIKE", "BETWEEN", "EXISTS", "COUNT", "SUM", "AVG", "MIN", "MAX", "TRUE", "FALSE",
    };

    static readonly HashSet<string> s_jsonKeywords = new(StringComparer.Ordinal)
    {
        "true", "false", "null",
    };

    static readonly HashSet<string> s_bashKeywords = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "fi", "for", "while", "until", "do", "done", "case", "esac", "in", "function",
        "local", "export", "echo", "exit", "return", "cd", "set", "unset", "readonly", "source", "shift", "trap",
        "true", "false",
    };

#if NET9_0_OR_GREATER
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_keywordSpanLookup =
        s_codeKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_pythonSpanLookup =
        s_pythonKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_sqlSpanLookup =
        s_sqlKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_jsonSpanLookup =
        s_jsonKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> s_bashSpanLookup =
        s_bashKeywords.GetAlternateLookup<ReadOnlySpan<char>>();
#endif

    static bool IsKeyword(string line, int start, int length, string lang)
    {
#if NET9_0_OR_GREATER
        var span = line.AsSpan(start, length);
        return lang switch
        {
            "python" or "py" => s_pythonSpanLookup.Contains(span),
            "sql" => s_sqlSpanLookup.Contains(span),
            "json" or "jsonc" => s_jsonSpanLookup.Contains(span),
            "bash" or "sh" or "shell" or "zsh" => s_bashSpanLookup.Contains(span),
            _ => s_keywordSpanLookup.Contains(span),
        };
#else
        var word = line.Substring(start, length);
        return lang switch
        {
            "python" or "py" => s_pythonKeywords.Contains(word),
            "sql" => s_sqlKeywords.Contains(word),
            "json" or "jsonc" => s_jsonKeywords.Contains(word),
            "bash" or "sh" or "shell" or "zsh" => s_bashKeywords.Contains(word),
            _ => s_codeKeywords.Contains(word),
        };
#endif
    }

    internal enum SyntaxTokenKind : byte
    {
        Plain = 0,
        Comment = 1,
        String = 2,
        Tag = 3,
        Directive = 4,
        Keyword = 5,
        Number = 6,
    }

    static bool SupportsBlockComments(string lang) =>
        lang is not ("json" or "yaml" or "yml" or "bash" or "sh" or "shell" or "zsh" or "python" or "py" or "toml");

    static string? SyntaxClassFor(SyntaxTokenKind kind) => kind switch
    {
        SyntaxTokenKind.Comment => "text-muted-foreground italic",
        SyntaxTokenKind.String => "text-emerald-600 dark:text-emerald-400",
        SyntaxTokenKind.Tag => "text-sky-600 dark:text-sky-400 font-medium",
        SyntaxTokenKind.Directive => "text-violet-600 dark:text-violet-400 font-medium",
        SyntaxTokenKind.Keyword => "text-sky-600 dark:text-sky-400",
        SyntaxTokenKind.Number => "text-amber-600 dark:text-amber-400",
        _ => null,
    };

    static void TokenizeLine(List<(string? Class, string Text)> target, string line, string lang, ref bool inBlockComment)
    {
        var spans = new List<(SyntaxTokenKind Kind, int Start, int Length)>(16);
        TokenizeLineSpans(spans, line, lang, ref inBlockComment);
        int cursor = 0;
        for (int s = 0; s < spans.Count; s++)
        {
            var tok = spans[s];
            if (tok.Start > cursor)
                target.Add((null, line.Substring(cursor, tok.Start - cursor)));
            target.Add((SyntaxClassFor(tok.Kind), line.Substring(tok.Start, tok.Length)));
            cursor = tok.Start + tok.Length;
        }
        if (cursor < line.Length)
            target.Add((null, line.Substring(cursor)));
    }

    internal static void TokenizeLineSpans(
        List<(SyntaxTokenKind Kind, int Start, int Length)> target,
        string line,
        string lang,
        ref bool inBlockComment)
    {
        int i = 0;
        int len = line.Length;

        if (inBlockComment)
        {
            int closeIdx = line.IndexOf("*/", StringComparison.Ordinal);
            if (closeIdx < 0)
            {
                if (len > 0) target.Add((SyntaxTokenKind.Comment, 0, len));
                return;
            }
            target.Add((SyntaxTokenKind.Comment, 0, closeIdx + 2));
            inBlockComment = false;
            i = closeIdx + 2;
        }

        bool blockComments = SupportsBlockComments(lang);
        bool hashComments = lang is "bash" or "sh" or "shell" or "zsh" or "yaml" or "yml" or "python" or "py" or "toml";
        bool sqlComments = lang is "sql";

        while (i < len)
        {
            char c = line[i];

            // Multi-line block comments (/* ... */)
            if (blockComments && c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int closeIdx = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (closeIdx < 0)
                {
                    target.Add((SyntaxTokenKind.Comment, i, len - i));
                    inBlockComment = true;
                    return;
                }
                target.Add((SyntaxTokenKind.Comment, i, closeIdx + 2 - i));
                i = closeIdx + 2;
                continue;
            }

            // Line comments (//, # in bash/python/yaml/toml, -- in sql)
            if ((c == '/' && i + 1 < len && line[i + 1] == '/' && lang != "json")
                || (c == '#' && hashComments)
                || (c == '-' && i + 1 < len && line[i + 1] == '-' && sqlComments))
            {
                target.Add((SyntaxTokenKind.Comment, i, len - i));
                return;
            }

            // Strings ("..." or '...')
            if (c is '"' or '\'')
            {
                int start = i++;
                while (i < len && line[i] != c)
                {
                    if (line[i] == '\\' && i + 1 < len) i++;
                    i++;
                }
                if (i < len) i++;
                target.Add((SyntaxTokenKind.String, start, i - start));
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
                    target.Add((SyntaxTokenKind.Tag, tagStart, tagEnd - tagStart));
                    i = tagEnd;
                    continue;
                }
            }

            // Razor / AwAUI directives (@code, @if, @foreach, @using) or CSS @rules
            if (c == '@' && i + 1 < len && char.IsLetter(line[i + 1]))
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(line[i]) || line[i] == '-')) i++;
                target.Add((SyntaxTokenKind.Directive, start, i - start));
                continue;
            }

            // Identifiers / Keywords (zero-allocation span lookup on .NET 9+)
            if (char.IsLetter(c) || c == '_')
            {
                int start = i++;
                while (i < len && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                int wordLen = i - start;
                if (IsKeyword(line, start, wordLen, lang))
                    target.Add((SyntaxTokenKind.Keyword, start, wordLen));
                continue;
            }

            // Numbers
            if (char.IsDigit(c) && (i == 0 || !char.IsLetterOrDigit(line[i - 1])))
            {
                int start = i++;
                while (i < len && (char.IsDigit(line[i]) || line[i] == '.')) i++;
                target.Add((SyntaxTokenKind.Number, start, i - start));
                continue;
            }

            i++;
        }
    }

    void Copy()
    {
        string code = Code ?? "";
        if (SyntaxHighlight && Language?.Trim().Equals("ansi", StringComparison.OrdinalIgnoreCase) == true)
            code = AnsiStyle.PlainText(code);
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
