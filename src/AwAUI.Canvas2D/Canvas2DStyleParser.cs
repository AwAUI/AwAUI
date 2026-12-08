using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;

namespace AwAUI.Canvas2D;

/// <summary>Parsed CSS font shorthand descriptor used by <see cref="Canvas2DContext.Font"/>.</summary>
internal readonly struct ParsedCanvasFont
{
    public ParsedCanvasFont(string raw, float size, FontWeight weight, FontStyle style, string[] families)
    {
        Raw = raw;
        Size = size;
        Weight = weight;
        Style = style;
        Families = families;
    }

    public string Raw { get; }
    public float Size { get; }
    public FontWeight Weight { get; }
    public FontStyle Style { get; }
    public string[] Families { get; }

    public static readonly ParsedCanvasFont Default = new(
        "10px sans-serif",
        10f,
        FontWeight.Normal,
        FontStyle.Normal,
        new[] { "sans-serif" });
}

/// <summary>
/// NativeAOT-safe CSS color and CSS font shorthand parser with small bounded caches for Canvas 2D hot paths.
/// </summary>
internal static class Canvas2DStyleParser
{
    const int MaxCacheSize = 256;
    static readonly ConcurrentDictionary<string, Color> s_colorCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, ParsedCanvasFont> s_fontCache = new(StringComparer.Ordinal);

