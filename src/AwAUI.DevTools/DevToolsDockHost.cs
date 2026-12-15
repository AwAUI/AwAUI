using System;
using System.Globalization;
using AwAUI.Css;
using AwAUI.Diagnostics.Client;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;
using AwAUI.Platform;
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

    /// <summary>初始停靠尺寸（宽度或高度，逻辑像素）。</summary>
    public float InitialSize { get; set; } = 320f;

    /// <summary>拖动分隔条时的最小尺寸（逻辑像素）。</summary>
    public float MinSize { get; set; } = 160f;

    /// <summary>拖动分隔条时的最大尺寸（逻辑像素）。</summary>
    public float MaxSize { get; set; } = 900f;

    /// <summary>启动时是否默认展开 DevTools 面板。</summary>
    public bool OpenInitially { get; set; }

    /// <summary>应用进入 F12 拾取模式时自动展开停靠面板（默认开启）。</summary>
    public bool OpenOnInspect { get; set; } = true;

    /// <summary>要检查的目标 id；为 null 时使用默认目标。</summary>
    public string? TargetId { get; set; }

    /// <summary>远程配对令牌（进程内不需要）。</summary>
    public string? PairingToken { get; set; }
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
    InspectMode _lastAppMode;
    bool _dragging;
    long _dragPointerId;
    float _dragStartPos;
    float _dragStartSize;
    bool _disposed;

    public DevToolsDockHost(Node content, UIHost app, DevToolsDockOptions? options = null)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _options = options ?? new DevToolsDockOptions();
        Position = _options.Position;
        DockSize = ClampSize(_options.InitialSize);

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

        if (_options.OpenInitially) Open();
    }

    public DevToolsDockHost(Node content, DevToolsClient client, IDispatcher dispatcher, DevToolsDockOptions? options = null)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        Client = client ?? throw new ArgumentNullException(nameof(client));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _options = options ?? new DevToolsDockOptions();
        _targetId = _options.TargetId;
        Position = _options.Position;
        DockSize = ClampSize(_options.InitialSize);

        if (_options.OpenInitially) Open();
    }

    /// <summary>把停靠宿主附加到同进程 <see cref="UIHost"/> 上。</summary>
    public static DevToolsDockHost Attach(UIHost app, Node content, DevToolsDockOptions? options = null) =>
        new(content, app, options);

    /// <summary>在任意 <see cref="DevToolsTransport"/> 上创建停靠宿主。</summary>
    public static DevToolsDockHost Connect(DevToolsTransport transport, Node content, IDispatcher dispatcher, DevToolsDockOptions? options = null)
    {
        if (transport is null) throw new ArgumentNullException(nameof(transport));
        if (dispatcher is null) throw new ArgumentNullException(nameof(dispatcher));
        var client = new DevToolsClient(transport, new DevToolsClientOptions { Dispatcher = dispatcher });
        return new DevToolsDockHost(content, client, dispatcher, options);
    }

    /// <summary>停靠面板的样式表（若未使用接受 <see cref="UIHost"/> 的构造函数，需将该样式表加到宿主上）。</summary>
    public static StyleSheet DockedStyleSheet =>
        s_dockedSheet ??= StyleSheet.Parse(PanelStyles.DockedCss, "AwAUI.DevTools docked");

    public DevToolsClient Client { get; }
    public Node Content => _content;
    public DockPosition Position { get; private set; }
    public float DockSize { get; private set; }
    public bool IsOpen => _model is not null;
    public long SelectedNodeId => _model?.Selected?.Id ?? 0;

    internal InspectorModel? Model => _model;

    public event Action<DevToolsDockHost>? Opened;
    public event Action<DevToolsDockHost>? Closed;

    /// <summary>打开停靠面板。</summary>
    public void Open()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DevToolsDockHost));
        if (_model is not null) return;
        _model = new InspectorModel(Client, _dispatcher, _targetId, _options.PairingToken) { AgentClipboard = _app?.Window.Clipboard };
        _model.Start();
        _revision.Value++;
        Opened?.Invoke(this);
    }

    /// <summary>关闭停靠面板（保留连接，可再次 <see cref="Open"/>）。</summary>
    public void Close()
    {
        if (_model is not { } m) return;
        _model = null;
        _dragging = false;
        m.Dispose();
        _revision.Value++;
        Closed?.Invoke(this);
    }

    /// <summary>切换停靠面板的打开/关闭状态。</summary>
    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    /// <summary>切换停靠方向（Left / Right / Bottom）。</summary>
    public void SetPosition(DockPosition position)
    {
        if (Position == position) return;
        Position = position;
        _revision.Value++;
    }

    /// <summary>设置停靠面板的尺寸（自动夹紧到 [MinSize, MaxSize]）。</summary>
    public void SetDockSize(float size)
    {
        float clamped = ClampSize(size);
        if (Math.Abs(clamped - DockSize) < 0.1f) return;
        DockSize = clamped;
        _revision.Value++;
    }

    float ClampSize(float size)
    {
        float min = Math.Max(40f, _options.MinSize);
        float max = Math.Max(min, _options.MaxSize);
        if (float.IsNaN(size) || float.IsInfinity(size)) return min;
        return Math.Max(min, Math.Min(max, size));
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var appNode = new Div
        {
            Id = "dt-dock-app",
            Class = "dt-dock-app",
            Children = [_content],
        };

        if (_model is null)
        {
            return new Div
            {
                Id = "dt-dock-host",
                Class = "dt-dock-host row",
                Children = [appNode],
            };
        }

        bool horizontal = Position is DockPosition.Left or DockPosition.Right;
        string hostClass = horizontal ? "dt-dock-host row" : "dt-dock-host column";
        string splitterClass = horizontal ? "dt-dock-splitter vertical" : "dt-dock-splitter horizontal";
        string sizeStyle = (horizontal ? "width:" : "height:") + DockSize.ToString("0.##", CultureInfo.InvariantCulture) + "px";

        var splitterNode = new Div
        {
            Id = "dt-dock-splitter",
            Class = splitterClass,
            OnPointerDown = OnSplitterDown,
            OnPointerMove = OnSplitterMove,
            OnPointerUp = OnSplitterUp,
            OnPointerCancel = OnSplitterCancel,
        };

        var panelNode = new Div
        {
            Id = "dt-dock-panel",
            Class = "dt-dock-panel",
            Style = sizeStyle,
            Children = [new PanelView(_model, _refs, HandleKey)],
        };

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

    void OnSplitterDown(PointerEvent e)
    {
        if (e.PointerType == PointerType.Mouse && (e.Buttons & PointerButtons.Left) == 0) return;
        _dragging = true;
        _dragPointerId = e.PointerId;
        _dragStartPos = Position == DockPosition.Bottom ? e.Position.Y : e.Position.X;
        _dragStartSize = DockSize;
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
        if (_model is not null)
        {
            if (_refs.TreeViewport.Current is { } tree) _model.SetTreeViewport(tree.BoundingRect.Height);
            if (_refs.SideViewport.Current is { } side)
            {
                float content = side.FirstChild?.BoundingRect.Height ?? 0;
                _model.SetSideMetrics(side.BoundingRect.Height, content);
            }
        }

        var mode = host.DevTools?.InspectMode ?? InspectMode.None;
        bool entered = mode == InspectMode.Pick && _lastAppMode != InspectMode.Pick;
        _lastAppMode = mode;
        if (entered && !_disposed && _model is null && _options.OpenOnInspect)
        {
            _dispatcher.Post(() =>
            {
                if (!_disposed && _model is null) Open();
            });
        }
    }

    void OnAppClosed(UIHost host) => Dispose();

    void HandleKey(KeyEvent ke)
    {
        if (_model is null) return;
        if (ke.Target is InputElement || _app?.Root.FocusManager.FocusedElement is { Tag: "input" }) return;
        if (HandleKeyCore(ke)) ke.PreventDefault();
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
            case PhysicalKey.Escape when model.Picking:
                model.TogglePick();
                return true;
            case PhysicalKey.ArrowUp:
                model.MoveSelection(-1);
                return true;
            case PhysicalKey.ArrowDown:
                model.MoveSelection(1);
                return true;
            case PhysicalKey.ArrowLeft:
                model.CollapseOrAscend();
                return true;
            case PhysicalKey.ArrowRight:
                model.ExpandOrDescend();
                return true;
            case PhysicalKey.PageUp:
                model.ScrollTreeBy(-model.TreeViewportHeight);
                return true;
            case PhysicalKey.PageDown:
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
        if (_app is not null)
        {
            _app.FrameCompleted -= OnAppFrame;
            _app.Closed -= OnAppClosed;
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
