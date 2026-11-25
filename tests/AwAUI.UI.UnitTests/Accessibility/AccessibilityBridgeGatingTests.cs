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
