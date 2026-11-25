using System;
using System.Collections.Generic;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>
/// <c>attr( &lt;attr-name&gt; &lt;attr-type&gt;? , &lt;declaration-value&gt;? )</c>（CSS Values 5 §7.7）：与 <c>var()</c> 一样是替换函数，
/// 声明在计算值阶段按元素的属性值替换后再按属性语法解析。
/// <para>
/// <c>&lt;attr-type&gt;</c>：<c>type(&lt;syntax&gt;)</c>（如 <c>type(&lt;length&gt; | auto)</c>，语法同 <c>@property</c>，不允许 <c>&lt;url&gt;</c> /
/// <c>&lt;image&gt;</c>）、<c>raw-string</c> / <c>string</c>（属性值作为 CSS 字符串）、单位（<c>px</c>、<c>em</c>、<c>deg</c>、<c>%</c> 等：属性值按数解析后带上单位），
/// 以及旧草案的类型关键字（<c>number</c>、<c>integer</c>、<c>length</c>、<c>percentage</c>、<c>color</c>、<c>angle</c>、<c>time</c>、<c>ident</c>）。
/// 省略类型时属性值是字符串，属性缺失且没有回退时为空串；带类型时解析失败或属性缺失取回退值，没有回退则计算值时无效。
/// </para>
/// <para>
/// 安全（attr-taint）：<c>attr()</c> 的结果（以及引用了它的自定义属性）不能用在 <c>url()</c>、<c>image-set()</c>、<c>src()</c> 等产生 URL 的函数中，
/// 这样的替换失败。
/// </para>
/// </summary>
internal readonly struct AttrFunction
{
    public enum TypeKind : byte { String, Syntax, Unit }

    AttrFunction(string name, TypeKind kind, CssPropertySyntax? syntax, string? unit, int fallbackStart)
    {
        Name = name;
        Kind = kind;
        Syntax = syntax;
        Unit = unit;
        FallbackStart = fallbackStart;
    }

    /// <summary>属性名（按书写的大小写；元素适配器自行决定是否区分大小写）。</summary>
    public string Name { get; }

    public TypeKind Kind { get; }

    /// <summary><see cref="TypeKind.Syntax"/> 的语法。</summary>
    public CssPropertySyntax? Syntax { get; }

    /// <summary><see cref="TypeKind.Unit"/> 的单位（小写；百分比为 <c>%</c>）。</summary>
    public string? Unit { get; }

    /// <summary>回退值在参数列表中的起点（逗号之后）；没有逗号为 -1。</summary>
    public int FallbackStart { get; }

    public bool HasType => Kind != TypeKind.String;

    public static bool IsAttr(string functionName) => functionName.Length == 4 && CssSerializer.EqualsIgnoreAsciiCase(functionName, "attr");

    /// <summary>解析参数；语法无效返回 false（声明在解析时即无效）。</summary>
    public static bool TryParse(IReadOnlyList<CssComponentValue> args, out AttrFunction result)
    {
        result = default;
        int i = 0;
        Skip(args, ref i);
        if (i >= args.Count || args[i] is not CssToken { Type: CssTokenType.Ident } nameTok) return false;
        string name = nameTok.Value;
        i++;
        // 命名空间前缀（ns|name、*|name）：本引擎的元素没有命名空间，只接受无前缀的形式与空前缀 |name
        if (i < args.Count && args[i] is CssToken bar && bar.IsDelim('|')) return false;
        Skip(args, ref i);
        var kind = TypeKind.String;
        CssPropertySyntax? syntax = null;
        string? unit = null;
        if (i < args.Count && args[i] is not CssToken { Type: CssTokenType.Comma })
        {
            switch (args[i])
            {
                case CssFunction f when CssSerializer.EqualsIgnoreAsciiCase(f.Name, "type"):
                {
                    syntax = ParseSyntax(f.Arguments);
                    if (syntax is null) return false;
                    kind = TypeKind.Syntax;
                    break;
                }
                case CssToken { Type: CssTokenType.Ident } t:
                {
                    var lower = CssSerializer.ToAsciiLower(t.Value);
                    if (lower is "raw-string" or "string") break;
                    var legacy = LegacySyntax(lower);
                    if (legacy is not null)
                    {
                        syntax = legacy;
                        kind = TypeKind.Syntax;
                        break;
                    }
                    if (!IsDimensionUnit(lower)) return false;
                    unit = lower;
                    kind = TypeKind.Unit;
                    break;
                }
                case CssToken pct when pct.IsDelim('%'):
                    unit = "%";
                    kind = TypeKind.Unit;
                    break;
                default:
                    return false;
            }
            i++;
            Skip(args, ref i);
        }
        int fallback = -1;
        if (i < args.Count)
        {
            if (args[i] is not CssToken { Type: CssTokenType.Comma }) return false;
            fallback = i + 1;
        }
        result = new AttrFunction(name, kind, syntax, unit, fallback);
        return true;
    }

    /// <summary><c>type()</c> 中的 &lt;syntax&gt;：由 <c>&lt;type&gt;</c>、<c>|</c>、乘号与标识符组成（不写成字符串）；<c>*</c> 接受任何值。</summary>
    static CssPropertySyntax? ParseSyntax(IReadOnlyList<CssComponentValue> args)
    {
        var text = CssComponentValue.ToCss(args).Trim();
        if (text.Length == 0) return null;
        var syntax = CssPropertySyntax.Parse(text);
        // URL 与图像不能来自属性（attr-taint，CSS Values 5 §7.7.3）
        if (syntax is null || syntax.MentionsUrl) return null;
        return syntax;
    }

    static readonly Dictionary<string, CssPropertySyntax> s_legacy = new(StringComparer.Ordinal);

    static CssPropertySyntax? LegacySyntax(string lower)
    {
        string? text = lower switch
        {
            "number" => "<number>",
            "integer" => "<integer>",
            "length" => "<length>",
            "percentage" => "<percentage>",
            "color" => "<color>",
            "angle" => "<angle>",
            "time" => "<time>",
            "ident" => "<custom-ident>",
            _ => null,
        };
        if (text is null) return null;
        lock (s_legacy)
        {
            if (!s_legacy.TryGetValue(text, out var s)) s_legacy[text] = s = CssPropertySyntax.Parse(text)!;
            return s;
        }
    }

    /// <summary>&lt;attr-unit&gt;：CSS 的维度单位（长度、角度、时间、频率、分辨率、flex）。</summary>
    static bool IsDimensionUnit(string lower)
    {
        if (CssLength.TryParseUnit(lower, out _)) return true;
        return lower is "deg" or "grad" or "rad" or "turn" or "s" or "ms" or "hz" or "khz" or "dpi" or "dpcm" or "dppx" or "x" or "fr";
    }

    static void Skip(IReadOnlyList<CssComponentValue> list, ref int i)
    {
        while (i < list.Count && list[i] is CssToken { Type: CssTokenType.Whitespace }) i++;
    }

    /// <summary>
    /// 按类型把属性值换成组件值；属性缺失或不符合类型时返回 null（调用方改用回退值）。
    /// 省略类型（字符串）时属性缺失也返回 null，由调用方在没有回退时替换为空串。
    /// </summary>
    public IReadOnlyList<CssComponentValue>? Substitute(string? value)
    {
        if (value is null) return null;
        switch (Kind)
        {
            case TypeKind.String:
                return new CssComponentValue[] { CssToken.CreateString(value) };
            case TypeKind.Unit:
            {
                // 属性值按 <number-token> 解析（允许首尾空白），再带上单位
                var tokens = CssComponentValue.ParseList(value);
                int i = 0;
                Skip(tokens, ref i);
                if (i >= tokens.Count || tokens[i] is not CssToken { Type: CssTokenType.Number } n) return null;
                i++;
                Skip(tokens, ref i);
                if (i != tokens.Count) return null;
                return new CssComponentValue[] { Unit == "%" ? CssToken.CreatePercentage(n.Number) : CssToken.CreateDimension(n.Number, Unit!) };
            }
            default:
            {
                // 值的长度有上限：属性来自不可信输入，不能让一次替换产生无界的记号
                if (value.Length > 4096) return null;
                var tokens = CssComponentValue.ParseList(value);
                var trimmed = Trim(tokens);
                if (trimmed.Count == 0 || ContainsSubstitution(trimmed, 0)) return null;
                return Syntax!.Compute(trimmed, null) is null ? null : trimmed;
            }
        }
    }

    static IReadOnlyList<CssComponentValue> Trim(IReadOnlyList<CssComponentValue> list)
    {
        int s = 0, e = list.Count;
        while (s < e && list[s] is CssToken { Type: CssTokenType.Whitespace }) s++;
        while (e > s && list[e - 1] is CssToken { Type: CssTokenType.Whitespace }) e--;
        if (s == 0 && e == list.Count) return list;
        var r = new CssComponentValue[e - s];
        for (int i = s; i < e; i++) r[i - s] = list[i];
        return r;
    }

    /// <summary>属性值中的 var() / env() / attr() 不再替换（规范：属性值按类型解析，替换函数不被识别为有效值）。</summary>
    static bool ContainsSubstitution(IReadOnlyList<CssComponentValue> list, int depth)
    {
        if (depth > 32) return true;
        foreach (var v in list)
        {
            if (v is CssFunction f && (PropertyParsers.IsReferenceFunction(f.Name) || ContainsSubstitution(f.Arguments, depth + 1))) return true;
            if (v is CssSimpleBlock b && ContainsSubstitution(b.Values, depth + 1)) return true;
        }
        return false;
    }

    /// <summary>产生 URL 的函数：其中不能使用 attr() 的结果（attr-taint）。</summary>
    /// <remarks>替换时对每个函数都要判断：先按长度筛掉绝大多数函数（calc、var、rgb …），不做字符串比较。</remarks>
    public static bool IsUrlFunction(string name) => name.Length switch
    {
        3 => CssSerializer.EqualsIgnoreAsciiCase(name, "url") || CssSerializer.EqualsIgnoreAsciiCase(name, "src"),
        5 => CssSerializer.EqualsIgnoreAsciiCase(name, "image"),
        9 => CssSerializer.EqualsIgnoreAsciiCase(name, "image-set"),
        10 => CssSerializer.EqualsIgnoreAsciiCase(name, "cross-fade"),
        17 => CssSerializer.EqualsIgnoreAsciiCase(name, "-webkit-image-set"),
        _ => false,
    };
}
