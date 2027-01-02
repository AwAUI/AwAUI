using AwAUI.Headless;
using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.Win32;
using AwAUI.X11;
using static AwAUI.Win32.Win32WindowChromeLogic;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 窗口系统背景材质（Mica / Acrylic / Vibrancy）与扩展客户区 / 非客户区命中测试的跨平台单元测试（design/58，D89–D93）。
/// </summary>
public class WindowBackdropAndChromeTests
{
    // ------------------------------------------------------------ Win32 纯逻辑

    [Fact]
    public void Win32_window_style_preserves_overlapped_frame_for_extended_client_area()
    {
        uint sysResizable = ComputeWindowStyle(WindowDecorations.System, resizable: true);
        uint extResizable = ComputeWindowStyle(WindowDecorations.ExtendClientArea, resizable: true);
        uint extFixed = ComputeWindowStyle(WindowDecorations.ExtendClientArea, resizable: false);
        uint none = ComputeWindowStyle(WindowDecorations.None, resizable: true);

        Assert.Equal(WsOverlappedWindow | WsClipChildren, sysResizable);
        Assert.Equal(WsOverlappedWindow | WsClipChildren, extResizable);
        Assert.True((extResizable & WsMaximizeBox) != 0);
        Assert.True((extResizable & WsThickFrame) != 0);
        Assert.True((extFixed & WsThickFrame) == 0);
        Assert.True((extFixed & WsMaximizeBox) == 0);
        // 无边框窗口保留最小化位与系统菜单位，否则点击任务栏图标无法最小化（Windows 10 二者缺一不可）
        Assert.Equal(WsPopup | WsMinimizeBox | WsSysMenu | WsClipChildren, none);
    }

    [Theory]
    // 普通态：可最小化，不可还原
    [InlineData(false, false, true, false, true, true, true, true)]
    [InlineData(false, false, false, false, true, false, true, false)]
    // 最大化：可最小化，可还原
    [InlineData(false, true, true, true, false, false, true, false)]
    // 最小化：必须可还原，否则 Windows 10 点击任务栏图标无法恢复窗口
    [InlineData(true, false, true, true, false, false, false, true)]
    [InlineData(true, false, false, true, false, false, false, false)]
    public void Win32_system_menu_items_follow_window_state(
        bool minimized, bool maximized, bool resizable, bool restore, bool move, bool size, bool minimize, bool maximize)
    {
        Assert.Equal((restore, move, size, minimize, maximize), ResolveSystemMenuItems(minimized, maximized, resizable));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(640, 18)]
    [InlineData(-400, -20)]
    [InlineData(-1920, 1080)]
    [InlineData(3840, -12)]
    public void Win32_pack_screen_point_lparam_roundtrips_signed_multi_monitor_coordinates(int x, int y)
    {
        IntPtr lParam = PackScreenPointLParam(x, y);
        long raw = lParam.ToInt64();

        Assert.True(raw >= 0);
        Assert.Equal((short)x, (short)(raw & 0xFFFF));
        Assert.Equal((short)y, (short)((raw >> 16) & 0xFFFF));
    }

    [Theory]
    [InlineData(WindowBackdrop.None, DwmSbtNone)]
    [InlineData(WindowBackdrop.Auto, DwmSbtAuto)]
    [InlineData(WindowBackdrop.Mica, DwmSbtMainWindow)]
    [InlineData(WindowBackdrop.MicaAlt, DwmSbtTabbedWindow)]
    [InlineData(WindowBackdrop.Acrylic, DwmSbtTransientWindow)]
    [InlineData(WindowBackdrop.Vibrancy, DwmSbtTransientWindow)]
    [InlineData(WindowBackdrop.Glass, DwmSbtTransientWindow)]
    public void Win32_backdrop_maps_to_expected_dwm_system_backdrop_type(WindowBackdrop backdrop, int expected)
    {
        Assert.Equal(expected, ResolveSystemBackdropType(backdrop));
    }

    [Fact]
    public void Win32_backdrop_mechanism_tiers_22h2_and_21h2_and_rejects_unsupported()
    {
        // Win11 22H2+ (Build 22621+): 所有材质走官方 DWMWA_SYSTEMBACKDROP_TYPE
        Assert.Equal(Win32BackdropMechanism.SystemBackdropType, ResolveBackdropMechanism(WindowBackdrop.Mica, supportsSystemBackdropType: true, supportsLegacyMica: false));
        Assert.Equal(Win32BackdropMechanism.SystemBackdropType, ResolveBackdropMechanism(WindowBackdrop.MicaAlt, supportsSystemBackdropType: true, supportsLegacyMica: false));
        Assert.Equal(Win32BackdropMechanism.SystemBackdropType, ResolveBackdropMechanism(WindowBackdrop.Acrylic, supportsSystemBackdropType: true, supportsLegacyMica: false));
        Assert.Equal(Win32BackdropMechanism.SystemBackdropType, ResolveBackdropMechanism(WindowBackdrop.None, supportsSystemBackdropType: true, supportsLegacyMica: false));

        // Win11 21H2 (Build 22000–22620): Mica / Auto / None 回退 DWMWA_MICA_EFFECT，MicaAlt / Acrylic 降级不支持
        Assert.Equal(Win32BackdropMechanism.LegacyMicaEffect, ResolveBackdropMechanism(WindowBackdrop.Mica, supportsSystemBackdropType: false, supportsLegacyMica: true));
        Assert.Equal(Win32BackdropMechanism.LegacyMicaEffect, ResolveBackdropMechanism(WindowBackdrop.Auto, supportsSystemBackdropType: false, supportsLegacyMica: true));
        Assert.Equal(Win32BackdropMechanism.LegacyMicaEffect, ResolveBackdropMechanism(WindowBackdrop.None, supportsSystemBackdropType: false, supportsLegacyMica: true));
        Assert.Equal(Win32BackdropMechanism.Unsupported, ResolveBackdropMechanism(WindowBackdrop.MicaAlt, supportsSystemBackdropType: false, supportsLegacyMica: true));
        Assert.Equal(Win32BackdropMechanism.Unsupported, ResolveBackdropMechanism(WindowBackdrop.Acrylic, supportsSystemBackdropType: false, supportsLegacyMica: true));
        Assert.Equal(Win32BackdropMechanism.Unsupported, ResolveBackdropMechanism(WindowBackdrop.Vibrancy, supportsSystemBackdropType: false, supportsLegacyMica: true));

        // Windows 10 及更早系统全部不支持
        Assert.Equal(Win32BackdropMechanism.Unsupported, ResolveBackdropMechanism(WindowBackdrop.Mica, supportsSystemBackdropType: false, supportsLegacyMica: false));
        Assert.Equal(Win32BackdropMechanism.Unsupported, ResolveBackdropMechanism(WindowBackdrop.Auto, supportsSystemBackdropType: false, supportsLegacyMica: false));
    }

    [Fact]
    public void Win32_corner_preference_honors_explicit_override_and_squares_fullscreen_or_borderless_maximized()
    {
        // Default：普通标准窗交由系统（DWMWCP_DEFAULT），无边框普通态圆角、最大化/全屏直角
        Assert.Equal(DwmWcpDefault, ResolveCornerPreference(WindowCornerPreference.Default, borderless: false, WindowState.Normal));
        Assert.Equal(DwmWcpDefault, ResolveCornerPreference(WindowCornerPreference.Default, borderless: false, WindowState.Maximized));
        Assert.Equal(DwmWcpDoNotRound, ResolveCornerPreference(WindowCornerPreference.Default, borderless: false, WindowState.FullScreen));
        Assert.Equal(DwmWcpRound, ResolveCornerPreference(WindowCornerPreference.Default, borderless: true, WindowState.Normal));
        Assert.Equal(DwmWcpDoNotRound, ResolveCornerPreference(WindowCornerPreference.Default, borderless: true, WindowState.Maximized));
        Assert.Equal(DwmWcpDoNotRound, ResolveCornerPreference(WindowCornerPreference.Default, borderless: true, WindowState.FullScreen));

        // 显式 None / Round / RoundSmall
        Assert.Equal(DwmWcpDoNotRound, ResolveCornerPreference(WindowCornerPreference.None, borderless: false, WindowState.Normal));
        Assert.Equal(DwmWcpDoNotRound, ResolveCornerPreference(WindowCornerPreference.None, borderless: true, WindowState.Normal));
        Assert.Equal(DwmWcpRound, ResolveCornerPreference(WindowCornerPreference.Round, borderless: false, WindowState.Normal));
        Assert.Equal(DwmWcpRoundSmall, ResolveCornerPreference(WindowCornerPreference.RoundSmall, borderless: false, WindowState.Normal));
        Assert.Equal(DwmWcpRoundSmall, ResolveCornerPreference(WindowCornerPreference.RoundSmall, borderless: true, WindowState.Normal));
        Assert.Equal(DwmWcpDoNotRound, ResolveCornerPreference(WindowCornerPreference.RoundSmall, borderless: true, WindowState.Maximized));
        Assert.Equal(DwmWcpDoNotRound, ResolveCornerPreference(WindowCornerPreference.RoundSmall, borderless: false, WindowState.FullScreen));
    }

