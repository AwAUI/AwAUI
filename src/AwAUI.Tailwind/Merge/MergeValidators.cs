using System;
using AwAUI.Tailwind.Internal;

namespace AwAUI.Tailwind.Merge;

/// <summary>
/// tailwind-merge v3 的值校验器（validators.ts）。输入已经按空白切成类名；用有界字符扫描，
/// 让只用 Cn / Cva 的 NativeAOT 应用不必为固定语法引入正则引擎。
/// </summary>
internal static class MergeValidators
{
    public static readonly Func<string, bool> IsFraction = v =>
    {
        int slash = v.IndexOf('/');
        return slash > 0 && IsDecimal(v.AsSpan(0, slash)) && IsDecimal(v.AsSpan(slash + 1));
    };
    public static readonly Func<string, bool> IsNumber = v => v.Length > 0 && !double.IsNaN(Js.Number(v));
    public static readonly Func<string, bool> IsInteger = v =>
    {
        if (v.Length == 0) return false;
        double n = Js.Number(v);
        return !double.IsNaN(n) && !double.IsInfinity(n) && n == Math.Floor(n);
    };
    public static readonly Func<string, bool> IsPercent = v => v.Length > 0 && v[v.Length - 1] == '%' && IsNumber(v.Substring(0, v.Length - 1));
    public static readonly Func<string, bool> IsTshirtSize = v => v.Length >= 2
        && v.AsSpan(v.Length - 2) is "xs" or "sm" or "md" or "lg" or "xl"
        && (v.Length == 2 || IsDecimal(v.AsSpan(0, v.Length - 2)));
    public static readonly Func<string, bool> IsAny = _ => true;
    public static readonly Func<string, bool> IsAnyNonArbitrary = v => !Wrapped(v, '[', ']') && !Wrapped(v, '(', ')');

    public static readonly Func<string, bool> IsNamedContainerQuery = v =>
        v.StartsWith("@container", StringComparison.Ordinal) &&
        ((v.CharAt(10) == '/' && v.Length > 11) ||
         (v.CharAt(11) == 's' && v.Length > 16 && string.CompareOrdinal(v, 10, "-size/", 0, 6) == 0) ||
         (v.CharAt(11) == 'n' && v.Length > 18 && string.CompareOrdinal(v, 10, "-normal/", 0, 8) == 0));

    public static readonly Func<string, bool> IsArbitraryValue = v => Wrapped(v, '[', ']');
    public static readonly Func<string, bool> IsArbitraryVariable = v => Wrapped(v, '(', ')');
    public static readonly Func<string, bool> IsArbitrarySize = v => Arbitrary(v, Kind.Size);
    public static readonly Func<string, bool> IsArbitraryLength = v => Arbitrary(v, Kind.Length);
    public static readonly Func<string, bool> IsArbitraryNumber = v => Arbitrary(v, Kind.Number);
    public static readonly Func<string, bool> IsArbitraryWeight = v => Arbitrary(v, Kind.Weight);
    public static readonly Func<string, bool> IsArbitraryFamilyName = v => Arbitrary(v, Kind.FamilyName);
    public static readonly Func<string, bool> IsArbitraryPosition = v => Arbitrary(v, Kind.Position);
    public static readonly Func<string, bool> IsArbitraryImage = v => Arbitrary(v, Kind.Image);
    public static readonly Func<string, bool> IsArbitraryShadow = v => Arbitrary(v, Kind.Shadow);
    public static readonly Func<string, bool> IsArbitraryVariableLength = v => Arbitrary(v, Kind.Length, variable: true);
    public static readonly Func<string, bool> IsArbitraryVariableFamilyName = v => Arbitrary(v, Kind.FamilyName, variable: true);
    public static readonly Func<string, bool> IsArbitraryVariablePosition = v => Arbitrary(v, Kind.Position, variable: true);
    public static readonly Func<string, bool> IsArbitraryVariableSize = v => Arbitrary(v, Kind.Size, variable: true);
    public static readonly Func<string, bool> IsArbitraryVariableImage = v => Arbitrary(v, Kind.Image, variable: true);
    public static readonly Func<string, bool> IsArbitraryVariableShadow = v => Arbitrary(v, Kind.Shadow, variable: true);
    public static readonly Func<string, bool> IsArbitraryVariableWeight = v => Arbitrary(v, Kind.Weight, variable: true);

