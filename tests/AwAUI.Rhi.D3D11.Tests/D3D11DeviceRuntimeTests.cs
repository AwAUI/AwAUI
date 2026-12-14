using System;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>
/// Direct3D 11 的运行时冒烟测试：设备创建（硬件 / 强制 WARP）、每个 HLSL 固定管线编译、清屏、上传、
/// 拷贝、回读（含 R8 掩码路径）、固定管线绘制与裁剪。
/// </summary>
public class D3D11DeviceRuntimeTests
{
    static void Near(int expected, int actual) => Assert.InRange(actual, expected - 1, expected + 1);

    static GpuDevice Device => D3D11TestSupport.Backend.Device;

    static byte[] Read(GpuTexture texture, PixelRect rect)
    {
        GpuReadback rb;
        using (var cl = Device.BeginCommands())
        {
            rb = cl.ReadTexture(texture, rect);
            cl.Submit().Wait();
        }
        using (rb)
        {
            var data = new byte[rb.RowBytes * rb.Size.Height];
            rb.CopyTo(data, rb.RowBytes);
            return data;
        }
    }

    [D3D11Fact]
    public void Device_creates_and_reports_adapter()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var device = D3D11Device.Create();
            // 硬件路径优先；适配器描述作为设备名（WARP 时通常是 "Microsoft Basic Render Driver"）
            Assert.False(string.IsNullOrEmpty(device.Name));
            Assert.Equal("Direct3D 11", device.Api);
            Assert.True(device.Capabilities.MaxTextureSize >= 8192);
            Assert.NotEqual(IntPtr.Zero, device.Handle);
            System.Console.WriteLine($"D3D11 adapter: {device.Name}");
        }
    }

    [D3D11Fact]
    public void Forced_warp_device_creates_and_compiles_every_pipeline()
    {
        // 强制 WARP（软件光栅器）：验证 D3D11CreateDevice 的 DRIVER_TYPE 路径与 HLSL 编译/着色器创建。
        // 着色器编译失败时 D3D11Device 构造函数抛出 GpuException，消息里带编译器的原始错误文本。
        lock (D3D11TestSupport.Lock)
        {
            D3D11Device device;
            try
            {
                device = D3D11Device.CreateWithDriver(D3D11Constants.DriverTypeWarp);
            }
            catch (GpuException e)
            {
                Assert.Fail("WARP device creation or HLSL compilation failed: " + e.Message);
                return;
            }
            using (device)
            {
                Assert.Equal("Direct3D 11", device.Api);
                Assert.False(string.IsNullOrEmpty(device.Name));
                System.Console.WriteLine($"D3D11 WARP adapter: {device.Name}");
                // 每个固定管线（Replace / PremultipliedOver）的混合状态与采样器都已经在构造时创建。
                Assert.NotEqual(IntPtr.Zero, device.VertexShader);
                Assert.NotEqual(IntPtr.Zero, device.PixelShader);
                Assert.NotEqual(IntPtr.Zero, device.BlendState(GpuBlendState.Replace));
                Assert.NotEqual(IntPtr.Zero, device.BlendState(GpuBlendState.PremultipliedOver));
                Assert.NotEqual(IntPtr.Zero, device.Sampler(GpuSamplerFilter.Nearest));
                Assert.NotEqual(IntPtr.Zero, device.Sampler(GpuSamplerFilter.Linear));
            }
        }
    }

    [D3D11Fact]
    public void Clear_pass_writes_premultiplied_color()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var t = Device.CreateTexture(new GpuTextureDesc(8, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using (var cl = Device.BeginCommands())
            {
                cl.BeginRenderPass(new GpuRenderPassDesc(t, GpuLoadAction.Clear, new Color(1, 0.5f, 0, 0.5f))).End();
                cl.Submit().Wait();
            }
            var px = Read(t, new PixelRect(0, 0, 8, 4));
            Near(128, px[0]);
            Near(64, px[1]);
            Assert.Equal(0, px[2]);
            Near(128, px[3]);
        }
    }

    [D3D11Fact]
    public void Upload_and_copy_round_trip()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var a = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var b = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var data = new byte[5 * 3];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 10 + 1);
            using (var cl = Device.BeginCommands())
            {
                cl.UploadTexture(a, new PixelRect(2, 3, 4, 3), data, 5);   // 行距 5，宽 4
                cl.CopyTexture(a, new PixelRect(2, 3, 4, 3), b, 10, 11);
                cl.Submit().Wait();
            }
            var px = Read(b, new PixelRect(10, 11, 4, 3));
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Assert.Equal(data[y * 5 + x], px[y * 4 + x]);
        }
    }

    [D3D11Fact]
    public void R8_mask_upload_copy_readback_round_trip()
    {
        // 逻辑 R8 在 D3D11 上存为 RGBA8（HLSL 的 Texture2D<float4> 要求组件数一致）：
        // 上传按行展开、拷贝保持 RGBA8、回读再取 R 通道。
        lock (D3D11TestSupport.Lock)
        {
            const int W = 9, H = 7;
            using var a = Device.CreateTexture(new GpuTextureDesc(W, H, GpuTextureFormat.R8Unorm, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var b = Device.CreateTexture(new GpuTextureDesc(W, H, GpuTextureFormat.R8Unorm, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            Assert.Equal(1, GpuTexture.BytesPerPixel(a.Format));
            var data = new byte[W * H];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7 + 3);
            using (var cl = Device.BeginCommands())
            {
                cl.UploadTexture(a, new PixelRect(0, 0, W, H), data, W);
                cl.CopyTexture(a, new PixelRect(0, 0, W, H), b, 0, 0);
                cl.Submit().Wait();
            }
            Assert.Equal(data, Read(b, new PixelRect(0, 0, W, H)));
        }
    }

    [D3D11Fact]
    public void Quad_pipeline_draws_rect_coverage()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var t = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            var inst = new GpuQuadInstance
            {
                Bounds = new(1, 1, 7, 7),
                Shape = new(1.5f, 1, 6, 6.25f),
                Color = new(0, 0, 1, 1),
            };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };
            using (var cl = Device.BeginCommands())
            {
                var range = cl.Upload(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { inst }.AsSpan()));
                var pass = cl.BeginRenderPass(new GpuRenderPassDesc(t, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.PremultipliedOver);
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                for (int s = 0; s < 4; s++) pass.SetTexture(s, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                cl.Submit().Wait();
            }
            var px = Read(t, new PixelRect(0, 0, 8, 8));
            int A(int x, int y) => px[(y * 8 + x) * 4 + 3];
            Assert.Equal(0, A(0, 0));
            Near(128, A(1, 2));   // 左边缘半像素
            Assert.Equal(255, A(3, 3));
            Near(64, A(3, 6));    // 下边缘 1/4 像素
            Near(32, A(1, 6));    // 角：1/2 × 1/4
            Assert.Equal(0, A(6, 3));
        }
    }

    [D3D11Fact]
    public void Scissor_clips_draws_to_the_rect()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var t = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            var inst = new GpuQuadInstance { Bounds = new(0, 0, 8, 8), Shape = new(0, 0, 8, 8), Color = new(1, 0, 0, 1) };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };
            using (var cl = Device.BeginCommands())
            {
                var range = cl.Upload(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { inst }.AsSpan()));
                var pass = cl.BeginRenderPass(new GpuRenderPassDesc(t, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.Replace);
                pass.SetScissor(new PixelRect(2, 2, 4, 4));
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                for (int s = 0; s < 4; s++) pass.SetTexture(s, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                cl.Submit().Wait();
            }
            var px = Read(t, new PixelRect(0, 0, 8, 8));
            int A(int x, int y) => px[(y * 8 + x) * 4 + 3];
            Assert.Equal(0, A(1, 1));
            Assert.Equal(255, A(2, 2));
            Assert.Equal(255, A(5, 5));
            Assert.Equal(0, A(6, 6));
        }
    }

    [D3D11Fact]
    public void Simulated_device_loss_raises_the_event_once()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var device = D3D11Device.Create();
            int raised = 0;
            device.DeviceLost += () => raised++;
            device.SimulateDeviceLoss();
            device.SimulateDeviceLoss();
            Assert.Equal(1, raised);
            Assert.NotEqual(0, device.GetDeviceRemovedReason());
        }
    }

    /// <summary>
    /// 回归（与 Metal 相同）：超过 4 MB 的上传每次都新建上传块，而复用池只在小请求时取块，
    /// 每帧有一次大上传时池子每帧多一块、永不释放。
    /// </summary>
    [D3D11Fact]
    public void Large_uploads_do_not_grow_the_upload_pool_without_bound()
    {
        using var device = D3D11Device.Create();
        var big = new byte[6 << 20];
        var small = new byte[1024];
        for (int frame = 0; frame < 30; frame++)
        {
            using var cl = device.BeginCommands();
            cl.Upload(small);
            cl.Upload(big);
            cl.Submit();
        }
        device.WaitIdle();
        long bound = D3D11Device.MaxFramesInFlight * (10L << 20) + D3D11Device.MaxFreeUploadBytes + (8L << 20);
        Assert.True(device.UploadChunkBytes <= bound, $"{device.UploadChunkBytes >> 20} MB of upload chunks alive ({device.UploadChunkCount} chunks)");
        Assert.True(device.UploadChunkBytes <= D3D11Device.MaxFreeUploadBytes + (10L << 20));
    }

    /// <summary>
    /// 回归：D3D11 的 SV_InstanceID 从 0 开始、不含 StartInstanceLocation（与 Metal 的 baseInstance 不同）。
    /// 着色器按绝对实例下标索引实例数组，因此 <c>DrawInstanced(..., firstInstance: 1)</c> 必须画第二个实例（绿色），
    /// 而不是第一个（红色）。修复前这里会画红色，导致图层 / 混合 / 图像场景整页为空。
    /// </summary>
    [D3D11Fact]
    public void First_instance_draws_the_absolute_instance_range()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var t = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            var red = new GpuQuadInstance { Bounds = new(0, 0, 8, 8), Shape = new(0, 0, 8, 8), Color = new(1, 0, 0, 1) };
            var green = new GpuQuadInstance { Bounds = new(0, 0, 8, 8), Shape = new(0, 0, 8, 8), Color = new(0, 1, 0, 1) };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };
            using (var cl = Device.BeginCommands())
            {
                var range = cl.Upload(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { red, green }.AsSpan()));
                var pass = cl.BeginRenderPass(new GpuRenderPassDesc(t, GpuLoadAction.Clear, new Color(0, 0, 0, 1)));
                pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.Replace);
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                for (int s = 0; s < 4; s++) pass.SetTexture(s, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 1);
                pass.End();
                cl.Submit().Wait();
            }
            var px = Read(t, new PixelRect(0, 0, 8, 8));
            Assert.Equal(0, px[0]);       // R
            Assert.Equal(255, px[1]);     // G
            Assert.Equal(0, px[2]);       // B
            Assert.Equal(255, px[3]);     // A
        }
    }

    /// <summary>
    /// 引用计数泄漏检查。这台机器没有安装 Direct3D 11 调试层（<c>d3d11_1sdklayers.dll</c>），
    /// 因此用等价的最终 Release 计数代替 ID3D11Debug / ReportLiveDeviceObjects：
    /// 先额外 AddRef 让设备在 Dispose 后仍存活，再断言最后一次 Release 返回 0 —— 设备、立即上下文、
    /// 所有固定状态对象与缓冲视图的引用都已释放（任何泄漏都会留下 &gt; 0）。
    /// </summary>
    [D3D11Fact]
    public void Disposing_the_device_releases_every_com_reference()
    {
        lock (D3D11TestSupport.Lock)
        {
            AssertReleasesEverything(D3D11Device.Create());
            AssertReleasesEverything(D3D11Device.CreateWithDriver(D3D11Constants.DriverTypeWarp));
        }

        static void AssertReleasesEverything(D3D11Device device)
        {
            try
            {
                // 真正用一遍上传、绘制、回读与克隆资源，确保各条路径创建的子对象都在 Dispose 时释放。
                using (var texture = device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled)))
                using (var clone = device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget)))
                using (var commands = device.BeginCommands())
                {
                    commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(1, 0.5f, 0, 0.5f))).End();
                    commands.CopyTexture(texture, new PixelRect(0, 0, 8, 8), clone, 0, 0);
                    var readback = commands.ReadTexture(clone, new PixelRect(0, 0, 8, 8));
                    commands.Submit().Wait();
                    readback.Dispose();
                }
                device.WaitIdle();

                IntPtr handle = device.Handle;
                Marshal.AddRef(handle);        // 让对象在我们最后一次 Release 前不会被销毁
                device.Dispose();              // 释放设备、上下文、状态对象与空闲上传块
                Assert.Equal(0, Marshal.Release(handle));
            }
            finally
            {
                device.Dispose();
            }
        }
    }

    /// <summary>RHI 与 HLSL 着色器之间的数据契约：C# 结构体的大小与字段偏移必须与 HLSL 的 QuadInstance / ClipShape / QuadUniforms 一致。</summary>
    [Fact]
    public void Quad_data_layout_matches_the_shader_contract()
    {
        Assert.Equal(GpuQuadInstance.SizeInBytes, System.Runtime.CompilerServices.Unsafe.SizeOf<GpuQuadInstance>());
        Assert.Equal(GpuClipShape.SizeInBytes, System.Runtime.CompilerServices.Unsafe.SizeOf<GpuClipShape>());
        Assert.Equal(32, System.Runtime.CompilerServices.Unsafe.SizeOf<GpuQuadUniforms>());
        string[] fields = { "Bounds", "Shape", "RadiiX", "RadiiY", "Color", "Paint0", "Paint1", "Texture", "Clip", "Extra", "Kinds" };
        for (int i = 0; i < fields.Length; i++)
            Assert.Equal(i * 16, (int)System.Runtime.InteropServices.Marshal.OffsetOf<GpuQuadInstance>(fields[i]));
    }

    /// <summary>
    /// 回归：D3D11 的 <c>ID3D11DeviceContext::GetData(..., 0)</c> 在 GPU 未完成时返回 <c>S_FALSE</c> 而非阻塞，
    /// <see cref="GpuSubmission.Wait"/> 必须轮询直到 <c>S_OK</c> 后才能完成并读出有效时间戳。
    /// </summary>
    [D3D11Fact]
    public void Wait_polls_until_gpu_completion_and_reports_timestamp()
    {
        lock (D3D11TestSupport.Lock)
        {
            using var t = Device.CreateTexture(new GpuTextureDesc(256, 256, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            var quad = new GpuQuadInstance { Bounds = new(0, 0, 256, 256), Shape = new(0, 0, 256, 256), Color = new(0.2f, 0.5f, 0.8f, 1f) };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 256, 2f / 256) };
            GpuSubmission? last = null;
            for (int i = 0; i < 4; i++)
            {
                using var cl = Device.BeginCommands();
                var range = cl.Upload(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { quad }.AsSpan()));
                var pass = cl.BeginRenderPass(new GpuRenderPassDesc(t, GpuLoadAction.Clear, new Color(0, 0, 0, 1)));
                pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.Replace);
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                for (int s = 0; s < 4; s++) pass.SetTexture(s, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                last = cl.Submit();
                last.Wait();
                Assert.True(last.IsCompleted);
            }
            Assert.NotNull(last!.GpuTime);
            Assert.True(last.GpuTime!.Value > TimeSpan.Zero);
        }
    }
}
