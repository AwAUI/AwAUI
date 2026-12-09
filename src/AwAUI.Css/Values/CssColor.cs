using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>
/// 颜色的计算值：具体的 sRGB 颜色、保留为关键字的 <c>currentColor</c>（使用时取元素的 <c>color</c>，design/08），
/// 或引用了 <c>currentColor</c> 的 <c>color-mix()</c>（在使用值阶段按元素的 <c>color</c> 求值，CSS Color 5 §2）。
/// 指定值中还可能是 <c>light-dark()</c>（或含它的 <c>color-mix()</c>）：它在计算值阶段按元素的 used color-scheme 选定分支
/// （<see cref="ResolveColorScheme"/>，由级联调用），所以计算样式中通常不会出现。
/// <para>
/// 所有颜色函数（<c>oklch()</c>、<c>lab()</c>、<c>color(display-p3 …)</c> 等）在解析时以双精度换算为 sRGB 并按分量裁剪
/// （与浏览器的实际渲染一致，见 <see cref="CssColorMath"/>），<see cref="Value"/> 是单精度的结果。
/// </para>
/// </summary>
/// <summary>非具体 sRGB 颜色的延迟变体封闭基类（C# 15 <c>closed</c>：省去 <see cref="CssColor"/> 的独立判别字节与 8B 对齐填充，将结构体从 32B 压缩至 24B）。</summary>
internal closed class CssDeferredColor
{
    internal static readonly CurrentColorSentinel Current = new();
    internal sealed class CurrentColorSentinel : CssDeferredColor;
}

