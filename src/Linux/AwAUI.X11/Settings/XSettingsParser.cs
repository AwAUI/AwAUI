using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary>XSETTINGS 条目的值类型（0 = 整数，1 = 字符串，2 = 颜色）。</summary>
internal enum XSettingKind : byte
{
    Integer = 0,
    String = 1,
    Color = 2,
}

/// <summary>XSETTINGS 颜色：四个 16 位分量（规范不规定色彩空间，桌面通常按 sRGB 解释）。</summary>
internal readonly struct XSettingColor
{
    public XSettingColor(ushort red, ushort green, ushort blue, ushort alpha)
    {
        Red = red;
        Green = green;
        Blue = blue;
        Alpha = alpha;
    }

    public ushort Red { get; }
    public ushort Green { get; }
    public ushort Blue { get; }
    public ushort Alpha { get; }
}

/// <summary>XSETTINGS 的一个值；<see cref="Kind"/> 决定哪个成员有效。</summary>
internal readonly struct XSettingValue
{
    XSettingValue(XSettingKind kind, int integer, string? text, XSettingColor color)
    {
        Kind = kind;
        Integer = integer;
        Text = text;
        Color = color;
    }

    public XSettingKind Kind { get; }
    public int Integer { get; }
    public string? Text { get; }
    public XSettingColor Color { get; }

    public static XSettingValue FromInteger(int value) => new(XSettingKind.Integer, value, null, default);
    public static XSettingValue FromString(string value) => new(XSettingKind.String, 0, value, default);
    public static XSettingValue FromColor(XSettingColor value) => new(XSettingKind.Color, 0, null, value);
}

/// <summary>
/// XSETTINGS（freedesktop.org）属性字节流的解析，不依赖 Xlib，便于在任意系统上测试。
/// 格式见 <c>_XSETTINGS_SETTINGS</c>：1 字节字节序、3 字节填充、CARD32 序号、CARD32 条目数，
/// 随后每个条目是类型、名称、变更序号与值。遇到截断或未知类型时返回 false，不抛出异常。
/// </summary>
internal static class XSettingsParser
{
    public static bool TryParse(byte[]? data, out Dictionary<string, XSettingValue> values)
    {
        values = new Dictionary<string, XSettingValue>(StringComparer.Ordinal);
        if (data is null || data.Length < 12) return false;
        if (data[0] > 1) return false; // 0 = LSB first，1 = MSB first
        bool msb = data[0] == 1;

        uint count = ReadU32(data, 8, msb);
        if (count > (uint)(data.Length / 4)) return false; // 每个条目至少 16 字节，这里只做宽松的上限检查

        int offset = 12;
        for (uint i = 0; i < count; i++)
        {
            if (offset + 4 > data.Length) return false;
            byte type = data[offset];
            int nameLength = ReadU16(data, offset + 2, msb);
            offset += 4;

            if (nameLength > data.Length - offset) return false;
            string name = Encoding.UTF8.GetString(data, offset, nameLength);
            offset += Pad4(nameLength);
            if (offset + 4 > data.Length) return false;
            offset += 4; // 该条目的变更序号

            switch (type)
            {
                case (byte)XSettingKind.Integer:
                    if (offset + 4 > data.Length) return false;
                    values[name] = XSettingValue.FromInteger(ReadI32(data, offset, msb));
                    offset += 4;
                    break;
                case (byte)XSettingKind.String:
                {
                    if (offset + 4 > data.Length) return false;
                    uint length = ReadU32(data, offset, msb);
                    offset += 4;
                    if (length > (uint)(data.Length - offset)) return false;
                    values[name] = XSettingValue.FromString(Encoding.UTF8.GetString(data, offset, (int)length));
                    offset += Pad4((int)length);
                    break;
                }
                case (byte)XSettingKind.Color:
                    if (offset + 8 > data.Length) return false;
                    values[name] = XSettingValue.FromColor(new XSettingColor(
                        ReadU16(data, offset, msb), ReadU16(data, offset + 2, msb),
                        ReadU16(data, offset + 4, msb), ReadU16(data, offset + 6, msb)));
                    offset += 8;
                    break;
                default:
                    return false;
            }
            if (offset > data.Length) return false;
        }
        return true;
    }

    static int Pad4(int value) => (value + 3) & ~3;

    static ushort ReadU16(byte[] data, int offset, bool msb) =>
        msb
            ? (ushort)((data[offset] << 8) | data[offset + 1])
            : (ushort)(data[offset] | (data[offset + 1] << 8));

