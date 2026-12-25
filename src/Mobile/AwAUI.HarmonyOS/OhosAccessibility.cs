using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>映射给 OpenHarmony <c>ArkUI_AccessibilityElementInfo</c> 的无障碍节点描述。</summary>
public sealed class OhosAccessibilityNodeInfo
{
    public OhosAccessibilityNodeInfo(
        long elementId,
        long parentElementId,
        string nodeId,
        string componentType,
        string? name,
        string? value,
        string? description,
        Rect boundsDip,
        bool isEnabled,
        bool isFocusable,
        bool isFocused,
        bool isCheckable,
        bool isChecked,
        bool isSelected,
        bool isPassword,
        bool isClickable,
        bool isScrollable,
        bool isEditable,
        bool isHeading,
        IReadOnlyList<long> childElementIds)
    {
        ElementId = elementId;
        ParentElementId = parentElementId;
        NodeId = nodeId;
        ComponentType = componentType;
        Name = name;
        Value = value;
        Description = description;
        BoundsDip = boundsDip;
        IsEnabled = isEnabled;
        IsFocusable = isFocusable;
        IsFocused = isFocused;
        IsCheckable = isCheckable;
        IsChecked = isChecked;
        IsSelected = isSelected;
        IsPassword = isPassword;
        IsClickable = isClickable;
        IsScrollable = isScrollable;
        IsEditable = isEditable;
        IsHeading = isHeading;
        ChildElementIds = childElementIds;
    }

    public long ElementId { get; }
    public long ParentElementId { get; }
    public string NodeId { get; }
    public string ComponentType { get; }
    public string? Name { get; }
    public string? Value { get; }
    public string? Description { get; }
    public Rect BoundsDip { get; }
    public bool IsEnabled { get; }
    public bool IsFocusable { get; }
    public bool IsFocused { get; }
    public bool IsCheckable { get; }
    public bool IsChecked { get; }
    public bool IsSelected { get; }
    public bool IsPassword { get; }
    public bool IsClickable { get; }
    public bool IsScrollable { get; }
    public bool IsEditable { get; }
    public bool IsHeading { get; }
    public IReadOnlyList<long> ChildElementIds { get; }
}

/// <summary>
/// HarmonyOS 无障碍桥（<see cref="AccessibilityBridge"/>）：
/// 把 AwAUI 语义树快照映射为 OpenHarmony <c>ArkUI_AccessibilityProvider</c> 所需的稳定 <c>elementId</c> 树、
/// 坐标命中查询、LiveRegion 屏幕朗读播报，并把辅助技术动作回传到框架。
/// </summary>
public sealed class OhosAccessibilityBridge : AccessibilityBridge
{
    /// <summary>OpenHarmony 根元素 ID 约定（0 为宿主根）。</summary>
    public const long RootElementId = 0;

    readonly OhosHostBridge _hostBridge;
    readonly Dictionary<string, long> _idToElement = new(StringComparer.Ordinal);
    readonly Dictionary<long, string> _elementToId = new();
    readonly Dictionary<string, string> _lastLiveAnnouncements = new(StringComparer.Ordinal);
    long _nextElementId = 1;
    long _lastVersion = -1;
    long _accessibilityFocusedElementId = -1;
    bool _isAccessibilityEnabled;
    AccessibilitySnapshot? _snapshot;

    internal OhosAccessibilityBridge(OhosHostBridge hostBridge)
    {
        _hostBridge = hostBridge ?? throw new ArgumentNullException(nameof(hostBridge));
    }

    /// <summary>当前无障碍快照。</summary>
    public AccessibilitySnapshot? Snapshot => _snapshot;

    /// <summary>当前获得屏幕朗读焦点的元素 ID；无焦点时为 -1。</summary>
    public long AccessibilityFocusedElementId => _accessibilityFocusedElementId;

