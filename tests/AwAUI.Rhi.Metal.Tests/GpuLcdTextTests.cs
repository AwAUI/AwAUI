using System;
using System.Linq;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Raster;
using AwAUI.RenderTests;
using AwAUI.Rhi.Metal.Interop;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>GPU 双源混合 LCD 子像素抗锯齿（#42）端到端测试：在真实 Metal GPU 上对比软件 LCD 参考实现。</summary>
public sealed class GpuLcdTextTests
{
    static readonly PixelSize s_size = new(160, 48);
    static readonly GlyphRun s_run = TextScenes.Run("Hamburg 0123", 13);
    static readonly Point s_origin = new(6.25f, 24);

    [MetalTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gpu_lcd_rgb_and_bgr_match_software_lcd_and_reverse_subpixels(bool inline)
    {
        var list = Record(dc =>
        {
            if (inline)
            {
                dc.DrawHorizontalGlyphRun(s_run.Face, s_run.Size, s_run.Glyphs,
                    s_run.Positions.ToArray().Select(p => p.X).ToArray(), s_run.Bounds, s_origin, Color.Black);
            }
            else
            {
                dc.DrawGlyphRun(s_run, s_origin, Color.Black);
            }
        });

        var swRgb = RenderSoftware(list, LcdPixelGeometry.Rgb, Color.White);
        var swBgr = RenderSoftware(list, LcdPixelGeometry.Bgr, Color.White);
        var gpuGray = RenderGpu(list, LcdPixelGeometry.Unknown, Color.White);
        var gpuRgb = RenderGpu(list, LcdPixelGeometry.Rgb, Color.White);
        var gpuBgr = RenderGpu(list, LcdPixelGeometry.Bgr, Color.White);

        Assert.False(HasColorFringes(gpuGray));
        Assert.True(HasColorFringes(gpuRgb));
        Assert.True(HasColorFringes(gpuBgr));

        for (int i = 0; i < gpuRgb.Length; i += 4)
        {
            Assert.Equal(gpuRgb[i], gpuBgr[i + 2]);
            Assert.Equal(gpuRgb[i + 1], gpuBgr[i + 1]);
            Assert.Equal(gpuRgb[i + 2], gpuBgr[i]);
            Assert.Equal(255, gpuRgb[i + 3]);
            Assert.Equal(255, gpuBgr[i + 3]);
        }

        AssertWithinTolerance(swRgb, gpuRgb, maxChannelDiff: 1);
        AssertWithinTolerance(swBgr, gpuBgr, maxChannelDiff: 1);
    }

    [MetalFact]
    public void Gpu_lcd_supports_colored_text_and_analytic_rounded_clip()
    {
        var textColor = Color.FromRgb(22, 64, 158);
        var bgColor = Color.FromRgb(245, 242, 232);
        var plainList = Record(dc => dc.DrawGlyphRun(s_run, s_origin, textColor));
        var swRgb = RenderSoftware(plainList, LcdPixelGeometry.Rgb, bgColor);
        var gpuPlainRgb = RenderGpu(plainList, LcdPixelGeometry.Rgb, bgColor);
        Assert.True(HasColorFringes(gpuPlainRgb));
        AssertWithinTolerance(swRgb, gpuPlainRgb, maxChannelDiff: 1);

        // 圆角解析裁剪内仍可走 GPU LCD 双源混合，且裁剪外的像素保持背景色。
        var clippedList = Record(dc =>
        {
            dc.Save();
            dc.ClipRoundRect(new RoundRect(new Rect(4, 4, 152, 40), 8));
            dc.DrawGlyphRun(s_run, s_origin, textColor);
            dc.Restore();
        });
        var gpuClippedRgb = RenderGpu(clippedList, LcdPixelGeometry.Rgb, bgColor);
        Assert.True(HasColorFringes(gpuClippedRgb));
        // 内部安全区域（远离圆角边界）与未裁剪 GPU LCD 逐像素一致。
        for (int y = 12; y < 36; y++)
        {
            int start = (y * s_size.Width + 12) * 4;
            Assert.True(gpuPlainRgb.AsSpan(start, 136 * 4).SequenceEqual(gpuClippedRgb.AsSpan(start, 136 * 4)));
        }
        // 左上圆角外角像素保持背景色。
        Assert.Equal(245, gpuClippedRgb[0]);
        Assert.Equal(242, gpuClippedRgb[1]);
        Assert.Equal(232, gpuClippedRgb[2]);
        Assert.Equal(255, gpuClippedRgb[3]);
    }

    [MetalTheory]
    [InlineData("bold")]
    [InlineData("rounded")]
    [InlineData("nested")]
    [InlineData("path")]
    public void Gpu_lcd_bold_and_clipped_text_match_software(string scenario)
    {
        var textColor = Color.FromRgb(22, 64, 158);
        var list = Record(dc =>
        {
            var run = s_run;
            switch (scenario)
            {
                case "bold": run = TextScenes.Run("Hamburg 0123", 13, GlyphRunFlags.SyntheticBold); break;
                case "rounded": dc.ClipRoundRect(new RoundRect(new Rect(7, 12, 80, 15), 7)); break;
                case "nested":
                    dc.ClipRoundRect(new RoundRect(new Rect(7, 12, 90, 15), 7));
                    dc.ClipRoundRect(new RoundRect(new Rect(12, 10, 72, 16), 7));
                    break;
                default:
                    var path = new PathBuilder();
                    path.MoveTo(new Point(8, 26));
                    path.LineTo(new Point(40, 8));
                    path.LineTo(new Point(96, 27));
                    path.Close();
                    dc.ClipPath(path.ToPath());
                    break;
            }
            dc.DrawGlyphRun(run, s_origin, textColor);
        });
        foreach (var geometry in new[] { LcdPixelGeometry.Rgb, LcdPixelGeometry.Bgr })
        {
            var gray = RenderGpu(list, LcdPixelGeometry.Unknown, Color.White);
            var gpu = RenderGpu(list, geometry, Color.White);
            Assert.NotEqual(gray, gpu);
            // 解析圆角用 SDF，软件用面积覆盖率，圆角边缘像素允许有差异；蒙版裁剪两边数据相同。
            AssertWithinTolerance(RenderSoftware(list, geometry, Color.White), gpu, maxChannelDiff: scenario == "rounded" ? 24 : 2);
        }
    }

    [MetalFact]
    public void Gpu_lcd_transparent_clear_and_opacity_layer_fall_back_to_grayscale()
    {
        var transparentList = Record(dc =>
        {
            dc.FillRect(new Rect(0, 0, s_size.Width, s_size.Height), Color.White);
            dc.DrawGlyphRun(s_run, s_origin, Color.Black);
        });
        var gpuGray = RenderGpu(transparentList, LcdPixelGeometry.Unknown, Color.Transparent);
        var gpuTransparentRgb = RenderGpu(transparentList, LcdPixelGeometry.Rgb, Color.Transparent);
        Assert.False(HasColorFringes(gpuTransparentRgb));
        Assert.Equal(gpuGray, gpuTransparentRgb);

        var layerList = Record(dc =>
        {
            dc.PushLayer(new LayerOptions(0.9f));
            dc.DrawGlyphRun(s_run, s_origin, Color.Black);
            dc.PopLayer();
        });
        var gpuLayerGray = RenderGpu(layerList, LcdPixelGeometry.Unknown, Color.White);
        var gpuLayerRgb = RenderGpu(layerList, LcdPixelGeometry.Rgb, Color.White);
        Assert.False(HasColorFringes(gpuLayerRgb));
        Assert.Equal(gpuLayerGray, gpuLayerRgb);
    }

    [MetalFact]
    public void Gpu_lcd_nonopaque_region_falls_back_to_grayscale_while_opaque_area_stays_lcd()
    {
        const int boundary = 36;
        var list = Record(dc =>
        {
            dc.FillRect(new Rect(0, 0, boundary, s_size.Height), new Paint(Color.Transparent, BlendMode.Src));
            dc.DrawGlyphRun(s_run, s_origin, Color.Black);
        });

        var gpuGray = RenderGpu(list, LcdPixelGeometry.Unknown, Color.White);
        var gpuRgb = RenderGpu(list, LcdPixelGeometry.Rgb, Color.White);

        // 左侧被 Src 挖空透明的区域回退到灰度 A8 路径，不产生彩边；右侧不透明区域正常启用 LCD。
        for (int y = 0; y < s_size.Height; y++)
        {
            int start = y * s_size.Width * 4;
            Assert.True(gpuGray.AsSpan(start, boundary * 4).SequenceEqual(gpuRgb.AsSpan(start, boundary * 4)));
        }
        bool rightHasFringes = false;
        for (int y = 0; y < s_size.Height && !rightHasFringes; y++)
        {
            for (int x = boundary + 16; x < s_size.Width; x++)
            {
                int idx = (y * s_size.Width + x) * 4;
                if (gpuRgb[idx] != gpuRgb[idx + 1] || gpuRgb[idx + 1] != gpuRgb[idx + 2])
                {
                    rightHasFringes = true;
                    break;
                }
            }
        }
        Assert.True(rightHasFringes);
    }

    [MetalFact]
    public void Gpu_lcd_exposes_subpixel_capability_and_survives_trim()
    {
        lock (MetalTestSupport.Lock)
        {
            var backend = MetalTestSupport.Backend;
            Assert.True((backend.Capabilities & BackendCapabilities.SubpixelText) != 0);

            var list = Record(dc => dc.DrawGlyphRun(s_run, s_origin, Color.Black));
            var before = RenderGpuLocked(backend, list, LcdPixelGeometry.Rgb, Color.White, out var stats);
            Assert.True(HasColorFringes(before));
            Assert.Equal(1, stats.DrawCalls);

            backend.TrimMemory(aggressive: true);
            var after = RenderGpuLocked(backend, list, LcdPixelGeometry.Rgb, Color.White, out _);
            Assert.Equal(before, after);
        }
    }

    [MetalTheory]
    [InlineData(LcdPixelGeometry.Rgb)]
    [InlineData(LcdPixelGeometry.Bgr)]
    public void Window_target_uses_the_lcd_geometry_of_its_surface(LcdPixelGeometry geometry)
    {
        using var backend = MetalRenderer.TryCreate()!;
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            var surface = new LcdLayerSurface(layer) { LcdPixelGeometry = geometry };
            backend.CapturePresentedFrames = true;
            using var target = backend.CreateRenderTarget(surface);
            var list = Record(dc => dc.DrawGlyphRun(s_run, s_origin, Color.Black));

            // 呈现到窗口的像素与截图回读都要跟随表面报告的子像素排列。
            target.Render(list, new RenderOptions(Color.White));
            var expected = RenderSoftware(list, geometry, Color.White);
            Assert.True(HasColorFringes(expected));
            AssertWithinTolerance(expected, Presented(backend), maxChannelDiff: 1);
            AssertWithinTolerance(expected, ReadBack(target), maxChannelDiff: 1);

            // 窗口移到不适合 LCD 的显示器后，同一个目标改回灰度。
            surface.LcdPixelGeometry = LcdPixelGeometry.Unknown;
            target.Render(list, new RenderOptions(Color.White));
            Assert.False(HasColorFringes(Presented(backend)));
            Assert.False(HasColorFringes(ReadBack(target)));
        }
        finally
        {
            ObjC.Release(layer);
        }
    }

