using System;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using Xunit;

namespace AwAUI.RenderTests;

/// <summary>
/// 回归 #348：帧在录制完成之后、<see cref="GpuDevice.BeginCommands"/>（或 <see cref="GpuSwapchain.AcquireNextTexture"/>）
/// 期间同步触发 <see cref="GpuDevice.DeviceLost"/> 时，必须中止本帧编码，不能把已被 <c>InvalidateDeviceResources</c>
/// 释放的常驻副本纹理或渲染图纹理传入命令列表。
/// </summary>
public sealed class GpuDeviceLossDuringBeginCommandsTests
{
    [Fact]
    public void TryRenderSurfaceFrame_aborts_before_encoding_when_BeginCommands_triggers_DeviceLost()
    {
        using var device = new LossOnBeginCommandsDevice();
        using var backend = new GpuRenderBackend(device);
        using var swapchain = new FakeSwapchain(new PixelSize(200, 120));
        using var target = backend.CreateRenderTarget(swapchain, 1.0);

        var list = MakeDisplayList();
        var smallDamage = new PixelRect(0, 0, 32, 32);

        // 前 5 帧正常运行，使 GpuSurfaceRenderTarget 建立并开始复用窗口常驻副本（SteadyFrames = 3）
        for (int i = 0; i < 5; i++)
            target.Render(list, new RenderOptions(Color.White, damage: smallDamage));

        Assert.True(device.CreatedRenderTargets > 0);
        int renderPassesBefore = device.RenderPassCount;
        int submitsBefore = device.SubmitCount;

        // 下一帧在 Record 后的 BeginCommands() 内同步触发 DeviceLost：
        // SurfaceCopiesReleased 会立刻 Dispose 常驻副本纹理，TryRenderSurfaceFrame 必须抛出 GpuException 且不进入编码。
        device.LoseDeviceOnNextBeginCommands = true;
        Assert.Throws<GpuException>(() => target.Render(list, new RenderOptions(Color.White, damage: smallDamage)));

        Assert.Equal(renderPassesBefore, device.RenderPassCount);
        Assert.Equal(submitsBefore, device.SubmitCount);
        Assert.False(device.SawDisposedTexture);
        Assert.True(device.LastCommandListDisposed);

        // 若设备随后仍可恢复工作，下一帧会按需重建资源并成功提交
        target.Render(list, new RenderOptions(Color.White));
        Assert.True(device.SubmitCount > submitsBefore);
        Assert.False(device.SawDisposedTexture);
    }

    static DisplayList MakeDisplayList()
    {
        using var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 200, 120), Color.White);
        dc.FillRect(new Rect(10, 10, 80, 40), Color.FromRgb(40, 120, 220));
        return dc.Finish();
    }

    sealed class LossOnBeginCommandsDevice : GpuDevice
    {
        public bool LoseDeviceOnNextBeginCommands { get; set; }
        public int CreatedRenderTargets { get; private set; }
        public int RenderPassCount { get; private set; }
        public int SubmitCount { get; private set; }
        public bool SawDisposedTexture { get; private set; }
        public bool LastCommandListDisposed { get; private set; }

        public override string Name => "FakeMetal";
        // 使用 "Metal" 启用 SurfaceDamage 能力，使 GpuSurfaceRenderTarget 走常驻副本路径
        public override string Api => "Metal";
        public override GpuCapabilities Capabilities { get; } = new(4096, false);

        public override GpuTexture CreateTexture(in GpuTextureDesc desc)
        {
            if ((desc.Usage & GpuTextureUsage.RenderTarget) != 0) CreatedRenderTargets++;
            return new FakeTexture(desc.Width, desc.Height, desc.Format, desc.Usage);
        }

        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => throw new NotSupportedException();

        public override GpuCommandList BeginCommands()
        {
            if (LoseDeviceOnNextBeginCommands)
            {
                LoseDeviceOnNextBeginCommands = false;
                OnDeviceLost();
            }
            LastCommandListDisposed = false;
            return new FakeCommandList(this);
        }

        public override void WaitIdle() { }
        public override void Dispose() { }

        internal void CheckTexture(GpuTexture texture)
        {
            if (texture.IsDisposed) SawDisposedTexture = true;
        }

        internal void OnRenderPass() => RenderPassCount++;
        internal void OnSubmit() => SubmitCount++;
        internal void OnCommandListDisposed() => LastCommandListDisposed = true;
    }

    sealed class FakeTexture(int w, int h, GpuTextureFormat f, GpuTextureUsage u) : GpuTexture(w, h, f, u)
    {
        protected override void Release() { }
    }

    sealed class FakeBuffer(int length) : GpuBuffer(length)
    {
        protected override void Release() { }
    }

    sealed class FakeSubmission : GpuSubmission
    {
        public override bool IsCompleted => true;
        public override TimeSpan? GpuTime => null;
        public override void Wait() { }
    }

    sealed class FakeSwapchain(PixelSize size) : GpuSwapchain
    {
        FakeTexture _texture = new(size.Width, size.Height, GpuTextureFormat.Bgra8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
        public override PixelSize Size => _texture.Size;
        public override GpuTextureFormat Format => _texture.Format;
        public override void Resize(PixelSize newSize)
        {
            _texture.Dispose();
            _texture = new FakeTexture(newSize.Width, newSize.Height, GpuTextureFormat.Bgra8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
        }
        public override GpuTexture? AcquireNextTexture() => _texture;
        protected override void Release() => _texture.Dispose();
    }

    sealed class FakeCommandList(LossOnBeginCommandsDevice device) : GpuCommandList
    {
        public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256) =>
            new(new FakeBuffer(Math.Max(1, data.Length)), 0, data.Length);

        public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes) =>
            device.CheckTexture(texture);

        public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY)
        {
            device.CheckTexture(source);
            device.CheckTexture(destination);
        }

        public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => throw new NotSupportedException();

        public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc)
        {
            device.CheckTexture(desc.Target);
            device.OnRenderPass();
            return new FakeRenderPass(device, desc.Target);
        }

        public override void Present(GpuSwapchain swapchain) { }

        public override GpuSubmission Submit()
        {
            device.OnSubmit();
            return new FakeSubmission();
        }

        public override void Dispose() => device.OnCommandListDisposed();
    }

    sealed class FakeRenderPass(LossOnBeginCommandsDevice device, GpuTexture target) : GpuRenderPass
    {
        public override GpuTexture Target => target;
        public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend) { }
        public override void SetScissor(PixelRect rect) { }
        public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest) =>
            device.CheckTexture(texture);
        public override void SetBuffer(int slot, in GpuBufferRange range) { }
        public override void SetUniforms(int slot, ReadOnlySpan<byte> data) { }
        public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance) { }
        public override void End() { }
    }
}
