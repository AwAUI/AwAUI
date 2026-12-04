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
    readonly UIView _container;
    readonly List<UIAccessibilityElement> _elements = new();
    readonly Dictionary<string, string> _lastLiveAnnouncements = new(StringComparer.Ordinal);
    long _lastVersion = -1;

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
        _elements.Clear();

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            var el = new AwAUIAccessibilityElement(_container, this, node)
            {
                AccessibilityLabel = node.Name ?? node.Description,
                AccessibilityHint = !string.IsNullOrEmpty(node.Name) ? node.Description : null,
                AccessibilityValue = FormatValue(node),
                AccessibilityIdentifier = node.Id,
                AccessibilityFrameInContainerSpace = new CGRect(node.Bounds.X, node.Bounds.Y, node.Bounds.Width, node.Bounds.Height),
                AccessibilityTraits = (ulong)MapTraits(node),
                IsAccessibilityElement = true,
            };

            var customActions = BuildCustomActions(node);
            if (customActions.Length > 0)
                el.AccessibilityCustomActions = customActions;

            _elements.Add(el);
            CheckLiveRegionAnnouncement(node);
        }

        if (_container is IUIAccessibilityContainer container)
            container.SetAccessibilityElements(NSArray.FromNSObjects(_elements.ToArray()));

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

    UIAccessibilityCustomAction[] BuildCustomActions(AccessibilityNodeSnapshot node)
    {
        var list = new List<UIAccessibilityCustomAction>();
        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Expand))
        {
            string id = node.Id;
            list.Add(new UIAccessibilityCustomAction("Expand", (UIAccessibilityCustomActionHandler)(_ => RaiseAction(id, AccessibilityActionKind.Expand))));
        }
        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Collapse))
        {
            string id = node.Id;
            list.Add(new UIAccessibilityCustomAction("Collapse", (UIAccessibilityCustomActionHandler)(_ => RaiseAction(id, AccessibilityActionKind.Collapse))));
        }
        if (MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.ScrollIntoView))
        {
            string id = node.Id;
            list.Add(new UIAccessibilityCustomAction("Scroll into view", (UIAccessibilityCustomActionHandler)(_ => RaiseAction(id, AccessibilityActionKind.ScrollIntoView))));
        }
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
        readonly bool _preferToggle;

        public AwAUIAccessibilityElement(UIView container, IosAccessibilityBridge bridge, AccessibilityNodeSnapshot node)
            : base(container)
        {
            _bridge = bridge;
            _nodeId = node.Id;
            _preferToggle = MobileAccessibilityMapping.IsCheckable(node)
                && MobileAccessibilityMapping.HasAction(node, AccessibilityActionKind.Toggle);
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
        public bool PerformAccessibilityScroll(UIAccessibilityScrollDirection direction) =>
            _bridge.RaiseAction(_nodeId, AccessibilityActionKind.ScrollIntoView);
    }
}
