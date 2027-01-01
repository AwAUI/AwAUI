using System;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 平台设置（design/04「平台偏好」）：<c>forced-colors</c> / <c>prefers-contrast</c>、系统强调色与双击参数。
/// </summary>
public class PlatformSettingsIntegrationTests
{
    const string ProbeCss = """
        #probe { position: absolute; left: 0; top: 0; width: 10px; height: 10px; }
        @media (forced-colors: active) { #probe { width: 40px; } }
        @media (prefers-contrast: more) { #probe { height: 20px; } }
        """;

    [Fact]
    public void High_contrast_drives_forced_colors_and_prefers_contrast_and_reevaluates_on_changed()
    {
        var settings = new PlatformIntegrationSupport.FakePlatformSettings { Contrast = true };
        var host = PlatformIntegrationSupport.CreateHost(new Div { Id = "probe" }, ProbeCss, settings);
        using (host)
        {
            var probe = host.Root.RootElement.ById("probe");
            Assert.Equal(40, probe.BoundingRect.Width, 3);
            Assert.Equal(20, probe.BoundingRect.Height, 3);

            settings.Contrast = false;
            settings.RaiseChanged();
            host.RunFrame();

            Assert.Equal(10, probe.BoundingRect.Width, 3);
            Assert.Equal(10, probe.BoundingRect.Height, 3);
        }
    }

    [Fact]
    public void Without_platform_settings_media_features_keep_their_defaults()
    {
        var host = PlatformIntegrationSupport.CreateHost(new Div { Id = "probe" }, ProbeCss, settings: null);
        using (host)
        {
            var probe = host.Root.RootElement.ById("probe");
            Assert.Equal(10, probe.BoundingRect.Width, 3);
            Assert.Equal(10, probe.BoundingRect.Height, 3);
            Assert.Null(host.Root.RootElement.GetStyleOverride("--awaui-accent-color"));
        }
    }

    [Fact]
    public void Pointer_capabilities_drive_pointer_media_queries_and_update_on_changed()
    {
        var settings = new PlatformIntegrationSupport.FakePlatformSettings
        {
            PrimaryPointer = PointerCapability.Coarse,
            AnyPointer = PointerCapability.Coarse,
        };
        const string css = """
            #probe { position: absolute; left: 0; top: 0; width: 10px; height: 10px; }
            @media (pointer: coarse) { #probe { width: 44px; } }
            @media (any-pointer: coarse) { #probe { height: 44px; } }
            """;
        var host = PlatformIntegrationSupport.CreateHost(new Div { Id = "probe" }, css, settings);
        using (host)
        {
            var probe = host.Root.RootElement.ById("probe");
            Assert.Equal(44, probe.BoundingRect.Width, 3);
            Assert.Equal(44, probe.BoundingRect.Height, 3);
            Assert.True(host.Root.HasCoarsePrimaryPointer);

            settings.PrimaryPointer = PointerCapability.Fine;
            settings.AnyPointer = PointerCapability.Fine;
            settings.RaiseChanged();
            host.RunFrame();

            Assert.Equal(10, probe.BoundingRect.Width, 3);
            Assert.Equal(10, probe.BoundingRect.Height, 3);
            Assert.False(host.Root.HasCoarsePrimaryPointer);
        }
    }

    [Fact]
    public void Tv_form_factor_syncs_root_attribute_pointer_none_and_directional_navigation()
    {
        var settings = new PlatformIntegrationSupport.FakePlatformSettings
        {
            DeviceFormFactor = DeviceFormFactor.Tv,
            PrimaryPointer = PointerCapability.None,
            AnyPointer = PointerCapability.None,
        };
        const string css = """
            #probe { position: absolute; left: 0; top: 0; width: 10px; height: 10px; }
            :root[data-aw-form-factor="tv"] #probe { width: 48px; }
            @media (pointer: none) { #probe { height: 27px; } }
            """;
        var host = PlatformIntegrationSupport.CreateHost(new Div { Id = "probe" }, css, settings);
        using (host)
        {
            var probe = host.Root.RootElement.ById("probe");
            Assert.Equal(DeviceFormFactor.Tv, host.Root.FormFactor);
            Assert.Equal("tv", host.Root.RootElement.GetAttribute("data-aw-form-factor"));
            Assert.True(host.Root.FocusManager.IsDirectionalNavigationEnabled);
            Assert.Equal(48, probe.BoundingRect.Width, 3);
            Assert.Equal(27, probe.BoundingRect.Height, 3);

            settings.DeviceFormFactor = DeviceFormFactor.Desktop;
            settings.PrimaryPointer = PointerCapability.Fine;
            settings.AnyPointer = PointerCapability.Fine;
            settings.RaiseChanged();
            host.RunFrame();

            Assert.Equal(DeviceFormFactor.Desktop, host.Root.FormFactor);
            Assert.Equal("desktop", host.Root.RootElement.GetAttribute("data-aw-form-factor"));
            Assert.False(host.Root.FocusManager.IsDirectionalNavigationEnabled);
            Assert.Equal(10, probe.BoundingRect.Width, 3);
            Assert.Equal(10, probe.BoundingRect.Height, 3);
        }
    }

