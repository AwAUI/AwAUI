using System;
using System.Globalization;
using AwAUI.Css;
using AwAUI.Diagnostics.Client;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.Threading;
using AwAUI.UI;

namespace AwAUI.DevTools;

/// <summary>应用内停靠 DevTools 的停靠位置。</summary>
public enum DockPosition : byte
{
    Left,
    Right,
    Bottom,
}

/// <summary><see cref="DevToolsDockHost"/> 的选项。</summary>
public sealed class DevToolsDockOptions
{
    /// <summary>停靠位置，默认右侧。</summary>
    public DockPosition Position { get; set; } = DockPosition.Right;

    /// <summary>初始停靠尺寸（左右停靠时的宽度；若未指定 <see cref="InitialVerticalSize"/>，也用于底部停靠初始高度）。</summary>
    public float InitialSize { get; set; } = 320f;

    /// <summary>底部停靠时的初始高度（逻辑像素）；为 null 时取 <c>Math.Min(InitialSize, 280)</c>（若初始位置就是 Bottom 则取 <see cref="InitialSize"/>）。</summary>
    public float? InitialVerticalSize { get; set; }

    /// <summary>拖动分隔条时的最小尺寸（逻辑像素）。</summary>
    public float MinSize { get; set; } = 160f;

    /// <summary>拖动分隔条时的最大尺寸（逻辑像素）。</summary>
    public float MaxSize { get; set; } = 900f;

    /// <summary>为宿主应用区域保留的最小尺寸（逻辑像素），防止窗口缩小时停靠面板把应用区压扁。</summary>
    public float MinAppSize { get; set; } = 180f;

    /// <summary>启动时是否默认展开 DevTools 面板。</summary>
    public bool OpenInitially { get; set; }

    /// <summary>应用进入 F12 拾取模式时自动展开停靠面板（默认开启）。</summary>
    public bool OpenOnInspect { get; set; } = true;

    /// <summary>是否响应 <c>Ctrl+Shift+I</c> / <c>Cmd+Option+I</c> 快捷键开关停靠面板（默认开启）。</summary>
    public bool ToggleOnShortcut { get; set; } = true;

    /// <summary>仅附加到主窗口（供 <see cref="DevToolsDockHost.TryAttach"/> / <see cref="DevToolsDockHost.AttachMainWindow"/> 使用）。</summary>
    public bool MainWindowOnly { get; set; }

    /// <summary>要检查的目标 id；为 null 时使用默认目标。</summary>
    public string? TargetId { get; set; }

    /// <summary>远程配对令牌（进程内不需要）。</summary>
    public string? PairingToken { get; set; }

    /// <summary>
    /// 面板关闭时在应用区域右下角显示一个浮动按钮，点按打开面板（默认关闭）。触屏设备与浏览器页面没有可靠的
    /// 开关快捷键时使用；<see cref="DevToolsAppBuilderExtensions"/> 在单视图平台（浏览器、移动端）上默认打开它。
    /// </summary>
    public bool ShowLauncher { get; set; }

    /// <summary>
    /// 停靠位置与尺寸跟随视口（默认关闭）：宽屏横向（宽度至少 720 且宽大于高）停靠右侧、约 45% 宽（最多 480），
    /// 否则停靠底部、约一半高度；旋转屏幕或改变窗口大小时重新计算。用户用面板上的按钮换位置或拖动分隔条之后不再自动调整。
    /// 单视图平台（浏览器、移动端）的 <c>UseDevToolsPanel()</c> 默认打开它。
    /// </summary>
    public bool AdaptiveLayout { get; set; }

    /// <summary>
    /// 触屏友好的尺寸（默认关闭）：加大工具栏按钮、页签与分隔条的点按区域，底部停靠时避开系统手势区（安全区）。
    /// </summary>
    public bool TouchFriendly { get; set; }

