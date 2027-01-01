using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Metal.Interop;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>Apple Silicon 统一内存上采样纹理的共享存储直接上传回归测试。</summary>
public class MetalSharedTextureUploadTests
{
    static bool HasUnifiedMemory(MetalDevice device) =>
        ObjC.SendByte(device.Handle, ObjC.Sel("hasUnifiedMemory")) != 0;

    static ulong StorageMode(GpuTexture texture) =>
        ObjC.SendULong(((MetalTexture)texture).Handle, ObjC.Sel("storageMode"));

    static byte[] Read(MetalDevice device, GpuTexture texture, PixelRect rect)
    {
        GpuReadback rb;
        using (var cl = device.BeginCommands())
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
    public void Sampled_only_textures_use_shared_storage_on_unified_memory()
    {
        using var device = MetalDevice.Create();
        using var sampled = device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        using var renderTarget = device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));

        ulong expectedSampled = HasUnifiedMemory(device) ? Mtl.StorageModeShared : Mtl.StorageModePrivate;
        Assert.Equal(expectedSampled, StorageMode(sampled));
        Assert.Equal(Mtl.StorageModePrivate, StorageMode(renderTarget));
    }


    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData(" 0 ", false)]
    [InlineData("false", false)]
    [InlineData("FALSE", false)]
    [InlineData(" false ", false)]
    [InlineData("true", true)]
    public void Shared_upload_environment_value_zero_disables_direct_uploads(string? value, bool expected)
    {
        Assert.Equal(expected, MetalDevice.ResolveSharedTextureUploadEnabled(value));
    }

    [MetalFact]
    public void Shared_upload_environment_zero_uses_private_textures_and_blit_uploads()
    {
        lock (MetalTestSupport.Lock)
        {
            string? previous = Environment.GetEnvironmentVariable(MetalDevice.SharedTextureUploadEnvironmentVariable);
            Environment.SetEnvironmentVariable(MetalDevice.SharedTextureUploadEnvironmentVariable, "0");
            try
            {
                using var device = MetalDevice.Create();
                if (!HasUnifiedMemory(device)) return;
                Assert.False(device.UseSharedTextureUploads);
                using var texture = device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
                Assert.Equal(Mtl.StorageModePrivate, StorageMode(texture));

                int blitEncoderConfigurations = 0;
                using (var cl = (MetalCommandList)device.BeginCommands())
                {
                    cl.ConfigurePassSampling = (_, render) => { if (!render) blitEncoderConfigurations++; };
                    cl.UploadTextureImmediate(texture, new PixelRect(0, 0, 4, 4), new byte[4 * 4 * 4], 4 * 4);
                    cl.Submit().Wait();
                }
                Assert.Equal(1, blitEncoderConfigurations);
                Assert.Equal(1, device.UploadChunkCount);
            }
            finally
            {
                Environment.SetEnvironmentVariable(MetalDevice.SharedTextureUploadEnvironmentVariable, previous);
            }
        }
    }

    [MetalTheory]
    [InlineData(GpuTextureFormat.R8Unorm, false)]
    [InlineData(GpuTextureFormat.R8Unorm, true)]
    [InlineData(GpuTextureFormat.Rgba8Unorm, false)]
    [InlineData(GpuTextureFormat.Rgba8Unorm, true)]
    public void Shared_sampled_uploads_are_pixel_exact_without_blit_or_upload_ring(GpuTextureFormat format, bool subrect)
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        const int width = 8, height = 5;
        using var texture = device.CreateTexture(new GpuTextureDesc(width, height, format, GpuTextureUsage.Sampled));
        int bpp = GpuTexture.BytesPerPixel(format);
        var region = subrect ? new PixelRect(2, 1, 4, 3) : new PixelRect(0, 0, width, height);
        int tight = region.Width * bpp;
        int rowBytes = tight + (subrect ? bpp : 0);
        var data = new byte[rowBytes * (region.Height - 1) + tight];
        for (int y = 0; y < region.Height; y++)
            for (int x = 0; x < region.Width; x++)
                for (int c = 0; c < bpp; c++)
                    data[y * rowBytes + x * bpp + c] = (byte)(17 + y * 31 + x * 7 + c * 3);

        int blitEncoderConfigurations = 0;
        int chunksBefore = device.UploadChunkCount;
        using (var cl = (MetalCommandList)device.BeginCommands())
        {
            cl.ConfigurePassSampling = (_, render) => { if (!render) blitEncoderConfigurations++; };
            cl.UploadTextureImmediate(texture, region, data, rowBytes);
            cl.Submit().Wait();
        }
        Assert.Equal(0, blitEncoderConfigurations);
        Assert.Equal(chunksBefore, device.UploadChunkCount);

        var actual = Read(device, texture, region);
        for (int y = 0; y < region.Height; y++)
            for (int x = 0; x < region.Width; x++)
                for (int c = 0; c < bpp; c++)
                    Assert.Equal(data[y * rowBytes + x * bpp + c], actual[y * tight + x * bpp + c]);
    }

    static void FillSlot(AtlasSlot slot, byte value)
    {
        for (int y = 0; y < slot.Height; y++)
        {
            int o = slot.ByteOffset + y * slot.Page.RowBytes;
            for (int x = 0; x < slot.Width * slot.Page.BytesPerPixel; x++) slot.Page.Shadow[o + x] = value;
        }
    }

    static GpuTexture CreateTarget(MetalDevice device, int width, int height) =>
        device.CreateTexture(new GpuTextureDesc(width, height, GpuTextureFormat.Rgba8Unorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

    static void BindDummyTextures(GpuRenderPass pass, GpuTexture dummy)
    {
        pass.SetTexture(GpuQuadUniforms.GradientTextureSlot, dummy);
        pass.SetTexture(GpuQuadUniforms.ClipTextureSlot, dummy);
        pass.SetTexture(GpuQuadUniforms.DstTextureSlot, dummy);
    }

    static void DrawInstances(MetalCommandList cl, GpuTexture target, GpuTexture coverage, GpuTexture dummy, GpuQuadInstance[] instances)
    {
        var range = cl.Upload(MemoryMarshal.AsBytes(instances.AsSpan()));
        var uniforms = new GpuQuadUniforms { Target = new Vector4(0, 0, 2f / target.Width, 2f / target.Height) };
        var pass = cl.BeginRenderPass(new GpuRenderPassDesc(target, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
        pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.PremultipliedOver);
        pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
        pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
        pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, coverage);
        BindDummyTextures(pass, dummy);
        pass.DrawInstanced(GpuQuadUniforms.VertexCount, instances.Length, 0);
        pass.End();
    }

    static GpuQuadInstance[] HeavyFullscreenInstances(GpuTexture target, int count)
    {
        var instances = new GpuQuadInstance[count];
        for (int i = 0; i < instances.Length; i++)
        {
            instances[i] = new GpuQuadInstance
            {
                Bounds = new Vector4(0, 0, target.Width, target.Height),
                Shape = new Vector4(0, 0, target.Width, target.Height),
                Color = new Vector4(0.5f, 0.25f, 0.125f, 1),
                Kinds = new QuadKinds { Shape = QuadShape.Rect },
            };
        }
        return instances;
    }

    static void SubmitGpuBlocker(MetalDevice device, GpuTexture target, GpuTexture dummy, int instanceCount = 1024)
    {
        using var cl = (MetalCommandList)device.BeginCommands();
        DrawInstances(cl, target, dummy, dummy, HeavyFullscreenInstances(target, instanceCount));
        cl.Submit();
    }

    static void RenderMask(MetalDevice device, AtlasSlot slot, int left, int top, PixelRect bounds, GpuTexture target, GpuTexture dummy, ref int blitEncoderConfigurations)
    {
        using var cl = (MetalCommandList)device.BeginCommands();
        int blitsInCommandList = 0;
        cl.ConfigurePassSampling = (_, render) => { if (!render) blitsInCommandList++; };
        long uploaded = 0;
        slot.Page.Upload(cl, ref uploaded);
        var instance = new GpuQuadInstance
        {
            Bounds = new Vector4(bounds.X, bounds.Y, bounds.Right, bounds.Bottom),
            Color = Vector4.One,
            Texture = new Vector4(slot.X - left, slot.Y - top, 0, 0),
            Kinds = new QuadKinds { Shape = QuadShape.Mask },
        };
        DrawInstances(cl, target, slot.Page.Texture, dummy, new[] { instance });
        cl.Submit();
        blitEncoderConfigurations += blitsInCommandList;
    }

    static void RenderLutRow(MetalDevice device, GradientLuts.LutPage page, int row, GpuTexture target, GpuTexture dummy, ref int blitEncoderConfigurations)
    {
        using var cl = (MetalCommandList)device.BeginCommands();
        int blitsInCommandList = 0;
        cl.ConfigurePassSampling = (_, render) => { if (!render) blitsInCommandList++; };
        long uploaded = 0;
        page.Upload(cl, ref uploaded);
        var instance = new GpuQuadInstance
        {
            Bounds = new Vector4(0, 0, target.Width, target.Height),
            Color = new Vector4(1, 0, 0, 0),
            Texture = new Vector4(0, row, 0, 0),
            Kinds = new QuadKinds { Shape = QuadShape.Layer },
        };
        DrawInstances(cl, target, page.Texture!, dummy, new[] { instance });
        cl.Submit();
        blitEncoderConfigurations += blitsInCommandList;
    }


    static void RenderLayerTexture(MetalDevice device, GpuTexture texture, GpuTexture target, GpuTexture dummy)
    {
        using var cl = (MetalCommandList)device.BeginCommands();
        var instance = new GpuQuadInstance
        {
            Bounds = new Vector4(0, 0, target.Width, target.Height),
            Color = new Vector4(1, 0, 0, 0),
            Texture = Vector4.Zero,
            Kinds = new QuadKinds { Shape = QuadShape.Layer },
        };
        DrawInstances(cl, target, texture, dummy, new[] { instance });
        cl.Submit();
    }

    static byte TargetAlpha(MetalDevice device, GpuTexture target)
    {
        var px = Read(device, target, new PixelRect(0, 0, 1, 1));
        return px[3];
    }

    static void AssertTargetRgba(MetalDevice device, GpuTexture target, byte r, byte g, byte b, byte a)
    {
        var px = Read(device, target, new PixelRect(0, 0, 1, 1));
        Assert.Equal(r, px[0]);
        Assert.Equal(g, px[1]);
        Assert.Equal(b, px[2]);
        Assert.Equal(a, px[3]);
    }


    [MetalFact]
    public void Ordered_uploads_to_shared_textures_are_not_observed_by_previously_recorded_frames()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var texture = device.CreateTexture(new GpuTextureDesc(4, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        using var blockerTarget = CreateTarget(device, 1024, 1024);
        using var target = CreateTarget(device, 4, 1);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        byte[] red = { 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255 };
        byte[] green = { 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255 };

        using (var initial = device.BeginCommands())
        {
            initial.UploadTexture(texture, new PixelRect(0, 0, 4, 1), red, 16);
            initial.Submit().Wait();
        }

        SubmitGpuBlocker(device, blockerTarget, dummy);
        RenderLayerTexture(device, texture, target, dummy);
        using (var overwrite = device.BeginCommands())
        {
            overwrite.UploadTexture(texture, new PixelRect(0, 0, 4, 1), green, 16);
            overwrite.Submit();
        }

        AssertTargetRgba(device, target, 255, 0, 0, 255);
    }

    [MetalTheory]
    [InlineData(GpuTextureFormat.R8Unorm)]
    [InlineData(GpuTextureFormat.Rgba8Unorm)]
    public void Compact_atlas_growth_restores_prior_uploads_and_preserves_in_flight_reads(GpuTextureFormat format)
    {
        using var device = MetalDevice.Create();
        using var atlas = new MaskAtlas(device, pageSize: 512, maxPages: 1, format: format);
        atlas.BeginFrame(1);
        Assert.True(atlas.TryAllocate(512, 64, out var first));
        FillSlot(first, 37);
        first.Commit();
        long bytes = 0;
        GpuReadback pending;
        using (var cl = device.BeginCommands())
        {
            atlas.Upload(cl, ref bytes);
            Assert.Equal(64, first.Page.Texture.Height);
            pending = cl.ReadTexture(first.Page.Texture, new PixelRect(0, 63, 1, 1));
            cl.Submit();
        }
        atlas.EndFrame();

        atlas.BeginFrame(2);
        Assert.True(atlas.TryAllocate(512, 1, out var second));
        Assert.Same(first.Page, second.Page);
        FillSlot(second, 213);
        second.Commit();
        using (var cl = device.BeginCommands())
        {
            atlas.Upload(cl, ref bytes);
            cl.Submit().Wait();
        }
        Assert.Equal(37, CopyReadback(pending)[0]);
        Assert.Equal(512, second.Page.Texture.Height);
        var pixels = Read(device, second.Page.Texture, new PixelRect(0, 63, 1, 2));
        Assert.Equal(37, pixels[0]);
        Assert.Equal(213, pixels[atlas.BytesPerPixel]);
    }

    [MetalFact]
    public void Atlas_page_eviction_preserves_in_flight_frames_without_upload_blits()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        const int size = 32;
        using var atlas = new MaskAtlas(device, pageSize: size, maxPages: 1);
        using var blockerTarget = CreateTarget(device, 1024, 1024);
        using var firstTarget = CreateTarget(device, size, size);
        using var secondTarget = CreateTarget(device, size, size);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        int uploadBlitEncoderConfigurations = 0;

        SubmitGpuBlocker(device, blockerTarget, dummy);

        atlas.BeginFrame(1);
        Assert.True(atlas.TryAllocate(size, size, out var first));
        FillSlot(first, 32);
        first.Commit();
        RenderMask(device, first, 0, 0, new PixelRect(0, 0, size, size), firstTarget, dummy, ref uploadBlitEncoderConfigurations);
        atlas.EndFrame();

        atlas.BeginFrame(2);
        Assert.True(atlas.TryAllocate(size, size, out var second));
        FillSlot(second, 224);
        second.Commit();
        RenderMask(device, second, 0, 0, new PixelRect(0, 0, size, size), secondTarget, dummy, ref uploadBlitEncoderConfigurations);
        atlas.EndFrame();

        Assert.Equal(32, TargetAlpha(device, firstTarget));
        Assert.Equal(224, TargetAlpha(device, secondTarget));
        Assert.Equal(0, uploadBlitEncoderConfigurations);
    }

    [MetalFact]
    public void Transient_atlas_page_reuse_preserves_in_flight_frames_without_upload_blits()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        const int size = 64;
        using var atlas = new MaskAtlas(device, pageSize: 16, maxPages: 1, frameOverflowBudget: 16L << 20);
        using var blockerTarget = CreateTarget(device, 1024, 1024);
        using var firstTarget = CreateTarget(device, size, size);
        using var secondTarget = CreateTarget(device, size, size);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        int uploadBlitEncoderConfigurations = 0;

        SubmitGpuBlocker(device, blockerTarget, dummy);

        atlas.BeginFrame(1);
        Assert.True(atlas.TryAllocate(size, size, out var first));
        Assert.True(first.Page.IsTransient);
        FillSlot(first, 48);
        first.Commit();
        RenderMask(device, first, 0, 0, new PixelRect(0, 0, size, size), firstTarget, dummy, ref uploadBlitEncoderConfigurations);
        atlas.EndFrame();

        atlas.BeginFrame(2);
        Assert.True(atlas.TryAllocate(size, size, out var second));
        Assert.True(second.Page.IsTransient);
        FillSlot(second, 240);
        second.Commit();
        RenderMask(device, second, 0, 0, new PixelRect(0, 0, size, size), secondTarget, dummy, ref uploadBlitEncoderConfigurations);
        atlas.EndFrame();

        Assert.Equal(48, TargetAlpha(device, firstTarget));
        Assert.Equal(240, TargetAlpha(device, secondTarget));
        Assert.Equal(0, uploadBlitEncoderConfigurations);
    }

    static LinearGradientBrush SolidGradient(Color color) =>
        new(new Point(0, 0), new Point(1, 0), new[] { new GradientStop(0, color), new GradientStop(1, color) });

    [MetalFact]
    public void Gradient_lut_row_reuse_preserves_in_flight_frames_without_upload_blits()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var luts = new GradientLuts(device, maxPages: 1);
        using var blockerTarget = CreateTarget(device, 1024, 1024);
        using var firstTarget = CreateTarget(device, 4, 1);
        using var secondTarget = CreateTarget(device, 4, 1);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        int uploadBlitEncoderConfigurations = 0;

        SubmitGpuBlocker(device, blockerTarget, dummy);

        luts.BeginFrame(1);
        var red = SolidGradient(new Color(1, 0, 0, 1));
        Assert.True(luts.TryGet(red, out var firstPage, out int firstRow));
        Assert.Equal(0, firstRow);
        for (int i = 1; i < GradientLuts.RowsPerPage; i++)
        {
            // 用 RowsPerPage 作分母确保 i=255 不与 red (1, 0, 0, 1) 碰撞，256 行全部填满以真正触发第 2 帧行复用
            float v = i / (float)GradientLuts.RowsPerPage;
            Assert.True(luts.TryGet(SolidGradient(new Color(v, 0, 1 - v, 1)), out _, out _));
        }
        RenderLutRow(device, firstPage, firstRow, firstTarget, dummy, ref uploadBlitEncoderConfigurations);

        luts.BeginFrame(2);
        var green = SolidGradient(new Color(0, 1, 0, 1));
        Assert.True(luts.TryGet(green, out var secondPage, out int secondRow));
        Assert.Equal(0, secondRow);
        RenderLutRow(device, secondPage, secondRow, secondTarget, dummy, ref uploadBlitEncoderConfigurations);

        AssertTargetRgba(device, firstTarget, 255, 0, 0, 255);
        AssertTargetRgba(device, secondTarget, 0, 255, 0, 255);
        Assert.Equal(0, uploadBlitEncoderConfigurations);
    }

    static void EncodeLayerDraw(MetalCommandList cl, GpuTexture texture, GpuTexture target, GpuTexture dummy)
    {
        var instance = new GpuQuadInstance
        {
            Bounds = new Vector4(0, 0, target.Width, target.Height),
            Color = new Vector4(1, 0, 0, 0),
            Texture = Vector4.Zero,
            Kinds = new QuadKinds { Shape = QuadShape.Layer },
        };
        DrawInstances(cl, target, texture, dummy, new[] { instance });
    }

    static byte[] CopyReadback(GpuReadback readback)
    {
        using (readback)
        {
            var data = new byte[readback.RowBytes * readback.Size.Height];
            readback.CopyTo(data, readback.RowBytes);
            return data;
        }
    }

    static void AssertPixelRgba(byte[] pixel, byte r, byte g, byte b, byte a)
    {
        Assert.Equal(r, pixel[0]);
        Assert.Equal(g, pixel[1]);
        Assert.Equal(b, pixel[2]);
        Assert.Equal(a, pixel[3]);
    }

    [MetalFact]
    public void Immediate_upload_waits_for_prior_submission_reading_same_shared_texture()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var texture = device.CreateTexture(new GpuTextureDesc(4, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        using var heavyTarget = CreateTarget(device, 1024, 1024);
        using var firstTarget = CreateTarget(device, 4, 1);
        using var secondTarget = CreateTarget(device, 4, 1);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        byte[] red = { 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255 };
        byte[] green = { 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255 };

        using (var initial = device.BeginCommands())
        {
            initial.UploadTexture(texture, new PixelRect(0, 0, 4, 1), red, 16);
            initial.Submit().Wait();
        }

        GpuReadback firstReadback;
        GpuReadback secondReadback;
        using (var first = (MetalCommandList)device.BeginCommands())
        {
            DrawInstances(first, heavyTarget, dummy, dummy, HeavyFullscreenInstances(heavyTarget, 2048));
            EncodeLayerDraw(first, texture, firstTarget, dummy);
            firstReadback = first.ReadTexture(firstTarget, new PixelRect(0, 0, 4, 1));
            first.Submit();
        }
        using (var second = (MetalCommandList)device.BeginCommands())
        {
            second.UploadTextureImmediate(texture, new PixelRect(0, 0, 4, 1), green, 16);
            EncodeLayerDraw(second, texture, secondTarget, dummy);
            secondReadback = second.ReadTexture(secondTarget, new PixelRect(0, 0, 4, 1));
            second.Submit();
        }

        var firstPixels = CopyReadback(firstReadback);
        var secondPixels = CopyReadback(secondReadback);
        AssertPixelRgba(firstPixels, 255, 0, 0, 255);
        AssertPixelRgba(secondPixels, 0, 255, 0, 255);
    }

    [MetalFact]
    public void Immediate_upload_to_in_flight_shared_texture_stages_blit_without_stalling_cpu()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var texture = device.CreateTexture(new GpuTextureDesc(4, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        using var heavyTarget = CreateTarget(device, 1024, 1024);
        using var firstTarget = CreateTarget(device, 4, 1);
        using var secondTarget = CreateTarget(device, 4, 1);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        byte[] red = { 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255 };
        byte[] green = { 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255 };

        using (var initial = device.BeginCommands())
        {
            initial.UploadTexture(texture, new PixelRect(0, 0, 4, 1), red, 16);
            initial.Submit().Wait();
        }

        GpuSubmission firstSub;
        GpuReadback firstReadback;
        GpuReadback secondReadback;
        int secondBlits = 0;
        using (var first = (MetalCommandList)device.BeginCommands())
        {
            DrawInstances(first, heavyTarget, dummy, dummy, HeavyFullscreenInstances(heavyTarget, 4096));
            EncodeLayerDraw(first, texture, firstTarget, dummy);
            firstReadback = first.ReadTexture(firstTarget, new PixelRect(0, 0, 4, 1));
            firstSub = first.Submit();
        }
        bool inFlightBeforeSecond = device.IsTextureInUse(texture);
        using (var second = (MetalCommandList)device.BeginCommands())
        {
            second.ConfigurePassSampling = (_, render) => { if (!render) secondBlits++; };
            second.UploadTextureImmediate(texture, new PixelRect(0, 0, 4, 1), green, 16);
            // 纹理仍在途时应编码保序 blit 而非同步 waitUntilCompleted 阻塞 CPU
            if (inFlightBeforeSecond)
            {
                Assert.True(secondBlits >= 1);
                Assert.False(firstSub.IsCompleted);
            }
            EncodeLayerDraw(second, texture, secondTarget, dummy);
            secondReadback = second.ReadTexture(secondTarget, new PixelRect(0, 0, 4, 1));
            second.Submit();
        }

        var firstPixels = CopyReadback(firstReadback);
        var secondPixels = CopyReadback(secondReadback);
        AssertPixelRgba(firstPixels, 255, 0, 0, 255);
        AssertPixelRgba(secondPixels, 0, 255, 0, 255);
    }

    [MetalFact]
    public void Immediate_upload_after_draw_in_the_same_command_list_preserves_draw_order()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var texture = device.CreateTexture(new GpuTextureDesc(4, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        using var firstTarget = CreateTarget(device, 4, 1);
        using var secondTarget = CreateTarget(device, 4, 1);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        byte[] red = { 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255 };
        byte[] green = { 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255 };

        using (var initial = device.BeginCommands())
        {
            initial.UploadTexture(texture, new PixelRect(0, 0, 4, 1), red, 16);
            initial.Submit().Wait();
        }

        using (var cl = (MetalCommandList)device.BeginCommands())
        {
            EncodeLayerDraw(cl, texture, firstTarget, dummy);
            cl.UploadTextureImmediate(texture, new PixelRect(0, 0, 4, 1), green, 16);
            EncodeLayerDraw(cl, texture, secondTarget, dummy);
            cl.Submit().Wait();
        }

        AssertTargetRgba(device, firstTarget, 255, 0, 0, 255);
        AssertTargetRgba(device, secondTarget, 0, 255, 0, 255);
    }

    [MetalFact]
    public void Immediate_upload_after_interleaved_second_command_list_readback_preserves_first_list_order()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var texture = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        var rect = new PixelRect(0, 0, 1, 1);
        byte[] red = { 255, 0, 0, 255 };
        byte[] green = { 0, 255, 0, 255 };

        using var first = device.BeginCommands();
        first.UploadTexture(texture, rect, red, 4);
        var before = first.ReadTexture(texture, rect);
        using var second = device.BeginCommands();
        var secondReadback = second.ReadTexture(texture, rect);
        first.UploadTextureImmediate(texture, rect, green, 4);
        var after = first.ReadTexture(texture, rect);
        first.Submit().Wait();
        second.Submit().Wait();

        var beforePixels = CopyReadback(before);
        var afterPixels = CopyReadback(after);
        var secondPixels = CopyReadback(secondReadback);
        Assert.Equal("FF0000FF", Convert.ToHexString(beforePixels, 0, 4));
        Assert.Equal("00FF00FF", Convert.ToHexString(afterPixels, 0, 4));
        Assert.Equal("00FF00FF", Convert.ToHexString(secondPixels, 0, 4));
    }

    sealed class NullSwapchain : GpuSwapchain
    {
        public NullSwapchain(PixelSize size) => Size = size;
        public override PixelSize Size { get; }
        public override GpuTextureFormat Format => GpuTextureFormat.Bgra8Unorm;
        public override void Resize(PixelSize size) { }
        public override GpuTexture? AcquireNextTexture() => null;
        protected override void Release() { }
    }

    static DisplayList ClipScene(Rect clip, Color color)
    {
        var dc = new DrawingContext();
        dc.Save();
        dc.ClipPath(VectorPath.FromEllipse(clip));
        dc.FillRect(new Rect(0, 0, 128, 128), color);
        dc.Restore();
        return dc.Finish();
    }

    static byte[] ReadPixel(GpuRenderTarget target, int x, int y)
    {
        var pixel = new byte[4];
        target.ReadPixels(new PixelRect(x, y, 1, 1), pixel, PixelFormat.Rgba8888);
        return pixel;
    }

    [MetalFact]
    public void Missed_drawable_frames_do_not_expire_transient_atlas_gpu_use()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var backend = new GpuRenderBackend(device, ownsDevice: false, atlasPageSize: 64, atlasMaxPages: 1);
        using var firstTarget = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(128, 128), 1);
        using var secondTarget = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(new PixelSize(128, 128), 1);
        using var blockerTarget = CreateTarget(device, 1024, 1024);
        using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        var first = ClipScene(new Rect(0, 0, 120, 80), Color.FromRgb(200, 30, 30));
        var second = ClipScene(new Rect(0, 0, 70, 70), Color.FromRgb(30, 30, 200));
        var empty = new DrawingContext().Finish();

        SubmitGpuBlocker(device, blockerTarget, dummy, 8192);
        firstTarget.Render(first, new RenderOptions(Color.White));

        using var surface = backend.CreateRenderTarget(new NullSwapchain(new PixelSize(128, 128)), scale: 1);
        for (int i = 0; i < 4; i++)
        {
            surface.Render(empty, new RenderOptions(Color.White));
            Assert.False(surface.LastFramePresented);
        }

        secondTarget.Render(second, new RenderOptions(Color.White));

        var pixel = ReadPixel(firstTarget, 64, 64);
        AssertPixelRgba(pixel, 200, 30, 30, 255);
    }

    [MetalFact]
    public void Shared_upload_environment_false_uses_private_textures_without_direct_uploads()
    {
        lock (MetalTestSupport.Lock)
        {
            string? previous = Environment.GetEnvironmentVariable(MetalDevice.SharedTextureUploadEnvironmentVariable);
            Environment.SetEnvironmentVariable(MetalDevice.SharedTextureUploadEnvironmentVariable, "false");
            try
            {
                using var device = MetalDevice.Create();
                if (!HasUnifiedMemory(device)) return;
                Assert.False(device.UseSharedTextureUploads);
                using var texture = device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
                Assert.Equal(Mtl.StorageModePrivate, StorageMode(texture));
                Assert.False(((MetalTexture)texture).DirectCpuUpload);
            }
            finally
            {
                Environment.SetEnvironmentVariable(MetalDevice.SharedTextureUploadEnvironmentVariable, previous);
            }
        }
    }

    [MetalTheory]
    [InlineData(int.MaxValue, 0)]
    [InlineData(0, int.MaxValue)]
    public void Texture_upload_bounds_validation_rejects_wrapped_rectangle_endpoints(int x, int y)
    {
        using var device = MetalDevice.Create();
        using var texture = device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        using var cl = device.BeginCommands();
        var region = new PixelRect(x, y, 1, 1);
        byte[] data = { 1, 2, 3, 4, 5, 6, 7, 8 };

        var ordered = Record.Exception(() => cl.UploadTexture(texture, region, data, 4));
        var immediate = Record.Exception(() => cl.UploadTextureImmediate(texture, region, data, 4));

        Assert.IsType<ArgumentOutOfRangeException>(ordered);
        Assert.IsType<ArgumentOutOfRangeException>(immediate);
    }

    [MetalFact]
    public void Immediate_upload_with_non_pixel_multiple_stride_falls_back_to_pixel_exact_staged_upload()
    {
        using var device = MetalDevice.Create();
        if (!HasUnifiedMemory(device)) return;

        using var texture = device.CreateTexture(new GpuTextureDesc(1, 2, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        byte[] data =
        {
            255, 0, 0, 255, 99, 99,
            0, 255, 0, 255,
        };
        int blitEncoderConfigurations = 0;
        using (var cl = (MetalCommandList)device.BeginCommands())
        {
            cl.ConfigurePassSampling = (_, render) => { if (!render) blitEncoderConfigurations++; };
            cl.UploadTextureImmediate(texture, new PixelRect(0, 0, 1, 2), data, 6);
            cl.Submit().Wait();
        }

        Assert.Equal(1, blitEncoderConfigurations);
        var actual = Read(device, texture, new PixelRect(0, 0, 1, 2));
        AssertPixelRgba(actual, 255, 0, 0, 255);
        AssertPixelRgba(actual.AsSpan(4).ToArray(), 0, 255, 0, 255);
    }
}
