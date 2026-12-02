using System;
using System.Globalization;

namespace AwAUI.Browser;

// 本文件属于 Translation/：只用 netstandard2.0 可用的 API（System.Uri / System.Globalization），
// 可由 tests/AwAUI.Browser.Tests 以源码链接方式在普通 .NET 上测试。

/// <summary>系统平台设置的一次快照（design/04「平台偏好」）。</summary>
internal readonly struct BrowserPlatformSettingsSnapshot : IEquatable<BrowserPlatformSettingsSnapshot>
{
    public BrowserPlatformSettingsSnapshot(bool highContrast, Color? accentColor, bool primaryPointerCoarse = false, bool anyPointerCoarse = false)
    {
        HighContrast = highContrast;
        AccentColor = accentColor;
        PrimaryPointerCoarse = primaryPointerCoarse;
        AnyPointerCoarse = anyPointerCoarse;
    }

    public bool HighContrast { get; }

    /// <summary>CSS 系统色 <c>AccentColor</c> 解析出的颜色；浏览器不支持时为 null。</summary>
    public Color? AccentColor { get; }

    /// <summary>主指针是粗指针（<c>pointer: coarse</c>）。</summary>
    public bool PrimaryPointerCoarse { get; }

    /// <summary>任一可用指针是粗指针（<c>any-pointer: coarse</c>）。</summary>
    public bool AnyPointerCoarse { get; }

    public bool Equals(BrowserPlatformSettingsSnapshot other) =>
        HighContrast == other.HighContrast && Nullable.Equals(AccentColor, other.AccentColor)
        && PrimaryPointerCoarse == other.PrimaryPointerCoarse && AnyPointerCoarse == other.AnyPointerCoarse;

    public override bool Equals(object? obj) => obj is BrowserPlatformSettingsSnapshot other && Equals(other);

    public override int GetHashCode() => HashCodeCompat.Combine(HighContrast.GetHashCode(), AccentColor.GetHashCode());
}

/// <summary>
/// <c>matchMedia</c> 结果与 CSS <c>AccentColor</c> 的纯解析逻辑（浏览器互操作本身在 JS 胶水与
/// <c>BrowserPreferences</c> / <c>BrowserPlatformSettings</c> 中）。JS 端把设置编码成
/// <c>"强制颜色(0/1)|强调色可用(0/1)|CSS 颜色|pointer-coarse(0/1)|any-pointer-coarse(0/1)"</c>，这里只做字符串与颜色解析，方便在普通 .NET 上验证。
/// </summary>
internal static class BrowserPreferenceCodec
{
    /// <summary>偏好初值数组：[0] 深色、[1] 减少动态效果；格式错误时都按 false。</summary>
    public static bool[] ParsePreferenceFlags(double[]? values)
    {
        if (values is null || values.Length < 2) return new[] { false, false };
        return new[] { values[0] != 0, values[1] != 0 };
    }

    /// <summary>解析 <c>platformSettingsInit</c> / <c>platformSettingsRead</c> 的编码；格式错误时返回默认快照。</summary>
    public static BrowserPlatformSettingsSnapshot ParseSettings(string? payload)
    {
        if (string.IsNullOrEmpty(payload)) return default;
        var parts = payload!.Split('|');
        bool highContrast = parts.Length > 0 && parts[0] == "1";
        Color? accent = null;
        if (parts.Length >= 3 && parts[1] == "1" && TryParseCssColor(parts[2], out var color)) accent = color;
        bool primaryCoarse = parts.Length > 3 && parts[3] == "1";
        bool anyCoarse = parts.Length > 4 && parts[4] == "1";
        return new BrowserPlatformSettingsSnapshot(highContrast, accent, primaryCoarse, anyCoarse);
    }

    /// <summary>
    /// 解析 <c>getComputedStyle(el).color</c> 常见形式：<c>rgb(r, g, b)</c>、<c>rgba(r, g, b, a)</c>、
    /// <c>#rrggbb</c> 与 <c>color(srgb r g b)</c>。分量可以是 0–255 的数或百分比（srgb 形式为 0–1）。
    /// </summary>
    public static bool TryParseCssColor(string? value, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value!.Trim();
        if (text.Length == 0) return false;
        if (text[0] == '#') return Color.TryParse(text, out color);

        if (StartsWithFunction(text, "rgb") || StartsWithFunction(text, "rgba"))
            return TryParseRgb(text, out color);
        if (StartsWithFunction(text, "color"))
            return TryParseColorSrgb(text, out color);
        return false;
    }

    static bool StartsWithFunction(string text, string name) =>
        text.Length > name.Length && text.StartsWith(name, StringComparison.OrdinalIgnoreCase) && text[name.Length] == '(';

    static bool TryParseRgb(string text, out Color color)
    {
        color = default;
        int open = text.IndexOf('(');
        int close = text.LastIndexOf(')');
        if (open < 0 || close <= open) return false;
        // 兼容逗号语法 rgb(1, 2, 3) 与现代空格语法 rgb(1 2 3 / 0.5)
        var parts = text.Substring(open + 1, close - open - 1)
            .Replace('/', ' ')
            .Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return false;
        if (!TryParseByte(parts[0], 255, out byte r) || !TryParseByte(parts[1], 255, out byte g) || !TryParseByte(parts[2], 255, out byte b))
            return false;
        color = Color.FromRgb(r, g, b); // AccentColor 是不透明的系统色；rgba 的 alpha 被忽略
        return true;
    }

    static bool TryParseColorSrgb(string text, out Color color)
    {
        color = default;
        int open = text.IndexOf('(');
        int close = text.LastIndexOf(')');
        if (open < 0 || close <= open) return false;
        var body = text.Substring(open + 1, close - open - 1).Trim();
        var space = body.IndexOf(' ');
        if (space < 0) return false;
        // 只接受 color(srgb r g b)
        if (!body.Substring(0, space).Equals("srgb", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = body.Substring(space + 1).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return false;
        // color(srgb) 的分量可能是 0–1 的浮点数或 0–100% 的百分比
        if (!TryParseUnit(parts[0], out float r) || !TryParseUnit(parts[1], out float g) || !TryParseUnit(parts[2], out float b))
            return false;
        color = new Color(r, g, b);
        return true;
    }

    static bool TryParseByte(string text, int scale, out byte value)
    {
        value = 0;
        text = text.Trim();
        double number;
        if (text.EndsWith("%", StringComparison.Ordinal))
        {
            if (!double.TryParse(text.Substring(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
                return false;
            number = percent * scale / 100;
        }
        else if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return false;
        }
        if (double.IsNaN(number) || double.IsInfinity(number)) return false;
        value = (byte)Math.Round(Math.Max(0, Math.Min(scale, number)));
        return true;
    }

    static bool TryParseUnit(string text, out float value)
    {
        value = 0;
        if (text.EndsWith("%", StringComparison.Ordinal))
        {
            if (!double.TryParse(text.Substring(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
                return false;
            value = (float)(Math.Max(0, Math.Min(100, percent)) / 100);
            return true;
        }
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return false;
        if (double.IsNaN(number) || double.IsInfinity(number)) return false;
        value = (float)Math.Max(0, Math.Min(1, number));
        return true;
    }
}
