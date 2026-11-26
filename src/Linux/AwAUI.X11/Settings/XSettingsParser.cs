using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.X11;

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

/// <summary>XSETTINGS 的一个值（零装箱自定义 C# 15 Union：整数、字符串或 16 位 RGBA 颜色）。</summary>
[Union]
internal readonly struct XSettingValue
{
    [StructLayout(LayoutKind.Explicit)]
    struct ScalarPayload
    {
        [FieldOffset(0)] public int Integer;
        [FieldOffset(0)] public XSettingColor Color;
    }

    const byte TagInteger = 1;
    const byte TagString = 2;
    const byte TagColor = 3;

    readonly string? _text;
    readonly ScalarPayload _scalar;
    readonly byte _tag;

    public XSettingValue(int value)
    {
        _tag = TagInteger;
        _text = null;
        _scalar = new ScalarPayload { Integer = value };
    }

    public XSettingValue(string value)
    {
        _tag = TagString;
        _text = value ?? "";
        _scalar = default;
    }

    public XSettingValue(XSettingColor value)
    {
        _tag = TagColor;
        _text = null;
        _scalar = new ScalarPayload { Color = value };
    }

    public bool HasValue => _tag != 0;

    public object? Value => _tag switch
    {
        TagInteger => _scalar.Integer,
        TagString => _text,
        TagColor => _scalar.Color,
        _ => null,
    };

    public bool TryGetValue(out int value)
    {
        if (_tag == TagInteger) { value = _scalar.Integer; return true; }
        value = 0;
        return false;
    }

    public bool TryGetValue(out string value)
    {
        if (_tag == TagString) { value = _text!; return true; }
        value = "";
        return false;
    }

    public bool TryGetValue(out XSettingColor value)
    {
        if (_tag == TagColor) { value = _scalar.Color; return true; }
        value = default;
        return false;
    }
}

/// <summary>
/// XSETTINGS（freedesktop.org）属性字节流的解析，不依赖 Xlib，便于在任意系统上测试。
/// 格式见 <c>_XSETTINGS_SETTINGS</c>：1 字节字节序、3 字节填充、CARD32 序号、CARD32 条目数，
/// 随后每个条目是类型、名称、变更序号与值。遇到截断或未知类型时返回 false，不抛出异常。
/// </summary>
internal static class XSettingsParser
{
    internal const byte WireTypeInteger = 0;
    internal const byte WireTypeString = 1;
    internal const byte WireTypeColor = 2;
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
                case WireTypeInteger:
                    if (offset + 4 > data.Length) return false;
                    values[name] = ReadI32(data, offset, msb);
                    offset += 4;
                    break;
                case WireTypeString:
                {
                    if (offset + 4 > data.Length) return false;
                    uint length = ReadU32(data, offset, msb);
                    offset += 4;
                    if (length > (uint)(data.Length - offset)) return false;
                    values[name] = Encoding.UTF8.GetString(data, offset, (int)length);
                    offset += Pad4((int)length);
                    break;
                }
                case WireTypeColor:
                    if (offset + 8 > data.Length) return false;
                    values[name] = new XSettingColor(
                        ReadU16(data, offset, msb), ReadU16(data, offset + 2, msb),
                        ReadU16(data, offset + 4, msb), ReadU16(data, offset + 6, msb));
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
        Color parsed = default;
        bool ok = value switch
        {
            XSettingColor c => Set(Color.FromRgba((byte)(c.Red >> 8), (byte)(c.Green >> 8), (byte)(c.Blue >> 8), (byte)(c.Alpha >> 8)), out parsed),
            string text => Color.TryParse(text, out parsed),
            int => false,
            null => false,
        };
        color = parsed;
        return ok;

        static bool Set(Color value, out Color target) { target = value; return true; }
    }
}
