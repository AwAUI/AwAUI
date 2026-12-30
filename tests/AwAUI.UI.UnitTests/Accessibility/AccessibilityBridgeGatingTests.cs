using AwAUI.Platform;
using AwAUI.UI.Accessibility;

namespace AwAUI.UI.UnitTests.Accessibility;

/// <summary>
/// 语义树按需更新：没有辅助技术客户端时跳过重建与推送；拖动期间合并推送，指针抬起后补推。
/// </summary>
public class AccessibilityBridgeGatingTests
{
    [Fact]
    public void Bridge_without_clients_skips_rebuilds_and_catches_up_when_clients_appear()
    {
        var root = new UIRoot();
        root.Mount(new Lambda
        {
            Render = () => new Div
            {
                Children = { new Button { Id = "btn", Children = { "保存" } } },
            },
        });
        var tree = root.Accessibility;
        var bridge = new GatedAccessibilityBridge { AllowUpdates = false };
        using var connection = tree.ConnectBridge(bridge);

        // 连接时仍推一版作为初始状态（客户端可能在之后任何时刻接入）。
        Assert.Equal(1, bridge.UpdateCount);
        Assert.NotNull(bridge.SnapshotFactory);

        int builds = tree.BuildCount;
        long version = tree.Version;
        var button = root.RootElement.ById("btn")!;
        button.SetAttributeOverride("aria-label", "保存按钮");

        root.RaiseLayoutCompleted();

        // 没有客户端：不重建、不推送，但树仍然标脏（Version 已前进）。
        Assert.Equal(builds, tree.BuildCount);
        Assert.Equal(1, bridge.UpdateCount);
        Assert.True(tree.Version > version);

        // 客户端出现：下一次布局完成时补齐。
        bridge.AllowUpdates = true;
        root.RaiseLayoutCompleted();

        Assert.True(tree.BuildCount > builds);
        Assert.Equal(2, bridge.UpdateCount);
        Assert.Equal(tree.Version, bridge.LastVersion);
    }

    [Theory]
    [InlineData("display: none")]
    [InlineData("visibility: hidden")]
    public void Reading_while_the_bridge_is_paused_observes_controls_revealed_by_hover(string hidden)
    {
        var h = new PipelineHarness(new Div
        {
            Id = "panel",
            Children = [new Button { Id = "save", Children = ["Save"] }],
        }, $$"""
            #panel { height: 60px; }
            #save { {{hidden}}; }
            #panel:hover #save { display: block; visibility: visible; }
            """);
        var tree = h.Root.Accessibility;
        var bridge = new GatedAccessibilityBridge { AllowUpdates = false };
        using var connection = tree.ConnectBridge(bridge);
        Assert.Null(tree.FindById("save"));
        int builds = tree.BuildCount;

        h.El("panel").ForcedStates = PseudoStates.Hover;
        h.Root.RunFrame();
        Assert.Equal(builds, tree.BuildCount);
        Assert.NotNull(tree.FindById("save"));
        Assert.NotNull(tree.CreateSnapshot().Find("save"));
        Assert.Equal(builds + 1, tree.BuildCount);
        Assert.Equal(1, bridge.UpdateCount);

        // 读取树不应让恢复推送的桥错过这一版，也不必再重建一次。
        bridge.AllowUpdates = true;
        h.Root.RaiseLayoutCompleted();
        Assert.Equal(2, bridge.UpdateCount);
        Assert.Equal(tree.Version, bridge.LastVersion);
        Assert.Equal(builds + 1, tree.BuildCount);

        bridge.AllowUpdates = false;
        h.El("panel").ForcedStates = PseudoStates.None;
        h.Root.RunFrame();
        Assert.DoesNotContain(tree.Nodes, n => n.Id == "save");
        Assert.Null(tree.FindById("save"));
        Assert.Equal(2, bridge.UpdateCount);
    }

