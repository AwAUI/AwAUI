using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.RenderTests;

public sealed class PrimitiveBatchRenderTests
{
    [Fact]
    public void Retained_edge_groups_recheck_join_closure_and_changed_contour_length()
    {
        var poly = new PolyList();
        var index = new Rasterizer.EdgeIndex();
        var win = new PixelRect(0, 0, 256, 160);
        foreach (int count in new[] { 251, 251, 193, 255, 256, 257, 257 })
        {
            poly.Clear();
            poly.BeginContour();
            for (int i = 0; i < count; i++) poly.Add(new Vector2(i, (i * 13) % 160));
            Assert.True(index.Prepare(poly, win));
            Assert.True(index.Prepare(poly, win));
            Assert.Equal((count + 63) / 64, index.ReusedGroups);
            poly.Clear();
            poly.BeginContour();
            for (int i = 0; i < count; i++)
                poly.Add(new Vector2(i, i is 0 or 64 ? 112.25f : (i * 13) % 160));
            Assert.True(index.Prepare(poly, win));
            Assert.True(index.ReusedGroups > 0);
            for (int y = 0; y < win.Height; y += 16)
            {
                var bits = index.Band(y);
                for (int i = 0; i < bits.Length * 64; i++)
                {
                    bool expected = false;
                    if (i < count)
                    {
                        float a = poly.Points[i].Y, b = poly.Points[(i + 1) % count].Y;
                        expected = a != b && MathF.Min(a, b) < y + 16 && MathF.Max(a, b) > y;
                    }
                    Assert.Equal(expected, (bits[i >> 6] & (1UL << (i & 63))) != 0);
                }
            }
        }
        Assert.True(index.Prepare(poly, new PixelRect(0, 3, 256, 157)));
        Assert.Equal(0, index.ReusedGroups);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Batches_match_individual_fills_and_a_continuous_stroke(bool rotate)
    {
        Point[] points = [new(11, 15), new(16, 19), new(30, 21), new(44, 45)];
        Rect[] rects = [new(2, 3, 10, 17), new(8, 12, 13, 14)];
        var paint = new Paint(Color.Parse("#df473988"));
        var stroke = new Stroke(3, StrokeCap.Round, StrokeJoin.Round);
        byte[] Render(bool batch)
        {
            using var dc = new DrawingContext();
            dc.ClipRect(new Rect(3, 5, 54, 53));
            if (rotate) dc.Transform(Matrix3x2.CreateRotation(0.22f));
            dc.PushLayer(new LayerOptions(0.75f));
            if (batch)
            {
                dc.FillRects(rects, paint);
                dc.FillCircles(points, 6.25f, paint);
                dc.DrawPolyline(points, Color.Black, stroke);
            }
            else
            {
                foreach (var rect in rects) dc.FillRect(rect, paint);
                foreach (var p in points) dc.FillCircle(p, 6.25f, paint);
                var path = new PathBuilder().MoveTo(points[0]).LineTo(points[1]).LineTo(points[2]).LineTo(points[3]);
                dc.StrokePath(path.ToPath(), Color.Black, stroke);
            }
            Scenes.DrawMixedPrimitives(dc, batch, 1.75f);
            dc.PopLayer();
            using var backend = new SoftwareRenderBackend();
            using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1);
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            return target.Bitmap.ToRgbaUnpremultiplied();
        }
        var pixels = Render(true);
        Assert.Contains((byte)255, pixels);
        Assert.Contains(pixels, v => v != 255);
        Assert.True(pixels.AsSpan().SequenceEqual(Render(false)));
    }

