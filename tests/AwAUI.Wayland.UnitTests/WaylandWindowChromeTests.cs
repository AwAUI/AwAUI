using AwAUI.Platform;
using AwAUI.Wayland;

namespace AwAUI.Wayland.UnitTests;

/// <summary>
/// Wayland 背景模糊协议选择（<c>ext-background-effect-v1</c> / <c>org_kde_kwin_blur_manager</c>）、
/// GNOME Mutter 无服务端装饰回退探测与 <c>xdg_surface.set_window_geometry</c> 几何换算测试（design/58，D97）。
/// </summary>
public unsafe class WaylandWindowChromeTests
{
    [Fact]
    public void Blur_protocol_prefers_ext_background_effect_v1_and_falls_back_to_kde_blur()
    {
        Assert.Equal(
            WaylandBlurProtocol.None,
            WaylandWindowChromeLogic.ResolveBlurProtocol(WindowBackdrop.None, hasExtBackgroundEffectBlur: true, hasKdeKwinBlur: true));

        Assert.Equal(
            WaylandBlurProtocol.ExtBackgroundEffectV1,
            WaylandWindowChromeLogic.ResolveBlurProtocol(WindowBackdrop.Mica, hasExtBackgroundEffectBlur: true, hasKdeKwinBlur: true));

        Assert.Equal(
            WaylandBlurProtocol.ExtBackgroundEffectV1,
            WaylandWindowChromeLogic.ResolveBlurProtocol(WindowBackdrop.Glass, hasExtBackgroundEffectBlur: true, hasKdeKwinBlur: false));

        Assert.Equal(
            WaylandBlurProtocol.KdeKwinBlur,
            WaylandWindowChromeLogic.ResolveBlurProtocol(WindowBackdrop.Acrylic, hasExtBackgroundEffectBlur: false, hasKdeKwinBlur: true));

        Assert.Equal(
            WaylandBlurProtocol.None,
            WaylandWindowChromeLogic.ResolveBlurProtocol(WindowBackdrop.Vibrancy, hasExtBackgroundEffectBlur: false, hasKdeKwinBlur: false));
    }

    [Fact]
    public void Uses_client_side_decorations_detects_gnome_missing_ssd_and_explicit_csd_configure()
    {
        // GNOME Mutter 不通告 zxdg_decoration_manager_v1：即便请求 System 也实际处于 CSD
        Assert.True(WaylandWindowChromeLogic.ResolveUsesClientSideDecorations(
            WindowDecorations.System, hasDecorationManager: false, configuredMode: 0));

        // KWin 协商 SSD（mode = 2）→ 服务端装饰
        Assert.False(WaylandWindowChromeLogic.ResolveUsesClientSideDecorations(
            WindowDecorations.System, hasDecorationManager: true, configuredMode: WaylandWindowChromeLogic.DecorationModeServerSide));

        // 合成器显式强制 CSD（mode = 1）→ 客户端装饰
        Assert.True(WaylandWindowChromeLogic.ResolveUsesClientSideDecorations(
            WindowDecorations.System, hasDecorationManager: true, configuredMode: WaylandWindowChromeLogic.DecorationModeClientSide));

        // 请求 ExtendClientArea / None 始终为客户端装饰
        Assert.True(WaylandWindowChromeLogic.ResolveUsesClientSideDecorations(
            WindowDecorations.ExtendClientArea, hasDecorationManager: true, configuredMode: WaylandWindowChromeLogic.DecorationModeServerSide));
        Assert.True(WaylandWindowChromeLogic.ResolveUsesClientSideDecorations(
            WindowDecorations.None, hasDecorationManager: true, configuredMode: WaylandWindowChromeLogic.DecorationModeServerSide));
    }

    [Fact]
    public void Window_geometry_subtracts_csd_shadow_insets_with_positive_clamp()
    {
        var geom = WaylandWindowChromeLogic.ComputeWindowGeometry(new Size(800, 600), new Thickness(16, 12, 16, 20));
        Assert.Equal((16, 12, 768, 568), geom);

        var clamped = WaylandWindowChromeLogic.ComputeWindowGeometry(new Size(20, 20), new Thickness(30, 30, 30, 30));
        Assert.Equal((30, 30, 1, 1), clamped);
    }

    [Fact]
    public void Wayland_protocol_interfaces_for_blur_and_toplevel_icon_are_initialized()
    {
        Assert.True(WlProtocols.ExtBackgroundEffectManagerV1 != null);
        Assert.True(WlProtocols.ExtBackgroundEffectSurfaceV1 != null);
        Assert.True(WlProtocols.OrgKdeKwinBlurManager != null);
        Assert.True(WlProtocols.OrgKdeKwinBlur != null);
        Assert.True(WlProtocols.XdgToplevelIconManagerV1 != null);
        Assert.True(WlProtocols.XdgToplevelIconV1 != null);
    }
}
