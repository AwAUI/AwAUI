using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>calc 表达式（及普通数值）的类型类别（CSS Values 4 §10.8 的简化）。</summary>
internal enum CalcCategory : byte
{
    Number,
    Length,
    Percent,
    /// <summary>长度与百分比的混合。</summary>
    LengthPercent,
    Angle,
    Time,
}

/// <summary>百分比在当前上下文中的含义。</summary>
internal enum PercentMode : byte
{
    /// <summary>不允许百分比。</summary>
    None,
    /// <summary>百分比与长度可混合（&lt;length-percentage&gt;）。</summary>
    Length,
    /// <summary>百分比解析为数值（<c>50%</c> = <c>0.5</c>，如 <c>opacity</c>、颜色的 alpha）。</summary>
    Number,
}

/// <summary>数学函数（CSS Values 4 §10）：计算值中保留为表达式树（<see cref="CalcExpression.Function"/>）的函数种类。</summary>
public enum CalcFunctionKind : byte
{
    /// <summary>乘积（含依赖百分比的数值因子，如 <c>10px * sign(50% - 1px)</c>）。</summary>
    Multiply,
    /// <summary>倒数（除法）。</summary>
    Invert,
    RoundNearest,
    RoundUp,
    RoundDown,
    RoundToZero,
    Mod,
    Rem,
    Abs,
    Sign,
    Sin,
    Cos,
    Tan,
    Asin,
    Acos,
    Atan,
    Atan2,
    Pow,
    Sqrt,
    Hypot,
    Log,
    Exp,
}

/// <summary>
/// 指定值阶段的数值表达式：普通数值/维度是叶子，<c>calc()/min()/max()/clamp()</c> 是内部节点。
/// 在计算值阶段经 <see cref="Compute"/> 化为 px + % 的线性形式或 <see cref="CalcExpression"/> 树。
/// </summary>
internal closed class CalcNode
{
    public CalcCategory Category { get; protected set; }

    /// <summary>是否含有需要上下文（em、视口单位）才能换算的长度。</summary>
    public abstract bool IsContextDependent { get; }

    /// <summary>是否含视口单位（视口变化时需要重算）。</summary>
    public abstract bool UsesViewport { get; }

    /// <summary>是否含百分比叶子（<c>sign(50% - 10px)</c> 这类数值结果依赖百分比基准时，只能出现在长度百分比上下文中）。</summary>
    public abstract bool HasPercent { get; }

    /// <summary>是否为原样书写的单个数值（非函数）。</summary>
    public virtual bool IsLeaf => false;

    public abstract CalcResult Compute(in LengthContext context);

    public abstract void Write(StringBuilder sb);

    public override string ToString()
    {
        var sb = new StringBuilder();
        Write(sb);
        return sb.ToString();
    }
}

/// <summary>计算结果：数值（Number/Angle/Time 类别，角度为度、时间为毫秒），或长度的线性形式/表达式树。</summary>
internal readonly struct CalcResult
{
    public CalcResult(double number)
    {
        Number = number;
        Px = 0;
        Pct = 0;
        HasPct = false;
        Tree = null;
    }

    public CalcResult(double px, double pct, bool hasPct)
    {
        Number = 0;
        Px = px;
        Pct = pct;
        HasPct = hasPct;
        Tree = null;
    }

    public CalcResult(CalcExpression tree)
    {
        Number = 0;
        Px = 0;
        Pct = 0;
        HasPct = tree.HasPercentage;
        Tree = tree;
    }

    public double Number { get; }
    public double Px { get; }
    public double Pct { get; }
    public bool HasPct { get; }
    public CalcExpression? Tree { get; }

    public CalcExpression ToExpression() => Tree ?? new CalcExpression.Leaf(Px, Pct);

    public LengthPercentage ToLengthPercentage()
    {
        if (Tree is not null) return LengthPercentage.FromCalc(Tree);
        return LengthPercentage.Linear(CalcMath.Finite(Px), CalcMath.Finite(Pct), HasPct);
    }
}

/// <summary>叶子：数、百分比、长度、角度或时间。</summary>
internal sealed class CalcLeaf : CalcNode
{
    CalcLeaf(CalcCategory category, double value, CssLengthUnit unit, string? unitText, bool isSize = false)
    {
        Category = category;
        Value = value;
        Unit = unit;
        UnitText = unitText;
        IsSize = isSize;
    }

    /// <summary><c>calc-size()</c> 表达式中的 <c>size</c> 关键字。</summary>
    public static readonly CalcLeaf Size = new(CalcCategory.LengthPercent, 0, CssLengthUnit.Px, null, isSize: true);

    public static CalcLeaf Number(double v) => new(CalcCategory.Number, v, CssLengthUnit.Px, null);
    public static CalcLeaf Percent(double v) => new(CalcCategory.Percent, v, CssLengthUnit.Percent, null);
    public static CalcLeaf Length(CssLength l) => new(l.IsPercentage ? CalcCategory.Percent : CalcCategory.Length, l.Value, l.Unit, null);
    /// <summary>角度（已换算为度）。</summary>
    public static CalcLeaf Angle(double degrees, string unitText) => new(CalcCategory.Angle, degrees, CssLengthUnit.Px, unitText);
    /// <summary>时间（已换算为毫秒）。</summary>
    public static CalcLeaf Time(double ms, string unitText) => new(CalcCategory.Time, ms, CssLengthUnit.Px, unitText);

    public double Value { get; }

    public CssLengthUnit Unit { get; }