    [MetalFact]
    public void Gpu_lcd_partial_redraw_matches_a_full_redraw()
    {
        // D3D11 滚动时只重画新露出的条带：条带里的文字必须与搬移过来的旧像素一样使用 LCD。
        lock (MetalTestSupport.Lock)
        {
            var backend = MetalTestSupport.Backend;
            var list = Record(dc => dc.DrawGlyphRun(s_run, s_origin, Color.Black));
            var expected = RenderGpuLocked(backend, list, LcdPixelGeometry.Rgb, Color.White, out _);
            Assert.True(HasColorFringes(expected));

            using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(s_size, 1);
            target.LcdPixelGeometry = LcdPixelGeometry.Rgb;
            target.Render(DisplayList.Empty, new RenderOptions(Color.White));
            target.Render(list, new RenderOptions(Color.White, damage: new PixelRect(0, 0, 80, s_size.Height)));
            target.Render(list, new RenderOptions(Color.White, damage: new PixelRect(80, 0, 80, s_size.Height)));
            Assert.Equal(expected, ReadBack(target));
        }
    }

    [MetalFact]
    public void Gpu_lcd_partial_redraw_keeps_nonopaque_regions_grayscale()
    {
        lock (MetalTestSupport.Lock)
        {
            var backend = MetalTestSupport.Backend;
            var list = Record(dc =>
            {
                dc.FillRect(new Rect(0, 0, s_size.Width, s_size.Height), new Paint(Color.Transparent, BlendMode.Src));
                dc.DrawGlyphRun(s_run, s_origin, Color.Black);
            });
            var area = new PixelRect(0, 0, 80, s_size.Height);

            byte[] Partial(LcdPixelGeometry geometry, Color clear)
            {
                using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(s_size, 1);
                target.LcdPixelGeometry = geometry;
                target.Render(DisplayList.Empty, new RenderOptions(Color.White));
                target.Render(list, new RenderOptions(clear, damage: area));
                return ReadBack(target);
            }

            Assert.Equal(Partial(LcdPixelGeometry.Unknown, Color.White), Partial(LcdPixelGeometry.Rgb, Color.White));
            Assert.Equal(Partial(LcdPixelGeometry.Unknown, Color.Transparent), Partial(LcdPixelGeometry.Rgb, Color.Transparent));
        }
    }

