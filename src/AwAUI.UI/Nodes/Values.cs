using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace AwAUI.UI;

/// <summary>
/// class 列表的描述值：可由字符串隐式转换（<c>Class = "a b"</c>），条件类名用 <see cref="Cx(string?, (string Name, bool On)[])"/>。
/// 内部保存规范化的文本（单个空格分隔、无首尾空白），按文本比较相等。
/// </summary>
public readonly struct ClassValue : IEquatable<ClassValue>
{
    readonly string? _text;

    public ClassValue(string? text) => _text = Normalize(text);

    ClassValue(string? normalized, bool _) => _text = normalized;

    /// <summary>规范化后的文本；没有 class 时为空串。</summary>
    public string Text => _text ?? "";

    public bool IsEmpty => string.IsNullOrEmpty(_text);

    public static implicit operator ClassValue(string? text) => new(text);

    /// <summary>条件类名（零数组分配 Span 重载）：<c>Cx("tab", ("active", isActive), ("disabled", !enabled))</c>。</summary>
    public static ClassValue Cx(string? baseClasses, params ReadOnlySpan<(string Name, bool On)> conditional)
    {
        int activeCount = 0;
        string? singleActive = null;
        for (int i = 0; i < conditional.Length; i++)
        {
            var (name, on) = conditional[i];
            if (!on || string.IsNullOrEmpty(name)) continue;
            if (activeCount == 0) singleActive = name;
            activeCount++;
        }

        if (activeCount == 0) return new ClassValue(baseClasses);

        string? normBase = Normalize(baseClasses);
        if (activeCount == 1)
        {
            string? normSingle = Normalize(singleActive);
            if (normSingle is null) return new ClassValue(normBase, true);
            if (normBase is null) return new ClassValue(normSingle, true);
            return new ClassValue(string.Concat(normBase, " ", normSingle), true);
        }

        int totalLen = normBase?.Length ?? 0;
        for (int i = 0; i < conditional.Length; i++)
        {
            var (name, on) = conditional[i];
            if (on && !string.IsNullOrEmpty(name)) totalLen += 1 + name.Length;
        }

        Span<char> initial = stackalloc char[128];
        char[]? rented = null;
        Span<char> buf = totalLen <= initial.Length ? initial : (rented = System.Buffers.ArrayPool<char>.Shared.Rent(totalLen));
        try
        {
            int pos = 0;
            if (normBase is not null)
            {
                normBase.AsSpan().CopyTo(buf);
                pos = normBase.Length;
            }
            for (int i = 0; i < conditional.Length; i++)
            {
                var (name, on) = conditional[i];
                if (!on || string.IsNullOrEmpty(name)) continue;
                AppendNormalized(buf, ref pos, name);
            }
            return new ClassValue(pos == 0 ? null : new string(buf.Slice(0, pos)), true);
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    static void AppendNormalized(Span<char> buf, ref int pos, string text)
    {
        bool pendingSpace = pos > 0;
        foreach (char c in text)
        {
            if (IsWs(c))
            {
                pendingSpace = pos > 0;
                continue;
            }
            if (pendingSpace)
            {
                buf[pos++] = ' ';
                pendingSpace = false;
            }
            buf[pos++] = c;
        }
    }

    /// <summary>条件类名：<c>Cx("tab", ("active", isActive), ("disabled", !enabled))</c>。</summary>
    public static ClassValue Cx(string? baseClasses, params (string Name, bool On)[] conditional) =>
        Cx(baseClasses, conditional.AsSpan());

    /// <summary>只有条件类名的写法（零数组分配 Span 重载）：<c>Cx(("a", x), ("b", y))</c>。</summary>
    public static ClassValue Cx(params ReadOnlySpan<(string Name, bool On)> conditional) => Cx(null, conditional);

    /// <summary>只有条件类名的写法：<c>Cx(("a", x), ("b", y))</c>。</summary>
    public static ClassValue Cx(params (string Name, bool On)[] conditional) => Cx(null, conditional.AsSpan());

    /// <summary>拆分为互不重复的类名（保持首次出现的顺序）。</summary>
    internal string[] Split()
    {
        var text = _text;
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        var parts = text!.Split(' ');
        if (parts.Length == 1) return parts;
        int n = 0;
        if (parts.Length > 16)
        {
            // 类名可能来自数据：避免平方复杂度
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < parts.Length; i++)
                if (seen.Add(parts[i])) parts[n++] = parts[i];
        }
        else
        {
            nextPart:
            for (int i = 0; i < parts.Length; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    if (string.Equals(parts[j], parts[i], StringComparison.Ordinal)) continue nextPart;
                }
                parts[n++] = parts[i];
            }
        }
        if (n != parts.Length) Array.Resize(ref parts, n);
        return parts;
    }

    static string? Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        int len = text!.Length;
        // 快速路径：已经是规范形式（首尾非空白、内部无连续空白且只有 ASCII 空格）
        bool clean = !IsWs(text[0]) && !IsWs(text[len - 1]);
        if (clean)
        {
            for (int i = 1; i < len - 1; i++)
            {
                char c = text[i];
                if (c > ' ') continue;
                if (c == ' ')
                {
                    if (IsWs(text[i + 1])) { clean = false; break; }
                }
                else if (IsWs(c)) { clean = false; break; }
            }
        }
        if (clean) return text;
        Span<char> initial = stackalloc char[128];
        char[]? rented = null;
        Span<char> buf = len <= initial.Length ? initial : (rented = System.Buffers.ArrayPool<char>.Shared.Rent(len));
        try
        {
            int pos = 0;
            bool pendingSpace = false;
            for (int i = 0; i < len; i++)
            {
                char c = text[i];
                if (IsWs(c))
                {
                    pendingSpace = pos > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    buf[pos++] = ' ';
                    pendingSpace = false;
                }
                buf[pos++] = c;
            }
            return pos == 0 ? null : new string(buf.Slice(0, pos));
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    const ulong WsBitMask = (1UL << ' ') | (1UL << '\t') | (1UL << '\n') | (1UL << '\r') | (1UL << '\f');

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool IsWs(char c) => c <= ' ' && ((WsBitMask >> c) & 1UL) != 0;

    public bool Equals(ClassValue other) => string.Equals(Text, other.Text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ClassValue o && Equals(o);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Text);

    public static bool operator ==(ClassValue a, ClassValue b) => a.Equals(b);

    public static bool operator !=(ClassValue a, ClassValue b) => !a.Equals(b);

    public override string ToString() => Text;
}

/// <summary>
/// 内联样式的描述值。目前以原始 CSS 声明文本保存（<c>Style = "padding: 4px"</c>），
/// 解析与强类型样式对象在样式集成阶段接入（design/08）。
/// </summary>
public readonly struct StyleValue : IEquatable<StyleValue>
{
    readonly string? _text;

    public StyleValue(string? text) => _text = string.IsNullOrEmpty(text) ? null : text;

    /// <summary>原始声明文本；没有内联样式时为 null。</summary>
    public string? Text => _text;

    public bool IsEmpty => _text is null;

    public static implicit operator StyleValue(string? text) => new(text);

    public bool Equals(StyleValue other) => string.Equals(_text, other._text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is StyleValue o && Equals(o);

    public override int GetHashCode() => _text is null ? 0 : StringComparer.Ordinal.GetHashCode(_text);

    public static bool operator ==(StyleValue a, StyleValue b) => a.Equals(b);

    public static bool operator !=(StyleValue a, StyleValue b) => !a.Equals(b);

    public override string ToString() => _text ?? "";
}

/// <summary>
/// 自定义属性表（<c>data-*</c>、<c>aria-*</c> 等），供 CSS 属性选择器使用。属性名按 ASCII 大小写不敏感比较，
/// 保持插入顺序；值为 null 表示删除。
/// </summary>
public sealed class AttributeMap : IReadOnlyList<KeyValuePair<string, string>>
{
    const int IndexThreshold = 16;
    readonly List<KeyValuePair<string, string>> _items;
    Dictionary<string, int>? _index;
    // 属性名指纹的缓存（见 NameFilter）；0 表示尚未计算（非空表的指纹不为 0）
    ulong _nameFilter;

    /// <summary>
    /// 表中全部属性名的 64 位指纹（<c>AwAUI.Css.Selectors.StyleElement.AttributeNameBit</c> 的并集），供规则索引跳过不可能命中的属性桶。
    /// </summary>
    internal ulong NameFilter
    {
        get
        {
            ulong f = _nameFilter;
            if (f != 0 || _items.Count == 0) return f;
            for (int i = 0; i < _items.Count; i++) f |= AwAUI.Css.Selectors.StyleElement.AttributeNameBit(_items[i].Key);
            return _nameFilter = f;
        }
    }

    public AttributeMap() => _items = new();

    /// <summary>按预期容量初始化，避免已知条目数时的内部列表扩容。</summary>
    public AttributeMap(int capacity) => _items = new(capacity);

    /// <summary>复制。</summary>
    public AttributeMap(AttributeMap? other)
    {
        _items = other is not null ? new List<KeyValuePair<string, string>>(other._items) : new();
    }

    public int Count => _items.Count;

    public KeyValuePair<string, string> this[int index] => _items[index];

    /// <summary>读写属性；写入 null 删除该属性。</summary>
    public string? this[string name]
    {
        get
        {
            int i = IndexOf(name);
            return i < 0 ? null : _items[i].Value;
        }
        set
        {
            if (name is null) throw new ArgumentNullException(nameof(name));
            int i = IndexOf(name);
            if (value is null)
            {
                if (i >= 0)
                {
                    _items.RemoveAt(i);
                    _index = null;
                    _nameFilter = 0;
                }
            }
            else if (i >= 0)
            {
                _items[i] = new KeyValuePair<string, string>(_items[i].Key, value);
            }
            else
            {
                _items.Add(new KeyValuePair<string, string>(name, value));
                _index?.Add(name, _items.Count - 1);
                _nameFilter = 0;
            }
        }
    }

    public void Add(string name, string? value) => this[name] = value;

    /// <summary>属性透传（<c>@attributes</c>）：逐项写入。</summary>
    public void AddRange(IEnumerable<KeyValuePair<string, string>>? attributes)
    {
        if (attributes is null) return;
        foreach (var kv in attributes) this[kv.Key] = kv.Value;
    }

    /// <summary>属性透传（<c>@attributes</c>）：值按字符串化写入，null 值删除。</summary>
    public void AddRange(IEnumerable<KeyValuePair<string, object?>>? attributes)
    {
        if (attributes is null) return;
        foreach (var kv in attributes) this[kv.Key] = kv.Value is bool b ? (b ? "true" : "false") : kv.Value?.ToString();
    }

    public bool Contains(string name) => IndexOf(name) >= 0;

    int IndexOf(string name)
    {
        if (_items.Count > IndexThreshold)
        {
            if (_index is null)
            {
                _index = new Dictionary<string, int>(_items.Count, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < _items.Count; i++) _index[_items[i].Key] = i;
            }
            return _index.TryGetValue(name, out int idx) ? idx : -1;
        }
        for (int i = 0; i < _items.Count; i++)
            if (string.Equals(_items[i].Key, name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>内容相等（与顺序无关）。</summary>
    internal static bool ContentEquals(AttributeMap? a, AttributeMap? b)
    {
        if (ReferenceEquals(a, b)) return true;
        int ca = a?.Count ?? 0, cb = b?.Count ?? 0;
        if (ca != cb) return false;
        if (ca == 0) return true;
        foreach (var kv in a!._items)
        {
            if (!string.Equals(b![kv.Key], kv.Value, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    public List<KeyValuePair<string, string>>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<KeyValuePair<string, string>> IEnumerable<KeyValuePair<string, string>>.GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}

/// <summary>无障碍角色（design/10）。<see cref="None"/> 表示使用元素的默认角色。</summary>
public enum Role : byte
{
    None,
    Generic,
    Button,
    Link,
    Text,
    Image,
    TextBox,
    CheckBox,
    Radio,
    Switch,
    Slider,
    ProgressBar,
    ComboBox,
    ListBox,
    Option,
    List,
    ListItem,
    Tree,
    TreeItem,
    Grid,
    Row,
    Cell,
    Tab,
    TabList,
    TabPanel,
    Menu,
    MenuBar,
    MenuItem,
    Dialog,
    AlertDialog,
    Alert,
    Status,
    Tooltip,
    Toolbar,
    Separator,
    Group,
    Region,
    Navigation,
    Heading,
    Presentation,
}
