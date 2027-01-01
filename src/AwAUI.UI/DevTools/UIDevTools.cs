using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading;
using AwAUI.Diagnostics;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI.HotReload;

namespace AwAUI.UI;

/// <summary><see cref="UIHost.EnableDevTools"/> 的选项。</summary>
public sealed class UIDevToolsOptions
{
    public const string DiagnosticsSwitchName = "AwAUI.Diagnostics.Enabled";

    /// <summary>诊断与 DevTools 裁剪开关 <c>AwAUI.Diagnostics.Enabled</c>（供不直接引用 <c>AwAUI.Diagnostics</c> 的上层宿主守卫裁剪分支）。</summary>
    [System.Diagnostics.CodeAnalysis.FeatureSwitchDefinition(DiagnosticsSwitchName)]
    public static bool IsDiagnosticsEnabled { get; } =
        !AppContext.TryGetSwitch(DiagnosticsSwitchName, out bool enabled) || enabled;
    /// <summary>
    /// 在本机回环地址上监听 WebSocket（design/06 ③），供远程 / 独立的 DevTools 前端与脚本连接。默认关闭。
    /// 需要宿主有 UI 线程调度器（<see cref="UIHost"/> 构造时传入的 <see cref="IDispatcher"/>）。
    /// </summary>
    public bool ListenWebSocket { get; set; }

    /// <summary>WebSocket 端口；0 表示由系统分配（见 <see cref="UIDevTools.WebSocketEndpoint"/>）。</summary>
    public int Port { get; set; }

    /// <summary>WebSocket 请求路径。</summary>
    public string Path { get; set; } = "/devtools";

    /// <summary>
    /// 监听地址，默认 <see cref="IPAddress.Loopback"/>。绑定到非回环地址时必须设置 <see cref="PairingToken"/>（design/06「安全」）。
    /// </summary>
    public IPAddress Address { get; set; } = IPAddress.Loopback;

    /// <summary>配对令牌（远程连接时 <c>App.hello</c> 必须携带）；为 null 时不要求配对（只适合回环地址）。</summary>
    public string? PairingToken { get; set; }

    /// <summary>切换拾取模式的按键（浏览器的 F12 / 检查元素）；为 null 时不拦截按键。拾取模式下 Esc 取消。</summary>
    public PhysicalKey? ToggleInspectKey { get; set; } = PhysicalKey.F12;

    /// <summary>
    /// 是否启用开关 DevTools 面板的快捷键（默认开启）：<c>Ctrl+Shift+I</c>（macOS 兼容 <c>Cmd+Option+I</c> / <c>Cmd+Shift+I</c>），
    /// 以及 <c>Alt+Shift+D</c>（浏览器自己占用 <c>F12</c> / <c>Ctrl+Shift+I</c> 打开开发者工具，页面里用它代替）。
    /// 同时控制 <see cref="TogglePanelTouchPoints"/> 的多指轻触。
    /// </summary>
    public bool TogglePanelShortcutEnabled { get; set; } = true;

    /// <summary>
    /// 触屏上开关 DevTools 面板的多指轻触：同时按下这么多根手指时切换一次（默认 3，小于 2 时关闭）。
    /// 只在有面板订阅 <see cref="UIDevTools.TogglePanelRequested"/> 时生效；触发手势的那根手指不会进入应用。
    /// </summary>
    public int TogglePanelTouchPoints { get; set; } = 3;

    /// <summary>
    /// 运行时 Tailwind 补全的候选回调：帧末把该帧新出现（相对上一帧的整棵树）的类名一次性交给回调，可直接接到
    /// <c>TailwindRuntime.AddCandidates</c>。没有变化时不调用。为 null 时不报告新增。
    /// </summary>
    public Action<IReadOnlyList<string>>? ClassCandidates { get; set; }

    /// <summary>
    /// 不再出现在元素树上的类名，帧末一次性交给回调，可直接接到 <c>TailwindRuntime.RemoveCandidates</c>
    /// （撤回对应的运行时工具规则）。没有变化时不调用。为 null 时只在内部维护集合、不报告移除。
    /// </summary>
    public Action<IReadOnlyList<string>>? ClassCandidatesRemoved { get; set; }

