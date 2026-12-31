using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

// border-image（CSS Backgrounds 3 §6）的计算值与解析器：border-image-source / -slice / -width / -outset / -repeat，
// 以及 border-image 与 -webkit-border-image 简写。绘制见 AwAUI.UI 的 BoxPainter.BorderImage.cs。

/// <summary><c>border-image-slice</c> 的计算值：四边（上、右、下、左）的数（图像像素）或百分比（相对图像尺寸），以及 <c>fill</c>。</summary>
public readonly struct CssBorderImageSlice : IEquatable<CssBorderImageSlice>
{
    public CssBorderImageSlice(float top, float right, float bottom, float left, byte percentMask, bool fill)
    {
        Top = top;
        Right = right;
        Bottom = bottom;
        Left = left;
        PercentMask = (byte)(percentMask & 0xF);
        Fill = fill;
    }

    public float Top { get; }
    public float Right { get; }
    public float Bottom { get; }
    public float Left { get; }

    /// <summary>第 i 位（0..3 依次为上、右、下、左）为 1 表示该边是百分比。</summary>
    public byte PercentMask { get; }

    /// <summary><c>fill</c>：保留中间部分（画在内边距盒范围内）。</summary>
    public bool Fill { get; }

    /// <summary>第 <paramref name="side"/> 条边（0..3）的值。</summary>
    public float this[int side] => side switch { 0 => Top, 1 => Right, 2 => Bottom, _ => Left };

    public bool IsPercent(int side) => (PercentMask & (1 << side)) != 0;

    /// <summary>
    /// 第 <paramref name="side"/> 条边的切片量（图像坐标）：百分比相对图像在该方向的尺寸（上下边相对高度、左右边相对宽度），
    /// 数直接是图像坐标；结果钳制到 [0, 尺寸]（规范：超出图像尺寸按 100% 处理）。
    /// </summary>
    public float Resolve(int side, float imageWidth, float imageHeight)
    {
        float extent = side is 0 or 2 ? imageHeight : imageWidth;
        float v = IsPercent(side) ? this[side] * extent / 100 : this[side];
        if (!(v > 0)) return 0;
        return v > extent ? extent : v;
    }

    public bool Equals(CssBorderImageSlice o) =>
        Top.Equals(o.Top) && Right.Equals(o.Right) && Bottom.Equals(o.Bottom) && Left.Equals(o.Left) && PercentMask == o.PercentMask && Fill == o.Fill;

    public override bool Equals(object? obj) => obj is CssBorderImageSlice s && Equals(s);

    public override int GetHashCode() =>
        HashCodeCompat.Combine(HashCodeCompat.Combine(Top.GetHashCode(), Right.GetHashCode(), Bottom.GetHashCode(), Left.GetHashCode()), PercentMask, Fill ? 1 : 0);

    public override string ToString()
    {
        var self = this;
        string Side(int i) => self.IsPercent(i) ? ValueText.Percent(self[i]) : ValueText.Number(self[i]);
        var sb = new StringBuilder();
        BorderImageParsers.WriteSides(sb, Side(0), Side(1), Side(2), Side(3));
        if (Fill) sb.Append(" fill");
        return sb.ToString();
    }
}

/// <summary><c>border-image-width</c> / <c>border-image-outset</c> 一条边的种类。</summary>
public enum CssBorderImageLengthKind : byte
{
    /// <summary>长度（width 还可以是百分比，相对边框图像区域）。</summary>
    Length,

    /// <summary>数：边框宽度（border-width）的倍数。</summary>
    Number,

    /// <summary><c>auto</c>（仅 width）：取对应切片的固有尺寸，图像没有固有尺寸时取边框宽度。</summary>
    Auto,
}

