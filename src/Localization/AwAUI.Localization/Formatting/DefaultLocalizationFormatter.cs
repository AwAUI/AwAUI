using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AwAUI.Localization;

/// <summary>
/// 默认插值引擎：零反射、单遍解释执行，支持
/// <list type="bullet">
/// <item>位置参数 <c>{0}</c>、命名参数 <c>{name}</c>、.NET 格式说明符 <c>{amount:F2}</c> 与对齐 <c>{0,-8}</c>；</item>
/// <item>ICU 风格复数 <c>{count, plural, offset:1 =0 {无项目} one {# 个项目} other {# 个项目}}</c> 与序数 <c>selectordinal</c>；</item>
/// <item>ICU 风格选择 <c>{gender, select, male {他} female {她} other {TA}}</c>（可任意嵌套）；</item>
/// <item>ICU 类型参数 <c>{n, number}</c>、<c>{n, number, percent}</c>、<c>{d, date, short}</c>、<c>{t, time}</c>，样式也可以是 .NET 格式串；</item>
/// <item>转义：ICU 撇号规则（<c>''</c> 输出单引号，<c>'{'</c> 输出字面量花括号；普通撇号如 <c>don't</c> 原样保留），以及 .NET 风格的 <c>{{</c> / <c>}}</c>。</item>
/// </list>
/// 找不到参数时占位符原样输出（便于发现遗漏的参数），不会抛出异常。派生类可重写 <see cref="FormatValue"/> 与 <see cref="FormatTyped"/> 定制值格式化。
/// </summary>
public class DefaultLocalizationFormatter : LocalizationFormatter
{
    /// <summary>共享实例（无状态、线程安全）。</summary>
    public static DefaultLocalizationFormatter Instance { get; } = new();

    /// <inheritdoc />
    public override string Format(string pattern, CultureInfo culture, in LocalizationArguments arguments)
    {
        if (pattern is null) throw new ArgumentNullException(nameof(pattern));
        culture ??= CultureInfo.InvariantCulture;
        object? hash = arguments.IsPluralBranch ? arguments.PluralCount : null;
        // 快路径：没有任何需要处理的特殊字符时原样返回，零分配
        if (pattern.AsSpan().IndexOfAny('{', '}', '\'') < 0 && (hash is null || pattern.IndexOf('#') < 0))
            return pattern;
        var sb = new StringBuilder(pattern.Length + 16);
        AppendMessage(sb, pattern, 0, pattern.Length, culture, arguments, hash);
        return sb.ToString();
    }