    /// <summary>
    /// 帧末类名差集（新增、移除），两者都为空时不调用。可用
    /// <c>(added, removed) => runtime.UpdateCandidates(added, removed, reportInvalid: false)</c> 一次更新样式表。
    /// 独立的新增和移除回调仍会触发，同一个运行时只需接其中一种。
    /// </summary>
    public Action<IReadOnlyList<string>, IReadOnlyList<string>>? ClassCandidatesChanged { get; set; }

    /// <summary>复用的 Agent（多个窗口共享一个 Agent，各自是一个目标）；为 null 时新建，随 <see cref="UIDevTools"/> 释放。</summary>
    public DevToolsAgent? Agent { get; set; }

    /// <summary>目标 id；为 null 时自动分配（<c>w1</c>、<c>w2</c> ...）。</summary>
    public string? TargetId { get; set; }

    /// <summary>App.getInfo 报告的应用名。</summary>
    public string? AppName { get; set; }

    /// <summary>
    /// 在非 AOT 调试运行时（<see cref="RuntimeFeature.IsDynamicCodeSupported"/> 为 true）上自动激活
    /// <see cref="HotReloadFeature"/> 并把当前 <see cref="UIRoot"/> 挂入 <see cref="HotReloadManager"/>，
    /// 使移动端（如 Android CoreCLR Debug）经 <c>UseRemoteDevTools()</c> 无需 <c>DOTNET_STARTUP_HOOKS</c>
    /// 即可直接接收样式与组件热替换补丁。<see cref="AppBuilder{TSelf}.UseRemoteDevTools"/> 默认设为 true。
    /// </summary>
    public bool EnableHotReload { get; set; }
}

/// <summary>
/// 一个窗口的 DevTools 接入（design/06、20）：把窗口登记为 <see cref="DevToolsAgent"/> 的目标，挂上元素树、样式与叠加层三个检查接缝，
/// 可选地在本机 WebSocket 上监听。由 <see cref="UIHost.EnableDevTools"/> 创建。
/// <list type="bullet">
/// <item><b>Tree / Layout</b>：元素树（id 为 <see cref="Element.UniqueId"/>）、属性编辑、选择器查询、命中测试与盒模型。</item>
/// <item><b>Css</b>：命中的规则（来自 CSS 引擎的匹配记录）、计算值，实时编辑规则 / 内联样式 / 新规则，强制伪状态；下一帧生效。</item>
/// <item><b>Overlay</b>：在应用帧之上绘制高亮（外边距 / 边框 / 内边距 / 内容四色与尺寸提示），拾取模式截获指针。</item>
/// </list>
/// 宿主每帧在 UI 线程上调用 <see cref="DevToolsAgent.FlushFrame"/> 发出按帧合并的事件。除特别说明外，成员只能在 UI 线程上调用。
/// </summary>
public sealed class UIDevTools : IDisposable
{
    /// <summary>
    /// 标记 DevTools 自身内嵌界面（例如 <c>DevToolsDockHost</c> 的面板与分隔条）的内部属性名；
    /// 元素树检查、组件树与 F12 元素拾取会自动跳过带该属性的元素及其子树。
    /// </summary>
    public const string InternalAttributeName = "data-awaui-devtools-internal";

    static int s_nextTarget;

    internal static bool IsInternalSelf(Element element) =>
        element.HasCustomAttribute(InternalAttributeName);

    internal static bool IsInternalElement(Element? element)
    {
        for (var cur = element; cur is not null; cur = cur.Parent)
            if (cur.HasCustomAttribute(InternalAttributeName))
                return true;
        return false;
    }

