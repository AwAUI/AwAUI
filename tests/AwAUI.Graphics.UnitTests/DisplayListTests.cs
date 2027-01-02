using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics.UnitTests;

public class DisplayListTests
{
    [Fact]
    public void Reused_frame_refreshes_bounds_commands_and_hash_without_mutating_a_saved_child()
    {
        DrawingContext.FrameBuffer buffer = default;
        var dc = new DrawingContext();
        dc.FillRect(new Rect(1, 2, 3, 4), Color.Black);
        var frame = dc.FinishReusing(ref buffer);
        ulong original = frame.ContentHash;
        uint version = frame.CommandRevision;
        var parent = new DrawingContext();
        parent.DrawDisplayList(frame);
        var saved = (DisplayList)parent.Finish().Resources[0];
        dc.Reset();
        dc.FillRect(new Rect(3, 4, 5, 6), Color.White);
        dc.FillRect(new Rect(0, 0, 10, 12), Color.Black);
        var next = dc.FinishReusing(ref buffer);
        Assert.Same(frame, next);
        Assert.NotEqual(version, next.CommandRevision);
        Assert.NotEqual(original, next.ContentHash);
        Assert.Equal(2, next.CommandCount);
        Assert.NotEqual(saved.Bounds, next.Bounds);
        Assert.Equal(1, saved.CommandCount);
        Assert.Equal(original, saved.ContentHash);
    }

    [Fact]
    public void Borrowed_frame_changes_children_without_overwriting_readers_or_saved_slices()
    {
        static DisplayList Child(Color color)
        {
            using var child = new DrawingContext();
            child.FillRect(new Rect(0, 0, 2, 2), color);
            return child.Finish();
        }

        var a = Child(Color.Black);
        var b = Child(Color.White);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer buffer = default;
        DisplayList Draw(DisplayList first, DisplayList? second = null)
        {
            dc.ResetForFrame(ref buffer);
            dc.DrawDisplayList(first);
            if (second is not null) dc.DrawDisplayList(second);
            return dc.FinishReusing(ref buffer);
        }

        var frame = Draw(a);
        ulong hash = frame.ContentHash;
        Assert.Same(frame, Draw(b));
        Assert.NotEqual(hash, frame.ContentHash);
        var published = frame.Resources;
        Assert.Same(frame, Draw(a));
        Assert.Same(b, Assert.Single(published));
        var saved = DisplayListSlicing.TruncateBalanced(frame, 1);
        Assert.Same(frame, Draw(b));
        Assert.Same(a, Assert.Single(saved.Resources));
        Assert.Equal(hash, saved.ContentHash);
        using var parent = new DrawingContext();
        parent.DrawDisplayList(frame);
        var nested = Assert.IsType<DisplayList>(Assert.Single(parent.Finish().Resources));
        Assert.Same(frame, Draw(a, b));
        Assert.Same(b, Assert.Single(nested.Resources));
        var both = frame.Resources;
        Assert.Same(frame, Draw(b, a));
        Assert.Same(a, both[0]);
        Assert.Same(b, both[1]);
        Assert.Same(b, frame.Resources[0]);
        Assert.Same(a, frame.Resources[1]);
        Assert.Same(frame, Draw(a));
        Assert.Same(a, Assert.Single(frame.Resources));
        Assert.Equal(hash, frame.ContentHash);
    }

