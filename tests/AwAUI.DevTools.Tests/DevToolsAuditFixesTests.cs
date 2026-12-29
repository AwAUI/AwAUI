using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Css;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools.Tests;

/// <summary>
/// 针对 DevTools 面板、停靠宿主与 UI 运行时审计修复的专项回归测试。
/// </summary>
public partial class DevToolsAuditFixesTests
{
    sealed partial class StatefulApp : Component
    {
        public int MountCount;
        public int UnmountCount;
        public readonly State<int> Counter = new(42);

        protected override void OnMount() => MountCount++;
        protected override void OnUnmount() => UnmountCount++;

        protected override Node Build() => new Div
        {
            Id = "user-root",
            Children = [new UIText { Id = "user-val", Children = ["val:" + Counter.Value] }],
        };
    }

    [Fact]
    public void DevToolsDockHost_preserves_hosted_app_fiber_when_docking_left_and_toggling()
    {
        var platform = new HeadlessPlatform();
        var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        var userApp = new StatefulApp();
        using var host = AwApp.CreateHost(platform, new WindowOptions { Title = "DockKey", Size = new Size(800, 600) }, backend, textEngine, userApp);
        using var dock = DevToolsDockHost.Attach(host, new DevToolsDockOptions { Position = DockPosition.Right, OpenInitially = false });
        platform.RunFrame();

        int mountsBefore = userApp.MountCount;
        int unmountsBefore = userApp.UnmountCount;
        userApp.Counter.Value = 99;
        platform.RunFrame();

        // 打开右侧 → 切左侧 → 切底部 → 关闭 → 直接左侧打开：用户应用始终不得卸载重挂
        dock.Open();
        platform.RunFrame();
        dock.SetPosition(DockPosition.Left);
        platform.RunFrame();
        dock.SetPosition(DockPosition.Bottom);
        platform.RunFrame();
        dock.Close();
        platform.RunFrame();
        dock.SetPosition(DockPosition.Left);
        dock.Open();
        platform.RunFrame();

        Assert.Equal(mountsBefore, userApp.MountCount);
        Assert.Equal(unmountsBefore, userApp.UnmountCount);
        Assert.Equal(99, userApp.Counter.Value);
    }

