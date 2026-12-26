using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 应用与窗口托管（design/01 规则 5）：Application 的生命周期、窗口登记与退出策略、关闭取消、
/// 以及自绘标题栏经 IWindowChrome 转发到平台窗口。
/// </summary>
[Collection("Application")]
public partial class ApplicationLifetimeTests
{
    sealed partial class Blank : Component
    {
        protected override Node Build() => new Div();
    }

    static DesktopApplicationLifetime NewLifetime(out HeadlessPlatform platform)
    {
        platform = new HeadlessPlatform();
        return new DesktopApplicationLifetime(platform, new SoftwareRenderBackend(), new TestTextEngine());
    }

    static Window NewWindow(string title = "window") =>
        new(new WindowOptions { Title = title, Size = new AwAUI.Size(160, 100) }) { Content = new Blank() };

    [Fact]
    public void Closing_main_window_runs_start_and_leaves_no_windows()
    {
        var lifetime = NewLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var window = NewWindow();
            lifetime.MainWindow = window;
            Window? opened = null;
            window.Opened += w =>
            {
                opened = w;
                w.Close();
            };

            int code = lifetime.Start();

            Assert.Equal(0, code);
            Assert.Same(window, opened);
            Assert.True(window.IsClosed);
            Assert.Empty(lifetime.Windows);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Main_window_close_shuts_down_other_windows()
    {
        var lifetime = NewLifetime(out _);
        lifetime.ShutdownMode = ShutdownMode.OnMainWindowClose;
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var main = NewWindow("main");
            var secondary = NewWindow("secondary");
            lifetime.MainWindow = main;
            bool secondaryOpened = false;
            secondary.Opened += _ => secondaryOpened = true;
            main.Opened += _ =>
            {
                secondary.Show();
                Assert.Equal(2, lifetime.Windows.Count);

                secondary.Close();
                Assert.True(secondary.IsClosed);
                Assert.Single(lifetime.Windows); // 非主窗口关闭不退出

                main.Close();
            };

            int code = lifetime.Start();

            Assert.Equal(0, code);
            Assert.True(secondaryOpened);
            Assert.Empty(lifetime.Windows);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Closing_can_be_cancelled()
    {
        var lifetime = NewLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            bool allow = false;
            var window = NewWindow();
            window.Closing += () => allow;
            lifetime.MainWindow = window;
            window.Opened += w =>
            {
                w.Close();
                Assert.True(w.IsShown);

                allow = true;
                w.Close();
                Assert.True(w.IsClosed);
            };

            lifetime.Start();

            Assert.True(window.IsClosed);
            Assert.Empty(lifetime.Windows);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Platform_close_request_uses_the_same_closing_hook()
    {
        var lifetime = NewLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            bool allow = false;
            var window = NewWindow();
            window.Closing += () => allow;
            lifetime.MainWindow = window;
            window.Opened += w =>
            {
                var impl = Assert.IsType<HeadlessWindow>(w.Host!.Window);
                impl.Close(); // 平台关闭按钮的路径
                Assert.True(w.IsShown);
                Assert.False(impl.IsClosed);

                allow = true;
                impl.Close();
            };

            lifetime.Start();

            Assert.True(window.IsClosed);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Borderless_window_exposes_chrome_actions()
    {
        var lifetime = NewLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var window = new Window(new WindowOptions
            {
                Title = "borderless",
                Size = new AwAUI.Size(160, 100),
                Decorations = WindowDecorations.None,
            }) { Content = new Blank() };
            lifetime.MainWindow = window;
            window.Opened += w =>
            {
                var impl = Assert.IsType<HeadlessWindow>(w.Host!.Window);
                Assert.Equal(WindowDecorations.None, impl.Decorations);

                Assert.True(w.BeginDragMove());
                Assert.Equal(1, impl.DragMoveCount);

                Assert.True(w.Minimize());
                Assert.True(impl.IsMinimized);

                Assert.True(w.ToggleMaximize());
                Assert.True(w.IsMaximized);

                w.Close();
            };

            lifetime.Start();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Shutdown_request_can_cancel_exit()
    {
        var lifetime = NewLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            bool cancel = true;
            lifetime.ShutdownRequested += e => e.Cancel = cancel;
            var window = NewWindow();
            lifetime.MainWindow = window;
            window.Opened += w =>
            {
                Assert.False(lifetime.TryShutdown());
                Assert.True(w.IsShown);

                cancel = false;
                Assert.True(lifetime.TryShutdown());
            };

            lifetime.Start();

            Assert.True(window.IsClosed);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Only_one_application_can_be_current()
    {
        var lifetime = NewLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            Assert.Throws<InvalidOperationException>(() => Application.SetCurrent(new Application()));
        }
        finally
        {
            Application.ClearCurrent(app);
        }

        Assert.Null(Application.Current);
    }

    [Fact]
    public void Window_without_application_is_rejected()
    {
        var window = NewWindow();
        Assert.Throws<InvalidOperationException>(() => window.Show());
        Assert.False(window.IsShown);
    }

    sealed partial class TrackingView(string id, Action onMount) : Component
    {
        protected override void OnMount() => onMount();
        protected override Node Build() => new Div { Id = id };
    }

    [Fact]
    public void Replacing_window_content_in_host_configured_mounts_replacement_once()
    {
        var lifetime = NewLifetime(out _);
        int oldMounts = 0;
        int newMounts = 0;
        var replacement = new TrackingView("replacement-root", () => newMounts++);
        UIHost? capturedHost = null;
        lifetime.HostConfigured += host =>
        {
            capturedHost = host;
            Assert.NotNull(host.TopLevel);
            host.TopLevel!.Content = replacement;
        };

        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var window = new Window(new WindowOptions { Title = "ReplaceTest", Size = new AwAUI.Size(200, 120) })
            {
                Content = new TrackingView("original-root", () => oldMounts++),
            };
            lifetime.MainWindow = window;
            window.Opened += w =>
            {
                Assert.Same(replacement, w.Content);
                Assert.Same(replacement, capturedHost!.Root.RootNode);
                Assert.Equal(0, oldMounts);
                Assert.Equal(1, newMounts);
                w.Close();
                Assert.Throws<InvalidOperationException>(() => w.Content = new Blank());
            };

            lifetime.Start();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Replacing_window_content_after_explicit_mount_in_host_configured_remounts_host()
    {
        var lifetime = NewLifetime(out _);
        var first = new Div { Id = "first" };
        var second = new Div { Id = "second" };
        UIHost? capturedHost = null;
        lifetime.HostConfigured += host =>
        {
            capturedHost = host;
            host.Mount(first);
            host.TopLevel!.Content = second;
        };

        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var window = new Window(new WindowOptions { Title = "RemountTest", Size = new AwAUI.Size(200, 120) });
            lifetime.MainWindow = window;
            window.Opened += w =>
            {
                Assert.Same(second, w.Content);
                Assert.Same(second, capturedHost!.Root.RootNode);
                w.Close();
            };

            lifetime.Start();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Post_show_window_content_reassignment_unmount_and_in_frame_remount_present_cleanly()
    {
        var lifetime = NewLifetime(out var platform);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var window = new Window(new WindowOptions
            {
                Title = "OverlayRepro",
                Size = new AwAUI.Size(200, 120),
                Decorations = WindowDecorations.None,
            })
            {
                Content = new Div { Id = "first", Style = "background: #ef4444; width: 80px; height: 40px;" },
            };
            lifetime.MainWindow = window;
            window.Opened += w =>
            {
                var host = w.Host!;
                var hw = (HeadlessWindow)host.Window;
                platform.RunFrame();
                var red = hw.Framebuffer!.GetPixel(20, 20);
                Assert.Equal(AwAUI.Color.Parse("#ef4444"), red);

                // [A] Hide() 后替换 Window.Content 不再抛异常，重新显示后呈现新内容
                w.Hide();
                w.Content = new Div { Id = "second", Style = "background: #10b981; width: 80px; height: 40px;" };
                w.Show();
                platform.RunFrame();
                Assert.Equal(AwAUI.Color.Parse("#10b981"), hw.Framebuffer!.GetPixel(20, 20));

                // [B1] Window.Content = null 经由 host.Unmount() 清屏，不残留旧像素
                w.Content = null;
                platform.RunFrame();
                Assert.Null(host.Root.RootNode);
                Assert.Empty(host.Root.RootElement.Children);
                Assert.NotEqual(AwAUI.Color.Parse("#10b981"), hw.Framebuffer!.GetPixel(20, 20));

                // [B2] 直接调用 host.Root.Mount / host.Root.Unmount 也触发呈现，不残留旧像素
                host.Root.Mount(new Div { Id = "purple", Style = "background: #8b5cf6; width: 80px; height: 40px;" });
                platform.RunFrame();
                Assert.Equal(AwAUI.Color.Parse("#8b5cf6"), hw.Framebuffer!.GetPixel(20, 20));
                Assert.Same(host.Root.RootNode, w.Content);

                host.Root.Unmount();
                platform.RunFrame();
                Assert.Null(w.Content);
                Assert.NotEqual(AwAUI.Color.Parse("#8b5cf6"), hw.Framebuffer!.GetPixel(20, 20));

                // [D1] host.Mount 与 Window.Content 保持同步
                var blueNode = new Div { Id = "blue", Style = "background: #3b82f6; width: 80px; height: 40px;" };
                host.Mount(blueNode);
                platform.RunFrame();
                Assert.Same(blueNode, w.Content);
                Assert.Equal(AwAUI.Color.Parse("#3b82f6"), hw.Framebuffer!.GetPixel(20, 20));

                // [D2] 在 LayoutCompleted 帧回调内调用 host.Mount 不抛重入异常，并在下一帧生效
                bool fired = false;
                host.Root.LayoutCompleted += _ =>
                {
                    if (fired) return;
                    fired = true;
                    host.Mount(new Div { Id = "amber", Style = "background: #f59e0b; width: 80px; height: 40px;" });
                };
                host.Root.RootElement.MarkDirty(ElementDirtyFlags.Layout);
                host.RequestFrame();
                platform.RunFrame(); // 触发 LayoutCompleted，延迟登记新根
                platform.RunFrame(); // 下一帧完成挂载并呈现
                Assert.Equal(AwAUI.Color.Parse("#f59e0b"), hw.Framebuffer!.GetPixel(20, 20));

                w.Close();
                Assert.Throws<InvalidOperationException>(() => w.Content = new Div());
            };

            lifetime.Start();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }
}