    /// <summary>由宿主根据系统屏幕朗读开关更新，决定框架是否持续构建无障碍快照。</summary>
    public bool IsAccessibilityEnabled
    {
        get => _isAccessibilityEnabled;
        set => _isAccessibilityEnabled = value;
    }

    public override bool NeedsUpdates => _isAccessibilityEnabled;

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        bool versionChanged = snapshot.Version != _lastVersion || _snapshot is null;
        _snapshot = snapshot;
        _lastVersion = snapshot.Version;

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            GetOrCreateElementId(node.Id);
            CheckLiveRegionAnnouncement(node);
        }

        // Prevent unbounded dictionary growth across dynamic view / tab transitions
        if (_idToElement.Count > Math.Max(256, snapshot.Nodes.Count * 2))
            PruneStaleElementIds(snapshot);

        if (versionChanged)
            _hostBridge.NotifyAccessibilityTreeChanged();
    }

    void PruneStaleElementIds(AccessibilitySnapshot snapshot)
    {
        var liveIds = new HashSet<string>(snapshot.Nodes.Count, StringComparer.Ordinal);
        for (int i = 0; i < snapshot.Nodes.Count; i++)
            liveIds.Add(snapshot.Nodes[i].Id);

        List<string>? stale = null;
        foreach (var kv in _idToElement)
        {
            if (!liveIds.Contains(kv.Key))
                (stale ??= new List<string>()).Add(kv.Key);
        }

        if (stale is null) return;
        for (int i = 0; i < stale.Count; i++)
        {
            string nodeId = stale[i];
            if (_idToElement.Remove(nodeId, out long elemId))
                _elementToId.Remove(elemId);
            _lastLiveAnnouncements.Remove(nodeId);
        }
    }

    AccessibilitySnapshot? EnsureSnapshotForQuery()
    {
        if (!_isAccessibilityEnabled)
            _isAccessibilityEnabled = true;
        if (_snapshot is not null)
            return _snapshot;
        var built = SnapshotFactory?.Invoke();
        if (built is not null)
            Update(built);
        return _snapshot;
    }

    public long GetOrCreateElementId(string nodeId)
    {
        if (_idToElement.TryGetValue(nodeId, out long id)) return id;
        id = _nextElementId++;
        _idToElement[nodeId] = id;
        _elementToId[id] = nodeId;
        return id;
    }

    public bool TryGetNodeId(long elementId, out string? nodeId) =>
        _elementToId.TryGetValue(elementId, out nodeId);

    /// <summary>按元素 ID 查询节点信息（供 NDK <c>FindAccessibilityNodeInfosById</c> 回调使用）。</summary>
    public OhosAccessibilityNodeInfo? FindNodeByElementId(long elementId)
    {
        var snapshot = EnsureSnapshotForQuery();
        if (snapshot is null) return null;

        if (elementId == RootElementId)
        {
            var roots = new List<long>();
            for (int i = 0; i < snapshot.Nodes.Count; i++)
            {
                if (snapshot.Nodes[i].ParentId is null)
                    roots.Add(GetOrCreateElementId(snapshot.Nodes[i].Id));
            }
            return new OhosAccessibilityNodeInfo(
                RootElementId, -1, string.Empty, "XComponent", null, null, null,
                default, true, false, false, false, false, false, false, false, false, false, false, roots);
        }

        if (!_elementToId.TryGetValue(elementId, out string? nodeId))
            return null;

        var node = snapshot.Find(nodeId);
        if (node is null) return null;

        long parentId = node.ParentId is not null && _idToElement.TryGetValue(node.ParentId, out long pid)
            ? pid
            : RootElementId;

        var childIds = new List<long>(node.ChildIds.Count);
        for (int i = 0; i < node.ChildIds.Count; i++)
            childIds.Add(GetOrCreateElementId(node.ChildIds[i]));

        string role = node.Role ?? string.Empty;
        bool isHidden = HasState(node.States, "hidden");
        bool isVisible = !node.IsOffscreen && !isHidden
            && (node.VisibleBounds is not { } vb || (vb.IsFinite && vb.Width > 0 && vb.Height > 0));
        bool isDisabled = HasState(node.States, "disabled");
        bool isFocusable = isVisible && !isDisabled && (HasState(node.States, "focusable") || HasState(node.States, "focused")
            || HasAction(node.Actions, AccessibilityActionKind.Focus));
        bool isFocused = isVisible && (HasState(node.States, "focused") || _accessibilityFocusedElementId == elementId);
        bool isChecked = HasState(node.States, "checked") || HasState(node.States, "mixed");
        bool isSelected = HasState(node.States, "selected");
        bool isPassword = HasState(node.States, "password");
        bool isCheckable = isChecked
            || role.Equals("checkbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("radio", StringComparison.OrdinalIgnoreCase)
            || role.Equals("switch", StringComparison.OrdinalIgnoreCase);
        bool isEditable = isVisible && !isDisabled && (node.Text is not null
            || role.Equals("textbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("searchbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("spinbutton", StringComparison.OrdinalIgnoreCase));
        bool isClickable = isVisible && !isDisabled && (HasAction(node.Actions, AccessibilityActionKind.Invoke)
            || HasAction(node.Actions, AccessibilityActionKind.Toggle)
            || role.Equals("button", StringComparison.OrdinalIgnoreCase)
            || role.Equals("link", StringComparison.OrdinalIgnoreCase)
            || role.Equals("tab", StringComparison.OrdinalIgnoreCase)
            || isCheckable);
        bool isScrollable = isVisible && (HasAction(node.Actions, AccessibilityActionKind.ScrollForward)
            || HasAction(node.Actions, AccessibilityActionKind.ScrollBackward)
            || role.Equals("list", StringComparison.OrdinalIgnoreCase)
            || role.Equals("listbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("scrollview", StringComparison.OrdinalIgnoreCase));
        bool isHeading = node.HeadingLevel.HasValue || role.Equals("heading", StringComparison.OrdinalIgnoreCase);
        var bounds = isVisible && node.VisibleBounds is { IsFinite: true, Width: > 0, Height: > 0 } visBounds
            ? visBounds
            : node.Bounds;

        return new OhosAccessibilityNodeInfo(
            elementId,
            parentId,
            node.Id,
            MapComponentType(role),
            node.Name,
            node.Value,
            node.Description,
            bounds,
            isEnabled: !isDisabled,
            isFocusable: isFocusable,
            isFocused: isFocused,
            isCheckable: isCheckable,
            isChecked: isChecked,
            isSelected: isSelected,
            isPassword: isPassword,
            isClickable: isClickable,
            isScrollable: isScrollable,
            isEditable: isEditable,
            isHeading: isHeading,
            childElementIds: childIds);
    }

    /// <summary>按逻辑像素坐标命中最小包围盒的无障碍元素（触摸探索模式）。</summary>
    public long HitTestElementId(float logicalX, float logicalY)
    {
        var snapshot = EnsureSnapshotForQuery();
        if (snapshot is null) return RootElementId;

        long bestId = RootElementId;
        float bestArea = float.MaxValue;
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            if (node.IsOffscreen || HasState(node.States, "hidden")) continue;
            var b = node.VisibleBounds ?? node.Bounds;
            if (!b.IsFinite || b.Width <= 0 || b.Height <= 0) continue;
            if (logicalX < b.X || logicalX > b.Right || logicalY < b.Y || logicalY > b.Bottom) continue;
            float area = b.Width * b.Height;
            if (area <= bestArea)
            {
                bestArea = area;
                bestId = GetOrCreateElementId(node.Id);
            }
        }
        return bestId;
    }

    /// <summary>设置屏幕朗读焦点元素 ID（传负值等价于清除）。</summary>
    public void SetAccessibilityFocus(long elementId)
    {
        _accessibilityFocusedElementId = elementId >= 0 ? elementId : -1;
    }

    /// <summary>清除当前屏幕朗读焦点。</summary>
    public void ClearAccessibilityFocus()
    {
        _accessibilityFocusedElementId = -1;
    }

    /// <summary>设置或清除屏幕朗读焦点。</summary>
    public bool SetAccessibilityFocus(long elementId, bool focused)
    {
        if (focused)
        {
            if (_accessibilityFocusedElementId == elementId) return false;
            _accessibilityFocusedElementId = elementId;
            return true;
        }
        if (_accessibilityFocusedElementId != elementId) return false;
        _accessibilityFocusedElementId = -1;
        return true;
    }

    /// <summary>在指定子树中按文本不区分大小写模糊查找匹配 <c>Name</c>/<c>Value</c>/<c>Description</c> 的无障碍节点（DFS 序）。</summary>
    public IReadOnlyList<OhosAccessibilityNodeInfo> FindNodesByText(long rootElementId, string text)
    {
        if (string.IsNullOrEmpty(text))
            return Array.Empty<OhosAccessibilityNodeInfo>();

        var snapshot = EnsureSnapshotForQuery();
        if (snapshot is null || snapshot.Nodes.Count == 0)
            return Array.Empty<OhosAccessibilityNodeInfo>();

        var results = new List<OhosAccessibilityNodeInfo>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        if (rootElementId == RootElementId)
        {
            for (int i = 0; i < snapshot.Nodes.Count; i++)
            {
                if (snapshot.Nodes[i].ParentId is null)
                    CollectMatchingNodesDfs(snapshot, snapshot.Nodes[i], text, visited, results);
            }
            for (int i = 0; i < snapshot.Nodes.Count; i++)
                CollectMatchingNodesDfs(snapshot, snapshot.Nodes[i], text, visited, results);
        }
        else if (_elementToId.TryGetValue(rootElementId, out string? rootNodeId))
        {
            var rootNode = snapshot.Find(rootNodeId);
            if (rootNode is not null)
                CollectMatchingNodesDfs(snapshot, rootNode, text, visited, results);
        }

        return results;
    }

    /// <summary>查询当前获得焦点的节点：<paramref name="accessibilityFocus"/> 为 true 时返回屏幕朗读焦点节点，否则返回输入焦点节点。</summary>
    public OhosAccessibilityNodeInfo? FindFocusedNode(bool accessibilityFocus)
    {
        var snapshot = EnsureSnapshotForQuery();
        if (snapshot is null) return null;

        if (accessibilityFocus)
        {
            if (_accessibilityFocusedElementId < 0) return null;
            return FindNodeByElementId(_accessibilityFocusedElementId);
        }

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            if (HasState(node.States, "focused"))
                return FindNodeByElementId(GetOrCreateElementId(node.Id));
        }

        return null;
    }

    /// <summary>
    /// 按方向查找下一个可聚焦且启用的无障碍节点：
    /// 1 = Forward/Next，2 = Backward/Previous，3 = Up，4 = Down，5 = Left，6 = Right。
    /// </summary>
    public OhosAccessibilityNodeInfo? FindNextFocusNode(long elementId, int direction)
    {
        if (direction is < 1 or > 6) return null;

        var snapshot = EnsureSnapshotForQuery();
        if (snapshot is null || snapshot.Nodes.Count == 0) return null;

        var focusables = new List<OhosAccessibilityNodeInfo>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            if (snapshot.Nodes[i].ParentId is null)
                CollectFocusableNodesDfs(snapshot, snapshot.Nodes[i], visited, focusables);
        }
        for (int i = 0; i < snapshot.Nodes.Count; i++)
            CollectFocusableNodesDfs(snapshot, snapshot.Nodes[i], visited, focusables);

        if (focusables.Count == 0) return null;

        int currentIndex = -1;
        for (int i = 0; i < focusables.Count; i++)
        {
            if (focusables[i].ElementId == elementId)
            {
                currentIndex = i;
                break;
            }
        }

        if (direction == 1)
            return currentIndex < 0 ? focusables[0] : focusables[(currentIndex + 1) % focusables.Count];

        if (direction == 2)
            return currentIndex < 0 ? focusables[focusables.Count - 1] : focusables[(currentIndex - 1 + focusables.Count) % focusables.Count];

        var reference = currentIndex >= 0 ? focusables[currentIndex] : FindNodeByElementId(elementId);
        if (reference is not null && reference.BoundsDip.Width > 0 && reference.BoundsDip.Height > 0)
        {
            var spatial = FindSpatialNeighbor(focusables, reference, direction);
            if (spatial is not null) return spatial;
        }

        bool isBackward = direction is 3 or 5; // Up / Left -> previous; Down / Right -> next
        if (isBackward)
            return currentIndex < 0 ? focusables[focusables.Count - 1] : focusables[(currentIndex - 1 + focusables.Count) % focusables.Count];

        return currentIndex < 0 ? focusables[0] : focusables[(currentIndex + 1) % focusables.Count];
    }

    internal bool IsInputFocused(long elementId)
    {
        if (elementId == RootElementId) return false;
        var snapshot = _snapshot ?? SnapshotFactory?.Invoke();
        if (snapshot is null) return false;
        if (!_elementToId.TryGetValue(elementId, out string? nodeId)) return false;
        var node = snapshot.Find(nodeId);
        return node is not null && HasState(node.States, "focused");
    }

    void CollectMatchingNodesDfs(
        AccessibilitySnapshot snapshot,
        AccessibilityNodeSnapshot node,
        string query,
        HashSet<string> visited,
        List<OhosAccessibilityNodeInfo> results)
    {
        if (!visited.Add(node.Id)) return;

        if (MatchesText(node, query))
        {
            var info = FindNodeByElementId(GetOrCreateElementId(node.Id));
            if (info is not null) results.Add(info);
        }

        for (int i = 0; i < node.ChildIds.Count; i++)
        {
            var child = snapshot.Find(node.ChildIds[i]);
            if (child is not null)
                CollectMatchingNodesDfs(snapshot, child, query, visited, results);
        }

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var candidate = snapshot.Nodes[i];
            if (string.Equals(candidate.ParentId, node.Id, StringComparison.Ordinal))
                CollectMatchingNodesDfs(snapshot, candidate, query, visited, results);
        }
    }

    void CollectFocusableNodesDfs(
        AccessibilitySnapshot snapshot,
        AccessibilityNodeSnapshot node,
        HashSet<string> visited,
        List<OhosAccessibilityNodeInfo> results)
    {
        if (!visited.Add(node.Id)) return;

        var info = FindNodeByElementId(GetOrCreateElementId(node.Id));
        if (info is not null && info.IsEnabled && info.IsFocusable)
            results.Add(info);

        for (int i = 0; i < node.ChildIds.Count; i++)
        {
            var child = snapshot.Find(node.ChildIds[i]);
            if (child is not null)
                CollectFocusableNodesDfs(snapshot, child, visited, results);
        }

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var candidate = snapshot.Nodes[i];
            if (string.Equals(candidate.ParentId, node.Id, StringComparison.Ordinal))
                CollectFocusableNodesDfs(snapshot, candidate, visited, results);
        }
    }

    static OhosAccessibilityNodeInfo? FindSpatialNeighbor(
        List<OhosAccessibilityNodeInfo> focusables,
        OhosAccessibilityNodeInfo reference,
        int direction)
    {
        float refCx = reference.BoundsDip.X + reference.BoundsDip.Width * 0.5f;
        float refCy = reference.BoundsDip.Y + reference.BoundsDip.Height * 0.5f;
        OhosAccessibilityNodeInfo? best = null;
        float bestScore = float.MaxValue;

        for (int i = 0; i < focusables.Count; i++)
        {
            var cand = focusables[i];
            if (cand.ElementId == reference.ElementId) continue;
            var b = cand.BoundsDip;
            if (b.Width <= 0 || b.Height <= 0) continue;

            float cx = b.X + b.Width * 0.5f;
            float cy = b.Y + b.Height * 0.5f;
            float primary;
            float cross;

            switch (direction)
            {
                case 3: // Up
                    if (cy >= refCy - 0.5f) continue;
                    primary = refCy - cy;
                    cross = MathF.Abs(cx - refCx);
                    break;
                case 4: // Down
                    if (cy <= refCy + 0.5f) continue;
                    primary = cy - refCy;
                    cross = MathF.Abs(cx - refCx);
                    break;
                case 5: // Left
                    if (cx >= refCx - 0.5f) continue;
                    primary = refCx - cx;
                    cross = MathF.Abs(cy - refCy);
                    break;
                case 6: // Right
                    if (cx <= refCx + 0.5f) continue;
                    primary = cx - refCx;
                    cross = MathF.Abs(cy - refCy);
                    break;
                default:
                    continue;
            }

            float score = primary + cross * 2f;
            if (score < bestScore)
            {
                bestScore = score;
                best = cand;
            }
        }

        return best;
    }

    static bool MatchesText(AccessibilityNodeSnapshot node, string query) =>
        (!string.IsNullOrEmpty(node.Name) && node.Name!.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
        || (!string.IsNullOrEmpty(node.Value) && node.Value!.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
        || (!string.IsNullOrEmpty(node.Description) && node.Description!.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);

    /// <summary>执行来自鸿蒙屏幕朗读的无障碍动作。</summary>
    public bool PerformAction(long elementId, AccessibilityActionKind action, string? value = null)
    {
        if (!_elementToId.TryGetValue(elementId, out string? nodeId))
            return false;
        return RaiseActionRequested(new AccessibilityActionRequest(nodeId, action, value));
    }

    void CheckLiveRegionAnnouncement(AccessibilityNodeSnapshot node)
    {
        if (node.LiveRegion == AccessibilityPoliteness.Off) return;
        string announcement = !string.IsNullOrWhiteSpace(node.Value)
            ? node.Value!
            : !string.IsNullOrWhiteSpace(node.Name)
                ? node.Name!
                : node.Description ?? string.Empty;
        if (string.IsNullOrWhiteSpace(announcement)) return;

        if (_lastLiveAnnouncements.TryGetValue(node.Id, out string? previous)
            && string.Equals(previous, announcement, StringComparison.Ordinal))
            return;

        _lastLiveAnnouncements[node.Id] = announcement;
        _hostBridge.AnnounceAccessibility(announcement, node.LiveRegion == AccessibilityPoliteness.Assertive);
    }

    static bool HasState(IReadOnlyList<string> states, string name)
    {
        for (int i = 0; i < states.Count; i++)
            if (string.Equals(states[i], name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool HasAction(IReadOnlyList<AccessibilityActionKind> actions, AccessibilityActionKind kind)
    {
        for (int i = 0; i < actions.Count; i++)
            if (actions[i] == kind) return true;
        return false;
    }

    internal static string MapComponentType(string role) => (role ?? string.Empty).ToLowerInvariant() switch
    {
        "button" => "Button",
        "checkbox" => "Checkbox",
        "radio" => "Radio",
        "switch" => "Toggle",
        "slider" => "Slider",
        "progressbar" => "Progress",
        "textbox" or "searchbox" or "spinbutton" => "TextInput",
        "link" => "Hyperlink",
        "img" or "image" => "Image",
        "list" or "listbox" => "List",
        "listitem" or "option" => "ListItem",
        "scrollview" => "Scroll",
        "tablist" => "TabBar",
        "tab" => "TabContent",
        "dialog" or "alertdialog" => "Dialog",
        "menu" => "Menu",
        "menuitem" => "MenuItem",
        "heading" or "text" => "Text",
        _ => "Component",
    };
}
