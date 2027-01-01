using System;
using System.Collections.Generic;
using Android.Content;
using Android.OS;
using Android.Views;
using Android.Views.Accessibility;
using AwAUI.Mobile;
using AwAUI.Platform;
using AccessibilityAction = Android.Views.Accessibility.Action;
using AndroidRect = Android.Graphics.Rect;

namespace AwAUI.Android;

/// <summary>
/// Android 无障碍桥（<see cref="AccessibilityBridge"/>，design/24 §2.6）：
/// 将语义树快照映射为虚拟视图节点提供给 TalkBack，并把辅助技术动作回传给框架。
/// </summary>
public sealed class AndroidAccessibilityBridge : AccessibilityBridge
{
    readonly Dictionary<string, int> _idToVirtual = new(StringComparer.Ordinal);
    readonly Dictionary<int, string> _virtualToId = new();
    readonly Dictionary<string, AccessibilityNodeSnapshot> _nodesById = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _lastLiveAnnouncements = new(StringComparer.Ordinal);
    readonly HashSet<string> _seenIds = new(StringComparer.Ordinal);
    readonly List<string> _staleIds = new();
    int _nextVirtualId = 1;
    long _lastVersion = -1;
    int _accessibilityFocusedVirtualId = AccessibilityNodeProvider.HostViewId;
    int _hoveredVirtualId = AccessibilityNodeProvider.HostViewId;
    AccessibilitySnapshot? _snapshot;
    View? _host;
    AccessibilityManager? _manager;
    TouchExplorationListener? _touchExplorationListener;
    bool _touchExplorationEnabled;

    internal AccessibilitySnapshot? Snapshot => _snapshot;
    internal IReadOnlyDictionary<string, AccessibilityNodeSnapshot> NodesById => _nodesById;
    internal int AccessibilityFocusedVirtualId => _accessibilityFocusedVirtualId;

    internal AccessibilitySnapshot? EnsureSnapshot(bool refreshWhenPaused = false)
    {
        // 非读屏态（NeedsUpdates == false）暂停了逐帧主动推送；
        // 当长截屏 / UIAutomator / 外部辅助工具按需查询根节点或搜索时，实时拉取最新快照而不开启高频推送。
        if (_snapshot is not null && (!refreshWhenPaused || NeedsUpdates)) return _snapshot;
        var built = SnapshotFactory?.Invoke();
        if (built is not null) Update(built);
        return _snapshot;
    }

    internal bool TryFindNode(string nodeId, out AccessibilityNodeSnapshot? node) =>
        _nodesById.TryGetValue(nodeId, out node);

    internal void AttachHost(View host)
    {
        DetachHost();
        _host = host;
        _manager = host.Context?.GetSystemService(Context.AccessibilityService) as AccessibilityManager;
        if (_manager is not null)
        {
            _touchExplorationEnabled = _manager.IsTouchExplorationEnabled;
            _touchExplorationListener = new TouchExplorationListener(this);
            _manager.AddTouchExplorationStateChangeListener(_touchExplorationListener);
        }
        else
        {
            _touchExplorationEnabled = false;
        }
    }

    internal void DetachHost()
    {
        if (_manager is not null && _touchExplorationListener is not null)
        {
            try { _manager.RemoveTouchExplorationStateChangeListener(_touchExplorationListener); }
            catch { }
        }
        _touchExplorationListener?.Dispose();
        _touchExplorationListener = null;
        _touchExplorationEnabled = false;
        _host = null;
        _manager = null;
    }

    void OnTouchExplorationStateChanged(bool enabled)
    {
        _touchExplorationEnabled = enabled;
        if (!enabled)
        {
            _accessibilityFocusedVirtualId = AccessibilityNodeProvider.HostViewId;
            _hoveredVirtualId = AccessibilityNodeProvider.HostViewId;
        }
    }

    /// <summary>
    /// 仅在 TalkBack / 触摸浏览真正开启时主动跟随渲染帧推送语义树更新（与 iOS VoiceOver 语义一致）：
    /// 国产 ROM（如小米长截屏、密码填充等）会令 <c>AccessibilityManager.IsEnabled</c> 常驻为 true，
    /// 若据此推送会导致滚动每 50ms 重建整棵语义树并向系统发送 Binder 事件造成严重掉帧；
    /// 非读屏辅助工具实际拉取节点时仍可通过 <see cref="EnsureSnapshot"/> 按需获取最新快照。
    /// </summary>
    public override bool NeedsUpdates => _touchExplorationEnabled;

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        bool versionChanged = snapshot.Version != _lastVersion || _snapshot is null;
        _snapshot = snapshot;
        _lastVersion = snapshot.Version;

