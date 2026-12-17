using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>
/// 小遮罩直写路径（<see cref="Rasterizer.FillMask"/>）必须与通用 <see cref="Rasterizer.Fill(PolyList, FillRule, bool, PixelRect, PixelRect, CoverageSink, int, float[], Rasterizer.EdgeIndex)"/>
/// 配合 <see cref="MaskSink"/> 逐位相同；圆批量参与整帧相同时的像素复用。
/// </summary>
public class SmallMaskAndCircleReuseTests
{
    [Theory]
    [InlineData(FillRule.NonZero, true)]
    [InlineData(FillRule.NonZero, false)]
    [InlineData(FillRule.EvenOdd, true)]
    [InlineData(FillRule.EvenOdd, false)]
    public void Direct_mask_fill_matches_mask_sink_bit_for_bit(FillRule rule, bool aa)
    {
        var random = new Random(1234 + (int)rule * 2 + (aa ? 1 : 0));
        var rasterizer = new Rasterizer();
        var poly = new PolyList();
        var sink = new MaskSink();
        int covered = 0;
        for (int iteration = 0; iteration < 600; iteration++)
        {
            int width = random.Next(1, 40), height = random.Next(1, 70);
            var window = new PixelRect(0, 0, width, height);
            poly.Clear();
            var path = new PathBuilder();
            float fx = (float)random.NextDouble(), fy = (float)random.NextDouble();
            switch (iteration % 4)
            {
                case 0:
                    path.AddEllipse(new Rect(fx, fy, width - 1 + (float)random.NextDouble(), height - 1 + (float)random.NextDouble()));
                    break;
                case 1:
                    path.AddRoundRect(new RoundRect(new Rect(fx - 0.5f, fy, width, height + 0.25f), 0.5f + (float)random.NextDouble() * 4));
                    break;
                case 2:
                    // A self-intersecting star crossing the window edges exercises clipping and winding.
                    path.MoveTo(new Point(-3 + fx, height * .5f));
                    for (int k = 1; k < 9; k++)
                        path.LineTo(new Point((float)(random.NextDouble() * (width + 6) - 3), (float)(random.NextDouble() * (height + 6) - 3)));
                    path.Close();
                    break;
                default:
                    path.AddEllipse(new Rect(fx, fy, width * .5f + 1, height * .5f + 1));
                    path.AddEllipse(new Rect(fx + width * .25f, fy + height * .25f, width * .5f + 1, height * .5f + 1));
                    break;
            }
            var built = path.ToPath();
            Flattener.FlattenToPolygons(built.Verbs, built.Points, Matrix3x2.Identity, Flattener.DefaultTolerance, poly,
                CullRect.FromPixels(window, 1));

            int top = random.Next(0, height), bottom = random.Next(top + 1, height + 1);
            int left = random.Next(0, width), right = random.Next(left + 1, width + 1);
            var clip = new PixelRect(left, top, right - left, bottom - top);
            int offset = random.Next(0, 9);
            var maskRect = iteration % 3 == 0 ? new PixelRect(0, -random.Next(0, 4), width, height + 4) : window;
            int size = offset + maskRect.Width * maskRect.Height;
            var expected = new float[size];
            var actual = new float[size];
            rasterizer.Fill(poly, rule, aa, clip, window, sink.Reset(expected, maskRect, offset: offset));
            long work = rasterizer.Work;
            rasterizer.FillMask(poly, rule, aa, clip, window, actual, maskRect, offset);
            Assert.Equal(work * 2, rasterizer.Work);
            rasterizer.Work = 0;
            Assert.True(MemoryMarshal.AsBytes(expected.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(actual.AsSpan())),
                $"iteration {iteration}");
            if (expected.AsSpan().ContainsAnyExcept(0f)) covered++;
        }
        Assert.True(covered > 450, $"only {covered} non-empty masks");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Identical_circle_batches_reuse_the_previous_frame_and_redraw_on_change(int threads)
    {
        var size = new PixelSize(613, 287);
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 1);
        using var serial = new SoftwareRenderBackend { RasterThreads = 1 };
        using var reference = (BitmapRenderTarget)serial.CreateOffscreenTarget(size, 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        var centers = new Point[700];
        var items = new CircleInstance[300];
        var grid = new LineSegment[24];
        var stroke = new Stroke(1);
        void Draw(int step)
        {
            for (int i = 0; i < centers.Length; i++)
                centers[i] = new Point(3 + i * .857f, 20 + (i * 37 + (step == 2 ? 5 : 0)) % 241 + .3f);
            for (int i = 0; i < items.Length; i++)
                items[i] = new CircleInstance(new Point(9 + i * 2.003f, 140 + (i * 13) % 97), 2.5f + i % 3,
                    i % 2 == 0 ? Color.FromRgba(200, 40, 70, 150) : Color.FromRgba(20, 90, 180, 200));
            for (int i = 0; i < grid.Length; i++) grid[i] = new LineSegment(new Point(0, i * 12 + .5f), new Point(size.Width, i * 12 + .5f));
            dc.ResetForFrame(ref slot);
            dc.DrawLines(grid, Color.FromRgba(0, 0, 0, 40), stroke);
            dc.FillCircles(centers, 2.5f, Color.FromRgba(32, 88, 140, 217));
            dc.FillCircles(items);
            var list = dc.FinishReusing(ref slot);
            var full = new RenderOptions(Color.White, new PixelRect(0, 0, size.Width, size.Height));
            target.Render(list, new RenderOptions(Color.White));
            reference.Render(list, full);
            for (int y = 0; y < size.Height; y++)
                Assert.True(reference.Bitmap.GetRow(y).SequenceEqual(target.Bitmap.GetRow(y)), $"step {step}, row {y}");
        }
        Draw(0);
        Assert.NotEqual(0, target.LastFrameBands);
        Draw(0);
        Assert.Equal(0, target.LastFrameBands);
        Draw(2);
        Assert.NotEqual(0, target.LastFrameBands);
        Draw(2);
        Assert.Equal(0, target.LastFrameBands);
    }
}

/// <summary>相邻窄柱按扫描线横扫（无列索引计划时）必须与逐个 FillRect 逐字节相同。</summary>
public class NarrowBarSweepTests
{
    [Theory]
    [InlineData(1, 255, false)]
    [InlineData(1, 131, false)]
    [InlineData(1, 131, true)]
    [InlineData(4, 131, false)]
    [InlineData(4, 200, true)]
    public void Swept_narrow_bars_match_individual_rectangles(int threads, int alpha, bool clip)
    {
        var size = new PixelSize(331, 157);
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 1);
        var random = new Random(97 + threads * 7 + alpha + (clip ? 1 : 0));
        var bars = new Rect[200];
        for (int frame = 0; frame < 3; frame++)
        {
            for (int i = 0; i < bars.Length; i++)
            {
                // Adjacent fractional columns share edge pixels; heights cover
                // single rows, two partial rows, exact rows and tall bodies.
                float x = 3 + i * 1.37f + (i % 5 == 0 ? .25f : 0);
                float height = (i % 9) switch
                {
                    0 => .4f,
                    1 => 1.3f,
                    2 => 2f,
                    3 => (float)random.NextDouble() * 6,
                    _ => 8 + (float)random.NextDouble() * 120,
                };
                float top = i % 7 == 0 ? 20.5f : 140 - height + (float)random.NextDouble();
                bars[i] = new Rect(x, top, i % 4 == 0 ? .6f : 1.1f, height);
            }
            byte[] Render(bool batch)
            {
                using var dc = new DrawingContext();
                if (clip) dc.ClipRect(new Rect(17.5f, 9, 260, 121), antiAlias: false);
                for (int y = 0; y < size.Height; y += 7)
                    dc.FillRect(new Rect(0, y, size.Width, 1), Color.FromRgba(30, (byte)(y * 3), 90, 60));
                dc.FillRect(new Rect(40, 0, 1, size.Height), Color.FromRgba(200, 10, 10, 90));
                var color = Color.FromRgba(32, 88, 140, (byte)alpha);
                if (batch) dc.FillRects(bars, color);
                else foreach (var bar in bars) dc.FillRect(bar, color);
                target.Render(dc.Finish(), new RenderOptions(Color.White, new PixelRect(0, 0, size.Width, size.Height)));
                return target.Bitmap.ToRgbaUnpremultiplied();
            }
            var expected = Render(false);
            Assert.True(expected.AsSpan().SequenceEqual(Render(true)), $"frame {frame}");
        }
    }
}