    sealed class LcdLayerSurface(IntPtr layer) : NativeSurface, IMetalLayerSurface, ISoftwareLcdTextSurface
    {
        public IntPtr MetalLayer => layer;
        public LcdPixelGeometry LcdPixelGeometry { get; set; }
        public override PixelSize Size => s_size;
        public override double Scale => 1;
    }

    static byte[] Presented(MetalRenderBackend backend)
    {
        using var frame = backend.ReadPresentedFrame();
        Assert.NotNull(frame);
        return frame!.ToRgbaUnpremultiplied();
    }

    static byte[] ReadBack(RenderTarget target)
    {
        var pixels = new byte[s_size.Width * s_size.Height * 4];
        target.ReadPixels(new PixelRect(0, 0, s_size.Width, s_size.Height), pixels, PixelFormat.Rgba8888);
        return pixels;
    }

    static DisplayList Record(Action<DrawingContext> draw)
    {
        var dc = new DrawingContext();
        draw(dc);
        return dc.Finish();
    }

    static byte[] RenderSoftware(DisplayList list, LcdPixelGeometry geometry, Color clear)
    {
        using var bmp = new Bitmap(s_size, PixelFormat.Rgba8888);
        new RasterContext { MaxThreads = 1 }.Render(list, bmp, 1, new RenderOptions(clear), geometry);
        return bmp.ToRgbaUnpremultiplied();
    }

