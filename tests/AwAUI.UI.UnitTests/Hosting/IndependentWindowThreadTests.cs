using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 不抢焦点窗口（<see cref="WindowOptions.CanActivate"/> / <see cref="WindowOptions.ShowActivated"/>）与
/// 独立 UI 线程窗口（<see cref="WindowManager.OpenOnNewThreadAsync"/> / <see cref="IndependentWindowHandle"/>）测试（design/38，D79–D81）。
/// </summary>
[Collection("Application")]
public partial class IndependentWindowThreadTests
{
    sealed partial class CounterBox : Component
    {
        public State<int> Count { get; } = new(0);
        public int CreatedOnThreadId { get; } = Environment.CurrentManagedThreadId;
        public int LastBuiltThreadId { get; private set; }
        public int LastBuiltValue { get; private set; }
        public Element? BoxElement { get; private set; }
        readonly Ref<Element> _ref = new();

        protected override Node Build()
        {
            LastBuiltThreadId = Environment.CurrentManagedThreadId;
            LastBuiltValue = Count.Value;
            return new Div
            {
                Class = "osk-box",
                Ref = _ref,
                Children = { new Text($"count={LastBuiltValue}") },
            };
        }

        protected override void OnMount() => BoxElement = _ref.Current;
    }

    sealed partial class CrossThreadStateReader : Component
    {
        readonly State<int> _foreignState;

        public CrossThreadStateReader(State<int> foreignState) => _foreignState = foreignState;

        protected override Node Build() => new Text(_foreignState.Value.ToString());
    }

    static DesktopApplicationLifetime NewDesktopLifetime(out HeadlessPlatform platform, bool wireIndependentFactory = true)
    {
        platform = new HeadlessPlatform();
        var lifetime = new DesktopApplicationLifetime(platform, new SoftwareRenderBackend(), new TestTextEngine());
        if (wireIndependentFactory)
            lifetime.IndependentPlatformFactory = static () => new HeadlessPlatform();
        return lifetime;
    }

