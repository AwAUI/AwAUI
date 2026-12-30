using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace AwAUI.UI;

/// <summary>
/// 界面描述对象封闭基类（design/12，C# 15）。<see cref="Component.Build"/> 每次返回新的描述树，协调器把它与上一次的结果比较后
/// 把变化写到保留的 <see cref="Element"/> 树上。描述交给框架后不应再修改。
/// 直接子类固定为 <see cref="Component"/>、<see cref="ElementNode"/>、<see cref="TextNode"/>、<see cref="Fragment"/> 与 <see cref="Portal"/>
/// （其中 <see cref="Component"/> 与 <see cref="ElementNode"/> 仍保持开放供用户派生）。
/// </summary>
public closed class Node
{
    static readonly object?[] s_smallIntKeys = new object?[2048];

    /// <summary>同级之间的身份。带 Key 的节点按「类型 + Key」匹配，否则按「类型 + 同类型中的序号」匹配。</summary>
    public object? Key { get; set; }

    /// <summary>以零分配快路径设置非负小整数 <see cref="Key"/>（0..2047 惰性复用同一装箱实例）。</summary>
    public int IntKey
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Key = BoxKey(value);
    }

    /// <summary>返回整数 Key 的装箱对象；0..2047 惰性缓存复用，消除大列表与网格每帧的整数装箱分配。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static object BoxKey(int value)
    {
        var cache = s_smallIntKeys;
        if ((uint)value < (uint)cache.Length)
            return cache[value] ?? (cache[value] = value);
        return value;
    }

    /// <summary>
    /// 把任意值转换为 <see cref="Key"/>（<c>.awaui</c> 生成代码中的 <c>@key</c> 使用）：<see cref="int"/> 走 <see cref="BoxKey"/> 的装箱缓存，
    /// 其余值原样装箱。泛型特化后类型判断在编译期消去。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static object? KeyOf<T>(T value)
    {
        if (typeof(T) == typeof(int)) return BoxKey((int)(object)value!);
        return value;
    }

    /// <summary>字符串隐式成为文本节点（null 保持为 null，供条件渲染忽略）。</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static implicit operator Node?(string? text) => text is null ? null : new TextNode(text);

    /// <summary>
    /// 把任意值转换为节点（<c>.awaui</c> 生成代码中的 <c>@expr</c> 使用）：null → null；<see cref="Node"/> 原样；
    /// <see cref="NodeList"/> → 片段；其他值按当前区域格式化为文本。
    /// </summary>
    public static Node? From(object? value)
    {
        switch (value)
        {
            case null: return null;
            case Node n: return n;
            case string s: return new TextNode(s);
            case NodeList list: return new Fragment { Children = list };
            case IFormattable f: return new TextNode(f.ToString(null, CultureInfo.CurrentCulture));
            default: return new TextNode(value.ToString() ?? "");
        }
    }

    /// <summary>协调匹配用的类型身份（始终是运行时类型）。</summary>
    internal Type MatchType
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        get => GetType();
    }
}

/// <summary>纯文本节点：<see cref="NodeList"/> 中的字符串会成为它，对应元素树中的 <see cref="TextNodeElement"/>。</summary>
public sealed class TextNode : Node
{
    public TextNode(string text) => Text = text ?? "";

    public string Text { get; }

    public override string ToString() => Text;
}

/// <summary>片段：把多个节点作为一个整体返回（允许多个根）。片段本身不产生元素。</summary>
public sealed class Fragment : Node
{
    NodeList? _children;

    public Fragment() { }

    public Fragment(NodeList children) => _children = children;

    /// <summary>子节点。读取时按需创建，因此可以写 <c>Children = { a, b }</c>。</summary>
    public NodeList Children
    {
        get => _children ??= new NodeList();
        set => _children = value;
    }

    internal NodeList? ChildrenOrNull => _children;
}

/// <summary>
/// 子节点列表。支持集合表达式 <c>[a, "文本", null, .. seq]</c> 与集合初始化器 <c>{ a, b }</c>：
/// 字符串隐式成为 <see cref="TextNode"/>，null 被忽略（用于条件渲染），展开的序列逐项加入。
/// </summary>
public sealed class NodeList : IReadOnlyList<Node>, IEquatable<NodeList>
{
    static readonly Node[] s_empty = Array.Empty<Node>();
    Node[] _items = s_empty;
    int _count;

    public NodeList() { }

