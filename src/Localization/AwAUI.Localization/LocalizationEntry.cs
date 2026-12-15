using System;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Localization;

/// <summary>
/// 目录中的一条翻译：普通文本，或复数文本（按 CLDR 类别 / 精确数值 <c>=N</c> 选择，或按 gettext 风格的序号选择）。
/// 文本本身是格式化模板，由 <see cref="LocalizationFormatter"/> 插值。
/// </summary>
public sealed class LocalizationEntry
{
    readonly IReadOnlyDictionary<string, string>? _forms;
    readonly IReadOnlyList<string>? _indexedForms;
    readonly Func<long, int>? _indexSelector;

    /// <summary>创建普通文本条目。</summary>
    public LocalizationEntry(string value)
    {
        Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    LocalizationEntry(string value, IReadOnlyDictionary<string, string>? forms, IReadOnlyList<string>? indexed, Func<long, int>? selector)
    {
        Value = value;
        _forms = forms;
        _indexedForms = indexed;
        _indexSelector = selector;
    }

    /// <summary>
    /// 默认文本：普通条目为其文本；按类别的复数条目为 <c>other</c> 形式；按序号的复数条目为第 0 个形式（与 gettext 一致）。
    /// 不带数量调用 <see cref="LocalizationManager.T(string)"/> 时使用它。
    /// </summary>
    public string Value { get; }

    /// <summary>是否为复数条目。</summary>
    public bool IsPlural => _forms is not null || _indexedForms is not null;

    /// <summary>按类别的复数形式（键为 <c>zero/one/two/few/many/other</c> 或 <c>=N</c>）；非此类条目为 null。</summary>
    public IReadOnlyDictionary<string, string>? PluralForms => _forms;

    /// <summary>按序号的复数形式（gettext <c>msgstr[n]</c>）；非此类条目为 null。</summary>
    public IReadOnlyList<string>? IndexedPluralForms => _indexedForms;

    /// <summary>
    /// 创建按 CLDR 类别选择的复数条目。<paramref name="forms"/> 的键为 <c>zero/one/two/few/many/other</c>（大小写不敏感）
    /// 或精确数值 <c>=0</c>、<c>=1</c> ...；建议始终提供 <c>other</c>。
    /// </summary>
    public static LocalizationEntry CreatePlural(IEnumerable<KeyValuePair<string, string>> forms)
    {
        if (forms is null) throw new ArgumentNullException(nameof(forms));
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in forms)
        {
            if (kv.Key is null || kv.Value is null) continue;
            map[kv.Key.Trim()] = kv.Value;
        }
        if (map.Count == 0) throw new ArgumentException("复数条目至少需要一个形式。", nameof(forms));
        string value = map.TryGetValue("other", out var other) ? other : FirstValue(map);
        return new LocalizationEntry(value, map, null, null);
    }

    /// <summary>
    /// 创建按序号选择的复数条目（gettext 风格）：<paramref name="indexSelector"/> 把整数数量映射为 <paramref name="forms"/> 的下标
    /// （通常来自 PO 头部的 <c>Plural-Forms</c> 表达式）。为 null 时按 CLDR 类别在 <paramref name="forms"/> 中的序号近似选择。
    /// </summary>
    public static LocalizationEntry CreateIndexedPlural(IReadOnlyList<string> forms, Func<long, int>? indexSelector)
    {
        if (forms is null) throw new ArgumentNullException(nameof(forms));
        if (forms.Count == 0) throw new ArgumentException("复数条目至少需要一个形式。", nameof(forms));
        return new LocalizationEntry(forms[0], null, forms, indexSelector);
    }

    /// <summary>
    /// 按数量选择文本：按类别的条目先匹配精确值 <c>=N</c>，再按 <paramref name="culture"/> 的 CLDR 规则匹配类别，最后回退 <c>other</c>；
    /// 按序号的条目调用序号选择器（越界时取最后一个形式）。普通条目直接返回 <see cref="Value"/>。
    /// </summary>
    public string SelectForm(in PluralOperands count, CultureInfo culture)
    {
        if (_forms is { } forms)
        {
            if (forms.Count > 0 && count.IsInteger && count.N <= long.MaxValue)
            {
                // 精确匹配 =N（只对整数生效，与 ICU 一致按原始值比较）
                foreach (var kv in forms)
                {
                    var k = kv.Key;
                    if (k.Length > 1 && k[0] == '='
                        && decimal.TryParse(k.AsSpan(1), NumberStyles.Number, CultureInfo.InvariantCulture, out var exact)
                        && exact == count.N)
                        return kv.Value;
                }
            }
            var category = PluralRule.For(culture ?? CultureInfo.InvariantCulture).Select(count);
            if (forms.TryGetValue(category.ToKeyword(), out var text)) return text;
            if (forms.TryGetValue("other", out text)) return text;
            return Value;
        }
        if (_indexedForms is { } indexed)
        {
            int index;
            if (_indexSelector is { } selector)
            {
                index = selector(count.I);
            }
            else
            {
                // 没有显式序号规则：把 CLDR 类别按出现顺序映射到序号（one → 0、other → 最后）
                var cat = PluralRule.For(culture ?? CultureInfo.InvariantCulture).Select(count);
                index = cat switch
                {
                    PluralCategory.Zero => 0,
                    PluralCategory.One => 0,
                    PluralCategory.Two => 1,
                    PluralCategory.Few => 1,
                    PluralCategory.Many => 2,
                    _ => indexed.Count - 1,
                };
            }
            if (index < 0) index = 0;
            if (index >= indexed.Count) index = indexed.Count - 1;
            return indexed[index];
        }
        return Value;
    }

    static string FirstValue(Dictionary<string, string> map)
    {
        foreach (var kv in map) return kv.Value;
        return string.Empty;
    }

    /// <inheritdoc />
    public override string ToString() => Value;
}
