using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Css.Cascade;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>计数器样式的系统（CSS Counter Styles 3 §3.1）。</summary>
public enum CssCounterSystem : byte
{
    Cyclic,
    Numeric,
    Alphabetic,
    Symbolic,
    Additive,
    Fixed,
    /// <summary><c>extends &lt;counter-style-name&gt;</c>：只出现在未解析的定义中，解析后的样式取被扩展样式的系统。</summary>
    Extends,
}

/// <summary><c>additive-symbols</c> 的一项。</summary>
public readonly struct CssAdditiveSymbol
{
    public CssAdditiveSymbol(int weight, string symbol)
    {
        Weight = weight;
        Symbol = symbol;
    }

    public int Weight { get; }
    public string Symbol { get; }

    public override string ToString() => Weight.ToString(CultureInfo.InvariantCulture) + " " + CssSerializer.SerializeString(Symbol);
}

/// <summary><c>range</c> 的一段（闭区间；<c>infinite</c> 为 <see cref="long.MinValue"/> / <see cref="long.MaxValue"/>）。</summary>
public readonly struct CssCounterRange
{
    public CssCounterRange(long lower, long upper)
    {
        Lower = lower;
        Upper = upper;
    }

    public long Lower { get; }
    public long Upper { get; }

    public bool Contains(long value) => value >= Lower && value <= Upper;

    public override string ToString()
        => (Lower == long.MinValue ? "infinite" : Lower.ToString(CultureInfo.InvariantCulture)) + " "
           + (Upper == long.MaxValue ? "infinite" : Upper.ToString(CultureInfo.InvariantCulture));
}

/// <summary><c>@counter-style</c> 中被显式给出的描述符（<c>extends</c> 时其余描述符取自被扩展的样式）。</summary>
[Flags]
internal enum CounterDescriptors : ushort
{
    None = 0,
    System = 1,
    Symbols = 2,
    AdditiveSymbols = 4,
    Negative = 8,
    Prefix = 16,
    Suffix = 32,
    Range = 64,
    Pad = 128,
    Fallback = 256,
    SpeakAs = 512,
}

/// <summary>
/// 计数器样式（CSS Counter Styles 3）：<c>@counter-style</c> 的定义或预定义样式。不可变；
/// 用 <see cref="CssCounterStyleRegistry"/> 按名称查找并生成计数器表示（含 <c>range</c> 越界与算法失败时的 <c>fallback</c>）。
/// </summary>
public sealed class CssCounterStyle
{
    static readonly string[] NoSymbols = Array.Empty<string>();
    static readonly CssAdditiveSymbol[] NoAdditive = Array.Empty<CssAdditiveSymbol>();

    internal CssCounterStyle(string name) => Name = name;

    /// <summary>样式名（预定义名称为 ASCII 小写，其余区分大小写）。</summary>
    public string Name { get; }

    public CssCounterSystem System { get; internal set; } = CssCounterSystem.Symbolic;

    /// <summary><c>system: extends X</c> 中的 X（只在未解析的定义中）。</summary>
    public string? Extends { get; internal set; }

    /// <summary><c>system: fixed &lt;integer&gt;</c> 的首个符号值（默认 1）。</summary>
    public int FirstSymbolValue { get; internal set; } = 1;

    public IReadOnlyList<string> Symbols => SymbolArray;
    internal string[] SymbolArray = NoSymbols;

    public IReadOnlyList<CssAdditiveSymbol> AdditiveSymbols => AdditiveArray;
    internal CssAdditiveSymbol[] AdditiveArray = NoAdditive;

    public string NegativePrefix { get; internal set; } = "-";
    public string NegativeSuffix { get; internal set; } = string.Empty;
    public string Prefix { get; internal set; } = string.Empty;
    public string Suffix { get; internal set; } = ". ";

    /// <summary><c>range</c>；null 表示 <c>auto</c>（按系统：cyclic / numeric / fixed 为全体整数，alphabetic / symbolic 为 1 起，additive 为 0 起）。</summary>
    public IReadOnlyList<CssCounterRange>? Range => RangeArray;
    internal CssCounterRange[]? RangeArray;

    public int PadLength { get; internal set; }
    public string PadSymbol { get; internal set; } = string.Empty;

    /// <summary><c>fallback</c>（默认 decimal）。</summary>
    public string Fallback { get; internal set; } = "decimal";

    /// <summary><c>speak-as</c>（只解析与保留，朗读由无障碍层决定）；默认 auto。</summary>
    public string SpeakAs { get; internal set; } = "auto";

    internal CounterDescriptors Specified;

    /// <summary>预定义的复杂样式（CSS Counter Styles 3 §7）的算法；与普通系统互斥，扩展时一并继承。</summary>
    internal ComplexAlgorithm? Complex;

    /// <summary>系统是否使用负号（symbolic、alphabetic、numeric、additive）。</summary>
    public bool UsesNegativeSign => System is CssCounterSystem.Symbolic or CssCounterSystem.Alphabetic or CssCounterSystem.Numeric or CssCounterSystem.Additive;

    /// <summary>值是否在 <c>range</c> 内。</summary>
    public bool InRange(int value)
    {
        if (RangeArray is { } ranges)
        {
            foreach (var r in ranges)
                if (r.Contains(value)) return true;
            return false;
        }
        return System switch
        {
            CssCounterSystem.Alphabetic or CssCounterSystem.Symbolic => value >= 1,
            CssCounterSystem.Additive => Complex is { } c ? value >= c.AutoLower && value <= c.AutoUpper : value >= 0,
            _ => true,
        };
    }

