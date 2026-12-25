using System;
using System.Collections.Generic;
using AwAUI.Mobile;
using AwAUI.Platform;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

/// <summary>
/// iOS 无障碍桥（<see cref="AccessibilityBridge"/>，design/24 §3.6）：
/// 将语义树快照映射为支持 Activate / Increment / Decrement / CustomActions 的
/// <see cref="UIAccessibilityElement"/> 列表提供给 VoiceOver。
/// </summary>
public sealed class IosAccessibilityBridge : AccessibilityBridge
{
    [Flags]
    enum CustomActionFlags : byte
    {
        None = 0,
        Expand = 1 << 0,
        Collapse = 1 << 1,
        ScrollIntoView = 1 << 2,
    }

    readonly UIView _container;
    List<UIAccessibilityElement> _elements = new();
    List<UIAccessibilityElement> _nextElements = new();
    readonly Dictionary<string, AwAUIAccessibilityElement> _elementsById = new(StringComparer.Ordinal);
    readonly HashSet<string> _seenIds = new(StringComparer.Ordinal);
    readonly List<string> _staleIds = new();
    readonly Dictionary<string, string> _lastLiveAnnouncements = new(StringComparer.Ordinal);
    long _lastVersion = -1;
    bool _hasSetElements;

    public IosAccessibilityBridge(UIView container)
    {
        _container = container ?? throw new ArgumentNullException(nameof(container));
    }

    public override bool NeedsUpdates => UIAccessibility.IsVoiceOverRunning;

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        bool versionChanged = snapshot.Version != _lastVersion;
        _lastVersion = snapshot.Version;
        _nextElements.Clear();
        _seenIds.Clear();

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            AwAUIAccessibilityElement el;
            if (_seenIds.Add(node.Id))
            {
                if (!_elementsById.TryGetValue(node.Id, out el!))
                {
                    el = new AwAUIAccessibilityElement(_container, this, node.Id);
                    _elementsById[node.Id] = el;
                }
            }
            else
            {
                el = new AwAUIAccessibilityElement(_container, this, node.Id);
            }

