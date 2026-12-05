using System;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan;

namespace AwAUI.Rhi.Vulkan.Tests;

/// <summary>RHI 层面的 Vulkan 冒烟测试：设备能力、清屏、上传/拷贝/回读、特化管线、多帧环形复用与设备丢失回退。</summary>
public class VulkanDeviceTests
{
    static void Near(int expected, int actual) => Assert.InRange(actual, expected - 1, expected + 1);

    static GpuDevice Device => VulkanTestSupport.Backend.Device;

    static byte[] Read(GpuTexture texture, PixelRect rect)
    {
        GpuReadback readback;
        using (var commands = Device.BeginCommands())
        {
            readback = commands.ReadTexture(texture, rect);
            commands.Submit().Wait();
        }
        using (readback)
        {
            var data = new byte[readback.RowBytes * readback.Size.Height];
            readback.CopyTo(data, readback.RowBytes);
            return data;
        }
    }

    [VulkanFact]
    public void Device_reports_name_api_and_capabilities()
    {
        lock (VulkanTestSupport.Lock)
        {
            Assert.Equal("Vulkan", Device.Api);
            Assert.False(string.IsNullOrEmpty(Device.Name));
            Assert.True(Device.Capabilities.MaxTextureSize >= 2048);
            Assert.True(Device.Capabilities.SupportsFusedFilterLayer);
            Assert.True(Device.Capabilities.SupportsSpecializedPipelines);
        }
    }

