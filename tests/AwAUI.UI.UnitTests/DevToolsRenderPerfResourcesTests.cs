using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Diagnostics.Json;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// DevTools 的 UI 侧 Render / Perf / Resources provider：无窗口平台 + 软件后端，经真实协议 Agent 与进程内传输驱动，
/// 断言层树、命令列表、PNG 截图与回放、性能采样与资源统计。
/// </summary>
public class DevToolsRenderPerfResourcesTests
{
    const string Css = """
        :root { background-color: #ffffff; }
        .box { display: block; width: 40px; height: 30px; background-color: #ff0000; }
        """;

    sealed class Fixture
    {
        public readonly HeadlessPlatform Platform = new() { DefaultScale = 1 };
        public readonly UIHost Host;
        public readonly UIDevTools DevTools;
        public readonly DevToolsClient Client;

        public Fixture(Node root)
        {
            Host = AwApp.CreateHost(Platform, new WindowOptions { Size = new Size(200, 100) }, new SoftwareRenderBackend(), new TestTextEngine(),
                root, AwAUI.Css.StyleSheet.Parse(Css, "test.css"));
            DevTools = Host.EnableDevTools();
            Platform.RunFrame();
            Client = new DevToolsClient(DevTools);
        }

        public long Id(string id) => Host.Root.RootElement.ById(id).UniqueId;

        /// <summary>请求并推进一帧（无窗口平台只在被请求时才真正运行 <see cref="UIHost"/> 的帧）。</summary>
        public void Frame()
        {
            Host.RequestFrame();
            Platform.RunFrame();
        }
    }

    static Node SimpleRoot() => new Div
    {
        Id = "root",
        Children = [new Div { Id = "box", Class = "box" }],
    };

    static JsonObject P(string key, JsonValue value) => new() { [key] = value };

    // ------------------------------------------------------------ Render