        _seenIds.Clear();
        _nodesById.Clear();
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            _seenIds.Add(node.Id);
            if (!_nodesById.ContainsKey(node.Id))
                _nodesById.Add(node.Id, node);
            GetOrCreateVirtualId(node.Id);
            CheckLiveRegionAnnouncement(node);
        }

        if (_idToVirtual.Count > _seenIds.Count)
        {
            _staleIds.Clear();
            foreach (var kv in _idToVirtual)
            {
                if (!_seenIds.Contains(kv.Key))
                    _staleIds.Add(kv.Key);
            }
            for (int i = 0; i < _staleIds.Count; i++)
            {
                string staleId = _staleIds[i];
                if (_idToVirtual.Remove(staleId, out int virtualId))
                {
                    _virtualToId.Remove(virtualId);
                    if (_accessibilityFocusedVirtualId == virtualId)
                        _accessibilityFocusedVirtualId = AccessibilityNodeProvider.HostViewId;
                    if (_hoveredVirtualId == virtualId)
                        _hoveredVirtualId = AccessibilityNodeProvider.HostViewId;
                }
            }
            _staleIds.Clear();
        }

        if (_lastLiveAnnouncements.Count > 0)
        {
            _staleIds.Clear();
            foreach (var key in _lastLiveAnnouncements.Keys)
            {
                if (!_seenIds.Contains(key))
                    _staleIds.Add(key);
            }
            for (int i = 0; i < _staleIds.Count; i++)
                _lastLiveAnnouncements.Remove(_staleIds[i]);
            _staleIds.Clear();
        }
        _seenIds.Clear();

        if (versionChanged && _host is not null && _touchExplorationEnabled)
            SendHostEvent(EventTypes.WindowContentChanged);
    }

    internal int GetOrCreateVirtualId(string nodeId)
    {
        if (_idToVirtual.TryGetValue(nodeId, out int id)) return id;
        id = _nextVirtualId++;
        _idToVirtual[nodeId] = id;
        _virtualToId[id] = nodeId;
        return id;
    }

    internal bool TryGetNodeId(int virtualViewId, out string? nodeId) =>
        _virtualToId.TryGetValue(virtualViewId, out nodeId);

    internal bool RaiseAction(string nodeId, AccessibilityActionKind action, string? value = null) =>
        RaiseActionRequested(new AccessibilityActionRequest(nodeId, action, value));

    internal bool SetAccessibilityFocus(int virtualViewId, bool focused)
    {
        if (focused)
        {
            if (_accessibilityFocusedVirtualId == virtualViewId) return false;
            _accessibilityFocusedVirtualId = virtualViewId;
            SendVirtualEvent(virtualViewId, EventTypes.ViewAccessibilityFocused);
            return true;
        }
        if (_accessibilityFocusedVirtualId != virtualViewId) return false;
        _accessibilityFocusedVirtualId = AccessibilityNodeProvider.HostViewId;
        SendVirtualEvent(virtualViewId, EventTypes.ViewAccessibilityFocusCleared);
        return true;
    }

    internal bool DispatchExploreByTouchHover(MotionEvent e, double density)
    {
        if (!_touchExplorationEnabled)
            return false;

        var snapshot = EnsureSnapshot();
        if (snapshot is null) return false;

        int action = (int)e.ActionMasked;
        if (action == AndroidInputMapping.ActionHoverExit)
        {
            UpdateHoveredVirtualView(AccessibilityNodeProvider.HostViewId);
            return true;
        }
        if (action is AndroidInputMapping.ActionHoverEnter or AndroidInputMapping.ActionHoverMove)
        {
            double scale = AndroidInputMapping.NormalizeScale(density);
            float x = (float)(e.GetX() / scale);
            float y = (float)(e.GetY() / scale);
            int hitId = HitTestVirtualView(snapshot, x, y);
            UpdateHoveredVirtualView(hitId);
            // 触摸浏览开启时始终消费 hover，防止未命中任何应用控件时回退到宿主 SurfaceView 触发无名整屏播报（#293）
            return true;
        }
        return false;
    }

    int HitTestVirtualView(AccessibilitySnapshot snapshot, float x, float y)
    {
        int bestId = AccessibilityNodeProvider.HostViewId;
        float bestArea = float.MaxValue;
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            if (!MobileAccessibilityMapping.IsVisibleToUser(node)) continue;
            if (!MobileAccessibilityMapping.IsImportantForAndroidAccessibility(node, selfVisible: true)) continue;
            var b = node.VisibleBounds ?? node.Bounds;
            if (!b.IsFinite || b.Width <= 0 || b.Height <= 0) continue;
            if (x < b.X || x > b.Right || y < b.Y || y > b.Bottom) continue;
            float area = b.Width * b.Height;
            if (area <= bestArea)
            {
                bestArea = area;
                bestId = GetOrCreateVirtualId(node.Id);
            }
        }
        return bestId;
    }

    void UpdateHoveredVirtualView(int nextId)
    {
        if (_hoveredVirtualId == nextId) return;
        int prev = _hoveredVirtualId;
        _hoveredVirtualId = nextId;
        if (nextId != AccessibilityNodeProvider.HostViewId)
            SendVirtualEvent(nextId, EventTypes.ViewHoverEnter);
        if (prev != AccessibilityNodeProvider.HostViewId)
            SendVirtualEvent(prev, EventTypes.ViewHoverExit);
    }

    void CheckLiveRegionAnnouncement(AccessibilityNodeSnapshot node)
    {
        string? announcement = MobileAccessibilityMapping.BuildLiveRegionAnnouncement(node);
        if (announcement is null) return;
        if (_lastLiveAnnouncements.TryGetValue(node.Id, out string? previous)
            && string.Equals(previous, announcement, StringComparison.Ordinal))
        {
            return;
        }
        _lastLiveAnnouncements[node.Id] = announcement;
        if (_host is not null && (_manager?.IsEnabled ?? false))
        {
#pragma warning disable CA1422 // AnnounceForAccessibility 兼容全 API 级别
            _host.AnnounceForAccessibility(announcement);
#pragma warning restore CA1422
        }
    }

    void SendHostEvent(EventTypes eventType)
    {
        if (_host is null) return;
        _host.SendAccessibilityEvent(eventType);
    }

    void SendVirtualEvent(int virtualViewId, EventTypes eventType)
    {
        if (_host?.Parent is not IViewParent parent) return;
#pragma warning disable CA1422 // AccessibilityEvent.Obtain 兼容低 API 级别
        using var ev = AccessibilityEvent.Obtain(eventType);
#pragma warning restore CA1422
        if (ev is null) return;
        ev.PackageName = _host.Context?.PackageName;
        ev.SetSource(_host, virtualViewId);
        parent.RequestSendAccessibilityEvent(_host, ev);
    }

    sealed class TouchExplorationListener : Java.Lang.Object, AccessibilityManager.ITouchExplorationStateChangeListener
    {
        readonly AndroidAccessibilityBridge _owner;
        public TouchExplorationListener(AndroidAccessibilityBridge owner) => _owner = owner;
        public void OnTouchExplorationStateChanged(bool enabled) => _owner.OnTouchExplorationStateChanged(enabled);
    }
}