    [Fact]
    public void Paint_only_hover_while_the_bridge_is_paused_keeps_cached_nodes_on_read()
    {
        var h = new PipelineHarness(new Button { Id = "save", Children = ["Save"] }, """
            #save { background-color: white; }
            #save:hover { background-color: blue; }
            """);
        var tree = h.Root.Accessibility;
        var bridge = new GatedAccessibilityBridge { AllowUpdates = false };
        using var connection = tree.ConnectBridge(bridge);
        var button = tree.FindById("save");
        Assert.NotNull(button);
        int builds = tree.BuildCount;
        long version = tree.Version;
        h.El("save").ForcedStates = PseudoStates.Hover;
        h.Root.RunFrame();
        Assert.Same(button, tree.FindById("save"));
        Assert.Equal(builds, tree.BuildCount);
        Assert.Equal(version, tree.Version);
        Assert.Equal(1, bridge.UpdateCount);
    }

    [Fact]
    public void Active_pointer_coalesces_updates_until_pointer_up()
    {
        var root = new UIRoot();
        root.Mount(new Lambda
        {
            Render = () => new Div
            {
                Children = { new Button { Id = "btn", Children = { "保存" } } },
            },
        });
        var tree = root.Accessibility;
        var bridge = new GatedAccessibilityBridge();
        using var connection = tree.ConnectBridge(bridge);
        tree.MinimumPushInterval = TimeSpan.FromHours(1); // 测试里不依赖真实时间

        var button = root.RootElement.ById("btn")!;
        var down = new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, new Point(0, 0),
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero);
        root.Input.DispatchPointer(down, button);
        Assert.True(root.Input.HasActivePointers);

        button.SetAttributeOverride("aria-label", "拖动中");
        root.RaiseLayoutCompleted();

        // 活动指针期间：本次更新被合并，不重建也不推送。
        Assert.Equal(1, bridge.UpdateCount);

        var up = new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, new Point(0, 0),
            PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(16));
        root.Input.DispatchPointer(up, button);
        Assert.False(root.Input.HasActivePointers);

        // 抬起后的下一次布局完成立即补推最终状态。
        root.RaiseLayoutCompleted();
        Assert.Equal(2, bridge.UpdateCount);
        Assert.Equal(tree.Version, bridge.LastVersion);
    }

    [Fact]
    public void Snapshot_factory_pulls_current_state_after_skipped_updates()
    {
        var root = new UIRoot();
        root.Mount(new Lambda
        {
            Render = () => new Div
            {
                Children = { new Button { Id = "btn", Children = { "保存" } } },
            },
        });
        var tree = root.Accessibility;
        var bridge = new GatedAccessibilityBridge { AllowUpdates = false };
        using var connection = tree.ConnectBridge(bridge);

        int builds = tree.BuildCount;
        var button = root.RootElement.ById("btn")!;
        button.SetAttributeOverride("aria-label", "保存按钮");
        root.RaiseLayoutCompleted();
        Assert.Equal(builds, tree.BuildCount);

        // 模拟客户端首次接入（WM_GETOBJECT）：按需拉取，补齐跳过的更新。
        var factory = bridge.SnapshotFactory;
        Assert.NotNull(factory);
        var snapshot = factory!();

        Assert.True(tree.BuildCount > builds);
        Assert.Equal(tree.Version, snapshot.Version);
        Assert.Equal("保存按钮", snapshot.Find("btn")!.Name);
    }

    [Fact]
    public void Disconnect_clears_snapshot_factory()
    {
        var root = new UIRoot();
        root.Mount(new Lambda { Render = () => new Div { Children = { new Button { Id = "btn", Children = { "x" } } } } });
        var bridge = new GatedAccessibilityBridge();
        var connection = root.Accessibility.ConnectBridge(bridge);
        Assert.NotNull(bridge.SnapshotFactory);
        connection.Dispose();
        Assert.Null(bridge.SnapshotFactory);
    }

    sealed class GatedAccessibilityBridge : AccessibilityBridge
    {
        public bool AllowUpdates { get; set; } = true;
        public int UpdateCount { get; private set; }
        public long LastVersion { get; private set; }

        public override bool NeedsUpdates => AllowUpdates;

        public override void Update(AccessibilitySnapshot snapshot)
        {
            UpdateCount++;
            LastVersion = snapshot.Version;
        }
    }
}
