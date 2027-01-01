using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AwAUI.Svg.Values;

/// <summary>
/// CSS Color 3 颜色语法（另接受 CSS Color 4 的 #rgba / #rrggbbaa 与空格分隔的 rgb()/hsl()）：
/// #hex、rgb()/rgba()、hsl()/hsla()、148 个命名色（含 rebeccapurple）、transparent。
/// currentColor 由调用方单独处理。SVG 1.1 允许在颜色后跟 icc-color(...)，这里忽略它。
/// </summary>
internal static class SvgColor
{
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        if (text == null) return false;
        var s = text.AsSpan().Trim();
        int icc = IndexOfIgnoreCase(s, "icc-color(");
        if (icc > 0) s = s.Slice(0, icc).TrimEnd();
        if (s.Length == 0) return false;

        if (s[0] == '#') return TryParseHex(s.Slice(1), out color);

        int paren = s.IndexOf('(');
        if (paren > 0)
        {
            if (s[s.Length - 1] != ')') return false;
            var name = s.Slice(0, paren).Trim();
            var args = s.Slice(paren + 1, s.Length - paren - 2);
            if (EqualsIgnoreCase(name, "rgb") || EqualsIgnoreCase(name, "rgba")) return TryParseRgb(args, out color);
            if (EqualsIgnoreCase(name, "hsl") || EqualsIgnoreCase(name, "hsla")) return TryParseHsl(args, out color);
            return false;
        }

        if (s.Length > 20) return false;
        var lower = s.ToString().ToLowerInvariant();
        if (lower == "transparent") { color = Color.Transparent; return true; }
        if (NamedColors.TryGetValue(lower, out int rgb))
        {
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        return false;
    }

    static bool TryParseHex(ReadOnlySpan<char> s, out Color color)
    {
        color = default;
        if (s.Length is not (3 or 4 or 6 or 8)) return false;
        uint v = 0;
        foreach (char c in s)
        {
            int d = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
            if (d < 0) return false;
            v = (v << 4) | (uint)d;
        }
        switch (s.Length)
        {
            case 3:
                color = Color.FromRgb((byte)((v >> 8 & 0xF) * 17), (byte)((v >> 4 & 0xF) * 17), (byte)((v & 0xF) * 17));
                break;
            case 4:
                color = Color.FromRgba((byte)((v >> 12 & 0xF) * 17), (byte)((v >> 8 & 0xF) * 17), (byte)((v >> 4 & 0xF) * 17), (byte)((v & 0xF) * 17));
                break;
            case 6:
                color = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
                break;
            default:
                color = Color.FromRgba((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                break;
        }
        return true;
    }

    /// <summary>拆分函数参数：逗号语法或空格语法（可带 / alpha）。最多 4 个分量。</summary>
    static bool SplitArgs(ReadOnlySpan<char> args, Span<(float Value, bool Percent)> parts, out int count)
    {
        count = 0;
        int pos = 0;
        SvgNumber.SkipWsp(args, ref pos);
        bool? commas = null;
        bool slashSeen = false;
        while (pos < args.Length)
        {
            if (count == 4) return false;
            if (!SvgNumber.TryScan(args, ref pos, out float v) || !SvgNumber.IsFinite(v)) return false;
            bool pct = false;
            if (pos < args.Length && args[pos] == '%') { pct = true; pos++; }
            else if (pos + 3 <= args.Length && EqualsIgnoreCase(args.Slice(pos, 3), "deg")) pos += 3;
            parts[count++] = (v, pct);
            SvgNumber.SkipWsp(args, ref pos);
            if (pos >= args.Length) break;
            char c = args[pos];
            if (c == ',')
            {
                if (commas == false) return false;
                commas = true;
                pos++;
            }
            else if (c == '/')
            {
                if (commas == true || slashSeen || count != 3) return false;
                slashSeen = true;
                pos++;
            }
            else
            {
                if (commas == true) return false;
                commas = false;
            }
            SvgNumber.SkipWsp(args, ref pos);
            if (pos >= args.Length) return false; // 结尾多余的分隔符
        }
        if (commas == false && count == 4 && !slashSeen) return false;
        return count is 3 or 4;
    }

    static float Alpha((float Value, bool Percent) a) => Clamp01(a.Percent ? a.Value / 100f : a.Value);

    static bool TryParseRgb(ReadOnlySpan<char> args, out Color color)
    {
        color = default;
        Span<(float, bool)> p = stackalloc (float, bool)[4];
        if (!SplitArgs(args, p, out int n)) return false;
        // CSS Color 3：三个分量要么都是百分比，要么都是数字
        if (p[0].Item2 != p[1].Item2 || p[1].Item2 != p[2].Item2) return false;
        float Ch((float V, bool P) x) => Clamp01(x.P ? x.V / 100f : x.V / 255f);
        color = new Color(Ch(p[0]), Ch(p[1]), Ch(p[2]), n == 4 ? Alpha(p[3]) : 1f);
        return true;
    }

    static bool TryParseHsl(ReadOnlySpan<char> args, out Color color)
    {
        color = default;
        Span<(float, bool)> p = stackalloc (float, bool)[4];
        if (!SplitArgs(args, p, out int n)) return false;
        if (p[0].Item2 || !p[1].Item2 || !p[2].Item2) return false;
        double h = ((p[0].Item1 % 360) + 360) % 360;
        double sat = Clamp01(p[1].Item1 / 100f), l = Clamp01(p[2].Item1 / 100f);
        double F(double k0)
        {
            double k = (k0 + h / 30) % 12;
            double a = sat * Math.Min(l, 1 - l);
            return l - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1));
        }
        color = new Color((float)F(0), (float)F(8), (float)F(4), n == 4 ? Alpha(p[3]) : 1f);
        return true;
    }

