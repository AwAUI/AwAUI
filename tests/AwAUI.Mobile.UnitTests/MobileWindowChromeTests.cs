using AwAUI.Android;
using AwAUI.HarmonyOS;
using AwAUI.iOS;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

/// <summary>
/// HarmonyOS、iOS 与 Android 的窗口系统材质、圆角偏好、窗口主题覆写与标题栏避让区单元测试（design/58，D98）。
/// </summary>
public class MobileWindowChromeTests
{
    sealed class RecordingOhosBridge : OhosHostBridge
    {
        public readonly List<(int WindowId, bool Transparent)> TransparentCalls = [];
        public readonly List<(int WindowId, OhosWindowBackdrop Backdrop)> BackdropCalls = [];
        public readonly List<(int WindowId, double Radius)> CornerRadiusCalls = [];
        public readonly List<(int WindowId, WindowTheme Theme)> ThemeCalls = [];
        public readonly List<(int WindowId, Color? Bg, Color? Text)> TitleBarColorCalls = [];

        public override void SetTransparentBackground(int windowId, bool transparent) =>
            TransparentCalls.Add((windowId, transparent));

        public override void SetWindowBackdrop(int windowId, OhosWindowBackdrop backdrop) =>
            BackdropCalls.Add((windowId, backdrop));

        public override void SetWindowCornerRadius(int windowId, double radiusDip) =>
            CornerRadiusCalls.Add((windowId, radiusDip));

        public override void SetWindowTheme(int windowId, WindowTheme theme) =>
            ThemeCalls.Add((windowId, theme));

        public override void SetWindowTitleBarColors(int windowId, Color? backgroundColor, Color? textColor) =>
            TitleBarColorCalls.Add((windowId, backgroundColor, textColor));
    }

