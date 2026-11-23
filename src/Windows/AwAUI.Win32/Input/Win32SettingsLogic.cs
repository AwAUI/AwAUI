using System;

namespace AwAUI.Win32;

// 纯逻辑：系统设置值的换算。不引用互操作，可跨平台测试。

/// <summary>
/// <see cref="PlatformSettings"/> 的数值换算。Windows 从两个地方报告强调色：
/// <c>DwmGetColorizationColor</c> 返回 0xAARRGGBB，注册表 <c>HKCU\Software\Microsoft\Windows\DWM\AccentColor</c>
/// 则是 0xAABBGGRR（红在最低字节）；两者都换算为不透明的 sRGB <see cref="Color"/>。
/// </summary>
internal static class Win32SettingsLogic
{
    /// <summary>HIGHCONTRASTW.dwFlags 的 HCF_HIGHCONTRASTON。</summary>
    public const uint HCF_HIGHCONTRASTON = 0x00000001;

    /// <summary>0xAARRGGBB → 不透明颜色（alpha 由系统作为透明混合量使用，不进入强调色）。</summary>
    public static Color FromDwmColorizationColor(uint argb)
    {
        byte r = (byte)(argb >> 16);
        byte g = (byte)(argb >> 8);
        byte b = (byte)argb;
        return Color.FromRgb(r, g, b);
    }

    /// <summary>0xAABBGGRR（注册表 AccentColor）→ 不透明颜色。</summary>
    public static Color FromAccentRegistry(uint abgr)
    {
        byte r = (byte)abgr;
        byte g = (byte)(abgr >> 8);
        byte b = (byte)(abgr >> 16);
        return Color.FromRgb(r, g, b);
    }

    /// <summary>HIGHCONTRASTW.dwFlags 是否表示高对比模式开启。</summary>
    public static bool IsHighContrast(uint flags) => (flags & HCF_HIGHCONTRASTON) != 0;

    /// <summary>GetDoubleClickTime 的毫秒数 → TimeSpan；异常值按系统默认 500ms。</summary>
    public static TimeSpan DoubleClickTime(uint milliseconds) =>
        milliseconds == 0 ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>SM_CXDOUBLECLK（物理像素 = 逻辑像素，Windows 不缩放该指标）→ 双击距离；负数按 0。</summary>
    public static double DoubleClickDistance(int pixels) => pixels < 0 ? 0 : pixels;
}
