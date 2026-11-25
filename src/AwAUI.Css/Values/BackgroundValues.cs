using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary><c>&lt;repeat-style&gt;</c> 的单轴取值（CSS Backgrounds 3 §3.4）。</summary>
public enum CssBackgroundRepeatStyle : byte
{
    /// <summary><c>repeat</c>：按图像尺寸平铺，边缘的图块被裁剪。</summary>
    Repeat,

    /// <summary><c>space</c>：只放下完整的图块，剩余空间均分为图块之间的间隙。</summary>
    Space,

    /// <summary><c>round</c>：缩放图块使整数个图块恰好铺满。</summary>
    Round,

    /// <summary><c>no-repeat</c>：只画一个图块。</summary>
    NoRepeat,
}

/// <summary><c>background-repeat</c> 一个图层的计算值：两个轴各一个 <see cref="CssBackgroundRepeatStyle"/>。</summary>
public readonly struct CssBackgroundRepeat : IEquatable<CssBackgroundRepeat>
{
    public CssBackgroundRepeat(CssBackgroundRepeatStyle x, CssBackgroundRepeatStyle y)
    {
        X = x;
        Y = y;
    }

    /// <summary>初始值 <c>repeat</c>（两个轴都平铺）。</summary>
    public static CssBackgroundRepeat Repeat => default;

    /// <summary>水平方向。</summary>
    public CssBackgroundRepeatStyle X { get; }

    /// <summary>垂直方向。</summary>
    public CssBackgroundRepeatStyle Y { get; }

    public bool Equals(CssBackgroundRepeat other) => X == other.X && Y == other.Y;

    public override bool Equals(object? obj) => obj is CssBackgroundRepeat r && Equals(r);

    public override int GetHashCode() => (int)X * 4 + (int)Y;

    public static bool operator ==(CssBackgroundRepeat a, CssBackgroundRepeat b) => a.Equals(b);

    public static bool operator !=(CssBackgroundRepeat a, CssBackgroundRepeat b) => !a.Equals(b);

    internal static string Name(CssBackgroundRepeatStyle s) => s switch
    {
        CssBackgroundRepeatStyle.Space => "space",
        CssBackgroundRepeatStyle.Round => "round",
        CssBackgroundRepeatStyle.NoRepeat => "no-repeat",
        _ => "repeat",
    };

    /// <summary>最短的序列化（与浏览器一致）：<c>repeat-x</c>、<c>repeat-y</c>、两轴相同时一个关键字，否则两个关键字。</summary>
    public override string ToString()
    {
        if (X == CssBackgroundRepeatStyle.Repeat && Y == CssBackgroundRepeatStyle.NoRepeat) return "repeat-x";
        if (X == CssBackgroundRepeatStyle.NoRepeat && Y == CssBackgroundRepeatStyle.Repeat) return "repeat-y";
        return X == Y ? Name(X) : Name(X) + " " + Name(Y);
    }
}

/// <summary><c>background-size</c> 一个图层的种类。</summary>
public enum CssBackgroundSizeKind : byte
{
    /// <summary>两个分量（各为长度百分比或 <c>auto</c>）。</summary>
    Explicit,

    /// <summary><c>cover</c>：保持宽高比、铺满定位区的最小尺寸。</summary>
    Cover,

    /// <summary><c>contain</c>：保持宽高比、放进定位区的最大尺寸。</summary>
    Contain,
}

