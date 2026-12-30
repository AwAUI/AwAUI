using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>
/// 直接渲染到窗口默认帧缓冲（FBO 0，原点在左下）的结果必须与离屏目标逐像素一致，
/// 包括同一帧先画离屏图层、以及窗口高度变化之后（#193、#226、#227）。
/// pbuffer 也是默认帧缓冲，因此不需要真实窗口。
/// </summary>
public class GlesWindowFramebufferTests
{
    static readonly Color s_background = new(0.1f, 0.3f, 0.9f);

    [GlesTheory]
    [InlineData("plain")]
    [InlineData("opacity")]
    [InlineData("filter")]
    [InlineData("blend")]
    [InlineData("perspective")]
    public void Window_framebuffer_matches_an_offscreen_target(string scene)
    {
        GlesTestSupport.Run(() =>
        {
            var size = new PixelSize(160, 120);
            var content = Build(scene, size);
            var expected = RenderOffscreen(content, size);
            AssertSame(expected, RenderToWindow(content, size), size, scene);
        });
    }

    [GlesTheory]
    [InlineData("plain")]
    [InlineData("opacity")]
    [InlineData("perspective")]
    public void Window_framebuffer_stays_correct_after_the_height_changes(string scene)
    {
        GlesTestSupport.Run(() =>
        {
            // 中间没有离屏目标：只有窗口高度在变
            var sizes = new[] { new PixelSize(160, 120), new PixelSize(160, 200), new PixelSize(160, 90) };
            var actual = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
            {
                var content = Build(scene, sizes[i]);
                actual[i] = RenderToWindow(content, sizes[i]);
            }
            for (int i = 0; i < sizes.Length; i++)
            {
                var content = Build(scene, sizes[i]);
                AssertSame(RenderOffscreen(content, sizes[i]), actual[i], sizes[i], scene + " " + sizes[i].Height);
            }
        });
    }

