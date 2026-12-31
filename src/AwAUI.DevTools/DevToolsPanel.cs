using System;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Diagnostics.Client;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUI.DevTools;

/// <summary><c>UseDevToolsPanel()</c> 把面板放在哪里。</summary>
public enum DevToolsPanelMode : byte
{
    /// <summary>按平台决定：桌面（多窗口）打开独立的面板窗口，浏览器与移动端（单视图）停靠在应用视图里。</summary>
    Auto,

    /// <summary>独立的面板窗口（<see cref="DevToolsPanel"/>）。单视图平台不能打开第二个窗口，退回 <see cref="Docked"/>。</summary>
    Window,

    /// <summary>停靠在应用窗口 / 视图里（<see cref="DevToolsDockHost"/>），应用区域相应缩小。</summary>
    Docked,
}

/// <summary><see cref="DevToolsPanel"/> 的选项。</summary>
public sealed class DevToolsPanelOptions
{
    /// <summary>
    /// <c>UseDevToolsPanel()</c> 的面板形态（默认 <see cref="DevToolsPanelMode.Auto"/>）。直接调用 <see cref="DevToolsPanel.Attach"/> 时不使用。
    /// </summary>
    public DevToolsPanelMode Mode { get; set; }

    /// <summary>
    /// 停靠形态的额外配置：在构建器按视口算好的默认值（位置、尺寸、浮动按钮、触屏尺寸）之上调整
    /// <see cref="DevToolsDockOptions"/>。只在面板停靠时调用。
    /// </summary>
    public Action<DevToolsDockOptions>? ConfigureDock { get; set; }

    /// <summary>面板窗口的标题。</summary>
    public string Title { get; set; } = "AwAUI DevTools";

    /// <summary>面板窗口的大小（逻辑像素）。</summary>
    public Size Size { get; set; } = new(980, 640);

    /// <summary>
    /// 在应用窗口里按 F12（<see cref="UIDevToolsOptions.ToggleInspectKey"/>，进入拾取模式）时自动打开面板。默认开启；
    /// 只对 <see cref="DevToolsPanel.Attach"/> 有意义。
    /// </summary>
    public bool OpenOnInspect { get; set; } = true;

    /// <summary>是否响应 <c>Ctrl+Shift+I</c> / <c>Cmd+Option+I</c> 快捷键开关面板窗口（默认开启）。</summary>
    public bool ToggleOnShortcut { get; set; } = true;

    /// <summary>
    /// <see cref="DevToolsPanel.Attach"/> 后是否立即打开面板窗口。为 null（默认）时由启动约定决定：
    /// 进程参数含 <c>--devtools</c> 或 <c>AWAUI_DEVTOOLS=open</c> 时打开（见 <see cref="AppLaunchOptions"/>）。
    /// </summary>
    public bool? OpenOnAttach { get; set; }

    /// <summary>要检查的目标（窗口）id；为 null 时：进程内为被附加窗口的目标，远程为 <c>App.hello</c> 列出的第一个目标。</summary>
    public string? TargetId { get; set; }

    /// <summary>远程应用要求的配对令牌（<c>App.hello</c> 携带）；进程内不需要。</summary>
    public string? PairingToken { get; set; }
}

/// <summary>
/// 内嵌 DevTools 面板（design/06 ④「独立窗口」形态）：一个用 AwAUI.UI 写成的检查器，在同进程的第二个原生窗口里打开，
/// 显示元素树（虚拟化）、匹配的规则与计算值、盒模型，可实时编辑声明，并与 F12 拾取、悬停高亮联动。
/// <para>
/// 面板<b>只通过协议</b>与被检查的应用通信（<see cref="DevToolsClient"/>）：<see cref="Attach"/> 用进程内传输连到应用窗口的
/// DevTools Agent，<see cref="Connect"/> 接受任意传输（例如连到远程应用的 <see cref="WebSocketClientTransport"/>），两者是同一套界面。
/// 面板窗口自己从不登记为调试目标，所以它不会出现在自己的元素树里，F12 也不会拾取到它。
/// </para>
/// <code>
/// var host = AwApp.CreateHost(platform, options, backend, textEngine, new App(), sheets);
/// var panel = DevToolsPanel.Attach(host, platform, backend, textEngine);   // F12 打开；或 panel.Open()
/// </code>
/// 所有成员只能在 UI 线程（<see cref="PlatformBackend.Dispatcher"/> 的线程）上调用。
/// </summary>
public sealed class DevToolsPanel : IDisposable
{
    static StyleSheet? s_sheet;
    static readonly ConditionalWeakTable<UIHost, DevToolsPanel> s_attached = new();

