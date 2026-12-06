using System;
using System.Collections.Generic;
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
        TagLinear => ((LinearLengthPayload)_obj!).Resolve(percentageBasis),
        _ => ((CalcExpression)_obj!).Evaluate(percentageBasis),
    };

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public bool Equals(LengthPercentage other)
    {
        if (((_tag | other._tag) & ~1) == 0)
            return _tag == other._tag && _val.Equals(other._val);
        return EqualsSlow(other);
    }

    bool EqualsSlow(in LengthPercentage other)
        => Length.Equals(other.Length) && Percentage.Equals(other.Percentage) && HasPercentage == other.HasPercentage
           && (ReferenceEquals(Calc, other.Calc) || (Calc is not null && Calc.Equals(other.Calc)));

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
}

/// <summary>
/// 尺寸类计算值（16B 紧凑内联布局，较嵌套结构省 50% 内存）：<c>width/height/min-*/max-*</c>、<c>margin-*</c>、<c>top/right/bottom/left</c>、<c>flex-basis</c>、<c>gap</c>。
/// </summary>
public readonly struct SizeValue : IEquatable<SizeValue>
{
    readonly object? _obj;
    readonly float _val;
    readonly SizeKind _kind;
    readonly byte _lpTag;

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

    public static SizeValue Auto => new(SizeKind.Auto, default);
    public static SizeValue None => new(SizeKind.None, default);
    public static SizeValue Normal => new(SizeKind.Normal, default);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static SizeValue FromPx(float px) => new(SizeKind.LengthPercentage, LengthPercentage.FromPx(px));

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static SizeValue FromPercentage(float percent) => new(SizeKind.LengthPercentage, LengthPercentage.FromPercentage(percent));

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static SizeValue From(LengthPercentage value) => new(SizeKind.LengthPercentage, value);

    public SizeKind Kind => _kind;

    /// <summary><see cref="Kind"/> 为 <see cref="SizeKind.LengthPercentage"/> 时的值。</summary>
    public LengthPercentage Value => _kind == SizeKind.LengthPercentage ? new LengthPercentage(_obj, _val, _lpTag) : default;

    public bool IsAuto => _kind == SizeKind.Auto;

    public bool IsLengthPercentage => _kind == SizeKind.LengthPercentage;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public bool Equals(SizeValue other)
    {
        if (_kind != other._kind) return false;
        if (((_lpTag | other._lpTag) & ~1) == 0)
            return _lpTag == other._lpTag && _val.Equals(other._val);
        return Value.Equals(other.Value);
    }
    public override bool Equals(object? obj) => obj is SizeValue s && Equals(s);
    public override int GetHashCode() => HashCodeCompat.Combine((int)Kind, Value.GetHashCode());
    public static bool operator ==(SizeValue a, SizeValue b) => a.Equals(b);
    public static bool operator !=(SizeValue a, SizeValue b) => !a.Equals(b);

    public override string ToString() => Kind switch
    {
        SizeKind.LengthPercentage => Value.ToString(),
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

    public bool Equals(CornerRadius other) => Horizontal.Equals(other.Horizontal) && Vertical.Equals(other.Vertical);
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

/// <summary>
/// 计算后的非线性 calc 表达式树：叶子只含 px 与百分比，求值时代入百分比基准。由 <c>min()/max()/clamp()</c> 与百分比混用产生。
/// </summary>
public closed class CalcExpression : IEquatable<CalcExpression>
{
    protected CalcExpression() { }

    /// <summary>代入百分比基准（px）求值。结果钳制在有限范围内。</summary>
    public float Evaluate(float percentageBasis) => CalcMath.Finite(EvaluateCore(percentageBasis));

    internal abstract double EvaluateCore(double basis);

    internal abstract void Write(StringBuilder sb, bool top);

    public abstract bool Equals(CalcExpression? other);

    public override bool Equals(object? obj) => obj is CalcExpression c && Equals(c);

    public abstract override int GetHashCode();

    public override string ToString()
    {
        var sb = new StringBuilder();
        Write(sb, top: true);
        return sb.ToString();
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

        internal override double EvaluateCore(double basis) => Px + Percent / 100 * basis;

        internal override void Write(StringBuilder sb, bool top)
        {
            if (Percent == 0) { sb.Append(Num(Px)).Append("px"); return; }
            if (Px == 0) { sb.Append(Num(Percent)).Append('%'); return; }
            if (top) sb.Append("calc(");
            sb.Append(Num(Percent)).Append("% ").Append(Px < 0 ? "- " : "+ ").Append(Num(Math.Abs(Px))).Append("px");
            if (top) sb.Append(')');
        }

        public override bool Equals(CalcExpression? other) => other is Leaf l && l.Px.Equals(Px) && l.Percent.Equals(Percent);
        public override int GetHashCode() => HashCodeCompat.Combine(Px.GetHashCode(), Percent.GetHashCode());
    }

    /// <summary>求和。</summary>
    public sealed class Sum : CalcExpression
    {
        public Sum(IReadOnlyList<CalcExpression> terms) => Terms = terms;

        public IReadOnlyList<CalcExpression> Terms { get; }

        internal override double EvaluateCore(double basis)
        {
            double s = 0;
            for (int i = 0; i < Terms.Count; i++) s += Terms[i].EvaluateCore(basis);
            return s;
        }

        internal override void Write(StringBuilder sb, bool top)
        {
            sb.Append(top ? "calc(" : "(");
            for (int i = 0; i < Terms.Count; i++)
            {
                if (i > 0) sb.Append(" + ");
                Terms[i].Write(sb, false);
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

        internal override double EvaluateCore(double basis) => Operand.EvaluateCore(basis) * Factor;

        internal override void Write(StringBuilder sb, bool top)
        {
            sb.Append(top ? "calc(" : "(");
            Operand.Write(sb, false);
            sb.Append(" * ").Append(Num(Factor)).Append(')');
        }

        public override bool Equals(CalcExpression? other) => other is Product p && p.Factor.Equals(Factor) && p.Operand.Equals(Operand);
        public override int GetHashCode() => HashCodeCompat.Combine(Operand.GetHashCode(), Factor.GetHashCode());
    }

    /// <summary><c>min()</c> 或 <c>max()</c>。</summary>
    public sealed class MinMax : CalcExpression
    {
        public MinMax(bool isMin, IReadOnlyList<CalcExpression> arguments)
        {
            IsMin = isMin;
            Arguments = arguments;
        }

        public bool IsMin { get; }

        public IReadOnlyList<CalcExpression> Arguments { get; }

        internal override double EvaluateCore(double basis)
        {
            double r = Arguments[0].EvaluateCore(basis);
            for (int i = 1; i < Arguments.Count; i++)
            {
                var v = Arguments[i].EvaluateCore(basis);
                r = IsMin ? Math.Min(r, v) : Math.Max(r, v);
            }
            return r;
        }

        internal override void Write(StringBuilder sb, bool top)
        {
            sb.Append(IsMin ? "min(" : "max(");
            for (int i = 0; i < Arguments.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                Arguments[i].Write(sb, true);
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

        internal override double EvaluateCore(double basis)
            => Math.Max(Min.EvaluateCore(basis), Math.Min(Value.EvaluateCore(basis), Max.EvaluateCore(basis)));

        internal override void Write(StringBuilder sb, bool top)
        {
            sb.Append("clamp(");
            Min.Write(sb, true);
            sb.Append(", ");
            Value.Write(sb, true);
            sb.Append(", ");
            Max.Write(sb, true);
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

        internal override double EvaluateCore(double basis) => Value;

        internal override void Write(StringBuilder sb, bool top)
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
        public Function(CalcFunctionKind kind, IReadOnlyList<CalcExpression> arguments, bool degreesArgument = false)
        {
            Kind = kind;
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
            DegreesArgument = degreesArgument;
        }

        public CalcFunctionKind Kind { get; }

        public IReadOnlyList<CalcExpression> Arguments { get; }

        /// <summary>sin/cos/tan 的参数是角度（度）而不是弧度。</summary>
        public bool DegreesArgument { get; }

        internal override double EvaluateCore(double basis)
        {
            var args = new double[Arguments.Count];
            for (int i = 0; i < args.Length; i++) args[i] = Arguments[i].EvaluateCore(basis);
            return CalcFunctions.Evaluate(Kind, DegreesArgument, args);
        }

        internal override void Write(StringBuilder sb, bool top)
        {
            if (Kind is CalcFunctionKind.Multiply or CalcFunctionKind.Invert)
            {
                sb.Append(top ? "calc(" : "(");
                if (Kind == CalcFunctionKind.Invert) sb.Append("1 / ");
                for (int i = 0; i < Arguments.Count; i++)
                {
                    if (i > 0) sb.Append(" * ");
                    Arguments[i].Write(sb, false);
                }
                sb.Append(')');
                return;
            }
            CalcFunctions.WriteOpening(sb, Kind);
            for (int i = 0; i < Arguments.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                Arguments[i].Write(sb, true);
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