    [Fact]
    public void Alternating_lengths_only_reuse_private_resources_of_the_retired_slot()
    {
        using var dc = new DrawingContext();
        using var a = new DrawingContext();
        a.FillRect(new Rect(0, 0, 1, 1), Color.Black);
        using var b = new DrawingContext();
        b.FillRect(new Rect(1, 0, 1, 1), Color.White);
        var black = a.Finish();
        var white = b.Finish();
        using var c = new DrawingContext();
        c.FillRect(new Rect(2, 0, 1, 1), Color.Black);
        var third = c.Finish();
        var slots = new DrawingContext.FrameBuffer[2];
        DisplayList Record(int index, int count)
        {
            dc.ResetForFrame(ref slots[index]);
            dc.DrawDisplayList(index == 0 ? black : white);
            if (count >= 2) dc.DrawDisplayList(index == 0 ? white : black);
            if (count == 3) dc.DrawDisplayList(third);
            return dc.FinishReusing(ref slots[index]);
        }
        var left = Record(0, 1);
        var right = Record(1, 2);
        var saved = DisplayListSlicing.TruncateBalanced(right, 2);
        var retained = left.Resources;
        // Simultaneous demand for the same length must not steal a live slot's table.
        for (int i = 0; i < 10; i++)
        {
            Assert.Same(right, Record(1, 1));
            Assert.Same(left, Record(0, 2));
            var reader = right.GetReader();
            Assert.True(reader.MoveNext());
            Assert.Same(white, reader.GetResource<DisplayList>(0));
            Assert.Same(right, Record(1, 2));
            Assert.Same(left, Record(0, 1));
        }
        // Rotate three lengths between the two live slots and the single spare per size.
        void Rotate()
        {
            Record(1, 3);
            Record(0, 2);
            Record(1, 1);
            Record(0, 3);
            Record(1, 2);
            Record(0, 1);
        }
        Rotate();
        Rotate();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++) Rotate();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, bytes);
        Assert.Same(black, Assert.Single(retained));
        Assert.Same(white, saved.Resources[0]);
        Assert.Same(black, saved.Resources[1]);
        Assert.Same(black, Assert.Single(left.Resources));
        Assert.Same(white, right.Resources[0]);
        Assert.Same(black, right.Resources[1]);
    }

    [Fact]
    public void New_bitmap_in_a_reused_slot_captures_the_recorded_version()
    {
        using var dc = new DrawingContext();
        using var bitmap = new Bitmap(new PixelSize(2, 2));
        DrawingContext.FrameBuffer buffer = default;
        dc.ResetForFrame(ref buffer);
        dc.DrawPolyline([new Point(1, 0), new Point(2, 1)], Color.Black, new Stroke(1));
        _ = dc.FinishReusing(ref buffer);
        DisplayList Image()
        {
            dc.ResetForFrame(ref buffer);
            dc.DrawImage(bitmap, new Rect(0, 0, 2, 2));
            return dc.FinishReusing(ref buffer);
        }
        var image = Image();
        var saved = DisplayListSlicing.TruncateBalanced(image, 1);
        ulong before = image.ContentHash;
        bitmap.Invalidate();
        Assert.Equal(before, saved.ContentHash);
        Assert.NotEqual(before, Image().ContentHash);
    }

    [Fact]
    public void Records_commands_in_order_and_reads_payloads_back()
    {
        var dc = new DrawingContext();
        dc.Save();
        dc.Translate(10, 20);
        dc.FillRect(new Rect(0, 0, 5, 5), Color.Parse("#ff0000"));
        dc.Restore();
        var list = dc.Finish();

        var r = list.GetReader();
        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.Save, r.Op);
        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.Translate, r.Op);
        var t = r.Read<TranslateCmd>();
        Assert.Equal(10, t.Dx); Assert.Equal(20, t.Dy);
        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.FillRect, r.Op);
        var f = r.Read<FillRectCmd>();
        Assert.Equal(new Rect(0, 0, 5, 5), f.Rect);
        Assert.True(f.Paint.IsSolid);
        Assert.Equal(Color.Parse("#ff0000"), f.Paint.Color);
        Assert.Equal(DrawFlags.AntiAlias, r.Flags);
        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.Restore, r.Op);
        Assert.False(r.MoveNext());
        Assert.Equal(4, list.CommandCount);
    }

    [Fact]
    public void Bounds_are_conservative_and_follow_transform_and_clip()
    {
        var dc = new DrawingContext();
        dc.Translate(100, 0);
        dc.FillRect(new Rect(0, 0, 10, 10), Color.Black);
        dc.ClipRect(new Rect(0, 0, 5, 5));
        dc.FillRect(new Rect(0, 0, 50, 50), Color.Black);
        var list = dc.Finish();
        Assert.Equal(new Rect(100, 0, 10, 10), list.Bounds);
    }

    [Fact]
    public void Disjoint_fractional_clip_and_fill_preserves_clip_edge_bounds()
    {
        var dc = new DrawingContext();
        dc.ClipRect(new Rect(0, 0, 5.4f, 8));
        dc.FillRect(new Rect(5.45f, 1, 4, 4), Color.FromRgb(222, 36, 3));
        var list = dc.Finish();

        Assert.False(list.Bounds.IsEmpty);
        Assert.True(list.Bounds.Left >= 0 && list.Bounds.Right == 5.4f, list.Bounds.ToString());
        Assert.Equal(1f, list.Bounds.Top);
        Assert.Equal(5f, list.Bounds.Bottom);
    }

    [Theory]
    [InlineData(5.5f)]
    [InlineData(5f)]
    public void Exact_touch_between_clip_and_fill_preserves_non_empty_bounds(float edge)
    {
        var dc = new DrawingContext();
        dc.ClipRect(new Rect(0, 0, edge, 8));
        dc.FillRect(new Rect(edge, 1, 4, 4), Color.Black);
        var list = dc.Finish();

        Assert.False(list.Bounds.IsEmpty);
        Assert.Equal(edge, list.Bounds.Right);
        Assert.Equal(1f, list.Bounds.Top);
        Assert.Equal(5f, list.Bounds.Bottom);
    }

    [Fact]
    public void Double_subpixel_clip_preserves_non_empty_bounds()
    {
        var dc = new DrawingContext();
        dc.ClipRect(new Rect(0, 0, 5.4f, 8));
        dc.ClipRect(new Rect(5.42f, 0, 4, 8));
        dc.FillRect(new Rect(5.45f, 1, 4, 4), Color.Black);
        var list = dc.Finish();

        Assert.False(list.Bounds.IsEmpty);
        Assert.Equal(5.4f, list.Bounds.Right);
        Assert.Equal(1f, list.Bounds.Top);
        Assert.Equal(5f, list.Bounds.Bottom);
    }

    [Fact]
    public void Non_empty_list_with_subpixel_clipped_sibling_extends_bounds_to_clip_edge()
    {
        var dc = new DrawingContext();
        dc.ClipRect(new Rect(0, 0, 5.4f, 8));
        dc.FillRect(new Rect(0, 1, 2, 4), Color.FromRgb(0, 0, 255));
        dc.FillRect(new Rect(5.45f, 1, 4, 4), Color.FromRgb(222, 36, 3));
        var list = dc.Finish();

        Assert.False(list.Bounds.IsEmpty);
        Assert.Equal(0f, list.Bounds.Left);
        Assert.Equal(5.4f, list.Bounds.Right);
        Assert.Equal(1f, list.Bounds.Top);
        Assert.Equal(5f, list.Bounds.Bottom);
    }

    [Fact]
    public void Truly_empty_clip_or_non_drawing_commands_keep_empty_bounds()
    {
        var emptyClip = new DrawingContext();
        emptyClip.ClipRect(new Rect(5.4f, 0, 0, 8));
        emptyClip.FillRect(new Rect(0, 0, 10, 10), Color.Black);
        Assert.True(emptyClip.Finish().Bounds.IsEmpty);

        var annotateOnly = new DrawingContext();
        annotateOnly.Annotate(42);
        var list = annotateOnly.Finish();
        Assert.False(list.IsEmpty);
        Assert.True(list.Bounds.IsEmpty);
    }

    [Fact]
    public void Layers_preserve_subpixel_clip_bounds_across_push_and_pop()
    {
        // 普通图层带亚像素 Bounds
        var plain = new DrawingContext();
        plain.ClipRect(new Rect(0, 0, 5.4f, 8));
        plain.PushLayer(new LayerOptions(0.5f, BlendMode.SrcOver, new Rect(5.45f, 1, 4, 4)));
        plain.FillRect(new Rect(5.45f, 1, 4, 4), Color.Black);
        plain.PopLayer();
        var plainList = plain.Finish();
        Assert.False(plainList.Bounds.IsEmpty);
        Assert.Equal(5.4f, plainList.Bounds.Right);

        // 滤镜图层外层带亚像素裁剪
        var filtered = new DrawingContext();
        filtered.ClipRect(new Rect(0, 0, 5.4f, 8));
        filtered.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, new Rect(5.45f, 1, 4, 4), new Filter(FilterOperation.Grayscale(1))));
        filtered.FillRect(new Rect(5.45f, 1, 4, 4), Color.Black);
        filtered.PopLayer();
        var filteredList = filtered.Finish();
        Assert.False(filteredList.Bounds.IsEmpty);
        Assert.Equal(5.4f, filteredList.Bounds.Right);

        // 透视图层外层带亚像素裁剪
        var perspective = new DrawingContext();
        perspective.ClipRect(new Rect(0, 0, 5.4f, 8));
        perspective.PushPerspectiveLayer(Matrix4x4.Identity, new LayerOptions(1f, BlendMode.SrcOver, new Rect(5.45f, 1, 4, 4)));
        perspective.FillRect(new Rect(5.45f, 1, 4, 4), Color.Black);
        perspective.PopLayer();
        var perspList = perspective.Finish();
        Assert.False(perspList.Bounds.IsEmpty);
        Assert.Equal(5.4f, perspList.Bounds.Right);
    }

    [Fact]
    public void Multi_level_nested_display_lists_preserve_subpixel_clip_bounds()
    {
        var inner = new DrawingContext();
        inner.ClipRect(new Rect(0, 0, 5.4f, 8));
        inner.FillRect(new Rect(5.45f, 1, 4, 4), Color.Black);
        var innerList = inner.Finish();

        var middle = new DrawingContext();
        middle.ClipRect(new Rect(5.48f, 0, 6, 8));
        middle.DrawDisplayList(innerList);
        var middleList = middle.Finish();

        Assert.False(middleList.Bounds.IsEmpty);
        Assert.Equal(5.48f, middleList.Bounds.Left);
        Assert.Equal(1f, middleList.Bounds.Top);
        Assert.Equal(5f, middleList.Bounds.Bottom);
    }

    [Fact]
    public void Stroke_bounds_include_miter_outset()
    {
        var dc = new DrawingContext();
        dc.StrokeRect(new Rect(10, 10, 10, 10), Color.Black, new Stroke(2, join: StrokeJoin.Miter, miterLimit: 4));
        var b = dc.Finish().Bounds;
        Assert.True(b.Left <= 6 && b.Right >= 24);
    }

    [Fact]
    public void Unbalanced_save_and_layers_are_closed_automatically()
    {
        var dc = new DrawingContext();
        dc.Save();
        dc.PushLayer(new LayerOptions(0.5f));
        dc.FillRect(new Rect(0, 0, 1, 1), Color.Black);
        var list = dc.Finish();
        var ops = Ops(list);
        Assert.Equal(new[] { DrawOp.Save, DrawOp.PushLayer, DrawOp.FillRect, DrawOp.PopLayer, DrawOp.Restore }, ops);
    }

    [Fact]
    public void Mismatched_restore_throws()
    {
        var dc = new DrawingContext();
        dc.PushLayer(new LayerOptions(0.5f));
        Assert.Throws<InvalidOperationException>(() => dc.Restore());
    }

    [Fact]
    public void Invisible_and_degenerate_draws_are_dropped()
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 0, 10), Color.Black);
        dc.FillRect(new Rect(0, 0, 10, 10), Color.Transparent);
        dc.FillRect(new Rect(float.NaN, 0, 10, 10), Color.Black);
        dc.StrokeRect(new Rect(0, 0, 10, 10), Color.Black, new Stroke(0));
        dc.Translate(0, 0);
        Assert.True(dc.Finish().IsEmpty);
    }

    [Fact]
    public void Indexed_resources_keep_identity_and_order_when_context_is_reused()
    {
        using var dc = new DrawingContext();
        var strokes = Enumerable.Range(0, 64).Select(_ => new Stroke(1)).ToArray();
        var rect = new Rect(1, 2, 10, 20);
        foreach (int count in new[] { 64, 3, 5, 6, 64 })
        {
            dc.ResetForPool();
            Array.Reverse(strokes);
            for (int i = 0; i < count; i++) dc.StrokeRect(rect, Color.Black, strokes[i]);
            for (int i = count - 1; i >= 0; i--) dc.StrokeRect(rect, Color.White, strokes[i]);
            var list = dc.FinishKeepingBuffer();
            Assert.Equal(count, list.Resources.Count);
            var reader = list.GetReader();
            for (int i = 0; i < 2 * count; i++)
            {
                Assert.True(reader.MoveNext());
                int expected = i < count ? i : 2 * count - 1 - i;
                Assert.Equal(expected, reader.Read<StrokeRectCmd>().StrokeRef);
                Assert.Same(strokes[expected], list.Resources[expected]);
            }
        }
    }

    [Fact]
    public void Ellipses_skip_invisible_source_over_but_preserve_clear_geometry()
    {
        using var dc = new DrawingContext();
        var rect = new Rect(-1.25f, 3.625f, 17.5f, 8.25f);
        dc.FillEllipse(rect, default(Color));
        dc.FillCircle(rect.Center, 2, new Paint(default(Color)));
        dc.FillEllipse(rect, default(Paint));
        dc.FillEllipse(rect, new Paint(default(Color), BlendMode.Clear, antiAlias: false));
        var list = dc.Finish();
        Assert.Equal(1, list.CommandCount);
        var reader = list.GetReader();
        Assert.True(reader.MoveNext());
        Assert.Equal(DrawOp.FillEllipse, reader.Op);
        Assert.Equal(DrawFlags.None, reader.Flags);
        var cmd = reader.Read<FillEllipseCmd>();
        Assert.Equal(BlendMode.Clear, cmd.Paint.BlendMode);
        Assert.Empty(list.Resources);
        Assert.Equal(rect, cmd.Rect);
        Assert.Equal(rect, list.Bounds);
    }

    [Fact]
    public void Axis_aligned_bounds_match_the_four_transformed_corners()
    {
        var rect = new Rect(-10.1f, 20.3f, 31.4f, 5.8f);
        foreach (float scale in new[] { -2f, 0f, 1f, 1.25f })
        {
            var m = Matrix3x2.CreateScale(scale, -0.75f) * Matrix3x2.CreateTranslation(119.625f, 251.25f);
            var points = new[] { rect.TopLeft, rect.BottomLeft, rect.TopRight, rect.BottomRight }
                .Select(p => p.Transform(m)).ToArray();
            var expected = Rect.FromLTRB(points.Min(p => p.X), points.Min(p => p.Y),
                points.Max(p => p.X), points.Max(p => p.Y));
            Assert.Equal(expected, rect.TransformBounds(m));
        }
    }

    [Fact]
    public void Resources_are_deduplicated_by_reference()
    {
        var path = VectorPath.FromEllipse(new Rect(0, 0, 10, 10));
        var stroke = new Stroke(1);
        var dc = new DrawingContext();
        dc.FillPath(path, Color.Black);
        dc.StrokePath(path, Color.Black, stroke);
        dc.StrokePath(path, Color.White, stroke);
        var list = dc.Finish();
        Assert.Equal(2, list.Resources.Count);
    }

    [Fact]
    public void Gradient_brushes_are_stored_as_resources_and_solid_colors_inline()
    {
        var brush = new LinearGradientBrush(new Point(0, 0), new Point(1, 0),
            new[] { new GradientStop(0, Color.Black), new GradientStop(1, Color.White) });
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 1, 1), brush);
        var list = dc.Finish();
        var r = list.GetReader();
        r.MoveNext();
        var cmd = r.Read<FillRectCmd>();
        Assert.False(cmd.Paint.IsSolid);
        Assert.Same(brush, r.GetBrush(cmd.Paint));
    }

    [Fact]
    public void Nested_display_list_bounds_are_transformed()
    {
        var inner = new DrawingContext();
        inner.FillRect(new Rect(0, 0, 10, 10), Color.Black);
        var child = inner.Finish();

        var dc = new DrawingContext();
        dc.Transform(Matrix3x2.CreateScale(2));
        dc.DrawDisplayList(child);
        Assert.Equal(new Rect(0, 0, 20, 20), dc.Finish().Bounds);
    }

    [Fact]
    public void Identical_recordings_have_identical_content_hash()
    {
        static DisplayList Make()
        {
            var dc = new DrawingContext();
            dc.FillRoundRect(new RoundRect(new Rect(0, 0, 10, 10), 3), Color.Parse("#336699"));
            return dc.Finish();
        }
        Assert.Equal(Make().ContentHash, Make().ContentHash);
    }

    [Fact]
    public void Slice_materializes_single_and_multiple_command_intervals()
    {
        var dc = new DrawingContext();
        int s0 = dc.CommandByteLength;
        dc.FillRect(new Rect(0, 0, 10, 10), Color.Parse("#ff0000"));
        int e0 = dc.CommandByteLength;

        dc.FillRect(new Rect(10, 0, 10, 10), Color.Parse("#00ff00"));

        int s1 = dc.CommandByteLength;
        dc.FillRect(new Rect(20, 0, 10, 10), Color.Parse("#0000ff"));
        int e1 = dc.CommandByteLength;

        var full = dc.Finish();

        var single = DisplayListSlicing.Slice(full, s0, e0);
        Assert.Equal(1, single.CommandCount);
        Assert.Equal(new[] { DrawOp.FillRect }, Ops(single));

        var multi = DisplayListSlicing.Slice(full, new[]
        {
            new CommandInterval(s0, e0),
            new CommandInterval(s1, e1),
        });
        Assert.Equal(2, multi.CommandCount);
        Assert.Equal(new[] { DrawOp.FillRect, DrawOp.FillRect }, Ops(multi));

        var r = multi.GetReader();
        Assert.True(r.MoveNext());
        Assert.Equal(Color.Parse("#ff0000"), r.Read<FillRectCmd>().Paint.Color);
        Assert.True(r.MoveNext());
        Assert.Equal(Color.Parse("#0000ff"), r.Read<FillRectCmd>().Paint.Color);
        Assert.False(r.MoveNext());

        Assert.Same(full, DisplayListSlicing.Slice(full, 0, full.CommandBytes.Length));
        Assert.True(DisplayListSlicing.Slice(full, s0, s0).IsEmpty);
    }

    [Fact]
    public void Adjacent_intervals_skip_empty_ranges_but_still_validate_each_boundary()
    {
        using var dc = new DrawingContext();
        for (int i = 0; i < 4; i++) dc.FillRect(new Rect(i, 0, 1, 1), Color.Black);
        var full = dc.Finish();
        int stride = full.CommandBytes.Length / 4;
        var adjacent = DisplayListSlicing.Slice(full, new CommandInterval[]
        {
            new(0, 0), new(stride, 2 * stride), new(0, 0), new(2 * stride, 4 * stride),
        });
        Assert.Equal(3, adjacent.CommandCount);
        Assert.True(full.CommandBytes.Slice(stride).SequenceEqual(adjacent.CommandBytes));
        Assert.Throws<InvalidOperationException>(() => DisplayListSlicing.Slice(full, new CommandInterval[]
        {
            new(0, 4), new(4, stride),
        }));
    }

    [Fact]
    public void Nested_slices_and_prefixes_read_and_hash_only_their_window()
    {
        using var dc = new DrawingContext();
        for (int i = 0; i < 8; i++) dc.FillRect(new Rect(i, 0, 1, 1), Color.Black);
        var full = dc.Finish();
        int stride = full.CommandBytes.Length / 8;
        var first = DisplayListSlicing.Slice(full, stride, 8 * stride);
        var nested = DisplayListSlicing.Slice(first, stride, 6 * stride);
        var prefix = DisplayListSlicing.TruncateBalanced(nested, 4);
        var direct = DisplayListSlicing.Slice(full, 2 * stride, 6 * stride);
        Assert.True(full.CommandBytes.Slice(2 * stride, 4 * stride).SequenceEqual(prefix.CommandBytes));
        Assert.Equal(direct.ContentHash, prefix.ContentHash);
        var reader = prefix.GetReader();
        int seen = 0;
        while (reader.MoveNext())
        {
            Assert.Equal(DrawOp.FillRect, reader.Op);
            Assert.Equal((float)(seen + 2), reader.Read<FillRectCmd>().Rect.X);
            seen++;
        }
        Assert.Equal(4, seen);
    }

    [Fact]
    public void Slice_of_reusable_commands_survives_overwrite()
    {
        using var dc = new DrawingContext();
        for (int i = 0; i < 256; i++) dc.FillRect(new Rect(i, 0, 1, 1), Color.Black);
        byte[]? buffer = null;
        var frame = dc.FinishReusing(ref buffer);
        int stride = frame.CommandBytes.Length / 256;
        var slice = DisplayListSlicing.Slice(frame, stride, frame.CommandBytes.Length);
        var expected = slice.CommandBytes.ToArray();
        var whole = DisplayListSlicing.Slice(frame, 0, frame.CommandBytes.Length);
        var prefix = DisplayListSlicing.TruncateBalanced(frame, frame.CommandCount);
        var expectedWhole = frame.CommandBytes.ToArray();
        Array.Clear(buffer!);
        Assert.True(whole.CommandBytes.SequenceEqual(expectedWhole));
        Assert.True(prefix.CommandBytes.SequenceEqual(expectedWhole));
        Assert.True(slice.CommandBytes.SequenceEqual(expected));
    }

    [Fact]
    public void Slicing_keeps_the_recorded_bitmap_version_after_invalidation()
    {
        using var dc = new DrawingContext();
        using var bitmap = new Bitmap(new PixelSize(2, 2));
        dc.DrawImage(bitmap, new Rect(0, 0, 2, 2));
        int end = dc.CommandByteLength;
        dc.FillRect(new Rect(3, 0, 1, 1), Color.Black);
        var full = dc.Finish();
        ulong before = DisplayListSlicing.Slice(full, 0, end).ContentHash;
        bitmap.Invalidate();
        var after = DisplayListSlicing.TruncateBalanced(full, 1);
        Assert.Equal(before, after.ContentHash);
        Assert.Same(bitmap, Assert.Single(after.Resources));
    }

    [Fact]
    public void Every_payload_is_four_byte_aligned()
    {
        unsafe
        {
            Assert.Equal(0, sizeof(PaintData) % 4);
            Assert.Equal(0, sizeof(FillRectCmd) % 4);
            Assert.Equal(0, sizeof(FillRoundRectCmd) % 4);
            Assert.Equal(0, sizeof(PushLayerCmd) % 4);
            Assert.Equal(0, sizeof(BoxShadowCmd) % 4);
            Assert.Equal(0, sizeof(AnnotationCmd) % 4);
        }
    }

    static DrawOp[] Ops(DisplayList list)
    {
        var result = new List<DrawOp>();
        var r = list.GetReader();
        while (r.MoveNext()) result.Add(r.Op);
        return result.ToArray();
    }
}
