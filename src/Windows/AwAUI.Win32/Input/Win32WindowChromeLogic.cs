using System;
using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>
/// Win32 扩展客户区、非客户区命中测试与 DWM 系统背景材质的纯逻辑换算（design/58，D92）。
/// 放在 <c>Input/</c> 目录且仅依赖 <c>AwAUI.Platform</c>，可随 <c>AwAUI.Platform.UnitTests</c> 跨平台直接验证。
/// </summary>
internal static class Win32WindowChromeLogic
{
    public const uint WsOverlapped = 0x00000000;
    public const uint WsPopup = 0x80000000;
    public const uint WsClipChildren = 0x02000000;
    public const uint WsCaption = 0x00C00000;
    public const uint WsSysMenu = 0x00080000;
    public const uint WsThickFrame = 0x00040000;
    public const uint WsMinimizeBox = 0x00020000;
    public const uint WsMaximizeBox = 0x00010000;
    public const uint WsOverlappedWindow = WsOverlapped | WsCaption | WsSysMenu | WsThickFrame | WsMinimizeBox | WsMaximizeBox;

    public const int DwmSbtAuto = 0;
    public const int DwmSbtNone = 1;
    public const int DwmSbtMainWindow = 2;
    public const int DwmSbtTransientWindow = 3;
    public const int DwmSbtTabbedWindow = 4;

    public const int HtNowhere = 0;
    public const int HtClient = 1;
    public const int HtCaption = 2;
    public const int HtSysMenu = 3;
    public const int HtMinButton = 8;
    public const int HtMaxButton = 9;
    public const int HtLeft = 10;
    public const int HtRight = 11;
    public const int HtTop = 12;
    public const int HtTopLeft = 13;
    public const int HtTopRight = 14;
    public const int HtBottom = 15;
    public const int HtBottomLeft = 16;
    public const int HtBottomRight = 17;
    public const int HtClose = 20;

    /// <summary>按装饰模式与可缩放标志计算 Win32 顶层窗口基础样式。</summary>
    public static uint ComputeWindowStyle(WindowDecorations decorations, bool resizable)
    {
        uint baseStyle = decorations == WindowDecorations.None
            ? WsPopup
            : resizable
                ? WsOverlappedWindow
                : WsOverlappedWindow & ~(WsThickFrame | WsMaximizeBox);
        return baseStyle | WsClipChildren;
    }

    /// <summary>将跨平台 <see cref="WindowBackdrop"/> 映射到 Windows 11 <c>DWMWA_SYSTEMBACKDROP_TYPE</c> 值。</summary>
    public static int ResolveSystemBackdropType(WindowBackdrop backdrop) => backdrop switch
    {
        WindowBackdrop.Auto => DwmSbtAuto,
        WindowBackdrop.Mica => DwmSbtMainWindow,
        WindowBackdrop.MicaAlt => DwmSbtTabbedWindow,
        WindowBackdrop.Acrylic => DwmSbtTransientWindow,
        WindowBackdrop.Vibrancy => DwmSbtTransientWindow,
        _ => DwmSbtNone,
    };

    /// <summary>计算 DWM 玻璃/材质扩展边距（启用透明或材质时全窗 -1；纯扩展客户区取顶边 1px 保留原生阴影；其余全 0）。</summary>
    public static (int Left, int Right, int Top, int Bottom) ResolveFrameMargins(
        bool extendedClientArea,
        bool transparentBackground,
        WindowBackdrop backdrop)
    {
        if (transparentBackground || backdrop != WindowBackdrop.None)
            return (-1, -1, -1, -1);
        if (extendedClientArea)
            return (0, 0, 1, 0);
        return (0, 0, 0, 0);
    }

    /// <summary>将 <see cref="WindowHitTestKind"/> 映射为 Win32 <c>WM_NCHITTEST</c> 返回码（<c>Default</c> 返回 0）。</summary>
    public static int MapHitTestKind(WindowHitTestKind kind) => kind switch
    {
        WindowHitTestKind.Client => HtClient,
        WindowHitTestKind.Caption => HtCaption,
        WindowHitTestKind.SystemMenu => HtSysMenu,
        WindowHitTestKind.MinimizeButton => HtMinButton,
        WindowHitTestKind.MaximizeButton => HtMaxButton,
        WindowHitTestKind.CloseButton => HtClose,
        WindowHitTestKind.ResizeWest => HtLeft,
        WindowHitTestKind.ResizeEast => HtRight,
        WindowHitTestKind.ResizeNorth => HtTop,
        WindowHitTestKind.ResizeNorthWest => HtTopLeft,
        WindowHitTestKind.ResizeNorthEast => HtTopRight,
        WindowHitTestKind.ResizeSouth => HtBottom,
        WindowHitTestKind.ResizeSouthWest => HtBottomLeft,
        WindowHitTestKind.ResizeSouthEast => HtBottomRight,
        _ => HtNowhere,
    };

