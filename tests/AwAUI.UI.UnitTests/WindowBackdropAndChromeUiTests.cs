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
}
