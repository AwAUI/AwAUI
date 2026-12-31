using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;
using AwAUI.Diagnostics.Protocol;
using AwAUI.Diagnostics.Transport;
using AwAUI.Threading;

namespace AwAUI.Diagnostics.UnitTests;

/// <summary>
/// <c>Render</c> / <c>Perf</c> / <c>Resources</c> 三个域的进程内端到端测试：经真实的 <see cref="DevToolsAgent"/> 与
/// <see cref="InProcTransport"/> 驱动，覆盖 enable 门控、参数校验、blob 与事件。
/// </summary>
public class RenderPerfResourcesProtocolTests
{
    sealed class RenderFake : RenderInspector
    {
        public RenderLayerInfo? Layer = new RenderLayerInfo("root", "root")
        {
            Bounds = new Rect(0, 0, 200, 100),
            MemoryBytes = 128,
            RepaintedFrame = 3,
            Note = "The frame pipeline composites a single DisplayList.",
        };

        public RenderDisplayListInfo Info = new()
        {
            Bounds = new Rect(0, 0, 200, 100),
            CommandCount = 2,
            Commands = new List<RenderDisplayListCommand>
            {
                new(0, "FillRect", "FillRect (0,0 20x20)") { Bounds = new Rect(0, 0, 20, 20), NodeId = 101 },
                new(1, "DrawGlyphRun", "DrawGlyphRun"),
            },
            Binary = new byte[] { 1, 2, 3, 4 },
        };

        public byte[] Png = { 137, 80, 78, 71 };
        public bool SupportDebug { get; set; }

        /// <summary>接缝收到的每一次调试选项设置（名称与值），用于验证显式 false 也被转发。</summary>
        public readonly List<(string Name, bool Value)> DebugOptions = new();

        public RenderStatsInfo Stats = new()
        {
            Layers = 1,
            TextureBytes = null,
            AtlasPages = null,
            DrawCalls = 2,
            Batches = null,
            Degradations = new[] { "blur approximated" },
        };

        public override RenderLayerInfo? GetLayerTree() => Layer;
        public override RenderDisplayListInfo? GetDisplayList(long nodeId, string? layerId, DisplayListFormat format) => Info;
        public override byte[]? Replay(string layerId, int toCommand, float scale) => Png;
        public override byte[]? CaptureScreenshot(long nodeId, float scale) => Png;
        public override bool TrySetDebugOption(string name, bool value)
        {
            DebugOptions.Add((name, value));
            return SupportDebug;
        }
        public override RenderStatsInfo GetStats() => Stats;
    }

    sealed class PerfFake : PerfInspector
    {
        public PerfFrameSample? Sample = new()
        {
            FrameId = 5,
            Timestamp = 1234,
            BuildMs = 1.5,
            StyleMs = 2,
            LayoutMs = 3,
            PaintMs = 4,
            RasterMs = 5,
            Styled = 7,
            LaidOut = 9,
            Painted = 11,
            Dropped = false,
        };

        public double? TargetFps;
        public double TimeScale = 1.0;
        public bool Paused;
        public bool SupportPacing = true;
        public int StepCalls;
        public int TotalSteps;
        public byte[]? ScreenshotPng = { 137, 80, 78, 71, 13, 10, 26, 10 };
        public bool FailScreenshot;
        public int ScreenshotWidth = 160;
        public int ScreenshotHeight = 90;

        public override PerfFrameSample? CaptureFrame() => Sample;

        public override PerfFramePacing GetFramePacing() => new()
        {
            TargetFps = TargetFps,
            TimeScale = TimeScale,
            Paused = Paused,
            Supported = SupportPacing,
        };

        public override bool TrySetFramePacing(bool targetFpsSpecified, double? targetFps, double? timeScale, bool? paused, out PerfFramePacing current)
        {
            if (!SupportPacing)
            {
                current = GetFramePacing();
                return false;
            }
            if (targetFpsSpecified) TargetFps = targetFps;
            if (timeScale is { } ts) TimeScale = ts;
            else if (targetFpsSpecified) TimeScale = targetFps is { } f ? Math.Clamp(f / 60.0, 1.0 / 60.0, 1.0) : 1.0;
            if (paused is { } p) Paused = p;
            current = GetFramePacing();
            return true;
        }