    /// <summary>角度/时间的原始单位（序列化用）。</summary>
    public string? UnitText { get; }

    /// <summary>是否为 <c>calc-size()</c> 的 <c>size</c> 关键字。</summary>
    public bool IsSize { get; }

    /// <summary>无上下文依赖表达式（px / % / 纯数）在解析期预计算时复用的静态上下文。</summary>
    internal static readonly LengthContext StaticContext = new(16, 16, new CssEnvironment());

    public override bool IsLeaf => true;

    public override bool IsContextDependent => Category == CalcCategory.Length && Unit > CssLengthUnit.Pc;

    public override bool UsesViewport => Category == CalcCategory.Length
        && ((Unit >= CssLengthUnit.Vw && Unit <= CssLengthUnit.Dvmax) || (Unit >= CssLengthUnit.Cqw && Unit <= CssLengthUnit.Cqmax));

    public override bool HasPercent => Category == CalcCategory.Percent;

    public override CalcResult Compute(in LengthContext context)
    {
        if (IsSize) return new CalcResult(CalcExpression.SizeKeyword.Instance);
        switch (Category)
        {
            case CalcCategory.Length: return new CalcResult(new CssLength(Value, Unit).ToPx(context), 0, false);
            case CalcCategory.Percent: return new CalcResult(0, Value, true);
            default: return new CalcResult(Value);
        }
    }

    public override void Write(StringBuilder sb)
    {
        if (IsSize) { sb.Append("size"); return; }
        switch (Category)
        {
            case CalcCategory.Length:
            case CalcCategory.Percent: sb.Append(new CssLength(Value, Unit).ToString()); break;
            case CalcCategory.Angle: sb.Append(CssSerializer.FormatNumber(Value)).Append("deg"); break;
            case CalcCategory.Time: sb.Append(CssSerializer.FormatNumber(Value)).Append("ms"); break;
            default: sb.Append(CssSerializer.FormatNumber(Value)); break;
        }
    }
}

/// <summary>内部节点：求和、乘积、倒数、min/max/clamp 与其余数学函数（round/mod/rem/abs/sign/三角/指数函数）。</summary>
internal sealed class CalcOperation : CalcNode
{
    public enum Op : byte { Sum, Product, Invert, Negate, Min, Max, Clamp, Calc, Function }

    public CalcOperation(Op op, CalcCategory category, CalcNode[] operands)
    {
        Operator = op;
        Category = category;
        Operands = operands;
        foreach (var o in operands)
        {
            if (o.IsContextDependent) _contextDependent = true;
            if (o.UsesViewport) _viewport = true;
            if (o.HasPercent) _percent = true;
        }
    }

    /// <summary>数学函数节点（<see cref="Op.Function"/>）。</summary>
    public CalcOperation(CalcFunctionKind function, CalcCategory category, CalcNode[] operands) : this(Op.Function, category, operands)
    {
        Function = function;
        // 三角函数的参数是角度时按度求值，是数时按弧度
        DegreesArgument = function is CalcFunctionKind.Sin or CalcFunctionKind.Cos or CalcFunctionKind.Tan && operands[0].Category == CalcCategory.Angle;
    }

    readonly bool _contextDependent;
    readonly bool _viewport;
    readonly bool _percent;

    public Op Operator { get; }

    /// <summary><see cref="Op.Function"/> 时的函数种类。</summary>
    public CalcFunctionKind Function { get; }

    /// <summary>sin/cos/tan 的参数是角度（度）。</summary>
    public bool DegreesArgument { get; }

    public CalcNode[] Operands { get; }

    public override bool IsContextDependent => _contextDependent;

    public override bool UsesViewport => _viewport;

    public override bool HasPercent => _percent;

    static bool IsNumeric(CalcCategory c) => c is CalcCategory.Number or CalcCategory.Angle or CalcCategory.Time;

    public override CalcResult Compute(in LengthContext context)
    {
        if (Operator == Op.Calc) return Operands[0].Compute(context);
        var results = new CalcResult[Operands.Length];
        bool tree = false;
        for (int i = 0; i < results.Length; i++)
        {
            results[i] = Operands[i].Compute(context);
            tree |= results[i].Tree is not null;
        }
        if (Operator == Op.Function) return ComputeFunction(results, tree);
        bool numeric = IsNumeric(Category);
        // 数值结果依赖百分比基准（如 sign(50% - 10px)）：整个运算保留为表达式树，在布局时代入基准求值
        if (tree && (numeric || Operator == Op.Product && NumberFactorIsTree(results))) return new CalcResult(BuildTree(results));
        switch (Operator)
        {
            case Op.Negate:
                return Scale(results[0], -1, numeric);
            case Op.Invert:
                return new CalcResult(1 / results[0].Number);
            case Op.Sum:
            {
                if (numeric)
                {
                    double s = 0;
                    foreach (var r in results) s += r.Number;
                    return new CalcResult(s);
                }
                if (!tree)
                {
                    double px = 0, pct = 0;
                    bool hasPct = false;
                    foreach (var r in results)
                    {
                        px += r.Px;
                        pct += r.Pct;
                        hasPct |= r.HasPct;
                    }
                    return new CalcResult(px, pct, hasPct);
                }
                var terms = new CalcExpression[results.Length];
                for (int i = 0; i < results.Length; i++) terms[i] = results[i].ToExpression();
                return new CalcResult(new CalcExpression.Sum(terms));
            }
            case Op.Product:
            {
                double factor = 1;
                CalcResult? dimension = null;
                for (int i = 0; i < results.Length; i++)
                {
                    if (Operands[i].Category == CalcCategory.Number) factor *= results[i].Number;
                    else dimension = results[i];
                }
                if (dimension is null) return new CalcResult(factor);
                return Scale(dimension.Value, factor, numeric);
            }
            case Op.Min:
            case Op.Max:
            {
                bool isMin = Operator == Op.Min;
                bool linear = !tree;
                if (linear)
                {
                    foreach (var r in results)
                        if (r.HasPct) linear = false;
                }
                if (numeric)
                {
                    double v = results[0].Number;
                    for (int i = 1; i < results.Length; i++) v = isMin ? Math.Min(v, results[i].Number) : Math.Max(v, results[i].Number);
                    return new CalcResult(v);
                }
                if (linear)
                {
                    double v = results[0].Px;
                    for (int i = 1; i < results.Length; i++) v = isMin ? Math.Min(v, results[i].Px) : Math.Max(v, results[i].Px);
                    return new CalcResult(v, 0, false);
                }
                var args = new CalcExpression[results.Length];
                for (int i = 0; i < results.Length; i++) args[i] = results[i].ToExpression();
                return new CalcResult(new CalcExpression.MinMax(isMin, args));
            }
            case Op.Clamp:
            {
                var a = results[0];
                var b = results[1];
                var c = results[2];
                if (numeric) return new CalcResult(Math.Max(a.Number, Math.Min(b.Number, c.Number)));
                if (!tree && !a.HasPct && !b.HasPct && !c.HasPct) return new CalcResult(Math.Max(a.Px, Math.Min(b.Px, c.Px)), 0, false);
                return new CalcResult(new CalcExpression.Clamp(a.ToExpression(), b.ToExpression(), c.ToExpression()));
            }
            default:
                throw new InvalidOperationException();
        }
    }

