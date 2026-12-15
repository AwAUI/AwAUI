using System;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// macOS 扩展客户区（<c>NSWindowStyleMaskFullSizeContentView</c>）与系统材质（<c>NSVisualEffectView</c>）的纯逻辑换算（design/58，D93）。
/// 放在 <c>Input/</c> 目录且仅依赖 <c>AwAUI.Platform</c>，可随 <c>AwAUI.Platform.UnitTests</c> 跨平台直接验证。
/// </summary>
internal static class MacWindowChromeLogic
{
    public const ulong StyleMaskTitled = 1UL << 0;
    public const ulong StyleMaskClosable = 1UL << 1;
    public const ulong StyleMaskMiniaturizable = 1UL << 2;
    public const ulong StyleMaskResizable = 1UL << 3;
    public const ulong StyleMaskNonactivatingPanel = 1UL << 7;
    public const ulong StyleMaskFullScreen = 1UL << 14;
    public const ulong StyleMaskFullSizeContentView = 1UL << 15;

    // NSVisualEffectMaterial（AppKit/NSVisualEffectView.h，macOS 10.14+）
    public const long MaterialSidebar = 7;
    public const long MaterialWindowBackground = 12;
    public const long MaterialHudWindow = 13;
    public const long MaterialUnderWindowBackground = 21;

    // NSVisualEffectBlendingMode / State
    public const long BlendingModeBehindWindow = 0;
    public const long StateFollowsWindowActiveState = 0;

    // NSViewAutoresizingMask
    public const ulong AutoresizingWidthAndHeight = 2UL | 16UL; // NSViewWidthSizable | NSViewHeightSizable

    // NSWindowTitleVisibility
    public const long TitleHidden = 1;

    // NSWindowButton
    public const long StandardButtonZoom = 2;

    /// <summary>按装饰模式、可缩放标志与可激活标志计算 <c>NSWindow.styleMask</c>。</summary>
    public static ulong ComputeStyleMask(WindowDecorations decorations, bool resizable, bool canActivate)
    {
        ulong mask = decorations switch
        {
            WindowDecorations.None => StyleMaskMiniaturizable | (resizable ? StyleMaskResizable : 0UL),
            WindowDecorations.ExtendClientArea => StyleMaskTitled | StyleMaskClosable | StyleMaskMiniaturizable
                | (resizable ? StyleMaskResizable : 0UL) | StyleMaskFullSizeContentView,
            _ => StyleMaskTitled | StyleMaskClosable | StyleMaskMiniaturizable | (resizable ? StyleMaskResizable : 0UL),
        };
        if (!canActivate) mask |= StyleMaskNonactivatingPanel;
        return mask;
    }

    /// <summary>将跨平台 <see cref="WindowBackdrop"/> 映射为 <c>NSVisualEffectMaterial</c> 枚举值；<see cref="WindowBackdrop.None"/> 返回 -1。</summary>
    public static long ResolveVisualEffectMaterial(WindowBackdrop backdrop) => backdrop switch
    {
        WindowBackdrop.Auto => MaterialWindowBackground,
        WindowBackdrop.Mica => MaterialWindowBackground,
        WindowBackdrop.MicaAlt => MaterialUnderWindowBackground,
        WindowBackdrop.Acrylic => MaterialHudWindow,
        WindowBackdrop.Vibrancy => MaterialSidebar,
        _ => -1L,
    };

    /// <summary>
    /// 计算扩展客户区下左上角原生交通灯与标题栏的安全内边距（逻辑像素）。
    /// 非扩展模式或全屏时返回 <see cref="Thickness.Zero"/>。
    /// </summary>
    public static Thickness ComputeTitleBarInsets(
        WindowDecorations decorations,
        bool isFullScreen,
        double windowHeight,
        double contentLayoutHeight,
        double zoomButtonMaxX)
    {
        if (decorations != WindowDecorations.ExtendClientArea || isFullScreen)
            return Thickness.Zero;

        double top = windowHeight > 0 && contentLayoutHeight >= 0
            ? Math.Max(0.0, windowHeight - contentLayoutHeight)
            : 28.0;
        double left = zoomButtonMaxX > 0 ? zoomButtonMaxX + 12.0 : 78.0;
        return new Thickness((float)left, (float)top, 0f, 0f);
    }

    /// <summary>
    /// 解析 macOS 系统偏好 <c>AppleActionOnDoubleClick</c>（桌面与程序坞 → 连按窗口标题栏）：
    /// <c>"Minimize"</c> 最小化、<c>"None"</c> 无操作，其余（<c>"Maximize"</c> / <c>"Fill"</c> / 未设置）执行缩放。
    /// </summary>
    public static MacTitleBarDoubleClickAction ResolveDoubleClickAction(string? preference)
    {
        if (string.IsNullOrWhiteSpace(preference)) return MacTitleBarDoubleClickAction.Maximize;
        ReadOnlySpan<char> span = preference.AsSpan().Trim();
        if (span.Equals("Minimize", StringComparison.OrdinalIgnoreCase)) return MacTitleBarDoubleClickAction.Minimize;
        if (span.Equals("None", StringComparison.OrdinalIgnoreCase)) return MacTitleBarDoubleClickAction.None;
        return MacTitleBarDoubleClickAction.Maximize;
    }
}

/// <summary>macOS 双击标题栏对应的系统行为偏好。</summary>
internal enum MacTitleBarDoubleClickAction
{
    Maximize = 0,
    Minimize = 1,
    None = 2,
}