        public override long? StepFrame(int count = 1)
        {
            if (!SupportPacing) return null;
            StepCalls++;
            TotalSteps += count;
            return (Sample?.FrameId ?? 0) + TotalSteps;
        }

        public override byte[]? CaptureFrameScreenshot(float scale, out int width, out int height)
        {
            if (FailScreenshot) throw new NotSupportedException();
            width = ScreenshotWidth;
            height = ScreenshotHeight;
            return ScreenshotPng;
        }
    }

    sealed class ResourcesFake : ResourceInspector
    {
        public override IReadOnlyList<ResourceImageInfo> GetImages() => new[]
        {
            new ResourceImageInfo("img0")
            {
                Size = new Size(4, 2),
                DecodedBytes = 32,
                UsedBy = new long[] { 101 },
            },
        };

        public override IReadOnlyList<ResourceFontInfo> GetFonts() => new[]
        {
            new ResourceFontInfo("Inter")
            {
                Face = "Regular",
                Source = "inter.ttf",
                LoadedTables = new[] { "cmap", "glyf" },
            },
        };

        public override ResourceAtlasInfo GetAtlas(string kind, int page) =>
            throw new NotSupportedException("Glyph atlas pages are not exposed.");

        public override ResourceMemoryInfo GetMemory() => new()
        {
            ManagedBytes = 1000,
            TextureBytes = null,
            DisplayListBytes = 512,
            Breakdown = new Dictionary<string, long> { ["displayList"] = 512 },
        };
    }

    sealed class Fixture
    {
        public readonly DevToolsAgent Agent = new();
        public readonly FakeTree Tree = new();
        public readonly RenderFake Render = new();
        public readonly PerfFake Perf = new();
        public readonly ResourcesFake Resources = new();
        public readonly DevToolsTarget Target;
        public readonly RpcClient Client;

        public Fixture(IDispatcher? dispatcher = null)
        {
            Target = new DevToolsTarget("w1", "Main", new Size(200, 100))
            {
                Dispatcher = dispatcher,
                Tree = Tree,
                Render = Render,
                Perf = Perf,
                Resources = Resources,
            };
            Agent.AddTarget(Target);
            var (agentSide, clientSide) = InProcTransport.CreatePair();
            Agent.Attach(agentSide);
            Client = new RpcClient(clientSide);
        }
    }

    static JsonObject P(string key, JsonValue value) => new() { [key] = value };

    static string Raw(long id, string method, string paramsJson = "{}") =>
        $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"{method}\",\"params\":{paramsJson}}}";

    static bool IsResponse(JsonObject m, long id) => m["id"] is JsonNumber n && n.GetInt64() == id && !m.ContainsKey("method");

    // ------------------------------------------------------------ enable 门控

    [Fact]
    public async Task Methods_require_enable()
    {
        var f = new Fixture();
        await f.Client.FailAsync("Render.getLayerTree", null, DevToolsErrorCodes.DomainNotEnabled);
        await f.Client.FailAsync("Render.getDisplayList", P("format", "summary"), DevToolsErrorCodes.DomainNotEnabled);
        await f.Client.FailAsync("Perf.startRecording", null, DevToolsErrorCodes.DomainNotEnabled);
        await f.Client.FailAsync("Resources.getImages", null, DevToolsErrorCodes.DomainNotEnabled);
    }

    [Theory]
    [InlineData("Render", "Render.getLayerTree")]
    [InlineData("Perf", "Perf.startRecording")]
    [InlineData("Resources", "Resources.getImages")]
    public async Task Methods_run_on_the_target_ui_thread(string domain, string method)
    {
        var ui = new ManualDispatcher();
        var f = new Fixture(ui);
        await f.Client.OkAsync(domain + ".enable");

        await f.Client.SendRawAsync(Raw(7, method));
        // 目标有 UI 线程时，处理器要等该线程执行；在它执行前不会有响应。
        Assert.Equal(1, ui.Pending);
        Assert.DoesNotContain(f.Client.Messages, m => IsResponse(m, 7));

        ui.RunAll();
        Rpc.Result(await f.Client.WaitForAsync(m => IsResponse(m, 7)));
    }

