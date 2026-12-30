using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.RenderTests;
using AwAUI.Rhi.Metal.Interop;

namespace AwAUI.Rhi.Metal.Tests;

public sealed class MetalSolidFrameTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    [InlineData("0", true, false)]
    [InlineData("1", false, true)]
    [InlineData("invalid", false, false)]
    public void Explicit_environment_overrides_the_runtime_option(string? value, bool enabled, bool expected) =>
        Assert.Equal(expected, MetalDevice.ResolveComputeSolid(value, enabled));

    [Fact]
    public void Invalid_bounds_and_large_batches_decline_before_dispatch()
    {
        uint[] tiles = [];
        var q = new GpuQuadInstance[MetalCommandList.MaxSolidInstances + 1];
        Assert.Equal(0, MetalCommandList.BuildTiles(ref tiles, q, 0, 1, 1));
        Assert.Empty(tiles);
        foreach (float x in new[] { -1f, 17f, float.NaN, float.PositiveInfinity })
        {
            q[0].Bounds = new Vector4(x, 0, 16, 16);
            Assert.Equal(0, MetalCommandList.BuildTiles(ref tiles, q.AsSpan(0, 1), 0, 1, 1));
        }
        Assert.Equal(0, MetalCommandList.BuildTiles(ref tiles, [], 0, 256, 256));
    }

    [MetalFact]
    public void Writable_drawable_is_enabled_only_on_the_first_compatible_batch()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64) return;
        using var backend = new GpuRenderBackend(MetalDevice.Create(null, true));
        var device = (MetalDevice)backend.Device;
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            var swapchain = device.CreateSwapchain(layer, new PixelSize(6016, 3384));
            using var target = backend.CreateRenderTarget(swapchain, 1);
            var surface = (ISolidFrameSurface)swapchain;
            // 在 nextDrawable 之前检查，避免为了验证尺寸上限而分配整张 6K 纹理。
            Assert.Equal(0, surface.PendingSolidInstanceLimit);
            target.Resize(new PixelSize(4081, 4096), 1); // 向上取整后恰好 65536 个块头
            Assert.Equal(0, surface.PendingSolidInstanceLimit);
            target.Resize(new PixelSize(4080, 4096), 1);
            Assert.Equal(MetalCommandList.MaxSolidInstances, surface.PendingSolidInstanceLimit);
            target.Resize(new PixelSize(320, 200), 1);
            Assert.True(IsFramebufferOnly());

            var dc = new DrawingContext();
            GpuScenes.GradientSpreads(dc);
            var gradient = dc.Finish();
            target.Render(gradient, new RenderOptions(Color.White));
            Assert.True(IsFramebufferOnly());

            dc = new DrawingContext();
            for (int i = 0; i <= MetalCommandList.MaxSolidInstances; i++)
                dc.FillRect(new Rect(i % 319, i / 319, 1, 1), Color.Black);
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            Assert.True(IsFramebufferOnly());

            dc = new DrawingContext();
            dc.FillRect(new Rect(1, 2, 10, 10), Color.Black);
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            Assert.False(IsFramebufferOnly());
            target.Render(gradient, new RenderOptions(Color.White));
            Assert.False(IsFramebufferOnly());
            target.WaitForGpu();
        }
        finally { ObjC.Release(layer); }

        bool IsFramebufferOnly() => ObjC.SendByte(layer, ObjC.Sel("framebufferOnly")) != 0;
    }

    [MetalTheory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void Overlapping_quads_limit_gpu_work_per_tile(int count, bool compute)
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64) return;
        var dc = new DrawingContext();
        for (int i = 0; i < count; i++)
            dc.FillRect(new Rect(0, 0, 32, 16), Color.FromRgba((byte)i, 17, (byte)(255 - i), 24));
        Compare(dc.Finish(), 1, compute);
    }

    [MetalFact]
    public void Batches_above_the_upload_limit_take_the_raster_path()
    {
        var dc = new DrawingContext();
        for (int i = 0; i <= MetalCommandList.MaxSolidInstances; i++)
            dc.FillRect(new Rect(i % 319, i / 319, 1, 1), Color.Black);
        Compare(dc.Finish(), 1, expectCompute: false);
    }

    [Fact]
    public void Tiles_preserve_order_clip_edges_and_reset_the_reused_prefix()
    {
        uint[] tiles = [];
        GpuQuadInstance[] quads = [
            new() { Bounds = new(0, 0, 32, 32) },
            new() { Bounds = new(8, 2, 17, 16) },
            new() { Bounds = new(16, 16, 32, 32) },
            new() { Bounds = new(2, 2, 13, 17) },
        ];
        Assert.Equal(13, MetalCommandList.BuildTiles(ref tiles, quads, 0, 2, 2));
        Assert.Equal([0, 1, 3], Read(0));
        Assert.Equal([0, 1], Read(1));
        Assert.Equal([0, 3], Read(2));
        Assert.Equal([0, 2], Read(3));
        Assert.Equal(5, MetalCommandList.BuildTiles(ref tiles, quads.AsSpan(0, 3), 2, 2, 2));
        Assert.Empty(Read(0));
        Assert.Equal([2], Read(3));

        int[] Read(int tile)
        {
            List<int> indices = [];
            for (uint node = tiles[tile] & 65535; node != 0; node = tiles[node] & 65535)
                indices.Add((int)(tiles[node] >> 16));
            return indices.ToArray();
        }
    }

    [Fact]
    public void Dense_tiles_decline_before_a_chain_index_wraps()
    {
        uint[] tiles = [];
        var quads = new GpuQuadInstance[16];
        for (int i = 0; i < quads.Length; i++) quads[i].Bounds = new Vector4(0, 0, 1024, 1024);
        Assert.Equal(65536, MetalCommandList.BuildTiles(ref tiles, quads.AsSpan(0, 15), 0, 64, 64));
        Assert.Equal(0, MetalCommandList.BuildTiles(ref tiles, quads, 0, 64, 64));
    }

    [MetalTheory]
    [InlineData(1.0, false)]
    [InlineData(1.25, false)]
    [InlineData(2.0, true)]
    public void Tiled_glyphs_and_translucent_round_rects_match_the_render_pipeline(double scale, bool background)
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64) return;
        var dc = new DrawingContext();
        if (background) dc.FillRect(new Rect(-2, -2, 330, 212), Color.White);
        var run = TextScenes.Run("Overlapping 0123", 13);
        for (int i = 0; i < 10; i++)
        {
            float y = i * 21.5f - 3;
            dc.FillRoundRect(new RoundRect(new Rect(1.5f, y, 155.25f, 20.3f), 5.4f), Color.FromRgba(226, 181, 102, 159));
            dc.FillRect(new Rect(21.25f, y + 0.5f, 284.5f, 14.6f), Color.FromRgba(16, 130, 71, 131));
            dc.DrawGlyphRun(run, new Point(3.25f, y + 14.5f), Color.Black);
            dc.DrawGlyphRun(run, new Point(232.75f, y + 14.5f), Color.FromRgba(104, 89, 233, 157));
        }
        Compare(dc.Finish(), scale, expectCompute: true);
    }

    [MetalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tiled_translucent_custom_draws_clamp_fragment_output_before_blending(bool opaquePrefix)
    {
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64) return;
        using var dc = new DrawingContext();
        if (opaquePrefix) dc.FillRect(new Rect(0, 0, 321, 201), Color.White);
        // 自绘颜色可能越界。BGRA8Unorm 在覆盖率相乘后、与目标混合前钳制片元输出。
        dc.FillRect(new Rect(2, 2, 30, 16), new Color(-0.25f, 0, 0.5f, 0.5f));
        dc.FillRoundRect(new RoundRect(new Rect(16.25f, 6.5f, 34, 21), 4.25f), new Color(1.5f, 0.6f, -0.5f, 0.75f));
        Compare(dc.Finish(), 1, expectCompute: true);
    }

    [MetalFact]
    public void Complex_gradient_falls_back_without_changing_a_pixel()
    {
        var dc = new DrawingContext();
        GpuScenes.GradientSpreads(dc);
        Compare(dc.Finish(), 1, expectCompute: false);
    }

    static void Compare(DisplayList content, double scale, bool expectCompute)
    {
        using var first = Render(content, scale, false, out var baseline);
        using var second = Render(content, scale, true, out var candidate);
        Assert.Equal(baseline.Instances, candidate.Instances);
        Assert.Equal(baseline.DrawCalls, candidate.DrawCalls);
        // 只有计算管线同时上传索引，防止永远回退仍通过像素测试。
        Assert.Equal(expectCompute, candidate.UploadBytes > baseline.UploadBytes);
        var diff = ImageDiff.Compare(first, second);
        Assert.True(diff.MaxDiff <= (expectCompute ? 1 : 0), diff.ToString());
    }

    static Bitmap Render(DisplayList content, double scale, bool compute, out GpuFrameStats stats)
    {
        using var backend = new GpuRenderBackend(MetalDevice.Create(null, compute));
        var device = (MetalDevice)backend.Device;
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            var size = new PixelSize((int)(321 * scale), (int)(201 * scale));
            var swapchain = device.CreateSwapchain(layer, size);
            swapchain.CapturePresentedFrames = true;
            using var target = backend.CreateRenderTarget(swapchain, scale);
            var options = new RenderOptions(Color.FromRgba(127, 53, 119, 98));
            target.Render(content, options);
            target.Render(content, options);
            target.WaitForGpu();
            stats = target.LastFrameStats!;
            return swapchain.ReadPresentedFrame()!;
        }
        finally { ObjC.Release(layer); }
    }
}