/// <summary>长段常量覆盖率混色复用重复输入的结果，必须与原内核逐字节相同。</summary>
public class ConstRunKernelTests
{
    [Fact]
    public void Cached_long_runs_match_the_plain_kernel()
    {
        var random = new Random(4242);
        for (int iteration = 0; iteration < 400; iteration++)
        {
            int pixels = random.Next(32, 700);
            var source = new byte[pixels * 4];
            // Mostly uniform background with grid pixels and short noisy stretches.
            uint background = (uint)random.Next() | 0xFF000000u;
            for (int i = 0; i < pixels; i++)
            {
                uint value = (i % 37 == 0 || random.Next(16) == 0) ? (uint)random.Next() : background;
                if (random.Next(64) == 0) background = (uint)random.Next();
                BitConverter.TryWriteBytes(source.AsSpan(i * 4), value);
            }
            var color = new System.Numerics.Vector4((float)random.NextDouble(), (float)random.NextDouble(),
                (float)random.NextDouble(), (float)random.NextDouble());
            float coverage = iteration % 5 == 0 ? 1f : (float)random.NextDouble();
            bool bgra = iteration % 2 == 0;
            var expected = source.ToArray();
            var actual = source.ToArray();
            Vector128Kernels.SrcOverSolidConst(expected, bgra, color, coverage);
            Vector128Kernels.SrcOverSolidConstRun(actual, bgra, color, coverage);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"128 iteration {iteration}");
            if (System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated)
            {
                expected = source.ToArray();
                actual = source.ToArray();
                Vector256Kernels.SrcOverSolidConst(expected, bgra, color, coverage);
                Vector256Kernels.SrcOverSolidConstRun(actual, bgra, color, coverage);
                Assert.True(expected.AsSpan().SequenceEqual(actual), $"256 iteration {iteration}");
            }
        }
    }
}