    readonly PlatformBackend _platform;
    readonly RenderBackend _backend;
    readonly TextEngine _textEngine;
    readonly DevToolsPanelOptions _options;
    readonly UIHost? _app;
    readonly string? _targetId;
    readonly bool _ownsTransport;
    PanelSession? _session;
    InspectorPreferences? _preferences;
    bool _disposed;

    DevToolsPanel(PlatformBackend platform, RenderBackend backend, TextEngine textEngine, DevToolsPanelOptions options,
        DevToolsClient client, UIHost? app, string? targetId, bool ownsTransport)
    {
        _platform = platform;
        _backend = backend;
        _textEngine = textEngine;
        _options = options;
        Client = client;
        _app = app;
        _targetId = targetId;
        _ownsTransport = ownsTransport;
    }

    /// <summary>
    /// 把面板附加到应用窗口（同进程）：必要时为该窗口启用 DevTools（<see cref="UIHost.EnableDevTools"/>），经进程内传输连上它的 Agent。
    /// 面板窗口此时还没有打开：应用窗口里按 F12（<see cref="DevToolsPanelOptions.OpenOnInspect"/>）或调用 <see cref="Open"/> 打开。
    /// 应用窗口关闭时面板随之关闭。
    /// </summary>
    /// <param name="app">被检查的应用窗口的宿主。</param>
    /// <param name="platform">用来创建面板窗口的平台（与应用同一个平台与 UI 线程）。</param>
    /// <param name="backend">面板窗口的渲染后端（可与应用共用）。</param>
    /// <param name="textEngine">面板的文本引擎（可与应用共用）。</param>
    public static DevToolsPanel Attach(UIHost app, PlatformBackend platform, RenderBackend backend, TextEngine textEngine, DevToolsPanelOptions? options = null)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));
        Check(platform, backend, textEngine);
        // 每个应用窗口只附加一个面板：UseDevToolsPanel() 与应用自己的 Attach 调用可以共存，先到的选项生效
        if (s_attached.TryGetValue(app, out var existing)) return existing;
        options ??= new DevToolsPanelOptions();
        var devTools = app.DevTools ?? app.EnableDevTools();
        var (agentSide, clientSide) = InProcTransport.CreatePair();
        var agentSession = devTools.Connect(agentSide);
        var client = new DevToolsClient(clientSide, new DevToolsClientOptions { Dispatcher = platform.Dispatcher });
        var panel = new DevToolsPanel(platform, backend, textEngine, options, client, app, options.TargetId ?? devTools.Target.Id, ownsTransport: true)
        {
            _agentSide = agentSide,
            _agentSession = agentSession,
            _agent = devTools.Agent,
        };
        app.Closed += panel.OnAppClosed;
        devTools.InspectModeChanged += panel.OnInspectModeChanged;
        if (options.ToggleOnShortcut) devTools.TogglePanelRequested += panel.OnTogglePanelRequested;
        s_attached.Add(app, panel);
        if (options.OpenOnAttach ?? AppLaunchOptions.OpenDevToolsRequested) panel.Open();
        return panel;
    }

    /// <summary>该应用窗口上已附加且尚未释放的面板；没有时为 null。</summary>
    public static DevToolsPanel? GetAttached(UIHost app)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));
        return s_attached.TryGetValue(app, out var panel) ? panel : null;
    }

    /// <summary>
    /// 在任意传输上创建面板（远程形态）：例如 <c>await WebSocketClientTransport.ConnectAsync(new Uri("ws://127.0.0.1:9230/devtools"))</c>。
    /// 调用 <see cref="Open"/> 打开窗口。面板释放时一并释放传输。
    /// </summary>
    public static DevToolsPanel Connect(DevToolsTransport transport, PlatformBackend platform, RenderBackend backend, TextEngine textEngine, DevToolsPanelOptions? options = null)
    {
        if (transport is null) throw new ArgumentNullException(nameof(transport));
        Check(platform, backend, textEngine);
        options ??= new DevToolsPanelOptions();
        var client = new DevToolsClient(transport, new DevToolsClientOptions { Dispatcher = platform.Dispatcher });
        return new DevToolsPanel(platform, backend, textEngine, options, client, null, options.TargetId, ownsTransport: true);
    }

    static void Check(PlatformBackend platform, RenderBackend backend, TextEngine textEngine)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        if (backend is null) throw new ArgumentNullException(nameof(backend));
        if (textEngine is null) throw new ArgumentNullException(nameof(textEngine));
    }

    InProcTransport? _agentSide;
    DevToolsSession? _agentSession;
    DevToolsAgent? _agent;

    /// <summary>面板与应用之间的协议客户端。</summary>
    public DevToolsClient Client { get; }

    /// <summary>面板窗口是否打开。</summary>
    public bool IsOpen => _session is not null;

    /// <summary>面板窗口的宿主（打开时）；测试经它驱动面板的输入与读取面板自己的元素。</summary>
    public UIHost? Host => _session?.Host;

    /// <summary>面板窗口（打开时）。</summary>
    public WindowImpl? Window => _session?.Host.Window;

    /// <summary>当前选中的节点 id（协议的节点 id，即应用元素的 <see cref="Element.UniqueId"/>）；没有选中为 0。</summary>
    public long SelectedNodeId => _session?.Model.Selected?.Id ?? 0;

    /// <summary>面板窗口打开。</summary>
    public event Action<DevToolsPanel>? Opened;

    /// <summary>面板窗口关闭。</summary>
    public event Action<DevToolsPanel>? Closed;

    internal InspectorModel? Model => _session?.Model;
    internal Action? RedockRequested { get; set; }
    internal Action? ReconnectRequested { get; set; }

    internal void SetPreferences(InspectorPreferences prefs) => _preferences = prefs;

    /// <summary>切换面板窗口的打开/关闭状态。</summary>
    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    /// <summary>打开面板窗口（已打开时什么也不做）：握手、启用 Tree / Css / Overlay 域并加载元素树。</summary>
    public void Open()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DevToolsPanel));
        if (_session is not null) return;
        var window = _platform.CreateWindow(new WindowOptions { Title = _options.Title, Size = _options.Size });
        var host = new UIHost(window, _backend, _textEngine, _platform.Dispatcher) { PlatformBackend = _platform };
        host.AddStyleSheet(s_sheet ??= StyleSheet.Parse(PanelStyles.Css, "AwAUI.DevTools panel"));
        var model = new InspectorModel(Client, _platform.Dispatcher, _targetId, _options.PairingToken)
        {
            AgentClipboard = _platform.Clipboard,
            ReconnectHandler = ReconnectRequested,
        };
        if (_preferences is { } prefs)
            model.ApplyPreferences(prefs);
        else if ((_app?.Window.GetFeature<IAppearancePreference>() ?? window.GetFeature<IAppearancePreference>()) is { PrefersDark: true })
            model.SetDarkTheme(true);
        model.SetPanelWidth(_options.Size.Width);
        var session = new PanelSession(this, host, model);
        _session = session;
        host.Closed += _ => OnPanelWindowClosed(session);
        host.FrameCompleted += session.AfterFrame;
        model.Start();
        window.Show();
        host.Mount(new PanelView(model, session.Refs, session.HandleKey, redock: RedockRequested));
        // 面板快捷键挂在根元素上（按键派发到焦点元素并冒泡）：一开始就让面板根持有焦点
        session.Refs.Root.Current?.Focus();
        Opened?.Invoke(this);
    }

    /// <summary>关闭面板窗口（连接保留，可再次 <see cref="Open"/>）。</summary>
    public void Close()
    {
        if (_session is not { } s) return;
        s.Host.Window.Close();
        // 平台在 Close 中同步回调 OnClosed 时，OnPanelWindowClosed 已经处理；否则在这里收尾
        if (_session == s) OnPanelWindowClosed(s);
    }

    void OnPanelWindowClosed(PanelSession s)
    {
        if (_session != s) return;
        _preferences = s.Model.CapturePreferences();
        _session = null;
        s.Model.Dispose();
        s.Host.Dispose();
        Closed?.Invoke(this);
    }

    void OnTogglePanelRequested()
    {
        if (_disposed) return;
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed) Toggle();
        });
    }

    /// <summary>
    /// 应用进入拾取模式（F12）时按事件打开面板（无需每帧轮询）。
    /// 只看「未拾取 → 拾取」的边沿：拾取中关掉面板不会让它立刻重新打开。
    /// </summary>
    void OnInspectModeChanged(InspectMode mode)
    {
        bool entered = mode == InspectMode.Pick && _lastAppMode != InspectMode.Pick;
        _lastAppMode = mode;
        if (!entered || _disposed || _session is not null || !_options.OpenOnInspect) return;
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed && _session is null) Open();
        });
    }

    InspectMode _lastAppMode;

    void OnAppClosed(UIHost app) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
        if (_app is not null)
        {
            if (s_attached.TryGetValue(_app, out var attached) && ReferenceEquals(attached, this)) s_attached.Remove(_app);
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
        // 进程内会话从应用的 Agent 上摘下（否则 Agent 一直持有它）
        if (_agent is not null && _agentSession is not null) _agent.Detach(_agentSession);
    }
}