/// <summary>把 <see cref="AndroidAccessibilityBridge"/> 暴露给 Android TalkBack 的 <see cref="AccessibilityNodeProvider"/>。</summary>
internal sealed class AwAUIAccessibilityNodeProvider : AccessibilityNodeProvider
{
    readonly View _host;
    readonly AndroidAccessibilityBridge _bridge;
    readonly Func<double> _getRenderScale;
    readonly int[] _hostLocation = new int[2];

    public AwAUIAccessibilityNodeProvider(View host, AndroidAccessibilityBridge bridge, Func<double> getRenderScale)
    {
        _host = host;
        _bridge = bridge;
        _getRenderScale = getRenderScale;
    }

    public override AccessibilityNodeInfo? CreateAccessibilityNodeInfo(int virtualViewId)
    {
        var snapshot = _bridge.EnsureSnapshot(refreshWhenPaused: virtualViewId == HostViewId);
        if (snapshot is null) return null;

        if (virtualViewId == HostViewId)
        {
#pragma warning disable CA1422 // Obtain() 在部分 API 级别标记为过时，兼容性保留
            var rootInfo = AccessibilityNodeInfo.Obtain(_host);
#pragma warning restore CA1422
            if (rootInfo is null) return null;
            _host.OnInitializeAccessibilityNodeInfo(rootInfo);
            // SurfaceView 为硬件键盘与 IME 保留 View.Focusable=true，但作为无障碍宿主不应可聚焦或拦截 TalkBack 探索（#293）。
            rootInfo.Focusable = false;
            rootInfo.Focused = false;
            rootInfo.Clickable = false;
            rootInfo.LongClickable = false;
            rootInfo.Checkable = false;
            rootInfo.AccessibilityFocused = false;
            rootInfo.ContentDescription = null;
            if (OperatingSystem.IsAndroidVersionAtLeast(24))
                rootInfo.ImportantForAccessibility = true; // Keep virtual descendants discoverable without focusing the host.
            if (OperatingSystem.IsAndroidVersionAtLeast(28))
                rootInfo.ScreenReaderFocusable = false;
            rootInfo.RemoveAction(AccessibilityNodeInfo.AccessibilityAction.ActionFocus);
            rootInfo.RemoveAction(AccessibilityNodeInfo.AccessibilityAction.ActionClearFocus);
            rootInfo.RemoveAction(AccessibilityNodeInfo.AccessibilityAction.ActionAccessibilityFocus);
            rootInfo.RemoveAction(AccessibilityNodeInfo.AccessibilityAction.ActionClearAccessibilityFocus);
            if (snapshot.RootId is not null)
                rootInfo.AddChild(_host, _bridge.GetOrCreateVirtualId(snapshot.RootId));
            return rootInfo;
        }

        if (!_bridge.TryGetNodeId(virtualViewId, out var nodeId) || nodeId is null)
            return null;
        if (!_bridge.TryFindNode(nodeId, out var node) || node is null)
            return null;

#pragma warning disable CA1422
        var info = AccessibilityNodeInfo.Obtain(_host, virtualViewId);
#pragma warning restore CA1422
        if (info is null) return null;

        double scale = AndroidInputMapping.NormalizeScale(_getRenderScale());
        var hostClientBounds = _host.Width > 0 && _host.Height > 0
            ? new Rect(0, 0, (float)(_host.Width / scale), (float)(_host.Height / scale))
            : default;
        bool visibleToUser = MobileAccessibilityMapping.TryResolveVisibleBounds(
            _bridge.NodesById, node, hostClientBounds, out var resolvedBounds, out bool selfVisible);

        info.PackageName = _host.Context?.PackageName;
        info.ClassName = MobileAccessibilityMapping.MapAndroidClassName(node.Role);
        info.VisibleToUser = visibleToUser;

        bool editable = MobileAccessibilityMapping.IsEditable(node);
        bool checkable = MobileAccessibilityMapping.IsCheckable(node);
        bool clickable = selfVisible && MobileAccessibilityMapping.IsClickable(node);
        bool scrollable = selfVisible && MobileAccessibilityMapping.IsScrollable(node);
        bool focusable = selfVisible && MobileAccessibilityMapping.IsFocusable(node);
        bool important = MobileAccessibilityMapping.IsImportantForAndroidAccessibility(node, selfVisible);
        bool disabled = MobileAccessibilityMapping.HasState(node, "disabled");
        bool checkedState = MobileAccessibilityMapping.HasState(node, "checked");
        bool selected = MobileAccessibilityMapping.HasState(node, "selected");
        bool focused = selfVisible && MobileAccessibilityMapping.HasState(node, "focused");
        bool password = MobileAccessibilityMapping.HasState(node, "password");
        bool multiline = MobileAccessibilityMapping.HasState(node, "multiline");
        bool expanded = MobileAccessibilityMapping.HasState(node, "expanded");
        bool collapsed = MobileAccessibilityMapping.HasState(node, "collapsed");

        info.Enabled = !disabled;
        info.Clickable = clickable;
        info.Checkable = checkable;
#pragma warning disable CA1422 // API < 36 兼容布尔 Checked（API 36 起使用三态 Checked）
        info.Checked = checkedState;
#pragma warning restore CA1422
        info.Selected = selected;
        info.Focusable = focusable;
        info.Focused = focused;
        info.Editable = selfVisible && editable && !disabled && !MobileAccessibilityMapping.HasState(node, "readonly");
        info.Scrollable = scrollable;
        info.Password = password;
        info.MultiLine = multiline;
        info.AccessibilityFocused = important && _bridge.AccessibilityFocusedVirtualId == virtualViewId;

        if (OperatingSystem.IsAndroidVersionAtLeast(24))
            info.ImportantForAccessibility = important;
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            info.Heading = MobileAccessibilityMapping.IsHeading(node);
            if (!important) info.ScreenReaderFocusable = false;
        }