    // 分数和尺码的数字只接受 ASCII 数字，小数点前后都必须有数字（不同于 JS Number）。
    static bool IsDecimal(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty || !Js.IsAsciiDigit(s[0]) || !Js.IsAsciiDigit(s[s.Length - 1])) return false;
        bool dot = false;
        foreach (char c in s)
        {
            if (Js.IsAsciiDigit(c)) continue;
            if (dot || c != '.') return false;
            dot = true;
        }
        return true;
    }

    static bool Wrapped(string v, char open, char close) => v.Length > 2 && v[0] == open && v[v.Length - 1] == close;

    // 与 .NET RegexOptions.ECMAScript 的 \w / \b 一致（包括带点大写 I）。
    static bool IsWord(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '\u0130';

    enum Kind { Size, Length, Number, Weight, FamilyName, Position, Image, Shadow }

    static bool Arbitrary(string text, Kind kind, bool variable = false)
    {
        if (variable ? !Wrapped(text, '(', ')') : !Wrapped(text, '[', ']')) return false;
        var value = text.AsSpan(1, text.Length - 2);
        // 只有 \w[\w-]*: 后面还有内容才算标签；有标签时只按标签分类，不能回退到值推断。
        if (IsWord(value[0]))
        {
            int i = 1;
            // 原匹配的 IgnoreCase 只对后续 [\w-] 字符类额外折叠 Kelvin 符号，不改变开头的 \w 或函数边界。
            while (i < value.Length && (IsWord(value[i]) || value[i] is '-' or '\u212A')) i++;
            if (i < value.Length - 1 && value[i] == ':')
            {
                var label = value.Slice(0, i);
                return kind switch
                {
                    Kind.Size => label is "length" or "size" or "bg-size",
                    Kind.Length => label is "length",
                    Kind.Number => label is "number",
                    Kind.Weight => label is "number" or "weight",
                    Kind.FamilyName => label is "family-name",
                    Kind.Position => label is "position" or "percentage",
                    Kind.Image => label is "image" or "url",
                    Kind.Shadow => label is "shadow",
                    _ => false,
                };
            }
        }
        if (variable) return kind is Kind.Shadow or Kind.Weight;
        return kind switch
        {
            Kind.Length => IsLengthOnly(value),
            Kind.Number => IsNumber(value.ToString()),
            Kind.Weight => true,
            Kind.Image => FunctionName(value) is "url" or "image" or "image-set" or "cross-fade" or "element"
                or "linear-gradient" or "radial-gradient" or "conic-gradient"
                or "repeating-linear-gradient" or "repeating-radial-gradient" or "repeating-conic-gradient",
            Kind.Shadow => IsShadow(value),
            _ => false,
        };
    }

    static ReadOnlySpan<char> FunctionName(ReadOnlySpan<char> value)
    {
        int open = value.IndexOf('(');
        return open > 0 && open < value.Length - 2 && value[value.Length - 1] == ')' ? value.Slice(0, open) : default;
    }

    // 长度单位只需在值内出现，不要求位于末尾（如 1px_2px），但整段颜色函数中的百分比不算长度。
    static bool IsLengthOnly(ReadOnlySpan<char> value)
    {
        if (value is "0") return true;
        if (FunctionName(value) is "rgb" or "rgba" or "hsl" or "hsla" or "hwb" or "lab" or "lch" or "oklab" or "oklch"
            or "color-mix" or "color" or "light-dark") return false;

        int close = value.LastIndexOf(')');
        for (int i = 0; i < value.Length; i++)
        {
            if (Js.IsAsciiDigit(value[i]))
            {
                while (i + 1 < value.Length && Js.IsAsciiDigit(value[i + 1])) i++;
                if (HasLengthUnit(value.Slice(i + 1))) return true;
            }
            else if (i < close && (i == 0 || !IsWord(value[i - 1])))
            {
                var fn = value.Slice(i, close - i);
                if (fn.Length > 4 && fn.Slice(0, 4) is "min(" or "max("
                    || fn.Length > 5 && fn.Slice(0, 5) is "calc("
                    || fn.Length > 6 && fn.Slice(0, 6) is "clamp(") return true;
            }
        }
        return false;
    }

    static bool HasLengthUnit(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        if (s[0] == '%') return true;
        if (s.Length >= 2 && s.Slice(0, 2) is "px" or "em" or "pt" or "pc" or "in" or "cm" or "mm" or "ch" or "ex" or "lh")
            return true;
        if (s.Length >= 3 && s.Slice(0, 3) is "rem" or "rlh" or "cap") return true;
        if (s[0] == 'v') s = s.Slice(1);
        else if (s.Length >= 2 && s.Slice(0, 2) is "sv" or "dv" or "lv" or "cq") s = s.Slice(2);
        else return false;
        return (!s.IsEmpty && s[0] is 'w' or 'h' or 'i' or 'b')
            || (s.Length >= 3 && s.Slice(0, 3) is "min" or "max");
    }

    // 阴影只匹配开头的两个偏移；其后可以有模糊半径、颜色等。无单位时只允许单个 0。
    static bool IsShadow(ReadOnlySpan<char> value)
    {
        if (value.StartsWith("inset_".AsSpan())) value = value.Slice(6);
        int separator = value.IndexOf('_');
        return separator > 0 && IsOffset(value.Slice(0, separator), prefix: false)
            && IsOffset(value.Slice(separator + 1), prefix: true);
    }

    static bool IsOffset(ReadOnlySpan<char> s, bool prefix)
    {
        if (!s.IsEmpty && s[0] == '-') s = s.Slice(1);
        if (!s.IsEmpty && s[0] == '0' && (prefix || s.Length == 1)) return true;
        int i = 0;
        while (i < s.Length && Js.IsAsciiDigit(s[i])) i++;
        if (i < s.Length && s[i] == '.')
        {
            i++;
            if (i == s.Length || !Js.IsAsciiDigit(s[i])) return false;
            while (i < s.Length && Js.IsAsciiDigit(s[i])) i++;
        }
        if (i == 0 || i == s.Length || !Js.IsAsciiLower(s[i])) return false;
        if (prefix) return true;
        while (i < s.Length && Js.IsAsciiLower(s[i])) i++;
        return i == s.Length;
    }
}
