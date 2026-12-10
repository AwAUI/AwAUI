using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 多窗口父子关系、异步模态对话框、嵌套模态栈、运行时几何与生命周期观测测试（design/35，D73–D75、D77）。
/// </summary>
[Collection("Application")]
public partial class MultiWindowAndModalTests
{
    sealed partial class ClickTracker : Component
    {
        public int ClickCount { get; private set; }
        public int KeyCount { get; private set; }

        protected override Node Build() => new Div
        {
            Style = "width: 100%; height: 100%;",
            TabIndex = 0,
            OnPointerDown = _ => ClickCount++,
            OnKeyDown = _ => KeyCount++,
        };
    }

    sealed partial class Blank : Component
    {
        protected override Node Build() => new Div();
    }

    static DesktopApplicationLifetime NewLifetime(out HeadlessPlatform platform)
    {
        platform = new HeadlessPlatform();
        return new DesktopApplicationLifetime(platform, new SoftwareRenderBackend(), new TestTextEngine());
    }

    static Window NewWindow(string title = "win", Node? content = null) =>
        new(new WindowOptions { Title = title, Size = new Size(320, 200) }) { Content = content ?? new Blank() };

    static void RunWithApp(Action<DesktopApplicationLifetime, HeadlessPlatform, Application> body)
    {
        var lifetime = NewLifetime(out var platform);
        var app = new Application { Lifetime = lifetime };
        Application.SetCurrent(app);
        try
        {
            body(lifetime, platform, app);
        }
        finally
        {
            Application.ClearCurrent(app);
        }
    }

