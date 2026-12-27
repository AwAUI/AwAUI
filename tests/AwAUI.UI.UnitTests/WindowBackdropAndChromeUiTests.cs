using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// UIHost 与 Window 层的系统背景材质自动清屏、<c>data-window-region</c> 声明式非客户区命中测试与
/// <c>NonClientHitTest</c> 转发测试（design/58，D89–D91）。
/// </summary>
[Collection("Application")]
public class WindowBackdropAndChromeUiTests
{
    static readonly StyleSheet TitleBarStyles = StyleSheet.Parse("""
        .root { width: 400px; height: 200px; display: flex; flex-direction: column; }
        .titlebar { height: 40px; display: flex; flex-direction: row; align-items: stretch; }
        .title { width: 100px; height: 40px; }
        .tab-div { width: 60px; height: 40px; }
        .click-div { width: 60px; height: 40px; }
        .action { width: 60px; height: 40px; }
        .max-btn { width: 48px; height: 40px; }
        .close-btn { width: 48px; height: 40px; }
        .body { flex-grow: 1; }
        """);

    [Fact]
    public void Host_defaults_clear_color_to_transparent_for_backdrop_or_transparent_window()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();

        using var plainWin = platform.CreateWindow(new WindowOptions { Size = new Size(100, 80) });
        using var plainHost = new UIHost(plainWin, backend, text, platform.Dispatcher, windowOptions: new WindowOptions());
        Assert.Equal(Color.White, plainHost.ClearColor);

        var micaOpts = new WindowOptions { Size = new Size(100, 80), Backdrop = WindowBackdrop.Mica };
        using var micaWin = platform.CreateWindow(micaOpts);
        using var micaHost = new UIHost(micaWin, backend, text, platform.Dispatcher, windowOptions: micaOpts);
        Assert.Equal(Color.Transparent, micaHost.ClearColor);

