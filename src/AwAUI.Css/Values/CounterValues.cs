using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>
/// <c>counter-reset / counter-increment / counter-set</c> 的一项（CSS Lists 3 §4）：计数器名与整数。
/// <c>counter-reset: reversed(name)</c> 创建反向计数器；省略整数时 <see cref="HasValue"/> 为 false，初始值由使用方按作用域内的递增推算。
/// </summary>
public readonly struct CssCounterOp : IEquatable<CssCounterOp>
{
    public CssCounterOp(string name, int value, bool reversed = false, bool hasValue = true)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Value = value;
        IsReversed = reversed;
        HasValue = hasValue;
    }

    /// <summary>计数器名（区分大小写的 &lt;custom-ident&gt;）。</summary>
    public string Name { get; }

    /// <summary>整数：reset / set 的值或 increment 的增量。</summary>
    public int Value { get; }

    /// <summary><c>reversed(name)</c>（只出现在 <c>counter-reset</c> 中）。</summary>
    public bool IsReversed { get; }

    /// <summary>是否显式给出整数；只有不带整数的 <c>reversed()</c> 为 false。</summary>
    public bool HasValue { get; }

    public bool Equals(CssCounterOp o) => Name == o.Name && Value == o.Value && IsReversed == o.IsReversed && HasValue == o.HasValue;
    public override bool Equals(object? obj) => obj is CssCounterOp op && Equals(op);
    public override int GetHashCode() => HashCodeCompat.Combine(Name.GetHashCode(), Value, IsReversed ? 1 : 0, HasValue ? 1 : 0);
    public static bool operator ==(CssCounterOp a, CssCounterOp b) => a.Equals(b);
    public static bool operator !=(CssCounterOp a, CssCounterOp b) => !a.Equals(b);

    /// <summary>计算值序列化：整数总是写出（<c>counter-increment: x</c> 序列化为 <c>x 1</c>），不带整数的 reversed() 除外。</summary>
    public override string ToString()
    {
        var name = CssSerializer.SerializeIdent(Name);
        var head = IsReversed ? "reversed(" + name + ")" : name;
        return HasValue ? head + " " + Value.ToString(CultureInfo.InvariantCulture) : head;
    }
}

/// <summary><c>counter-reset / counter-increment / counter-set</c> 的计算值：<c>none</c>（空列表）或按出现顺序排列的项。</summary>
public sealed class CssCounterList : IEquatable<CssCounterList>
{
    public static readonly CssCounterList None = new(Array.Empty<CssCounterOp>());

    readonly CssCounterOp[] _items;

    internal CssCounterList(CssCounterOp[] items) => _items = items;

    public IReadOnlyList<CssCounterOp> Items => _items;

    public int Count => _items.Length;

    public bool IsNone => _items.Length == 0;

    /// <summary>
    /// 取名为 <paramref name="name"/> 的项。同名出现多次时只有最后一次生效（CSS Lists 3 §4.1–4.3）。
    /// </summary>
    public bool TryGet(string name, out CssCounterOp op)
    {
        for (int i = _items.Length - 1; i >= 0; i--)
        {
            if (string.Equals(_items[i].Name, name, StringComparison.Ordinal))
            {
                op = _items[i];
                return true;
            }
        }
        op = default;
        return false;
    }

    /// <summary>第 <paramref name="index"/> 项是否被后面的同名项覆盖（求值时跳过）。</summary>
    public bool IsShadowed(int index)
    {
        var name = _items[index].Name;
        for (int i = index + 1; i < _items.Length; i++)
            if (string.Equals(_items[i].Name, name, StringComparison.Ordinal)) return true;
        return false;
    }

