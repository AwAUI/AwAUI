using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Tailwind.Internal;
using AwAUI.Tailwind.Theming;

namespace AwAUI.Tailwind;

/// <summary>解析后的 sRGB 颜色（各分量 0..1，含 alpha）。</summary>
internal struct RgbaColor
{
    public double R;
    public double G;
    public double B;
    public double A;

    public RgbaColor(double r, double g, double b, double a)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public byte ByteR => ToByte(R);
    public byte ByteG => ToByte(G);
    public byte ByteB => ToByte(B);
    public byte ByteA => ToByte(A);

    static byte ToByte(double v)
    {
        if (v < 0) v = 0;
        if (v > 1) v = 1;
        return (byte)Math.Round(v * 255.0, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// 把 CSS 颜色值（<c>oklch()</c> / <c>rgb()</c> / <c>hsl()</c> / 十六进制 / 常用颜色关键字）
/// 解析为 sRGB；<c>var(--x)</c> 会到已加载的主题中查值并递归解析。仅供 IDE 内省显示，不参与样式计算。
/// </summary>
internal static class ColorResolver
{
    const int MaxDepth = 16;

    /// <summary>尝试解析颜色；无法解析（如 <c>currentcolor</c>、渐变）时返回 false。</summary>
    public static bool TryResolve(Theme theme, string? value, out RgbaColor color)
    {
        color = default;
        if (value == null) return false;
        return TryResolve(theme, value.Trim(), 0, out color);
    }

    static bool TryResolve(Theme theme, string value, int depth, out RgbaColor color)
    {
        color = default;
        if (depth > MaxDepth || value.Length == 0) return false;

        // 去掉尾部的 !important / 其它 token（只取第一个颜色 token）。
        int important = value.IndexOf("!important", StringComparison.Ordinal);
        if (important >= 0) value = value.Substring(0, important).Trim();

        if (value.Length == 0) return false;
        char first = value[0];

        if (first == '#') return TryHex(value, out color);

        int open = value.IndexOf('(');
        if (open > 0)
        {
            string fn = value.Substring(0, open).Trim().ToLowerInvariant();
            string args;
            if (!TryArgs(value, open, out args)) return false;
            switch (fn)
            {
                case "var": return TryVar(theme, args, depth, out color);
                case "rgb":
                case "rgba": return TryRgb(args, out color);
                case "hsl":
                case "hsla": return TryHsl(args, out color);
                case "oklch": return TryOklch(args, out color);
                case "oklab": return TryOklab(args, out color);
                case "color": return TryColorFn(args, out color);
                case "color-mix": return TryColorMix(theme, args, depth, out color);
                default: return false;
            }
        }

        return TryNamed(value, out color);
    }

    // ---------------- 语法辅助 ----------------

    static bool TryArgs(string text, int open, out string args)
    {
        args = "";
        int depth = 0;
        int close = -1;
        for (int i = open; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    close = i;
                    break;
                }
            }
        }
        if (close < 0) return false;
        args = text.Substring(open + 1, close - open - 1).Trim();
        return true;
    }

    static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(' || c == '[') depth++;
            else if (c == ')' || c == ']') depth--;
            else if (c == separator && depth == 0)
            {
                parts.Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }
        parts.Add(text.Substring(start));
        return parts;
    }

    static List<string> SplitWhitespace(string text)
    {
        var parts = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            if (i > start) parts.Add(text.Substring(start, i - start));
        }
        return parts;
    }

    static bool TryNumber(string s, out double value, out bool percentage)
    {
        value = 0;
        percentage = false;
        s = s.Trim();
        if (s.Length == 0) return false;
        if (s[s.Length - 1] == '%')
        {
            percentage = true;
            s = s.Substring(0, s.Length - 1);
        }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    static double AnglesToDegrees(string s)
    {
        s = s.Trim().ToLowerInvariant();
        if (s.EndsWith("deg", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 3);
        else if (s.EndsWith("turn", StringComparison.Ordinal))
        {
            if (TryNumber(s.Substring(0, s.Length - 4), out var t, out _)) return t * 360.0;
        }
        else if (s.EndsWith("rad", StringComparison.Ordinal))
        {
            if (TryNumber(s.Substring(0, s.Length - 3), out var r, out _)) return r * (180.0 / Math.PI);
        }
        TryNumber(s, out var deg, out _);
        return deg;
    }

    // ---------------- 具体格式 ----------------

    static bool TryHex(string value, out RgbaColor color)
    {
        color = default;
        string hex = value.Substring(1);
        int end = 0;
        while (end < hex.Length && IsHex(hex[end])) end++;
        hex = hex.Substring(0, end);
        if (hex.Length == 3 || hex.Length == 4)
        {
            int r = Hex(hex[0]) * 17, g = Hex(hex[1]) * 17, b = Hex(hex[2]) * 17;
            int a = hex.Length == 4 ? Hex(hex[3]) * 17 : 255;
            color = new RgbaColor(r / 255.0, g / 255.0, b / 255.0, a / 255.0);
            return true;
        }
        if (hex.Length == 6 || hex.Length == 8)
        {
            int r = Hex(hex[0]) * 16 + Hex(hex[1]);
            int g = Hex(hex[2]) * 16 + Hex(hex[3]);
            int b = Hex(hex[4]) * 16 + Hex(hex[5]);
            int a = hex.Length == 8 ? Hex(hex[6]) * 16 + Hex(hex[7]) : 255;
            color = new RgbaColor(r / 255.0, g / 255.0, b / 255.0, a / 255.0);
            return true;
        }
        return false;
    }

    static bool IsHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    static int Hex(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        return c - 'A' + 10;
    }

    static bool TryRgb(string args, out RgbaColor color)
    {
        color = default;
        string main = args;
        double alpha = 1;
        var slash = SplitTopLevel(args, '/');
        if (slash.Count == 2)
        {
            main = slash[0];
            if (!TryNumber(slash[1], out alpha, out var alphaPct)) return false;
            if (alphaPct) alpha /= 100.0;
        }
        var parts = main.IndexOf(',') >= 0 ? SplitTopLevel(main, ',') : SplitWhitespace(main);
        if (parts.Count < 3) return false;
        if (!TryChannel(parts[0], out var r) || !TryChannel(parts[1], out var g) || !TryChannel(parts[2], out var b)) return false;
        color = new RgbaColor(r / 255.0, g / 255.0, b / 255.0, Clamp01(alpha));
        return true;
    }

    static bool TryChannel(string s, out double value)
    {
        value = 0;
        if (!TryNumber(s, out var v, out var pct)) return false;
        value = pct ? v * 255.0 / 100.0 : v;
        return true;
    }

    static bool TryHsl(string args, out RgbaColor color)
    {
        color = default;
        string main = args;
        double alpha = 1;
        var slash = SplitTopLevel(args, '/');
        if (slash.Count == 2)
        {
            main = slash[0];
            if (!TryNumber(slash[1], out alpha, out var ap)) return false;
            if (ap) alpha /= 100.0;
        }
        var parts = main.IndexOf(',') >= 0 ? SplitTopLevel(main, ',') : SplitWhitespace(main);
        if (parts.Count < 3) return false;
        double h = AnglesToDegrees(parts[0]);
        if (!TryNumber(parts[1], out var sat, out var satPct)) return false;
        if (!TryNumber(parts[2], out var light, out var lightPct)) return false;
        if (satPct) sat /= 100.0;
        if (lightPct) light /= 100.0;
        color = HslToRgba(h, Clamp01(sat), Clamp01(light), Clamp01(alpha));
        return true;
    }

    static bool TryOklch(string args, out RgbaColor color)
    {
        color = default;
        string main = args;
        double alpha = 1;
        var slash = SplitTopLevel(args, '/');
        if (slash.Count == 2)
        {
            main = slash[0];
            if (!TryNumber(slash[1], out alpha, out var ap)) return false;
            if (ap) alpha /= 100.0;
        }
        var parts = SplitWhitespace(main);
        if (parts.Count < 3) return false;
        if (!TryNumber(parts[0], out var l, out var lPct)) return false;
        if (lPct) l /= 100.0;
        if (!TryNumber(parts[1], out var c, out _)) return false;
        double h = AnglesToDegrees(parts[2]);
        color = OklabToRgba(l, c * Math.Cos(h * Math.PI / 180.0), c * Math.Sin(h * Math.PI / 180.0), Clamp01(alpha));
        return true;
    }

    static bool TryOklab(string args, out RgbaColor color)
    {
        color = default;
        string main = args;
        double alpha = 1;
        var slash = SplitTopLevel(args, '/');
        if (slash.Count == 2)
        {
            main = slash[0];
            if (!TryNumber(slash[1], out alpha, out var ap)) return false;
            if (ap) alpha /= 100.0;
        }
        var parts = SplitWhitespace(main);
        if (parts.Count < 3) return false;
        if (!TryNumber(parts[0], out var l, out var lPct)) return false;
        if (lPct) l /= 100.0;
        if (!TryNumber(parts[1], out var a, out _)) return false;
        if (!TryNumber(parts[2], out var b, out _)) return false;
        color = OklabToRgba(l, a, b, Clamp01(alpha));
        return true;
    }

    static bool TryColorFn(string args, out RgbaColor color)
    {
        color = default;
        var parts = SplitWhitespace(args);
        if (parts.Count < 4) return false;
        if (!parts[0].Equals("srgb", StringComparison.OrdinalIgnoreCase)) return false;
        if (!TryNumber(parts[1], out var r, out var rp)) return false;
        if (!TryNumber(parts[2], out var g, out var gp)) return false;
        if (!TryNumber(parts[3], out var b, out var bp)) return false;
        if (rp) r /= 100.0;
        if (gp) g /= 100.0;
        if (bp) b /= 100.0;
        color = new RgbaColor(Clamp01(r), Clamp01(g), Clamp01(b), 1);
        return true;
    }

    static bool TryVar(Theme theme, string args, int depth, out RgbaColor color)
    {
        color = default;
        var parts = SplitTopLevel(args, ',');
        string name = parts[0].Trim();
        string? fallback = parts.Count > 1 ? parts[1].Trim() : null;
        if (name.StartsWith("--", StringComparison.Ordinal))
        {
            string? raw = theme.Get(name);
            if (raw == null) raw = theme.Get(Js.Unescape(name));
            if (raw != null && TryResolve(theme, raw, depth + 1, out color)) return true;
        }
        if (fallback != null && fallback.Length > 0) return TryResolve(theme, fallback, depth + 1, out color);
        return false;
    }

    static bool TryColorMix(Theme theme, string args, int depth, out RgbaColor color)
    {
        color = default;
        var parts = SplitTopLevel(args, ',');
        if (parts.Count < 3) return false;

        // 收集各颜色分量及其显式百分比权重（-1 表示未指定），实现 CSS Color 5 加权线性混合。
        var entries = new List<(RgbaColor Color, double Weight)>();
        double specifiedSum = 0;
        int unspecifiedCount = 0;
        for (int i = 1; i < parts.Count; i++)
        {
            string part = parts[i].Trim();
            if (part.Length == 0) continue;
            if (!TryLeadingColorToken(theme, part, depth, out var token, out var tokenColor)) continue;
            double weight = -1;
            int tokenEnd = part.IndexOf(token, StringComparison.Ordinal) + token.Length;
            if (tokenEnd < part.Length)
            {
                string rest = part.Substring(tokenEnd).Trim();
                if (TryNumber(rest, out var share, out var sharePct))
                    weight = sharePct ? share / 100.0 : share;
            }
            if (weight < 0) unspecifiedCount++;
            else specifiedSum += weight;
            entries.Add((tokenColor, weight));
        }
        if (entries.Count == 0) return false;

        // 未指定权重的颜色平分剩余份额（CSS Color 5：缺省权重 = (1 − 已指定之和) / 缺省数量）。
        double remaining = Math.Max(0, 1.0 - specifiedSum);
        double defaultWeight = unspecifiedCount > 0 ? remaining / unspecifiedCount : 0;

        double totalWeight = 0;
        for (int i = 0; i < entries.Count; i++)
            totalWeight += entries[i].Weight < 0 ? defaultWeight : entries[i].Weight;
        if (totalWeight <= 0) return false;

        double r = 0, g = 0, b = 0, a = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            double w = entries[i].Weight < 0 ? defaultWeight : entries[i].Weight;
            double norm = w / totalWeight;
            var c = entries[i].Color;
            r += c.R * norm;
            g += c.G * norm;
            b += c.B * norm;
            a += c.A * norm;
        }
        color = new RgbaColor(Clamp01(r), Clamp01(g), Clamp01(b), Clamp01(a));
        return true;
    }

    /// <summary>从一个片段里取出最前面的颜色 token 并解析。</summary>
    static bool TryLeadingColorToken(Theme theme, string part, int depth, out string token, out RgbaColor color)
    {
        token = "";
        color = default;
        part = part.Trim();
        if (part.Length == 0) return false;
        int end;
        if (part[0] == '#')
        {
            end = 1;
            while (end < part.Length && IsHex(part[end])) end++;
        }
        else
        {
            int open = part.IndexOf('(');
            if (open > 0)
            {
                int d = 0;
                end = -1;
                for (int i = open; i < part.Length; i++)
                {
                    if (part[i] == '(') d++;
                    else if (part[i] == ')')
                    {
                        d--;
                        if (d == 0)
                        {
                            end = i + 1;
                            break;
                        }
                    }
                }
                if (end < 0) return false;
            }
            else
            {
                end = 0;
                while (end < part.Length && !char.IsWhiteSpace(part[end])) end++;
            }
        }
        token = part.Substring(0, end);
        return TryResolve(theme, token, depth + 1, out color);
    }

    static bool TryNamed(string value, out RgbaColor color)
    {
        color = default;
        string name = value.Trim().ToLowerInvariant();
        if (name == "transparent")
        {
            color = new RgbaColor(0, 0, 0, 0);
            return true;
        }
        foreach (var entry in s_named)
        {
            if (entry.Key == name)
            {
                color = new RgbaColor(entry.Value.Item1, entry.Value.Item2, entry.Value.Item3, 1);
                return true;
            }
        }
        return false;
    }

    // ---------------- 色彩空间转换 ----------------

    static RgbaColor HslToRgba(double h, double s, double l, double a)
    {
        h = h % 360.0;
        if (h < 0) h += 360.0;
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = l - c / 2;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return new RgbaColor(Clamp01(r + m), Clamp01(g + m), Clamp01(b + m), Clamp01(a));
    }

    static RgbaColor OklabToRgba(double l, double a, double b, double alpha)
    {
        double l_ = l + 0.3963377774 * a + 0.2158037573 * b;
        double m_ = l - 0.1055613458 * a - 0.0638541728 * b;
        double s_ = l - 0.0894841775 * a - 1.2914855480 * b;
        double l3 = l_ * l_ * l_;
        double m3 = m_ * m_ * m_;
        double s3 = s_ * s_ * s_;
        double r = 4.0767416621 * l3 - 3.3077115913 * m3 + 0.2309699292 * s3;
        double g = -1.2684380046 * l3 + 2.6097574011 * m3 - 0.3413193965 * s3;
        double bl = -0.0041960863 * l3 - 0.7034186147 * m3 + 1.7076147010 * s3;
        return new RgbaColor(LinearToSrgb(r), LinearToSrgb(g), LinearToSrgb(bl), Clamp01(alpha));
    }

    static double LinearToSrgb(double v)
    {
        if (v <= 0.0031308) v = 12.92 * v;
        else v = 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;
        return Clamp01(v);
    }

    static double Clamp01(double v)
    {
        if (v < 0) return 0;
        if (v > 1) return 1;
        return v;
    }

    static readonly KeyValuePair<string, (double, double, double)>[] s_named =
    {
        new KeyValuePair<string, (double, double, double)>("black", (0, 0, 0)),
        new KeyValuePair<string, (double, double, double)>("white", (1, 1, 1)),
        new KeyValuePair<string, (double, double, double)>("red", (1, 0, 0)),
        new KeyValuePair<string, (double, double, double)>("green", (0, 128.0 / 255, 0)),
        new KeyValuePair<string, (double, double, double)>("lime", (0, 1, 0)),
        new KeyValuePair<string, (double, double, double)>("blue", (0, 0, 1)),
        new KeyValuePair<string, (double, double, double)>("yellow", (1, 1, 0)),
        new KeyValuePair<string, (double, double, double)>("cyan", (0, 1, 1)),
        new KeyValuePair<string, (double, double, double)>("aqua", (0, 1, 1)),
        new KeyValuePair<string, (double, double, double)>("magenta", (1, 0, 1)),
        new KeyValuePair<string, (double, double, double)>("fuchsia", (1, 0, 1)),
        new KeyValuePair<string, (double, double, double)>("orange", (1, 165.0 / 255, 0)),
        new KeyValuePair<string, (double, double, double)>("purple", (128.0 / 255, 0, 128.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("gray", (128.0 / 255, 128.0 / 255, 128.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("grey", (128.0 / 255, 128.0 / 255, 128.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("silver", (192.0 / 255, 192.0 / 255, 192.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("maroon", (128.0 / 255, 0, 0)),
        new KeyValuePair<string, (double, double, double)>("olive", (128.0 / 255, 128.0 / 255, 0)),
        new KeyValuePair<string, (double, double, double)>("teal", (0, 128.0 / 255, 128.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("navy", (0, 0, 128.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("indigo", (75.0 / 255, 0, 130.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("violet", (238.0 / 255, 130.0 / 255, 238.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("pink", (1, 192.0 / 255, 203.0 / 255)),
        new KeyValuePair<string, (double, double, double)>("brown", (165.0 / 255, 42.0 / 255, 42.0 / 255)),
    };
}
