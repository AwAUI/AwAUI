using System;
using System.Collections.Generic;
using System.Text;

namespace AwAUI.UI;

/// <summary>
/// 结构化查询键（如 <c>QueryKey.Of("todos", filter, page)</c>）：按段进行值相等比较，并支持前缀匹配（用于批量失效与取消）。
/// 全程零反射，NativeAOT 安全。
/// </summary>
public readonly struct QueryKey : IEquatable<QueryKey>
{
    readonly object?[]? _segments;
    readonly int _hashCode;

    public QueryKey(params object?[] segments)
    {
        if (segments is null || segments.Length == 0)
        {
            _segments = Array.Empty<object?>();
            _hashCode = 0;
            return;
        }
        var copy = new object?[segments.Length];
        int hash = 17;
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            copy[i] = seg;
            hash = unchecked(hash * 31 + (seg is null ? 0 : seg.GetHashCode()));
        }
        _segments = copy;
        _hashCode = hash;
    }

    /// <summary>用一组键段构造查询键。</summary>
    public static QueryKey Of(params object?[] segments) => new(segments);

    /// <summary>单段字符串隐式转换为查询键。</summary>
    public static implicit operator QueryKey(string key) => new(key);

    /// <summary>键段只读列表。</summary>
    public IReadOnlyList<object?> Segments => _segments ?? Array.Empty<object?>();

    /// <summary>键段数量。</summary>
    public int Length => _segments?.Length ?? 0;

    /// <summary>是否为空键。</summary>
    public bool IsEmpty => Length == 0;

    /// <summary>在当前键末尾追加段，返回新的查询键。</summary>
    public QueryKey Append(params object?[] extra)
    {
        if (extra is null || extra.Length == 0) return this;
        var current = _segments ?? Array.Empty<object?>();
        var merged = new object?[current.Length + extra.Length];
        Array.Copy(current, 0, merged, 0, current.Length);
        Array.Copy(extra, 0, merged, current.Length, extra.Length);
        return new QueryKey(merged);
    }

    /// <summary>判断当前键是否以 <paramref name="prefix"/> 为前缀（空前缀匹配任意键）。</summary>
    public bool StartsWith(QueryKey prefix)
    {
        int prefixLen = prefix.Length;
        if (prefixLen == 0) return true;
        int len = Length;
        if (prefixLen > len) return false;
        var a = _segments!;
        var b = prefix._segments!;
        for (int i = 0; i < prefixLen; i++)
        {
            if (!Equals(a[i], b[i])) return false;
        }
        return true;
    }

    public bool Equals(QueryKey other)
    {
        int len = Length;
        if (len != other.Length) return false;
        if (len == 0) return true;
        if (_hashCode != other._hashCode) return false;
        var a = _segments!;
        var b = other._segments!;
        for (int i = 0; i < len; i++)
        {
            if (!Equals(a[i], b[i])) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is QueryKey other && Equals(other);

    public override int GetHashCode() => _hashCode;

    public static bool operator ==(QueryKey left, QueryKey right) => left.Equals(right);
    public static bool operator !=(QueryKey left, QueryKey right) => !left.Equals(right);

    public override string ToString()
    {
        int len = Length;
        if (len == 0) return "[]";
        var sb = new StringBuilder();
        sb.Append('[');
        for (int i = 0; i < len; i++)
        {
            if (i > 0) sb.Append(", ");
            var s = _segments![i];
            if (s is string str)
            {
                sb.Append('"').Append(str).Append('"');
            }
            else
            {
                sb.Append(s is null ? "null" : s.ToString());
            }
        }
        sb.Append(']');
        return sb.ToString();
    }
}
