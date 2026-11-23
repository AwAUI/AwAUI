using System;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// XSETTINGS 到 <see cref="PlatformSettings"/> 的映射（高对比主题、双击参数、强调色）与
/// 所有者窗口的居中几何。原生部分（选择所有者、WM_TRANSIENT_FOR）只能在 Linux 上运行。
/// </summary>
public class X11DesktopSettingsTests
{
    [Theory]
    [InlineData("HighContrast", true)]
    [InlineData("HighContrastInverse", true)]
    [InlineData("Breeze-HighContrast", true)]
    [InlineData("ForcedColors", true)]
    [InlineData("Adwaita", false)]
    [InlineData("Adwaita-dark", false)]
    [InlineData(null, false)]
    public void High_contrast_themes_are_detected(string? theme, bool expected) =>
        Assert.Equal(expected, XSettingsSemantics.IsHighContrastTheme(theme));

    [Theory]
    [InlineData(null, 500)]
    [InlineData(250, 250)]
    [InlineData(0, 500)]
    [InlineData(100000, XSettingsSemantics.MaxDoubleClickTimeMs)]
    public void Double_click_time_is_clamped(int? milliseconds, int expectedMs) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), XSettingsSemantics.DoubleClickTime(milliseconds));

    [Theory]
    [InlineData(null, 1.0, 4.0)]
    [InlineData(10, 2.0, 5.0)]
    [InlineData(-5, 1.0, 0.0)]
    [InlineData(1000, 2.0, XSettingsSemantics.MaxDoubleClickDistancePx / 2.0)]
    [InlineData(8, 0, 8.0)]
    public void Double_click_distance_is_scaled_and_clamped(int? pixels, double scale, double expected) =>
        Assert.Equal(expected, XSettingsSemantics.DoubleClickDistance(pixels, scale), 3);

    [Fact]
    public void Accent_color_comes_from_a_color_value_or_a_hex_string()
    {
        var color = new XSettingColor(0xFF00, 0x8000, 0x0000, 0xFFFF);
        Assert.True(XSettingsSemantics.TryGetAccentColor(XSettingValue.FromColor(color), out var parsed));
        Assert.Equal(0xFF, (int)Math.Round(parsed.R * 255));
        Assert.Equal(0x80, (int)Math.Round(parsed.G * 255));
        Assert.Equal(0, (int)Math.Round(parsed.B * 255));

        Assert.True(XSettingsSemantics.TryGetAccentColor(XSettingValue.FromString("#336699"), out parsed));
        Assert.Equal("#336699ff", parsed.ToString());

        Assert.False(XSettingsSemantics.TryGetAccentColor(XSettingValue.FromString("not a color"), out _));
        Assert.False(XSettingsSemantics.TryGetAccentColor(XSettingValue.FromInteger(1), out _));
    }
}

/// <summary>首次位置：CenterOwner 以所有者边界为基准，缺少所有者时退回工作区居中。</summary>
public class X11OwnerGeometryTests
{
    [Fact]
    public void Center_owner_centers_over_the_owner_bounds()
    {
        var options = new WindowOptions
        {
            Size = new Size(200, 100),
            StartupLocation = WindowStartupLocation.CenterOwner,
        };
        var owner = new Rect(100, 50, 800, 600);
        Assert.Equal(new Point(400, 300), X11WindowGeometry.ResolveStartupPosition(options, null, owner));
    }

    [Fact]
    public void Center_owner_without_bounds_falls_back_to_the_work_area()
    {
        var screen = new Screen("s", new Rect(0, 0, 1000, 800), new Rect(0, 0, 1000, 700), 1, isPrimary: true);
        var options = new WindowOptions
        {
            Size = new Size(200, 100),
            StartupLocation = WindowStartupLocation.CenterOwner,
        };
        Assert.Equal(new Point(400, 300), X11WindowGeometry.ResolveStartupPosition(options, screen, null));
        Assert.Equal(new Point(400, 300), X11WindowGeometry.ResolveStartupPosition(options, screen));
    }

    [Fact]
    public void Explicit_position_still_wins_in_manual_mode()
    {
        var options = new WindowOptions
        {
            Size = new Size(200, 100),
            Position = new Point(10, 20),
            StartupLocation = WindowStartupLocation.Manual,
        };
        Assert.Equal(new Point(10, 20), X11WindowGeometry.ResolveStartupPosition(options, null, new Rect(0, 0, 500, 500)));
    }
}
