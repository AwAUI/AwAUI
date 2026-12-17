using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics.UnitTests;

public class PrimitiveBatchTests
{
    [Fact]
    public void Warm_direct_frame_with_stable_resources_records_without_allocating()
    {
        using var dc = new DrawingContext();
        var rects = new[] { new Rect(1, 2, 3, 4), new Rect(5, 6, 7, 8) };
        var points = new[] { new Point(1, 2), new Point(3, 4), new Point(5, 6) };
        var stroke = new Stroke(1);
        CircleInstance[] dots = [new(points[0], 2, Color.Black), new(points[1], 3, Color.White)];
        LineSegment[] lines = [new(points[0], points[1]), new(points[2], points[0])];
        DrawingContext.FrameBuffer frame = default;
        void Record()
        {
            dc.ResetForFrame(ref frame);
            dc.FillCircle(points[0], 2, Color.White);
            dc.FillRects(rects, Color.Black);
            dc.FillCircles(points, 3, Color.White);
            dc.DrawPolyline(points, Color.White, stroke);
            dc.FillCircles(dots);
            dc.FillCircleUnion(points, 4, Color.Black);
            dc.FillRoundRects(rects, 2, Color.White);
            dc.DrawLines(lines, Color.Black, stroke);
            dc.FinishReusing(ref frame);
        }
        for (int i = 0; i < 16; i++) Record();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) Record();
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, delta);
    }

    [Fact]
    public void Independent_batches_split_and_own_data_but_a_large_union_is_one_draw()
    {
        const int n = 34000;
        var circles = new CircleInstance[n];
        var segments = new LineSegment[n];
        var rects = new Rect[n];
        var centers = new Point[n];
        for (int i = 0; i < n; i++)
        {
            centers[i] = new Point(i, 1);
            circles[i] = new(centers[i], i % 3 + 1, Color.Black);
            segments[i] = new(centers[i], new Point(i, 3));
            rects[i] = new Rect(i, 1, 2, 4);
        }
        using var dc = new DrawingContext();
        dc.FillCircles(circles);
        dc.DrawLines(segments, Color.White, new Stroke(1));
        dc.FillRoundRects(rects, 1, Color.Black);
        dc.FillCircleUnion(centers, 2, Color.Black);
        Array.Clear(circles);
        Array.Clear(segments);
        Array.Clear(rects);
        Array.Clear(centers);
        var reader = dc.Finish().GetReader();
        int dots = 0, edges = 0, bars = 0, unions = 0;
        while (reader.MoveNext())
        {
            switch (reader.Op)
            {
                case DrawOp.FillCircleInstances:
                    foreach (var item in reader.GetCircleInstances()) Assert.Equal((float)dots++, item.Center.X);
                    break;
                case DrawOp.DrawLines:
                    foreach (var item in reader.GetLines()) Assert.Equal((float)edges++, item.P1.X);
                    break;
                case DrawOp.FillRoundRects:
                    foreach (var item in reader.GetRects()) Assert.Equal((float)bars++, item.X);
                    break;
                case DrawOp.FillPath:
                    unions++;
                    var path = reader.GetResource<VectorPath>(reader.Read<FillPathCmd>().PathRef);
                    Assert.Equal(n * 13, path.Points.Length);
                    Assert.Equal(n + 1f, path.Points[^1].X);
                    break;
                default: Assert.Fail(reader.Op.ToString()); break;
            }
        }
        Assert.Equal((n, n, n, 1), (dots, edges, bars, unions));
    }

    [Fact]
    public void Invalid_items_and_transparent_colors_do_not_change_transformed_clipped_bounds()
    {
        var valid = new Point(4, 5);
        var bad = new Point(float.NaN, 7);
        var stroke = new Stroke(2, StrokeCap.Butt);
        using var dc = new DrawingContext();
        using var scalar = new DrawingContext();
        foreach (var ctx in new[] { dc, scalar })
        {
            ctx.ClipRect(new Rect(0, 0, 15, 21));
            ctx.Translate(3, 4);
        }
        dc.FillCircles([new(bad, 5, Color.White), new(valid, 4, Color.Black), new(valid, 10, default), new(valid, -1, Color.Black)]);
        dc.DrawLines([new(valid, bad), new(valid, valid), new(valid, new(20, 10))], Color.Black, stroke);
        dc.FillRoundRects([Rect.Empty, new Rect(1, 4, 5, 10)], 2, Color.Black);
        dc.FillCircleUnion([valid, bad], 8, Color.White);
        scalar.FillCircle(valid, 4, Color.Black);
        scalar.DrawLine(valid, new(20, 10), Color.Black, stroke);
        scalar.FillRoundRect(new RoundRect(new Rect(1, 4, 5, 10), 2), Color.Black);
        var actual = dc.Finish();
        var expected = scalar.Finish();
        Assert.Equal(expected.CommandCount, actual.CommandCount);
        Assert.Equal(expected.Bounds, actual.Bounds);
    }

    [Fact]
    public void Reusing_a_frame_after_a_bitmap_write_captures_its_new_version()
    {
        using var bitmap = new Bitmap(new PixelSize(2, 2));
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer frame = default;
        ulong Record()
        {
            dc.ResetForFrame(ref frame);
            dc.DrawImage(bitmap, new Rect(1, 2, 3, 4));
            return dc.FinishReusing(ref frame).ContentHash;
        }
        var first = Record();
        Assert.Equal(first, Record());
        bitmap.Clear(Color.Black);
        Assert.NotEqual(first, Record());
    }

    [Fact]
    public void Large_batches_split_without_truncation_and_do_not_borrow_the_input()
    {
        using var dc = new DrawingContext();
        const int n = 70000;
        var points = new Point[n];
        var rects = new Rect[n];
        for (int i = 0; i < n; i++)
        {
            points[i] = new Point(i, 1);
            rects[i] = new Rect(i, 2, 1, 1);
        }
        dc.FillRects(rects, Color.Black);
        dc.FillCircles(points, 2, Color.White);
        Array.Clear(points);
        Array.Clear(rects);
        var list = dc.Finish();
        Assert.Empty(list.Resources);
        var reader = list.GetReader();
        int rectangles = 0, circles = 0;
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.FillRects)
            {
                Assert.Equal(0, circles);
                foreach (var r in reader.GetRects()) Assert.Equal(new Rect(rectangles++, 2, 1, 1), r);
            }
            else
            {
                Assert.Equal(DrawOp.FillCircles, reader.Op);
                Assert.Equal(2f, reader.Read<FillBatchCmd>().Radius);
                foreach (var p in reader.GetPoints()) Assert.Equal(new Point(circles++, 1), p);
            }
        }
        Assert.Equal(n, rectangles);
        Assert.Equal(n, circles);
    }

    [Fact]
    public void Batches_discard_bad_items_and_keep_scalar_clipped_bounds()
    {
        Rect[] rects = [default, new Rect(-1, 2, 3, 4), new Rect(1, 1, float.PositiveInfinity, 1), new Rect(10, 1, 5, 5)];
        Point[] points = [new(10, 4), new(float.NaN, 0), new(6, 9)];
        using var batch = new DrawingContext();
        using var scalar = new DrawingContext();
        foreach (var dc in new[] { batch, scalar })
        {
            dc.Translate(1.25f, 2);
            dc.ClipRect(new Rect(1, 1, 5, 6));
        }
        batch.FillRects(rects, Color.White);
        batch.FillCircles(points, 1, Color.White);
        batch.DrawPolyline(points, Color.Black, new Stroke(2));
        foreach (var r in rects) scalar.FillRect(r, Color.White);
        foreach (var p in points) scalar.FillCircle(p, 1, Color.White);
        var actual = batch.Finish();
        Assert.Empty(actual.Resources);
        Assert.Equal(scalar.Finish().Bounds, actual.Bounds);
    }

    [Fact]
    public void Direct_frame_reuse_preserves_retained_nested_lists_and_resource_identity()
    {
        DrawingContext.FrameBuffer frame = default;
        using var dc = new DrawingContext();
        var a = new Stroke(1);
        var b = new Stroke(2);
        DisplayList Record(int x, Stroke stroke)
        {
            dc.ResetForFrame(ref frame, 64);
            dc.Save();
            dc.DrawPolyline([new Point(x, 2), new Point(20, 4), new Point(30, 20)], Color.Black, stroke);
            dc.FillCircle(new Point(x, 3), 2, Color.White);
            return dc.FinishReusing(ref frame);
        }
        var first = Record(1, a);
        var hash = first.ContentHash;
        var bytes = first.CommandBytes.ToArray();
        using var parent = new DrawingContext();
        parent.DrawDisplayList(first);
        var saved = Assert.IsType<DisplayList>(Assert.Single(parent.Finish().Resources));
        var second = Record(2, a);
        Assert.Same(first, second);
        Assert.NotEqual(hash, second.ContentHash);
        Assert.Equal(4, second.CommandCount);
        var third = Record(3, b);
        Assert.Same(b, Assert.Single(third.Resources));
        Assert.Same(a, Assert.Single(saved.Resources));
        Assert.True(saved.CommandBytes.SequenceEqual(bytes));
        Assert.Equal(hash, saved.ContentHash);
    }

    [Fact]
    public void Owned_storage_survives_growth_reuse_and_aborted_recordings()
    {
        using var dc = new DrawingContext();
        var points = new Point[40000];
        dc.ResetForRetained(128);
        dc.FillCircles(points, 1, Color.White);
        var retained = dc.FinishKeepingBuffer();
        var bytes = retained.CommandBytes.ToArray();
        dc.ResetForRetained(bytes.Length);
        dc.FillCircles(points, 2, Color.Black);
        var other = dc.Finish();
        Assert.NotEqual(retained.ContentHash, other.ContentHash);
        DrawingContext.FrameBuffer frame = default;
        dc.ResetForFrame(ref frame);
        dc.FillRects([new Rect(1, 2, 3, 4)], Color.Black);
        dc.ResetForPool();
        dc.Reset();
        dc.FillCircles(points, 3, Color.White);
        dc.Finish();
        Assert.True(retained.CommandBytes.SequenceEqual(bytes));
    }
}
