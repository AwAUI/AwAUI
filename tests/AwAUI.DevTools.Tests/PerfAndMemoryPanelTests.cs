using System;
using System.Linq;
using AwAUI.Css;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.DevTools.Tests;

/// <summary>
/// 内置 DevTools 的 Performance 与 Memory 面板端到端测试：
/// 覆盖面板切换、实时帧流与录制、FPS/CPU/帧耗时拆解、内存快照/Diff/泄漏告警与强制 GC。
/// </summary>
public partial class PerfAndMemoryPanelTests
{
    sealed partial class GrowingListApp : Component
    {
        public readonly State<int> ItemCount = new(2);

        protected override Node Build()
        {
            var children = new NodeList();
            int count = ItemCount.Value;
            for (int i = 0; i < count; i++)
                children.Add(new ItemRow(i) { Key = i });
            return new Div { Id = "grow-root", Children = children };
        }
    }

    sealed partial class ItemRow : Component
    {
        readonly int _index;
        public ItemRow(int index) => _index = index;

        protected override Node Build() => new Div
        {
            Class = "item-row",
            Children = [new UIText { Children = ["Item " + _index] }],
        };
    }

    [Fact]
    public void Performance_panel_streams_frames_records_and_renders_metrics()
    {
        using var h = new Harness();
        h.Open();
        var model = h.Model;

        // 切换到 Performance 面板
        h.ClickPanel(h.PanelById("dt-panel-performance")!);
        Assert.Equal(PanelTab.Performance, model.ActivePanel);
        Assert.NotNull(h.PanelById("dt-perf-view"));
        Assert.True(model.PerfRealtime);

        // 触发应用渲染数帧，验证实时推送与可视化渲染
        for (int i = 0; i < 4; i++)
        {
            h.App.RequestFrame();
            h.Frames(2);
        }
        h.Settle();

        Assert.True(model.PerfTotalFrames >= 4, "total frames: " + model.PerfTotalFrames);
        Assert.NotEmpty(model.PerfHistory);
        Assert.NotNull(model.PerfLastFrame);
        Assert.NotNull(h.PanelById("dt-perf-fps"));
        Assert.NotNull(h.PanelById("dt-perf-cpu"));
        Assert.NotNull(h.PanelById("dt-perf-frametime"));
        Assert.NotNull(h.PanelById("dt-perf-dropped"));
        Assert.NotNull(h.PanelById("dt-perf-chart"));
        Assert.NotNull(h.PanelById("dt-perf-phases"));
        Assert.Contains("Build", h.PanelById("dt-perf-phases")!.TextContent);
        Assert.Contains("Style", h.PanelById("dt-perf-phases")!.TextContent);
        Assert.Contains("Layout", h.PanelById("dt-perf-phases")!.TextContent);
        Assert.Contains("Paint", h.PanelById("dt-perf-phases")!.TextContent);
        Assert.Contains("Raster", h.PanelById("dt-perf-phases")!.TextContent);

        var sample = model.PerfHistory[^2];
        h.ClickPanel(h.PanelById("dt-sample-" + sample.FrameId)!);
        Assert.Equal(sample.FrameId, model.PinnedFrame?.FrameId);
        h.ClickPanel(h.PanelById("dt-perf-slowest")!);
        var pinned = Assert.IsType<PerfFrameEntry>(model.PinnedFrame);
        h.App.RequestFrame();
        h.Frames(3);
        Assert.Same(pinned, model.PinnedFrame);
        Assert.Contains("Pinned frame #" + pinned.FrameId, h.PanelById("dt-perf-phases")!.TextContent);
        h.ClickPanel(h.PanelById("dt-perf-follow")!);
        Assert.Null(model.PinnedFrame);
        Assert.Contains("Latest frame #", h.PanelById("dt-perf-phases")!.TextContent);
        Assert.Null(h.PanelById("dt-crumbs"));

        // Perf.frame 不应刷屏事件日志
        Assert.DoesNotContain(model.Log, entry => entry.Method == "Perf.frame");

        // 开始录制 → 推进几帧 → 停止录制并显示录制汇总
        h.ClickPanel(h.PanelById("dt-perf-record")!);
        Assert.True(model.PerfRecording);
        Assert.NotNull(h.PanelById("dt-perf-rec-badge"));
        for (int i = 0; i < 3; i++)
        {
            h.App.RequestFrame();
            h.Frames(2);
        }
        h.Settle();

        h.ClickPanel(h.PanelById("dt-perf-record")!);
        Assert.False(model.PerfRecording);
        Assert.NotNull(model.LastRecording);
        Assert.True(model.LastRecording!.FrameCount >= 3);
        var recBanner = h.PanelById("dt-perf-recording-summary");
        Assert.NotNull(recBanner);
        Assert.Contains("frames", recBanner!.TextContent);
        Assert.True(model.ReviewingRecording);
        Assert.Equal(model.LastRecording.FrameCount, model.RecordedFrames.Count);
        Assert.Equal(model.RecordedFrames.Max(x => x.TotalMs), model.DisplayFrame!.TotalMs);
        var peak = model.DisplayFrame.FrameId;
        Assert.Contains("Frame #" + peak, model.AgentReport());
        h.App.RequestFrame();
        h.Settle();
        Assert.Equal(peak, model.DisplayFrame!.FrameId);
        h.ClickPanel(h.PanelById("dt-perf-follow")!);
        Assert.False(model.ReviewingRecording);
        h.ClickPanel(h.PanelById("dt-perf-review")!);
        Assert.Equal(peak, model.DisplayFrame!.FrameId);

        // 离开 Performance 面板后关闭实时帧流
        h.ClickPanel(h.PanelById("dt-panel-elements")!);
        Assert.Equal(PanelTab.Elements, model.ActivePanel);
        Assert.False(model.PerfRealtime);
    }

