using System;
using System.Linq;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render;
using Xunit;

namespace AwAUI.Charts.UnitTests;

public sealed class ChartBatchTests
{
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

    [Fact]
    public void Changing_markers_do_not_allocate_during_warm_single_threaded_software_frames()
    {
        var data = Enumerable.Range(0, 128).Select(i => new ChartPoint(i, i % 10)).ToArray();
        var chart = new LineChart { Series = [new ChartSeries("line", data, Color.Black)] };
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(320, 200), 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer frame = default;
        void Draw(int i)
        {
            data[21] = new ChartPoint(21, i % 8);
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
        var paths = saved.Resources.OfType<VectorPath>().ToArray();
        Assert.Equal(2, paths.Length);
        var markers = saved.GetReader();
        while (markers.MoveNext() && markers.Op != DrawOp.FillCircleUnion) { }
        Assert.Equal(DrawOp.FillCircleUnion, markers.Op);
        Assert.Equal(data.Length, markers.GetPoints().Length);
        Assert.True(paths.SequenceEqual(repeated.Resources.OfType<VectorPath>()));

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
}
