using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;
using AwAUI.RenderTests;

namespace AwAUI.Rhi.Metal.Tests;

public sealed class CachedGlyphBatchTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void High_glyphs_match_cold_replay_including_a_secondary_slot_collision(bool inline, bool collision)
    {
        // 512 和 768 在二级表初始的 256 个槽中索引相同。尾部低编号字形必须继续正常录制。
        var face = TextScenes.Noto;
        Assert.True(face.GlyphCount > 768);
        ushort[] ids = [512, 513, 514, 515, 516, 517, 518, 519, 520, 521, 522, 523, 524, 525, 526, 527, 528, 529];
        if (collision) ids[12] = 768;
        ids[^1] = TextScenes.Run("A", 12).Glyphs[0];
        var positions = Enumerable.Range(0, ids.Length).Select(i => new Point(i * 14, 0)).ToArray();
        var run = new GlyphRun(face, 12, ids, positions);
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var cache = new GlyphCache();
        var recorder = CreateRecorder(atlas, luts, cache);
        var graph = new FrameGraph();
        var dc = new DrawingContext();
        dc.DrawGlyphRun(TextScenes.Run("Z", 12), new Point(5, 16), Color.Black);
        Draw(dc, run, inline, new Point(6.25f, 45));
        var list = dc.Finish();
        Record(recorder, atlas, luts, list, graph, 1, 1);
        var expected = graph.Instances.ToArray();
        Assert.True(expected.Length >= 15);
        var bounds = SingleBatch(graph).Bounds;
        long bytes = atlas.Pages.Single().LiveBytes;
        long pixels = recorder.InstancePixels;
        for (int frame = 2; frame <= 5; frame++)
        {
            if (frame == 4) atlas.Clear();
            Record(recorder, atlas, luts, list, graph, frame, 1);
            Assert.Equal(expected, graph.Instances.ToArray());
            Assert.Equal(bounds, SingleBatch(graph).Bounds);
            Assert.Equal(bytes, atlas.Pages.Single().LiveBytes);
            Assert.Equal(pixels, recorder.InstancePixels);
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(2.0)]
    public void Colliding_masks_keep_draw_order_colors_and_atlas_generation(double scale)
    {
        ushort[] ids = [512, 768, 512, 768, 512, 768, 512];
        var positions = Enumerable.Range(0, ids.Length).Select(i => new Point(i * 8, 0)).ToArray();
        var run = new GlyphRun(TextScenes.Noto, 12, ids, positions);
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(3.25f, 19), Color.Black);
        Draw(dc, run, inline: true, new Point(3.25f, 20));
        dc.DrawGlyphRun(run, new Point(3.25f, 21), Color.FromRgba(20, 55, 101, 149));
        var list = dc.Finish();
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var cache = new GlyphCache();
        var recorder = CreateRecorder(atlas, luts, cache);
        var graph = new FrameGraph();
        Record(recorder, atlas, luts, list, graph, 1, scale);
        var expected = graph.Instances.ToArray();
        Assert.Equal(ids.Length * 3, expected.Length);
        var bounds = SingleBatch(graph).Bounds;
        var pixels = recorder.InstancePixels;
        var bytes = atlas.Pages.Single().LiveBytes;
        for (int frame = 2; frame <= 5; frame++)
        {
            if (frame == 3) atlas.Clear();
            if (frame == 4) { cache.Clear(); atlas.Clear(); }
            Record(recorder, atlas, luts, list, graph, frame, scale);
            Assert.Equal(expected, graph.Instances.ToArray());
            Assert.Equal(bounds, SingleBatch(graph).Bounds);
            Assert.Same(atlas.Pages.Single(), SingleBatch(graph).Coverage.Value);
            Assert.Equal(bytes, atlas.Pages.Single().LiveBytes);
            Assert.Equal(pixels, recorder.InstancePixels);
        }
    }

    [Fact]
    public void Scrolling_horizontal_runs_match_fresh_replay_across_clip_scale_atlas_and_cache_changes()
    {
        var seed = TextScenes.Run("W", 13);
        var run = TextScenes.Run("scrolling text and spaces", 12);
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var cache = new GlyphCache();
        var recorder = CreateRecorder(atlas, luts, cache);
        var graph = new FrameGraph();
        for (int frame = 1; frame <= 12; frame++)
        {
            if (frame == 6) atlas.Clear();
            if (frame == 8) cache.Clear();
            if (frame == 11) recorder.ClearShadowSlots();
            var dc = new DrawingContext();
            dc.DrawGlyphRun(seed, new Point(5, 16), Color.Black);
            if (frame == 5) dc.ClipRect(new Rect(20, 22, 80, 15));
            dc.DrawGlyphRun(run, new Point(frame < 7 ? 5.875f : 12.25f, 55.25f - 2.5f * frame),
                frame == 4 ? Color.White : Color.Black);
            double scale = frame < 9 ? 1 : 1.5;
            var list = dc.Finish();
            Record(recorder, atlas, luts, list, graph, 2 * frame, scale);
            var bytes = atlas.Pages.Single().LiveBytes;
            var reference = CreateRecorder(atlas, luts, cache);
            var expected = new FrameGraph();
            Record(reference, atlas, luts, list, expected, 2 * frame + 1, scale);
            Assert.Equal(expected.Instances.ToArray(), graph.Instances.ToArray());
            Assert.Equal(SingleBatch(expected).Bounds, SingleBatch(graph).Bounds);
            Assert.Equal(reference.InstancePixels, recorder.InstancePixels);
            Assert.Equal(atlas.Pages.Single().LiveBytes, bytes);
        }
    }

    // 不依赖设备。首次录制以未缓存的字形逐个写入，再用同一张图集比较命中后的实例、批次链和用量。
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 1.5)]
    [InlineData(true, 1.5)]
    public void Warm_runs_preserve_subpixels_rect_clip_spacing_and_atlas_accounting(bool inline, double scale)
    {
        var run = TextScenes.Run("0123 456789", 14);
        var positions = run.Positions.ToArray();
        if (!inline)
        {
            for (int i = 0; i < positions.Length; i++)
                positions[i] = new Point(positions[i].X, i % 3 - 0.75f);
            run = new GlyphRun(run.Face, run.Size, run.Glyphs, positions);
        }
        var dc = new DrawingContext();
        dc.DrawGlyphRun(TextScenes.Run("W", 14), new Point(5, 16), Color.Black);
        dc.Save();
        dc.ClipRect(new Rect(8, 24, 80, 18));
        Draw(dc, run, inline, new Point(4.875f, 38.25f));
        dc.Restore();

        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var cache = new GlyphCache();
        var recorder = CreateRecorder(atlas, luts, cache);
        var list = dc.Finish();
        var graph = new FrameGraph();
        Record(recorder, atlas, luts, list, graph, 1, scale);
        var expected = graph.Instances.ToArray();
        Assert.True(expected.Length >= 7);
        var bounds = SingleBatch(graph).Bounds;
        var bytes = atlas.Pages.Single().LiveBytes;
        long pixels = recorder.InstancePixels;
        long hits = cache.Hits;

        Record(recorder, atlas, luts, list, graph, 2, scale);
        Assert.Equal(0, recorder.GlyphsRasterized);
        Assert.True(cache.Hits - hits >= expected.Length);
        Assert.Equal(expected, graph.Instances.ToArray());
        Assert.Equal(bounds, SingleBatch(graph).Bounds);
        Assert.Equal(bytes, atlas.Pages.Single().LiveBytes);
        Assert.Equal(pixels, recorder.InstancePixels);

        // 作废并重建同一批字形，不能复用上一个图集世代的槽。
        var oldPage = atlas.Pages.Single();
        atlas.Clear();
        Record(recorder, atlas, luts, list, graph, 3, scale);
        Assert.NotSame(oldPage, atlas.Pages.Single());
        Assert.Same(atlas.Pages.Single(), SingleBatch(graph).Coverage.Value);
        Assert.Equal(expected, graph.Instances.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cached_prefix_can_stop_at_a_missing_glyph_and_at_the_instance_buffer_edge(bool inline)
    {
        var pair = TextScenes.Run("AB", 13);
        var ids = Enumerable.Repeat(pair.Glyphs[0], 1100).ToArray();
        ids[1040] = pair.Glyphs[1];
        var positions = Enumerable.Range(0, ids.Length).Select(i => new Point((i % 25) * 10, 0)).ToArray();
        var run = new GlyphRun(pair.Face, pair.Size, ids, positions);
        var dc = new DrawingContext();
        dc.DrawGlyphRun(TextScenes.Run("A", 13), new Point(4, 16), Color.Black);
        Draw(dc, run, inline, new Point(4, 38));
        var list = dc.Finish();
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var recorder = CreateRecorder(atlas, luts, new GlyphCache());
        var graph = new FrameGraph();

        Record(recorder, atlas, luts, list, graph, 1, 1);
        Assert.Equal(ids.Length + 1, graph.InstanceCount);
        var expected = graph.Instances.ToArray();
        var pixels = recorder.InstancePixels;
        var bytes = atlas.Pages.Single().LiveBytes;
        var bounds = SingleBatch(graph).Bounds;
        Record(recorder, atlas, luts, list, graph, 2, 1);
        Assert.Equal(0, recorder.GlyphsRasterized);
        Assert.Equal(expected, graph.Instances.ToArray());
        Assert.Equal(bounds, SingleBatch(graph).Bounds);
        Assert.Equal(pixels, recorder.InstancePixels);
        Assert.Equal(bytes, atlas.Pages.Single().LiveBytes);
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.25, false)]
    [InlineData(2.0, true)]
    public void Text_rows_match_fresh_replay_after_scroll_clip_and_page_replacement(double scale, bool canReuse)
    {
        var seed = TextScenes.Run("seed", 12);
        var nested = new DrawingContext();
        nested.DrawGlyphRun(TextScenes.Run("first row 123", 12), new Point(2.25f, 11), Color.Black);
        var child = nested.Finish();
        DisplayList MakeRow(Color color)
        {
            var d = new DrawingContext();
            d.Save();
            d.ClipRect(new Rect(0, 0, 132, 26));
            d.DrawDisplayList(child);
            d.Translate(0, 12);
            d.DrawGlyphRun(TextScenes.Run("second 456", 12), new Point(3.75f, 11), color);
            d.Restore();
            return d.Finish();
        }
        var row = MakeRow(Color.Black);
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var cache = new GlyphCache();
        var recorder = CreateRecorder(atlas, luts, cache);
        var graph = new FrameGraph();
        long lastVersion = 0;
        for (int frame = 1; frame <= 14; frame++)
        {
            if (frame == 6) atlas.Clear();
            if (frame == 8) cache.Clear();
            if (frame == 10) row = MakeRow(Color.FromRgba(60, 28, 17, 200));
            if (frame == 12) recorder.ClearShadowSlots();
            var dc = new DrawingContext();
            // Recreate page zero with a different slot arrangement after Clear().
            if (frame == 6) dc.DrawGlyphRun(TextScenes.Run("ZQ", 12), new Point(60, 11), Color.Black);
            dc.DrawGlyphRun(seed, new Point(4, 11), Color.Black);
            if (frame == 4) dc.ClipRect(new Rect(0, 0, 150, 32));
            dc.Translate(frame >= 13 ? 9.25f : 5, frame == 5 ? 13.25f : 20 - frame % 6);
            dc.DrawDisplayList(row);
            var list = dc.Finish();
            double currentScale = frame >= 13 ? 1.5 : scale;
            long hits = cache.Hits;
            Record(recorder, atlas, luts, list, graph, frame * 2, currentScale);
            Assert.Equal(recorder.ReplayedTextRows, graph.TextRows.Length);
            if (!graph.TextRows.IsEmpty)
            {
                var hint = graph.TextRows[0];
                Assert.InRange(hint.Count, 1, 96);
                Assert.InRange(hint.First, 0, graph.InstanceCount - hint.Count);
                if (frame == 3) Assert.Equal(lastVersion, hint.Version);
                if (frame is 6 or 8 or 12) Assert.NotEqual(lastVersion, hint.Version);
                lastVersion = hint.Version;
            }
            if (frame == 3) Assert.Equal(canReuse ? 1 : 0, recorder.ReplayedTextRows);
            if (!canReuse || frame is 4 or 5 or 10 or 13 or 14) Assert.Equal(0, recorder.ReplayedTextRows);
            var bytes = atlas.Pages.Single().LiveBytes;
            long hitCount = cache.Hits - hits;
            var fresh = CreateRecorder(atlas, luts, cache);
            var expected = new FrameGraph();
            hits = cache.Hits;
            Record(fresh, atlas, luts, list, expected, frame * 2 + 1, currentScale);
            if (recorder.ReplayedTextRows > 0) Assert.Equal(cache.Hits - hits, hitCount);
            Assert.Equal(expected.Instances.ToArray(), graph.Instances.ToArray());
            Assert.Equal(expected.CanUseSolidQuads(), graph.CanUseSolidQuads());
            Assert.Equal(expected.Main.Ops.OfType<DrawFrameOp>().Select(op => op.Bounds),
                graph.Main.Ops.OfType<DrawFrameOp>().Select(op => op.Bounds));
            Assert.Equal(expected.InstanceCount, graph.InstanceCount);
            for (int k = 0; k < graph.InstanceCount; k++) Assert.Equal(expected.NextInstance(k), graph.NextInstance(k));
            Assert.Equal(fresh.InstancePixels, recorder.InstancePixels);
            Assert.Equal(bytes, atlas.Pages.Single().LiveBytes);
        }
    }

    [Fact]
    public void Text_rows_recover_colliding_high_glyphs_without_counting_a_false_fast_hit()
    {
        // 同一相位的 512 / 768 争用同一快桶槽。主表、LRU 与顺序回放的行为必须一致。
        ushort[] ids = [512, 768, 512, 768, 512, 768];
        var glyphs = new GlyphRun(TextScenes.Noto, 12, ids,
            Enumerable.Range(0, ids.Length).Select(i => new Point(14 * i, 0)).ToArray());
        var local = new DrawingContext();
        local.Save();
        local.ClipRect(new Rect(0, 0, 100, 40));
        local.DrawGlyphRun(glyphs, new Point(0, 16), Color.Black);
        local.Translate(0, 16);
        local.DrawGlyphRun(glyphs, new Point(0, 16), Color.Black);
        local.Restore();
        var row = local.Finish();
        var seed = TextScenes.Run("seed", 12);
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        var cache = new GlyphCache();
        var recorder = CreateRecorder(atlas, luts, cache);
        var graph = new FrameGraph();
        for (int frame = 1; frame <= 8; frame++)
        {
            if (frame == 5) { cache.Clear(); atlas.Clear(); }
            var dc = new DrawingContext();
            dc.DrawGlyphRun(seed, new Point(2, 15), Color.Black);
            dc.Translate(5, 40 - frame);
            dc.DrawDisplayList(row);
            var list = dc.Finish();
            long hits = cache.Hits;
            Record(recorder, atlas, luts, list, graph, frame * 2, 1);
            if (frame is 3 or 4 or 7 or 8)
            {
                Assert.Equal(1, recorder.ReplayedTextRows);
                Assert.Equal(seed.Count + ids.Length * 2, cache.Hits - hits);
            }
            var fresh = CreateRecorder(atlas, luts, cache);
            var expected = new FrameGraph();
            Record(fresh, atlas, luts, list, expected, frame * 2 + 1, 1);
            Assert.Equal(expected.Instances.ToArray(), graph.Instances.ToArray());
            Assert.Equal(SingleBatch(expected).Bounds, SingleBatch(graph).Bounds);
            Assert.Equal(fresh.InstancePixels, recorder.InstancePixels);
        }
    }

    static FrameRecorder CreateRecorder(MaskAtlas atlas, GradientLuts luts, GlyphCache cache) =>
        new(atlas, luts, cache, new PathMaskCache(), null,
            new GpuCapabilities(4096, false, supportsSpecializedPipelines: true) { SupportsSolidQuads = true });

    static void Record(FrameRecorder recorder, MaskAtlas atlas, GradientLuts luts, DisplayList list, FrameGraph graph, int frame, double scale)
    {
        var full = new PixelRect(0, 0, 300, 100);
        atlas.BeginFrame(frame);
        luts.BeginFrame(frame);
        recorder.Record(list, graph, full, full, scale, frame, null);
    }

    static DrawFrameOp SingleBatch(FrameGraph graph)
    {
        var op = Assert.IsType<DrawFrameOp>(Assert.Single(graph.Main.Ops));
        Assert.Equal(graph.InstanceCount, op.Count);
        for (int i = 0; i < op.Count - 1; i++) Assert.Equal(i + 1, graph.NextInstance(i));
        Assert.Equal(-1, graph.NextInstance(op.Last));
        Assert.True(graph.CanUseSolidQuads());
        return op;
    }

    static void Draw(DrawingContext dc, GlyphRun run, bool inline, Point origin)
    {
        var color = Color.FromRgba(145, 44, 19, 177);
        if (inline)
            dc.DrawHorizontalGlyphRun(run.Face, run.Size, run.Glyphs,
                run.Positions.ToArray().Select(p => p.X).ToArray(), run.Bounds, origin, color);
        else
            dc.DrawGlyphRun(run, origin, color);
    }
}
