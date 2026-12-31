using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using StreamMark.AwAUI.Plugins;
using StreamMark.Core.Highlighting;

namespace AwAUI.Shadcn;

/// <summary>
/// StreamMark plugin that highlights fenced code blocks using <see cref="CodeBlock"/>'s built-in multi-language
/// tokenizer and shadcn/ui's light/dark syntax palette.
/// </summary>
public sealed class ShadcnMarkdownHighlightPlugin : IMarkdownPlugin
{
    public string Name => "shadcn-highlight";

    public void Configure(MarkdownPluginBuilder builder) =>
        builder.UseHighlighter(ShadcnMarkdownCodeHighlighter.Shared);
}

/// <summary>
/// Bridges <see cref="CodeBlock"/>'s built-in tokenizer to StreamMark's <see cref="ISyntaxHighlighter"/>.
/// </summary>
public sealed class ShadcnMarkdownCodeHighlighter : ISyntaxHighlighter
{
    public static ShadcnMarkdownCodeHighlighter Shared { get; } = new();

    static readonly uint[] s_lightPalette =
    [
        0u,          // Plain
        0xFF737373u, // Comment (neutral-500)
        0xFF059669u, // String (emerald-600)
        0xFF0284C7u, // Tag (sky-600)
        0xFF7C3AEDu, // Directive (violet-600)
        0xFF0284C7u, // Keyword (sky-600)
        0xFFD97706u, // Number (amber-600)
    ];

    static readonly uint[] s_darkPalette =
    [
        0u,          // Plain
        0xFFA3A3A3u, // Comment (neutral-400)
        0xFF34D399u, // String (emerald-400)
        0xFF38BDF8u, // Tag (sky-400)
        0xFFA78BFAu, // Directive (violet-400)
        0xFF38BDF8u, // Keyword (sky-400)
        0xFFFBBF24u, // Number (amber-400)
    ];

    public bool SupportsLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return false;
        var norm = language.Trim().ToLowerInvariant();
        return norm is not ("text" or "plaintext" or "txt" or "diff");
    }

    public IHighlightSession CreateSession(string language, HighlightThemeKind theme)
    {
        var norm = string.IsNullOrWhiteSpace(language) ? string.Empty : language.Trim().ToLowerInvariant();
        return new Session(norm, theme == HighlightThemeKind.Dark ? s_darkPalette : s_lightPalette);
    }

    public (uint Foreground, uint Background) GetThemeColors(HighlightThemeKind theme) =>
        theme == HighlightThemeKind.Dark
            ? (0xFFFAFAFAu, 0xFF18181Bu)
            : (0xFF0A0A0Au, 0xFFF4F4F5u);

    sealed class Session(string lang, uint[] palette) : IHighlightSession
    {
        readonly List<(CodeBlock.SyntaxTokenKind Kind, int Start, int Length)> _scratch = new(16);
        string? _lastCode;
        ImmutableArray<HighlightToken>[]? _lastLines;

        public IReadOnlyList<ImmutableArray<HighlightToken>> Update(string code)
        {
            if (string.Equals(code, _lastCode, StringComparison.Ordinal) && _lastLines is not null)
                return _lastLines;

            if (string.IsNullOrEmpty(code))
            {
                _lastCode = code;
                _lastLines = [ImmutableArray<HighlightToken>.Empty];
                return _lastLines;
            }

            string normalized = code.IndexOf('\r') >= 0
                ? code.Replace("\r\n", "\n").Replace('\r', '\n')
                : code;
            string[] lines = normalized.Split('\n');
            var result = new ImmutableArray<HighlightToken>[lines.Length];
            bool inBlockComment = false;
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Length == 0)
                {
                    result[i] = ImmutableArray<HighlightToken>.Empty;
                    continue;
                }
                _scratch.Clear();
                CodeBlock.TokenizeLineSpans(_scratch, line, lang, ref inBlockComment);
                if (_scratch.Count == 0)
                {
                    result[i] = ImmutableArray<HighlightToken>.Empty;
                    continue;
                }
                var tokens = new HighlightToken[_scratch.Count];
                for (int t = 0; t < _scratch.Count; t++)
                {
                    var s = _scratch[t];
                    var idx = (int)s.Kind;
                    var fg = (uint)idx < (uint)palette.Length ? palette[idx] : 0u;
                    var style = s.Kind switch
                    {
                        CodeBlock.SyntaxTokenKind.Comment => HighlightFontStyle.Italic,
                        CodeBlock.SyntaxTokenKind.Tag or CodeBlock.SyntaxTokenKind.Directive => HighlightFontStyle.Bold,
                        _ => HighlightFontStyle.None,
                    };
                    tokens[t] = new HighlightToken(s.Start, s.Length, fg, style);
                }
                result[i] = ImmutableCollectionsMarshal.AsImmutableArray(tokens);
            }

            _lastCode = code;
            _lastLines = result;
            return result;
        }

        public void Dispose()
        {
            _lastCode = null;
            _lastLines = null;
        }
    }
}
