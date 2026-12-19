using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUI.DevTools.Tests;

/// <summary>
/// 浏览器 / 移动端（单视图）上的 <c>UseDevToolsPanel()</c>：停靠在应用视图里、浮动按钮、多指轻触与浏览器快捷键。
/// 与 <see cref="DockHostAndRemoteTests"/> 同一个类（单视图生命周期会设置进程唯一的 <see cref="Application.Current"/>，同类测试串行执行）。
/// </summary>
public partial class DockHostAndRemoteTests
{
    /// <summary>与浏览器 / 移动端构建器相同的挂载路径（<see cref="AppBuilder{TSelf}.AttachSingleView(Application, WindowImpl, PlatformBackend, RenderBackend, string[])"/>），平台换成无窗口平台。</summary>
    sealed class SingleViewTestBuilder : AppBuilder<SingleViewTestBuilder>
    {
        public readonly HeadlessPlatform Platform = new();
        public readonly SoftwareRenderBackend Backend = new();
        public HeadlessWindow? Window;

        public static SingleViewTestBuilder Create() => new SingleViewTestBuilder().UseTextEngine(Harness.CreateTextEngine());

        public SingleViewRun Attach(Size size, Node root, params string[] args)
        {
            Window = (HeadlessWindow)Platform.CreateWindow(new WindowOptions { Size = size });
            var session = AttachSingleView(CreateRootApplication(() => root), Window, Platform, Backend, args);
            return new SingleViewRun(this, session);
        }
    }

    sealed class SingleViewRun(SingleViewTestBuilder builder, IDisposable session) : IDisposable
    {
        public HeadlessPlatform Platform => builder.Platform;
        public HeadlessWindow Window => builder.Window!;
        public UIHost Host => ((SingleViewApplicationLifetime)Application.Current!.Lifetime!).Host!;
        public DevToolsDockHost? Dock => Host.Root.RootNode as DevToolsDockHost;

        public void Frames(int n = 4)
        {
            for (int i = 0; i < n; i++) Platform.RunFrame();
        }

        public Element? Find(string id) => Harness.Descendants(Host.Root.RootElement).FirstOrDefault(e => e.Id == id);