    /// <summary>可选：提供弹出独立窗口（Undock）所需的宿主依赖。</summary>
    internal (PlatformBackend Platform, RenderBackend Backend, TextEngine TextEngine, DevToolsPanelOptions? PanelOptions)? UndockTarget { get; set; }

    /// <summary>启用「弹出独立窗口（Undock）↔ 停靠回窗口」一键互转。</summary>
    public DevToolsDockOptions WithUndock(PlatformBackend platform, RenderBackend backend, TextEngine textEngine, DevToolsPanelOptions? panelOptions = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        if (backend is null) throw new ArgumentNullException(nameof(backend));
        if (textEngine is null) throw new ArgumentNullException(nameof(textEngine));
        UndockTarget = (platform, backend, textEngine, panelOptions);
        return this;
    }
}

/// <summary>
/// 应用内可停靠 DevTools 宿主（design/06 ④「内嵌停靠」）：把被检查的应用根节点与 <see cref="PanelView"/>
/// 放在同一个窗口内（支持 Left / Right / Bottom 停靠与可拖动分隔条），在窗口内缩小应用区域而不是打开第二个窗口。
/// </summary>
public sealed class DevToolsDockHost : Component, IDisposable
{
    static StyleSheet? s_dockedSheet;

    readonly Node _content;
    readonly UIHost? _app;
    readonly IDispatcher _dispatcher;
    readonly DevToolsDockOptions _options;
    readonly string? _targetId;
    readonly bool _ownsTransport;
    readonly InProcTransport? _agentSide;
    readonly DevToolsSession? _agentSession;
    readonly DevToolsAgent? _agent;
    readonly State<int> _revision = new(0);
    readonly PanelRefs _refs = new();

    InspectorModel? _model;
    InspectorPreferences? _preferences;
    DevToolsPanel? _undockedPanel;
    InspectMode _lastAppMode;
    float _horizontalSize;
    float _verticalSize;
    float _lastEffectiveSize;
    Size _lastViewport;
    bool _dragging;
    long _dragPointerId;
    float _dragStartPos;
    float _dragStartSize;
    bool _adaptive;
    Size _adaptedViewport;
    bool _disposed;

    /// <summary><see cref="DevToolsDockOptions.AdaptiveLayout"/> 横向停靠需要的最小视口宽度；更窄或竖屏时停靠在底部。</summary>
    internal const float SideDockMinViewportWidth = 720f;

    public DevToolsDockHost(Node content, UIHost app, DevToolsDockOptions? options = null)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _options = options ?? new DevToolsDockOptions();
        Position = _options.Position;
        _horizontalSize = ClampSize(_options.InitialSize);
        _verticalSize = ClampSize(_options.InitialVerticalSize ?? (_options.Position == DockPosition.Bottom ? _options.InitialSize : Math.Min(_options.InitialSize, 280f)));

        var devTools = app.DevTools ?? app.EnableDevTools();
        _dispatcher = devTools.Target.Dispatcher ?? throw new InvalidOperationException("UIHost must have a UI-thread dispatcher.");
        var (agentSide, clientSide) = InProcTransport.CreatePair();
        _agentSide = agentSide;
        _agentSession = devTools.Connect(agentSide);
        _agent = devTools.Agent;
        _targetId = _options.TargetId ?? devTools.Target.Id;
        Client = new DevToolsClient(clientSide, new DevToolsClientOptions { Dispatcher = _dispatcher });
        _ownsTransport = true;

        app.AddStyleSheet(s_dockedSheet ??= StyleSheet.Parse(PanelStyles.DockedCss, "AwAUI.DevTools docked"));
        app.FrameCompleted += OnAppFrame;
        app.Closed += OnAppClosed;
        devTools.InspectModeChanged += OnInspectModeChanged;
        if (_options.ToggleOnShortcut) devTools.TogglePanelRequested += OnTogglePanelRequested;