    bool NumberFactorIsTree(CalcResult[] results)
    {
        for (int i = 0; i < results.Length; i++)
            if (Operands[i].Category == CalcCategory.Number && results[i].Tree is not null) return true;
        return false;
    }

    /// <summary>
    /// 数学函数求值。参数全是数（含角度、时间）时直接求值；全是不含百分比的长度时按 px 求值；全是纯百分比时在百分比空间求值
    /// （这些函数对正的基准是齐次的：<c>round(33%, 10%)</c> = 30%）；其余（px 与 % 混合、参数本身是表达式树）保留为表达式树。
    /// </summary>
    CalcResult ComputeFunction(CalcResult[] results, bool tree)
    {
        int n = results.Length;
        int mode = tree ? 3 : 0; // 0 = 数，1 = px，2 = 百分比，3 = 表达式树
        if (mode == 0)
        {
            bool allNumeric = true, anyPct = false, allPurePct = true;
            for (int i = 0; i < n; i++)
            {
                if (!IsNumeric(Operands[i].Category)) allNumeric = false;
                if (results[i].HasPct) anyPct = true;
                if (!results[i].HasPct || results[i].Px != 0) allPurePct = false;
            }
            mode = allNumeric ? 0 : !anyPct ? 1 : allPurePct ? 2 : 3;
        }
        if (mode == 3)
        {
            var exprs = new CalcExpression[n];
            for (int i = 0; i < n; i++) exprs[i] = Expression(Operands[i], results[i]);
            return new CalcResult(new CalcExpression.Function(Function, exprs, DegreesArgument));
        }
        var args = new double[n];
        for (int i = 0; i < n; i++) args[i] = mode == 0 ? results[i].Number : mode == 1 ? results[i].Px : results[i].Pct;
        double v = CalcFunctions.Evaluate(Function, DegreesArgument, args);
        if (IsNumeric(Category)) return new CalcResult(v);
        return mode == 2 ? new CalcResult(0, v, true) : new CalcResult(v, 0, false);
    }

    /// <summary>运算数的计算结果转为表达式树节点：数值类为常量（角度按度、时间按毫秒），长度为 px + %。</summary>
    static CalcExpression Expression(CalcNode node, CalcResult r)
    {
        if (r.Tree is not null) return r.Tree;
        return node.Category switch
        {
            CalcCategory.Number => new CalcExpression.Constant(r.Number, string.Empty),
            CalcCategory.Angle => new CalcExpression.Constant(r.Number, "deg"),
            CalcCategory.Time => new CalcExpression.Constant(r.Number, "ms"),
            _ => new CalcExpression.Leaf(r.Px, r.Pct),
        };
    }

    CalcExpression BuildTree(CalcResult[] results)
    {
        var e = new CalcExpression[results.Length];
        for (int i = 0; i < e.Length; i++) e[i] = Expression(Operands[i], results[i]);
        return Operator switch
        {
            Op.Sum => new CalcExpression.Sum(e),
            Op.Product => new CalcExpression.Function(CalcFunctionKind.Multiply, e),
            Op.Negate => new CalcExpression.Product(e[0], -1),
            Op.Invert => new CalcExpression.Function(CalcFunctionKind.Invert, e),
            Op.Min => new CalcExpression.MinMax(true, e),
            Op.Max => new CalcExpression.MinMax(false, e),
            Op.Clamp => new CalcExpression.Clamp(e[0], e[1], e[2]),
            _ => throw new InvalidOperationException(),
        };
    }

    static CalcResult Scale(CalcResult r, double factor, bool numeric)
    {
        if (numeric) return new CalcResult(r.Number * factor);
        if (r.Tree is not null) return new CalcResult(new CalcExpression.Product(r.Tree, factor));
        return new CalcResult(r.Px * factor, r.Pct * factor, r.HasPct);
    }

