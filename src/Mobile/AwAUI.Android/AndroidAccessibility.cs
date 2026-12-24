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

    internal AccessibilitySnapshot? Snapshot => _snapshot;
    internal int AccessibilityFocusedVirtualId => _accessibilityFocusedVirtualId;

    internal void AttachHost(View host)
    {
        _host = host;
        _manager = host.Context?.GetSystemService(Context.AccessibilityService) as AccessibilityManager;
    }

    public override bool NeedsUpdates => _manager is null || _manager.IsEnabled;

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        bool versionChanged = snapshot.Version != _lastVersion || _snapshot is null;
        _snapshot = snapshot;
        _lastVersion = snapshot.Version;

        _seenIds.Clear();
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            _seenIds.Add(node.Id);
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

        if (versionChanged && _host is not null && (_manager?.IsEnabled ?? false))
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
        if (_manager is null || !_manager.IsEnabled || !_manager.IsTouchExplorationEnabled)
            return false;

        var snapshot = _snapshot ?? SnapshotFactory?.Invoke();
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
            return hitId != AccessibilityNodeProvider.HostViewId;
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
            if (node.IsOffscreen) continue;
            var b = node.Bounds;
            if (b.Width <= 0 || b.Height <= 0) continue;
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
        var snapshot = _bridge.Snapshot ?? _bridge.SnapshotFactory?.Invoke();
        if (snapshot is null) return null;

        if (virtualViewId == HostViewId)
        {
#pragma warning disable CA1422 // Obtain() 在部分 API 级别标记为过时，兼容性保留
            var rootInfo = AccessibilityNodeInfo.Obtain(_host);
#pragma warning restore CA1422
            if (rootInfo is null) return null;
            _host.OnInitializeAccessibilityNodeInfo(rootInfo);
            if (snapshot.RootId is not null)
                rootInfo.AddChild(_host, _bridge.GetOrCreateVirtualId(snapshot.RootId));
            return rootInfo;
        }

        if (!_bridge.TryGetNodeId(virtualViewId, out var nodeId) || nodeId is null)
            return null;
        var node = snapshot.Find(nodeId);
        if (node is null) return null;

#pragma warning disable CA1422
        var info = AccessibilityNodeInfo.Obtain(_host, virtualViewId);
#pragma warning restore CA1422
        if (info is null) return null;

        info.PackageName = _host.Context?.PackageName;
        info.ClassName = MobileAccessibilityMapping.MapAndroidClassName(node.Role);
        info.VisibleToUser = !node.IsOffscreen;

        bool editable = MobileAccessibilityMapping.IsEditable(node);
        bool checkable = MobileAccessibilityMapping.IsCheckable(node);
        bool clickable = MobileAccessibilityMapping.IsClickable(node);
        bool scrollable = MobileAccessibilityMapping.IsScrollable(node);
        bool focusable = MobileAccessibilityMapping.IsFocusable(node);
        bool disabled = MobileAccessibilityMapping.HasState(node, "disabled");
        bool checkedState = MobileAccessibilityMapping.HasState(node, "checked");
        bool selected = MobileAccessibilityMapping.HasState(node, "selected");
        bool focused = MobileAccessibilityMapping.HasState(node, "focused");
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
        info.Editable = editable && !disabled && !MobileAccessibilityMapping.HasState(node, "readonly");
        info.Scrollable = scrollable;
        info.Password = password;
        info.MultiLine = multiline;
        info.AccessibilityFocused = _bridge.AccessibilityFocusedVirtualId == virtualViewId;

        if (OperatingSystem.IsAndroidVersionAtLeast(28))
            info.Heading = MobileAccessibilityMapping.IsHeading(node);

        if (node.LiveRegion != AccessibilityPoliteness.Off)
        {
            info.LiveRegion = node.LiveRegion == AccessibilityPoliteness.Assertive
                ? AccessibilityLiveRegion.Assertive
                : AccessibilityLiveRegion.Polite;
        }

        if (editable)
        {
            info.Text = node.Text?.Value ?? node.Value;
            info.ContentDescription = node.Name;
            if (OperatingSystem.IsAndroidVersionAtLeast(26) && !string.IsNullOrEmpty(node.Description))
                info.HintText = node.Description;
            if (node.Text is { } textSnap)
                info.SetTextSelection(textSnap.SelectionStart, textSnap.SelectionEnd);
        }
        else
        {
            info.ContentDescription = node.Name ?? node.Description;
            info.Text = node.Value;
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

        double scale = AndroidInputMapping.NormalizeScale(_getRenderScale());
        int left = (int)Math.Floor(node.Bounds.X * scale);
        int top = (int)Math.Floor(node.Bounds.Y * scale);
        int right = (int)Math.Ceiling(node.Bounds.Right * scale);
        int bottom = (int)Math.Ceiling(node.Bounds.Bottom * scale);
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

        AddActions(info, node, clickable, focusable, focused, editable, scrollable, expanded, collapsed);
        return info;
    }

    public override AccessibilityNodeInfo? FindFocus(NodeFocus focus)
    {
        var snapshot = _bridge.Snapshot ?? _bridge.SnapshotFactory?.Invoke();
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
            return _host.PerformAccessibilityAction(action, arguments);

        if (!_bridge.TryGetNodeId(virtualViewId, out var nodeId) || nodeId is null)
            return false;

        var node = _bridge.Snapshot?.Find(nodeId);

        switch (action)
        {
            case AccessibilityAction.AccessibilityFocus:
                _bridge.SetAccessibilityFocus(virtualViewId, true);
                _bridge.RaiseAction(nodeId, AccessibilityActionKind.Focus);
                return true;

            case AccessibilityAction.ClearAccessibilityFocus:
                return _bridge.SetAccessibilityFocus(virtualViewId, false);

            case AccessibilityAction.Click:
                if (node is not null && MobileAccessibilityMapping.IsCheckable(node)
                    && MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Toggle))
                    return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Toggle);
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Invoke);

            case AccessibilityAction.Focus:
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Focus);

            case AccessibilityAction.SetText:
            {
                string? newText = arguments?.GetCharSequence(AccessibilityNodeInfo.ActionArgumentSetTextCharsequence)?.ToString() ?? string.Empty;
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.SetValue, newText);
            }

            case AccessibilityAction.ScrollForward:
                return _bridge.RaiseAction(nodeId, AccessibilityActionKind.Increment);

            case AccessibilityAction.ScrollBackward:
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
        bool clickable,
        bool focusable,
        bool focused,
        bool editable,
        bool scrollable,
        bool expanded,
        bool collapsed)
    {
        if (info.AccessibilityFocused)
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionClearAccessibilityFocus);
        else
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
        if (scrollable || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Increment))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionScrollForward);
        if (scrollable || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Decrement))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionScrollBackward);
        if (collapsed || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Expand))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionExpand);
        if (expanded || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Collapse))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionCollapse);
        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollIntoView))
            info.AddAction(AccessibilityNodeInfo.AccessibilityAction.ActionShowOnScreen);
    }
}