    sealed class RecordingLifecycleEvents : IWindowEvents, IWindowLifecycleEvents
    {
        public readonly List<Thickness> TitleBarInsetsHistory = [];
        public void OnFrame(TimeSpan timestamp) { }
        public void OnResized(Size clientSize, double scale) { }
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) { }
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested() => true;
        public void OnClosed() { }
        public void OnLifecycle(AppLifecycle state) { }
        public void OnActivated(bool active) { }
        public void OnSafeAreaChanged(Thickness safeArea) { }
        public void OnTitleBarInsetsChanged(Thickness insets) => TitleBarInsetsHistory.Add(insets);
        public void OnSurfaceLost() { }
        public void OnSurfaceRestored() { }
    }

    [Fact]
    public void HarmonyOS_window_wires_backdrop_transparency_corners_theme_colors_and_titlebar_insets()
    {
        var bridge = new RecordingOhosBridge();
        var platform = new OhosPlatform(bridge);
        var lifecycle = new RecordingLifecycleEvents();

        using var window = (OhosWindow)platform.CreateWindow(new WindowOptions
        {
            Size = new Size(1000, 680),
            Decorations = WindowDecorations.ExtendClientArea,
            Backdrop = WindowBackdrop.Glass,
            CornerPreference = WindowCornerPreference.RoundSmall,
            Theme = WindowTheme.Dark,
            TitleBarColor = Color.Parse("#181825"),
            TitleBarTextColor = Color.Parse("#cdd6f4"),
        });
        window.Events = lifecycle;

        // 能力位完整声明
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.SystemBackdrop));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.ExtendedClientArea));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.WindowCornerPreference));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.WindowThemeOverride));
        Assert.True(window.Capabilities.HasFlag(WindowCapabilities.WindowFrameCustomization));
        Assert.True(window.UsesClientSideDecorations);

        // 启用 Backdrop（即便未手动设 TransparentBackground）自动调用 SetTransparentBackground(true)
        Assert.Contains((0, true), bridge.TransparentCalls);
        Assert.Contains((0, OhosWindowBackdrop.RegularGlass), bridge.BackdropCalls);
        Assert.Contains((0, 8.0), bridge.CornerRadiusCalls);
        Assert.Contains((0, WindowTheme.Dark), bridge.ThemeCalls);
        Assert.Single(bridge.TitleBarColorCalls);

        // 鸿蒙 PC 右上角三键矩形（物理像素按 RenderScale 换算逻辑像素）自动换算为跨平台 TitleBarInsets 并触发事件
        double s = window.RenderScale;
        window.NotifyTitleButtonRectChanged(leftPx: 860 * s, topPx: 0, widthPx: 140 * s, heightPx: 40 * s);
        Assert.Equal(new Thickness(0, 40, 140, 0), window.TitleBarInsets);
        Assert.Single(lifecycle.TitleBarInsetsHistory);
        Assert.Equal(new Thickness(0, 40, 140, 0), lifecycle.TitleBarInsetsHistory[0]);

        // 运行时动态切换圆角、主题与材质
        Assert.True(window.SetCornerPreference(WindowCornerPreference.Round));
        Assert.Equal(16.0, window.CornerRadius);
        Assert.True(window.SetCornerPreference(WindowCornerPreference.Default));
        Assert.Equal(WindowCornerPreference.Default, window.CornerPreference);
        Assert.Equal(0.0, window.CornerRadius);
        Assert.Contains((0, 0.0), bridge.CornerRadiusCalls);
        Assert.True(window.SetTheme(WindowTheme.Light));
        Assert.Equal(WindowTheme.Light, window.Theme);
        Assert.True(window.SetBackdrop(WindowBackdrop.None));
        Assert.Contains((0, false), bridge.TransparentCalls);
    }

    [Fact]
    public void HarmonyOS_corner_radius_logic_distinguishes_initial_default_from_reset()
    {
        Assert.Equal(-1.0, OhosWindowChromeLogic.ResolveCornerRadiusDip(WindowCornerPreference.Default, hasCustomCornerRadius: false));
        Assert.Equal(0.0, OhosWindowChromeLogic.ResolveCornerRadiusDip(WindowCornerPreference.Default, hasCustomCornerRadius: true));
        Assert.Equal(0.0, OhosWindowChromeLogic.ResolveCornerRadiusDip(WindowCornerPreference.None, hasCustomCornerRadius: false));
        Assert.Equal(8.0, OhosWindowChromeLogic.ResolveCornerRadiusDip(WindowCornerPreference.RoundSmall, hasCustomCornerRadius: false));
        Assert.Equal(16.0, OhosWindowChromeLogic.ResolveCornerRadiusDip(WindowCornerPreference.Round, hasCustomCornerRadius: false));
    }

    [Fact]
    public void Ios_theme_and_backdrop_mappings_cover_standard_and_liquid_glass_paths()
    {
        Assert.Equal(0, IosInputMapping.ResolveUserInterfaceStyle(WindowTheme.System));
        Assert.Equal(1, IosInputMapping.ResolveUserInterfaceStyle(WindowTheme.Light));
        Assert.Equal(2, IosInputMapping.ResolveUserInterfaceStyle(WindowTheme.Dark));

        Assert.Equal(-1, IosInputMapping.ResolveBlurEffectStyle(WindowBackdrop.None));
        Assert.Equal(8, IosInputMapping.ResolveBlurEffectStyle(WindowBackdrop.Mica));
        Assert.Equal(9, IosInputMapping.ResolveBlurEffectStyle(WindowBackdrop.MicaAlt));
        Assert.Equal(7, IosInputMapping.ResolveBlurEffectStyle(WindowBackdrop.Acrylic));
        Assert.Equal(10, IosInputMapping.ResolveBlurEffectStyle(WindowBackdrop.Vibrancy));
        Assert.Equal(8, IosInputMapping.ResolveBlurEffectStyle(WindowBackdrop.Glass));

        Assert.True(IosInputMapping.PrefersLiquidGlass(WindowBackdrop.Glass));
        Assert.True(IosInputMapping.PrefersLiquidGlass(WindowBackdrop.Auto));
        Assert.False(IosInputMapping.PrefersLiquidGlass(WindowBackdrop.Acrylic));
        Assert.False(IosInputMapping.PrefersLiquidGlass(WindowBackdrop.None));
    }

    [Fact]
    public void Android_night_mode_and_background_blur_radius_mappings_scale_with_density()
    {
        Assert.Equal(0, AndroidInputMapping.ResolveApplicationNightMode(WindowTheme.System));
        Assert.Equal(1, AndroidInputMapping.ResolveApplicationNightMode(WindowTheme.Light));
        Assert.Equal(2, AndroidInputMapping.ResolveApplicationNightMode(WindowTheme.Dark));

        Assert.Equal(0, AndroidInputMapping.ResolveBackgroundBlurRadiusPx(WindowBackdrop.None, density: 2.0));
        Assert.Equal(56, AndroidInputMapping.ResolveBackgroundBlurRadiusPx(WindowBackdrop.Mica, density: 2.0));
        Assert.Equal(72, AndroidInputMapping.ResolveBackgroundBlurRadiusPx(WindowBackdrop.MicaAlt, density: 2.0));
        Assert.Equal(48, AndroidInputMapping.ResolveBackgroundBlurRadiusPx(WindowBackdrop.Acrylic, density: 2.0));
        Assert.Equal(40, AndroidInputMapping.ResolveBackgroundBlurRadiusPx(WindowBackdrop.Glass, density: 2.0));
    }
}