    static readonly Dictionary<string, Color> s_namedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["transparent"] = Color.Transparent,
        ["black"] = Color.FromRgb(0, 0, 0),
        ["white"] = Color.FromRgb(255, 255, 255),
        ["red"] = Color.FromRgb(255, 0, 0),
        ["green"] = Color.FromRgb(0, 128, 0),
        ["lime"] = Color.FromRgb(0, 255, 0),
        ["blue"] = Color.FromRgb(0, 0, 255),
        ["yellow"] = Color.FromRgb(255, 255, 0),
        ["cyan"] = Color.FromRgb(0, 255, 255),
        ["aqua"] = Color.FromRgb(0, 255, 255),
        ["magenta"] = Color.FromRgb(255, 0, 255),
        ["fuchsia"] = Color.FromRgb(255, 0, 255),
        ["gray"] = Color.FromRgb(128, 128, 128),
        ["grey"] = Color.FromRgb(128, 128, 128),
        ["silver"] = Color.FromRgb(192, 192, 192),
        ["maroon"] = Color.FromRgb(128, 0, 0),
        ["olive"] = Color.FromRgb(128, 128, 0),
        ["purple"] = Color.FromRgb(128, 0, 128),
        ["teal"] = Color.FromRgb(0, 128, 128),
        ["navy"] = Color.FromRgb(0, 0, 128),
        ["orange"] = Color.FromRgb(255, 165, 0),
        ["pink"] = Color.FromRgb(255, 192, 203),
        ["gold"] = Color.FromRgb(255, 215, 0),
        ["coral"] = Color.FromRgb(255, 127, 80),
        ["crimson"] = Color.FromRgb(220, 20, 60),
        ["indigo"] = Color.FromRgb(75, 0, 130),
        ["violet"] = Color.FromRgb(238, 130, 238),
        ["skyblue"] = Color.FromRgb(135, 206, 235),
        ["steelblue"] = Color.FromRgb(70, 130, 180),
        ["slategray"] = Color.FromRgb(112, 128, 144),
        ["slategrey"] = Color.FromRgb(112, 128, 144),
        ["darkgray"] = Color.FromRgb(169, 169, 169),
        ["darkgrey"] = Color.FromRgb(169, 169, 169),
        ["lightgray"] = Color.FromRgb(211, 211, 211),
        ["lightgrey"] = Color.FromRgb(211, 211, 211),
        ["rebeccapurple"] = Color.FromRgb(102, 51, 153),
    };

    public static bool TryParseColor(string? raw, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw.Trim();

        if (s_colorCache.TryGetValue(trimmed, out color))
            return true;

        if (!TryParseColorCore(trimmed, out color))
            return false;

        if (s_colorCache.Count >= MaxCacheSize) s_colorCache.Clear();
        s_colorCache[trimmed] = color;
        return true;
    }

    public static ParsedCanvasFont ParseFont(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ParsedCanvasFont.Default;
        string trimmed = raw.Trim();

        if (s_fontCache.TryGetValue(trimmed, out var cached))
            return cached;

        var parsed = ParseFontCore(trimmed);
        if (s_fontCache.Count >= MaxCacheSize) s_fontCache.Clear();
        s_fontCache[trimmed] = parsed;
        return parsed;
    }

    static bool TryParseColorCore(string s, out Color color)
    {
        color = default;
        if (s_namedColors.TryGetValue(s, out color)) return true;

        if (s[0] == '#')
            return TryParseHex(s.AsSpan(1), out color);

        if (s.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
            return TryParseRgbFunc(s.AsSpan(5, s.Length - 6), out color);

        if (s.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
            return TryParseRgbFunc(s.AsSpan(4, s.Length - 5), out color);

        if (s.StartsWith("hsla(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
            return TryParseHslFunc(s.AsSpan(5, s.Length - 6), out color);

        if (s.StartsWith("hsl(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
            return TryParseHslFunc(s.AsSpan(4, s.Length - 5), out color);

        return false;
    }

    static bool TryParseHex(ReadOnlySpan<char> hex, out Color color)
    {
        color = default;
        if (hex.Length is 3 or 4)
        {
            if (!TryHexNibble(hex[0], out int r) || !TryHexNibble(hex[1], out int g) || !TryHexNibble(hex[2], out int b))
                return false;
            int a = 15;
            if (hex.Length == 4 && !TryHexNibble(hex[3], out a)) return false;
            color = Color.FromRgba((byte)(r * 17), (byte)(g * 17), (byte)(b * 17), (byte)(a * 17));
            return true;
        }
        if (hex.Length is 6 or 8)
        {
            if (!TryHexByte(hex.Slice(0, 2), out byte r) || !TryHexByte(hex.Slice(2, 2), out byte g) || !TryHexByte(hex.Slice(4, 2), out byte b))
                return false;
            byte a = 255;
            if (hex.Length == 8 && !TryHexByte(hex.Slice(6, 2), out a)) return false;
            color = Color.FromRgba(r, g, b, a);
            return true;
        }
        return false;
    }

    static bool TryHexNibble(char c, out int v)
    {
        if (c is >= '0' and <= '9') { v = c - '0'; return true; }
        if (c is >= 'a' and <= 'f') { v = c - 'a' + 10; return true; }
        if (c is >= 'A' and <= 'F') { v = c - 'A' + 10; return true; }
        v = 0;
        return false;
    }

    static bool TryHexByte(ReadOnlySpan<char> s, out byte v)
    {
        if (TryHexNibble(s[0], out int hi) && TryHexNibble(s[1], out int lo))
        {
            v = (byte)((hi << 4) | lo);
            return true;
        }
        v = 0;
        return false;
    }

    static bool TryParseRgbFunc(ReadOnlySpan<char> inner, out Color color)
    {
        color = default;
        string normalized = inner.ToString().Replace('/', ',');
        var parts = normalized.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is not (3 or 4)) return false;
        if (!TryParseChannel255(parts[0], out float r)
            || !TryParseChannel255(parts[1], out float g)
            || !TryParseChannel255(parts[2], out float b))
            return false;
        float a = 1f;
        if (parts.Length == 4 && !TryParseAlpha(parts[3], out a)) return false;
        color = new Color(r, g, b, a);
        return true;
    }

    static bool TryParseHslFunc(ReadOnlySpan<char> inner, out Color color)
    {
        color = default;
        string normalized = inner.ToString().Replace('/', ',');
        var parts = normalized.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is not (3 or 4)) return false;
        string hStr = parts[0].Replace("deg", "", StringComparison.OrdinalIgnoreCase);
        if (!float.TryParse(hStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float h)) return false;
        if (!TryParsePercent(parts[1], out float s) || !TryParsePercent(parts[2], out float l)) return false;
        float a = 1f;
        if (parts.Length == 4 && !TryParseAlpha(parts[3], out a)) return false;

        h = ((h % 360f) + 360f) % 360f;
        float c = (1f - MathF.Abs(2f * l - 1f)) * s;
        float x = c * (1f - MathF.Abs((h / 60f) % 2f - 1f));
        float m = l - c * 0.5f;
        (float r1, float g1, float b1) = h switch
        {
            < 60f => (c, x, 0f),
            < 120f => (x, c, 0f),
            < 180f => (0f, c, x),
            < 240f => (0f, x, c),
            < 300f => (x, 0f, c),
            _ => (c, 0f, x),
        };
        color = new Color(r1 + m, g1 + m, b1 + m, a);
        return true;
    }

    static bool TryParseChannel255(string s, out float value)
    {
        if (s.EndsWith('%'))
        {
            if (float.TryParse(s.AsSpan(0, s.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
            {
                value = Math.Clamp(pct / 100f, 0f, 1f);
                return true;
            }
            value = 0;
            return false;
        }
        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
        {
            value = Math.Clamp(v / 255f, 0f, 1f);
            return true;
        }
        value = 0;
        return false;
    }

    static bool TryParseAlpha(string s, out float alpha)
    {
        if (s.EndsWith('%')) return TryParsePercent(s, out alpha);
        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
        {
            alpha = Math.Clamp(v, 0f, 1f);
            return true;
        }
        alpha = 1f;
        return false;
    }

    static bool TryParsePercent(string s, out float value)
    {
        if (s.EndsWith('%') && float.TryParse(s.AsSpan(0, s.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
        {
            value = Math.Clamp(v / 100f, 0f, 1f);
            return true;
        }
        value = 0f;
        return false;
    }

    static ParsedCanvasFont ParseFontCore(string raw)
    {
        var style = FontStyle.Normal;
        var weight = FontWeight.Normal;
        float size = 10f;

        // Find font-size token (ends with px, pt, em, rem, optionally followed by /line-height)
        int i = 0;
        int len = raw.Length;
        int familyStart = -1;

        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(raw[i])) i++;
            int tokStart = i;
            while (i < len && !char.IsWhiteSpace(raw[i])) i++;
            if (i <= tokStart) break;

            string tok = raw.Substring(tokStart, i - tokStart);
            if (tok.Equals("italic", StringComparison.OrdinalIgnoreCase)) { style = FontStyle.Italic; continue; }
            if (tok.Equals("oblique", StringComparison.OrdinalIgnoreCase)) { style = FontStyle.Oblique; continue; }
            if (tok.Equals("normal", StringComparison.OrdinalIgnoreCase) || tok.Equals("small-caps", StringComparison.OrdinalIgnoreCase)) continue;
            if (tok.Equals("bold", StringComparison.OrdinalIgnoreCase)) { weight = FontWeight.Bold; continue; }
            if (tok.Equals("bolder", StringComparison.OrdinalIgnoreCase)) { weight = new FontWeight(800); continue; }
            if (tok.Equals("lighter", StringComparison.OrdinalIgnoreCase)) { weight = new FontWeight(300); continue; }
            if (int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numWeight) && numWeight is >= 1 and <= 1000)
            {
                weight = new FontWeight(numWeight);
                continue;
            }

            string sizePart = tok;
            int slash = tok.IndexOf('/');
            if (slash > 0) sizePart = tok.Substring(0, slash);

            if (TryParseFontSize(sizePart, out float parsedSize))
            {
                size = parsedSize;
                familyStart = i;
                break;
            }
        }

        string[] families;
        if (familyStart >= 0 && familyStart < len)
        {
            var rawFamilies = raw.Substring(familyStart).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (rawFamilies.Length > 0)
            {
                families = new string[rawFamilies.Length];
                for (int f = 0; f < rawFamilies.Length; f++)
                    families[f] = rawFamilies[f].Trim().Trim('"', '\'');
            }
            else
            {
                families = new[] { "sans-serif" };
            }
        }
        else
        {
            families = new[] { "sans-serif" };
        }

        return new ParsedCanvasFont(raw, Math.Max(1f, size), weight, style, families);
    }

    static bool TryParseFontSize(string token, out float px)
    {
        px = 10f;
        if (token.EndsWith("px", StringComparison.OrdinalIgnoreCase)
            && float.TryParse(token.AsSpan(0, token.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float vPx))
        {
            px = vPx;
            return vPx > 0;
        }
        if (token.EndsWith("pt", StringComparison.OrdinalIgnoreCase)
            && float.TryParse(token.AsSpan(0, token.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float vPt))
        {
            px = vPt * (4f / 3f);
            return vPt > 0;
        }
        if (token.EndsWith("rem", StringComparison.OrdinalIgnoreCase)
            && float.TryParse(token.AsSpan(0, token.Length - 3), NumberStyles.Float, CultureInfo.InvariantCulture, out float vRem))
        {
            px = vRem * 16f;
            return vRem > 0;
        }
        if (token.EndsWith("em", StringComparison.OrdinalIgnoreCase)
            && float.TryParse(token.AsSpan(0, token.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float vEm))
        {
            px = vEm * 16f;
            return vEm > 0;
        }
        return false;
    }
}