        public void Tap(Point p, long id = 1)
        {
            Window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, id, p, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
            Window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, id, p, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero));
        }

        public void Dispose()
        {
            session.Dispose();
            builder.Backend.Dispose();
        }
    }

    static Node PhoneContent() => new Div
    {
        Id = "phone-root",
        Style = "width:100%;height:100%;",
        Children = [new Button { Id = "phone-btn", Style = "width:120px;height:40px;", Children = ["Tap"] }],
    };

    [Fact]
    public void UseDevToolsPanel_docks_at_the_bottom_of_a_portrait_single_view_with_a_launcher()
    {
        var content = PhoneContent();
        using var run = SingleViewTestBuilder.Create().UseDevToolsPanel().Attach(new Size(390, 844), content);
        run.Frames();

        // 单视图不能开第二个窗口：主视图被包进停靠宿主，没有独立面板窗口
        var dock = Assert.IsType<DevToolsDockHost>(run.Host.Root.RootNode);
        Assert.Same(content, dock.Content);
        Assert.Null(DevToolsPanel.GetAttached(run.Host));
        Assert.Equal(DockPosition.Bottom, dock.Position);
        Assert.False(dock.IsOpen);
        Assert.NotNull(run.Find("phone-btn"));

        // 浮动按钮在右下角，点按打开面板
        var launcher = run.Find("dt-launcher");
        Assert.NotNull(launcher);
        Assert.True(launcher!.BoundingRect.Right <= 390 && launcher.BoundingRect.Right > 300, launcher.BoundingRect.ToString());
        Assert.True(launcher.BoundingRect.Bottom <= 844 && launcher.BoundingRect.Bottom > 700, launcher.BoundingRect.ToString());
        Assert.True(launcher.BoundingRect.Width >= 44, "touch launcher must be at least 44pt: " + launcher.BoundingRect);
        run.Tap(launcher.BoundingRect.Center);
        run.Frames(8);

        Assert.True(dock.IsOpen);
        Assert.Null(run.Find("dt-launcher"));
        var panel = run.Find("dt-dock-panel")!;
        var app = run.Find("dt-dock-app")!;
        // 竖屏：约一半高度停靠底部，面板窄于分栏断点时上下分栏
        Assert.Equal(422f, panel.BoundingRect.Height, 2f);
        Assert.Equal(390f, panel.BoundingRect.Width, 1f);
        Assert.True(app.BoundingRect.Bottom <= panel.BoundingRect.Top + 0.5f);
        Assert.True(dock.Model!.IsStackedLayout);
        Assert.True(run.Find("dt-dock-host")!.HasClass("dt-touch"));

        // 面板里的关闭按钮收起面板，浮动按钮回来
        var close = run.Find("dt-dock-close")!;
        Assert.True(close.BoundingRect.Width >= 36, "touch toolbar buttons must be enlarged: " + close.BoundingRect);
        run.Tap(close.BoundingRect.Center);
        run.Frames(6);
        Assert.False(dock.IsOpen);
        Assert.NotNull(run.Find("dt-launcher"));
    }

    [Fact]
    public void Adaptive_dock_follows_rotation_until_the_user_moves_the_panel()
    {
        using var run = SingleViewTestBuilder.Create().UseDevToolsPanel(o => o.OpenOnAttach = true).Attach(new Size(390, 844), PhoneContent());
        run.Frames(8);
        var dock = run.Dock!;
        Assert.Equal(DockPosition.Bottom, dock.Position);

        // 横过来：宽屏横向停靠右侧（约 45% 宽）
        run.Window.SetClientSize(new Size(844, 390));
        run.Frames(8);
        Assert.Equal(DockPosition.Right, dock.Position);
        Assert.Equal(380f, run.Find("dt-dock-panel")!.BoundingRect.Width, 1f);

        // 用户自己换了位置之后，旋转不再改动它
        dock.SetPosition(DockPosition.Left);
        run.Window.SetClientSize(new Size(390, 844));
        run.Frames(8);
        Assert.Equal(DockPosition.Left, dock.Position);
    }

    [Theory]
    [InlineData(390, 844, DockPosition.Bottom, 422)]
    [InlineData(844, 390, DockPosition.Right, 380)]
    [InlineData(1280, 800, DockPosition.Right, 480)]
    [InlineData(700, 500, DockPosition.Bottom, 250)]
    [InlineData(1024, 1366, DockPosition.Bottom, 683)]
    public void Adaptive_layout_picks_side_or_bottom_from_the_viewport(float width, float height, DockPosition position, float size)
    {
        var layout = DevToolsDockHost.AdaptiveLayoutFor(new Size(width, height));
        Assert.Equal(position, layout.Position);
        Assert.Equal(size, layout.Size, 0.5f);
    }

    [Fact]
    public void UseDevToolsPanel_docks_on_the_right_of_a_wide_landscape_view()
    {
        using var run = SingleViewTestBuilder.Create()
            .UseDevToolsPanel(o => o.OpenOnAttach = true)
            .Attach(new Size(1280, 800), PhoneContent());
        run.Frames(8);

        var dock = run.Dock!;
        Assert.Equal(DockPosition.Right, dock.Position);
        Assert.True(dock.IsOpen);
        Assert.Equal(480f, run.Find("dt-dock-panel")!.BoundingRect.Width, 1f);
    }

    [Fact]
    public void Window_mode_falls_back_to_docked_and_launch_argument_opens_the_panel()
    {
        using var run = SingleViewTestBuilder.Create()
            .UseDevToolsPanel(o =>
            {
                o.Mode = DevToolsPanelMode.Window;
                o.ConfigureDock = d => d.ShowLauncher = false;
            })
            .Attach(new Size(390, 844), PhoneContent(), AppLaunchOptions.DevToolsArgument);
        run.Frames(8);

        var dock = run.Dock!;
        Assert.True(dock.IsOpen);
        Assert.Null(DevToolsPanel.GetAttached(run.Host));
        dock.Close();
        run.Frames();
        Assert.Null(run.Find("dt-launcher"));
    }

    [Fact]
    public void Three_finger_tap_toggles_the_docked_panel_without_reaching_the_app()
    {
        int appDowns = 0;
        var content = new Div
        {
            Id = "touch-root",
            Style = "width:100%;height:100%;",
            OnPointerDown = _ => appDowns++,
        };
        using var run = SingleViewTestBuilder.Create().UseDevToolsPanel().Attach(new Size(390, 844), content);
        run.Frames();
        var dock = run.Dock!;

        void Touch(RawPointerEventType type, long id, float x) =>
            run.Window.SendPointer(new RawPointerEvent(type, PointerType.Touch, id, new Point(x, 200), PointerButtons.Left,
                type == RawPointerEventType.Up ? PointerButtons.None : PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));

        Touch(RawPointerEventType.Down, 11, 100);
        Touch(RawPointerEventType.Down, 12, 150);
        Touch(RawPointerEventType.Down, 13, 200);
        Touch(RawPointerEventType.Move, 13, 205);
        Touch(RawPointerEventType.Up, 13, 205);
        Touch(RawPointerEventType.Up, 12, 150);
        // 第三根手指抬起前再落一根：同一次按压只触发一次
        Touch(RawPointerEventType.Down, 14, 250);
        Touch(RawPointerEventType.Up, 14, 250);
        Touch(RawPointerEventType.Up, 11, 100);
        run.Frames(6);

        Assert.True(dock.IsOpen);
        // 前两根手指照常进入应用（按下时还不是手势），触发手势的第三根被截获
        Assert.Equal(3, appDowns);

        Touch(RawPointerEventType.Down, 21, 100);
        Touch(RawPointerEventType.Down, 22, 150);
        Touch(RawPointerEventType.Down, 23, 200);
        Touch(RawPointerEventType.Up, 23, 200);
        Touch(RawPointerEventType.Up, 22, 150);
        Touch(RawPointerEventType.Up, 21, 100);
        run.Frames(6);
        Assert.False(dock.IsOpen);
    }

    [Fact]
    public void Alt_shift_d_toggles_the_panel_where_the_browser_reserves_ctrl_shift_i()
    {
        using var run = SingleViewTestBuilder.Create().UseDevToolsPanel().Attach(new Size(1024, 700), PhoneContent());
        run.Frames();
        var dock = run.Dock!;

        void Press(PhysicalKey key, KeyModifiers mods)
        {
            run.Window.SendKey(new RawKeyEvent(RawKeyEventType.Down, key, mods, false, 0, TimeSpan.Zero));
            run.Window.SendKey(new RawKeyEvent(RawKeyEventType.Up, key, mods, false, 0, TimeSpan.Zero));
            run.Frames(4);
        }

        Press(PhysicalKey.KeyD, KeyModifiers.Alt | KeyModifiers.Shift);
        Assert.True(dock.IsOpen);
        Press(PhysicalKey.KeyD, KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Control);
        Assert.True(dock.IsOpen);
        Press(PhysicalKey.KeyD, KeyModifiers.Alt | KeyModifiers.Shift);
        Assert.False(dock.IsOpen);
        // 浏览器的默认面板快捷键在桌面 / 原生平台上照常可用
        Press(PhysicalKey.KeyI, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.True(dock.IsOpen);
    }

    [Fact]
    public void Desktop_builder_keeps_the_separate_window_by_default_and_docks_on_request()
    {
        using (var builder = AwAppBuilder.Create().UsePlatform(new HeadlessPlatform()).UseTextEngine(Harness.CreateTextEngine()).UseDevToolsPanel())
        {
            using var host = builder.CreateHost(new TextNode("windowed"));
            Assert.NotNull(DevToolsPanel.GetAttached(host));
            Assert.IsNotType<DevToolsDockHost>(host.Root.RootNode);
            DevToolsPanel.GetAttached(host)!.Dispose();
        }

        using var docked = AwAppBuilder.Create().UsePlatform(new HeadlessPlatform()).UseTextEngine(Harness.CreateTextEngine())
            .UseDevToolsPanel(o => o.Mode = DevToolsPanelMode.Docked);
        using var dockedHost = docked.CreateHost(new TextNode("docked"));
        var dock = Assert.IsType<DevToolsDockHost>(dockedHost.Root.RootNode);
        Assert.Null(DevToolsPanel.GetAttached(dockedHost));
        // 桌面停靠：不显示浮动按钮，保留弹出独立窗口
        dock.Open();
        Assert.NotNull(dock.Undock());
        dock.Dispose();
    }

    [Fact]
    public void Browser_builder_namespace_exposes_the_same_extension()
    {
        // 浏览器 / 移动端应用只 using 自己的构建器命名空间；扩展方法对任何 AppBuilder<TSelf> 都成立
        var builder = SingleViewTestBuilder.Create();
        Assert.Same(builder, AwAUI.Browser.DevToolsAppBuilderExtensions.UseDevToolsPanel(builder));
        Assert.Same(builder, AwAUI.iOS.DevToolsAppBuilderExtensions.UseDevToolsPanel(builder));
        Assert.Same(builder, AwAUI.Android.DevToolsAppBuilderExtensions.UseDevToolsPanel(builder));
        Assert.Same(builder, AwAUI.HarmonyOS.DevToolsAppBuilderExtensions.UseDevToolsPanel(builder));
        builder.Dispose();
    }

    [Theory]
    [InlineData("?devtools", true)]
    [InlineData("devtools", true)]
    [InlineData("?renderer=software&devtools=1", true)]
    [InlineData("?devtools=open&x=1", true)]
    [InlineData("?devtools=0", false)]
    [InlineData("?devtoolsx=1", false)]
    [InlineData("?xdevtools", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Page_query_requests_the_panel_like_the_launch_argument(string? search, bool expected) =>
        Assert.Equal(expected, AppLaunchOptions.DevToolsRequestedByQuery(search));
}