/// <summary><c>border-image-width</c> / <c>border-image-outset</c> 一条边的计算值。</summary>
public readonly struct CssBorderImageLength : IEquatable<CssBorderImageLength>
{
    public CssBorderImageLength(CssBorderImageLengthKind kind, LengthPercentage length, float number)
    {
        Kind = kind;
        Length = length;
        Number = number;
    }

    public CssBorderImageLengthKind Kind { get; }

    /// <summary><see cref="CssBorderImageLengthKind.Length"/> 时的长度（百分比相对边框图像区域在该方向的尺寸）。</summary>
    public LengthPercentage Length { get; }

    /// <summary><see cref="CssBorderImageLengthKind.Number"/> 时的倍数。</summary>
    public float Number { get; }

    /// <summary>
    /// 解析为 px：长度按 <paramref name="percentBasis"/> 解析百分比，数乘以 <paramref name="borderWidth"/>，auto 取 <paramref name="auto"/>。
    /// 负值与非有限值按 0。
    /// </summary>
    public float Resolve(float percentBasis, float borderWidth, float auto)
    {
        float v = Kind switch
        {
            CssBorderImageLengthKind.Length => Length.Resolve(percentBasis),
            CssBorderImageLengthKind.Number => Number * borderWidth,
            _ => auto,
        };
        return v > 0 && !float.IsInfinity(v) ? v : 0;
    }

    public bool Equals(CssBorderImageLength o) => Kind == o.Kind && Length.Equals(o.Length) && Number.Equals(o.Number);
    public override bool Equals(object? obj) => obj is CssBorderImageLength l && Equals(l);
    public override int GetHashCode() => HashCodeCompat.Combine((int)Kind, Length.GetHashCode(), Number.GetHashCode());

    public override string ToString() => Kind switch
    {
        CssBorderImageLengthKind.Length => Length.ToString(),
        CssBorderImageLengthKind.Number => ValueText.Number(Number),
        _ => "auto",
    };
}

