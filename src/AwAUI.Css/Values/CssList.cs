using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace AwAUI.Css.Values;

/// <summary>
/// 不可变的计算值列表（<c>transition-duration</c>、<c>animation-name</c>、<c>container-name</c> 等逗号或空白分隔的列表），按元素值相等。
/// 采用单元素内联（<c>OneOrMore</c>）存储与 C# 15 <see cref="CollectionBuilderAttribute"/>：0/1 元素零 <typeparamref name="T"/>[] 堆数组分配。
/// </summary>
[CollectionBuilder(typeof(CssListBuilder), nameof(CssListBuilder.Create))]
public sealed class CssList<T> : IReadOnlyList<T>, IEquatable<CssList<T>>
{
    readonly T? _first;
    readonly T[]? _items;
    readonly int _count;
    readonly string _separator;

    /// <summary>空列表（<c>none</c> 等）。</summary>
    public static readonly CssList<T> Empty = new(", ");

    CssList(string separator)
    {
        _first = default;
        _items = null;
        _count = 0;
        _separator = separator;
    }

    CssList(T single, string separator)
    {
        _first = single;
        _items = null;
        _count = 1;
        _separator = separator;
    }

    internal CssList(T[] items, string separator = ", ")
    {
        _separator = separator;
        if (items.Length == 0)
        {
            _first = default;
            _items = null;
            _count = 0;
        }
        else if (items.Length == 1)
        {
            _first = items[0];
            _items = null;
            _count = 1;
        }
        else
        {
            _first = default;
            _items = items;
            _count = items.Length;
        }
    }

    /// <summary>构造零额外数组分配的单元素列表。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static CssList<T> Single(T item, string separator = ", ") => new(item, separator);

    public int Count => _count;

    public T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)_count) throw new IndexOutOfRangeException();
            return _count == 1 ? _first! : _items![index];
        }
    }

    /// <summary>按 CSS 的「列表重复」规则取第 <paramref name="index"/> 项（下标对长度取模，空列表抛出）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public T GetRepeated(int index)
    {
        if (_count == 1) return _first!;
        if (_count == 0) throw new DivideByZeroException();
        return _items![index % _count];
    }

    public struct Enumerator : IEnumerator<T>
    {
        readonly CssList<T> _list;
        int _index;

        internal Enumerator(CssList<T> list)
        {
            _list = list;
            _index = -1;
        }

        public T Current => _list._count == 1 ? _list._first! : _list._items![_index];
        object? IEnumerator.Current => Current;

        public bool MoveNext() => ++_index < _list._count;
        public void Reset() => _index = -1;
        public void Dispose() { }
    }

    public Enumerator GetEnumerator() => new(this);
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);
    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    public bool Equals(CssList<T>? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || other._count != _count) return false;
        if (_count == 0) return true;
        var cmp = EqualityComparer<T>.Default;
        if (_count == 1) return cmp.Equals(_first!, other._first!);
        var a = _items!;
        var b = other._items!;
        for (int i = 0; i < a.Length; i++)
            if (!cmp.Equals(a[i], b[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is CssList<T> l && Equals(l);

    public override int GetHashCode()
    {
        int h = _count;
        if (_count == 0) return h;
        var cmp = EqualityComparer<T>.Default;
        if (_count == 1) return HashCodeCompat.Combine(h, _first is null ? 0 : cmp.GetHashCode(_first));
        var a = _items!;
        for (int i = 0; i < a.Length; i++)
        {
            var x = a[i];
            h = HashCodeCompat.Combine(h, x is null ? 0 : cmp.GetHashCode(x));
        }
        return h;
    }

    /// <summary>以 <paramref name="format"/> 序列化每一项并连接；空列表得到 <paramref name="empty"/>。</summary>
    internal string Join(Func<T, string> format, string empty)
    {
        if (_count == 0) return empty;
        if (_count == 1) return format(_first!);
        var sb = new StringBuilder();
        var a = _items!;
        for (int i = 0; i < a.Length; i++)
        {
            if (i > 0) sb.Append(_separator);
            sb.Append(format(a[i]));
        }
        return sb.ToString();
    }

    public override string ToString() => Join(static x => x?.ToString() ?? string.Empty, "none");
}

/// <summary><see cref="CssList{T}"/> 的 C# 15 集合表达式构建器（支持默认逗号分隔及 <c>[with(separator), ...]</c> 参数化构造）。</summary>
public static class CssListBuilder
{
    public static CssList<T> Create<T>(ReadOnlySpan<T> items) => items.Length switch
    {
        0 => CssList<T>.Empty,
        1 => CssList<T>.Single(items[0]),
        _ => new CssList<T>(items.ToArray()),
    };

    public static CssList<T> Create<T>(string separator, ReadOnlySpan<T> items) => items.Length switch
    {
        0 => separator == ", " ? CssList<T>.Empty : new CssList<T>(Array.Empty<T>(), separator),
        1 => CssList<T>.Single(items[0], separator),
        _ => new CssList<T>(items.ToArray(), separator),
    };
}

/// <summary>非泛型预计算指定值中间抽象基类（满足 C# 15 <c>closed class CssValue</c> 的直接子类无额外泛型参数约束）。</summary>
internal abstract class PrecomputedValue : CssValue
{
    private protected PrecomputedValue() { }
}

/// <summary>不依赖上下文、解析时即已算好的指定值（关键字列表、时间、缓动函数、字体特性等）。</summary>
internal sealed class PrecomputedValue<T> : PrecomputedValue
{
    public PrecomputedValue(T value) => Value = value;

    public PrecomputedValue(T value, bool dependsOnColorScheme)
    {
        Value = value;
        DependsOnColorScheme = dependsOnColorScheme;
    }

    public T Value { get; }

    /// <summary>值中的颜色含 <c>light-dark()</c>：计算值阶段由 <c>StyleComputer.Pre</c> 按元素的 color-scheme 选定。</summary>
    public bool DependsOnColorScheme { get; }

    public override string ToString() => Value?.ToString() ?? string.Empty;
}