    public bool Equals(CssCounterList? o)
    {
        if (ReferenceEquals(this, o)) return true;
        if (o is null || o._items.Length != _items.Length) return false;
        for (int i = 0; i < _items.Length; i++) if (!_items[i].Equals(o._items[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is CssCounterList l && Equals(l);

    public override int GetHashCode()
    {
        int h = _items.Length;
        foreach (var x in _items) h = HashCodeCompat.Combine(h, x.GetHashCode());
        return h;
    }

    public override string ToString()
    {
        if (_items.Length == 0) return "none";
        var sb = new StringBuilder();
        for (int i = 0; i < _items.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(_items[i].ToString());
        }
        return sb.ToString();
    }
}

/// <summary><c>counter-reset / counter-increment / counter-set</c> 的解析。</summary>
internal static class CounterParsers
{
    /// <summary>一个属性值最多的项数（不可信样式表不能让单个声明产生无界的计数器操作）。</summary>
    internal const int MaxItems = 1024;

    static readonly CssEnvironment s_env = new();

    /// <summary><c>counter-reset: none | [ &lt;counter-name&gt; &lt;integer&gt;? | &lt;reversed-counter-name&gt; &lt;integer&gt;? ]+</c>，默认值 0。</summary>
    public static CssValue? CounterReset(ref ValueReader r) => Parse(ref r, 0, allowReversed: true);

    /// <summary><c>counter-increment: none | [ &lt;counter-name&gt; &lt;integer&gt;? ]+</c>，默认值 1。</summary>
    public static CssValue? CounterIncrement(ref ValueReader r) => Parse(ref r, 1, allowReversed: false);

    /// <summary><c>counter-set: none | [ &lt;counter-name&gt; &lt;integer&gt;? ]+</c>，默认值 0。</summary>
    public static CssValue? CounterSet(ref ValueReader r) => Parse(ref r, 0, allowReversed: false);

    static CssValue? Parse(ref ValueReader r, int defaultValue, bool allowReversed)
    {
        if (r.TryIdent("none")) return r.AtEnd ? new PrecomputedValue<CssCounterList>(CssCounterList.None) : null;
        var items = new List<CssCounterOp>();
        while (!r.AtEnd)
        {
            if (items.Count >= MaxItems) return null;
            string name;
            bool reversed = false;
            switch (r.Next())
            {
                case CssToken { Type: CssTokenType.Ident } id:
                    if (!IsCounterName(id.Value)) return null;
                    name = id.Value;
                    break;
                case CssFunction f when allowReversed && CssSerializer.EqualsIgnoreAsciiCase(f.Name, "reversed"):
                {
                    var fr = new ValueReader(f.Arguments);
                    if (fr.Next() is not CssToken { Type: CssTokenType.Ident } rid || !IsCounterName(rid.Value) || !fr.AtEnd) return null;
                    name = rid.Value;
                    reversed = true;
                    break;
                }
                default:
                    return null;
            }
            int save = r.Position;
            if (!r.AtEnd && TryInteger(r.Next(), out int value)) items.Add(new CssCounterOp(name, value, reversed));
            else
            {
                r.Position = save;
                items.Add(reversed ? new CssCounterOp(name, 0, true, hasValue: false) : new CssCounterOp(name, defaultValue));
            }
        }
        if (items.Count == 0) return null;
        return new PrecomputedValue<CssCounterList>(new CssCounterList(items.ToArray()));
    }

    /// <summary>&lt;counter-name&gt; = &lt;custom-ident&gt;，排除 <c>none</c>、全局关键字与 <c>default</c>。</summary>
    internal static bool IsCounterName(string ident)
    {
        var lower = CssSerializer.ToAsciiLower(ident);
        return lower is not ("none" or "default") && !CssWideKeywordValue.TryParse(lower, out _);
    }

    /// <summary>&lt;integer&gt;：整数记号，或结果为数的 <c>calc()</c>（在解析时求值并四舍五入）。</summary>
    static bool TryInteger(CssComponentValue? v, out int value)
    {
        value = 0;
        if (v is CssToken { Type: CssTokenType.Number } t)
        {
            if (t.NumberType != CssNumberType.Integer) return false;
            value = (int)CalcMath.Clamp(Math.Round(CalcMath.FiniteDouble(t.Number)), int.MinValue, int.MaxValue);
            return true;
        }
        if (v is not CssFunction) return false;
        var node = ValueParsers.NumberNode(v, nonNegative: false);
        if (node is null) return false;
        double d = Math.Round(CalcMath.FiniteDouble(node.Compute(new LengthContext(16, 16, s_env)).Number), MidpointRounding.AwayFromZero);
        value = (int)CalcMath.Clamp(d, int.MinValue, int.MaxValue);
        return true;
    }
}

/// <summary>
/// 计数器样式的文本表示：<c>counter()</c> / <c>counters()</c> 与列表标记共用。只按预定义样式（CSS Counter Styles 3 §6–7 与
/// 「Ready-made Counter Styles」，见 <see cref="CssCounterStyleRegistry.Predefined"/>）；<c>@counter-style</c> 定义的样式经
/// <see cref="Cascade.StyleEngine.CounterStyles"/> 的同名方法。未定义的名称按规范回退为 decimal；值超出样式的范围时按 fallback。
/// </summary>
public static class CssCounterStyles
{
    /// <summary>按 <paramref name="style"/>（省略为 decimal）表示 <paramref name="value"/>，不含前后缀。<c>none</c> 得到空串。</summary>
    public static string Format(int value, string? style) => CssCounterStyleRegistry.Predefined.Format(value, style);

    /// <summary>按 <paramref name="registry"/>（为 null 时只用预定义样式）表示 <paramref name="value"/>。</summary>
    public static string Format(int value, string? style, CssCounterStyleRegistry? registry)
        => (registry ?? CssCounterStyleRegistry.Predefined).Format(value, style);

    /// <summary>样式名是否为预定义样式（不区分 ASCII 大小写）；其余名称需要 <c>@counter-style</c> 定义，否则按 decimal 显示。</summary>
    public static bool IsSupported(string style) => style.Length == 4 && CssSerializer.EqualsIgnoreAsciiCase(style, "none")
                                                    || CssCounterStyleRegistry.IsPredefined(style);

    /// <summary>
    /// 列表标记（<c>::marker</c> 的 <c>content: normal</c>）的文本：前缀 + 表示 + 后缀（disc 等符号样式后接空格，CJK 样式后接「、」，
    /// 多数样式后接「. 」）；字符串值原样使用；none 得到 null（不生成标记）。
    /// </summary>
    public static string? MarkerText(CssListStyleType type, int value) => CssCounterStyleRegistry.Predefined.MarkerText(type, value);

    /// <summary>按 <paramref name="registry"/>（为 null 时只用预定义样式）生成列表标记的文本。</summary>
    public static string? MarkerText(CssListStyleType type, int value, CssCounterStyleRegistry? registry)
        => (registry ?? CssCounterStyleRegistry.Predefined).MarkerText(type, value);

    /// <summary>样式是否是与计数值无关的符号（disc、circle、square、disclosure-*）。</summary>
    public static bool IsSymbolic(string style) =>
        CssSerializer.ToAsciiLower(style) is "disc" or "circle" or "square" or "disclosure-open" or "disclosure-closed";
}