    [Fact]
    public void Memory_panel_captures_snapshots_diffs_detects_leak_trend_and_runs_force_gc()
    {
        var app = new GrowingListApp();
        using var h = new Harness(root: app, sheets: Array.Empty<StyleSheet>());
        h.Open();
        var model = h.Model;

        // 切换到 Memory 面板
        h.ClickPanel(h.PanelById("dt-panel-memory")!);
        Assert.Equal(PanelTab.Memory, model.ActivePanel);
        Assert.NotNull(h.PanelById("dt-mem-view"));
        Assert.NotNull(model.Memory);
        Assert.True(model.Memory!.ManagedBytes > 0);
        Assert.NotNull(h.PanelById("dt-mem-managed"));
        Assert.NotNull(h.PanelById("dt-mem-workingset"));
        Assert.NotNull(h.PanelById("dt-mem-gc-counts"));
        Assert.NotNull(h.PanelById("dt-mem-alloc-rate"));
        Assert.NotNull(h.PanelById("dt-mem-resources"));

        // 快照 1（基线）
        h.ClickPanel(h.PanelById("dt-mem-snapshot")!);
        Assert.Single(model.MemorySnapshots);
        long first = model.MemorySnapshots[0].Id;
        h.ClickPanel(h.PanelById("dt-mem-lock")!);
        Assert.True(model.BaselineLocked);
        Assert.NotNull(h.PanelById("dt-mem-next"));
        Assert.Contains("Capture & compare", h.PanelById("dt-mem-snapshot")!.TextContent);

        // 模拟应用增长节点与组件
        app.ItemCount.Value = 15;
        h.Settle();

        // 快照 2：自动对比快照 1 与 2
        h.ClickPanel(h.PanelById("dt-mem-snapshot")!);
        Assert.Equal(2, model.MemorySnapshots.Count);
        Assert.NotNull(model.MemoryDiff);
        Assert.True(model.MemoryDiff!.ElementsDelta > 0);
        Assert.True(model.MemoryDiff.ComponentsDelta >= 13);
        Assert.True(model.MemoryDiff.HasSuspectedLeak);
        Assert.NotNull(h.PanelById("dt-mem-diff"));
        Assert.NotNull(h.PanelById("dt-mem-leak-alert"));
        Assert.Contains("ItemRow", h.PanelById("dt-mem-diff-components")!.TextContent);

        // 快照 3：继续增长，触发多快照单调递增泄漏趋势告警
        app.ItemCount.Value = 30;
        h.Settle();
        h.ClickPanel(h.PanelById("dt-mem-snapshot")!);
        Assert.Equal(3, model.MemorySnapshots.Count);
        Assert.Equal(first, model.MemoryDiff!.BaselineId);
        Assert.Equal(model.MemorySnapshots[^1].Id, model.MemoryDiff.CurrentId);
        Assert.Contains("componentsDelta=", model.AgentReport());
        Assert.True(model.MemoryTrendSuspected);
        Assert.Contains("Repeated growth across snapshots", h.PanelById("dt-mem-leak-alert")!.TextContent);

        // 触发 Force GC 并显示回收摘要
        h.ClickPanel(h.PanelById("dt-mem-gc")!);
        Assert.NotNull(model.LastGcSummary);
        Assert.NotNull(h.PanelById("dt-mem-gc-result"));

        // 清空快照
        h.ClickPanel(h.PanelById("dt-mem-clear")!);
        Assert.Empty(model.MemorySnapshots);
        Assert.False(model.BaselineLocked);
        Assert.Null(model.MemoryDiff);
        Assert.False(model.MemoryTrendSuspected);
    }

