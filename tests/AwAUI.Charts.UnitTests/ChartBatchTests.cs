using System;
using System.Linq;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render;
using Xunit;

namespace AwAUI.Charts.UnitTests;

public sealed class ChartBatchTests
{
    static void AssertBitmapRows(Bitmap expected, Bitmap actual)
    {
        for (int y = 0; y < expected.Height; y++)
            Assert.True(expected.GetRow(y).SequenceEqual(actual.GetRow(y)), $"Different premultiplied pixels on row {y}");
    }

    static byte[] Pixels(DisplayList list)
    {
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(320, 200), 1);
        target.Render(list, new RenderOptions(Color.White));
        return target.Bitmap.ToRgbaUnpremultiplied();
    }

    [Fact]
    public void Scatter_batches_preserve_overlap_order_radius_and_opacity()
    {
        var blue = Color.FromRgb(20, 30, 220);
        var red = Color.FromRgb(220, 30, 20);
        ScatterPoint[] points = [new(0, 0, 8), new(1, 1, 8), new(1, 1, 8, color: red),
            new(1, 1, 8), new(1, 1, 4), new(2, 2, 4)];
        var series = new ScatterSeries("cloud", points, blue) { PointOpacity = 0.5f };
        var chart = new ScatterChart { Series = [series], ShowGridLines = false, ShowAxes = false };
        var list = chart.RenderDisplayList(320, 200);
        var plot = chart.ComputePlotArea(new Rect(0, 0, 320, 200));
        var (xr, yr) = chart.ComputeRanges();
        using var scalar = new DrawingContext();
        foreach (var p in points)
        {
            var center = new Point(ChartScale.MapX(p.X, xr.Min, xr.Max, plot), ChartScale.MapY(p.Y, yr.Min, yr.Max, plot));
            scalar.FillCircle(center, p.Radius, (p.Color ?? blue).WithAlpha(series.PointOpacity));
        }
        Assert.True(list.CommandCount < points.Length);
        Assert.True(Pixels(scalar.Finish()).AsSpan().SequenceEqual(Pixels(list)));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void Changing_data_does_not_allocate_during_warm_single_threaded_software_frames(bool area, bool markers, bool fullWave)
    {
        var data = Enumerable.Range(0, 128).Select(i => new ChartPoint(i, i % 10)).ToArray();
        var chart = new LineChart { Smooth = area, Series = [new ChartSeries("line", data, Color.Black)
            { ShowArea = area, ShowMarkers = markers }] };
        if (fullWave) { chart.YMin = 0; chart.YMax = 10; }
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(320, 200), 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer frame = default;
        void Draw(int i)
        {
            if (fullWave)
            {
                for (int j = 0; j < data.Length; j++) data[j] = new ChartPoint(j, 5 + 4 * Math.Sin((i + j) * .2));
            }
            else data[21] = new ChartPoint(21, i % 8);
            dc.ResetForFrame(ref frame);
            chart.Render(dc, new Rect(0, 0, 320, 200));
            target.Render(dc.FinishReusing(ref frame), new RenderOptions(Color.White));
        }
        for (int i = 0; i < 24; i++) Draw(i);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 16; i++) Draw(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0L, bytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Edited_spline_matches_forced_full_frames_and_invalidates_on_external_changes(int threads)
    {
        const int width = 800, height = 384;
        var data = Enumerable.Range(0, 512).Select(i => new ChartPoint(i, 22 + 14 * Math.Sin(i * .05))).ToArray();
        var series = new ChartSeries("area", data, Color.FromRgba(31, 63, 179, 181)) { ShowMarkers = false, ShowArea = true };
        var chart = new LineChart { Series = [series], Smooth = true, YMin = 0, YMax = 50 };
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(width, height), 1);
        using var reference = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(width, height), 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        var full = new PixelRect(0, 0, width, height);
        var clear = Color.White;
        var saved = chart.RenderDisplayList(width, height);
        void Compare(DisplayList list)
        {
            target.Render(list, new RenderOptions(clear));
            reference.Render(list, new RenderOptions(clear, full));
            AssertBitmapRows(reference.Bitmap, target.Bitmap);
        }
        void Draw()
        {
            dc.ResetForFrame(ref slot);
            chart.Render(dc, new Rect(0, 0, width, height));
            Compare(dc.FinishReusing(ref slot));
        }
        Draw();
        long all = target.LastFrameStats.RasterizedPixels;
        long version = target.Bitmap.Version;
        Draw();
        Assert.Equal(version, target.Bitmap.Version);
        Assert.Equal(0L, target.LastFrameStats.RasterizedPixels);
        data[240] = new ChartPoint(240, 15);
        Draw();
        Assert.InRange(target.LastFrameStats.RasterizedPixels, 1L, all - 1);
        Assert.True(target.Bitmap.Version > version);
        foreach (int i in new[] { 1, 2, 510, 509, 0, 511, 80, 81, 80 })
        {
            data[i] = new ChartPoint(i, i % 2 == 0 ? 33 : 12);
            Draw();
        }
        for (int i = 0; i < 32; i++)
        {
            int index = (i * 73 + 21) % data.Length;
            data[index] = new ChartPoint(index, 22 + 9 * Math.Sin(i * .7));
            Draw();
        }
        // Exercise repeated edits in one column and a crossing into adjacent
        // columns. The descending curve can change winding far to the right.
        for (int i = 0; i < 72; i++)
        {
            int j = 205 + i / 24 * 47;
            data[j] = new ChartPoint(j, (i & 1) == 0 ? 14 : 31);
            data[j + 1] = new ChartPoint(j + 1, 19 + 3 * Math.Sin(i * .13));
            Draw();
        }
        Compare(saved);
        Draw();
        target.Bitmap.Clear(Color.Black);
        Draw();
        series.AreaOpacity = .7f;
        Draw();
        series.StrokeWidth = 5;
        Draw();
        clear = Color.FromRgb(234, 242, 248);
        Draw();
        target.Render(DisplayList.Empty, new RenderOptions(Color.Black, new PixelRect(20, 10, 40, 30)));
        Draw();
    }

    [Fact]
    public void A_missing_sample_keeps_the_remaining_markers_in_a_single_fill()
    {
        ChartPoint[] points = [new(0, 1), new(1, double.NaN), new(2, 3), new(2, 3)];
        var series = new ChartSeries("missing", points, Color.Black.WithAlpha(.5f)) { StrokeWidth = 0 };
        var chart = new LineChart { Series = [series], ShowGridLines = false, ShowAxes = false };
        var actual = chart.RenderDisplayList(320, 200);
        var plot = chart.ComputePlotArea(new Rect(0, 0, 320, 200));
        var (left, right, range) = chart.ComputeRanges();
        var path = new PathBuilder();
        foreach (var p in points)
            if (double.IsFinite(p.Y)) path.AddCircle(new Point(ChartScale.MapX(p.X, left, right, plot),
                ChartScale.MapY(p.Y, range.Min, range.Max, plot)), series.MarkerRadius);
        using var scalar = new DrawingContext();
        scalar.FillPath(path.ToPath(), series.Color!.Value);
        Assert.Equal(1, actual.CommandCount);
        Assert.True(Pixels(scalar.Finish()).AsSpan().SequenceEqual(Pixels(actual)));
    }

    [Fact]
    public void Markers_and_area_follow_in_place_edits_and_leave_saved_frames_unchanged()
    {
        ChartPoint[] data = [new(0, 0), new(1, 4), new(1, 4), new(2, 10)];
        var series = new ChartSeries("line", data, Color.Black.WithAlpha(0.5f)) { ShowArea = true };
        var chart = new LineChart { Series = [series], Smooth = true };
        var saved = chart.RenderDisplayList(320, 200);
        var original = Pixels(saved);
        var repeated = chart.RenderDisplayList(320, 200);
        Assert.Empty(saved.Resources.OfType<VectorPath>());
        var knots = saved.GetReader();
        while (knots.MoveNext() && knots.Op != DrawOp.DrawCurve) { }
        Assert.Equal(DrawOp.DrawCurve, knots.Op);
        var cmdParts = knots.Read<DrawCurveCmd>().Parts;
        Assert.True(cmdParts.HasFlag(CurveFlags.Fill | CurveFlags.Smooth | CurveFlags.Stroke));
        Assert.Equal(data.Length, knots.GetPoints().Length);
        var markers = saved.GetReader();
        while (markers.MoveNext() && markers.Op != DrawOp.FillCircleUnion) { }
        Assert.Equal(DrawOp.FillCircleUnion, markers.Op);
        Assert.Equal(data.Length, markers.GetPoints().Length);
        Assert.True(saved.CommandBytes.SequenceEqual(repeated.CommandBytes));

        data[1] = new ChartPoint(1, 8);
        var updated = chart.RenderDisplayList(320, 200);
        Assert.False(original.AsSpan().SequenceEqual(Pixels(updated)));
        Assert.True(original.AsSpan().SequenceEqual(Pixels(saved)));
        series.MarkerRadius = 10;
        chart.Smooth = false;
        series.StrokeWidth = 3;
        var changed = chart.RenderDisplayList(320, 200);
        var fresh = new LineChart { Series = [series] }.RenderDisplayList(320, 200);
        Assert.True(Pixels(fresh).AsSpan().SequenceEqual(Pixels(changed)));
        var reader = changed.GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op != DrawOp.DrawPolyline) continue;
            var cmd = reader.Read<DrawPolylineCmd>();
            Assert.Equal(3f, reader.GetResource<Stroke>(cmd.StrokeRef).Width);
            Assert.Equal(data.Length, reader.GetPoints().Length);
            return;
        }
        Assert.Fail("Missing straight polyline after switching off smoothing.");
    }

    [Theory]
    [InlineData(BarChartMode.Grouped, 0f)]
    [InlineData(BarChartMode.Stacked, 0f)]
    [InlineData(BarChartMode.Grouped, 2f)]
    [InlineData(BarChartMode.Stacked, 2f)]
    public void Bar_snapshots_survive_internal_reuse_and_match_scalar_fills(BarChartMode mode, float radius)
    {
        var values = Enumerable.Range(0, 255).Select(i => (i % 7 - 3) * 1.5).ToArray();
        var first = new ChartSeries("a", values, Color.Black.WithAlpha(0.6f));
        var chart = new BarChart
        {
            CornerRadius = radius, Mode = mode, ShowAxes = false, ShowGridLines = false,
            Series = [first, new ChartSeries("hidden", values) { IsVisible = false }],
        };
        var plot = chart.ComputePlotArea(new Rect(0, 0, 320, 200));
        var snapshot = chart.ComputeBars(plot, chart.ComputeYRange());
        using var scalar = new DrawingContext();
        foreach (var b in snapshot) scalar.FillRoundRect(new RoundRect(b.Rect, radius), b.Color);
        var batched = chart.RenderDisplayList(320, 200);
        Assert.True(batched.CommandCount < snapshot.Count);
        Assert.True(Pixels(scalar.Finish()).AsSpan().SequenceEqual(Pixels(batched)));
        first.IsVisible = false;
        chart.RenderDisplayList(480, 100);
        Assert.Empty(chart.ComputeBars(plot, chart.ComputeYRange()));
        Assert.Equal(values.Length, snapshot.Count);
        Assert.Equal(values[0], snapshot[0].Value);
    }

    [Fact]
    public void Streaming_ring_wrap_preserves_point_order_and_previous_display_list()
    {
        var ring = new RingBufferSeries("stream", 8);
        for (int i = 0; i < 21; i++) ring.Add(i, i % 4);
        var chart = new StreamingLineChart { Series = [ring], ShowAxes = false, ShowGridLines = false };
        var first = chart.RenderDisplayList(320, 200);
        var saved = first.CommandBytes.ToArray();
        ring.Add(21, 30);
        var next = chart.RenderDisplayList(320, 200);
        var reader = next.GetReader();
        Assert.True(reader.MoveNext());
        Assert.Equal(DrawOp.DrawPolyline, reader.Op);
        var points = reader.GetPoints();
        Assert.Equal(8, points.Length);
        for (int i = 1; i < points.Length; i++) Assert.True(points[i].X > points[i - 1].X);
        Assert.True(points[^1].Y < points[0].Y);
        Assert.True(first.CommandBytes.SequenceEqual(saved));
        Assert.False(next.CommandBytes.SequenceEqual(saved));
    }
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Stacked_tiles_and_wrapped_stream_match_full_replay(int threads)
    {
        var size = new PixelSize(1025, 391);
        var values = Enumerable.Range(0, 512).Select(i => new ChartPoint(i, 25 + 12 * Math.Cos(i * .21))).ToArray();
        var bars = new BarChart
        {
            YMin = 0, YMax = 100, Mode = BarChartMode.Stacked, CornerRadius = 0,
            Series = [new ChartSeries("lower", values, Color.FromRgba(35, 76, 129, 190)),
                      new ChartSeries("upper", values[..], Color.FromRgba(181, 51, 17, 141))]
        };
        var ring = new RingBufferSeries("line", 512, Color.Black);
        for (int i = 0; i < 1020; i++) ring.Add(i, values[i % 512].Y);
        var stream = new StreamingLineChart { Series = [ring] };
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 1);
        using var serial = new SoftwareRenderBackend { RasterThreads = 1 };
        using var reference = (BitmapRenderTarget)serial.CreateOffscreenTarget(size, 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer frame = default;
        var clear = Color.FromRgba(15, 20, 31, 184);
        void Compare(ChartBase chart)
        {
            dc.ResetForFrame(ref frame);
            chart.Render(dc, new Rect(0, 0, size.Width, size.Height));
            var list = dc.FinishReusing(ref frame);
            target.Render(list, new RenderOptions(clear));
            reference.Render(list, new RenderOptions(clear, new PixelRect(0, 0, size.Width, size.Height)));
            AssertBitmapRows(reference.Bitmap, target.Bitmap);
        }
        Compare(bars);
        long full = target.LastFrameStats.RasterizedPixels;
        long version = target.Bitmap.Version;
        Compare(bars);
        Assert.Equal(version, target.Bitmap.Version);
        Assert.Equal(0, target.LastFrameStats.CommandCount);
        values[38] = new ChartPoint(38, 11);
        values[470] = new ChartPoint(470, 45);
        Compare(bars);
        Assert.InRange(target.LastFrameStats.RasterizedPixels, 1L, full / 3);
        for (int i = 0; i < 25; i++)
        {
            int j = i * 19;
            values[j] = new ChartPoint(j, 50 - i);
            Compare(bars);
        }
        // More disjoint changes than the bounded damage queue can represent.
        for (int i = 0; i < values.Length; i += 5) values[i] = new ChartPoint(i, 6 + i % 19);
        Compare(bars);
        clear = Color.White;
        Compare(bars);
        Assert.True(target.LastFrameStats.CommandCount > 0);
        Compare(stream);
        version = target.Bitmap.Version;
        Compare(stream);
        Assert.Equal(version, target.Bitmap.Version);
        for (int i = 0; i < 12; i++)
        {
            ring.Add(1020 + i, i * 4);
            Compare(stream);
        }
        ring.StrokeWidth = 3;
        Compare(stream);
        target.Bitmap.Clear(Color.Black);
        Compare(stream);
        Assert.True(target.LastFrameStats.RasterizedPixels > 0);
        Compare(bars);
    }

    [Fact]
    public void Stack_and_stream_reuse_storage_after_warmup()
    {
        var values = Enumerable.Range(0, 256).Select(i => new ChartPoint(i, 20 + i % 13)).ToArray();
        var ring = new RingBufferSeries("sensor", 512, Color.Black);
        for (int i = 0; i < 512; i++) ring.Add(i, i % 16);
        var stream = new StreamingLineChart { Series = [ring] };
        var bars = new BarChart { Mode = BarChartMode.Stacked, YMin = 0, YMax = 80, CornerRadius = 0,
            Series = [new ChartSeries("a", values, Color.Black), new ChartSeries("b", values[..], Color.White)] };
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(512, 240), 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        void Draw(ChartBase chart)
        {
            dc.ResetForFrame(ref slot);
            chart.Render(dc, new Rect(0, 0, 512, 240));
            target.Render(dc.FinishReusing(ref slot), new RenderOptions(Color.White));
        }
        foreach (var chart in new ChartBase[] { bars, stream })
        {
            long start = 0;
            for (int i = 0; i < 64; i++)
            {
                if (i == 48) start = GC.GetAllocatedBytesForCurrentThread();
                if (chart == bars) values[24] = new ChartPoint(24, 12 + i % 8);
                else ring.Add(512 + i, i % 16);
                Draw(chart);
                Draw(chart);
            }
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - start);
        }
    }
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Retained_markers_and_translucent_columns_match_full_replay_after_changes(int threads)
    {
        var size = new PixelSize(1200, 480);
        var bounds = new Rect(0, 0, size.Width, size.Height);
        var damage = new PixelRect(0, 0, size.Width, size.Height);
        var points = Enumerable.Range(0, 1024).Select(i => new ChartPoint(i, 24 + Math.Sin(i * .03) * 20)).ToArray();
        var values = points[..128];
        var ink = Color.FromRgba(32, 88, 140, 179);
        var line = new ChartSeries("line", points, ink) { ShowMarkers = true };
        var markers = new LineChart { Series = [line], YMin = 0, YMax = 50 };
        var bars = new BarChart { Series = [new ChartSeries("bars", values, ink)], CornerRadius = 2, YMin = 0, YMax = 50 };
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var serial = new SoftwareRenderBackend { RasterThreads = 1 };
        using var actual = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 1);
        using var expected = (BitmapRenderTarget)serial.CreateOffscreenTarget(size, 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer frame = default;
        var clear = Color.Transparent;
        void Compare(ChartBase chart, bool hit = false, bool force = false)
        {
            dc.ResetForFrame(ref frame);
            chart.Render(dc, bounds);
            var list = dc.FinishReusing(ref frame);
            long version = actual.Bitmap.Version;
            var full = new RenderOptions(clear, damage);
            actual.Render(list, force ? full : new RenderOptions(clear));
            expected.Render(list, full);
            Assert.Equal(hit, actual.Bitmap.Version == version);
            Assert.Equal(hit, actual.LastFrameStats.CommandCount == 0);
            AssertBitmapRows(expected.Bitmap, actual.Bitmap);
        }

        foreach (var chart in new ChartBase[] { bars, markers })
        {
            Compare(chart);
            Compare(chart, hit: true);
            for (int j = 0; j < 12; j++)
            {
                int i = 8 * j + 1;
                (chart == markers ? points : values)[i] = new ChartPoint(i, 6 + j);
                Compare(chart);
            }
            if (chart == markers) line.MarkerRadius = 4.75f;
            else bars.CornerRadius = 4;
            Compare(chart);
            Compare(chart, hit: true);
            actual.Bitmap.Clear(Color.Black);
            Compare(chart);
            clear = clear == Color.Transparent ? Color.White : Color.Transparent;
            Compare(chart);
            Compare(chart, force: true);
            Compare(chart);
            Compare(chart, hit: true);
        }
    }
}