    [Fact]
    public void Win32_corner_preference_apply_skips_redundant_dwm_attribute_writes_on_resize_and_win10()
    {
        // Windows 10 永远不调用 DWMWA_WINDOW_CORNER_PREFERENCE
        Assert.False(ShouldApplyCornerPreference(DwmWcpRound, lastAppliedPreference: -1, hasAppliedCornerPreference: false, isWindows11: false));
        Assert.False(ShouldApplyCornerPreference(DwmWcpDoNotRound, lastAppliedPreference: -1, hasAppliedCornerPreference: false, isWindows11: false));

        // Windows 11 上 ExtendClientArea 默认圆角（DWMWCP_DEFAULT）首次及 WM_SIZE / 最大化 / 恢复均不触发冗余 DwmSetWindowAttribute
        Assert.False(ShouldApplyCornerPreference(DwmWcpDefault, lastAppliedPreference: -1, hasAppliedCornerPreference: false, isWindows11: true));

        // 进入全屏时切到 DWMWCP_DONOTROUND，退出全屏回 DWMWCP_DEFAULT（hasApplied=true）需恢复
        Assert.True(ShouldApplyCornerPreference(DwmWcpDoNotRound, lastAppliedPreference: -1, hasAppliedCornerPreference: false, isWindows11: true));
        Assert.False(ShouldApplyCornerPreference(DwmWcpDoNotRound, lastAppliedPreference: DwmWcpDoNotRound, hasAppliedCornerPreference: true, isWindows11: true));
        Assert.True(ShouldApplyCornerPreference(DwmWcpDefault, lastAppliedPreference: DwmWcpDoNotRound, hasAppliedCornerPreference: true, isWindows11: true));

        // 显式指定圆角后，相同值再次调用（如 WM_SIZE / 最大化 / 还原）直接跳过
        Assert.True(ShouldApplyCornerPreference(DwmWcpRound, lastAppliedPreference: -1, hasAppliedCornerPreference: false, isWindows11: true));
        Assert.False(ShouldApplyCornerPreference(DwmWcpRound, lastAppliedPreference: DwmWcpRound, hasAppliedCornerPreference: true, isWindows11: true));
    }

    [Fact]
    public void Win32_effective_dark_mode_respects_window_theme_override()
    {
        Assert.False(ResolveEffectiveDarkMode(WindowTheme.System, systemPrefersDark: false));
        Assert.True(ResolveEffectiveDarkMode(WindowTheme.System, systemPrefersDark: true));
        Assert.False(ResolveEffectiveDarkMode(WindowTheme.Light, systemPrefersDark: true));
        Assert.True(ResolveEffectiveDarkMode(WindowTheme.Dark, systemPrefersDark: false));
    }

    [Fact]
    public void Win32_dwm_color_ref_encodes_bgr_default_and_border_none()
    {
        // null → DWMWA_COLOR_DEFAULT (0xFFFFFFFF)
        Assert.Equal(DwmColorDefault, ToDwmColorRef(null, allowNone: true));
        Assert.Equal(DwmColorDefault, ToDwmColorRef(null, allowNone: false));

        // Color.Transparent → 边框允许隐藏（DWMWA_COLOR_NONE = 0xFFFFFFFE），标题栏/文字回退默认
        Assert.Equal(DwmColorNone, ToDwmColorRef(Color.Transparent, allowNone: true));
        Assert.Equal(DwmColorDefault, ToDwmColorRef(Color.Transparent, allowNone: false));

        // 纯黑（Alpha = 1）必须编码为 0x00000000，不可误判为透明
        Assert.Equal(0x00000000u, ToDwmColorRef(Color.Black, allowNone: true));

        // RGB (0x12, 0x34, 0x56) → COLORREF (0x00BBGGRR = 0x00563412)
        Assert.Equal(0x00563412u, ToDwmColorRef(Color.FromRgb(0x12, 0x34, 0x56), allowNone: true));
        Assert.Equal(0x00F6823Bu, ToDwmColorRef(Color.Parse("#3b82f6"), allowNone: false));
    }

    [Fact]
    public void Win32_frame_margins_extend_sheet_for_backdrop_and_transparent_windows()
    {
        var fullGlass = ResolveFrameMargins(extendedClientArea: false, transparentBackground: false, WindowBackdrop.Mica);
        Assert.Equal((-1, -1, -1, -1), fullGlass);

        var transparent = ResolveFrameMargins(extendedClientArea: false, transparentBackground: true, WindowBackdrop.None);
        Assert.Equal((-1, -1, -1, -1), transparent);

        var extendedShadow = ResolveFrameMargins(extendedClientArea: true, transparentBackground: false, WindowBackdrop.None);
        Assert.Equal((0, 0, 1, 0), extendedShadow);

        var plain = ResolveFrameMargins(extendedClientArea: false, transparentBackground: false, WindowBackdrop.None);
        Assert.Equal((0, 0, 0, 0), plain);
    }

    [Theory]
    [InlineData(false, WindowBackdrop.Mica, false)]
    [InlineData(false, WindowBackdrop.Acrylic, false)]
    [InlineData(true, WindowBackdrop.None, false)]
    [InlineData(false, WindowBackdrop.None, true)]
    public void Win32_extended_client_area_drops_system_menu_only_under_glass_frame(
        bool transparentBackground, WindowBackdrop backdrop, bool keepsSystemMenu)
    {
        uint style = ComputeWindowStyle(WindowDecorations.ExtendClientArea, resizable: true);

        uint resolved = ResolveCaptionButtonStyle(style, extendedClientArea: true, transparentBackground, backdrop);

        // 只增删 WS_SYSMENU，最小化 / 最大化位保留给任务栏最小化与贴靠
        Assert.Equal(keepsSystemMenu ? style : style & ~WsSysMenu, resolved);
        // 切回不透明背景后恢复原样式
        Assert.Equal(style, ResolveCaptionButtonStyle(resolved, extendedClientArea: true, transparentBackground: false, WindowBackdrop.None));
    }

    [Theory]
    [InlineData(WindowDecorations.System)]
    [InlineData(WindowDecorations.None)]
    public void Win32_other_decorations_keep_their_style_under_glass_frame(WindowDecorations decorations)
    {
        uint style = ComputeWindowStyle(decorations, resizable: true);

        Assert.Equal(style, ResolveCaptionButtonStyle(style, extendedClientArea: false, transparentBackground: true, WindowBackdrop.Mica));
    }

    [Theory]
    [InlineData(WindowHitTestKind.Default, HtNowhere)]
    [InlineData(WindowHitTestKind.Client, HtClient)]
    [InlineData(WindowHitTestKind.Caption, HtCaption)]
    [InlineData(WindowHitTestKind.SystemMenu, HtSysMenu)]
    [InlineData(WindowHitTestKind.MinimizeButton, HtMinButton)]
    [InlineData(WindowHitTestKind.MaximizeButton, HtMaxButton)]
    [InlineData(WindowHitTestKind.CloseButton, HtClose)]
    [InlineData(WindowHitTestKind.ResizeWest, HtLeft)]
    [InlineData(WindowHitTestKind.ResizeEast, HtRight)]
    [InlineData(WindowHitTestKind.ResizeNorth, HtTop)]
    [InlineData(WindowHitTestKind.ResizeNorthWest, HtTopLeft)]
    [InlineData(WindowHitTestKind.ResizeNorthEast, HtTopRight)]
    [InlineData(WindowHitTestKind.ResizeSouth, HtBottom)]
    [InlineData(WindowHitTestKind.ResizeSouthWest, HtBottomLeft)]
    [InlineData(WindowHitTestKind.ResizeSouthEast, HtBottomRight)]
    public void Win32_hit_test_kind_maps_to_expected_ht_constant(WindowHitTestKind kind, int expected)
    {
        Assert.Equal(expected, MapHitTestKind(kind));
    }

    [Fact]
    public void Win32_caption_button_hit_identifies_min_max_close_only()
    {
        Assert.True(IsCaptionButtonHit(HtMinButton));
        Assert.True(IsCaptionButtonHit(HtMaxButton));
        Assert.True(IsCaptionButtonHit(HtClose));
        Assert.False(IsCaptionButtonHit(HtCaption));
        Assert.False(IsCaptionButtonHit(HtClient));
        Assert.False(IsCaptionButtonHit(HtSysMenu));
    }

    [Fact]
    public void Win32_maximized_nccalcsize_deflates_overflow_frame()
    {
        var adjusted = ComputeMaximizedClientRect(-8, -8, 1928, 1048, frameX: 8, frameY: 8);
        Assert.Equal((0, 0, 1920, 1040), adjusted);
    }

