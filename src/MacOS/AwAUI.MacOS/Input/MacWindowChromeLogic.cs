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

    // NSTitlebarSeparatorStyle（macOS 11+）
    public const long TitlebarSeparatorAutomatic = 0;
    public const long TitlebarSeparatorNone = 1;

    // NSGlassEffectViewStyle（macOS 26 Tahoe+）
    public const long GlassEffectStyleRegular = 0;

    // NSWindowButton
    public const long StandardButtonZoom = 2;

    // NSWindowSharingType（AppKit/NSWindow.h）
    public const ulong SharingNone = 0;
    public const ulong SharingReadOnly = 1;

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

    /// <summary>将跨平台录屏排除开关映射为 AppKit <c>NSWindowSharingType</c>（<c>NSWindowSharingNone</c> / <c>NSWindowSharingReadOnly</c>）。</summary>
    public static ulong ResolveSharingType(bool excludeFromCapture) =>
        excludeFromCapture ? SharingNone : SharingReadOnly;

    /// <summary>将跨平台 <see cref="WindowBackdrop"/> 映射为 <c>NSVisualEffectMaterial</c> 枚举值；<see cref="WindowBackdrop.None"/> 返回 -1。</summary>
    public static long ResolveVisualEffectMaterial(WindowBackdrop backdrop) => backdrop switch
    {
        WindowBackdrop.Auto => MaterialWindowBackground,
        WindowBackdrop.Mica => MaterialWindowBackground,
        WindowBackdrop.MicaAlt => MaterialUnderWindowBackground,
        WindowBackdrop.Acrylic => MaterialHudWindow,
        WindowBackdrop.Vibrancy => MaterialSidebar,
        WindowBackdrop.Glass => MaterialWindowBackground,
        _ => -1L,
    };

    /// <summary>
    /// 选择 macOS 背景材质宿主实现（design/58，D96）：
    /// macOS 26 Tahoe（<c>NSGlassEffectView</c> 可用）下 <see cref="WindowBackdrop.Glass"/> 与 <see cref="WindowBackdrop.Auto"/> 启用原生液态玻璃；
    /// 传统毛玻璃（<see cref="WindowBackdrop.Mica"/> / <see cref="WindowBackdrop.MicaAlt"/> / <see cref="WindowBackdrop.Acrylic"/> / <see cref="WindowBackdrop.Vibrancy"/>）及旧版 macOS 使用 <c>NSVisualEffectView</c>。
    /// </summary>
    public static MacBackdropKind ResolveBackdropKind(WindowBackdrop backdrop, bool supportsLiquidGlass) => backdrop switch
    {
        WindowBackdrop.None => MacBackdropKind.None,
        WindowBackdrop.Glass or WindowBackdrop.Auto when supportsLiquidGlass => MacBackdropKind.LiquidGlass,
        _ => MacBackdropKind.VisualEffect,
    };

    /// <summary>将 <see cref="WindowCornerPreference"/> 换算为 macOS 无边框 / 液态玻璃圆角半径（逻辑像素；-1 表示交由系统默认）。</summary>
    public static double ResolveCornerRadius(WindowCornerPreference preference, bool forLiquidGlass) => preference switch
    {
        WindowCornerPreference.None => 0.0,
        WindowCornerPreference.RoundSmall => 6.0,
        WindowCornerPreference.Round => forLiquidGlass ? 16.0 : 12.0,
        _ => forLiquidGlass ? 16.0 : -1.0,
    };

    /// <summary>当前窗口是否支持运行时覆写圆角偏好（无边框窗口或当前已启用液态玻璃 <c>NSGlassEffectView</c>）。</summary>
    public static bool SupportsCornerPreference(WindowDecorations decorations, bool hasGlassEffectView) =>
        decorations == WindowDecorations.None || hasGlassEffectView;

    /// <summary>扩展客户区模式下在 macOS 11+ 移除标题栏底部细分割线。</summary>
    public static long ResolveTitlebarSeparatorStyle(WindowDecorations decorations) =>
        decorations == WindowDecorations.ExtendClientArea ? TitlebarSeparatorNone : TitlebarSeparatorAutomatic;

    /// <summary>将跨平台 <see cref="WindowTheme"/> 映射为 AppKit <c>NSAppearanceName</c>；<see cref="WindowTheme.System"/> 返回 <c>null</c> 以恢复跟随系统。</summary>
    public static string? ResolveAppearanceName(WindowTheme theme) => theme switch
    {
        WindowTheme.Light => "NSAppearanceNameAqua",
        WindowTheme.Dark => "NSAppearanceNameDarkAqua",
        _ => null,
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

    /// <summary>
    /// 捕获并清空窗口持有的 <c>alloc/init</c> 原生句柄（<c>NSWindow</c>、<c>AwAUIView</c>、<c>AwAUIWindowDelegate</c>），
    /// 并经 <paramref name="post"/> 推迟到下一轮主线程事件循环执行 <paramref name="release"/>，
    /// 避免在 <c>windowWillClose:</c> 回调栈内同步销毁正在收尾的窗口或委托。重复调用幂等。
    /// </summary>
    public static bool ScheduleDeferredRelease(
        ref IntPtr window,
        ref IntPtr view,
        ref IntPtr windowDelegate,
        Action<Action> post,
        Action<IntPtr, IntPtr, IntPtr> release)
    {
        var w = window;
        var v = view;
        var d = windowDelegate;
        window = IntPtr.Zero;
        view = IntPtr.Zero;
        windowDelegate = IntPtr.Zero;
        if (w == IntPtr.Zero && v == IntPtr.Zero && d == IntPtr.Zero) return false;
        post(() => release(w, v, d));
        return true;
    }
}

/// <summary>macOS 双击标题栏对应的系统行为偏好。</summary>
internal enum MacTitleBarDoubleClickAction
{
    Maximize = 0,
    Minimize = 1,
    None = 2,
}

/// <summary>macOS 背景材质视图宿主类别。</summary>
internal enum MacBackdropKind
{
    None = 0,
    VisualEffect = 1,
    LiquidGlass = 2,
}
