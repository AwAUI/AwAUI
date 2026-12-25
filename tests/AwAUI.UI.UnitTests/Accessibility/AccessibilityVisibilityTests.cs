using AwAUI.Platform;
using AwAUI.UI.Accessibility;

namespace AwAUI.UI.UnitTests.Accessibility;

/// <summary>#204：不可见的元素不进入语义树；没有可见区域且滚动也到不了的节点报告为 <c>IsOffscreen</c>。</summary>
[Collection(nameof(ShortcutConventionsCollection))]
public class AccessibilityVisibilityTests
{
    static Button B(string id, string? style = null) => new() { Id = id, Style = style, Children = { id } };

    static Div Box(string style, params Node[] children)
    {
        var div = new Div { Style = style };
        foreach (var child in children) div.Children.Add(child);
        return div;
    }

    static AccessibilitySnapshot Snapshot(params Node[] children)
    {
        var f = new TextInputFixture(_ => Box("", children), "");
        return f.Host.Root.Accessibility.CreateSnapshot();
    }

    [Fact]
    public void Elements_hidden_by_style_are_left_out_but_visible_descendants_stay()
    {
        var s = Snapshot(
            Box("display:none", B("none")),
            Box("visibility:hidden", B("hidden"), B("restored", "visibility:visible")),
            B("collapse", "visibility:collapse"),
            B("shown"));
        Assert.Null(s.Find("none"));
        Assert.Null(s.Find("hidden"));
        Assert.Null(s.Find("collapse"));
        Assert.False(s.Find("restored")!.IsOffscreen);
        Assert.False(s.Find("shown")!.IsOffscreen);
    }

    [Fact]
    public void Nodes_without_a_reachable_area_are_offscreen()
    {
        var s = Snapshot(
            B("shown"),
            Box("height:0;overflow:hidden", B("collapsed")),
            B("zero", "width:0;height:0;padding:0;border:0;min-width:0;min-height:0"),
            Box("position:absolute;left:-5000px;top:0", B("left")),
            Box("position:fixed;left:5000px;top:0", B("fixed")),
            // 屏幕外面板里的滚动容器：能在容器内滚动到，但容器本身看不到
            Box("position:absolute;left:-5000px;top:0;width:100px;height:40px;overflow:auto", Box("height:900px"), B("panel-item")));
        Assert.False(s.Find("shown")!.IsOffscreen);
        foreach (var id in new[] { "collapsed", "zero", "left", "fixed", "panel-item" })
            Assert.True(s.Find(id)!.IsOffscreen, id);
    }

    [Fact]
    public void Content_that_can_be_scrolled_into_view_is_not_offscreen()
    {
        var s = Snapshot(
            Box("height:40px;overflow:auto",
                Box("height:900px"),
                B("scrolled-out"),
                Box("height:0;overflow:hidden", B("collapsed-in-list")),
                Box("height:40px;overflow:auto", Box("height:500px"), B("nested"))),
            Box("height:900px"),
            B("below-window"));
        Assert.False(s.Find("scrolled-out")!.IsOffscreen);
        Assert.False(s.Find("nested")!.IsOffscreen);
        Assert.False(s.Find("below-window")!.IsOffscreen);
        Assert.True(s.Find("collapsed-in-list")!.IsOffscreen);
    }

    [Theory]
    [InlineData("ltr")]
    [InlineData("rtl")]
    public void Horizontal_scrolling_reaches_both_ends(string direction)
    {
        var f = new TextInputFixture(_ => new Div
        {
            Id = "scroller",
            Style = $"direction:{direction};width:200px;height:60px;overflow:auto;display:flex",
            Children = { B("first", "flex-shrink:0"), Box("width:900px;flex-shrink:0"), B("last", "flex-shrink:0") },
        }, "");
        var tree = f.Host.Root.Accessibility;
        Assert.False(tree.FindById("first")!.IsOffscreen);
        Assert.False(tree.FindById("last")!.IsOffscreen);
        f.Host.Root.RootElement.ById("scroller").ScrollController.JumpTo(700, 0);
        f.Frame();
        Assert.False(tree.FindById("first")!.IsOffscreen);
        Assert.False(tree.FindById("last")!.IsOffscreen);
    }

