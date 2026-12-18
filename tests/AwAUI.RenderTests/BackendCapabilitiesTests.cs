using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.RenderTests;

/// <summary>后端能力位必须与两个后端已经实现的 DisplayList 功能一致（上层按它决定是否自行回退）。</summary>
public class BackendCapabilitiesTests
{
    const BackendCapabilities Implemented =
        BackendCapabilities.RetainedLayers |
        BackendCapabilities.BlurFilter |
        BackendCapabilities.BackdropFilter |
        BackendCapabilities.ColorGlyphs |
        BackendCapabilities.AdvancedBlendModes;

    [Fact]
    public void Software_backend_declares_the_features_it_implements()
    {
        using var backend = new SoftwareRenderBackend();
        Assert.Equal(Implemented | BackendCapabilities.SubpixelText, backend.Capabilities);
    }

    [Fact]
    public void Gpu_backend_declares_the_same_rendering_features_plus_gpu()
    {
        using var device = new StubGpuDevice();
        using var backend = new GpuRenderBackend(device);
        Assert.Equal(Implemented | BackendCapabilities.Gpu, backend.Capabilities);
    }

    [Fact]
    public void Gpu_backend_declares_subpixel_text_when_device_supports_dual_source_blend()
    {
        using var device = new StubGpuDevice(dualSourceBlend: true);
        using var backend = new GpuRenderBackend(device);
        Assert.Equal(Implemented | BackendCapabilities.Gpu | BackendCapabilities.SubpixelText, backend.Capabilities);
    }

    [Fact]
    public void Every_defined_blend_mode_is_supported_by_the_shared_contract()
    {
        foreach (var mode in Enum.GetValues<BlendMode>())
            Assert.True(Blender.IsSupported(mode), $"{mode} must not silently fall back to SrcOver");
    }

    sealed class StubGpuDevice(bool dualSourceBlend = false) : GpuDevice
    {
        public override string Name => "Stub";
        public override string Api => "Stub";
        public override GpuCapabilities Capabilities { get; } = new(4096, false) { SupportsDualSourceBlend = dualSourceBlend };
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
