using System;
using System.Globalization;

namespace AwAUI.Localization;

/// <summary>
/// CLDR 复数规则的操作数（TR35 “Plural Operand Meanings”）：
/// <c>n</c> 绝对值、<c>i</c> 整数部分、<c>v</c> 可见小数位数（含尾随 0）、<c>w</c> 可见小数位数（不含尾随 0）、
/// <c>f</c> 可见小数部分（含尾随 0）、<c>t</c> 可见小数部分（不含尾随 0）。紧凑指数 <c>e</c> 恒为 0（不支持紧凑数字格式）。
/// </summary>
public readonly struct PluralOperands
{
    PluralOperands(decimal n, long i, int v, int w, long f, long t)
    {
        N = n;
        I = i;
        V = v;
        W = w;
        F = f;
        T = t;
    }

    /// <summary>绝对值 <c>n</c>。</summary>
    public decimal N { get; }

    /// <summary>整数部分 <c>i</c>。</summary>
    public long I { get; }

    /// <summary>可见小数位数（含尾随 0）<c>v</c>。<c>1.50m</c> 为 2，<c>1.5</c>（double）为 1。</summary>
    public int V { get; }

    /// <summary>可见小数位数（不含尾随 0）<c>w</c>。</summary>
    public int W { get; }

    /// <summary>可见小数部分（含尾随 0）<c>f</c>：<c>1.50m</c> 为 50。</summary>
    public long F { get; }

    /// <summary>可见小数部分（不含尾随 0）<c>t</c>：<c>1.50m</c> 为 5。</summary>
    public long T { get; }

    /// <summary>是否为整数（<c>v = 0</c>）。</summary>
    public bool IsInteger => V == 0;

    /// <summary>
    /// 由十进制数构造操作数。<see cref="decimal"/> 会保留尾随 0 的位数（<c>1.0m</c> 的 <c>v</c> 为 1），
    /// 因此需要「1.0 件」这类区分时请传 decimal。
    /// </summary>
    public static PluralOperands FromDecimal(decimal value)
    {
        decimal n = Math.Abs(value);
        decimal ip = decimal.Truncate(n);
        long i = ip > long.MaxValue ? long.MaxValue : (long)ip;
        int v = n.Scale;
        long f = 0;
        if (v > 0)
        {
            // 小数部分按可见位数放大成整数；超过 18 位的部分截断（复数规则只关心低位）
            int digits = Math.Min(v, 18);
            decimal frac = (n - ip) * Pow10(digits);
            f = (long)decimal.Truncate(frac);
        }
        long t = f;
        int w = v > 18 ? 18 : v;
        while (w > 0 && t % 10 == 0)
        {
            t /= 10;
            w--;
        }
        if (t == 0) w = 0;
        return new PluralOperands(n, i, v, w, f, t);
    }

    /// <summary>由 <see cref="double"/> 构造（经最短往返表示取可见小数位：1.5 → v = 1；非有限值落入 <c>other</c>）。</summary>
    public static PluralOperands FromDouble(double value)
    {
        if (TryDoubleToDecimal(value, out var d)) return FromDecimal(d);
        return new PluralOperands(decimal.MaxValue, long.MaxValue, 0, 0, 0, 0);
    }

    /// <summary>
    /// 尝试把任意装箱数值（整数类型、浮点、decimal、数字字符串或实现 <see cref="IConvertible"/> 的值）转换为操作数。
    /// </summary>
    public static bool TryFrom(object? value, out PluralOperands operands)
    {
        if (TryToDecimal(value, out var d))
        {
            operands = FromDecimal(d);
            return true;
        }
        if (value is double or float)
        {
            // NaN / 无穷：落入 other
            operands = FromDouble(double.NaN);
            return true;
        }
        operands = default;
        return false;
    }

    /// <summary>把装箱数值转换为 <see cref="decimal"/>（浮点数经最短往返表示，保留可见小数位）。</summary>
    internal static bool TryToDecimal(object? value, out decimal result)
    {
        switch (value)
        {
            case int x: result = x; return true;
            case long x: result = x; return true;
            case short x: result = x; return true;
            case sbyte x: result = x; return true;
            case byte x: result = x; return true;
            case ushort x: result = x; return true;
            case uint x: result = x; return true;
            case ulong x: result = x; return true;
            case decimal x: result = x; return true;
            case double x: return TryDoubleToDecimal(x, out result);
            case float x: return TryDoubleToDecimal(x, out result);
            case string s:
                return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
            case IConvertible c:
                try
                {
                    result = c.ToDecimal(CultureInfo.InvariantCulture);
                    return true;
                }
                catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
                {
                    result = 0;
                    return false;
                }
            default:
                result = 0;
                return false;
        }
    }

    static bool TryDoubleToDecimal(double value, out decimal result)
    {
        result = 0;
        if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) >= 7.9e28) return false;
        var s = value.ToString("R", CultureInfo.InvariantCulture);
        if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out result)) return true;
        result = (decimal)value;
        return true;
    }

    static decimal Pow10(int digits)
    {
        decimal r = 1m;
        for (int k = 0; k < digits; k++) r *= 10m;
        return r;
    }

    /// <inheritdoc />
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"n={N} i={I} v={V} w={W} f={F} t={T}");
}
