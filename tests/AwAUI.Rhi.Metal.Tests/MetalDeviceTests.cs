using AwAUI.Graphics;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Metal;
using AwAUI.Rhi.Metal.Interop;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>RHI 层面的 Metal 冒烟测试：清屏、上传、拷贝、回读与固定管线。</summary>
public class MetalDeviceTests
{
    static void Near(int expected, int actual) => Assert.InRange(actual, expected - 1, expected + 1);

    static GpuDevice Device => MetalTestSupport.Backend.Device;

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

    [MetalFact]
    public void Device_reports_name_and_api()
    {
        lock (MetalTestSupport.Lock)
        {
            Assert.Equal("Metal", Device.Api);
            Assert.False(string.IsNullOrEmpty(Device.Name));
            Assert.True(Device.Capabilities.MaxTextureSize >= 8192);
        }
    }

    [MetalFact]
    public void Clear_pass_writes_premultiplied_color()
    {
        lock (MetalTestSupport.Lock)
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

    /// <summary>
    /// CPU 上传的纹理不能用 GPU 压缩布局：上传后立即采样偶尔读到旧的压缩块。该现象取决于时序，这里检查纹理的属性而不是等它复现。
    /// </summary>
    [MetalFact]
    public void Uploaded_textures_opt_out_of_gpu_optimized_contents()
    {
        lock (MetalTestSupport.Lock)
        {
            using var sampled = Device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.R8Unorm, GpuTextureUsage.Sampled));
            using var target = Device.CreateTexture(new GpuTextureDesc(64, 64, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            Assert.False(Optimized(sampled));
            Assert.True(Optimized(target));
        }

        static bool Optimized(GpuTexture t) => ObjC.SendByte(((MetalTexture)t).Handle, ObjC.Sel("allowGPUOptimizedContents")) != 0;
    }

    [MetalFact]
    public void Upload_and_copy_round_trip()
    {
        lock (MetalTestSupport.Lock)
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

    [MetalFact]
    public void Quad_pipeline_draws_rect_coverage()
    {
        lock (MetalTestSupport.Lock)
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

    [Fact]
    public void Solid_quad_selection_rejects_complex_instances_anywhere_in_the_frame()
    {
        GpuQuadInstance[] batch =
        [
            new() { Kinds = new() { Shape = QuadShape.Rect } },
            new() { Kinds = new() { Shape = QuadShape.RoundRect } },
            new() { Kinds = new() { Shape = QuadShape.Mask }, Texture = new(2, 5, 0, 0) },
        ];
        Assert.True(FrameEncoder.CanUseSolidQuads(batch));
        Assert.False(FrameEncoder.CanUseSolidQuads([]));
        GpuQuadInstance[] complex =
        [
            new() { Kinds = new() { Shape = QuadShape.Mask }, Texture = new(0, 0, 1, 0) },
            new() { Kinds = new() { Shape = QuadShape.RoundRect, Paint = 256 } },
            new() { Kinds = new() { Shape = QuadShape.Ring } },
            new() { Kinds = new() { Shape = QuadShape.Layer } },
            new() { Kinds = new() { Paint = QuadPaint.Linear } },
            new() { Kinds = new() { Blend = 1 } },
            new() { Clip = new(0, 0, 1, 0) },
            new() { Clip = new(0, 0, 0, 1) },
        ];
        foreach (var q in complex)
        {
            batch[1] = q;
            Assert.False(FrameEncoder.CanUseSolidQuads(batch));
        }
    }

    [Fact]
    public void Retained_signature_can_copy_empty_grow_and_reuse_storage()
    {
        var signature = new RetainedSignature();
        var copy = new RetainedSignature();
        copy.CopyFrom(signature);
        Assert.True(copy.Matches(signature));
        for (int i = 0; i < RetainedSignature.MaxBytes / sizeof(int); i++)
            Assert.True(signature.Write(i));
        Assert.False(signature.Write(0));
        Assert.False(copy.Matches(signature));
        copy.CopyFrom(signature);
        Assert.True(copy.Matches(signature));
        signature.Reset();
        copy.Reset();
        var key = new object();
        Assert.True(signature.WriteReference(key));
        Assert.True(copy.WriteReference(key));
        Assert.True(copy.Matches(signature));
    }

    [Fact]
    public void Confirmed_solid_runs_check_gaps_tail_reused_frames_and_reordering()
    {
        var graph = new FrameGraph();
        var mask = new GpuQuadInstance { Kinds = new() { Shape = QuadShape.Mask } };
        var complex = new GpuQuadInstance { Kinds = new() { Paint = QuadPaint.Linear } };
        Assert.False(graph.CanUseSolidQuads());
        graph.Add(mask);
        graph.ConfirmSolidRun(0);
        graph.Add(complex);
        graph.Add(mask);
        graph.ConfirmSolidRun(2);
        Assert.False(graph.CanUseSolidQuads());

        graph.Reset(default);
        graph.Add(mask);
        graph.ConfirmSolidRun(0);
        Assert.True(graph.CanUseSolidQuads());
        graph.Add(complex);
        Assert.False(graph.CanUseSolidQuads());
        graph.Reset(default);
        graph.Add(mask);
        graph.ConfirmSolidRun(0);
        graph.At(0) = complex;
        Assert.False(graph.CanUseSolidQuads());

        graph.Reset(default);
        var first = graph.RentDrawOp(graph.Add(mask), 1, default, default, null, GpuBlendState.PremultipliedOver);
        graph.Main.Ops.Add(first);
        graph.Main.Ops.Add(graph.RentDrawOp(graph.Add(mask), 1, default, default, null, GpuBlendState.Replace));
        graph.ConfirmSolidRun(0);
        graph.AppendToDrawOp(first, graph.Add(complex), default, default, default, null);
        Assert.True(graph.NeedsReorder);
        graph.FinalizeOrder();
        Assert.Equal(QuadPaint.Linear, graph.Instances[1].Kinds.Paint);
        Assert.False(graph.CanUseSolidQuads());
    }

    [MetalFact]
    public void Solid_quad_pipeline_matches_fast_pipeline_for_subpixels_rounded_corners_and_masks()
    {
        lock (MetalTestSupport.Lock)
        {
            Assert.True(Device.Capabilities.SupportsSolidQuads);
            using var target = Device.CreateTexture(new GpuTextureDesc(32, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget));
            using var mask = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.R8Unorm, GpuTextureUsage.Sampled));
            var coverage = new byte[64];
            for (int i = 0; i < coverage.Length; i++) coverage[i] = (byte)(i * 4);
            GpuQuadInstance[] batch =
            [
                new() { Bounds = new(0, 0, 8, 8), Shape = new(0, 0, 8, 8), Color = new(1, 0, 0, 1) },
                new() { Bounds = new(8, 0, 16, 8), Shape = new(8.25f, 0.75f, 15.5f, 7.25f), Color = new(0, 0.5f, 0, 0.5f) },
                new() { Bounds = new(16, 0, 24, 8), Shape = new(16, 0, 24, 8), Color = new(0, 0, 1, 1),
                    RadiiX = new(1, 2, 3, 4), RadiiY = new(4, 3, 2, 1), Kinds = new() { Shape = QuadShape.RoundRect } },
                new() { Bounds = new(24, 0, 32, 8), Texture = new(-24, 0, 0, 0), Color = new(1, 1, 1, 1),
                    Kinds = new() { Shape = QuadShape.Mask } },
            ];
            Assert.True(FrameEncoder.CanUseSolidQuads(batch));
            Assert.Equal(Draw(GpuPipelineKind.QuadFast), Draw(GpuPipelineKind.QuadSolid));

            byte[] Draw(GpuPipelineKind kind)
            {
                using (var cl = Device.BeginCommands())
                {
                    cl.UploadTexture(mask, new PixelRect(0, 0, 8, 8), coverage, 8);
                    var range = cl.Upload(System.Runtime.InteropServices.MemoryMarshal.AsBytes(batch.AsSpan()));
                    var pass = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, default));
                    pass.SetPipeline(kind, GpuBlendState.PremultipliedOver);
                    pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                    pass.SetBuffer(GpuQuadUniforms.ClipShapeSlot, range);
                    var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 32, 2f / 8) };
                    pass.SetUniforms(GpuQuadUniforms.Slot, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                    for (int s = 0; s < 4; s++) pass.SetTexture(s, mask);
                    pass.DrawInstanced(GpuQuadUniforms.VertexCount, batch.Length, 0);
                    pass.End();
                    cl.Submit().Wait();
                }
                return Read(target, new PixelRect(0, 0, 32, 8));
            }
        }
    }

    [MetalFact]
    public void Small_uploads_use_compact_first_chunks_without_aliasing_open_command_lists()
    {
        using var device = MetalDevice.Create();
        using var first = device.BeginCommands();
        using var second = device.BeginCommands();
        var a = first.Upload(new byte[1024]);
        var b = second.Upload(new byte[1024]);
        Assert.NotSame(a.Buffer, b.Buffer);
        Assert.Equal(128 << 10, device.UploadChunkBytes);
        var overflow = first.Upload(new byte[64 << 10]);
        Assert.NotSame(a.Buffer, overflow.Buffer);
        Assert.Same(overflow.Buffer, first.Upload(new byte[16]).Buffer);
        first.Submit();
        second.Submit();
        device.TrimMemory(aggressive: true);
        Assert.Equal(0, device.UploadChunkCount);
    }

    /// <summary>
    /// 回归：超过 4 MB 的上传（大实例数组、比图集页还大的掩码）每次都新建上传块，而复用池只在小请求时取块，
    /// 每帧有一次大上传时池子每帧多一块、永不释放（30 帧 × 6 MB = 180 MB）。
    /// </summary>
    [MetalFact]
    public void Large_uploads_do_not_grow_the_upload_pool_without_bound()
    {
        using var device = MetalDevice.Create();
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
        // 最多 MaxFramesInFlight 帧同时在用，再加上池中的空闲上限
        long bound = MetalDevice.MaxFramesInFlight * (10L << 20) + MetalDevice.MaxFreeUploadBytes + (8L << 20);
        Assert.True(device.UploadChunkBytes <= bound, $"{device.UploadChunkBytes >> 20} MB of upload chunks alive ({device.UploadChunkCount} chunks)");
        Assert.True(device.UploadChunkBytes <= MetalDevice.MaxFreeUploadBytes + (10L << 20));
    }

    /// <summary>RHI 与各图形 API 着色器之间的数据契约：C# 结构体的大小与字段偏移必须与 MSL 的 QuadInstance / ClipShape / QuadUniforms 一致。</summary>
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

    [Fact]
    public void Pipeline_cache_index_guards_against_out_of_range_enum_collisions()
    {
        var seen = new HashSet<int>();
        int kinds = Enum.GetValues<GpuPipelineKind>().Length;
        for (int k = 0; k < kinds; k++)
        {
            for (int b = 0; b < 4; b++)
            {
                for (int f = 0; f < 4; f++)
                {
                    int idx = MetalDevice.TryGetPipelineCacheIndex((GpuPipelineKind)k, (GpuBlendState)b, (GpuTextureFormat)f);
                    Assert.InRange(idx, 0, kinds * 16 - 1);
                    Assert.True(seen.Add(idx), $"Collision at ({k}, {b}, {f}) -> {idx}");
                }
            }
        }

        Assert.Equal(-1, MetalDevice.TryGetPipelineCacheIndex((GpuPipelineKind)kinds, GpuBlendState.PremultipliedOver, GpuTextureFormat.Rgba8Unorm));
        Assert.Equal(-1, MetalDevice.TryGetPipelineCacheIndex(GpuPipelineKind.Quad, (GpuBlendState)4, GpuTextureFormat.Rgba8Unorm));
        Assert.Equal(-1, MetalDevice.TryGetPipelineCacheIndex(GpuPipelineKind.Quad, GpuBlendState.PremultipliedOver, (GpuTextureFormat)4));
        Assert.Equal(-1, MetalDevice.TryGetPipelineCacheIndex((GpuPipelineKind)255, GpuBlendState.PremultipliedOver, GpuTextureFormat.Rgba8Unorm));
    }

    [MetalFact]
    public void Pooled_command_list_releases_pass_sampling_descriptor_before_reuse()
    {
        using var device = MetalDevice.Create();
        using var target = device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

        IntPtr sampledDescriptor = IntPtr.Zero;
        using (var cl = (MetalCommandList)device.BeginCommands())
        {
            if (MetalPassTimestamps.IsSupported(device))
            {
                using var timestamps = new MetalPassTimestamps(device);
                timestamps.Begin(cl);
                var inner = cl.ConfigurePassSampling!;
                cl.ConfigurePassSampling = (desc, render) =>
                {
                    if (render) sampledDescriptor = desc;
                    inner(desc, render);
                };
                cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 0, 1, 1))).End();
                cl.Submit().Wait();
            }
            else
            {
                cl.ConfigurePassSampling = (desc, render) => { if (render) sampledDescriptor = desc; };
                cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 0, 1, 1))).End();
                cl.Submit().Wait();
            }
        }
        Assert.NotEqual(IntPtr.Zero, sampledDescriptor);

        // Next pooled command list must cleanly recreate its render pass descriptor without stale sampleBufferAttachments.
        using (var cl2 = (MetalCommandList)device.BeginCommands())
        {
            Assert.Null(cl2.ConfigurePassSampling);
            cl2.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 1, 0, 1))).End();
            cl2.Submit().Wait();
        }
    }
}
