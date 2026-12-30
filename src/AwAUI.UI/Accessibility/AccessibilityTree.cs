using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using AwAUI.Platform;

namespace AwAUI.UI.Accessibility;

/// <summary>无障碍语义树裁剪开关（默认 <c>true</c>；不需要无障碍桥的嵌入式/极简 NativeAOT 发布可设为 <c>false</c>）。</summary>
public static class AccessibilityFeatures
{
    public const string SwitchName = "AwAUI.UI.Accessibility.Enabled";

    [FeatureSwitchDefinition(SwitchName)]
    public static bool IsEnabled { get; } =
        !AppContext.TryGetSwitch(SwitchName, out bool enabled) || enabled;
}

/// <summary>
/// 语义树（design/10）：按需从 <see cref="UIRoot"/> 的元素树构建，过滤装饰性盒子与
/// <c>aria-hidden</c>、<c>display: none</c> 子树以及 <c>visibility</c> 不为 visible 的元素，并把纯文本合并到最近的语义父节点。
/// <para>
/// 构建是惰性的：<see cref="UIRoot.Accessibility"/> 只创建对象；第一次读取 <see cref="Root"/> /
/// <see cref="Nodes"/> / 查询或连接平台桥时才遍历元素树。没有辅助技术访问时零遍历开销。
/// 元素树、焦点或布局发生变化会把树标脏并使 <see cref="Version"/> 前进，下一次读取时重建。
/// </para>
/// <para>只能在所属 <see cref="UIRoot"/> 的 UI 线程上使用。</para>
/// </summary>
public sealed partial class AccessibilityTree : ElementTreeObserver
{
    readonly UIRoot _root;
    readonly List<AccessibilityNode> _nodes = new();
    readonly Dictionary<string, AccessibilityNode> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<string, Element> _elementsById = new(StringComparer.Ordinal);

    AccessibilityNode? _rootNode;
    long _version = 1;
    int _buildCount;
    long _layoutRevision;
    bool _hoverChanged;
    bool _checkBoundsOnRead;
    bool _dirty = true;
    bool _building;
    AccessibilityBridge? _bridge;
    Func<AccessibilityActionRequest, bool>? _bridgeHandler;
    Func<AccessibilitySnapshot>? _bridgeSnapshotFactory;
    long _lastPushTicks;
    long _lastPushedVersion;
    int _rapidPushStreak;
    bool _pushPending;
    IDisposable? _scrollPushTimer;

    /// <summary>
    /// 有活动指针（拖动、触摸）时两次语义树推送之间的最小间隔。拖动期间每帧都会标脏，
    /// 而重建是 O(节点) 的；在这个窗口内合并更新，指针抬起后的第一帧立即补推。
    /// </summary>
    internal TimeSpan MinimumPushInterval { get; set; } = TimeSpan.FromMilliseconds(50);

