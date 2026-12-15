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