    readonly UIHost _host;
    readonly bool _ownsAgent;
    readonly ElementInspectableTree _tree;
    readonly ElementStyleInspector _styles;
    readonly ElementOverlayHost _overlay;
    readonly ElementRenderInspector _render;
    readonly ElementPerfInspector _perf;
    readonly ElementResourceInspector _resources;
    readonly ClassCandidateObserver? _classCandidates;
    readonly PhysicalKey? _toggleKey;
    readonly bool _togglePanelShortcutEnabled;
    readonly TouchPanelGesture? _touchGesture;
    WebSocketDevToolsServer? _webSocket;
    bool _hotReloadAttached;
    bool _localPick;
    long? _swallowPointer;
    bool _disposed;

    internal UIDevTools(UIHost host, UIDevToolsOptions options, IDispatcher? dispatcher)
    {
        _host = host;
        _toggleKey = options.ToggleInspectKey;
        _togglePanelShortcutEnabled = options.TogglePanelShortcutEnabled;
        if (options.TogglePanelShortcutEnabled && options.TogglePanelTouchPoints >= 2)
            _touchGesture = new TouchPanelGesture(options.TogglePanelTouchPoints);
        if (options.Agent is { } agent) Agent = agent;
        else
        {
            var agentOptions = new DevToolsAgentOptions { PairingToken = options.PairingToken };
            if (options.AppName is { } name) agentOptions.AppInfo.Name = name;
            agentOptions.AppInfo.RenderBackend = host.BackendName;
            Agent = new DevToolsAgent(agentOptions);
            _ownsAgent = true;
        }
        string id = options.TargetId ?? "w" + Interlocked.Increment(ref s_nextTarget).ToString(CultureInfo.InvariantCulture);
        // 目标尺寸与缩放用内容坐标（考虑 UIHost.ContentScale），与元素盒模型、截图和命中测试的坐标系一致
        Target = new DevToolsTarget(id, "AwAUI window", host.Pipeline.Viewport, host.Pipeline.Scale) { Dispatcher = dispatcher, Tag = host };
        _tree = new ElementInspectableTree(host.Root, host.Pipeline);
        _styles = new ElementStyleInspector(host.Root, host.Pipeline, _tree, trackComputedStyleChanges: false);
        Agent.Css.EnabledChanged += OnCssDomainEnabledChanged;
        _styles.SetTrackComputedStyleChanges(Agent.Css.IsEnabled);
        _overlay = new ElementOverlayHost(_tree, host.Pipeline, host.Root.Input, host.OnOverlayChanged);
        _overlay.ModeChanged += OnOverlayModeChanged;
        _overlay.ShowOptionsChanged += OnLayoutTrackingInputsChanged;
        Agent.Layout.EnabledChanged += OnLayoutDomainEnabledChanged;
        SyncLayoutTracking();
        _render = new ElementRenderInspector(_tree, host.Pipeline, host.Backend, () => _host.ClearColor);
        _perf = new ElementPerfInspector(host);
        _resources = new ElementResourceInspector(host.Root, host.Pipeline, host.Pipeline.TextEngine, host.Backend);
        // Components 域：组件树与源码位置（ComponentSourceMap），id 与 Tree 域共用。
        Target.Components = new ElementComponentInspector(host.Root, _tree);
        Target.HotReload = new ElementHotReloadInspector(host.Root);
        if (options.EnableHotReload && RuntimeFeature.IsDynamicCodeSupported)
        {
            if (!HotReloadFeature.IsEnabled)
                AppContext.SetSwitch(HotReloadFeature.SwitchName, true);
            HotReloadManager.Attach(host.Root);
            _hotReloadAttached = true;
        }
        if (options.ClassCandidates is not null || options.ClassCandidatesRemoved is not null || options.ClassCandidatesChanged is not null)
            _classCandidates = new ClassCandidateObserver(host.Root, options.ClassCandidates, options.ClassCandidatesRemoved, options.ClassCandidatesChanged);
        if (_classCandidates is not null) host.Root.AddObserver(_classCandidates);
        Target.Tree = _tree;
        Target.Styles = _styles;
        Target.Overlay = _overlay;
        Target.Render = _render;
        Target.Perf = _perf;
        Target.Resources = _resources;
        Agent.AddTarget(Target);

        if (options.ListenWebSocket)
        {
            if (dispatcher is null)
                throw new InvalidOperationException("Listening on a WebSocket requires the host to have a UI-thread dispatcher (pass one to UIHost).");
            StartWebSocket(options);
        }
    }

