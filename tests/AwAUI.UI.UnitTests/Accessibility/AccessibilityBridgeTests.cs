using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI.Accessibility;

namespace AwAUI.UI.UnitTests.Accessibility;

/// <summary>design/10「平台桥」：无头桥接收快照，并把动作回传给元素的既有行为。</summary>
public partial class AccessibilityBridgeTests
{
    [Fact]
    public void Headless_bridge_invokes_focus_set_value_and_increment_through_element_behavior()
    {
        int clicks = 0, ups = 0, downs = 0;
        var root = new UIRoot();
        root.Mount(new Lambda
        {
            Render = () => new Div
            {
                Children =
                {
                    new Button { Id = "btn", OnClick = _ => clicks++, Children = { "保存" } },
                    new Input { Id = "field" },
                    new Div
                    {
                        Id = "slider",
                        Role = Role.Slider,
                        TabIndex = 0,
                        Attributes = { ["aria-valuenow"] = "5", ["aria-valuemin"] = "0", ["aria-valuemax"] = "10" },
                        OnKeyDown = e =>
                        {
                            if (e.Key == "ArrowUp") ups++;
                            else if (e.Key == "ArrowDown") downs++;
                        },
                    },
                },
            },
        });

        var tree = root.Accessibility;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);

        Assert.Equal(1, bridge.UpdateCount);
        Assert.NotNull(bridge.LastSnapshot);
        Assert.Equal("保存", bridge.Find("btn")!.Name);

        Assert.True(bridge.Perform(AccessibilityActionKind.Invoke, "btn"));
        Assert.Equal(1, clicks);
        Assert.Single(bridge.Requests);

        Assert.True(bridge.Perform(AccessibilityActionKind.Focus, "btn"));
        Assert.Same(root.RootElement.ById("btn"), root.FocusManager.FocusedElement);

        Assert.True(bridge.Perform(AccessibilityActionKind.SetValue, "field", "hello"));
        Assert.Equal("hello", ((InputElement)root.RootElement.ById("field")).Value);