    /// <summary>复制（扩展时以被扩展的样式为底，再覆盖显式给出的描述符）。</summary>
    internal CssCounterStyle CloneAs(string name) => new(name)
    {
        System = System,
        FirstSymbolValue = FirstSymbolValue,
        SymbolArray = SymbolArray,
        AdditiveArray = AdditiveArray,
        NegativePrefix = NegativePrefix,
        NegativeSuffix = NegativeSuffix,
        Prefix = Prefix,
        Suffix = Suffix,
        RangeArray = RangeArray,
        PadLength = PadLength,
        PadSymbol = PadSymbol,
        Fallback = Fallback,
        SpeakAs = SpeakAs,
        Complex = Complex,
    };

    /// <summary>
    /// 按本样式的系统生成初始表示（CSS Counter Styles 3 §3.1；使用负号的系统传入绝对值）。系统无法表示该值时返回 null（调用方改用 fallback）。
    /// </summary>
    internal string? Algorithm(long value)
    {
        if (Complex is { } complex) return complex.Represent(value);
        var s = SymbolArray;
        int n = s.Length;
        switch (System)
        {
            case CssCounterSystem.Cyclic:
            {
                if (n == 0) return null;
                long i = (value - 1) % n;
                if (i < 0) i += n;
                return s[i];
            }
            case CssCounterSystem.Fixed:
            {
                long i = value - FirstSymbolValue;
                return i >= 0 && i < n ? s[i] : null;
            }
            case CssCounterSystem.Symbolic:
            {
                if (n == 0 || value < 1) return null;
                long reps = (value + n - 1) / n;
                // 符号重复随值线性增长：规范允许限制（至少 60 次），超出时改用 fallback
                if (reps > MaxSymbolicRepetitions) return null;
                var sym = s[(value - 1) % n];
                var sb = new StringBuilder(sym.Length * (int)reps);
                for (long k = 0; k < reps; k++) sb.Append(sym);
                return sb.ToString();
            }
            case CssCounterSystem.Alphabetic:
            {
                if (n < 2 || value < 1) return null;
                var parts = new List<string>();
                long v = value;
                while (v > 0)
                {
                    v--;
                    parts.Add(s[v % n]);
                    v /= n;
                }
                parts.Reverse();
                return string.Concat(parts);
            }
            case CssCounterSystem.Numeric:
            {
                if (n < 2) return null;
                if (value == 0) return s[0];
                var parts = new List<string>();
                long v = value;
                while (v > 0)
                {
                    parts.Add(s[v % n]);
                    v /= n;
                }
                parts.Reverse();
                return string.Concat(parts);
            }
            case CssCounterSystem.Additive:
            {
                var a = AdditiveArray;
                if (a.Length == 0) return null;
                if (value == 0)
                {
                    foreach (var t in a)
                        if (t.Weight == 0) return t.Symbol;
                    return null;
                }
                var sb = new StringBuilder();
                long v = value;
                foreach (var t in a)
                {
                    if (t.Weight == 0 || t.Weight > v) continue;
                    long reps = v / t.Weight;
                    if (reps * t.Symbol.Length + sb.Length > MaxRepresentationLength) return null;
                    for (long k = 0; k < reps; k++) sb.Append(t.Symbol);
                    v -= reps * t.Weight;
                    if (v == 0) return sb.ToString();
                }
                return null;
            }
            default:
                return null;
        }
    }

    internal const int MaxSymbolicRepetitions = 60;
    internal const int MaxRepresentationLength = 1000;

    public override string ToString() => "@counter-style " + Name;
}

/// <summary>
/// CSS Counter Styles 3 §7 的复杂预定义样式：中日韩的长写法（-9999 到 9999）与埃塞俄比亚数字（1 起）。
/// 对其余描述符而言它们按 additive 系统处理（使用负号）。
/// </summary>
internal sealed class ComplexAlgorithm
{
    readonly string? _digits;     // 0–9 的数字字符（CJK）
    readonly string? _markers;    // 十、百、千的标记（CJK）
    readonly bool _informal;      // 10–19 省略十位的「一」
    readonly bool _keepZero;      // 中文：保留（合并后的）中间零

    ComplexAlgorithm(bool ethiopic, string? digits, string? markers, bool informal, bool keepZero)
    {
        IsEthiopic = ethiopic;
        _digits = digits;
        _markers = markers;
        _informal = informal;
        _keepZero = keepZero;
        AutoLower = ethiopic ? 1 : -9999;
        AutoUpper = ethiopic ? long.MaxValue : 9999;
    }

    public bool IsEthiopic { get; }
    public long AutoLower { get; }
    public long AutoUpper { get; }

    public static ComplexAlgorithm Cjk(string digits, string markers, bool informal, bool chinese) => new(false, digits, markers, informal, chinese);

    public static readonly ComplexAlgorithm Ethiopic = new(true, null, null, false, false);

    public string? Represent(long value) => IsEthiopic ? EthiopicNumeric(value) : CjkLonghand(value);

    /// <summary>§7.1.1：中日韩长写法。</summary>
    string? CjkLonghand(long value)
    {
        if (value < 0 || value > 9999) return null;
        var digits = _digits!;
        if (value == 0) return digits[0].ToString();
        var sb = new StringBuilder();
        int v = (int)value;
        bool pendingZero = false;
        for (int place = 3; place >= 0; place--)
        {
            int pow = place switch { 3 => 1000, 2 => 100, 1 => 10, _ => 1 };
            int d = v / pow % 10;
            if (d == 0)
            {
                // 中文：已有高位数字之后的零合并为一个（末尾的零在遇到下一个非零位时才输出，因此被丢弃）；日文与韩文丢弃所有零
                if (sb.Length > 0 && _keepZero) pendingZero = true;
                continue;
            }
            if (pendingZero)
            {
                sb.Append(digits[0]);
                pendingZero = false;
            }
            // 非正式样式：10–19 省略十位的「一」
            bool dropDigit = place == 1 && d == 1 && _informal && value < 20;
            if (!dropDigit) sb.Append(digits[d]);
            if (place > 0) sb.Append(_markers![place - 1]);
        }
        return sb.ToString();
    }

