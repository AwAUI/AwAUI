using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>滤镜函数的种类（Filter Effects 1）。</summary>
public enum CssFilterKind : byte
{
    Blur,
    Brightness,
    Contrast,
    DropShadow,
    Grayscale,
    HueRotate,
    Invert,
    Opacity,
    Saturate,
    Sepia,
    /// <summary><c>url()</c> 引用的 SVG 滤镜（只解析，不渲染）。</summary>
    Url,

    /// <summary>
    /// 液态玻璃折射（AwAUI 扩展）：<c>refract(&lt;弧面宽度&gt; &lt;位移&gt;? &lt;色散&gt;?)</c>。
    /// <see cref="CssFilterFunction.OffsetX"/> = 弧面宽度（px），<see cref="CssFilterFunction.Amount"/> = 位移（px，可为负），
    /// <see cref="CssFilterFunction.OffsetY"/> = 色散 ∈ [0, 1]。
    /// </summary>
    Refract,

    /// <summary>
    /// 液态玻璃边缘高光（AwAUI 扩展）：<c>specular(&lt;强度&gt;? &lt;光源角&gt;? &lt;带宽&gt;?)</c>。
    /// <see cref="CssFilterFunction.Amount"/> = 强度 ∈ [0, 1]，<see cref="CssFilterFunction.OffsetX"/> = 光源角（度，0 = 上方，顺时针），
    /// <see cref="CssFilterFunction.OffsetY"/> = 带宽（px）。
    /// </summary>
    Specular,
}

/// <summary>
/// 一个滤镜函数的计算值。<see cref="Amount"/>：blur 为半径（px），hue-rotate 为度，其余为比例（100% = 1；grayscale、invert、
/// opacity、sepia 已钳制到 [0, 1]）。drop-shadow 的偏移与模糊在 <see cref="OffsetX"/>、<see cref="OffsetY"/>、<see cref="Amount"/>，颜色在 <see cref="Color"/>。
/// </summary>
public readonly struct CssFilterFunction : IEquatable<CssFilterFunction>
{
    public CssFilterFunction(CssFilterKind kind, float amount, float offsetX = 0, float offsetY = 0, CssColor color = default, string? url = null)
    {
        Kind = kind;
        Amount = amount;
        OffsetX = offsetX;
        OffsetY = offsetY;
        Color = color;
        Url = url;
    }

    public CssFilterKind Kind { get; }
    public float Amount { get; }
    public float OffsetX { get; }
    public float OffsetY { get; }

    /// <summary>drop-shadow 的颜色（未指定为 currentColor）。</summary>
    public CssColor Color { get; }

    /// <summary><c>url()</c> 的地址。</summary>
    public string? Url { get; }

    public bool Equals(CssFilterFunction o) => Kind == o.Kind && Amount == o.Amount && OffsetX == o.OffsetX && OffsetY == o.OffsetY && Color.Equals(o.Color) && Url == o.Url;
    public override bool Equals(object? obj) => obj is CssFilterFunction f && Equals(f);
    public override int GetHashCode() => HashCodeCompat.Combine((int)Kind, Amount.GetHashCode(), OffsetX.GetHashCode(), Color.GetHashCode());

    public override string ToString()
    {
        string n = ValueText.Number(Amount);
        return Kind switch
        {
            CssFilterKind.Blur => "blur(" + ValueText.Px(Amount) + ")",
            CssFilterKind.Brightness => "brightness(" + n + ")",
            CssFilterKind.Contrast => "contrast(" + n + ")",
            CssFilterKind.Grayscale => "grayscale(" + n + ")",
            CssFilterKind.HueRotate => "hue-rotate(" + n + "deg)",
            CssFilterKind.Invert => "invert(" + n + ")",
            CssFilterKind.Opacity => "opacity(" + n + ")",
            CssFilterKind.Saturate => "saturate(" + n + ")",
            CssFilterKind.Sepia => "sepia(" + n + ")",
            CssFilterKind.DropShadow => "drop-shadow(" + Color + " " + ValueText.Px(OffsetX) + " " + ValueText.Px(OffsetY) + " " + ValueText.Px(Amount) + ")",
            CssFilterKind.Refract => "refract(" + ValueText.Px(OffsetX) + " " + ValueText.Px(Amount) + " " + ValueText.Number(OffsetY) + ")",
            CssFilterKind.Specular => "specular(" + n + " " + ValueText.Number(OffsetX) + "deg " + ValueText.Px(OffsetY) + ")",
            _ => "url(" + CssSerializer.SerializeString(Url ?? string.Empty) + ")",
        };
    }
}

