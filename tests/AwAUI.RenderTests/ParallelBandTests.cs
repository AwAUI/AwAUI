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
    public void A_steal_never_crosses_the_painted_prefix_for_non_aligned_viewports()
    {
        RasterContext.StripRates rates = default;
        for (int i = 0; i < 12; i++) rates.Observe(900, 10, 0, 0);
        for (int width = 768; width <= 4096; width++)
        {
            int first = rates.Initial(width), seam = width - first;
            int offer = rates.Offer(width, first, 10, 1, 0);
            int prefix = seam - RasterContext.StripRates.Reserve(width);
            Assert.InRange(prefix, width / 2, seam);
            Assert.InRange(seam - offer, prefix, seam);
            Assert.Equal(0, seam % 16);
            Assert.Equal(0, offer % 16);
        }
    }

    [Fact]
    public void Delayed_helper_loses_claims_without_corrupting_the_cpu_rate()
    {
        var time = RasterContext.StripTime.Measure(210, 1000, 1110);
        Assert.Equal(110, time.Execution);
        Assert.Equal(100, time.OffCpu);
        Assert.Equal(new RasterContext.StripTime(210, 0), RasterContext.StripTime.Measure(210, 0, 0));
        Assert.Equal(new RasterContext.StripTime(210, 0), RasterContext.StripTime.Measure(210, 10, 240));
        RasterContext.StripRates rates = default;
        rates.Observe(400, 500, 0, 0);
        int fast = rates.ExtraLimit(1200, 240, 400, 350, 0);
        Assert.True(fast > 1200 / 6);
        Assert.InRange(rates.ExtraLimit(1200, 240, 400, 350, 210), 0, fast - 1);
        Assert.Equal(0, rates.ExtraLimit(1200, 240, 400, 350, 500));
        Assert.Equal(0, rates.ExtraLimit(1200, 240, 400, 2000, 0));
        rates.Observe(400, 500, 0, 0, 0);
        int calibrated = rates.Initial(1200);
        for (int i = 0; i < 15; i++) rates.Observe(400, 9000, 0, 0);
        Assert.Equal(calibrated, rates.Initial(1200));
        for (int i = 0; i < 4; i++) rates.Observe(400, 1600, 0, 0, 60);
        Assert.True(rates.Initial(1200) < calibrated);
    }

    [Fact]
    public void Arm_row_run_stops_before_a_changed_byte_without_writing_outside_the_clip()
    {
        if (!System.Runtime.Intrinsics.Arm.AdvSimd.Arm64.IsSupported) return;
        const int stride = 101;
        byte[] input = new byte[80], output = new byte[80];
        new Random(12).NextBytes(input);
        new Random(31).NextBytes(output);
        foreach (int direction in new[] { 1, -1 })
        for (int size = 64; size <= 80; size += 4)
        for (int change = 0; change < size; change++)
        {
            var data = new byte[stride * 6];
            int start = 5 + (direction < 0 ? stride * 5 : 0);
            for (int y = 0; y < 6; y++) input.AsSpan(0, size).CopyTo(data.AsSpan(start + direction * y * stride));
            data[start + direction * 3 * stride + change] ^= 1;
            var expected = (byte[])data.Clone();
            for (int y = 0; y < 3; y++) output.AsSpan(0, size).CopyTo(expected.AsSpan(start + direction * y * stride));
            Assert.Equal(3, RasterContext.RepeatArmRows(ref data[start], direction * stride, 6,
                input.AsSpan(0, size), output.AsSpan(0, size)));
            Assert.True(data.AsSpan().SequenceEqual(expected));
        }
    }

    [Fact]
    public void Caller_can_finish_all_unclaimed_pixels_while_a_helper_is_stalled()
    {
        RasterContext.StripQueue queue = default;
        queue.Reset(128, 912);
        Assert.True(queue.Take(false, 64, out int from, out int to));
        Assert.Equal((848, 912), (from, to));
        Assert.True(queue.Take(true, 1024, out from, out to));
        Assert.Equal((128, 848), (from, to));
        Assert.False(queue.Take(false, 64, out _, out _));
    }

    [Fact]
    public void Two_ended_claims_preserve_every_column_once_under_contention()
    {
        RasterContext.StripQueue queue = default;
        using var gate = new System.Threading.Barrier(2);
        const int rounds = 512;
        var hits = new int[784];
        void Drain(bool owner)
        {
            while (queue.Take(owner, owner ? 112 : 48, out int from, out int to))
                for (int j = from; j < to; j++) System.Threading.Interlocked.Increment(ref hits[j]);
        }
        var worker = new System.Threading.Thread(() =>
        {
            for (int i = 0; i < rounds; i++)
            {
                gate.SignalAndWait();
                Drain(false);
                gate.SignalAndWait();
            }
        });
        worker.Start();
        for (int i = 0; i < rounds; i++)
        {
            queue.Reset(0, hits.Length);
            gate.SignalAndWait();
            Drain(true);
            gate.SignalAndWait();
        }
        worker.Join();
        Assert.All(hits, n => Assert.Equal(rounds, n));
    }

    [Fact]
    public void A_missed_target_gets_one_bounded_opportunity_without_queuing_work()
    {
        long pending = 0;
        Assert.True(RasterContext.TryReserve(ref pending, 300, 20, out long first));
        Assert.False(RasterContext.TryReserve(ref pending, 301, 20, out _));
        Assert.True(RasterContext.ReservedForOther(ref pending, 305, 0));
        Assert.False(RasterContext.ReservedForOther(ref pending, 305, first));
        Assert.False(RasterContext.ReservedForOther(ref pending, 306, 0));
        Assert.True(RasterContext.TryReserve(ref pending, 308, 20, out _));
        Assert.True(RasterContext.ReservedForOther(ref pending, 315, first));
        Assert.False(RasterContext.ReservedForOther(ref pending, 328, 0));
    }

    [Fact]
    public void Contending_targets_leave_a_lane_for_a_waiting_retry()
    {
        Assert.Equal(3, RasterContext.FairLimit(3, 1, 3, 0, false));
        Assert.Equal(1, RasterContext.FairLimit(3, 4, 3, 0, false));
        Assert.Equal(0, RasterContext.FairLimit(3, 4, 1, 1, false));
        Assert.Equal(1, RasterContext.FairLimit(3, 4, 1, 1, true));
    }

    [Fact]
    public void Extra_work_tracks_measured_rates_and_backs_off_after_a_stall()
    {
        RasterContext.StripRates rates = default;
        Assert.Equal(0, rates.Offer(1200, 240, 900, 180, 30));
        for (int i = 0; i < 10; i++) rates.Observe(400, 900, 10, 0);
        int fast = rates.Offer(1200, 240, 800, 180, 30);
        Assert.True(fast > 0);
        Assert.True(rates.Offer(1200, 240, 800, 255, 30, 200) < rates.Offer(1200, 240, 800, 255, 30, 700));
        Assert.Equal(0, fast % 16);
        Assert.InRange(rates.Offer(1200, 240, 1300, 250, 30), 0, fast - 1);
        Assert.Equal(0, rates.Offer(1200, 240, 900, 395, 30));
        rates.Observe(400, 900, 10, 250);
        Assert.Equal(0, rates.Offer(1200, 240, 800, 180, 30));
        for (int i = 0; i < 8; i++) rates.Observe(400, 900, 10, 0);
        Assert.True(rates.Offer(1200, 240, 800, 180, 30) > 0);
    }

    [Fact]
    public void Contested_claims_never_duplicate_or_skip_a_strip_and_leave_the_tail_to_the_caller()
    {
        for (int count = 2; count <= 16; count++)
        {
            int cursor = 0;
            var visits = new int[count];
            int lastOwner = 0;
            using var start = new System.Threading.Barrier(4);
            void Drain(bool owner)
            {
                start.SignalAndWait();
                while (true)
                {
                    int slot = owner ? System.Threading.Interlocked.Increment(ref cursor) - 1
                                     : RasterContext.ClaimBeforeTail(ref cursor, count);
                    if (slot >= count) break;
                    System.Threading.Interlocked.Increment(ref visits[slot]);
                    if (owner && slot == count - 1) lastOwner = 1;
                }
            }
            var helpers = new System.Threading.Thread[3];
            for (int i = 0; i < helpers.Length; i++)
            {
                helpers[i] = new System.Threading.Thread(() => Drain(false));
                helpers[i].Start();
            }
            Drain(true);
            foreach (var helper in helpers) helper.Join();
            Assert.All(visits, value => Assert.Equal(1, value));
            Assert.Equal(1, lastOwner);
        }
    }

    [Fact]
    public void A_slow_first_strip_retries_early_and_a_different_viewport_drops_the_history()
    {
        RasterContext.ColumnPressure pressure = default;
        pressure.Plan(new PixelRect(0, 0, 1200, 480), 1024, 4);
        Assert.False(pressure.ShouldRetry(100));
        Assert.False(pressure.ShouldRetry(105));
        Assert.True(pressure.ShouldRetry(220));
        Assert.False(pressure.ShouldRetry(105));
        pressure.Plan(new PixelRect(0, 0, 2400, 480), 1024, 4);
        Assert.False(pressure.ShouldRetry(260));
        Assert.False(pressure.ShouldRetry(260));
        Assert.False(pressure.ShouldRetry(260));
        Assert.True(pressure.ShouldRetry(260));
    }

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Contended_ordered_translucent_bars_match_serial_on_both_sides_of_every_cut(bool stacked)
    {
        var size = new PixelSize(1211, 387);
        using var expected = new Bitmap(size);
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer slot = default;
        dc.ResetForFrame(ref slot);
        for (int y = 3; !stacked && y < size.Height; y += 23)
            dc.FillRect(new Rect(0, y + .5f, size.Width, 1.25f), Color.FromRgba(60, 20, 30, 99));
        var bars = new Rect[1200];
        if (stacked)
            for (int i = 0; i < bars.Length; i++)
            {
                dc.FillRect(new Rect(i + .25f, 3.6f, .9f, 160.8f), Color.FromRgba(255, 0, 0, 160));
                dc.FillRect(new Rect(i + .25f, 164.1f, .9f, 171.5f), Color.FromRgba(0, 160, 0, 140));
            }
        for (int pass = 0; !stacked && pass < 2; pass++)
        {
            for (int i = 0; i < bars.Length; i++)
                bars[i] = new Rect(i + .25f, 9.3f + i % 53, 1.55f, 282.5f);
            dc.FillRects(bars, pass == 0 ? Color.FromRgba(30, 200, 48, 129) : Color.FromRgba(133, 45, 100, 184));
        }
        var list = dc.FinishReusing(ref slot);
        var options = new RenderOptions(Color.White);
        var serial = new RasterContext();
        try { serial.Render(list, expected, 1, options); }
        finally { serial.ReleasePooledResources(); }

        // Four targets compete for the same lanes. Check every frame,
        // including fallback frames; the OS decides which worker runs first.
        using var start = new System.Threading.Barrier(4);
        var threads = new System.Threading.Thread[4];
        var errors = new Exception?[threads.Length];
        for (int i = 0; i < threads.Length; i++)
        {
            int id = i;
            threads[i] = new System.Threading.Thread(() =>
            {
                var renderer = new RasterContext { MaxThreads = 4, AutoSchedule = true };
                try
                {
                    start.SignalAndWait();
                    using var actual = new Bitmap(size);
                    for (int frame = 0; frame < 24; frame++)
                    {
                        renderer.Render(list, actual, 1, options);
                        for (int y = 0; y < size.Height; y++)
                            if (!actual.GetRow(y).SequenceEqual(expected.GetRow(y)))
                                throw new InvalidOperationException($"target {id}, frame {frame}, row {y}, shared {renderer.LastSharedWidth}");
                    }
                }
                catch (Exception e) { errors[id] = e; }
                finally { renderer.ReleasePooledResources(); }
            });
            threads[i].Start();
        }
        foreach (var thread in threads) thread.Join();
        Assert.All(errors, error => Assert.Null(error));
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
    public void Incremental_masks_match_a_fresh_index_at_group_seams_and_on_the_closing_edge()
    {
        var points = Enumerable.Range(0, 320).Select(i => new Vector2(i, i % 57 + .25f)).ToArray();
        var win = new PixelRect(0, 0, 320, 64);
        var index = new Rasterizer.EdgeIndex();
        var poly = new PolyList();
        foreach (int position in new[] { 0, 64, 128, 192, 319, 0, 193, 254 })
        {
            points[position].Y = points[position].Y < 32 ? 48 : 16;
            poly.Clear();
            poly.BeginContour();
            foreach (var pt in points) poly.Add(pt);
            var fresh = new Rasterizer.EdgeIndex();
            Assert.True(fresh.Prepare(poly, win));
            Assert.True(index.Prepare(poly, win));
            for (int y = 0; y < 64; y += 16) Assert.True(index.Band(y).SequenceEqual(fresh.Band(y)));
            Assert.True(index.Prepare(poly, win));
            Assert.Equal(5, index.ReusedGroups);
        }
    }

    [Fact]
    public void Short_frame_sampling_resumes_when_the_workload_or_lane_availability_changes()
    {
        RasterContext.DispatchHistory history = default;
        history.Select(1, 4);
        for (int i = 0; i < 12; i++) history.Observe(System.Diagnostics.Stopwatch.Frequency / 10000);
        Assert.True(history.SkipSample());
        history.ResumeSampling();
        Assert.False(history.SkipSample());
        history.Observe(System.Diagnostics.Stopwatch.Frequency / 10000);
        Assert.True(history.SkipSample());
        history.Select(2, 4);
        Assert.False(history.SkipSample());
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
    public void Admission_leaves_busy_lanes_alone_and_restores_capacity_without_a_chart_reset()
    {
        RasterContext.HelperAdmission admission = default;
        Assert.Equal(3, admission.Select(5, 3, 3));
        Assert.Equal(0, admission.Select(5, 3, 0));
        Assert.Equal(3, admission.Select(5, 3, 3));
        for (int i = 0; i < 8; i++) Assert.Equal(0, admission.Select(5, 3, 0));
        Assert.Equal(1, admission.Select(5, 3, 3));
        for (int i = 0; i < 12; i++) admission.Select(5, 3, 3);
        Assert.Equal(3, admission.Select(5, 3, 3));
        for (int i = 0; i < 8; i++)
        {
            int admitted = admission.Select(5, 3, 3);
            admission.Observe(admitted, 0, 300, 0, 200);
        }
        Assert.Equal(1, admission.Select(5, 3, 3));
        Assert.Equal(3, admission.Select(6, 3, 3));
    }

    [Fact]
    public void A_short_column_frame_cannot_afford_more_waves_after_one_slow_strip()
    {
        RasterContext.ColumnPressure pressure = default;
        pressure.Plan(new PixelRect(0, 0, 1200, 480), 1024, 4);
        long us = System.Diagnostics.Stopwatch.Frequency / 1000000;
        for (int i = 0; i < 16; i++) pressure.Observe(200 * us, 0, 90 * us, 90 * us, 240 * us);
        Assert.Equal(1, pressure.LimitWaves(3));
        pressure.Observe(10000 * us, 0, 8000 * us, 9000 * us, 15000 * us);
        Assert.Equal(1, pressure.LimitWaves(3));
        for (int i = 0; i < 16; i++) pressure.Observe(320 * us, 0, 90 * us, 170 * us, 700 * us);
        Assert.Equal(2, pressure.LimitWaves(3));
        for (int i = 0; i < 16; i++) pressure.Observe(1000 * us, 0, 400 * us, 800 * us, 2100 * us);
        Assert.Equal(3, pressure.LimitWaves(3));
        Assert.Equal(2, pressure.LimitWaves(2));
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