    /// <summary>§7.2：埃塞俄比亚数字。</summary>
    static string? EthiopicNumeric(long value)
    {
        if (value < 1) return null;
        if (value == 1) return "፩";
        var groups = new List<int>();
        for (long v = value; v > 0; v /= 100) groups.Add((int)(v % 100));
        var sb = new StringBuilder();
        for (int g = groups.Count - 1; g >= 0; g--)
        {
            int gv = groups[g];
            bool mostSignificant = g == groups.Count - 1;
            bool odd = (g & 1) == 1;
            // 值为 0 的组不写数字；值为 1 且是最高组或奇数组时省略数字（只留 ፻ / ፼）
            if (gv != 0 && !(gv == 1 && (mostSignificant || odd)))
            {
                int tens = gv / 10, ones = gv % 10;
                if (tens > 0) sb.Append((char)(0x1371 + tens));
                if (ones > 0) sb.Append((char)(0x1368 + ones));
            }
            if (odd)
            {
                if (gv != 0) sb.Append('፻');
            }
            else if (g > 0) sb.Append('፼');
        }
        return sb.ToString();
    }
}

/// <summary>
/// 按名称查找计数器样式并生成计数器表示（CSS Counter Styles 3 §?「generate a counter representation」）：
/// 越界或算法失败时依次改用 <c>fallback</c>（防环，最终为 decimal），按 <c>pad</c> 补齐，负值包上 <c>negative</c>。
/// <see cref="Predefined"/> 只含预定义样式；样式引擎编译 <c>@counter-style</c> 规则后得到包含作者样式的实例
/// （<see cref="StyleEngine.CounterStyles"/>，样式表变化时换成新实例）。
/// <para>名称：预定义名称不区分 ASCII 大小写，其余区分；未定义的名称按 decimal 处理（规范行为，不报告）。</para>
/// </summary>
public sealed class CssCounterStyleRegistry
{
    /// <summary>只含预定义样式的注册表。</summary>
    public static CssCounterStyleRegistry Predefined { get; } = new(PredefinedCounterStyles.Create(), null);

    readonly Dictionary<string, CssCounterStyle>? _predefined;
    readonly CounterStyleRules? _rules;
    readonly Dictionary<string, CssCounterStyle?> _resolved = new(StringComparer.Ordinal);
    int _resolvedGeneration = -1;

    CssCounterStyleRegistry(Dictionary<string, CssCounterStyle>? predefined, CounterStyleRules? rules)
    {
        _predefined = predefined;
        _rules = rules;
    }

    internal static CssCounterStyleRegistry WithRules(CounterStyleRules rules) => new(null, rules);

    Dictionary<string, CssCounterStyle> PredefinedStyles => _predefined ?? Predefined._predefined!;

    /// <summary>是否有作者（或 UA 样式表）定义的 <c>@counter-style</c>。</summary>
    public bool HasDefinedStyles => _rules is not null;

    /// <summary>预定义名称（不区分 ASCII 大小写）的规范写法；其余名称原样返回。</summary>
    public static string NormalizeName(string name)
    {
        var lower = CssSerializer.ToAsciiLower(name);
        return Predefined._predefined!.ContainsKey(lower) ? lower : name;
    }

    /// <summary>是否为预定义样式名（不区分 ASCII 大小写）。</summary>
    public static bool IsPredefined(string name) => Predefined._predefined!.ContainsKey(CssSerializer.ToAsciiLower(name));

    /// <summary>按名称取（已解析 <c>extends</c> 的）样式；未定义返回 null。</summary>
    public CssCounterStyle? Get(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        name = NormalizeName(name);
        if (_rules is null) return PredefinedStyles.TryGetValue(name, out var p) ? p : null;
        int generation = _rules.Generation;
        if (generation != _resolvedGeneration)
        {
            _resolved.Clear();
            _cycle?.Clear();
            _resolvedGeneration = generation;
        }
        if (_resolved.TryGetValue(name, out var cached)) return cached;
        return Resolve(name, new List<string>());
    }

    /// <summary>
    /// 解析名称（含扩展链）。extends 形成环时，环上的所有样式都按扩展 decimal 处理（§3.1.7）；环外扩展环上样式的照常扩展其结果。
    /// </summary>
    CssCounterStyle? Resolve(string name, List<string> resolving)
    {
        if (_resolved.TryGetValue(name, out var cached)) return cached;
        int at = resolving.IndexOf(name);
        if (at >= 0)
        {
            _cycle ??= new HashSet<string>(StringComparer.Ordinal);
            for (int i = at; i < resolving.Count; i++) _cycle.Add(resolving[i]);
            return null;
        }
        var def = _rules!.Active(name);
        CssCounterStyle? result;
        if (def is null) result = PredefinedStyles.TryGetValue(name, out var p) ? p : null;
        else if (def.System != CssCounterSystem.Extends) result = def;
        else
        {
            resolving.Add(name);
            var baseStyle = resolving.Count > MaxExtendsDepth ? null : Resolve(NormalizeName(def.Extends!), resolving);
            resolving.RemoveAt(resolving.Count - 1);
            // 被扩展的样式不存在、链过长或在环上：按扩展 decimal 处理
            if (baseStyle is null || (_cycle is not null && _cycle.Contains(name))) baseStyle = PredefinedStyles["decimal"];
            result = Merge(def, baseStyle);
        }
        _resolved[name] = result;
        return result;
    }

    const int MaxExtendsDepth = 32;

    HashSet<string>? _cycle;