        if (node.LiveRegion != AccessibilityPoliteness.Off)
        {
            info.LiveRegion = node.LiveRegion == AccessibilityPoliteness.Assertive
                ? AccessibilityLiveRegion.Assertive
                : AccessibilityLiveRegion.Polite;
        }

        MobileAccessibilityMapping.ResolveAndroidTextAndDescription(node, editable, out string? nodeText, out string? nodeDesc);
        info.Text = nodeText;
        info.ContentDescription = nodeDesc;
        if (editable)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(26) && !string.IsNullOrEmpty(node.Description))
                info.HintText = node.Description;
            if (node.Text is { } textSnap)
                info.SetTextSelection(textSnap.SelectionStart, textSnap.SelectionEnd);
        }

        if (node.PosInSet is { } posInSet && posInSet > 0)
        {
#pragma warning disable CA1422 // CollectionItemInfo.Obtain 兼容低 API 级别
            using var itemInfo = AccessibilityNodeInfo.CollectionItemInfo.Obtain(
                posInSet - 1, 1, 0, 1, false, selected);
#pragma warning restore CA1422
            if (itemInfo is not null)
                info.SetCollectionItemInfo(itemInfo);
        }

        var bounds = visibleToUser ? resolvedBounds : (node.Bounds.IsFinite ? node.Bounds : Rect.Empty);
        int left = (int)Math.Floor(bounds.X * scale);
        int top = (int)Math.Floor(bounds.Y * scale);
        int right = (int)Math.Ceiling(bounds.Right * scale);
        int bottom = (int)Math.Ceiling(bounds.Bottom * scale);
        using var boundsInParent = new AndroidRect(left, top, right, bottom);
