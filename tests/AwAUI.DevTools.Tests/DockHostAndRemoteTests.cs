using System.Diagnostics;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools.Tests;

public class DockHostAndRemoteTests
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

    static RemoteDevToolsSession ConnectRemote(Uri endpoint, PlatformBackend platform, RenderBackend backend, TextEngine textEngine) =>
        RemoteDevToolsSession.ConnectAsync(endpoint, platform, backend, textEngine, openPanel: false).GetAwaiter().GetResult();

    static void SendPointer(HeadlessWindow w, RawPointerEventType type, Point p, PointerButtons changed, PointerButtons buttons) =>
        w.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1, p, changed, buttons, KeyModifiers.None, TimeSpan.Zero, 0.5f, 0, 0));
}