    static CssCounterStyle Merge(CssCounterStyle def, CssCounterStyle baseStyle)
    {
        var s = baseStyle.CloneAs(def.Name);
        var d = def.Specified;
        if ((d & CounterDescriptors.Negative) != 0)
        {
            s.NegativePrefix = def.NegativePrefix;
            s.NegativeSuffix = def.NegativeSuffix;
        }
        if ((d & CounterDescriptors.Prefix) != 0) s.Prefix = def.Prefix;
        if ((d & CounterDescriptors.Suffix) != 0) s.Suffix = def.Suffix;
        if ((d & CounterDescriptors.Range) != 0) s.RangeArray = def.RangeArray;
        if ((d & CounterDescriptors.Pad) != 0)
        {
            s.PadLength = def.PadLength;
            s.PadSymbol = def.PadSymbol;
        }
        if ((d & CounterDescriptors.Fallback) != 0) s.Fallback = def.Fallback;
        if ((d & CounterDescriptors.SpeakAs) != 0) s.SpeakAs = def.SpeakAs;
        return s;
    }

    /// <summary>
    /// 按 <paramref name="style"/>（省略为 decimal）表示 <paramref name="value"/>，不含前后缀（<c>counter()</c> / <c>counters()</c> 的文字）。
    /// <c>none</c> 得到空串；未定义的样式按 decimal。
    /// </summary>
    public string Format(int value, string? style)
    {
        if (style is null) return Decimal(value);
        if (style.Length == 4 && CssSerializer.EqualsIgnoreAsciiCase(style, "none")) return string.Empty;
        var s = Get(style) ?? PredefinedStyles["decimal"];
        return Represent(value, s, 0);
    }

    /// <summary>
    /// 列表标记（<c>::marker</c> 的 <c>content: normal</c>）的文字：前缀 + 表示 + 后缀（CSS Counter Styles 3 §?「marker representation」）。
    /// 字符串值原样使用；none 得到 null（不生成标记）。
    /// </summary>
    public string? MarkerText(CssListStyleType type, int value)
    {
        if (type.Text is { } text) return text;
        if (type.CounterStyle is not { } name) return null;
        if (CssSerializer.EqualsIgnoreAsciiCase(name, "none")) return null;
        var s = Get(name) ?? PredefinedStyles["decimal"];
        return s.Prefix + Represent(value, s, 0) + s.Suffix;
    }

    /// <summary>§?「generate a counter representation」。</summary>
    string Represent(int value, CssCounterStyle style, int depth)
    {
        if (depth > 8) return Decimal(value);
        if (!style.InRange(value)) return Represent(value, FallbackOf(style), depth + 1);
        bool negative = value < 0 && style.UsesNegativeSign;
        long abs = negative ? -(long)value : value;
        var initial = style.Algorithm(abs);
        if (initial is null) return Represent(value, FallbackOf(style), depth + 1);
        if (style.PadLength > 0 && style.PadSymbol.Length > 0)
        {
            int difference = style.PadLength - Graphemes(initial);
            if (negative) difference -= Graphemes(style.NegativePrefix) + Graphemes(style.NegativeSuffix);
            if (difference > 0)
            {
                difference = Math.Min(difference, CssCounterStyle.MaxRepresentationLength);
                var sb = new StringBuilder();
                for (int i = 0; i < difference; i++) sb.Append(style.PadSymbol);
                initial = sb.Append(initial).ToString();
            }
        }
        return negative ? style.NegativePrefix + initial + style.NegativeSuffix : initial;
    }

    CssCounterStyle FallbackOf(CssCounterStyle style) => Get(style.Fallback) ?? PredefinedStyles["decimal"];

    static int Graphemes(string s)
    {
        if (s.Length <= 1) return s.Length;
        return new StringInfo(s).LengthInTextElements;
    }