    [Fact]
    public void Show_with_owner_bridges_platform_owner_and_tracks_owned_windows()
    {
        RunWithApp((lifetime, _, _) =>
        {
            var main = NewWindow("main");
            var child = NewWindow("child");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                child.Show(main);
                Assert.Same(main, child.Owner);
                Assert.Single(main.OwnedWindows);
                Assert.Same(child, main.OwnedWindows[0]);
                Assert.Same(main.Host!.Window, child.Options.Owner);
                var childImpl = Assert.IsType<HeadlessWindow>(child.Host!.Window);
                Assert.Same(main.Host.Window, childImpl.Owner);
                Assert.False(child.IsModal);
                Assert.False(main.IsModalBlocked);

                child.Close();
                Assert.Empty(main.OwnedWindows);
                main.Close();
            };

            lifetime.Start();
            Assert.Empty(lifetime.Windows);
        });
    }

    [Fact]
    public void Invalid_owner_configurations_throw()
    {
        RunWithApp((lifetime, _, _) =>
        {
            var main = NewWindow("main");
            var unshown = NewWindow("unshown");
            var child = NewWindow("child");
            lifetime.MainWindow = main;

            Assert.Throws<InvalidOperationException>(() => main.Owner = main);

            main.Opened += _ =>
            {
                Assert.Throws<ArgumentNullException>(() => child.Show(null!));
                Assert.Throws<InvalidOperationException>(() => child.Show(child));
                Assert.Throws<InvalidOperationException>(() => child.Show(unshown));

                var closedOwner = NewWindow("closed");
                closedOwner.Show();
                closedOwner.Close();
                Assert.Throws<InvalidOperationException>(() => child.Show(closedOwner));

                main.Close();
            };

            lifetime.Start();
        });
    }

    [Fact]
    public void Closing_owner_cascades_to_owned_windows_and_respects_child_cancel()
    {
        RunWithApp((lifetime, _, _) =>
        {
            var main = NewWindow("main");
            var child1 = NewWindow("child1");
            var child2 = NewWindow("child2");
            var closeOrder = new List<string>();
            bool allowChild2Close = false;

            child1.Closed += _ => closeOrder.Add("child1");
            child2.Closing += () => allowChild2Close;
            child2.Closed += _ => closeOrder.Add("child2");
            main.Closed += _ => closeOrder.Add("main");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                child1.Show(main);
                child2.Show(main);

                // child2 拦截关闭：整个级联中止，main 与 child1 都保持打开
                main.Close();
                Assert.False(main.IsClosed);
                Assert.False(child1.IsClosed);
                Assert.False(child2.IsClosed);

                // 允许后逆序关闭：child2 → child1 → main
                allowChild2Close = true;
                main.Close();
            };

            lifetime.Start();
            Assert.Equal(new[] { "child2", "child1", "main" }, closeOrder);
            Assert.Empty(lifetime.Windows);
        });
    }

    [Fact]
    public async Task ShowDialogAsync_returns_typed_result_and_respects_closing_cancel()
    {
        Task<string?>? dialogTask = null;
        Task<int>? defaultTask = null;
        Task<int>? mismatchTask = null;

        RunWithApp((lifetime, _, _) =>
        {
            var main = NewWindow("main");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mainImpl = Assert.IsType<HeadlessWindow>(main.Host!.Window);

                // 1. Closing 取消时不得完成 Task，且必须丢弃暂存的 result
                bool allowClose = false;
                var d1 = NewWindow("dialog1");
                d1.Closing += () => allowClose;
                dialogTask = d1.ShowDialogAsync<string>(main);

                Assert.True(d1.IsModal);
                Assert.True(main.IsModalBlocked);
                Assert.Equal(1, mainImpl.ModalBlockCount);
                Assert.Throws<InvalidOperationException>(() => d1.Hide());

                d1.Close("rejected-result");
                Assert.False(d1.IsClosed);
                Assert.False(dialogTask.IsCompleted);
                Assert.Null(d1.DialogResult);

                allowClose = true;
                d1.Close("accepted-result");
                Assert.True(d1.IsClosed);
                Assert.Equal("accepted-result", d1.DialogResult);
                Assert.False(main.IsModalBlocked);
                Assert.Equal(0, mainImpl.ModalBlockCount);

                // 2. 直接关闭（不传 result）返回 default(int)
                var d2 = NewWindow("dialog2");
                defaultTask = d2.ShowDialogAsync<int>(main);
                d2.Close();

                // 3. 结果类型不匹配抛出 InvalidCastException
                var d3 = NewWindow("dialog3");
                mismatchTask = d3.ShowDialogAsync<int>(main);
                d3.Close("not-an-int");

                main.Close();
            };

            lifetime.Start();
        });

        Assert.Equal("accepted-result", await dialogTask!);
        Assert.Equal(0, await defaultTask!);
        await Assert.ThrowsAsync<InvalidCastException>(() => mismatchTask!);
    }

    [Fact]
    public async Task ShowDialogAsync_cancellation_token_requests_close_and_respects_closing_guard()
    {
        Task? dialogTask = null;

        RunWithApp((lifetime, _, _) =>
        {
            var main = NewWindow("main");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                using var cts = new CancellationTokenSource();
                bool allowClose = false;
                var dialog = NewWindow("cancellable");
                dialog.Closing += () => allowClose;

                dialogTask = dialog.ShowDialogAsync(main, cts.Token);

                // 第一次取消被 Closing 拦截：窗口仍打开
                cts.Cancel();
                Assert.False(dialog.IsClosed);
                Assert.False(dialogTask.IsCompleted);

                // 放行后手动关闭完成任务
                allowClose = true;
                dialog.Close();
                Assert.True(dialog.IsClosed);

                main.Close();
            };

            lifetime.Start();
        });

        await dialogTask!;
    }

    [Fact]
    public async Task Nested_modal_stack_maintains_block_counts_and_focus_restoration()
    {
        Task? t1 = null;
        Task? t2 = null;

        RunWithApp((lifetime, _, _) =>
        {
            var tracker = new ClickTracker();
            var main = NewWindow("main", tracker);
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mainImpl = Assert.IsType<HeadlessWindow>(main.Host!.Window);
                main.Host.RunFrame();

                var modal1 = NewWindow("modal1");
                t1 = modal1.ShowDialogAsync(main);
                var modal1Impl = Assert.IsType<HeadlessWindow>(modal1.Host!.Window);

                var modal2 = NewWindow("modal2");
                t2 = modal2.ShowDialogAsync(modal1);
                var modal2Impl = Assert.IsType<HeadlessWindow>(modal2.Host!.Window);

                Assert.True(main.IsModalBlocked);
                Assert.True(modal1.IsModalBlocked);
                Assert.False(modal2.IsModalBlocked);
                Assert.Equal(1, mainImpl.ModalBlockCount);
                Assert.Equal(1, modal1Impl.ModalBlockCount);

                // 托管输入屏障：在阻塞的 main 上发送点击、按键、文本应被丢弃，并自动激活最顶层 modal2
                int prevModal2Activates = modal2Impl.ActivateCount;
                mainImpl.SendPointer(new RawPointerEvent(
                    RawPointerEventType.Down, PointerType.Mouse, 1, new Point(10, 10),
                    PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
                mainImpl.SendKey(new RawKeyEvent(
                    RawKeyEventType.Down, PhysicalKey.KeyA, KeyModifiers.None, false, 0, TimeSpan.Zero, "a"));
                mainImpl.SendText("abc");

                Assert.Equal(0, tracker.ClickCount);
                Assert.Equal(0, tracker.KeyCount);
                Assert.True(modal2Impl.ActivateCount > prevModal2Activates);

                // 关闭 modal2：解禁并激活 modal1，但 main 仍保持阻塞
                int prevModal1Activates = modal1Impl.ActivateCount;
                modal2.Close();
                Assert.False(modal1.IsModalBlocked);
                Assert.Equal(0, modal1Impl.ModalBlockCount);
                Assert.True(modal1Impl.ActivateCount > prevModal1Activates);
                Assert.True(main.IsModalBlocked);
                Assert.Equal(1, mainImpl.ModalBlockCount);

                // 关闭 modal1：解禁并激活 main
                int prevMainActivates = mainImpl.ActivateCount;
                modal1.Close();
                Assert.False(main.IsModalBlocked);
                Assert.Equal(0, mainImpl.ModalBlockCount);
                Assert.True(mainImpl.ActivateCount > prevMainActivates);

                main.Close();
            };

            lifetime.Start();
        });

        await t2!;
        await t1!;
    }

    [Fact]
    public void Lifetime_tracks_active_window_and_raises_window_lifecycle_events()
    {
        RunWithApp((lifetime, _, _) =>
        {
            var opened = new List<string>();
            var closed = new List<string>();
            var activeHistory = new List<string?>();
            var mainActivationEvents = new List<bool>();
            int mainActivatedCount = 0;
            int mainDeactivatedCount = 0;

            lifetime.WindowOpened += w => opened.Add(w.Title);
            lifetime.WindowClosed += w => closed.Add(w.Title);
            lifetime.ActiveWindowChanged += w => activeHistory.Add(w?.Title);

            var main = NewWindow("main");
            main.Activated += _ => mainActivatedCount++;
            main.Deactivated += _ => mainDeactivatedCount++;
            main.IsActiveChanged += (_, active) => mainActivationEvents.Add(active);

            var secondary = NewWindow("secondary");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mainImpl = Assert.IsType<HeadlessWindow>(main.Host!.Window);
                secondary.Show();
                var secImpl = Assert.IsType<HeadlessWindow>(secondary.Host!.Window);

                mainImpl.SendActivated(false);
                secImpl.SendActivated(true);
                Assert.Same(secondary, lifetime.ActiveWindow);

                secImpl.SendActivated(false);
                mainImpl.SendActivated(true);
                Assert.Same(main, lifetime.ActiveWindow);

                secondary.Close();
                main.Close();
            };

            lifetime.Start();

            Assert.Equal(new[] { "main", "secondary" }, opened);
            Assert.Equal(new[] { "secondary", "main" }, closed);
            Assert.Equal(1, mainActivatedCount);
            Assert.Equal(1, mainDeactivatedCount);
            Assert.Equal(new[] { false, true }, mainActivationEvents);
            Assert.Null(lifetime.ActiveWindow);
            Assert.Contains("secondary", activeHistory);
        });
    }

    [Fact]
    public void Runtime_resize_constraints_drag_resize_and_capabilities_work()
    {
        RunWithApp((lifetime, _, _) =>
        {
            var main = NewWindow("main");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var impl = Assert.IsType<HeadlessWindow>(main.Host!.Window);
                Assert.True(main.Capabilities.HasFlag(WindowCapabilities.MultipleWindows));
                Assert.True(main.Capabilities.HasFlag(WindowCapabilities.InteractiveResize));

                main.MinWidth = 200;
                main.MaxWidth = 500;
                main.Resize(new Size(640, 260));
                Assert.Equal(500, main.ClientSize.Width);
                Assert.Equal(260, main.ClientSize.Height);

                main.Resizable = false;
                Assert.False(impl.Resizable);

                Assert.True(main.BeginDragResize(WindowResizeEdge.SouthEast));
                Assert.Equal(1, impl.DragResizeCount);
                Assert.Equal(WindowResizeEdge.SouthEast, impl.LastDragResizeEdge);

                // 模拟 Wayland 受限能力位：不支持客户端定位、置顶与交互缩放
                impl.SimulatedCapabilities = WindowCapabilities.MultipleWindows | WindowCapabilities.WindowOwnership;
                Assert.False(main.Capabilities.HasFlag(WindowCapabilities.ClientPositioning));
                Assert.False(main.BeginDragResize(WindowResizeEdge.East));

                main.Close();
            };

            lifetime.Start();
        });
    }

    [Fact]
    public void ClosingRequested_distinguishes_user_owner_programmatic_and_shutdown_reasons()
    {
        RunWithApp((lifetime, _, _) =>
        {
            var mainReasons = new List<WindowCloseReason>();
            var childReasons = new List<WindowCloseReason>();

            var main = NewWindow("main");
            var child = NewWindow("child");
            lifetime.MainWindow = main;

            // 模拟典型托盘应用：点关闭按钮时隐藏到托盘，但允许 ApplicationShutdown 正常退出
            main.ClosingRequested += e =>
            {
                mainReasons.Add(e.Reason);
                if (e.Reason == WindowCloseReason.UserClosing)
                {
                    e.Cancel = true;
                    main.Hide();
                }
            };
            child.ClosingRequested += e => childReasons.Add(e.Reason);

            main.Opened += _ =>
            {
                child.Show(main);
                var mainImpl = Assert.IsType<HeadlessWindow>(main.Host!.Window);

                // 用户点 X：先级联关闭子窗（OwnerWindowClosing），随后 main 收到 UserClosing 并拦截隐藏
                mainImpl.Close();
                Assert.True(child.IsClosed);
                Assert.Equal(new[] { WindowCloseReason.OwnerWindowClosing }, childReasons);
                Assert.False(main.IsClosed);
                Assert.False(main.IsVisible);

                // BringToFront 重新显示并激活
                main.BringToFront();
                Assert.True(main.IsVisible);

                // 生命周期退出：main 收到 ApplicationShutdown 且不被拦截
                Assert.True(lifetime.TryShutdown());
            };

            lifetime.Start();
            Assert.True(main.IsClosed);
            Assert.Equal(new[] { WindowCloseReason.UserClosing, WindowCloseReason.ApplicationShutdown }, mainReasons);
        });
    }

    [Fact]
    public async Task Sibling_modal_windows_on_same_owner_keep_owner_blocked_until_last_closes()
    {
        Task? t1 = null;
        Task? t2 = null;

        RunWithApp((lifetime, _, _) =>
        {
            var main = NewWindow("main");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mainImpl = Assert.IsType<HeadlessWindow>(main.Host!.Window);
                var m1 = NewWindow("m1");
                var m2 = NewWindow("m2");

                t1 = m1.ShowDialogAsync(main);
                t2 = m2.ShowDialogAsync(main);

                Assert.Equal(1, mainImpl.ModalBlockCount);
                Assert.True(main.IsModalBlocked);

                var m1Impl = Assert.IsType<HeadlessWindow>(m1.Host!.Window);
                int prevM1Activates = m1Impl.ActivateCount;

                // 关闭 m2 后，m1 仍在栈中，main 必须继续阻塞且激活 m1
                m2.Close();
                Assert.Equal(1, mainImpl.ModalBlockCount);
                Assert.True(main.IsModalBlocked);
                Assert.True(m1Impl.ActivateCount > prevM1Activates);

                // 关闭 m1 后才彻底解禁 main
                m1.Close();
                Assert.Equal(0, mainImpl.ModalBlockCount);
                Assert.False(main.IsModalBlocked);

                main.Close();
            };

            lifetime.Start();
        });

        await t2!;
        await t1!;
    }

    [Fact]
    public void Placement_centering_ensure_on_screen_bring_to_front_and_attention_work()
    {
        RunWithApp((lifetime, platform, _) =>
        {
            var main = NewWindow("main");
            var child = NewWindow("child");
            lifetime.MainWindow = main;

            main.Opened += _ =>
            {
                var mainImpl = Assert.IsType<HeadlessWindow>(main.Host!.Window);

                // 居中到主显示器工作区（默认 1920x1080）
                main.CenterOnScreen();
                Assert.NotNull(main.CurrentScreen);
                var work = platform.Screens.Primary.WorkingArea;
                Assert.Equal(work.X + (work.Width - main.ClientSize.Width) / 2f, main.Position.X, 1);
                Assert.Equal(work.Y + (work.Height - main.ClientSize.Height) / 2f, main.Position.Y, 1);

                // 拖动到普通位置并最大化：GetPlacement 仍应保留普通态还原坐标与尺寸
                mainImpl.SendPositionChanged(new Point(120, 140));
                main.Resize(new Size(640, 480));
                mainImpl.SendStateChanged(WindowState.Maximized);
                mainImpl.SendPositionChanged(new Point(0, 0));

                var saved = main.GetPlacement();
                Assert.Equal(WindowState.Maximized, saved.State);
                Assert.Equal(new Point(120, 140), saved.Position);
                Assert.Equal(new Size(640, 480), saved.Size);

                // 模拟断开外接显示器后恢复越界坐标：EnsureOnScreen 钳制回可见工作区
                main.ApplyPlacement(new WindowPlacement(new Point(5000, 4000), new Size(400, 300), WindowState.Normal), ensureOnScreen: true);
                Assert.True(main.Position.X + main.ClientSize.Width <= work.Right + 0.1f);
                Assert.True(main.Position.Y + main.ClientSize.Height <= work.Bottom + 0.1f);

                // CenterOnOwner
                child.Show(main);
                child.CenterOnOwner();
                Assert.True(child.Position.X >= work.X && child.Position.Y >= work.Y);

                // BringToFront 还原最小化并激活
                main.WindowState = WindowState.Minimized;
                int prevActivates = mainImpl.ActivateCount;
                main.BringToFront();
                Assert.Equal(WindowState.Normal, main.WindowState);
                Assert.True(mainImpl.ActivateCount > prevActivates);

                // RequestAttention
                main.RequestAttention(WindowAttentionKind.Critical);
                Assert.Equal(1, mainImpl.AttentionRequestCount);
                Assert.Equal(WindowAttentionKind.Critical, mainImpl.LastAttentionKind);
                main.RequestAttention(WindowAttentionKind.None);
                Assert.Equal(2, mainImpl.AttentionRequestCount);
                Assert.Equal(WindowAttentionKind.None, mainImpl.LastAttentionKind);

                main.Close();
            };

            lifetime.Start();
        });
    }
}
