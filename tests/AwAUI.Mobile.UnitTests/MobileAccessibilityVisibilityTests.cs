using AwAUI.HarmonyOS;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

/// <summary>#204：移动端无障碍对不可达离屏、折叠零尺寸与滚动容器视口下方（below-the-fold）节点的可见性与交互屏蔽。</summary>
public class MobileAccessibilityVisibilityTests
{
    [Fact]
    public void Android_search_matches_exposed_text_and_description_only_in_requested_subtree()
    {
        var nodes = new Dictionary<string, AccessibilityNodeSnapshot>
        {
            ["root"] = new() { Id = "root", Role = "group", ChildIds = ["button", "icon"] },
            ["button"] = new() { Id = "button", Role = "button", Name = "Open File" },
            ["icon"] = new() { Id = "icon", Role = "image", Name = "File icon" },
        };
        Assert.Equal(new[] { "button", "icon" }, MobileAccessibilityMapping.FindAndroidNodesByText(nodes, "root", "FILE"));
        Assert.Equal(new[] { "icon" }, MobileAccessibilityMapping.FindAndroidNodesByText(nodes, "icon", "file"));
        Assert.Empty(MobileAccessibilityMapping.FindAndroidNodesByText(nodes, "missing", "file"));
    }

    static readonly Rect PhoneViewport = new(0, 0, 412, 915);

    [Fact]
    public void Offscreen_collapsed_and_hidden_nodes_are_not_visible_focusable_or_clickable()
    {
        var collapsed = new AccessibilityNodeSnapshot
        {
            Id = "collapsed",
            Role = "button",
            Name = "Hidden action",
            Bounds = new Rect(16, 120, 200, 44),
            VisibleBounds = Rect.Empty,
            IsOffscreen = true,
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus, AccessibilityActionKind.ScrollIntoView },
        };

        Assert.False(MobileAccessibilityMapping.IsVisibleToUser(collapsed));
        Assert.False(MobileAccessibilityMapping.IsVisibleToUser(collapsed, PhoneViewport));
        Assert.False(MobileAccessibilityMapping.IsClickable(collapsed));
        Assert.False(MobileAccessibilityMapping.IsFocusable(collapsed));
        Assert.False(MobileAccessibilityMapping.IsScrollable(collapsed));
        Assert.False(MobileAccessibilityMapping.CanShowOnScreen(collapsed));