    [Fact]
    public void Win32_maximized_extended_client_rect_clamps_to_work_area_across_dpi_mismatches_and_monitors()
    {
        // #229：混合 DPI 缩放主屏（150% 2560x1440，工作区 0..2560 x 0..1392），即便系统按 96 DPI 仅外扩 8px 或按 150% 外扩 12px，
        // 钳位到工作区后左上与边缘均无留白、无溢出。
        Assert.Equal((0, 0, 2560, 1392),
            ComputeMaximizedExtendedClientRect(-8, -8, 2568, 1400, 0, 0, 2560, 1392));
        Assert.Equal((0, 0, 2560, 1392),
            ComputeMaximizedExtendedClientRect(-12, -12, 2572, 1404, 0, 0, 2560, 1392));

        // 负坐标副屏（位于主屏左侧）
        Assert.Equal((-1920, 0, 0, 1032),
            ComputeMaximizedExtendedClientRect(-1928, -8, 8, 1040, -1920, 0, 0, 1032));

        // 尊重 MaxWidth / MaxHeight（未超出工作区的边不被强行拉满）
        Assert.Equal((0, 0, 1000, 1392),
            ComputeMaximizedExtendedClientRect(-8, -8, 1000, 1400, 0, 0, 2560, 1392));

        // 自动隐藏任务栏（左/上/右/下）仅对任务栏所在边保留 2px 触发带
        Assert.Equal((2, 0, 2560, 1440),
            ComputeMaximizedExtendedClientRect(-8, -8, 2568, 1448, 0, 0, 2560, 1440, autoHideTaskbarEdge: 1));
        Assert.Equal((0, 2, 2560, 1440),
            ComputeMaximizedExtendedClientRect(-8, -8, 2568, 1448, 0, 0, 2560, 1440, autoHideTaskbarEdge: 2));
        Assert.Equal((0, 0, 2558, 1440),
            ComputeMaximizedExtendedClientRect(-8, -8, 2568, 1448, 0, 0, 2560, 1440, autoHideTaskbarEdge: 3));
        Assert.Equal((0, 0, 2560, 1438),
            ComputeMaximizedExtendedClientRect(-8, -8, 2568, 1448, 0, 0, 2560, 1440, autoHideTaskbarEdge: 4));
    }