public readonly struct CssColor : IEquatable<CssColor>
{
    readonly CssDeferredColor? _expr;
    readonly Color _value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CssColor(Color value)
    {
        _expr = null;
        _value = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    CssColor(CssDeferredColor expr)
    {
        _expr = expr;
        _value = default;
    }

    internal static CssColor Deferred(CssColorMixExpression mix) => new(mix);

    internal static CssColor Deferred(CssLightDarkExpression lightDark) => new(lightDark);

    internal static CssColor Deferred(CssSystemColorExpression system) => new(system);

    /// <summary>系统颜色关键字（如 <c>Canvas</c>）：计算值阶段按 used color-scheme 与环境选定。</summary>
    public static CssColor System(CssSystemColor color) => Deferred(CssSystemColorExpression.Of(color));

    internal CssDeferredColor? DeferredExpr => _expr;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static CssColor FromRaw(CssDeferredColor? expr, Color srgb) => expr is null ? new CssColor(srgb) : new CssColor(expr);

    /// <summary>是否为（尚未选定的）系统颜色关键字本身。</summary>
    public bool IsSystemColor => _expr is CssSystemColorExpression;

    /// <summary>延迟求值的 <c>color-mix()</c>；其余为 null。</summary>
    internal CssColorMixExpression? MixExpression => _expr as CssColorMixExpression;

    /// <summary>转为解析期的颜色表示（具体颜色按 sRGB）。</summary>
    internal ParsedColor ToParsed() => _expr switch
    {
        null => ParsedColor.Of(WideColor.FromSrgb(_value)),
        CssDeferredColor.CurrentColorSentinel => ParsedColor.Current,
        CssColorMixExpression mix => ParsedColor.Of(mix),
        CssLightDarkExpression ld => ParsedColor.Of(ld),
        CssSystemColorExpression sys => ParsedColor.Of(sys),
    };

    /// <summary>
    /// 是否含 <c>light-dark()</c> 或系统颜色：计算值取决于元素的 used color-scheme（<c>color-scheme</c> 属性与环境的
    /// <c>prefers-color-scheme</c>）与环境的系统调色板，由级联在计算值阶段经 <see cref="ResolveColorScheme(in ColorSchemeContext)"/> 选定。
    /// </summary>
    internal bool DependsOnColorScheme => _expr switch
    {
        null or CssDeferredColor.CurrentColorSentinel => false,
        CssColorMixExpression mix => mix.UsesColorScheme,
        CssLightDarkExpression or CssSystemColorExpression => true,
    };

    /// <summary>是否含系统颜色（自身或嵌套在 <c>color-mix()</c> / <c>light-dark()</c> 中）：计算值依赖环境的系统调色板。</summary>
    internal bool UsesSystemColor => _expr is not (null or CssDeferredColor.CurrentColorSentinel) && ToParsed().UsesSystemColor;

    /// <summary>
    /// 按 used color-scheme 选定 <c>light-dark()</c> 的分支（嵌套在 <c>color-mix()</c> 中的也一样）。结果不再依赖 color-scheme；
    /// 仍引用 <c>currentColor</c> 时保留为 <c>currentColor</c> 或延迟的 <c>color-mix()</c>。
    /// </summary>
    internal CssColor ResolveColorScheme(bool dark) => ResolveColorScheme(new ColorSchemeContext(dark, null));

    /// <summary>按 used color-scheme 选定 <c>light-dark()</c> 的分支并把系统颜色换成 <paramref name="context"/> 中环境的取值。</summary>
    internal CssColor ResolveColorScheme(in ColorSchemeContext context) => DependsOnColorScheme ? ToParsed().ResolveColorScheme(context).ToCssColor() : this;

    /// <summary><c>currentColor</c>。</summary>
    public static CssColor CurrentColor => new(CssDeferredColor.Current);

    public static CssColor Transparent => new(Color.Transparent);

    /// <summary>具体颜色；<see cref="IsCurrentColor"/> 或 <see cref="DependsOnCurrentColor"/> 为真时无意义（为透明）。</summary>
    public Color Value => _value;

    /// <summary>是否为 <c>currentColor</c> 关键字本身。</summary>
    public bool IsCurrentColor => ReferenceEquals(_expr, CssDeferredColor.Current);

    /// <summary>
    /// 值是否依赖元素的 <c>color</c>（<c>currentColor</c>、含 <c>currentColor</c> 的 <c>color-mix()</c>，
    /// 或尚未按 color-scheme 选定的 <c>light-dark()</c>）。
    /// </summary>
    public bool DependsOnCurrentColor => _expr is not null;

    /// <summary>
    /// 得到使用值：<c>currentColor</c> 取 <paramref name="currentColor"/>；含 <c>currentColor</c> 的 <c>color-mix()</c> 在此时求值。
    /// 未经级联选定的 <c>light-dark()</c>（只在绕过级联直接使用指定值时出现）按浅色分支求值。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Color Resolve(Color currentColor) => _expr is null ? _value : ResolveDeferred(currentColor);

    Color ResolveDeferred(Color currentColor) => _expr! switch
    {
        CssDeferredColor.CurrentColorSentinel => currentColor,
        CssColorMixExpression mix => mix.Resolve(currentColor),
        CssLightDarkExpression or CssSystemColorExpression => CssColorMath.ToSrgb(ToParsed().ResolveWide(currentColor)),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(CssColor other)
    {
        if (ReferenceEquals(_expr, other._expr))
            return _expr is not null || _value.Equals(other._value);
        return _expr is not null && other._expr is not null && _expr.Equals(other._expr);
    }

    public override bool Equals(object? obj) => obj is CssColor c && Equals(c);
    public override int GetHashCode() => _expr is null ? _value.GetHashCode() : ReferenceEquals(_expr, CssDeferredColor.Current) ? 1 : _expr.GetHashCode();
    public static bool operator ==(CssColor a, CssColor b) => a.Equals(b);
    public static bool operator !=(CssColor a, CssColor b) => !a.Equals(b);

    /// <summary>按 CSSOM 的规则序列化：不透明为 <c>rgb(r, g, b)</c>，否则 <c>rgba(r, g, b, a)</c>；延迟的 <c>color-mix()</c> 按其源文本。</summary>
    public override string ToString()
    {
        switch (_expr)
        {
            case CssDeferredColor.CurrentColorSentinel: return "currentcolor";
            case CssColorMixExpression mix: return mix.Text;
            case CssLightDarkExpression ld: return ld.Text;
            case CssSystemColorExpression sys: return sys.Text;
        }
        var c = _value;
        int r = To8(c.R), g = To8(c.G), b = To8(c.B);
        if (c.A >= 1f) return string.Format(CultureInfo.InvariantCulture, "rgb({0}, {1}, {2})", r, g, b);
        double a = Math.Round(Math.Max(0, Math.Min(1, (double)c.A)), 3);
        return string.Format(CultureInfo.InvariantCulture, "rgba({0}, {1}, {2}, {3})", r, g, b, CssSerializer.FormatNumber(a));
    }

    static int To8(float v) => (int)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
}

/// <summary>
/// 引用了 <c>currentColor</c> 的 <c>color-mix()</c>：保留插值空间、两个操作数与权重，在使用值阶段求值。
/// 不含 <c>currentColor</c> 的操作数保留为未裁剪的双精度颜色（嵌套的混合也一样），所以与浏览器一样只在最后一步裁剪。
/// </summary>
internal sealed class CssColorMixExpression : CssDeferredColor, IEquatable<CssColorMixExpression>
{
    public CssColorMixExpression(CssColorSpace space, CssHueInterpolation hue, ParsedColor a, ParsedColor b, double t, double alphaMultiplier, string text)
    {
        Space = space;
        Hue = hue;
        A = a;
        B = b;
        T = t;
        AlphaMultiplier = alphaMultiplier;
        Text = text;
        UsesColorScheme = a.UsesColorScheme || b.UsesColorScheme;
        UsesSystemColor = a.UsesSystemColor || b.UsesSystemColor;
    }

    /// <summary>操作数中是否有 <c>light-dark()</c> 或系统颜色。</summary>
    public bool UsesColorScheme { get; }

    /// <summary>操作数中是否有系统颜色。</summary>
    public bool UsesSystemColor { get; }

    public CssColorSpace Space { get; }
    public CssHueInterpolation Hue { get; }
    public ParsedColor A { get; }
    public ParsedColor B { get; }

    /// <summary>第二个颜色的权重（0–1）。</summary>
    public double T { get; }

    /// <summary>百分比之和小于 100% 时的 alpha 乘数。</summary>
    public double AlphaMultiplier { get; }

    /// <summary>源文本（序列化用）。</summary>
    public string Text { get; }

    public Color Resolve(Color currentColor) => CssColorMath.ToSrgb(ResolveWide(currentColor));

    /// <summary>选定操作数中 <c>light-dark()</c> 的分支：两个操作数都成为具体颜色时立即混合，否则保留为（新的）延迟混合。</summary>
    public ParsedColor ResolveColorScheme(in ColorSchemeContext context)
    {
        if (!UsesColorScheme) return ParsedColor.Of(this);
        var a = A.ResolveColorScheme(context);
        var b = B.ResolveColorScheme(context);
        if (a is WideColor wa && b is WideColor wb) return ParsedColor.Of(CssColorParser.Mix(wa, wb, T, AlphaMultiplier, Space, Hue));
        return ParsedColor.Of(new CssColorMixExpression(Space, Hue, a, b, T, AlphaMultiplier, Serialize(a, b)));
    }

    /// <summary>选定分支后的序列化文本（百分比由权重还原：两者之和小于 100% 时为 alpha 乘数 × 100%）。</summary>
    string Serialize(ParsedColor a, ParsedColor b)
    {
        double sum = AlphaMultiplier < 1 ? AlphaMultiplier * 100 : 100;
        var sb = new StringBuilder("color-mix(in ");
        sb.Append(SpaceName(Space));
        if (Hue != CssHueInterpolation.Shorter && Space is CssColorSpace.Hsl or CssColorSpace.Hwb or CssColorSpace.Lch or CssColorSpace.Oklch)
        {
            sb.Append(Hue switch
            {
                CssHueInterpolation.Longer => " longer",
                CssHueInterpolation.Increasing => " increasing",
                _ => " decreasing",
            }).Append(" hue");
        }
        sb.Append(", ").Append(a.ToText()).Append(' ').Append(CssSerializer.FormatNumber(Math.Round((1 - T) * sum, 4))).Append("%, ")
          .Append(b.ToText()).Append(' ').Append(CssSerializer.FormatNumber(Math.Round(T * sum, 4))).Append("%)");
        return sb.ToString();
    }

    static string SpaceName(CssColorSpace space) => space switch
    {
        CssColorSpace.Srgb => "srgb",
        CssColorSpace.SrgbLinear => "srgb-linear",
        CssColorSpace.DisplayP3 => "display-p3",
        CssColorSpace.A98Rgb => "a98-rgb",
        CssColorSpace.ProphotoRgb => "prophoto-rgb",
        CssColorSpace.Rec2020 => "rec2020",
        CssColorSpace.XyzD50 => "xyz-d50",
        CssColorSpace.XyzD65 => "xyz-d65",
        CssColorSpace.Lab => "lab",
        CssColorSpace.Lch => "lch",
        CssColorSpace.Hsl => "hsl",
        CssColorSpace.Hwb => "hwb",
        CssColorSpace.Oklch => "oklch",
        _ => "oklab",
    };

    internal WideColor ResolveWide(Color currentColor)
    {
        var a = A.ResolveWide(currentColor);
        var b = B.ResolveWide(currentColor);
        return CssColorParser.Mix(a, b, T, AlphaMultiplier, Space, Hue);
    }

    public bool Equals(CssColorMixExpression? other)
        => other is not null && (ReferenceEquals(this, other)
            || (Space == other.Space && Hue == other.Hue && T == other.T && AlphaMultiplier == other.AlphaMultiplier && A.Equals(other.A) && B.Equals(other.B)));

    public override bool Equals(object? obj) => obj is CssColorMixExpression m && Equals(m);
    public override int GetHashCode() => HashCodeCompat.Combine((int)Space, T.GetHashCode(), A.GetHashCode(), B.GetHashCode());
}

/// <summary>
/// <c>light-dark(&lt;color&gt;, &lt;color&gt;)</c>（CSS Color 5 §6）：在计算值阶段按元素的 used color-scheme 取浅色或深色分支。
/// 两个分支保留为未裁剪的解析结果（可以是 <c>currentColor</c>、<c>color-mix()</c> 或嵌套的 <c>light-dark()</c>）。
/// </summary>
internal sealed class CssLightDarkExpression : CssDeferredColor, IEquatable<CssLightDarkExpression>
{
    public CssLightDarkExpression(ParsedColor light, ParsedColor dark, string text)
    {
        Light = light;
        Dark = dark;
        Text = text;
    }

    public ParsedColor Light { get; }
    public ParsedColor Dark { get; }

    /// <summary>源文本（序列化用）。</summary>
    public string Text { get; }

    public bool Equals(CssLightDarkExpression? other)
        => other is not null && (ReferenceEquals(this, other) || (Light.Equals(other.Light) && Dark.Equals(other.Dark)));

    public override bool Equals(object? obj) => obj is CssLightDarkExpression e && Equals(e);
    public override int GetHashCode() => HashCodeCompat.Combine(Light.GetHashCode(), Dark.GetHashCode(), 3);
}

/// <summary>标记 <c>currentColor</c> 关键字的空值类型。</summary>
internal readonly struct CurrentColorMarker;

/// <summary>
/// 解析得到的颜色（零装箱自定义 C# 15 Union）：具体颜色（<see cref="WideColor"/>）、<see cref="CurrentColorMarker"/>、
/// 延迟求值的 <see cref="CssColorMixExpression"/>、<see cref="CssLightDarkExpression"/> 或 <see cref="CssSystemColorExpression"/>。
/// </summary>
[Union]
internal readonly struct ParsedColor : IUnion, IEquatable<ParsedColor>
{
    const byte TagWide = 0;
    const byte TagCurrent = 1;
    const byte TagMix = 2;
    const byte TagLightDark = 3;
    const byte TagSystem = 4;

    readonly byte _tag;
    readonly WideColor _wide;
    readonly object? _expr;

    public ParsedColor(WideColor wide) { _tag = TagWide; _wide = wide; _expr = null; }
    public ParsedColor(CurrentColorMarker _) { _tag = TagCurrent; _wide = default; _expr = null; }
    public ParsedColor(CssColorMixExpression mix) { _tag = TagMix; _wide = default; _expr = mix; }
    public ParsedColor(CssLightDarkExpression lightDark) { _tag = TagLightDark; _wide = default; _expr = lightDark; }
    public ParsedColor(CssSystemColorExpression system) { _tag = TagSystem; _wide = default; _expr = system; }

    public static ParsedColor Of(WideColor wide) => new(wide);
    public static readonly ParsedColor Current = new(default(CurrentColorMarker));
    public static ParsedColor Of(CssColorMixExpression mix) => new(mix);
    public static ParsedColor Of(CssLightDarkExpression lightDark) => new(lightDark);
    public static ParsedColor Of(CssSystemColorExpression system) => new(system);

    public bool HasValue => true;

    public object? Value => _tag switch
    {
        TagWide => _wide,
        TagCurrent => default(CurrentColorMarker),
        _ => _expr,
    };

    public bool TryGetValue(out WideColor value)
    {
        if (_tag == TagWide) { value = _wide; return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out CurrentColorMarker value)
    {
        value = default;
        return _tag == TagCurrent;
    }

    public bool TryGetValue(out CssColorMixExpression value)
    {
        if (_tag == TagMix) { value = (CssColorMixExpression)_expr!; return true; }
        value = null!;
        return false;
    }

    public bool TryGetValue(out CssLightDarkExpression value)
    {
        if (_tag == TagLightDark) { value = (CssLightDarkExpression)_expr!; return true; }
        value = null!;
        return false;
    }

    public bool TryGetValue(out CssSystemColorExpression value)
    {
        if (_tag == TagSystem) { value = (CssSystemColorExpression)_expr!; return true; }
        value = null!;
        return false;
    }

    /// <summary>是否含 <c>light-dark()</c> 或系统颜色（自身或嵌套在 <c>color-mix()</c> 中）。</summary>
    public bool UsesColorScheme => this switch
    {
        CssLightDarkExpression or CssSystemColorExpression => true,
        CssColorMixExpression mix => mix.UsesColorScheme,
        WideColor or CurrentColorMarker => false,
    };

    /// <summary>是否含系统颜色（自身或嵌套在 <c>color-mix()</c> / <c>light-dark()</c> 中）。</summary>
    public bool UsesSystemColor => this switch
    {
        CssColorMixExpression mix => mix.UsesSystemColor,
        CssLightDarkExpression ld => ld.Light.UsesSystemColor || ld.Dark.UsesSystemColor,
        CssSystemColorExpression => true,
        WideColor or CurrentColorMarker => false,
    };

    /// <summary>未选定的 <c>light-dark()</c> 按浅色分支求值、系统颜色按默认浅色调色板（只在绕过级联时出现）。</summary>
    public WideColor ResolveWide(Color currentColor) => this switch
    {
        WideColor wide => wide,
        CurrentColorMarker => WideColor.FromSrgb(currentColor),
        CssColorMixExpression mix => mix.ResolveWide(currentColor),
        CssLightDarkExpression ld => ld.Light.ResolveWide(currentColor),
        CssSystemColorExpression sys => WideColor.FromSrgb(CssSystemColors.Resolve(sys.Color, dark: false, null)),
    };

    /// <summary>按 used color-scheme 选定 <c>light-dark()</c> 的分支、按环境取系统颜色（递归）。</summary>
    public ParsedColor ResolveColorScheme(in ColorSchemeContext context) => this switch
    {
        CssColorMixExpression mix => mix.ResolveColorScheme(context),
        CssLightDarkExpression ld => (context.Dark ? ld.Dark : ld.Light).ResolveColorScheme(context),
        CssSystemColorExpression sys => Of(context.System(sys.Color)),
        WideColor or CurrentColorMarker => this,
    };

    public CssColor ToCssColor() => this switch
    {
        WideColor wide => new CssColor(CssColorMath.ToSrgb(wide)),
        CurrentColorMarker => CssColor.CurrentColor,
        CssColorMixExpression mix => CssColor.Deferred(mix),
        CssLightDarkExpression ld => CssColor.Deferred(ld),
        CssSystemColorExpression sys => CssColor.Deferred(sys),
    };

    /// <summary>序列化文本（具体颜色按裁剪后的 sRGB）。</summary>
    public string ToText() => this switch
    {
        WideColor => ToCssColor().ToString(),
        CurrentColorMarker => "currentcolor",
        CssColorMixExpression mix => mix.Text,
        CssLightDarkExpression ld => ld.Text,
        CssSystemColorExpression sys => sys.Text,
    };

    public bool Equals(ParsedColor o) => (this, o) switch
    {
        (WideColor a, WideColor b) => a.Equals(b),
        (CurrentColorMarker, CurrentColorMarker) => true,
        (CssColorMixExpression a, CssColorMixExpression b) => a.Equals(b),
        (CssLightDarkExpression a, CssLightDarkExpression b) => a.Equals(b),
        (CssSystemColorExpression a, CssSystemColorExpression b) => ReferenceEquals(a, b),
        _ => false,
    };

    public override bool Equals(object? obj) => obj is ParsedColor p && Equals(p);

    public override int GetHashCode() => this switch
    {
        WideColor wide => wide.GetHashCode(),
        CurrentColorMarker => 1,
        CssColorMixExpression mix => mix.GetHashCode(),
        CssLightDarkExpression ld => ld.GetHashCode(),
        CssSystemColorExpression sys => sys.GetHashCode(),
    };
}

/// <summary>
/// 颜色解析（CSS Color 4/5）：十六进制、命名色、<c>transparent</c>、<c>currentColor</c>、<c>rgb()/rgba()/hsl()/hsla()</c>（逗号与空格语法）、
/// <c>hwb()</c>、<c>lab()</c>、<c>lch()</c>、<c>oklab()</c>、<c>oklch()</c>、<c>color()</c>（srgb、srgb-linear、display-p3、a98-rgb、
/// prophoto-rgb、rec2020、xyz、xyz-d50、xyz-d65）、<c>color-mix()</c>（全部插值空间与色相插值方法）、<c>none</c> 分量，
/// 以及相对颜色语法 <c>rgb(from &lt;color&gt; r g b)</c>（通道关键字可出现在 <c>calc()</c> 中；来源颜色不能依赖 <c>currentColor</c>
/// 或 <c>light-dark()</c>），与 <c>light-dark(&lt;color&gt;, &lt;color&gt;)</c>（计算值阶段按 color-scheme 选定）。
/// </summary>
public static class CssColorParser
{
    /// <summary>颜色函数（color-mix 与相对颜色）的最大嵌套深度。</summary>
    const int MaxDepth = 16;

    /// <summary>解析颜色文本（如 <c>#fff</c>、<c>rgb(0 0 0 / 50%)</c>）。</summary>
    public static bool TryParse(string text, out CssColor color)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var values = CssComponentValue.ParseList(text);
        var r = new ValueReader(values);
        color = default;
        var v = r.Next();
        if (v is null || !r.AtEnd) return false;
        return TryParse(v, out color);
    }

    /// <summary>解析单个组件值为颜色。</summary>
    public static bool TryParse(CssComponentValue value, out CssColor color)
    {
        if (TryParseColor(value, 0, out var pc))
        {
            color = pc.ToCssColor();
            return true;
        }
        color = default;
        return false;
    }

    /// <summary>不做裁剪的解析结果（内部：color-mix、注册属性等使用）。</summary>
    internal static bool TryParseColor(CssComponentValue value, int depth, out ParsedColor color)
    {
        color = default;
        if (depth > MaxDepth) return false;
        switch (value)
        {
            case CssToken { Type: CssTokenType.Hash } h:
                if (!TryParseHex(h.Value, out var c)) return false;
                color = ParsedColor.Of(WideColor.FromSrgb(c));
                return true;
            case CssToken { Type: CssTokenType.Ident } id:
            {
                var name = CssSerializer.ToAsciiLower(id.Value);
                if (name == "currentcolor") { color = ParsedColor.Current; return true; }
                if (name == "transparent") { color = ParsedColor.Of(new WideColor(CssColorSpace.Srgb, 0, 0, 0, 0)); return true; }
                if (NamedColors.TryGetValue(name, out var rgb))
                {
                    color = ParsedColor.Of(new WideColor(CssColorSpace.Srgb, ((rgb >> 16) & 255) / 255.0, ((rgb >> 8) & 255) / 255.0, (rgb & 255) / 255.0, 1));
                    return true;
                }
                // 系统颜色（CSS Color 4 §6.2）：计算值阶段按 used color-scheme 与环境选定
                if (CssSystemColors.TryParse(name, out var system))
                {
                    color = ParsedColor.Of(CssSystemColorExpression.Of(system));
                    return true;
                }
                return false;
            }
            case CssFunction f:
            {
                var fn = CssSerializer.ToAsciiLower(f.Name);
                switch (fn)
                {
                    case "rgb":
                    case "rgba":
                        return TryParseFunction(f.Arguments, CssColorSpace.Srgb, legacyAllowed: true, depth, out color);
                    case "hsl":
                    case "hsla":
                        return TryParseFunction(f.Arguments, CssColorSpace.Hsl, legacyAllowed: true, depth, out color);
                    case "hwb": return TryParseFunction(f.Arguments, CssColorSpace.Hwb, legacyAllowed: false, depth, out color);
                    case "lab": return TryParseFunction(f.Arguments, CssColorSpace.Lab, legacyAllowed: false, depth, out color);
                    case "lch": return TryParseFunction(f.Arguments, CssColorSpace.Lch, legacyAllowed: false, depth, out color);
                    case "oklab": return TryParseFunction(f.Arguments, CssColorSpace.Oklab, legacyAllowed: false, depth, out color);
                    case "oklch": return TryParseFunction(f.Arguments, CssColorSpace.Oklch, legacyAllowed: false, depth, out color);
                    case "color": return TryParseColorFunction(f.Arguments, depth, out color);
                    case "color-mix": return TryParseColorMix(f, depth, out color);
                    case "light-dark": return TryParseLightDark(f, depth, out color);
                    default: return false;
                }
            }
            default:
                return false;
        }
    }

    /// <summary>hex 记号的值（不含 #）：3、4、6 或 8 位十六进制。</summary>
    internal static bool TryParseHex(string hex, out Color color)
    {
        color = default;
        int n = hex.Length;
        if (n is not (3 or 4 or 6 or 8)) return false;
        Span<int> d = stackalloc int[8];
        for (int i = 0; i < n; i++)
        {
            int v = HexValue(hex[i]);
            if (v < 0) return false;
            d[i] = v;
        }
        int r, g, b, a = 255;
        if (n <= 4)
        {
            r = d[0] * 17; g = d[1] * 17; b = d[2] * 17;
            if (n == 4) a = d[3] * 17;
        }
        else
        {
            r = d[0] * 16 + d[1]; g = d[2] * 16 + d[3]; b = d[4] * 16 + d[5];
            if (n == 8) a = d[6] * 16 + d[7];
        }
        color = Color.FromRgba((byte)r, (byte)g, (byte)b, (byte)a);
        return true;
    }

    static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }

    // ================= 分量 =================

    /// <summary>颜色函数的一个分量：数、百分比、角度或 <c>none</c>。</summary>
    enum ComponentKind { Number, Percent, None, Angle }

    readonly struct Component
    {
        public Component(ComponentKind kind, double value)
        {
            Kind = kind;
            Value = value;
        }

        public ComponentKind Kind { get; }
        public double Value { get; }
    }

    /// <summary>相对颜色语法中的通道关键字 → 值（来源颜色已换算到目标空间）。</summary>
    sealed class ChannelScope
    {
        public readonly Dictionary<string, double> Values = new(StringComparer.Ordinal);
    }

    /// <summary>把参数拆成分量：返回 (分量列表, 是否逗号语法, alpha)。calc() 在分量中按数值求值。</summary>
    static bool TrySplit(IReadOnlyList<CssComponentValue> args, int start, List<Component> comps, ChannelScope? scope, out bool legacy, out Component? alpha)
    {
        legacy = false;
        alpha = null;
        var r = new ValueReader(args) { Position = start };
        bool sawComma = false, sawSlash = false;
        int index = 0;
        while (!r.AtEnd)
        {
            if (index > 0)
            {
                if (r.TryComma())
                {
                    if (index == 1) sawComma = true;
                    else if (!sawComma) return false;
                }
                else if (sawComma) return false;
                if (!sawComma && r.TryDelim('/'))
                {
                    if (sawSlash || index != 3) return false;
                    sawSlash = true;
                }
            }
            var v = r.Next();
            if (v is null) return false;
            if (!TryComponent(v, scope, out var c)) return false;
            if (sawSlash) { if (alpha.HasValue) return false; alpha = c; }
            else if (sawComma && index == 3) alpha = c;
            else comps.Add(c);
            index++;
            if (index > 4) return false;
        }
        legacy = sawComma;
        return comps.Count == 3;
    }

    static bool TryComponent(CssComponentValue v, ChannelScope? scope, out Component c)
    {
        c = default;
        switch (v)
        {
            case CssToken { Type: CssTokenType.Number } n: c = new Component(ComponentKind.Number, n.Number); return true;
            case CssToken { Type: CssTokenType.Percentage } p: c = new Component(ComponentKind.Percent, p.Number); return true;
            case CssToken { Type: CssTokenType.Dimension } d:
                if (CssUnits.TryAngleToDegrees(d.Number, d.Unit, out var deg)) { c = new Component(ComponentKind.Angle, deg); return true; }
                return false;
            case CssToken { Type: CssTokenType.Ident } id when id.IsIdent("none"):
                c = new Component(ComponentKind.None, 0);
                return true;
            case CssToken { Type: CssTokenType.Ident } id when scope is not null:
                if (scope.Values.TryGetValue(CssSerializer.ToAsciiLower(id.Value), out var ch)) { c = new Component(ComponentKind.Number, ch); return true; }
                return false;
            case CssFunction f when CalcParser.IsMathFunction(f.Name):
            {
                var fn = scope is null ? f : (CssFunction)SubstituteChannels(f, scope, 0);
                var node = CalcParser.ParseComponent(fn, PercentMode.Length, allowUnitlessZero: false);
                if (node is null || node.IsContextDependent) return false;
                var res = node.Compute(new LengthContext(16, 16, DefaultEnvironment));
                switch (node.Category)
                {
                    case CalcCategory.Number: c = new Component(ComponentKind.Number, res.Number); return true;
                    case CalcCategory.Angle: c = new Component(ComponentKind.Angle, res.Number); return true;
                    case CalcCategory.Percent when res.Tree is null: c = new Component(ComponentKind.Percent, res.Pct); return true;
                    default: return false;
                }
            }
            default:
                return false;
        }
    }

    /// <summary>把 calc() 中的通道关键字替换为 number 记号。</summary>
    static CssComponentValue SubstituteChannels(CssComponentValue v, ChannelScope scope, int depth)
    {
        switch (v)
        {
            case CssToken { Type: CssTokenType.Ident } id when depth < 64 && scope.Values.TryGetValue(CssSerializer.ToAsciiLower(id.Value), out var ch):
                return CssToken.CreateNumber(ch);
            case CssFunction f when depth < 64:
            {
                var args = new List<CssComponentValue>(f.Arguments.Count);
                foreach (var a in f.Arguments) args.Add(SubstituteChannels(a, scope, depth + 1));
                return new CssFunction(f.Name, args, f.Range, f.IsClosed);
            }
            case CssSimpleBlock b when depth < 64:
            {
                var vals = new List<CssComponentValue>(b.Values.Count);
                foreach (var a in b.Values) vals.Add(SubstituteChannels(a, scope, depth + 1));
                return new CssSimpleBlock(b.Open, vals, b.Range, b.IsClosed);
            }
            default:
                return v;
        }
    }

    static readonly CssEnvironment DefaultEnvironment = new();

    static bool TryAlpha(Component? alpha, out double a, out bool missing)
    {
        a = 1;
        missing = false;
        if (alpha is not { } c) return true;
        switch (c.Kind)
        {
            case ComponentKind.Number: a = c.Value; break;
            case ComponentKind.Percent: a = c.Value / 100; break;
            case ComponentKind.None: a = 0; missing = true; break;
            default: return false;
        }
        a = CalcMath.Clamp(CalcMath.FiniteDouble(a), 0, 1);
        return true;
    }

    /// <summary>
    /// 一个分量的值。<paramref name="percentScale"/> 是 100% 对应的数值；<paramref name="hue"/> 表示色相分量（数或角度，不接受百分比）。
    /// 返回 false 表示类型错误。
    /// </summary>
    static bool Channel(Component c, double percentScale, bool hue, bool allowNumber, out double value, out bool missing)
    {
        value = 0;
        missing = false;
        switch (c.Kind)
        {
            case ComponentKind.None: missing = true; return true;
            case ComponentKind.Number:
                if (!allowNumber && !hue) return false;
                value = CalcMath.FiniteDouble(c.Value);
                return true;
            case ComponentKind.Percent:
                if (hue) return false;
                value = CalcMath.FiniteDouble(c.Value) / 100 * percentScale;
                return true;
            case ComponentKind.Angle:
                if (!hue) return false;
                value = CalcMath.FiniteDouble(c.Value);
                return true;
        }
        return false;
    }

    /// <summary>rgb/hsl/hwb/lab/lch/oklab/oklch：含相对颜色语法（<c>from</c>）。</summary>
    static bool TryParseFunction(IReadOnlyList<CssComponentValue> args, CssColorSpace space, bool legacyAllowed, int depth, out ParsedColor color)
    {
        color = default;
        int start = 0;
        ChannelScope? scope = null;
        var r = new ValueReader(args);
        if (r.TryIdent("from"))
        {
            var originValue = r.Next();
            if (originValue is null || !TryParseColor(originValue, depth + 1, out var origin) || origin is not WideColor originWide) return false;
            scope = CreateScope(originWide, space);
            start = r.Position;
        }
        var comps = new List<Component>(3);
        if (!TrySplit(args, start, comps, scope, out bool legacy, out var alpha)) return false;
        if (scope is not null && alpha is null) alpha = new Component(ComponentKind.Number, scope.Values["alpha"]);
        if (legacy)
        {
            if (!legacyAllowed || scope is not null) return false;
            if (alpha is { Kind: ComponentKind.None }) return false;
            foreach (var c in comps) if (c.Kind == ComponentKind.None) return false;
            if (space == CssColorSpace.Srgb)
            {
                // 逗号语法：三个分量必须同为数或同为百分比
                var k = comps[0].Kind;
                if (k == ComponentKind.Angle) return false;
                foreach (var c in comps) if (c.Kind != k) return false;
            }
            else if (comps[1].Kind != ComponentKind.Percent || comps[2].Kind != ComponentKind.Percent) return false;
        }
        if (!TryAlpha(alpha, out var a, out bool alphaMissing)) return false;
        double v0, v1, v2;
        bool m0, m1, m2;
        switch (space)
        {
            case CssColorSpace.Srgb:
                if (!Channel(comps[0], 255, false, true, out v0, out m0) || !Channel(comps[1], 255, false, true, out v1, out m1)
                    || !Channel(comps[2], 255, false, true, out v2, out m2)) return false;
                // 相对颜色语法不钳（与 Chrome 一致：结果是可超出 sRGB 的 color(srgb …)）
                if (scope is null)
                {
                    v0 = CalcMath.Clamp(v0, 0, 255);
                    v1 = CalcMath.Clamp(v1, 0, 255);
                    v2 = CalcMath.Clamp(v2, 0, 255);
                }
                v0 /= 255;
                v1 /= 255;
                v2 /= 255;
                break;
            case CssColorSpace.Hsl:
            case CssColorSpace.Hwb:
                if (!Channel(comps[0], 0, true, true, out v0, out m0) || !Channel(comps[1], 100, false, true, out v1, out m1)
                    || !Channel(comps[2], 100, false, true, out v2, out m2)) return false;
                v0 = NormalizeHue(v0);
                // 与 Chrome 一致：旧（逗号）语法钳到 [0, 100]；现代语法只钳下界（上界保留，在 color-mix 中可观察到）；
                // 相对颜色语法不钳（广色域来源的饱和度可超过 100%、可为负，换算回 sRGB 时可往返）
                if (scope is null)
                {
                    v1 = legacy ? CalcMath.Clamp(v1, 0, 100) : Math.Max(0, v1);
                    v2 = legacy ? CalcMath.Clamp(v2, 0, 100) : Math.Max(0, v2);
                }
                break;
            case CssColorSpace.Lab:
                if (!Channel(comps[0], 100, false, true, out v0, out m0) || !Channel(comps[1], 125, false, true, out v1, out m1)
                    || !Channel(comps[2], 125, false, true, out v2, out m2)) return false;
                v0 = CalcMath.Clamp(v0, 0, 100);
                break;
            case CssColorSpace.Lch:
                if (!Channel(comps[0], 100, false, true, out v0, out m0) || !Channel(comps[1], 150, false, true, out v1, out m1)
                    || !Channel(comps[2], 0, true, true, out v2, out m2)) return false;
                v0 = CalcMath.Clamp(v0, 0, 100);
                v1 = Math.Max(0, v1);
                v2 = NormalizeHue(v2);
                break;
            case CssColorSpace.Oklab:
                if (!Channel(comps[0], 1, false, true, out v0, out m0) || !Channel(comps[1], 0.4, false, true, out v1, out m1)
                    || !Channel(comps[2], 0.4, false, true, out v2, out m2)) return false;
                v0 = CalcMath.Clamp(v0, 0, 1);
                break;
            default: // Oklch
                if (!Channel(comps[0], 1, false, true, out v0, out m0) || !Channel(comps[1], 0.4, false, true, out v1, out m1)
                    || !Channel(comps[2], 0, true, true, out v2, out m2)) return false;
                v0 = CalcMath.Clamp(v0, 0, 1);
                v1 = Math.Max(0, v1);
                v2 = NormalizeHue(v2);
                break;
        }
        // hsl() 的旧语法与 rgb() 一样，number 分量不允许出现在百分比的位置（逗号语法已在上面检查）
        if (space == CssColorSpace.Hsl && comps[0].Kind == ComponentKind.Percent) return false;
        byte missing = (byte)((m0 ? 1 : 0) | (m1 ? 2 : 0) | (m2 ? 4 : 0) | (alphaMissing ? 8 : 0));
        color = ParsedColor.Of(new WideColor(space, v0, v1, v2, a, missing));
        return true;
    }

    /// <summary>相对颜色语法：来源颜色换算到目标空间后的通道值（缺失分量为 0）。</summary>
    static ChannelScope CreateScope(in WideColor origin, CssColorSpace space)
    {
        var w = CssColorMath.ConvertWide(origin, space);
        double V(int i) => w.IsMissing(i) ? 0 : w[i];
        var s = new ChannelScope();
        switch (space)
        {
            case CssColorSpace.Srgb:
                s.Values["r"] = V(0) * 255; s.Values["g"] = V(1) * 255; s.Values["b"] = V(2) * 255; break;
            case CssColorSpace.Hsl:
                s.Values["h"] = V(0); s.Values["s"] = V(1); s.Values["l"] = V(2); break;
            case CssColorSpace.Hwb:
                s.Values["h"] = V(0); s.Values["w"] = V(1); s.Values["b"] = V(2); break;
            case CssColorSpace.Lab:
            case CssColorSpace.Oklab:
                s.Values["l"] = V(0); s.Values["a"] = V(1); s.Values["b"] = V(2); break;
            case CssColorSpace.Lch:
            case CssColorSpace.Oklch:
                s.Values["l"] = V(0); s.Values["c"] = V(1); s.Values["h"] = V(2); break;
            case CssColorSpace.XyzD50:
            case CssColorSpace.XyzD65:
                s.Values["x"] = V(0); s.Values["y"] = V(1); s.Values["z"] = V(2); break;
            default:
                s.Values["r"] = V(0); s.Values["g"] = V(1); s.Values["b"] = V(2); break;
        }
        s.Values["alpha"] = w.IsMissing(3) ? 0 : w.Alpha;
        return s;
    }

    static double NormalizeHue(double h)
    {
        h %= 360;
        return h < 0 ? h + 360 : h;
    }

    /// <summary><c>color()</c> 预定义空间名；未知返回 false。</summary>
    internal static bool TryColorSpace(string lower, bool allowPolar, out CssColorSpace space)
    {
        switch (lower)
        {
            case "srgb": space = CssColorSpace.Srgb; return true;
            case "srgb-linear": space = CssColorSpace.SrgbLinear; return true;
            case "display-p3": space = CssColorSpace.DisplayP3; return true;
            case "a98-rgb": space = CssColorSpace.A98Rgb; return true;
            case "prophoto-rgb": space = CssColorSpace.ProphotoRgb; return true;
            case "rec2020": space = CssColorSpace.Rec2020; return true;
            case "xyz":
            case "xyz-d65": space = CssColorSpace.XyzD65; return true;
            case "xyz-d50": space = CssColorSpace.XyzD50; return true;
        }
        if (allowPolar)
        {
            switch (lower)
            {
                case "lab": space = CssColorSpace.Lab; return true;
                case "oklab": space = CssColorSpace.Oklab; return true;
                case "hsl": space = CssColorSpace.Hsl; return true;
                case "hwb": space = CssColorSpace.Hwb; return true;
                case "lch": space = CssColorSpace.Lch; return true;
                case "oklch": space = CssColorSpace.Oklch; return true;
            }
        }
        space = default;
        return false;
    }

    /// <summary><c>color( [from &lt;color&gt;]? &lt;predefined&gt; &lt;c1&gt; &lt;c2&gt; &lt;c3&gt; [/ &lt;alpha&gt;]? )</c>。</summary>
    static bool TryParseColorFunction(IReadOnlyList<CssComponentValue> args, int depth, out ParsedColor color)
    {
        color = default;
        var r = new ValueReader(args);
        WideColor? origin = null;
        if (r.TryIdent("from"))
        {
            var ov = r.Next();
            if (ov is null || !TryParseColor(ov, depth + 1, out var o) || o is not WideColor ow0) return false;
            origin = ow0;
        }
        var name = r.PeekIdentLower();
        if (name is null || !TryColorSpace(name, allowPolar: false, out var space)) return false;
        r.Advance();
        var scope = origin is { } ow ? CreateScope(ow, space) : null;
        var comps = new List<Component>(3);
        if (!TrySplit(args, r.Position, comps, scope, out bool legacy, out var alpha) || legacy) return false;
        if (scope is not null && alpha is null) alpha = new Component(ComponentKind.Number, scope.Values["alpha"]);
        if (!TryAlpha(alpha, out var a, out bool alphaMissing)) return false;
        Span<double> v = stackalloc double[3];
        byte missing = (byte)(alphaMissing ? 8 : 0);
        for (int i = 0; i < 3; i++)
        {
            if (!Channel(comps[i], 1, false, true, out v[i], out bool m)) return false;
            if (m) missing |= (byte)(1 << i);
        }
        color = ParsedColor.Of(new WideColor(space, v[0], v[1], v[2], a, missing));
        return true;
    }

    // ================= light-dark() =================

    /// <summary>
    /// <c>light-dark( &lt;color&gt;, &lt;color&gt; )</c>（CSS Color 5 §6）。两个分支相同的具体颜色直接得到该颜色；
    /// 否则保留为 <see cref="CssLightDarkExpression"/>，由级联按元素的 used color-scheme 选定。
    /// </summary>
    static bool TryParseLightDark(CssFunction f, int depth, out ParsedColor color)
    {
        color = default;
        var r = new ValueReader(f.Arguments);
        var lv = r.Next();
        if (lv is null || !TryParseColor(lv, depth + 1, out var light) || !r.TryComma()) return false;
        var dv = r.Next();
        if (dv is null || !TryParseColor(dv, depth + 1, out var dark) || !r.AtEnd) return false;
        if (light is WideColor lw && dark is WideColor dw && lw.Equals(dw))
        {
            color = light;
            return true;
        }
        color = ParsedColor.Of(new CssLightDarkExpression(light, dark, f.ToCss()));
        return true;
    }

    // ================= color-mix() =================

    /// <summary>
    /// <c>color-mix( [in &lt;colorspace&gt; [&lt;hue-interpolation-method&gt;]?]? , [&lt;color&gt; &amp;&amp; &lt;percentage [0,100]&gt;?]#{2} )</c>
    /// （省略插值空间时为 oklab，CSS Color 5）。含 <c>currentColor</c> 时推迟到使用值阶段求值。
    /// </summary>
    static bool TryParseColorMix(CssFunction f, int depth, out ParsedColor color)
    {
        color = default;
        var args = f.Arguments;
        var r = new ValueReader(args);
        var space = CssColorSpace.Oklab;
        var hue = CssHueInterpolation.Shorter;
        if (r.TryIdent("in"))
        {
            var name = r.PeekIdentLower();
            if (name is null || !TryColorSpace(name, allowPolar: true, out space)) return false;
            r.Advance();
            var method = r.PeekIdentLower();
            if (method is "shorter" or "longer" or "increasing" or "decreasing")
            {
                if (space is not (CssColorSpace.Hsl or CssColorSpace.Hwb or CssColorSpace.Lch or CssColorSpace.Oklch)) return false;
                r.Advance();
                if (!r.TryIdent("hue")) return false;
                hue = method switch
                {
                    "longer" => CssHueInterpolation.Longer,
                    "increasing" => CssHueInterpolation.Increasing,
                    "decreasing" => CssHueInterpolation.Decreasing,
                    _ => CssHueInterpolation.Shorter,
                };
            }
            if (!r.TryComma()) return false;
        }
        if (!TryMixOperand(ref r, depth, out var c1, out var p1)) return false;
        if (!r.TryComma()) return false;
        if (!TryMixOperand(ref r, depth, out var c2, out var p2) || !r.AtEnd) return false;

        // 百分比规范化（CSS Color 5 §2.1）
        double a1, a2;
        if (p1 is null && p2 is null) { a1 = a2 = 50; }
        else if (p1 is null) { a2 = p2!.Value; a1 = 100 - a2; }
        else if (p2 is null) { a1 = p1.Value; a2 = 100 - a1; }
        else { a1 = p1.Value; a2 = p2.Value; }
        double sum = a1 + a2;
        if (sum <= 0) return false;
        double alphaMultiplier = sum < 100 ? sum / 100 : 1;
        double t = a2 / sum;

        if (c1 is WideColor w1 && c2 is WideColor w2)
        {
            color = ParsedColor.Of(Mix(w1, w2, t, alphaMultiplier, space, hue));
            return true;
        }
        color = ParsedColor.Of(new CssColorMixExpression(space, hue, c1, c2, t, alphaMultiplier, f.ToCss()));
        return true;
    }

    static bool TryMixOperand(ref ValueReader r, int depth, out ParsedColor color, out double? percent)
    {
        color = default;
        percent = null;
        bool haveColor = false;
        for (int i = 0; i < 2; i++)
        {
            var v = r.Peek();
            if (v is null || v is CssToken { Type: CssTokenType.Comma }) break;
            if (percent is null && TryPercent(v, out var p))
            {
                if (p < 0 || p > 100) return false;
                percent = p;
                r.Advance();
                continue;
            }
            if (!haveColor && TryParseColor(v, depth + 1, out color))
            {
                haveColor = true;
                r.Advance();
                continue;
            }
            return false;
        }
        return haveColor;
    }

    static bool TryPercent(CssComponentValue v, out double p)
    {
        p = 0;
        if (v is CssToken { Type: CssTokenType.Percentage } t) { p = t.Number; return true; }
        if (v is CssFunction f && CalcParser.IsMathFunction(f.Name))
        {
            var node = CalcParser.ParseComponent(f, PercentMode.Length, allowUnitlessZero: false);
            if (node is null || node.Category != CalcCategory.Percent || node.IsContextDependent) return false;
            var res = node.Compute(new LengthContext(16, 16, DefaultEnvironment));
            if (res.Tree is not null) return false;
            p = CalcMath.FiniteDouble(res.Pct);
            return true;
        }
        return false;
    }

    /// <summary>按 CSS Color 5 混合两个颜色（结果在插值空间中，未裁剪）。</summary>
    internal static WideColor Mix(in WideColor a, in WideColor b, double t, double alphaMultiplier, CssColorSpace space, CssHueInterpolation hue)
    {
        var m = CssColorMath.Interpolate(a, b, t, space, hue);
        if (alphaMultiplier >= 1) return m;
        return new WideColor(m.Space, m.C0, m.C1, m.C2, m.Alpha * alphaMultiplier, m.Missing);
    }

    /// <summary>CSS Color 4 §7.1 的 hslToRgb（s、l 为 0–1，结果 0–1）。</summary>
    internal static void HslToRgb(double h, double s, double l, out double r, out double g, out double b)
        => CssColorMath.HslToSrgb(h, s * 100, l * 100, out r, out g, out b);

    /// <summary>CSS Color 4 的全部命名色（不含 transparent）。值为 0xRRGGBB。</summary>
    internal static readonly FrozenDictionary<string, int> NamedColors = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["aliceblue"] = 0xF0F8FF, ["antiquewhite"] = 0xFAEBD7, ["aqua"] = 0x00FFFF, ["aquamarine"] = 0x7FFFD4,
        ["azure"] = 0xF0FFFF, ["beige"] = 0xF5F5DC, ["bisque"] = 0xFFE4C4, ["black"] = 0x000000,
        ["blanchedalmond"] = 0xFFEBCD, ["blue"] = 0x0000FF, ["blueviolet"] = 0x8A2BE2, ["brown"] = 0xA52A2A,
        ["burlywood"] = 0xDEB887, ["cadetblue"] = 0x5F9EA0, ["chartreuse"] = 0x7FFF00, ["chocolate"] = 0xD2691E,
        ["coral"] = 0xFF7F50, ["cornflowerblue"] = 0x6495ED, ["cornsilk"] = 0xFFF8DC, ["crimson"] = 0xDC143C,
        ["cyan"] = 0x00FFFF, ["darkblue"] = 0x00008B, ["darkcyan"] = 0x008B8B, ["darkgoldenrod"] = 0xB8860B,
        ["darkgray"] = 0xA9A9A9, ["darkgreen"] = 0x006400, ["darkgrey"] = 0xA9A9A9, ["darkkhaki"] = 0xBDB76B,
        ["darkmagenta"] = 0x8B008B, ["darkolivegreen"] = 0x556B2F, ["darkorange"] = 0xFF8C00, ["darkorchid"] = 0x9932CC,
        ["darkred"] = 0x8B0000, ["darksalmon"] = 0xE9967A, ["darkseagreen"] = 0x8FBC8F, ["darkslateblue"] = 0x483D8B,
        ["darkslategray"] = 0x2F4F4F, ["darkslategrey"] = 0x2F4F4F, ["darkturquoise"] = 0x00CED1, ["darkviolet"] = 0x9400D3,
        ["deeppink"] = 0xFF1493, ["deepskyblue"] = 0x00BFFF, ["dimgray"] = 0x696969, ["dimgrey"] = 0x696969,
        ["dodgerblue"] = 0x1E90FF, ["firebrick"] = 0xB22222, ["floralwhite"] = 0xFFFAF0, ["forestgreen"] = 0x228B22,
        ["fuchsia"] = 0xFF00FF, ["gainsboro"] = 0xDCDCDC, ["ghostwhite"] = 0xF8F8FF, ["gold"] = 0xFFD700,
        ["goldenrod"] = 0xDAA520, ["gray"] = 0x808080, ["green"] = 0x008000, ["greenyellow"] = 0xADFF2F,
        ["grey"] = 0x808080, ["honeydew"] = 0xF0FFF0, ["hotpink"] = 0xFF69B4, ["indianred"] = 0xCD5C5C,
        ["indigo"] = 0x4B0082, ["ivory"] = 0xFFFFF0, ["khaki"] = 0xF0E68C, ["lavender"] = 0xE6E6FA,
        ["lavenderblush"] = 0xFFF0F5, ["lawngreen"] = 0x7CFC00, ["lemonchiffon"] = 0xFFFACD, ["lightblue"] = 0xADD8E6,
        ["lightcoral"] = 0xF08080, ["lightcyan"] = 0xE0FFFF, ["lightgoldenrodyellow"] = 0xFAFAD2, ["lightgray"] = 0xD3D3D3,
        ["lightgreen"] = 0x90EE90, ["lightgrey"] = 0xD3D3D3, ["lightpink"] = 0xFFB6C1, ["lightsalmon"] = 0xFFA07A,
        ["lightseagreen"] = 0x20B2AA, ["lightskyblue"] = 0x87CEFA, ["lightslategray"] = 0x778899, ["lightslategrey"] = 0x778899,
        ["lightsteelblue"] = 0xB0C4DE, ["lightyellow"] = 0xFFFFE0, ["lime"] = 0x00FF00, ["limegreen"] = 0x32CD32,
        ["linen"] = 0xFAF0E6, ["magenta"] = 0xFF00FF, ["maroon"] = 0x800000, ["mediumaquamarine"] = 0x66CDAA,
        ["mediumblue"] = 0x0000CD, ["mediumorchid"] = 0xBA55D3, ["mediumpurple"] = 0x9370DB, ["mediumseagreen"] = 0x3CB371,
        ["mediumslateblue"] = 0x7B68EE, ["mediumspringgreen"] = 0x00FA9A, ["mediumturquoise"] = 0x48D1CC, ["mediumvioletred"] = 0xC71585,
        ["midnightblue"] = 0x191970, ["mintcream"] = 0xF5FFFA, ["mistyrose"] = 0xFFE4E1, ["moccasin"] = 0xFFE4B5,
        ["navajowhite"] = 0xFFDEAD, ["navy"] = 0x000080, ["oldlace"] = 0xFDF5E6, ["olive"] = 0x808000,
        ["olivedrab"] = 0x6B8E23, ["orange"] = 0xFFA500, ["orangered"] = 0xFF4500, ["orchid"] = 0xDA70D6,
        ["palegoldenrod"] = 0xEEE8AA, ["palegreen"] = 0x98FB98, ["paleturquoise"] = 0xAFEEEE, ["palevioletred"] = 0xDB7093,
        ["papayawhip"] = 0xFFEFD5, ["peachpuff"] = 0xFFDAB9, ["peru"] = 0xCD853F, ["pink"] = 0xFFC0CB,
        ["plum"] = 0xDDA0DD, ["powderblue"] = 0xB0E0E6, ["purple"] = 0x800080, ["rebeccapurple"] = 0x663399,
        ["red"] = 0xFF0000, ["rosybrown"] = 0xBC8F8F, ["royalblue"] = 0x4169E1, ["saddlebrown"] = 0x8B4513,
        ["salmon"] = 0xFA8072, ["sandybrown"] = 0xF4A460, ["seagreen"] = 0x2E8B57, ["seashell"] = 0xFFF5EE,
        ["sienna"] = 0xA0522D, ["silver"] = 0xC0C0C0, ["skyblue"] = 0x87CEEB, ["slateblue"] = 0x6A5ACD,
        ["slategray"] = 0x708090, ["slategrey"] = 0x708090, ["snow"] = 0xFFFAFA, ["springgreen"] = 0x00FF7F,
        ["steelblue"] = 0x4682B4, ["tan"] = 0xD2B48C, ["teal"] = 0x008080, ["thistle"] = 0xD8BFD8,
        ["tomato"] = 0xFF6347, ["turquoise"] = 0x40E0D0, ["violet"] = 0xEE82EE, ["wheat"] = 0xF5DEB3,
        ["white"] = 0xFFFFFF, ["whitesmoke"] = 0xF5F5F5, ["yellow"] = 0xFFFF00, ["yellowgreen"] = 0x9ACD32,
    }.ToFrozenDictionary(StringComparer.Ordinal);
}