    /// <summary>
    /// 启动 WebSocket 监听。浏览器（WebAssembly）不能监听套接字，跳过并提示改用内嵌面板；端口被占用等绑定失败只写诊断输出、
    /// 不让应用启动失败（调试设施不应该把被调试的应用拖垮），此时 <see cref="WebSocketEndpoint"/> 为 null。
    /// </summary>
    void StartWebSocket(UIDevToolsOptions options)
    {
        if (OperatingSystem.IsBrowser())
        {
            Console.Error.WriteLine("AwAUI DevTools: WebAssembly cannot listen on a WebSocket; remote inspection is skipped (use the in-app panel, UseDevToolsPanel()).");
            return;
        }
        var server = new WebSocketDevToolsServer(Agent, new WebSocketServerOptions { Address = options.Address, Port = options.Port, Path = options.Path });
        try
        {
            server.Start();
            _webSocket = server;
        }
        catch (SocketException ex)
        {
            server.Dispose();
            Console.Error.WriteLine("AwAUI DevTools: cannot listen on " + options.Address + ":" + options.Port.ToString(CultureInfo.InvariantCulture) + " (" + ex.Message + "); remote inspection is disabled for this window.");
        }
    }

    /// <summary>协议 Agent（可被多个窗口共享）。</summary>
    public DevToolsAgent Agent { get; }

    /// <summary>本窗口对应的调试目标。</summary>
    public DevToolsTarget Target { get; }

    /// <summary>WebSocket 端点（<c>ws://127.0.0.1:端口/devtools</c>）；没有监听时为 null。</summary>
    public Uri? WebSocketEndpoint =>
        _webSocket?.LocalEndPoint is { } ep
            ? new Uri("ws://" + FormatHost(ep.Address) + ":" + ep.Port.ToString(CultureInfo.InvariantCulture) + (_webSocket.Options.Path ?? "/"))
            : null;

    static string FormatHost(IPAddress address)
    {
        if (address.Equals(IPAddress.Any)) return "127.0.0.1";
        if (address.Equals(IPAddress.IPv6Any)) return "[::1]";
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + address + "]" : address.ToString();
    }

    /// <summary>在一条传输上建立 DevTools 会话（进程内前端、测试、自定义传输）。可在任意线程调用。</summary>
    public DevToolsSession Connect(DevToolsTransport transport) => Agent.Attach(transport);

    /// <summary>当前的检查模式。</summary>
    public InspectMode InspectMode => _overlay.Mode;

    /// <summary>当前高亮的元素（拾取中为悬停的元素）。</summary>
    public Element? HighlightedElement => _overlay.Highlighted;

    /// <summary>当前的持续显示选项（<c>Overlay.setShowOptions</c>）：标尺、命中目标、触摸点与布局网格。</summary>
    public OverlayShowOptions ShowOptions => _overlay.ShowOptions;

    /// <summary>拾取模式下用户选中了元素（本地 F12 拾取与前端发起的拾取都会触发）。</summary>
    public event Action<Element>? ElementPicked;

    /// <summary>检查模式变化（例如按 F12 进入或退出拾取模式）时触发，供面板按事件打开，无需每帧轮询。</summary>
    public event Action<InspectMode>? InspectModeChanged;

    /// <summary>
    /// 用户按下开关面板快捷键（<c>Ctrl+Shift+I</c> / <c>Cmd+Option+I</c> / <c>Alt+Shift+D</c>）或多指轻触
    /// （<see cref="UIDevToolsOptions.TogglePanelTouchPoints"/>）时触发，由停靠宿主或独立面板订阅。
    /// </summary>
    public event Action? TogglePanelRequested;

    /// <summary>高亮一个元素（null 隐藏）；与 <c>Overlay.highlightNode</c> 相同的外观。</summary>
    public void Highlight(Element? element, HighlightConfig? config = null) => _overlay.Highlight(element, config);

