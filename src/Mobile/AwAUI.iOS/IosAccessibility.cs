using System;
using System.Collections.Generic;
using AwAUI.Platform;
using CoreGraphics;
using Foundation;
using UIKit;

namespace AwAUI.iOS;

/// <summary>
/// iOS 无障碍桥骨架（<see cref="AccessibilityBridge"/>）：将语义树快照映射为 <see cref="UIAccessibilityElement"/> 列表。
/// </summary>
public sealed class IosAccessibilityBridge : AccessibilityBridge
{
    readonly UIView _container;
    readonly List<UIAccessibilityElement> _elements = new();

    public IosAccessibilityBridge(UIView container)
    {
        _container = container ?? throw new ArgumentNullException(nameof(container));
    }

    public override bool NeedsUpdates => UIAccessibility.IsVoiceOverRunning;

    public override void Update(AccessibilitySnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        _elements.Clear();

        for (int i = 0; i < snapshot.Nodes.Count; i++)
        {
            var node = snapshot.Nodes[i];
            var el = new UIAccessibilityElement(_container)
            {
                AccessibilityLabel = node.Name ?? node.Description,
                AccessibilityValue = node.Value,
                AccessibilityFrameInContainerSpace = new CGRect(node.Bounds.X, node.Bounds.Y, node.Bounds.Width, node.Bounds.Height),
                AccessibilityTraits = (ulong)MapTraits(node),
            };
            _elements.Add(el);

            if (node.LiveRegion != AccessibilityPoliteness.Off && !string.IsNullOrEmpty(node.Name))
                UIAccessibility.PostNotification(UIAccessibilityPostNotification.Announcement, new NSString(node.Name));
        }

        if (_container is IUIAccessibilityContainer container)
            container.SetAccessibilityElements(NSArray.FromNSObjects(_elements.ToArray()));
    }

    static UIAccessibilityTrait MapTraits(AccessibilityNodeSnapshot node)
    {
        var traits = UIAccessibilityTrait.None;
        switch (node.Role)
        {
            case "button":
                traits |= UIAccessibilityTrait.Button;
                break;
            case "heading":
                traits |= UIAccessibilityTrait.Header;
                break;
            case "link":
                traits |= UIAccessibilityTrait.Link;
                break;
            case "slider":
                traits |= UIAccessibilityTrait.Adjustable;
                break;
            default:
                traits |= UIAccessibilityTrait.StaticText;
                break;
        }
        for (int i = 0; i < node.States.Count; i++)
        {
            if (node.States[i] == "disabled") traits |= UIAccessibilityTrait.NotEnabled;
            else if (node.States[i] == "selected") traits |= UIAccessibilityTrait.Selected;
        }
        return traits;
    }
}
