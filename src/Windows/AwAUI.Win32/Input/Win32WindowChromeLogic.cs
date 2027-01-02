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

    public const int DwmWcpDefault = 0;
    public const int DwmWcpDoNotRound = 1;
    public const int DwmWcpRound = 2;
    public const int DwmWcpRoundSmall = 3;

    public const uint DwmColorNone = 0xFFFFFFFE;
    public const uint DwmColorDefault = 0xFFFFFFFF;

    // SetWindowDisplayAffinity（winuser.h；WDA_EXCLUDEFROMCAPTURE 需 Windows 10 2004 / Build 19041+）
    public const uint WdaNone = 0x00000000;
    public const uint WdaExcludeFromCapture = 0x00000011;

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

    public const uint WmNcCalcSize = 0x0083;
    public const uint WmNcHitTest = 0x0084;
    public const uint WmNcMouseMove = 0x00A0;
    public const uint WmNcLButtonDown = 0x00A1;
    public const uint WmNcLButtonUp = 0x00A2;
    public const uint WmNcLButtonDblClk = 0x00A3;
    public const uint WmNcMouseHover = 0x02A0;
    public const uint WmNcMouseLeave = 0x02A2;
    public const uint ScSize = 0xF000;
    public const uint ScKeyMenu = 0xF100;

    /// <summary>
    /// 判断是否应拦截 <c>WM_SYSCOMMAND</c> 中的 <c>SC_KEYMENU</c>：
    /// 无原生 Win32 菜单栏时，单按并松开 Alt（<c>lParam == 0</c>）会在带有 <c>WS_SYSMENU</c> 的窗口上
    /// 静默进入系统菜单循环（<c>WM_ENTERMENULOOP</c>）并吞掉输入框接下来的首个字符（#262）。
    /// 拦截 <c>lParam == 0</c> 可杜绝该问题，同时保留 <c>Alt+Space</c>（<c>lParam == ' '</c>）、
    /// <c>Alt+F4</c>（<c>SC_CLOSE</c>）、原生菜单栏助记键与任务栏最小化/还原。
    /// </summary>
    public static bool ShouldSuppressSysCommandKeyMenu(uint wParam, IntPtr lParam, bool hasNativeMenuBar) =>
        !hasNativeMenuBar && (wParam & 0xFFF0u) == ScKeyMenu && lParam == IntPtr.Zero;

    public const uint TmeHover = 0x00000001;
    public const uint TmeLeave = 0x00000002;
    public const uint TmeNonClient = 0x00000010;
    public const uint TmeQuery = 0x40000000;
    public const uint HoverDefault = 0xFFFFFFFF;

    /// <summary>
    /// 按装饰模式与可缩放标志计算 Win32 顶层窗口基础样式。
    /// 无边框窗口带 <c>WS_MINIMIZEBOX</c> 与 <c>WS_SYSMENU</c>：没有标题栏时它们不绘制任何按钮，但点击任务栏图标最小化前台窗口需要二者。
    /// Windows 11 实测只看前者；据 AIDotNet/Octopus#265、#483 的反馈推断，Windows 10 还会从系统菜单读取「最小化」项，
    /// 而没有 <c>WS_SYSMENU</c> 时 <c>GetSystemMenu</c> 返回空。
    /// </summary>
    public static uint ComputeWindowStyle(WindowDecorations decorations, bool resizable)
    {
        uint baseStyle = decorations == WindowDecorations.None
            ? WsPopup | WsMinimizeBox | WsSysMenu
            : resizable
                ? WsOverlappedWindow
                : WsOverlappedWindow & ~(WsThickFrame | WsMaximizeBox);
        return baseStyle | WsClipChildren;
    }

    /// <summary>将跨平台录屏排除开关映射为 Win32 <c>SetWindowDisplayAffinity</c> 亲和性常量。</summary>
    public static uint ResolveDisplayAffinity(bool excludeFromCapture) =>
        excludeFromCapture ? WdaExcludeFromCapture : WdaNone;

    /// <summary>
    /// 判定 Win32 <c>SetWindowDisplayAffinity</c> 生效后，修复 DWM 客户区原点错位（#315）的客户区尺寸轻推时机。
    /// 窗口可见、非最小化且不处于绘制/尺寸/拖拽重入时立即同步轻推；处于 <c>WM_PAINT</c> / <c>WM_SIZE</c> 重入时投递到当前消息之后；
    /// 处于隐藏、最小化、空客户区或交互式移动/缩放模态循环中时挂起，待重新可见/还原/结束拖拽后再触发。
    /// </summary>
    public static Win32DisplayAffinityNudgeAction ResolveDisplayAffinityNudgeAction(
        bool isClosed,
        bool hasHandle,
        bool isVisible,
        bool isWindowVisible,
        bool isMinimized,
        bool hasNonEmptyClientArea,
        bool isInPaint,
        bool isInSizeMessage,
        bool isInInteractiveResize)
    {
        if (isClosed || !hasHandle)
            return Win32DisplayAffinityNudgeAction.None;
        if (!isVisible || !isWindowVisible || isMinimized || !hasNonEmptyClientArea || isInInteractiveResize)
            return Win32DisplayAffinityNudgeAction.DeferUntilVisible;
        if (isInPaint || isInSizeMessage)
            return Win32DisplayAffinityNudgeAction.PostNow;
        return Win32DisplayAffinityNudgeAction.NudgeNow;
    }

    /// <summary>
    /// 计算 Win32 <c>SetWindowDisplayAffinity</c> 后用于触发 DWM 重算客户区原点的临时窗口尺寸候选（#315 / #346）：
    /// 常规窗口缩短 1 物理像素高度即可改变客户区尺寸（若客户区仅 1px 高则增高 1px）；
    /// 最大化窗口的外框四边溢出到工作区之外，Windows 会忽略任何缩完后仍不小于工作区尺寸的 <c>SetWindowPos</c> 请求，
    /// 因此主候选须至少缩小 <c>max(windowHeight - workAreaHeight, bottomFrameInset) + 1</c>（双边外框溢出之和 + 1，使窗口高度严格小于工作区），
    /// 备用候选以同样规则改推宽度；未提供工作区尺寸时按双倍单边外框厚度保守估算。
    /// 返回 <c>HasPrimary == false</c> 表示当前窗口/客户区尺寸无效。
    /// </summary>
    public static (bool HasPrimary, int PrimaryWidth, int PrimaryHeight, bool HasFallback, int FallbackWidth, int FallbackHeight)
        ComputeDisplayAffinityNudgeCandidates(
            int windowWidth,
            int windowHeight,
            int clientWidth,
            int clientHeight,
            int rightFrameInset,
            int bottomFrameInset,
            bool isMaximized,
            int workAreaWidth = 0,
            int workAreaHeight = 0)
    {
        if (windowWidth <= 0 || windowHeight <= 0 || clientWidth <= 0 || clientHeight <= 0)
            return (false, windowWidth, windowHeight, false, windowWidth, windowHeight);

        int safeRightInset = Math.Max(0, rightFrameInset);
        int safeBottomInset = Math.Max(0, bottomFrameInset);

        if (isMaximized)
        {
            int overWorkY = workAreaHeight > 0 ? Math.Max(0, windowHeight - workAreaHeight) : safeBottomInset * 2;
            int overWorkX = workAreaWidth > 0 ? Math.Max(0, windowWidth - workAreaWidth) : safeRightInset * 2;
            int shrinkY = Math.Max(overWorkY, safeBottomInset) + 1;
            int shrinkX = Math.Max(overWorkX, safeRightInset) + 1;

            bool canShrinkY = shrinkY < clientHeight && windowHeight > shrinkY;
            bool canShrinkX = shrinkX < clientWidth && windowWidth > shrinkX;

            if (canShrinkY)
            {
                int primaryH = windowHeight - shrinkY;
                if (canShrinkX)
                    return (true, windowWidth, primaryH, true, windowWidth - shrinkX, windowHeight);
                return (true, windowWidth, primaryH, true, windowWidth, windowHeight + 1);
            }

            if (canShrinkX)
                return (true, windowWidth - shrinkX, windowHeight, true, windowWidth, windowHeight + 1);

            if (clientHeight > 1 && windowHeight > 1)
                return (true, windowWidth, windowHeight - 1, true, windowWidth, windowHeight + 1);

            return (true, windowWidth, windowHeight + 1, true, windowWidth + 1, windowHeight);
        }

        if (clientHeight > 1 && windowHeight > 1)
            return (true, windowWidth, windowHeight - 1, true, windowWidth, windowHeight + 1);

        return (true, windowWidth, windowHeight + 1, true, windowWidth + 1, windowHeight);
    }

    /// <summary>将跨平台 <see cref="WindowBackdrop"/> 映射到 Windows 11 <c>DWMWA_SYSTEMBACKDROP_TYPE</c> 值。</summary>
    public static int ResolveSystemBackdropType(WindowBackdrop backdrop) => backdrop switch
    {
        WindowBackdrop.Auto => DwmSbtAuto,
        WindowBackdrop.Mica => DwmSbtMainWindow,
        WindowBackdrop.MicaAlt => DwmSbtTabbedWindow,
        WindowBackdrop.Acrylic => DwmSbtTransientWindow,
        WindowBackdrop.Vibrancy => DwmSbtTransientWindow,
        WindowBackdrop.Glass => DwmSbtTransientWindow,
        _ => DwmSbtNone,
    };

    /// <summary>
    /// 根据系统版本能力选择 Win32 DWM 材质应用机制（design/58，D94）：
    /// Windows 11 22H2+（Build 22621+）使用官方 <c>DWMWA_SYSTEMBACKDROP_TYPE (38)</c>；
    /// Windows 11 21H2（Build 22000–22620）对 <see cref="WindowBackdrop.Mica"/> 与 <see cref="WindowBackdrop.Auto"/> 回退 <c>DWMWA_MICA_EFFECT (1029)</c>；
    /// 其余组合返回 <see cref="Win32BackdropMechanism.Unsupported"/> 静默降级。
    /// </summary>
    public static Win32BackdropMechanism ResolveBackdropMechanism(
        WindowBackdrop backdrop,
        bool supportsSystemBackdropType,
        bool supportsLegacyMica)
    {
        if (supportsSystemBackdropType)
            return Win32BackdropMechanism.SystemBackdropType;
        if (supportsLegacyMica && backdrop is WindowBackdrop.None or WindowBackdrop.Auto or WindowBackdrop.Mica)
            return Win32BackdropMechanism.LegacyMicaEffect;
        return Win32BackdropMechanism.Unsupported;
    }

    /// <summary>
    /// 计算最终生效的沉浸式深色模式标志（<c>DWMWA_USE_IMMERSIVE_DARK_MODE</c>）：
    /// 显式 <see cref="WindowTheme.Light"/> / <see cref="WindowTheme.Dark"/> 优先，<see cref="WindowTheme.System"/> 跟随系统偏好。
    /// </summary>
    public static bool ResolveEffectiveDarkMode(WindowTheme theme, bool systemPrefersDark) => theme switch
    {
        WindowTheme.Light => false,
        WindowTheme.Dark => true,
        _ => systemPrefersDark,
    };

    /// <summary>
    /// 计算 Windows 11 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c> 目标值（design/58，D94）：
    /// <list type="bullet">
    /// <item><see cref="WindowCornerPreference.None"/> 始终返回 <c>DWMWCP_DONOTROUND</c>。</item>
    /// <item>全屏态（样式切换为无框铺满）及无边框最大化态始终返回 <c>DWMWCP_DONOTROUND</c>，防止圆角裁切露出桌面。</item>
    /// <item><see cref="WindowCornerPreference.Default"/> 下：无边框正常态返回 <c>DWMWCP_ROUND</c>，标准/扩展窗口返回 <c>DWMWCP_DEFAULT</c>。</item>
    /// <item><see cref="WindowCornerPreference.Round"/> / <see cref="WindowCornerPreference.RoundSmall"/> 分别返回 <c>DWMWCP_ROUND</c> / <c>DWMWCP_ROUNDSMALL</c>。</item>
    /// </list>
    /// </summary>
    public static int ResolveCornerPreference(
        WindowCornerPreference preference,
        bool borderless,
        WindowState state)
    {
        if (preference == WindowCornerPreference.None)
            return DwmWcpDoNotRound;
        if (state == WindowState.FullScreen)
            return DwmWcpDoNotRound;
        if (borderless && state == WindowState.Maximized)
            return DwmWcpDoNotRound;
        return preference switch
        {
            WindowCornerPreference.Round => DwmWcpRound,
            WindowCornerPreference.RoundSmall => DwmWcpRoundSmall,
            _ => borderless ? DwmWcpRound : DwmWcpDefault,
        };
    }

    /// <summary>
    /// 判定本次是否需要实际调用 <c>DwmSetWindowAttribute(DWMWA_WINDOW_CORNER_PREFERENCE)</c>（#374）：
    /// 非 Windows 11 跳过；目标偏好与上次已写入值一致时跳过；首次且目标为系统默认（<c>DWMWCP_DEFAULT</c>）时跳过，
    /// 避免 <c>WM_SIZE</c> / 最大化 / 还原路径反复触发无意义的 DWM 窗口属性变更。
    /// </summary>
    public static bool ShouldApplyCornerPreference(
        int resolvedPreference,
        int lastAppliedPreference,
        bool hasAppliedCornerPreference,
        bool isWindows11)
    {
        if (!isWindows11)
            return false;
        if (resolvedPreference == lastAppliedPreference)
            return false;
        if (resolvedPreference == DwmWcpDefault && !hasAppliedCornerPreference)
            return false;
        return true;
    }

    /// <summary>
    /// 将跨平台 <see cref="Color"/> 编码为 Win32 DWM 颜色属性（<c>COLORREF = 0x00BBGGRR</c>）：
    /// <c>null</c> 返回 <c>DWMWA_COLOR_DEFAULT (0xFFFFFFFF)</c>；
    /// <see cref="Color.Transparent"/>（Alpha ≤ 0）在 <paramref name="allowNone"/> 为 true（<c>DWMWA_BORDER_COLOR</c>）时返回 <c>DWMWA_COLOR_NONE (0xFFFFFFFE)</c>，否则返回 <c>DWMWA_COLOR_DEFAULT</c>。
    /// </summary>
    public static uint ToDwmColorRef(Color? color, bool allowNone)
    {
        if (color is null) return DwmColorDefault;
        var c = color.Value;
        if (c.IsTransparent) return allowNone ? DwmColorNone : DwmColorDefault;
        uint r = (uint)Math.Clamp((int)Math.Round(c.R * 255f), 0, 255);
        uint g = (uint)Math.Clamp((int)Math.Round(c.G * 255f), 0, 255);
        uint b = (uint)Math.Clamp((int)Math.Round(c.B * 255f), 0, 255);
        return r | (g << 8) | (b << 16);
    }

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

    /// <summary>
    /// 扩展客户区启用透明背景或系统材质时整窗为玻璃帧，DWM 绘制的原生标题栏按钮会透过客户区、与自绘按钮重影，
    /// 因此去掉 <c>WS_SYSMENU</c>（保留 <c>WS_MINIMIZEBOX</c> / <c>WS_MAXIMIZEBOX</c>）；切回不透明时恢复。
    /// 非扩展客户区原样返回。
    /// </summary>
    public static uint ResolveCaptionButtonStyle(
        uint style,
        bool extendedClientArea,
        bool transparentBackground,
        WindowBackdrop backdrop)
    {
        if (!extendedClientArea) return style;
        return transparentBackground || backdrop != WindowBackdrop.None
            ? style & ~WsSysMenu
            : style | WsSysMenu;
    }

    /// <summary>
    /// 计算系统菜单各项在当前窗口状态下是否可用。Windows 10 的任务栏按这些状态决定点击图标能否最小化或还原窗口，
    /// 因此最小化时「还原」必须可用，未最小化时「最小化」必须可用。
    /// </summary>
    public static (bool Restore, bool Move, bool Size, bool Minimize, bool Maximize) ResolveSystemMenuItems(
        bool minimized, bool maximized, bool resizable)
    {
        bool normal = !minimized && !maximized;
        return (
            Restore: !normal,
            Move: normal,
            Size: normal && resizable,
            Minimize: !minimized,
            Maximize: (minimized || !maximized) && resizable);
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

    /// <summary>
    /// 将屏幕物理坐标打包为 Win32 <c>WM_NCLBUTTONDOWN</c> 等非客户区鼠标消息所需的 <c>lParam</c>（<c>MAKELPARAM(x, y)</c>）；
    /// 按有符号 16 位截断并零扩展到指针宽度，兼容多显示器负坐标。
    /// </summary>
    public static IntPtr PackScreenPointLParam(int screenX, int screenY) =>
        (IntPtr)(nuint)(((uint)(ushort)screenY << 16) | (ushort)screenX);

    /// <summary>是否为需要拦截经典按钮重绘并保留原生悬停交互（含 Win11 Snap Layouts）的标题栏系统按钮命中码。</summary>
    public static bool IsCaptionButtonHit(int hitTest) =>
        hitTest is HtMinButton or HtMaxButton or HtClose;

    /// <summary>是否为表示窗口四边或四角缩放的非客户区命中码（<c>HTLEFT..HTBOTTOMRIGHT</c>）。</summary>
    public static bool IsResizeBorderHit(int hitTest) =>
        hitTest is >= HtLeft and <= HtBottomRight;

    /// <summary>将非客户区缩放命中码映射为对应的系统缩放光标形状。</summary>
    public static bool TryResolveResizeCursor(int hitTest, out CursorShape cursor)
    {
        switch (hitTest)
        {
            case HtLeft:
            case HtRight:
                cursor = CursorShape.ResizeHorizontal;
                return true;
            case HtTop:
            case HtBottom:
                cursor = CursorShape.ResizeVertical;
                return true;
            case HtTopLeft:
            case HtBottomRight:
                cursor = CursorShape.ResizeNwse;
                return true;
            case HtTopRight:
            case HtBottomLeft:
                cursor = CursorShape.ResizeNesw;
                return true;
            default:
                cursor = CursorShape.Arrow;
                return false;
        }
    }

    /// <summary>
    /// 判定无边框（<c>WS_POPUP</c>）窗口在收到 <c>WM_NCLBUTTONDOWN</c> 时是否需要临时置位 <c>WS_THICKFRAME</c>
    /// 再交由 <c>DefWindowProcW</c> 启动原生缩放循环（#341）：
    /// <c>WS_POPUP</c> 默认不含 <c>WS_THICKFRAME</c>，即便 <c>WM_NCHITTEST</c> 返回了 <c>HTLEFT..HTBOTTOMRIGHT</c>，
    /// <c>DefWindowProcW</c> 也不会进入缩放循环；非无边框、不可缩放、全屏、最大化或已在无边框缩放循环内时无需介入。
    /// </summary>
    public static bool ShouldUseBorderlessResizeWorkaround(
        uint message,
        int hitTest,
        bool borderless,
        bool resizable,
        bool fullScreen,
        bool isMaximized,
        bool inBorderlessResize) =>
        message == WmNcLButtonDown
        && borderless
        && resizable
        && !fullScreen
        && !isMaximized
        && !inBorderlessResize
        && IsResizeBorderHit(hitTest);

    /// <summary>
    /// 判定无边框（<c>WS_POPUP</c>）窗口在收到 <c>WM_SYSCOMMAND(SC_SIZE)</c> 时是否需要临时置位 <c>WS_THICKFRAME</c>
    /// 以启动系统缩放循环（#341，例如经由系统菜单「大小」发起）。
    /// </summary>
    public static bool ShouldUseBorderlessSysCommandSizeWorkaround(
        uint wParam,
        bool borderless,
        bool resizable,
        bool fullScreen,
        bool isMaximized,
        bool inBorderlessResize) =>
        (wParam & 0xFFF0u) == ScSize
        && borderless
        && resizable
        && !fullScreen
        && !isMaximized
        && !inBorderlessResize;

    /// <summary>
    /// 判定无边框（<c>WS_POPUP</c>）窗口在 <c>WM_SETCURSOR</c> 命中缩放边缘时是否显式设置对应缩放光标（#341）。
    /// </summary>
    public static bool ShouldResolveBorderlessResizeCursor(
        int hitTest,
        bool borderless,
        bool resizable,
        bool fullScreen,
        bool isMaximized,
        out CursorShape cursor)
    {
        if (borderless && resizable && !fullScreen && !isMaximized && TryResolveResizeCursor(hitTest, out cursor))
            return true;
        cursor = CursorShape.Arrow;
        return false;
    }

    /// <summary>
    /// 无边框临时缩放结束后计算应恢复的窗口样式：若进入前本不含 <c>WS_THICKFRAME</c>，则仅清除临时置位的
    /// <c>WS_THICKFRAME</c>，保留缩放循环期间可能发生变化的其他样式位（如最大化或可见态）。
    /// </summary>
    public static uint RestoreStyleAfterBorderlessResize(uint currentStyle, uint previousStyle) =>
        (previousStyle & WsThickFrame) == 0 ? currentStyle & ~WsThickFrame : currentStyle;

    /// <summary>
    /// 扩展客户区模式下，应先交由 <c>DwmDefWindowProc</c> 处理的非客户区悬停/离开消息：
    /// 放行 <c>WM_NCMOUSEMOVE</c> / <c>WM_NCMOUSEHOVER</c> / <c>WM_NCMOUSELEAVE</c> 以协作驱动 DWM 帧交互与 Win11 Snap Layouts；
    /// <c>WM_NCHITTEST</c> 由自绘区域命中结果主导，<c>WM_NCLBUTTON*</c> 拦截以防系统在自绘标题栏上重绘经典按钮。
    /// </summary>
    public static bool ShouldForwardToDwmDefWindowProc(bool extendedClientArea, uint message) =>
        extendedClientArea && message is WmNcMouseMove or WmNcMouseHover or WmNcMouseLeave;

    /// <summary>
    /// 为自绘标题栏按钮请求 <c>WM_NCMOUSELEAVE</c> 追踪时，基于 <c>TME_QUERY</c> 的当前状态计算安全的 <c>TrackMouseEvent</c> 标志：
    /// 若系统或 DWM 已在同窗口激活非客户区离开追踪（可能同时包含 <c>TME_HOVER</c>），则不再覆盖调用，避免打断/重置原生悬停计时器；
    /// 若已激活非客户区悬停但缺少 <c>TME_LEAVE</c>，则按位并入 <c>TME_LEAVE</c> 保留原有 <c>TME_HOVER</c>。
    /// </summary>
    public static (bool ShouldTrack, uint Flags) ResolveNonClientLeaveTrackFlags(uint currentFlags, bool sameWindow)
    {
        const uint required = TmeLeave | TmeNonClient;
        if (sameWindow && (currentFlags & required) == required)
            return (false, currentFlags);
        if (sameWindow && (currentFlags & TmeNonClient) != 0)
            return (true, currentFlags | required);
        return (true, required);
    }

    /// <summary>
    /// 计算扩展客户区在非最大化/非全屏态下的顶部非客户区留白（物理像素）：
    /// <list type="bullet">
    /// <item>Windows 11（Build 22000+）：保留 1 物理像素位于系统原生 1px 外框边线之下；若顶部留白为 0（客户区顶边与窗口外框顶边重合），
    /// Windows 11 虽会收到 <c>WM_NCHITTEST -> HTMAXBUTTON</c> 与 <c>WM_NCMOUSEMOVE</c>，但在普通（未最大化）窗口上不会弹出 Snap Layouts 浮层（#289）。</item>
    /// <item>Windows 10 及更早系统：必须保持 0，否则 DWM 会在窗口矩形上方绘制一整条点不到的原生标题栏（#206）。</item>
    /// </list>
    /// </summary>
    public static int ComputeNormalTopBorderInset(bool isWindows11) => isWindows11 ? 1 : 0;

    /// <summary>
    /// 计算扩展客户区在 <c>WM_NCCALCSIZE</c> 中的客户区矩形：
    /// 先由 <c>DefWindowProcW</c> 扣除左右与底部的原生缩放框架厚度（保证贴靠与外缘缩放与原生窗口一致），
    /// 再将顶部恢复为 <paramref name="originalTop"/> 加上对应状态的顶部留白（去除系统标题栏）：
    /// 最大化态加上外扩的帧厚度 <paramref name="maximizedTopInset"/>；
    /// 普通态加上 <paramref name="normalTopInset"/>（Windows 11 为 1px 以启用未最大化窗口的 Snap Layouts，见 #289；
    /// Windows 10 必须为 0，否则 DWM 会在窗口矩形上方绘制一整条点不到的原生标题栏，见 #206）。
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom) ComputeExtendedClientRect(
        int originalTop,
        int defaultLeft,
        int defaultTop,
        int defaultRight,
        int defaultBottom,
        bool isMaximized,
        int maximizedTopInset,
        int normalTopInset = 0)
    {
        int topInset = isMaximized ? Math.Max(0, maximizedTopInset) : Math.Max(0, normalTopInset);
        int top = originalTop + topInset;
        int left = defaultLeft;
        int right = defaultRight;
        int bottom = defaultBottom;
        if (right < left) left = right = defaultLeft + (defaultRight - defaultLeft) / 2;
        if (bottom < top) top = bottom = defaultTop;
        return (left, top, right, bottom);
    }

    /// <summary>
    /// 把 <c>AdjustWindowRectExForDpi</c> 计算出的外框矩形修正为扩展客户区所需尺寸：
    /// 保留左右与底部的原生缩放框架厚度，移除顶部系统标题栏高度（仅保留 <paramref name="normalTopInset"/>）。
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom) AdjustExtendedWindowRect(
        int originalTop,
        int adjustedLeft,
        int adjustedRight,
        int adjustedBottom,
        int normalTopInset = 0) =>
        (adjustedLeft, originalTop - Math.Max(0, normalTopInset), adjustedRight, adjustedBottom);

    /// <summary>
    /// 扩展客户区窗口最大化时修正 <c>WM_NCCALCSIZE</c> 矩形（#229）：
    /// 混合 DPI 下 Windows 传入的外扩窗口矩形可能按基准 DPI 外扩，而 <c>DefWindowProcW</c> / <c>GetSystemMetricsForDpi</c>
    /// 按缩放后 DPI 内缩，导致左上角或边缘出现留白。
    /// 这里以目标显示器的真实工作区为准，仅把外扩超出工作区的边钳位回工作区（保留 <c>MaxWidth</c>/<c>MaxHeight</c> 约束）；
    /// 若该显示器启用了自动隐藏任务栏（<c>rcWork == rcMonitor</c>），通过 <paramref name="autoHideTaskbarEdge"/>
    /// 为对应边留出 2px 触发带（0=无，1=左，2=上，3=右，4=下）。
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom) ComputeMaximizedExtendedClientRect(
        int originalLeft,
        int originalTop,
        int originalRight,
        int originalBottom,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom,
        int autoHideTaskbarEdge = 0)
    {
        int left = Math.Max(originalLeft, workLeft);
        int top = Math.Max(originalTop, workTop);
        int right = Math.Min(originalRight, workRight);
        int bottom = Math.Min(originalBottom, workBottom);
        const int autoHideInset = 2;
        switch (autoHideTaskbarEdge)
        {
            case 1: left = Math.Max(left, workLeft + autoHideInset); break;
            case 2: top = Math.Max(top, workTop + autoHideInset); break;
            case 3: right = Math.Min(right, workRight - autoHideInset); break;
            case 4: bottom = Math.Min(bottom, workBottom - autoHideInset); break;
        }
        if (right < left) left = right = workLeft + (workRight - workLeft) / 2;
        if (bottom < top) top = bottom = workTop + (workBottom - workTop) / 2;
        return (left, top, right, bottom);
    }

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

        // 显式声明的标题栏系统按钮（最小化/最大化/关闭）不应被顶部 5 DIP 缩放条抢走命中，
        // 避免悬停在自定义最大化按钮上缘时返回 HTTOP 导致无法触发 Win11 Snap Layouts（#289）；
        // 窗口外缘左右/底边与四角及顶部非按钮区域仍保留原生缩放边框。
        bool isCaptionButton = userKind is WindowHitTestKind.MinimizeButton
            or WindowHitTestKind.MaximizeButton
            or WindowHitTestKind.CloseButton;

        // 扩展客户区模式：未最大化且可缩放时，先识别窗口外缘原生缩放边框
        if (decorations == WindowDecorations.ExtendClientArea && resizable && !isMaximized)
        {
            int borderHit = ComputeResizeBorderHit(screenX, screenY, winLeft, winTop, winRight, winBottom, borderX, borderY, topBorderY);
            if (borderHit != HtNowhere && !(isCaptionButton && borderHit == HtTop))
                return borderHit;
        }

        if (userKind != WindowHitTestKind.Default)
            return MapHitTestKind(userKind);

        // 扩展客户区模式未命中特殊区域时默认回落为普通客户区；System 模式交还 DefWindowProcW
        return decorations == WindowDecorations.ExtendClientArea ? HtClient : HtNowhere;
    }
}

/// <summary>Win32 DWM 背景材质属性通道选择。</summary>
internal enum Win32BackdropMechanism
{
    Unsupported = 0,
    /// <summary>Windows 11 22H2+ 官方 <c>DWMWA_SYSTEMBACKDROP_TYPE (38)</c>。</summary>
    SystemBackdropType = 1,
    /// <summary>Windows 11 21H2（Build 22000–22620）兼容 <c>DWMWA_MICA_EFFECT (1029)</c>。</summary>
    LegacyMicaEffect = 2,
}

/// <summary>Win32 <c>SetWindowDisplayAffinity</c> 切换后修复 DWM 客户区原点错位（#315）的轻推时机。</summary>
internal enum Win32DisplayAffinityNudgeAction
{
    None = 0,
    /// <summary>立即同步轻推客户区尺寸并还原。</summary>
    NudgeNow = 1,
    /// <summary>当前位于 WM_PAINT / WM_SIZE 重入中，投递到当前消息之后执行。</summary>
    PostNow = 2,
    /// <summary>当前隐藏、最小化、空客户区或交互式移动/缩放中，挂起至重新可见/还原/结束拖拽后执行。</summary>
    DeferUntilVisible = 3,
}
