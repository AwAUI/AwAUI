using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

internal sealed record LinearLengthPayload(float Length, float Percentage)
{
    public float Resolve(float basis) => Length + Percentage / 100f * basis;
}

/// <summary>
/// 计算后的 &lt;length-percentage&gt;（16B 紧凑内联布局）：<c>Length px + Percentage%</c>，
/// 或一棵保留到布局时求值的 <see cref="CalcExpression"/>（含百分比的 <c>min()/max()/clamp()</c> 等非线性表达式）。
/// em/rem/视口单位在计算值阶段已换算为 px（design/16）。
/// </summary>
public readonly struct LengthPercentage : IEquatable<LengthPercentage>
{
    internal const byte TagPx = 0;
    internal const byte TagPercent = 1;
    internal const byte TagLinear = 2;
    internal const byte TagCalc = 3;

    internal readonly object? _obj;
    internal readonly float _val;
    internal readonly byte _tag;

    public LengthPercentage(float length, float percentage)
    {
        if (percentage == 0f)
        {
            _tag = TagPx;
            _val = length;
            _obj = null;
        }
        else if (length == 0f)
        {
            _tag = TagPercent;
            _val = percentage;
            _obj = null;
        }
        else
        {
            _tag = TagLinear;
            _val = 0f;
            _obj = new LinearLengthPayload(length, percentage);
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal LengthPercentage(object? obj, float val, byte tag)
    {
        _obj = obj;
        _val = val;
        _tag = tag;
    }

    public static LengthPercentage Zero => default;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static LengthPercentage FromPx(float px) => new(null, px, TagPx);

    /// <summary>百分比，<paramref name="percent"/> 以百分数表示（50 表示 50%）。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static LengthPercentage FromPercentage(float percent) => new(null, percent, TagPercent);

    /// <summary>线性组合 <c>calc(px + pct%)</c>。</summary>
    internal static LengthPercentage Linear(float px, float percent, bool hasPercentage)
    {
        if (!hasPercentage) return new(null, px, TagPx);
        if (px == 0f) return new(null, percent, TagPercent);
        return new(new LinearLengthPayload(px, percent), 0f, TagLinear);
    }

    /// <summary>非线性表达式（布局时求值）。</summary>
    public static LengthPercentage FromCalc(CalcExpression calc)
        => new(calc ?? throw new ArgumentNullException(nameof(calc)), 0f, TagCalc);

    /// <summary>绝对长度部分（px）。<see cref="Calc"/> 非空时无意义。</summary>
    public float Length => _tag switch
    {
        TagPx => _val,
        TagLinear => ((LinearLengthPayload)_obj!).Length,
        _ => 0f,
    };

    /// <summary>百分比部分（百分数）。<see cref="Calc"/> 非空时无意义。</summary>
    public float Percentage => _tag switch
    {
        TagPercent => _val,
        TagLinear => ((LinearLengthPayload)_obj!).Percentage,
        _ => 0f,
    };

    /// <summary>是否依赖百分比基准（布局时才能得到像素值）。</summary>
    public bool HasPercentage => _tag != TagPx;

    /// <summary>非线性表达式树；线性值为 null。</summary>
    public CalcExpression? Calc => _tag == TagCalc ? (CalcExpression)_obj! : null;

    /// <summary>是否为纯 px 值（不依赖百分比基准）。</summary>
    public bool IsFixed => _tag == TagPx;

    /// <summary>按百分比基准（px）解析为像素。基准未知（如内容尺寸下的百分比高度）时调用方应自行处理。</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public float Resolve(float percentageBasis) => _tag switch
    {
        TagPx => _val,
        TagPercent => _val / 100f * percentageBasis,
        _ => ResolveExpression(percentageBasis),
    };

    // 大量纯 px 和百分比调用点只需标量运算；让共享慢路径承担引用检查。
    [MethodImpl(MethodImplOptions.NoInlining)]
    float ResolveExpression(float basis) => _tag == TagLinear
        ? ((LinearLengthPayload)_obj!).Resolve(basis)
        : ((CalcExpression)_obj!).Evaluate(basis);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public bool Equals(LengthPercentage other) => EqualsByRef(in other);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal bool EqualsByRef(in LengthPercentage other)
    {
        if (((_tag | other._tag) & ~1) == 0)
            return _tag == other._tag && _val.Equals(other._val);
        return EqualsSlow(other);
    }

    // 生成的样式读写和差异比较会重复内联 Equals；混合长度和表达式比较只保留一份。
    [MethodImpl(MethodImplOptions.NoInlining)]
    bool EqualsSlow(in LengthPercentage other)
    {
        // 两个线性值都含百分比基准且不含表达式；直接比较两个 float，保留 float.Equals 的 NaN 语义。
        if (_tag == TagLinear && other._tag == TagLinear)
            return ((LinearLengthPayload)_obj!).Equals((LinearLengthPayload)other._obj!);
        return Length.Equals(other.Length) && Percentage.Equals(other.Percentage) && HasPercentage == other.HasPercentage
            && (ReferenceEquals(Calc, other.Calc) || (Calc is not null && Calc.Equals(other.Calc)));
    }

    public override bool Equals(object? obj) => obj is LengthPercentage l && Equals(l);
    public override int GetHashCode() => HashCodeCompat.Combine(Length.GetHashCode(), Percentage.GetHashCode(), Calc?.GetHashCode() ?? 0);
    public static bool operator ==(LengthPercentage a, LengthPercentage b) => a.Equals(b);
    public static bool operator !=(LengthPercentage a, LengthPercentage b) => !a.Equals(b);

    public override string ToString()
    {
        if (_tag == TagCalc) return ((CalcExpression)_obj!).ToString();
        if (_tag == TagPx) return ValueText.Px(_val);
        if (_tag == TagPercent) return ValueText.Percent(_val);
        var lin = (LinearLengthPayload)_obj!;
        if (lin.Length == 0) return ValueText.Percent(lin.Percentage);
        return lin.Length < 0
            ? "calc(" + ValueText.Percent(lin.Percentage) + " - " + ValueText.Px(-lin.Length) + ")"
            : "calc(" + ValueText.Percent(lin.Percentage) + " + " + ValueText.Px(lin.Length) + ")";
    }
}

/// <summary><see cref="SizeValue"/> 的种类。</summary>
public enum SizeKind : byte
{
    /// <summary>长度/百分比，见 <see cref="SizeValue.Value"/>。</summary>
    LengthPercentage,
    Auto,
    /// <summary><c>none</c>（<c>max-width</c> 等）。</summary>
    None,
    /// <summary><c>normal</c>（<c>gap</c>）。</summary>
    Normal,
    MinContent,
    MaxContent,
    FitContent,
    /// <summary><c>content</c>（<c>flex-basis</c>）。</summary>
    Content,
    /// <summary><c>calc-size(&lt;basis&gt;, &lt;expression&gt;)</c>（CSS Values 5）。</summary>
    CalcSize,
}

/// <summary><see cref="CalcSizeValue"/> 的基准种类（CSS Values 5）。</summary>
public enum CalcSizeBasisKind : byte
{
    Any,
    Auto,
    MinContent,
    MaxContent,
    FitContent,
    Content,
    LengthPercentage,
}

/// <summary>
/// 计算后的 <c>calc-size(&lt;calc-size-basis&gt;, &lt;calc-size-calculation&gt;)</c> 值（CSS Values 5）。
/// 相对单位（em / rem / vw / cqw 等）在计算值阶段已换算为 px；基准与含 <c>size</c> / 百分比的表达式保留到布局阶段求值。
/// </summary>
public sealed class CalcSizeValue : IEquatable<CalcSizeValue>
{
    public CalcSizeValue(CalcSizeBasisKind basisKind, LengthPercentage basisLength, CalcExpression expression)
    {
        BasisKind = basisKind;
        BasisLength = basisKind == CalcSizeBasisKind.LengthPercentage ? basisLength : default;
        Expression = Simplify(expression ?? throw new ArgumentNullException(nameof(expression)));
    }

    /// <summary>基准种类。</summary>
    public CalcSizeBasisKind BasisKind { get; }

    /// <summary><see cref="BasisKind"/> 为 <see cref="CalcSizeBasisKind.LengthPercentage"/> 时的基准长度百分比。</summary>
    public LengthPercentage BasisLength { get; }

    /// <summary>规范化后的计算表达式（可引用 <see cref="CalcExpression.SizeKeyword"/> 与百分比）。</summary>
    public CalcExpression Expression { get; }

    /// <summary>表达式或长度基准是否依赖百分比基准。</summary>
    public bool HasPercentage => Expression.HasPercentage || (BasisKind == CalcSizeBasisKind.LengthPercentage && BasisLength.HasPercentage);

    /// <summary>表达式是否引用了 <c>size</c> 关键字。</summary>
    public bool UsesSize => Expression.HasSize;

    /// <summary>代入百分比基准与固有基准（均按属性对应的盒尺度，逻辑像素）求值。</summary>
    public float Evaluate(float percentageBasis, float sizeBasis)
        => CalcMath.Finite(Expression.EvaluateCore(percentageBasis, sizeBasis));

    /// <summary>把表达式中的 <c>size</c> 关键字替换为 <paramref name="replacement"/> 并化简（嵌套 calc-size 与插值规范化用）。</summary>
    public static CalcExpression SubstituteSize(CalcExpression expr, CalcExpression replacement)
    {
        if (!expr.HasSize) return expr;
        return Simplify(SubstituteCore(expr, replacement));
    }

    static CalcExpression SubstituteCore(CalcExpression expr, CalcExpression replacement) => expr switch
    {
        CalcExpression.SizeKeyword => replacement,
        CalcExpression.Sum s => new CalcExpression.Sum(MapList(s.Terms, replacement)),
        CalcExpression.Product p => new CalcExpression.Product(SubstituteCore(p.Operand, replacement), p.Factor),
        CalcExpression.MinMax m => new CalcExpression.MinMax(m.IsMin, MapList(m.Arguments, replacement)),
        CalcExpression.Clamp c => new CalcExpression.Clamp(
            SubstituteCore(c.Min, replacement),
            SubstituteCore(c.Value, replacement),
            SubstituteCore(c.Max, replacement)),
        CalcExpression.Function f => new CalcExpression.Function(f.Kind, MapList(f.Arguments, replacement), f.DegreesArgument),
        _ => expr,
    };

    static CalcExpression[] MapList(IReadOnlyList<CalcExpression> list, CalcExpression replacement)
    {
        var arr = new CalcExpression[list.Count];
        for (int i = 0; i < arr.Length; i++) arr[i] = SubstituteCore(list[i], replacement);
        return arr;
    }

    /// <summary>把 <c>calc-size()</c> 内部表达式化简为规范线性形式（展平 Sum / Product、合并同类项与 size 系数），避免插值反转时树加深。</summary>
    public static CalcExpression Simplify(CalcExpression expr)
    {
        var acc = new ExprSimplifier();
        acc.Add(expr, 1, 0);
        return acc.Build();
    }

    /// <summary>两个 <c>calc-size</c> 表达式的线性组合 <c>a·wa + b·wb</c>（化简为规范形式）。</summary>
    internal static CalcExpression CombineExpressions(CalcExpression a, double wa, CalcExpression b, double wb)
    {
        var acc = new ExprSimplifier();
        acc.Add(a, wa, 0);
        acc.Add(b, wb, 0);
        return acc.Build();
    }

    struct ExprSimplifier
    {
        double _px, _pct, _size;
        List<(CalcExpression Expr, double Coef)>? _terms;

        public void Add(CalcExpression e, double w, int depth)
        {
            if (w == 0) return;
            switch (e)
            {
                case CalcExpression.Leaf leaf:
                    _px += leaf.Px * w;
                    _pct += leaf.Percent * w;
                    return;
                case CalcExpression.SizeKeyword:
                    _size += w;
                    return;
                case CalcExpression.Sum sum when depth < 64:
                    for (int i = 0; i < sum.Terms.Count; i++) Add(sum.Terms[i], w, depth + 1);
                    return;
                case CalcExpression.Product prod when depth < 64:
                    Add(prod.Operand, w * prod.Factor, depth + 1);
                    return;
                case CalcExpression.MinMax m when depth < 64:
                {
                    var args = new CalcExpression[m.Arguments.Count];
                    for (int i = 0; i < args.Length; i++) args[i] = Simplify(m.Arguments[i]);
                    e = new CalcExpression.MinMax(m.IsMin, args);
                    break;
                }
                case CalcExpression.Clamp c when depth < 64:
                    e = new CalcExpression.Clamp(Simplify(c.Min), Simplify(c.Value), Simplify(c.Max));
                    break;
                case CalcExpression.Function f when depth < 64:
                {
                    var args = new CalcExpression[f.Arguments.Count];
                    for (int i = 0; i < args.Length; i++) args[i] = Simplify(f.Arguments[i]);
                    e = new CalcExpression.Function(f.Kind, args, f.DegreesArgument);
                    break;
                }
            }
            _terms ??= new List<(CalcExpression, double)>();
            for (int i = 0; i < _terms.Count; i++)
            {
                if (!_terms[i].Expr.Equals(e)) continue;
                _terms[i] = (e, _terms[i].Coef + w);
                return;
            }
            _terms.Add((e, w));
        }

        public CalcExpression Build()
        {
            var list = new List<CalcExpression>(4);
            double s = CalcMath.FiniteDouble(_size);
            if (s != 0)
                list.Add(s == 1 ? CalcExpression.SizeKeyword.Instance : new CalcExpression.Product(CalcExpression.SizeKeyword.Instance, s));
            if (_terms is not null)
            {
                for (int i = 0; i < _terms.Count; i++)
                {
                    var (expr, coef) = _terms[i];
                    double c = CalcMath.FiniteDouble(coef);
                    if (c == 0) continue;
                    list.Add(c == 1 ? expr : new CalcExpression.Product(expr, c));
                }
            }
            double pct = CalcMath.FiniteDouble(_pct);
            double px = CalcMath.FiniteDouble(_px);
            if (pct != 0) list.Add(new CalcExpression.Leaf(0, pct));
            if (px != 0) list.Add(new CalcExpression.Leaf(px, 0));
            if (list.Count == 0) return new CalcExpression.Leaf(0, 0);
            return list.Count == 1 ? list[0] : new CalcExpression.Sum(list);
        }
    }

    public bool Equals(CalcSizeValue? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return BasisKind == other.BasisKind
               && (BasisKind != CalcSizeBasisKind.LengthPercentage || BasisLength.Equals(other.BasisLength))
               && Expression.Equals(other.Expression);
    }

    public override bool Equals(object? obj) => obj is CalcSizeValue v && Equals(v);

    public override int GetHashCode() => HashCodeCompat.Combine(
        (int)BasisKind,
        BasisKind == CalcSizeBasisKind.LengthPercentage ? BasisLength.GetHashCode() : 0,
        Expression.GetHashCode());

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append("calc-size(");
        switch (BasisKind)
        {
            case CalcSizeBasisKind.Any: sb.Append("any"); break;
            case CalcSizeBasisKind.Auto: sb.Append("auto"); break;
            case CalcSizeBasisKind.MinContent: sb.Append("min-content"); break;
            case CalcSizeBasisKind.MaxContent: sb.Append("max-content"); break;
            case CalcSizeBasisKind.FitContent: sb.Append("fit-content"); break;
            case CalcSizeBasisKind.Content: sb.Append("content"); break;
            case CalcSizeBasisKind.LengthPercentage: sb.Append(BasisLength.ToString()); break;
        }
        sb.Append(", ");
        Expression.Write(sb, CalcWriteMode.BareTop);
        sb.Append(')');
        return sb.ToString();
    }
}

/// <summary>
/// 尺寸类计算值（16B 紧凑内联布局，较嵌套结构省 50% 内存）：<c>width/height/min-*/max-*</c>、<c>margin-*</c>、<c>top/right/bottom/left</c>、<c>flex-basis</c>、<c>gap</c>。
/// </summary>
public readonly struct SizeValue : IEquatable<SizeValue>
{
    internal readonly object? _obj;
    internal readonly float _val;
    internal readonly SizeKind _kind;
    internal readonly byte _lpTag;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal SizeValue(object? obj, float val, SizeKind kind, byte lpTag)
    {
        _obj = obj;
        _val = val;
        _kind = kind;
        _lpTag = lpTag;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public SizeValue(SizeKind kind, LengthPercentage value)
    {
        _kind = kind;
        if (kind == SizeKind.LengthPercentage)
        {
            _obj = value._obj;
            _val = value._val;
            _lpTag = value._tag;
        }
        else
        {
            _obj = null;
            _val = 0f;
            _lpTag = 0;
        }
    }

    SizeValue(CalcSizeValue calcSize)
    {
        _kind = SizeKind.CalcSize;
        _obj = calcSize ?? throw new ArgumentNullException(nameof(calcSize));
        _val = 0f;
        _lpTag = 0;
    }

    public static SizeValue Auto => new(SizeKind.Auto, default);
    public static SizeValue None => new(SizeKind.None, default);
    public static SizeValue Normal => new(SizeKind.Normal, default);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static SizeValue FromPx(float px) => new(SizeKind.LengthPercentage, LengthPercentage.FromPx(px));

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static SizeValue FromPercentage(float percent) => new(SizeKind.LengthPercentage, LengthPercentage.FromPercentage(percent));

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static SizeValue From(LengthPercentage value) => new(SizeKind.LengthPercentage, value);

    public static SizeValue FromCalcSize(CalcSizeValue calcSize) => new(calcSize);

    public SizeKind Kind => _kind;

    /// <summary><see cref="Kind"/> 为 <see cref="SizeKind.LengthPercentage"/> 时的值。</summary>
    public LengthPercentage Value => _kind == SizeKind.LengthPercentage ? new LengthPercentage(_obj, _val, _lpTag) : default;

    /// <summary><see cref="Kind"/> 为 <see cref="SizeKind.CalcSize"/> 时的值。</summary>
    public CalcSizeValue? CalcSize => _kind == SizeKind.CalcSize ? (CalcSizeValue)_obj! : null;

    public bool IsAuto => _kind == SizeKind.Auto;

    public bool IsLengthPercentage => _kind == SizeKind.LengthPercentage;

    public bool IsCalcSize => _kind == SizeKind.CalcSize;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public bool Equals(SizeValue other) => EqualsByRef(in other);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal bool EqualsByRef(in SizeValue other)
    {
        if (_kind != other._kind) return false;
        if (_kind == SizeKind.CalcSize) return EqualsSlow(in other);
        if (((_lpTag | other._lpTag) & ~1) == 0)
            return _lpTag == other._lpTag && _val.Equals(other._val);
        return EqualsSlow(in other);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    bool EqualsSlow(in SizeValue other)
    {
        if (_kind == SizeKind.CalcSize) return ((CalcSizeValue)_obj!).Equals((CalcSizeValue)other._obj!);
        // 直接用内联的标记和负载，避免重建两个 LengthPercentage 再次进入慢路径。
        if (_lpTag == LengthPercentage.TagLinear && other._lpTag == LengthPercentage.TagLinear)
            return ((LinearLengthPayload)_obj!).Equals((LinearLengthPayload)other._obj!);
        return Value.Equals(other.Value);
    }

    public override bool Equals(object? obj) => obj is SizeValue s && Equals(s);
    public override int GetHashCode() => _kind == SizeKind.CalcSize
        ? HashCodeCompat.Combine((int)_kind, _obj!.GetHashCode())
        : HashCodeCompat.Combine((int)Kind, Value.GetHashCode());
    public static bool operator ==(SizeValue a, SizeValue b) => a.Equals(b);
    public static bool operator !=(SizeValue a, SizeValue b) => !a.Equals(b);

    public override string ToString() => Kind switch
    {
        SizeKind.LengthPercentage => Value.ToString(),
        SizeKind.CalcSize => ((CalcSizeValue)_obj!).ToString(),
        SizeKind.Auto => "auto",
        SizeKind.None => "none",
        SizeKind.Normal => "normal",
        SizeKind.MinContent => "min-content",
        SizeKind.MaxContent => "max-content",
        SizeKind.FitContent => "fit-content",
        _ => "content",
    };
}

/// <summary>圆角半径（水平、垂直）计算值。</summary>
public readonly struct CornerRadius : IEquatable<CornerRadius>
{
    public CornerRadius(LengthPercentage horizontal, LengthPercentage vertical)
    {
        Horizontal = horizontal;
        Vertical = vertical;
    }

    /// <summary>水平半径，百分比相对边框盒宽度。</summary>
    public LengthPercentage Horizontal { get; }

    /// <summary>垂直半径，百分比相对边框盒高度。</summary>
    public LengthPercentage Vertical { get; }

    public bool IsZero => Horizontal.IsFixed && Horizontal.Length == 0 && Vertical.IsFixed && Vertical.Length == 0;

    public bool Equals(CornerRadius other) => EqualsByRef(in other);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal bool EqualsByRef(in CornerRadius other) => Horizontal.Equals(other.Horizontal) && Vertical.Equals(other.Vertical);
    public override bool Equals(object? obj) => obj is CornerRadius r && Equals(r);
    public override int GetHashCode() => HashCodeCompat.Combine(Horizontal.GetHashCode(), Vertical.GetHashCode());
    public static bool operator ==(CornerRadius a, CornerRadius b) => a.Equals(b);
    public static bool operator !=(CornerRadius a, CornerRadius b) => !a.Equals(b);

    public override string ToString()
        => Horizontal.Equals(Vertical) ? Horizontal.ToString() : Horizontal + " " + Vertical;
}

/// <summary>整数或 <c>auto</c>（<c>z-index</c>）。</summary>
public readonly struct IntegerOrAuto : IEquatable<IntegerOrAuto>
{
    public IntegerOrAuto(int value)
    {
        Value = value;
        IsAuto = false;
    }

    IntegerOrAuto(bool auto)
    {
        Value = 0;
        IsAuto = auto;
    }

    public static IntegerOrAuto Auto => new(true);

    public bool IsAuto { get; }

    public int Value { get; }

    public bool Equals(IntegerOrAuto other) => IsAuto == other.IsAuto && Value == other.Value;
    public override bool Equals(object? obj) => obj is IntegerOrAuto i && Equals(i);
    public override int GetHashCode() => IsAuto ? -1 : Value;
    public static bool operator ==(IntegerOrAuto a, IntegerOrAuto b) => a.Equals(b);
    public static bool operator !=(IntegerOrAuto a, IntegerOrAuto b) => !a.Equals(b);
    public override string ToString() => IsAuto ? "auto" : Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

internal enum CalcWriteMode : byte { CalcTop, Nested, BareTop }

/// <summary>
/// 计算后的非线性 calc 表达式树：叶子含 px、百分比或 <c>size</c> 关键字，求值时代入百分比基准与固有尺寸基准。
/// 由 <c>min()/max()/clamp()</c> 与百分比混用或 <c>calc-size()</c> 产生。
/// </summary>
public closed class CalcExpression : IEquatable<CalcExpression>
{
    protected CalcExpression() { }

    /// <summary>代入百分比基准（px）求值。结果钳制在有限范围内。</summary>
    public float Evaluate(float percentageBasis) => CalcMath.Finite(EvaluateCore(percentageBasis, double.NaN));

    /// <summary>代入百分比基准与 <c>calc-size()</c> 的固有尺寸基准（px）求值。结果钳制在有限范围内。</summary>
    public float Evaluate(float percentageBasis, float sizeBasis) => CalcMath.Finite(EvaluateCore(percentageBasis, sizeBasis));

    /// <summary>表达式是否引用了百分比。</summary>
    public abstract bool HasPercentage { get; }

    /// <summary>表达式是否引用了 <c>calc-size()</c> 的 <c>size</c> 关键字。</summary>
    public abstract bool HasSize { get; }

    internal abstract double EvaluateCore(double basis, double sizeBasis);

    internal abstract void Write(StringBuilder sb, CalcWriteMode mode);

    public abstract bool Equals(CalcExpression? other);

    public override bool Equals(object? obj) => obj is CalcExpression c && Equals(c);

    public abstract override int GetHashCode();

    public override string ToString()
    {
        var sb = new StringBuilder();
        Write(sb, CalcWriteMode.CalcTop);
        return sb.ToString();
    }

    /// <summary><c>calc-size()</c> 内部的 <c>size</c> 关键字叶子：布局时代入基准尺寸求值。</summary>
    public sealed class SizeKeyword : CalcExpression
    {
        public static readonly SizeKeyword Instance = new();

        SizeKeyword() { }

        public override bool HasPercentage => false;
        public override bool HasSize => true;

        internal override double EvaluateCore(double basis, double sizeBasis) => sizeBasis;

        internal override void Write(StringBuilder sb, CalcWriteMode mode) => sb.Append("size");

        public override bool Equals(CalcExpression? other) => other is SizeKeyword;
        public override int GetHashCode() => 0x517E;
    }

    /// <summary>叶子：<c>px + pct%</c>。</summary>
    public sealed class Leaf : CalcExpression
    {
        public Leaf(double px, double percent)
        {
            Px = px;
            Percent = percent;
        }

        public double Px { get; }

        public double Percent { get; }

        public override bool HasPercentage => Percent != 0;
        public override bool HasSize => false;

        internal override double EvaluateCore(double basis, double sizeBasis) => Px + (Percent == 0 ? 0 : Percent / 100 * basis);

        internal override void Write(StringBuilder sb, CalcWriteMode mode)
        {
            if (Percent == 0) { sb.Append(Num(Px)).Append("px"); return; }
            if (Px == 0) { sb.Append(Num(Percent)).Append('%'); return; }
            if (mode == CalcWriteMode.CalcTop) sb.Append("calc(");
            sb.Append(Num(Percent)).Append("% ").Append(Px < 0 ? "- " : "+ ").Append(Num(Math.Abs(Px))).Append("px");
            if (mode == CalcWriteMode.CalcTop) sb.Append(')');
        }

        public override bool Equals(CalcExpression? other) => other is Leaf l && l.Px.Equals(Px) && l.Percent.Equals(Percent);
        public override int GetHashCode() => HashCodeCompat.Combine(Px.GetHashCode(), Percent.GetHashCode());
    }

    /// <summary>求和。</summary>
    public sealed class Sum : CalcExpression
    {
        readonly bool _hasPct;
        readonly bool _hasSize;

        public Sum(IReadOnlyList<CalcExpression> terms)
        {
            Terms = terms;
            for (int i = 0; i < terms.Count; i++)
            {
                if (terms[i].HasPercentage) _hasPct = true;
                if (terms[i].HasSize) _hasSize = true;
            }
        }

        public IReadOnlyList<CalcExpression> Terms { get; }

        public override bool HasPercentage => _hasPct;
        public override bool HasSize => _hasSize;

        internal override double EvaluateCore(double basis, double sizeBasis)
        {
            double s = 0;
            for (int i = 0; i < Terms.Count; i++) s += Terms[i].EvaluateCore(basis, sizeBasis);
            return s;
        }

        internal override void Write(StringBuilder sb, CalcWriteMode mode)
        {
            if (mode == CalcWriteMode.BareTop)
            {
                for (int i = 0; i < Terms.Count; i++)
                {
                    var term = Terms[i];
                    if (i > 0)
                    {
                        if (term is Leaf { Percent: 0, Px: < 0 } negPx)
                        {
                            sb.Append(" - ").Append(Num(-negPx.Px)).Append("px");
                            continue;
                        }
                        if (term is Leaf { Px: 0, Percent: < 0 } negPct)
                        {
                            sb.Append(" - ").Append(Num(-negPct.Percent)).Append('%');
                            continue;
                        }
                        sb.Append(" + ");
                    }
                    term.Write(sb, term is Product ? CalcWriteMode.BareTop : CalcWriteMode.Nested);
                }
                return;
            }
            sb.Append(mode == CalcWriteMode.CalcTop ? "calc(" : "(");
            for (int i = 0; i < Terms.Count; i++)
            {
                if (i > 0) sb.Append(" + ");
                Terms[i].Write(sb, CalcWriteMode.Nested);
            }
            sb.Append(')');
        }

        public override bool Equals(CalcExpression? other) => other is Sum s && ListEquals(Terms, s.Terms);
        public override int GetHashCode() => ListHash(Terms, 1);
    }

    /// <summary>乘以一个数。</summary>
    public sealed class Product : CalcExpression
    {
        public Product(CalcExpression operand, double factor)
        {
            Operand = operand;
            Factor = factor;
        }

        public CalcExpression Operand { get; }

        public double Factor { get; }

        public override bool HasPercentage => Operand.HasPercentage;
        public override bool HasSize => Operand.HasSize;

        internal override double EvaluateCore(double basis, double sizeBasis) => Operand.EvaluateCore(basis, sizeBasis) * Factor;

        internal override void Write(StringBuilder sb, CalcWriteMode mode)
        {
            if (mode == CalcWriteMode.BareTop)
            {
                Operand.Write(sb, CalcWriteMode.Nested);
                sb.Append(" * ").Append(Num(Factor));
                return;
            }
            sb.Append(mode == CalcWriteMode.CalcTop ? "calc(" : "(");
            Operand.Write(sb, CalcWriteMode.Nested);
            sb.Append(" * ").Append(Num(Factor)).Append(')');
        }

        public override bool Equals(CalcExpression? other) => other is Product p && p.Factor.Equals(Factor) && p.Operand.Equals(Operand);
        public override int GetHashCode() => HashCodeCompat.Combine(Operand.GetHashCode(), Factor.GetHashCode());
    }

    /// <summary><c>min()</c> 或 <c>max()</c>。</summary>
    public sealed class MinMax : CalcExpression
    {
        readonly bool _hasPct;
        readonly bool _hasSize;

        public MinMax(bool isMin, IReadOnlyList<CalcExpression> arguments)
        {
            IsMin = isMin;
            Arguments = arguments;
            for (int i = 0; i < arguments.Count; i++)
            {
                if (arguments[i].HasPercentage) _hasPct = true;
                if (arguments[i].HasSize) _hasSize = true;
            }
        }

        public bool IsMin { get; }

        public IReadOnlyList<CalcExpression> Arguments { get; }

        public override bool HasPercentage => _hasPct;
        public override bool HasSize => _hasSize;

        internal override double EvaluateCore(double basis, double sizeBasis)
        {
            double r = Arguments[0].EvaluateCore(basis, sizeBasis);
            for (int i = 1; i < Arguments.Count; i++)
            {
                var v = Arguments[i].EvaluateCore(basis, sizeBasis);
                r = IsMin ? Math.Min(r, v) : Math.Max(r, v);
            }
            return r;
        }

        internal override void Write(StringBuilder sb, CalcWriteMode mode)
        {
            sb.Append(IsMin ? "min(" : "max(");
            for (int i = 0; i < Arguments.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                Arguments[i].Write(sb, CalcWriteMode.CalcTop);
            }
            sb.Append(')');
        }

        public override bool Equals(CalcExpression? other) => other is MinMax m && m.IsMin == IsMin && ListEquals(Arguments, m.Arguments);
        public override int GetHashCode() => ListHash(Arguments, IsMin ? 2 : 3);
    }

    /// <summary><c>clamp(min, value, max)</c>：<c>max(min, min(value, max))</c>。</summary>
    public sealed class Clamp : CalcExpression
    {
        public Clamp(CalcExpression min, CalcExpression value, CalcExpression max)
        {
            Min = min;
            Value = value;
            Max = max;
        }

        public CalcExpression Min { get; }
        public CalcExpression Value { get; }
        public CalcExpression Max { get; }

        public override bool HasPercentage => Min.HasPercentage || Value.HasPercentage || Max.HasPercentage;
        public override bool HasSize => Min.HasSize || Value.HasSize || Max.HasSize;

        internal override double EvaluateCore(double basis, double sizeBasis)
            => Math.Max(Min.EvaluateCore(basis, sizeBasis), Math.Min(Value.EvaluateCore(basis, sizeBasis), Max.EvaluateCore(basis, sizeBasis)));

        internal override void Write(StringBuilder sb, CalcWriteMode mode)
        {
            sb.Append("clamp(");
            Min.Write(sb, CalcWriteMode.CalcTop);
            sb.Append(", ");
            Value.Write(sb, CalcWriteMode.CalcTop);
            sb.Append(", ");
            Max.Write(sb, CalcWriteMode.CalcTop);
            sb.Append(')');
        }

        public override bool Equals(CalcExpression? other)
            => other is Clamp c && c.Min.Equals(Min) && c.Value.Equals(Value) && c.Max.Equals(Max);

        public override int GetHashCode() => HashCodeCompat.Combine(Min.GetHashCode(), Value.GetHashCode(), Max.GetHashCode());
    }

    /// <summary>
    /// 常量：数、角度（度）或时间（毫秒）。只出现在含百分比的数学函数的参数中（如 <c>round(50%, 10px)</c> 之外的
    /// <c>calc(10px * pow(sign(50% - 1px), 2))</c> 里的 2）。
    /// </summary>
    public sealed class Constant : CalcExpression
    {
        public Constant(double value, string unit)
        {
            Value = value;
            Unit = unit ?? string.Empty;
        }

        public double Value { get; }

        /// <summary>序列化用的单位：空（数）、<c>deg</c> 或 <c>ms</c>。</summary>
        public string Unit { get; }

        public override bool HasPercentage => false;
        public override bool HasSize => false;

        internal override double EvaluateCore(double basis, double sizeBasis) => Value;

        internal override void Write(StringBuilder sb, CalcWriteMode mode)
        {
            if (double.IsNaN(Value)) { sb.Append(Unit.Length == 0 ? "NaN" : "(NaN * 1" + Unit + ")"); return; }
            if (double.IsInfinity(Value))
            {
                var inf = Value > 0 ? "infinity" : "-infinity";
                sb.Append(Unit.Length == 0 ? inf : "(" + inf + " * 1" + Unit + ")");
                return;
            }
            sb.Append(Num(Value)).Append(Unit);
        }

        public override bool Equals(CalcExpression? other) => other is Constant c && c.Value.Equals(Value) && c.Unit == Unit;
        public override int GetHashCode() => HashCodeCompat.Combine(Value.GetHashCode(), Unit.GetHashCode());
    }

    /// <summary>
    /// 数学函数（<c>round()</c>、<c>mod()</c>、<c>abs()</c>、<c>sign()</c>、三角与指数函数等，见 <see cref="CalcFunctionKind"/>）
    /// 或依赖百分比的数值因子之积 / 倒数。参数与结果都以 px、度、毫秒或数为单位。
    /// </summary>
    public sealed class Function : CalcExpression
    {
        readonly bool _hasPct;
        readonly bool _hasSize;

        public Function(CalcFunctionKind kind, IReadOnlyList<CalcExpression> arguments, bool degreesArgument = false)
        {
            Kind = kind;
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
            DegreesArgument = degreesArgument;
            for (int i = 0; i < arguments.Count; i++)
            {
                if (arguments[i].HasPercentage) _hasPct = true;
                if (arguments[i].HasSize) _hasSize = true;
            }
        }

        public CalcFunctionKind Kind { get; }

        public IReadOnlyList<CalcExpression> Arguments { get; }

        /// <summary>sin/cos/tan 的参数是角度（度）而不是弧度。</summary>
        public bool DegreesArgument { get; }

        public override bool HasPercentage => _hasPct;
        public override bool HasSize => _hasSize;

        internal override double EvaluateCore(double basis, double sizeBasis)
        {
            var args = new double[Arguments.Count];
            for (int i = 0; i < args.Length; i++) args[i] = Arguments[i].EvaluateCore(basis, sizeBasis);
            return CalcFunctions.Evaluate(Kind, DegreesArgument, args);
        }

        internal override void Write(StringBuilder sb, CalcWriteMode mode)
        {
            if (Kind is CalcFunctionKind.Multiply or CalcFunctionKind.Invert)
            {
                if (mode != CalcWriteMode.BareTop) sb.Append(mode == CalcWriteMode.CalcTop ? "calc(" : "(");
                if (Kind == CalcFunctionKind.Invert) sb.Append("1 / ");
                for (int i = 0; i < Arguments.Count; i++)
                {
                    if (i > 0) sb.Append(" * ");
                    Arguments[i].Write(sb, CalcWriteMode.Nested);
                }
                if (mode != CalcWriteMode.BareTop) sb.Append(')');
                return;
            }
            CalcFunctions.WriteOpening(sb, Kind);
            for (int i = 0; i < Arguments.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                Arguments[i].Write(sb, CalcWriteMode.CalcTop);
            }
            sb.Append(')');
        }

        public override bool Equals(CalcExpression? other)
            => other is Function f && f.Kind == Kind && f.DegreesArgument == DegreesArgument && ListEquals(Arguments, f.Arguments);

        public override int GetHashCode() => ListHash(Arguments, 16 + (int)Kind * 2 + (DegreesArgument ? 1 : 0));
    }

    static string Num(double v)
    {
        double r = Math.Round(v, 4);
        return CssSerializer.FormatNumber(r == 0 ? 0 : r);
    }

    static bool ListEquals(IReadOnlyList<CalcExpression> a, IReadOnlyList<CalcExpression> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!a[i].Equals(b[i])) return false;
        return true;
    }

    static int ListHash(IReadOnlyList<CalcExpression> list, int seed)
    {
        int h = seed;
        for (int i = 0; i < list.Count; i++) h = HashCodeCompat.Combine(h, list[i].GetHashCode());
        return h;
    }
}

/// <summary>数值辅助。</summary>
internal static class CalcMath
{
    /// <summary>calc 结果的有限范围（CSS Values 4：无穷钳制到实现支持的最大值，NaN 视为 0）。</summary>
    public const double MaxFinite = 1e30;

    public static float Finite(double v)
    {
        if (double.IsNaN(v)) return 0;
        if (v > MaxFinite) return (float)MaxFinite;
        if (v < -MaxFinite) return (float)-MaxFinite;
        return (float)v;
    }

    public static double FiniteDouble(double v)
    {
        if (double.IsNaN(v)) return 0;
        if (v > MaxFinite) return MaxFinite;
        if (v < -MaxFinite) return -MaxFinite;
        return v;
    }

    public static double Clamp(double v, double min, double max) => v < min ? min : v > max ? max : v;
}