    public override void Write(StringBuilder sb)
    {
        switch (Operator)
        {
            case Op.Calc:
                sb.Append("calc(");
                Operands[0].Write(sb);
                sb.Append(')');
                return;
            case Op.Negate:
                sb.Append("(-1 * ");
                Operands[0].Write(sb);
                sb.Append(')');
                return;
            case Op.Invert:
                sb.Append("(1 / ");
                Operands[0].Write(sb);
                sb.Append(')');
                return;
            case Op.Sum:
            case Op.Product:
                sb.Append('(');
                for (int i = 0; i < Operands.Length; i++)
                {
                    if (i > 0) sb.Append(Operator == Op.Sum ? " + " : " * ");
                    Operands[i].Write(sb);
                }
                sb.Append(')');
                return;
            case Op.Function:
                CalcFunctions.WriteOpening(sb, Function);
                for (int i = 0; i < Operands.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    Operands[i].Write(sb);
                }
                sb.Append(')');
                return;
            default:
                sb.Append(Operator == Op.Min ? "min(" : Operator == Op.Max ? "max(" : "clamp(");
                for (int i = 0; i < Operands.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    Operands[i].Write(sb);
                }
                sb.Append(')');
                return;
        }
    }
}

/// <summary>
/// 数学函数的求值（CSS Values 4 §10.3–10.7）。角度以度、时间以毫秒为单位；NaN 与无穷按规范传播
/// （顶层结果的 NaN → 0、无穷 → 有限上限由 <see cref="CalcMath"/> 处理）。
/// </summary>
internal static class CalcFunctions
{
    const double DegToRad = Math.PI / 180;

    /// <summary>写出函数名与左括号（round 的非默认策略作为第一个参数）。</summary>
    public static void WriteOpening(StringBuilder sb, CalcFunctionKind kind)
    {
        sb.Append(kind switch
        {
            CalcFunctionKind.RoundNearest => "round(",
            CalcFunctionKind.RoundUp => "round(up, ",
            CalcFunctionKind.RoundDown => "round(down, ",
            CalcFunctionKind.RoundToZero => "round(to-zero, ",
            CalcFunctionKind.Mod => "mod(",
            CalcFunctionKind.Rem => "rem(",
            CalcFunctionKind.Abs => "abs(",
            CalcFunctionKind.Sign => "sign(",
            CalcFunctionKind.Sin => "sin(",
            CalcFunctionKind.Cos => "cos(",
            CalcFunctionKind.Tan => "tan(",
            CalcFunctionKind.Asin => "asin(",
            CalcFunctionKind.Acos => "acos(",
            CalcFunctionKind.Atan => "atan(",
            CalcFunctionKind.Atan2 => "atan2(",
            CalcFunctionKind.Pow => "pow(",
            CalcFunctionKind.Sqrt => "sqrt(",
            CalcFunctionKind.Hypot => "hypot(",
            CalcFunctionKind.Log => "log(",
            CalcFunctionKind.Exp => "exp(",
            _ => "(",
        });
    }

    /// <summary>
    /// 求值。<paramref name="args"/> 与书写顺序一致；round 省略步长时只有一个参数（步长为 1），log 省略底数时为自然对数。
    /// <paramref name="degrees"/> 表示 sin/cos/tan 的参数是角度（度）。
    /// </summary>
    public static double Evaluate(CalcFunctionKind kind, bool degrees, double[] args)
    {
        double a = args.Length > 0 ? args[0] : double.NaN;
        switch (kind)
        {
            case CalcFunctionKind.Multiply:
            {
                double p = 1;
                foreach (var x in args) p *= x;
                return p;
            }
            case CalcFunctionKind.Invert: return 1 / a;
            case CalcFunctionKind.RoundNearest:
            case CalcFunctionKind.RoundUp:
            case CalcFunctionKind.RoundDown:
            case CalcFunctionKind.RoundToZero:
                return Round(kind, a, args.Length > 1 ? args[1] : 1);
            case CalcFunctionKind.Mod: return Mod(a, args[1]);
            case CalcFunctionKind.Rem: return Rem(a, args[1]);
            case CalcFunctionKind.Abs: return Math.Abs(a);
            case CalcFunctionKind.Sign: return Sign(a);
            case CalcFunctionKind.Sin: return degrees ? SinDegrees(a) : Math.Sin(a);
            case CalcFunctionKind.Cos: return degrees ? CosDegrees(a) : Math.Cos(a);
            case CalcFunctionKind.Tan: return degrees ? TanDegrees(a) : Math.Tan(a);
            case CalcFunctionKind.Asin: return Math.Asin(a) / DegToRad;
            case CalcFunctionKind.Acos: return Math.Acos(a) / DegToRad;
            case CalcFunctionKind.Atan: return Math.Atan(a) / DegToRad;
            case CalcFunctionKind.Atan2: return Math.Atan2(a, args[1]) / DegToRad;
            case CalcFunctionKind.Pow: return Math.Pow(a, args[1]);
            case CalcFunctionKind.Sqrt: return Math.Sqrt(a);
            case CalcFunctionKind.Hypot: return Hypot(args);
            case CalcFunctionKind.Log: return args.Length > 1 ? Math.Log(a) / Math.Log(args[1]) : Math.Log(a);
            case CalcFunctionKind.Exp: return Math.Exp(a);
            default: return double.NaN;
        }
    }

    static bool IsNegative(double v) => v < 0 || (v == 0 && BitConverter.DoubleToInt64Bits(v) < 0);

