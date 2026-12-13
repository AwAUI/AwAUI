using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;

namespace AwAUI.Diagnostics.UnitTests;

/// <summary>
/// 性能与内存诊断的单元测试：CPU 采样器、内存/分配速率采样器、滑动窗口 FPS/P95 计算、
/// 内存快照 Diff / 泄漏趋势检测，以及 <c>Perf.getMetrics</c> / <c>Resources.*</c> 扩展 RPC 方法。
/// </summary>
public class PerfAndMemoryDiagnosticsTests
{
    // ------------------------------------------------------------ ProcessCpuSampler

    [Fact]
    public void ProcessCpuSampler_computes_normalized_cpu_percentage_and_clamps()
    {
        TimeSpan cpu = TimeSpan.FromMilliseconds(100);
        TimeSpan wall = TimeSpan.FromMilliseconds(1000);
        var sampler = new ProcessCpuSampler(() => cpu, () => wall, processorCount: 4, minSampleInterval: TimeSpan.Zero);

        // 首次采样仅建立基线
        Assert.Null(sampler.Sample());

        // 经过 500ms 墙钟、4 核共消耗 500ms CPU => 500 / (500 * 4) * 100 = 25%
        wall += TimeSpan.FromMilliseconds(500);
        cpu += TimeSpan.FromMilliseconds(500);
        Assert.Equal(25.0, sampler.Sample()!.Value, 3);

        // 极端超额 CPU 时间应夹紧到 100%
        wall += TimeSpan.FromMilliseconds(100);
        cpu += TimeSpan.FromMilliseconds(1000);
        Assert.Equal(100.0, sampler.Sample()!.Value, 3);
    }

    [Fact]
    public void ProcessCpuSampler_respects_min_interval_and_degrades_gracefully_when_unsupported()
    {
        TimeSpan cpu = TimeSpan.Zero;
        TimeSpan wall = TimeSpan.Zero;
        var sampler = new ProcessCpuSampler(() => cpu, () => wall, processorCount: 2, minSampleInterval: TimeSpan.FromMilliseconds(200));

        Assert.Null(sampler.Sample());
        wall += TimeSpan.FromMilliseconds(200);
        cpu += TimeSpan.FromMilliseconds(200);
        Assert.Equal(50.0, sampler.Sample()!.Value, 3);

        // 未到最小采样间隔返回缓存值，不产生 0 抖动
        wall += TimeSpan.FromMilliseconds(50);
        cpu += TimeSpan.FromMilliseconds(0);
        Assert.Equal(50.0, sampler.Sample()!.Value, 3);

        // 平台不支持（模拟 Wasm / 受限容器）时优雅返回 null
        var unsupported = new ProcessCpuSampler(
            () => throw new PlatformNotSupportedException("wasm"),
            () => TimeSpan.Zero,
            processorCount: 1,
            minSampleInterval: TimeSpan.Zero);
        Assert.Null(unsupported.Sample());
        Assert.Null(unsupported.Sample());
    }

    // ------------------------------------------------------------ ProcessMemorySampler

    [Fact]
    public void ProcessMemorySampler_computes_allocation_rate_and_degrades_on_restricted_platforms()
    {
        long allocated = 10_000;
        TimeSpan wall = TimeSpan.FromSeconds(1);
        var sampler = new ProcessMemorySampler(
            () => throw new PlatformNotSupportedException("restricted"),
            () => throw new PlatformNotSupportedException("restricted"),
            () => allocated,
            () => wall);

        var first = new ResourceMemoryInfo();
        sampler.Populate(first);
        Assert.Null(first.WorkingSetBytes);
        Assert.Null(first.PrivateMemoryBytes);
        Assert.Equal(10_000L, first.AllocatedBytes);
        Assert.Null(first.AllocationRateBytesPerSec);

        // 2 秒后分配了 4096 字节 => 2048 B/s
        allocated += 4096;
        wall += TimeSpan.FromSeconds(2);
        var second = new ResourceMemoryInfo();
        sampler.Populate(second);
        Assert.Null(second.WorkingSetBytes);
        Assert.Equal(14_096L, second.AllocatedBytes);
        Assert.Equal(2048.0, second.AllocationRateBytesPerSec!.Value, 2);
    }