    [GlesFact]
    public void Issue318_pbuffer_blit_with_oversized_egl_query_recovers_all_rows_when_presentation_region_is_set()
    {
        GlesTestSupport.Run(() =>
        {
            var device = (GlesDevice)GlesTestSupport.Backend.Device;
            var actualSize = new PixelSize(256, 144);
            var inflatedQuery = new PixelSize(256, 256);
            var content = Build("plain", actualSize);

            using var offscreen = (GlesTexture)device.CreateTexture(new GpuTextureDesc(
                actualSize.Width, actualSize.Height, GpuTextureFormat.Rgba8Unorm,
                GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            var expected = Render(content, offscreen, actualSize);

            var surface = device.Egl.CreatePbufferSurface(device.EglDisplay, device.Config,
                EglConfigAttributes.BuildPbufferSurface(actualSize.Width, actualSize.Height));
            Assert.NotEqual(IntPtr.Zero, surface);
            try
            {
                device.MakeWindowCurrent(surface);
                var region = new SurfacePresentationRegion(new PixelRect(0, 0, actualSize.Width, actualSize.Height), SurfaceOrigin.BottomLeft, clampToSurface: true);
                using var commands = (GlesCommandList)device.BeginCommands();
                var info = commands.BlitTextureToDefaultFramebuffer(offscreen, inflatedQuery, region, capture: true, out var readback);
                commands.Submit().Wait();
                using (readback)
                {
                    Assert.NotNull(readback);
                    Assert.Equal(actualSize, readback!.Size);
                    Assert.Equal(new PixelRect(0, 0, 256, 144), info.PresentationRect);
                    Assert.Equal((0, 144, 256, 0), (info.BlitDestinationX0, info.BlitDestinationY0, info.BlitDestinationX1, info.BlitDestinationY1));
                    var actual = new byte[actualSize.Width * actualSize.Height * 4];
                    readback.CopyTo(actual, actualSize.Width * 4);
                    AssertSame(expected, actual, actualSize, "issue318-pbuffer");
                }
            }
            finally
            {
                device.DetachSurfaceIfCurrent(surface);
                device.Egl.DestroySurface(device.EglDisplay, surface);
            }
        });
    }

    /// <summary>上下不对称的内容：矩形、圆角矩形与一个隔离图层，都偏向上半部分。</summary>
    static DisplayList Build(string scene, PixelSize size)
    {
        using var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, size.Width, size.Height), s_background);
        dc.FillRect(new Rect(8, 6, 40, 14), new Color(1, 0, 1));
        dc.FillRoundRect(new RoundRect(new Rect(60, 10, 80, 24), 6), new Color(0, 1, 0));
        var bounds = new Rect(20, 40, 100, 30);
        switch (scene)
        {
            case "opacity": dc.PushLayer(new LayerOptions(0.5f, BlendMode.SrcOver, bounds)); break;
            case "filter": dc.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, bounds, new Filter(new FilterOperation[] { FilterOperation.Blur(2f) }))); break;
            case "blend": dc.PushLayer(new LayerOptions(1f, BlendMode.Difference, bounds)); break;
            case "perspective":
                var projection = Matrix4x4.CreateTranslation(-70, -55, 0) * Matrix4x4.CreateRotationX(0.6f) * Matrix4x4.CreateRotationY(0.4f);
                var perspective = Matrix4x4.Identity;
                perspective.M34 = -1f / 200f;
                dc.PushPerspectiveLayer(projection * perspective * Matrix4x4.CreateTranslation(70, 55, 0), new LayerOptions(1f, BlendMode.SrcOver, bounds));
                break;
        }
        dc.FillRect(new Rect(20, 40, 100, 30), new Color(1, 1, 1));
        dc.FillRect(new Rect(24, 42, 30, 8), new Color(1, 0, 0));
        dc.FillRoundRect(new RoundRect(new Rect(70, 44, 40, 10), 4), new Color(0, 0, 0));
        if (scene != "plain") dc.PopLayer();
        return dc.Finish();
    }

    static byte[] RenderOffscreen(DisplayList content, PixelSize size)
    {
        using var texture = GlesTestSupport.Backend.Device.CreateTexture(new GpuTextureDesc(size.Width, size.Height,
            GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        return Render(content, texture, size);
    }

    static byte[] RenderToWindow(DisplayList content, PixelSize size)
    {
        var device = (GlesDevice)GlesTestSupport.Backend.Device;
        var surface = device.Egl.CreatePbufferSurface(device.EglDisplay, device.Config,
            EglConfigAttributes.BuildPbufferSurface(size.Width, size.Height));
        Assert.NotEqual(IntPtr.Zero, surface);
        try
        {
            using var window = GlesTexture.CreateDefaultFramebuffer(device, surface, size.Width, size.Height, GpuTextureFormat.Rgba8Unorm);
            device.MakeWindowCurrent(surface);
            return Render(content, window, size);
        }
        finally
        {
            device.DetachSurfaceIfCurrent(surface);
            device.Egl.DestroySurface(device.EglDisplay, surface);
        }
    }

    static byte[] Render(DisplayList content, GpuTexture target, PixelSize size)
    {
        var full = new PixelRect(0, 0, size.Width, size.Height);
        var pixels = new byte[size.Width * size.Height * 4];
        using var commands = GlesTestSupport.Backend.Device.BeginCommands();
        GlesTestSupport.Backend.RenderFrame(commands, content, target, 1, full, s_background);
        using var readback = commands.ReadTexture(target, full);
        commands.Submit().Wait();
        readback.CopyTo(pixels, size.Width * 4);
        return pixels;
    }

    static void AssertSame(byte[] expected, byte[] actual, PixelSize size, string scene)
    {
        int different = 0;
        string first = "";
        for (int i = 0; i < expected.Length; i += 4)
        {
            bool same = true;
            for (int c = 0; c < 4; c++) same &= Math.Abs(expected[i + c] - actual[i + c]) <= 2;
            if (same) continue;
            if (different++ == 0)
                first = $"({i / 4 % size.Width},{i / 4 / size.Width}) expected {expected[i]},{expected[i + 1]},{expected[i + 2]} got {actual[i]},{actual[i + 1]},{actual[i + 2]}";
        }
        Assert.True(different == 0, $"{scene}: {different} pixels differ from the offscreen target; first {first}");
    }
}