    static string Decimal(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>编译后的 <c>@counter-style</c> 规则：同名规则按（来源、层、出现顺序）取最后生效的一条，<c>@media</c> 中的规则按当前环境求值。</summary>
internal sealed class CounterStyleRules
{
    internal sealed class Candidate
    {
        public Candidate(CssCounterStyle style, CascadeOrigin origin, LayerNode layer, MediaGate? media, int order)
        {
            Style = style;
            Origin = origin;
            Layer = layer;
            Media = media;
            Order = order;
        }

        public CssCounterStyle Style { get; }
        public CascadeOrigin Origin { get; }
        public LayerNode Layer { get; }
        public MediaGate? Media { get; }
        public int Order { get; }
    }

    readonly Dictionary<string, List<Candidate>> _byName = new(StringComparer.Ordinal);
    readonly Func<MediaGate, bool> _isActive;
    readonly Func<int> _generation;
    bool _hasMedia;

    public CounterStyleRules(Func<MediaGate, bool> isActive, Func<int> generation)
    {
        _isActive = isActive;
        _generation = generation;
    }

    public int Count => _byName.Count;

    /// <summary>解析结果的有效代号：有 @media 中的规则时随环境变化，否则恒定。</summary>
    public int Generation => _hasMedia ? _generation() : 0;

    public void Add(Candidate c)
    {
        if (!_byName.TryGetValue(c.Style.Name, out var list)) _byName[c.Style.Name] = list = new List<Candidate>(1);
        list.Add(c);
        if (c.Media is not null) _hasMedia = true;
    }

    /// <summary>当前生效的定义（未解析 extends）；没有时为 null。</summary>
    public CssCounterStyle? Active(string name)
    {
        if (!_byName.TryGetValue(name, out var list)) return null;
        Candidate? best = null;
        foreach (var c in list)
        {
            if (c.Media is { } gate && !_isActive(gate)) continue;
            if (best is null || Compare(c, best) > 0) best = c;
        }
        return best?.Style;

        static int Compare(Candidate a, Candidate b)
        {
            if (a.Origin != b.Origin) return a.Origin.CompareTo(b.Origin);
            if (a.Layer.Rank != b.Layer.Rank) return a.Layer.Rank.CompareTo(b.Layer.Rank);
            return a.Order.CompareTo(b.Order);
        }
    }
}

/// <summary><c>@counter-style</c> 描述符的解析（CSS Counter Styles 3 §3）。</summary>
internal static class CounterStyleParser
{
    /// <summary>不能被 <c>@counter-style</c> 重新定义的预定义名称（§3）。</summary>
    public static bool IsNonOverridable(string lowerName) =>
        lowerName is "decimal" or "disc" or "square" or "circle" or "disclosure-open" or "disclosure-closed";

    /// <summary>&lt;counter-style-name&gt;：不是 <c>none</c> 的 &lt;custom-ident&gt;（预定义名称按小写）。</summary>
    public static string? CounterStyleName(CssComponentValue? v)
    {
        if (v is not CssToken { Type: CssTokenType.Ident } t) return null;
        var lower = CssSerializer.ToAsciiLower(t.Value);
        if (lower is "none" or "default" || CssWideKeywordValue.TryParse(lower, out _)) return null;
        return CssCounterStyleRegistry.NormalizeName(t.Value);
    }

    /// <summary>
    /// 解析描述符，得到未解析 <c>extends</c> 的定义。无效的描述符被忽略并报告警告；定义整体无效（缺少系统所需的符号等）时返回 null 并报告错误。
    /// </summary>
    public static CssCounterStyle? Parse(string name, IReadOnlyList<CssDeclaration> declarations, List<CssDiagnostic>? diagnostics, SourceRange range)
    {
        var s = new CssCounterStyle(name);
        foreach (var d in declarations)
        {
            var r = new ValueReader(d.Value);
            bool ok = d.Name switch
            {
                "system" => ParseSystem(ref r, s),
                "symbols" => ParseSymbols(ref r, s),
                "additive-symbols" => ParseAdditive(ref r, s),
                "negative" => ParseNegative(ref r, s),
                "prefix" => ParseSingle(ref r, out var prefix) && Set(s, CounterDescriptors.Prefix, () => s.Prefix = prefix!),
                "suffix" => ParseSingle(ref r, out var suffix) && Set(s, CounterDescriptors.Suffix, () => s.Suffix = suffix!),
                "range" => ParseRange(ref r, s),
                "pad" => ParsePad(ref r, s),
                "fallback" => CounterStyleName(r.Next()) is { } fb && r.AtEnd && Set(s, CounterDescriptors.Fallback, () => s.Fallback = fb),
                "speak-as" => ParseSpeakAs(ref r, s),
                _ => Unknown(d, diagnostics),
            };
            if (!ok && IsKnown(d.Name))
                diagnostics?.Add(new CssDiagnostic(CssDiagnosticCodes.InvalidValue, CssDiagnosticSeverity.Warning,
                    $"@counter-style {name} 的描述符 {d.Name} 的值“{d.ValueText}”无效，已忽略。", d.Range));
        }
        string? problem = Validate(s);
        if (problem is not null)
        {
            diagnostics?.Add(new CssDiagnostic(CssDiagnosticCodes.InvalidAtRule, CssDiagnosticSeverity.Error,
                $"@counter-style {name} 无效（{problem}），不定义计数器样式。", range));
            return null;
        }
        return s;
    }

    static bool IsKnown(string name) => name is "system" or "symbols" or "additive-symbols" or "negative" or "prefix" or "suffix"
        or "range" or "pad" or "fallback" or "speak-as";

    static bool Unknown(CssDeclaration d, List<CssDiagnostic>? diagnostics)
    {
        diagnostics?.Add(new CssDiagnostic(CssDiagnosticCodes.InvalidAtRule, CssDiagnosticSeverity.Warning,
            $"@counter-style 中未知的描述符 '{d.Name}'，已忽略。", d.NameRange));
        return true;
    }

    static bool Set(CssCounterStyle s, CounterDescriptors flag, Action apply)
    {
        apply();
        s.Specified |= flag;
        return true;
    }

    /// <summary>§3.1：系统所需的符号是否齐全；extends 不能同时给出 symbols / additive-symbols。</summary>
    static string? Validate(CssCounterStyle s)
    {
        switch (s.System)
        {
            case CssCounterSystem.Cyclic:
            case CssCounterSystem.Fixed:
            case CssCounterSystem.Symbolic:
                return s.SymbolArray.Length >= 1 ? null : "该系统需要至少一个 symbols";
            case CssCounterSystem.Alphabetic:
            case CssCounterSystem.Numeric:
                return s.SymbolArray.Length >= 2 ? null : "该系统需要至少两个 symbols";
            case CssCounterSystem.Additive:
                return s.AdditiveArray.Length >= 1 ? null : "additive 系统需要 additive-symbols";
            default:
                return (s.Specified & (CounterDescriptors.Symbols | CounterDescriptors.AdditiveSymbols)) != 0
                    ? "extends 系统不能同时给出 symbols 或 additive-symbols" : null;
        }
    }

    static bool ParseSystem(ref ValueReader r, CssCounterStyle s)
    {
        var kw = r.PeekIdentLower();
        if (kw is null) return false;
        r.Advance();
        switch (kw)
        {
            case "cyclic": s.System = CssCounterSystem.Cyclic; break;
            case "numeric": s.System = CssCounterSystem.Numeric; break;
            case "alphabetic": s.System = CssCounterSystem.Alphabetic; break;
            case "symbolic": s.System = CssCounterSystem.Symbolic; break;
            case "additive": s.System = CssCounterSystem.Additive; break;
            case "fixed":
                s.System = CssCounterSystem.Fixed;
                if (!r.AtEnd)
                {
                    if (!TryInteger(r.Next(), out long first) || first < int.MinValue || first > int.MaxValue) return false;
                    s.FirstSymbolValue = (int)first;
                }
                break;
            case "extends":
            {
                var target = CounterStyleName(r.Next());
                if (target is null) return false;
                s.System = CssCounterSystem.Extends;
                s.Extends = target;
                break;
            }
            default:
                return false;
        }
        if (!r.AtEnd) return false;
        s.Specified |= CounterDescriptors.System;
        return true;
    }

    /// <summary>&lt;symbol&gt; = &lt;string&gt; | &lt;image&gt; | &lt;custom-ident&gt;。图像符号不支持（标记以文字绘制），视为无效。</summary>
    static bool TrySymbol(CssComponentValue? v, out string symbol)
    {
        symbol = string.Empty;
        switch (v)
        {
            case CssToken { Type: CssTokenType.String } str:
                symbol = str.Value;
                return true;
            case CssToken { Type: CssTokenType.Ident } id when !CssWideKeywordValue.TryParse(CssSerializer.ToAsciiLower(id.Value), out _):
                symbol = id.Value;
                return true;
            default:
                return false;
        }
    }

    static bool ParseSingle(ref ValueReader r, out string? symbol)
    {
        symbol = null;
        if (!TrySymbol(r.Next(), out var s) || !r.AtEnd) return false;
        symbol = s;
        return true;
    }

    const int MaxSymbols = 1024;

    static bool ParseSymbols(ref ValueReader r, CssCounterStyle s)
    {
        var list = new List<string>();
        while (!r.AtEnd)
        {
            if (list.Count >= MaxSymbols || !TrySymbol(r.Next(), out var sym)) return false;
            list.Add(sym);
        }
        if (list.Count == 0) return false;
        s.SymbolArray = list.ToArray();
        s.Specified |= CounterDescriptors.Symbols;
        return true;
    }

    static bool ParseAdditive(ref ValueReader r, CssCounterStyle s)
    {
        var list = new List<CssAdditiveSymbol>();
        while (true)
        {
            if (list.Count >= MaxSymbols) return false;
            // <integer [0,∞]> && <symbol>（顺序任意）
            var a = r.Next();
            var b = r.Next();
            long weight;
            string sym;
            if (TryInteger(a, out weight) && TrySymbol(b, out sym)) { }
            else if (TrySymbol(a, out sym) && TryInteger(b, out weight)) { }
            else return false;
            if (weight < 0 || weight > int.MaxValue) return false;
            // 权重必须严格递减
            if (list.Count > 0 && weight >= list[list.Count - 1].Weight) return false;
            list.Add(new CssAdditiveSymbol((int)weight, sym));
            if (r.AtEnd) break;
            if (!r.TryComma()) return false;
        }
        s.AdditiveArray = list.ToArray();
        s.Specified |= CounterDescriptors.AdditiveSymbols;
        return true;
    }

    static bool ParseNegative(ref ValueReader r, CssCounterStyle s)
    {
        if (!TrySymbol(r.Next(), out var prefix)) return false;
        string suffix = string.Empty;
        if (!r.AtEnd && !TrySymbol(r.Next(), out suffix)) return false;
        if (!r.AtEnd) return false;
        s.NegativePrefix = prefix;
        s.NegativeSuffix = suffix;
        s.Specified |= CounterDescriptors.Negative;
        return true;
    }

    static bool ParseRange(ref ValueReader r, CssCounterStyle s)
    {
        if (r.TryIdent("auto"))
        {
            if (!r.AtEnd) return false;
            s.RangeArray = null;
            s.Specified |= CounterDescriptors.Range;
            return true;
        }
        var list = new List<CssCounterRange>();
        while (true)
        {
            if (list.Count >= MaxSymbols) return false;
            if (!Bound(r.Next(), long.MinValue, out long lo) || !Bound(r.Next(), long.MaxValue, out long hi) || lo > hi) return false;
            list.Add(new CssCounterRange(lo, hi));
            if (r.AtEnd) break;
            if (!r.TryComma()) return false;
        }
        s.RangeArray = list.ToArray();
        s.Specified |= CounterDescriptors.Range;
        return true;

        static bool Bound(CssComponentValue? v, long infinite, out long value)
        {
            if (v is CssToken t && t.IsIdent("infinite"))
            {
                value = infinite;
                return true;
            }
            return TryInteger(v, out value);
        }
    }

    static bool ParsePad(ref ValueReader r, CssCounterStyle s)
    {
        var a = r.Next();
        var b = r.Next();
        long n;
        string sym;
        if (TryInteger(a, out n) && TrySymbol(b, out sym)) { }
        else if (TrySymbol(a, out sym) && TryInteger(b, out n)) { }
        else return false;
        if (!r.AtEnd || n < 0) return false;
        s.PadLength = (int)Math.Min(n, CssCounterStyle.MaxRepresentationLength);
        s.PadSymbol = sym;
        s.Specified |= CounterDescriptors.Pad;
        return true;
    }

    static bool ParseSpeakAs(ref ValueReader r, CssCounterStyle s)
    {
        var v = r.Next();
        if (v is null || !r.AtEnd) return false;
        string? value = v is CssToken t && CssSerializer.ToAsciiLower(t.Value) is "auto" or "bullets" or "numbers" or "words" or "spell-out"
            ? CssSerializer.ToAsciiLower(t.Value)
            : CounterStyleName(v);
        if (value is null) return false;
        s.SpeakAs = value;
        s.Specified |= CounterDescriptors.SpeakAs;
        return true;
    }

    static bool TryInteger(CssComponentValue? v, out long value)
    {
        value = 0;
        if (v is not CssToken { Type: CssTokenType.Number, NumberType: CssNumberType.Integer } t) return false;
        double d = t.Number;
        if (double.IsNaN(d)) return false;
        value = (long)Math.Max(long.MinValue / 2, Math.Min(long.MaxValue / 2, d));
        return true;
    }
}

/// <summary>预定义计数器样式（CSS Counter Styles 3 §6–7 与「Ready-made Counter Styles」）。</summary>
internal static class PredefinedCounterStyles
{
    public static Dictionary<string, CssCounterStyle> Create()
    {
        var d = new Dictionary<string, CssCounterStyle>(StringComparer.Ordinal);

        void Numeric(string name, int zero)
        {
            var symbols = new string[10];
            for (int i = 0; i < 10; i++) symbols[i] = char.ConvertFromUtf32(zero + i);
            Add(name, CssCounterSystem.Numeric, symbols);
        }

        void Add(string name, CssCounterSystem system, string[] symbols, string? suffix = null, long? rangeLower = null, long? rangeUpper = null)
        {
            var s = new CssCounterStyle(name) { System = system, SymbolArray = symbols };
            if (suffix is not null) s.Suffix = suffix;
            if (rangeLower is not null) s.RangeArray = new[] { new CssCounterRange(rangeLower.Value, rangeUpper ?? long.MaxValue) };
            d[name] = s;
        }

        void Additive(string name, long lower, long upper, params (int, string)[] symbols)
        {
            var a = new CssAdditiveSymbol[symbols.Length];
            for (int i = 0; i < a.Length; i++) a[i] = new CssAdditiveSymbol(symbols[i].Item1, symbols[i].Item2);
            d[name] = new CssCounterStyle(name) { System = CssCounterSystem.Additive, AdditiveArray = a, RangeArray = new[] { new CssCounterRange(lower, upper) } };
        }

        static string[] Chars(string s)
        {
            var list = new List<string>();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == ' ') continue;
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length)
                {
                    list.Add(s.Substring(i, 2));
                    i++;
                }
                else list.Add(s[i].ToString());
            }
            return list.ToArray();
        }