    // ------------------------------------------------------------ PerfMetricsCalculator

    [Fact]
    public void PerfMetricsCalculator_computes_fps_avg_p95_max_and_dropped()
    {
        var samples = new List<PerfFrameSample>();
        // 20 帧，每帧间隔 16ms（~62.5 FPS），耗时 1..20ms，第 19 帧掉帧
        for (int i = 1; i <= 20; i++)
        {
            samples.Add(new PerfFrameSample
            {
                FrameId = i,
                Timestamp = 1000 + (i - 1) * 16L,
                BuildMs = i * 0.5,
                PaintMs = i * 0.5,
                Dropped = i == 19,
            });
        }

        var summary = PerfMetricsCalculator.Compute(samples);
        Assert.NotNull(summary.Fps);
        Assert.Equal(62.5, summary.Fps!.Value, 2);
        Assert.Equal(10.5, summary.AvgFrameMs!.Value, 3);
        // 20 个样本的 P95 索引：ceil(0.95*20)-1 = 18 => 第 19 个值 = 19.0
        Assert.Equal(19.0, summary.P95FrameMs!.Value, 3);
        Assert.Equal(20.0, summary.MaxFrameMs!.Value, 3);
        Assert.Equal(1, summary.WindowDroppedFrames);
    }

    [Fact]
    public void PerfMetricsCalculator_falls_back_to_sample_fps_when_timestamps_match()
    {
        var samples = new[]
        {
            new PerfFrameSample { FrameId = 1, Timestamp = 5000, TotalMs = 4.0, Fps = 58.5 },
            new PerfFrameSample { FrameId = 2, Timestamp = 5000, TotalMs = 6.0, Fps = 59.5 },
        };

        var summary = PerfMetricsCalculator.Compute(samples);
        Assert.Equal(59.5, summary.Fps!.Value, 2);
        Assert.Equal(5.0, summary.AvgFrameMs!.Value, 2);
    }

    // ------------------------------------------------------------ MemorySnapshotComparer

    [Fact]
    public void MemorySnapshotComparer_diffs_snapshots_and_flags_growth_suspects()
    {
        var s1 = new MemorySnapshot(1, "Before")
        {
            Timestamp = 1000,
            ManagedBytes = 2 * 1024 * 1024,
            WorkingSetBytes = 40L * 1024 * 1024,
            DisplayListBytes = 10_000,
            ElementCount = 50,
            ComponentCount = 10,
            BitmapCount = 1,
            BitmapDecodedBytes = 16_384,
            Gen0Collections = 3,
            Gen1Collections = 1,
            Gen2Collections = 0,
            ElementTagCounts = new Dictionary<string, int> { ["div"] = 30, ["text"] = 20 },
            ComponentTypeCounts = new Dictionary<string, int> { ["RowItem"] = 5 },
        };
        var s2 = new MemorySnapshot(2, "After")
        {
            Timestamp = 3500,
            ManagedBytes = 4 * 1024 * 1024,
            WorkingSetBytes = 50L * 1024 * 1024,
            DisplayListBytes = 90_000,
            ElementCount = 120,
            ComponentCount = 35,
            BitmapCount = 3,
            BitmapDecodedBytes = 81_920,
            Gen0Collections = 5,
            Gen1Collections = 2,
            Gen2Collections = 1,
            ElementTagCounts = new Dictionary<string, int> { ["div"] = 80, ["text"] = 40 },
            ComponentTypeCounts = new Dictionary<string, int> { ["RowItem"] = 30 },
        };

        var diff = MemorySnapshotComparer.Compare(s1, s2);
        Assert.Equal(2500, diff.ElapsedMs);
        Assert.Equal(2 * 1024 * 1024, diff.ManagedBytesDelta);
        Assert.Equal(10L * 1024 * 1024, diff.WorkingSetBytesDelta);
        Assert.Equal(70, diff.ElementCountDelta);
        Assert.Equal(25, diff.ComponentCountDelta);
        Assert.Equal(2, diff.BitmapCountDelta);
        Assert.Equal(65_536, diff.BitmapDecodedBytesDelta);
        Assert.Equal(2, diff.Gen0Delta);
        Assert.Equal(1, diff.Gen2Delta);
        Assert.True(diff.HasSuspectedLeak);
        Assert.Contains(diff.Suspects, s => s.Category == "elements" && s.Severity == "warning");
        Assert.Contains(diff.Suspects, s => s.Category == "components" && s.Severity == "warning");
        Assert.Contains(diff.Suspects, s => s.Category == "bitmaps");
        Assert.Contains(diff.Suspects, s => s.Category == "managedHeap");
        Assert.Equal("div", diff.ElementTagDeltas[0].Name);
        Assert.Equal(50, diff.ElementTagDeltas[0].Delta);
        Assert.Equal("RowItem", diff.ComponentTypeDeltas[0].Name);
        Assert.Equal(25, diff.ComponentTypeDeltas[0].Delta);
    }