/// <summary>
/// <c>background-size</c> 一个图层的计算值：<c>cover</c>、<c>contain</c>，或宽、高两个分量（长度百分比或 <c>auto</c>）。
/// 百分比相对背景定位区（<c>background-origin</c> 决定的盒），保留到绘制时解析。
/// </summary>
public readonly struct CssBackgroundSize : IEquatable<CssBackgroundSize>
{
    // 用「非 auto」标志存储，使 default 即为初始值 auto auto
    readonly bool _hasWidth, _hasHeight;

    /// <param name="width">宽度；null 为 <c>auto</c>。</param>
    /// <param name="height">高度；null 为 <c>auto</c>。</param>
    public CssBackgroundSize(LengthPercentage? width, LengthPercentage? height)
    {
        Kind = CssBackgroundSizeKind.Explicit;
        _hasWidth = width is not null;
        _hasHeight = height is not null;
        Width = width ?? default;
        Height = height ?? default;
    }

    CssBackgroundSize(CssBackgroundSizeKind kind)
    {
        Kind = kind;
        _hasWidth = _hasHeight = false;
        Width = Height = default;
    }

    /// <summary>初始值 <c>auto</c>（<c>auto auto</c>）。</summary>
    public static CssBackgroundSize Auto => default;

    public static CssBackgroundSize Cover => new(CssBackgroundSizeKind.Cover);

    public static CssBackgroundSize Contain => new(CssBackgroundSizeKind.Contain);

    public CssBackgroundSizeKind Kind { get; }

    /// <summary>宽度是否为 <c>auto</c>（只对 <see cref="CssBackgroundSizeKind.Explicit"/> 有意义）。</summary>
    public bool WidthIsAuto => !_hasWidth;

    /// <summary>高度是否为 <c>auto</c>。</summary>
    public bool HeightIsAuto => !_hasHeight;

    /// <summary>宽度（<see cref="WidthIsAuto"/> 时无意义）。</summary>
    public LengthPercentage Width { get; }

    /// <summary>高度（<see cref="HeightIsAuto"/> 时无意义）。</summary>
    public LengthPercentage Height { get; }

    public bool Equals(CssBackgroundSize other) =>
        Kind == other.Kind && _hasWidth == other._hasWidth && _hasHeight == other._hasHeight
        && (!_hasWidth || Width.Equals(other.Width)) && (!_hasHeight || Height.Equals(other.Height));

    public override bool Equals(object? obj) => obj is CssBackgroundSize s && Equals(s);

    public override int GetHashCode() =>
        HashCodeCompat.Combine((int)Kind | (_hasWidth ? 4 : 0) | (_hasHeight ? 8 : 0), _hasWidth ? Width.GetHashCode() : 0, _hasHeight ? Height.GetHashCode() : 0);

    public static bool operator ==(CssBackgroundSize a, CssBackgroundSize b) => a.Equals(b);

    public static bool operator !=(CssBackgroundSize a, CssBackgroundSize b) => !a.Equals(b);

    /// <summary>计算值文本：<c>cover</c>、<c>contain</c>、<c>auto</c>、<c>10px</c>（高度为 auto 时省略）、<c>auto 50%</c>。</summary>
    public override string ToString()
    {
        if (Kind == CssBackgroundSizeKind.Cover) return "cover";
        if (Kind == CssBackgroundSizeKind.Contain) return "contain";
        var w = _hasWidth ? Width.ToString() : "auto";
        return _hasHeight ? w + " " + Height.ToString() : w;
    }
}

/// <summary><c>background-position-x / -y</c> 的指定值：每层一个长度百分比表达式（边缘关键字已换算）。</summary>
internal sealed class BackgroundPositionListValue : CssValue
{
    public BackgroundPositionListValue(CalcNode[] items)
    {
        Items = items;
        foreach (var n in items)
            if (n.IsContextDependent) return;
        var ctx = BackgroundParsers.NeutralContext;
        var list = new LengthPercentage[items.Length];
        for (int i = 0; i < list.Length; i++) list[i] = items[i].Compute(ctx).ToLengthPercentage();
        Computed = new CssList<LengthPercentage>(list);
    }

    public CalcNode[] Items { get; }

    /// <summary>不依赖上下文时预先算好的计算值。</summary>
    public CssList<LengthPercentage>? Computed { get; }

    public override string ToString() => BackgroundParsers.Join(Items, static n => n.ToString()!);
}

/// <summary><c>background-size</c> 一个图层的指定值。</summary>
internal readonly struct SpecifiedBackgroundSize
{
    public SpecifiedBackgroundSize(CssBackgroundSizeKind kind, CalcNode? width, CalcNode? height)
    {
        Kind = kind;
        Width = width;
        Height = height;
    }

    public static SpecifiedBackgroundSize Auto => default;

    public CssBackgroundSizeKind Kind { get; }

    /// <summary>宽度；null 为 auto。</summary>
    public CalcNode? Width { get; }

    /// <summary>高度；null 为 auto。</summary>
    public CalcNode? Height { get; }

    public bool IsContextDependent => (Width?.IsContextDependent ?? false) || (Height?.IsContextDependent ?? false);

    public bool UsesViewport => (Width?.UsesViewport ?? false) || (Height?.UsesViewport ?? false);

    public override string ToString() => Kind switch
    {
        CssBackgroundSizeKind.Cover => "cover",
        CssBackgroundSizeKind.Contain => "contain",
        _ => (Width?.ToString() ?? "auto") + (Height is null ? "" : " " + Height),
    };
}