    [Fact]
    public void Inline_and_transformed_content_is_not_offscreen()
    {
        var s = Snapshot(
            new Text { Id = "inline-host", Children = { "see ", new Text("link") { Id = "inline", AriaLabel = "link" } } },
            Box("position:absolute;left:-300px;top:0;width:200px;overflow:hidden;transform:translateX(320px)", B("moved")));
        Assert.False(s.Find("inline")!.IsOffscreen);
        Assert.False(s.Find("moved")!.IsOffscreen);
    }

    [Fact]
    public void Focused_node_is_never_offscreen()
    {
        var f = new TextInputFixture(_ => Box("", Box("position:absolute;left:-5000px;top:0", B("skip"))), "");
        var tree = f.Host.Root.Accessibility;
        Assert.True(tree.FindById("skip")!.IsOffscreen);
        f.Focus("skip");
        Assert.False(tree.FindById("skip")!.IsOffscreen);
    }

    [Theory]
    [InlineData("visibility:hidden", "visibility:visible")]
    [InlineData("height:0;overflow:hidden", "height:100px;overflow:hidden")]
    public void Connected_bridge_sees_changes_that_keep_the_bounds(string closed, string open)
    {
        // 读取发生在样式重算之前：重建用的是旧样式，布局之后必须再次核对
        var f = new TextInputFixture(_ => new Div { Children = { new Div { Id = "panel", Style = closed, Children = { B("item") } } } }, "");
        var tree = f.Host.Root.Accessibility;
        tree.MinimumPushInterval = TimeSpan.Zero; // 连续变化不节流
        var bridge = new RecordingBridge();
        using var connection = tree.ConnectBridge(bridge);
        bool Exposed() => bridge.Last!.Find("item") is { IsOffscreen: false };
        Assert.False(Exposed());

        foreach (var (next, expected) in new[] { (open, true), (closed, false), (open, true) })
        {
            f.Host.Root.RootElement.ById("panel").SetInlineStyle(next);
            _ = tree.Root;
            f.Frame();
            f.Frame();
            Assert.Equal(expected, Exposed());
        }
    }

    [Fact]
    public void Offscreen_collapsed_and_hidden_nodes_strip_interactive_actions()
    {
        var f = new TextInputFixture(_ => Box("",
            B("shown"),
            Box("height:0;overflow:hidden", B("collapsed")),
            B("zero", "width:0;height:0;padding:0;border:0;min-width:0;min-height:0"),
            Box("position:absolute;left:-5000px;top:0", B("left")),
            new Button { Id = "attr-hidden", Attributes = { ["hidden"] = "" }, Children = { "attr-hidden" } }), "");
        var tree = f.Host.Root.Accessibility;

        var shown = tree.FindById("shown")!;
        Assert.False(shown.IsOffscreen);
        Assert.True(shown.VisibleBounds is { Width: > 0, Height: > 0 });
        Assert.True(shown.Actions.HasFlag(AccessibilityAction.Invoke));
        Assert.True(shown.Actions.HasFlag(AccessibilityAction.Focus));

        foreach (var id in new[] { "collapsed", "zero", "left", "attr-hidden" })
        {
            var node = tree.FindById(id)!;
            Assert.Equal(AccessibilityAction.None, node.Actions);
            Assert.False(tree.PerformAction(id, AccessibilityAction.Invoke), id);
            Assert.False(tree.PerformAction(id, AccessibilityAction.Focus), id);
        }
    }