    static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool EqualsIgnoreCase(ReadOnlySpan<char> a, string b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (char.ToLowerInvariant(a[i]) != char.ToLowerInvariant(b[i])) return false;
        return true;
    }

    static int IndexOfIgnoreCase(ReadOnlySpan<char> s, string token)
    {
        for (int i = 0; i + token.Length <= s.Length; i++)
            if (EqualsIgnoreCase(s.Slice(i, token.Length), token)) return i;
        return -1;
    }

    /// <summary>CSS Color 4 的全部命名色（不含 transparent）。值为 0xRRGGBB。</summary>
    static readonly Dictionary<string, int> NamedColors = BuildNamedColors();

    const string NamedColorNames = "aliceblue antiquewhite aqua aquamarine azure beige bisque black blanchedalmond blue blueviolet brown burlywood cadetblue chartreuse chocolate coral cornflowerblue cornsilk crimson cyan darkblue darkcyan darkgoldenrod darkgray darkgreen darkgrey darkkhaki darkmagenta darkolivegreen darkorange darkorchid darkred darksalmon darkseagreen darkslateblue darkslategray darkslategrey darkturquoise darkviolet deeppink deepskyblue dimgray dimgrey dodgerblue firebrick floralwhite forestgreen fuchsia gainsboro ghostwhite gold goldenrod gray green greenyellow grey honeydew hotpink indianred indigo ivory khaki lavender lavenderblush lawngreen lemonchiffon lightblue lightcoral lightcyan lightgoldenrodyellow lightgray lightgreen lightgrey lightpink lightsalmon lightseagreen lightskyblue lightslategray lightslategrey lightsteelblue lightyellow lime limegreen linen magenta maroon mediumaquamarine mediumblue mediumorchid mediumpurple mediumseagreen mediumslateblue mediumspringgreen mediumturquoise mediumvioletred midnightblue mintcream mistyrose moccasin navajowhite navy oldlace olive olivedrab orange orangered orchid palegoldenrod palegreen paleturquoise palevioletred papayawhip peachpuff peru pink plum powderblue purple rebeccapurple red rosybrown royalblue saddlebrown salmon sandybrown seagreen seashell sienna silver skyblue slateblue slategray slategrey snow springgreen steelblue tan teal thistle tomato turquoise violet wheat white whitesmoke yellow yellowgreen";

