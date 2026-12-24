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

    public static TheoryData<string, string> FoldedPrimitives()
    {
        var data = new TheoryData<string, string>();
        foreach (string primitive in new[] { "rect", "roundRect", "ellipse", "strokeRoundRect", "path", "image" })
            foreach (string wrapper in new[] { "none", "save", "clipRect", "clipRoundRect", "translate", "nestedList" })
                data.Add(primitive, wrapper);
        return data;
    }

    /// <summary>单图元槽位把透明度折算进状态而不开离屏图层：Save、裁剪、平移与嵌套列表都不能把它丢掉。</summary>
    [Theory]
    [MemberData(nameof(FoldedPrimitives))]
    public void Software_folded_slot_opacity_matches_an_offscreen_layer(string primitive, string wrapper)
    {
        using var image = new Bitmap(new PixelSize(24, 20));
        for (int y = 0; y < 20; y++)
        {
            var row = image.GetRow(y);
            for (int x = 0; x < 24; x++)
            {
                row[x * 4] = (byte)(x * 10);
                row[x * 4 + 1] = (byte)(y * 12);
                row[x * 4 + 2] = 90;
                row[x * 4 + 3] = 255;
            }
        }
        image.Invalidate();

        var table = new VisualSlotTable();
        uint slotId = table.Allocate(out uint gen);
        var box = new Rect(12, 10, 24, 20);

        var slotted = new DrawingContext();
        slotted.PushVisualSlot(slotId, gen, box, canNeedLayer: true);
        Wrap(slotted);
        slotted.PopVisualSlot();
        var slottedList = slotted.Finish();

        foreach (float opacity in new[] { 0.8f, 0.35f })
        {
            ref var slot = ref table.GetRef(slotId);
            slot.Transform = Matrix3x2.Identity;
            slot.Opacity = opacity;
            slot.Flags = VisualSlotFlags.HasOpacity | VisualSlotFlags.AffineOnly;

            var reference = new DrawingContext();
            reference.PushLayer(new LayerOptions(opacity));
            Wrap(reference);
            reference.PopLayer();

            byte[] expected = RenderSoftware(reference.Finish(), 60, 48);
            byte[] actual = RenderSoftware(slottedList, 60, 48, table);
            Assert.Contains(expected, b => b != 255);
            for (int i = 0; i < expected.Length; i++)
                Assert.True(Math.Abs(expected[i] - actual[i]) <= 1, $"opacity {opacity}, byte {i}: expected {expected[i]}, got {actual[i]}");
            AssertPixelsIdentical(actual, RenderSoftware(slottedList, 60, 48, table, threads: 4), 60);
        }

        void Wrap(DrawingContext dc)
        {
            switch (wrapper)
            {
                case "none":
                    Draw(dc);
                    return;
                case "nestedList":
                    var child = new DrawingContext();
                    child.Save();
                    Draw(child);
                    child.Restore();
                    dc.DrawDisplayList(child.Finish());
                    return;
            }
            dc.Save();
            if (wrapper == "clipRect") dc.ClipRect(new Rect(14, 12, 18, 14));
            else if (wrapper == "clipRoundRect") dc.ClipRoundRect(new RoundRect(new Rect(14, 12, 18, 14), 5f));
            else if (wrapper == "translate") dc.Translate(3, 2);
            Draw(dc);
            dc.Restore();
        }

        void Draw(DrawingContext dc)
        {
            var color = Color.Parse("#2563eb");
            switch (primitive)
            {
                case "rect": dc.FillRect(box, color); break;
                case "roundRect": dc.FillRoundRect(new RoundRect(box, 8f), color); break;
                case "ellipse": dc.FillEllipse(box, color); break;
                case "strokeRoundRect": dc.StrokeRoundRect(new RoundRect(box.Inflate(-2), 6f), color, new Stroke(2f)); break;
                case "path":
                    dc.FillPath(new PathBuilder().MoveTo(new Point(12, 30)).LineTo(new Point(24, 10)).LineTo(new Point(36, 30)).Close().ToPath(), color);
                    break;
                case "image": dc.DrawImage(image, box); break;
            }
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

    /// <summary>局部重绘时，嵌套列表里的槽可能已移到列表录制时的包围盒之外，不能按包围盒跳过整个列表。</summary>
    [Fact]
    public void Nested_list_is_replayed_when_its_slot_moved_out_of_the_recorded_bounds()
    {
        var table = new VisualSlotTable();
        uint slotId = table.Allocate(out uint gen);
        var child = new DrawingContext();
        child.PushVisualSlot(slotId, gen, new Rect(10, 10, 20, 20));
        child.FillRect(new Rect(10, 10, 20, 20), Color.Parse("#2563eb"));
        child.PopVisualSlot();
        var middle = new DrawingContext();
        middle.DrawDisplayList(child.Finish());
        var dc = new DrawingContext();
        dc.DrawDisplayList(middle.Finish());
        var list = dc.Finish();
        Assert.True(list.HasVisualSlot);

        ref var slot = ref table.GetRef(slotId);
        slot.Transform = Matrix3x2.CreateTranslation(60, 50);
        slot.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;
        var damage = new PixelRect(65, 55, 30, 30);
        byte[] pixels = RenderSoftware(list, 100, 100, table, damage);
        int center = (70 * 100 + 80) * 4;
        Assert.Equal((0x25, 0x63, 0xeb), (pixels[center], pixels[center + 1], pixels[center + 2]));

        using var device = new FakeDevice();
        using var atlas = new MaskAtlas(device, 512, 4);
        using var luts = new GradientLuts(device);
        using var images = new ImageTextures(device);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities) { Images = images };
        var graph = new FrameGraph();
        graph.Reset(damage);
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        images.BeginFrame(1);
        recorder.Record(list, graph, damage, damage, scale: 1.0, frame: 1, clear: null, visualSlots: table);
        Assert.Equal(1, graph.InstanceCount);
    }

    [Fact]
    public void Gpu_translucent_slot_layer_covers_the_bounds_in_the_slot()
    {
        using var device = new FakeDevice();
        using var atlas = new MaskAtlas(device, 512, 4);
        using var luts = new GradientLuts(device);
        using var images = new ImageTextures(device);
        var table = new VisualSlotTable();
        uint slotId = table.Allocate(out uint gen);

        // 录制时的边框盒只有 (60,60)-(100,100)，第二个图元画在盒外
        var dc = new DrawingContext();
        dc.PushVisualSlot(slotId, gen, new Rect(60, 60, 40, 40), canNeedLayer: true);
        dc.FillRect(new Rect(60, 60, 40, 40), Color.Parse("#2563eb"));
        dc.FillRect(new Rect(20, 30, 30, 20), Color.Parse("#f59e0b"));
        dc.PopVisualSlot();
        var list = dc.Finish();

        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, device.Capabilities) { Images = images };
        var graph = new FrameGraph();
        var full = new PixelRect(0, 0, 400, 400);

        ref var slot = ref table.GetRef(slotId);
        slot.Opacity = 0.5f;
        slot.Flags = VisualSlotFlags.HasOpacity | VisualSlotFlags.AffineOnly;
        var border = LayerRect(1);
        Assert.True(border.X > 50 && border.Y > 50, $"without bounds in the slot the recorded ones apply, got {border}");

        slot.LayerBounds = new Rect(20, 30, 80, 70);
        var ink = LayerRect(2);
        Assert.True(ink.X <= 20 && ink.Y <= 30 && ink.Right >= 100 && ink.Bottom >= 100, $"got {ink}");
        Assert.True(ink.Width < 120 && ink.Height < 120, $"the layer stays bounded, got {ink}");

        PixelRect LayerRect(int frame)
        {
            graph.Reset(full);
            atlas.BeginFrame(frame);
            luts.BeginFrame(frame);
            images.BeginFrame(frame);
            recorder.Record(list, graph, full, full, scale: 1.0, frame: frame, clear: null, visualSlots: table);
            return Assert.Single(graph.Layers).Rect;
        }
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
