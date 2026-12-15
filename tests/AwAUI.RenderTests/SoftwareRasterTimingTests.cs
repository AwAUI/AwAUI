using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.RenderTests;

public sealed class SoftwareRasterTimingTests
{
    [Fact]
    public void Reports_effective_areas_and_scroll_shift_before_the_framebuffer_is_released()
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var surface = new TimingSurface { LcdPixelGeometry = LcdPixelGeometry.Rgb };
        using var target = backend.CreateRenderTarget(surface);
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 80, 60), Color.Black);
        var list = dc.Finish();
        var left = new PixelRect(-4, 0, 10, 10);
        var right = new PixelRect(70, 50, 5, 8);
        var dirty = new PixelRect(0, 0, 75, 58);
        var shift = new FramebufferShift(new PixelRect(12, 10, 20, 20), 0, 1);
        var options = new RenderOptions(Color.White, dirty, shift, [left, right, left]);

        // Unknown -> RGB 强制全帧且取消位移，样本必须报告生效的选项而不是请求的选项。
        target.Render(list, options);
        var full = Assert.Single(surface.Timings);
        Assert.Equal(80L * 60, full.RasterAreaPixels);
        Assert.Equal(0, full.ShiftPixels);

        target.Render(list, options);
        var partial = surface.Timings[1];
        Assert.Equal(60 + 40, partial.RasterAreaPixels); // 去重和裁剪后的实际重放区域，不是 dirty 包围盒。
        Assert.Equal(20L * 20, partial.ShiftPixels);
        Assert.True(partial.RasterTicks >= 0 && partial.LockTicks >= 0);
        Assert.Equal(2, surface.Disposals);

        target.Render(list, new RenderOptions(Color.White, damage: new PixelRect(200, 200, 1, 1)));
        Assert.Equal(0, surface.Timings[2].RasterAreaPixels); // 空损伤不能沿用上一帧的统计。
        Assert.Equal(0, surface.Timings[2].ShiftPixels);

        Span<byte> pixel = stackalloc byte[4];
        target.ReadPixels(new PixelRect(0, 0, 1, 1), pixel, PixelFormat.Rgba8888);
        Assert.Equal(3, surface.Timings.Count); // 只读锁不应产生光栅样本。
        Assert.Equal(4, surface.Disposals);
    }

    sealed class TimingSurface : NativeSurface, IFramebufferSurface, ISoftwareLcdTextSurface, ISoftwareRasterTimingSink, IDisposable
    {
        readonly Bitmap _bitmap = new(new PixelSize(80, 60));
        bool _locked;

        public List<SoftwareRasterTiming> Timings { get; } = new();
        public int Disposals { get; private set; }
        public LcdPixelGeometry LcdPixelGeometry { get; init; }
        public override PixelSize Size => _bitmap.Size;
        public override double Scale => 1;

        public void RecordSoftwareRasterTiming(in SoftwareRasterTiming timing)
        {
            Assert.True(_locked); // Win32 在释放锁时可能立即 BitBlt。
            Timings.Add(timing);
        }

        public ILockedFramebuffer Lock()
        {
            Assert.False(_locked);
            _locked = true;
            return new Locked(this, _bitmap);
        }

        public void Dispose() => _bitmap.Dispose();

        sealed class Locked(TimingSurface owner, Bitmap bitmap) : ILockedFramebuffer
        {
            public IntPtr Address => bitmap.Address;
            public PixelSize Size => bitmap.Size;
            public int RowBytes => bitmap.RowBytes;
            public PixelFormat Format => bitmap.Format;

            public void Dispose()
            {
                owner._locked = false;
                owner.Disposals++;
            }
        }
    }
}