/// <summary>一次打开的面板窗口：宿主、模型与需要在布局后量取的元素。</summary>
internal sealed class PanelSession
{
    public PanelSession(DevToolsPanel panel, UIHost host, InspectorModel model)
    {
        Panel = panel;
        Host = host;
        Model = model;
    }

    public readonly DevToolsPanel Panel;
    public readonly UIHost Host;
    public readonly InspectorModel Model;
    public readonly PanelRefs Refs = new();

    /// <summary>每帧之后量取滚动区域（视口高度决定树视图要描述多少行）。</summary>
    public void AfterFrame(UIHost host)
    {
        if (Refs.Root.Current is { } root) Model.SetPanelWidth(root.BoundingRect.Width);
        if (Refs.TreeViewport.Current is { } tree) Model.SetTreeViewport(tree.BoundingRect.Height);
        if (Refs.SideViewport.Current is { } side)
        {
            float content = side.FirstChild?.BoundingRect.Height ?? 0;
            Model.SetSideMetrics(side.BoundingRect.Height, content);
        }
    }

    /// <summary>
    /// 面板窗口的快捷键（面板根元素的 keydown，冒泡而来）：方向键导航元素树，F12 / Ctrl+Shift+C 切换拾取，Ctrl+F 聚焦搜索，H 临时显隐，Esc 退出拾取。
    /// 编辑框有焦点时不拦截。处理了的键阻止默认动作（包括滚动系统的键盘滚动）。
    /// </summary>
    public void HandleKey(KeyEvent ke)
    {
        if (ke.PhysicalKey == PhysicalKey.KeyF && Shortcuts.HasPrimaryModifier(ke.Modifiers) && (ke.Modifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) == 0)
        {
            if (Model.ActivePanel != PanelTab.Elements) Model.SetPanelTab(PanelTab.Elements);
            if (Refs.SearchInput.Current is { } input) input.Focus();
            else Host.Dispatcher?.Post(() => Refs.SearchInput.Current?.Focus());
            ke.PreventDefault();
            return;
        }
        if (ke.Target is InputElement || Host.Root.FocusManager.FocusedElement is { Tag: "input" }) return;
        if (Handle(ke)) ke.PreventDefault();
    }

