using System;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Localization;

/// <summary>
/// 内存翻译来源：按文化保存键值对，适合单元测试、代码内置的默认文案或运行期动态覆盖（插件 / 远程下发后写入）。
/// 写入后自动触发 <see cref="LocalizationSource.Changed"/>，界面随之更新。文化名称大小写不敏感，下划线与连字符等价。
/// </summary>
public sealed class DictionaryLocalizationSource : LocalizationSource
{
    readonly object _gate = new();
    readonly Dictionary<string, LocalizationCatalog> _catalogs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>创建空来源。</summary>
    public DictionaryLocalizationSource() { }

    /// <summary>由「文化 → (键 → 文本)」初始化。</summary>
    public DictionaryLocalizationSource(IEnumerable<KeyValuePair<string, IReadOnlyDictionary<string, string>>> data)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        foreach (var kv in data) AddCore(kv.Key, kv.Value);
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> GetAvailableCultures()
    {
        lock (_gate) return new List<string>(_catalogs.Keys);
    }

    /// <inheritdoc />
    public override LocalizationCatalog? Load(CultureInfo culture)
    {
        if (culture is null) throw new ArgumentNullException(nameof(culture));
        lock (_gate)
        {
            if (!_catalogs.TryGetValue(culture.Name, out var src)) return null;
            // 返回快照：之后的写入不影响已交给管理器的目录
            var copy = new LocalizationCatalog(culture);
            copy.Merge(src);
            return copy;
        }
    }

    /// <summary>写入一条文本（覆盖同名键）并触发变化通知。</summary>
    public DictionaryLocalizationSource Add(string culture, string key, string value)
    {
        lock (_gate) GetOrCreate(culture).Set(key, value);
        RaiseChanged();
        return this;
    }

    /// <summary>批量写入并触发一次变化通知。</summary>
    public DictionaryLocalizationSource Add(string culture, IEnumerable<KeyValuePair<string, string>> entries)
    {
        AddCore(culture, entries);
        RaiseChanged();
        return this;
    }

    /// <summary>写入按 CLDR 类别选择的复数条目（如 <c>("one", "# file"), ("other", "# files")</c>）。</summary>
    public DictionaryLocalizationSource AddPlural(string culture, string key, params (string Selector, string Text)[] forms)
    {
        if (forms is null) throw new ArgumentNullException(nameof(forms));
        var list = new List<KeyValuePair<string, string>>(forms.Length);
        foreach (var (sel, text) in forms) list.Add(new KeyValuePair<string, string>(sel, text));
        lock (_gate) GetOrCreate(culture).Set(key, LocalizationEntry.CreatePlural(list));
        RaiseChanged();
        return this;
    }

    /// <summary>写入整个目录（与已有条目合并，同名键覆盖）。</summary>
    public DictionaryLocalizationSource Add(string culture, LocalizationCatalog catalog)
    {
        if (catalog is null) throw new ArgumentNullException(nameof(catalog));
        lock (_gate) GetOrCreate(culture).Merge(catalog);
        RaiseChanged();
        return this;
    }

    /// <summary>移除一条文本。</summary>
    public bool Remove(string culture, string key)
    {
        bool removed;
        lock (_gate) removed = _catalogs.TryGetValue(NormalizeCultureName(culture), out var c) && c.Remove(key);
        if (removed) RaiseChanged();
        return removed;
    }

    /// <summary>清空全部数据。</summary>
    public void Clear()
    {
        lock (_gate) _catalogs.Clear();
        RaiseChanged();
    }

    void AddCore(string culture, IEnumerable<KeyValuePair<string, string>> entries)
    {
        if (entries is null) throw new ArgumentNullException(nameof(entries));
        lock (_gate)
        {
            var c = GetOrCreate(culture);
            foreach (var kv in entries) c.Set(kv.Key, kv.Value);
        }
    }

    LocalizationCatalog GetOrCreate(string culture)
    {
        string name = NormalizeCultureName(culture);
        if (!_catalogs.TryGetValue(name, out var c))
        {
            c = new LocalizationCatalog();
            _catalogs[name] = c;
        }
        return c;
    }
}