        _adaptive = _options.AdaptiveLayout;
        if (_adaptive) Adapt(app.Pipeline.Viewport);
        if (_options.OpenInitially) Open();
    }

    public DevToolsDockHost(Node content, DevToolsClient client, IDispatcher dispatcher, DevToolsDockOptions? options = null)
        : this(content, client, dispatcher, options, ownsTransport: false)
    {
    }

    DevToolsDockHost(Node content, DevToolsClient client, IDispatcher dispatcher, DevToolsDockOptions? options, bool ownsTransport)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        Client = client ?? throw new ArgumentNullException(nameof(client));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _options = options ?? new DevToolsDockOptions();
        _ownsTransport = ownsTransport;
        _targetId = _options.TargetId;
        Position = _options.Position;
        _horizontalSize = ClampSize(_options.InitialSize);
        _verticalSize = ClampSize(_options.InitialVerticalSize ?? (_options.Position == DockPosition.Bottom ? _options.InitialSize : Math.Min(_options.InitialSize, 280f)));

        if (_options.OpenInitially) Open();
    }

    /// <summary>
    /// 仅在主窗口上附加停靠宿主（非主窗口直接返回 null）；适用于多窗口应用的 <c>AwAppBuilder.ConfigureHost</c>。
    /// </summary>
    public static DevToolsDockHost? AttachMainWindow(UIHost app, DevToolsDockOptions? options = null)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));
        if (!IsMainWindowHost(app)) return null;
        return TryAttach(app, options);
    }

    /// <summary>
    /// 尝试把停靠宿主附加到 <see cref="UIHost"/>：若启用了 <see cref="DevToolsDockOptions.MainWindowOnly"/> 且当前不是主窗口，
    /// 或宿主尚无内容可包装，则返回 null 而不抛异常。
    /// </summary>
    public static DevToolsDockHost? TryAttach(UIHost app, DevToolsDockOptions? options = null)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));
        if (options?.MainWindowOnly == true && !IsMainWindowHost(app)) return null;
        if ((app.TopLevel is not { IsShown: false, Content: not null })
            && (app.Root.RootNode ?? app.Root.PendingRoot) is null)
            return null;
        return Attach(app, options);
    }

    static bool IsMainWindowHost(UIHost app)
    {
        if (app.TopLevel is not { } window) return true;
        if (Application.Current?.Lifetime is DesktopApplicationLifetime desktop && desktop.MainWindow is { } main)
            return ReferenceEquals(window, main);
        return true;
    }

    /// <summary>
    /// 把停靠宿主附加到同进程 <see cref="UIHost"/>，并启用「弹出独立窗口（Undock）↔ 停靠回窗口」互转能力。
    /// </summary>
    public static DevToolsDockHost Attach(
        UIHost app,
        PlatformBackend platform,
        RenderBackend backend,
        TextEngine textEngine,
        DevToolsDockOptions? options = null)
    {
        var opts = options ?? new DevToolsDockOptions();
        opts.WithUndock(platform, backend, textEngine);
        return Attach(app, opts);
    }

    /// <summary>
    /// 把停靠宿主附加到同进程 <see cref="UIHost"/>，自动包装其当前的 <see cref="Window.Content"/>（窗口尚未显示时）
    /// 或已挂载的 <see cref="UIRoot.RootNode"/> 并设为挂载根。
    /// 推荐在 <c>AwAppBuilder.ConfigureHost</c> 中直接调用，无需手动留空 <see cref="Window.Content"/>。
    /// </summary>
    public static DevToolsDockHost Attach(UIHost app, DevToolsDockOptions? options = null)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));

        if (app.TopLevel is { IsShown: false } window && window.Content is { } windowContent)
        {
            if (windowContent is DevToolsDockHost existingWindowDock) return existingWindowDock;
            var dock = new DevToolsDockHost(windowContent, app, options);
            window.Content = dock;
            return dock;
        }

        if ((app.Root.RootNode ?? app.Root.PendingRoot) is { } mountedRoot)
        {
            if (mountedRoot is DevToolsDockHost existingMountedDock) return existingMountedDock;
            var dock = new DevToolsDockHost(mountedRoot, app, options);
            app.Mount(dock);
            return dock;
        }

        throw new InvalidOperationException(
            "UIHost has no Window.Content or mounted root to wrap. Set Window.Content before showing the window, " +
            "call UIHost.Mount first, or call DevToolsDockHost.Attach(UIHost, Node, DevToolsDockOptions?) with explicit content.");
    }

    /// <summary>把停靠宿主附加到同进程 <see cref="UIHost"/> 上（显式传入应用根内容；调用方需将该返回值挂载到宿主上）。</summary>
    public static DevToolsDockHost Attach(UIHost app, Node content, DevToolsDockOptions? options = null) =>
        new(content, app, options);

    /// <summary>在任意 <see cref="DevToolsTransport"/> 上创建停靠宿主。</summary>
    public static DevToolsDockHost Connect(DevToolsTransport transport, Node content, IDispatcher dispatcher, DevToolsDockOptions? options = null)
    {
        if (transport is null) throw new ArgumentNullException(nameof(transport));
        if (dispatcher is null) throw new ArgumentNullException(nameof(dispatcher));
        var client = new DevToolsClient(transport, new DevToolsClientOptions { Dispatcher = dispatcher });
        return new DevToolsDockHost(content, client, dispatcher, options, ownsTransport: true);
    }

    /// <summary>停靠面板的样式表（若未使用接受 <see cref="UIHost"/> 的构造函数，需将该样式表加到宿主上）。</summary>
    public static StyleSheet DockedStyleSheet =>
        s_dockedSheet ??= StyleSheet.Parse(PanelStyles.DockedCss, "AwAUI.DevTools docked");

    public DevToolsClient Client { get; }
    public Node Content => _content;
    public DockPosition Position { get; private set; }
    public float DockSize => Position == DockPosition.Bottom ? _verticalSize : _horizontalSize;
    public float EffectiveDockSize => ComputeEffectiveSize(Position, DockSize);
    public bool IsOpen => _model is not null;
    public bool IsUndocked => _undockedPanel is { IsOpen: true };
    public DevToolsPanel? UndockedPanel => _undockedPanel;
    public long SelectedNodeId => _model?.Selected?.Id ?? _undockedPanel?.SelectedNodeId ?? 0;

    internal InspectorModel? Model => _model;

    public event Action<DevToolsDockHost>? Opened;
    public event Action<DevToolsDockHost>? Closed;

    /// <summary>打开停靠面板。</summary>
    public void Open()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DevToolsDockHost));
        if (_undockedPanel is { IsOpen: true } undocked)
        {
            if (undocked.Model is { } um) _preferences = um.CapturePreferences();
            undocked.Close();
        }
        if (_model is not null) return;
        var model = new InspectorModel(Client, _dispatcher, _targetId, _options.PairingToken)
        {
            AgentClipboard = _app?.Window.Clipboard,
            DockHost = _app,
        };
        if (_preferences is { } prefs)
            model.ApplyPreferences(prefs);
        else if (_app?.Window.GetFeature<IAppearancePreference>() is { PrefersDark: true })
            model.SetDarkTheme(true);
        if (Position is DockPosition.Left or DockPosition.Right)
            model.SetPanelWidth(EffectiveDockSize);
        _model = model;
        _model.Start();
        _revision.Value++;
        Opened?.Invoke(this);
    }

    /// <summary>关闭停靠面板（保留连接与用户偏好，可再次 <see cref="Open"/>）。</summary>
    public void Close()
    {
        if (_model is not { } m) return;
        _preferences = m.CapturePreferences();
        _model = null;
        _dragging = false;
        if (_app?.DevTools is { } devTools)
        {
            devTools.StopInspecting();
            devTools.Highlight(null);
        }
        m.Dispose();
        _revision.Value++;
        Closed?.Invoke(this);
    }

    /// <summary>将停靠面板弹出为独立原生窗口（需先通过 <see cref="DevToolsDockOptions.WithUndock"/> 配置平台依赖）。</summary>
    public DevToolsPanel? Undock()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DevToolsDockHost));
        if (_options.UndockTarget is not { } target || _app is null) return null;
        if (_model is { } m)
        {
            _preferences = m.CapturePreferences();
            _model = null;
            _dragging = false;
            m.Dispose();
            _revision.Value++;
            Closed?.Invoke(this);
        }
        if (_undockedPanel is null)
        {
            var src = target.PanelOptions;
            var panelOpts = new DevToolsPanelOptions
            {
                Mode = DevToolsPanelMode.Window,
                Title = src?.Title ?? "AwAUI DevTools",
                Size = src?.Size ?? new Size(980, 640),
                OpenOnInspect = false,
                ToggleOnShortcut = false, // 由停靠宿主统一响应快捷键，避免弹出后双触发
                OpenOnAttach = false,
                TargetId = src?.TargetId ?? _targetId,
                PairingToken = src?.PairingToken ?? _options.PairingToken,
            };
            _undockedPanel = DevToolsPanel.Attach(_app, target.Platform, target.Backend, target.TextEngine, panelOpts);
            _undockedPanel.RedockRequested = Redock;
        }
        if (_preferences is { } prefs) _undockedPanel.SetPreferences(prefs);
        _undockedPanel.Open();
        return _undockedPanel;
    }

    /// <summary>从独立窗口停靠回当前应用窗口。</summary>
    public void Redock()
    {
        if (_disposed) return;
        if (_undockedPanel is { IsOpen: true } undocked)
        {
            if (undocked.Model is { } um) _preferences = um.CapturePreferences();
            undocked.Close();
        }
        Open();
    }

    /// <summary>切换停靠面板的打开/关闭状态。</summary>
    public void Toggle()
    {
        if (IsUndocked)
        {
            _undockedPanel!.Close();
            return;
        }
        if (IsOpen) Close();
        else Open();
    }

    /// <summary>切换停靠方向（Left / Right / Bottom）。之后不再按 <see cref="DevToolsDockOptions.AdaptiveLayout"/> 自动调整。</summary>
    public void SetPosition(DockPosition position)
    {
        _adaptive = false;
        ApplyPosition(position);
    }

    void ApplyPosition(DockPosition position)
    {
        if (Position == position) return;
        Position = position;
        if (_model is not null)
        {
            float nextWidth = position == DockPosition.Bottom
                ? (_app?.Pipeline.Viewport.Width is > 1f and float vw ? vw : 980f)
                : EffectiveDockSize;
            _model.SetPanelWidth(nextWidth);
        }
        _revision.Value++;
    }

    /// <summary>设置当前停靠方向的面板尺寸（自动夹紧到 [MinSize, MaxSize]）。</summary>
    public void SetDockSize(float size)
    {
        float clamped = ClampSize(size);
        float current = DockSize;
        if (Math.Abs(clamped - current) < 0.1f) return;
        if (Position == DockPosition.Bottom) _verticalSize = clamped;
        else _horizontalSize = clamped;
        _revision.Value++;
    }

    /// <summary>自适应停靠在 <paramref name="viewport"/> 下的位置与尺寸（见 <see cref="DevToolsDockOptions.AdaptiveLayout"/>）。</summary>
    internal static (DockPosition Position, float Size) AdaptiveLayoutFor(Size viewport)
    {
        if (viewport.Width >= SideDockMinViewportWidth && viewport.Width > viewport.Height)
            return (DockPosition.Right, MathF.Min(480f, MathF.Round(viewport.Width * 0.45f)));
        return (DockPosition.Bottom, MathF.Round(viewport.Height * 0.5f));
    }

    /// <summary>视口变化时（单视图平台首次报告真实尺寸、旋转屏幕）重新选择停靠位置与尺寸。</summary>
    void Adapt(Size viewport)
    {
        if (viewport.Width <= 1f || viewport.Height <= 1f) return;
        if (Math.Abs(viewport.Width - _adaptedViewport.Width) < 0.5f && Math.Abs(viewport.Height - _adaptedViewport.Height) < 0.5f) return;
        _adaptedViewport = viewport;
        var (position, size) = AdaptiveLayoutFor(viewport);
        if (position == DockPosition.Bottom) _verticalSize = ClampSize(size);
        else _horizontalSize = ClampSize(size);
        if (Position != position) ApplyPosition(position);
        else _revision.Value++;
    }

    float ClampSize(float size)
    {
        float min = Math.Max(40f, _options.MinSize);
        float max = Math.Max(min, _options.MaxSize);
        if (float.IsNaN(size) || float.IsInfinity(size)) return min;
        return Math.Max(min, Math.Min(max, size));
    }

    float ComputeEffectiveSize(DockPosition position, float requested)
    {
        float clamped = ClampSize(requested);
        if (_app is null) return clamped;
        var vp = _app.Pipeline.Viewport;
        float total = position == DockPosition.Bottom ? vp.Height : vp.Width;
        if (total <= 1f) return clamped;
        float minApp = Math.Min(Math.Max(0f, _options.MinAppSize), total * 0.5f);
        float viewportMax = Math.Max(40f, total - minApp - 4f);
        return Math.Min(clamped, viewportMax);
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var appNode = new Div
        {
            Key = "app",
            Id = "dt-dock-app",
            Class = "dt-dock-app",
            Children = [_content],
        };

        if (_model is null)
        {
            NodeList closedChildren = [appNode];
            if (_options.ShowLauncher && !IsUndocked) closedChildren.Add(BuildLauncher());
            return new Div
            {
                Id = "dt-dock-host",
                Class = "dt-dock-host row",
                Children = closedChildren,
            };
        }

        _ = _model.ThemeRevision.Value;
        bool horizontal = Position is DockPosition.Left or DockPosition.Right;
        string hostClass = (horizontal ? "dt-dock-host row" : "dt-dock-host column") + (_model.DarkTheme ? " dt-dark" : "")
            + (_options.TouchFriendly ? " dt-touch" : "");
        string splitterClass = horizontal ? "dt-dock-splitter vertical" : "dt-dock-splitter horizontal";
        float effectiveSize = EffectiveDockSize;
        _lastEffectiveSize = effectiveSize;
        string sizeStyle = (horizontal ? "width:" : "height:") + effectiveSize.ToString("0.##", CultureInfo.InvariantCulture) + "px";

        var splitterNode = new Div
        {
            Key = "splitter",
            Id = "dt-dock-splitter",
            Class = splitterClass,
            OnPointerDown = OnSplitterDown,
            OnPointerMove = OnSplitterMove,
            OnPointerUp = OnSplitterUp,
            OnPointerCancel = OnSplitterCancel,
        };
        splitterNode.Attributes[UIDevTools.InternalAttributeName] = "true";

        Action? undockAction = _options.UndockTarget is not null && _app is not null ? () => Undock() : null;
        var dockActions = new DockChromeActions(() => Position, SetPosition, Close, undockAction);
        var panelNode = new Div
        {
            Key = "panel",
            Id = "dt-dock-panel",
            Class = "dt-dock-panel",
            Style = sizeStyle,
            Children = [new PanelView(_model, _refs, HandleKey, dockActions)],
        };
        panelNode.Attributes[UIDevTools.InternalAttributeName] = "true";

        NodeList children = Position switch
        {
            DockPosition.Left => [panelNode, splitterNode, appNode],
            DockPosition.Bottom => [appNode, splitterNode, panelNode],
            _ => [appNode, splitterNode, panelNode],
        };

        return new Div
        {
            Id = "dt-dock-host",
            Class = hostClass,
            Children = children,
        };
    }

    /// <summary>面板关闭时的浮动开关按钮（DevTools 自身的界面：不出现在元素树里，拾取时跳过）。</summary>
    Node BuildLauncher()
    {
        var launcher = new Button
        {
            Key = "launcher",
            Id = "dt-launcher",
            Class = _options.TouchFriendly ? "dt-launcher dt-launcher-touch" : "dt-launcher",
            AriaLabel = "Open DevTools",
            OnClick = _ => Open(),
            Children = [new AwAUI.UI.Svg(DevToolsIcons.PickDark) { Width = 18, Height = 18 }],
        };
        launcher.Attributes[UIDevTools.InternalAttributeName] = "true";
        return launcher;
    }

    void OnSplitterDown(PointerEvent e)
    {
        if (e.PointerType == PointerType.Mouse && (e.Buttons & PointerButtons.Left) == 0) return;
        _dragging = true;
        _dragPointerId = e.PointerId;
        _dragStartPos = Position == DockPosition.Bottom ? e.Position.Y : e.Position.X;
        _dragStartSize = EffectiveDockSize;
        _adaptive = false;
        e.CurrentTarget?.SetPointerCapture(e.PointerId);
        e.PreventDefault();
    }

    void OnSplitterMove(PointerEvent e)
    {
        if (!_dragging || e.PointerId != _dragPointerId) return;
        float pos = Position == DockPosition.Bottom ? e.Position.Y : e.Position.X;
        float delta = pos - _dragStartPos;
        float next = Position == DockPosition.Left ? _dragStartSize + delta : _dragStartSize - delta;
        SetDockSize(next);
    }

    void OnSplitterUp(PointerEvent e) => EndDrag(e);
    void OnSplitterCancel(PointerEvent e) => EndDrag(e);

    void EndDrag(PointerEvent e)
    {
        if (!_dragging || e.PointerId != _dragPointerId) return;
        _dragging = false;
        e.CurrentTarget?.ReleasePointerCapture(e.PointerId);
    }

    void OnAppFrame(UIHost host)
    {
        if (_adaptive) Adapt(host.Pipeline.Viewport);
        if (_model is not null)
        {
            if (_refs.Root.Current is { } panelRoot)
                _model.SetPanelWidth(panelRoot.BoundingRect.Width);
            if (_refs.TreeViewport.Current is { } tree) _model.SetTreeViewport(tree.BoundingRect.Height);
            if (_refs.SideViewport.Current is { } side)
            {
                float content = side.FirstChild?.BoundingRect.Height ?? 0;
                _model.SetSideMetrics(side.BoundingRect.Height, content);
            }
            var vp = host.Pipeline.Viewport;
            if (Math.Abs(vp.Width - _lastViewport.Width) > 0.5f || Math.Abs(vp.Height - _lastViewport.Height) > 0.5f)
            {
                _lastViewport = vp;
                float effective = EffectiveDockSize;
                if (Math.Abs(effective - _lastEffectiveSize) > 0.5f)
                    _revision.Value++;
            }
        }
    }

    void OnInspectModeChanged(InspectMode mode)
    {
        bool entered = mode == InspectMode.Pick && _lastAppMode != InspectMode.Pick;
        _lastAppMode = mode;
        if (entered && !_disposed && _model is null && !IsUndocked && _options.OpenOnInspect)
        {
            _dispatcher.Post(() =>
            {
                if (!_disposed && _model is null && !IsUndocked) Open();
            });
        }
    }

    void OnTogglePanelRequested()
    {
        if (_disposed) return;
        _dispatcher.Post(() =>
        {
            if (!_disposed) Toggle();
        });
    }

    void OnAppClosed(UIHost host) => Dispose();

    void HandleKey(KeyEvent ke)
    {
        if (_model is null) return;
        if (ke.PhysicalKey == PhysicalKey.KeyF && Shortcuts.HasPrimaryModifier(ke.Modifiers) && (ke.Modifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) == 0)
        {
            FocusSearch();
            ke.PreventDefault();
            return;
        }
        if (ke.Target is InputElement || _app?.Root.FocusManager.FocusedElement is { Tag: "input" }) return;
        if (HandleKeyCore(ke)) ke.PreventDefault();
    }

    void FocusSearch()
    {
        var model = _model;
        if (model is null) return;
        if (model.ActivePanel != PanelTab.Elements) model.SetPanelTab(PanelTab.Elements);
        if (_refs.SearchInput.Current is { } input)
            input.Focus();
        else
            _dispatcher.Post(() => _refs.SearchInput.Current?.Focus());
    }

    bool HandleKeyCore(KeyEvent e)
    {
        var model = _model;
        if (model is null) return false;
        switch (e.PhysicalKey)
        {
            case PhysicalKey.F12:
                if (!e.IsRepeat) model.TogglePick();
                return true;
            case PhysicalKey.KeyC when (e.Modifiers & KeyModifiers.Shift) != 0 && Shortcuts.HasPrimaryModifier(e.Modifiers):
                if (!e.IsRepeat) model.TogglePick();
                return true;
            case PhysicalKey.KeyH when e.Modifiers == KeyModifiers.None && model.ActivePanel == PanelTab.Elements:
                if (!e.IsRepeat) model.ToggleSelectedVisibility();
                return true;
            case PhysicalKey.Escape when model.FilmstripLightboxOpen:
                model.CloseFilmstripLightbox();
                return true;
            case PhysicalKey.Escape when model.Picking:
                model.TogglePick();
                return true;
            case PhysicalKey.ArrowLeft when model.ActivePanel == PanelTab.Performance && model.RecordedScreenshots.Count > 0:
                model.StepScreenshot(-1);
                return true;
            case PhysicalKey.ArrowRight when model.ActivePanel == PanelTab.Performance && model.RecordedScreenshots.Count > 0:
                model.StepScreenshot(1);
                return true;
            case PhysicalKey.ArrowUp when model.ActivePanel == PanelTab.Elements:
                model.MoveSelection(-1);
                return true;
            case PhysicalKey.ArrowDown when model.ActivePanel == PanelTab.Elements:
                model.MoveSelection(1);
                return true;
            case PhysicalKey.ArrowLeft when model.ActivePanel == PanelTab.Elements:
                model.CollapseOrAscend();
                return true;
            case PhysicalKey.ArrowRight when model.ActivePanel == PanelTab.Elements:
                model.ExpandOrDescend();
                return true;
            case PhysicalKey.PageUp when model.ActivePanel == PanelTab.Elements:
                model.ScrollTreeBy(-model.TreeViewportHeight);
                return true;
            case PhysicalKey.PageDown when model.ActivePanel == PanelTab.Elements:
                model.ScrollTreeBy(model.TreeViewportHeight);
                return true;
            default:
                return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
        _undockedPanel?.Dispose();
        _undockedPanel = null;
        if (_app is not null)
        {
            _app.FrameCompleted -= OnAppFrame;
            _app.Closed -= OnAppClosed;
            if (_app.DevTools is { } devTools)
            {
                devTools.InspectModeChanged -= OnInspectModeChanged;
                if (_options.ToggleOnShortcut)
                    devTools.TogglePanelRequested -= OnTogglePanelRequested;
            }
        }
        Client.Dispose();
        if (_ownsTransport)
        {
            Client.Transport.Dispose();
            _agentSide?.Dispose();
        }
        if (_agent is not null && _agentSession is not null) _agent.Detach(_agentSession);
    }
}