    /// <summary>按给定容量创建，避免逐项加入时的多次扩容（项数已知时使用）。</summary>
    public NodeList(int capacity)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (capacity > 0) _items = new Node[capacity];
    }

    public NodeList(ReadOnlySpan<Node?> nodes)
    {
        int n = 0;
        for (int i = 0; i < nodes.Length; i++)
            if (nodes[i] is not null) n++;
        if (n == 0) return;
        var arr = new Node[n];
        int k = 0;
        for (int i = 0; i < nodes.Length; i++)
            if (nodes[i] is { } node) arr[k++] = node;
        _items = arr;
        _count = n;
    }

    public NodeList(IEnumerable<Node?>? nodes) => AddRange(nodes);

    public int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ReadOnlySpan<Node> AsSpan() => _items.AsSpan(0, _count);

    /// <summary>返回子节点数组的副本（供接受 <c>params Node[]</c> 等数组参数的辅助方法使用）。</summary>
    public Node[] ToArray()
    {
        if (_count == 0) return s_empty;
        var arr = new Node[_count];
        Array.Copy(_items, arr, _count);
        return arr;
    }

    public Node this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _items[index];
        }
    }

    /// <summary>加入一个节点；null 被忽略。</summary>
    public void Add(Node? node)
    {
        if (node is null) return;
        if (_count == _items.Length)
            Array.Resize(ref _items, _items.Length == 0 ? 4 : _items.Length * 2);
        _items[_count++] = node;
    }

    /// <summary>加入文本；null 被忽略。</summary>
    public void Add(string? text)
    {
        if (text is null) return;
        Add(new TextNode(text));
    }

    /// <summary>逐项加入序列；序列本身或其中的 null 被忽略。</summary>
    public void AddRange(IEnumerable<Node?>? nodes)
    {
        if (nodes is null) return;
        if (ReferenceEquals(nodes, this))
        {
            // 展开自身：只加入调用时已有的项（枚举器读取实时的 Count，否则会无限增长）
            int n0 = _count;
            for (int i = 0; i < n0; i++) Add(_items[i]);
            return;
        }
        // 已知项数时一次预留，避免逐项加入时的多次扩容（null 只会让实际项数更少）
        if (nodes is ICollection<Node?> collection && collection.Count > 0)
            EnsureCapacity(_count + collection.Count);
        foreach (var n in nodes) Add(n);
    }

    /// <summary>容量够用时不动；不足时按需一次分配并复制已有项。</summary>
    void EnsureCapacity(int capacity)
    {
        if (capacity <= _items.Length || capacity <= 0) return;
        var items = new Node[capacity];
        if (_count > 0) Array.Copy(_items, items, _count);
        _items = items;
    }

    public Enumerator GetEnumerator() => new(this);

    IEnumerator<Node> IEnumerable<Node>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// 结构值相等：供生成的 <see cref="Component.PropsEqual"/> 比较 <c>Children</c> / 具名插槽列表。
    /// 引用相同、纯文本节点（<see cref="TextNode"/>）相同，或不含事件/Ref 的基础内建元素描述相同时视为相等，避免 <c>&lt;Button&gt;文本&lt;/Button&gt;</c> 在父组件刷新时无条件重建。
    /// </summary>
    public bool Equals(NodeList? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || _count != other._count) return false;
        for (int i = 0; i < _count; i++)
            if (!NodesEqual(_items[i], other._items[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is NodeList other && Equals(other);

    public override int GetHashCode()
    {
        int h = _count;
        int limit = Math.Min(_count, 4);
        for (int i = 0; i < limit; i++)
        {
            var item = _items[i];
            int ih = item switch
            {
                TextNode tn => StringComparer.Ordinal.GetHashCode(tn.Text),
                Text te => te.Content is null ? 1 : StringComparer.Ordinal.GetHashCode(te.Content),
                _ => item.MatchType.GetHashCode(),
            };
            h = unchecked(h * 31 + ih);
        }
        return h;
    }

    internal static bool NullableEquals(NodeList? a, NodeList? b)
    {
        if (ReferenceEquals(a, b)) return true;
        int ca = a?._count ?? 0, cb = b?._count ?? 0;
        if (ca == 0 && cb == 0) return true;
        return a is not null && b is not null && a.Equals(b);
    }

    static bool NodesEqual(Node a, Node b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (!Equals(a.Key, b.Key)) return false;
        if (a is TextNode ta && b is TextNode tb)
            return string.Equals(ta.Text, tb.Text, StringComparison.Ordinal);
        if (a is Text ea && b is Text eb)
            return string.Equals(ea.Content, eb.Content, StringComparison.Ordinal) && ea.PlainElementFieldsEqual(eb);
        if (a is Span sa && b is Span sb)
            return sa.PlainElementFieldsEqual(sb);
        if (a is Div da && b is Div db)
            return da.PlainElementFieldsEqual(db);
        if (a is Fragment fa && b is Fragment fb)
            return NullableEquals(fa.ChildrenOrNull, fb.ChildrenOrNull);
        return false;
    }

    /// <summary>无分配的枚举器。</summary>
    public struct Enumerator : IEnumerator<Node>
    {
        readonly NodeList _list;
        int _index;

        internal Enumerator(NodeList list)
        {
            _list = list;
            _index = -1;
        }

        public Node Current => _list._items[_index];

        object IEnumerator.Current => Current;

        public bool MoveNext() => ++_index < _list._count;

        public void Reset() => _index = -1;

        public void Dispose() { }
    }
}

/// <summary>组件实例引用的内部绑定契约（由 <see cref="Ref{T}"/> 显式实现，避免在 <see cref="Component"/> 上增加泛型开销或与子类的 <c>Ref</c> 属性冲突）。</summary>
internal interface IComponentRef
{
    void Set(Component? instance);
    void ClearIf(Component instance);
}

/// <summary>
/// 引用：协调器在元素或组件挂载时写入 <see cref="Current"/>，卸载时清空。用于聚焦、测量或对存活组件实例进行命令式操作。
/// </summary>
public sealed class Ref<T> : IComponentRef where T : class
{
    public T? Current { get; internal set; }

    void IComponentRef.Set(Component? instance)
    {
        if (instance is null)
        {
            Current = null;
            return;
        }
        if (instance is T typed)
        {
            Current = typed;
            return;
        }
        throw new InvalidCastException($"Ref<{typeof(T).Name}> 无法绑定到组件实例 {instance.GetType().Name}。");
    }

    void IComponentRef.ClearIf(Component instance)
    {
        if (ReferenceEquals(Current, instance)) Current = null;
    }
}