    [Fact]
    public void GetLayerTree_reports_a_single_root_layer()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Render.enable");
        var root = f.Client.Call("Render.getLayerTree")["root"]!;
        Assert.Equal("root", root["id"]!.GetString());
        Assert.Equal(200, root["bounds"]!["width"]!.GetDouble());
        // 帧管线不报告纹理内存：不把 DisplayList 命令字节数当成层内存。
        Assert.True(root["memoryBytes"]!.IsNull);
        Assert.False(string.IsNullOrEmpty(root["note"]!.GetString()));
        Assert.Empty(root["children"]!.AsArray());
    }

    [Fact]
    public void GetLayerTree_reports_no_frame_before_the_first_frame()
    {
        // 还没出过帧：接缝如实返回 null（协议层据此给出「没有渲染过帧」的说明），不伪造已渲染的层。
        var root = new UIRoot();
        var pipeline = new RenderPipeline(new TestTextEngine());
        using var inspector = new ElementRenderInspector(new ElementInspectableTree(root, pipeline), pipeline, new SoftwareRenderBackend());

        Assert.Equal(0, pipeline.FrameVersion);
        Assert.Null(inspector.GetLayerTree());
    }

    [Fact]
    public void GetDisplayList_exports_commands_and_binary()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Render.enable");

        var commands = f.Client.Call("Render.getDisplayList", P("format", "commands"));
        var list = commands["commands"]!.AsArray();
        Assert.NotEmpty(list);
        Assert.All(list, c => Assert.False(string.IsNullOrEmpty(c!["op"]!.GetString())));
        Assert.All(list, c => Assert.False(string.IsNullOrEmpty(c!["summary"]!.GetString())));

        var binary = f.Client.Call("Render.getDisplayList", P("format", "binary"));
        Assert.NotNull(binary["blobId"]!.GetString());
        Assert.NotEmpty(f.Client.Blobs.Last());
    }

    [Fact]
    public void CaptureScreenshot_returns_a_decodable_png()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Render.enable");
        var r = f.Client.Call("Render.captureScreenshot", P("format", "png"));
        Assert.NotNull(r["blobId"]!.GetString());
        using var bitmap = PngCodec.Decode(f.Client.Blobs.Last());
        Assert.Equal(200, bitmap.Width);
        Assert.Equal(100, bitmap.Height);
    }

    [Fact]
    public void CaptureScreenshot_crops_to_the_node_box()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Render.enable");
        f.Client.Call("Render.captureScreenshot", new JsonObject { ["format"] = "png", ["nodeId"] = f.Id("box") });
        using var bitmap = PngCodec.Decode(f.Client.Blobs.Last());
        Assert.Equal(40, bitmap.Width);
        Assert.Equal(30, bitmap.Height);
    }

    [Fact]
    public void Replay_returns_a_decodable_png()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Render.enable");
        var r = f.Client.Call("Render.replay", new JsonObject { ["layerId"] = "root", ["toCommand"] = 1 });
        Assert.NotNull(r["blobId"]!.GetString());
        using var bitmap = PngCodec.Decode(f.Client.Blobs.Last());
        Assert.Equal(200, bitmap.Width);
        Assert.Equal(100, bitmap.Height);
    }

    [Fact]
    public void SetDebugOptions_rejects_unsupported_options()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Render.enable");
        Assert.Equal(-32004L, f.Client.Fail("Render.setDebugOptions", P("paintFlashing", true)));
        f.Client.Call("Render.setDebugOptions", new JsonObject());
    }

    [Fact]
    public void GetStats_reports_draw_calls_and_nulls()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Render.enable");
        var stats = f.Client.Call("Render.getStats");
        Assert.Equal(1, stats["layers"]!.GetInt64());
        Assert.True(stats["drawCalls"]!.GetInt64() > 0);
        Assert.True(stats["textureBytes"]!.IsNull);
        Assert.True(stats["batches"]!.IsNull);
    }

    // ------------------------------------------------------------ Perf

    [Fact]
    public void Perf_pushes_frame_events_when_realtime_is_enabled()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Perf.enable");
        f.Client.Call("Perf.getRealtime", P("enabled", true));
        f.Frame();

        var frame = f.Client.Events("Perf.frame").Single();
        var phases = frame["phases"]!.AsObject();
        Assert.True(phases["build"]!.GetDouble() >= 0);
        Assert.True(phases["style"]!.GetDouble() >= 0);
        Assert.True(phases["input"]!.IsNull);
        Assert.True(phases["present"]!.IsNull);
        Assert.True(frame["frameId"]!.GetInt64() > 0);

        f.Client.Clear();
        f.Client.Call("Perf.getRealtime", P("enabled", false));
        f.Client.Clear();
        f.Frame();
        Assert.Empty(f.Client.Events("Perf.frame"));
    }

    [Fact]
    public void Perf_recording_returns_a_json_blob()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Perf.enable");
        f.Client.Call("Perf.startRecording");
        f.Frame();
        f.Frame();
        var stopped = f.Client.Call("Perf.stopRecording");
        Assert.NotNull(stopped["blobId"]!.GetString());

        var frames = JsonValue.Parse(f.Client.Blobs.Last()).AsArray();
        Assert.True(frames.Count >= 2);
        Assert.True(frames[0]!["frameId"]!.GetInt64() > 0);
        Assert.True(frames[0]!["phases"]!["paint"]!.GetDouble() >= 0);
    }

    sealed class CountingPerfInspector : PerfInspector
    {
        public int Calls;
        public override PerfFrameSample? CaptureFrame()
        {
            Calls++;
            return new PerfFrameSample { FrameId = Calls };
        }
    }

    [Fact]
    public void Perf_sampling_only_runs_while_the_perf_domain_is_enabled()
    {
        var f = new Fixture(SimpleRoot());
        var perf = new CountingPerfInspector();
        f.DevTools.Target.Perf = perf;

        f.Frame();
        Assert.Equal(0, perf.Calls);

        f.Client.Call("Perf.enable");
        f.Frame();
        Assert.Equal(1, perf.Calls);
    }

    // ------------------------------------------------------------ Resources

    [Fact]
    public void Resources_report_images_fonts_and_memory()
    {
        using var bitmap = new Bitmap(new PixelSize(8, 6));
        var root = new Div
        {
            Id = "root",
            Children = [new Image { Id = "img", Source = ImageSource.FromBitmap(bitmap), Style = "display: block; width: 8px; height: 6px" }],
        };
        var f = new Fixture(root);
        f.Client.Call("Resources.enable");

        var images = f.Client.Call("Resources.getImages")["images"]!.AsArray();
        Assert.NotEmpty(images);
        var image = images.First(i => i!["size"]!["width"]!.GetDouble() == 8);
        Assert.NotNull(image);
        Assert.Equal(8 * 6 * 4, image!["decodedBytes"]!.GetInt64());

        var fonts = f.Client.Call("Resources.getFonts")["fonts"]!.AsArray();
        Assert.All(fonts, font => Assert.False(string.IsNullOrEmpty(font!["family"]!.GetString())));

        var memory = f.Client.Call("Resources.getMemory");
        Assert.True(memory["managedBytes"]!.GetInt64() > 0);
        Assert.True(memory["displayListBytes"]!.GetInt64() > 0);
        Assert.True(memory["textureBytes"]!.IsNull);
        Assert.Equal(memory["displayListBytes"]!.GetInt64(), memory["breakdown"]!["displayList"]!.GetInt64());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference RegisterTemporaryImage(ImageIdMap map)
    {
        // 在独立方法里创建并登记，避免未优化代码里的局部变量延长位图寿命。
        var bitmap = new Bitmap(new PixelSize(8, 6));
        var weak = new WeakReference(bitmap);
        map.GetId(bitmap);
        return weak;
    }

    [Fact]
    public void Image_ids_are_stable_and_do_not_retain_bitmaps()
    {
        var map = new ImageIdMap();
        var alive = new Bitmap(new PixelSize(4, 4));
        string id = map.GetId(alive);
        Assert.Equal(id, map.GetId(alive));
        Assert.StartsWith("img", id);
        GC.KeepAlive(alive);

        var weak = RegisterTemporaryImage(map);
        for (int i = 0; i < 3 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(weak.IsAlive);
    }

    [Fact]
    public void Resource_inspector_keeps_image_ids_in_a_weak_map()
    {
        var f = new Fixture(SimpleRoot());
        var field = typeof(ElementResourceInspector).GetField("_imageIds", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.IsType<ImageIdMap>(field!.GetValue(f.DevTools.Target.Resources));
    }

    [Fact]
    public void GetAtlas_is_not_supported()
    {
        var f = new Fixture(SimpleRoot());
        f.Client.Call("Resources.enable");
        Assert.Equal(-32004L, f.Client.Fail("Resources.getAtlas", new JsonObject { ["kind"] = "glyph", ["page"] = 0 }));
    }
}