    static byte[] RenderGpu(DisplayList list, LcdPixelGeometry geometry, Color clear)
    {
        lock (MetalTestSupport.Lock)
        {
            return RenderGpuLocked(MetalTestSupport.Backend, list, geometry, clear, out _);
        }
    }

    static byte[] RenderGpuLocked(GpuRenderBackend backend, DisplayList list, LcdPixelGeometry geometry, Color clear, out GpuFrameStats stats)
    {
        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(s_size, 1);
        target.LcdPixelGeometry = geometry;
        target.Render(list, new RenderOptions(clear));
        stats = target.LastFrameStats!;
        var pixels = new byte[s_size.Width * s_size.Height * 4];
        target.ReadPixels(new PixelRect(0, 0, s_size.Width, s_size.Height), pixels, PixelFormat.Rgba8888);
        return pixels;
    }

    static bool HasColorFringes(byte[] pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] != pixels[i + 1] || pixels[i + 1] != pixels[i + 2]) return true;
        return false;
    }

    static void AssertWithinTolerance(byte[] expected, byte[] actual, int maxChannelDiff)
    {
        Assert.Equal(expected.Length, actual.Length);
        int worst = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int diff = Math.Abs(expected[i] - actual[i]);
            if (diff > worst) worst = diff;
        }
        Assert.True(worst <= maxChannelDiff, $"Max channel diff {worst} exceeded tolerance {maxChannelDiff}.");
    }
}
