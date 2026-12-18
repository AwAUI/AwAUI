using System;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS / OpenHarmony 窗口系统材质、圆角偏好与 PC/平板标题栏三键避让区的纯逻辑换算（design/58，D98）。
/// </summary>
internal static class OhosWindowChromeLogic
{
    /// <summary>将跨平台 <see cref="WindowBackdrop"/> 映射为鸿蒙 <see cref="OhosWindowBackdrop"/>。</summary>
    public static OhosWindowBackdrop MapToOhosBackdrop(WindowBackdrop backdrop) => backdrop switch
    {
        WindowBackdrop.Auto => OhosWindowBackdrop.RegularGlass,
        WindowBackdrop.Mica => OhosWindowBackdrop.RegularGlass,
        WindowBackdrop.MicaAlt => OhosWindowBackdrop.ThickGlass,
        WindowBackdrop.Acrylic => OhosWindowBackdrop.ThinGlass,
        WindowBackdrop.Vibrancy => OhosWindowBackdrop.WindowEffect,
        WindowBackdrop.Glass => OhosWindowBackdrop.RegularGlass,
        _ => OhosWindowBackdrop.None,
    };

    /// <summary>
    /// 将跨平台 <see cref="WindowCornerPreference"/> 换算为鸿蒙逻辑像素圆角半径（<c>Window.setWindowCornerRadius</c>）：
    /// <see cref="WindowCornerPreference.Default"/> 在未覆盖过圆角时返回 -1（交由系统默认），若先前应用过自定义圆角则返回 0 以恢复默认；
    /// <see cref="WindowCornerPreference.None"/> 返回 0；<see cref="WindowCornerPreference.RoundSmall"/> 返回 8；
    /// <see cref="WindowCornerPreference.Round"/> 返回 16。
    /// </summary>
    public static double ResolveCornerRadiusDip(WindowCornerPreference preference, bool hasCustomCornerRadius = false) => preference switch
    {
        WindowCornerPreference.None => 0.0,
        WindowCornerPreference.RoundSmall => 8.0,
        WindowCornerPreference.Round => 16.0,
        _ => hasCustomCornerRadius ? 0.0 : -1.0,
    };

    /// <summary>
    /// 将鸿蒙 PC / 平板右上角系统三键避让矩形（<c>TitleButtonRect</c>）转换为跨平台 <see cref="WindowImpl.TitleBarInsets"/>。
    /// 非 <see cref="WindowDecorations.ExtendClientArea"/> 模式或无三键矩形时返回 <see cref="Thickness.Zero"/>。
    /// </summary>
    public static Thickness ComputeTitleBarInsets(WindowDecorations decorations, Rect titleButtonRect, Size clientSize)
    {
        if (decorations != WindowDecorations.ExtendClientArea)
            return Thickness.Zero;
        if (titleButtonRect.Width <= 0f || titleButtonRect.Height <= 0f)
            return Thickness.Zero;

        float top = Math.Max(0f, titleButtonRect.Y + titleButtonRect.Height);
        float right = clientSize.Width > 0f && titleButtonRect.X > 0f
            ? Math.Max(titleButtonRect.Width, clientSize.Width - titleButtonRect.X)
            : titleButtonRect.Width;
        return new Thickness(0f, top, Math.Max(0f, right), 0f);
    }
}
