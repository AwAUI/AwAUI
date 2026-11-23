using System;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>Win32 平台设置值的纯逻辑：强调色字节序、高对比标志、双击参数。</summary>
public class Win32DesktopSettingsTests
{
    [Fact]
    public void Dwm_colorization_color_is_argb_and_opaque()
    {
        var color = Win32SettingsLogic.FromDwmColorizationColor(0xFF0080C0);
        Assert.Equal(0x00 / 255f, color.R);
        Assert.Equal(0x80 / 255f, color.G);
        Assert.Equal(0xC0 / 255f, color.B);
        Assert.Equal(1f, color.A);
    }

    [Fact]
    public void Registry_accent_color_is_abgr()
    {
        // 0xAABBGGRR：红在最低字节
        var color = Win32SettingsLogic.FromAccentRegistry(0xFF0080C0);
        Assert.Equal(0xC0 / 255f, color.R);
        Assert.Equal(0x80 / 255f, color.G);
        Assert.Equal(0x00 / 255f, color.B);
        Assert.Equal(1f, color.A);
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u, true)]
    [InlineData(2u, false)]
    [InlineData(0x81u, true)]
    public void High_contrast_flag_is_bit_zero(uint flags, bool expected)
    {
        Assert.Equal(expected, Win32SettingsLogic.IsHighContrast(flags));
    }

    [Fact]
    public void Double_click_time_uses_system_value_and_falls_back_to_500ms()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), Win32SettingsLogic.DoubleClickTime(250));
        Assert.Equal(TimeSpan.FromMilliseconds(900), Win32SettingsLogic.DoubleClickTime(900));
        Assert.Equal(TimeSpan.FromMilliseconds(500), Win32SettingsLogic.DoubleClickTime(0));
    }

    [Theory]
    [InlineData(4, 4.0)]
    [InlineData(0, 0.0)]
    [InlineData(-3, 0.0)]
    public void Double_click_distance_is_clamped(int pixels, double expected)
    {
        Assert.Equal(expected, Win32SettingsLogic.DoubleClickDistance(pixels));
    }
}
