using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render.Gpu;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;
using AwAUI.Scene;

namespace AwAUI.RenderTests;

/// <summary>
/// GPU 管线优化验证：向前回看合批（零分配侵入式链表 + 精确画家顺序）、SkylinePacker O(1) 边界合并与早退、
/// 以及 GpuRenderBackend.RenderSceneFrame 零每帧临时分配复用。
/// </summary>
public class GpuOptimizationTests
{
    sealed class FakeGpuTexture(int w, int h, GpuTextureFormat f, GpuTextureUsage u) : GpuTexture(w, h, f, u)
    {
        protected override void Release() { }
    }

    sealed class FakeGpuBuffer(int length) : GpuBuffer(length)
    {
        protected override void Release() { }
    }

    sealed class FakeSubmission : GpuSubmission
    {
        public override bool IsCompleted => true;
        public override void Wait() { }
        public override TimeSpan? GpuTime => null;
    }

    sealed class FakeRenderPass(GpuTexture target, List<(GpuPipelineKind Pipeline, GpuBlendState Blend, int First, int Count)> draws) : GpuRenderPass
    {
        GpuPipelineKind _pipeline;
        GpuBlendState _blend;

        public override GpuTexture Target => target;
        public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend) { _pipeline = kind; _blend = blend; }
        public override void SetScissor(PixelRect rect) { }
        public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest) { }
        public override void SetBuffer(int slot, in GpuBufferRange range) { }
        public override void SetUniforms(int slot, ReadOnlySpan<byte> data) { }
        public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance) =>
            draws.Add((_pipeline, _blend, firstInstance, instanceCount));
        public override void End() { }
    }

    sealed class FakeCommandList(List<(GpuPipelineKind Pipeline, GpuBlendState Blend, int First, int Count)> draws) : GpuCommandList
    {
        public byte[]? LastUploadedInstances { get; private set; }

        public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256)
        {
            if (LastUploadedInstances is null && data.Length > 0)
                LastUploadedInstances = data.ToArray();
            return new GpuBufferRange(new FakeGpuBuffer(data.Length), 0, data.Length);
        }

        public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes) => TextureUploads.Add(region);
        public List<PixelRect> TextureUploads { get; } = new();
        public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY) { }
        public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc) => new FakeRenderPass(desc.Target, draws);
        public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => throw new NotSupportedException();
        public override void Present(GpuSwapchain swapchain) { }
        public override GpuSubmission Submit() => new FakeSubmission();
        public override void Dispose() { }
    }

    sealed class FakeGpuDevice(GpuCapabilities? capabilities = null, int uploadCallCost = 2048) : GpuDevice
    {
        public override int TextureUploadCallCost => uploadCallCost;
        public List<(GpuPipelineKind Pipeline, GpuBlendState Blend, int First, int Count)> Draws { get; } = new();
        public override string Name => "Fake";
        public override string Api => "Fake";
        public override GpuCapabilities Capabilities { get; } = capabilities ?? new GpuCapabilities(4096, false);
        public override GpuTexture CreateTexture(in GpuTextureDesc desc) => new FakeGpuTexture(desc.Width, desc.Height, desc.Format, desc.Usage);
        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => throw new NotSupportedException();
        public override GpuCommandList BeginCommands() => new FakeCommandList(Draws);
        public override void WaitIdle() { }
        public override void Dispose() { }
    }

    static Bitmap MakeSolidBitmap(int w, int h, Color color)
    {
        var rgba = new byte[w * h * 4];
        byte r = (byte)(color.R * 255f + 0.5f);
        byte g = (byte)(color.G * 255f + 0.5f);
        byte b = (byte)(color.B * 255f + 0.5f);
        byte a = (byte)(color.A * 255f + 0.5f);
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = a;
        }
        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(w, h));
    }

    /// <summary>一屏新字形散落在图集各处：上传调用昂贵的设备合并成很少几次，便宜的设备少传多余的像素；两者都不能漏掉脏像素。</summary>
    [Theory]
    [InlineData(2048, 5, 64)]
    [InlineData(64 * 1024, 1, 4)]
    public void Scattered_glyph_uploads_are_merged_by_call_cost(int callCost, int minCalls, int maxCalls)
    {
        using var device = new FakeGpuDevice(uploadCallCost: callCost);
        using var page = new AtlasPage(device, 1024, 1024, 0, transient: false);
        var random = new Random(7);
        var dirty = new List<PixelRect>();
        for (int i = 0; i < 100; i++)
        {
            var r = new PixelRect(random.Next(0, 990), i / 25 * 40 + random.Next(0, 6), random.Next(6, 30), random.Next(10, 34));
            dirty.Add(r);
            page.MarkDirty(r);
        }

        var commands = new FakeCommandList(device.Draws);
        long bytes = 0;
        page.Upload(commands, ref bytes);

        Assert.InRange(commands.TextureUploads.Count, minCalls, maxCalls);
        Assert.Equal(commands.TextureUploads.Sum(u => (long)u.Width * u.Height), bytes);
        foreach (var r in dirty)
            Assert.Contains(commands.TextureUploads, u => u.X <= r.X && u.Y <= r.Y && u.Right >= r.Right && u.Bottom >= r.Bottom);

        page.Upload(commands, ref bytes);
        Assert.True(page.Dirty.IsEmpty);
    }

    [Fact]
    public void Lookback_batching_merges_alternating_non_overlapping_cards_from_30_to_3_draw_calls()
    {
        using var device = new FakeGpuDevice();
        using var atlas = new MaskAtlas(device, 1024, 4);
        using var luts = new GradientLuts(device);
        using var images = new ImageTextures(device);
        using var pool = new TexturePool(device);
        using var encoder = new FrameEncoder(device, pool);
        using var mainTex = device.CreateTexture(new GpuTextureDesc(1200, 200, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var iconA = MakeSolidBitmap(16, 16, Color.Parse("#ef4444"));
        using var iconB = MakeSolidBitmap(16, 16, Color.Parse("#3b82f6"));

        var gradient = new LinearGradientBrush(new Point(0, 0), new Point(80, 0),
            new[] { new GradientStop(0, Color.Parse("#111827")), new GradientStop(1, Color.Parse("#374151")) });

        // 10 张互不重叠的卡片，每张交替绘制 [渐变背景, 图标 A, 徽章 B]（共 30 个实例；无回看合批为 30 次 DrawCall）
        var dc = new DrawingContext();
        for (int card = 0; card < 10; card++)
        {
            float x = card * 100f;
            dc.FillRect(new Rect(x, 10, 80, 80), gradient);
            dc.DrawImage(iconA, new Rect(x + 8, 18, 20, 20));
            dc.DrawImage(iconB, new Rect(x + 48, 18, 20, 20));
        }

        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities) { Images = images };
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 1200, 200);
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        images.BeginFrame(1);
        recorder.Record(dc.Finish(), graph, full, full, 1, 1, null);

        Assert.Equal(30, graph.InstanceCount);
        Assert.False(graph.NeedsReorder);
        var drawOps = graph.Main.Ops.OfType<DrawFrameOp>().ToList();
        Assert.Equal(3, drawOps.Count);
        Assert.Equal((0, 10), (drawOps[0].First, drawOps[0].Count));
        Assert.Equal((10, 10), (drawOps[1].First, drawOps[1].Count));
        Assert.Equal((20, 10), (drawOps[2].First, drawOps[2].Count));

        // 校验每个合批内重排后的实例顺序严格对应 card 0..9，且批次 0 (背景) 在批次 1 (图标 A) 和批次 2 (徽章 B) 之前
        var instances = graph.Instances.ToArray();
        for (int card = 0; card < 10; card++)
        {
            float x = card * 100f;
            Assert.Equal(new Vector4(x, 10, x + 80, 90), instances[card].Bounds);
            Assert.Equal(new Vector4(x + 8, 18, x + 28, 38), instances[10 + card].Bounds);
            Assert.Equal(new Vector4(x + 48, 18, x + 68, 38), instances[20 + card].Bounds);
        }

        // 通过 FrameEncoder 编码验证实际 RHI DrawInstanced 次数与偏移完全一致
        using var cmds = (FakeCommandList)device.BeginCommands();
        encoder.Encode(cmds, graph, mainTex, GpuLoadAction.Clear, Color.White, atlas, luts, 1, images);
        Assert.Equal(3, encoder.DrawCalls);
        Assert.Equal(3, device.Draws.Count);
        Assert.Equal((0, 10), (device.Draws[0].First, device.Draws[0].Count));
        Assert.Equal((10, 10), (device.Draws[1].First, device.Draws[1].Count));
        Assert.Equal((20, 10), (device.Draws[2].First, device.Draws[2].Count));
        Assert.NotNull(cmds.LastUploadedInstances);
        var uploaded = MemoryMarshal.Cast<byte, GpuQuadInstance>(cmds.LastUploadedInstances);
        Assert.Equal(30, uploaded.Length);
        Assert.Equal(instances[0].Bounds, uploaded[0].Bounds);
        Assert.Equal(instances[29].Bounds, uploaded[29].Bounds);
    }

    [Fact]
    public void Lookback_batching_merges_specialized_pipelines_and_framebuffer_fetch_cards_from_30_to_3()
    {
        var caps = new GpuCapabilities(4096, false, supportsFramebufferFetch: true, supportsFusedFilterLayer: false, supportsSpecializedPipelines: true);
        using var atlas = new MaskAtlas(null, 1024, 4);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, caps);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 1400, 200);

        // 10 张非重叠卡片，每张交替：OuterShadow (Quad 管线) + SolidRect (QuadFast 管线) + Multiply (QuadFramebufferFetch 管线)
        var dc = new DrawingContext();
        for (int card = 0; card < 10; card++)
        {
            float x = card * 130f + 16f;
            dc.DrawBoxShadow(new RoundRect(new Rect(x, 20, 40, 40), 4), new BoxShadow(0, 0, 2, 0, Color.Parse("#00000040")));
            dc.FillRect(new Rect(x, 20, 40, 40), Color.White);
            dc.FillRect(new Rect(x + 8, 28, 24, 24), new Paint(Color.Parse("#2563eb"), BlendMode.Multiply));
        }

        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        recorder.Record(dc.Finish(), graph, full, full, 1, 1, null);

        Assert.Equal(30, graph.InstanceCount);
        var ops = graph.Main.Ops.OfType<DrawFrameOp>().ToList();
        Assert.Equal(3, ops.Count);
        Assert.Equal(GpuPipelineKind.Quad, ops[0].Pipeline);
        Assert.Equal(GpuPipelineKind.QuadFast, ops[1].Pipeline);
        Assert.Equal(GpuPipelineKind.QuadFramebufferFetch, ops[2].Pipeline);
        Assert.Equal((0, 10), (ops[0].First, ops[0].Count));
        Assert.Equal((10, 10), (ops[1].First, ops[1].Count));
        Assert.Equal((20, 10), (ops[2].First, ops[2].Count));

        var instances = graph.Instances.ToArray();
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(QuadShape.OuterShadow, instances[i].Kinds.Shape);
            Assert.Equal(QuadShape.Rect, instances[10 + i].Kinds.Shape);
            Assert.Equal(0u, instances[10 + i].Kinds.Blend);
            Assert.Equal((uint)BlendMode.Multiply + 1, instances[20 + i].Kinds.Blend);
        }
    }

    [Fact]
    public void Lookback_batching_strictly_preserves_painters_order_when_instances_overlap()
    {
        using var device = new FakeGpuDevice();
        using var atlas = new MaskAtlas(device, 1024, 4);
        using var luts = new GradientLuts(device);
        using var images = new ImageTextures(device);
        using var imgA = MakeSolidBitmap(16, 16, Color.Parse("#ff0000"));
        using var imgB = MakeSolidBitmap(16, 16, Color.Parse("#00ff00"));

        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities) { Images = images };
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 300, 200);

        // 情形 1：直接重叠 A1 → B → A2，A2 与 B 相交，绝不能跨过 B 并入 A1
        var dc1 = new DrawingContext();
        dc1.DrawImage(imgA, new Rect(0, 0, 50, 50));
        dc1.DrawImage(imgB, new Rect(20, 20, 50, 50));
        dc1.DrawImage(imgA, new Rect(30, 30, 50, 50));
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        images.BeginFrame(1);
        recorder.Record(dc1.Finish(), graph, full, full, 1, 1, null);

        var ops1 = graph.Main.Ops.OfType<DrawFrameOp>().ToList();
        Assert.Equal(3, ops1.Count);
        Assert.Equal(new Vector4(0, 0, 50, 50), graph.Instances[ops1[0].First].Bounds);
        Assert.Equal(new Vector4(20, 20, 70, 70), graph.Instances[ops1[1].First].Bounds);
        Assert.Equal(new Vector4(30, 30, 80, 80), graph.Instances[ops1[2].First].Bounds);

        // 情形 2：传递性重叠阻断：A2 合并进 A1，B2 合并进 B1 后扩展了 B1.Bounds；随后与 B2 重叠的 A3 必须被 B1.Bounds 挡住
        var dc2 = new DrawingContext();
        dc2.DrawImage(imgA, new Rect(0, 0, 20, 20));     // A1
        dc2.DrawImage(imgB, new Rect(0, 0, 20, 20));     // B1 (在 A1 上方)
        dc2.DrawImage(imgA, new Rect(100, 0, 20, 20));   // A2 (不与 B1 重叠 → 并入 A1)
        dc2.DrawImage(imgB, new Rect(100, 0, 20, 20));   // B2 (并入 B1，B1.Bounds 扩展到 [0,120)x[0,20))
        dc2.DrawImage(imgA, new Rect(105, 5, 10, 10));   // A3 (与 B2 重叠 → 禁止并入 A1！)
        atlas.BeginFrame(2);
        luts.BeginFrame(2);
        images.BeginFrame(2);
        recorder.Record(dc2.Finish(), graph, full, full, 1, 2, null);

        var ops2 = graph.Main.Ops.OfType<DrawFrameOp>().ToList();
        Assert.Equal(3, ops2.Count);
        Assert.Equal((0, 2), (ops2[0].First, ops2[0].Count));
        Assert.Equal((2, 2), (ops2[1].First, ops2[1].Count));
        Assert.Equal((4, 1), (ops2[2].First, ops2[2].Count));
        Assert.Equal(new Vector4(105, 5, 115, 15), graph.Instances[ops2[2].First].Bounds);

        // 情形 3：跨 RenderLayerFrameOp 屏障绝不回看合并（PopLayer 后插入不同图 B，再画图 A，A2 不能越过 RenderLayerFrameOp 并入 A1）
        var dc3 = new DrawingContext();
        dc3.DrawImage(imgA, new Rect(0, 0, 20, 20));
        dc3.PushLayer(new LayerOptions(0.5f, BlendMode.SrcOver, new Rect(40, 40, 20, 20)));
        dc3.FillRect(new Rect(40, 40, 20, 20), Color.Black);
        dc3.PopLayer();
        dc3.DrawImage(imgB, new Rect(70, 70, 20, 20));
        dc3.DrawImage(imgA, new Rect(100, 0, 20, 20));
        atlas.BeginFrame(3);
        luts.BeginFrame(3);
        images.BeginFrame(3);
        recorder.Record(dc3.Finish(), graph, full, full, 1, 3, null);

        Assert.Contains(graph.Main.Ops, op => op is RenderLayerFrameOp);
        var ops3 = graph.Main.Ops.OfType<DrawFrameOp>().ToList();
        Assert.Equal(1, ops3[0].Count); // 屏障前的 A1 绝不被屏障后的 A2 并入
        Assert.Equal(3, ops3.Count); // A1 | (RenderLayerOp) | [LayerComposite+imgB] | A2
    }

    [Fact]
    public void Lookback_batching_respects_window_depth_16()
    {
        using var device = new FakeGpuDevice();
        using var atlas = new MaskAtlas(device, 1024, 4);
        using var luts = new GradientLuts(device);
        using var images = new ImageTextures(device);
        var bitmaps = new Bitmap[17];
        try
        {
            for (int i = 0; i < bitmaps.Length; i++)
                bitmaps[i] = MakeSolidBitmap(4, 4, Color.FromRgba((byte)(i * 10), 100, 200, 255));

            var dc = new DrawingContext();
            // 17 个互不重叠、互不兼容的批次 D0..D16
            for (int i = 0; i < 17; i++)
                dc.DrawImage(bitmaps[i], new Rect(i * 10, 0, 8, 8));
            // 再画一个与 D0 兼容的非重叠图：D0 在 17 个 op 之前，超出 K=16 窗口，不能并入 D0
            dc.DrawImage(bitmaps[0], new Rect(0, 20, 8, 8));
            // 再画一个与 D2 兼容的非重叠图：D2 距离末尾仅 16 个 op（ops[2] 到 ops[17] 共 16 个），在窗口内，可以并入 D2
            dc.DrawImage(bitmaps[2], new Rect(20, 20, 8, 8));

            var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities) { Images = images };
            var graph = new FrameGraph();
            var full = new PixelRect(0, 0, 400, 100);
            atlas.BeginFrame(1);
            luts.BeginFrame(1);
            images.BeginFrame(1);
            recorder.Record(dc.Finish(), graph, full, full, 1, 1, null);

            var ops = graph.Main.Ops.OfType<DrawFrameOp>().ToList();
            Assert.Equal(18, ops.Count);
            Assert.Equal(1, ops[0].Count);  // D0 未被并入
            Assert.Equal(2, ops[2].Count);  // D2 在窗口内被并入
            Assert.Equal(1, ops[17].Count); // 新建的 D0 批次
        }
        finally
        {
            foreach (var b in bitmaps) b?.Dispose();
        }
    }

    static bool Overlaps((int X, int Y, int W, int H) a, (int X, int Y, int W, int H) b) =>
        a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

    static void AssertSkylineInvariants(SkylinePacker packer)
    {
        Assert.True(packer.SegmentCount >= 1);
        int expectedX = 0;
        int prevY = -1;
        for (int i = 0; i < packer.SegmentCount; i++)
        {
            var (x, y, w) = packer.GetSegment(i);
            Assert.Equal(expectedX, x);
            Assert.True(w > 0, $"Segment {i} has non-positive width {w}");
            Assert.InRange(y, 0, packer.Height);
            if (i > 0)
                Assert.NotEqual(prevY, y); // 绝不允许相邻等高段残留
            expectedX += w;
            prevY = y;
        }
        Assert.Equal(packer.Width, expectedX);
    }

    [Fact]
    public void SkylinePacker_boundary_merge_and_early_out_preserve_invariants_without_overlap()
    {
        // 1. 显式测试：填平山谷时左右两边界同时与新段等高，合并为单一段
        var valley = new SkylinePacker(100, 100);
        Assert.True(valley.TryPack(30, 20, out int x0, out int y0));
        Assert.Equal((0, 0), (x0, y0));
        AssertSkylineInvariants(valley);
        Assert.True(valley.TryPack(40, 10, out int x1, out int y1));
        Assert.Equal((30, 0), (x1, y1));
        AssertSkylineInvariants(valley);
        Assert.True(valley.TryPack(30, 20, out int x2, out int y2));
        Assert.Equal((70, 0), (x2, y2));
        AssertSkylineInvariants(valley);
        Assert.Equal(3, valley.SegmentCount); // [(0,20,30), (30,10,40), (70,20,30)]

        // 在 (30,10) 处放入 40x10 填平山谷 → 三段等高 y=20，应一次合并成 1 段 [(0,20,100)]
        Assert.True(valley.TryPack(40, 10, out int x3, out int y3));
        Assert.Equal((30, 10), (x3, y3));
        AssertSkylineInvariants(valley);
        Assert.Equal(1, valley.SegmentCount);
        Assert.Equal((0, 20, 100), valley.GetSegment(0));

        // 2. 跨多个完全覆盖段 + 右端部分截短（RemoveRange 路径）
        var multi = new SkylinePacker(100, 100);
        for (int i = 0; i < 5; i++)
            Assert.True(multi.TryPack(10, 5 + i * 2, out _, out _));
        AssertSkylineInvariants(multi);
        // 放入一个 45x10 的宽矩形覆盖多段并截短右邻
        Assert.True(multi.TryPack(45, 10, out _, out _));
        AssertSkylineInvariants(multi);

        // 3. 大规模随机装箱：每次插入后校验无重叠、在界内、连续划分且零相邻等高段
        foreach (int size in new[] { 64, 256, 512 })
        {
            var packer = new SkylinePacker(size, size);
            var rng = new Random(size * 31 + 7);
            var placed = new List<(int X, int Y, int W, int H)>();
            long area = 0;
            for (int step = 0; step < 2000; step++)
            {
                int w = 1 + rng.Next(Math.Min(32, size));
                int h = 1 + rng.Next(Math.Min(32, size));
                if (!packer.TryPack(w, h, out int x, out int y)) continue;
                Assert.InRange(x, 0, size - w);
                Assert.InRange(y, 0, size - h);
                var rect = (x, y, w, h);
                for (int p = 0; p < placed.Count; p++)
                    Assert.False(Overlaps(placed[p], rect), $"{rect} overlaps {placed[p]}");
                placed.Add(rect);
                area += (long)w * h;
                AssertSkylineInvariants(packer);
            }
            Assert.Equal(area, packer.UsedArea);
            Assert.True(area > size * size * 0.70, $"size={size} utilisation {area / (double)(size * size):P1}");
        }
    }

    [Fact]
    public void Retained_texture_rechecks_nested_bitmap_versions_without_rehashing_the_recording()
    {
        using var cache = new GpuLayerCache();
        using var image = new Bitmap(new PixelSize(4, 4));
        var rect = new Rect(0, 0, 4, 4);
        using var dc = new DrawingContext();
        dc.DrawImage(image, rect);
        using var parent = new DrawingContext();
        parent.DrawDisplayList(dc.Finish());
        var list = parent.Finish();
        var id = new LayerId(7);
        static GpuTexture Texture() => new FakeGpuTexture(4, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled);
        cache.Store(id, Texture(), list, rect, 1, 1);
        Assert.True(cache.TryGet(id, list, rect, 1, 2, out _));
        image.Invalidate();
        Assert.False(cache.TryGet(id, list, rect, 1, 3, out _));
        cache.Store(id, Texture(), list, rect, 1, 3);
        Assert.True(cache.TryGet(id, list, rect, 1, 4, out _));
        image.Dispose();
        Assert.False(cache.TryGet(id, list, rect, 1, 5, out _));
    }

    [Fact]
    public void RenderSceneFrame_reuses_resolved_dictionary_and_pooled_ops_across_frames()
    {
        using var device = new FakeGpuDevice();
        using var backend = new GpuRenderBackend(device, ownsDevice: false);
        using var target = device.CreateTexture(new GpuTextureDesc(200, 120, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

        var dc1 = new DrawingContext();
        dc1.FillRect(new Rect(0, 0, 80, 50), Color.Parse("#ef4444"));
        var dl1 = dc1.Finish();

        var dc2 = new DrawingContext();
        dc2.FillRect(new Rect(0, 0, 80, 50), Color.Parse("#3b82f6"));
        var dl2 = dc2.Finish();

        var layer1 = new ContentLayer(new LayerId(1), new Rect(10, 10, 80, 50), dl1);
        var layer2 = new ContentLayer(new LayerId(2), new Rect(100, 10, 80, 50), dl2);
        var root = new ContentLayer(new LayerId(0), new Rect(0, 0, 200, 120), null, children: new[] { layer1, layer2 });
        var scene = new SceneFrame(1, new PixelSize(200, 120), 1.0, root);
        var full = new PixelRect(0, 0, 200, 120);

        // 第 1 帧：2 个保留层未命中缓存（各自光栅化 1 次 + 合成 2 次）
        using (var cmds = device.BeginCommands())
        {
            var stats1 = backend.RenderSceneFrame(cmds, scene, target, full, Color.White);
            Assert.Equal(2, stats1.Layers);
            Assert.Equal(2, stats1.Instances);
            Assert.Equal(0, backend.Statistics.RetainedLayerHits);
            Assert.Equal(2, backend.Statistics.RetainedLayerMisses);
        }

        // 第 2..5 帧：全部命中缓存，复用内部 _resolvedLayers 字典与 FrameGraph 池化对象
        for (int f = 2; f <= 5; f++)
        {
            using var cmds = device.BeginCommands();
            var stats = backend.RenderSceneFrame(cmds, scene, target, full, Color.White);
            Assert.Equal(2, stats.Layers);
            Assert.Equal(2, stats.Instances);
            Assert.Equal(2, stats.DrawCalls);
        }

        Assert.Equal(8, backend.Statistics.RetainedLayerHits);
        Assert.Equal(2, backend.Statistics.RetainedLayerMisses);
    }

    [Fact]
    public void Rewritten_frame_slot_does_not_replay_a_stale_gpu_template()
    {
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 64, 64);
        var slots = new VisualSlotTable();
        uint id = slots.Allocate(out uint generation);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer buffer = default;
        DisplayList Draw(Color color)
        {
            dc.ResetForFrame(ref buffer);
            dc.FillRect(new Rect(1, 1, 6, 6), color);
            dc.PushVisualSlot(id, generation, new Rect(12, 12, 8, 8), canNeedLayer: false);
            dc.FillRect(new Rect(12, 12, 8, 8), Color.Black);
            dc.PopVisualSlot();
            return dc.FinishReusing(ref buffer);
        }
        Vector4 Record(DisplayList list, int frame)
        {
            atlas.BeginFrame(frame);
            luts.BeginFrame(frame);
            recorder.Record(list, graph, target, target, 1, frame, null, visualSlots: slots);
            atlas.EndFrame();
            return graph.Instances[0].Color;
        }
        var initial = Draw(Color.Black);
        var black = Record(initial, 1);
        Assert.Equal(black, Record(initial, 2));
        Assert.Equal(black, Record(initial, 3));
        var updated = Draw(Color.White);
        Assert.Same(initial, updated);
        Assert.NotEqual(black, Record(updated, 4));
    }

    [Fact]
    public void Transformed_shadows_reuse_coverage_only_for_whole_pixel_motion_with_matching_geometry()
    {
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 512, 320);
        int frame = 0;

        (Vector2 Slot, Vector4 Color, Vector4 Bounds, byte[] Pixels) Draw(float x, float y, Color tint, float blur = 4,
            float skew = 0.125f, float spread = 0, PixelRect? damage = null)
        {
            using var dc = new DrawingContext();
            dc.Transform(new Matrix3x2(1, skew, -skew, 1, x, y));
            dc.DrawBoxShadow(new RoundRect(new Rect(4, 4, 72, 38), 7), new BoxShadow(0, 3, blur, spread, tint));
            atlas.BeginFrame(++frame);
            luts.BeginFrame(frame);
            recorder.Record(dc.Finish(), graph, target, damage ?? target, 1, frame, null);
            var op = Assert.Single(graph.Main.Ops.OfType<DrawFrameOp>());
            var q = graph.Instances[op.First];
            var slot = new Vector2(q.Texture.X + q.Bounds.X, q.Texture.Y + q.Bounds.Y);
            var page = Assert.Single(atlas.Pages);
            int width = (int)(q.Bounds.Z - q.Bounds.X), height = (int)(q.Bounds.W - q.Bounds.Y);
            var bytes = new byte[width * height];
            for (int i = 0; i < height; ++i)
                page.Shadow.AsSpan(((int)slot.Y + i) * page.Width + (int)slot.X, width).CopyTo(bytes.AsSpan(i * width));
            atlas.EndFrame();
            return (slot, q.Color, q.Bounds, bytes);
        }

        var a = Draw(62.5f, 48, Color.Black);
        var b = Draw(178.5f, 93, Color.White);
        Assert.Contains(a.Pixels, x => x > 0);
        Assert.Equal(a.Slot, b.Slot);
        Assert.NotEqual(a.Color, b.Color);
        Assert.Equal(a.Bounds + new Vector4(116, 45, 116, 45), b.Bounds);
        Assert.NotEqual(a.Slot, Draw(178.75f, 93, Color.Black).Slot);
        Assert.NotEqual(a.Slot, Draw(178.5f, 93, Color.Black, skew: 0.25f).Slot);
        Assert.NotEqual(a.Slot, Draw(178.5f, 93, Color.Black, spread: 2).Slot);
        Assert.NotEqual(a.Slot, Draw(178.5f, 93, Color.Black, damage: new PixelRect(180, 96, 36, 32)).Slot);
        var large = Draw(62.5f, 48, Color.Black, blur: 22);
        Assert.NotEqual(large.Slot, Draw(63.5f, 49, Color.Black, blur: 22).Slot);
        recorder.ClearShadowSlots();
        var fresh = Draw(178.5f, 93, Color.White);
        Assert.NotEqual(b.Slot, fresh.Slot);
        Assert.Equal(b.Pixels, fresh.Pixels);
    }

    [Fact]
    public void Nested_rounded_clips_reuse_only_a_shared_integer_translation()
    {
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 360, 240);
        int frame = 0;

        Vector2 Record(float x, float y, float outerShift = 0, PixelRect? damage = null)
        {
            using var dc = new DrawingContext();
            dc.Translate(x, y);
            // 两条圆弧相交，无法简化成一个解析圆角矩形。
            dc.ClipRoundRect(new RoundRect(new Rect(20 + outerShift, 20, 156, 52), 12));
            dc.ClipRoundRect(new RoundRect(new Rect(24, 22, 166, 96), 6));
            dc.FillRect(new Rect(15, 15, 180, 110), Color.White);
            atlas.BeginFrame(++frame);
            luts.BeginFrame(frame);
            recorder.Record(dc.Finish(), graph, target, damage ?? target, 1, frame, null);
            var op = Assert.Single(graph.Main.Ops.OfType<DrawFrameOp>());
            var clip = graph.Instances[op.First].Clip;
            Assert.Equal(1f, clip.Z);
            atlas.EndFrame();
            // 把图集采样偏移还原到局部原点。相同值表示使用了同一块蒙版。
            return new Vector2(clip.X + MathF.Floor(x), clip.Y + MathF.Floor(y));
        }

        var first = Record(16.25f, 40.75f);
        Assert.Equal(first, Record(113.25f, -3.25f));
        Assert.Equal(first, Record(-8.75f, 64.75f, damage: new PixelRect(12, 85, 64, 40)));
        Assert.NotEqual(first, Record(113.5f, -3.25f));
        Assert.NotEqual(first, Record(113.25f, -3.25f, outerShift: 3));
        Assert.Equal(first, Record(16.25f, 40.75f));
    }

    [Fact]
    public void Nested_rounded_clips_reuse_atlas_slots_without_loh_or_transient_texture_churn()
    {
        // Reproduces AwAUI#6 (2x Retina SelectionPage): outer 880x180 rounded container (1760x360 px > 1024 page size)
        // + inner 880x240 rounded repeater + 4-column 416x184 grid (832x368 px), emitting 40 nested clips per scroll frame.
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 2360, 1560);

        static DisplayList BuildScrollFrame(float scrollOffset)
        {
            var dc = new DrawingContext();
            // Card 1: oversized (>1024px wide at 2x) nested rounded clip repeated 14 times
            dc.Save();
            dc.ClipRoundRect(new RoundRect(new Rect(20, 20, 880, 178), 6));
            for (int r = 0; r < 14; r++)
            {
                dc.Save();
                dc.ClipRoundRect(new RoundRect(new Rect(20, 20, 880, 240), 4));
                dc.FillRect(new Rect(24, 24 + (r * 30 - scrollOffset % 30), 860, 28), Color.FromRgba(40, 120, 200, 255));
                dc.Restore();
            }
            dc.Restore();

            // Card 2: regular-sized (832x368 px at 2x) nested rounded clip repeated 24 times
            dc.Save();
            dc.ClipRoundRect(new RoundRect(new Rect(480, 260, 416, 184), 6));
            for (int t = 0; t < 24; t++)
            {
                dc.Save();
                dc.ClipRoundRect(new RoundRect(new Rect(480, 260, 416, 240), 4));
                dc.FillRect(new Rect(484 + (t % 4) * 100, 264 + (t / 4) * 56, 92, 48), Color.FromRgba(80, 160, 90, 255));
                dc.Restore();
            }
            dc.Restore();
            return dc.Finish();
        }

        // Warmup frames 1..2
        for (int f = 1; f <= 2; f++)
        {
            atlas.BeginFrame(f);
            luts.BeginFrame(f);
            recorder.Record(BuildScrollFrame(f * 15f), graph, target, target, 2.0, f, Color.White);
            atlas.EndFrame();
        }

        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 3; f <= 62; f++)
        {
            atlas.BeginFrame(f);
            luts.BeginFrame(f);
            recorder.Record(BuildScrollFrame(f * 15f), graph, target, target, 2.0, f, Color.White);
            Assert.Equal(0, atlas.TransientPageCount);
            Assert.True(atlas.Pages.Count <= MaskAtlas.DefaultMaxPages, $"MaskAtlas overflowed MaxPages: {atlas.Pages.Count}");
            Assert.True(atlas.CachedLargePageCount <= 2, $"Expected at most 2 cached large pages, got {atlas.CachedLargePageCount}");
            atlas.EndFrame();
        }
        long afterBytes = GC.GetAllocatedBytesForCurrentThread();
        long perFrameBytes = (afterBytes - beforeBytes) / 60;

        // Previously ~63 MB/frame LOH float[] (~3.78 GB over 60 frames); with caching + pooling should be < 200 KB/frame.
        Assert.True(perFrameBytes < 256 * 1024, $"Expected < 256 KB/frame allocated during nested clip scroll, got {perFrameBytes:N0} B/frame.");
    }

    [Fact]
    public void Concentric_padded_rounded_clips_stay_analytic_without_mask_rasterization()
    {
        // Reproduces BlockGroupShowcase (outer rounded-[18px] + p-4=16px + inner rounded-[14px] + p-5=20px + DeliveryTracker rounded-surface).
        // Even though padding (16px) < outer radius (18px), the inner 14px rounded corners lie strictly inside the outer 18px rounded corners.
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 2760, 4400);

        var dc = new DrawingContext();
        for (int i = 0; i < 14; i++)
        {
            dc.Save();
            dc.ClipRoundRect(new RoundRect(new Rect(40, 40, 700, 1080), 18));
            dc.ClipRoundRect(new RoundRect(new Rect(56, 110, 668, 994), 14));
            dc.ClipRoundRect(new RoundRect(new Rect(76, 130, 628, 954), 12));
            dc.FillRect(new Rect(90, 140 + i * 50, 580, 40), Color.FromRgba(30, 100, 220, 255));
            dc.Restore();
        }
        var dl = dc.Finish();

        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        recorder.Record(dl, graph, target, target, 2.0, 1, Color.White);
        Assert.Equal(0, atlas.TransientPageCount);
        Assert.Equal(0, atlas.CachedLargePageCount);
        Assert.Equal(0, atlas.FrameOverflowBytes);
        atlas.EndFrame();
    }

    [Fact]
    public void Three_level_overlapping_rounded_clips_reuse_cached_mask_without_loh_churn()
    {
        // True 3-level overlapping rounded clips (e.g., DeliveryTracker scrolled across outer rounded borders) repeated 14 times in one frame.
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null);
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 2760, 4400);

        static DisplayList BuildFrame()
        {
            var dc = new DrawingContext();
            for (int i = 0; i < 14; i++)
            {
                dc.Save();
                dc.ClipRoundRect(new RoundRect(new Rect(40, 40, 660, 1020), 18));
                dc.ClipRoundRect(new RoundRect(new Rect(42, 42, 656, 1016), 14));
                dc.ClipRoundRect(new RoundRect(new Rect(44, 44, 626, 978), 12));
                dc.FillRect(new Rect(60, 60 + i * 55, 580, 44), Color.FromRgba(60, 140, 90, 255));
                dc.Restore();
            }
            return dc.Finish();
        }

        // Warmup frames 1..2
        for (int f = 1; f <= 2; f++)
        {
            atlas.BeginFrame(f);
            luts.BeginFrame(f);
            recorder.Record(BuildFrame(), graph, target, target, 2.0, f, Color.White);
            atlas.EndFrame();
        }

        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 3; f <= 22; f++)
        {
            atlas.BeginFrame(f);
            luts.BeginFrame(f);
            recorder.Record(BuildFrame(), graph, target, target, 2.0, f, Color.White);
            Assert.Equal(0, atlas.TransientPageCount);
            Assert.Equal(0, atlas.FrameOverflowBytes);
            Assert.True(atlas.CachedLargePageCount <= 2, $"Expected at most 2 cached large pages, got {atlas.CachedLargePageCount}");
            atlas.EndFrame();
        }
        long afterBytes = GC.GetAllocatedBytesForCurrentThread();
        long perFrameBytes = (afterBytes - beforeBytes) / 20;

        // Previously ~307 MB/frame LOH float[] + transient atlas textures; with 3-level caching should be < 256 KB/frame.
        Assert.True(perFrameBytes < 256 * 1024, $"Expected < 256 KB/frame allocated for 3-level nested clips, got {perFrameBytes:N0} B/frame.");
    }

    [Fact]
    public void Repeated_small_round_corner_svg_strokes_batch_in_single_pass_without_offscreen_layers()
    {
        // Regression #312: 40 identical 20×20 two-segment round-cap/join strokes (M3 10 L9 17 L21 5 in 24×24 viewBox)
        // on a white background should reuse the PathMaskCache entry in MaskAtlas and batch into 0 layers / 1 pass / 1 draw.
        var caps = new GpuCapabilities(
            maxTextureSize: 16384,
            supportsGpuTimestamps: false,
            supportsFusedFilterLayer: true,
            supportsSpecializedPipelines: true,
            supportsPerspectiveQuad: true,
            supportsCapsuleQuad: true,
            supportsMaxBlend: true);
        using var device = new FakeGpuDevice(caps);
        using var atlas = new MaskAtlas(device, 1024, 4);
        using var luts = new GradientLuts(device);
        using var pool = new TexturePool(device);
        using var encoder = new FrameEncoder(device, pool);
        using var mainTex = device.CreateTexture(new GpuTextureDesc(960, 240, GpuTextureFormat.Bgra8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 960, 240);

        var iconPath = new PathBuilder().MoveTo(3, 10).LineTo(9, 17).LineTo(21, 5).ToPath();
        var stroke = new Stroke(1.75f, StrokeCap.Round, StrokeJoin.Round);
        var color = Color.Parse("#303030");
        float iconScale = 20f / 24f;

        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 960, 240), Color.White);
        for (int i = 0; i < 40; i++)
        {
            dc.Save();
            dc.Translate(i * 20f, 110f);
            dc.Transform(Matrix3x2.CreateScale(iconScale, iconScale));
            dc.StrokePath(iconPath, color, stroke);
            dc.Restore();
        }
        var dl = dc.Finish();

        // Frame 1: rasterizes once, caches in PathMaskCache, 39 same-frame hits, 0 offscreen layers, 1 pass, 1 draw call.
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        recorder.Record(dl, graph, full, full, 1, 1, null);
        using (var cmds = (FakeCommandList)device.BeginCommands())
            encoder.Encode(cmds, graph, mainTex, GpuLoadAction.Clear, Color.White, atlas, luts, 1);
        Assert.Empty(graph.Layers);
        Assert.Equal(1, encoder.RenderPasses);
        Assert.Equal(1, encoder.DrawCalls);
        Assert.Equal(1, recorder.PathMasksRasterized);
        atlas.EndFrame();

        // Frame 2: 100% cross-frame cache hit, 0 rasterizations, 0 offscreen layers, 1 pass, 1 draw call.
        atlas.BeginFrame(2);
        luts.BeginFrame(2);
        recorder.Record(dl, graph, full, full, 1, 2, null);
        using (var cmds = (FakeCommandList)device.BeginCommands())
            encoder.Encode(cmds, graph, mainTex, GpuLoadAction.Clear, Color.White, atlas, luts, 2);
        Assert.Empty(graph.Layers);
        Assert.Equal(1, encoder.RenderPasses);
        Assert.Equal(1, encoder.DrawCalls);
        Assert.Equal(0, recorder.PathMasksRasterized);
        atlas.EndFrame();
    }

    [Fact]
    public void Distinct_small_round_corner_strokes_pack_into_atlas_in_single_pass()
    {
        var caps = new GpuCapabilities(
            maxTextureSize: 16384,
            supportsGpuTimestamps: false,
            supportsFusedFilterLayer: true,
            supportsSpecializedPipelines: true,
            supportsPerspectiveQuad: true,
            supportsCapsuleQuad: true,
            supportsMaxBlend: true);
        using var device = new FakeGpuDevice(caps);
        using var atlas = new MaskAtlas(device, 1024, 4);
        using var luts = new GradientLuts(device);
        using var pool = new TexturePool(device);
        using var encoder = new FrameEncoder(device, pool);
        using var mainTex = device.CreateTexture(new GpuTextureDesc(960, 240, GpuTextureFormat.Bgra8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 960, 240);

        var stroke = new Stroke(1.75f, StrokeCap.Round, StrokeJoin.Round);
        var color = Color.Parse("#303030");
        float iconScale = 20f / 24f;

        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 960, 240), Color.White);
        for (int i = 0; i < 40; i++)
        {
            var p = new PathBuilder()
                .MoveTo(3, 4 + (i % 7))
                .LineTo(10 + (i % 5), 18)
                .LineTo(21, 5 + (i % 9))
                .ToPath();
            dc.Save();
            dc.Translate(i * 20f, 110f);
            dc.Transform(Matrix3x2.CreateScale(iconScale, iconScale));
            dc.StrokePath(p, color, stroke);
            dc.Restore();
        }
        var dl = dc.Finish();

        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        recorder.Record(dl, graph, full, full, 1, 1, null);
        using (var cmds = (FakeCommandList)device.BeginCommands())
            encoder.Encode(cmds, graph, mainTex, GpuLoadAction.Clear, Color.White, atlas, luts, 1);

        Assert.Empty(graph.Layers);
        Assert.Equal(1, encoder.RenderPasses);
        Assert.Equal(1, encoder.DrawCalls);
        Assert.Equal(40, recorder.PathMasksRasterized);
        atlas.EndFrame();
    }

    [Fact]
    public void Single_segment_and_large_or_shared_round_strokes_keep_capsule_paths()
    {
        var caps = new GpuCapabilities(
            maxTextureSize: 16384,
            supportsGpuTimestamps: false,
            supportsFusedFilterLayer: true,
            supportsSpecializedPipelines: true,
            supportsPerspectiveQuad: true,
            supportsCapsuleQuad: true,
            supportsMaxBlend: true);
        using var device = new FakeGpuDevice(caps);
        using var atlas = new MaskAtlas(device, 1024, 4);
        using var luts = new GradientLuts(device);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities);
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 960, 240);
        var stroke = new Stroke(2f, StrokeCap.Round, StrokeJoin.Round);

        // 1. Collinear multi-point straight path collapses to 1 segment -> direct analytic capsule, zero atlas rasterization.
        var straight = new PathBuilder().MoveTo(3, 12).LineTo(10, 12).LineTo(21, 12).ToPath();
        var dc1 = new DrawingContext();
        dc1.StrokePath(straight, Color.Black, stroke);
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        recorder.Record(dc1.Finish(), graph, full, full, 1, 1, null);
        Assert.Empty(graph.Layers);
        Assert.Equal(0, recorder.PathMasksRasterized);
        atlas.EndFrame();

        // 2. Large immutable multi-segment path (> 256px wide) keeps GPU R8Unorm Max layer without polluting MaskAtlas.
        var largeCorner = new PathBuilder().MoveTo(10, 20).LineTo(200, 120).LineTo(420, 20).ToPath();
        var dc2 = new DrawingContext();
        dc2.StrokePath(largeCorner, Color.Black, stroke);
        atlas.BeginFrame(2);
        luts.BeginFrame(2);
        recorder.Record(dc2.Finish(), graph, full, full, 1, 2, null);
        Assert.Single(graph.Layers);
        Assert.Equal(GpuTextureFormat.R8Unorm, graph.Layers[0].Format);
        Assert.Equal(0, recorder.PathMasksRasterized);
        atlas.EndFrame();

        // 3. DrawPolyline (shared transient path) keeps GPU R8Unorm Max layer for dynamic curves/ink.
        var dc3 = new DrawingContext();
        dc3.DrawPolyline([new Point(10, 10), new Point(16, 20), new Point(28, 8)], Color.Black, stroke);
        atlas.BeginFrame(3);
        luts.BeginFrame(3);
        recorder.Record(dc3.Finish(), graph, full, full, 1, 3, null);
        Assert.Single(graph.Layers);
        Assert.Equal(GpuTextureFormat.R8Unorm, graph.Layers[0].Format);
        Assert.Equal(0, recorder.PathMasksRasterized);
        atlas.EndFrame();

        // 4. Small DrawSmoothCurve sparkline falls back to MaskAtlas (parity with StrokePath & zero offscreen layers).
        var dc4 = new DrawingContext();
        dc4.DrawSmoothCurve([new Point(2, 24), new Point(14, 8), new Point(28, 30), new Point(44, 10)], Color.Black, stroke);
        atlas.BeginFrame(4);
        luts.BeginFrame(4);
        recorder.Record(dc4.Finish(), graph, full, full, 1, 4, null);
        Assert.Empty(graph.Layers);
        Assert.Equal(1, recorder.PathMasksRasterized);
        atlas.EndFrame();
    }
}
