using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Wayland;

/// <summary>Wayland 合成器背景模糊协议通道（design/58，D97）。</summary>
internal enum WaylandBlurProtocol
{
    None = 0,
    /// <summary>标准 Wayland 协议 <c>ext_background_effect_manager_v1</c>（KWin 6.7+ / Hyprland / Mutter / COSMIC）。</summary>
    ExtBackgroundEffectV1 = 1,
    /// <summary>KDE KWin 兼容协议 <c>org_kde_kwin_blur_manager</c>（KDE Plasma 5 / 6.0–6.6）。</summary>
    KdeKwinBlur = 2,
}

/// <summary>
/// Wayland 背景模糊协议选择、服务端/客户端装饰协商回退（GNOME Mutter 无 SSD）与 CSD 外阴影窗口几何纯逻辑（design/58，D97）。
/// </summary>
internal static class WaylandWindowChromeLogic
{
    public const uint ExtBackgroundEffectCapabilityBlur = 1u << 0;
    public const uint DecorationModeClientSide = 1u;
    public const uint DecorationModeServerSide = 2u;

    /// <summary>按优先级选择 Wayland 背景模糊协议：<c>ext-background-effect-v1</c> 优先，回退 <c>org_kde_kwin_blur_manager</c>。</summary>
    public static WaylandBlurProtocol ResolveBlurProtocol(
        WindowBackdrop backdrop,
        bool hasExtBackgroundEffectBlur,
        bool hasKdeKwinBlur)
    {
        if (backdrop == WindowBackdrop.None)
            return WaylandBlurProtocol.None;
        if (hasExtBackgroundEffectBlur)
            return WaylandBlurProtocol.ExtBackgroundEffectV1;
        if (hasKdeKwinBlur)
            return WaylandBlurProtocol.KdeKwinBlur;
        return WaylandBlurProtocol.None;
    }

    /// <summary>
    /// 判定当前窗口实际是否处于客户端自绘装饰（CSD）：
    /// 请求 <see cref="WindowDecorations.None"/> / <see cref="WindowDecorations.ExtendClientArea"/> 始终为 true；
    /// 请求 <see cref="WindowDecorations.System"/> 时，若合成器未通告 <c>zxdg_decoration_manager_v1</c>（如 GNOME Mutter）
    /// 或在 <c>configure</c> 事件中返回 <c>CLIENT_SIDE (1)</c>，均返回 true，以便应用渲染回退标题栏。
    /// </summary>
    public static bool ResolveUsesClientSideDecorations(
        WindowDecorations requested,
        bool hasDecorationManager,
        uint configuredMode)
    {
        if (requested != WindowDecorations.System)
            return true;
        if (!hasDecorationManager)
            return true;
        return configuredMode == DecorationModeClientSide;
    }

    /// <summary>以像素中心采样，合并相同跨度的相邻行。只遍历圆角，避开中间的整块矩形。</summary>
    public static IEnumerable<PixelRect> RoundedRegion(PixelRect bounds, int radius)
    {
        if (bounds.IsEmpty) yield break;
        int r = Math.Clamp(radius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        int start = 0, inset = 0;
        for (int y = 0; y <= r; y++)
        {
            double dy = r - y - 0.5;
            int x = y == r ? 0 : (int)Math.Round(r - Math.Sqrt((double)r * r - dy * dy));
            if (inset == x) continue;
            if (y > start)
            {
                int width = bounds.Width - inset * 2;
                yield return new PixelRect(bounds.X + inset, bounds.Y + start, width, y - start);
                yield return new PixelRect(bounds.X + inset, bounds.Bottom - y, width, y - start);
            }
            inset = x;
            start = y;
        }
        if (bounds.Height > start * 2)
            yield return new PixelRect(bounds.X, bounds.Y + start, bounds.Width, bounds.Height - start * 2);
    }

    /// <summary>计算扣除 CSD 外阴影内边距后的 <c>xdg_surface.set_window_geometry</c> 逻辑矩形。</summary>
    public static (int X, int Y, int Width, int Height) ComputeWindowGeometry(Size clientSize, Thickness shadowInsets)
    {
        int left = Math.Max(0, (int)Math.Round(shadowInsets.Left));
        int top = Math.Max(0, (int)Math.Round(shadowInsets.Top));
        int right = Math.Max(0, (int)Math.Round(shadowInsets.Right));
        int bottom = Math.Max(0, (int)Math.Round(shadowInsets.Bottom));
        int totalW = Math.Max(1, (int)Math.Round(clientSize.Width));
        int totalH = Math.Max(1, (int)Math.Round(clientSize.Height));
        int w = Math.Max(1, totalW - left - right);
        int h = Math.Max(1, totalH - top - bottom);
        return (left, top, w, h);
    }
}