    bool Handle(KeyEvent e)
    {
        switch (e.PhysicalKey)
        {
            case PhysicalKey.F12:
                if (!e.IsRepeat) Model.TogglePick();
                return true;
            case PhysicalKey.KeyC when (e.Modifiers & KeyModifiers.Shift) != 0 && Shortcuts.HasPrimaryModifier(e.Modifiers):
                if (!e.IsRepeat) Model.TogglePick();
                return true;
            case PhysicalKey.KeyH when e.Modifiers == KeyModifiers.None && Model.ActivePanel == PanelTab.Elements:
                if (!e.IsRepeat) Model.ToggleSelectedVisibility();
                return true;
            case PhysicalKey.Escape when Model.FilmstripLightboxOpen:
                Model.CloseFilmstripLightbox();
                return true;
            case PhysicalKey.Escape when Model.Picking:
                Model.TogglePick();
                return true;
            case PhysicalKey.ArrowLeft when Model.ActivePanel == PanelTab.Performance && Model.RecordedScreenshots.Count > 0:
                Model.StepScreenshot(-1);
                return true;
            case PhysicalKey.ArrowRight when Model.ActivePanel == PanelTab.Performance && Model.RecordedScreenshots.Count > 0:
                Model.StepScreenshot(1);
                return true;
            case PhysicalKey.ArrowUp when Model.ActivePanel == PanelTab.Elements:
                Model.MoveSelection(-1);
                return true;
            case PhysicalKey.ArrowDown when Model.ActivePanel == PanelTab.Elements:
                Model.MoveSelection(1);
                return true;
            case PhysicalKey.ArrowLeft when Model.ActivePanel == PanelTab.Elements:
                Model.CollapseOrAscend();
                return true;
            case PhysicalKey.ArrowRight when Model.ActivePanel == PanelTab.Elements:
                Model.ExpandOrDescend();
                return true;
            case PhysicalKey.PageUp when Model.ActivePanel == PanelTab.Elements:
                Model.ScrollTreeBy(-Model.TreeViewportHeight);
                return true;
            case PhysicalKey.PageDown when Model.ActivePanel == PanelTab.Elements:
                Model.ScrollTreeBy(Model.TreeViewportHeight);
                return true;
            default:
                return false;
        }
    }
}
