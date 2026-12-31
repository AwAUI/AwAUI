using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using AwAUI.Css.Values;
using AwAUI.UI;
using StreamMark.AwAUI.Rendering;
using StreamMark.AwAUI.Themes;

namespace AwAUI.Shadcn;

/// <summary>
/// Maps shadcn/ui New York v4 theme settings (<see cref="ShadcnThemeState"/>: light/dark, base palette, accent color,
/// and radius) into cached <see cref="StreamMarkTheme"/> and <see cref="MarkdownStyle"/> snapshots so StreamMark's
/// self-drawn Markdown layout matches <c>shadcn.css</c> and preserves block layout caches across rebuilds.
/// </summary>
public static class ShadcnMarkdownTheme
{
    static readonly ConcurrentDictionary<ThemeCacheKey, StreamMarkTheme> s_themeCache = new();
    static readonly ConcurrentDictionary<StyleCacheKey, MarkdownStyle> s_styleCache = new();

    internal readonly struct FontListKey : IEquatable<FontListKey>
    {
        public readonly IReadOnlyList<string> Items;
        readonly int _hash;

        public FontListKey(IReadOnlyList<string> items)
        {
            Items = items;
            var hc = new HashCode();
            hc.Add(items.Count);
            for (int i = 0; i < items.Count; i++) hc.Add(items[i], StringComparer.Ordinal);
            _hash = hc.ToHashCode();
        }

        public bool Equals(FontListKey other) => SequenceEquals(Items, other.Items);
        public override bool Equals(object? obj) => obj is FontListKey other && Equals(other);
        public override int GetHashCode() => _hash;

        public static bool SequenceEquals(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            }
            return true;
        }
    }

    readonly record struct ThemeCacheKey(
        bool IsDark,
        ShadcnBaseColor BaseColor,
        ShadcnAccentColor AccentColor,
        ShadcnRadius Radius,
        double FontSize,
        double Leading,
        double BlockSpacing,
        FontListKey FontFamilies,
        FontListKey MonospaceFontFamilies);

    readonly record struct StyleCacheKey(
        bool IsDark,
        ShadcnBaseColor BaseColor,
        ShadcnAccentColor AccentColor,
        ShadcnRadius Radius,
        double FontSize,
        double ResolvedLineHeight,
        double BlockSpacing,
        FontListKey FontFamilies,
        FontListKey MonospaceFontFamilies);

    /// <summary>
    /// Resolves a <see cref="StreamMarkTheme"/> from the active <see cref="ShadcnThemeState"/> of <paramref name="root"/>.
    /// Calling inside a component's <c>Build()</c> subscribes to subsequent <see cref="ShadcnTheme"/> changes on that root.
    /// </summary>
    public static StreamMarkTheme FromRoot(
        UIRoot? root,
        double fontSize = 14,
        double leading = 1.6,
        double blockSpacing = 12,
        IReadOnlyList<string>? fontFamilies = null,
        IReadOnlyList<string>? monospaceFontFamilies = null) =>
        FromState(ShadcnTheme.GetState(root), fontSize, leading, blockSpacing, fontFamilies, monospaceFontFamilies);

    /// <summary>Resolves and caches a <see cref="StreamMarkTheme"/> for a specific <see cref="ShadcnThemeState"/>.</summary>
    public static StreamMarkTheme FromState(
        ShadcnThemeState state,
        double fontSize = 14,
        double leading = 1.6,
        double blockSpacing = 12,
        IReadOnlyList<string>? fontFamilies = null,
        IReadOnlyList<string>? monospaceFontFamilies = null)
    {
        var sans = fontFamilies ?? StreamMarkTheme.DefaultSansFontFamilies;
        var mono = monospaceFontFamilies ?? StreamMarkTheme.DefaultMonospaceFontFamilies;
        var key = new ThemeCacheKey(
            state.IsDark, state.BaseColor, state.AccentColor, state.Radius,
            fontSize, leading, blockSpacing, new FontListKey(sans), new FontListKey(mono));
        if (s_themeCache.TryGetValue(key, out var cached))
            return cached;

        var tokens = ShadcnTheme.GetTokens(state.BaseColor, state.AccentColor, state.IsDark);
        var fallback = StreamMarkTheme.ForDark(state.IsDark);

        var fg = ParseToken(tokens, "foreground", fallback.Foreground);
        var mutedFg = ParseToken(tokens, "muted-foreground", fallback.SecondaryForeground);
        var primary = ParseToken(tokens, "primary", fallback.LinkForeground);
        var muted = ParseToken(tokens, "muted", fallback.CodeBackground);
        var border = ParseToken(tokens, "border", fallback.CodeBorder);
        var ring = ParseToken(tokens, "ring", fallback.QuoteBorder);

        var link = state.AccentColor == ShadcnAccentColor.Default
            ? (state.IsDark ? Color.FromRgb(0x60, 0xA5, 0xFA) : Color.FromRgb(0x25, 0x63, 0xEB))
            : primary;
        var selection = WithAlpha(link, state.IsDark ? 0.32f : 0.22f);
        var codeBg = WithAlpha(muted, state.IsDark ? 0.65f : 0.80f);
        var inlineCodeBg = state.IsDark ? WithAlpha(muted, 0.85f) : muted;
        var tableHeaderBg = WithAlpha(muted, state.IsDark ? 0.50f : 0.60f);
        var hoverBg = state.IsDark ? WithAlpha(muted, 0.70f) : muted;
        var quoteBorder = WithAlpha(ring, state.IsDark ? 0.60f : 0.50f);

        var theme = new StreamMarkTheme
        {
            IsDark = state.IsDark,
            Foreground = fg,
            SecondaryForeground = mutedFg,
            LinkForeground = link,
            SelectionBackground = selection,
            CodeBackground = codeBg,
            CodeBorder = border,
            InlineCodeBackground = inlineCodeBg,
            InlineCodeForeground = fg,
            ListMarkerForeground = mutedFg,
            MarkBackground = fallback.MarkBackground,
            SearchHighlightBackground = fallback.SearchHighlightBackground,
            SearchCurrentBackground = fallback.SearchCurrentBackground,
            QuoteBorder = quoteBorder,
            TableBorder = border,
            TableHeaderBackground = tableHeaderBg,
            HoverBackground = hoverBg,
            FontFamilies = sans,
            MonospaceFontFamilies = mono,
            FontSize = fontSize,
            Leading = leading,
            BlockSpacing = blockSpacing,
            CornerRadius = ResolveCornerRadius(state.Radius),
        };

        if (s_themeCache.Count < 128) s_themeCache.TryAdd(key, theme);
        return theme;
    }

    /// <summary>Resolves and caches a <see cref="MarkdownStyle"/> snapshot for a specific <see cref="ShadcnThemeState"/>.</summary>
    public static MarkdownStyle ToMarkdownStyle(
        ShadcnThemeState state,
        double fontSize = 14,
        double lineHeight = double.NaN,
        double leading = 1.6,
        double blockSpacing = 12,
        IReadOnlyList<string>? fontFamilies = null,
        IReadOnlyList<string>? monospaceFontFamilies = null)
    {
        var resolvedLineHeight = double.IsNaN(lineHeight) ? Math.Round(fontSize * leading, 1) : lineHeight;
        var sans = fontFamilies ?? StreamMarkTheme.DefaultSansFontFamilies;
        var mono = monospaceFontFamilies ?? StreamMarkTheme.DefaultMonospaceFontFamilies;
        var key = new StyleCacheKey(
            state.IsDark, state.BaseColor, state.AccentColor, state.Radius,
            fontSize, resolvedLineHeight, blockSpacing, new FontListKey(sans), new FontListKey(mono));
        if (s_styleCache.TryGetValue(key, out var cached))
            return cached;

        var theme = FromState(state, fontSize, leading, blockSpacing, sans, mono);
        var style = double.IsNaN(lineHeight)
            ? theme.ToMarkdownStyle()
            : (theme with { LineHeight = resolvedLineHeight }).ToMarkdownStyle();
        if (s_styleCache.Count < 128) s_styleCache.TryAdd(key, style);
        return style;
    }

    static float ResolveCornerRadius(ShadcnRadius radius) => radius switch
    {
        ShadcnRadius.None => 0f,
        ShadcnRadius.Sm => 4.8f,
        ShadcnRadius.Md => 6f,
        ShadcnRadius.Lg => 10f,
        ShadcnRadius.Xl => 12f,
        _ => 8f,
    };

    static Color WithAlpha(Color color, float alpha) => new(color.R, color.G, color.B, alpha);

    static Color ParseToken(IReadOnlyDictionary<string, string> tokens, string name, Color fallback)
    {
        if (tokens.TryGetValue(name, out var raw) && CssColorParser.TryParse(raw, out var cssColor))
            return cssColor.Value;
        return fallback;
    }
}