    static double SignedZero(bool negative) => negative ? -0.0 : 0.0;

    /// <summary>
    /// <c>round(strategy, A, B)</c>（§10.3）：B 为 0 → NaN；A、B 都无穷 → NaN；A 无穷 → A；B 无穷 → 按策略得到 ±0 或 ±∞。
    /// nearest 在距离相等时取较大的倍数（向 +∞）。结果为 0 时保留 A 的符号。
    /// </summary>
    internal static double Round(CalcFunctionKind strategy, double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b)) return double.NaN;
        b = Math.Abs(b);
        if (b == 0) return double.NaN;
        if (double.IsInfinity(a)) return double.IsInfinity(b) ? double.NaN : a;
        bool neg = IsNegative(a);
        if (double.IsInfinity(b))
        {
            return strategy switch
            {
                CalcFunctionKind.RoundUp => a > 0 ? double.PositiveInfinity : SignedZero(neg),
                CalcFunctionKind.RoundDown => a < 0 ? double.NegativeInfinity : SignedZero(neg),
                _ => SignedZero(neg),
            };
        }
        double q = a / b;
        double k;
        switch (strategy)
        {
            case CalcFunctionKind.RoundUp: k = Math.Ceiling(q); break;
            case CalcFunctionKind.RoundDown: k = Math.Floor(q); break;
            case CalcFunctionKind.RoundToZero: k = q < 0 ? Math.Ceiling(q) : Math.Floor(q); break;
            default:
            {
                double lo = Math.Floor(q), hi = Math.Ceiling(q);
                k = q - lo < hi - q ? lo : hi;
                break;
            }
        }
        double r = k * b;
        return r == 0 ? SignedZero(neg) : r;
    }

    /// <summary><c>mod(A, B)</c>：结果与 B 同号。B 为 0 或 A 无穷 → NaN；B 无穷时 A 与 B 异号（含异号的 0）→ NaN，否则为 A。</summary>
    internal static double Mod(double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b) || b == 0 || double.IsInfinity(a)) return double.NaN;
        if (double.IsInfinity(b)) return IsNegative(a) == IsNegative(b) ? a : double.NaN;
        double r = a % b;
        if (r != 0 && (r < 0) != (b < 0)) r += b;
        return r;
    }

    /// <summary><c>rem(A, B)</c>：结果与 A 同号。B 为 0 或 A 无穷 → NaN；B 无穷 → A。</summary>
    internal static double Rem(double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b) || b == 0 || double.IsInfinity(a)) return double.NaN;
        if (double.IsInfinity(b)) return a;
        return a % b;
    }

    /// <summary><c>sign(A)</c>：-1、±0、1 或 NaN（保留 0 的符号）。</summary>
    internal static double Sign(double a)
    {
        if (double.IsNaN(a) || a == 0) return a;
        return a > 0 ? 1 : -1;
    }

    /// <summary><c>hypot()</c>：按最大绝对值缩放以免平方溢出；任一参数无穷 → +∞，否则任一 NaN → NaN。</summary>
    static double Hypot(double[] args)
    {
        double max = 0;
        bool nan = false;
        foreach (var x in args)
        {
            if (double.IsInfinity(x)) return double.PositiveInfinity;
            if (double.IsNaN(x)) nan = true;
            else max = Math.Max(max, Math.Abs(x));
        }
        if (nan) return double.NaN;
        if (max == 0) return 0;
        double sum = 0;
        foreach (var x in args)
        {
            double t = x / max;
            sum += t * t;
        }
        return max * Math.Sqrt(sum);
    }

    // 以度为单位的三角函数：90° 的整数倍精确求值（sin(180deg) 为 0 而不是 1.2e-16），tan 在 ±90° 处为 ±∞（§10.4）

    static double SinDegrees(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return double.NaN;
        double m = d % 360;
        if (m == 0 || m == 180 || m == -180) return d == 0 ? d : 0;
        if (m == 90 || m == -270) return 1;
        if (m == -90 || m == 270) return -1;
        return Math.Sin(d * DegToRad);
    }

    static double CosDegrees(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return double.NaN;
        double m = d % 360;
        if (m == 0) return 1;
        if (m == 180 || m == -180) return -1;
        if (m == 90 || m == -90 || m == 270 || m == -270) return 0;
        return Math.Cos(d * DegToRad);
    }

    static double TanDegrees(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return double.NaN;
        double m = d % 360;
        if (m == 0 || m == 180 || m == -180) return d == 0 ? d : 0;
        if (m == 90 || m == -270) return double.PositiveInfinity;
        if (m == -90 || m == 270) return double.NegativeInfinity;
        return Math.Tan(d * DegToRad);
    }
}

/// <summary>
/// 解析数值类组件值：单个数/百分比/维度记号，或数学函数 <c>calc()/min()/max()/clamp()/round()/mod()/rem()/abs()/sign()</c>、
/// 三角函数 <c>sin()/cos()/tan()/asin()/acos()/atan()/atan2()</c> 与 <c>pow()/sqrt()/hypot()/log()/exp()</c>。
/// 表达式嵌套深度与节点数有上界（防止恶意输入导致栈溢出），类型按 CSS Values 4 §10.8 检查。
/// </summary>
internal static class CalcParser
{
    /// <summary>calc 函数与括号的最大嵌套深度。</summary>
    public const int MaxDepth = 32;

    /// <summary>单个表达式的最大节点数。</summary>
    public const int MaxNodes = 1024;