    [Fact]
    public void DockHost_also_supports_switching_to_performance_and_memory_panels()
    {
        using var h = new Harness(attach: false);
        var dock = DevToolsDockHost.Attach(h.App, new Div { Id = "docked-content", Children = [new UIText { Children = ["App"] }] },
            new DevToolsDockOptions { OpenInitially = true, InitialSize = 480 });
        try
        {
            h.App.Mount(dock);
            h.Settle();
            Assert.NotNull(dock.Model);

            dock.Model!.SetPanelTab(PanelTab.Performance);
            h.Settle();
            Assert.Equal(PanelTab.Performance, dock.Model.ActivePanel);
            Assert.NotNull(Harness.Descendants(h.App.Root.RootElement).FirstOrDefault(e => e.Id == "dt-perf-view"));

            dock.Model.SetPanelTab(PanelTab.Memory);
            h.Settle();
            Assert.Equal(PanelTab.Memory, dock.Model.ActivePanel);
            Assert.NotNull(Harness.Descendants(h.App.Root.RootElement).FirstOrDefault(e => e.Id == "dt-mem-view"));
        }
        finally
        {
            dock.Dispose();
        }
    }

    [Fact]
    public void DevTools_preserves_render_pipeline_fast_paths_and_throttles_high_rate_perf_rebuilds()
    {
        // #291：
        // 1) 打开 DevTools 未选中节点或位于 Performance 面板时，不应启用 Css 域（从而保留 RenderPipeline.ComputedStyleChanged == null 的全部 6 条快路径）；
        // 2) 高频帧流下性能面板 UI 重建应被节流，同时统计计数仍精确记录所有帧。
        using var h = new Harness();
        h.Open();
        var model = h.Model;

        // 刚打开尚未选中任何元素时，不启用 Css 域（保留主窗口 RenderPipeline 全部 6 条快路径）
        var agent = h.App.DevTools!.Agent;
        Assert.False(agent.Css.IsEnabled);

        // 选中元素查看 Styles 时才按需启用 Css 域
        var rootNode = model.Tree.Root!;
        model.Select(rootNode);
        h.Settle();
        Assert.True(agent.Css.IsEnabled);

        // 切到 Performance 面板时停用 Css 域，恢复主窗口全部渲染快路径
        model.SetPanelTab(PanelTab.Performance);
        h.Settle();
        Assert.False(agent.Css.IsEnabled);

        // 高频连续推 40 帧：全部帧都计入 PerfTotalFrames，但 PerfRevision 被节流，远低于 40 次重建
        // 调宽窗口至 500ms，避免宿主机/CI 高负载下无头软件光栅化单帧耗时 >66ms 导致墙钟节流不触发
        model.PerfUiThrottleIntervalMs = 500;
        int revBefore = model.PerfRevision.Value;
        long totalBefore = model.PerfTotalFrames;
        for (int i = 0; i < 40; i++)
        {
            h.App.RequestFrame();
            h.Frames(1);
        }
        Assert.True(model.PerfTotalFrames >= totalBefore + 40, $"Expected >= {totalBefore + 40} total frames, got {model.PerfTotalFrames}");
        int revDelta = model.PerfRevision.Value - revBefore;
        Assert.True(revDelta < 20, $"Expected throttled PerfRevision bumps (< 20 for 40 rapid frames), got {revDelta}");
    }
}
