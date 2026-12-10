using System;
using System.Collections.Generic;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.Css.Introspection;

/// <summary>
/// IDE 用的值补全与取值校验。<see cref="Complete"/> 完全基于 <see cref="CssPropertyRegistry"/> 的静态元数据；
/// <see cref="IsValid"/> 优先用元数据回答，无法判断时复用现有解析器（<c>PropertyParsers</c>），
/// 且对 <c>var()</c> 或引擎无法确定的属性返回 true（宁可放过，不误报错误）。
/// </summary>
public static class CssValueIntrospection
{
    static readonly string[] s_globalKeywords = { "inherit", "initial", "unset", "revert", "revert-layer" };
    static readonly string[] s_userFunctions = { "var(" };
    static readonly string[] s_colorKeywords = { "transparent", "currentcolor" };
    static readonly string[] s_mathFunctions = { "calc(", "min(", "max(", "clamp(" };

    static readonly string[] s_colorFunctions =
    {
        "rgb(", "rgba(", "hsl(", "hsla(", "hwb(", "lab(", "lch(", "oklab(", "oklch(", "color(", "color-mix(", "light-dark(",
    };

    static readonly string[] s_easingFunctions = { "cubic-bezier(", "steps(", "linear(" };

    static readonly string[] s_transformFunctions =
    {
        "translate(", "translatex(", "translatey(", "translate3d(", "rotate(", "rotatex(", "rotatey(", "rotatez(",
        "scale(", "scalex(", "scaley(", "skew(", "skewx(", "skewy(", "matrix(", "matrix3d(", "perspective(",
    };

    static readonly string[] s_gridFunctions = { "minmax(", "repeat(", "fit-content(" };

    static readonly string[] s_imageFunctions =
    {
        "url(", "image-set(", "linear-gradient(", "radial-gradient(", "conic-gradient(", "repeating-linear-gradient(",
        "repeating-radial-gradient(", "repeating-conic-gradient(",
    };

    static readonly string[] s_contentFunctions = { "counter(", "counters(", "attr(" };

    /// <summary>CSS 全局关键字（任何属性都接受）。</summary>
    public static ReadOnlySpan<string> GlobalKeywords => s_globalKeywords;

    /// <summary>
    /// 按属性元数据补全值：返回以 <paramref name="prefix"/> 开头的候选（ASCII 大小写不敏感）。
    /// 未知属性、空前缀含多段值或无法补全时返回空数组。返回值可直接插入编辑器。
    /// </summary>
    public static string[] Complete(string propertyName, string prefix)
    {
        if (propertyName is null) throw new ArgumentNullException(nameof(propertyName));
        if (!CssPropertyRegistry.TryGet(propertyName, out var metadata)) return Array.Empty<string>();
        prefix = (prefix ?? string.Empty).TrimStart();
        // 只补全单值：出现空白或函数括号后半段时不猜测
        foreach (var c in prefix)
            if (char.IsWhiteSpace(c) || c is '(' or ')' or ',') return Array.Empty<string>();

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(ReadOnlySpan<string> candidates)
        {
            foreach (var candidate in candidates)
                if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && seen.Add(candidate))
                    result.Add(candidate);
        }

        Add(metadata.Keywords);
        Add(s_globalKeywords);
        if (metadata.AcceptsVar) Add(s_userFunctions);

        switch (metadata.Kind)
        {
            case CssValueKind.Color:
                foreach (var color in CssPropertyRegistry.NamedColors)
                    if (color.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && seen.Add(color.Name))
                        result.Add(color.Name);
                Add(s_colorKeywords);
                Add(s_colorFunctions);
                break;
            case CssValueKind.Length:
            case CssValueKind.Number:
            case CssValueKind.Integer:
            case CssValueKind.Position:
            case CssValueKind.Ratio:
            case CssValueKind.Time:
                Add(s_mathFunctions);
                break;
            case CssValueKind.Easing:
                Add(s_easingFunctions);
                Add(s_mathFunctions);
                break;
            case CssValueKind.Transform:
                Add(s_transformFunctions);
                Add(s_mathFunctions);
                break;
            case CssValueKind.Grid:
                Add(s_gridFunctions);
                Add(s_mathFunctions);
                break;
            case CssValueKind.Image:
                Add(s_imageFunctions);
                break;
            case CssValueKind.Content:
                Add(s_contentFunctions);
                break;
        }
        return result.ToArray();
    }

    /// <summary>
    /// 校验某个属性是否接受给定的值。未知属性返回 false；<c>var()</c>、无法由元数据/引擎判定的值返回 true。
    /// </summary>
    public static bool IsValid(string propertyName, string value)
    {
        if (propertyName is null) throw new ArgumentNullException(nameof(propertyName));
        if (!CssPropertyRegistry.TryGet(propertyName, out var metadata)) return false;
        if (value is null) return false;
        var text = value.Trim();
        if (text.Length == 0) return false;

        foreach (var global in s_globalKeywords)
            if (string.Equals(global, text, StringComparison.OrdinalIgnoreCase)) return true;

        foreach (var keyword in metadata.Keywords)
            if (string.Equals(keyword, text, StringComparison.OrdinalIgnoreCase)) return true;

        // var() 的替换值只有在级联时才可知，元数据能确定存在，按“未知即通过”处理
        if (metadata.AcceptsVar && text.Contains("var(", StringComparison.OrdinalIgnoreCase)) return true;

        if (TryParseWithEngine(metadata, text, out var valid)) return valid;
        return metadata.Kind is CssValueKind.Raw or CssValueKind.Unknown;
    }

    /// <summary>用现有解析器判定；返回 false 表示引擎无法给出结论（而不是“无效”）。</summary>
    static bool TryParseWithEngine(CssPropertyMetadata metadata, string text, out bool valid)
    {
        valid = false;
        try
        {
            var componentValues = CssComponentValue.ParseList(text);
            if (componentValues.Count == 0) return true;
            var property = CssProperties.Get(metadata.Id);
            if (property.IsShorthand)
            {
                valid = PropertyParsers.ParseShorthand(property.Id, componentValues, new List<PropertyValue>());
                return true;
            }
            valid = PropertyParsers.ParseLonghand(property.Id, componentValues) is not null;
            return true;
        }
        catch
        {
            // 解析器对畸形输入抛出异常时视为无法判定
            return false;
        }
    }
}
