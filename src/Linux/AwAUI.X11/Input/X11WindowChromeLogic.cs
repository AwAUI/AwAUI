using System;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary>
/// X11 窗口主题覆写（<c>_GTK_THEME_VARIANT</c>）、背景模糊材质（<c>_KDE_NET_WM_BLUR_BEHIND_REGION</c>）与
/// CSD 阴影边距（<c>_GTK_FRAME_EXTENTS</c>）的纯逻辑换算（design/58，D97）。
/// 位于 <c>Input/</c> 目录且仅依赖 <c>AwAUI.Platform</c>，随 <c>AwAUI.Platform.UnitTests</c> 跨平台验证。
/// </summary>
internal static class X11WindowChromeLogic
{
    /// <summary>将 <see cref="WindowTheme"/> 映射为 <c>_GTK_THEME_VARIANT</c> 字符串；<see cref="WindowTheme.System"/> 返回 <c>null</c>（删除属性以跟随桌面）。</summary>
    public static string? ResolveGtkThemeVariant(WindowTheme theme) => theme switch
    {
        WindowTheme.Light => "light",
        WindowTheme.Dark => "dark",
        _ => null,
    };

    /// <summary>是否需要向 X11 申请 32 位 ARGB 视觉（透明背景或系统背景模糊材质均要求 ARGB 合成）。</summary>
    public static bool RequiresArgbVisual(bool transparentBackground, WindowBackdrop backdrop) =>
        transparentBackground || backdrop != WindowBackdrop.None;

    /// <summary>判断是否可启用 X11 合成器背景模糊（需存在合成管理器且当前窗口使用 32 位 ARGB 视觉）。</summary>
    public static bool ShouldEnableBlurBehind(WindowBackdrop backdrop, bool hasCompositor, bool hasArgbVisual) =>
        backdrop != WindowBackdrop.None && hasCompositor && hasArgbVisual;

    /// <summary>将逻辑像素 CSD 阴影内边距换算为 <c>_GTK_FRAME_EXTENTS</c> 物理像素四元组（left, right, top, bottom）。</summary>
    public static (long Left, long Right, long Top, long Bottom) ComputeGtkFrameExtents(Thickness shadowInsets, double scale)
    {
        double s = scale > 0 ? scale : 1.0;
        long left = Math.Max(0L, (long)Math.Round(shadowInsets.Left * s));
        long right = Math.Max(0L, (long)Math.Round(shadowInsets.Right * s));
        long top = Math.Max(0L, (long)Math.Round(shadowInsets.Top * s));
        long bottom = Math.Max(0L, (long)Math.Round(shadowInsets.Bottom * s));
        return (left, right, top, bottom);
    }

    /// <summary>判断是否支持 X11 窗口主题覆写（需存在 <c>_GTK_THEME_VARIANT</c> 原子）。</summary>
    public static bool SupportsThemeOverride(ulong gtkThemeVariantAtom) => gtkThemeVariantAtom != 0;

    /// <summary>缩放变化且当前存在非零 CSD 阴影内边距时，需要重新下发 <c>_GTK_FRAME_EXTENTS</c>。</summary>
    public static bool ShouldRefreshGtkFrameExtents(Thickness shadowInsets, double appliedScale, double currentScale) =>
        !shadowInsets.IsZero && Math.Abs(currentScale - appliedScale) > 1e-6;
}