    /// <summary>是否为需要拦截经典按钮重绘并保留原生悬停交互（含 Win11 Snap Layouts）的标题栏系统按钮命中码。</summary>
    public static bool IsCaptionButtonHit(int hitTest) =>
        hitTest is HtMinButton or HtMaxButton or HtClose;

    /// <summary>
    /// 计算扩展客户区在非最大化/非全屏态下的顶部可见边框留白（物理像素，参考 WinUI 3 <c>topBorderVisibleHeight</c>）：
    /// Windows 10（Build &lt; 22000）无系统材质时保留 1px 供 DWM 绘制顶部焦点/强调色边线；
    /// Windows 11（DWM 合成器自动在圆角外框绘制 1px 边）、最大化、全屏或启用系统材质时返回 0。
    /// </summary>
    public static int ComputeNormalTopBorderInset(bool isWindows11, bool isMaximized, bool isFullScreen, WindowBackdrop backdrop) =>
        (!isWindows11 && !isMaximized && !isFullScreen && backdrop == WindowBackdrop.None) ? 1 : 0;

    /// <summary>
    /// 扩展客户区窗口最大化时修正 <c>WM_NCCALCSIZE</c> 矩形：向内扣除 Windows 最大化外扩的系统帧厚度，
    /// 防止自绘标题栏四边被裁出显示器工作区。
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom) ComputeMaximizedClientRect(
        int proposedLeft,
        int proposedTop,
        int proposedRight,
        int proposedBottom,
        int frameX,
        int frameY)
    {
        int insetX = Math.Max(0, frameX);
        int insetY = Math.Max(0, frameY);
        int left = proposedLeft + insetX;
        int right = proposedRight - insetX;
        int top = proposedTop + insetY;
        int bottom = proposedBottom - insetY;
        if (right < left) left = right = proposedLeft + (proposedRight - proposedLeft) / 2;
        if (bottom < top) top = bottom = proposedTop + (proposedBottom - proposedTop) / 2;
        return (left, top, right, bottom);
    }

    /// <summary>
    /// 计算扩展客户区外缘的原生缩放命中码（非最大化且可缩放时有效）；点不在边缘时返回 0。
    /// </summary>
    public static int ComputeResizeBorderHit(
        int screenX,
        int screenY,
        int winLeft,
        int winTop,
        int winRight,
        int winBottom,
        int borderX,
        int borderY,
        int topBorderY)
    {
        if (screenX < winLeft || screenX >= winRight || screenY < winTop || screenY >= winBottom)
            return HtNowhere;

        int bx = Math.Max(1, borderX);
        int by = Math.Max(1, borderY);
        int tby = Math.Max(1, topBorderY);

        bool left = screenX < winLeft + bx;
        bool right = screenX >= winRight - bx;
        bool top = screenY < winTop + tby;
        bool bottom = screenY >= winBottom - by;

        if (top && left) return HtTopLeft;
        if (top && right) return HtTopRight;
        if (bottom && left) return HtBottomLeft;
        if (bottom && right) return HtBottomRight;
        if (left) return HtLeft;
        if (right) return HtRight;
        if (top) return HtTop;
        if (bottom) return HtBottom;
        return HtNowhere;
    }

    /// <summary>
    /// 解析 <c>WM_NCHITTEST</c> 最终命中码。返回 0 表示应交还 <c>DefWindowProcW</c> 默认处理。
    /// </summary>
    public static int ResolveNonClientHitTest(
        int screenX,
        int screenY,
        int winLeft,
        int winTop,
        int winRight,
        int winBottom,
        Point clientLogicalPoint,
        WindowDecorations decorations,
        bool resizable,
        bool isMaximized,
        int borderX,
        int borderY,
        int topBorderY,
        Func<Point, WindowHitTestKind>? callback)
    {
        WindowHitTestKind userKind = callback is not null ? callback(clientLogicalPoint) : WindowHitTestKind.Default;

        // 显式指定的缩放方向优先级最高（例如无边框自定义缩放柄）
        if (userKind >= WindowHitTestKind.ResizeWest)
            return resizable && !isMaximized ? MapHitTestKind(userKind) : HtClient;

        // 扩展客户区模式：未最大化且可缩放时，先识别窗口外缘原生缩放边框
        if (decorations == WindowDecorations.ExtendClientArea && resizable && !isMaximized)
        {
            int borderHit = ComputeResizeBorderHit(screenX, screenY, winLeft, winTop, winRight, winBottom, borderX, borderY, topBorderY);
            if (borderHit != HtNowhere)
                return borderHit;
        }

        if (userKind != WindowHitTestKind.Default)
            return MapHitTestKind(userKind);

        // 扩展客户区模式未命中特殊区域时默认回落为普通客户区；System 模式交还 DefWindowProcW
        return decorations == WindowDecorations.ExtendClientArea ? HtClient : HtNowhere;
    }
}
