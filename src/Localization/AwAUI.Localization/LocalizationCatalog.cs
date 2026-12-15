using System;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Localization;

/// <summary>
/// 一种文化的翻译目录：键 → <see cref="LocalizationEntry"/>。由 <see cref="LocalizationSource.Load"/> 产出，
/// 也可由用户直接构造。键大小写敏感（与 JSON / XML / PO 一致）。
/// <para>
/// 带上下文的键（gettext <c>msgctxt</c>）用 <see cref="ComposeKey"/> 组合为 <c>context + '\u0004' + key</c>，与 GNU gettext 的内部约定相同。
/// </para>
/// <para>线程：目录在构建完成并交给 <see cref="LocalizationManager"/> 后视为只读；并发读取安全，不应再写入。</para>
/// </summary>
public sealed class LocalizationCatalog
{
    /// <summary>上下文与键之间的分隔符（U+0004，GNU gettext 约定）。</summary>
    public const char ContextSeparator = '\u0004';

    readonly Dictionary<string, LocalizationEntry> _entries;

    /// <summary>创建空目录。</summary>
    public LocalizationCatalog(CultureInfo? culture = null)
    {
        Culture = culture;
        _entries = new Dictionary<string, LocalizationEntry>(StringComparer.Ordinal);
    }

    /// <summary>由键值对创建目录。</summary>
    public LocalizationCatalog(CultureInfo? culture, IEnumerable<KeyValuePair<string, string>> entries) : this(culture)
    {
        if (entries is null) throw new ArgumentNullException(nameof(entries));
        foreach (var kv in entries) Set(kv.Key, kv.Value);
    }

    /// <summary>目录所属文化（可为 null，表示由加载它的文化决定）。</summary>
    public CultureInfo? Culture { get; set; }

    /// <summary>条目数量。</summary>
    public int Count => _entries.Count;

    /// <summary>所有键。</summary>
    public IEnumerable<string> Keys => _entries.Keys;

    /// <summary>所有条目。</summary>
    public IEnumerable<KeyValuePair<string, LocalizationEntry>> Entries => _entries;

    /// <summary>组合带上下文的键；<paramref name="context"/> 为空时返回 <paramref name="key"/> 本身。</summary>
    public static string ComposeKey(string? context, string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        return string.IsNullOrEmpty(context) ? key : context + ContextSeparator + key;
    }

    /// <summary>写入（覆盖）普通文本条目。</summary>
    public void Set(string key, string value)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        _entries[key] = new LocalizationEntry(value);
    }

    /// <summary>写入（覆盖）任意条目。</summary>
    public void Set(string key, LocalizationEntry entry)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        _entries[key] = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    /// <summary>写入按 CLDR 类别选择的复数条目（键为 <c>one/other/=0</c> 等）。</summary>
    public void SetPlural(string key, IEnumerable<KeyValuePair<string, string>> forms) =>
        Set(key, LocalizationEntry.CreatePlural(forms));

    /// <summary>移除条目。</summary>
    public bool Remove(string key) => _entries.Remove(key);

    /// <summary>是否包含键。</summary>
    public bool ContainsKey(string key) => _entries.ContainsKey(key);

    /// <summary>读取条目。</summary>
    public bool TryGetEntry(string key, out LocalizationEntry entry)
    {
        if (key is not null && _entries.TryGetValue(key, out var e))
        {
            entry = e;
            return true;
        }
        entry = null!;
        return false;
    }

    /// <summary>读取条目的默认文本（复数条目返回 <see cref="LocalizationEntry.Value"/>）。</summary>
    public bool TryGetValue(string key, out string value)
    {
        if (TryGetEntry(key, out var e))
        {
            value = e.Value;
            return true;
        }
        value = null!;
        return false;
    }

    /// <summary>把 <paramref name="other"/> 的全部条目合并进来；同名键由 <paramref name="other"/> 覆盖。</summary>
    public void Merge(LocalizationCatalog other)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        foreach (var kv in other._entries) _entries[kv.Key] = kv.Value;
    }
}
