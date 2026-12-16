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
        DrawingContext.FrameBuffer frame = default;
        void Record()
        {
            dc.ResetForFrame(ref frame);
            dc.FillCircle(points[0], 2, Color.White);
            dc.FillRects(rects, Color.Black);
            dc.FillCircles(points, 3, Color.White);
            dc.DrawPolyline(points, Color.White, stroke);
            dc.FinishReusing(ref frame);
        }
        for (int i = 0; i < 16; i++) Record();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) Record();
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, delta);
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