    [Fact]
    public void Mixed_pixel_phases_and_narrow_subpixel_bars_match_scalar_geometry()
    {
        Point[] points = [new(-1, 1), new(12, 9), new(12.25f, 8), new(13, 9), new(5, 30),
            new(9.5f, 32), new(27, 24), new(39, 31), new(50, 35), new(63, 24)];
        Rect[] rects = [new(0.25f, 2, 7.5f, 21), new(5.5f, 3.25f, 0.375f, 28.125f),
            new(9, 5, 12, 32), new(9.5f, 2, 31.5f, 33.5f), new(15.75f, 20, 41, 17)];
        var paint = new Paint(Color.Parse("#ab3148a8"));
        byte[] Record(bool batch)
        {
            using var dc = new DrawingContext();
            dc.ClipRect(new Rect(2, 3, 58, 40), antiAlias: false);
            if (batch)
            {
                dc.FillRects(rects, paint);
                dc.FillCircles(points, 5, paint);
            }
            else
            {
                foreach (var rect in rects) dc.FillRect(rect, paint);
                foreach (var point in points) dc.FillCircle(point, 5, paint);
            }
            using var bitmap = Golden.Render(dc.Finish(), 64, 48);
            return bitmap.ToRgbaUnpremultiplied();
        }
        Assert.True(Record(false).AsSpan().SequenceEqual(Record(true)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Spline_area_matches_explicit_cubics_with_clipping_and_group_opacity(bool transform, bool dashed)
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1);
        byte[] Render(bool inline)
        {
            using var dc = new DrawingContext();
            if (transform)
            {
                dc.ClipRoundRect(new RoundRect(new Rect(3, 2, 54, 48), 7));
                dc.Transform(Matrix3x2.CreateScale(1.15f, .85f) * Matrix3x2.CreateRotation(.18f));
            }
            dc.PushLayer(new LayerOptions(.55f));
            Scenes.DrawSplineArea(dc, inline, 3.125f, dashed);
            dc.PopLayer();
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            return target.Bitmap.ToRgbaUnpremultiplied();
        }
        var expected = Render(false);
        Assert.Contains(expected, b => b != 255);
        Assert.True(expected.AsSpan().SequenceEqual(Render(true)));
    }

    [Theory]
    [InlineData(1, 255)]
    [InlineData(2, 119)]
    [InlineData(7, 255)]
    [InlineData(20, 119)]
    public void Rounded_bar_bodies_reblend_when_the_background_changes(int width, int alpha)
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(208, 168), 1);
        byte[] Render(bool batch)
        {
            using var dc = new DrawingContext();
            dc.ClipRect(new Rect(4, 22, 172, 117), false);
            for (int y = 0; y < 160; y += 3)
                dc.FillRect(new Rect(y % 7, y, 180, 1), Color.FromRgba(18, (byte)y, 105, 223));
            var color = Color.FromRgba(211, 28, 90, (byte)alpha);
            Rect[] bars = Enumerable.Range(0, 24).Select(i => new Rect(2 + i * (width - .25f), i * 1.5f, width, 144 - i)).ToArray();
            if (batch) dc.FillRoundRects(bars, 2, color);
            else foreach (var bar in bars) dc.FillRoundRect(new RoundRect(bar, 2), color);
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            return target.Bitmap.ToRgbaUnpremultiplied();
        }
        Assert.True(Render(false).AsSpan().SequenceEqual(Render(true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Small_subpixel_masks_match_scalar_for_clips_collisions_and_replay(bool aa)
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(160, 128), 1);
        var paint = new Paint(Color.FromRgba(110, 95, 42, 110), antiAlias: aa);
        var rects = new Rect[256];
        var dots = new CircleInstance[256];
        byte[] Render(bool batch, int phase)
        {
            using var dc = new DrawingContext();
            dc.ClipRect(new Rect(4, 8, 141, 116), false);
            dc.Transform(Matrix3x2.CreateScale(1.25f, .875f));
            for (int i = 0; i < rects.Length; i++)
            {
                float x = (i * 13 + phase) % 128 + .375f;
                float y = i % 33 + .0625f * (i % 13);
                rects[i] = new(x, y, 1 + i % 6 * .375f, i % 3 == 0 ? 2.5f : 96 - y);
                dots[i] = new(new(x, 96 + y), 1.125f + i % 5 * .5f, Color.FromRgba((byte)i, 10, 100, 120));
            }
            if (batch)
            {
                dc.FillRoundRects(rects, 2, paint);
                dc.FillCircles(dots);
            }
            else
            {
                foreach (var rect in rects) dc.FillRoundRect(new RoundRect(rect, 2), paint);
                foreach (var item in dots) dc.FillCircle(item.Center, item.Radius, item.Color);
            }
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            return target.Bitmap.ToRgbaUnpremultiplied();
        }
        var first = Render(true, 0);
        Assert.True(first.AsSpan().SequenceEqual(Render(false, 0)));
        Assert.True(Render(true, 3).AsSpan().SequenceEqual(Render(false, 3)));
        Assert.True(first.AsSpan().SequenceEqual(Render(true, 0)));
    }

    [Fact]
    public void Ellipse_and_batches_emit_native_gpu_instances()
    {
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = new FrameRecorder(atlas, luts, new GlyphCache(), new PathMaskCache(), null, new GpuCapabilities(4096, false));
        var graph = new FrameGraph();
        var target = new PixelRect(0, 0, 128, 64);
        using var dc = new DrawingContext();
        dc.FillEllipse(new Rect(1, 1, 22, 14), Color.White);
        dc.FillCircles([new Point(35, 10), new Point(55, 10)], 6, Color.Black);
        dc.FillRects([new Rect(65, 1, 12, 15), new Rect(81, 1, 12, 15)], Color.Black);
        recorder.Record(dc.Finish(), graph, target, target, 1, frame: 1, clear: null);
        Assert.Equal(5, graph.InstanceCount);
    }
}
