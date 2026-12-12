using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.RenderTests;

public class VisualSlotRenderTests
{
    static byte[] RenderSoftware(DisplayList list, int w, int h, VisualSlotTable? slots = null, PixelRect? damage = null, int threads = 1)
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(w, h), 1.0);
        target.Render(list, new RenderOptions(Color.White, damage, visualSlots: slots));
        return target.Bitmap.ToRgbaUnpremultiplied();
    }

    static void AssertPixelsIdentical(byte[] expected, byte[] actual, int width)
    {
        if (expected.AsSpan().SequenceEqual(actual)) return;
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] != actual[i])
            {
                int px = (i / 4) % width;
                int py = (i / 4) / width;
                Assert.Fail($"Pixel mismatch at ({px},{py}) channel {i % 4}: expected {expected[i]}, got {actual[i]}");
            }
        }
    }

    [Fact]
    public void Software_VisualSlot_matches_reference_render_across_translate_scale_opacity_clip_and_invisible()
    {
        var table = new VisualSlotTable();
        uint slotId = table.Allocate(out uint gen);

        // Single DisplayList recorded ONCE and replayed across 4 mutated slot states!
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 120, 120), Color.Parse("#f1f5f9"));
        dc.PushVisualSlot(slotId, gen, new Rect(10, 10, 40, 30), canNeedLayer: true);
        dc.FillRoundRect(new RoundRect(new Rect(10, 10, 40, 30), 6f), Color.Parse("#2563eb"));
        dc.FillRect(new Rect(20, 18, 20, 14), Color.Parse("#f59e0b"));
        dc.PopVisualSlot();
        var slottedList = dc.Finish();

        // Case 1: Pure translation (30, 45)
        {
            ref var s = ref table.GetRef(slotId);
            s.Transform = Matrix3x2.CreateTranslation(30, 45);
            s.Opacity = 1f;
            s.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;

            var refDc = new DrawingContext();
            refDc.FillRect(new Rect(0, 0, 120, 120), Color.Parse("#f1f5f9"));
            refDc.Save();
            refDc.Transform(s.Transform);
            refDc.FillRoundRect(new RoundRect(new Rect(10, 10, 40, 30), 6f), Color.Parse("#2563eb"));
            refDc.FillRect(new Rect(20, 18, 20, 14), Color.Parse("#f59e0b"));
            refDc.Restore();

            AssertPixelsIdentical(RenderSoftware(refDc.Finish(), 120, 120), RenderSoftware(slottedList, 120, 120, table), 120);
        }

        // Case 2: Scale + Opacity 0.5f (group isolation)
        {
            ref var s = ref table.GetRef(slotId);
            s.Transform = Matrix3x2.CreateScale(1.5f, 1.5f, new Vector2(30, 25)) * Matrix3x2.CreateTranslation(15, 20);
            s.Opacity = 0.5f;
            s.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.HasOpacity | VisualSlotFlags.AffineOnly;

            var refDc = new DrawingContext();
            refDc.FillRect(new Rect(0, 0, 120, 120), Color.Parse("#f1f5f9"));
            refDc.Save();
            refDc.Transform(s.Transform);
            refDc.PushLayer(new LayerOptions(0.5f));
            refDc.FillRoundRect(new RoundRect(new Rect(10, 10, 40, 30), 6f), Color.Parse("#2563eb"));
            refDc.FillRect(new Rect(20, 18, 20, 14), Color.Parse("#f59e0b"));
            refDc.PopLayer();
            refDc.Restore();

            AssertPixelsIdentical(RenderSoftware(refDc.Finish(), 120, 120), RenderSoftware(slottedList, 120, 120, table), 120);
        }

        // Case 3: ClipRect inside slot
        {
            ref var s = ref table.GetRef(slotId);
            s.Transform = Matrix3x2.CreateTranslation(20, 10);
            s.Opacity = 1f;
            s.ClipRect = new Rect(10, 10, 20, 30);
            s.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.HasClipRect | VisualSlotFlags.AffineOnly;

            var refDc = new DrawingContext();
            refDc.FillRect(new Rect(0, 0, 120, 120), Color.Parse("#f1f5f9"));
            refDc.Save();
            refDc.Transform(s.Transform);
            refDc.ClipRect(s.ClipRect, antiAlias: false);
            refDc.FillRoundRect(new RoundRect(new Rect(10, 10, 40, 30), 6f), Color.Parse("#2563eb"));
            refDc.FillRect(new Rect(20, 18, 20, 14), Color.Parse("#f59e0b"));
            refDc.Restore();

            AssertPixelsIdentical(RenderSoftware(refDc.Finish(), 120, 120), RenderSoftware(slottedList, 120, 120, table), 120);
        }

        // Case 4: Invisible (Opacity = 0) skips inner draws completely
        {
            ref var s = ref table.GetRef(slotId);
            s.Transform = Matrix3x2.Identity;
            s.Opacity = 0f;
            s.Flags = VisualSlotFlags.Invisible;

            var refDc = new DrawingContext();
            refDc.FillRect(new Rect(0, 0, 120, 120), Color.Parse("#f1f5f9"));

            AssertPixelsIdentical(RenderSoftware(refDc.Finish(), 120, 120), RenderSoftware(slottedList, 120, 120, table), 120);
        }
    }

    [Fact]
    public void Software_parallel_bands_and_partial_damage_match_serial_full_redraw_byte_for_byte()
    {
        var table = new VisualSlotTable();
        uint slotId = table.Allocate(out uint gen);

        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 640, 480), Color.Parse("#ffffff"));
        dc.PushVisualSlot(slotId, gen, new Rect(20, 20, 80, 60), canNeedLayer: true);
        dc.FillRoundRect(new RoundRect(new Rect(20, 20, 80, 60), 8f), Color.Parse("#10b981"));
        dc.PopVisualSlot();
        var list = dc.Finish();

        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var incrementalTarget = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(640, 480), 1.0);

        // Frame 1 at offset (0, 0)
        ref var slot = ref table.GetRef(slotId);
        slot.Transform = Matrix3x2.Identity;
        slot.Opacity = 1f;
        slot.Flags = VisualSlotFlags.AffineOnly;
        incrementalTarget.Render(list, new RenderOptions(Color.White, visualSlots: table));

        // Frame 2 mutated to offset (120, 180) with partial damage clip covering union of old and new rect
        slot.Transform = Matrix3x2.CreateTranslation(120, 180);
        slot.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;
        var damage = new PixelRect(18, 18, 206, 246);
        incrementalTarget.Render(list, new RenderOptions(Color.White, damage, visualSlots: table));

        var actualIncremental = incrementalTarget.Bitmap.ToRgbaUnpremultiplied();
        var expectedFull = RenderSoftware(list, 640, 480, table, threads: 1);
        var actualParallel = RenderSoftware(list, 640, 480, table, threads: 4);

        AssertPixelsIdentical(expectedFull, actualIncremental, 640);
        AssertPixelsIdentical(expectedFull, actualParallel, 640);
    }

    sealed class FakeTex(int w, int h, GpuTextureFormat f, GpuTextureUsage u) : GpuTexture(w, h, f, u) { protected override void Release() { } }
    sealed class FakeBuf(int len) : GpuBuffer(len) { protected override void Release() { } }
    sealed class FakeSub : GpuSubmission { public override bool IsCompleted => true; public override void Wait() { } public override TimeSpan? GpuTime => null; }
    sealed class FakePass(GpuTexture target, List<GpuPipelineKind> draws) : GpuRenderPass
    {
        GpuPipelineKind _p;
        public override GpuTexture Target => target;
        public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend) => _p = kind;
        public override void SetScissor(PixelRect rect) { }
        public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest) { }
        public override void SetBuffer(int slot, in GpuBufferRange range) { }
        public override void SetUniforms(int slot, ReadOnlySpan<byte> data) { }
        public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance) => draws.Add(_p);
        public override void End() { }
    }
    sealed class FakeCmd(List<GpuPipelineKind> draws) : GpuCommandList
    {
        public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256) => new(new FakeBuf(data.Length), 0, data.Length);
        public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes) { }
        public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY) { }
        public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc) => new FakePass(desc.Target, draws);
        public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => throw new NotSupportedException();
        public override void Present(GpuSwapchain swapchain) { }
        public override GpuSubmission Submit() => new FakeSub();
        public override void Dispose() { }
    }
    sealed class FakeDevice : GpuDevice
    {
        public List<GpuPipelineKind> Draws { get; } = new();
        public override string Name => "Fake";
        public override string Api => "Fake";
        public override GpuCapabilities Capabilities { get; } = new(4096, false);
        public override GpuTexture CreateTexture(in GpuTextureDesc desc) => new FakeTex(desc.Width, desc.Height, desc.Format, desc.Usage);
        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => throw new NotSupportedException();
        public override GpuCommandList BeginCommands() => new FakeCmd(Draws);
        public override void WaitIdle() { }
        public override void Dispose() { }
    }

    [Fact]
    public void Gpu_FrameRecorder_VisualSlot_uses_zero_offscreen_layers_for_opaque_transform_and_skips_when_invisible()
    {
        using var device = new FakeDevice();
        using var atlas = new MaskAtlas(device, 512, 4);
        using var luts = new GradientLuts(device);
        using var images = new ImageTextures(device);
        using var pool = new TexturePool(device);
        using var encoder = new FrameEncoder(device, pool);
        using var mainTex = device.CreateTexture(new GpuTextureDesc(400, 400, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

        var table = new VisualSlotTable();
        uint slotId = table.Allocate(out uint gen);

        var dc = new DrawingContext();
        dc.PushVisualSlot(slotId, gen, new Rect(10, 10, 80, 40), canNeedLayer: true);
        dc.FillRoundRect(new RoundRect(new Rect(10, 10, 80, 40), 8f), Color.Parse("#3b82f6"));
        dc.PopVisualSlot();
        var list = dc.Finish();

        var pathCache = new PathMaskCache();
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), pathCache, null, device.Capabilities) { Images = images };
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 400, 400);

        // 1. Opaque translate + scale at 2x DPI: 0 offscreen layers, 0 path masks rasterized (analytical SDF fast path!)
        ref var slot = ref table.GetRef(slotId);
        slot.Transform = Matrix3x2.CreateScale(1.25f) * Matrix3x2.CreateTranslation(40, 60);
        slot.Opacity = 1f;
        slot.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;

        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        images.BeginFrame(1);
        recorder.Record(list, graph, full, full, scale: 2.0, frame: 1, clear: null, visualSlots: table);

        Assert.Empty(graph.Layers);
        Assert.Equal(0, pathCache.Count);
        Assert.Equal(1, graph.InstanceCount);

        using (var cmds = device.BeginCommands())
            encoder.Encode(cmds, graph, mainTex, GpuLoadAction.Clear, Color.White, atlas, luts, 1, images);
        Assert.Single(device.Draws);

        // 2. Invisible slot (Opacity = 0): skips all inner commands -> 0 instances, 0 layers!
        device.Draws.Clear();
        slot.Opacity = 0f;
        slot.Flags = VisualSlotFlags.Invisible;
        graph.Reset(full);
        atlas.BeginFrame(2);
        luts.BeginFrame(2);
        images.BeginFrame(2);
        recorder.Record(list, graph, full, full, scale: 2.0, frame: 2, clear: null, visualSlots: table);
        Assert.Equal(0, graph.InstanceCount);
        Assert.Empty(graph.Layers);
    }
}
