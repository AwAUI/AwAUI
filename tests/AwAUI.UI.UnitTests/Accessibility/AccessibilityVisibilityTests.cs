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

    sealed class RecordingBridge : AccessibilityBridge
    {
        public AccessibilitySnapshot? Last;
        public override bool NeedsUpdates => true;
        public override void Update(AccessibilitySnapshot snapshot) => Last = snapshot;
    }
}