    [Fact]
    public void MemorySnapshotComparer_detects_monotonic_leak_trend_across_snapshots()
    {
        var growing = new[]
        {
            new MemorySnapshot(1, "S1") { ElementCount = 10, ManagedBytes = 100_000 },
            new MemorySnapshot(2, "S2") { ElementCount = 20, ManagedBytes = 200_000 },
            new MemorySnapshot(3, "S3") { ElementCount = 35, ManagedBytes = 350_000 },
        };
        var trend = MemorySnapshotComparer.AnalyzeTrend(growing);
        Assert.True(trend.Suspected);
        Assert.Contains(trend.Suspects, s => s.Category == "elements");
        Assert.Contains(trend.Suspects, s => s.Category == "managedHeap");

        var stable = new[]
        {
            new MemorySnapshot(1, "S1") { ElementCount = 10, ManagedBytes = 200_000 },
            new MemorySnapshot(2, "S2") { ElementCount = 20, ManagedBytes = 250_000 },
            new MemorySnapshot(3, "S3") { ElementCount = 10, ManagedBytes = 190_000 },
        };
        Assert.False(MemorySnapshotComparer.AnalyzeTrend(stable).Suspected);
    }

    // ------------------------------------------------------------ Protocol RPC tests

    sealed class RichPerfFake : PerfInspector
    {
        public double? Cpu = 18.5;
        public long Dropped = 0;

        public override PerfFrameSample? CaptureFrame() => null;
        public override double? SampleCpuUsagePercent() => Cpu;
        public override long? GetTotalDroppedFrames() => Dropped;
    }

    sealed class RichResourcesFake : ResourceInspector
    {
        public long ManagedBytes = 1_000_000;
        public long? WorkingSetBytes = 32_000_000;
        public int Elements = 10;
        public int Components = 2;
        public int Bitmaps = 1;
        public long BitmapBytes = 4096;
        public int ForceGcCalls;

        public override IReadOnlyList<ResourceImageInfo> GetImages() => Array.Empty<ResourceImageInfo>();
        public override IReadOnlyList<ResourceFontInfo> GetFonts() => Array.Empty<ResourceFontInfo>();
        public override ResourceAtlasInfo GetAtlas(string kind, int page) => throw new NotSupportedException();

        public override ResourceMemoryInfo GetMemory() => new()
        {
            ManagedBytes = ManagedBytes,
            WorkingSetBytes = WorkingSetBytes,
            DisplayListBytes = 2048,
            Gen0Collections = 4,
            Gen1Collections = 2,
            Gen2Collections = 1,
            AllocatedBytes = 5_000_000,
            AllocationRateBytesPerSec = 12_345.0,
            ElementCount = Elements,
            ComponentCount = Components,
            BitmapCount = Bitmaps,
            BitmapDecodedBytes = BitmapBytes,
            RetainedImageCount = 1,
            RetainedImageBytes = 1024,
            Breakdown = new Dictionary<string, long> { ["displayList"] = 2048, ["bitmaps"] = BitmapBytes },
        };

