using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.Css.Introspection;

/// <summary>
/// AwAUI.Css 的公共内省入口（design/16）：属性元数据、命名色、伪类/伪元素、at 规则与媒体/容器特性。
/// 属性表由 <c>Properties.json</c> 在生成期产出（Generated/CssIntrospection.g.cs）；其余是静态只读数据，
/// 不依赖反射，可在 NativeAOT 与裁剪后安全使用。
/// </summary>
public static partial class CssPropertyRegistry
{
    static readonly string[] s_pseudoClasses =
    {
        // 交互与状态
        ":hover", ":drag-over", ":active", ":focus", ":focus-visible", ":focus-within", ":disabled", ":enabled", ":checked",
        ":placeholder-shown", ":required", ":optional", ":valid", ":invalid", ":user-valid", ":user-invalid",
        ":read-only", ":read-write", ":indeterminate", ":default", ":in-range", ":out-of-range", ":autofill",
        ":open", ":closed", ":popover-open", ":modal", ":fullscreen", ":playing", ":paused",
        // 树结构
        ":first-child", ":last-child", ":only-child", ":first-of-type", ":last-of-type", ":only-of-type",
        ":empty", ":root", ":scope", ":host", ":target", ":target-within", ":visited", ":link", ":any-link",
        ":local-link", ":defined",
        // 函数式伪类（补全时给出名字，参数由用户填写）
        ":not", ":is", ":where", ":has", ":nth-child", ":nth-last-child", ":nth-of-type",
        ":nth-last-of-type", ":lang", ":dir",
    };

    static readonly string[] s_pseudoElements =
    {
        "::before", "::after", "::placeholder", "::selection", "::first-line", "::first-letter",
        "::marker", "::backdrop", "::file-selector-button", "::details-content", "::part", "::-webkit-scrollbar",
    };

    static readonly string[] s_atRules =
    {
        "@media", "@container", "@supports", "@keyframes", "@font-face", "@layer", "@property",
        "@import", "@charset", "@starting-style", "@counter-style", "@scope", "@namespace", "@page",
        "@font-feature-values", "@font-palette-values", "@view-transition", "@position-try", "@document",
        // Tailwind v4 指令（由 AwAUI.Tailwind 消费，语法高亮仍应识别）
        "@theme", "@utility", "@custom-variant",
    };

    static readonly string[] s_mediaFeatures =
    {
        "width", "height", "aspect-ratio", "resolution", "orientation",
        "prefers-color-scheme", "prefers-reduced-motion", "prefers-reduced-transparency", "prefers-reduced-data",
        "prefers-contrast", "forced-colors", "inverted-colors", "color-gamut", "dynamic-range", "video-dynamic-range",
        "update", "display-mode", "scripting", "hover", "any-hover", "pointer", "any-pointer",
    };

    static readonly string[] s_containerFeatures =
    {
        "width", "height", "inline-size", "block-size", "aspect-ratio", "orientation",
    };

    static readonly FrozenDictionary<string, int> s_byName;
    static readonly FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> s_byNameSpan;
    static readonly CssNamedColor[] s_namedColors;

    static CssPropertyRegistry()
    {
        var map = new Dictionary<string, int>(s_all.Length, StringComparer.Ordinal);
        for (int i = 0; i < s_all.Length; i++) map[s_all[i].Name] = i;
        s_byName = map.ToFrozenDictionary(StringComparer.Ordinal);
        s_byNameSpan = s_byName.GetAlternateLookup<ReadOnlySpan<char>>();
        s_namedColors = BuildNamedColors();
    }

    /// <summary>全部已支持属性的元数据（长属性在前，简写在后；长度与 Properties.json 的属性总数一致）。</summary>
    public static ReadOnlySpan<CssPropertyMetadata> All => s_all;

    /// <summary>属性总数。</summary>
    public static int Count => s_all.Length;

    /// <summary>CSS 命名色（按名称排序，不含 <c>transparent</c> 与 <c>currentColor</c>）。</summary>
    public static ReadOnlySpan<CssNamedColor> NamedColors => s_namedColors;

    /// <summary>已支持的伪类名（带前导 <c>:</c>）。</summary>
    public static ReadOnlySpan<string> PseudoClasses => s_pseudoClasses;

    /// <summary>已支持的伪元素名（带前导 <c>::</c>）。</summary>
    public static ReadOnlySpan<string> PseudoElements => s_pseudoElements;

    /// <summary>支持的 at 规则名（带前导 <c>@</c>）。</summary>
    public static ReadOnlySpan<string> AtRules => s_atRules;

    /// <summary>媒体特性名（<c>@media</c> / <c>@supports</c> 中的条件）。</summary>
    public static ReadOnlySpan<string> MediaFeatures => s_mediaFeatures;

    /// <summary>容器特性名（<c>@container</c> 中的条件）。</summary>
    public static ReadOnlySpan<string> ContainerFeatures => s_containerFeatures;

    /// <summary>按名称（ASCII 大小写不敏感）查找属性的内省元数据。</summary>
    public static bool TryGet(string name, out CssPropertyMetadata metadata)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        if (s_byName.TryGetValue(name, out var index))
        {
            metadata = s_all[index];
            return true;
        }
        if (CssProperties.TryGetLowerSpan(s_byNameSpan, name, out index))
        {
            metadata = s_all[index];
            return true;
        }
        metadata = default;
        return false;
    }

    /// <summary>按名称查找（零字符串分配；名称超过 64 个字符时返回 false）。</summary>
    public static bool TryGet(ReadOnlySpan<char> name, out CssPropertyMetadata metadata)
    {
        if (name.Length <= 64 && s_byNameSpan.TryGetValue(name, out var index))
        {
            metadata = s_all[index];
            return true;
        }
        if (CssProperties.TryGetLowerSpan(s_byNameSpan, name, out index))
        {
            metadata = s_all[index];
            return true;
        }
        metadata = default;
        return false;
    }

    /// <summary>按名称查找命名色（ASCII 大小写不敏感）。</summary>
    public static bool TryGetNamedColor(string name, out CssNamedColor color)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        var lower = CssSerializer.ToAsciiLower(name);
        if (CssColorParser.NamedColors.TryGetValue(lower, out var rgb))
        {
            color = new CssNamedColor(lower, (uint)rgb);
            return true;
        }
        color = default;
        return false;
    }

    static CssNamedColor[] BuildNamedColors()
    {
        var colors = new CssNamedColor[CssColorParser.NamedColors.Count];
        int i = 0;
        foreach (var pair in CssColorParser.NamedColors)
            colors[i++] = new CssNamedColor(pair.Key, (uint)pair.Value);
        Array.Sort(colors, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return colors;
    }
}