    [Fact]
    public void Below_the_fold_items_have_empty_visible_bounds_and_scroll_forward_reveals_them()
    {
        var f = new TextInputFixture(_ => new Div
        {
            Id = "scroller",
            Style = "height:120px;overflow-y:auto",
            Children =
            {
                B("top-item", "display:block;height:40px"),
                Box("height:260px"),
                B("below-fold", "display:block;height:40px"),
            },
        }, "");
        var tree = f.Host.Root.Accessibility;

        var scroller = tree.FindById("scroller");
        Assert.NotNull(scroller);
        Assert.True(scroller!.Actions.HasFlag(AccessibilityAction.ScrollForward));
        Assert.False(scroller.Actions.HasFlag(AccessibilityAction.ScrollBackward));

        var topItem = tree.FindById("top-item")!;
        Assert.False(topItem.IsOffscreen);
        Assert.True(topItem.VisibleBounds is { Width: > 0, Height: > 0 });

        var below = tree.FindById("below-fold")!;
        Assert.False(below.IsOffscreen);
        Assert.True(below.Bounds.Height > 0);
        Assert.True(below.VisibleBounds is { IsEmpty: true });
        Assert.True(below.Actions.HasFlag(AccessibilityAction.ScrollIntoView));

        // 连续调用 ScrollForward 翻页滚动，确保 TalkBack 可把下方项滚入可见区
        var scrollerEl = f.Host.Root.RootElement.ById("scroller");
        for (int step = 0; step < 4 && (tree.FindById("below-fold")!.VisibleBounds?.IsEmpty ?? true); step++)
        {
            Assert.True(tree.PerformAction("scroller", AccessibilityAction.ScrollForward));
            scrollerEl.ScrollController.JumpTo(0, Math.Min(scrollerEl.ScrollController.MaxOffset.Y, scrollerEl.ScrollController.OffsetY + 100));
            f.Frame();
        }

        var revealed = tree.FindById("below-fold")!;
        Assert.True(revealed.VisibleBounds is { Width: > 0, Height: > 0 });
        Assert.True(tree.FindById("scroller")!.Actions.HasFlag(AccessibilityAction.ScrollBackward));
        Assert.True(tree.FindById("top-item")!.VisibleBounds is { IsEmpty: true });
    }

    [Fact]
    public void Scroll_container_clips_visible_bounds_against_its_own_viewport()
    {
        var s = Snapshot(
            Box("height:100px;overflow-y:auto",
                Box("height:80px"),
                B("partial", "display:block;height:40px"),
                B("behind-bar", "display:block;height:40px")),
            Box("height:60px", B("bottom-bar")));

        var partial = s.Find("partial")!;
        Assert.False(partial.IsOffscreen);
        Assert.NotNull(partial.VisibleBounds);
        Assert.True(partial.VisibleBounds!.Value.Height > 0 && partial.VisibleBounds.Value.Height <= 21f);
        Assert.True(partial.VisibleBounds.Value.Bottom <= 101f);

        // behind-bar 落在窗口视口内（y≈120..160），但已被 100px 滚动容器裁掉
        var behind = s.Find("behind-bar")!;
        Assert.False(behind.IsOffscreen);
        Assert.True(behind.Bounds.Height > 0);
        Assert.True(behind.VisibleBounds is { IsEmpty: true });
    }

    [Fact]
    public void Unlaid_out_element_inserted_after_layout_is_offscreen_until_next_frame()
    {
        var f = new TextInputFixture(_ => new Div { Id = "host", Children = { B("existing") } }, "");
        var tree = f.Host.Root.Accessibility;
        Assert.False(tree.FindById("existing")!.IsOffscreen);

        // 树已布局后直接挂入尚未经过 RenderPipeline 布局的新元素：边界为空，必须判为离屏且无交互动作
        var inserted = new ButtonElement();
        inserted.SetId("pending");
        inserted.InsertChildDirect(new TextNodeElement("pending"));
        f.Host.Root.RootElement.ById("host").InsertChildDirect(inserted);

        var beforeFrame = tree.FindById("pending")!;
        Assert.True(beforeFrame.IsOffscreen);
        Assert.True(beforeFrame.VisibleBounds is { IsEmpty: true });
        Assert.Equal(AccessibilityAction.None, beforeFrame.Actions);

        f.Frame();
        var afterFrame = tree.FindById("pending")!;
        Assert.False(afterFrame.IsOffscreen);
        Assert.True(afterFrame.VisibleBounds is { Width: > 0, Height: > 0 });
        Assert.True(afterFrame.Actions.HasFlag(AccessibilityAction.Invoke));
        Assert.True(afterFrame.Actions.HasFlag(AccessibilityAction.Focus));
    }

    sealed class RecordingBridge : AccessibilityBridge
    {
        public AccessibilitySnapshot? Last;
        public override bool NeedsUpdates => true;
        public override void Update(AccessibilitySnapshot snapshot) => Last = snapshot;
    }
}