    [VulkanFact]
    public void Clear_pass_writes_premultiplied_color()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var texture = Device.CreateTexture(new GpuTextureDesc(8, 4, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using (var commands = Device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(1, 0.5f, 0, 0.5f))).End();
                var sub = commands.Submit();
                sub.Wait();
                Assert.True(sub.IsCompleted);
            }
            var pixels = Read(texture, new PixelRect(0, 0, 8, 4));
            Near(128, pixels[0]);
            Near(64, pixels[1]);
            Assert.Equal(0, pixels[2]);
            Near(128, pixels[3]);
        }
    }

    [VulkanFact]
    public void Upload_and_copy_round_trip_with_custom_stride()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var a = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var b = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var data = new byte[5 * 3];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 10 + 1);
            using (var commands = Device.BeginCommands())
            {
                commands.UploadTexture(a, new PixelRect(2, 3, 4, 3), data, 5);
                commands.CopyTexture(a, new PixelRect(2, 3, 4, 3), b, 10, 11);
                commands.Submit().Wait();
            }
            var pixels = Read(b, new PixelRect(10, 11, 4, 3));
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Assert.Equal(data[y * 5 + x], pixels[y * 4 + x]);
        }
    }

    [VulkanFact]
    public void Quad_and_QuadFast_pipelines_draw_exact_rect_coverage()
    {
        lock (VulkanTestSupport.Lock)
        {
            foreach (var kind in new[] { GpuPipelineKind.Quad, GpuPipelineKind.QuadFast })
            {
                using var texture = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                    GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
                using var dummy = Device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm,
                    GpuTextureUsage.Sampled));
                var instance = new GpuQuadInstance
                {
                    Bounds = new(1, 1, 7, 7),
                    Shape = new(1.5f, 1, 6, 6.25f),
                    Color = new(0, 0, 1, 1),
                };
                var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };
                using (var commands = Device.BeginCommands())
                {
                    var range = commands.Upload(MemoryMarshal.AsBytes(new[] { instance }.AsSpan()));
                    var pass = commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(0, 0, 0, 0)));
                    pass.SetPipeline(kind, GpuBlendState.PremultipliedOver);
                    pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                    pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                    for (int slot = 0; slot < 4; slot++) pass.SetTexture(slot, dummy);
                    pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                    pass.End();
                    commands.Submit().Wait();
                }
                var pixels = Read(texture, new PixelRect(0, 0, 8, 8));
                int Alpha(int x, int y) => pixels[(y * 8 + x) * 4 + 3];
                Assert.Equal(0, Alpha(0, 0));
                Near(128, Alpha(1, 2));
                Assert.Equal(255, Alpha(3, 3));
                Near(64, Alpha(3, 6));
                Near(32, Alpha(1, 6));
                Assert.Equal(0, Alpha(6, 3));
            }
        }
    }

    [VulkanFact]
    public void Scissor_and_load_action_preserve_and_clip_correctly()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var texture = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            var instance = new GpuQuadInstance
            {
                Bounds = new(0, 0, 8, 8),
                Shape = new(0, 0, 8, 8),
                Color = new(0, 1, 0, 1),
            };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / 8, 2f / 8) };

            // Pass 1: clear to red
            using (var commands = Device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(1, 0, 0, 1))).End();
                // Pass 2: Load + draw green with scissor (2, 2, 4, 4)
                var range = commands.Upload(MemoryMarshal.AsBytes(new[] { instance }.AsSpan()));
                var pass = commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Load));
                pass.SetPipeline(GpuPipelineKind.QuadFast, GpuBlendState.Replace);
                pass.SetScissor(new PixelRect(2, 2, 4, 4));
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                commands.Submit().Wait();
            }

            var pixels = Read(texture, new PixelRect(0, 0, 8, 8));
            // Outside scissor: still red
            Assert.Equal(255, pixels[(1 * 8 + 1) * 4 + 0]);
            Assert.Equal(0, pixels[(1 * 8 + 1) * 4 + 1]);
            // Inside scissor: green
            Assert.Equal(0, pixels[(3 * 8 + 3) * 4 + 0]);
            Assert.Equal(255, pixels[(3 * 8 + 3) * 4 + 1]);
        }
    }

    [VulkanFact]
    public void Multiple_frames_in_flight_recycle_slots_cleanly()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var texture = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            GpuSubmission? last = null;
            for (int frame = 0; frame < 10; frame++)
            {
                using var commands = Device.BeginCommands();
                var pass = commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(frame / 10f, 0.25f, 0.5f, 1f)));
                pass.End();
                last = commands.Submit();
            }
            last!.Wait();
            Device.WaitIdle();
            var pixels = Read(texture, new PixelRect(0, 0, 1, 1));
            Near((int)Math.Round(0.9 * 255), pixels[0]);
            Near(64, pixels[1]);
            Near(128, pixels[2]);
            Assert.Equal(255, pixels[3]);
        }
    }

    [VulkanFact]
    public void Device_loss_is_reported_once_and_triggers_backend_fallback()
    {
        using var isolatedDevice = VulkanDevice.Create();
        int raised = 0;
        isolatedDevice.DeviceLost += () => raised++;

        using var gpu = new GpuRenderBackend(isolatedDevice);
        using var backend = new VulkanRenderBackend(gpu);
        using var target = backend.CreateOffscreenTarget(new PixelSize(32, 32), 1);

        var dc = new DrawingContext();
        dc.FillRect(new Rect(4, 4, 16, 16), new SolidColorBrush(new Color(0, 0, 1, 1)));
        var list = dc.Finish();
        target.Render(list, new RenderOptions(Color.White));
        Assert.False(backend.IsSoftwareFallback);

        backend.SimulateDeviceLoss();
        backend.SimulateDeviceLoss();
        Assert.Equal(1, raised);
        Assert.True(isolatedDevice.IsLost);
        Assert.True(backend.IsSoftwareFallback);
        Assert.Equal(VulkanRenderBackend.DeviceLostCode, backend.FallbackCode);

        // Next frame renders seamlessly on Software fallback
        target.Render(list, new RenderOptions(Color.White));
        var rgba = new byte[32 * 32 * 4];
        target.ReadPixels(new PixelRect(0, 0, 32, 32), rgba, PixelFormat.Rgba8888);
        int blueOffset = (10 * 32 + 10) * 4;
        Assert.Equal(0, rgba[blueOffset + 0]);
        Assert.Equal(0, rgba[blueOffset + 1]);
        Assert.Equal(255, rgba[blueOffset + 2]);
        Assert.Equal(255, rgba[blueOffset + 3]);
    }

    [VulkanFact]
    public void Same_texture_overlapping_copy_preserves_exact_pixels()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var src = new byte[4 * 4];
            for (int i = 0; i < src.Length; i++) src[i] = (byte)(i + 17);

            using (var commands = Device.BeginCommands())
            {
                commands.UploadTexture(tex, new PixelRect(0, 0, 4, 4), src, 4);
                // 重叠区域自拷贝：(0,0,4,4) -> (2,1)
                commands.CopyTexture(tex, new PixelRect(0, 0, 4, 4), tex, 2, 1);
                commands.Submit().Wait();
            }

            var copied = Read(tex, new PixelRect(2, 1, 4, 4));
            Assert.Equal(src, copied);
        }
    }

    [VulkanFact]
    public void Coalesced_non_overlapping_and_overlapping_uploads_preserve_order()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var atlas = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var tileA = new byte[] { 10, 11, 12, 13 };
            var tileB = new byte[] { 20, 21, 22, 23 };
            var tileC = new byte[] { 99, 98, 97, 96 };

            using (var commands = Device.BeginCommands())
            {
                // 非重叠上传（合并消除冗余 TRANSFER 屏障）
                commands.UploadTexture(atlas, new PixelRect(0, 0, 2, 2), tileA, 2);
                commands.UploadTexture(atlas, new PixelRect(4, 0, 2, 2), tileB, 2);
                // 与 tileA 重叠上传（必须插入 WAW 屏障并覆盖旧值）
                commands.UploadTexture(atlas, new PixelRect(0, 0, 2, 2), tileC, 2);
                commands.Submit().Wait();
            }

            Assert.Equal(tileC, Read(atlas, new PixelRect(0, 0, 2, 2)));
            Assert.Equal(tileB, Read(atlas, new PixelRect(4, 0, 2, 2)));
        }
    }

    [VulkanFact]
    public void Unsubmitted_command_list_dispose_rolls_back_texture_layout()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));

            // 录制但不提交即释放
            using (var aborted = Device.BeginCommands())
            {
                var pass = aborted.BeginRenderPass(new GpuRenderPassDesc(tex, GpuLoadAction.Clear, new Color(1, 0, 0, 1)));
                pass.End();
            }

            // 后续正常提交应仍能正确清屏并回读
            using (var commands = Device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(tex, GpuLoadAction.Clear, new Color(0, 1, 0, 1))).End();
                commands.Submit().Wait();
            }

            var pixels = Read(tex, new PixelRect(0, 0, 2, 2));
            Assert.Equal(0, pixels[0]);
            Assert.Equal(255, pixels[1]);
            Assert.Equal(0, pixels[2]);
            Assert.Equal(255, pixels[3]);
        }
    }

    [VulkanFact]
    public void Readback_pool_reuses_buffers_accurately_across_many_frames()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(8, 8, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            for (int i = 0; i < 16; i++)
            {
                byte expectedR = (byte)(i * 15);
                using (var commands = Device.BeginCommands())
                {
                    commands.BeginRenderPass(new GpuRenderPassDesc(tex, GpuLoadAction.Clear, new Color(expectedR / 255f, 0.5f, 0.25f, 1f))).End();
                    commands.Submit().Wait();
                }
                var pixels = Read(tex, new PixelRect(0, 0, 8, 8));
                Near(expectedR, pixels[0]);
                Near(128, pixels[1]);
                Near(64, pixels[2]);
                Assert.Equal(255, pixels[3]);
            }
        }
    }

    [VulkanFact]
    public void Upload_and_copy_validate_out_of_bounds_regions()
    {
        lock (VulkanTestSupport.Lock)
        {
            using var tex = Device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var commands = Device.BeginCommands();
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                commands.UploadTexture(tex, new PixelRect(2, 2, 4, 2), new byte[8], 4));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                commands.CopyTexture(tex, new PixelRect(0, 0, 4, 4), tex, 2, 0));
        }
    }
}