    static ReadOnlySpan<byte> NamedColorRgb =>
    [
        0xF0, 0xF8, 0xFF, 0xFA, 0xEB, 0xD7, 0x00, 0xFF, 0xFF, 0x7F, 0xFF, 0xD4, 0xF0, 0xFF, 0xFF, 0xF5, 0xF5, 0xDC,
        0xFF, 0xE4, 0xC4, 0x00, 0x00, 0x00, 0xFF, 0xEB, 0xCD, 0x00, 0x00, 0xFF, 0x8A, 0x2B, 0xE2, 0xA5, 0x2A, 0x2A,
        0xDE, 0xB8, 0x87, 0x5F, 0x9E, 0xA0, 0x7F, 0xFF, 0x00, 0xD2, 0x69, 0x1E, 0xFF, 0x7F, 0x50, 0x64, 0x95, 0xED,
        0xFF, 0xF8, 0xDC, 0xDC, 0x14, 0x3C, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x8B, 0x00, 0x8B, 0x8B, 0xB8, 0x86, 0x0B,
        0xA9, 0xA9, 0xA9, 0x00, 0x64, 0x00, 0xA9, 0xA9, 0xA9, 0xBD, 0xB7, 0x6B, 0x8B, 0x00, 0x8B, 0x55, 0x6B, 0x2F,
        0xFF, 0x8C, 0x00, 0x99, 0x32, 0xCC, 0x8B, 0x00, 0x00, 0xE9, 0x96, 0x7A, 0x8F, 0xBC, 0x8F, 0x48, 0x3D, 0x8B,
        0x2F, 0x4F, 0x4F, 0x2F, 0x4F, 0x4F, 0x00, 0xCE, 0xD1, 0x94, 0x00, 0xD3, 0xFF, 0x14, 0x93, 0x00, 0xBF, 0xFF,
        0x69, 0x69, 0x69, 0x69, 0x69, 0x69, 0x1E, 0x90, 0xFF, 0xB2, 0x22, 0x22, 0xFF, 0xFA, 0xF0, 0x22, 0x8B, 0x22,
        0xFF, 0x00, 0xFF, 0xDC, 0xDC, 0xDC, 0xF8, 0xF8, 0xFF, 0xFF, 0xD7, 0x00, 0xDA, 0xA5, 0x20, 0x80, 0x80, 0x80,
        0x00, 0x80, 0x00, 0xAD, 0xFF, 0x2F, 0x80, 0x80, 0x80, 0xF0, 0xFF, 0xF0, 0xFF, 0x69, 0xB4, 0xCD, 0x5C, 0x5C,
        0x4B, 0x00, 0x82, 0xFF, 0xFF, 0xF0, 0xF0, 0xE6, 0x8C, 0xE6, 0xE6, 0xFA, 0xFF, 0xF0, 0xF5, 0x7C, 0xFC, 0x00,
        0xFF, 0xFA, 0xCD, 0xAD, 0xD8, 0xE6, 0xF0, 0x80, 0x80, 0xE0, 0xFF, 0xFF, 0xFA, 0xFA, 0xD2, 0xD3, 0xD3, 0xD3,
        0x90, 0xEE, 0x90, 0xD3, 0xD3, 0xD3, 0xFF, 0xB6, 0xC1, 0xFF, 0xA0, 0x7A, 0x20, 0xB2, 0xAA, 0x87, 0xCE, 0xFA,
        0x77, 0x88, 0x99, 0x77, 0x88, 0x99, 0xB0, 0xC4, 0xDE, 0xFF, 0xFF, 0xE0, 0x00, 0xFF, 0x00, 0x32, 0xCD, 0x32,
        0xFA, 0xF0, 0xE6, 0xFF, 0x00, 0xFF, 0x80, 0x00, 0x00, 0x66, 0xCD, 0xAA, 0x00, 0x00, 0xCD, 0xBA, 0x55, 0xD3,
        0x93, 0x70, 0xDB, 0x3C, 0xB3, 0x71, 0x7B, 0x68, 0xEE, 0x00, 0xFA, 0x9A, 0x48, 0xD1, 0xCC, 0xC7, 0x15, 0x85,
        0x19, 0x19, 0x70, 0xF5, 0xFF, 0xFA, 0xFF, 0xE4, 0xE1, 0xFF, 0xE4, 0xB5, 0xFF, 0xDE, 0xAD, 0x00, 0x00, 0x80,
        0xFD, 0xF5, 0xE6, 0x80, 0x80, 0x00, 0x6B, 0x8E, 0x23, 0xFF, 0xA5, 0x00, 0xFF, 0x45, 0x00, 0xDA, 0x70, 0xD6,
        0xEE, 0xE8, 0xAA, 0x98, 0xFB, 0x98, 0xAF, 0xEE, 0xEE, 0xDB, 0x70, 0x93, 0xFF, 0xEF, 0xD5, 0xFF, 0xDA, 0xB9,
        0xCD, 0x85, 0x3F, 0xFF, 0xC0, 0xCB, 0xDD, 0xA0, 0xDD, 0xB0, 0xE0, 0xE6, 0x80, 0x00, 0x80, 0x66, 0x33, 0x99,
        0xFF, 0x00, 0x00, 0xBC, 0x8F, 0x8F, 0x41, 0x69, 0xE1, 0x8B, 0x45, 0x13, 0xFA, 0x80, 0x72, 0xF4, 0xA4, 0x60,
        0x2E, 0x8B, 0x57, 0xFF, 0xF5, 0xEE, 0xA0, 0x52, 0x2D, 0xC0, 0xC0, 0xC0, 0x87, 0xCE, 0xEB, 0x6A, 0x5A, 0xCD,
        0x70, 0x80, 0x90, 0x70, 0x80, 0x90, 0xFF, 0xFA, 0xFA, 0x00, 0xFF, 0x7F, 0x46, 0x82, 0xB4, 0xD2, 0xB4, 0x8C,
        0x00, 0x80, 0x80, 0xD8, 0xBF, 0xD8, 0xFF, 0x63, 0x47, 0x40, 0xE0, 0xD0, 0xEE, 0x82, 0xEE, 0xF5, 0xDE, 0xB3,
        0xFF, 0xFF, 0xFF, 0xF5, 0xF5, 0xF5, 0xFF, 0xFF, 0x00, 0x9A, 0xCD, 0x32,
    ];

    static Dictionary<string, int> BuildNamedColors()
    {
        var names = NamedColorNames.Split(' ');
        var rgb = NamedColorRgb;
        var map = new Dictionary<string, int>(names.Length, StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++)
        {
            int o = i * 3;
            map[names[i]] = (rgb[o] << 16) | (rgb[o + 1] << 8) | rgb[o + 2];
        }
        return map;
    }
}