    internal AccessibilityTree(UIRoot root)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        root.AddObserver(this);
        root.FocusManager.FocusChanged += _ => Invalidate();
        root.LayoutCompleted += OnLayoutCompleted;
        root.Input.ActivePointersChanged += OnActivePointersChanged;
    }

    /// <summary>语义树的根节点。读取时按需构建。</summary>
    public AccessibilityNode Root
    {
        get
        {
            EnsureBuilt();
            return _rootNode!;
        }
    }

    /// <summary>全部节点，按树序（根在前）。读取时按需构建。</summary>
    public IReadOnlyList<AccessibilityNode> Nodes
    {
        get
        {
            EnsureBuilt();
            return _nodes;
        }
    }

    /// <summary>当前版本；每次失效（元素树变化、焦点变化、布局完成）加一。</summary>
    public long Version => _version;

    /// <summary>已构建的次数。用于验证「未使用时不构建」。</summary>
    public int BuildCount => _buildCount;

    /// <summary>当前缓存是否与元素树一致（false 表示下一次读取会重建）。</summary>
    public bool IsBuilt => _rootNode is not null && !_dirty;

    /// <summary>已连接的平台无障碍桥；没有时为 null。</summary>
    public AccessibilityBridge? Bridge => _bridge;

    /// <summary>把树标脏并使 <see cref="Version"/> 前进；下一次读取时重建。</summary>
    public void Invalidate()
    {
        _dirty = true;
        _version++;
    }

    /// <summary>按标识查找节点；不存在时返回 null。</summary>
    public AccessibilityNode? FindById(string id)
    {
        if (id is null) return null;
        EnsureBuilt();
        return _byId.TryGetValue(id, out var node) ? node : null;
    }

    /// <summary>按 ARIA 角色名查找节点（大小写不敏感）。</summary>
    public IReadOnlyList<AccessibilityNode> FindByRole(string role)
    {
        if (string.IsNullOrEmpty(role)) return Array.Empty<AccessibilityNode>();
        EnsureBuilt();
        var result = new List<AccessibilityNode>();
        foreach (var node in _nodes)
            if (string.Equals(node.Role, role, StringComparison.OrdinalIgnoreCase)) result.Add(node);
        return result;
    }

    /// <summary>按可访问名称查找节点。</summary>
    public IReadOnlyList<AccessibilityNode> FindByName(string name, StringComparison comparison = StringComparison.Ordinal)
    {
        if (name is null) return Array.Empty<AccessibilityNode>();
        EnsureBuilt();
        var result = new List<AccessibilityNode>();
        foreach (var node in _nodes)
            if (string.Equals(node.Name, name, comparison)) result.Add(node);
        return result;
    }

    /// <summary>按名称查找第一个节点；不存在时返回 null。</summary>
    public AccessibilityNode? FindFirstByName(string name, StringComparison comparison = StringComparison.Ordinal)
    {
        if (name is null) return null;
        EnsureBuilt();
        foreach (var node in _nodes)
            if (string.Equals(node.Name, name, comparison)) return node;
        return null;
    }

    /// <summary>生成当前版本的平台无关快照（会按需构建）。</summary>
    public AccessibilitySnapshot CreateSnapshot()
    {
        EnsureBuilt();
        return BuildSnapshotCore();
    }

    /// <summary>
    /// 连接平台无障碍桥：立即推送一版快照，并在之后每帧布局完成时按需重建并推送；
    /// 辅助技术发起的 <see cref="AccessibilityBridge.ActionRequested"/> 转交给 <see cref="PerformAction"/>。
    /// 释放返回值以断开。桥未连接时树保持完全惰性。
    /// </summary>
    public IDisposable ConnectBridge(AccessibilityBridge bridge)
    {
        if (bridge is null) throw new ArgumentNullException(nameof(bridge));
        DisconnectBridge();
        _bridge = bridge;
        _bridgeHandler = request => PerformAction(request.NodeId, ToActionFlag(request.Action), request.Value);
        bridge.ActionHandler = _bridgeHandler;
        _bridgeSnapshotFactory = CreateBridgeSnapshot;
        bridge.SnapshotFactory = _bridgeSnapshotFactory;
        EnsureBuilt();
        PushSnapshot(bridge);
        _lastPushTicks = Stopwatch.GetTimestamp();
        return new BridgeConnection(this, bridge);
    }

    /// <summary>断开当前平台桥（若有）。</summary>
    public void DisconnectBridge()
    {
        if (_bridge is null) return;
        if (_bridgeHandler is not null && ReferenceEquals(_bridge.ActionHandler, _bridgeHandler))
            _bridge.ActionHandler = null;
        if (_bridgeSnapshotFactory is not null && ReferenceEquals(_bridge.SnapshotFactory, _bridgeSnapshotFactory))
            _bridge.SnapshotFactory = null;
        _bridge = null;
        _bridgeHandler = null;
        _bridgeSnapshotFactory = null;
    }

    /// <summary>按节点标识执行平台桥动作；节点不存在、动作不可用或处于禁用状态时返回 false。</summary>
    public bool PerformAction(string nodeId, AccessibilityActionKind action, string? value = null) =>
        PerformAction(nodeId, FromActionKind(action), value);

    /// <summary>按节点标识执行动作；节点不存在、动作不可用或处于禁用状态时返回 false。</summary>
    public bool PerformAction(string nodeId, AccessibilityAction action, string? value = null)
    {
        if (nodeId is null) return false;
        var node = FindById(nodeId);
        return node is not null && Perform(node, action, value);
    }

    void OnLayoutCompleted(UIRoot root)
    {
        if (_bridge is null)
        {
            // 滚动偏移、变换与布局几何可能改变边界与命中顺序；桥未连接时只标脏，保持惰性。
            Invalidate();
            return;
        }
        // 没有辅助技术客户端时不重建、不推送：保持脏标记，客户端接入时经 SnapshotFactory 按需补齐。
        // 这是拖动帧里最大的一笔开销（全树遍历 + 快照 + 桥更新）。
        if (!_bridge.NeedsUpdates)
        {
            // 暂停的是平台推送，公开查询仍需看到本帧应用的 :hover 样式与几何。
            _checkBoundsOnRead = true;
            return;
        }
        // 桥已连接：LayoutCompleted 每个渲染帧都会触发（滚动、动画），不能每帧全量重建并推送。
        // 元素树 / 焦点 / 选区变化已经把树标脏；否则只做一次无分配的边界比对，几何没变就什么都不做，
        // Version 因此保持不变，平台桥的「按 Version 增量」才成立。
        bool refresh = _dirty || _rootNode is null
            || _root.Selection.SelectionVersion != _selectionVersion || BoundsChanged();
        // 暂停期间查询可能已经重建了树，恢复推送时只需发送尚未推送的版本。
        if (!refresh && _version == _lastPushedVersion) return;
        // 拖动 / 触摸 / 滚动或持续高频更新期间每帧都会改变内容或边界：重建是 O(节点) 的，按最小间隔合并推送。
        // 单次离散更新立即推送；仅在连续 ≥2 次间隔小于 MinimumPushInterval 的持续变动（如动态仪表盘）时节流，
        // 指针抬起或静默后由定时器补推一次，最终状态不会丢。
        long now = Stopwatch.GetTimestamp();
        long minIntervalTicks = MinimumPushInterval > TimeSpan.Zero
            ? (long)(MinimumPushInterval.TotalSeconds * Stopwatch.Frequency)
            : 0;
        bool withinInterval = minIntervalTicks > 0 && _lastPushTicks != 0 && now - _lastPushTicks < minIntervalTicks;
        bool pureScroll = !_dirty && _root.Pipeline is RenderPipeline rp && rp.LastFrameScrolled;
        bool rapidBurst = _root.Clock is not null && _rapidPushStreak >= 2;
        if (withinInterval && (_root.Input.HasActivePointers || pureScroll || rapidBurst))
        {
            _pushPending = true;
            if (!_root.Input.HasActivePointers && _scrollPushTimer is null)
            {
                _scrollPushTimer = _root.Clock?.Schedule(MinimumPushInterval, () =>
                {
                    _scrollPushTimer = null;
                    _lastPushTicks = 0;
                    _rapidPushStreak = 0;
                    if (_pushPending && _bridge is { NeedsUpdates: true }) _root.RequestFrame();
                });
            }
            return;
        }
        _scrollPushTimer?.Dispose();
        _scrollPushTimer = null;
        _rapidPushStreak = withinInterval ? Math.Min(_rapidPushStreak + 1, 16) : 0;
        // 重复 ID 的原有行为是查找时返回第一个节点。不能靠 ID 还原这些节点的父子关系。
        if (refresh && pureScroll && _rootNode is not null && _nodes.Count == _byId.Count && _selectionVersion == _root.Selection.SelectionVersion
            && _layoutRevision == LayoutRevision && !StyleVisibilityChanged())
        {
            RefreshScrolledNodes();
        }
        else if (refresh)
        {
            Invalidate();
            EnsureBuilt();
        }
        PushSnapshot(_bridge);
        _lastPushTicks = now;
        _pushPending = false;
    }

    /// <summary>
    /// 指针全部抬起 / 取消时安排一次收尾更新：指针抬起不一定改变任何元素，不能只等下一帧的
    /// LayoutCompleted；但抬起同一次派发里还会更新悬停 / <c>:active</c>，所以要放到下一帧再构建。
    /// </summary>
    void OnActivePointersChanged()
    {
        if (!_pushPending || _bridge is null || _root.Input.HasActivePointers) return;
        if (!_bridge.NeedsUpdates)
        {
            _pushPending = false;
            return;
        }
        _lastPushTicks = 0;
        _rapidPushStreak = 0;
        _root.RequestFrame();
    }

    /// <summary>
    /// 客户端按需拉取最新快照。没有客户端期间布局几何可能变化过（滚动、动画），
    /// 先做一次便宜的边界比对再构建，保证拉到的数据是当前的。
    /// </summary>
    AccessibilitySnapshot CreateBridgeSnapshot()
    {
        _checkBoundsOnRead = true;
        EnsureBuilt();
        return BuildSnapshotCore(BridgeBoundsScale);
    }

    void PushSnapshot(AccessibilityBridge bridge)
    {
        var snapshot = BuildSnapshotCore(BridgeBoundsScale);
        bridge.Update(snapshot);
        _lastPushedVersion = snapshot.Version;
    }

    /// <summary>平台桥使用窗口客户区坐标：内容坐标乘以宿主的内容缩放。</summary>
    double BridgeBoundsScale => _root.Host?.ContentScale ?? 1.0;

    long LayoutRevision => (_root.Pipeline as RenderPipeline)?.LayoutRevision ?? 0;

    bool BoundsChanged()
    {
        _checkBoundsOnRead = false;
        _clipCache.Clear();
        // :hover 可以改变非语义祖先的布局（例如使其成为可滚动容器）。
        // 仅比较上次公开的节点会漏掉这类新增的语义节点。
        if (_hoverChanged && _layoutRevision != LayoutRevision) return true;
        _hoverChanged = false;
        const AccessibilityAction scrollPageMask = AccessibilityAction.ScrollForward | AccessibilityAction.ScrollBackward;
        foreach (var node in _nodes)
        {
            var bounds = node.Element.GetBoundingClientRect();
            if (node.Bounds != bounds) return true;
            // 祖先折叠、滚动范围或当前可见裁剪区域变化时，元素自身的边界可能不变
            ComputeVisibility(node.Element, bounds, out bool isOffscreen, out var visibleBounds);
            if (node.IsOffscreen != isOffscreen || node.VisibleBounds != visibleBounds) return true;
            var expectedScroll = isOffscreen || (node.State & AccessibilityState.Hidden) != 0
                ? AccessibilityAction.None
                : ComputeScrollPageActions(node.Element);
            if ((node.Actions & scrollPageMask) != expectedScroll) return true;
        }
        return StyleVisibilityChanged();
    }

    void EnsureBuilt()
    {
        if (!_dirty && _rootNode is not null)
        {
            // 只读文本选区不属于元素树变化：选区版本前进时同样需要重建（TextPattern 的起止）。
            if (_root.Selection.SelectionVersion == _selectionVersion
                && (!_checkBoundsOnRead || !BoundsChanged())) return;
            Invalidate();
        }
        if (_building) return; // 构建期间的通知不再递归构建
        _building = true;
        try
        {
            Rebuild();
        }
        finally
        {
            _building = false;
        }
    }

    internal bool Perform(AccessibilityNode node, AccessibilityAction action, string? value)
    {
        if (node is null || action == AccessibilityAction.None) return false;
        if ((action & (action - 1)) != 0) return false; // 一次一个动作
        if ((node.Actions & action) == 0) return false;

        var element = node.Element;
        if (!element.IsAttached) return false;
        bool disabled = (node.State & AccessibilityState.Disabled) != 0;

        switch (action)
        {
            case AccessibilityAction.Invoke:
            case AccessibilityAction.Toggle:
            case AccessibilityAction.Expand:
            case AccessibilityAction.Collapse:
                if (disabled) return false;
                return _root.Input.DispatchClick(element);

            case AccessibilityAction.Focus:
                return element.Focus();

            case AccessibilityAction.SetValue:
                if (disabled || element is not InputElement input || input.ReadOnly) return false;
                // 辅助技术的改写是用户编辑：派发 input（受控输入框据此更新状态），不能当作程序赋值静默改值
                _root.Input.ApplyAssistiveValue(input, value ?? "");
                return true;

            case AccessibilityAction.Increment:
            case AccessibilityAction.Decrement:
                if (disabled || !element.IsFocusable) return false;
                if (!element.IsFocused && !element.Focus()) return false;
                DispatchArrow(action == AccessibilityAction.Increment ? PhysicalKey.ArrowUp : PhysicalKey.ArrowDown);
                return true;

            case AccessibilityAction.ScrollIntoView:
                return ScrollIntoView(element);

            case AccessibilityAction.ScrollForward:
                return ScrollPage(element, forward: true);

            case AccessibilityAction.ScrollBackward:
                return ScrollPage(element, forward: false);
        }
        return false;
    }

    static bool ScrollPage(Element element, bool forward)
    {
        int axes = RenderPipeline.ScrollAxes(element);
        bool userX = (axes & RenderPipeline.UserScrollX) != 0;
        bool userY = (axes & RenderPipeline.UserScrollY) != 0;
        if ((!userX && !userY) || element._scroll is not { _hasMetrics: true } c) return false;

        const double pageRatio = 0.85;
        const double eps = 0.5;
        double x = c.OffsetX, y = c.OffsetY;

        if (userY && c.MaxOffsetY > eps)
        {
            double step = Math.Max(1.0, c._viewportH * pageRatio);
            double ny = forward ? Math.Min(c.MaxOffsetY, y + step) : Math.Max(0.0, y - step);
            if (Math.Abs(ny - y) > eps)
            {
                c.ScrollTo(x, ny);
                return true;
            }
        }
        if (userX && c.MaxOffsetX > eps)
        {
            double step = Math.Max(1.0, c._viewportW * pageRatio);
            double nx = forward ? Math.Min(c.MaxOffsetX, x + step) : Math.Max(0.0, x - step);
            if (Math.Abs(nx - x) > eps)
            {
                c.ScrollTo(nx, y);
                return true;
            }
        }
        return false;
    }

    void DispatchArrow(PhysicalKey key)
    {
        _root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, key, KeyModifiers.None, false, 0, TimeSpan.Zero));
        _root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Up, key, KeyModifiers.None, false, 0, TimeSpan.Zero));
    }

    /// <summary>沿全部滚动祖先滚动到可见；使用现有的 <see cref="ScrollController.ScrollIntoView"/>。</summary>
    bool ScrollIntoView(Element element)
    {
        bool any = false;
        int guard = 0;
        for (var e = element.Parent; e is not null && guard++ < 10_000; e = e.Parent)
        {
            if (e.Parent is null || RenderPipeline.ScrollAxes(e) != 0)
            {
                e.ScrollController.ScrollIntoView(element);
                any = true;
            }
        }
        return any;
    }

    // ------------------------------------------------------------ 观察者：任何元素变化都使语义树失效

    public override void OnChildInserted(Element parent, Element child) => Invalidate();
    public override void OnChildRemoved(Element parent, Element child) => Invalidate();
    public override void OnChildMoved(Element parent, Element child, Element? before) => Invalidate();
    public override void OnIdChanged(Element element, string? oldId) => Invalidate();
    public override void OnClassesChanged(Element element) => Invalidate();
    public override void OnAttributeChanged(Element element, string name, string? oldValue) => Invalidate();
    public override void OnInlineStyleChanged(Element element) => Invalidate();
    public override void OnPseudoStatesChanged(Element element, PseudoStates oldStates)
    {
        // 单独的悬停不是语义状态。等样式生效后再检查布局、可见性和边界。
        if ((oldStates ^ element.States) == PseudoStates.Hover && _root.Pipeline is RenderPipeline)
            _hoverChanged = true;
        else
            Invalidate();
    }
    public override void OnTextChanged(Element element) => Invalidate();
    public override void OnPropertyChanged(Element element, string name) => Invalidate();

    sealed class BridgeConnection : IDisposable
    {
        AccessibilityTree? _tree;
        readonly AccessibilityBridge _bridge;

        public BridgeConnection(AccessibilityTree tree, AccessibilityBridge bridge)
        {
            _tree = tree;
            _bridge = bridge;
        }

        public void Dispose()
        {
            var tree = _tree;
            if (tree is null) return;
            _tree = null;
            if (ReferenceEquals(tree._bridge, _bridge)) tree.DisconnectBridge();
        }
    }
}