/// <summary><c>background-size</c> 的指定值。</summary>
internal sealed class BackgroundSizeListValue : CssValue
{
    public BackgroundSizeListValue(SpecifiedBackgroundSize[] items)
    {
        Items = items;
        foreach (var s in items)
            if (s.IsContextDependent) return;
        Computed = Compute(items, BackgroundParsers.NeutralContext);
    }

    public SpecifiedBackgroundSize[] Items { get; }

    /// <summary>不依赖上下文时预先算好的计算值。</summary>
    public CssList<CssBackgroundSize>? Computed { get; }

    /// <summary>按上下文计算（长度非负：calc() 的负结果钳制为 0，含百分比的负值留到绘制时钳制）。</summary>
    internal static CssList<CssBackgroundSize> Compute(SpecifiedBackgroundSize[] items, in LengthContext ctx)
    {
        var list = new CssBackgroundSize[items.Length];
        for (int i = 0; i < list.Length; i++)
        {
            var s = items[i];
            list[i] = s.Kind switch
            {
                CssBackgroundSizeKind.Cover => CssBackgroundSize.Cover,
                CssBackgroundSizeKind.Contain => CssBackgroundSize.Contain,
                _ => new CssBackgroundSize(Lp(s.Width, ctx), Lp(s.Height, ctx)),
            };
        }
        return new CssList<CssBackgroundSize>(list);

        static LengthPercentage? Lp(CalcNode? n, in LengthContext ctx)
        {
            if (n is null) return null;
            var lp = n.Compute(ctx).ToLengthPercentage();
            return lp.IsFixed && lp.Length < 0 ? LengthPercentage.Zero : lp;
        }
    }

    public override string ToString() => BackgroundParsers.Join(Items, static s => s.ToString());
}

/// <summary>
/// 背景图层属性的解析（CSS Backgrounds 3/4）：<c>background-position(-x/-y)</c>、<c>background-size</c>、<c>background-repeat</c>
/// 与 <c>background</c> 简写中的各部分。
/// </summary>
internal static class BackgroundParsers
{
    /// <summary>逗号列表的项数上限（与其他列表属性一致，防止病态输入）。</summary>
    const int MaxItems = 1024;

    /// <summary>预计算不依赖上下文的值时用的长度上下文（只含绝对长度与百分比，不读取其中的字体与视口）。</summary>
    internal static LengthContext NeutralContext => new(16, 16, new CssEnvironment());

