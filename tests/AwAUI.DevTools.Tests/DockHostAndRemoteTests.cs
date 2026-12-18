using System.Diagnostics;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools.Tests;

public partial class DockHostAndRemoteTests
{
    [Fact]
    public void DockHost_toggles_positions_and_resizes_via_splitter()
    {
        var platform = new HeadlessPlatform();
        var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "DockTest", Size = new Size(900, 600) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);
        var content = new Div { Id = "app-content", Children = [new UIText { Children = ["App Body"] }] };
        using var dock = new DevToolsDockHost(content, app, new DevToolsDockOptions
        {
            Position = DockPosition.Right,
            InitialSize = 300,
            MinSize = 180,
            MaxSize = 500,
        });
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 4; i++) platform.RunFrame();

        // Initially closed: app takes full width, no panel or splitter
        Assert.False(dock.IsOpen);
        var appEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-app");
        Assert.Equal(900f, appEl.BoundingRect.Width, 1f);
        Assert.Null(Harness.Descendants(app.Root.RootElement).FirstOrDefault(e => e.Id == "dt-dock-panel"));
        Assert.Null(Harness.Descendants(app.Root.RootElement).FirstOrDefault(e => e.Id == "dt-dock-splitter"));

        // Open on Right: app shrinks, splitter + panel appear on the right
        dock.Open();
        for (int i = 0; i < 8; i++) platform.RunFrame();
        Assert.True(dock.IsOpen);
        Assert.True(dock.Model!.Loaded);

        appEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-app");
        var splitterEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-splitter");
        var panelEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-panel");
        Assert.Equal(300f, panelEl.BoundingRect.Width, 1f);
        Assert.True(appEl.BoundingRect.Right <= splitterEl.BoundingRect.Left + 0.5f);
        Assert.True(splitterEl.BoundingRect.Right <= panelEl.BoundingRect.Left + 0.5f);

        // Drag splitter left by 60px -> right-docked panel grows from 300 to 360
        var start = splitterEl.BoundingRect.Center;
        SendPointer(window, RawPointerEventType.Down, start, PointerButtons.Left, PointerButtons.Left);
        SendPointer(window, RawPointerEventType.Move, new Point(start.X - 60, start.Y), PointerButtons.None, PointerButtons.Left);
        SendPointer(window, RawPointerEventType.Up, new Point(start.X - 60, start.Y), PointerButtons.Left, PointerButtons.None);
        for (int i = 0; i < 4; i++) platform.RunFrame();

        Assert.Equal(360f, dock.DockSize, 1f);
        panelEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-panel");
        Assert.Equal(360f, panelEl.BoundingRect.Width, 1f);

        // Clamp to MinSize / MaxSize
        dock.SetDockSize(50f);
        Assert.Equal(180f, dock.DockSize, 0.1f);
        dock.SetDockSize(999f);
        Assert.Equal(500f, dock.DockSize, 0.1f);

        // Switch to Left
        dock.SetPosition(DockPosition.Left);
        for (int i = 0; i < 4; i++) platform.RunFrame();
        appEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-app");
        panelEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-panel");
        Assert.True(panelEl.BoundingRect.Right <= appEl.BoundingRect.Left + 0.5f);

        // Switch to Bottom
        dock.SetPosition(DockPosition.Bottom);
        dock.SetDockSize(220f);
        for (int i = 0; i < 4; i++) platform.RunFrame();
        appEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-app");
        panelEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-panel");
        Assert.Equal(220f, panelEl.BoundingRect.Height, 1f);
        Assert.True(appEl.BoundingRect.Bottom <= panelEl.BoundingRect.Top + 0.5f);

        // Toggle closes it
        dock.Toggle();
        for (int i = 0; i < 4; i++) platform.RunFrame();
        Assert.False(dock.IsOpen);
        Assert.Null(Harness.Descendants(app.Root.RootElement).FirstOrDefault(e => e.Id == "dt-dock-panel"));
    }

    [Fact]
    public void RemoteDevToolsSession_connects_to_websocket_and_drives_panel()
    {
        using var h = new Harness(attach: false);
        var dt = h.App.EnableDevTools(new UIDevToolsOptions
        {
            ListenWebSocket = true,
            Port = 0,
            AppName = "RemoteSessionApp",
        });

        using var session = ConnectRemote(dt.WebSocketEndpoint!, h.Platform, h.Backend, h.TextEngine);
        session.Open();

        Assert.True(session.IsOpen);
        var sw = Stopwatch.StartNew();
        while (!session.Panel.Model!.Loaded)
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(15))
                throw new TimeoutException("RemoteDevToolsSession did not load in time.");
            h.Frames();
            Thread.Sleep(2);
        }

        Assert.Equal("RemoteSessionApp", session.Panel.Model.AppName);
        session.Close();
        Assert.False(session.IsOpen);
    }

    sealed partial class MountCounterView : Component
    {
        public int MountCount { get; private set; }
        public int UnmountCount { get; private set; }

        protected override void OnMount() => MountCount++;
        protected override void OnUnmount() => UnmountCount++;

        protected override Node Build() => new Div
        {
            Id = "app-root",
            Style = "width:100%;height:100%;",
            Children =
            [
                new Button { Id = "app-btn", Style = "width:120px;height:36px;", Children = ["Run"] },
            ],
        };
    }

    sealed class SingleViewTestApp(Node mainView) : Application
    {
        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is SingleViewApplicationLifetime single)
                single.MainView = mainView;
        }
    }

    [Fact]
    public void DockHost_attach_wraps_single_view_lifetime_host()
    {
        var platform = new HeadlessPlatform();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "DockAttachTest", Size = new Size(900, 600) });
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var lifetime = new SingleViewApplicationLifetime(window, platform, backend, textEngine);

        DevToolsDockHost? dock = null;
        lifetime.HostConfigured += host =>
        {
            dock = DevToolsDockHost.Attach(host, new DevToolsDockOptions
            {
                Position = DockPosition.Right,
                InitialSize = 320,
            });
            // Idempotent when called a second time on the same host
            Assert.Same(dock, DevToolsDockHost.Attach(host));
        };

        var view = new MountCounterView();
        using var session = lifetime.Attach(new SingleViewTestApp(view));
        for (int i = 0; i < 4; i++) platform.RunFrame();

        Assert.NotNull(dock);
        Assert.Same(dock, lifetime.Host!.Root.RootNode);
        Assert.Same(view, dock!.Content);
        Assert.NotNull(Harness.Descendants(lifetime.Host.Root.RootElement).FirstOrDefault(e => e.Id == "app-btn"));
    }

    [Fact]
    public void DockHost_attach_wraps_already_mounted_root_and_rejects_empty_host()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "MountedAttach", Size = new Size(800, 500) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        Assert.Throws<InvalidOperationException>(() => DevToolsDockHost.Attach(app));

        var content = new Div { Id = "mounted-body", Children = [new UIText { Children = ["Ready"] }] };
        app.Mount(content);

        using var dock = DevToolsDockHost.Attach(app, new DevToolsDockOptions { Position = DockPosition.Bottom, InitialSize = 200 });
        Assert.Same(dock, app.Root.RootNode);
        Assert.Same(content, dock.Content);
        Assert.Same(dock, DevToolsDockHost.Attach(app));
        Assert.NotNull(Harness.Descendants(app.Root.RootElement).FirstOrDefault(e => e.Id == "dt-dock-app"));
        Assert.NotNull(Harness.Descendants(app.Root.RootElement).FirstOrDefault(e => e.Id == "mounted-body"));
    }

    [Fact]
    public void DockHost_toolbar_switches_position_closes_during_pick_and_excludes_self_from_inspection()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "DockSelfExclude", Size = new Size(900, 600) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        var view = new MountCounterView();
        using var dock = DevToolsDockHost.Attach(app, view, new DevToolsDockOptions
        {
            Position = DockPosition.Right,
            InitialSize = 320,
            OpenInitially = true,
        });
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 10; i++) platform.RunFrame();

        Assert.True(dock.IsOpen);
        Assert.True(dock.Model!.Loaded);

        var splitterEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-splitter");
        var panelEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-panel");
        var appBtn = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "app-btn");

        // Splitter receives resolved CSS variable background color (#e2e8f0, not transparent/white)
        var fb = window.Framebuffer!;
        var splitterCenter = splitterEl.BoundingRect.Center;
        var splitterPixel = fb.GetPixel((int)(splitterCenter.X * window.RenderScale), (int)(splitterCenter.Y * window.RenderScale));
        Assert.InRange(splitterPixel.R, 0xE2 / 255f - 0.02f, 0xE2 / 255f + 0.02f);
        Assert.InRange(splitterPixel.G, 0xE8 / 255f - 0.02f, 0xE8 / 255f + 0.02f);
        Assert.InRange(splitterPixel.B, 0xF0 / 255f - 0.02f, 0xF0 / 255f + 0.02f);

        // Tree / query / hit-test / Components exclude docked DevTools chrome
        var tree = app.DevTools!.Target.Tree!;
        Assert.Null(tree.DescribeNode(panelEl.UniqueId));
        Assert.Null(tree.DescribeNode(splitterEl.UniqueId));
        Assert.NotNull(tree.DescribeNode(appBtn.UniqueId));

        var queryMatches = new List<long>();
        tree.QuerySelectorAll(tree.RootId, "#dt-dock-panel, #dt-dock-splitter, .dt-toolbar", queryMatches);
        Assert.Empty(queryMatches);

        Assert.Equal(0, tree.GetNodeAt(panelEl.BoundingRect.Center, ignorePointerEvents: true));
        Assert.Equal(appBtn.UniqueId, tree.GetNodeAt(appBtn.BoundingRect.Center, ignorePointerEvents: true));

        var components = app.DevTools.Target.Components!.GetTree();
        var componentNames = new List<string>();
        CollectComponentNames(components, componentNames);
        Assert.Contains(nameof(MountCounterView), componentNames);
        Assert.DoesNotContain("PanelView", componentNames);
        Assert.DoesNotContain("Toolbar", componentNames);

        // Enter pick mode: clicking inside app picks app element; clicking docked toolbar controls works without being picked
        app.DevTools.StartInspecting();
        Assert.Equal(AwAUI.Diagnostics.Inspection.InspectMode.Pick, app.DevTools.InspectMode);

        // Hover over docked panel clears pick highlight instead of highlighting DevTools UI
        SendPointer(window, RawPointerEventType.Move, panelEl.BoundingRect.Center, PointerButtons.None, PointerButtons.None);
        platform.RunFrame();
        Assert.Null(app.DevTools.HighlightedElement);

        // Click dock position button while in pick mode -> cycles Right -> Bottom
        var posBtn = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-position");
        Click(window, posBtn.BoundingRect.Center);
        for (int i = 0; i < 4; i++) platform.RunFrame();
        Assert.Equal(DockPosition.Bottom, dock.Position);
        Assert.Equal(AwAUI.Diagnostics.Inspection.InspectMode.Pick, app.DevTools.InspectMode);

        // Click dock close button while in pick mode -> closes docked panel and exits pick mode
        var closeBtn = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-close");
        Click(window, closeBtn.BoundingRect.Center);
        for (int i = 0; i < 4; i++) platform.RunFrame();
        Assert.False(dock.IsOpen);
        Assert.Equal(AwAUI.Diagnostics.Inspection.InspectMode.None, app.DevTools.InspectMode);
    }

    static void CollectComponentNames(IReadOnlyList<AwAUI.Diagnostics.Inspection.ComponentNodeInfo> nodes, List<string> names)
    {
        foreach (var node in nodes)
        {
            names.Add(node.Type);
            if (node.Children is { Count: > 0 }) CollectComponentNames(node.Children, names);
        }
    }

    static void Click(HeadlessWindow w, Point p)
    {
        SendPointer(w, RawPointerEventType.Move, p, PointerButtons.None, PointerButtons.None);
        SendPointer(w, RawPointerEventType.Down, p, PointerButtons.Left, PointerButtons.Left);
        SendPointer(w, RawPointerEventType.Up, p, PointerButtons.Left, PointerButtons.None);
    }

    static RemoteDevToolsSession ConnectRemote(Uri endpoint, PlatformBackend platform, RenderBackend backend, TextEngine textEngine) =>
        RemoteDevToolsSession.ConnectAsync(endpoint, platform, backend, textEngine, openPanel: false).GetAwaiter().GetResult();

    static void SendPointer(HeadlessWindow w, RawPointerEventType type, Point p, PointerButtons changed, PointerButtons buttons) =>
        w.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1, p, changed, buttons, KeyModifiers.None, TimeSpan.Zero, 0.5f, 0, 0));
}