        public override ForceGcResult ForceGc()
        {
            ForceGcCalls++;
            var before = GetMemory();
            ManagedBytes = Math.Max(100_000, ManagedBytes - 400_000);
            if (WorkingSetBytes is { } ws) WorkingSetBytes = Math.Max(10_000_000, ws - 1_000_000);
            var after = GetMemory();
            return new ForceGcResult(before, after);
        }
    }

    static (DevToolsAgent Agent, DevToolsTarget Target, RpcClient Client, RichPerfFake Perf, RichResourcesFake Res) CreateFixture()
    {
        var agent = new DevToolsAgent();
        var perf = new RichPerfFake();
        var res = new RichResourcesFake();
        var target = new DevToolsTarget("w1", "Main", new Size(400, 300))
        {
            Perf = perf,
            Resources = res,
        };
        agent.AddTarget(target);
        var (agentSide, clientSide) = InProcTransport.CreatePair();
        agent.Attach(agentSide);
        return (agent, target, new RpcClient(clientSide), perf, res);
    }

    [Fact]
    public async Task Perf_getMetrics_and_clearHistory_enforce_enable_and_report_window_stats()
    {
        var (agent, target, client, perf, _) = CreateFixture();
        await client.FailAsync("Perf.getMetrics", null, DevToolsErrorCodes.DomainNotEnabled);
        await client.FailAsync("Perf.clearHistory", null, DevToolsErrorCodes.DomainNotEnabled);

        await client.OkAsync("Perf.enable");
        await client.FailAsync("Perf.getMetrics", new JsonObject { ["maxFrames"] = -1 }, DevToolsErrorCodes.InvalidParams);

        perf.Dropped = 2;
        agent.Perf.NotifyFrame(target, new PerfFrameSample { FrameId = 1, Timestamp = 1000, BuildMs = 2, PaintMs = 3, TotalMs = 5, CpuUsagePercent = 12.0 });
        agent.Perf.NotifyFrame(target, new PerfFrameSample { FrameId = 2, Timestamp = 1020, BuildMs = 4, PaintMs = 6, TotalMs = 10, Dropped = true, CpuUsagePercent = 18.5 });
        agent.Perf.NotifyFrame(target, new PerfFrameSample { FrameId = 3, Timestamp = 1040, BuildMs = 6, PaintMs = 9, TotalMs = 15, CpuUsagePercent = 18.5 });

        var metrics = Rpc.Result(await client.CallAsync("Perf.getMetrics", new JsonObject { ["maxFrames"] = 2 }));
        Assert.Equal(50.0, metrics["fps"]!.GetDouble(), 2);
        Assert.Equal(10.0, metrics["avgFrameMs"]!.GetDouble(), 2);
        Assert.Equal(15.0, metrics["maxFrameMs"]!.GetDouble(), 2);
        Assert.Equal(2, metrics["droppedFrames"]!.GetInt64());
        Assert.Equal(1, metrics["windowDroppedFrames"]!.GetInt64());
        Assert.Equal(3, metrics["totalFrames"]!.GetInt64());
        Assert.Equal(18.5, metrics["cpuUsagePercent"]!.GetDouble(), 2);
        Assert.Equal(2, metrics["recentFrames"]!.AsArray().Count);
        Assert.Equal(3, metrics["lastFrame"]!["frameId"]!.GetInt64());

        await client.OkAsync("Perf.clearHistory");
        var cleared = Rpc.Result(await client.CallAsync("Perf.getMetrics"));
        Assert.Equal(0, cleared["totalFrames"]!.GetInt64());
        Assert.Empty(cleared["recentFrames"]!.AsArray());
        Assert.True(cleared["lastFrame"]!.IsNull);
    }

