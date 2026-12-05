using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS NEXT / OpenHarmony ICU 国际化打包与运行时模式。
/// 与 MSBuild 属性 <c>AwAUIHarmonyOSIcuMode</c>（<c>invariant</c> / <c>system</c> / <c>trimmed</c>）一一对应。
/// </summary>
public enum OhosIcuMode
{
    /// <summary>InvariantGlobalization=true，最小体积但无区域文化格式与拼音排序。</summary>
    Invariant = 0,

    /// <summary>零数据开销系统 ICU 垫片（libicuuc.so / libicui18n.so 转发至 OpenHarmony 系统 libicu.so）。</summary>
    System = 1,

    /// <summary>应用内置裁剪 ICU 数据（配合 trim-icu-data.py 与 awaui-icu-filter.json）。</summary>
    Trimmed = 2,
}

/// <summary>
/// HarmonyOS 运行时 ICU / 本地化能力自检报告（AOT 安全，无反射）。
/// </summary>
public sealed class OhosGlobalizationDiagnostics
{
    public OhosGlobalizationDiagnostics(
        bool isInvariantMode,
        string currentCultureName,
        string sampleZhDate,
        string sampleZhCurrency,
        bool pinyinOrderCorrect,
        string summary)
    {
        IsInvariantMode = isInvariantMode;
        CurrentCultureName = currentCultureName ?? string.Empty;
        SampleZhDate = sampleZhDate ?? string.Empty;
        SampleZhCurrency = sampleZhCurrency ?? string.Empty;
        PinyinOrderCorrect = pinyinOrderCorrect;
        Summary = summary ?? string.Empty;
    }

    /// <summary>当前进程是否运行在 InvariantGlobalization 模式。</summary>
    public bool IsInvariantMode { get; }

    /// <summary>当前线程区域名称（Invariant 下为 <c>iv</c>）。</summary>
    public string CurrentCultureName { get; }

    /// <summary>使用 <c>zh-CN</c> 格式化示例日期（2026-12-05）的结果。</summary>
    public string SampleZhDate { get; }

    /// <summary>使用 <c>zh-CN</c> 格式化示例金额（12345.67）的结果。</summary>
    public string SampleZhCurrency { get; }

    /// <summary>中文拼音排序校验（"阿" &lt; "北" &lt; "长" &lt; "中"）是否通过。</summary>
    public bool PinyinOrderCorrect { get; }

    /// <summary>单行人类可读摘要。</summary>
    public string Summary { get; }

    public override string ToString() => Summary;
}

/// <summary>
/// HarmonyOS NEXT / OpenHarmony 非 InvariantGlobalization 国际化诊断与 ICU 裁剪配置工具。
/// 纯 AOT / Trim 安全，零反射、零第三方依赖。
/// </summary>
public static class OhosGlobalization
{
    static readonly string[] PinyinProbeWords = ["阿", "北", "长", "中"];

    static readonly string[] IcuFeatureTrees =
    [
        "locales_tree",
        "curr_tree",
        "lang_tree",
        "region_tree",
        "zone_tree",
        "coll_tree",
        "brkitr_tree",
    ];

    static volatile int s_isInvariantCache = -1; // -1 = 未探测, 0 = false, 1 = true

    /// <summary>
    /// 检测当前 .NET 运行时是否处于 InvariantGlobalization 模式（结果按进程生命周期缓存，O(1) 读取）。
    /// 同时检查 <c>System.Globalization.Invariant</c> AppContext 开关与 <c>zh-CN</c> 区域回退特征。
    /// </summary>
    public static bool IsInvariantGlobalization
    {
        get
        {
            int cached = s_isInvariantCache;
            if (cached >= 0)
                return cached == 1;

            bool detected = DetectInvariantGlobalization();
            s_isInvariantCache = detected ? 1 : 0;
            return detected;
        }
    }

    static bool DetectInvariantGlobalization()
    {
        if (AppContext.TryGetSwitch("System.Globalization.Invariant", out bool invariantSwitch) && invariantSwitch)
            return true;

        try
        {
            var zhCn = CultureInfo.GetCultureInfo("zh-CN");
            if (string.IsNullOrEmpty(zhCn.Name))
                return true;

            // 在 Invariant 模式下，非 Invariant 区域会回退为通用货币符号 "¤" 与 Invariant 名称
            if (string.Equals(zhCn.NativeName, CultureInfo.InvariantCulture.NativeName, StringComparison.Ordinal)
                && string.Equals(zhCn.NumberFormat.CurrencySymbol, "¤", StringComparison.Ordinal))
            {
                return true;
            }

            return false;
        }
        catch (CultureNotFoundException)
        {
            return true;
        }
    }

    /// <summary>
    /// 采集当前运行时的 ICU 本地化诊断信息：检测 Invariant 状态、zh-CN 日期/货币格式以及中文拼音排序。
    /// </summary>
    public static OhosGlobalizationDiagnostics CollectDiagnostics()
    {
        bool isInvariant = IsInvariantGlobalization;
        string currentCultureName = string.IsNullOrEmpty(CultureInfo.CurrentCulture.Name)
            ? "iv"
            : CultureInfo.CurrentCulture.Name;

        CultureInfo zhCn;
        try
        {
            zhCn = CultureInfo.GetCultureInfo("zh-CN");
        }
        catch (CultureNotFoundException)
        {
            zhCn = CultureInfo.InvariantCulture;
        }

        var sampleDate = new DateTime(2026, 12, 5);
        string sampleZhDate = sampleDate.ToString("D", zhCn);
        string sampleZhCurrency = 12345.67m.ToString("C", zhCn);

        bool pinyinCorrect = true;
        var compareInfo = zhCn.CompareInfo;
        for (int i = 0; i < PinyinProbeWords.Length - 1; i++)
        {
            if (compareInfo.Compare(PinyinProbeWords[i], PinyinProbeWords[i + 1], CompareOptions.None) >= 0)
            {
                pinyinCorrect = false;
                break;
            }
        }

        string modeLabel = isInvariant ? "Invariant" : "ICU";
        string summary =
            $"Mode={modeLabel}; Culture={currentCultureName}; zhDate={sampleZhDate}; zhCurrency={sampleZhCurrency}; Pinyin={(pinyinCorrect ? "OK" : "Fallback")}";

        return new OhosGlobalizationDiagnostics(
            isInvariant,
            currentCultureName,
            sampleZhDate,
            sampleZhCurrency,
            pinyinCorrect,
            summary);
    }