    [Fact]
    public void Win32_resize_border_hit_covers_all_edges_and_corners()
    {
        Assert.Equal(HtTopLeft, ComputeResizeBorderHit(101, 51, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtTopRight, ComputeResizeBorderHit(898, 51, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtBottomLeft, ComputeResizeBorderHit(102, 648, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtBottomRight, ComputeResizeBorderHit(898, 648, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtLeft, ComputeResizeBorderHit(102, 300, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtRight, ComputeResizeBorderHit(897, 300, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtTop, ComputeResizeBorderHit(400, 52, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtBottom, ComputeResizeBorderHit(400, 645, 100, 50, 900, 650, 8, 8, 5));
        Assert.Equal(HtNowhere, ComputeResizeBorderHit(400, 200, 100, 50, 900, 650, 8, 8, 5));
    }

    [Fact]
    public void Win32_non_client_hit_test_returns_htmaxbutton_and_respects_maximized_resize_suppression()
    {
        WindowHitTestKind Callback(Point pt) => pt.X >= 900 && pt.Y < 32
            ? WindowHitTestKind.MaximizeButton
            : pt.Y < 32 ? WindowHitTestKind.Caption : WindowHitTestKind.Default;

        // 标题栏内最大化按钮（避开顶部 5px 缩放条）→ HTMAXBUTTON（触发 Win11 Snap Layouts）
        int maxHit = ResolveNonClientHitTest(
            screenX: 920, screenY: 16, 0, 0, 1000, 700, new Point(920, 16),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 8, borderY: 8, topBorderY: 5, Callback);
        Assert.Equal(HtMaxButton, maxHit);

        // #289：最大化按钮上缘（顶部 5px 内但未触及右角）优先返回 HTMAXBUTTON，不被 HTTOP 抢走
        int maxTopEdgeHit = ResolveNonClientHitTest(
            screenX: 920, screenY: 2, 0, 0, 1000, 700, new Point(920, 2),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 8, borderY: 8, topBorderY: 5, Callback);
        Assert.Equal(HtMaxButton, maxTopEdgeHit);

        // 顶部 2px 边缘在普通态（非按钮区）优先缩放（HTTOP）
        int topEdgeHit = ResolveNonClientHitTest(
            screenX: 500, screenY: 2, 0, 0, 1000, 700, new Point(500, 2),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 8, borderY: 8, topBorderY: 5, Callback);
        Assert.Equal(HtTop, topEdgeHit);

        // 最大化后禁用外缘缩放，顶部 2px 命中标题栏（HTCAPTION）
        int maximizedTopHit = ResolveNonClientHitTest(
            screenX: 500, screenY: 2, 0, 0, 1000, 700, new Point(500, 2),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: true,
            borderX: 8, borderY: 8, topBorderY: 5, Callback);
        Assert.Equal(HtCaption, maximizedTopHit);

        // 普通客户区回落 HTCLIENT
        int clientHit = ResolveNonClientHitTest(
            screenX: 500, screenY: 200, 0, 0, 1000, 700, new Point(500, 200),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 8, borderY: 8, topBorderY: 5, Callback);
        Assert.Equal(HtClient, clientHit);

        // System 模式下未命中自定义区域时返回 0 交还 DefWindowProcW
        int sysDefault = ResolveNonClientHitTest(
            screenX: 500, screenY: 200, 0, 0, 1000, 700, new Point(500, 200),
            WindowDecorations.System, resizable: true, isMaximized: false,
            borderX: 8, borderY: 8, topBorderY: 5, _ => WindowHitTestKind.Default);
        Assert.Equal(HtNowhere, sysDefault);
    }

    [Fact]
    public void Win32_dwm_def_window_proc_forwarding_targets_nc_hover_and_leave_messages_only()
    {
        Assert.True(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcMouseMove));
        Assert.True(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcMouseHover));
        Assert.True(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcMouseLeave));

        // WM_NCHITTEST 由自绘区域回调主导，WM_NCLBUTTON* 拦截防止重绘经典按钮
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcHitTest));
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcLButtonDown));
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcLButtonUp));
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcLButtonDblClk));
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: true, WmNcCalcSize));

        // 非扩展客户区不额外截留给 DwmDefWindowProc
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: false, WmNcMouseMove));
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: false, WmNcMouseHover));
        Assert.False(ShouldForwardToDwmDefWindowProc(extendedClientArea: false, WmNcMouseLeave));
    }

    [Fact]
    public void Win32_non_client_leave_tracking_preserves_existing_hover_tracking_without_clobbering()
    {
        // DWM / DefWindowProc 已在同窗口启用 TME_HOVER | TME_LEAVE | TME_NONCLIENT 时，不再次调用 TrackMouseEvent，避免重置悬停计时器
        var alreadyBoth = ResolveNonClientLeaveTrackFlags(TmeHover | TmeLeave | TmeNonClient, sameWindow: true);
        Assert.False(alreadyBoth.ShouldTrack);
        Assert.Equal(TmeHover | TmeLeave | TmeNonClient, alreadyBoth.Flags);

        var alreadyLeave = ResolveNonClientLeaveTrackFlags(TmeLeave | TmeNonClient, sameWindow: true);
        Assert.False(alreadyLeave.ShouldTrack);

        // 若系统仅启用了 TME_HOVER | TME_NONCLIENT，按位并入 TME_LEAVE 保留原有悬停追踪
        var hoverOnly = ResolveNonClientLeaveTrackFlags(TmeHover | TmeNonClient, sameWindow: true);
        Assert.True(hoverOnly.ShouldTrack);
        Assert.Equal(TmeHover | TmeLeave | TmeNonClient, hoverOnly.Flags);

        // 客户区追踪或无追踪或其他窗口时，请求 TME_LEAVE | TME_NONCLIENT
        var clientLeave = ResolveNonClientLeaveTrackFlags(TmeLeave, sameWindow: true);
        Assert.True(clientLeave.ShouldTrack);
        Assert.Equal(TmeLeave | TmeNonClient, clientLeave.Flags);

        var otherWindow = ResolveNonClientLeaveTrackFlags(TmeHover | TmeLeave | TmeNonClient, sameWindow: false);
        Assert.True(otherWindow.ShouldTrack);
        Assert.Equal(TmeLeave | TmeNonClient, otherWindow.Flags);

        var none = ResolveNonClientLeaveTrackFlags(0, sameWindow: true);
        Assert.True(none.ShouldTrack);
        Assert.Equal(TmeLeave | TmeNonClient, none.Flags);
    }

    [Fact]
    public void Win32_normal_top_border_inset_reserves_1px_on_win11_for_snap_layouts_and_0_on_win10()
    {
        // #289：Windows 11 需保留 1px 顶部非客户区留白（位于系统 1px 外框边线之下），否则普通态悬停 HTMAXBUTTON 不会弹出 Snap Layouts
        Assert.Equal(1, ComputeNormalTopBorderInset(isWindows11: true));
        // #206：Windows 10 及更早系统必须保持 0，否则 DWM 会在窗口上方绘制一整条点不到的原生标题栏
        Assert.Equal(0, ComputeNormalTopBorderInset(isWindows11: false));
    }

    [Fact]
    public void Win32_extended_nccalcsize_preserves_side_and_bottom_resize_borders_while_removing_caption()
    {
        // Windows 10 普通窗口（normalTopInset = 0）：顶部恢复为 originalTop，避免原生标题栏溢出（#206）
        var win10Normal = ComputeExtendedClientRect(
            originalTop: 100,
            defaultLeft: 108,
            defaultTop: 131,
            defaultRight: 828,
            defaultBottom: 440,
            isMaximized: false,
            maximizedTopInset: 8,
            normalTopInset: ComputeNormalTopBorderInset(isWindows11: false));
        Assert.Equal((108, 100, 828, 440), win10Normal);

        // Windows 11 普通窗口（normalTopInset = 1）：保留 1px 顶部留白，使 clientTop > windowTop 以启用普通态 Snap Layouts（#289）
        var win11Normal = ComputeExtendedClientRect(
            originalTop: 100,
            defaultLeft: 108,
            defaultTop: 131,
            defaultRight: 828,
            defaultBottom: 440,
            isMaximized: false,
            maximizedTopInset: 8,
            normalTopInset: ComputeNormalTopBorderInset(isWindows11: true));
        Assert.Equal((108, 101, 828, 440), win11Normal);

        // 最大化：proposed = (-8, -8, 1928, 1048)，DefWindowProcW 得 (0, 23, 1920, 1040)，顶部加 8px 与工作区齐平（不受 normalTopInset 影响）
        var maximized = ComputeExtendedClientRect(
            originalTop: -8,
            defaultLeft: 0,
            defaultTop: 23,
            defaultRight: 1920,
            defaultBottom: 1040,
            isMaximized: true,
            maximizedTopInset: 8,
            normalTopInset: ComputeNormalTopBorderInset(isWindows11: true));
        Assert.Equal((0, 0, 1920, 1040), maximized);

        // 左半屏贴靠（非最大化）：Windows 10 顶边为 0，Windows 11 保留 1px 顶边使贴靠窗口仍可触发 Snap Layouts
        var win10Snapped = ComputeExtendedClientRect(
            originalTop: 0,
            defaultLeft: 0,
            defaultTop: 31,
            defaultRight: 960,
            defaultBottom: 1040,
            isMaximized: false,
            maximizedTopInset: 8,
            normalTopInset: 0);
        Assert.Equal((0, 0, 960, 1040), win10Snapped);

        var win11Snapped = ComputeExtendedClientRect(
            originalTop: 0,
            defaultLeft: 0,
            defaultTop: 31,
            defaultRight: 960,
            defaultBottom: 1040,
            isMaximized: false,
            maximizedTopInset: 8,
            normalTopInset: 1);
        Assert.Equal((0, 1, 960, 1040), win11Snapped);
    }

    [Theory]
    [InlineData(100, 1080, 767, 8, 31, true)]   // 100% DPI Win11
    [InlineData(150, 1080, 767, 12, 47, true)]  // 150% DPI Win11（#289 复现配置）
    [InlineData(200, 880, 560, 16, 62, true)]   // 200% DPI Win11（#289 原始报告配置）
    [InlineData(100, 720, 340, 8, 31, false)]   // 100% DPI Win10（#206）
    public void Win32_adjust_extended_window_rect_roundtrips_exact_client_size_across_dpis(
        int dpiPercent, int logicalW, int logicalH, int framePx, int captionWithFramePx, bool isWindows11)
    {
        double scale = dpiPercent / 100.0;
        int clientW = (int)Math.Round(logicalW * scale);
        int clientH = (int)Math.Round(logicalH * scale);
        int normalTopInset = ComputeNormalTopBorderInset(isWindows11);

        // AdjustWindowRectExForDpi 会在客户端 (0, 0, clientW, clientH) 四周扩出 (-framePx, -captionWithFramePx, clientW + framePx, clientH + framePx)
        var adjusted = AdjustExtendedWindowRect(
            originalTop: 0,
            adjustedLeft: -framePx,
            adjustedRight: clientW + framePx,
            adjustedBottom: clientH + framePx,
            normalTopInset: normalTopInset);

        Assert.Equal(-framePx, adjusted.Left);
        Assert.Equal(-normalTopInset, adjusted.Top);
        Assert.Equal(clientW + framePx, adjusted.Right);
        Assert.Equal(clientH + framePx, adjusted.Bottom);

        int outerW = adjusted.Right - adjusted.Left;
        int outerH = adjusted.Bottom - adjusted.Top;
        Assert.Equal(clientW + 2 * framePx, outerW);
        Assert.Equal(clientH + framePx + normalTopInset, outerH);

        // 随后 WM_NCCALCSIZE 收到窗口矩形 (100, 50, 100 + outerW, 50 + outerH)，往返后客户区尺寸应与请求像素级一致
        const int winLeft = 100, winTop = 50;
        int winRight = winLeft + outerW;
        int winBottom = winTop + outerH;
        var calcClient = ComputeExtendedClientRect(
            originalTop: winTop,
            defaultLeft: winLeft + framePx,
            defaultTop: winTop + captionWithFramePx,
            defaultRight: winRight - framePx,
            defaultBottom: winBottom - framePx,
            isMaximized: false,
            maximizedTopInset: framePx,
            normalTopInset: normalTopInset);

        Assert.Equal(winTop + normalTopInset, calcClient.Top);
        Assert.Equal(clientW, calcClient.Right - calcClient.Left);
        Assert.Equal(clientH, calcClient.Bottom - calcClient.Top);
    }

    [Fact]
    public void Win32_non_client_hit_test_with_win11_top_inset_and_high_dpi_returns_htmaxbutton_in_normal_and_maximized()
    {
        // #289 复现配置：150% DPI（scale = 1.5），1080×767 逻辑客户区（1620×1151 物理），外框 12px + Win11 顶部 1px 留白
        // windowRect = (100, 50, 1744, 1214)，clientOrigin = (112, 51)
        const double scale150 = 1.5;
        WindowHitTestKind ReproCallback(Point logicalPt) =>
            logicalPt.X >= 1005 && logicalPt.X < 1033 && logicalPt.Y >= 9 && logicalPt.Y < 37
                ? WindowHitTestKind.MaximizeButton
                : WindowHitTestKind.Default;

        // 普通态悬停在按钮中心（客户区顶下 34 物理像素 -> screenY = 51 + 34 = 85）→ HTMAXBUTTON
        int normalCenter = ResolveNonClientHitTest(
            screenX: 112 + 1528, screenY: 51 + 34,
            winLeft: 100, winTop: 50, winRight: 1744, winBottom: 1214,
            clientLogicalPoint: new Point((float)(1528 / scale150), (float)(34 / scale150)),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, ReproCallback);
        Assert.Equal(HtMaxButton, normalCenter);

        // 普通态悬停在窗口最顶 1px 外框（screenY = 50 -> clientY = -1）→ 保留顶部缩放 HTTOP
        int normalOuter1px = ResolveNonClientHitTest(
            screenX: 112 + 1528, screenY: 50,
            winLeft: 100, winTop: 50, winRight: 1744, winBottom: 1214,
            clientLogicalPoint: new Point((float)(1528 / scale150), (float)(-1 / scale150)),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, ReproCallback);
        Assert.Equal(HtTop, normalOuter1px);

        // #289 原始报告配置：200% DPI（scale = 2.0），贴顶 46×42 DIP 最大化按钮，外框 16px + Win11 顶部 1px 留白
        // windowRect = (100, 50, 1892, 1187)，clientOrigin = (116, 51)，clientWidth = 880 DIP (1760 px)
        const double scale200 = 2.0;
        WindowHitTestKind FlushTopCallback(Point logicalPt) => logicalPt switch
        {
            { X: >= 788 and < 834, Y: >= 0 and < 42 } => WindowHitTestKind.MaximizeButton,
            { X: >= 834 and < 880, Y: >= 0 and < 42 } => WindowHitTestKind.CloseButton,
            { Y: >= 0 and < 42 } => WindowHitTestKind.Caption,
            _ => WindowHitTestKind.Default,
        };

        // 贴顶最大化按钮在 clientY = 0（screenY = 51，位于顶部 10px 缩放带内）仍返回 HTMAXBUTTON，不被 HTTOP 抢走
        int flushTopMax = ResolveNonClientHitTest(
            screenX: 116 + 1620, screenY: 51,
            winLeft: 100, winTop: 50, winRight: 1892, winBottom: 1187,
            clientLogicalPoint: new Point((float)(1620 / scale200), 0f),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 16, borderY: 16, topBorderY: 10, FlushTopCallback);
        Assert.Equal(HtMaxButton, flushTopMax);

        // 同一行非按钮标题栏区域（clientY = 2 -> screenY = 53）保留 HTTOP 缩放能力
        int flushTopCaptionResize = ResolveNonClientHitTest(
            screenX: 116 + 400, screenY: 53,
            winLeft: 100, winTop: 50, winRight: 1892, winBottom: 1187,
            clientLogicalPoint: new Point((float)(400 / scale200), 1f),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 16, borderY: 16, topBorderY: 10, FlushTopCallback);
        Assert.Equal(HtTop, flushTopCaptionResize);

        // 最大化态贴顶最大化按钮（screenY = 0, clientY = 0）同样返回 HTMAXBUTTON
        int maximizedTopMax = ResolveNonClientHitTest(
            screenX: 1620, screenY: 0,
            winLeft: -16, winTop: -16, winRight: 2064, winBottom: 1504,
            clientLogicalPoint: new Point((float)(1620 / scale200), 0f),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: true,
            borderX: 16, borderY: 16, topBorderY: 10, FlushTopCallback);
        Assert.Equal(HtMaxButton, maximizedTopMax);
    }

    [Fact]
    public void Win32_non_client_hit_test_with_outer_frame_borders_separates_resize_ring_from_caption_buttons()
    {
        // 模拟 150% DPI：客户区 720×340 逻辑像素 = 1080×510 物理像素；窗口外框左右下各有 12px 原生非客户区边框，顶部 1px 留白
        // windowRect = (100, 50, 1204, 573)，clientOrigin = (112, 51)
        WindowHitTestKind Callback(Point logicalPt) => logicalPt switch
        {
            { X: >= 620 and < 664, Y: >= 10 and < 42 } => WindowHitTestKind.MaximizeButton,
            { X: >= 664 and < 708, Y: >= 10 and < 42 } => WindowHitTestKind.CloseButton,
            { Y: < 46 } => WindowHitTestKind.Caption,
            _ => WindowHitTestKind.Default,
        };

        // 最大化按钮中心：logical (642, 26) -> physical client (963, 39) -> screen (1075, 90)
        int maxHit = ResolveNonClientHitTest(
            screenX: 1075, screenY: 90,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 573,
            clientLogicalPoint: new Point(642, 26),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, Callback);
        Assert.Equal(HtMaxButton, maxHit);

        // 关闭按钮贴近右侧客户区边缘：logical (706, 26) -> screen (1171, 90)，位于 winRight - 12 = 1192 以内，不被 HTRIGHT 吞噬
        int closeHit = ResolveNonClientHitTest(
            screenX: 1171, screenY: 90,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 573,
            clientLogicalPoint: new Point(706, 26),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, Callback);
        Assert.Equal(HtClose, closeHit);

        // 客户区外侧右边框（1195 >= 1204 - 12）→ HTRIGHT
        int rightBorderHit = ResolveNonClientHitTest(
            screenX: 1195, screenY: 90,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 573,
            clientLogicalPoint: new Point(722, 26),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, Callback);
        Assert.Equal(HtRight, rightBorderHit);

        // 顶部 8px 缩放条（screenY = 53 < 50 + 8）→ HTTOP
        int topBorderHit = ResolveNonClientHitTest(
            screenX: 1075, screenY: 53,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 573,
            clientLogicalPoint: new Point(642, 2),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, Callback);
        Assert.Equal(HtTop, topBorderHit);
    }

    // ------------------------------------------------------------ macOS 纯逻辑

    [Fact]
    public void Mac_style_mask_enables_full_size_content_view_for_extended_client_area()
    {
        ulong ext = MacWindowChromeLogic.ComputeStyleMask(WindowDecorations.ExtendClientArea, resizable: true, canActivate: true);
        Assert.True((ext & MacWindowChromeLogic.StyleMaskTitled) != 0);
        Assert.True((ext & MacWindowChromeLogic.StyleMaskClosable) != 0);
        Assert.True((ext & MacWindowChromeLogic.StyleMaskFullSizeContentView) != 0);
        Assert.True((ext & MacWindowChromeLogic.StyleMaskResizable) != 0);

        ulong none = MacWindowChromeLogic.ComputeStyleMask(WindowDecorations.None, resizable: false, canActivate: false);
        Assert.True((none & MacWindowChromeLogic.StyleMaskTitled) == 0);
        Assert.True((none & MacWindowChromeLogic.StyleMaskFullSizeContentView) == 0);
        Assert.True((none & MacWindowChromeLogic.StyleMaskNonactivatingPanel) != 0);
    }

    [Theory]
    [InlineData(WindowBackdrop.None, -1L)]
    [InlineData(WindowBackdrop.Auto, MacWindowChromeLogic.MaterialWindowBackground)]
    [InlineData(WindowBackdrop.Mica, MacWindowChromeLogic.MaterialWindowBackground)]
    [InlineData(WindowBackdrop.MicaAlt, MacWindowChromeLogic.MaterialUnderWindowBackground)]
    [InlineData(WindowBackdrop.Acrylic, MacWindowChromeLogic.MaterialHudWindow)]
    [InlineData(WindowBackdrop.Vibrancy, MacWindowChromeLogic.MaterialSidebar)]
    [InlineData(WindowBackdrop.Glass, MacWindowChromeLogic.MaterialWindowBackground)]
    public void Mac_backdrop_maps_to_expected_visual_effect_material(WindowBackdrop backdrop, long expected)
    {
        Assert.Equal(expected, MacWindowChromeLogic.ResolveVisualEffectMaterial(backdrop));
    }

    [Fact]
    public void Mac_title_bar_insets_report_traffic_lights_only_in_non_fullscreen_extended_mode()
    {
        var normal = MacWindowChromeLogic.ComputeTitleBarInsets(
            WindowDecorations.ExtendClientArea, isFullScreen: false, windowHeight: 600, contentLayoutHeight: 572, zoomButtonMaxX: 66);
        Assert.Equal(78f, normal.Left);
        Assert.Equal(28f, normal.Top);
        Assert.Equal(0f, normal.Right);
        Assert.Equal(0f, normal.Bottom);

        Assert.Equal(Thickness.Zero, MacWindowChromeLogic.ComputeTitleBarInsets(
            WindowDecorations.ExtendClientArea, isFullScreen: true, windowHeight: 600, contentLayoutHeight: 572, zoomButtonMaxX: 66));
        Assert.Equal(Thickness.Zero, MacWindowChromeLogic.ComputeTitleBarInsets(
            WindowDecorations.System, isFullScreen: false, windowHeight: 600, contentLayoutHeight: 572, zoomButtonMaxX: 66));
    }

    [Fact]
    public void Mac_double_click_action_honors_apple_system_preference()
    {
        Assert.Equal(MacTitleBarDoubleClickAction.Maximize, MacWindowChromeLogic.ResolveDoubleClickAction(null));
        Assert.Equal(MacTitleBarDoubleClickAction.Maximize, MacWindowChromeLogic.ResolveDoubleClickAction(""));
        Assert.Equal(MacTitleBarDoubleClickAction.Maximize, MacWindowChromeLogic.ResolveDoubleClickAction("Maximize"));
        Assert.Equal(MacTitleBarDoubleClickAction.Maximize, MacWindowChromeLogic.ResolveDoubleClickAction("Fill"));
        Assert.Equal(MacTitleBarDoubleClickAction.Minimize, MacWindowChromeLogic.ResolveDoubleClickAction("Minimize"));
        Assert.Equal(MacTitleBarDoubleClickAction.Minimize, MacWindowChromeLogic.ResolveDoubleClickAction(" minimize "));
        Assert.Equal(MacTitleBarDoubleClickAction.None, MacWindowChromeLogic.ResolveDoubleClickAction("None"));
    }

    [Fact]
    public void Mac_theme_maps_to_ns_appearance_name()
    {
        Assert.Null(MacWindowChromeLogic.ResolveAppearanceName(WindowTheme.System));
        Assert.Equal("NSAppearanceNameAqua", MacWindowChromeLogic.ResolveAppearanceName(WindowTheme.Light));
        Assert.Equal("NSAppearanceNameDarkAqua", MacWindowChromeLogic.ResolveAppearanceName(WindowTheme.Dark));
    }

    [Fact]
    public void Mac_backdrop_kind_selects_liquid_glass_on_macos_26_and_falls_back_to_visual_effect()
    {
        Assert.Equal(MacBackdropKind.None, MacWindowChromeLogic.ResolveBackdropKind(WindowBackdrop.None, supportsLiquidGlass: true));
        Assert.Equal(MacBackdropKind.LiquidGlass, MacWindowChromeLogic.ResolveBackdropKind(WindowBackdrop.Glass, supportsLiquidGlass: true));
        Assert.Equal(MacBackdropKind.LiquidGlass, MacWindowChromeLogic.ResolveBackdropKind(WindowBackdrop.Auto, supportsLiquidGlass: true));
        Assert.Equal(MacBackdropKind.VisualEffect, MacWindowChromeLogic.ResolveBackdropKind(WindowBackdrop.Mica, supportsLiquidGlass: true));
        Assert.Equal(MacBackdropKind.VisualEffect, MacWindowChromeLogic.ResolveBackdropKind(WindowBackdrop.Vibrancy, supportsLiquidGlass: true));

        // 旧版 macOS（无 NSGlassEffectView）下 Glass / Auto 平滑回退 NSVisualEffectView
        Assert.Equal(MacBackdropKind.VisualEffect, MacWindowChromeLogic.ResolveBackdropKind(WindowBackdrop.Glass, supportsLiquidGlass: false));
        Assert.Equal(MacBackdropKind.VisualEffect, MacWindowChromeLogic.ResolveBackdropKind(WindowBackdrop.Auto, supportsLiquidGlass: false));
    }

    [Fact]
    public void Mac_corner_radius_and_titlebar_separator_resolve_expected_values()
    {
        Assert.Equal(0.0, MacWindowChromeLogic.ResolveCornerRadius(WindowCornerPreference.None, forLiquidGlass: false));
        Assert.Equal(6.0, MacWindowChromeLogic.ResolveCornerRadius(WindowCornerPreference.RoundSmall, forLiquidGlass: false));
        Assert.Equal(12.0, MacWindowChromeLogic.ResolveCornerRadius(WindowCornerPreference.Round, forLiquidGlass: false));
        Assert.Equal(-1.0, MacWindowChromeLogic.ResolveCornerRadius(WindowCornerPreference.Default, forLiquidGlass: false));
        Assert.Equal(16.0, MacWindowChromeLogic.ResolveCornerRadius(WindowCornerPreference.Default, forLiquidGlass: true));
        Assert.Equal(16.0, MacWindowChromeLogic.ResolveCornerRadius(WindowCornerPreference.Round, forLiquidGlass: true));

        Assert.Equal(MacWindowChromeLogic.TitlebarSeparatorNone, MacWindowChromeLogic.ResolveTitlebarSeparatorStyle(WindowDecorations.ExtendClientArea));
        Assert.Equal(MacWindowChromeLogic.TitlebarSeparatorAutomatic, MacWindowChromeLogic.ResolveTitlebarSeparatorStyle(WindowDecorations.System));

        Assert.True(MacWindowChromeLogic.SupportsCornerPreference(WindowDecorations.None, hasGlassEffectView: false));
        Assert.True(MacWindowChromeLogic.SupportsCornerPreference(WindowDecorations.None, hasGlassEffectView: true));
        Assert.False(MacWindowChromeLogic.SupportsCornerPreference(WindowDecorations.System, hasGlassEffectView: false));
        Assert.False(MacWindowChromeLogic.SupportsCornerPreference(WindowDecorations.ExtendClientArea, hasGlassEffectView: false));
        Assert.True(MacWindowChromeLogic.SupportsCornerPreference(WindowDecorations.System, hasGlassEffectView: true));
        Assert.True(MacWindowChromeLogic.SupportsCornerPreference(WindowDecorations.ExtendClientArea, hasGlassEffectView: true));
    }

    // ------------------------------------------------------------ X11 纯逻辑

    [Fact]
    public void X11_chrome_logic_maps_gtk_theme_variant_argb_blur_and_frame_extents()
    {
        Assert.Null(X11WindowChromeLogic.ResolveGtkThemeVariant(WindowTheme.System));
        Assert.Equal("light", X11WindowChromeLogic.ResolveGtkThemeVariant(WindowTheme.Light));
        Assert.Equal("dark", X11WindowChromeLogic.ResolveGtkThemeVariant(WindowTheme.Dark));

        Assert.False(X11WindowChromeLogic.RequiresArgbVisual(transparentBackground: false, WindowBackdrop.None));
        Assert.True(X11WindowChromeLogic.RequiresArgbVisual(transparentBackground: true, WindowBackdrop.None));
        Assert.True(X11WindowChromeLogic.RequiresArgbVisual(transparentBackground: false, WindowBackdrop.Mica));
        Assert.True(X11WindowChromeLogic.RequiresArgbVisual(transparentBackground: false, WindowBackdrop.Glass));

        Assert.True(X11WindowChromeLogic.ShouldEnableBlurBehind(WindowBackdrop.Acrylic, hasCompositor: true, hasArgbVisual: true));
        Assert.False(X11WindowChromeLogic.ShouldEnableBlurBehind(WindowBackdrop.None, hasCompositor: true, hasArgbVisual: true));
        Assert.False(X11WindowChromeLogic.ShouldEnableBlurBehind(WindowBackdrop.Acrylic, hasCompositor: false, hasArgbVisual: true));
        Assert.False(X11WindowChromeLogic.ShouldEnableBlurBehind(WindowBackdrop.Acrylic, hasCompositor: true, hasArgbVisual: false));

        var extents = X11WindowChromeLogic.ComputeGtkFrameExtents(new Thickness(12, 8, 12, 16), scale: 1.5);
        Assert.Equal((18L, 18L, 12L, 24L), extents);

        Assert.False(X11WindowChromeLogic.SupportsThemeOverride(0));
        Assert.True(X11WindowChromeLogic.SupportsThemeOverride(42));

        Assert.False(X11WindowChromeLogic.ShouldRefreshGtkFrameExtents(Thickness.Zero, appliedScale: 1.0, currentScale: 2.0));
        Assert.False(X11WindowChromeLogic.ShouldRefreshGtkFrameExtents(new Thickness(12), appliedScale: 1.5, currentScale: 1.5));
        Assert.True(X11WindowChromeLogic.ShouldRefreshGtkFrameExtents(new Thickness(12), appliedScale: 1.0, currentScale: 2.0));
    }

    // ------------------------------------------------------------ Headless 契约

    [Fact]
    public void Headless_window_tracks_backdrop_capabilities_and_title_bar_insets()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions
        {
            Decorations = WindowDecorations.ExtendClientArea,
            Backdrop = WindowBackdrop.Mica,
        });

        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.SystemBackdrop));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.NativeCaptionHitTest));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.ExtendedClientArea));
        Assert.Equal(WindowBackdrop.Mica, window.Backdrop);
        Assert.True(window.SetBackdrop(WindowBackdrop.Acrylic));
        Assert.Equal(WindowBackdrop.Acrylic, window.Backdrop);

        window.SimulatedTitleBarInsets = new Thickness(78, 28, 0, 0);
        Assert.Equal(new Thickness(78, 28, 0, 0), window.TitleBarInsets);

        Assert.True(window.ShowSystemMenu(new Point(40, 12)));
        Assert.Equal(1, window.SystemMenuRequestCount);
        Assert.Equal(new Point(40, 12), window.LastSystemMenuPosition);

        // 模拟不支持材质的受限平台时 SetBackdrop 返回 false
        window.SimulatedCapabilities &= ~WindowCapabilities.SystemBackdrop;
        Assert.False(window.SetBackdrop(WindowBackdrop.Vibrancy));
        Assert.Equal(WindowBackdrop.Acrylic, window.Backdrop);
    }

    [Fact]
    public void Headless_window_tracks_win11_frame_customization_and_capability_guards()
    {
        var platform = new HeadlessPlatform();
        var border = Color.Parse("#3b82f6");
        var caption = Color.Parse("#1e1e2e");
        var captionText = Color.Parse("#cdd6f4");

        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions
        {
            CornerPreference = WindowCornerPreference.RoundSmall,
            Theme = WindowTheme.Dark,
            BorderColor = border,
            TitleBarColor = caption,
            TitleBarTextColor = captionText,
        });

        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.WindowCornerPreference));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.WindowFrameCustomization));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.WindowThemeOverride));
        Assert.Equal(WindowCornerPreference.RoundSmall, window.CornerPreference);
        Assert.Equal(WindowTheme.Dark, window.Theme);
        Assert.Equal(border, window.BorderColor);
        Assert.Equal(caption, window.TitleBarColor);
        Assert.Equal(captionText, window.TitleBarTextColor);

        Assert.True(window.SetCornerPreference(WindowCornerPreference.None));
        Assert.True(window.SetTheme(WindowTheme.Light));
        Assert.True(window.SetBorderColor(Color.Transparent));
        Assert.True(window.SetTitleBarColor(null));
        Assert.True(window.SetTitleBarTextColor(Color.White));

        Assert.Equal(WindowCornerPreference.None, window.CornerPreference);
        Assert.Equal(WindowTheme.Light, window.Theme);
        Assert.Equal(Color.Transparent, window.BorderColor);
        Assert.Null(window.TitleBarColor);
        Assert.Equal(Color.White, window.TitleBarTextColor);

        // 模拟不支持自定义圆角/边框/主题的受限平台
        window.SimulatedCapabilities &= ~(WindowCapabilities.WindowCornerPreference
            | WindowCapabilities.WindowFrameCustomization
            | WindowCapabilities.WindowThemeOverride);
        Assert.False(window.SetCornerPreference(WindowCornerPreference.Round));
        Assert.False(window.SetTheme(WindowTheme.Dark));
        Assert.False(window.SetBorderColor(Color.Black));
        Assert.False(window.SetTitleBarColor(Color.Black));
        Assert.False(window.SetTitleBarTextColor(Color.Black));
        Assert.Equal(WindowCornerPreference.None, window.CornerPreference);
        Assert.Equal(WindowTheme.Light, window.Theme);
        Assert.Equal(Color.Transparent, window.BorderColor);
    }

    [Fact]
    public void Win32_suppresses_bare_Alt_SC_KEYMENU_only_when_no_native_menu_bar_is_present()
    {
        // Bare Alt release without native menu bar: suppress so invisible menu loop doesn't eat next key (#262).
        Assert.True(Win32WindowChromeLogic.ShouldSuppressSysCommandKeyMenu(Win32WindowChromeLogic.ScKeyMenu, IntPtr.Zero, hasNativeMenuBar: false));
        // Low 4 bits of wParam are reserved by Windows and masked out with 0xFFF0.
        Assert.True(Win32WindowChromeLogic.ShouldSuppressSysCommandKeyMenu(Win32WindowChromeLogic.ScKeyMenu | 0x0004u, IntPtr.Zero, hasNativeMenuBar: false));

        // Alt+Space (lParam == ' ') must remain allowed for system menu.
        Assert.False(Win32WindowChromeLogic.ShouldSuppressSysCommandKeyMenu(Win32WindowChromeLogic.ScKeyMenu, new IntPtr(' '), hasNativeMenuBar: false));

        // Native menu bar present: allow Alt menu activation and mnemonics.
        Assert.False(Win32WindowChromeLogic.ShouldSuppressSysCommandKeyMenu(Win32WindowChromeLogic.ScKeyMenu, IntPtr.Zero, hasNativeMenuBar: true));

        // Other WM_SYSCOMMAND values (Alt+F4 SC_CLOSE = 0xF060, SC_MINIMIZE = 0xF020) are never suppressed.
        Assert.False(Win32WindowChromeLogic.ShouldSuppressSysCommandKeyMenu(0xF060u, IntPtr.Zero, hasNativeMenuBar: false));
        Assert.False(Win32WindowChromeLogic.ShouldSuppressSysCommandKeyMenu(0xF020u, IntPtr.Zero, hasNativeMenuBar: false));
    }

    // ------------------------------------------------------------ ExcludeFromCapture

    [Fact]
    public void Window_capabilities_exclude_from_capture_uses_bit_21_and_is_opt_in()
    {
        Assert.Equal(1 << 21, (int)WindowCapabilities.ExcludeFromCapture);
        Assert.False(WindowCapabilities.StandardDesktop.HasFlag(WindowCapabilities.ExcludeFromCapture));
    }

    [Fact]
    public void Window_options_exclude_from_capture_defaults_to_false_and_clones_independently()
    {
        var defaults = new WindowOptions();
        Assert.False(defaults.ExcludeFromCapture);

        var options = new WindowOptions { ExcludeFromCapture = true };
        var clone = options.Clone();
        Assert.True(clone.ExcludeFromCapture);

        clone.ExcludeFromCapture = false;
        Assert.True(options.ExcludeFromCapture);
    }

    [Fact]
    public void Win32_display_affinity_maps_exclude_from_capture_flag()
    {
        Assert.Equal(0x00000000u, Win32WindowChromeLogic.WdaNone);
        Assert.Equal(0x00000011u, Win32WindowChromeLogic.WdaExcludeFromCapture);
        Assert.Equal(Win32WindowChromeLogic.WdaNone, Win32WindowChromeLogic.ResolveDisplayAffinity(false));
        Assert.Equal(Win32WindowChromeLogic.WdaExcludeFromCapture, Win32WindowChromeLogic.ResolveDisplayAffinity(true));
    }

    [Fact]
    public void Win32_display_affinity_nudge_action_respects_visibility_minimization_and_reentrancy()
    {
        // 正常可见且非重入：立即同步轻推（#315）
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.NudgeNow,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: true, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: false));

        // 已关闭或句柄为空：不执行
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.None,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: true, hasHandle: true, isVisible: true, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: false));
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.None,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: false, isVisible: true, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: false));

        // 隐藏、最小化、空客户区或交互式移动/缩放模态循环：推迟到重新可见/还原/退出拖拽
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.DeferUntilVisible,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: false, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: false));
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.DeferUntilVisible,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: true, isWindowVisible: false,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: false));
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.DeferUntilVisible,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: true, isWindowVisible: true,
                isMinimized: true, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: false));
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.DeferUntilVisible,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: true, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: false, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: false));
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.DeferUntilVisible,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: true, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: false, isInInteractiveResize: true));

        // 正在 WM_PAINT 或 WM_SIZE 重入：立刻投递到当前消息之后
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.PostNow,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: true, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: true,
                isInSizeMessage: false, isInInteractiveResize: false));
        Assert.Equal(
            Win32DisplayAffinityNudgeAction.PostNow,
            Win32WindowChromeLogic.ResolveDisplayAffinityNudgeAction(
                isClosed: false, hasHandle: true, isVisible: true, isWindowVisible: true,
                isMinimized: false, hasNonEmptyClientArea: true, isInPaint: false,
                isInSizeMessage: true, isInInteractiveResize: false));
    }

    [Fact]
    public void Win32_display_affinity_nudge_candidates_shrink_normal_by_1px_and_maximized_past_frame_inset()
    {
        // 普通窗口（600x400 客户区 + 8px 边框 / 31px 标题栏）：主候选高度 -1px，备用 +1px（#315）
        var normal = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            windowWidth: 616, windowHeight: 439, clientWidth: 600, clientHeight: 400,
            rightFrameInset: 8, bottomFrameInset: 8, isMaximized: false);
        Assert.True(normal.HasPrimary);
        Assert.Equal((616, 438), (normal.PrimaryWidth, normal.PrimaryHeight));
        Assert.True(normal.HasFallback);
        Assert.Equal((616, 440), (normal.FallbackWidth, normal.FallbackHeight));

        // 1px 高的普通窗口不能缩成 0px 客户区，主候选改为 +1px 高度
        var tiny = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            windowWidth: 616, windowHeight: 40, clientWidth: 600, clientHeight: 1,
            rightFrameInset: 8, bottomFrameInset: 8, isMaximized: false);
        Assert.True(tiny.HasPrimary);
        Assert.Equal((616, 41), (tiny.PrimaryWidth, tiny.PrimaryHeight));
        Assert.True(tiny.HasFallback);
        Assert.Equal((617, 40), (tiny.FallbackWidth, tiny.FallbackHeight));

        // 最大化窗口（100% DPI，工作区 1920x1040，外框 1936x1056，四边各溢出 8px）：
        // 仅缩 9px（-> 1047）仍大于工作区高度 1040 会被 Windows 忽略（#346）；
        // 必须缩减 windowHeight - workAreaHeight + 1 = 17px（-> 1039 < 1040），备用宽度缩减 17px（-> 1919 < 1920）
        var max100 = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            windowWidth: 1936, windowHeight: 1056, clientWidth: 1920, clientHeight: 1017,
            rightFrameInset: 8, bottomFrameInset: 8, isMaximized: true,
            workAreaWidth: 1920, workAreaHeight: 1040);
        Assert.True(max100.HasPrimary);
        Assert.Equal((1936, 1039), (max100.PrimaryWidth, max100.PrimaryHeight));
        Assert.True(max100.PrimaryHeight < 1040);
        Assert.True(max100.HasFallback);
        Assert.Equal((1919, 1056), (max100.FallbackWidth, max100.FallbackHeight));
        Assert.True(max100.FallbackWidth < 1920);

        // 未传入工作区尺寸时，最大化窗口按双边外框估算（2 * 8 + 1 = 17px），同样越过工作区边界
        var maxNoWorkArea = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            windowWidth: 1936, windowHeight: 1056, clientWidth: 1920, clientHeight: 1017,
            rightFrameInset: 8, bottomFrameInset: 8, isMaximized: true);
        Assert.True(maxNoWorkArea.HasPrimary);
        Assert.Equal((1936, 1039), (maxNoWorkArea.PrimaryWidth, maxNoWorkArea.PrimaryHeight));
        Assert.Equal((1919, 1056), (maxNoWorkArea.FallbackWidth, maxNoWorkArea.FallbackHeight));

        // 最大化扩展客户区（200% DPI，16px 外框 + 自动隐藏任务栏底部 2px 触发带 -> bottomFrameInset = 18）：
        // 验证与 ComputeMaximizedExtendedClientRect 联动时，主候选高度严格小于工作区（2160）且确实改变了客户区高度，而 1px 缩减不会。
        const int workLeft = 0, workTop = 0, workRight = 3840, workBottom = 2160;
        const int origLeft = -16, origTop = -16, origRight = 3856, origBottom = 2176;
        var origClient = Win32WindowChromeLogic.ComputeMaximizedExtendedClientRect(
            origLeft, origTop, origRight, origBottom, workLeft, workTop, workRight, workBottom, autoHideTaskbarEdge: 4);
        Assert.Equal(2158, origClient.Bottom - origClient.Top);

        // 只缩 1px：仍被钳回工作区 - 2px，客户区高度纹丝不动
        var onePxClient = Win32WindowChromeLogic.ComputeMaximizedExtendedClientRect(
            origLeft, origTop, origRight, origBottom - 1, workLeft, workTop, workRight, workBottom, autoHideTaskbarEdge: 4);
        Assert.Equal(origClient.Bottom - origClient.Top, onePxClient.Bottom - onePxClient.Top);

        // 使用候选高度：外框高度严格小于工作区（2192 - 33 = 2159 < 2160），且客户区高度实际缩减
        int rightInset = origRight - origClient.Right;
        int bottomInset = origBottom - origClient.Bottom;
        var max200 = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            origRight - origLeft, origBottom - origTop,
            origClient.Right - origClient.Left, origClient.Bottom - origClient.Top,
            rightInset, bottomInset, isMaximized: true,
            workAreaWidth: workRight - workLeft, workAreaHeight: workBottom - workTop);
        Assert.True(max200.HasPrimary);
        Assert.Equal(2159, max200.PrimaryHeight);
        Assert.True(max200.PrimaryHeight < workBottom - workTop);
        int nudgedBottom = origTop + max200.PrimaryHeight;
        var nudgedClient = Win32WindowChromeLogic.ComputeMaximizedExtendedClientRect(
            origLeft, origTop, origRight, nudgedBottom, workLeft, workTop, workRight, workBottom, autoHideTaskbarEdge: 4);
        Assert.True(nudgedClient.Bottom - nudgedClient.Top < origClient.Bottom - origClient.Top);

        // 无边框最大化（外框厚度 0，尺寸等于工作区）：主候选高度 -1px，备用宽度 -1px
        var maxBorderless = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            windowWidth: 1920, windowHeight: 1040, clientWidth: 1920, clientHeight: 1040,
            rightFrameInset: 0, bottomFrameInset: 0, isMaximized: true,
            workAreaWidth: 1920, workAreaHeight: 1040);
        Assert.True(maxBorderless.HasPrimary);
        Assert.Equal((1920, 1039), (maxBorderless.PrimaryWidth, maxBorderless.PrimaryHeight));
        Assert.Equal((1919, 1040), (maxBorderless.FallbackWidth, maxBorderless.FallbackHeight));

        // 极矮最大化窗口（shrinkY >= clientHeight）：改推宽度，不把客户区压成 <= 0
        var narrowMax = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            windowWidth: 200, windowHeight: 20, clientWidth: 184, clientHeight: 5,
            rightFrameInset: 8, bottomFrameInset: 8, isMaximized: true,
            workAreaWidth: 184, workAreaHeight: 4);
        Assert.True(narrowMax.HasPrimary);
        Assert.Equal((183, 20), (narrowMax.PrimaryWidth, narrowMax.PrimaryHeight));

        // 空/非法尺寸返回 HasPrimary = false
        var empty = Win32WindowChromeLogic.ComputeDisplayAffinityNudgeCandidates(
            windowWidth: 0, windowHeight: 0, clientWidth: 0, clientHeight: 0,
            rightFrameInset: 8, bottomFrameInset: 8, isMaximized: false);
        Assert.False(empty.HasPrimary);
    }

    [Fact]
    public void Mac_sharing_type_maps_exclude_from_capture_flag()
    {
        Assert.Equal(0UL, MacWindowChromeLogic.SharingNone);
        Assert.Equal(1UL, MacWindowChromeLogic.SharingReadOnly);
        Assert.Equal(MacWindowChromeLogic.SharingReadOnly, MacWindowChromeLogic.ResolveSharingType(false));
        Assert.Equal(MacWindowChromeLogic.SharingNone, MacWindowChromeLogic.ResolveSharingType(true));
    }

    [Fact]
    public void Headless_window_tracks_exclude_from_capture_and_capability_guard()
    {
        var platform = new HeadlessPlatform();
        using var defaultWindow = (HeadlessWindow)platform.CreateWindow(new WindowOptions());
        Assert.True(defaultWindow.Capabilities.HasFlag(WindowCapabilities.ExcludeFromCapture));
        Assert.False(defaultWindow.ExcludeFromCapture);
        Assert.True(defaultWindow.SetExcludeFromCapture(true));
        Assert.True(defaultWindow.ExcludeFromCapture);
        Assert.True(defaultWindow.SetExcludeFromCapture(false));
        Assert.False(defaultWindow.ExcludeFromCapture);

        using var excludedWindow = (HeadlessWindow)platform.CreateWindow(new WindowOptions { ExcludeFromCapture = true });
        Assert.True(excludedWindow.ExcludeFromCapture);

        // 模拟不支持 ExcludeFromCapture 的平台（如 Linux X11 / Wayland / 旧版 Windows 10）
        excludedWindow.SimulatedCapabilities &= ~WindowCapabilities.ExcludeFromCapture;
        Assert.False(excludedWindow.Capabilities.HasFlag(WindowCapabilities.ExcludeFromCapture));
        Assert.False(excludedWindow.SetExcludeFromCapture(false));
        Assert.True(excludedWindow.ExcludeFromCapture);
    }

    [Fact]
    public void Win32_borderless_resize_workaround_covers_all_resize_hits_and_guards_state()
    {
        // WindowDecorations.None 下 NonClientHitTest 返回 Resize* 时，WM_NCLBUTTONDOWN 须触发临时 WS_THICKFRAME 绕过（#341）
        int[] resizeHits =
        [
            HtLeft, HtRight, HtTop, HtTopLeft, HtTopRight, HtBottom, HtBottomLeft, HtBottomRight,
        ];
        foreach (int ht in resizeHits)
        {
            Assert.True(IsResizeBorderHit(ht));
            Assert.True(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDown, ht,
                borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
            // 双击不进入拖拽缩放循环
            Assert.False(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDblClk, ht,
                borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
            // 扩展客户区/标准窗口已带 WS_THICKFRAME，不走无边框绕过
            Assert.False(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDown, ht,
                borderless: false, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
            // 不可缩放、全屏、最大化、重入时均不触发
            Assert.False(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDown, ht,
                borderless: true, resizable: false, fullScreen: false, isMaximized: false, inBorderlessResize: false));
            Assert.False(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDown, ht,
                borderless: true, resizable: true, fullScreen: true, isMaximized: false, inBorderlessResize: false));
            Assert.False(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDown, ht,
                borderless: true, resizable: true, fullScreen: false, isMaximized: true, inBorderlessResize: false));
            Assert.False(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDown, ht,
                borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: true));
        }

        // 非缩放命中码不触发绕过
        foreach (int nonResize in new[] { HtNowhere, HtClient, HtCaption, HtSysMenu, HtMinButton, HtMaxButton, HtClose })
        {
            Assert.False(IsResizeBorderHit(nonResize));
            Assert.False(ShouldUseBorderlessResizeWorkaround(
                WmNcLButtonDown, nonResize,
                borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
        }

        // 系统菜单 SC_SIZE（含低 4 位子方向）在无边框可缩放正常态下同样触发绕过
        Assert.True(ShouldUseBorderlessSysCommandSizeWorkaround(
            ScSize, borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
        Assert.True(ShouldUseBorderlessSysCommandSizeWorkaround(
            ScSize | 0x0008u, borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
        Assert.False(ShouldUseBorderlessSysCommandSizeWorkaround(
            ScKeyMenu, borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
        Assert.False(ShouldUseBorderlessSysCommandSizeWorkaround(
            ScSize, borderless: false, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: false));
        Assert.False(ShouldUseBorderlessSysCommandSizeWorkaround(
            ScSize, borderless: true, resizable: false, fullScreen: false, isMaximized: false, inBorderlessResize: false));
        Assert.False(ShouldUseBorderlessSysCommandSizeWorkaround(
            ScSize, borderless: true, resizable: true, fullScreen: false, isMaximized: true, inBorderlessResize: false));
        Assert.False(ShouldUseBorderlessSysCommandSizeWorkaround(
            ScSize, borderless: true, resizable: true, fullScreen: false, isMaximized: false, inBorderlessResize: true));

        // 结束无边框临时缩放时仅撤回临时添加的 WS_THICKFRAME，不覆写循环期间变更的其他样式位
        uint initialPopup = ComputeWindowStyle(WindowDecorations.None, resizable: true);
        Assert.Equal(0u, initialPopup & WsThickFrame);
        const uint wsMaximize = 0x01000000u;
        uint styleDuringSnap = initialPopup | WsThickFrame | wsMaximize;
        Assert.Equal(initialPopup | wsMaximize, RestoreStyleAfterBorderlessResize(styleDuringSnap, initialPopup));
        // 若进入前本就含 WS_THICKFRAME，则原样保留
        uint alreadyThick = initialPopup | WsThickFrame;
        Assert.Equal(alreadyThick, RestoreStyleAfterBorderlessResize(alreadyThick, alreadyThick));
    }

    [Fact]
    public void Win32_borderless_resize_cursor_maps_all_eight_directions()
    {
        (int Hit, CursorShape Expected)[] cases =
        [
            (HtLeft, CursorShape.ResizeHorizontal),
            (HtRight, CursorShape.ResizeHorizontal),
            (HtTop, CursorShape.ResizeVertical),
            (HtBottom, CursorShape.ResizeVertical),
            (HtTopLeft, CursorShape.ResizeNwse),
            (HtBottomRight, CursorShape.ResizeNwse),
            (HtTopRight, CursorShape.ResizeNesw),
            (HtBottomLeft, CursorShape.ResizeNesw),
        ];

        foreach (var (hit, expected) in cases)
        {
            Assert.True(ShouldResolveBorderlessResizeCursor(
                hit, borderless: true, resizable: true, fullScreen: false, isMaximized: false, out var cursor));
            Assert.Equal(expected, cursor);
            Assert.False(ShouldResolveBorderlessResizeCursor(
                hit, borderless: false, resizable: true, fullScreen: false, isMaximized: false, out _));
            Assert.False(ShouldResolveBorderlessResizeCursor(
                hit, borderless: true, resizable: false, fullScreen: false, isMaximized: false, out _));
            Assert.False(ShouldResolveBorderlessResizeCursor(
                hit, borderless: true, resizable: true, fullScreen: false, isMaximized: true, out _));
        }

        Assert.False(ShouldResolveBorderlessResizeCursor(
            HtCaption, borderless: true, resizable: true, fullScreen: false, isMaximized: false, out _));
        Assert.False(ShouldResolveBorderlessResizeCursor(
            HtClient, borderless: true, resizable: true, fullScreen: false, isMaximized: false, out _));
    }

    [Fact]
    public void Base_window_impl_defaults_exclude_from_capture_to_unsupported()
    {
        using var minimal = new MinimalWindowImpl();
        Assert.False(minimal.Capabilities.HasFlag(WindowCapabilities.ExcludeFromCapture));
        Assert.False(minimal.ExcludeFromCapture);
        Assert.False(minimal.SetExcludeFromCapture(true));
        Assert.False(minimal.SetExcludeFromCapture(false));
        Assert.False(minimal.ExcludeFromCapture);
    }

    sealed class MinimalWindowImpl : WindowImpl
    {
        public override AwAUI.Graphics.NativeSurface Surface => throw new NotSupportedException();
        public override Size ClientSize => new(100, 100);
        public override double RenderScale => 1.0;
        public override void Show() { }
        public override void Close() { }
        public override void SetTitle(string title) { }
        public override void RequestFrame() { }
    }
}
