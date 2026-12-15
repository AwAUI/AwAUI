using System;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Localization;

/// <summary>复数规则的种类。</summary>
public enum PluralRuleType
{
    /// <summary>基数（“1 个文件 / 2 个文件”），对应 ICU <c>plural</c>。</summary>
    Cardinal = 0,

    /// <summary>序数（“1st / 2nd / 3rd”），对应 ICU <c>selectordinal</c>。</summary>
    Ordinal = 1,
}

/// <summary>
/// 复数规则（抽象基类，开放扩展）：把数值操作数映射到 <see cref="PluralCategory"/>。
/// <para>
/// 内置一张精简的 CLDR 规则表，覆盖常用语言（中 / 日 / 韩 / 泰 / 越 / 印尼等无复数语言，英 / 德 / 荷 / 北欧，
/// 法 / 西 / 意 / 葡，俄 / 乌 / 白俄 / 波兰 / 捷克 / 斯洛伐克 / 克罗地亚 / 塞尔维亚，阿拉伯，希伯来，印地 / 波斯 / 孟加拉，
/// 罗马尼亚，土耳其 / 希腊 / 匈牙利等）；未知语言回退为 <c>one: i = 1 and v = 0</c>（与英语相同）。
/// 应用可用 <see cref="Register"/> 覆盖或补充任意语言 / 区域。
/// </para>
/// </summary>
public abstract class PluralRule
{
    static readonly object s_gate = new();
    static readonly Dictionary<string, PluralRule> s_customCardinal = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, PluralRule> s_customOrdinal = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>选择复数类别。</summary>
    public abstract PluralCategory Select(in PluralOperands operands);

    /// <summary>便捷重载：按十进制数选择类别。</summary>
    public PluralCategory Select(decimal value) => Select(PluralOperands.FromDecimal(value));

    /// <summary>由委托创建规则（便于注册自定义语言）。</summary>
    public static PluralRule Create(Func<PluralOperands, PluralCategory> select) =>
        new DelegatePluralRule(select ?? throw new ArgumentNullException(nameof(select)));

    /// <summary>
    /// 注册（或覆盖）某语言 / 区域的规则。<paramref name="cultureName"/> 可以是语言（<c>"pt"</c>）或完整区域名（<c>"pt-PT"</c>），
    /// 查找时先匹配完整名称再匹配语言。
    /// </summary>
    public static void Register(string cultureName, PluralRule rule, PluralRuleType type = PluralRuleType.Cardinal)
    {
        if (cultureName is null) throw new ArgumentNullException(nameof(cultureName));
        if (rule is null) throw new ArgumentNullException(nameof(rule));
        lock (s_gate)
        {
            (type == PluralRuleType.Ordinal ? s_customOrdinal : s_customCardinal)[cultureName.Replace('_', '-')] = rule;
        }
    }

