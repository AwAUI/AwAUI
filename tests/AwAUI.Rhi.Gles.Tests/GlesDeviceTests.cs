using System;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>RHI 层面的 GLES 冒烟测试：清屏、上传、拷贝与固定管线。没有 EGL / ES3 时跳过。</summary>
public class GlesDeviceTests
{
    static void Near(int expected, int actual) => Assert.InRange(actual, expected - 1, expected + 1);

    static GpuDevice Device => GlesTestSupport.Backend.Device;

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

    [GlesFact]
    public void Device_reports_name_and_api()
    {
        lock (GlesTestSupport.Lock)
        {
            Assert.Equal("OpenGL ES", Device.Api);
            Assert.False(string.IsNullOrEmpty(Device.Name));
            Assert.True(Device.Capabilities.MaxTextureSize >= 2048);
            Assert.False(Device.Capabilities.SupportsGpuTimestamps);
        }
    }

    [GlesFact]
    public void Clear_pass_writes_premultiplied_color()
    {
        lock (GlesTestSupport.Lock)
        {
            using var texture = Device.CreateTexture(new GpuTextureDesc(8, 4, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using (var commands = Device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(1, 0.5f, 0, 0.5f))).End();
                commands.Submit().Wait();
            }
            var pixels = Read(texture, new PixelRect(0, 0, 8, 4));
            Near(128, pixels[0]);
            Near(64, pixels[1]);
            Assert.Equal(0, pixels[2]);
            Near(128, pixels[3]);
        }
    }

    [GlesFact]
    public void Upload_and_copy_round_trip()
    {
        lock (GlesTestSupport.Lock)
        {
            using var a = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            using var b = Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.R8Unorm,
                GpuTextureUsage.Sampled | GpuTextureUsage.RenderTarget));
            var data = new byte[5 * 3];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 10 + 1);
            using (var commands = Device.BeginCommands())
            {
                commands.UploadTexture(a, new PixelRect(2, 3, 4, 3), data, 5);   // 行距 5，宽 4
                commands.CopyTexture(a, new PixelRect(2, 3, 4, 3), b, 10, 11);
                commands.Submit().Wait();
            }
            var pixels = Read(b, new PixelRect(10, 11, 4, 3));
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 4; x++)
                    Assert.Equal(data[y * 5 + x], pixels[y * 4 + x]);
        }
    }

    [GlesFact]
    public void Quad_pipeline_draws_rect_coverage()
    {
        lock (GlesTestSupport.Lock)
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
                pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.PremultipliedOver);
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
            Near(128, Alpha(1, 2));   // 左边缘半像素
            Assert.Equal(255, Alpha(3, 3));
            Near(64, Alpha(3, 6));    // 下边缘 1/4 像素
            Near(32, Alpha(1, 6));    // 角：1/2 × 1/4
            Assert.Equal(0, Alpha(6, 3));
        }
    }

    [GlesFact]
    public void Device_loss_is_reported_once()
    {
        lock (GlesTestSupport.Lock)
        {
            var device = (GlesDevice)Device;
            int raised = 0;
            void OnLost() => raised++;
            device.DeviceLost += OnLost;
            try
            {
                device.SimulateDeviceLoss();
                device.SimulateDeviceLoss();
                Assert.Equal(1, raised);
                Assert.True(device.IsLost);
            }
            finally
            {
                device.DeviceLost -= OnLost;
            }
        }
    }
}