    [Fact]
    public void WindowOptions_show_activated_and_can_activate_are_honored_and_exposed()
    {
        var lifetime = NewDesktopLifetime(out var platform);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var win = new Window(new WindowOptions
            {
                Title = "OSK",
                Size = new Size(400, 180),
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                CanActivate = false,
            })
            {
                Content = new Div(),
            };
            lifetime.MainWindow = win;

            win.Opened += _ =>
            {
                Assert.False(win.ShowActivated);
                Assert.False(win.CanActivate);
                Assert.True((win.Capabilities & WindowCapabilities.NoActivate) != 0);

                var headless = Assert.IsType<HeadlessWindow>(win.Host!.Window);
                Assert.False(headless.ShowActivated);
                Assert.False(headless.CanActivate);
                Assert.False(headless.IsActive);

                // CanActivate = false 时调用 Activate() 不应抢占激活状态
                win.Activate();
                Assert.Equal(0, headless.ActivateCount);
                Assert.False(headless.IsActive);

                // TryGetPlatformHandle() 透传底层窗口句柄，并在关闭后返回 null
                Assert.Null(win.TryGetPlatformHandle());
                headless.MockPlatformHandle = new PlatformHandle(new IntPtr(0x1234), "HWND");
                var handle = win.TryGetPlatformHandle();
                Assert.True(handle.HasValue);
                Assert.Equal(new IntPtr(0x1234), handle.Value.Handle);
                Assert.Equal("HWND", handle.Value.HandleDescriptor);
                Assert.True(handle.Value.IsValid);

                win.Close();
                Assert.Null(win.TryGetPlatformHandle());
            };

            Assert.Equal(0, lifetime.Start());
            Assert.Empty(platform.Windows);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task OpenOnNewThreadAsync_runs_window_on_isolated_ui_thread_with_independent_dispatcher_and_state()
    {
        int mainThreadId = Environment.CurrentManagedThreadId;
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);

        Task? asyncBody = null;
        try
        {
            var main = new Window(new WindowOptions { Title = "Main", Size = new Size(320, 200) }) { Content = new Div() };
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mgr = Assert.IsType<DesktopWindowManager>(app.WindowManager);
                Assert.True(mgr.SupportsIndependentWindowThreads);

                asyncBody = Task.Run(async () =>
                {
                    // 任何断言失败或等待超时都要关掉主窗口，否则 lifetime.Start() 永不返回，整个测试进程挂住且看不到失败原因
                    try
                    {
                        CounterBox? childComponent = null;
                        int factoryThreadId = -1;

                        var handle = await mgr.OpenOnNewThreadAsync(
                            () =>
                            {
                                factoryThreadId = Environment.CurrentManagedThreadId;
                                childComponent = new CounterBox();
                                return childComponent;
                            },
                            new IndependentWindowOptions
                            {
                                ThreadName = "Test.OSK",
                                Renderer = IndependentWindowRendererMode.Software,
                                Window = new WindowOptions
                                {
                                    Title = "OSK",
                                    Size = new Size(420, 180),
                                    Topmost = true,
                                    ShowInTaskbar = false,
                                    ShowActivated = false,
                                    CanActivate = false,
                                },
                            });

                        Assert.True(handle.RunsOnIndependentThread);
                        Assert.NotEqual(mainThreadId, handle.ManagedThreadId);
                        Assert.Equal(handle.ManagedThreadId, factoryThreadId);
                        Assert.NotNull(childComponent);
                        Assert.Equal(handle.ManagedThreadId, childComponent!.CreatedOnThreadId);
                        Assert.Equal(handle.ManagedThreadId, childComponent.LastBuiltThreadId);
                        Assert.False(handle.Dispatcher.CheckAccess());

                        // 跨线程通过目标窗口 Dispatcher 更新其私有 State<T>
                        var updated = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                        handle.Post(host =>
                        {
                            Assert.Equal(handle.ManagedThreadId, Environment.CurrentManagedThreadId);
                            childComponent.Count.Value = 42;
                            host.RunFrame();
                            updated.TrySetResult(childComponent.LastBuiltValue);
                        });
                        Assert.Equal(42, await updated.Task.WaitAsync(TimeSpan.FromSeconds(30)));

                        // 应用动态样式表同步到独立线程窗口
                        var sheet = StyleSheet.Parse(".osk-box { width: 123px; }", "osk.css");
                        var styled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        main.Host!.Dispatcher!.Post(() =>
                        {
                            app.AddStyleSheet(sheet);
                            handle.Post(host =>
                            {
                                host.RunFrame();
                                styled.TrySetResult(childComponent.BoxElement is not null);
                            });
                        });
                        Assert.True(await styled.Task.WaitAsync(TimeSpan.FromSeconds(30)));

                        await handle.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30));
                        Assert.True(handle.IsClosed);
                        Assert.Empty(lifetime.IndependentWindows);
                    }
                    finally
                    {
                        main.Host?.Dispatcher?.Post(main.Close);
                    }
                });
            };

            Assert.Equal(0, lifetime.Start());
            Assert.NotNull(asyncBody);
            await asyncBody!.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task OpenOnNewThreadAsync_rejects_cross_thread_owner_and_modal()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            var main = new Window(new WindowOptions { Title = "Main" }) { Content = new Div() };
            lifetime.MainWindow = main;

            Exception? ownerError = null;
            Exception? modalError = null;

            main.Opened += _ =>
            {
                var mgr = app.WindowManager!;
                ownerError = Record.Exception(() => mgr.OpenOnNewThreadAsync(
                    () => new Div(),
                    new IndependentWindowOptions
                    {
                        Window = new WindowOptions { Owner = main.Host!.Window },
                    }).GetAwaiter().GetResult());

                modalError = Record.Exception(() => mgr.OpenOnNewThreadAsync(
                    () => new Div(),
                    new IndependentWindowOptions
                    {
                        Window = new WindowOptions { IsModal = true },
                    }).GetAwaiter().GetResult());

                main.Close();
            };

            Assert.Equal(0, lifetime.Start());
            Assert.IsType<InvalidOperationException>(ownerError);
            Assert.IsType<InvalidOperationException>(modalError);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task OpenOnNewThreadAsync_throws_when_unsupported_or_falls_back_to_main_thread_when_requested()
    {
        int mainThreadId = Environment.CurrentManagedThreadId;
        var lifetime = NewDesktopLifetime(out var platform);
        platform.SimulateMultipleUiThreads = false;
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);

        Task? asyncBody = null;
        try
        {
            var main = new Window(new WindowOptions { Title = "Main" }) { Content = new Div() };
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mgr = app.WindowManager!;
                Assert.False(mgr.SupportsIndependentWindowThreads);

                Assert.Throws<PlatformNotSupportedException>(() =>
                    mgr.OpenOnNewThreadAsync(() => new Div()).GetAwaiter().GetResult());

                asyncBody = Task.Run(async () =>
                {
                    try
                    {
                        var fallback = await mgr.OpenOnNewThreadAsync(
                            () => new Div(),
                            new IndependentWindowOptions
                            {
                                FallbackToMainThreadIfUnsupported = true,
                                Window = new WindowOptions
                                {
                                    Title = "Fallback OSK",
                                    ShowActivated = false,
                                    CanActivate = false,
                                },
                            }).WaitAsync(TimeSpan.FromSeconds(30));

                        Assert.False(fallback.RunsOnIndependentThread);
                        Assert.Equal(mainThreadId, fallback.ManagedThreadId);

                        await fallback.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30));
                        Assert.True(fallback.IsClosed);
                    }
                    finally
                    {
                        main.Host?.Dispatcher?.Post(main.Close);
                    }
                });
            };

            Assert.Equal(0, lifetime.Start());
            Assert.NotNull(asyncBody);
            await asyncBody!.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task State_observed_across_different_ui_threads_throws_clear_exception()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);

        Task? asyncBody = null;
        try
        {
            var main = new Window(new WindowOptions { Title = "Main" }) { Content = new Div() };
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                // 在主 UI 线程创建 State<T>（绑定主线程 Dispatcher）
                var mainThreadState = new State<int>(7);
                var mgr = app.WindowManager!;

                asyncBody = Task.Run(async () =>
                {
                    try
                    {
                        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                        {
                            await mgr.OpenOnNewThreadAsync(() => new CrossThreadStateReader(mainThreadState))
                                .WaitAsync(TimeSpan.FromSeconds(30));
                        });
                        Assert.Contains("different UI threads", ex.Message, StringComparison.OrdinalIgnoreCase);

                    }
                    finally
                    {
                        main.Host?.Dispatcher?.Post(main.Close);
                    }
                });
            };

            Assert.Equal(0, lifetime.Start());
            Assert.NotNull(asyncBody);
            await asyncBody!.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task Application_shutdown_cascades_close_to_independent_thread_windows()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);

        IndependentWindowHandle? openedHandle = null;
        Task? asyncBody = null;
        try
        {
            var main = new Window(new WindowOptions { Title = "Main" }) { Content = new Div() };
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mgr = app.WindowManager!;
                asyncBody = Task.Run(async () =>
                {
                    openedHandle = await mgr.OpenOnNewThreadAsync(
                        () => new Div(),
                        new IndependentWindowOptions { CloseOnApplicationShutdown = true })
                        .WaitAsync(TimeSpan.FromSeconds(30));

                    Assert.False(openedHandle.IsClosed);

                    // 触发主应用关闭：应自动级联关闭独立线程窗口
                    main.Host!.Dispatcher!.Post(() => lifetime.Shutdown(0));
                });
            };

            Assert.Equal(0, lifetime.Start());
            Assert.NotNull(asyncBody);
            await asyncBody!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.NotNull(openedHandle);
            await openedHandle!.Closed.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(openedHandle.IsClosed);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task IndependentWindowHandle_invoke_async_returns_value_propagates_errors_and_fails_when_closed()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);

        Task? asyncBody = null;
        try
        {
            var main = new Window(new WindowOptions { Title = "Main" }) { Content = new Div() };
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mgr = app.WindowManager!;
                asyncBody = Task.Run(async () =>
                {
                    try
                    {
                        CounterBox? box = null;
                        var handle = await mgr.OpenOnNewThreadAsync(() => box = new CounterBox())
                            .WaitAsync(TimeSpan.FromSeconds(30));

                        // InvokeAsync<T> 正常求值并返回
                        int builtValue = await handle.InvokeAsync(host =>
                        {
                            box!.Count.Value = 99;
                            host.RunFrame();
                            return box.LastBuiltValue;
                        }).WaitAsync(TimeSpan.FromSeconds(30));
                        Assert.Equal(99, builtValue);

                        // InvokeAsync 异常传播
                        var boom = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                            handle.InvokeAsync(_ => throw new InvalidOperationException("boom")).WaitAsync(TimeSpan.FromSeconds(30)));
                        Assert.Equal("boom", boom.Message);

                        await handle.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30));

                        // 关闭后调用 InvokeAsync 立即抛 ObjectDisposedException，不挂起
                        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
                            handle.InvokeAsync(_ => 1).WaitAsync(TimeSpan.FromSeconds(30)));

                    }
                    finally
                    {
                        main.Host?.Dispatcher?.Post(main.Close);
                    }
                });
            };

            Assert.Equal(0, lifetime.Start());
            Assert.NotNull(asyncBody);
            await asyncBody!.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public async Task OpenOnNewThreadAsync_cancels_cleanly_when_cancelled_during_content_factory()
    {
        var lifetime = NewDesktopLifetime(out _);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);

        Task? asyncBody = null;
        try
        {
            var main = new Window(new WindowOptions { Title = "Main" }) { Content = new Div() };
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mgr = app.WindowManager!;
                asyncBody = Task.Run(async () =>
                {
                    try
                    {
                        using var cts = new CancellationTokenSource();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                        {
                            await mgr.OpenOnNewThreadAsync(() =>
                            {
                                cts.Cancel();
                                return new Div();
                            }, cancellationToken: cts.Token).WaitAsync(TimeSpan.FromSeconds(30));
                        });

                        Assert.Empty(lifetime.IndependentWindows);
                    }
                    finally
                    {
                        main.Host?.Dispatcher?.Post(main.Close);
                    }
                });
            };

            Assert.Equal(0, lifetime.Start());
            Assert.NotNull(asyncBody);
            await asyncBody!.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }
}
