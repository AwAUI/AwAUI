using System;
using System.Collections.Generic;

namespace AwAUI.Css.Values;

/// <summary>
/// 字体相对单位所需的度量（CSS Values 4 §6.1.1，均为 px，已按字号缩放）。<see cref="double.NaN"/> 表示该度量无法确定，
/// 引擎按规范的回退值换算：<c>ex</c> 0.5em、<c>ch</c> 0.5em、<c>cap</c> 退回 <see cref="Ascent"/>（也缺失时约 0.7em）、<c>ic</c> 1em。
/// </summary>
public readonly struct CssFontMetrics
{
    public CssFontMetrics(double xHeight, double zeroAdvance, double capHeight, double ideographicAdvance, double ascent = double.NaN)
    {
        XHeight = xHeight;
        ZeroAdvance = zeroAdvance;
        CapHeight = capHeight;
        IdeographicAdvance = ideographicAdvance;
        Ascent = ascent;
    }

    /// <summary>第一可用字体的 x-height（<c>ex</c>）。</summary>
    public double XHeight { get; }

    /// <summary>「0」（U+0030）的前进宽度（<c>ch</c>）。</summary>
    public double ZeroAdvance { get; }

    /// <summary>大写字母高度（<c>cap</c>）。</summary>
    public double CapHeight { get; }

    /// <summary>「水」（U+6C34）的前进宽度（<c>ic</c>）。</summary>
    public double IdeographicAdvance { get; }

    /// <summary>上升高度：<see cref="CapHeight"/> 缺失时 <c>cap</c> 的回退值。</summary>
    public double Ascent { get; }

    /// <summary>全部缺失（按回退值换算）。</summary>
    public static CssFontMetrics Unknown => new(double.NaN, double.NaN, double.NaN, double.NaN);
}

/// <summary>
/// 字体度量的来源（<see cref="CssEnvironment.FontMetrics"/>）：按 <c>font-family</c> 列表、字重、字形风格与字号匹配第一可用字体并返回其度量。
/// 由样式计算线程调用；引擎按（族列表、字重、风格、字号）有上限地缓存结果，字体加载或回退变化后由宿主调用
/// <see cref="Cascade.StyleEngine.FontMetricsChanged"/> 清空缓存并重算依赖字体度量的样式。
/// </summary>
public abstract class CssFontMetricsProvider
{
    public abstract CssFontMetrics GetMetrics(FontFamilyList families, float weight, CssFontStyle style, float fontSize);
}

/// <summary>按（族列表、字重、风格、字号）缓存的字体度量；条目满时整体清空（直接映射的哈希表同样有界，但这里条目少且命中率高）。</summary>
internal sealed class FontMetricsCache
{
    const int MaxEntries = 256;

    readonly struct Key : IEquatable<Key>
    {
        public Key(FontFamilyList families, float weight, CssFontStyle style, float size)
        {
            Families = families;
            Weight = weight;
            Style = style;
            Size = size;
        }

        public readonly FontFamilyList Families;
        public readonly float Weight;
        public readonly CssFontStyle Style;
        public readonly float Size;

        // 族列表通常是同一个实例（继承的字体分组共享），先比引用
        public bool Equals(Key o) => Weight.Equals(o.Weight) && Style == o.Style && Size.Equals(o.Size)
                                     && (ReferenceEquals(Families, o.Families) || Families.Equals(o.Families));
        public override bool Equals(object? obj) => obj is Key k && Equals(k);
        public override int GetHashCode() => HashCodeCompat.Combine(Families.GetHashCode(), Weight.GetHashCode(), (int)Style, Size.GetHashCode());
    }

    readonly Dictionary<Key, CssFontMetrics> _entries = new();

    public int Count => _entries.Count;

    public CssFontMetrics Get(CssFontMetricsProvider provider, FontFamilyList families, float weight, CssFontStyle style, float size)
    {
        var key = new Key(families, weight, style, size);
        if (_entries.TryGetValue(key, out var m)) return m;
        m = provider.GetMetrics(families, weight, style, size);
        if (_entries.Count >= MaxEntries) _entries.Clear();
        _entries[key] = m;
        return m;
    }

    public void Clear() => _entries.Clear();
}

/// <summary>
/// 字体相对单位的换算来源（计算值阶段由级联按元素提供）：本元素的字体与根元素的字体。
/// 换算时把样式标记为依赖字体度量（<see cref="ComputedStyleFlags.DependsOnFontMetrics"/>）。
/// </summary>
internal abstract class FontMetricsSource
{
    /// <summary>一个 <paramref name="unit"/>（ex / ch / cap / ic 或其根单位）的 px 值。</summary>
    public abstract double Measure(CssLengthUnit unit, in LengthContext context);

    /// <summary>没有度量来源时（布局期、解析期）的回退：按规范的比例乘以字号。</summary>
    public static double Fallback(CssLengthUnit unit, double fontSize) => unit switch
    {
        CssLengthUnit.Ex or CssLengthUnit.Rex or CssLengthUnit.Ch or CssLengthUnit.Rch => 0.5 * fontSize,
        CssLengthUnit.Cap or CssLengthUnit.Rcap => 0.7 * fontSize,
        _ => fontSize,
    };

    /// <summary>从度量中取单位对应的值；缺失时按回退值。</summary>
    public static double Pick(CssLengthUnit unit, in CssFontMetrics m, double fontSize)
    {
        double v = unit switch
        {
            CssLengthUnit.Ex or CssLengthUnit.Rex => m.XHeight,
            CssLengthUnit.Ch or CssLengthUnit.Rch => m.ZeroAdvance,
            CssLengthUnit.Cap or CssLengthUnit.Rcap => double.IsNaN(m.CapHeight) || m.CapHeight <= 0 ? m.Ascent : m.CapHeight,
            _ => m.IdeographicAdvance,
        };
        return double.IsNaN(v) || double.IsInfinity(v) || v <= 0 ? Fallback(unit, fontSize) : v;
    }
}
