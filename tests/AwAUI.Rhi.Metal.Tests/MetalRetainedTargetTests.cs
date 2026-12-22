using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Tests.Shared;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>Metal 上跨帧复用背景模糊与大阴影（见 <see cref="RetainedTargetScenarios"/>）。</summary>
public class MetalRetainedTargetTests
{
    [MetalFact]
    public void Static_page_reuses_the_blur()
    {
        lock (MetalTestSupport.Lock) RetainedTargetScenarios.Static_page_reuses_the_blur(MetalTestSupport.Backend.Device);
    }

    [MetalFact]
    public void Any_change_behind_the_glass_is_picked_up()
    {
        lock (MetalTestSupport.Lock) RetainedTargetScenarios.Any_change_behind_the_glass_is_picked_up(MetalTestSupport.Backend.Device);
    }

    [MetalFact]
    public void Trimmed_memory_renders_again()
    {
        lock (MetalTestSupport.Lock) RetainedTargetScenarios.Trimmed_memory_renders_again(MetalTestSupport.Backend.Device);
    }

    [MetalFact]
    public void Large_shadow_is_rendered_once()
    {
        lock (MetalTestSupport.Lock) RetainedTargetScenarios.Large_shadow_is_rendered_once(MetalTestSupport.Backend.Device);
    }

    [MetalFact]
    public void Animated_shadow_does_not_fill_the_atlas()
    {
        lock (MetalTestSupport.Lock) RetainedTargetScenarios.Animated_shadow_does_not_fill_the_atlas(MetalTestSupport.Backend.Device);
    }

    static DisplayList Glass(Brush behind)
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 300, 200), new Paint(behind));
        dc.DrawBackdrop(new RoundRect(new Rect(60, 60, 180, 60), 20), new Filter(FilterOperation.Blur(12)), 1f);
        return dc.Finish();
    }

    static LinearGradientBrush Gradient(byte seed) => new(new Point(0, 0), new Point(300, 0),
        [new GradientStop(0, Color.FromRgb(seed, 10, 20)), new GradientStop(1, Color.FromRgb(20, seed, 200))]);

    [MetalFact]
    public void Commands_that_were_never_submitted_do_not_populate_the_cache()
    {
        lock (MetalTestSupport.Lock)
        {
            var device = MetalTestSupport.Backend.Device;
            using var backend = new GpuRenderBackend(device, ownsDevice: false);
            using var target = backend.CreateOffscreenTarget(new PixelSize(300, 200), 1);
            var texture = device.CreateTexture(new AwAUI.Render.Rhi.GpuTextureDesc(300, 200, AwAUI.Render.Rhi.GpuTextureFormat.Rgba8Unorm,
                AwAUI.Render.Rhi.GpuTextureUsage.RenderTarget | AwAUI.Render.Rhi.GpuTextureUsage.Sampled));
            var list = Glass(Gradient(1));
            using (var commands = device.BeginCommands())
                backend.RenderFrame(commands, list, texture, 1, new PixelRect(0, 0, 300, 200), Color.White);
            target.Render(list, new RenderOptions(Color.White));
            Assert.Equal(0, backend.Statistics.RetainedBackdropHits);
            Assert.Equal(2, backend.Statistics.RetainedBackdropRenders);
            target.Render(list, new RenderOptions(Color.White));
            Assert.Equal(1, backend.Statistics.RetainedBackdropHits);
            texture.Dispose();
        }
    }

    [MetalFact]
    public void A_recycled_gradient_row_is_not_mistaken_for_the_old_gradient()
    {
        lock (MetalTestSupport.Lock)
        {
            using var backend = new GpuRenderBackend(MetalTestSupport.Backend.Device, ownsDevice: false);
            using var target = backend.CreateOffscreenTarget(new PixelSize(300, 200), 1);
            // 一页 256 行，每帧一个新渐变：行号循环使用，绘制参数完全相同，只有查找表内容不同
            for (int frame = 0; frame < 520; frame++)
                target.Render(Glass(Gradient2(frame)), new RenderOptions(Color.White));
            Assert.Equal(0, backend.Statistics.RetainedBackdropHits);
            Assert.Equal(520, backend.Statistics.RetainedBackdropRenders);
            Assert.Equal(1, backend.Statistics.RetainedBackdrops);
        }

        static LinearGradientBrush Gradient2(int i) => new(new Point(0, 0), new Point(300, 0),
            [new GradientStop(0, Color.FromRgb((byte)i, (byte)(i >> 8), 20)), new GradientStop(1, Color.FromRgb(20, 90, 200))]);
    }
}