        var transparentOpts = new WindowOptions { Size = new Size(100, 80), TransparentBackground = true };
        using var transWin = platform.CreateWindow(transparentOpts);
        using var transHost = new UIHost(transWin, backend, text, platform.Dispatcher, windowOptions: transparentOpts);
        Assert.Equal(Color.Transparent, transHost.ClearColor);
    }

    [Fact]
    public void Declarative_data_window_region_resolves_caption_buttons_and_protects_interactive_children()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var options = new WindowOptions
        {
            Size = new Size(400, 200),
            Decorations = WindowDecorations.ExtendClientArea,
            Backdrop = WindowBackdrop.Mica,
        };

        var root = new Div
        {
            Class = "root",
            Children =
            {
                new Div
                {
                    Class = "titlebar",
                    Attributes = { ["data-window-region"] = "caption" },
                    Children =
                    {
                        new Span { Class = "title", Children = { new Text("AwAUI") } },
                        new Div { Class = "tab-div", Role = Role.Tab, Children = { new Text("Tab") } },
                        new Div { Class = "click-div", OnClick = _ => { }, Children = { new Text("Cmd") } },
                        new Button { Class = "action", Children = { new Text("Menu") } },
                        new Button
                        {
                            Class = "max-btn",
                            Attributes = { ["data-window-region"] = "maximize" },
                            OnClick = _ => { },
                            Children = { new Text("[]") },
                        },
                        new Button
                        {
                            Class = "close-btn",
                            Attributes = { ["data-window-region"] = "close" },
                            Children = { new Text("X") },
                        },
                    },
                },
                new Div { Class = "body" },
            },
        };

        using var host = AwApp.CreateHost(platform, options, backend, text, root, TitleBarStyles);
        var window = (HeadlessWindow)host.Window;
        platform.RunFrame();

        Assert.NotNull(window.NonClientHitTest);

        // 普通标题文本继承父级 caption 拖动区
        Assert.Equal(WindowHitTestKind.Caption, window.NonClientHitTest!(new Point(50, 20)));
        // 标题栏内的 role="tab" div、带 OnClick 的 div 以及普通 Button 均自动受保护为 Client
        Assert.Equal(WindowHitTestKind.Client, window.NonClientHitTest!(new Point(130, 20)));
        Assert.Equal(WindowHitTestKind.Client, window.NonClientHitTest!(new Point(190, 20)));
        Assert.Equal(WindowHitTestKind.Client, window.NonClientHitTest!(new Point(250, 20)));
        // 显式声明 maximize / close 的按钮（即便同时带 OnClick）仍返回对应非客户区按钮类型（Win11 Snap Layouts）
        Assert.Equal(WindowHitTestKind.MaximizeButton, window.NonClientHitTest!(new Point(300, 20)));
        Assert.Equal(WindowHitTestKind.CloseButton, window.NonClientHitTest!(new Point(350, 20)));
        // 标题栏空白右侧区域为 Caption
        Assert.Equal(WindowHitTestKind.Caption, window.NonClientHitTest!(new Point(390, 20)));
        // 内容区无声明返回 Default
        Assert.Equal(WindowHitTestKind.Default, window.NonClientHitTest!(new Point(200, 120)));

        // 用户自定义 NonClientHitTest 返回非 Default 时优先于声明式属性，返回 Default 时回落声明式属性
        host.NonClientHitTest = pt => pt.X < 20 && pt.Y < 20 ? WindowHitTestKind.SystemMenu : WindowHitTestKind.Default;
        Assert.Equal(WindowHitTestKind.SystemMenu, window.NonClientHitTest!(new Point(10, 10)));
        Assert.Equal(WindowHitTestKind.MaximizeButton, window.NonClientHitTest!(new Point(300, 20)));
    }

    [Fact]
    public void Titlebar_nested_caption_buttons_with_raw_text_and_wrapped_controls_resolve_maximize_hit_test()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var options = new WindowOptions
        {
            Size = new Size(720, 340),
            Decorations = WindowDecorations.ExtendClientArea,
        };

        var titleBarDemoStyles = StyleSheet.Parse("""
            .demo { width: 100%; height: 100%; }
            .caption { display: flex; align-items: center; height: 46px; gap: 8px; padding: 6px 12px 0; }
            .drag-area { display: flex; flex: 1; align-items: center; justify-content: center; height: 100%; }
            .input-area { flex: 0 1 160px; min-width: 80px; }
            .input-area input { width: 100%; height: 30px; }
            .caption-buttons { display: flex; flex-shrink: 0; }
            .caption-button { display: flex; align-items: center; justify-content: center; width: 44px; height: 32px; }
            .wrapped-max { width: 44px; height: 32px; display: flex; }
            .wrapped-max button { width: 44px; height: 32px; }
            """);

        var dragRef = new Ref<Element>();
        var inputRef = new Ref<Element>();
        var minRef = new Ref<Element>();
        var maxRef = new Ref<Element>();
        var wrappedMaxRef = new Ref<Element>();
        var closeRef = new Ref<Element>();

        var root = new Div
        {
            Class = "demo",
            Children =
            {
                new Div
                {
                    Id = "caption",
                    Class = "caption",
                    Attributes = { ["data-window-region"] = "caption" },
                    Children =
                    {
                        new Div
                        {
                            Ref = dragRef,
                            Class = "drag-area",
                            Children = { new Text("Drag here") },
                        },
                        new Div
                        {
                            Class = "input-area",
                            Attributes = { ["data-window-region"] = "client" },
                            Children = { new Input { Ref = inputRef, Id = "caption-input", InputType = "text", Placeholder = "Type here" } },
                        },
                        new Div
                        {
                            Class = "caption-buttons",
                            Children =
                            {
                                new Button
                                {
                                    Ref = minRef,
                                    Id = "caption-minimize",
                                    Class = "caption-button",
                                    Attributes = { ["data-window-region"] = "minimize" },
                                    OnClick = _ => { },
                                    Children = { "−" },
                                },
                                new Button
                                {
                                    Ref = maxRef,
                                    Id = "caption-maximize",
                                    Class = "caption-button",
                                    Attributes = { ["data-window-region"] = "maximize" },
                                    OnClick = _ => { },
                                    Children = { "□" },
                                },
                                new Div
                                {
                                    Ref = wrappedMaxRef,
                                    Id = "wrapped-maximize",
                                    Class = "wrapped-max",
                                    Attributes = { ["data-window-region"] = "maximize" },
                                    Children =
                                    {
                                        new Button { OnClick = _ => { }, Children = { new Span { Children = { "[]" } } } },
                                    },
                                },
                                new Button
                                {
                                    Ref = closeRef,
                                    Id = "caption-close",
                                    Class = "caption-button",
                                    Attributes = { ["data-window-region"] = "close" },
                                    OnClick = _ => { },
                                    Children = { "×" },
                                },
                            },
                        },
                    },
                },
            },
        };

        using var host = AwApp.CreateHost(platform, options, backend, text, root, titleBarDemoStyles);
        var window = (HeadlessWindow)host.Window;
        platform.RunFrame();

        Assert.NotNull(window.NonClientHitTest);

        var dragEl = dragRef.Current!;
        var inputEl = inputRef.Current!;
        var minEl = minRef.Current!;
        var maxEl = maxRef.Current!;
        var wrappedMaxEl = wrappedMaxRef.Current!;
        var closeEl = closeRef.Current!;

        static Point CenterOf(Element el)
        {
            var r = el.GetBoundingClientRect();
            return new Point(r.X + r.Width / 2f, r.Y + r.Height / 2f);
        }

        // 100% DPI 命中验证：包含裸文本子节点（"□"）的 Button 与包裹交互按钮的 data-window-region="maximize" 容器均返回 MaximizeButton
        Assert.Equal(WindowHitTestKind.Caption, window.NonClientHitTest!(CenterOf(dragEl)));
        Assert.Equal(WindowHitTestKind.Client, window.NonClientHitTest!(CenterOf(inputEl)));
        Assert.Equal(WindowHitTestKind.MinimizeButton, window.NonClientHitTest!(CenterOf(minEl)));
        Assert.Equal(WindowHitTestKind.MaximizeButton, window.NonClientHitTest!(CenterOf(maxEl)));
        Assert.Equal(WindowHitTestKind.MaximizeButton, window.NonClientHitTest!(CenterOf(wrappedMaxEl)));
        Assert.Equal(WindowHitTestKind.CloseButton, window.NonClientHitTest!(CenterOf(closeEl)));

        // 高 DPI（150%）缩放后，逻辑坐标命中仍精确返回 MaximizeButton
        window.Resize(new Size(720, 340), scale: 1.5);
        platform.RunFrame();
        Assert.Equal(WindowHitTestKind.MaximizeButton, window.NonClientHitTest!(CenterOf(maxEl)));
        Assert.Equal(WindowHitTestKind.CloseButton, window.NonClientHitTest!(CenterOf(closeEl)));
        Assert.Equal(WindowHitTestKind.Caption, window.NonClientHitTest!(CenterOf(dragEl)));
    }

    [Fact]
    public void Window_forwards_backdrop_clear_color_insets_and_non_client_hit_test()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var lifetime = new DesktopApplicationLifetime(platform, backend, text)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
        UIHost? capturedHost = null;
        lifetime.HostConfigured += h => capturedHost = h;

        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var created = new Window(new WindowOptions
            {
                Size = new Size(300, 200),
                Decorations = WindowDecorations.ExtendClientArea,
            })
            {
                Content = new Div(),
                NonClientHitTest = pt => pt.Y < 32 ? WindowHitTestKind.Caption : WindowHitTestKind.Default,
            };
            lifetime.MainWindow = created;
            created.Show();

            Assert.NotNull(capturedHost);
            var impl = (HeadlessWindow)capturedHost!.Window;

            // 初始无材质 → 白色清屏
            Assert.Equal(WindowBackdrop.None, created.Backdrop);
            Assert.Equal(Color.White, capturedHost.ClearColor);

            // 运行时切 Mica → 同步平台材质并自动切透明清屏
            created.Backdrop = WindowBackdrop.Mica;
            Assert.Equal(WindowBackdrop.Mica, impl.Backdrop);
            Assert.Equal(Color.Transparent, capturedHost.ClearColor);

            // 显式指定 ClearColor 后不再被材质切换覆盖
            var customClear = Color.FromRgb(12, 16, 24);
            capturedHost.ClearColor = customClear;
            created.Backdrop = WindowBackdrop.Acrylic;
            Assert.Equal(WindowBackdrop.Acrylic, impl.Backdrop);
            Assert.Equal(customClear, capturedHost.ClearColor);

            // TitleBarInsets、TitleBarInsetsChanged、ShowSystemMenu 与 NonClientHitTest 正确透传
            int insetsChangedCount = 0;
            created.TitleBarInsetsChanged += _ => insetsChangedCount++;
            impl.SimulatedTitleBarInsets = new Thickness(78, 28, 0, 0);
            Assert.Equal(1, insetsChangedCount);
            Assert.Equal(new Thickness(78, 28, 0, 0), created.TitleBarInsets);
            Assert.Equal(WindowHitTestKind.Caption, impl.NonClientHitTest!(new Point(100, 10)));
            Assert.True(created.ShowSystemMenu(new Point(24, 16)));
            Assert.Equal(1, impl.SystemMenuRequestCount);
            Assert.Equal(new Point(24, 16), impl.LastSystemMenuPosition);

            created.Close();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Unsupported_backdrop_keeps_opaque_clear_color_and_system_window_detaches_hit_test()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var lifetime = new DesktopApplicationLifetime(platform, backend, text)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
        UIHost? capturedHost = null;
        lifetime.HostConfigured += h => capturedHost = h;

        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var created = new Window(new WindowOptions
            {
                Size = new Size(300, 200),
                Decorations = WindowDecorations.System,
            })
            {
                Content = new Div(),
            };
            lifetime.MainWindow = created;
            created.Show();

            Assert.NotNull(capturedHost);
            var impl = (HeadlessWindow)capturedHost!.Window;

            // System 装饰模式默认不安装非客户区命中桥接
            Assert.Null(impl.NonClientHitTest);
            created.NonClientHitTest = _ => WindowHitTestKind.Caption;
            Assert.NotNull(impl.NonClientHitTest);
            created.NonClientHitTest = null;
            Assert.Null(impl.NonClientHitTest);

            // 模拟平台不支持 SystemBackdrop 时，切换材质被拒绝且不误把 ClearColor 改为透明
            impl.SimulatedCapabilities &= ~WindowCapabilities.SystemBackdrop;
            created.Backdrop = WindowBackdrop.Mica;
            Assert.Equal(WindowBackdrop.None, created.Backdrop);
            Assert.Equal(Color.White, capturedHost.ClearColor);

            created.Close();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Window_forwards_corner_preference_theme_and_frame_colors_before_and_after_show()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var lifetime = new DesktopApplicationLifetime(platform, backend, text)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
        UIHost? capturedHost = null;
        lifetime.HostConfigured += h => capturedHost = h;

        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var initialBorder = Color.Parse("#3b82f6");
            var created = new Window(new WindowOptions
            {
                Size = new Size(400, 260),
                Decorations = WindowDecorations.System,
                Backdrop = WindowBackdrop.Mica,
                CornerPreference = WindowCornerPreference.RoundSmall,
                Theme = WindowTheme.Dark,
                BorderColor = initialBorder,
                TitleBarColor = Color.Parse("#181825"),
                TitleBarTextColor = Color.Parse("#cdd6f4"),
            })
            {
                Content = new Div(),
            };

            // 显示前读回 Options 中的初始配置
            Assert.Equal(WindowCornerPreference.RoundSmall, created.CornerPreference);
            Assert.Equal(WindowTheme.Dark, created.Theme);
            Assert.Equal(initialBorder, created.BorderColor);

            lifetime.MainWindow = created;
            created.Show();

            Assert.NotNull(capturedHost);
            var impl = (HeadlessWindow)capturedHost!.Window;
            Assert.Equal(WindowCornerPreference.RoundSmall, impl.CornerPreference);
            Assert.Equal(WindowTheme.Dark, impl.Theme);
            Assert.Equal(initialBorder, impl.BorderColor);
            Assert.Equal(Color.Parse("#181825"), impl.TitleBarColor);
            Assert.Equal(Color.Parse("#cdd6f4"), impl.TitleBarTextColor);

            // 显示后动态切换
            created.CornerPreference = WindowCornerPreference.None;
            created.Theme = WindowTheme.Light;
            created.BorderColor = Color.Transparent;
            created.TitleBarColor = null;
            created.TitleBarTextColor = Color.Black;

            Assert.Equal(WindowCornerPreference.None, impl.CornerPreference);
            Assert.Equal(WindowTheme.Light, impl.Theme);
            Assert.Equal(Color.Transparent, impl.BorderColor);
            Assert.Null(impl.TitleBarColor);
            Assert.Equal(Color.Black, impl.TitleBarTextColor);

            // UsesClientSideDecorations 与 FrameShadowInsets 转发
            Assert.False(created.UsesClientSideDecorations);
            impl.SimulatedUsesClientSideDecorations = true;
            Assert.True(created.UsesClientSideDecorations);

            var shadow = new Thickness(12, 8, 12, 16);
            created.FrameShadowInsets = shadow;
            Assert.Equal(shadow, impl.FrameShadowInsets);
            Assert.Equal(shadow, created.FrameShadowInsets);

            created.Close();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Desktop_lifetime_clone_window_options_preserves_frame_and_theme_properties()
    {
        var src = new WindowOptions
        {
            Title = "Child",
            Size = new Size(640, 480),
            Decorations = WindowDecorations.ExtendClientArea,
            Backdrop = WindowBackdrop.Glass,
            CornerPreference = WindowCornerPreference.RoundSmall,
            Theme = WindowTheme.Dark,
            BorderColor = Color.Parse("#3b82f6"),
            TitleBarColor = Color.Parse("#181825"),
            TitleBarTextColor = Color.Parse("#cdd6f4"),
            ExcludeFromCapture = true,
        };

        var cloned = DesktopApplicationLifetime.CloneWindowOptions(src);

        Assert.Equal(src.CornerPreference, cloned.CornerPreference);
        Assert.Equal(src.Theme, cloned.Theme);
        Assert.Equal(src.BorderColor, cloned.BorderColor);
        Assert.Equal(src.TitleBarColor, cloned.TitleBarColor);
        Assert.Equal(src.TitleBarTextColor, cloned.TitleBarTextColor);
        Assert.Equal(src.Backdrop, cloned.Backdrop);
        Assert.Equal(src.Decorations, cloned.Decorations);
        Assert.True(cloned.ExcludeFromCapture);
    }

    [Fact]
    public void Host_wires_and_detaches_non_client_hit_test_on_dynamic_csd_transition()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var options = new WindowOptions
        {
            Size = new Size(400, 200),
            Decorations = WindowDecorations.System,
        };

        var root = new Div
        {
            Class = "root",
            Children =
            {
                new Div
                {
                    Class = "titlebar",
                    Attributes = { ["data-window-region"] = "caption" },
                    Children = { new Span { Class = "title", Children = { new Text("Wayland CSD") } } },
                },
                new Div { Class = "body" },
            },
        };

        using var host = AwApp.CreateHost(platform, options, backend, text, root, TitleBarStyles);
        var window = (HeadlessWindow)host.Window;
        platform.RunFrame();

        var csdEvents = new List<bool>();
        host.ClientSideDecorationsChanged += csdEvents.Add;

        // System 模式初始为 SSD，不挂默认命中桥
        Assert.False(window.UsesClientSideDecorations);
        Assert.Null(window.NonClientHitTest);

        // 模拟 Wayland zxdg_toplevel_decoration_v1.configure 动态回退为 CSD
        window.SimulatedUsesClientSideDecorations = true;
        Assert.Single(csdEvents);
        Assert.True(csdEvents[0]);
        Assert.NotNull(window.NonClientHitTest);
        Assert.Equal(WindowHitTestKind.Caption, window.NonClientHitTest!(new Point(50, 20)));
        Assert.Equal(WindowHitTestKind.Default, window.NonClientHitTest!(new Point(50, 120)));

        // 切回 SSD 后且未设置用户回调时自动卸载默认命中桥
        window.SimulatedUsesClientSideDecorations = false;
        Assert.Equal(2, csdEvents.Count);
        Assert.False(csdEvents[1]);
        Assert.Null(window.NonClientHitTest);
    }

    [Fact]
    public void Style_invalidation_exact_attribute_pairs_name_and_value_without_cross_polluting()
    {
        var sheet = StyleSheet.Parse("""
            [data-empty=""][data-kind="badge"]::after { content: "!"; }
            """);
        var engine = new AwAUI.Css.Cascade.StyleEngine();
        engine.AddStyleSheet(sheet);
        var inv = new StyleInvalidation();
        inv.Rebuild(engine);

        var mismatched = new Element("div");
        mismatched.SetAttributeOverride("data-empty", "badge");
        Assert.False(inv.MayGenerateContent(mismatched));

        var matched = new Element("div");
        matched.SetAttributeOverride("data-empty", "");
        matched.SetAttributeOverride("data-kind", "badge");
        Assert.True(inv.MayGenerateContent(matched));
    }

    [Fact]
    public void Animation_tick_updating_custom_property_refreshes_pseudo_element_check()
    {
        var h = new PipelineHarness(new Lambda { Render = () => new Div { Id = "h" } }, ".h { width: 100px; height: 40px; }", deferMount: true);
        h.MountNow();
        h.Frame();

        var el = h.El("h");
        var box = el.Render!;
        var style = box.Style!;
        Assert.Null(box.Before);
        Assert.False(h.Pipeline.NeedsPseudoUpdateOnAnimationTick(el, box, style, style, AwAUI.Css.Values.StyleDifference.Paint));
        Assert.True(h.Pipeline.NeedsPseudoUpdateOnAnimationTick(el, box, style, style, AwAUI.Css.Values.StyleDifference.CustomProperties));
    }

    [Fact]
    public void Window_icon_syncs_before_and_after_show()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var lifetime = new DesktopApplicationLifetime(platform, backend, text)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
        UIHost? capturedHost = null;
        lifetime.HostConfigured += h => capturedHost = h;
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            using var icon1 = new Bitmap(new PixelSize(16, 16));
            using var icon2 = new Bitmap(new PixelSize(32, 32));
            var window = new Window { Icon = icon1, Content = new Div() };
            Assert.Same(icon1, window.Options.Icon);

            window.Show();
            Assert.NotNull(capturedHost);
            var headless = (HeadlessWindow)capturedHost!.Window;
            Assert.Same(icon1, headless.Icon);

            window.Icon = icon2;
            Assert.Same(icon2, headless.Icon);

            window.Icon = null;
            Assert.Null(headless.Icon);
            window.Close();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void CurrentDebugTheme_reflects_root_data_aw_theme_override()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        using var win = platform.CreateWindow(new WindowOptions { Size = new Size(100, 80) });
        using var host = new UIHost(win, backend, new TestTextEngine(), platform.Dispatcher);

        Assert.Equal("light", host.CurrentDebugTheme);

        // 模拟 ShadcnTheme.SetDark(Root, true) / FluentTheme.SetVariant(Root, Dark)
        host.Root.RootElement.SetAttributeOverride("data-aw-theme", "dark");
        Assert.Equal("dark", host.CurrentDebugTheme);

        host.Root.RootElement.SetAttributeOverride("data-aw-theme", "light");
        Assert.Equal("light", host.CurrentDebugTheme);

        host.Root.RootElement.SetAttributeOverride("data-aw-theme", null);
        Assert.Equal("light", host.CurrentDebugTheme);
    }

    [Fact]
    public void Window_exclude_from_capture_syncs_before_and_after_show_and_respects_capability()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var lifetime = new DesktopApplicationLifetime(platform, backend, text)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
        UIHost? capturedHost = null;
        lifetime.HostConfigured += h => capturedHost = h;
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var window = new Window { Content = new Div() };
            Assert.False(window.ExcludeFromCapture);
            Assert.False(window.Options.ExcludeFromCapture);

            window.ExcludeFromCapture = true;
            Assert.True(window.ExcludeFromCapture);
            Assert.True(window.Options.ExcludeFromCapture);

            lifetime.MainWindow = window;
            window.Show();

            Assert.NotNull(capturedHost);
            var headless = (HeadlessWindow)capturedHost!.Window;
            Assert.True(window.Capabilities.HasFlag(WindowCapabilities.ExcludeFromCapture));
            Assert.True(headless.ExcludeFromCapture);
            Assert.True(window.ExcludeFromCapture);

            // 显示后动态切换
            window.ExcludeFromCapture = false;
            Assert.False(headless.ExcludeFromCapture);
            Assert.False(window.ExcludeFromCapture);

            window.ExcludeFromCapture = true;
            Assert.True(headless.ExcludeFromCapture);
            Assert.True(window.ExcludeFromCapture);

            // 模拟不支持能力的平台：写入不会改变平台窗口状态，Options 与 getter 均保持真实平台状态
            headless.SimulatedCapabilities &= ~WindowCapabilities.ExcludeFromCapture;
            window.ExcludeFromCapture = false;
            Assert.True(headless.ExcludeFromCapture);
            Assert.True(window.ExcludeFromCapture);
            Assert.True(window.Options.ExcludeFromCapture);

            window.Close();
            // 关闭后读取保持关闭前真实状态，且写入被忽略
            Assert.True(window.ExcludeFromCapture);
            window.ExcludeFromCapture = false;
            Assert.True(window.ExcludeFromCapture);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }
}
