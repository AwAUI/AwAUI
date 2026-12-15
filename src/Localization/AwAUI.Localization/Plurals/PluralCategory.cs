using System;
using System.Globalization;

namespace AwAUI.Localization;

/// <summary>CLDR 复数类别（Unicode TR35 Plural Rules）。</summary>
public enum PluralCategory
{
    /// <summary><c>zero</c>：如阿拉伯语的 0。</summary>
    Zero = 0,

    /// <summary><c>one</c>：单数（英语的 1、法语的 0 与 1）。</summary>
    One = 1,

    /// <summary><c>two</c>：双数（阿拉伯语、希伯来语）。</summary>
    Two = 2,

    /// <summary><c>few</c>：少数（俄语的 2–4、阿拉伯语的 3–10）。</summary>
    Few = 3,

    /// <summary><c>many</c>：多数（俄语的 5–20、法语的百万整数）。</summary>
    Many = 4,

    /// <summary><c>other</c>：其余所有情形，每种语言都必须提供。</summary>
    Other = 5,
}

/// <summary>复数类别与 CLDR / ICU 关键字（<c>zero</c>、<c>one</c> ...）之间的转换。</summary>
public static class PluralCategoryNames
{
    /// <summary>返回类别的 CLDR 关键字（小写）。</summary>
    public static string ToKeyword(this PluralCategory category) => category switch
    {
        PluralCategory.Zero => "zero",
        PluralCategory.One => "one",
        PluralCategory.Two => "two",
        PluralCategory.Few => "few",
        PluralCategory.Many => "many",
        _ => "other",
    };

    /// <summary>解析 CLDR 关键字（大小写不敏感）；不是复数关键字时返回 false。</summary>
    public static bool TryParse(string? keyword, out PluralCategory category)
    {
        switch (keyword?.Trim().ToLowerInvariant())
        {
            case "zero": category = PluralCategory.Zero; return true;
            case "one": category = PluralCategory.One; return true;
            case "two": category = PluralCategory.Two; return true;
            case "few": category = PluralCategory.Few; return true;
            case "many": category = PluralCategory.Many; return true;
            case "other": category = PluralCategory.Other; return true;
            default: category = PluralCategory.Other; return false;
        }
    }

    /// <summary>
    /// 判断 <paramref name="selector"/> 是否是合法的复数分支选择器：CLDR 关键字或精确匹配 <c>=N</c>（N 为数字）。
    /// 格式包用它识别「复数对象」（例如 JSON 中 <c>{"one": "...", "other": "..."}</c>）。
    /// </summary>
    public static bool IsPluralSelector(string? selector)
    {
        if (string.IsNullOrEmpty(selector)) return false;
        if (selector![0] == '=')
            return decimal.TryParse(selector.AsSpan(1), NumberStyles.Number, CultureInfo.InvariantCulture, out _);
        return TryParse(selector, out _);
    }
}
