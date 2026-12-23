using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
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

    [Fact]
    public void GpuRenderBackend_TrimMemory_aggressive_reclaims_retained_layers_pool_images_and_paths()
    {
        using var device = new StubGpuDevice();
        using var backend = new GpuRenderBackend(device);
        using var target = backend.CreateOffscreenTarget(new PixelSize(128, 128), 1.0);
        var sceneTarget = target.GetFeature<SceneRenderTarget>();
        Assert.NotNull(sceneTarget);

        var bg = Fill(new Rect(0, 0, 128, 128), Color.White);
        var box = Fill(new Rect(0, 0, 40, 40), Color.FromRgb(20, 120, 220));
        var sceneFrame = new SceneFrame(1, new PixelSize(128, 128), 1.0,
            new ContentLayer(new LayerId(1), new Rect(0, 0, 128, 128), bg,
                children: new[] { new ContentLayer(new LayerId(2), new Rect(0, 0, 40, 40), box) }));

        sceneTarget!.RenderScene(sceneFrame, new RenderOptions(Color.White));
        Assert.Equal(2, backend.Statistics.RetainedLayers);
        Assert.True(backend.Statistics.RetainedLayerBytes > 0);

        using var bitmap = new Bitmap(new PixelSize(32, 32));
        bitmap.Clear(Color.FromRgb(200, 50, 50));
        var path = new PathBuilder().MoveTo(4, 4).LineTo(44, 10).LineTo(24, 44).Close().ToPath();
        using var dc = new DrawingContext();
        dc.PushLayer(new LayerOptions(0.5f, bounds: new Rect(0, 0, 96, 96)));
        dc.FillRect(new Rect(0, 0, 72, 72), Color.FromRgb(40, 80, 160));
        dc.FillRect(new Rect(24, 24, 72, 72), Color.FromRgb(180, 60, 120));
        dc.PopLayer();
        dc.DrawImage(bitmap, new Rect(10, 10, 32, 32));
        dc.FillPath(path, Color.FromRgb(30, 180, 90));
        var list = dc.Finish();

        target.Render(list, new RenderOptions(Color.White));
        Assert.True(backend.Statistics.PooledTextures > 0);
        Assert.True(backend.Statistics.ImageTextures > 0);
        Assert.True(backend.Statistics.ImageTextureBytes > 0);
        Assert.True(backend.Statistics.CachedPathMasks > 0);

        backend.TrimMemory(aggressive: true);

        Assert.True(device.WaitIdleCalls > 0);
        Assert.Equal(1, device.TrimMemoryCalls);
        Assert.True(device.LastTrimAggressive);
        Assert.Equal(0, backend.Statistics.RetainedLayers);
        Assert.Equal(0, backend.Statistics.RetainedLayerBytes);
        Assert.Equal(0, backend.Statistics.PooledTextures);
        Assert.Equal(0, backend.Statistics.ImageTextures);
        Assert.Equal(0, backend.Statistics.ImageTextureBytes);
        Assert.Equal(0, backend.Statistics.CachedPathMasks);

        // 激进回收后后续帧按需重建，正常渲染
        sceneTarget.RenderScene(sceneFrame, new RenderOptions(Color.White));
        target.Render(list, new RenderOptions(Color.White));
        Assert.Equal(2, backend.Statistics.RetainedLayers);
        Assert.True(backend.Statistics.RetainedLayerBytes > 0);
        Assert.True(backend.Statistics.PooledTextures > 0);
        Assert.True(backend.Statistics.ImageTextures > 0);
    }

    [Fact]
    public void ConfigureCacheOptions_updates_gpu_budgets_and_exposes_metrics()
    {
        using var device = new StubGpuDevice();
        using var backend = new GpuRenderBackend(device, ownsDevice: false);

        backend.ConfigureCacheOptions(new RenderCacheOptions
        {
            MaxGpuResourceBytes = 20L << 20,
            MaxGlyphCacheBytes = 4L << 20,
        });

        var metrics = backend.GetCacheMetrics();
        Assert.True(metrics.HasValue);
        Assert.Equal(12L << 20, metrics.Value.ImageCacheBudgetBytes);
        Assert.Equal(8L << 20, metrics.Value.RetainedLayerBudgetBytes);
        Assert.Equal(4L << 20, metrics.Value.GlyphCacheBudgetBytes);
        Assert.Equal(0L, metrics.Value.TotalTextureBytes);

        backend.ConfigureCacheOptions(new RenderCacheOptions
        {
            MaxGpuImageCacheBytes = 10L << 20,
            MaxGpuLayerCacheBytes = 6L << 20,
        });
        metrics = backend.GetCacheMetrics();
        Assert.True(metrics.HasValue);
        Assert.Equal(10L << 20, metrics.Value.ImageCacheBudgetBytes);
        Assert.Equal(6L << 20, metrics.Value.RetainedLayerBudgetBytes);
    }

    [Fact]
    public void Gpu_cache_budgets_and_trim_semantics_are_enforced()
    {
        Assert.Equal(32L << 20, GpuLayerCache.DefaultBudgetBytes);
        Assert.Equal(30, GpuLayerCache.MaxAgeFrames);
        Assert.Equal(6L << 20, TexturePool.MaxIdleBytes);
        Assert.Equal(48L << 20, ImageTextures.BudgetBytes);

        using var device = new StubGpuDevice();
        using var layers = new GpuLayerCache(budgetBytes: 1024 * 1024);
        var dl1 = Fill(new Rect(0, 0, 16, 16), Color.White);
        var dl2 = Fill(new Rect(0, 0, 16, 16), Color.Black);
        var tex1 = device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        var tex2 = device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        layers.Store(new LayerId(1), tex1, dl1, new Rect(0, 0, 16, 16), 1.0, frame: 1);
        layers.Store(new LayerId(2), tex2, dl2, new Rect(0, 0, 16, 16), 1.0, frame: 5);
        Assert.Equal(2, layers.Count);

        // 非激进 Trim(frame: 5)：仅驱逐未在 frame 5 使用的 LayerId(1)（已满 4 帧延迟直接释放）
        layers.Trim(currentFrame: 5, aggressive: false);
        Assert.Equal(1, layers.Count);
        Assert.Equal(0, layers.RetiredCount);

        // 替换 LayerId(2) 产生待回收纹理，再执行激进 Trim 应全部清零
        var tex3 = device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        layers.Store(new LayerId(2), tex3, dl1, new Rect(0, 0, 16, 16), 1.0, frame: 6);
        Assert.Equal(1, layers.RetiredCount);
        layers.Trim(currentFrame: 6, aggressive: true);
        Assert.Equal(0, layers.Count);
        Assert.Equal(0, layers.Bytes);
        Assert.Equal(0, layers.RetiredCount);

        using var pool = new TexturePool(device);
        var oldTex = pool.Rent(1024, 1024, GpuTextureFormat.Rgba8Unorm, frame: 1);
        pool.Return(oldTex);
        var recentTex = pool.Rent(64, 64, GpuTextureFormat.Rgba8Unorm, frame: 10);
        var inUseTex = pool.Rent(64, 64, GpuTextureFormat.Rgba8Unorm, frame: 10);
        pool.Return(recentTex);
        Assert.Equal(3, pool.Count);

        // includeRecent = false：仅释放 4 帧之前的空闲纹理，保留最近空闲与在用纹理
        pool.TrimAllIdle(includeRecent: false);
        Assert.Equal(2, pool.Count);

        // includeRecent = true：释放全部空闲纹理，仍保留在用纹理
        pool.TrimAllIdle(includeRecent: true);
        Assert.Equal(1, pool.Count);
        pool.Return(inUseTex);
        pool.TrimAllIdle(includeRecent: true);
        Assert.Equal(0, pool.Count);
    }

    internal sealed class StubGpuDevice : GpuDevice
    {
        public int WaitIdleCalls { get; private set; }
        public int TrimMemoryCalls { get; private set; }
        public bool LastTrimAggressive { get; private set; }
        public override string Name => "Stub";
        public override string Api => "Stub";
        public override GpuCapabilities Capabilities { get; } = new(4096, false);
        public override GpuTexture CreateTexture(in GpuTextureDesc desc) => new StubTexture(desc);
        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => throw new NotSupportedException();
        public override GpuCommandList BeginCommands() => new StubCommandList();
        public override void WaitIdle() => WaitIdleCalls++;
        public override void TrimMemory(bool aggressive = false)
        {
            TrimMemoryCalls++;
            LastTrimAggressive = aggressive;
        }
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
