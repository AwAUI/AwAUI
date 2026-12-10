using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 应用级窗口编排服务（<see cref="WindowManager"/>）、单视图降级与跨窗口样式同步测试（design/35，D76）。
/// </summary>
[Collection("Application")]
public partial class WindowManagerTests
{
    sealed partial class ManagerProbe : Component
    {
        public WindowManager? ResolvedManager { get; private set; }

        protected override Node Build()
        {
            ResolvedManager = WindowManager;
            return new Div();
        }
    }

    sealed partial class StyledBox : Component
    {
        public Element? BoxElement { get; private set; }
        readonly Ref<Element> _ref = new();

        protected override Node Build() => new Div
        {
            Class = "sync-box",
            Ref = _ref,
        };

        protected override void OnMount() => BoxElement = _ref.Current;
    }

    sealed class CustomWindowManager : WindowManager
    {
        public override bool SupportsMultipleWindows => false;
        public override Window? MainWindow => null;
        public override Window? ActiveWindow => null;
        public override IReadOnlyList<Window> Windows => Array.Empty<Window>();
        public override Window? Find(string key) => null;
        public override Window OpenOrActivate(string key, Func<Window> factory, Window? owner = null) => throw new NotSupportedException();
        public override void Show(Window window, Window? owner = null) => throw new NotSupportedException();
        public override Task ShowDialogAsync(Window window, Window? owner = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override Task<TResult?> ShowDialogAsync<TResult>(Window window, Window? owner = null, CancellationToken cancellationToken = default) where TResult : default => Task.FromResult<TResult?>(default);
    }

    static DesktopApplicationLifetime NewDesktopLifetime(out HeadlessPlatform platform)
    {
        platform = new HeadlessPlatform();
        return new DesktopApplicationLifetime(platform, new SoftwareRenderBackend(), new TestTextEngine());
    }

    static Window NewWindow(string title, Node? content = null) =>
        new(new WindowOptions { Title = title, Size = new Size(300, 200) }) { Content = content ?? new Div() };

    [Fact]
    public async Task DesktopWindowManager_open_or_activate_reuses_and_reopens_singleton_windows()
    {
        Task<string?>? modalTask = null;

        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var probe = new ManagerProbe();
            var main = NewWindow("main", probe);
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                main.Host!.RunFrame();

                var mgr = Assert.IsType<DesktopWindowManager>(app.WindowManager);
                Assert.Same(mgr, probe.ResolvedManager);
                Assert.True(mgr.SupportsMultipleWindows);
                Assert.Same(main, mgr.MainWindow);

                int factoryCalls = 0;
                var settings1 = mgr.OpenOrActivate("settings", () =>
                {
                    factoryCalls++;
                    return NewWindow("Settings");
                }, owner: main);

                Assert.Equal(1, factoryCalls);
                Assert.Equal("settings", settings1.Key);
                Assert.Same(settings1, mgr.Find("settings"));
                Assert.Same(main, settings1.Owner);

                // 再次调用复用已有窗口并激活，不重复调用工厂
                var settingsImpl = Assert.IsType<HeadlessWindow>(settings1.Host!.Window);
                int prevActivates = settingsImpl.ActivateCount;
                var settings2 = mgr.OpenOrActivate("settings", () =>
                {
                    factoryCalls++;
                    return NewWindow("Settings 2");
                });
                Assert.Same(settings1, settings2);
                Assert.Equal(1, factoryCalls);
                Assert.True(settingsImpl.ActivateCount > prevActivates);

                // Hide 后调用 TryActivate 自动重新显示
                settings1.Hide();
                Assert.False(settings1.IsVisible);
                Assert.True(mgr.TryActivate("settings"));
                Assert.True(settings1.IsVisible);

                // 关闭后再 OpenOrActivate 创建新实例
                settings1.Close();
                Assert.Null(mgr.Find("settings"));
                var settings3 = mgr.OpenOrActivate("settings", () =>
                {
                    factoryCalls++;
                    return NewWindow("Settings 3");
                });
                Assert.NotSame(settings1, settings3);
                Assert.Equal(2, factoryCalls);

                // 默认 owner 模态对话框
                var dialog = NewWindow("Confirm");
                modalTask = mgr.ShowDialogAsync<string>(dialog);
                Assert.True(dialog.IsModal);
                dialog.Close("ok");

                Assert.True(mgr.CloseSecondaryWindows());
                Assert.Single(mgr.Windows);
                main.Close();
            };

            lifetime.Start();
        }
        finally
        {
            Application.ClearCurrent(app);
        }