    internal static string Join<T>(IReadOnlyList<T> items, Func<T, string> format)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(format(items[i]));
        }
        return sb.ToString();
    }

    delegate bool ItemParser<T>(ref ValueReader r, out T item);

    static List<T>? List<T>(ref ValueReader r, ItemParser<T> item)
    {
        var list = new List<T>();
        while (true)
        {
            if (!item(ref r, out var x) || list.Count >= MaxItems) return null;
            list.Add(x);
            if (r.AtEnd) return list;
            if (!r.TryComma()) return null;
        }
    }

    // ------------------------------------------------------------ position

    /// <summary><c>background-position-x: [ center | [ [ left | right | x-start | x-end ]? &lt;length-percentage&gt;? ]! ]#</c></summary>
    public static CssValue? PositionX(ref ValueReader r)
    {
        var items = List(ref r, static (ref ValueReader x, out CalcNode n) => Axis(ref x, horizontal: true, out n));
        return items is null ? null : new BackgroundPositionListValue(items.ToArray());
    }

    /// <summary><c>background-position-y: [ center | [ [ top | bottom | y-start | y-end ]? &lt;length-percentage&gt;? ]! ]#</c></summary>
    public static CssValue? PositionY(ref ValueReader r)
    {
        var items = List(ref r, static (ref ValueReader x, out CalcNode n) => Axis(ref x, horizontal: false, out n));
        return items is null ? null : new BackgroundPositionListValue(items.ToArray());
    }

    /// <summary>
    /// 单轴位置。逻辑关键字 <c>x-start / x-end / y-start / y-end</c> 按水平从左到右、垂直从上到下的书写模式映射
    /// （不随 <c>direction</c> 翻转——这里在计算值阶段换算，拿不到使用值的书写方向）。
    /// </summary>
    static bool Axis(ref ValueReader r, bool horizontal, out CalcNode node)
    {
        node = CalcLeaf.Percent(0);
        var k = r.PeekIdentLower();
        if (k == "center")
        {
            r.Advance();
            node = CalcLeaf.Percent(50);
            return true;
        }
        bool keyword = false, end = false;
        if (k is not null)
        {
            if (horizontal ? k is "left" or "x-start" : k is "top" or "y-start") keyword = true;
            else if (horizontal ? k is "right" or "x-end" : k is "bottom" or "y-end") keyword = end = true;
            else return false;
            r.Advance();
        }
        CalcNode? offset = null;
        if (!r.AtEnd && r.Peek() is not CssToken { Type: CssTokenType.Comma })
        {
            int save = r.Position;
            offset = ValueParsers.LengthPercentageNode(r.Next(), nonNegative: false);
            if (offset is null) r.Position = save;
        }
        if (!keyword && offset is null) return false;
        node = Edge(end, offset);
        return true;
    }

    /// <summary>边缘关键字 + 偏移：起始边 = 偏移本身（缺省 0%），结束边 = <c>calc(100% - 偏移)</c>（缺省 100%）。</summary>
    static CalcNode Edge(bool end, CalcNode? offset)
    {
        if (!end) return offset ?? CalcLeaf.Percent(0);
        if (offset is null) return CalcLeaf.Percent(100);
        if (offset is CalcLeaf { Category: CalcCategory.Percent } p) return CalcLeaf.Percent(100 - p.Value);
        var neg = new CalcOperation(CalcOperation.Op.Negate, offset.Category, new[] { offset });
        return new CalcOperation(CalcOperation.Op.Sum, CalcCategory.LengthPercent, new CalcNode[] { CalcLeaf.Percent(100), neg });
    }

    /// <summary>
    /// <c>&lt;bg-position&gt;</c>：1、2、3、4 值形式（3 值形式只属于背景位置）。成功时消费对应的组件值；失败时位置不确定，由调用方恢复。
    /// </summary>
    internal static bool Position(ref ValueReader r, out CalcNode x, out CalcNode y)
    {
        x = y = CalcLeaf.Percent(50);
        var items = new List<(string? Keyword, CalcNode? Length)>(4);
        while (items.Count < 4 && !r.AtEnd)
        {
            int save = r.Position;
            var v = r.Next();
            if (v is CssToken { Type: CssTokenType.Ident } id)
            {
                var k = CssSerializer.ToAsciiLower(id.Value);
                if (k is "left" or "right" or "top" or "bottom" or "center") { items.Add((k, null)); continue; }
                r.Position = save;
                break;
            }
            var node = ValueParsers.LengthPercentageNode(v, nonNegative: false);
            if (node is null) { r.Position = save; break; }
            items.Add((null, node));
        }
        switch (items.Count)
        {
            case 1:
            {
                var (k, l) = items[0];
                if (l is not null) { x = l; return true; }
                if (k is "top" or "bottom") { y = KeywordEdge(k, null); return true; }
                x = KeywordEdge(k!, null);
                return true;
            }
            case 2:
            {
                var (k1, l1) = items[0];
                var (k2, l2) = items[1];
                // 关键字可交换顺序：top left / left top；与长度混用时第一个是水平、第二个是垂直
                if (k1 is "top" or "bottom" || k2 is "left" or "right")
                {
                    if (l1 is not null || l2 is not null) return false;
                    if (k1 is "left" or "right" || k2 is "top" or "bottom") return false;
                    (k1, k2) = (k2, k1);
                }
                x = l1 ?? KeywordEdge(k1!, null);
                y = l2 ?? KeywordEdge(k2!, null);
                return true;
            }
            case 3:
            {
                // [关键字 偏移 关键字] 或 [关键字 关键字 偏移]：带偏移的关键字不能是 center
                string a, b;
                CalcNode? aOff = null, bOff = null;
                var (k1, _) = items[0];
                var (k2, l2) = items[1];
                var (k3, l3) = items[2];
                if (k1 is null) return false;
                if (l2 is not null && k3 is not null) { a = k1; aOff = l2; b = k3; }
                else if (k2 is not null && l3 is not null) { a = k1; b = k2; bOff = l3; }
                else return false;
                return Pair(a, aOff, b, bOff, out x, out y);
            }
            case 4:
            {
                var (k1, l1) = items[0];
                var (k2, l2) = items[1];
                var (k3, l3) = items[2];
                var (k4, l4) = items[3];
                if (k1 is null || l1 is not null || k2 is not null || l2 is null || k3 is null || l3 is not null || k4 is not null || l4 is null)
                    return false;
                return Pair(k1, l2, k3, l4, out x, out y);
            }
            default:
                return false;
        }
    }

    /// <summary>两个（可带偏移的）关键字分配到水平与垂直轴；center 取剩下的轴。带偏移的关键字不能是 center。</summary>
    static bool Pair(string a, CalcNode? aOff, string b, CalcNode? bOff, out CalcNode x, out CalcNode y)
    {
        x = y = CalcLeaf.Percent(50);
        if (aOff is not null && a == "center" || bOff is not null && b == "center") return false;
        if (a is "top" or "bottom" || b is "left" or "right")
        {
            (a, b) = (b, a);
            (aOff, bOff) = (bOff, aOff);
        }
        if (a is not ("left" or "right" or "center") || b is not ("top" or "bottom" or "center")) return false;
        x = KeywordEdge(a, aOff);
        y = KeywordEdge(b, bOff);
        return true;
    }

    static CalcNode KeywordEdge(string keyword, CalcNode? offset) => keyword switch
    {
        "left" or "top" => Edge(false, offset),
        "right" or "bottom" => Edge(true, offset),
        _ => CalcLeaf.Percent(50),
    };

    // ------------------------------------------------------------ size

    /// <summary><c>&lt;bg-size&gt;# = [ &lt;length-percentage [0,∞]&gt; | auto ]{1,2} | cover | contain</c></summary>
    public static CssValue? SizeList(ref ValueReader r)
    {
        var items = List<SpecifiedBackgroundSize>(ref r, Size);
        return items is null ? null : new BackgroundSizeListValue(items.ToArray());
    }

    internal static bool Size(ref ValueReader r, out SpecifiedBackgroundSize size)
    {
        size = SpecifiedBackgroundSize.Auto;
        if (r.TryIdent("cover")) { size = new SpecifiedBackgroundSize(CssBackgroundSizeKind.Cover, null, null); return true; }
        if (r.TryIdent("contain")) { size = new SpecifiedBackgroundSize(CssBackgroundSizeKind.Contain, null, null); return true; }
        var parts = new CalcNode?[2];
        int n = 0;
        while (n < 2 && !r.AtEnd)
        {
            int save = r.Position;
            var v = r.Next();
            if (v is CssToken t && t.IsIdent("auto")) { parts[n++] = null; continue; }
            var node = ValueParsers.LengthPercentageNode(v, nonNegative: true);
            if (node is not null) { parts[n++] = node; continue; }
            r.Position = save;
            break;
        }
        if (n == 0) return false;
        // 只给一个值时高度为 auto
        size = new SpecifiedBackgroundSize(CssBackgroundSizeKind.Explicit, parts[0], n > 1 ? parts[1] : null);
        return true;
    }

    // ------------------------------------------------------------ repeat

    /// <summary><c>&lt;repeat-style&gt;# = repeat-x | repeat-y | [ repeat | space | round | no-repeat ]{1,2}</c></summary>
    public static CssValue? RepeatList(ref ValueReader r)
    {
        var items = List<CssBackgroundRepeat>(ref r, Repeat);
        return items is null ? null : new PrecomputedValue<CssList<CssBackgroundRepeat>>(new CssList<CssBackgroundRepeat>(items.ToArray()));
    }

    internal static bool Repeat(ref ValueReader r, out CssBackgroundRepeat repeat)
    {
        repeat = CssBackgroundRepeat.Repeat;
        var k = r.PeekIdentLower();
        if (k == "repeat-x") { r.Advance(); repeat = new(CssBackgroundRepeatStyle.Repeat, CssBackgroundRepeatStyle.NoRepeat); return true; }
        if (k == "repeat-y") { r.Advance(); repeat = new(CssBackgroundRepeatStyle.NoRepeat, CssBackgroundRepeatStyle.Repeat); return true; }
        if (RepeatStyle(k) is not { } x) return false;
        r.Advance();
        var y = x;
        if (RepeatStyle(r.PeekIdentLower()) is { } second)
        {
            r.Advance();
            y = second;
        }
        repeat = new CssBackgroundRepeat(x, y);
        return true;
    }

    static CssBackgroundRepeatStyle? RepeatStyle(string? k) => k switch
    {
        "repeat" => CssBackgroundRepeatStyle.Repeat,
        "space" => CssBackgroundRepeatStyle.Space,
        "round" => CssBackgroundRepeatStyle.Round,
        "no-repeat" => CssBackgroundRepeatStyle.NoRepeat,
        _ => null,
    };

    internal static CssBackgroundAttachment? Attachment(string? k) => k switch
    {
        "scroll" => CssBackgroundAttachment.Scroll,
        "fixed" => CssBackgroundAttachment.Fixed,
        "local" => CssBackgroundAttachment.Local,
        _ => null,
    };

    /// <summary><c>&lt;visual-box&gt;</c> 与 <c>background-clip</c> 独有的 <c>text</c>。</summary>
    internal static CssBackgroundClip? Box(string? k) => k switch
    {
        "border-box" => CssBackgroundClip.BorderBox,
        "padding-box" => CssBackgroundClip.PaddingBox,
        "content-box" => CssBackgroundClip.ContentBox,
        "text" => CssBackgroundClip.Text,
        _ => null,
    };
}

