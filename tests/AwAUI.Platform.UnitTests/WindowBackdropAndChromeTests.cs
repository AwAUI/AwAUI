using AwAUI.Headless;
using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.Win32;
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
        Assert.Equal(WsPopup | WsClipChildren, none);
    }

    [Theory]
    [InlineData(WindowBackdrop.None, DwmSbtNone)]
    [InlineData(WindowBackdrop.Auto, DwmSbtAuto)]
    [InlineData(WindowBackdrop.Mica, DwmSbtMainWindow)]
    [InlineData(WindowBackdrop.MicaAlt, DwmSbtTabbedWindow)]
    [InlineData(WindowBackdrop.Acrylic, DwmSbtTransientWindow)]
    [InlineData(WindowBackdrop.Vibrancy, DwmSbtTransientWindow)]
    public void Win32_backdrop_maps_to_expected_dwm_system_backdrop_type(WindowBackdrop backdrop, int expected)
    {
        Assert.Equal(expected, ResolveSystemBackdropType(backdrop));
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
    public void Win32_normal_top_border_inset_applies_1px_only_on_win10_normal_without_backdrop()
    {
        Assert.Equal(1, ComputeNormalTopBorderInset(isWindows11: false, isMaximized: false, isFullScreen: false, WindowBackdrop.None));
        Assert.Equal(0, ComputeNormalTopBorderInset(isWindows11: true, isMaximized: false, isFullScreen: false, WindowBackdrop.None));
        Assert.Equal(0, ComputeNormalTopBorderInset(isWindows11: false, isMaximized: true, isFullScreen: false, WindowBackdrop.None));
        Assert.Equal(0, ComputeNormalTopBorderInset(isWindows11: false, isMaximized: false, isFullScreen: true, WindowBackdrop.None));
        Assert.Equal(0, ComputeNormalTopBorderInset(isWindows11: false, isMaximized: false, isFullScreen: false, WindowBackdrop.Mica));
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

        // 顶部 2px 边缘在普通态优先缩放（HTTOP）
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
    public void Win32_extended_nccalcsize_preserves_side_and_bottom_resize_borders_while_removing_caption()
    {
        // Win11 普通窗口：DefWindowProcW 扣除左右/底部 8px 与顶部 31px 标题栏，恢复顶部为 originalTop（0px 留白）
        var win11Normal = ComputeExtendedClientRect(
            originalTop: 100,
            defaultLeft: 108,
            defaultTop: 131,
            defaultRight: 828,
            defaultBottom: 440,
            isMaximized: false,
            maximizedTopInset: 8,
            normalTopInset: 0);
        Assert.Equal((108, 100, 828, 440), win11Normal);

        // Win10 普通无材质窗口：保留顶部 1px 焦点边线
        var win10Normal = ComputeExtendedClientRect(
            originalTop: 100,
            defaultLeft: 108,
            defaultTop: 131,
            defaultRight: 828,
            defaultBottom: 440,
            isMaximized: false,
            maximizedTopInset: 8,
            normalTopInset: 1);
        Assert.Equal((108, 101, 828, 440), win10Normal);

        // Win11 最大化：proposed = (-8, -8, 1928, 1048)，DefWindowProcW 得 (0, 23, 1920, 1040)，顶部加 8px 与工作区齐平
        var win11Maximized = ComputeExtendedClientRect(
            originalTop: -8,
            defaultLeft: 0,
            defaultTop: 23,
            defaultRight: 1920,
            defaultBottom: 1040,
            isMaximized: true,
            maximizedTopInset: 8,
            normalTopInset: 0);
        Assert.Equal((0, 0, 1920, 1040), win11Maximized);

        // Win11 左半屏贴靠：proposed = (-8, 0, 968, 1048)，DefWindowProcW 得 (0, 31, 960, 1040)，客户区像素级对齐屏幕边缘不裁切
        var win11Snapped = ComputeExtendedClientRect(
            originalTop: 0,
            defaultLeft: 0,
            defaultTop: 31,
            defaultRight: 960,
            defaultBottom: 1040,
            isMaximized: false,
            maximizedTopInset: 8,
            normalTopInset: 0);
        Assert.Equal((0, 0, 960, 1040), win11Snapped);
    }

    [Fact]
    public void Win32_adjust_extended_window_rect_strips_system_caption_while_keeping_side_and_bottom_borders()
    {
        // 请求 720×340 客户区，AdjustWindowRectExForDpi 扩成 (-8, -31, 728, 348)
        var win11 = AdjustExtendedWindowRect(
            originalTop: 0,
            adjustedLeft: -8,
            adjustedTop: -31,
            adjustedRight: 728,
            adjustedBottom: 348,
            normalTopInset: 0);
        Assert.Equal((-8, 0, 728, 348), win11);
        Assert.Equal(736, win11.Right - win11.Left);
        Assert.Equal(348, win11.Bottom - win11.Top);

        var win10 = AdjustExtendedWindowRect(
            originalTop: 0,
            adjustedLeft: -8,
            adjustedTop: -31,
            adjustedRight: 728,
            adjustedBottom: 348,
            normalTopInset: 1);
        Assert.Equal((-8, -1, 728, 348), win10);
        Assert.Equal(349, win10.Bottom - win10.Top);
    }

    [Fact]
    public void Win32_non_client_hit_test_with_outer_frame_borders_separates_resize_ring_from_caption_buttons()
    {
        // 模拟 150% DPI：客户区 720×340 逻辑像素 = 1080×510 物理像素；窗口外框左右下各有 12px 原生非客户区边框
        // windowRect = (100, 50, 1204, 572)，clientOrigin = (112, 50)
        WindowHitTestKind Callback(Point logicalPt) => logicalPt switch
        {
            { X: >= 620 and < 664, Y: >= 10 and < 42 } => WindowHitTestKind.MaximizeButton,
            { X: >= 664 and < 708, Y: >= 10 and < 42 } => WindowHitTestKind.CloseButton,
            { Y: < 46 } => WindowHitTestKind.Caption,
            _ => WindowHitTestKind.Default,
        };

        // 最大化按钮中心：logical (642, 26) -> physical client (963, 39) -> screen (1075, 89)
        int maxHit = ResolveNonClientHitTest(
            screenX: 1075, screenY: 89,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 572,
            clientLogicalPoint: new Point(642, 26),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, Callback);
        Assert.Equal(HtMaxButton, maxHit);

        // 关闭按钮贴近右侧客户区边缘：logical (706, 26) -> screen (1171, 89)，位于 winRight - 12 = 1192 以内，不被 HTRIGHT 吞噬
        int closeHit = ResolveNonClientHitTest(
            screenX: 1171, screenY: 89,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 572,
            clientLogicalPoint: new Point(706, 26),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, Callback);
        Assert.Equal(HtClose, closeHit);

        // 客户区外侧右边框（1195 >= 1204 - 12）→ HTRIGHT
        int rightBorderHit = ResolveNonClientHitTest(
            screenX: 1195, screenY: 89,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 572,
            clientLogicalPoint: new Point(722, 26),
            WindowDecorations.ExtendClientArea, resizable: true, isMaximized: false,
            borderX: 12, borderY: 12, topBorderY: 8, Callback);
        Assert.Equal(HtRight, rightBorderHit);

        // 顶部 8px 缩放条（screenY = 53 < 50 + 8）→ HTTOP
        int topBorderHit = ResolveNonClientHitTest(
            screenX: 1075, screenY: 53,
            winLeft: 100, winTop: 50, winRight: 1204, winBottom: 572,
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
}