        Assert.Equal("ok", await modalTask!);
    }

    [Fact]
    public void Application_AddStyleSheet_and_RemoveStyleSheet_sync_across_open_windows()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var box1 = new StyledBox();
            var box2 = new StyledBox();
            var main = NewWindow("main", box1);
            var secondary = NewWindow("secondary", box2);
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                secondary.Show();
                main.Host!.RunFrame();
                secondary.Host!.RunFrame();

                var sheet = StyleSheet.Parse(".sync-box { width: 123px; }", "dynamic.css");
                app.AddStyleSheet(sheet);
                main.Host.RunFrame();
                secondary.Host.RunFrame();

                Assert.Equal(123f, box1.BoxElement!.GetBoundingClientRect().Width, 1);
                Assert.Equal(123f, box2.BoxElement!.GetBoundingClientRect().Width, 1);

                Assert.True(app.RemoveStyleSheet(sheet));
                main.Host.RunFrame();
                secondary.Host.RunFrame();

                Assert.NotEqual(123f, box1.BoxElement.GetBoundingClientRect().Width);
                Assert.NotEqual(123f, box2.BoxElement.GetBoundingClientRect().Width);

                main.Close();
                secondary.Close();
            };

            lifetime.Start();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task SingleViewWindowManager_reports_unsupported_and_supports_modal_fallback()
    {
        var platform = new HeadlessPlatform();
        var windowImpl = platform.CreateWindow(new WindowOptions { Title = "single", Size = new Size(400, 300) });
        var lifetime = new SingleViewApplicationLifetime(windowImpl, platform, new SoftwareRenderBackend(), new TestTextEngine());
        var app = new Application();

        using var session = lifetime.Attach(app);
        var mgr = Assert.IsType<SingleViewWindowManager>(app.WindowManager);
        Assert.False(mgr.SupportsMultipleWindows);
        Assert.Null(mgr.MainWindow);
        Assert.Empty(mgr.Windows);

        Assert.Throws<PlatformNotSupportedException>(() => mgr.Show(NewWindow("x")));
        Assert.Throws<PlatformNotSupportedException>(() => mgr.OpenOrActivate("k", () => NewWindow("x")));
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => mgr.ShowDialogAsync(NewWindow("d")));

        mgr.ModalFallbackHandler = (_, _) => Task.FromResult<object?>(42);
        int result = await mgr.ShowDialogAsync<int>(NewWindow("d"));
        Assert.Equal(42, result);
    }

    [Fact]
    public void Component_WindowManager_prefers_context_provided_override()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var custom = new CustomWindowManager();
            var probe = new ManagerProbe();
            var main = NewWindow("main", Context.Provide<WindowManager>(custom, probe));
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                main.Host!.RunFrame();
                Assert.Same(custom, probe.ResolvedManager);
                main.Close();
            };

            lifetime.Start();
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    sealed partial class SharedStateView : Component
    {
        public State<int>? Counter { get; set; }
        public int RenderedValue { get; private set; }

        protected override Node Build()
        {
            RenderedValue = Counter?.Value ?? -1;
            return new Text(RenderedValue.ToString());
        }
    }

    [Fact]
    public void WindowManager_events_FindAll_CloseByKey_and_cross_window_shared_state_work()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var sharedCounter = new State<int>(1);
            var view1 = new SharedStateView { Counter = sharedCounter };
            var view2 = new SharedStateView { Counter = sharedCounter };
            var opened = new List<string>();
            var closed = new List<string>();
            var activeChanges = new List<string?>();

            var mgr = Assert.IsType<DesktopWindowManager>(app.WindowManager);
            mgr.WindowOpened += w => opened.Add(w.Title);
            mgr.WindowClosed += w => closed.Add(w.Title);
            mgr.ActiveWindowChanged += w => activeChanges.Add(w?.Title);

            var main = NewWindow("main", view1);
            main.Tag = "doc";
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var tool = mgr.OpenOrActivate("inspector", () =>
                {
                    var w = NewWindow("inspector", view2);
                    w.Tag = "tool";
                    return w;
                }, owner: main);

                main.Host!.RunFrame();
                tool.Host!.RunFrame();
                Assert.Equal(1, view1.RenderedValue);
                Assert.Equal(1, view2.RenderedValue);

                // 跨窗口共享响应式 State<T>：修改一次后两个窗口各自重渲染至最新值（D78）
                sharedCounter.Value = 99;
                main.Host.RunFrame();
                tool.Host.RunFrame();
                Assert.Equal(99, view1.RenderedValue);
                Assert.Equal(99, view2.RenderedValue);

                // FindAll 与 CloseByKey
                var tools = mgr.FindAll(w => Equals(w.Tag, "tool"));
                Assert.Single(tools);
                Assert.Same(tool, tools[0]);

                Assert.True(mgr.CloseByKey("inspector"));
                Assert.False(mgr.CloseByKey("inspector"));

                main.Close();
            };

            lifetime.Start();
            Assert.Equal(new[] { "main", "inspector" }, opened);
            Assert.Equal(new[] { "inspector", "main" }, closed);
            Assert.Contains("main", activeChanges);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }
}
