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
    bool _isAccessibilityEnabled = true;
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

        if (versionChanged && _isAccessibilityEnabled)
            _hostBridge.NotifyAccessibilityTreeChanged();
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
        var snapshot = _snapshot ?? SnapshotFactory?.Invoke();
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
        bool isDisabled = HasState(node.States, "disabled");
        bool isFocusable = HasState(node.States, "focusable") || HasState(node.States, "focused");
        bool isFocused = HasState(node.States, "focused") || _accessibilityFocusedElementId == elementId;
        bool isChecked = HasState(node.States, "checked") || HasState(node.States, "mixed");
        bool isSelected = HasState(node.States, "selected");
        bool isPassword = HasState(node.States, "password");
        bool isCheckable = isChecked
            || role.Equals("checkbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("radio", StringComparison.OrdinalIgnoreCase)
            || role.Equals("switch", StringComparison.OrdinalIgnoreCase);
        bool isEditable = node.Text is not null
            || role.Equals("textbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("searchbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("spinbutton", StringComparison.OrdinalIgnoreCase);
        bool isClickable = HasAction(node.Actions, AccessibilityActionKind.Invoke)
            || HasAction(node.Actions, AccessibilityActionKind.Toggle)
            || role.Equals("button", StringComparison.OrdinalIgnoreCase)
            || role.Equals("link", StringComparison.OrdinalIgnoreCase)
            || role.Equals("tab", StringComparison.OrdinalIgnoreCase)
            || isCheckable;
        bool isScrollable = HasAction(node.Actions, AccessibilityActionKind.ScrollIntoView)
            || role.Equals("list", StringComparison.OrdinalIgnoreCase)
            || role.Equals("listbox", StringComparison.OrdinalIgnoreCase)
            || role.Equals("scrollview", StringComparison.OrdinalIgnoreCase);
        bool isHeading = node.HeadingLevel.HasValue || role.Equals("heading", StringComparison.OrdinalIgnoreCase);

        return new OhosAccessibilityNodeInfo(
            elementId,
            parentId,
            node.Id,
            MapComponentType(role),
            node.Name,
            node.Value,
            node.Description,
            node.Bounds,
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
        var snapshot = _snapshot ?? SnapshotFactory?.Invoke();
        if (snapshot is null) return RootElementId;

        long bestId = RootElementId;
        float bestArea = float.MaxValue;
        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            var b = node.Bounds;
            if (b.Width <= 0 || b.Height <= 0) continue;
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
        if (_isAccessibilityEnabled)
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