/// <summary><c>border-image-width</c> / <c>border-image-outset</c> 的计算值：上、右、下、左。</summary>
public readonly struct CssBorderImageSides : IEquatable<CssBorderImageSides>
{
    public CssBorderImageSides(CssBorderImageLength top, CssBorderImageLength right, CssBorderImageLength bottom, CssBorderImageLength left)
    {
        Top = top;
        Right = right;
        Bottom = bottom;
        Left = left;
    }

    public CssBorderImageLength Top { get; }
    public CssBorderImageLength Right { get; }
    public CssBorderImageLength Bottom { get; }
    public CssBorderImageLength Left { get; }

    public CssBorderImageLength this[int side] => side switch { 0 => Top, 1 => Right, 2 => Bottom, _ => Left };

    /// <summary>四边都是 0（长度 0 或数 0）：outset 的初始值，绘制时不必外扩。</summary>
    public bool IsZero
    {
        get
        {
            for (int i = 0; i < 4; i++)
            {
                var s = this[i];
                if (s.Kind == CssBorderImageLengthKind.Auto) return false;
                if (s.Kind == CssBorderImageLengthKind.Number ? s.Number != 0 : !(s.Length.IsFixed && s.Length.Length == 0)) return false;
            }
            return true;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public bool Equals(CssBorderImageSides o) => Top.Equals(o.Top) && Right.Equals(o.Right) && Bottom.Equals(o.Bottom) && Left.Equals(o.Left);
    public override bool Equals(object? obj) => obj is CssBorderImageSides s && Equals(s);
    public override int GetHashCode() => HashCodeCompat.Combine(Top.GetHashCode(), Right.GetHashCode(), Bottom.GetHashCode(), Left.GetHashCode());

    public override string ToString()
    {
        var sb = new StringBuilder();
        BorderImageParsers.WriteSides(sb, Top.ToString(), Right.ToString(), Bottom.ToString(), Left.ToString());
        return sb.ToString();
    }
}

/// <summary><c>border-image-repeat</c> 的一个方向。</summary>
public enum CssBorderImageRepeatStyle : byte
{
    Stretch,
    Repeat,
    Round,
    Space,
}

/// <summary><c>border-image-repeat</c> 的计算值：水平方向（上、下边与中间的横向）与垂直方向（左、右边与中间的纵向）。</summary>
public readonly struct CssBorderImageRepeat : IEquatable<CssBorderImageRepeat>
{
    public CssBorderImageRepeat(CssBorderImageRepeatStyle horizontal, CssBorderImageRepeatStyle vertical)
    {
        Horizontal = horizontal;
        Vertical = vertical;
    }

    public CssBorderImageRepeatStyle Horizontal { get; }
    public CssBorderImageRepeatStyle Vertical { get; }

    public bool Equals(CssBorderImageRepeat o) => Horizontal == o.Horizontal && Vertical == o.Vertical;
    public override bool Equals(object? obj) => obj is CssBorderImageRepeat r && Equals(r);
    public override int GetHashCode() => HashCodeCompat.Combine((int)Horizontal, (int)Vertical);

    public override string ToString()
    {
        static string N(CssBorderImageRepeatStyle s) => s switch
        {
            CssBorderImageRepeatStyle.Repeat => "repeat",
            CssBorderImageRepeatStyle.Round => "round",
            CssBorderImageRepeatStyle.Space => "space",
            _ => "stretch",
        };
        return Horizontal == Vertical ? N(Horizontal) : N(Horizontal) + " " + N(Vertical);
    }
}

/// <summary>border-image 各长属性的解析与计算。</summary>
internal static class BorderImageParsers
{
    static readonly CssEnvironment s_env = new();

    /// <summary>按 CSS 的最短形式写出四边（上、右、下、左）。</summary>
    internal static void WriteSides(StringBuilder sb, string top, string right, string bottom, string left)
    {
        sb.Append(top);
        if (left != right) sb.Append(' ').Append(right).Append(' ').Append(bottom).Append(' ').Append(left);
        else if (bottom != top) sb.Append(' ').Append(right).Append(' ').Append(bottom);
        else if (right != top) sb.Append(' ').Append(right);
    }

    /// <summary><c>border-image-source: none | &lt;image&gt;</c>（单个图像，计算值为单层的 <see cref="ImageList"/>）。</summary>
    public static CssValue? SingleImage(ref ValueReader r)
    {
        int save = r.Position;
        var v = r.Next();
        if (v is CssToken t && t.IsIdent("none")) return new ImageListValue(new SpecifiedImage?[] { null }, ImageList.None);
        var img = ValueParsers.Image(v);
        if (img is null)
        {
            // 失败时不消费（简写按任意顺序逐项尝试）
            r.Position = save;
            return null;
        }
        ImageList? computed = img.IsContextDependent ? null : new ImageList(new CssImage?[] { img.Compute(new LengthContext(16, 16, s_env)) });
        return new ImageListValue(new SpecifiedImage?[] { img }, computed);
    }

    /// <summary><c>border-image-slice: [ &lt;number [0,∞]&gt; | &lt;percentage [0,∞]&gt; ]{1,4} &amp;&amp; fill?</c></summary>
    public static CssValue? Slice(ref ValueReader r)
    {
        var values = new float[4];
        byte mask = 0;
        int n = 0;
        bool fill = false;
        int start = r.Position;
        while (!r.AtEnd)
        {
            // fill 只能在数列之前或之后（不能插在中间）：数列之后读到 fill 即结束
            if (!fill && r.TryIdent("fill"))
            {
                fill = true;
                if (n > 0) break;
                continue;
            }
            if (n == 4) break;
            int save = r.Position;
            var v = r.Next();
            if (!TryNumberOrPercent(v, out float value, out bool percent))
            {
                r.Position = save;
                break;
            }
            values[n] = value;
            if (percent) mask |= (byte)(1 << n);
            n++;
        }
        if (n == 0)
        {
            r.Position = start;
            return null;
        }
        // 1–4 个值按盒子规则补齐（右缺省 = 上，下缺省 = 上，左缺省 = 右）
        float top = values[0], right = n > 1 ? values[1] : top, bottom = n > 2 ? values[2] : top, left = n > 3 ? values[3] : right;
        int pt = mask & 1, pr = n > 1 ? (mask >> 1) & 1 : pt, pb = n > 2 ? (mask >> 2) & 1 : pt, pl = n > 3 ? (mask >> 3) & 1 : pr;
        return new PrecomputedValue<CssBorderImageSlice>(new CssBorderImageSlice(top, right, bottom, left, (byte)(pt | pr << 1 | pb << 2 | pl << 3), fill));
    }

    static bool TryNumberOrPercent(CssComponentValue? v, out float value, out bool percent)
    {
        value = 0;
        percent = false;
        if (v is CssToken { Type: CssTokenType.Percentage } p)
        {
            if (p.Number < 0) return false;
            value = (float)p.Number;
            percent = true;
            return true;
        }
        var node = ValueParsers.NumberNode(v, nonNegative: true);
        if (node is null) return false;
        double d = node.Compute(new LengthContext(16, 16, s_env)).Number;
        value = (float)Math.Max(0, CalcMath.FiniteDouble(d));
        return true;
    }

    /// <summary>width / outset 的指定值：每边一个（种类、长度或数的节点）。</summary>
    internal sealed class SidesValue : CssValue
    {
        public SidesValue(CssBorderImageLengthKind[] kinds, CalcNode?[] nodes)
        {
            Kinds = kinds;
            Nodes = nodes;
        }

        public CssBorderImageLengthKind[] Kinds { get; }
        public CalcNode?[] Nodes { get; }

        public bool UsesViewport
        {
            get
            {
                foreach (var n in Nodes)
                    if (n is { UsesViewport: true }) return true;
                return false;
            }
        }
    }

    /// <summary><c>border-image-width: [ &lt;length-percentage [0,∞]&gt; | &lt;number [0,∞]&gt; | auto ]{1,4}</c></summary>
    public static CssValue? Width(ref ValueReader r) => Sides(ref r, outset: false);

    /// <summary><c>border-image-outset: [ &lt;length [0,∞]&gt; | &lt;number [0,∞]&gt; ]{1,4}</c></summary>
    public static CssValue? Outset(ref ValueReader r) => Sides(ref r, outset: true);

    static CssValue? Sides(ref ValueReader r, bool outset)
    {
        var kinds = new CssBorderImageLengthKind[4];
        var nodes = new CalcNode?[4];
        int n = 0;
        while (n < 4 && !r.AtEnd)
        {
            int save = r.Position;
            var v = r.Next();
            if (!outset && v is CssToken t && t.IsIdent("auto"))
            {
                kinds[n++] = CssBorderImageLengthKind.Auto;
                continue;
            }
            // 单独的 0 是数（0 倍边框宽度）还是长度不影响结果；数优先（与规范的语法顺序无关，计算值相同）
            var num = ValueParsers.NumberNode(v, nonNegative: true);
            if (num is not null)
            {
                kinds[n] = CssBorderImageLengthKind.Number;
                nodes[n++] = num;
                continue;
            }
            var len = ValueParsers.LengthPercentageNode(v, nonNegative: true, allowPercent: !outset);
            if (len is not null)
            {
                kinds[n] = CssBorderImageLengthKind.Length;
                nodes[n++] = len;
                continue;
            }
            r.Position = save;
            break;
        }
        if (n == 0) return null;
        for (int i = n; i < 4; i++)
        {
            int from = i == 3 ? 1 : 0;
            kinds[i] = kinds[from];
            nodes[i] = nodes[from];
        }
        return new SidesValue(kinds, nodes);
    }

    public static CssBorderImageSides ComputeSides(CssValue v, in LengthContext ctx)
    {
        var s = (SidesValue)v;
        var context = ctx;
        CssBorderImageLength Side(int i)
        {
            var node = s.Nodes[i];
            switch (s.Kinds[i])
            {
                case CssBorderImageLengthKind.Number:
                    return new CssBorderImageLength(CssBorderImageLengthKind.Number, default,
                        (float)Math.Max(0, CalcMath.FiniteDouble(node!.Compute(context).Number)));
                case CssBorderImageLengthKind.Length:
                    return new CssBorderImageLength(CssBorderImageLengthKind.Length, node!.Compute(context).ToLengthPercentage(), 0);
                default:
                    return new CssBorderImageLength(CssBorderImageLengthKind.Auto, default, 0);
            }
        }
        return new CssBorderImageSides(Side(0), Side(1), Side(2), Side(3));
    }

    /// <summary><c>border-image-repeat: [ stretch | repeat | round | space ]{1,2}</c></summary>
    public static CssValue? Repeat(ref ValueReader r)
    {
        if (!TryRepeatStyle(ref r, out var h)) return null;
        var v = h;
        if (!r.AtEnd && TryRepeatStyle(ref r, out var second)) v = second;
        return new PrecomputedValue<CssBorderImageRepeat>(new CssBorderImageRepeat(h, v));
    }

    static bool TryRepeatStyle(ref ValueReader r, out CssBorderImageRepeatStyle style)
    {
        style = r.PeekIdentLower() switch
        {
            "stretch" => CssBorderImageRepeatStyle.Stretch,
            "repeat" => CssBorderImageRepeatStyle.Repeat,
            "round" => CssBorderImageRepeatStyle.Round,
            "space" => CssBorderImageRepeatStyle.Space,
            _ => (CssBorderImageRepeatStyle)255,
        };
        if ((byte)style == 255) return false;
        r.Next();
        return true;
    }
}

internal static partial class Shorthands
{
    /// <summary>
    /// <c>border-image: &lt;'border-image-source'&gt; || &lt;'border-image-slice'&gt; [ / &lt;'border-image-width'&gt; | / &lt;'border-image-width'&gt;? / &lt;'border-image-outset'&gt; ]? || &lt;'border-image-repeat'&gt;</c>。
    /// 长属性顺序：source、slice、width、outset、repeat。省略的子属性取初始值。
    /// </summary>
    public static bool BorderImage(IReadOnlyList<CssComponentValue> value, List<PropertyValue> output, CssPropertyId[] longhands)
        => BorderImageCore(value, output, longhands, defaultFill: false);

    /// <summary>
    /// <c>-webkit-border-image</c>：语法同 <c>border-image</c>，但切片总是保留中间部分（WebKit / Chromium 的旧行为：没有 <c>fill</c> 也画中间）。
    /// </summary>
    public static bool WebkitBorderImage(IReadOnlyList<CssComponentValue> value, List<PropertyValue> output, CssPropertyId[] longhands)
        => BorderImageCore(value, output, longhands, defaultFill: true);

    static bool BorderImageCore(IReadOnlyList<CssComponentValue> value, List<PropertyValue> output, CssPropertyId[] longhands, bool defaultFill)
    {
        var r = new ValueReader(value);
        CssValue? source = null, slice = null, width = null, outset = null, repeat = null;
        if (r.AtEnd) return false;
        // 单独的 none：只有 source = none，其余取初始值
        while (!r.AtEnd)
        {
            if (source is null && (source = BorderImageParsers.SingleImage(ref r)) is not null) continue;
            if (slice is null)
            {
                int save = r.Position;
                slice = BorderImageParsers.Slice(ref r);
                if (slice is not null)
                {
                    // [ / width ]? [ / outset ]?
                    if (r.TryDelim('/'))
                    {
                        width = BorderImageParsers.Width(ref r);
                        if (r.TryDelim('/'))
                        {
                            outset = BorderImageParsers.Outset(ref r);
                            if (outset is null) return false;
                        }
                        else if (width is null) return false;
                    }
                    continue;
                }
                r.Position = save;
            }
            if (repeat is null && (repeat = BorderImageParsers.Repeat(ref r)) is not null) continue;
            return false;
        }
        if (defaultFill)
        {
            // 没有写切片时也要保留中间部分：初始值 100% 加 fill
            var s = slice is PrecomputedValue<CssBorderImageSlice> ps ? ps.Value : new CssBorderImageSlice(100, 100, 100, 100, 0xF, false);
            slice = new PrecomputedValue<CssBorderImageSlice>(new CssBorderImageSlice(s.Top, s.Right, s.Bottom, s.Left, s.PercentMask, true));
        }
        output.Add(new PropertyValue(longhands[0], source ?? CssWideKeywordValue.Initial));
        output.Add(new PropertyValue(longhands[1], slice ?? CssWideKeywordValue.Initial));
        output.Add(new PropertyValue(longhands[2], width ?? CssWideKeywordValue.Initial));
        output.Add(new PropertyValue(longhands[3], outset ?? CssWideKeywordValue.Initial));
        output.Add(new PropertyValue(longhands[4], repeat ?? CssWideKeywordValue.Initial));
        return true;
    }
}