            el.UpdateFrom(node, this);
            _nextElements.Add(el);
            CheckLiveRegionAnnouncement(node);
        }

        bool structureChanged = !_hasSetElements || _nextElements.Count != _elements.Count;
        if (!structureChanged)
        {
            for (int i = 0; i < _nextElements.Count; i++)
            {
                if (!ReferenceEquals(_nextElements[i], _elements[i]))
                {
                    structureChanged = true;
                    break;
                }
            }
        }

        (_elements, _nextElements) = (_nextElements, _elements);
        _nextElements.Clear();

        if (structureChanged)
        {
            _hasSetElements = true;
            if (_container is IUIAccessibilityContainer container)
                container.SetAccessibilityElements(NSArray.FromNSObjects(_elements.ToArray()));
        }

        if (_elementsById.Count > _seenIds.Count)
        {
            _staleIds.Clear();
            foreach (var id in _elementsById.Keys)
            {
                if (!_seenIds.Contains(id))
                    _staleIds.Add(id);
            }
            for (int i = 0; i < _staleIds.Count; i++)
            {
                string staleId = _staleIds[i];
                if (_elementsById.Remove(staleId, out var removed))
                    removed.Dispose();
                _lastLiveAnnouncements.Remove(staleId);
            }
            _staleIds.Clear();
        }

        if (versionChanged && UIAccessibility.IsVoiceOverRunning)
            UIAccessibility.PostNotification(UIAccessibilityPostNotification.LayoutChanged, _container);
    }

    internal bool RaiseAction(string nodeId, AccessibilityActionKind action, string? value = null) =>
        RaiseActionRequested(new AccessibilityActionRequest(nodeId, action, value));

    void CheckLiveRegionAnnouncement(AccessibilityNodeSnapshot node)
    {
        string? announcement = MobileAccessibilityMapping.BuildLiveRegionAnnouncement(node);
        if (announcement is null) return;
        if (_lastLiveAnnouncements.TryGetValue(node.Id, out string? prev)
            && string.Equals(prev, announcement, StringComparison.Ordinal))
        {
            return;
        }
        _lastLiveAnnouncements[node.Id] = announcement;
        if (UIAccessibility.IsVoiceOverRunning)
            UIAccessibility.PostNotification(UIAccessibilityPostNotification.Announcement, new NSString(announcement));
    }

    static CustomActionFlags ComputeCustomActionFlags(AccessibilityNodeSnapshot node)
    {
        var flags = CustomActionFlags.None;
        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Expand))
            flags |= CustomActionFlags.Expand;
        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Collapse))
            flags |= CustomActionFlags.Collapse;
        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollIntoView))
            flags |= CustomActionFlags.ScrollIntoView;
        return flags;
    }

    UIAccessibilityCustomAction[] BuildCustomActions(string nodeId, CustomActionFlags flags)
    {
        if (flags == CustomActionFlags.None) return Array.Empty<UIAccessibilityCustomAction>();
        var list = new List<UIAccessibilityCustomAction>(3);
        if ((flags & CustomActionFlags.Expand) != 0)
            list.Add(new UIAccessibilityCustomAction("Expand", (UIAccessibilityCustomActionHandler)(_ => RaiseAction(nodeId, AccessibilityActionKind.Expand))));
        if ((flags & CustomActionFlags.Collapse) != 0)
            list.Add(new UIAccessibilityCustomAction("Collapse", (UIAccessibilityCustomActionHandler)(_ => RaiseAction(nodeId, AccessibilityActionKind.Collapse))));
        if ((flags & CustomActionFlags.ScrollIntoView) != 0)
            list.Add(new UIAccessibilityCustomAction("Scroll into view", (UIAccessibilityCustomActionHandler)(_ => RaiseAction(nodeId, AccessibilityActionKind.ScrollIntoView))));
        return list.ToArray();
    }

    static string? FormatValue(AccessibilityNodeSnapshot node)
    {
        if (!string.IsNullOrEmpty(node.Value)) return node.Value;
        if (node.Text is { Value.Length: > 0 } text) return text.Value;
        if (MobileAccessibilityMapping.IsCheckable(node))
        {
            if (MobileAccessibilityMapping.HasState(node, "mixed")) return "Mixed";
            return MobileAccessibilityMapping.HasState(node, "checked") ? "1" : "0";
        }
        if (MobileAccessibilityMapping.HasState(node, "expanded")) return "Expanded";
        if (MobileAccessibilityMapping.HasState(node, "collapsed")) return "Collapsed";
        return null;
    }

    static UIAccessibilityTrait MapTraits(AccessibilityNodeSnapshot node)
    {
        var traits = UIAccessibilityTrait.None;
        switch ((node.Role ?? string.Empty).ToLowerInvariant())
        {
            case "button":
            case "menuitem":
            case "checkbox":
            case "switch":
            case "radio":
            case "menuitemcheckbox":
            case "menuitemradio":
            case "tab":
            case "option":
                traits |= UIAccessibilityTrait.Button;
                break;
            case "heading":
                traits |= UIAccessibilityTrait.Header;
                break;
            case "link":
                traits |= UIAccessibilityTrait.Link;
                break;
            case "slider":
            case "spinbutton":
                traits |= UIAccessibilityTrait.Adjustable;
                break;
            case "img":
            case "image":
                traits |= UIAccessibilityTrait.Image;
                break;
            case "searchbox":
                traits |= UIAccessibilityTrait.SearchField;
                break;
            case "progressbar":
                traits |= UIAccessibilityTrait.UpdatesFrequently;
                break;
            case "textbox":
            case "combobox":
                break;
            default:
                if (MobileAccessibilityMapping.IsHeading(node))
                    traits |= UIAccessibilityTrait.Header;
                else if (MobileAccessibilityMapping.IsClickable(node))
                    traits |= UIAccessibilityTrait.Button;
                else
                    traits |= UIAccessibilityTrait.StaticText;
                break;
        }

        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Increment)
            || MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Decrement))
        {
            traits |= UIAccessibilityTrait.Adjustable;
        }

        if (MobileAccessibilityMapping.HasState(node, "disabled"))
            traits |= UIAccessibilityTrait.NotEnabled;
        if (MobileAccessibilityMapping.HasState(node, "selected")
            || MobileAccessibilityMapping.HasState(node, "checked"))
            traits |= UIAccessibilityTrait.Selected;
        if (node.LiveRegion != AccessibilityPoliteness.Off)
            traits |= UIAccessibilityTrait.UpdatesFrequently;

        return traits;
    }

    sealed class AwAUIAccessibilityElement : UIAccessibilityElement
    {
        readonly IosAccessibilityBridge _bridge;
        readonly string _nodeId;
        bool _preferToggle;
        bool _initialized;
        string? _lastLabel;
        string? _lastHint;
        string? _lastValue;
        CGRect _lastFrame;
        ulong _lastTraits;
        CustomActionFlags _lastCustomActions;

        public AwAUIAccessibilityElement(UIView container, IosAccessibilityBridge bridge, string nodeId)
            : base(container)
        {
            _bridge = bridge;
            _nodeId = nodeId;
        }

        public void UpdateFrom(AccessibilityNodeSnapshot node, IosAccessibilityBridge bridge)
        {
            _preferToggle = MobileAccessibilityMapping.IsCheckable(node)
                && MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Toggle);

            bool visible = MobileAccessibilityMapping.IsVisibleToUser(node);
            string? label = node.Name ?? node.Description;
            string? hint = !string.IsNullOrEmpty(node.Name) ? node.Description : null;
            string? value = FormatValue(node);
            var b = visible && node.VisibleBounds is { IsFinite: true, Width: > 0, Height: > 0 } vb ? vb : node.Bounds;
            var frame = new CGRect(b.X, b.Y, b.Width, b.Height);
            ulong traits = (ulong)MapTraits(node);
            CustomActionFlags actionFlags = ComputeCustomActionFlags(node);

            if (!_initialized)
            {
                _initialized = true;
                AccessibilityIdentifier = _nodeId;
                IsAccessibilityElement = visible;

                _lastLabel = label;
                AccessibilityLabel = label;

                _lastHint = hint;
                AccessibilityHint = hint;

                _lastValue = value;
                AccessibilityValue = value;

                _lastFrame = frame;
                AccessibilityFrameInContainerSpace = frame;

                _lastTraits = traits;
                AccessibilityTraits = traits;

                _lastCustomActions = actionFlags;
                if (actionFlags != CustomActionFlags.None)
                    AccessibilityCustomActions = bridge.BuildCustomActions(_nodeId, actionFlags);
                return;
            }

            if (IsAccessibilityElement != visible) IsAccessibilityElement = visible;
            if (!string.Equals(_lastLabel, label, StringComparison.Ordinal))
            {
                _lastLabel = label;
                AccessibilityLabel = label;
            }
            if (!string.Equals(_lastHint, hint, StringComparison.Ordinal))
            {
                _lastHint = hint;
                AccessibilityHint = hint;
            }
            if (!string.Equals(_lastValue, value, StringComparison.Ordinal))
            {
                _lastValue = value;
                AccessibilityValue = value;
            }
            if (_lastFrame != frame)
            {
                _lastFrame = frame;
                AccessibilityFrameInContainerSpace = frame;
            }
            if (_lastTraits != traits)
            {
                _lastTraits = traits;
                AccessibilityTraits = traits;
            }
            if (_lastCustomActions != actionFlags)
            {
                _lastCustomActions = actionFlags;
                AccessibilityCustomActions = bridge.BuildCustomActions(_nodeId, actionFlags);
            }
        }

        [Export("accessibilityActivate")]
        public bool PerformAccessibilityActivate() =>
            _bridge.RaiseAction(_nodeId, _preferToggle ? AccessibilityActionKind.Toggle : AccessibilityActionKind.Invoke);

        [Export("accessibilityIncrement")]
        public void PerformAccessibilityIncrement() =>
            _bridge.RaiseAction(_nodeId, AccessibilityActionKind.Increment);

        [Export("accessibilityDecrement")]
        public void PerformAccessibilityDecrement() =>
            _bridge.RaiseAction(_nodeId, AccessibilityActionKind.Decrement);

        [Export("accessibilityScroll:")]
        public bool PerformAccessibilityScroll(UIAccessibilityScrollDirection direction)
        {
            var action = direction is UIAccessibilityScrollDirection.Down or UIAccessibilityScrollDirection.Right or UIAccessibilityScrollDirection.Next
                ? AccessibilityActionKind.ScrollForward
                : AccessibilityActionKind.ScrollBackward;
            return _bridge.RaiseAction(_nodeId, action)
                || _bridge.RaiseAction(_nodeId, AccessibilityActionKind.ScrollIntoView);
        }
    }
}