    /// <summary>格式化单个参数值（<c>{x}</c> 或 <c>{x:format}</c>）。默认：<see cref="IFormattable"/> 按文化格式化，null 为空串。</summary>
    protected virtual string FormatValue(object? value, string? format, CultureInfo culture) => value switch
    {
        null => string.Empty,
        string s => s,
        IFormattable f => f.ToString(string.IsNullOrEmpty(format) ? null : format, culture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>
    /// 格式化 ICU 类型参数（<c>{x, number}</c>、<c>{x, date, short}</c> ...）。
    /// 未知类型或自定义样式按 .NET 格式串处理（<c>{x, number, 0.00}</c>）。
    /// </summary>
    protected virtual string FormatTyped(object? value, string type, string? style, CultureInfo culture)
    {
        string? format;
        if (string.Equals(type, "number", StringComparison.OrdinalIgnoreCase))
        {
            format = style?.ToLowerInvariant() switch
            {
                null or "" => "#,##0.###",
                "integer" => "N0",
                "percent" => "P0",
                "currency" => "C",
                _ => style,
            };
        }
        else if (string.Equals(type, "date", StringComparison.OrdinalIgnoreCase))
        {
            format = style?.ToLowerInvariant() switch
            {
                null or "" or "short" or "medium" => "d",
                "long" or "full" => "D",
                _ => style,
            };
        }
        else if (string.Equals(type, "time", StringComparison.OrdinalIgnoreCase))
        {
            format = style?.ToLowerInvariant() switch
            {
                "short" => "t",
                null or "" or "medium" or "long" or "full" => "T",
                _ => style,
            };
        }
        else
        {
            format = style;
        }
        return FormatValue(value, format, culture);
    }

    void AppendMessage(StringBuilder sb, string s, int start, int end, CultureInfo culture, in LocalizationArguments args, object? hash)
    {
        int i = start;
        while (i < end)
        {
            char c = s[i];
            switch (c)
            {
                case '\'':
                    if (i + 1 < end && s[i + 1] == '\'')
                    {
                        sb.Append('\'');
                        i += 2;
                        continue;
                    }
                    if (i + 1 < end && IsQuotable(s[i + 1], hash is not null))
                    {
                        // 引号内是字面量，直到下一个单独的撇号（其中 '' 仍表示一个撇号）
                        i++;
                        while (i < end)
                        {
                            if (s[i] == '\'')
                            {
                                if (i + 1 < end && s[i + 1] == '\'')
                                {
                                    sb.Append('\'');
                                    i += 2;
                                    continue;
                                }
                                i++;
                                break;
                            }
                            sb.Append(s[i]);
                            i++;
                        }
                        continue;
                    }
                    sb.Append('\'');
                    i++;
                    continue;
                case '{':
                    if (i + 1 < end && s[i + 1] == '{')
                    {
                        sb.Append('{');
                        i += 2;
                        continue;
                    }
                    int close = FindClose(s, i, end);
                    if (close < 0)
                    {
                        // 未闭合：剩余部分按字面量输出
                        sb.Append(s, i, end - i);
                        return;
                    }
                    AppendArgument(sb, s, i + 1, close, culture, args, hash);
                    i = close + 1;
                    continue;
                case '}':
                    sb.Append('}');
                    i += i + 1 < end && s[i + 1] == '}' ? 2 : 1;
                    continue;
                case '#' when hash is not null:
                    sb.Append(FormatValue(hash, null, culture));
                    i++;
                    continue;
                default:
                    {
                        // 批量追加普通字符
                        int run = i + 1;
                        while (run < end && s[run] is not ('\'' or '{' or '}' or '#')) run++;
                        sb.Append(s, i, run - i);
                        i = run;
                        continue;
                    }
            }
        }
    }

    static bool IsQuotable(char ch, bool inPlural) => ch is '{' or '}' or '|' || (inPlural && ch == '#');

    /// <summary>从 <paramref name="open"/> 处的 <c>{</c> 找到匹配的 <c>}</c>（跳过引号内的字面量）；找不到返回 -1。</summary>
    static int FindClose(string s, int open, int end)
    {
        int depth = 0;
        for (int j = open; j < end; j++)
        {
            char ch = s[j];
            if (ch == '\'')
            {
                if (j + 1 < end && s[j + 1] == '\'')
                {
                    j++;
                    continue;
                }
                if (j + 1 < end && s[j + 1] is '{' or '}' or '#' or '|')
                {
                    j++;
                    while (j + 1 < end)
                    {
                        j++;
                        if (s[j] == '\'')
                        {
                            if (j + 1 < end && s[j + 1] == '\'')
                            {
                                j++;
                                continue;
                            }
                            break;
                        }
                    }
                }
                continue;
            }
            if (ch == '{') depth++;
            else if (ch == '}' && --depth == 0) return j;
        }
        return -1;
    }

    static int SkipWs(string s, int p, int end)
    {
        while (p < end && char.IsWhiteSpace(s[p])) p++;
        return p;
    }

    void AppendArgument(StringBuilder sb, string s, int start, int end, CultureInfo culture, in LocalizationArguments args, object? hash)
    {
        int p = SkipWs(s, start, end);
        int nameStart = p;
        while (p < end && s[p] != ',' && s[p] != ':' && !char.IsWhiteSpace(s[p])) p++;
        string name = s.Substring(nameStart, p - nameStart);
        p = SkipWs(s, p, end);
        if (name.Length == 0 || !args.TryGetValue(name, out var value))
        {
            AppendRaw(sb, s, start, end);
            return;
        }
        if (p >= end)
        {
            sb.Append(FormatValue(value, null, culture));
            return;
        }
        if (s[p] == ':')
        {
            sb.Append(FormatValue(value, s.Substring(p + 1, end - p - 1), culture));
            return;
        }
        if (s[p] != ',')
        {
            AppendRaw(sb, s, start, end);
            return;
        }
        p = SkipWs(s, p + 1, end);

        // .NET 对齐：{0,-10:F2}
        if (p < end && (char.IsDigit(s[p]) || s[p] == '-'))
        {
            int alignStart = p;
            if (s[p] == '-') p++;
            while (p < end && char.IsDigit(s[p])) p++;
            if (!int.TryParse(s.AsSpan(alignStart, p - alignStart), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int align))
            {
                AppendRaw(sb, s, start, end);
                return;
            }
            p = SkipWs(s, p, end);
            string? fmt = p < end && s[p] == ':' ? s.Substring(p + 1, end - p - 1) : null;
            string text = FormatValue(value, fmt, culture);
            if (align > 0 && text.Length < align) sb.Append(' ', align - text.Length).Append(text);
            else if (align < 0 && text.Length < -align) sb.Append(text).Append(' ', -align - text.Length);
            else sb.Append(text);
            return;
        }

        int typeStart = p;
        while (p < end && char.IsLetter(s[p])) p++;
        string type = s.Substring(typeStart, p - typeStart);
        p = SkipWs(s, p, end);
        int styleStart = p < end && s[p] == ',' ? p + 1 : -1;

        bool ordinal = type.Equals("selectordinal", StringComparison.OrdinalIgnoreCase);
        if (ordinal || type.Equals("plural", StringComparison.OrdinalIgnoreCase))
        {
            if (styleStart < 0) AppendRaw(sb, s, start, end);
            else AppendPlural(sb, s, styleStart, end, value, ordinal ? PluralRuleType.Ordinal : PluralRuleType.Cardinal, culture, args);
            return;
        }
        if (type.Equals("select", StringComparison.OrdinalIgnoreCase))
        {
            if (styleStart < 0) AppendRaw(sb, s, start, end);
            else AppendSelect(sb, s, styleStart, end, value, culture, args, hash);
            return;
        }
        string? style = styleStart < 0 ? null : s.Substring(styleStart, end - styleStart).Trim();
        sb.Append(FormatTyped(value, type, style, culture));
    }

    static void AppendRaw(StringBuilder sb, string s, int start, int end) => sb.Append('{').Append(s, start, end - start).Append('}');

    /// <summary>解析 <c>selector {message} selector {message} ...</c> 分支列表。</summary>
    static List<(string Selector, int Start, int End)> ParseBranches(string s, int p, int end)
    {
        var list = new List<(string, int, int)>();
        while (true)
        {
            p = SkipWs(s, p, end);
            if (p >= end) break;
            int selStart = p;
            while (p < end && s[p] != '{' && !char.IsWhiteSpace(s[p])) p++;
            string selector = s.Substring(selStart, p - selStart);
            p = SkipWs(s, p, end);
            if (p >= end || s[p] != '{') break;
            int close = FindClose(s, p, end);
            if (close < 0) break;
            list.Add((selector, p + 1, close));
            p = close + 1;
        }
        return list;
    }

    void AppendPlural(StringBuilder sb, string s, int p, int end, object? value, PluralRuleType ruleType, CultureInfo culture, in LocalizationArguments args)
    {
        p = SkipWs(s, p, end);
        decimal offset = 0;
        const string OffsetPrefix = "offset:";
        if (end - p > OffsetPrefix.Length && string.CompareOrdinal(s, p, OffsetPrefix, 0, OffsetPrefix.Length) == 0)
        {
            p += OffsetPrefix.Length;
            p = SkipWs(s, p, end);
            int numStart = p;
            while (p < end && !char.IsWhiteSpace(s[p])) p++;
            decimal.TryParse(s.AsSpan(numStart, p - numStart), NumberStyles.Number, CultureInfo.InvariantCulture, out offset);
        }
        var branches = ParseBranches(s, p, end);
        bool numeric = PluralOperands.TryToDecimal(value, out decimal number);

        int chosen = -1;
        if (numeric)
        {
            // 精确匹配 =N 优先（按未减 offset 的原始值）
            for (int b = 0; b < branches.Count && chosen < 0; b++)
            {
                var sel = branches[b].Selector;
                if (sel.Length > 1 && sel[0] == '='
                    && decimal.TryParse(sel.AsSpan(1), NumberStyles.Number, CultureInfo.InvariantCulture, out var exact)
                    && exact == number)
                    chosen = b;
            }
            if (chosen < 0)
            {
                var keyword = PluralRule.For(culture, ruleType).Select(PluralOperands.FromDecimal(number - offset)).ToKeyword();
                chosen = FindBranch(branches, keyword);
            }
        }
        if (chosen < 0) chosen = FindBranch(branches, "other");
        if (chosen < 0) return;

        object? hash = offset == 0 ? value : numeric ? number - offset : value;
        var br = branches[chosen];
        AppendMessage(sb, s, br.Start, br.End, culture, args, hash);
    }

    void AppendSelect(StringBuilder sb, string s, int p, int end, object? value, CultureInfo culture, in LocalizationArguments args, object? hash)
    {
        string key = value switch
        {
            null => "null",
            bool b => b ? "true" : "false",
            string str => str,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
        var branches = ParseBranches(s, p, end);
        int chosen = FindBranch(branches, key);
        if (chosen < 0) chosen = FindBranch(branches, "other");
        if (chosen < 0) return;
        var br = branches[chosen];
        AppendMessage(sb, s, br.Start, br.End, culture, args, hash);
    }

    static int FindBranch(List<(string Selector, int Start, int End)> branches, string selector)
    {
        for (int b = 0; b < branches.Count; b++)
            if (string.Equals(branches[b].Selector, selector, StringComparison.Ordinal)) return b;
        return -1;
    }
}