    /// <summary>进入拾取模式（相当于在浏览器里按「检查元素」）：选中一个元素后自动退出并保持高亮它。</summary>
    public void StartInspecting()
    {
        _localPick = true;
        _overlay.SetInspectMode(InspectMode.Pick);
    }

    /// <summary>退出拾取模式；之前由协议设置的拾取会收到 <c>Overlay.inspectModeCanceled</c>。</summary>
    public void StopInspecting()
    {
        if (_overlay.Mode == InspectMode.None) return;
        _localPick = false;
        _overlay.SetInspectMode(InspectMode.None);
        _overlay.NotifyInspectModeCanceled();
    }

    /// <summary>
    /// 元素的文字摘要（标签、盒尺寸、内联样式与命中的规则，按级联优先级从高到低，被覆盖的声明标 <c>~~</c>）。
    /// 内嵌面板完成之前，示例在 F12 拾取后把它打印到控制台。
    /// </summary>
    public string DescribeElement(Element element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        var sb = new System.Text.StringBuilder();
        sb.Append(element).Append("  ").Append(element.BoundingRect.Width.ToString("0.##", CultureInfo.InvariantCulture))
          .Append(" × ").Append(element.BoundingRect.Height.ToString("0.##", CultureInfo.InvariantCulture));
        if (element.Owner is { } owner) sb.Append("  (").Append(owner.GetType().Name).Append(')');
        sb.AppendLine();
        var matched = _styles.GetMatchedRules(element.UniqueId);
        if (matched is null) return sb.ToString();
        if (matched.Inline.Count > 0)
        {
            sb.AppendLine("  element.style {");
            AppendDeclarations(sb, matched.Inline);
            sb.AppendLine("  }");
        }
        foreach (var m in matched.Matched)
        {
            sb.Append("  ").Append(m.Rule.SelectorText).Append(" {   /* ").Append(m.Rule.Source?.ToString() ?? m.Rule.SheetId).AppendLine(" */");
            AppendDeclarations(sb, m.Rule.Declarations);
            sb.AppendLine("  }");
        }
        return sb.ToString();
    }

    static void AppendDeclarations(System.Text.StringBuilder sb, System.Collections.Generic.IReadOnlyList<StyleDeclarationInfo> decls)
    {
        foreach (var d in decls)
        {
            string mark = d.Disabled ? "//" : d.Status == StyleDeclarationStatus.Active ? "  " : "~~";
            sb.Append("    ").Append(mark).Append(d.Name).Append(": ").Append(d.Value).Append(d.Important ? " !important" : "").AppendLine(";");
        }
    }

    // ------------------------------------------------------------ 宿主钩子

    internal bool HasOverlay => _overlay.HasContent;

    internal int OverlayVersion => _overlay.Version;

    /// <summary>在应用帧之上录制叠加层。</summary>
    internal DisplayList Compose(DisplayList frame)
    {
        var dc = new DrawingContext(256);
        dc.DrawDisplayList(frame);
        _overlay.Paint(dc);
        return dc.Finish();
    }

    /// <summary>每帧末尾（UI 线程）：同步目标尺寸、推送布局帧事件并发出按帧合并的事件。</summary>
    internal void AfterFrame()
    {
        Target.Size = _host.Pipeline.Viewport;
        Target.Scale = _host.Pipeline.Scale;
        var timings = _host.Pipeline.LastTimings;
        // 只在真的完成了一次布局计算且 Layout 域启用时推送；缓存的帧或未启用时零分配跳过。
        if (timings.LayoutRan && Agent.Layout.IsEnabled)
            Agent.Layout.NotifyLayoutPass(Target, _host.Root.FrameNumber, timings.LayoutMs, layoutRan: true, _host.Pipeline.LastLayoutNodeCount);
        _classCandidates?.Flush();
        // Perf 域：只有该域被启用时才采集本帧采样；未启用时连采样对象都不分配（design/20「未启用的 Domain 不付出开销」）。
        if (Agent.Perf.IsEnabled && Target.Perf is { } perf) Agent.Perf.NotifyFrame(Target, perf.CaptureFrame());
        Agent.FlushFrame();
    }

