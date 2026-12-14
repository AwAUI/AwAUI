using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Router;

/// <summary>
/// 路径参数只读集合（大小写不敏感键查找）。支持基于 <see cref="ISpanParsable{TSelf}"/> 的零反射、AOT 友好类型化读取。
/// </summary>
public sealed class RouteParams : IReadOnlyDictionary<string, string>, IEquatable<RouteParams>
{
    /// <summary>空参数集合。</summary>
    public static RouteParams Empty { get; } = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    readonly Dictionary<string, string> _values;

    internal RouteParams(Dictionary<string, string> values) => _values = values;

    /// <summary>由键值对创建只读路径参数集合。</summary>
    public RouteParams(IEnumerable<KeyValuePair<string, string>> values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in values)
            _values[kv.Key] = kv.Value;
    }

    /// <inheritdoc />
    public string this[string key] => _values[key];

    /// <inheritdoc />
    public IEnumerable<string> Keys => _values.Keys;

    /// <inheritdoc />
    public IEnumerable<string> Values => _values.Values;

    /// <inheritdoc />
    public int Count => _values.Count;

    /// <inheritdoc />
    public bool ContainsKey(string key) => _values.ContainsKey(key);

    /// <inheritdoc />
    public bool TryGetValue(string key, out string value) => _values.TryGetValue(key, out value!);

    /// <summary>读取字符串参数；不存在时返回 <paramref name="defaultValue"/>。</summary>
    public string? GetString(string key, string? defaultValue = null) =>
        _values.TryGetValue(key, out var raw) ? raw : defaultValue;

    /// <summary>尝试将路径参数按 <see cref="CultureInfo.InvariantCulture"/> 解析为 <typeparamref name="T"/>。</summary>
    public bool TryGet<T>(string key, out T value) where T : ISpanParsable<T>
    {
        if (_values.TryGetValue(key, out var raw) && T.TryParse(raw.AsSpan(), CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>将路径参数解析为 <typeparamref name="T"/>；缺失或解析失败时抛出异常。</summary>
    public T Get<T>(string key) where T : ISpanParsable<T>
    {
        if (!_values.TryGetValue(key, out var raw))
            throw new KeyNotFoundException($"Route parameter '{key}' was not found.");
        if (!T.TryParse(raw.AsSpan(), CultureInfo.InvariantCulture, out var parsed))
            throw new FormatException($"Route parameter '{key}' value '{raw}' cannot be parsed as {typeof(T).Name}.");
        return parsed;
    }

    /// <summary>将路径参数解析为 <typeparamref name="T"/>；缺失或解析失败时返回 <paramref name="defaultValue"/>。</summary>
    public T GetOrDefault<T>(string key, T defaultValue = default!) where T : ISpanParsable<T> =>
        TryGet<T>(key, out var parsed) ? parsed : defaultValue;

    /// <inheritdoc />
    public bool Equals(RouteParams? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _values.Count != other._values.Count) return false;
        foreach (var kv in _values)
        {
            if (!other._values.TryGetValue(kv.Key, out var v) || !string.Equals(kv.Value, v, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is RouteParams other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(_values.Count);
        foreach (var kv in _values)
        {
            hc.Add(kv.Key, StringComparer.OrdinalIgnoreCase);
            hc.Add(kv.Value, StringComparer.Ordinal);
        }
        return hc.ToHashCode();
    }

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _values.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _values.GetEnumerator();
}
