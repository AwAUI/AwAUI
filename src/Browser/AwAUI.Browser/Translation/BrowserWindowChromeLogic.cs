using System;
using System.Globalization;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// 浏览器 / PWA 宿主窗口外观定制的纯逻辑换算（design/58，D99）：
/// <see cref="WindowTheme"/> → CSS <c>color-scheme</c>、<see cref="WindowImpl.TitleBarColor"/> → <c>&lt;meta name="theme-color"&gt;</c>、
/// PWA <c>navigator.windowControlsOverlay</c> → <see cref="WindowImpl.TitleBarInsets"/>。
/// </summary>
internal static class BrowserWindowChromeLogic
{
    /// <summary>将 <see cref="WindowTheme"/> 映射为 CSS <c>document.documentElement.style.colorScheme</c> 值。</summary>
    public static string ResolveColorScheme(WindowTheme theme) => theme switch
    {
        WindowTheme.Light => "light",
        WindowTheme.Dark => "dark",
        _ => "",
    };

    /// <summary>将 <see cref="Color"/> 编码为 <c>&lt;meta name="theme-color"&gt;</c> 使用的 <c>#rrggbb</c>；<c>null</c> 或透明色返回 <c>null</c>。</summary>
    public static string? FormatThemeColor(Color? color)
    {
        if (color is not { } c || c.IsTransparent) return null;
        int r = Math.Clamp((int)Math.Round(c.R * 255f), 0, 255);
        int g = Math.Clamp((int)Math.Round(c.G * 255f), 0, 255);
        int b = Math.Clamp((int)Math.Round(c.B * 255f), 0, 255);
        return string.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", r, g, b);
    }

    /// <summary>
    /// 将 PWA <c>navigator.windowControlsOverlay.getTitlebarAreaRect()</c> 转换为跨平台 <see cref="WindowImpl.TitleBarInsets"/>：
    /// 左侧未覆盖区域（如 macOS 红绿灯）映射为 <see cref="Thickness.Left"/>，右侧未覆盖区域（如 Windows 三键）映射为 <see cref="Thickness.Right"/>，
    /// 标题栏高度映射为 <see cref="Thickness.Top"/>。
    /// </summary>
    public static Thickness ComputePwaTitleBarInsets(
        bool visible,
        double viewportWidth,
        double rectX,
        double rectY,
        double rectWidth,
        double rectHeight)
    {
        if (!visible || rectWidth <= 0 || rectHeight <= 0 || viewportWidth <= 0)
            return Thickness.Zero;

        float left = (float)Math.Max(0.0, rectX);
        float top = (float)Math.Max(0.0, rectY + rectHeight);
        float right = (float)Math.Max(0.0, viewportWidth - (rectX + rectWidth));
        return new Thickness(left, top, right, 0f);
    }
}