    /// <summary>拾取模式下截获指针（返回 true 表示不再路由进应用）。</summary>
    internal bool HandlePointer(in RawPointerEvent e)
    {
        // 多指轻触开关面板：只在有面板订阅时识别，触发手势的手指不进入应用
        if (_touchGesture is { } gesture && TogglePanelRequested is not null && gesture.Handle(e, out bool triggered))
        {
            if (triggered) TogglePanelRequested?.Invoke();
            return true;
        }
        if (_swallowPointer is { } swallowed && e.PointerId == swallowed)
        {
            // 拾取用的那次按下已被截获：同一指针直到抬起 / 取消的事件也不进入应用（否则应用会收到没有 pointerdown 的 pointerup）
            if (e.Type is RawPointerEventType.Up or RawPointerEventType.Cancel)
            {
                _swallowPointer = null;
                return true;
            }
            if (e.Type == RawPointerEventType.Leave) _swallowPointer = null;
            else if (_overlay.Mode != InspectMode.Pick) return true;
        }
        if (_overlay.Mode != InspectMode.Pick) return false;
        if (IsInternalElement(_host.Root.Input.GetCapture(e.PointerId))) return false;
        switch (e.Type)
        {
            case RawPointerEventType.Leave:
                _overlay.SetPickHover(null);
                break;
            case RawPointerEventType.Down:
            {
                var hit = _host.Pipeline.HitTest(e.Position, ignorePointerEvents: true);
                if (IsInternalElement(hit)) return false;
                _swallowPointer = e.PointerId;
                if (hit is null) break;
                _overlay.SetPickHover(hit);
                Picked(hit);
                break;
            }
            case RawPointerEventType.Move:
            {
                var hit = _host.Pipeline.HitTest(e.Position, ignorePointerEvents: true);
                if (IsInternalElement(hit))
                {
                    _overlay.SetPickHover(null);
                    return false;
                }
                _overlay.SetPickHover(hit);
                break;
            }
            case RawPointerEventType.Up:
            case RawPointerEventType.Cancel:
            {
                if (IsInternalElement(_host.Pipeline.HitTest(e.Position, ignorePointerEvents: true)))
                    return false;
                break;
            }
        }
        return true;
    }

    void Picked(Element e)
    {
        _overlay.NotifyNodePicked(e.UniqueId);
        if (_localPick)
        {
            // 本地发起的拾取（F12）与浏览器一样：选中后退出拾取并保持高亮
            _localPick = false;
            _overlay.Highlight(e);
            _overlay.SetInspectMode(InspectMode.None);
        }
        ElementPicked?.Invoke(e);
    }

    /// <summary>F12 切换拾取模式、Ctrl+Shift+I / Cmd+Option+I / Alt+Shift+D 切换面板开关、拾取中 Esc 取消；返回 true 表示按键被 DevTools 消耗。</summary>
    internal bool HandleKey(in RawKeyEvent e)
    {
        if (_togglePanelShortcutEnabled && TogglePanelRequested is { } togglePanel && (IsTogglePanelShortcut(e) || IsAlternateTogglePanelShortcut(e)))
        {
            if (e.Type == RawKeyEventType.Down && !e.IsRepeat)
                togglePanel();
            return true;
        }
        if (_toggleKey is { } toggle && e.Key == toggle)
        {
            if (e.Type == RawKeyEventType.Down && !e.IsRepeat)
            {
                if (_overlay.Mode == InspectMode.Pick) StopInspecting();
                else
                {
                    StartInspecting();
                }
            }
            return true;
        }
        if (_overlay.Mode == InspectMode.Pick && e.Key == PhysicalKey.Escape)
        {
            if (e.Type == RawKeyEventType.Down) StopInspecting();
            return true;
        }
        return false;
    }