    static uint ReadU32(byte[] data, int offset, bool msb) =>
        msb
            ? (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3])
            : (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    static int ReadI32(byte[] data, int offset, bool msb) => unchecked((int)ReadU32(data, offset, msb));
}

/// <summary>XSETTINGS 到框架偏好的映射（纯逻辑，供 <see cref="X11SettingsPreference"/> 与测试共用）。</summary>
internal static class XSettingsSemantics
{
    /// <summary>双击间隔的上限（毫秒）；XSETTINGS 来自不可信的桌面设置，异常值被钳制。</summary>
    public const int MaxDoubleClickTimeMs = 5000;

    /// <summary>默认双击间隔（与 <see cref="PlatformSettings.DoubleClickTime"/> 一致）。</summary>
    public const int DefaultDoubleClickTimeMs = 500;

    /// <summary>默认双击距离（逻辑像素，与 <see cref="PlatformSettings.DoubleClickDistance"/> 一致）。</summary>
    public const double DefaultDoubleClickDistance = 4;

    /// <summary>双击距离的上限（设备像素）；异常值被钳制。</summary>
    public const int MaxDoubleClickDistancePx = 100;

    /// <summary>
    /// <c>Net/ThemeName</c> 是自由文本，桌面没有统一的明暗标志；名称包含 “dark” 时视为深色主题
    /// （Adwaita-dark、BreezeDark 等常见命名），否则按浅色处理。
    /// </summary>
    public static bool IsDarkTheme(string? themeName) =>
        themeName != null && themeName.IndexOf("dark", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary><c>Gtk/EnableAnimations</c> 为 0 时为减少动效；其他值或缺少该键时为正常动效。</summary>
    public static bool IsReducedMotion(int? enableAnimations) => enableAnimations == 0;

    /// <summary>
    /// 高对比主题的常见命名：GNOME 的 HighContrast / HighContrastInverse、KDE 的 *-HighContrast、
    /// 以及部分桌面使用的 forced-colors 名称。
    /// </summary>
    public static bool IsHighContrastTheme(string? themeName)
    {
        if (string.IsNullOrEmpty(themeName)) return false;
        return themeName!.IndexOf("highcontrast", StringComparison.OrdinalIgnoreCase) >= 0
            || themeName.IndexOf("high-contrast", StringComparison.OrdinalIgnoreCase) >= 0
            || themeName.IndexOf("high_contrast", StringComparison.OrdinalIgnoreCase) >= 0
            || themeName.IndexOf("forcedcolors", StringComparison.OrdinalIgnoreCase) >= 0
            || themeName.IndexOf("forced-colors", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary><c>Net/DoubleClickTime</c>（毫秒）→ <see cref="TimeSpan"/>；缺少或异常时用默认值，并钳制上限。</summary>
    public static TimeSpan DoubleClickTime(int? milliseconds)
    {
        int value = milliseconds ?? DefaultDoubleClickTimeMs;
        if (value <= 0) value = DefaultDoubleClickTimeMs;
        if (value > MaxDoubleClickTimeMs) value = MaxDoubleClickTimeMs;
        return TimeSpan.FromMilliseconds(value);
    }

    /// <summary>
    /// <c>Net/DoubleClickDistance</c> 是设备像素；换算成框架使用的逻辑像素。
    /// 缺少或异常时用默认值，并钳制上限。
    /// </summary>
    public static double DoubleClickDistance(int? devicePixels, double scale)
    {
        int value = devicePixels ?? (int)DefaultDoubleClickDistance;
        if (value < 0) value = 0;
        if (value > MaxDoubleClickDistancePx) value = MaxDoubleClickDistancePx;
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1;
        return value / scale;
    }

    /// <summary>
    /// 从 XSETTINGS 的 Color 值或 <c>#rrggbb</c> 字符串解析强调色。16 位分量取高 8 位。
    /// </summary>
    public static bool TryGetAccentColor(XSettingValue value, out Color color)
    {
        color = default;
        if (value.Kind == XSettingKind.Color)
        {
            var c = value.Color;
            color = Color.FromRgba((byte)(c.Red >> 8), (byte)(c.Green >> 8), (byte)(c.Blue >> 8), (byte)(c.Alpha >> 8));
            return true;
        }
        if (value.Kind == XSettingKind.String) return Color.TryParse(value.Text, out color);
        return false;
    }
}