/// <summary><c>filter</c> / <c>backdrop-filter</c> 的计算值：函数列表；<c>none</c> 为空列表。</summary>
public sealed class CssFilterList : IEquatable<CssFilterList>
{
    public static readonly CssFilterList None = new(Array.Empty<CssFilterFunction>());

    internal CssFilterList(CssFilterFunction[] functions) => _functions = functions;

    readonly CssFilterFunction[] _functions;

    public IReadOnlyList<CssFilterFunction> Functions => _functions;

    public bool IsNone => _functions.Length == 0;

    /// <summary>是否含 <c>url()</c>（本引擎不渲染 SVG 滤镜；浏览器在引用无效时整个滤镜不生效）。</summary>
    public bool HasUrl
    {
        get
        {
            foreach (var f in _functions) if (f.Kind == CssFilterKind.Url) return true;
            return false;
        }
    }

    public bool Equals(CssFilterList? o)
    {
        if (ReferenceEquals(this, o)) return true;
        if (o is null || o._functions.Length != _functions.Length) return false;
        for (int i = 0; i < _functions.Length; i++) if (!_functions[i].Equals(o._functions[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is CssFilterList l && Equals(l);

    public override int GetHashCode()
    {
        int h = _functions.Length;
        foreach (var f in _functions) h = HashCodeCompat.Combine(h, f.GetHashCode());
        return h;
    }

    public override string ToString()
    {
        if (IsNone) return "none";
        var sb = new StringBuilder();
        for (int i = 0; i < _functions.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(_functions[i].ToString());
        }
        return sb.ToString();
    }
}

/// <summary><c>filter</c> 的解析与计算。</summary>
internal static class FilterParsers
{
    internal readonly struct SpecifiedFilter
    {
        public SpecifiedFilter(CssFilterKind kind, double amount, CalcNode? length, CalcNode? x, CalcNode? y, CssColor color, string? url, double amount2 = 0)
        {
            Kind = kind;
            Amount = amount;
            Amount2 = amount2;
            Length = length;
            X = x;
            Y = y;
            Color = color;
            Url = url;
        }

        public CssFilterKind Kind { get; }
        public double Amount { get; }

        /// <summary>第二个数值分量：refract 的色散、specular 的光源角（度）。</summary>
        public double Amount2 { get; }

        /// <summary>blur 半径或 drop-shadow 的模糊（可含 em）。</summary>
        public CalcNode? Length { get; }
        public CalcNode? X { get; }
        public CalcNode? Y { get; }
        public CssColor Color { get; }
        public string? Url { get; }
    }

    internal sealed class FilterListValue : CssValue
    {
        public FilterListValue(SpecifiedFilter[] filters, CssFilterList? computed)
        {
            Filters = filters;
            Computed = computed;
        }

        public SpecifiedFilter[] Filters { get; }
        public CssFilterList? Computed { get; }
    }

    static readonly CssEnvironment s_env = new();

    public static CssValue? FilterList(ref ValueReader r)
    {
        if (r.TryIdent("none")) return new FilterListValue(Array.Empty<SpecifiedFilter>(), CssFilterList.None);
        var list = new List<SpecifiedFilter>();
        while (!r.AtEnd)
        {
            if (list.Count >= 1024) return null;
            var v = r.Next();
            SpecifiedFilter? f = v switch
            {
                CssToken { Type: CssTokenType.Url } u => new SpecifiedFilter(CssFilterKind.Url, 0, null, null, null, default, u.Value),
                CssFunction fn => Function(fn),
                _ => null,
            };
            if (f is null) return null;
            list.Add(f.Value);
        }
        if (list.Count == 0) return null;
        var arr = list.ToArray();
        bool dependent = false;
        foreach (var f in arr)
            if (f.Length is { IsContextDependent: true } || f.X is { IsContextDependent: true } || f.Y is { IsContextDependent: true }
                || f.Color.DependsOnColorScheme) dependent = true;
        return new FilterListValue(arr, dependent ? null : Compute(arr, new LengthContext(16, 16, s_env)));
    }

    internal static CssFilterList Compute(SpecifiedFilter[] arr, in LengthContext ctx)
    {
        var result = new CssFilterFunction[arr.Length];
        for (int i = 0; i < arr.Length; i++)
        {
            var f = arr[i];
            float Px(CalcNode? n, in LengthContext c) => n is null ? 0 : CalcMath.Finite(n.Compute(c).Px);
            result[i] = f.Kind switch
            {
                CssFilterKind.Blur => new CssFilterFunction(CssFilterKind.Blur, Math.Max(0, Px(f.Length, ctx))),
                CssFilterKind.DropShadow => new CssFilterFunction(CssFilterKind.DropShadow, Math.Max(0, Px(f.Length, ctx)), Px(f.X, ctx), Px(f.Y, ctx), ctx.ResolveColor(f.Color)),
                CssFilterKind.Url => new CssFilterFunction(CssFilterKind.Url, 0, url: f.Url),
                // X = 弧面宽度，Y = 位移（未指定时等于弧面宽度），Amount2 = 色散
                CssFilterKind.Refract => RefractValue(Math.Max(0, Px(f.X, ctx)), f.Y is null ? Math.Max(0, Px(f.X, ctx)) : Px(f.Y, ctx), (float)f.Amount2),
                // Amount = 强度，Amount2 = 光源角，Length = 带宽
                CssFilterKind.Specular => new CssFilterFunction(CssFilterKind.Specular, (float)Math.Min(1, Math.Max(0, f.Amount)),
                    CalcMath.Finite(f.Amount2), Math.Max(0, Px(f.Length, ctx))),
                _ => new CssFilterFunction(f.Kind, (float)f.Amount),
            };
        }
        return new CssFilterList(result);
    }

    static CssFilterFunction RefractValue(float bezel, float displacement, float dispersion) =>
        new(CssFilterKind.Refract, CalcMath.Finite(displacement), CalcMath.Finite(bezel), Math.Min(1, Math.Max(0, CalcMath.Finite(dispersion))));

    /// <summary><c>refract()</c> 省略弧面宽度时的默认值（px）。</summary>
    internal const double DefaultRefractBezel = 16;

    /// <summary><c>specular()</c> 的默认值：强度、光源角（度）、带宽（px）。</summary>
    internal const double DefaultSpecularIntensity = 0.5, DefaultSpecularAngle = -45, DefaultSpecularWidth = 3;

    static SpecifiedFilter? Function(CssFunction fn)
    {
        var name = CssSerializer.ToAsciiLower(fn.Name);
        var r = new ValueReader(fn.Arguments);
        switch (name)
        {
            case "url":
                if (r.Next() is CssToken { Type: CssTokenType.String } s && r.AtEnd) return new SpecifiedFilter(CssFilterKind.Url, 0, null, null, null, default, s.Value);
                return null;
            case "blur":
            {
                if (r.AtEnd) return new SpecifiedFilter(CssFilterKind.Blur, 0, null, null, null, default, null);
                var len = ValueParsers.LengthPercentageNode(r.Next(), nonNegative: true, allowPercent: false);
                if (len is null || !r.AtEnd) return null;
                return new SpecifiedFilter(CssFilterKind.Blur, 0, len, null, null, default, null);
            }
            case "hue-rotate":
            {
                double deg = 0;
                if (!r.AtEnd && (!ValueParsers.TryAngle(r.Next(), out deg) || !r.AtEnd)) return null;
                return new SpecifiedFilter(CssFilterKind.HueRotate, deg, null, null, null, default, null);
            }
            case "brightness":
            case "contrast":
            case "grayscale":
            case "invert":
            case "opacity":
            case "saturate":
            case "sepia":
            {
                var kind = name switch
                {
                    "brightness" => CssFilterKind.Brightness,
                    "contrast" => CssFilterKind.Contrast,
                    "grayscale" => CssFilterKind.Grayscale,
                    "invert" => CssFilterKind.Invert,
                    "opacity" => CssFilterKind.Opacity,
                    "saturate" => CssFilterKind.Saturate,
                    _ => CssFilterKind.Sepia,
                };
                double amount = 1;
                if (!r.AtEnd)
                {
                    if (!TransformParsers.NumPct(r.Next()!, out amount) || !r.AtEnd || amount < 0) return null;
                }
                // 这四个函数的值超过 100% 时钳制到 1（Filter Effects 1 §13）
                if (kind is CssFilterKind.Grayscale or CssFilterKind.Invert or CssFilterKind.Opacity or CssFilterKind.Sepia) amount = Math.Min(1, amount);
                return new SpecifiedFilter(kind, amount, null, null, null, default, null);
            }
            case "drop-shadow":
            {
                // <color>? && <length>{2,3}
                CssColor? color = null;
                var lengths = new List<CalcNode>(3);
                bool lengthsDone = false;
                while (!r.AtEnd)
                {
                    var v = r.Peek()!;
                    if (color is null && CssColorParser.TryParse(v, out var c))
                    {
                        if (lengths.Count > 0) lengthsDone = true;
                        r.Advance();
                        color = c;
                        continue;
                    }
                    if (!lengthsDone && lengths.Count < 3 && ValueParsers.LengthPercentageNode(v, nonNegative: false, allowPercent: false) is { } node)
                    {
                        r.Advance();
                        lengths.Add(node);
                        continue;
                    }
                    return null;
                }
                if (lengths.Count < 2) return null;
                if (lengths.Count == 3 && lengths[2] is CalcLeaf { Value: < 0 }) return null;
                return new SpecifiedFilter(CssFilterKind.DropShadow, 0, lengths.Count == 3 ? lengths[2] : null, lengths[0], lengths[1],
                    color ?? CssColor.CurrentColor, null);
            }
            case "refract":
            {
                // [<弧面宽度> <位移>?]? <色散>?：长度依次为弧面宽度、位移；无单位的数为色散（必须在最后）。
                // 无单位的 0 后面还有分量且长度不足两个时按长度 0 处理。
                var lengths = new List<CalcNode>(2);
                double? dispersion = null;
                while (!r.AtEnd)
                {
                    var v = r.Next()!;
                    if (dispersion is not null) return null;
                    if (v is CssToken { Type: CssTokenType.Number } num && !(num.Number == 0 && lengths.Count < 2 && !r.AtEnd))
                    {
                        if (num.Number < 0) return null;
                        dispersion = num.Number;
                        continue;
                    }
                    if (lengths.Count >= 2) return null;
                    var node = ValueParsers.LengthPercentageNode(v, nonNegative: lengths.Count == 0, allowPercent: false);
                    if (node is null) return null;
                    lengths.Add(node);
                }
                CalcNode bezel = lengths.Count > 0 ? lengths[0] : CalcLeaf.Length(CssLength.Px(DefaultRefractBezel));
                return new SpecifiedFilter(CssFilterKind.Refract, 0, null, bezel, lengths.Count > 1 ? lengths[1] : null, default, null,
                    Math.Min(1, dispersion ?? 0));
            }
            case "specular":
            {
                // <强度>? && <光源角>? && <带宽>?（顺序任意）：数或百分比为强度，角度为光源方向，长度为带宽
                double? intensity = null, angle = null;
                CalcNode? width = null;
                while (!r.AtEnd)
                {
                    var v = r.Next()!;
                    if (intensity is null && v is CssToken { Type: CssTokenType.Number or CssTokenType.Percentage } && TransformParsers.NumPct(v, out double amount))
                    {
                        if (amount < 0) return null;
                        intensity = amount;
                        continue;
                    }
                    if (angle is null && v is not CssToken { Type: CssTokenType.Number } && ValueParsers.TryAngle(v, out double deg))
                    {
                        angle = deg;
                        continue;
                    }
                    if (width is null && ValueParsers.LengthPercentageNode(v, nonNegative: true, allowPercent: false) is { } node)
                    {
                        width = node;
                        continue;
                    }
                    return null;
                }
                return new SpecifiedFilter(CssFilterKind.Specular, Math.Min(1, intensity ?? DefaultSpecularIntensity),
                    width ?? CalcLeaf.Length(CssLength.Px(DefaultSpecularWidth)), null, null, default, null, angle ?? DefaultSpecularAngle);
            }
        }
        return null;
    }

    public static CssFilterList ComputeList(CssValue v, in LengthContext ctx, out bool dependent)
    {
        var f = (FilterListValue)v;
        dependent = f.Computed is null;
        return f.Computed ?? Compute(f.Filters, ctx);
    }
}