    // ------------------------------------------------------------ Render

    [Fact]
    public async Task GetLayerTree_reports_a_single_root_layer_with_note()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        var root = Rpc.Result(await f.Client.CallAsync("Render.getLayerTree"))["root"]!;
        Assert.Equal("root", root["id"]!.GetString());
        Assert.Equal("root", root["kind"]!.GetString());
        Assert.Equal(200, root["bounds"]!["width"]!.GetDouble());
        Assert.Equal(128, root["memoryBytes"]!.GetInt64());
        Assert.Equal(3, root["repaintedFrame"]!.GetInt64());
        Assert.False(string.IsNullOrEmpty(root["note"]!.GetString()));
        Assert.Empty(root["children"]!.AsArray());
    }

    [Fact]
    public async Task GetDisplayList_supports_summary_commands_and_binary()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");

        var summary = Rpc.Result(await f.Client.CallAsync("Render.getDisplayList", P("format", "summary")));
        Assert.Equal(2, summary["commandCount"]!.GetInt64());
        Assert.Null(summary["commands"]);
        Assert.Null(summary["blobId"]);

        var commands = Rpc.Result(await f.Client.CallAsync("Render.getDisplayList", P("format", "commands")));
        var list = commands["commands"]!.AsArray();
        Assert.Equal(2, list.Count);
        Assert.Equal("FillRect", list[0]!["op"]!.GetString());
        Assert.Equal(20, list[0]!["bounds"]!["width"]!.GetDouble());
        Assert.Equal(101, list[0]!["nodeId"]!.GetInt64());
        Assert.Equal("DrawGlyphRun", list[1]!["op"]!.GetString());
        Assert.Null(list[1]!["bounds"]);

        var binary = Rpc.Result(await f.Client.CallAsync("Render.getDisplayList", P("format", "binary")));
        Assert.NotNull(binary["blobId"]!.GetString());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.Client.Blobs.Last());
    }

    [Fact]
    public async Task GetDisplayList_rejects_bad_format_and_missing_node()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        await f.Client.FailAsync("Render.getDisplayList", P("format", "bogus"), DevToolsErrorCodes.InvalidParams);
        await f.Client.FailAsync("Render.getDisplayList", new JsonObject { ["format"] = "commands", ["nodeId"] = 999_999L }, DevToolsErrorCodes.NodeNotFound);
        await f.Client.FailAsync("Render.getDisplayList", new JsonObject { ["format"] = "commands", ["layerId"] = "other" }, DevToolsErrorCodes.InvalidParams);
    }

    [Fact]
    public async Task Replay_returns_a_png_blob_and_validates_layer()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        var r = Rpc.Result(await f.Client.CallAsync("Render.replay", new JsonObject { ["layerId"] = "root", ["toCommand"] = 1 }));
        Assert.NotNull(r["blobId"]!.GetString());
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, f.Client.Blobs.Last());

        await f.Client.FailAsync("Render.replay", new JsonObject { ["layerId"] = "nope", ["toCommand"] = 1 }, DevToolsErrorCodes.InvalidParams);
        await f.Client.FailAsync("Render.replay", new JsonObject { ["layerId"] = "root", ["toCommand"] = -1 }, DevToolsErrorCodes.InvalidParams);
    }

    [Fact]
    public async Task CaptureScreenshot_returns_a_png_blob_and_validates_format()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        var r = Rpc.Result(await f.Client.CallAsync("Render.captureScreenshot", P("format", "png")));
        Assert.NotNull(r["blobId"]!.GetString());
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, f.Client.Blobs.Last());

        await f.Client.FailAsync("Render.captureScreenshot", P("format", "jpeg"), DevToolsErrorCodes.InvalidParams);
    }

    [Fact]
    public async Task SetDebugOptions_reports_unsupported_options_and_accepts_disable()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        await f.Client.OkAsync("Render.setDebugOptions", new JsonObject());
        var error = await f.Client.FailAsync("Render.setDebugOptions", P("paintFlashing", true), DevToolsErrorCodes.NotSupported);
        Assert.Equal("paintFlashing", error["data"]!["option"]!.GetString());
    }

    [Fact]
    public async Task SetDebugOptions_forwards_an_explicit_false_and_can_turn_an_option_off()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        f.Render.SupportDebug = true;

        await f.Client.OkAsync("Render.setDebugOptions", P("paintFlashing", true));
        await f.Client.OkAsync("Render.setDebugOptions", P("paintFlashing", false));

        Assert.Equal(new[] { ("paintFlashing", true), ("paintFlashing", false) }, f.Render.DebugOptions);
    }

    [Fact]
    public async Task SetDebugOptions_allows_disabling_an_option_the_renderer_reports_unsupported()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        // 渲染器对关闭返回 false 也无关紧要：关闭（false）总是成功，但仍会转发给接缝。
        await f.Client.OkAsync("Render.setDebugOptions", P("paintFlashing", false));
        Assert.Equal(new[] { ("paintFlashing", false) }, f.Render.DebugOptions);
    }

    [Fact]
    public async Task GetStats_reports_known_values_and_nulls()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Render.enable");
        var r = Rpc.Result(await f.Client.CallAsync("Render.getStats"));
        Assert.Equal(1, r["layers"]!.GetInt64());
        Assert.Equal(2, r["drawCalls"]!.GetInt64());
        Assert.True(r["textureBytes"]!.IsNull);
        Assert.True(r["atlasPages"]!.IsNull);
        Assert.True(r["batches"]!.IsNull);
        Assert.Equal("blur approximated", r["degradations"]!.AsArray().Single()!.GetString());
    }

    // ------------------------------------------------------------ Perf

    [Fact]
    public async Task Perf_realtime_pushes_frame_events()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.OkAsync("Perf.getRealtime", P("enabled", true));
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());

        var frame = f.Client.Events("Perf.frame").Single()!["params"]!.AsObject();
        Assert.Equal(5L, frame["frameId"]!.GetInt64());
        Assert.Equal(1.5, frame["phases"]!["build"]!.GetDouble());
        Assert.Equal(2, frame["phases"]!["style"]!.GetDouble());
        Assert.Equal(5, frame["phases"]!["raster"]!.GetDouble());
        Assert.True(frame["phases"]!["input"]!.IsNull);
        Assert.True(frame["phases"]!["present"]!.IsNull);
        Assert.Equal(7, frame["dirty"]!["styled"]!.GetInt64());
        Assert.Equal(9, frame["dirty"]!["laidOut"]!.GetInt64());
        Assert.False(frame["dropped"]!.GetBoolean());

        // 关闭实时推送后不再产生事件
        await f.Client.OkAsync("Perf.getRealtime", P("enabled", false));
        f.Client.ClearMessages();
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());
        Assert.Empty(f.Client.Events("Perf.frame"));
    }

    [Fact]
    public async Task Perf_recording_returns_a_readable_json_blob()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.OkAsync("Perf.startRecording");
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());
        var stopped = Rpc.Result(await f.Client.CallAsync("Perf.stopRecording"));
        Assert.NotNull(stopped["blobId"]!.GetString());

        var blob = f.Client.Blobs.Last();
        var frames = JsonValue.Parse(blob).AsArray();
        Assert.Equal(2, frames.Count);
        Assert.Equal(5, frames[0]!["frameId"]!.GetInt64());
        Assert.Equal(4, frames[0]!["phases"]!["paint"]!.GetDouble());
    }

    [Fact]
    public async Task Perf_validates_parameters()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.FailAsync("Perf.getRealtime", P("enabled", "yes"), DevToolsErrorCodes.InvalidParams);
        await f.Client.FailAsync("Perf.startRecording", P("categories", "not-an-array"), DevToolsErrorCodes.InvalidParams);
    }

    [Fact]
    public async Task Perf_disabling_realtime_does_not_truncate_an_in_progress_recording()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.OkAsync("Perf.startRecording");
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());

        // 关闭实时推送只应停止推送，不能清空仍在进行的录制缓冲。
        await f.Client.OkAsync("Perf.getRealtime", P("enabled", false));

        var stopped = Rpc.Result(await f.Client.CallAsync("Perf.stopRecording"));
        Assert.NotNull(stopped["blobId"]!.GetString());
        var frames = JsonValue.Parse(f.Client.Blobs.Last()).AsArray();
        Assert.Equal(2, frames.Count);
    }

    [Fact]
    public async Task Perf_replay_retains_the_bounded_sequence_and_clears_it_explicitly()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.OkAsync("Perf.startRecording");
        const int capacity = AwAUI.Diagnostics.Protocol.PerfDevToolsDomain.RingCapacity;
        for (int i = 0; i < capacity + 3; i++) f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());

        var stopped = Rpc.Result(await f.Client.CallAsync("Perf.stopRecording", new JsonObject { ["inlineFrames"] = true }));
        Assert.True(stopped["truncated"]!.GetBoolean());
        Assert.Equal(capacity + 3, stopped["observed"]!.GetInt64());
        Assert.Equal(capacity, stopped["frames"]!.AsArray().Count);
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());
        var replay = Rpc.Result(await f.Client.CallAsync("Perf.getRecording"));
        Assert.Equal(stopped["frames"]!.ToJsonString(), replay["frames"]!.ToJsonString());

        await f.Client.OkAsync("Perf.clearHistory");
        await f.Client.FailAsync("Perf.getRecording", null, DevToolsErrorCodes.InvalidParams);
    }

    [Fact]
    public async Task Perf_stopRecording_without_samples_returns_an_empty_json_array()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        // 从未 startRecording，也没有帧被推送：仍要返回可解析的 JSON 数组而不是 0 字节。
        var stopped = Rpc.Result(await f.Client.CallAsync("Perf.stopRecording"));
        Assert.NotNull(stopped["blobId"]!.GetString());
        var blob = f.Client.Blobs.Last();
        Assert.Equal("[]", Encoding.UTF8.GetString(blob));
        Assert.Empty(JsonValue.Parse(blob).AsArray());
    }

    [Fact]
    public async Task Perf_reports_target_not_found_when_no_target_remains()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        Assert.True(f.Agent.RemoveTarget("w1"));

        await f.Client.FailAsync("Perf.startRecording", null, DevToolsErrorCodes.TargetNotFound);
        await f.Client.FailAsync("Perf.getRealtime", P("enabled", true), DevToolsErrorCodes.TargetNotFound);
        await f.Client.FailAsync("Perf.stopRecording", null, DevToolsErrorCodes.TargetNotFound);
    }

    [Fact]
    public async Task Perf_reports_not_supported_when_the_target_has_no_perf_seam()
    {
        var f = new Fixture();
        f.Target.Perf = null;
        await f.Client.OkAsync("Perf.enable");

        await f.Client.FailAsync("Perf.startRecording", null, DevToolsErrorCodes.NotSupported);
        await f.Client.FailAsync("Perf.getRealtime", P("enabled", true), DevToolsErrorCodes.NotSupported);
        await f.Client.FailAsync("Perf.stopRecording", null, DevToolsErrorCodes.NotSupported);
    }

    [Fact]
    public async Task Perf_requests_queued_on_the_ui_thread_do_not_outlive_disable()
    {
        var ui = new ManualDispatcher();
        var f = new Fixture(ui);
        var c = f.Client;
        await c.OkAsync("Perf.enable");

        await c.SendRawAsync(Raw(1, "Perf.startRecording"));
        await c.SendRawAsync(Raw(2, "Perf.getRealtime", "{\"enabled\":true}"));
        Assert.Equal(2, ui.Pending);

        // 停用在接收线程上立即执行，早于排队的处理器；此时还没有录制/实时状态需要撤销。
        await c.OkAsync("Perf.disable");
        ui.RunAll();
        Rpc.Error(c.Messages.Single(m => IsResponse(m, 1)), DevToolsErrorCodes.DomainNotEnabled);
        Rpc.Error(c.Messages.Single(m => IsResponse(m, 2)), DevToolsErrorCodes.DomainNotEnabled);

        // 重新启用后，迟到的请求不能留下录制或实时状态。
        await c.OkAsync("Perf.enable");
        c.ClearMessages();
        f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());
        Assert.Empty(c.Events("Perf.frame"));
        await c.SendRawAsync(Raw(9, "Perf.stopRecording"));
        ui.RunAll();
        Rpc.Result(await c.WaitForAsync(m => IsResponse(m, 9)));
        Assert.Equal("[]", Encoding.UTF8.GetString(c.Blobs.Last()));
    }

    [Fact]
    public async Task Perf_frame_pacing_slow_motion_step_and_reset_on_disable()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");

        var initial = Rpc.Result(await f.Client.CallAsync("Perf.getFramePacing"));
        Assert.True(initial["supported"]!.GetBoolean());
        Assert.True(initial["targetFps"]!.IsNull);
        Assert.Equal(1.0, initial["timeScale"]!.GetDouble());
        Assert.False(initial["paused"]!.GetBoolean());

        await f.Client.FailAsync("Perf.stepFrame", null, DevToolsErrorCodes.InvalidParams);

        // 设置 1 FPS 慢放，并验证参数校验
        var slow = Rpc.Result(await f.Client.CallAsync("Perf.setFramePacing", new JsonObject { ["targetFps"] = 1.0 }));
        Assert.Equal(1.0, slow["targetFps"]!.GetDouble());
        Assert.True(slow["timeScale"]!.GetDouble() < 0.05);
        Assert.False(slow["paused"]!.GetBoolean());

        await f.Client.FailAsync("Perf.setFramePacing", new JsonObject { ["targetFps"] = 0.01 }, DevToolsErrorCodes.InvalidParams);
        await f.Client.FailAsync("Perf.setFramePacing", new JsonObject { ["timeScale"] = 5.0 }, DevToolsErrorCodes.InvalidParams);
        await f.Client.FailAsync("Perf.stepFrame", new JsonObject { ["count"] = 0 }, DevToolsErrorCodes.InvalidParams);

        // 暂停并单帧步进
        var paused = Rpc.Result(await f.Client.CallAsync("Perf.setFramePacing", new JsonObject { ["paused"] = true }));
        Assert.True(paused["paused"]!.GetBoolean());
        Assert.Equal(1.0, paused["targetFps"]!.GetDouble());

        var stepped = Rpc.Result(await f.Client.CallAsync("Perf.stepFrame", new JsonObject { ["count"] = 2 }));
        Assert.Equal(2, stepped["stepped"]!.GetInt64());
        Assert.Equal(2, f.Perf.TotalSteps);

        // 停用 Perf 域时必须自动还原慢放与暂停，避免应用被卡死
        await f.Client.OkAsync("Perf.disable");
        Assert.Null(f.Perf.TargetFps);
        Assert.Equal(1.0, f.Perf.TimeScale);
        Assert.False(f.Perf.Paused);
    }

    [Fact]
    public async Task Removing_a_paused_target_restores_rendering()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.OkAsync("Perf.setFramePacing", new JsonObject { ["paused"] = true });
        Assert.True(f.Perf.Paused);
        Assert.True(f.Agent.RemoveTarget(f.Target.Id));
        Assert.False(f.Perf.Paused);
    }

    [Fact]
    public async Task Perf_screenshot_interval_accepts_zero_timestamp_and_failed_readback_preserves_samples()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.OkAsync("Perf.startRecording", new JsonObject { ["screenshots"] = true, ["screenshotIntervalMs"] = 100 });
        for (int i = 0; i <= 3; i++)
        {
            f.Perf.FailScreenshot = i == 2;
            f.Agent.Perf.NotifyFrame(f.Target, new PerfFrameSample { FrameId = i, Timestamp = i * 50 });
        }
        var rec = Rpc.Result(await f.Client.CallAsync("Perf.stopRecording", new JsonObject { ["inlineFrames"] = true }));
        Assert.Equal(4, rec["frames"]!.AsArray().Count);
        var shots = rec["screenshots"]!.AsArray();
        Assert.Equal(2, shots.Count);
        Assert.Equal(0, shots[0]!["frameId"]!.GetInt64());
        Assert.Equal(3, shots[1]!["frameId"]!.GetInt64());
    }

    [Fact]
    public async Task Perf_recording_captures_frame_screenshots_with_ring_cap_and_blob_fetch()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Perf.enable");
        await f.Client.OkAsync("Perf.startRecording", new JsonObject
        {
            ["screenshots"] = true,
            ["maxScreenshots"] = 2,
            ["screenshotIntervalMs"] = 0,
        });

        for (int i = 1; i <= 3; i++)
        {
            f.Perf.Sample = new PerfFrameSample { FrameId = i, Timestamp = 1000 + i * 16, TotalMs = 5 };
            f.Agent.Perf.NotifyFrame(f.Target, f.Perf.CaptureFrame());
        }

        var stopped = Rpc.Result(await f.Client.CallAsync("Perf.stopRecording", new JsonObject { ["inlineFrames"] = true }));
        var shots = stopped["screenshots"]!.AsArray();
        Assert.Equal(2, shots.Count);
        Assert.Equal(2, shots[0]!["frameId"]!.GetInt64());
        Assert.Equal(3, shots[1]!["frameId"]!.GetInt64());
        Assert.Equal(160, shots[0]!["width"]!.GetInt64());

        long shotId = shots[1]!["id"]!.GetInt64();
        var fetched = Rpc.Result(await f.Client.CallAsync("Perf.getFrameScreenshot", new JsonObject { ["id"] = shotId }));
        Assert.Equal(3, fetched["frameId"]!.GetInt64());
        Assert.NotNull(fetched["blobId"]!.GetString());
        Assert.Equal(f.Perf.ScreenshotPng, f.Client.Blobs.Last());

        await f.Client.FailAsync("Perf.getFrameScreenshot", new JsonObject { ["id"] = 9999 }, DevToolsErrorCodes.InvalidParams);
    }

    // ------------------------------------------------------------ Resources

    [Fact]
    public async Task Resources_report_images_fonts_and_memory()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Resources.enable");

        var images = Rpc.Result(await f.Client.CallAsync("Resources.getImages"))["images"]!.AsArray();
        Assert.Single(images);
        Assert.Equal("img0", images[0]!["id"]!.GetString());
        Assert.Equal(4, images[0]!["size"]!["width"]!.GetDouble());
        Assert.Equal(32, images[0]!["decodedBytes"]!.GetInt64());
        Assert.Equal(101, images[0]!["usedBy"]!.AsArray().Single()!.GetInt64());

        var fonts = Rpc.Result(await f.Client.CallAsync("Resources.getFonts"))["fonts"]!.AsArray();
        Assert.Equal("Inter", fonts[0]!["family"]!.GetString());
        Assert.Equal("Regular", fonts[0]!["face"]!.GetString());
        Assert.Equal(new string?[] { "cmap", "glyf" }, fonts[0]!["loadedTables"]!.AsArray().Select(v => v!.GetString()).ToArray());

        var memory = Rpc.Result(await f.Client.CallAsync("Resources.getMemory"));
        Assert.Equal(1000, memory["managedBytes"]!.GetInt64());
        Assert.True(memory["textureBytes"]!.IsNull);
        Assert.Equal(512, memory["displayListBytes"]!.GetInt64());
        Assert.Equal(512, memory["breakdown"]!["displayList"]!.GetInt64());
    }

    [Fact]
    public async Task GetAtlas_validates_kind_and_reports_unsupported()
    {
        var f = new Fixture();
        await f.Client.OkAsync("Resources.enable");
        await f.Client.FailAsync("Resources.getAtlas", new JsonObject { ["kind"] = "bogus", ["page"] = 0 }, DevToolsErrorCodes.InvalidParams);
        await f.Client.FailAsync("Resources.getAtlas", new JsonObject { ["kind"] = "glyph", ["page"] = -1 }, DevToolsErrorCodes.InvalidParams);
        await f.Client.FailAsync("Resources.getAtlas", new JsonObject { ["kind"] = "glyph", ["page"] = 0 }, DevToolsErrorCodes.NotSupported);
    }
}