    /// <summary>是否为数学函数名。</summary>
    public static bool IsMathFunction(string name)
    {
        var n = CssSerializer.ToAsciiLower(name);
        return n is "calc" or "min" or "max" or "clamp" or "-webkit-calc" or "round" or "mod" or "rem" or "abs" or "sign"
            or "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "atan2" or "pow" or "sqrt" or "hypot" or "log" or "exp";
    }

    /// <summary>
    /// 把一个组件值解析为数值节点。<paramref name="allowUnitlessZero"/> 允许把 <c>0</c> 当作长度。
    /// 返回节点的类别由调用方检查；不可解析时返回 null。
    /// </summary>
    public static CalcNode? ParseComponent(CssComponentValue value, PercentMode percent, bool allowUnitlessZero)
    {
        switch (value)
        {
            case CssToken t:
                return ParseToken(t, percent, allowUnitlessZero);
            case CssFunction f when IsMathFunction(f.Name):
            {
                int nodes = 0;
                var node = ParseFunction(f, percent, depth: 0, ref nodes);
                // 数值结果（数、角度、时间）中含百分比（如 sign(50%)）只在它最终乘进长度百分比时有意义；顶层为数值时百分比无从解析
                if (node is not null && node.Category is CalcCategory.Number or CalcCategory.Angle or CalcCategory.Time && node.HasPercent) return null;
                return node;
            }
            default:
                return null;
        }
    }

    static CalcNode? ParseToken(CssToken t, PercentMode percent, bool allowUnitlessZero)
    {
        switch (t.Type)
        {
            case CssTokenType.Number:
                if (allowUnitlessZero && t.Number == 0) return CalcLeaf.Length(CssLength.Px(0));
                return CalcLeaf.Number(t.Number);
            case CssTokenType.Percentage:
                if (percent == PercentMode.None) return null;
                return percent == PercentMode.Number ? CalcLeaf.Number(t.Number / 100) : CalcLeaf.Percent(t.Number);
            case CssTokenType.Dimension:
                if (CssLength.TryParseUnit(t.Unit, out var unit)) return CalcLeaf.Length(new CssLength(t.Number, unit));
                if (CssUnits.TryAngleToDegrees(t.Number, t.Unit, out var deg)) return CalcLeaf.Angle(deg, t.Unit);
                if (CssUnits.TryTimeToMilliseconds(t.Number, t.Unit, out var ms)) return CalcLeaf.Time(ms, t.Unit);
                return null;
            default:
                return null;
        }
    }

    /// <summary>解析 <c>calc-size()</c> 内的 &lt;calc-sum&gt;（基准或计算表达式）。</summary>
    public static CalcNode? ParseCalcSizeSum(IReadOnlyList<CssComponentValue> list, bool allowSize, int depth, ref int nodes)
    {
        if (depth >= MaxDepth) return null;
        return ParseSum(list, PercentMode.Length, depth, ref nodes, allowSize);
    }

    static CalcNode? ParseFunction(CssFunction f, PercentMode percent, int depth, ref int nodes, bool allowSize = false)
    {
        if (depth >= MaxDepth) return null;
        var name = CssSerializer.ToAsciiLower(f.Name);
        var args = SplitCommas(f.Arguments);
        switch (name)
        {
            case "calc":
            case "-webkit-calc":
            {
                if (args.Count != 1) return null;
                var inner = ParseSum(args[0], percent, depth + 1, ref nodes, allowSize);
                return inner is null ? null : new CalcOperation(CalcOperation.Op.Calc, inner.Category, new[] { inner });
            }
            case "min":
            case "max":
            {
                if (args.Count < 1) return null;
                var ops = new CalcNode[args.Count];
                for (int i = 0; i < args.Count; i++)
                {
                    var n = ParseSum(args[i], percent, depth + 1, ref nodes, allowSize);
                    if (n is null) return null;
                    ops[i] = n;
                }
                var cat = Combine(ops);
                return cat is null ? null : new CalcOperation(name == "min" ? CalcOperation.Op.Min : CalcOperation.Op.Max, cat.Value, ops);
            }
            case "clamp":
            {
                if (args.Count != 3) return null;
                var ops = new CalcNode[3];
                for (int i = 0; i < 3; i++)
                {
                    var n = ParseSum(args[i], percent, depth + 1, ref nodes, allowSize);
                    if (n is null) return null;
                    ops[i] = n;
                }
                var cat = Combine(ops);
                return cat is null ? null : new CalcOperation(CalcOperation.Op.Clamp, cat.Value, ops);
            }
            case "round":
                return ParseRound(args, percent, depth, ref nodes, allowSize);
            case "mod":
            case "rem":
            case "atan2":
            {
                // 两个参数类型一致；mod/rem 的结果与参数同类型，atan2 返回角度
                if (args.Count != 2 || !TryParseArgs(args, 0, percent, depth, ref nodes, allowSize, out var ops)) return null;
                var cat = Combine(ops);
                if (cat is null) return null;
                var kind = name == "mod" ? CalcFunctionKind.Mod : name == "rem" ? CalcFunctionKind.Rem : CalcFunctionKind.Atan2;
                return Function(kind, kind == CalcFunctionKind.Atan2 ? CalcCategory.Angle : cat.Value, ops, ref nodes);
            }
            case "hypot":
            {
                // 任意个同类型参数，结果同类型
                if (!TryParseArgs(args, 0, percent, depth, ref nodes, allowSize, out var ops)) return null;
                var cat = Combine(ops);
                return cat is null ? null : Function(CalcFunctionKind.Hypot, cat.Value, ops, ref nodes);
            }
            case "abs":
            case "sign":
            {
                if (args.Count != 1 || !TryParseArgs(args, 0, percent, depth, ref nodes, allowSize, out var ops)) return null;
                return name == "abs"
                    ? Function(CalcFunctionKind.Abs, ops[0].Category, ops, ref nodes)
                    : Function(CalcFunctionKind.Sign, CalcCategory.Number, ops, ref nodes);
            }
            case "sin":
            case "cos":
            case "tan":
            {
                // <number>（弧度）或 <angle> → <number>
                if (args.Count != 1 || !TryParseArgs(args, 0, percent, depth, ref nodes, allowSize, out var ops)) return null;
                if (ops[0].Category is not (CalcCategory.Number or CalcCategory.Angle)) return null;
                var kind = name == "sin" ? CalcFunctionKind.Sin : name == "cos" ? CalcFunctionKind.Cos : CalcFunctionKind.Tan;
                return Function(kind, CalcCategory.Number, ops, ref nodes);
            }
            case "asin":
            case "acos":
            case "atan":
            {
                // <number> → <angle>
                if (args.Count != 1 || !TryParseArgs(args, 0, percent, depth, ref nodes, allowSize, out var ops) || ops[0].Category != CalcCategory.Number) return null;
                var kind = name == "asin" ? CalcFunctionKind.Asin : name == "acos" ? CalcFunctionKind.Acos : CalcFunctionKind.Atan;
                return Function(kind, CalcCategory.Angle, ops, ref nodes);
            }
            case "pow":
            case "sqrt":
            case "exp":
            case "log":
            {
                // 只接受 <number>：pow(A, B)、sqrt(A)、exp(A)、log(A, B?)
                int min = name == "pow" ? 2 : 1, max = name is "pow" or "log" ? 2 : 1;
                if (args.Count < min || args.Count > max || !TryParseArgs(args, 0, percent, depth, ref nodes, allowSize, out var ops)) return null;
                foreach (var o in ops)
                    if (o.Category != CalcCategory.Number) return null;
                var kind = name switch
                {
                    "pow" => CalcFunctionKind.Pow,
                    "sqrt" => CalcFunctionKind.Sqrt,
                    "exp" => CalcFunctionKind.Exp,
                    _ => CalcFunctionKind.Log,
                };
                return Function(kind, CalcCategory.Number, ops, ref nodes);
            }
            default:
                return null;
        }
    }