        var hidden = new AccessibilityNodeSnapshot
        {
            Id = "hidden",
            Role = "button",
            Name = "Hidden attr",
            Bounds = new Rect(16, 120, 200, 44),
            States = new[] { "hidden" },
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus },
        };

        Assert.False(MobileAccessibilityMapping.IsVisibleToUser(hidden));
        Assert.False(MobileAccessibilityMapping.IsVisibleToUser(hidden, PhoneViewport));
        Assert.False(MobileAccessibilityMapping.IsClickable(hidden));
        Assert.False(MobileAccessibilityMapping.IsFocusable(hidden));
        Assert.False(MobileAccessibilityMapping.CanShowOnScreen(hidden));
    }

    [Fact]
    public void Below_the_fold_scrollable_item_is_not_visible_focusable_or_clickable_but_keeps_show_on_screen()
    {
        var root = new AccessibilityNodeSnapshot
        {
            Id = "root",
            Role = "root",
            Bounds = PhoneViewport,
            VisibleBounds = PhoneViewport,
            ChildIds = new[] { "scroller" },
        };
        var scroller = new AccessibilityNodeSnapshot
        {
            Id = "scroller",
            Role = "generic",
            ParentId = "root",
            Bounds = new Rect(0, 56, 412, 800),
            VisibleBounds = new Rect(0, 56, 412, 800),
            Actions = new[] { AccessibilityActionKind.ScrollForward },
            ChildIds = new[] { "visible-item", "below-fold" },
        };
        var visibleItem = new AccessibilityNodeSnapshot
        {
            Id = "visible-item",
            Role = "button",
            Name = "Visible",
            ParentId = "scroller",
            Bounds = new Rect(16, 100, 380, 48),
            VisibleBounds = new Rect(16, 100, 380, 48),
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus, AccessibilityActionKind.ScrollIntoView },
        };
        var belowFold = new AccessibilityNodeSnapshot
        {
            Id = "below-fold",
            Role = "button",
            Name = "Settings item #34",
            ParentId = "scroller",
            Bounds = new Rect(16, 1400, 380, 48),
            VisibleBounds = Rect.Empty,
            IsOffscreen = false,
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus, AccessibilityActionKind.ScrollIntoView },
        };
        var snapshot = new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[] { root, scroller, visibleItem, belowFold },
        };

        // 滚动容器本身可见且可滚动
        Assert.True(MobileAccessibilityMapping.IsVisibleToUser(scroller, PhoneViewport));
        Assert.True(MobileAccessibilityMapping.IsScrollable(scroller));

        // 视口内按钮正常可聚焦、可点击，且不再因 ScrollIntoView 被误标为 Scrollable
        Assert.True(MobileAccessibilityMapping.IsVisibleToUser(visibleItem, PhoneViewport));
        Assert.True(MobileAccessibilityMapping.IsClickable(visibleItem));
        Assert.True(MobileAccessibilityMapping.IsFocusable(visibleItem));
        Assert.False(MobileAccessibilityMapping.IsScrollable(visibleItem));

        // 视口下方按钮：VisibleToUser=false、Focusable=false、Clickable=false，但保留 ShowOnScreen
        Assert.False(MobileAccessibilityMapping.IsVisibleToUser(belowFold));
        Assert.False(MobileAccessibilityMapping.IsVisibleToUser(belowFold, PhoneViewport));
        Assert.False(MobileAccessibilityMapping.IsClickable(belowFold));
        Assert.False(MobileAccessibilityMapping.IsFocusable(belowFold));
        Assert.False(MobileAccessibilityMapping.IsScrollable(belowFold));
        Assert.True(MobileAccessibilityMapping.CanShowOnScreen(belowFold));
        Assert.False(MobileAccessibilityMapping.TryResolveVisibleBounds(snapshot, belowFold, PhoneViewport, out var resolved, out bool selfVisible));
        Assert.False(selfVisible);
        Assert.True(resolved.IsEmpty);

        // 即使快照未填充 VisibleBounds，bounds 落在宿主视口之外时也不得报告为可见
        var belowWithoutClip = new AccessibilityNodeSnapshot
        {
            Id = "below-raw",
            Role = "button",
            ParentId = "scroller",
            Bounds = new Rect(16, 1400, 380, 48),
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus, AccessibilityActionKind.ScrollIntoView },
        };
        Assert.False(MobileAccessibilityMapping.IsVisibleToUser(belowWithoutClip, PhoneViewport));
    }

    [Fact]
    public void Partially_visible_node_clips_resolved_bounds_and_zero_bounds_wrapper_preserves_visible_children()
    {
        var root = new AccessibilityNodeSnapshot
        {
            Id = "root",
            Role = "root",
            Bounds = PhoneViewport,
            VisibleBounds = PhoneViewport,
            ChildIds = new[] { "wrapper", "collapsed-group" },
        };
        var wrapper = new AccessibilityNodeSnapshot
        {
            Id = "wrapper",
            Role = "region",
            ParentId = "root",
            Bounds = Rect.Empty,
            VisibleBounds = Rect.Empty,
            IsOffscreen = true,
            ChildIds = new[] { "partial" },
        };
        var partial = new AccessibilityNodeSnapshot
        {
            Id = "partial",
            Role = "button",
            Name = "Bottom edge",
            ParentId = "wrapper",
            Bounds = new Rect(16, 895, 380, 48),
            VisibleBounds = new Rect(16, 895, 380, 20),
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus },
        };
        var collapsedGroup = new AccessibilityNodeSnapshot
        {
            Id = "collapsed-group",
            Role = "group",
            ParentId = "root",
            Bounds = Rect.Empty,
            VisibleBounds = Rect.Empty,
            IsOffscreen = true,
            ChildIds = new[] { "collapsed-child" },
        };
        var collapsedChild = new AccessibilityNodeSnapshot
        {
            Id = "collapsed-child",
            Role = "button",
            ParentId = "collapsed-group",
            Bounds = new Rect(16, 100, 380, 48),
            VisibleBounds = Rect.Empty,
            IsOffscreen = true,
        };
        var snapshot = new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[] { root, wrapper, partial, collapsedGroup, collapsedChild },
        };

        Assert.True(MobileAccessibilityMapping.TryResolveVisibleBounds(snapshot, partial, PhoneViewport, out var partialBounds, out bool partialSelf));
        Assert.True(partialSelf);
        Assert.Equal(new Rect(16, 895, 380, 20), partialBounds);

        // display: contents 语义包装盒：为子树保持 VisibleToUser=true 与非空并集边界，但 selfVisible=false 不允许自身可点击/聚焦
        Assert.True(MobileAccessibilityMapping.TryResolveVisibleBounds(snapshot, wrapper, PhoneViewport, out var wrapperBounds, out bool wrapperSelf));
        Assert.False(wrapperSelf);
        Assert.Equal(new Rect(16, 895, 380, 20), wrapperBounds);

        // 整棵子树都折叠不可见时，容器也不可见
        Assert.False(MobileAccessibilityMapping.TryResolveVisibleBounds(snapshot, collapsedGroup, PhoneViewport, out var collapsedBounds, out bool collapsedSelf));
        Assert.False(collapsedSelf);
        Assert.True(collapsedBounds.IsEmpty);
    }

    [Fact]
    public void HarmonyOS_bridge_strips_focusable_and_clickable_from_offscreen_and_below_the_fold_nodes()
    {
        using var platform = new OhosPlatform(new DefaultOhosHostBridge(), 1080, 2340, 3.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions { Size = new Size(412, 915) });
        var bridge = (OhosAccessibilityBridge)window.Accessibility!;
        bridge.IsAccessibilityEnabled = true;

        var snapshot = new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[]
            {
                new AccessibilityNodeSnapshot
                {
                    Id = "root", Role = "root", Bounds = PhoneViewport, VisibleBounds = PhoneViewport,
                    ChildIds = new[] { "shown", "below", "collapsed" },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "shown", Role = "button", Name = "Shown", ParentId = "root",
                    Bounds = new Rect(16, 100, 200, 44), VisibleBounds = new Rect(16, 100, 200, 44),
                    Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "below", Role = "button", Name = "Below", ParentId = "root",
                    Bounds = new Rect(16, 1200, 200, 44), VisibleBounds = Rect.Empty,
                    Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus, AccessibilityActionKind.ScrollIntoView },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "collapsed", Role = "button", Name = "Collapsed", ParentId = "root",
                    Bounds = new Rect(16, 200, 200, 44), VisibleBounds = Rect.Empty, IsOffscreen = true,
                },
            },
        };
        bridge.Update(snapshot);

        var shownInfo = bridge.FindNodeByElementId(bridge.GetOrCreateElementId("shown"))!;
        Assert.True(shownInfo.IsFocusable);
        Assert.True(shownInfo.IsClickable);

        var belowInfo = bridge.FindNodeByElementId(bridge.GetOrCreateElementId("below"))!;
        Assert.False(belowInfo.IsFocusable);
        Assert.False(belowInfo.IsClickable);

        var collapsedInfo = bridge.FindNodeByElementId(bridge.GetOrCreateElementId("collapsed"))!;
        Assert.False(collapsedInfo.IsFocusable);
        Assert.False(collapsedInfo.IsClickable);

        // 命中 collapsed 所在坐标时跳过 collapsed，落到背景 root，不会命中离屏按钮
        Assert.Equal(bridge.GetOrCreateElementId("root"), bridge.HitTestElementId(50, 210));
        Assert.NotEqual(collapsedInfo.ElementId, bridge.HitTestElementId(50, 210));
        Assert.Equal(shownInfo.ElementId, bridge.FindNextFocusNode(OhosAccessibilityBridge.RootElementId, 1)?.ElementId);
        // 仅有一个可见可聚焦节点，向前循环仍在 shown，不落到 below 或 collapsed
        Assert.Equal(shownInfo.ElementId, bridge.FindNextFocusNode(shownInfo.ElementId, 1)?.ElementId);
    }

    [Fact]
    public void Android_mapping_marks_root_and_empty_containers_unimportant_and_maps_text_cleanly()
    {
        // #293 / #292：root 与无名非交互容器不参与 Android 无障碍焦点；statictext/paragraph 映射到 TextView
        Assert.Equal("android.widget.TextView", MobileAccessibilityMapping.MapAndroidClassName("statictext"));
        Assert.Equal("android.widget.TextView", MobileAccessibilityMapping.MapAndroidClassName("paragraph"));

        var root = new AccessibilityNodeSnapshot
        {
            Id = "root", Role = "root", Bounds = PhoneViewport, VisibleBounds = PhoneViewport,
        };
        var unnamedContainer = new AccessibilityNodeSnapshot
        {
            Id = "group", Role = "listitem", Bounds = new Rect(0, 0, 400, 60), VisibleBounds = new Rect(0, 0, 400, 60),
        };
        var button = new AccessibilityNodeSnapshot
        {
            Id = "btn", Role = "button", Name = "Чтение", Description = "阅读模式",
            Bounds = new Rect(0, 0, 120, 44), VisibleBounds = new Rect(0, 0, 120, 44),
            Actions = new[] { AccessibilityActionKind.Invoke, AccessibilityActionKind.Focus },
        };
        var icon = new AccessibilityNodeSnapshot
        {
            Id = "img", Role = "img", Name = "Назад",
            Bounds = new Rect(0, 0, 24, 24), VisibleBounds = new Rect(0, 0, 24, 24),
        };

        Assert.False(MobileAccessibilityMapping.IsImportantForAndroidAccessibility(root, selfVisible: true));
        Assert.False(MobileAccessibilityMapping.IsImportantForAndroidAccessibility(unnamedContainer, selfVisible: true));
        Assert.True(MobileAccessibilityMapping.IsImportantForAndroidAccessibility(button, selfVisible: true));
        Assert.False(MobileAccessibilityMapping.IsImportantForAndroidAccessibility(button, selfVisible: false));
        Assert.True(MobileAccessibilityMapping.IsImportantForAndroidAccessibility(icon, selfVisible: true));

        MobileAccessibilityMapping.ResolveAndroidTextAndDescription(button, editable: false, out string? btnText, out string? btnDesc);
        Assert.Equal("Чтение", btnText);
        Assert.Equal("阅读模式", btnDesc);

        MobileAccessibilityMapping.ResolveAndroidTextAndDescription(icon, editable: false, out string? imgText, out string? imgDesc);
        Assert.Null(imgText);
        Assert.Equal("Назад", imgDesc);
    }
}
