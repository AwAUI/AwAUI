using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>
/// 并行条带光栅（<see cref="SoftwareRenderBackend.RasterThreads"/>）：大区域按行切成条带并行重放，结果必须与串行逐字节相同；
/// 含背景滤镜的帧与小区域退回串行。
/// </summary>
public class ParallelBandTests
{
    [Fact]
    public void Narrow_ordered_columns_preserve_intersections_across_grid_lines_and_fractional_edges()
    {
        var size = new PixelSize(1027, 397);
        using var a = new Bitmap(size);
        using var b = new Bitmap(size);
        var parallel = new RasterContext { MaxThreads = 4, AutoSchedule = true };
        var serial = new RasterContext();
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        var bars = new Rect[1024];
        try
        {
            for (int frame = 0; frame < 12; frame++)
            {
                dc.ResetForFrame(ref slot);
                for (int y = 7; y < 395; y += 29)
                    dc.FillRect(new Rect(2.35f, y, 1003.5f, 1.2f), Color.FromRgba(160, 0, 215, 135));
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int j = 0; j < bars.Length; j++)
                    {
                        float top = 44 + 30 * MathF.Sin(.032f * j + frame) + pass * .35f;
                        bars[j] = new Rect(j * .99f + .7f, top, .96f, 364.25f - top + j % 5);
                    }
                    dc.FillRects(bars, Color.FromRgba(160, 58, (byte)(33 + 56 * pass), 162));
                }
                var list = dc.FinishReusing(ref slot);
                var options = new RenderOptions(Color.Transparent);
                parallel.Render(list, a, 1, options);
                serial.Render(list, b, 1, options);
                for (int y = 0; y < size.Height; y++)
                    Assert.True(a.GetRow(y).SequenceEqual(b.GetRow(y)), $"frame {frame}, row {y}");
            }
        }
        finally { parallel.ReleasePooledResources(); serial.ReleasePooledResources(); }
    }

    [Fact]
    public void Alternating_stack_colors_match_serial_across_resizes_and_unordered_fallback()
    {
        var size = new PixelSize(1027, 397);
        using var a = new Bitmap(size);
        using var b = new Bitmap(size);
        var parallel = new RasterContext { MaxThreads = 4, AutoSchedule = true };
        var serial = new RasterContext();
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        try
        {
            for (int frame = 0; frame < 12; frame++)
            {
                dc.ResetForFrame(ref slot);
                bool ordered = frame % 3 != 1;
                int count = frame % 3 == 0 ? 803 : 1024;
                for (int i = 0; i < count; i++)
                {
                    float x = (ordered ? i : count - i) * .99f - .35f;
                    float mid = 144.3f + 20 * MathF.Sin(i * .05f + frame);
                    dc.FillRect(new Rect(x, mid, 1.4f, 340 - mid), Color.FromRgba(110, 80, 60, 185));
                    dc.FillRect(new Rect(x, mid - 98.7f, 1.4f, 100.2f), Color.FromRgba(6, 9, 160, 152));
                }
                var list = dc.FinishReusing(ref slot);
                var options = new RenderOptions(Color.Transparent);
                parallel.Render(list, a, 1, options);
                serial.Render(list, b, 1, options);
                Assert.Equal(ordered ? 3 : 0, parallel.LastHelpers);
                for (int y = 0; y < size.Height; y++)
                    Assert.True(a.GetRow(y).SequenceEqual(b.GetRow(y)), $"frame {frame}, row {y}");
            }
        }
        finally { parallel.ReleasePooledResources(); serial.ReleasePooledResources(); }
    }

    [Fact]
    public void Marker_edge_masks_close_each_contour_and_preserve_empty_rows()
    {
        var poly = new PolyList();
        for (int i = 0; i < 40; i++)
        {
            float y = i % 2 == 0 ? 0 : 48;
            poly.BeginContour();
            poly.Add(new Vector2(i, y));
            poly.Add(new Vector2(i + 3, y));
            poly.Add(new Vector2(i + 3, y + 16));
            poly.Add(new Vector2(i, y + 16));
        }
        var index = new Rasterizer.EdgeIndex();
        Assert.True(index.PrepareContours(poly, new PixelRect(0, 0, 64, 64)));
        for (int i = 0; i < 40; i++) Assert.Equal(i * 4, (int)index.Successors[4 * i + 3]);
        Assert.False(index.Band(16).ContainsAnyExcept(0UL));
        Assert.False(index.Band(32).ContainsAnyExcept(0UL));
        Assert.Equal(40, index.Band(0).ToArray().Sum(bits => BitOperations.PopCount(bits)));
        Assert.Equal(40, index.Band(48).ToArray().Sum(bits => BitOperations.PopCount(bits)));
    }

    [Fact]
    public void Wait_pressure_subdivides_only_after_repeated_delays_and_recovers_when_quiet()
    {
        var pressure = new RasterContext.ColumnPressure();
        var area = new PixelRect(0, 0, 1200, 480);
        Assert.Equal(1, pressure.Plan(area, 1024, 4));
        for (int i = 0; i < 8; i++) pressure.Observe(100, 0, i == 2 ? 90 : 0, 90, 200);
        Assert.Equal(1, pressure.Plan(area, 1024, 4));
        for (int i = 0; i < 8; i++) pressure.Observe(100, 0, 40, 40, 300);
        Assert.Equal(2, pressure.Plan(area, 1024, 4));
        for (int i = 0; i < 8; i++) pressure.Observe(100, 0, 25, 25, 300);
        Assert.Equal(2, pressure.Plan(area, 1024, 4));
        for (int i = 0; i < 8; i++) pressure.Observe(100, 0, 25, 50, 300);
        Assert.Equal(3, pressure.Plan(area, 1024, 4));
        for (int i = 0; i < 64; i++) pressure.Observe(100, 0, 0, 0, 300);
        Assert.Equal(1, pressure.Plan(area, 1024, 4));
    }

    [Fact]
    public void Long_repeated_joins_back_off_then_retry_without_affecting_a_different_chart()
    {
        RasterContext.ColumnPressure pressure = default;
        var size = new PixelRect(0, 0, 1200, 480);
        long duration = System.Diagnostics.Stopwatch.Frequency / 100;
        pressure.Plan(size, 1024, 4);
        for (int i = 0; i < 8; i++) pressure.Observe(duration, i < 2 ? duration / 2 : 0, duration / 2, duration / 2, duration);
        Assert.True(pressure.Cooldown());
        for (int i = 0; i < 32; i++) pressure.Cooldown();
        Assert.False(pressure.Cooldown());
        for (int i = 0; i < 8; i++) pressure.Observe(duration, duration, duration, duration, duration);
        pressure.Plan(size, 512, 4);
        Assert.False(pressure.Cooldown());
    }

    [Fact]
    public void Scatter_reuses_projection_but_invalidates_changed_membership_and_failed_builds()
    {
        var size = new PixelSize(1200, 480);
        using var a = new Bitmap(size);
        using var b = new Bitmap(size);
        var parallel = new RasterContext { MaxThreads = 4 };
        var serial = new RasterContext();
        var points = new Point[1024];
        var items = new CircleInstance[1024];
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        try
        {
            for (int frame = 0; frame < 7; frame++)
            {
                dc.ResetForFrame(ref slot);
                for (int i = 0; i < points.Length; i++)
                {
                    float x = (i * 71) % 1198 + .25f;
                    points[i] = new Point(x, 184 + i % 18 + frame);
                    items[i] = new CircleInstance(new Point(x, 188 + frame), 3.5f,
                        Color.FromRgba(127, (byte)(i + frame), 34, 125));
                }
                if (frame == 2) points[1] = new Point(300.5f, 207);
                if (frame == 3) items[800] = new CircleInstance(new Point(580, 150), 420, Color.White);
                if (frame == 5) items[700] = new CircleInstance(new Point(899.5f, 230), 11, Color.White);
                dc.FillCircles(points, 2.5f, Color.Black);
                dc.FillCircles(items);
                var list = dc.FinishReusing(ref slot);
                var options = new RenderOptions(Color.Transparent);
                parallel.Render(list, a, 1, options);
                serial.Render(list, b, 1, options);
                if (frame == 1) Assert.Equal(2, parallel.ReusedCircleCommands);
                if (frame == 4) Assert.Equal(0, parallel.ReusedCircleCommands);
                for (int y = 0; y < size.Height; y++)
                    Assert.True(a.GetRow(y).SequenceEqual(b.GetRow(y)), $"frame {frame}, row {y}");
            }
        }
        finally { parallel.ReleasePooledResources(); serial.ReleasePooledResources(); }
    }

    [Fact]
    public void Heavy_columns_start_first_and_changing_the_partition_discards_the_order()
    {
        RasterContext.ColumnPressure pressure = default;
        pressure.Plan(new PixelRect(0, 0, 1200, 480), 1024, 4);
        pressure.BeginOrder(4);
        pressure.Rank(0, 10);
        pressure.Rank(1, 80);
        pressure.Rank(2, 50);
        pressure.Rank(3, 80);
        Assert.Equal(new[] { 1, 3, 2, 0 }, Enumerable.Range(0, 4).Select(i => pressure.Job(i, 4)));
        Assert.Equal(0, pressure.Job(0, 8));
        pressure.Plan(new PixelRect(0, 0, 980, 480), 1024, 4);
        Assert.Equal(0, pressure.Job(0, 4));
    }

    [Fact]
    public void A_single_preemption_cannot_trigger_a_downward_trial_on_short_frames()
    {
        RasterContext.DispatchHistory history = default;
        long tick = System.Diagnostics.Stopwatch.Frequency / 10000;
        for (int i = 0; i < 1000; i++)
        {
            Assert.Equal(4, history.Select(7, 4));
            history.Observe(i % 23 == 0 ? 200 * tick : 2 * tick);
        }
    }

    [Fact]
    public void Feedback_ignores_one_stall_and_can_restore_a_helper_after_a_load_change()
    {
        RasterContext.DispatchHistory feedback = default;
        void Sample(int count, int ticks, int stall = -1)
        {
            for (int frame = 0; frame < count; frame++)
            {
                Assert.InRange(feedback.Select(5, 4), 1, 4);
                feedback.Observe((frame == stall ? 1000000L : ticks) * System.Diagnostics.Stopwatch.Frequency / 100000);
            }
        }
        Sample(9, 100, stall: 2);
        Sample(9, 102);
        Assert.Equal(4, feedback.Select(5, 4));
        Sample(9, 300);
        Sample(9, 180);
        Assert.Equal(3, feedback.Select(5, 4));
        Sample(9, 500);
        Sample(9, 300);
        Assert.Equal(4, feedback.Select(5, 4));
        Assert.Equal(2, feedback.Select(6, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Narrow_bars_respect_external_stride_and_paint_order(bool inverted)
    {
        const int width = 971, height = 391;
        var size = new PixelSize(width, height);
        using var backing = new Bitmap(new PixelSize(width + 7, height));
        backing.Clear(Color.White);
        int step = backing.RowBytes;
        using var image = Bitmap.Wrap(backing.Address + (inverted ? step * (height - 1) : 0), size,
            inverted ? -step : step, PixelFormat.Rgba8888);
        using var reference = new Bitmap(size);
        using var dc = new DrawingContext();
        using var scalar = new DrawingContext();
        var bars = new Rect[512];
        for (int pass = 0; pass < 3; pass++)
        {
            var color = Color.FromRgba(112, (byte)(70 * pass), 25, 147);
            for (int i = 0; i < bars.Length; i++)
            {
                int j = pass == 1 ? (i * 37) % bars.Length : i;
                bars[i] = new Rect(j * 1.85f - .4f, 1.25f + i % 50, pass == 2 ? 1.1f : .73f, 320.5f);
                scalar.FillRect(bars[i], color);
            }
            dc.FillRects(bars, color);
        }
        var ctx = new RasterContext { MaxThreads = 4 };
        var serial = new RasterContext();
        try
        {
            var options = new RenderOptions(Color.Transparent);
            ctx.Render(dc.Finish(), image, 1, options);
            serial.Render(scalar.Finish(), reference, 1, options);
            Assert.True(ctx.LastFrameBands > 1);
            for (int y = 0; y < height; y++)
            {
                Assert.True(image.GetRow(y).SequenceEqual(reference.GetRow(y)), $"row {y}");
                Assert.False(backing.GetRow(y)[(width * 4)..].ContainsAnyExcept((byte)255));
            }
        }
        finally { ctx.ReleasePooledResources(); serial.ReleasePooledResources(); }
    }

    [Fact]
    public void Shared_outlines_follow_in_place_edits_and_stroke_changes()
    {
        var size = new PixelSize(1061, 481);
        using var left = new Bitmap(size);
        using var right = new Bitmap(size);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        var points = Enumerable.Range(0, 640).Select(i => new Point(1.6f * i, 200 + 125 * MathF.Sin(i * .1f))).ToArray();
        var first = new Stroke(2.45f, StrokeCap.Round, StrokeJoin.Round);
        var second = new Stroke(3.25f, StrokeCap.Square, StrokeJoin.Bevel);
        var ctx = new RasterContext { MaxThreads = 4 };
        var serial = new RasterContext();
        try
        {
            for (int frame = 0; frame < 5; frame++)
            {
                dc.ResetForFrame(ref slot);
                if (frame == 2) points[412] = new Point(722.5f, 441.3f);
                dc.DrawPolyline(points, Color.White, frame < 3 ? first : second);
                dc.DrawPolyline(points.AsSpan(280), Color.FromRgba(100, 77, 38, 143), first);
                dc.FillCircleUnion(points, frame == 4 ? 4.25f : 2.5f, Color.FromRgba(60, 52, 144, 153));
                var list = dc.FinishReusing(ref slot);
                var options = new RenderOptions(Color.Transparent);
                ctx.Render(list, left, 1, options);
                serial.Render(list, right, 1, options);
                Assert.Equal(4, ctx.LastFrameBands);
                for (int y = 0; y < size.Height; y++)
                    Assert.True(left.GetRow(y).SequenceEqual(right.GetRow(y)), $"frame {frame}, row {y}");
            }
        }
        finally { ctx.ReleasePooledResources(); serial.ReleasePooledResources(); }
    }

    [Fact]
    public async Task Concurrent_targets_can_change_parallelism_and_dispose_with_jobs_still_queued()
    {
        // More active targets than shared lanes. Each submission replaces the
        // borrowed command buffer so a late callback must not replay it.
        var size = new PixelSize(771, 391);
        var full = new RenderOptions(Color.Transparent, new PixelRect(0, 0, size.Width, size.Height));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task DrawAsync(int worker)
        {
            using var serial = new SoftwareRenderBackend { RasterThreads = 1 };
            using var reference = (BitmapRenderTarget)serial.CreateOffscreenTarget(size, 1);
            using var backend = new SoftwareRenderBackend();
            using var dc = new DrawingContext();
            DrawingContext.FrameBuffer slot = default;
            var points = new Point[512];
            var stroke = new Stroke(1.75f, StrokeCap.Round, StrokeJoin.Round);
            await start.Task.ConfigureAwait(false);
            for (int cycle = 0; cycle < 4; cycle++)
            {
                using var actual = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 1);
                for (int i = 0; i < 8; i++)
                {
                    backend.RasterThreads = i switch { 2 => 1, 3 => 6, 5 => 2, _ => 4 };
                    dc.ResetForFrame(ref slot);
                    dc.FillRect(new Rect(0, 0, size.Width, size.Height), Color.FromRgb((byte)(worker + 1), (byte)i, (byte)cycle));
                    if ((i & 1) == 0)
                    {
                        for (int j = 0; j < points.Length; j++)
                            points[j] = new Point(j * 1.5f, 190 + 170 * MathF.Sin(j * .024f + i + worker));
                        dc.DrawPolyline(points, Color.White, stroke);
                        dc.FillCircleUnion(points, 2.5f, Color.FromRgba(64, 120, 190, 160));
                    }
                    var list = dc.FinishReusing(ref slot);
                    actual.Render(list, full);
                    reference.Render(list, full);
                    for (int y = 0; y < size.Height; y++)
                        Assert.True(actual.Bitmap.GetRow(y).SequenceEqual(reference.Bitmap.GetRow(y)));
                }
            }
        }
        var renders = Enumerable.Range(0, 6).Select(DrawAsync).ToArray();
        start.SetResult();
        await Task.WhenAll(renders).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Wide_batches_match_serial_at_fractional_and_overlapping_cuts(int mode)
    {
        var size = new PixelSize(997, 407);
        using var parallel = new SoftwareRenderBackend { RasterThreads = 4 };
        using var serial = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)parallel.CreateOffscreenTarget(size, 1);
        using var reference = (BitmapRenderTarget)serial.CreateOffscreenTarget(size, 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer frame = default;
        var paint = Color.FromRgba(199, 21, 53, 131);
        var alternate = Color.FromRgba(11, 49, 204, 179);
        var bars = new Rect[512];
        var points = new Point[1536];
        var items = new CircleInstance[points.Length];
        for (int step = 0; step < 6; step++)
        {
            dc.ResetForFrame(ref frame);
            dc.FillRect(new Rect(.3f, 102.5f, 900, 30), alternate);
            if (mode < 2)
            {
                for (int i = 0; i < bars.Length; i++)
                    bars[i] = new Rect((i * 13 + step) % 990 + .6f, i % 61 + .75f, i % 7 + .8f, 230 + i % 97);
                if (mode == 0) dc.FillRects(bars, paint);
                else dc.FillRoundRects(bars, 2.25f, paint);
            }
            else
            {
                for (int i = 0; i < points.Length; i++)
                {
                    points[i] = step switch
                    {
                        3 => new Point(248.5f, (i * 13) % 406),
                        4 => new Point((i * 17) % 1000, 102.5f),
                        _ => new Point((i * 17) % 1000, (i % 5) * 102 + step - 2)
                    };
                    items[i] = new CircleInstance(points[i], i % 5 + 1.25f, (i & 1) == 0 ? paint : alternate);
                }
                dc.FillCircles(points, step % 2 == 0 ? 3 : 2.75f, paint);
                if (mode == 3)
                {
                    // A diameter wider than two partitions takes the general path.
                    if (step == 5) items[17] = new CircleInstance(new Point(480, 201), 330f, alternate);
                    dc.FillCircles(items.AsSpan(0, 500));
                    dc.FillCircles(items.AsSpan(500));
                }
            }
            var list = dc.FinishReusing(ref frame);
            var options = new RenderOptions(Color.Transparent);
            target.Render(list, options);
            reference.Render(list, options);
            Assert.True(target.LastFrameBands > 1);
            if (mode != 3 || step != 5) Assert.True(target.LastFrameBands <= 4);
            for (int y = 0; y < size.Height; y++)
                Assert.True(reference.Bitmap.GetRow(y).SequenceEqual(target.Bitmap.GetRow(y)), $"frame {step}, row {y}");
        }
    }

    [Fact]
    public void Dense_solid_scene_limits_band_replay_and_reuses_disjoint_corner_tiles()
    {
        // Exercise the highest mask bit and a run spanning all 64 columns.
        var size = new PixelSize(4096, 272);
        using var backend = new SoftwareRenderBackend { RasterThreads = 4 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 1);
        using var serial = new SoftwareRenderBackend { RasterThreads = 1 };
        using var reference = (BitmapRenderTarget)serial.CreateOffscreenTarget(size, 1);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        void Draw(int step, bool explicitDamage = false)
        {
            dc.ResetForFrame(ref slot);
            dc.FillRect(new Rect(0, 0, size.Width, 12.5f), step > 1 ? Color.White : Color.Black);
            for (int i = 0; i < 2048; i++)
            {
                float top = step > 0 && (i == 0 || i == 2047) ? 18.3f : 8.25f;
                dc.FillRect(new Rect(i * 2 + .625f, top, .85f, 202.5f), Color.FromRgba(35, 109, 125, 131));
            }
            var list = dc.FinishReusing(ref slot);
            var full = new RenderOptions(Color.White, new PixelRect(0, 0, size.Width, size.Height));
            target.Render(list, explicitDamage ? full : new RenderOptions(Color.White));
            reference.Render(list, full);
            for (int y = 0; y < size.Height; y++) Assert.True(reference.Bitmap.GetRow(y).SequenceEqual(target.Bitmap.GetRow(y)));
        }
        Draw(0);
        Assert.InRange(target.LastFrameBands, 2, 4);
        Draw(0);
        Assert.Equal(0, target.LastFrameBands);
        Draw(1);
        Assert.Equal(1, target.LastFrameBands);
        Draw(2);
        Draw(2, true);
        Assert.True(target.LastFrameBands > 1);
        Draw(2);
        Assert.True(target.LastFrameBands > 1);
    }

    [Fact]
    public void Retained_fill_run_revalidates_slots_and_replays_its_suffix()
    {
        var table = new VisualSlotTable();
        using var dc = new DrawingContext();
        var ids = new uint[40];
        for (int i = 0; i < ids.Length; ++i)
        {
            var bounds = new Rect(i * 16, 5, 14, 12);
            uint id = ids[i] = table.Allocate(out var generation);
            ref var slot = ref table.GetRef(id);
            slot.Transform = Matrix3x2.CreateTranslation(0, 50);
            slot.Flags = VisualSlotFlags.AffineOnly | VisualSlotFlags.HasTransform;
            dc.PushVisualSlot(id, generation, bounds, canNeedLayer: false);
            dc.FillRoundRect(new RoundRect(bounds, 3), Color.Black);
            dc.PopVisualSlot();
        }
        dc.FillRect(new Rect(8, 208, 20, 12), Color.Black);
        var list = dc.Finish();
        using var backend = new SoftwareRenderBackend { RasterThreads = 4 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(660, 360), 1);
        void Check(Color original, Color translated)
        {
            table.TouchVersion();
            target.Render(list, new RenderOptions(Color.White, visualSlots: table));
            Assert.True(target.LastFrameBands > 1);
            Assert.Equal(original, target.Bitmap.GetPixel(279, 11));
            Assert.Equal(translated, target.Bitmap.GetPixel(279, 61));
            Assert.Equal(Color.Black, target.Bitmap.GetPixel(18, 214));
            Assert.Equal(Color.Black, target.Bitmap.GetPixel(263, 61));
        }
        Check(Color.White, Color.Black);
        table.GetRef(ids[17]).Flags |= VisualSlotFlags.Invisible;
        Check(Color.White, Color.White);
        table.GetRef(ids[17]).Flags &= ~VisualSlotFlags.Invisible;
        Check(Color.White, Color.Black);
        table.Free(ids[17]);
        Assert.Equal(ids[17], table.Allocate(out _));
        Check(Color.Black, Color.White);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Animated_round_fills_match_explicit_matrices_across_frames_and_damage(int threads)
    {
        const int count = 32;
        var size = new PixelSize(800, 540);
        var slots = new VisualSlotTable();
        var ids = new uint[count];
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, 2);
        using var referenceBackend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var expected = (BitmapRenderTarget)referenceBackend.CreateOffscreenTarget(size, 2);
        using var recording = new DrawingContext();
        var colors = new[] { Color.Parse("#047a92"), new Color(.7f, .2f, .5f, .65f) };
        var shapes = new RoundRect[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = slots.Allocate(out uint generation);
            shapes[i] = new RoundRect(new Rect(i % 8 * 46, i / 8 * 62, 11 + i % 7 * 6, 21 + i % 3 * 14), 2 + i % 9);
            recording.PushVisualSlot(ids[i], generation, shapes[i].Rect, canNeedLayer: false);
            recording.FillRoundRect(shapes[i], colors[i % 2]);
            recording.PopVisualSlot();
        }
        var list = recording.Finish();
        for (int frame = 0; frame < 28; frame++)
        {
            using var dc = new DrawingContext();
            for (int i = 0; i < count; i++)
            {
                var transform = Matrix3x2.CreateTranslation((frame * 17 + i * 3) % 11 * .37f - 1, (frame * 7 + i) % 13 * .19f);
                ref var slot = ref slots.GetRef(ids[i]);
                slot.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;
                slot.Transform = transform;
                dc.Save();
                dc.Transform(transform);
                dc.FillRoundRect(shapes[i], colors[i % 2]);
                dc.Restore();
            }
            slots.TouchVersion();
            PixelRect? damage = frame % 3 == 2 ? new PixelRect(95, 87, 519, 367) : null;
            expected.Render(dc.Finish(), new RenderOptions(Color.White, damage));
            target.Render(list, new RenderOptions(Color.White, damage, visualSlots: slots));
            if (threads > 1) Assert.True(target.LastFrameBands > 1);
            AssertSame(expected.Bitmap.ToRgbaUnpremultiplied(), target.Bitmap.ToRgbaUnpremultiplied(), size, $"{threads} threads frame {frame}");
        }
    }

    [Fact]
    public void Slot_probe_does_not_consume_following_ops_when_generation_or_clip_changes()
    {
        var table = new VisualSlotTable();
        uint id = table.Allocate(out var generation);
        var bounds = new Rect(1, 1, 24, 24);
        using var dc = new DrawingContext();
        dc.PushVisualSlot(id, generation, bounds, canNeedLayer: false);
        dc.FillRoundRect(new RoundRect(bounds, 3), Color.Black);
        dc.PopVisualSlot();
        dc.FillRect(new Rect(51, 10, 5, 5), Color.Black);
        var list = dc.Finish();
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 32), 1);
        ref var slot = ref table.GetRef(id);
        slot.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly;
        slot.Transform = Matrix3x2.CreateTranslation(20, 0);
        void Verify(Color first, Color middle, Color last)
        {
            table.TouchVersion();
            target.Render(list, new RenderOptions(Color.White, visualSlots: table));
            Assert.Equal(first, target.Bitmap.GetPixel(8, 12));
            Assert.Equal(middle, target.Bitmap.GetPixel(27, 12));
            Assert.Equal(last, target.Bitmap.GetPixel(40, 12));
            Assert.Equal(Color.Black, target.Bitmap.GetPixel(53, 12));
        }
        Verify(Color.White, Color.Black, Color.Black);
        slot.Flags |= VisualSlotFlags.HasClipRect;
        slot.ClipRect = new Rect(0, 0, 10, 20);
        Verify(Color.White, Color.Black, Color.White);
        slot.Flags = VisualSlotFlags.Invisible;
        Verify(Color.White, Color.White, Color.White);
        table.Free(id);
        Assert.Equal(id, table.Allocate(out _));
        Verify(Color.Black, Color.White, Color.White);
    }

    static byte[] Render(DisplayList list, PixelSize size, double scale, int threads, out int bands, RenderOptions? options = null,
        Action<BitmapRenderTarget>? before = null)
    {
        using var backend = new SoftwareRenderBackend { RasterThreads = threads };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(size, scale);
        before?.Invoke(target);
        target.Render(list, options ?? new RenderOptions(Color.White));
        bands = target.LastFrameBands;
        return target.Bitmap.ToRgbaUnpremultiplied();
    }

    static void AssertSame(byte[] expected, byte[] actual, PixelSize size, string what)
    {
        if (expected.AsSpan().SequenceEqual(actual)) return;
        int i = 0;
        while (expected[i] == actual[i]) i++;
        Assert.Fail($"{what}: first difference at ({i / 4 % size.Width},{i / 4 / size.Width}), channel {i % 4}: {expected[i]} vs {actual[i]}");
    }

    public static IEnumerable<object[]> Seeds => Enumerable.Range(0, 12).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Banded_raster_matches_serial_raster(int seed)
    {
        var rng = new Random(seed * 31 + 5);
        bool effects = seed % 2 == 1;
        double scale = new[] { 2.0, 2.5, 3.0 }[seed % 3];
        var list = new ClipIndependenceTests.SceneGenerator(rng, effects).Build(24 + rng.Next(16));
        var size = new PixelSize((int)Math.Ceiling(220 * scale), (int)Math.Ceiling(160 * scale));
        var serial = Render(list, size, scale, 1, out int serialBands);
        Assert.Equal(1, serialBands);
        foreach (int threads in new[] { 2, 3, 4, 7 })
        {
            var banded = Render(list, size, scale, threads, out int bands);
            Assert.True(bands > 1, $"{threads} threads: expected a banded frame");
            AssertSame(serial, banded, size, $"seed {seed}, {threads} threads");
        }
    }

    public static IEnumerable<object[]> GoldenScenes =>
        Scenes.All.Select(s => new object[] { "scene", s.Name })
            .Concat(TextScenes.All.Select(s => new object[] { "text", s.Name }))
            .Concat(ParagraphScenes.All.Select(s => new object[] { "paragraph", s.Name }))
            .Concat(ImageScenes.All.Select(s => new object[] { "image", s.Name }))
            .Concat(EffectScenes.All.Where(s => !s.Name.Contains("backdrop")).Select(s => new object[] { "effect", s.Name }));

    [Theory]
    [MemberData(nameof(GoldenScenes))]
    public void Golden_scenes_render_identically_with_bands(string kind, string name)
    {
        var (w, h, draw) = kind switch
        {
            "scene" => Scenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            "text" => TextScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            "paragraph" => ParagraphScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            "image" => ImageScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
            _ => EffectScenes.All.Where(s => s.Name == name).Select(s => (s.Width, s.Height, s.Draw)).Single(),
        };
        var dc = new DrawingContext();
        draw(dc);
        var list = dc.Finish();
        const double scale = 3;
        var size = new PixelSize((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale));
        var serial = Render(list, size, scale, 1, out _);
        var banded = Render(list, size, scale, 4, out int bands);
        Assert.True(bands > 1);
        AssertSame(serial, banded, size, name);
    }

    [Fact]
    public void Backdrop_filters_and_small_areas_stay_serial()
    {
        var dc = new DrawingContext();
        EffectScenes.Backdrop(dc);
        var backdrop = dc.Finish();
        Assert.True(backdrop.HasBackdrop);
        var size = new PixelSize(960, 600);
        Render(backdrop, size, 3, 4, out int bands);
        Assert.Equal(1, bands);

        // 嵌套在子列表里的背景滤镜同样退回串行
        var outer = new DrawingContext();
        outer.FillRect(new Rect(0, 0, 320, 200), Color.Parse("#336699"));
        outer.DrawDisplayList(backdrop);
        var nested = outer.Finish();
        Assert.True(nested.HasBackdrop);
        Render(nested, size, 3, 4, out bands);
        Assert.Equal(1, bands);

        var plain = new DrawingContext();
        Scenes.Shapes(plain);
        var shapes = plain.Finish();
        Assert.False(shapes.HasBackdrop);
        // 损伤区域太小：串行
        Render(shapes, size, 3, 4, out bands, new RenderOptions(Color.White, new PixelRect(10, 10, 200, 100)));
        Assert.Equal(1, bands);
        Render(shapes, size, 3, 4, out bands);
        Assert.True(bands > 1);
    }

    [Fact]
    public void Banded_damage_rects_match_serial()
    {
        var dc = new DrawingContext();
        Scenes.Shapes(dc);
        var list = dc.Finish();
        var size = new PixelSize(720, 480);
        var damage = new[] { new PixelRect(0, 0, 720, 200), new PixelRect(40, 330, 600, 150) };
        var options = new RenderOptions(Color.White, damageRects: damage);
        Action<BitmapRenderTarget> fill = t => t.Bitmap.Clear(Color.Black);
        var serial = Render(list, size, 3, 1, out _, options, fill);
        var banded = Render(list, size, 3, 4, out int bands, options, fill);
        Assert.True(bands > 1);
        AssertSame(serial, banded, size, "damage rects");
    }
}