    [Fact]
    public async Task Resources_snapshots_diff_trend_and_forceGc_work_over_rpc()
    {
        var (agent, _, client, _, res) = CreateFixture();
        await client.FailAsync("Resources.takeMemorySnapshot", null, DevToolsErrorCodes.DomainNotEnabled);
        await client.FailAsync("Resources.forceGc", null, DevToolsErrorCodes.DomainNotEnabled);

        await client.OkAsync("Resources.enable");

        var mem = Rpc.Result(await client.CallAsync("Resources.getMemory"));
        Assert.Equal(32_000_000L, mem["workingSetBytes"]!.GetInt64());
        Assert.Equal(4, mem["gc"]!["gen0"]!.GetInt64());
        Assert.Equal(2, mem["gc"]!["gen1"]!.GetInt64());
        Assert.Equal(1, mem["gc"]!["gen2"]!.GetInt64());
        Assert.Equal(5_000_000L, mem["allocatedBytes"]!.GetInt64());
        Assert.Equal(12_345.0, mem["allocationRateBytesPerSec"]!.GetDouble(), 1);
        Assert.Equal(10, mem["liveObjects"]!["elements"]!.GetInt64());

        var s1 = Rpc.Result(await client.CallAsync("Resources.takeMemorySnapshot", new JsonObject { ["label"] = "Base" }));
        Assert.Equal(1, s1["snapshot"]!["id"]!.GetInt64());
        Assert.False(s1["trend"]!["suspected"]!.GetBoolean());

        res.Elements = 40;
        res.Components = 12;
        res.ManagedBytes = 2_500_000;
        var s2 = Rpc.Result(await client.CallAsync("Resources.takeMemorySnapshot", new JsonObject { ["label"] = "Step 2" }));
        Assert.Equal(2, s2["snapshot"]!["id"]!.GetInt64());

        res.Elements = 90;
        res.Components = 30;
        res.ManagedBytes = 5_000_000;
        var s3 = Rpc.Result(await client.CallAsync("Resources.takeMemorySnapshot", new JsonObject { ["label"] = "Step 3" }));
        Assert.Equal(3, s3["snapshot"]!["id"]!.GetInt64());
        Assert.True(s3["trend"]!["suspected"]!.GetBoolean());

        var listed = Rpc.Result(await client.CallAsync("Resources.listMemorySnapshots"));
        Assert.Equal(3, listed["snapshots"]!.AsArray().Count);

        var diff = Rpc.Result(await client.CallAsync("Resources.diffMemorySnapshots", new JsonObject { ["baselineId"] = 1, ["currentId"] = 3 }))["diff"]!.AsObject();
        Assert.Equal(80, diff["elementsDelta"]!.GetInt64());
        Assert.Equal(28, diff["componentsDelta"]!.GetInt64());
        Assert.Equal(4_000_000L, diff["managedBytesDelta"]!.GetInt64());
        Assert.True(diff["hasSuspectedLeak"]!.GetBoolean());

        await client.FailAsync("Resources.diffMemorySnapshots", new JsonObject { ["baselineId"] = 1, ["currentId"] = 999 }, DevToolsErrorCodes.InvalidParams);

        var gc = Rpc.Result(await client.CallAsync("Resources.forceGc"));
        Assert.Equal(1, res.ForceGcCalls);
        Assert.Equal(400_000L, gc["reclaimedManagedBytes"]!.GetInt64());
        Assert.Equal(1_000_000L, gc["reclaimedWorkingSetBytes"]!.GetInt64());

        var cleared = Rpc.Result(await client.CallAsync("Resources.clearMemorySnapshots"));
        Assert.Equal(3, cleared["cleared"]!.GetInt64());
        Assert.Empty(Rpc.Result(await client.CallAsync("Resources.listMemorySnapshots"))["snapshots"]!.AsArray());

        // 移除目标后清理其状态
        Assert.True(agent.RemoveTarget("w1"));
    }
}