    [Fact]
    public void DevToolsDockHost_undock_does_not_mutate_shared_options_or_double_toggle_shortcut()
    {
        var platform = new HeadlessPlatform();
        var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        using var host = AwApp.CreateHost(platform, new WindowOptions { Title = "UndockOpts", Size = new Size(800, 600) }, backend, textEngine, new Div { Id = "root-div" });

        var sharedPanelOptions = new DevToolsPanelOptions { OpenOnInspect = true, ToggleOnShortcut = true };
        var dockOptions = new DevToolsDockOptions { Position = DockPosition.Right, OpenInitially = true };
        dockOptions.WithUndock(platform, backend, textEngine, sharedPanelOptions);
        using var dock = DevToolsDockHost.Attach(host, dockOptions);
        platform.RunFrame();

        var undocked = dock.Undock();
        Assert.NotNull(undocked);
        platform.RunFrame();
        Assert.True(dock.IsUndocked);
        // 原始共享选项不得被 Undock 原地改写
        Assert.True(sharedPanelOptions.OpenOnInspect);
        Assert.True(sharedPanelOptions.ToggleOnShortcut);

        // 模拟快捷键开关（Ctrl+Shift+I）：经窗口原生按键入口进入 UIDevTools.HandleKey，应只关闭一次
        ((HeadlessWindow)host.Window).SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyI, KeyModifiers.Control | KeyModifiers.Shift, false, 0, TimeSpan.Zero));
        platform.RunFrame();
        platform.RunFrame();
        Assert.False(dock.IsUndocked);
        Assert.False(dock.IsOpen);
    }

    [Fact]
    public void RelatedTimeline_updates_when_pinned_frame_changes()
    {
        using var h = new Harness();
        h.Open();
        var m = h.Model;
        h.ClickPanel(h.PanelById("dt-panel-performance")!);
        h.Settle();

        m.PinFrame(new PerfFrameEntry { FrameId = 10, Timestamp = 10_000, TotalMs = 12 });
        h.Settle();
        var timeline1 = h.PanelById("dt-related-timeline");
        Assert.NotNull(timeline1);
        Assert.Contains("Frame #10", timeline1!.TextContent);

        m.PinFrame(new PerfFrameEntry { FrameId = 25, Timestamp = 20_000, TotalMs = 24 });
        h.Settle();
        var timeline2 = h.PanelById("dt-related-timeline");
        Assert.NotNull(timeline2);
        Assert.Contains("Frame #25", timeline2!.TextContent);
    }

    [Fact]
    public void ElementStyleInspector_marks_overridden_inline_declarations()
    {
        var sheet = StyleSheet.Parse("#target { color: blue !important; }", "override.css");
        var root = new Div { Id = "target", Style = "color: red; padding: 4px;" };
        using var h = new Harness(root: root, sheets: new[] { sheet });
        var target = h.AppById("target");

        var matched = h.App.DevTools!.Target.Styles!.GetMatchedRules(target.UniqueId);
        Assert.NotNull(matched);
        var colorDecl = matched!.Inline.FirstOrDefault(d => d.Name == "color");
        var padDecl = matched.Inline.FirstOrDefault(d => d.Name == "padding");
        Assert.NotNull(colorDecl);
        Assert.NotNull(padDecl);
        Assert.Equal(StyleDeclarationStatus.Overridden, colorDecl!.Status);
        Assert.Equal(StyleDeclarationStatus.Active, padDecl!.Status);
    }

    [Fact]
    public void ElementInspectableTree_keeps_TrackInvalidation_off_until_Layout_domain_enabled()
    {
        using var h = new Harness();
        var child = h.AppById("increment");
        var root = h.App.Root.RootElement;

        // 1. 仅附加 DevTools 但未启用 Layout 域时，不记录 invalidatedBy（保留宿主标脏快路径）
        JsonObject? beforeInfo = null;
        h.P.Client.Call("Tree.setAttribute",
            new JsonObject { ["nodeId"] = child.UniqueId, ["name"] = "style", ["value"] = "width: 101px" }, null, null);
        h.P.Client.Call("Layout.getLayoutInfo", new JsonObject { ["nodeId"] = root.UniqueId }, null, r => beforeInfo = r.ResultObject);
        h.Frames(1);
        Assert.NotNull(beforeInfo);
        Assert.Null(beforeInfo!["invalidatedBy"]);

        // 2. 启用 Layout 域后，立即开始记录 invalidatedBy
        bool enabled = false;
        h.P.Client.Call("Layout.enable", null, null, r => enabled = !r.IsError);
        h.Settle();
        Assert.True(enabled);

        JsonObject? enabledInfo = null;
        h.P.Client.Call("Tree.setAttribute",
            new JsonObject { ["nodeId"] = child.UniqueId, ["name"] = "style", ["value"] = "width: 102px" }, null, null);
        h.P.Client.Call("Layout.getLayoutInfo", new JsonObject { ["nodeId"] = root.UniqueId }, null, r => enabledInfo = r.ResultObject);
        h.Frames(1);
        Assert.NotNull(enabledInfo?["invalidatedBy"]);

        // 3. 停用 Layout 域后，重新关闭标脏追踪
        bool disabled = false;
        h.P.Client.Call("Layout.disable", null, null, r => disabled = !r.IsError);
        h.Settle();
        Assert.True(disabled);

        JsonObject? afterInfo = null;
        h.P.Client.Call("Tree.setAttribute",
            new JsonObject { ["nodeId"] = child.UniqueId, ["name"] = "style", ["value"] = "width: 103px" }, null, null);
        h.P.Client.Call("Layout.getLayoutInfo", new JsonObject { ["nodeId"] = root.UniqueId }, null, r => afterInfo = r.ResultObject);
        h.Frames(1);
        Assert.NotNull(afterInfo);
        Assert.Null(afterInfo!["invalidatedBy"]);
    }

    [Fact]
    public void ElementResourceInspector_excludes_docked_devtools_elements_from_memory_snapshot()
    {
        var platform = new HeadlessPlatform();
        var backend = new SoftwareRenderBackend();
        var textEngine = Harness.CreateTextEngine();
        using var host = AwApp.CreateHost(platform, new WindowOptions { Title = "MemClean", Size = new Size(800, 600) }, backend, textEngine,
            new Div { Id = "app-box", Children = [new UIText { Children = ["hello"] }] });
        using var dock = DevToolsDockHost.Attach(host, new DevToolsDockOptions { Position = DockPosition.Right, OpenInitially = false });
        platform.RunFrame();

        var resources = host.DevTools!.Target.Resources!;
        var snapClosed = resources.TakeMemorySnapshot(1, "closed");

        dock.Open();
        platform.RunFrame();
        platform.RunFrame();
        var snapOpen = resources.TakeMemorySnapshot(2, "open");

        // 停靠面板打开后会向 UIRoot 插入大量内部元素，但宿主内存快照的元素计数必须排除 DevTools 自身
        Assert.Equal(snapClosed.ElementCount, snapOpen.ElementCount);
        Assert.Equal(snapClosed.ComponentCount, snapOpen.ComponentCount);
    }

    [Fact]
    public void Scrolling_tree_and_typing_console_prompt_do_not_bump_heavy_revisions()
    {
        using var h = new Harness();
        h.Open();
        var m = h.Model;
        h.Settle();

        m.SetTreeViewport(20f); // 确保存在可滚动空间
        int treeRevBefore = m.TreeRevision.Value;
        int scrollRevBefore = m.TreeScrollRevision.Value;
        m.ScrollTreeTo(10f);
        Assert.Equal(treeRevBefore, m.TreeRevision.Value);
        Assert.True(m.TreeScrollRevision.Value > scrollRevBefore);

        int consoleRevBefore = m.ConsoleRevision.Value;
        int promptRevBefore = m.ConsolePromptRevision.Value;
        m.SetConsoleCommandDraft("help");
        Assert.Equal(consoleRevBefore, m.ConsoleRevision.Value);
        Assert.True(m.ConsolePromptRevision.Value > promptRevBefore);
    }
}