    [Fact]
    public void Accent_color_is_exposed_as_a_css_custom_property_and_updates_on_changed()
    {
        var settings = new PlatformIntegrationSupport.FakePlatformSettings { Accent = Color.FromRgb(0x12, 0x34, 0x56) };
        var host = PlatformIntegrationSupport.CreateHost(new Div { Id = "probe" },
            "#probe { position: absolute; left: 0; top: 0; width: 10px; height: 10px; background-color: var(--awaui-accent-color, #000000ff); }",
            settings);
        using (host)
        {
            var probe = host.Root.RootElement.ById("probe");
            Assert.Equal("#123456ff", host.Root.RootElement.GetStyleOverride("--awaui-accent-color"));
            Assert.Equal(Color.FromRgb(0x12, 0x34, 0x56), probe.ComputedStyle!.BackgroundColor.Value);

            settings.Accent = Color.FromRgb(0xab, 0xcd, 0xef);
            settings.RaiseChanged();
            host.RunFrame();

            Assert.Equal("#abcdefff", host.Root.RootElement.GetStyleOverride("--awaui-accent-color"));
            Assert.Equal(Color.FromRgb(0xab, 0xcd, 0xef), probe.ComputedStyle!.BackgroundColor.Value);
        }
    }

    [Fact]
    public void Removing_the_accent_color_removes_the_custom_property()
    {
        var settings = new PlatformIntegrationSupport.FakePlatformSettings { Accent = Color.FromRgb(1, 2, 3) };
        var host = PlatformIntegrationSupport.CreateHost(new Div(), settings: settings);
        using (host)
        {
            Assert.NotNull(host.Root.RootElement.GetStyleOverride("--awaui-accent-color"));
            settings.Accent = null;
            settings.RaiseChanged();
            host.RunFrame();
            Assert.Null(host.Root.RootElement.GetStyleOverride("--awaui-accent-color"));
        }
    }

    // ------------------------------------------------------------ 双击阈值

    const string InputCss = "#inp { position: absolute; left: 0; top: 0; width: 200px; height: 30px; }";

    static InputElement CreateInputHost(PlatformSettings? settings, out UIHost host, out PlatformIntegrationSupport.TestWindow window)
    {
        host = PlatformIntegrationSupport.CreateHost(new Input { Id = "inp", Value = "hello world" }, InputCss, settings);
        window = (PlatformIntegrationSupport.TestWindow)host.Window;
        return (InputElement)host.Root.RootElement.ById("inp");
    }

    [Fact]
    public void Double_click_time_comes_from_platform_settings()
    {
        var settings = new PlatformIntegrationSupport.FakePlatformSettings { ClickTime = TimeSpan.FromMilliseconds(50) };
        var input = CreateInputHost(settings, out var host, out var window);
        using (host)
        {
            Click(window, x: 40, downAt: 100, upAt: 105);
            Click(window, x: 40, downAt: 160, upAt: 165);
            // 间隔 60 ms > 50 ms：不是双击，第二次点击只放置插入点
            Assert.Equal(0, input.SelectionEnd - input.SelectionStart);
        }
    }

    [Fact]
    public void Default_double_click_time_selects_a_word()
    {
        var input = CreateInputHost(settings: null, out var host, out var window);
        using (host)
        {
            Click(window, x: 40, downAt: 100, upAt: 105);
            Click(window, x: 40, downAt: 160, upAt: 165);
            // 默认 500 ms：同一位置的两次点击是双击，选中光标下的词
            Assert.True(input.SelectionEnd - input.SelectionStart > 0);
        }
    }

    [Fact]
    public void Double_click_distance_comes_from_platform_settings()
    {
        var settings = new PlatformIntegrationSupport.FakePlatformSettings
        {
            ClickTime = TimeSpan.FromMilliseconds(500),
            ClickDistance = 1,
        };
        var input = CreateInputHost(settings, out var host, out var window);
        using (host)
        {
            Click(window, x: 40, downAt: 100, upAt: 105);
            Click(window, x: 43, downAt: 160, upAt: 165);
            // 位移 3 px > 1 px：不是双击（默认的 4 px 会把它当成双击）
            Assert.Equal(0, input.SelectionEnd - input.SelectionStart);
        }
    }

    static void Click(PlatformIntegrationSupport.TestWindow window, double x, int downAt, int upAt)
    {
        var position = new Point((float)x, 15);
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, position,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(downAt)));
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, position,
            PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(upAt)));
    }
}