    static bool IsTogglePanelShortcut(in RawKeyEvent e)
    {
        if (e.Key != PhysicalKey.KeyI) return false;
        var m = e.Modifiers;
        bool ctrlShift = (m & (KeyModifiers.Control | KeyModifiers.Shift)) == (KeyModifiers.Control | KeyModifiers.Shift)
            && (m & (KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        bool metaAlt = (m & (KeyModifiers.Meta | KeyModifiers.Alt)) == (KeyModifiers.Meta | KeyModifiers.Alt)
            && (m & (KeyModifiers.Control | KeyModifiers.Shift)) == 0;
        bool metaShift = (m & (KeyModifiers.Meta | KeyModifiers.Shift)) == (KeyModifiers.Meta | KeyModifiers.Shift)
            && (m & (KeyModifiers.Control | KeyModifiers.Alt)) == 0;
        return ctrlShift || metaAlt || metaShift;
    }

    /// <summary><c>Alt+Shift+D</c>：浏览器把 <c>F12</c> / <c>Ctrl+Shift+I</c> 留给自己的开发者工具，页面里用这个组合开关面板。</summary>
    static bool IsAlternateTogglePanelShortcut(in RawKeyEvent e) =>
        e.Key == PhysicalKey.KeyD
        && (e.Modifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) == (KeyModifiers.Alt | KeyModifiers.Shift)
        && (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0;

    void OnOverlayModeChanged(InspectMode mode)
    {
        if (!_disposed) InspectModeChanged?.Invoke(mode);
    }

    void OnLayoutDomainEnabledChanged(bool _) => OnLayoutTrackingInputsChanged();

    void OnLayoutTrackingInputsChanged()
    {
        if (_disposed) return;
        var d = Target.Dispatcher ?? Agent.Options.Dispatcher;
        if (d is null || d.CheckAccess())
            SyncLayoutTracking();
        else
            d.Post(() =>
            {
                if (!_disposed) SyncLayoutTracking();
            });
    }

    void SyncLayoutTracking()
    {
        if (_disposed) return;
        bool layoutEnabled = Agent.Layout.IsEnabled;
        bool needTracks = layoutEnabled || _overlay.ShowOptions.LayoutGrids.Count > 0;
        _tree.SetLayoutTracking(layoutEnabled);
        _tree.SetUsedTracks(needTracks);
    }

    void OnCssDomainEnabledChanged(bool _)
    {
        if (_disposed) return;
        var d = Target.Dispatcher ?? Agent.Options.Dispatcher;
        if (d is null || d.CheckAccess())
            _styles.SetTrackComputedStyleChanges(Agent.Css.IsEnabled);
        else
            d.Post(() =>
            {
                if (!_disposed) _styles.SetTrackComputedStyleChanges(Agent.Css.IsEnabled);
            });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Agent.Css.EnabledChanged -= OnCssDomainEnabledChanged;
        Agent.Layout.EnabledChanged -= OnLayoutDomainEnabledChanged;
        _overlay.ModeChanged -= OnOverlayModeChanged;
        _overlay.ShowOptionsChanged -= OnLayoutTrackingInputsChanged;
        Agent.RemoveTarget(Target.Id);
        Target.Tree = null;
        Target.Styles = null;
        Target.Overlay = null;
        Target.Render = null;
        Target.Perf = null;
        Target.Resources = null;
        Target.Components = null;
        Target.HotReload = null;
        _overlay.Dispose();
        _styles.Dispose();
        _tree.Dispose();
        _render.Dispose();
        if (_hotReloadAttached)
        {
            _hotReloadAttached = false;
            HotReloadManager.Detach(_host.Root);
        }
        if (_classCandidates is not null) _host.Root.RemoveObserver(_classCandidates);
        if (_webSocket is { } ws)
        {
            _webSocket = null;
            try { ws.StopAsync().Wait(TimeSpan.FromMilliseconds(500)); }
            catch (Exception) { /* 关闭时忽略传输错误 */ }
            finally { ws.Dispose(); }
        }
        if (_ownsAgent) Agent.Dispose();
    }
}
