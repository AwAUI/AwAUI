using System.Diagnostics;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools.Tests;

public partial class DevToolsPolishTests
{
    sealed partial class StatefulSample : Component
    {
        readonly State<int> _count = new(42);
        readonly Computed<int> _doubled;

        public StatefulSample()
        {
            _doubled = new Computed<int>(() => _count.Value * 2);
        }

        public string Title { get; set; } = "Demo";
        public int Step { get; set; } = 5;

        protected override Node Build() => new Div
        {
            Id = "sample-root",
            Style = "width:100%;height:100%;padding:12px;",
            Children =
            [
                new Div
                {
                    Id = "sample-card",
                    Class = "card primary",
                    Style = "width:200px;height:60px;background-color:#2563eb;",
                    Children =
                    [
                        new Button { Id = "sample-btn", Style = "width:120px;height:32px;", Children = [Title + ":" + _count.Value + "/" + _doubled.Value] },
                    ],
                },
            ],
        };
    }

    [Fact]
    public void Narrow_docked_panel_stacks_vertically_and_wide_bottom_restores_horizontal()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "ResponsiveDock", Size = new Size(900, 600) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        using var dock = DevToolsDockHost.Attach(app, new StatefulSample(), new DevToolsDockOptions
        {
            Position = DockPosition.Right,
            InitialSize = 320,
            OpenInitially = true,
        });
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 8; i++) platform.RunFrame();

        Assert.True(dock.Model!.IsStackedLayout);
        var splitter = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-elements-splitter");
        Assert.True(splitter.HasClass("dt-hsplit"));
        var treeLeft = Harness.Descendants(app.Root.RootElement).Single(e => e.HasClass("dt-left"));
        var sidePane = Harness.Descendants(app.Root.RootElement).Single(e => e.HasClass("dt-side"));
        Assert.True(treeLeft.BoundingRect.Bottom <= sidePane.BoundingRect.Top + 1f);

        // Switching to Bottom gives the panel full 900px width -> horizontal split returns
        dock.SetPosition(DockPosition.Bottom);
        for (int i = 0; i < 8; i++) platform.RunFrame();

        Assert.False(dock.Model.IsStackedLayout);
        splitter = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-elements-splitter");
        Assert.True(splitter.HasClass("dt-vsplit"));
        treeLeft = Harness.Descendants(app.Root.RootElement).Single(e => e.HasClass("dt-left"));
        sidePane = Harness.Descendants(app.Root.RootElement).Single(e => e.HasClass("dt-side"));
        Assert.True(treeLeft.BoundingRect.Right <= sidePane.BoundingRect.Left + 1f);
    }

    [Fact]
    public void DockHost_remembers_horizontal_and_vertical_sizes_and_clamps_to_viewport()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "SizeClamp", Size = new Size(900, 600) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        using var dock = DevToolsDockHost.Attach(app, new StatefulSample(), new DevToolsDockOptions
        {
            Position = DockPosition.Right,
            InitialSize = 420,
            InitialVerticalSize = 210,
            MinAppSize = 180,
            OpenInitially = true,
        });
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 6; i++) platform.RunFrame();

        Assert.Equal(420f, dock.DockSize, 0.5f);
        dock.SetPosition(DockPosition.Bottom);
        Assert.Equal(210f, dock.DockSize, 0.5f);
        dock.SetDockSize(240f);
        dock.SetPosition(DockPosition.Right);
        Assert.Equal(420f, dock.DockSize, 0.5f);
        dock.SetPosition(DockPosition.Bottom);
        Assert.Equal(240f, dock.DockSize, 0.5f);

        // Grow right panel to 700, then shrink window to 500 -> app area retains >= 180px
        dock.SetPosition(DockPosition.Right);
        dock.SetDockSize(700f);
        window.Resize(new Size(500, 600), 1.0);
        for (int i = 0; i < 6; i++) platform.RunFrame();

        Assert.True(dock.EffectiveDockSize <= 316f + 0.5f);
        var appEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-app");
        Assert.True(appEl.BoundingRect.Width >= 179f);
    }

    [Fact]
    public void DockHost_toggles_via_shortcut_preserves_preferences_and_focuses_search_with_ctrl_f()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "PrefsAndKeys", Size = new Size(900, 600) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        using var dock = DevToolsDockHost.Attach(app, new StatefulSample(), new DevToolsDockOptions
        {
            Position = DockPosition.Right,
            InitialSize = 360,
            OpenInitially = true,
        });
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 8; i++) platform.RunFrame();

        dock.Model!.ToggleTheme();
        dock.Model.SetTab(SideTab.Computed);
        Assert.True(dock.Model.DarkTheme);

        // Ctrl+F focuses #dt-search inside the panel
        var panelRoot = Harness.Descendants(app.Root.RootElement).Single(e => e.HasClass("dt"));
        panelRoot.Focus();
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyF, primary, false, 0, TimeSpan.Zero));
        for (int i = 0; i < 4; i++) platform.RunFrame();
        Assert.Equal("dt-search", app.Root.FocusManager.FocusedElement?.Id);

        // Ctrl+Shift+I closes docked panel
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyI, KeyModifiers.Control | KeyModifiers.Shift, false, 0, TimeSpan.Zero));
        for (int i = 0; i < 4; i++) platform.RunFrame();
        Assert.False(dock.IsOpen);

        // Ctrl+Shift+I reopens docked panel with preserved preferences
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyI, KeyModifiers.Control | KeyModifiers.Shift, false, 0, TimeSpan.Zero));
        for (int i = 0; i < 8; i++) platform.RunFrame();
        Assert.True(dock.IsOpen);
        Assert.True(dock.Model!.DarkTheme);
        Assert.Equal(SideTab.Computed, dock.Model.Tab);
    }

    [Fact]
    public void Breadcrumbs_quick_hide_selector_and_css_numeric_nudge_work()
    {
        // Pure unit checks for selector building and CSS numeric nudging
        Assert.True(InspectorModel.TryNudgeCssNumber("12px", 1, false, false, out var n1));
        Assert.Equal("13px", n1);
        Assert.True(InspectorModel.TryNudgeCssNumber("12px", 1, true, false, out var n2));
        Assert.Equal("22px", n2);
        Assert.True(InspectorModel.TryNudgeCssNumber("0.5", -1, false, false, out var n3));
        Assert.Equal("0.4", n3);
        Assert.True(InspectorModel.TryNudgeCssNumber("padding: 12px 8px", 1, false, true, out var n4));
        Assert.Equal("padding: 12.1px 8px", n4);
        Assert.False(InspectorModel.TryNudgeCssNumber("#2563eb", 1, false, false, out _));

        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "QuickActions", Size = new Size(960, 620) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        using var dock = DevToolsDockHost.Attach(app, new StatefulSample(), new DevToolsDockOptions
        {
            Position = DockPosition.Bottom,
            InitialSize = 260,
            OpenInitially = true,
        });
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 10; i++) platform.RunFrame();

        var btnEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "sample-btn");
        var cardEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "sample-card");
        var btnNode = dock.Model!.Tree.Get(btnEl.UniqueId)!;
        dock.Model.Select(btnNode);
        for (int i = 0; i < 6; i++) platform.RunFrame();

        Assert.Equal("#sample-btn", InspectorModel.BuildSelector(btnNode));

        // Toggle visibility via model (same action as H key and #dt-toggle-hide button)
        Assert.False(dock.Model.IsSelectedHidden);
        dock.Model.ToggleSelectedVisibility();
        for (int i = 0; i < 6; i++) platform.RunFrame();
        Assert.True(dock.Model.IsSelectedHidden);
        Assert.Contains(dock.Model.Computed!, c => c.Name == "visibility" && c.Value == "hidden");

        dock.Model.ToggleSelectedVisibility();
        for (int i = 0; i < 6; i++) platform.RunFrame();
        Assert.False(dock.Model.IsSelectedHidden);

        // Click ancestor breadcrumb for #sample-card -> selects card node
        var cardCrumb = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-crumb-" + cardEl.UniqueId);
        var hit = app.Pipeline.HitTest(cardCrumb.BoundingRect.Center);
        Assert.True(hit is not null && (hit == cardCrumb || hit.Parent == cardCrumb),
            $"Hit mismatch: crumb={cardCrumb.BoundingRect}, hit={hit?.Tag}#{hit?.Id} ({hit?.BoundingRect})");
        Click(window, cardCrumb.BoundingRect.Center);
        for (int i = 0; i < 6; i++) platform.RunFrame();
        Assert.Equal(cardEl.UniqueId, dock.Model.Selected?.Id);
    }

    [Fact]
    public void Components_domain_reports_source_generated_props_and_state()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "ComponentDiag", Size = new Size(900, 600) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        var sample = new StatefulSample { Title = "Widget", Step = 9 };
        app.Mount(sample);
        var dt = app.EnableDevTools();
        window.Show();
        for (int i = 0; i < 4; i++) platform.RunFrame();

        var compInspector = dt.Target.Components!;
        var tree = compInspector.GetTree();
        var sampleNode = tree.Single(c => c.Type == nameof(StatefulSample));

        var props = compInspector.GetProps(sampleNode.Id)!;
        Assert.Contains(props, p => p.Name == "Title" && p.Preview == "\"Widget\"");
        Assert.Contains(props, p => p.Name == "Step" && p.Preview == "9");

        var state = compInspector.GetState(sampleNode.Id)!;
        Assert.Contains(state, s => s.Name == "_count" && s.Preview == "42");
        Assert.Contains(state, s => s.Name == "_doubled" && s.Preview == "84");
    }

    [Fact]
    public void DockHost_undocks_to_standalone_window_and_redocks_preserving_theme()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "UndockTest", Size = new Size(960, 620) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        var opts = new DevToolsDockOptions { Position = DockPosition.Right, InitialSize = 340, OpenInitially = true }
            .WithUndock(platform, backend, textEngine);
        using var dock = DevToolsDockHost.Attach(app, new StatefulSample(), opts);
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 8; i++) platform.RunFrame();

        dock.Model!.ToggleTheme();
        Assert.True(dock.Model.DarkTheme);

        // Click Undock button -> docked closes, standalone opens with DarkTheme preserved
        var undockBtn = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-dock-undock");
        Click(window, undockBtn.BoundingRect.Center);
        for (int i = 0; i < 8; i++) platform.RunFrame();

        Assert.False(dock.IsOpen);
        Assert.True(dock.IsUndocked);
        Assert.True(dock.UndockedPanel!.Model!.DarkTheme);

        // Click Redock button in standalone window -> standalone closes, docked reopens with DarkTheme preserved
        var panelWindow = (HeadlessWindow)dock.UndockedPanel.Window!;
        var redockBtn = Harness.Descendants(dock.UndockedPanel.Host!.Root.RootElement).Single(e => e.Id == "dt-panel-redock");
        Click(panelWindow, redockBtn.BoundingRect.Center);
        for (int i = 0; i < 8; i++) platform.RunFrame();

        Assert.False(dock.IsUndocked);
        Assert.True(dock.IsOpen);
        Assert.True(dock.Model!.DarkTheme);
    }

    [Fact]
    public void MultiTarget_panel_switches_between_shared_agent_windows()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();

        var agent = new DevToolsAgent();
        var win1 = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "Window1", Size = new Size(600, 400) });
        using var host1 = new UIHost(win1, backend, textEngine, platform.Dispatcher);
        host1.Mount(new Div { Id = "win1-root", Children = [new Button { Id = "win1-btn", Children = ["One"] }] });
        host1.EnableDevTools(new UIDevToolsOptions { Agent = agent, TargetId = "w1" });

        var win2 = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "Window2", Size = new Size(600, 400) });
        using var host2 = new UIHost(win2, backend, textEngine, platform.Dispatcher);
        host2.Mount(new Div { Id = "win2-root", Children = [new Button { Id = "win2-btn", Children = ["Two"] }] });
        host2.EnableDevTools(new UIDevToolsOptions { Agent = agent, TargetId = "w2" });

        using var panel = DevToolsPanel.Attach(host1, platform, backend, textEngine);
        panel.Open();
        win1.Show();
        win2.Show();
        for (int i = 0; i < 10; i++) platform.RunFrame();

        Assert.Equal("w1", panel.Model!.TargetId);
        Assert.Equal(2, panel.Model.Targets.Count);

        var picker = Harness.Descendants(panel.Host!.Root.RootElement).Single(e => e.Id == "dt-target-picker");
        Click((HeadlessWindow)panel.Window!, picker.BoundingRect.Center);
        for (int i = 0; i < 10; i++) platform.RunFrame();

        Assert.Equal("w2", panel.Model.TargetId);
        Assert.True(panel.Model.Loaded);
        var win2Btn = Harness.Descendants(host2.Root.RootElement).Single(e => e.Id == "win2-btn");
        Assert.NotNull(panel.Model.Tree.Get(win2Btn.UniqueId));
    }

    [Fact]
    public void RemoteDevToolsSession_auto_reconnects_after_server_restart()
    {
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();

        var win1 = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "Remote1", Size = new Size(600, 400) });
        using var host1 = new UIHost(win1, backend, textEngine, platform.Dispatcher);
        host1.Mount(new Div { Id = "remote-v1", Children = [new UIText { Children = ["V1"] }] });
        var dt1 = host1.EnableDevTools(new UIDevToolsOptions
        {
            ListenWebSocket = true,
            Port = 0,
            AppName = "RemoteAppV1",
        });
        int port = dt1.WebSocketEndpoint!.Port;
        var endpoint = dt1.WebSocketEndpoint;

        using var session = ConnectRemote(endpoint, platform, backend, textEngine);
        session.AutoReconnect = true;
        session.InitialReconnectDelay = TimeSpan.FromMilliseconds(40);
        session.MaxReconnectDelay = TimeSpan.FromMilliseconds(120);
        bool reconnected = false;
        session.Reconnected += _ => reconnected = true;
        session.Open();

        WaitUntil(() => session.Panel.Model!.Loaded, platform);
        Assert.Equal("RemoteAppV1", session.Panel.Model!.AppName);

        // Simulate target app restart: dispose first server, wait for disconnect
        host1.Dispose();
        WaitUntil(() => !session.Panel.Model.Connected, platform);
        Assert.False(session.Client.IsConnected);

        // Bring up replacement server on the same port
        var win2 = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "Remote2", Size = new Size(600, 400) });
        using var host2 = new UIHost(win2, backend, textEngine, platform.Dispatcher);
        host2.Mount(new Div { Id = "remote-v2", Children = [new UIText { Children = ["V2"] }] });
        host2.EnableDevTools(new UIDevToolsOptions
        {
            ListenWebSocket = true,
            Port = port,
            AppName = "RemoteAppV2",
        });

        WaitUntil(() => reconnected && session.Panel.Model.Connected && session.Panel.Model.AppName == "RemoteAppV2" && session.Panel.Model.Loaded, platform);
        Assert.True(session.Client.IsConnected);
        Assert.Equal("RemoteAppV2", session.Panel.Model.AppName);
    }

    [Fact]
    public void Styles_property_autocomplete_and_computed_filter_work()
    {
        // Unit check for CSS property catalog suggestions
        var bgMatches = CssPropertySuggestions.Match("backg");
        Assert.NotEmpty(bgMatches);
        Assert.Contains("background-color", bgMatches);
        Assert.All(bgMatches, name => Assert.StartsWith("backg", name, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(CssPropertySuggestions.Match("background-color: red"));

        var subMatches = CssPropertySuggestions.Match("radius");
        Assert.Contains("border-radius", subMatches);

        // Headless panel check for Computed filter & Styles add-property autocomplete
        var platform = new HeadlessPlatform();
        using var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Title = "ComputedAndAutocomplete", Size = new Size(960, 620) });
        using var app = new UIHost(window, backend, textEngine, platform.Dispatcher);

        using var dock = DevToolsDockHost.Attach(app, new StatefulSample(), new DevToolsDockOptions
        {
            Position = DockPosition.Right,
            InitialSize = 380,
            OpenInitially = true,
        });
        app.Mount(dock);
        window.Show();
        for (int i = 0; i < 10; i++) platform.RunFrame();

        var model = dock.Model!;
        var btnEl = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "sample-btn");
        model.Select(model.Tree.Get(btnEl.UniqueId)!);
        for (int i = 0; i < 6; i++) platform.RunFrame();
        Assert.NotNull(model.Selected);

        // 1. Computed filter narrows displayed rows
        model.SetTab(SideTab.Computed);
        model.ToggleShowAllComputed();
        for (int i = 0; i < 6; i++) platform.RunFrame();

        int allCount = Harness.Descendants(app.Root.RootElement).Count(e => e.HasClass("dt-computed-row"));
        Assert.True(allCount > 10);

        model.SetComputedFilter("padding");
        for (int i = 0; i < 6; i++) platform.RunFrame();

        var filteredRows = Harness.Descendants(app.Root.RootElement).Where(e => e.HasClass("dt-computed-row")).ToList();
        Assert.NotEmpty(filteredRows);
        Assert.True(filteredRows.Count < allCount);
        Assert.All(filteredRows, row => Assert.Contains("padding", row.TextContent, StringComparison.OrdinalIgnoreCase));

        // 2. Styles add-property shows autocomplete dropdown
        model.SetTab(SideTab.Styles);
        for (int i = 0; i < 4; i++) platform.RunFrame();
        var editableBlock = model.Styles!.Sections.SelectMany(s => s.Blocks).First(b => b.Editable && !b.Inherited);
        model.BeginEdit(editableBlock, -1);
        for (int i = 0; i < 4; i++) platform.RunFrame();

        var editInput = Harness.Descendants(app.Root.RootElement).Single(e => e.Id == "dt-edit");
        Assert.IsType<InputElement>(editInput);
        editInput.Focus();
        window.SendText("backg");
        for (int i = 0; i < 4; i++) platform.RunFrame();

        var suggestList = Harness.Descendants(app.Root.RootElement).FirstOrDefault(e => e.Id == "dt-suggest-list");
        Assert.NotNull(suggestList);
        Assert.Contains(Harness.Descendants(suggestList), e => e.GetAttribute("data-suggest") == "background-color");
    }

    static RemoteDevToolsSession ConnectRemote(Uri endpoint, PlatformBackend platform, RenderBackend backend, AwAUI.Text.TextEngine textEngine) =>
        RemoteDevToolsSession.ConnectAsync(endpoint, platform, backend, textEngine, openPanel: false).GetAwaiter().GetResult();

    static void WaitUntil(Func<bool> predicate, HeadlessPlatform platform)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(15))
                throw new TimeoutException("Condition was not met within timeout.");
            platform.RunFrame();
            Thread.Sleep(5);
        }
    }

    static void Click(HeadlessWindow w, Point p)
    {
        w.SendPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, p, PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero, 0.5f, 0, 0));
        w.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, p, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero, 0.5f, 0, 0));
        w.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, p, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero, 0.5f, 0, 0));
    }
}