    /// <summary>
    /// 为 ICU4C 数据构建器 / <c>icupkg</c> 生成确定性的 <c>icu-filter.json</c> 配置。
    /// 纯字符串拼接实现，完全兼容 NativeAOT 与 IL Trimming（零反射）。
    /// </summary>
    /// <param name="locales">要保留的区域标签列表（如 <c>["zh-CN", "en-US"]</c>）。</param>
    public static string BuildIcuFilterJson(IReadOnlyList<string> locales)
    {
        ArgumentNullException.ThrowIfNull(locales);

        var expanded = ExpandLocaleAncestors(locales);
        var sb = new StringBuilder(1024);

        sb.Append("{\n");
        sb.Append("  \"localeFilter\": {\n");
        sb.Append("    \"filterType\": \"locale\",\n");
        sb.Append("    \"includelist\": [\n");
        AppendStringArrayItems(sb, expanded, indent: "      ");
        sb.Append("    ]\n");
        sb.Append("  },\n");
        sb.Append("  \"featureFilters\": {\n");

        for (int i = 0; i < IcuFeatureTrees.Length; i++)
        {
            sb.Append("    \"");
            sb.Append(IcuFeatureTrees[i]);
            sb.Append("\": {\n");
            sb.Append("      \"filterType\": \"locale\",\n");
            sb.Append("      \"includelist\": [\n");
            AppendStringArrayItems(sb, expanded, indent: "        ");
            sb.Append("      ]\n");
            sb.Append("    },\n");
        }

        sb.Append("    \"conversion_mappings\": \"exclude\",\n");
        sb.Append("    \"translit\": \"exclude\",\n");
        sb.Append("    \"rbnf_tree\": \"exclude\"\n");
        sb.Append("  }\n");
        sb.Append("}\n");

        return sb.ToString();
    }

    static List<string> ExpandLocaleAncestors(IReadOnlyList<string> locales)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < locales.Count; i++)
        {
            string? raw = locales[i];
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string norm = NormalizeToIcuLocale(raw);
            if (norm.Length == 0 || string.Equals(norm, "root", StringComparison.OrdinalIgnoreCase))
                continue;

            set.Add(norm);

            string[] parts = norm.Split('_', StringSplitOptions.RemoveEmptyEntries);
            for (int len = 1; len < parts.Length; len++)
                set.Add(string.Join('_', parts, 0, len));

            if (TryGetDefaultChineseScript(norm, out string script))
            {
                string lang = parts[0];
                string region = parts[^1];
                set.Add($"{lang}_{script}");
                set.Add($"{lang}_{script}_{region}");
            }

            if (parts.Length > 0 && string.Equals(parts[0], "en", StringComparison.Ordinal))
                set.Add("en_001");
        }

        var sorted = new List<string>(set);
        sorted.Sort(StringComparer.Ordinal);

        var result = new List<string>(sorted.Count + 1) { "root" };
        result.AddRange(sorted);
        return result;
    }

    static string NormalizeToIcuLocale(string tag)
    {
        string trimmed = tag.Trim().Replace('-', '_');
        string[] rawParts = trimmed.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (rawParts.Length == 0)
            return string.Empty;

        var parts = new string[rawParts.Length];
        parts[0] = rawParts[0].ToLowerInvariant();
        for (int i = 1; i < rawParts.Length; i++)
        {
            string p = rawParts[i];
            if (p.Length == 4 && IsAllAsciiLetters(p))
            {
                parts[i] = char.ToUpperInvariant(p[0]) + p.Substring(1).ToLowerInvariant();
            }
            else if (p.Length == 2 && IsAllAsciiLetters(p))
            {
                parts[i] = p.ToUpperInvariant();
            }
            else
            {
                parts[i] = p;
            }
        }

        return string.Join('_', parts);
    }

    static bool IsAllAsciiLetters(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')))
                return false;
        }
        return s.Length > 0;
    }

    static bool TryGetDefaultChineseScript(string icuLocale, out string script)
    {
        switch (icuLocale)
        {
            case "zh_CN":
            case "zh_SG":
            case "zh_MY":
                script = "Hans";
                return true;
            case "zh_TW":
            case "zh_HK":
            case "zh_MO":
                script = "Hant";
                return true;
            default:
                script = string.Empty;
                return false;
        }
    }

    static void AppendStringArrayItems(StringBuilder sb, List<string> items, string indent)
    {
        for (int i = 0; i < items.Count; i++)
        {
            sb.Append(indent);
            sb.Append('"');
            AppendJsonEscaped(sb, items[i]);
            sb.Append('"');
            if (i + 1 < items.Count)
                sb.Append(',');
            sb.Append('\n');
        }
    }

    static void AppendJsonEscaped(StringBuilder sb, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '\b':
                    sb.Append("\\b");
                    break;
                case '\f':
                    sb.Append("\\f");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
    }
}