    static CalcNode? Function(CalcFunctionKind kind, CalcCategory category, CalcNode[] ops, ref int nodes)
    {
        if (++nodes > MaxNodes) return null;
        return new CalcOperation(kind, category, ops);
    }

    /// <summary>把 <paramref name="args"/>[<paramref name="start"/>..] 逐个按 &lt;calc-sum&gt; 解析。</summary>
    static bool TryParseArgs(List<List<CssComponentValue>> args, int start, PercentMode percent, int depth, ref int nodes, bool allowSize, out CalcNode[] ops)
    {
        ops = new CalcNode[args.Count - start];
        for (int i = start; i < args.Count; i++)
        {
            var n = ParseSum(args[i], percent, depth + 1, ref nodes, allowSize);
            if (n is null) return false;
            ops[i - start] = n;
        }
        return ops.Length > 0;
    }

    /// <summary>
    /// <c>round( &lt;rounding-strategy&gt;?, A, B? )</c>，策略为 nearest（默认）/ up / down / to-zero。
    /// A 与 B 类型一致；只有 A 为 &lt;number&gt; 时可省略 B（步长为 1）。
    /// </summary>
    static CalcNode? ParseRound(List<List<CssComponentValue>> args, PercentMode percent, int depth, ref int nodes, bool allowSize)
    {
        var kind = CalcFunctionKind.RoundNearest;
        int start = 0;
        if (SingleIdent(args[0]) is { } strategy)
        {
            switch (strategy)
            {
                case "nearest": kind = CalcFunctionKind.RoundNearest; start = 1; break;
                case "up": kind = CalcFunctionKind.RoundUp; start = 1; break;
                case "down": kind = CalcFunctionKind.RoundDown; start = 1; break;
                case "to-zero": kind = CalcFunctionKind.RoundToZero; start = 1; break;
            }
        }
        int count = args.Count - start;
        if (count is < 1 or > 2 || !TryParseArgs(args, start, percent, depth, ref nodes, allowSize, out var ops)) return null;
        CalcCategory? cat = count == 1 ? (ops[0].Category == CalcCategory.Number ? CalcCategory.Number : null) : Combine(ops);
        return cat is null ? null : Function(kind, cat.Value, ops, ref nodes);
    }

    /// <summary>参数恰为单个标识符（两侧可有空白）时返回其小写形式。</summary>
    internal static string? SingleIdent(List<CssComponentValue> list)
    {
        string? ident = null;
        foreach (var v in list)
        {
            if (v is CssToken { Type: CssTokenType.Whitespace }) continue;
            if (ident is not null || v is not CssToken { Type: CssTokenType.Ident } id) return null;
            ident = CssSerializer.ToAsciiLower(id.Value);
        }
        return ident;
    }

    internal static List<List<CssComponentValue>> SplitCommas(IReadOnlyList<CssComponentValue> args)
    {
        var result = new List<List<CssComponentValue>>();
        var current = new List<CssComponentValue>();
        foreach (var a in args)
        {
            if (a is CssToken { Type: CssTokenType.Comma })
            {
                result.Add(current);
                current = new List<CssComponentValue>();
                continue;
            }
            current.Add(a);
        }
        result.Add(current);
        return result;
    }