        var slider = tree.FindById("slider")!;
        Assert.True(slider.Actions.HasFlag(AccessibilityAction.Increment));
        Assert.True(slider.Actions.HasFlag(AccessibilityAction.Decrement));
        Assert.True(bridge.Perform(AccessibilityActionKind.Increment, "slider"));
        Assert.True(bridge.Perform(AccessibilityActionKind.Decrement, "slider"));
        Assert.Equal(1, ups);
        Assert.Equal(1, downs);
    }

    /// <summary>
    /// 受控输入框（Value + OnInput 写回状态）：辅助技术的 SetValue（AT-SPI EditableText、UIA ValuePattern）必须作为用户编辑
    /// 派发 input，否则状态不更新，下一次重建把元素值还原成旧状态。Linux 容器里用 libatspi 的 InsertText 实测发现。
    /// </summary>
    [Fact]
    public void Set_value_from_assistive_technology_reaches_a_controlled_input_and_survives_rebuilds()
    {
        var root = new UIRoot();
        var view = new ControlledField();
        root.Mount(view);
        root.RunFrame();

        var tree = root.Accessibility;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        var field = (InputElement)root.RootElement.ById("field");

        Assert.True(bridge.Perform(AccessibilityActionKind.SetValue, "field", "Grüße 👋🏽!"));
        Assert.Equal(new[] { "Grüße 👋🏽!" }, view.Inputs);
        Assert.Equal("Grüße 👋🏽!", view.Draft.Value);
        // 元素没有焦点：不会再有失焦，change 随 input 一起派发
        Assert.Equal(new[] { "Grüße 👋🏽!" }, view.Changes);

        // 任何重建（这里是无关状态变化）都不能把辅助技术写入的值还原
        view.Unrelated.Value++;
        root.RunFrame();
        Assert.Equal("Grüße 👋🏽!", field.Value);
        Assert.Equal("Grüße 👋🏽!", bridge.Find("field")!.Text!.Value);

        // 有焦点时只派发 input；change 留给失焦
        Assert.True(field.Focus());
        Assert.True(bridge.Perform(AccessibilityActionKind.SetValue, "field", "second"));
        Assert.Equal(new[] { "Grüße 👋🏽!", "second" }, view.Inputs);
        Assert.Single(view.Changes);
        Assert.Equal("second", field.Value);
        Assert.Equal(field.Value.Length, field.SelectionFocus);
    }

    sealed partial class ControlledField : Component
    {
        public readonly State<string> Draft = new("old");
        public readonly State<int> Unrelated = new(0);
        public readonly List<string> Inputs = new();
        public readonly List<string> Changes = new();

        protected override Node Build() => new Div
        {
            Children =
            {
                new Text("rebuilds: " + Unrelated.Value),
                new Input
                {
                    Id = "field",
                    AriaLabel = "Draft",
                    Value = Draft.Value,
                    OnInput = e =>
                    {
                        Inputs.Add(e.Value);
                        Draft.Value = e.Value;
                    },
                    OnChange = e => Changes.Add(e.Value),
                },
            },
        };
    }

    [Fact]
    public void Actions_are_rejected_when_not_available_or_when_disabled()
    {
        bool clicked = false;
        var root = new UIRoot();
        root.Mount(new Lambda
        {
            Render = () => new Div
            {
                Children =
                {
                    new Button
                    {
                        Id = "disabled",
                        Disabled = true,
                        OnClick = _ => clicked = true,
                        Children = { "不可用" },
                    },
                    new Div { Id = "plain" },
                },
            },
        });
        var tree = root.Accessibility;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);

        var disabled = tree.FindById("disabled")!;
        Assert.True(disabled.State.HasFlag(AccessibilityState.Disabled));
        Assert.False(bridge.Perform(AccessibilityActionKind.Invoke, "disabled"));
        Assert.False(clicked);

        var plain = tree.FindById("plain");
        Assert.Null(plain); // 无可访问名称、角色、焦点或动作：装饰性盒子不产生节点
        Assert.False(bridge.Perform(AccessibilityActionKind.Focus, "plain"));
    }

    [Fact]
    public void Scroll_into_view_action_scrolls_the_container_and_bounds_follow_the_scroll()
    {
        var (host, _, clock) = ScrollSupport.Create(new ScrollSupport.ListApp { Rows = 40 });
        var root = host.Root;
        var tree = root.Accessibility;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);

        var scroller = root.RootElement.ById("scroller");
        var viewport = scroller.GetBoundingClientRect();
        var before = tree.FindById("row-20")!.Bounds;
        Assert.True(before.Top >= viewport.Bottom - 0.5f, "row should start below the scrollport");

        Assert.True(bridge.Perform(AccessibilityActionKind.ScrollIntoView, "row-20"));
        ScrollSupport.Settle(host, clock);

        Assert.True(scroller.ScrollController.OffsetY > 0, "the action should scroll the nearest container");
        var after = tree.FindById("row-20")!.Bounds;
        Assert.True(after.Top < before.Top);
        Assert.InRange(after.Top, viewport.Top - 1, viewport.Bottom + 1);
        Assert.InRange(after.Bottom, viewport.Top - 1, viewport.Bottom + 1);
        Assert.Equal(tree.Version, bridge.LastSnapshot!.Version);
    }

    [Fact]
    public void Frames_without_semantic_or_geometry_changes_do_not_rebuild_or_push_snapshots()
    {
        var (host, _, clock) = ScrollSupport.Create(new ScrollSupport.ListApp { Rows = 40 });
        var tree = host.Root.Accessibility;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        ScrollSupport.Settle(host, clock);

        long version = tree.Version;
        int updates = bridge.UpdateCount, builds = tree.BuildCount;
        for (int i = 0; i < 5; i++)
        {
            // 无变化的帧（LayoutCompleted 仍会触发）：Version 不前进，平台桥才能按 Version 增量。
            host.Root.RaiseLayoutCompleted();
            ScrollSupport.Step(host, clock);
        }
        Assert.Equal(version, tree.Version);
        Assert.Equal(updates, bridge.UpdateCount);
        Assert.Equal(builds, tree.BuildCount);

        // 滚动改变了边界：下一帧重建并推送。
        host.Root.RootElement.ById("scroller").ScrollController.ScrollTo(0, 80);
        ScrollSupport.Settle(host, clock);
        Assert.True(bridge.UpdateCount > updates);
        Assert.Equal(tree.Version, bridge.LastSnapshot!.Version);
    }

    [Fact]
    public void Hover_that_only_changes_paint_keeps_the_semantic_tree()
    {
        var h = new PipelineHarness(new Button { Id = "save", Children = ["Save"] }, """
            #save { width: 110px; height: 32px; background-color: white; }
            #save:hover { background-color: blue; }
            """);
        var tree = h.Root.Accessibility;
        tree.MinimumPushInterval = TimeSpan.Zero;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        var old = tree.FindById("save");
        int updates = bridge.UpdateCount;
        long version = tree.Version;
        h.El("save").ForcedStates = PseudoStates.Hover;
        h.Root.RunFrame();
        Assert.Same(old, tree.FindById("save"));
        Assert.Equal(updates, bridge.UpdateCount);
        Assert.Equal(version, tree.Version);
        h.El("save").ForcedStates = PseudoStates.None;
        h.Root.RunFrame();
        Assert.Same(old, tree.FindById("save"));
        Assert.True(h.El("save").Focus());
        h.Root.RunFrame();
        Assert.True(tree.FindById("save")!.State.HasFlag(AccessibilityState.Focused));
        Assert.True(bridge.UpdateCount > updates);
    }

    [Theory]
    [InlineData("display: none")]
    [InlineData("visibility: hidden")]
    public void Hover_revealing_controls_still_changes_the_semantic_tree(string hidden)
    {
        var h = new PipelineHarness(new Div
        {
            Id = "panel",
            Children = [new Div { Class = "wrap", Children = [new Button { Id = "close", Children = ["Close"] }] }],
        }, $$"""
            #panel { height: 60px; }
            .wrap { {{hidden}}; }
            #panel:hover .wrap { display: block; visibility: visible; }
            """);
        var tree = h.Root.Accessibility;
        tree.MinimumPushInterval = TimeSpan.Zero;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        Assert.Null(tree.FindById("close"));
        h.El("panel").ForcedStates = PseudoStates.Hover;
        h.Root.RunFrame();
        Assert.Contains(bridge.LastSnapshot!.Nodes, n => n.Id == "close");
        h.El("panel").ForcedStates = PseudoStates.None;
        h.Root.RunFrame();
        Assert.DoesNotContain(bridge.LastSnapshot!.Nodes, n => n.Id == "close");
    }

    [Fact]
    public void Hover_making_a_container_scrollable_exposes_its_scroll_actions()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "panel",
            Children = [new Div { Style = "width: 20px; height: 200px;" }],
        }, """
            #panel { width: 120px; height: 60px; overflow: hidden; }
            #panel:hover { overflow: auto; }
            """);
        var tree = h.Root.Accessibility;
        tree.MinimumPushInterval = TimeSpan.Zero;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        Assert.Null(tree.FindById("panel"));
        h.El("panel").ForcedStates = PseudoStates.Hover;
        h.Root.RunFrame();
        Assert.True(tree.FindById("panel")?.Actions.HasFlag(AccessibilityAction.ScrollForward));
        h.El("panel").ForcedStates = PseudoStates.None;
        h.Root.RunFrame();
        Assert.Null(tree.FindById("panel"));
    }

    [Fact]
    public void Pure_scroll_refreshes_geometry_and_actions_without_rebuilding_semantics_or_mutating_old_nodes()
    {
        var (host, _, clock) = ScrollSupport.Create(new ScrollSupport.ListApp { Rows = 40 });
        var tree = host.Root.Accessibility;
        tree.MinimumPushInterval = TimeSpan.Zero;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        ScrollSupport.Settle(host, clock);
        var original = tree.FindById("row-0")!;
        var parent = original.Parent!;
        var oldBounds = original.Bounds;
        int builds = tree.BuildCount;
        var before = bridge.LastSnapshot!;
        var scroller = host.Root.RootElement.ById("scroller");
        scroller.ScrollController.JumpTo(0, 180);
        ScrollSupport.Step(host, clock);
        var current = tree.FindById("row-0")!;
        Assert.NotSame(current, original);
        Assert.Equal(oldBounds, original.Bounds);
        Assert.Same(parent, original.Parent);
        Assert.Contains(original, parent.Children);
        Assert.Same(tree.FindById("scroller"), current.Parent);
        Assert.Contains(current, current.Parent!.Children);
        Assert.Equal(oldBounds.Y - 180, current.Bounds.Y);
        Assert.True(current.VisibleBounds!.Value.IsEmpty);
        Assert.False(parent.Actions.HasFlag(AccessibilityAction.ScrollBackward));
        Assert.True(current.Parent.Actions.HasFlag(AccessibilityAction.ScrollBackward));
        Assert.True(bridge.LastSnapshot!.Version > before.Version);
        Assert.Equal(tree.Version, bridge.LastSnapshot.Version);
        Assert.Equal(builds, tree.BuildCount);
        Assert.True(scroller.Children[0].Focus());
        scroller.ScrollController.JumpTo(0, 220);
        ScrollSupport.Step(host, clock);
        Assert.True(tree.FindById("row-0")!.State.HasFlag(AccessibilityState.Focused));
        Assert.True(tree.BuildCount > builds);
    }

    [Fact]
    public void Scroll_keeps_the_first_match_and_both_branches_when_ids_are_duplicated()
    {
        var (host, _, clock) = ScrollSupport.Create(new Div
        {
            Id = "scroller", Class = "scroller", Children =
            [
                new Div { Id = "duplicate", TabIndex = 0, Style = "height:150px", Children = [new Button { Id = "first" }] },
                new Div { Id = "duplicate", TabIndex = 0, Style = "height:150px", Children = [new Button { Id = "second" }] },
            ],
        });
        var tree = host.Root.Accessibility;
        tree.MinimumPushInterval = TimeSpan.Zero;
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        host.Root.RootElement.ById("scroller").ScrollController.JumpTo(0, 100);
        ScrollSupport.Step(host, clock);
        var parents = tree.Nodes.Where(n => n.Id == "duplicate").ToArray();
        Assert.Equal(2, parents.Length);
        Assert.Same(parents[0], tree.FindById("duplicate"));
        Assert.Same(parents[0], tree.FindById("first")!.Parent);
        Assert.Same(parents[1], tree.FindById("second")!.Parent);
    }

    [Fact]
    public void Scroll_into_view_is_only_offered_inside_a_scroll_container()
    {
        var root = new UIRoot();
        root.Mount(new Lambda { Render = () => new Div { Children = { new Button { Id = "plain", Children = { "x" } } } } });
        Assert.False(root.Accessibility.FindById("plain")!.Actions.HasFlag(AccessibilityAction.ScrollIntoView));
    }
}
