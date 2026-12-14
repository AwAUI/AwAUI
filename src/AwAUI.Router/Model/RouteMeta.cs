using System;
using System.Collections;
using System.Collections.Generic;

namespace AwAUI.Router;

/// <summary>
/// 路由自定义元数据：用于携带页面标题、图标、登录鉴权标记以及任意自定义键值。
/// 支持沿匹配链（父布局 → 子页面）合并，子路由的字段优先覆盖父路由。
/// </summary>
public sealed class RouteMeta : IReadOnlyDictionary<string, object?>
{
    /// <summary>空元数据。</summary>
    public static RouteMeta Empty { get; } = new();

    readonly Dictionary<string, object?> _extra;

    /// <summary>创建路由元数据。</summary>
    public RouteMeta() => _extra = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    internal RouteMeta(string? title, string? icon, bool? requiresAuth, Dictionary<string, object?> extra)
    {
        Title = title;
        Icon = icon;
        RequiresAuth = requiresAuth;
        _extra = extra;
    }

    /// <summary>页面标题。</summary>
    public string? Title { get; init; }

    /// <summary>页面图标名称或标识。</summary>
    public string? Icon { get; init; }

    /// <summary>是否要求登录鉴权（null 表示未显式指定，可继承父级布局）。</summary>
    public bool? RequiresAuth { get; init; }

    /// <summary>自定义扩展键值，用于权限角色、面包屑、埋点标记等。</summary>
    public object? this[string key]
    {
        get => _extra[key];
        init => _extra[key] = value;
    }

    /// <summary>链式写入或覆盖扩展键值（返回当前实例，便于初始化器使用）。</summary>
    public RouteMeta With(string key, object? value)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Metadata key cannot be null or empty.", nameof(key));
        var copy = new Dictionary<string, object?>(_extra, StringComparer.OrdinalIgnoreCase) { [key] = value };
        return new RouteMeta(Title, Icon, RequiresAuth, copy);
    }

    /// <summary>读取强类型扩展元数据；不存在或类型不匹配时返回 <paramref name="defaultValue"/>。</summary>
    public T Get<T>(string key, T defaultValue = default!) =>
        _extra.TryGetValue(key, out var val) && val is T typed ? typed : defaultValue;

    /// <summary>尝试读取强类型扩展元数据。</summary>
    public bool TryGet<T>(string key, out T value)
    {
        if (_extra.TryGetValue(key, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>沿祖先到子路由顺序合并元数据，后者覆盖前者。</summary>
    public static RouteMeta Merge(IReadOnlyList<RouteMeta?> chain)
    {
        if (chain.Count == 0) return Empty;
        string? title = null;
        string? icon = null;
        bool? requiresAuth = null;
        Dictionary<string, object?>? extra = null;

        for (int i = 0; i < chain.Count; i++)
        {
            var m = chain[i];
            if (m is null || ReferenceEquals(m, Empty)) continue;
            if (m.Title is not null) title = m.Title;
            if (m.Icon is not null) icon = m.Icon;
            if (m.RequiresAuth.HasValue) requiresAuth = m.RequiresAuth;
            if (m._extra.Count > 0)
            {
                extra ??= new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in m._extra)
                    extra[kv.Key] = kv.Value;
            }
        }

        if (title is null && icon is null && !requiresAuth.HasValue && extra is null)
            return Empty;
        return new RouteMeta(title, icon, requiresAuth, extra ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public IEnumerable<string> Keys => _extra.Keys;

    /// <inheritdoc />
    public IEnumerable<object?> Values => _extra.Values;

    /// <inheritdoc />
    public int Count => _extra.Count;

    /// <inheritdoc />
    public bool ContainsKey(string key) => _extra.ContainsKey(key);

    /// <inheritdoc />
    public bool TryGetValue(string key, out object? value) => _extra.TryGetValue(key, out value);

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _extra.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
