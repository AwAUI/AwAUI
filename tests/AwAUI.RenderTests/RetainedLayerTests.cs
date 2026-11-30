using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.Scene;

namespace AwAUI.RenderTests;

public class RetainedLayerTests
{
    static DisplayList Fill(Rect rect, Color color)
    {
        using var dc = new DrawingContext();
        dc.FillRect(rect, new Paint(color));
        return dc.Finish();
    }

    [Fact]
    public void SoftwareRenderBackend_reports_RetainedLayers_and_renders_scene_frames_identically()
    {
        using var backend = new SoftwareRenderBackend();
        Assert.True(backend.Capabilities.HasFlag(BackendCapabilities.RetainedLayers));

        using var sceneOffscreen = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(80, 80), 1.0);
        using var flatOffscreen = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(80, 80), 1.0);
        var sceneTarget = sceneOffscreen.GetFeature<SceneRenderTarget>();
        Assert.NotNull(sceneTarget);

        var bg = Fill(new Rect(0, 0, 80, 80), Color.White);
        var card = Fill(new Rect(0, 0, 30, 30), Color.FromRgb(220, 40, 40));

        for (int i = 0; i < 3; i++)
        {
            var root = new ContentLayer(
                new LayerId(1),
                new Rect(0, 0, 80, 80),
                bg,
                children: new[]
                {
                    new ContentLayer(
                        new LayerId(2),
                        new Rect(0, 0, 30, 30),
                        card,
                        CompositorProps.Identity
                            .WithTransform(Matrix3x2.CreateTranslation(10 + i * 4, 10))
                            .WithScrollOffset(new Point(0, i * 2))),
                });
            var frame = new SceneFrame(i + 1, new PixelSize(80, 80), 1.0, root);
            sceneTarget!.RenderScene(frame, new RenderOptions(Color.White));
            flatOffscreen.Render(frame.Flatten(), new RenderOptions(Color.White));

            Assert.True(
                sceneOffscreen.Bitmap.ToRgbaUnpremultiplied().AsSpan()
                    .SequenceEqual(flatOffscreen.Bitmap.ToRgbaUnpremultiplied()));
        }
    }

    [Fact]
    public void GpuRenderBackend_reports_RetainedLayers_and_caches_layers_across_frames()
    {
        using var device = new StubGpuDevice();
        using var backend = new GpuRenderBackend(device);
        Assert.True(backend.Capabilities.HasFlag(BackendCapabilities.RetainedLayers));

        using var target = backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        var sceneTarget = target.GetFeature<SceneRenderTarget>();
        Assert.NotNull(sceneTarget);

        var bg = Fill(new Rect(0, 0, 64, 64), Color.White);
        var box = Fill(new Rect(0, 0, 20, 20), Color.FromRgb(20, 120, 220));

        var frame1 = new SceneFrame(1, new PixelSize(64, 64), 1.0,
            new ContentLayer(new LayerId(1), new Rect(0, 0, 64, 64), bg,
                children: new[] { new ContentLayer(new LayerId(2), new Rect(0, 0, 20, 20), box) }));

        sceneTarget!.RenderScene(frame1, new RenderOptions(Color.White));
        Assert.Equal(2, backend.Statistics.RetainedLayers);
        Assert.Equal(2, backend.Statistics.RetainedLayerMisses);
        Assert.Equal(0, backend.Statistics.RetainedLayerHits);

        // 第二帧只改位置（CompositorProps.Transform），DisplayList 引用不变：全部命中保留层缓存
        var frame2 = new SceneFrame(2, new PixelSize(64, 64), 1.0,
            new ContentLayer(new LayerId(1), new Rect(0, 0, 64, 64), bg,
                children: new[]
                {
                    new ContentLayer(new LayerId(2), new Rect(0, 0, 20, 20), box,
                        CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(8, 8))),
                }));
        sceneTarget.RenderScene(frame2, new RenderOptions(Color.White));
        Assert.Equal(2, backend.Statistics.RetainedLayers);
        Assert.Equal(2, backend.Statistics.RetainedLayerMisses);
        Assert.Equal(2, backend.Statistics.RetainedLayerHits);

        backend.InvalidateDeviceResources();
        Assert.Equal(0, backend.Statistics.RetainedLayers);
        Assert.Equal(0, backend.Statistics.RetainedLayerBytes);
    }

    sealed class StubGpuDevice : GpuDevice
    {
        public override string Name => "Stub";
        public override string Api => "Stub";
        public override GpuCapabilities Capabilities { get; } = new(4096, false);
        public override GpuTexture CreateTexture(in GpuTextureDesc desc) => new StubTexture(desc);
        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => throw new NotSupportedException();
        public override GpuCommandList BeginCommands() => new StubCommandList();
        public override void WaitIdle() { }
        public override void Dispose() { }
    }

    sealed class StubTexture : GpuTexture
    {
        public StubTexture(in GpuTextureDesc desc)
            : base(desc.Width, desc.Height, desc.Format, desc.Usage) { }
        protected override void Release() { }
    }

    sealed class StubCommandList : GpuCommandList
    {
        public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256) => default;
        public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes) { }
        public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY) { }
        public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc) => new StubRenderPass(desc.Target);
        public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => throw new NotSupportedException();
        public override void Present(GpuSwapchain swapchain) { }
        public override GpuSubmission Submit() => new StubSubmission();
        public override void Dispose() { }
    }

    sealed class StubRenderPass : GpuRenderPass
    {
        public StubRenderPass(GpuTexture target) => Target = target;
        public override GpuTexture Target { get; }
        public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend) { }
        public override void SetScissor(PixelRect rect) { }
        public override void SetBuffer(int slot, in GpuBufferRange range) { }
        public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest) { }
        public override void SetUniforms(int slot, ReadOnlySpan<byte> data) { }
        public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance) { }
        public override void End() { }
    }

    sealed class StubSubmission : GpuSubmission
    {
        public override bool IsCompleted => true;
        public override TimeSpan? GpuTime => null;
        public override void Wait() { }
    }
}