        // §6.1 数字系统
        Numeric("decimal", '0');
        var dlz = new CssCounterStyle("decimal-leading-zero") { System = CssCounterSystem.Numeric, SymbolArray = d["decimal"].SymbolArray, PadLength = 2, PadSymbol = "0" };
        d[dlz.Name] = dlz;
        Numeric("arabic-indic", 0x660);
        Numeric("bengali", 0x9E6);
        Numeric("cambodian", 0x17E0);
        Numeric("khmer", 0x17E0);
        Numeric("devanagari", 0x966);
        Numeric("gujarati", 0xAE6);
        Numeric("gurmukhi", 0xA66);
        Numeric("kannada", 0xCE6);
        Numeric("lao", 0xED0);
        Numeric("malayalam", 0xD66);
        Numeric("mongolian", 0x1810);
        Numeric("myanmar", 0x1040);
        Numeric("oriya", 0xB66);
        Numeric("persian", 0x6F0);
        Numeric("tamil", 0xBE6);
        Numeric("telugu", 0xC66);
        Numeric("thai", 0xE50);
        Numeric("tibetan", 0xF20);
        Add("cjk-decimal", CssCounterSystem.Numeric, Chars("〇 一 二 三 四 五 六 七 八 九"), "、", 0);

        // §6.1 加法系统
        Additive("lower-roman", 1, 3999, (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"),
            (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i"));
        Additive("upper-roman", 1, 3999, (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"),
            (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"));
        var armenianUpper = new (int, string)[36];
        var armenianLower = new (int, string)[36];
        int[] armenianWeights = { 9000, 8000, 7000, 6000, 5000, 4000, 3000, 2000, 1000, 900, 800, 700, 600, 500, 400, 300, 200, 100, 90, 80, 70, 60, 50, 40, 30, 20, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1 };
        for (int i = 0; i < 36; i++)
        {
            // Ա（U+0531）= 1 … Ք（U+0554）= 9000；小写字母在其后 0x30
            armenianUpper[i] = (armenianWeights[i], ((char)(0x554 - i)).ToString());
            armenianLower[i] = (armenianWeights[i], ((char)(0x584 - i)).ToString());
        }
        Additive("armenian", 1, 9999, armenianUpper);
        Additive("upper-armenian", 1, 9999, armenianUpper);
        Additive("lower-armenian", 1, 9999, armenianLower);
        Additive("georgian", 1, 19999,
            (10000, "ჵ"), (9000, "ჰ"), (8000, "ჯ"), (7000, "ჴ"), (6000, "ხ"), (5000, "ჭ"), (4000, "წ"),
            (3000, "ძ"), (2000, "ც"), (1000, "ჩ"), (900, "შ"), (800, "ყ"), (700, "ღ"), (600, "ქ"),
            (500, "ფ"), (400, "ჳ"), (300, "ტ"), (200, "ს"), (100, "რ"), (90, "ჟ"), (80, "პ"),
            (70, "ო"), (60, "ჲ"), (50, "ნ"), (40, "მ"), (30, "ლ"), (20, "კ"), (10, "ი"), (9, "თ"),
            (8, "ჱ"), (7, "ზ"), (6, "ვ"), (5, "ე"), (4, "დ"), (3, "გ"), (2, "ბ"), (1, "ა"));
        Additive("hebrew", 1, 10999,
            (10000, "י׳"), (9000, "ט׳"), (8000, "ח׳"), (7000, "ז׳"), (6000, "ו׳"),
            (5000, "ה׳"), (4000, "ד׳"), (3000, "ג׳"), (2000, "ב׳"), (1000, "א׳"),
            (400, "ת"), (300, "ש"), (200, "ר"), (100, "ק"), (90, "צ"), (80, "פ"), (70, "ע"), (60, "ס"),
            (50, "נ"), (40, "מ"), (30, "ל"), (20, "כ"), (19, "יט"), (18, "יח"), (17, "יז"),
            (16, "טז"), (15, "טו"), (10, "י"), (9, "ט"), (8, "ח"), (7, "ז"), (6, "ו"),
            (5, "ה"), (4, "ד"), (3, "ג"), (2, "ב"), (1, "א"));

        // §6.2 字母系统
        Add("lower-alpha", CssCounterSystem.Alphabetic, Chars("a b c d e f g h i j k l m n o p q r s t u v w x y z"));
        Add("lower-latin", CssCounterSystem.Alphabetic, d["lower-alpha"].SymbolArray);
        Add("upper-alpha", CssCounterSystem.Alphabetic, Chars("A B C D E F G H I J K L M N O P Q R S T U V W X Y Z"));
        Add("upper-latin", CssCounterSystem.Alphabetic, d["upper-alpha"].SymbolArray);
        Add("lower-greek", CssCounterSystem.Alphabetic, Chars("α β γ δ ε ζ η θ ι κ λ μ ν ξ ο π ρ σ τ υ φ χ ψ ω"));
        Add("hiragana", CssCounterSystem.Alphabetic,
            Chars("あ い う え お か き く け こ さ し す せ そ た ち つ て と な に ぬ ね の は ひ ふ へ ほ ま み む め も や ゆ よ ら り る れ ろ わ ゐ ゑ を ん"), "、");
        Add("hiragana-iroha", CssCounterSystem.Alphabetic,
            Chars("い ろ は に ほ へ と ち り ぬ る を わ か よ た れ そ つ ね な ら む う ゐ の お く や ま け ふ こ え て あ さ き ゆ め み し ゑ ひ も せ す"), "、");
        Add("katakana", CssCounterSystem.Alphabetic,
            Chars("ア イ ウ エ オ カ キ ク ケ コ サ シ ス セ ソ タ チ ツ テ ト ナ ニ ヌ ネ ノ ハ ヒ フ ヘ ホ マ ミ ム メ モ ヤ ユ ヨ ラ リ ル レ ロ ワ ヰ ヱ ヲ ン"), "、");
        Add("katakana-iroha", CssCounterSystem.Alphabetic,
            Chars("イ ロ ハ ニ ホ ヘ ト チ リ ヌ ル ヲ ワ カ ヨ タ レ ソ ツ ネ ナ ラ ム ウ ヰ ノ オ ク ヤ マ ケ フ コ エ テ ア サ キ ユ メ ミ シ ヱ ヒ モ セ ス"), "、");

        // §6.3 符号（循环）系统
        Add("disc", CssCounterSystem.Cyclic, new[] { "•" }, " ");
        Add("circle", CssCounterSystem.Cyclic, new[] { "◦" }, " ");
        Add("square", CssCounterSystem.Cyclic, new[] { "▪" }, " ");
        Add("disclosure-open", CssCounterSystem.Cyclic, new[] { "▾" }, " ");
        Add("disclosure-closed", CssCounterSystem.Cyclic, new[] { "▸" }, " ");

        // §6.4 固定系统
        Add("cjk-earthly-branch", CssCounterSystem.Fixed, Chars("子 丑 寅 卯 辰 巳 午 未 申 酉 戌 亥"), "、");
        d["cjk-earthly-branch"].Fallback = "cjk-decimal";
        Add("cjk-heavenly-stem", CssCounterSystem.Fixed, Chars("甲 乙 丙 丁 戊 己 庚 辛 壬 癸"), "、");
        d["cjk-heavenly-stem"].Fallback = "cjk-decimal";

        // §7.1 中日韩长写法（-9999 到 9999，超出时按 cjk-decimal）
        void Cjk(string name, string digits, string markers, bool informal, bool chinese, string negative, string suffix)
        {
            d[name] = new CssCounterStyle(name)
            {
                System = CssCounterSystem.Additive,
                Complex = ComplexAlgorithm.Cjk(digits, markers, informal, chinese),
                NegativePrefix = negative,
                Suffix = suffix,
                Fallback = "cjk-decimal",
            };
        }
        Cjk("japanese-informal", "〇一二三四五六七八九", "十百千", true, false, "マイナス", "、");
        Cjk("japanese-formal", "零壱弐参四伍六七八九", "拾百阡", false, false, "マイナス", "、");
        Cjk("korean-hangul-formal", "영일이삼사오육칠팔구", "십백천", false, false, "마이너스 ", ", ");
        Cjk("korean-hanja-informal", "零一二三四五六七八九", "十百千", true, false, "마이너스 ", ", ");
        Cjk("korean-hanja-formal", "零壹貳參四五六七八九", "拾百仟", false, false, "마이너스 ", ", ");
        Cjk("simp-chinese-informal", "零一二三四五六七八九", "十百千", true, true, "负", "、");
        Cjk("simp-chinese-formal", "零壹贰叁肆伍陆柒捌玖", "拾佰仟", false, true, "负", "、");
        Cjk("trad-chinese-informal", "零一二三四五六七八九", "十百千", true, true, "負", "、");
        Cjk("trad-chinese-formal", "零壹貳參肆伍陸柒捌玖", "拾佰仟", false, true, "負", "、");
        d["cjk-ideographic"] = d["trad-chinese-informal"].CloneAs("cjk-ideographic");

        // §7.2 埃塞俄比亚数字（1 起）
        d["ethiopic-numeric"] = new CssCounterStyle("ethiopic-numeric")
        {
            System = CssCounterSystem.Additive,
            Complex = ComplexAlgorithm.Ethiopic,
            Suffix = "/ ",
        };
        return d;
    }
}