    /// <summary>取得某文化的复数规则（先查注册表，再查内置 CLDR 表）。</summary>
    public static PluralRule For(CultureInfo culture, PluralRuleType type = PluralRuleType.Cardinal)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        return For(culture.Name, type);
    }

    /// <summary>按文化名称取得复数规则（<c>"zh-Hans-CN"</c>、<c>"pt_PT"</c> 等）。</summary>
    public static PluralRule For(string cultureName, PluralRuleType type = PluralRuleType.Cardinal)
    {
        cultureName = (cultureName ?? string.Empty).Replace('_', '-');
        string lang = LanguageOf(cultureName);
        var custom = type == PluralRuleType.Ordinal ? s_customOrdinal : s_customCardinal;
        lock (s_gate)
        {
            if (custom.Count > 0)
            {
                if (custom.TryGetValue(cultureName, out var r)) return r;
                if (custom.TryGetValue(lang, out r)) return r;
            }
        }
        return type == PluralRuleType.Ordinal ? BuiltInOrdinal(lang) : BuiltInCardinal(cultureName, lang);
    }

    internal static string LanguageOf(string cultureName)
    {
        int dash = cultureName.IndexOf('-');
        return (dash < 0 ? cultureName : cultureName.Substring(0, dash)).ToLowerInvariant();
    }

    // ---- 内置 CLDR 规则（cldr/common/supplemental/plurals.xml、ordinals.xml 的精简子集） ----

    static readonly PluralRule s_otherOnly = Create(static _ => PluralCategory.Other);

    // one: i = 1 and v = 0
    static readonly PluralRule s_oneIntegerOne = Create(static o => o.I == 1 && o.V == 0 ? PluralCategory.One : PluralCategory.Other);

    // one: n = 1
    static readonly PluralRule s_oneExactlyOne = Create(static o => o.N == 1m ? PluralCategory.One : PluralCategory.Other);

    // one: i = 0,1
    static readonly PluralRule s_oneZeroOrOne = Create(static o => o.I is 0 or 1 ? PluralCategory.One : PluralCategory.Other);

    // one: i = 0 or n = 1
    static readonly PluralRule s_oneIndic = Create(static o => o.I == 0 || o.N == 1m ? PluralCategory.One : PluralCategory.Other);

    // 法语：one: i = 0,1；many: e = 0 and i != 0 and i % 1000000 = 0 and v = 0
    static readonly PluralRule s_french = Create(static o =>
        o.I is 0 or 1 ? PluralCategory.One
        : IsMillionMultiple(o) ? PluralCategory.Many
        : PluralCategory.Other);

    // 西班牙语 / 意大利语：one: n = 1（意大利语为 i = 1 and v = 0）；many 同法语
    static readonly PluralRule s_spanish = Create(static o =>
        o.N == 1m ? PluralCategory.One
        : IsMillionMultiple(o) ? PluralCategory.Many
        : PluralCategory.Other);

    static readonly PluralRule s_italian = Create(static o =>
        o.I == 1 && o.V == 0 ? PluralCategory.One
        : IsMillionMultiple(o) ? PluralCategory.Many
        : PluralCategory.Other);

    // 葡萄牙语（巴西）：one: i = 0..1；葡萄牙：one: i = 1 and v = 0；many 同法语
    static readonly PluralRule s_portuguese = Create(static o =>
        o.I is 0 or 1 ? PluralCategory.One
        : IsMillionMultiple(o) ? PluralCategory.Many
        : PluralCategory.Other);

    static readonly PluralRule s_portuguesePortugal = s_italian;

    // 俄语 / 乌克兰语 / 白俄罗斯语（东斯拉夫）
    static readonly PluralRule s_eastSlavic = Create(static o =>
    {
        if (o.V != 0) return PluralCategory.Other;
        long m10 = o.I % 10, m100 = o.I % 100;
        if (m10 == 1 && m100 != 11) return PluralCategory.One;
        if (m10 is >= 2 and <= 4 && m100 is not (>= 12 and <= 14)) return PluralCategory.Few;
        return PluralCategory.Many;
    });

    // 波兰语
    static readonly PluralRule s_polish = Create(static o =>
    {
        if (o.I == 1 && o.V == 0) return PluralCategory.One;
        if (o.V != 0) return PluralCategory.Other;
        long m10 = o.I % 10, m100 = o.I % 100;
        if (m10 is >= 2 and <= 4 && m100 is not (>= 12 and <= 14)) return PluralCategory.Few;
        return PluralCategory.Many;
    });

    // 捷克语 / 斯洛伐克语
    static readonly PluralRule s_czech = Create(static o =>
    {
        if (o.V != 0) return PluralCategory.Many;
        if (o.I == 1) return PluralCategory.One;
        if (o.I is >= 2 and <= 4) return PluralCategory.Few;
        return PluralCategory.Other;
    });

    // 克罗地亚语 / 塞尔维亚语 / 波斯尼亚语
    static readonly PluralRule s_bcs = Create(static o =>
    {
        long i10 = o.I % 10, i100 = o.I % 100, f10 = o.F % 10, f100 = o.F % 100;
        if ((o.V == 0 && i10 == 1 && i100 != 11) || (f10 == 1 && f100 != 11)) return PluralCategory.One;
        if ((o.V == 0 && i10 is >= 2 and <= 4 && i100 is not (>= 12 and <= 14))
            || (f10 is >= 2 and <= 4 && f100 is not (>= 12 and <= 14)))
            return PluralCategory.Few;
        return PluralCategory.Other;
    });

    // 阿拉伯语
    static readonly PluralRule s_arabic = Create(static o =>
    {
        if (o.N == 0m) return PluralCategory.Zero;
        if (o.N == 1m) return PluralCategory.One;
        if (o.N == 2m) return PluralCategory.Two;
        if (o.V == 0)
        {
            long m100 = o.I % 100;
            if (m100 is >= 3 and <= 10) return PluralCategory.Few;
            if (m100 is >= 11 and <= 99) return PluralCategory.Many;
        }
        return PluralCategory.Other;
    });

    // 希伯来语：one: i = 1 and v = 0 or i = 0 and v != 0；two: i = 2 and v = 0
    static readonly PluralRule s_hebrew = Create(static o =>
        (o.I == 1 && o.V == 0) || (o.I == 0 && o.V != 0) ? PluralCategory.One
        : o.I == 2 && o.V == 0 ? PluralCategory.Two
        : PluralCategory.Other);

    // 罗马尼亚语：one: i = 1 and v = 0；few: v != 0 or n = 0 or n != 1 and n % 100 = 1..19
    static readonly PluralRule s_romanian = Create(static o =>
    {
        if (o.I == 1 && o.V == 0) return PluralCategory.One;
        if (o.V != 0 || o.N == 0m) return PluralCategory.Few;
        long m100 = o.I % 100;
        return m100 is >= 1 and <= 19 ? PluralCategory.Few : PluralCategory.Other;
    });

    // 立陶宛语
    static readonly PluralRule s_lithuanian = Create(static o =>
    {
        if (o.F != 0) return PluralCategory.Many;
        long m10 = o.I % 10, m100 = o.I % 100;
        if (m10 == 1 && m100 is not (>= 11 and <= 19)) return PluralCategory.One;
        if (m10 is >= 2 and <= 9 && m100 is not (>= 11 and <= 19)) return PluralCategory.Few;
        return PluralCategory.Other;
    });

    // 拉脱维亚语（简化：只处理整数）
    static readonly PluralRule s_latvian = Create(static o =>
    {
        long m10 = o.I % 10, m100 = o.I % 100;
        if (o.V == 0 && (m10 == 0 || m100 is >= 11 and <= 19)) return PluralCategory.Zero;
        if (o.V == 0 && m10 == 1 && m100 != 11) return PluralCategory.One;
        return PluralCategory.Other;
    });

    // 斯洛文尼亚语
    static readonly PluralRule s_slovenian = Create(static o =>
    {
        if (o.V != 0) return PluralCategory.Few;
        long m100 = o.I % 100;
        if (m100 == 1) return PluralCategory.One;
        if (m100 == 2) return PluralCategory.Two;
        if (m100 is 3 or 4) return PluralCategory.Few;
        return PluralCategory.Other;
    });

    // 英语序数：one: n % 10 = 1 and n % 100 != 11；two: n % 10 = 2 and n % 100 != 12；few: n % 10 = 3 and n % 100 != 13
    static readonly PluralRule s_englishOrdinal = Create(static o =>
    {
        if (o.V != 0) return PluralCategory.Other;
        long m10 = o.I % 10, m100 = o.I % 100;
        if (m10 == 1 && m100 != 11) return PluralCategory.One;
        if (m10 == 2 && m100 != 12) return PluralCategory.Two;
        if (m10 == 3 && m100 != 13) return PluralCategory.Few;
        return PluralCategory.Other;
    });

    // 法语序数：one: n = 1
    static readonly PluralRule s_frenchOrdinal = s_oneExactlyOne;

    static bool IsMillionMultiple(in PluralOperands o) => o.V == 0 && o.I != 0 && o.I % 1_000_000 == 0;

    static PluralRule BuiltInCardinal(string cultureName, string lang)
    {
        switch (lang)
        {
            // 无复数变化的语言
            case "zh" or "ja" or "ko" or "th" or "vi" or "id" or "ms" or "lo" or "my" or "km" or "yue" or "bo" or "dz" or "jv" or "su" or "yo" or "ig" or "sg" or "to" or "wuu":
                return s_otherOnly;
            // one: i = 1 and v = 0
            case "en" or "de" or "nl" or "sv" or "fi" or "et" or "ca" or "gl" or "ur" or "sw" or "fy" or "ia" or "io" or "ji" or "yi" or "sc" or "lij":
                return s_oneIntegerOne;
            case "it":
                return s_italian;
            // one: n = 1
            case "tr" or "el" or "hu" or "bg" or "nb" or "no" or "nn" or "da" or "ka" or "kk" or "az" or "sq" or "uz" or "ky" or "mn" or "ta" or "te" or "ml" or "ne" or "eu" or "af" or "ps" or "so" or "tk" or "ug" or "ha" or "om" or "or" or "fo" or "lb" or "rm" or "xh" or "ee":
                return s_oneExactlyOne;
            case "es":
                return s_spanish;
            case "fr":
                return s_french;
            case "pt":
                return string.Equals(cultureName, "pt-PT", StringComparison.OrdinalIgnoreCase) ? s_portuguesePortugal : s_portuguese;
            case "hy" or "ff" or "kab":
                return s_oneZeroOrOne;
            // one: i = 0 or n = 1
            case "hi" or "bn" or "fa" or "gu" or "kn" or "mr" or "zu" or "am" or "as" or "pcm":
                return s_oneIndic;
            case "ru" or "uk" or "be":
                return s_eastSlavic;
            case "pl":
                return s_polish;
            case "cs" or "sk":
                return s_czech;
            case "hr" or "sr" or "bs" or "sh":
                return s_bcs;
            case "ar" or "ars":
                return s_arabic;
            case "he" or "iw":
                return s_hebrew;
            case "ro" or "mo":
                return s_romanian;
            case "lt":
                return s_lithuanian;
            case "lv":
                return s_latvian;
            case "sl":
                return s_slovenian;
            // 不变文化（""）与未知语言：按英语规则
            default:
                return s_oneIntegerOne;
        }
    }

    static PluralRule BuiltInOrdinal(string lang) => lang switch
    {
        "en" or "" => s_englishOrdinal,
        "fr" or "ms" or "vi" or "ga" or "hy" or "fil" or "ro" => s_frenchOrdinal,
        _ => s_otherOnly,
    };

    sealed class DelegatePluralRule : PluralRule
    {
        readonly Func<PluralOperands, PluralCategory> _select;

        public DelegatePluralRule(Func<PluralOperands, PluralCategory> select) => _select = select;

        public override PluralCategory Select(in PluralOperands operands) => _select(operands);
    }
}