#pragma warning disable CA1422
        info.SetBoundsInParent(boundsInParent);
#pragma warning restore CA1422

        _host.GetLocationOnScreen(_hostLocation);
        using var boundsInScreen = new AndroidRect(
            left + _hostLocation[0],
            top + _hostLocation[1],
            right + _hostLocation[0],
            bottom + _hostLocation[1]);
        info.SetBoundsInScreen(boundsInScreen);

        if (node.ParentId is not null)
            info.SetParent(_host, _bridge.GetOrCreateVirtualId(node.ParentId));
        else
            info.SetParent(_host);

        for (int i = 0; i < node.ChildIds.Count; i++)
            info.AddChild(_host, _bridge.GetOrCreateVirtualId(node.ChildIds[i]));

        AddActions(info, node, selfVisible, important, clickable, focusable, focused, editable, expanded, collapsed);
        return info;
    }

    public override IList<AccessibilityNodeInfo> FindAccessibilityNodeInfosByText(string? text, int virtualViewId)
    {
        var results = new List<AccessibilityNodeInfo>();
        var snapshot = _bridge.EnsureSnapshot(refreshWhenPaused: true);
        if (snapshot is null) return results;
        string? root = snapshot.RootId;
        if (virtualViewId != HostViewId && !_bridge.TryGetNodeId(virtualViewId, out root)) return results;
        foreach (string id in MobileAccessibilityMapping.FindAndroidNodesByText(_bridge.NodesById, root, text))
        {
            if (CreateAccessibilityNodeInfo(_bridge.GetOrCreateVirtualId(id)) is { } info)
                results.Add(info);
        }
        return results;
    }

    public override AccessibilityNodeInfo? FindFocus(NodeFocus focus)
    {
        var snapshot = _bridge.EnsureSnapshot(refreshWhenPaused: true);
        if (snapshot is null) return null;

        if (focus == NodeFocus.Accessibility)
        {
            int focusedId = _bridge.AccessibilityFocusedVirtualId;
            return focusedId == HostViewId ? null : CreateAccessibilityNodeInfo(focusedId);
        }

        if (focus == NodeFocus.Input)
        {
            for (int i = 0; i < snapshot.Nodes.Count; i++)
            {
                var node = snapshot.Nodes[i];
                if (MobileAccessibilityMapping.HasState(node, "focused"))
                    return CreateAccessibilityNodeInfo(_bridge.GetOrCreateVirtualId(node.Id));
            }
        }
        return null;
    }

    public override bool PerformAction(int virtualViewId, AccessibilityAction action, Bundle? arguments)
    {
        if (virtualViewId == HostViewId)
        {
            if (action is AccessibilityAction.Focus
                or AccessibilityAction.ClearFocus
                or AccessibilityAction.AccessibilityFocus
                or AccessibilityAction.ClearAccessibilityFocus)
                return false;
            return _host.PerformAccessibilityAction(action, arguments);
        }

        if (!_bridge.TryGetNodeId(virtualViewId, out var nodeId) || nodeId is null)
            return false;

        _bridge.EnsureSnapshot();
        _bridge.TryFindNode(nodeId, out var node);

        switch (action)
        {
            case AccessibilityAction.AccessibilityFocus:
                if (node is null || node.IsOffscreen || MobileAccessibilityMapping.HasState(node, "hidden"))
                    return false;
                if (!MobileAccessibilityMapping.IsImportantForAndroidAccessibility(node, selfVisible: true))
                    return false;
                if (!MobileAccessibilityMapping.IsVisibleToUser(node))
                {
                    if (MobileAccessibilityMapping.CanShowOnScreen(node))
                        _bridge.RaiseAction(nodeId, AccessibilityActionKind.ScrollIntoView);
                    else
                        return false;
                }
                _bridge.SetAccessibilityFocus(virtualViewId, true);
                _bridge.RaiseAction(nodeId, AccessibilityActionKind.Focus);
                return true;

            case AccessibilityAction.ClearAccessibilityFocus:
                return _bridge.SetAccessibilityFocus(virtualViewId, false);

            case AccessibilityAction.Click:
                if (node is null || !MobileAccessibilityMapping.IsVisibleToUser(node))
                    return false;
                if (MobileAccessibilityMapping.IsCheckable(node)
                    && MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Toggle))
                    return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Toggle);
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Invoke);

            case AccessibilityAction.Focus:
                if (node is null || !MobileAccessibilityMapping.IsVisibleToUser(node))
                    return false;
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Focus);

            case AccessibilityAction.SetText:
            {
                if (node is null || !MobileAccessibilityMapping.IsVisibleToUser(node))
                    return false;
                string? newText = arguments?.GetCharSequence(AccessibilityNodeInfo.ActionArgumentSetTextCharsequence)?.ToString() ?? string.Empty;
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.SetValue, newText);
            }

            case AccessibilityAction.ScrollForward:
                if (node is not null && MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollForward))
                    return _bridge.RaiseAction(nodeId, AccessibilityActionKind.ScrollForward);
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Increment);

            case AccessibilityAction.ScrollBackward:
                if (node is not null && MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollBackward))
                    return _bridge.RaiseAction(nodeId, AccessibilityActionKind.ScrollBackward);
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Decrement);

            case AccessibilityAction.Expand:
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Expand);

            case AccessibilityAction.Collapse:
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Collapse);

            default:
                if (AccessibilityNodeInfo.AccessibilityAction.ActionShowOnScreen is { } showAction
                    && (int)action == showAction.Id)
                    return _bridge.RaiseAction(nodeId, AccessibilityActionKind.ScrollIntoView);
                return false;
        }
    }

    static void AddActions(
        AccessibilityNodeInfo info,
        AccessibilityNodeSnapshot node,
        bool selfVisible,
        bool important,
        bool clickable,
        bool focusable,
        bool focused,
        bool editable,
        bool expanded,
        bool collapsed)
    {
        if (info.AccessibilityFocused)
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionClearAccessibilityFocus);
        else if (selfVisible && important)
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionAccessibilityFocus);

        if (clickable)
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionClick);
        if (focusable)
        {
            info.AddAction(focused
                ? AccessibilityNodeInfo.AccessibilityAction.ActionClearFocus
                : AccessibilityNodeInfo.AccessibilityAction.ActionFocus);
        }
        if (editable && info.Editable)
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionSetText);
        if (selfVisible && (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollForward)
            || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Increment)))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionScrollForward);
        if (selfVisible && (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollBackward)
            || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Decrement)))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionScrollBackward);
        if (selfVisible && (collapsed || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Expand)))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionExpand);
        if (selfVisible && (expanded || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Collapse)))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionCollapse);
        if (MobileAccessibilityMapping.CanShowOnScreen(node))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionShowOnScreen);
    }
}