/// <summary><c>background</c> 与 <c>background-position</c> 简写。</summary>
internal static partial class Shorthands
{
    /// <summary><c>background-position: &lt;bg-position&gt;#</c> → <c>background-position-x</c>、<c>background-position-y</c>。</summary>
    public static bool BackgroundPosition(IReadOnlyList<CssComponentValue> value, List<PropertyValue> output, CssPropertyId[] longhands)
    {
        var r = new ValueReader(value);
        var xs = new List<CalcNode>();
        var ys = new List<CalcNode>();
        while (true)
        {
            if (!BackgroundParsers.Position(ref r, out var x, out var y) || xs.Count >= 1024) return false;
            xs.Add(x);
            ys.Add(y);
            if (r.AtEnd) break;
            if (!r.TryComma()) return false;
        }
        output.Add(new PropertyValue(longhands[0], new BackgroundPositionListValue(xs.ToArray())));
        output.Add(new PropertyValue(longhands[1], new BackgroundPositionListValue(ys.ToArray())));
        return true;
    }

    /// <summary>
    /// <c>background: [ &lt;bg-layer&gt; , ]* &lt;final-bg-layer&gt;</c>（CSS Backgrounds 3 §3.10）：
    /// <c>&lt;bg-layer&gt; = &lt;bg-image&gt; || &lt;bg-position&gt; [ / &lt;bg-size&gt; ]? || &lt;repeat-style&gt; || &lt;attachment&gt; || &lt;visual-box&gt; || &lt;visual-box&gt;</c>，
    /// 颜色只能出现在最后一层。一个盒关键字同时设置 origin 与 clip，两个时依次为 origin、clip（<c>text</c> 只能作 clip）。
    /// 省略的部分取各长属性的初始值。长属性顺序：color、image、position-x、position-y、size、repeat、attachment、origin、clip。
    /// </summary>
    public static bool Background(IReadOnlyList<CssComponentValue> value, List<PropertyValue> output, CssPropertyId[] longhands)
    {
        var r = new ValueReader(value);
        var layers = new List<SpecifiedImage?>();
        var xs = new List<CalcNode>();
        var ys = new List<CalcNode>();
        var sizes = new List<SpecifiedBackgroundSize>();
        var repeats = new List<CssBackgroundRepeat>();
        var attachments = new List<CssBackgroundAttachment>();
        var origins = new List<CssBackgroundOrigin>();
        var clips = new List<CssBackgroundClip>();
        CssColor? color = null;
        bool dependent = false;
        while (true)
        {
            SpecifiedImage? image = null;
            bool imageSet = false, any = false;
            CalcNode? px = null, py = null;
            SpecifiedBackgroundSize size = SpecifiedBackgroundSize.Auto;
            CssBackgroundRepeat? repeat = null;
            CssBackgroundAttachment? attachment = null;
            CssBackgroundClip? box1 = null, box2 = null;
            while (!r.AtEnd && r.Peek() is not CssToken { Type: CssTokenType.Comma })
            {
                var v = r.Peek()!;
                if (!imageSet)
                {
                    if (v is CssToken n && n.IsIdent("none")) { r.Advance(); imageSet = any = true; continue; }
                    var img = ValueParsers.Image(v);
                    if (img is not null) { r.Advance(); image = img; imageSet = any = true; continue; }
                }
                if (color is null && CssColorParser.TryParse(v, out var c)) { r.Advance(); color = c; any = true; continue; }
                var k = r.PeekIdentLower();
                if (repeat is null && BackgroundParsers.Repeat(ref r, out var rep)) { repeat = rep; any = true; continue; }
                if (attachment is null && BackgroundParsers.Attachment(k) is { } att) { r.Advance(); attachment = att; any = true; continue; }
                if (box2 is null && BackgroundParsers.Box(k) is { } box)
                {
                    r.Advance();
                    if (box1 is null) box1 = box;
                    else box2 = box;
                    any = true;
                    continue;
                }
                if (px is null)
                {
                    int save = r.Position;
                    if (BackgroundParsers.Position(ref r, out var x, out var y))
                    {
                        px = x;
                        py = y;
                        any = true;
                        if (r.TryDelim('/') && !BackgroundParsers.Size(ref r, out size)) return false;
                        continue;
                    }
                    r.Position = save;
                }
                return false;
            }
            if (!any || layers.Count >= 1024) return false;
            // 盒关键字：一个时 origin 与 clip 相同（text 只设置 clip），两个时依次为 origin、clip
            var origin = CssBackgroundOrigin.PaddingBox;
            var clip = CssBackgroundClip.BorderBox;
            if (box1 is { } b1)
            {
                if (box2 is { } b2)
                {
                    if (b1 == CssBackgroundClip.Text) return false;
                    origin = (CssBackgroundOrigin)b1;
                    clip = b2;
                }
                else
                {
                    if (b1 != CssBackgroundClip.Text) origin = (CssBackgroundOrigin)b1;
                    clip = b1;
                }
            }
            dependent |= image?.IsContextDependent ?? false;
            layers.Add(image);
            xs.Add(px ?? CalcLeaf.Percent(0));
            ys.Add(py ?? CalcLeaf.Percent(0));
            sizes.Add(size);
            repeats.Add(repeat ?? CssBackgroundRepeat.Repeat);
            attachments.Add(attachment ?? CssBackgroundAttachment.Scroll);
            origins.Add(origin);
            clips.Add(clip);
            if (r.AtEnd) break;
            if (!r.TryComma()) return false;
            // 颜色只能出现在最后一层
            if (color is not null) return false;
        }
        ImageList? computed = null;
        if (!dependent)
        {
            var arr = new CssImage?[layers.Count];
            var ctx = BackgroundParsers.NeutralContext;
            for (int i = 0; i < arr.Length; i++) arr[i] = layers[i]?.Compute(ctx);
            computed = arr.Length == 1 && arr[0] is null ? ImageList.None : new ImageList(arr);
        }
        output.Add(new PropertyValue(longhands[0], color is { } col ? new ColorValue(col) : CssWideKeywordValue.Initial));
        output.Add(new PropertyValue(longhands[1], new ImageListValue(layers.ToArray(), computed)));
        output.Add(new PropertyValue(longhands[2], new BackgroundPositionListValue(xs.ToArray())));
        output.Add(new PropertyValue(longhands[3], new BackgroundPositionListValue(ys.ToArray())));
        output.Add(new PropertyValue(longhands[4], new BackgroundSizeListValue(sizes.ToArray())));
        output.Add(new PropertyValue(longhands[5], new PrecomputedValue<CssList<CssBackgroundRepeat>>(new CssList<CssBackgroundRepeat>(repeats.ToArray()))));
        output.Add(new PropertyValue(longhands[6], new PrecomputedValue<CssList<CssBackgroundAttachment>>(new CssList<CssBackgroundAttachment>(attachments.ToArray()))));
        output.Add(new PropertyValue(longhands[7], new PrecomputedValue<CssList<CssBackgroundOrigin>>(new CssList<CssBackgroundOrigin>(origins.ToArray()))));
        output.Add(new PropertyValue(longhands[8], new PrecomputedValue<CssList<CssBackgroundClip>>(new CssList<CssBackgroundClip>(clips.ToArray()))));
        return true;
    }
}