    /// <summary>&lt;calc-sum&gt; = &lt;calc-product&gt; [ [ '+' | '-' ] &lt;calc-product&gt; ]*，运算符两侧必须有空白。</summary>
    static CalcNode? ParseSum(IReadOnlyList<CssComponentValue> list, PercentMode percent, int depth, ref int nodes, bool allowSize = false)
    {
        int i = 0;
        SkipWs(list, ref i);
        var first = ParseProduct(list, ref i, percent, depth, ref nodes, allowSize);
        if (first is null) return null;
        List<CalcNode>? terms = null;
        while (true)
        {
            int save = i;
            bool ws = SkipWs(list, ref i);
            if (i >= list.Count) break;
            if (!ws || list[i] is not CssToken op || !(op.IsDelim('+') || op.IsDelim('-'))) { i = save; return null; }
            i++;
            if (!SkipWs(list, ref i)) return null;
            var next = ParseProduct(list, ref i, percent, depth, ref nodes, allowSize);
            if (next is null) return null;
            if (op.IsDelim('-'))
            {
                if (++nodes > MaxNodes) return null;
                next = new CalcOperation(CalcOperation.Op.Negate, next.Category, new[] { next });
            }
            terms ??= new List<CalcNode> { first };
            terms.Add(next);
        }
        if (terms is null) return first;
        var arr = terms.ToArray();
        var cat = Combine(arr);
        if (cat is null || ++nodes > MaxNodes) return null;
        return new CalcOperation(CalcOperation.Op.Sum, cat.Value, arr);
    }

    /// <summary>&lt;calc-product&gt; = &lt;calc-value&gt; [ [ '*' | '/' ] &lt;calc-value&gt; ]*。</summary>
    static CalcNode? ParseProduct(IReadOnlyList<CssComponentValue> list, ref int i, PercentMode percent, int depth, ref int nodes, bool allowSize)
    {
        var first = ParseValue(list, ref i, percent, depth, ref nodes, allowSize);
        if (first is null) return null;
        List<CalcNode>? factors = null;
        while (true)
        {
            int save = i;
            SkipWs(list, ref i);
            if (i >= list.Count || list[i] is not CssToken op || !(op.IsDelim('*') || op.IsDelim('/'))) { i = save; break; }
            i++;
            SkipWs(list, ref i);
            var next = ParseValue(list, ref i, percent, depth, ref nodes, allowSize);
            if (next is null) return null;
            if (op.IsDelim('/'))
            {
                // 除数必须是数（CSS Values 4 的类型规则）
                if (next.Category != CalcCategory.Number || ++nodes > MaxNodes) return null;
                next = new CalcOperation(CalcOperation.Op.Invert, CalcCategory.Number, new[] { next });
            }
            factors ??= new List<CalcNode> { first };
            factors.Add(next);
        }
        if (factors is null) return first;
        CalcCategory category = CalcCategory.Number;
        bool seenDimension = false;
        foreach (var f in factors)
        {
            if (f.Category == CalcCategory.Number) continue;
            if (seenDimension) return null;
            seenDimension = true;
            category = f.Category;
        }
        if (++nodes > MaxNodes) return null;
        return new CalcOperation(CalcOperation.Op.Product, category, factors.ToArray());
    }

    static CalcNode? ParseValue(IReadOnlyList<CssComponentValue> list, ref int i, PercentMode percent, int depth, ref int nodes, bool allowSize)
    {
        if (i >= list.Count || ++nodes > MaxNodes) return null;
        var v = list[i++];
        switch (v)
        {
            case CssToken { Type: CssTokenType.Ident } id:
                switch (CssSerializer.ToAsciiLower(id.Value))
                {
                    case "pi": return CalcLeaf.Number(Math.PI);
                    case "e": return CalcLeaf.Number(Math.E);
                    case "infinity": return CalcLeaf.Number(double.PositiveInfinity);
                    case "-infinity": return CalcLeaf.Number(double.NegativeInfinity);
                    case "nan": return CalcLeaf.Number(double.NaN);
                    case "size" when allowSize: return CalcLeaf.Size;
                    default: return null;
                }
            case CssToken t:
                // calc 内部的数 0 不是长度
                return ParseToken(t, percent, allowUnitlessZero: false);
            case CssSimpleBlock { Open: '(' } block:
            {
                if (depth + 1 >= MaxDepth) return null;
                var inner = ParseSum(block.Values, percent, depth + 1, ref nodes, allowSize);
                return inner;
            }
            case CssFunction f when IsMathFunction(f.Name):
                return ParseFunction(f, percent, depth + 1, ref nodes, allowSize);
            default:
                return null;
        }
    }

    /// <summary>加法/比较类运算的结果类别；类型不兼容返回 null。</summary>
    static CalcCategory? Combine(CalcNode[] ops)
    {
        var cat = ops[0].Category;
        for (int i = 1; i < ops.Length; i++)
        {
            var c = ops[i].Category;
            if (c == cat) continue;
            if (IsLengthLike(c) && IsLengthLike(cat)) { cat = CalcCategory.LengthPercent; continue; }
            return null;
        }
        return cat;
    }

    static bool IsLengthLike(CalcCategory c) => c is CalcCategory.Length or CalcCategory.Percent or CalcCategory.LengthPercent;

    static bool SkipWs(IReadOnlyList<CssComponentValue> list, ref int i)
    {
        bool any = false;
        while (i < list.Count && list[i] is CssToken { Type: CssTokenType.Whitespace })
        {
            i++;
            any = true;
        }
        return any;
    }
}
