using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AwAUI.Router;

/// <summary>
/// URL 查询参数只读集合（大小写不敏感键查找），支持多值键与 <see cref="ISpanParsable{TSelf}"/> 类型化读取。
/// </summary>
public sealed class QueryParams : IReadOnlyDictionary<string, string>, IEquatable<QueryParams>
{
    /// <summary>空查询参数集合。</summary>
    public static QueryParams Empty { get; } = new(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase));

    readonly Dictionary<string, string[]> _values;

    internal QueryParams(Dictionary<string, string[]> values) => _values = values;

    /// <summary>由单值键值对构建查询参数。</summary>
    public QueryParams(IEnumerable<KeyValuePair<string, string>> values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in values)
        {
            if (!map.TryGetValue(kv.Key, out var list))
            {
                list = new List<string>(1);
                map.Add(kv.Key, list);
            }
            list.Add(kv.Value);
        }
        _values = new Dictionary<string, string[]>(map.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
            _values[kv.Key] = kv.Value.ToArray();
    }

    /// <summary>解析查询字符串（可带或不带前导 <c>?</c>）。</summary>
    public static QueryParams Parse(string? query)
    {
        if (string.IsNullOrEmpty(query)) return Empty;
        ReadOnlySpan<char> span = query.AsSpan();
        if (span.Length > 0 && span[0] == '?') span = span.Slice(1);
        if (span.IsEmpty) return Empty;

        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        while (!span.IsEmpty)
        {
            int amp = span.IndexOf('&');
            ReadOnlySpan<char> pair;
            if (amp >= 0)
            {
                pair = span.Slice(0, amp);
                span = span.Slice(amp + 1);
            }
            else
            {
                pair = span;
                span = ReadOnlySpan<char>.Empty;
            }
            if (pair.IsEmpty) continue;

            int eq = pair.IndexOf('=');
            string key;
            string val;
            if (eq >= 0)
            {
                key = Unescape(pair.Slice(0, eq));
                val = Unescape(pair.Slice(eq + 1));
            }
            else
            {
                key = Unescape(pair);
                val = "";
            }
            if (key.Length == 0) continue;
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<string>(1);
                map.Add(key, list);
            }
            list.Add(val);
        }

        if (map.Count == 0) return Empty;
        var result = new Dictionary<string, string[]>(map.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
            result[kv.Key] = kv.Value.ToArray();
        return new QueryParams(result);
    }

    static string Unescape(ReadOnlySpan<char> raw)
    {
        if (raw.IsEmpty) return "";
        string s = raw.ToString();
        if (s.IndexOf('+') >= 0) s = s.Replace('+', ' ');
        return Uri.UnescapeDataString(s);
    }

    /// <inheritdoc />
    public string this[string key] => _values[key][0];

    /// <inheritdoc />
    public IEnumerable<string> Keys => _values.Keys;

    /// <inheritdoc />
    public IEnumerable<string> Values
    {
        get
        {
            foreach (var arr in _values.Values)
                yield return arr[0];
        }
    }

    /// <inheritdoc />
    public int Count => _values.Count;

    /// <inheritdoc />
    public bool ContainsKey(string key) => _values.ContainsKey(key);

    /// <inheritdoc />
    public bool TryGetValue(string key, out string value)
    {
        if (_values.TryGetValue(key, out var arr) && arr.Length > 0)
        {
            value = arr[0];
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>获取同名查询参数的全部值；不存在时返回空列表。</summary>
    public IReadOnlyList<string> GetAll(string key) =>
        _values.TryGetValue(key, out var arr) ? arr : Array.Empty<string>();

    /// <summary>读取首个字符串值；不存在时返回 <paramref name="defaultValue"/>。</summary>
    public string? GetString(string key, string? defaultValue = null) =>
        TryGetValue(key, out var val) ? val : defaultValue;

    /// <summary>尝试按 <see cref="CultureInfo.InvariantCulture"/> 解析首个值。</summary>
    public bool TryGet<T>(string key, out T value) where T : ISpanParsable<T>
    {
        if (TryGetValue(key, out var raw) && T.TryParse(raw.AsSpan(), CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>将首个值解析为 <typeparamref name="T"/>；缺失或格式错误抛出异常。</summary>
    public T Get<T>(string key) where T : ISpanParsable<T>
    {
        if (!TryGetValue(key, out var raw))
            throw new KeyNotFoundException($"Query parameter '{key}' was not found.");
        if (!T.TryParse(raw.AsSpan(), CultureInfo.InvariantCulture, out var parsed))
            throw new FormatException($"Query parameter '{key}' value '{raw}' cannot be parsed as {typeof(T).Name}.");
        return parsed;
    }

    /// <summary>将首个值解析为 <typeparamref name="T"/>；缺失或解析失败返回 <paramref name="defaultValue"/>。</summary>
    public T GetOrDefault<T>(string key, T defaultValue = default!) where T : ISpanParsable<T> =>
        TryGet<T>(key, out var parsed) ? parsed : defaultValue;

    /// <summary>序列化为带前导 <c>?</c> 的查询字符串；为空时返回空串。</summary>
    public string ToQueryString()
    {
        if (_values.Count == 0) return "";
        var sb = new StringBuilder();
        bool first = true;
        foreach (var kv in _values)
        {
            for (int i = 0; i < kv.Value.Length; i++)
            {
                sb.Append(first ? '?' : '&');
                first = false;
                sb.Append(Uri.EscapeDataString(kv.Key));
                sb.Append('=');
                sb.Append(Uri.EscapeDataString(kv.Value[i]));
            }
        }
        return sb.ToString();
    }

    /// <inheritdoc />
    public bool Equals(QueryParams? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _values.Count != other._values.Count) return false;
        foreach (var kv in _values)
        {
            if (!other._values.TryGetValue(kv.Key, out var arr) || arr.Length != kv.Value.Length)
                return false;
            for (int i = 0; i < arr.Length; i++)
                if (!string.Equals(kv.Value[i], arr[i], StringComparison.Ordinal))
                    return false;
        }
        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is QueryParams other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(_values.Count);
        foreach (var kv in _values)
        {
            hc.Add(kv.Key, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < kv.Value.Length; i++)
                hc.Add(kv.Value[i], StringComparer.Ordinal);
        }
        return hc.ToHashCode();
    }

    /// <inheritdoc />
    public override string ToString() => ToQueryString();

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
    {
        foreach (var kv in _values)
            yield return new KeyValuePair<string, string>(kv.Key, kv.Value[0]);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
