using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using Xunit;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 单调轴二分剔除（O(log N + K) Paint &amp; HitTest）与热路径清理的正确性及回归测试。
/// </summary>
public class MonotonicCullingTests
{
    static List<string> SnapshotCommands(DisplayList list)
    {
        var cmds = new List<string>();
        FrameWalker.Walk(list, (DrawOp op, Point offset, ref DisplayListReader r) =>
        {
            switch (op)
            {
                case DrawOp.FillRect:
                {
                    var c = r.Read<FillRectCmd>();
                    var rect = FrameWalker.Offset(c.Rect, offset);
                    var col = c.Paint.Color;
                    cmds.Add($"FillRect({rect.X:R},{rect.Y:R},{rect.Width:R},{rect.Height:R},{col.R:R},{col.G:R},{col.B:R},{col.A:R})");
                    break;
                }
                case DrawOp.FillRoundRect:
                {
                    var c = r.Read<FillRoundRectCmd>();
                    var rect = FrameWalker.Offset(c.Shape.Rect, offset);
                    cmds.Add($"FillRoundRect({rect.X:R},{rect.Y:R},{rect.Width:R},{rect.Height:R})");
                    break;
                }
                case DrawOp.ClipRect:
                {
                    var c = r.Read<ClipRectCmd>();
                    var rect = FrameWalker.Offset(c.Rect, offset);
                    cmds.Add($"ClipRect({rect.X:R},{rect.Y:R},{rect.Width:R},{rect.Height:R})");
                    break;
                }
                default:
                    cmds.Add($"{op}@{offset.X:R},{offset.Y:R}");
                    break;
            }
        });
        return cmds;
    }

    static Node BuildVerticalList(int count, string itemClass = "row", Func<int, string?>? perItemClass = null, Func<int, string?>? perItemStyle = null)
    {
        var items = new NodeList();
        for (int i = 0; i < count; i++)
        {
            var cls = perItemClass?.Invoke(i) ?? (i % 2 == 0 ? itemClass : itemClass + " alt");
            items.Add(new Div
            {
                Id = "r" + i,
                Class = cls,
                Style = perItemStyle?.Invoke(i),
            });
        }
        return new Div
        {
            Id = "scroller",
            Class = "scroller",
            Children = items,
        };
    }

    static Node BuildHorizontalRow(int count, Func<int, string?>? perItemClass = null)
    {
        var items = new NodeList();
        for (int i = 0; i < count; i++)
        {
            var cls = perItemClass?.Invoke(i) ?? (i % 2 == 0 ? "cell" : "cell alt");
            items.Add(new Div
            {
                Id = "c" + i,
                Class = cls,
            });
        }
        return new Div
        {
            Id = "scroller",
            Class = "hscroller",
            Children = items,
        };
    }

    [Fact]
    public void Vertical_scroll_list_1000_items_matches_linear_paint_and_hittest_across_scroll_offsets()
    {
        const string css = """
            .scroller { width: 300px; height: 200px; overflow-y: auto; display: flex; flex-direction: column; }
            .row { height: 24px; flex-shrink: 0; background-color: #3b82f6; }
            .row.alt { background-color: #10b981; }
            """;

        var opt = new PipelineHarness(BuildVerticalList(1000), css, width: 320, height: 220);
        var refH = new PipelineHarness(BuildVerticalList(1000), css, width: 320, height: 220);
        opt.Pipeline.MonotonicCullingEnabled = true;
        refH.Pipeline.MonotonicCullingEnabled = false;

        opt.Frame();
        refH.Frame();

        Assert.Equal(RenderBox.MonotonicVertical, opt.El("scroller").Render!.MonotonicChildAxis);

        double[] offsets = { 0, 12, 24, 500, 11999, 12000, 23800 };
        float[] probeYs = { 0, 0.5f, 11, 23.5f, 24, 24.5f, 100, 199, 199.5f, 200, 210 };

        foreach (double offset in offsets)
        {
            opt.El("scroller").ScrollController.JumpTo(0, offset);
            refH.El("scroller").ScrollController.JumpTo(0, offset);
            opt.Frame();
            refH.Frame();

            Assert.Equal(RenderBox.MonotonicVertical, opt.El("scroller").Render!.MonotonicChildAxis);
            Assert.Equal(SnapshotCommands(refH.Pipeline.Frame), SnapshotCommands(opt.Pipeline.Frame));

            foreach (float py in probeYs)
            {
                var p = new Point(50, py);
                var got = opt.Pipeline.HitTest(p);
                var expected = refH.Pipeline.HitTest(p);
                Assert.Equal(expected?.Id, got?.Id);
            }
        }
    }

    [Fact]
    public void Horizontal_scroll_row_1000_items_matches_linear_paint_and_hittest_across_scroll_offsets()
    {
        const string css = """
            .hscroller { width: 250px; height: 80px; overflow-x: auto; display: flex; flex-direction: row; }
            .cell { width: 30px; height: 60px; flex-shrink: 0; background-color: #f59e0b; }
            .cell.alt { background-color: #ef4444; }
            """;

        var opt = new PipelineHarness(BuildHorizontalRow(1000), css, width: 300, height: 120);
        var refH = new PipelineHarness(BuildHorizontalRow(1000), css, width: 300, height: 120);
        opt.Pipeline.MonotonicCullingEnabled = true;
        refH.Pipeline.MonotonicCullingEnabled = false;

        opt.Frame();
        refH.Frame();

        Assert.Equal(RenderBox.MonotonicHorizontal, opt.El("scroller").Render!.MonotonicChildAxis);

        double[] offsets = { 0, 15, 30, 1500, 14985, 29750 };
        float[] probeXs = { 0, 0.5f, 14, 29.5f, 30, 30.5f, 125, 249, 249.5f, 250, 270 };

        foreach (double offset in offsets)
        {
            opt.El("scroller").ScrollController.JumpTo(offset, 0);
            refH.El("scroller").ScrollController.JumpTo(offset, 0);
            opt.Frame();
            refH.Frame();

            Assert.Equal(RenderBox.MonotonicHorizontal, opt.El("scroller").Render!.MonotonicChildAxis);
            Assert.Equal(SnapshotCommands(refH.Pipeline.Frame), SnapshotCommands(opt.Pipeline.Frame));

            foreach (float px in probeXs)
            {
                var p = new Point(px, 30);
                var got = opt.Pipeline.HitTest(p);
                var expected = refH.Pipeline.HitTest(p);
                Assert.Equal(expected?.Id, got?.Id);
            }
        }
    }

    [Fact]
    public void HitTest_binary_search_checks_O_log_N_entries_on_1000_visible_items_including_after_hit_cache_replay()
    {
        const string css = """
            .scroller { width: 200px; display: flex; flex-direction: column; }
            .row { height: 2px; flex-shrink: 0; background-color: #3b82f6; }
            .row.alt { background-color: #10b981; }
            .hud { height: 20px; background-color: #111827; }
            """;

        Node BuildScene(string hudColor)
        {
            var items = new NodeList();
            for (int i = 0; i < 1000; i++)
                items.Add(new Div { Id = "r" + i, Class = i % 2 == 0 ? "row" : "row alt" });
            return new Div
            {
                Children =
                [
                    new Div { Id = "scroller", Class = "scroller", Children = items },
                    new Div { Id = "hud", Class = "hud", Style = "background-color: " + hudColor },
                ]
            };
        }

        var hudColor = new State<string>("#111827");
        var opt = new PipelineHarness(new Lambda { Render = () => BuildScene(hudColor.Value) }, css, width: 240, height: 2100);
        var refH = new PipelineHarness(new Lambda { Render = () => BuildScene("#111827") }, css, width: 240, height: 2100);
        opt.Pipeline.MonotonicCullingEnabled = true;
        refH.Pipeline.MonotonicCullingEnabled = false;

        opt.Frame();
        refH.Frame();

        Assert.Equal(RenderBox.MonotonicVertical, opt.El("scroller").Render!.MonotonicChildAxis);

        void VerifyQueries()
        {
            foreach (int idx in new[] { 0, 1, 250, 500, 750, 998, 999 })
            {
                var p = new Point(50, idx * 2 + 1);
                var hit = opt.Pipeline.HitTest(p);
                var expected = refH.Pipeline.HitTest(p);
                Assert.Equal("r" + idx, hit?.Id);
                Assert.Equal(expected?.Id, hit?.Id);
                // 二分定位到单个子项，仅检查极少数条目（远小于 1000）
                Assert.True(opt.Pipeline.LastHitTestChecks <= 10,
                    $"Expected O(log N) hit checks for r{idx}, got {opt.Pipeline.LastHitTestChecks}");
            }
        }

        // 第 1 帧（初始录制）
        VerifyQueries();

        // 第 2 帧（仅 hud 变化 → scroller 首次复用并物化 UnitHitCache）
        hudColor.Value = "#1f2937";
        opt.Frame();
        VerifyQueries();

        // 第 3 帧（仅 hud 变化 → scroller 走 TryReplayHits 重放缓存，仍保持 O(log N) 命中测试）
        hudColor.Value = "#374151";
        opt.Frame();
        VerifyQueries();
    }

    [Fact]
    public void Nested_monotonic_vertical_list_of_horizontal_rows_matches_linear_hittest()
    {
        const string css = """
            .grid { display: flex; flex-direction: column; width: 400px; }
            .grow { display: flex; flex-direction: row; height: 10px; flex-shrink: 0; }
            .gcell { width: 10px; height: 10px; flex-shrink: 0; background-color: #6366f1; }
            """;

        Node BuildGrid()
        {
            var rows = new NodeList();
            for (int r = 0; r < 24; r++)
            {
                var cells = new NodeList();
                for (int c = 0; c < 24; c++)
                    cells.Add(new Div { Id = $"c_{r}_{c}", Class = "gcell" });
                rows.Add(new Div { Id = "row_" + r, Class = "grow", Children = cells });
            }
            return new Div { Id = "grid", Class = "grid", Children = rows };
        }

        var opt = new PipelineHarness(BuildGrid(), css, width: 400, height: 400);
        var refH = new PipelineHarness(BuildGrid(), css, width: 400, height: 400);
        opt.Pipeline.MonotonicCullingEnabled = true;
        refH.Pipeline.MonotonicCullingEnabled = false;

        opt.Frame();
        refH.Frame();

        Assert.Equal(RenderBox.MonotonicVertical, opt.El("grid").Render!.MonotonicChildAxis);
        Assert.Equal(RenderBox.MonotonicHorizontal, opt.El("row_0").Render!.MonotonicChildAxis);

        foreach (int r in new[] { 0, 5, 12, 23 })
        {
            foreach (int c in new[] { 0, 7, 16, 23 })
            {
                var p = new Point(c * 10 + 5, r * 10 + 5);
                var got = opt.Pipeline.HitTest(p);
                var expected = refH.Pipeline.HitTest(p);
                Assert.Equal($"c_{r}_{c}", got?.Id);
                Assert.Equal(expected?.Id, got?.Id);
                Assert.True(opt.Pipeline.LastHitTestChecks <= 10,
                    $"Expected nested O(log R + log C) hit checks, got {opt.Pipeline.LastHitTestChecks}");
            }
        }
    }

    [Fact]
    public void Small_containers_below_threshold_skip_monotonic_axis()
    {
        const string css = """
            .scroller { width: 200px; height: 300px; display: flex; flex-direction: column; }
            .row { height: 20px; flex-shrink: 0; background-color: #3b82f6; }
            """;

        var h = new PipelineHarness(BuildVerticalList(RenderPipeline.MinMonotonicChildren - 1), css, width: 240, height: 400);
        h.Frame();

        Assert.Equal(RenderBox.MonotonicNone, h.El("scroller").Render!.MonotonicChildAxis);
    }

    [Fact]
    public void Uniform_box_shadow_preserves_monotonicity_while_tall_outlier_shadow_disables_it()
    {
        const string uniformCss = """
            .scroller { width: 200px; height: 200px; overflow-y: auto; display: flex; flex-direction: column; }
            .row { height: 20px; flex-shrink: 0; background-color: #3b82f6; box-shadow: 0 4px 8px rgba(0, 0, 0, 0.25); }
            .row.alt { background-color: #10b981; }
            """;

        var uniform = new PipelineHarness(BuildVerticalList(40), uniformCss, width: 240, height: 220);
        uniform.Frame();
        Assert.Equal(RenderBox.MonotonicVertical, uniform.El("scroller").Render!.MonotonicChildAxis);

        // 第 5 个子项带超大阴影，其 Ink.Bottom 超过后续子项的 Ink.Bottom，破坏单调性 → 必须安全回退到 0
        const string outlierCss = """
            .scroller { width: 200px; height: 200px; overflow-y: auto; display: flex; flex-direction: column; }
            .row { height: 20px; flex-shrink: 0; background-color: #3b82f6; }
            .row.alt { background-color: #10b981; }
            .row.giant { box-shadow: 0 200px 40px #000000; }
            """;

        var opt = new PipelineHarness(BuildVerticalList(40, perItemClass: i => i == 5 ? "row giant" : "row"), outlierCss, width: 240, height: 220);
        var refH = new PipelineHarness(BuildVerticalList(40, perItemClass: i => i == 5 ? "row giant" : "row"), outlierCss, width: 240, height: 220);
        opt.Pipeline.MonotonicCullingEnabled = true;
        refH.Pipeline.MonotonicCullingEnabled = false;

        opt.Frame();
        refH.Frame();

        Assert.Equal(RenderBox.MonotonicNone, opt.El("scroller").Render!.MonotonicChildAxis);

        // 滚到 r5 已离开视口、但阴影仍在视口内时，确保阴影完全不被错误剔除
        opt.El("scroller").ScrollController.JumpTo(0, 150);
        refH.El("scroller").ScrollController.JumpTo(0, 150);
        opt.Frame();
        refH.Frame();

        Assert.Equal(SnapshotCommands(refH.Pipeline.Frame), SnapshotCommands(opt.Pipeline.Frame));
    }

    [Theory]
    [InlineData("negative-margin", ".row.special { margin-top: -30px; }")]
    [InlineData("order", ".row.special { order: -1; }")]
    [InlineData("position-absolute", ".row.special { position: absolute; top: 0; left: 0; width: 40px; }")]
    [InlineData("position-relative", ".row.special { position: relative; top: -10px; }")]
    [InlineData("transform", ".row.special { transform: translateY(-40px); }")]
    [InlineData("z-index", ".row.special { z-index: 2; }")]
    [InlineData("display-contents", ".row.special { display: contents; }")]
    public void Non_monotonic_or_layered_edge_cases_disable_monotonicity_and_match_linear(string _, string extraCss)
    {
        string css = """
            .scroller { position: relative; width: 200px; height: 150px; overflow-y: auto; display: flex; flex-direction: column; }
            .row { height: 20px; flex-shrink: 0; background-color: #3b82f6; }
            .row.alt { background-color: #10b981; }
            """ + "\n" + extraCss;

        var opt = new PipelineHarness(BuildVerticalList(32, perItemClass: i => i == 10 ? "row special" : "row"), css, width: 240, height: 200);
        var refH = new PipelineHarness(BuildVerticalList(32, perItemClass: i => i == 10 ? "row special" : "row"), css, width: 240, height: 200);
        opt.Pipeline.MonotonicCullingEnabled = true;
        refH.Pipeline.MonotonicCullingEnabled = false;

        opt.Frame();
        refH.Frame();

        Assert.Equal(RenderBox.MonotonicNone, opt.El("scroller").Render!.MonotonicChildAxis);

        foreach (double scrollY in new double[] { 0, 120, 240 })
        {
            opt.El("scroller").ScrollController.JumpTo(0, scrollY);
            refH.El("scroller").ScrollController.JumpTo(0, scrollY);
            opt.Frame();
            refH.Frame();

            Assert.Equal(SnapshotCommands(refH.Pipeline.Frame), SnapshotCommands(opt.Pipeline.Frame));
            for (float py = 5; py < 150; py += 15)
            {
                var p = new Point(20, py);
                Assert.Equal(refH.Pipeline.HitTest(p)?.Id, opt.Pipeline.HitTest(p)?.Id);
            }
        }
    }

    [Fact]
    public void Reverse_flex_directions_safely_disable_monotonicity()
    {
        const string colRevCss = """
            .scroller { width: 200px; height: 150px; overflow-y: auto; display: flex; flex-direction: column-reverse; }
            .row { height: 20px; flex-shrink: 0; background-color: #3b82f6; }
            """;

        var colRev = new PipelineHarness(BuildVerticalList(32), colRevCss, width: 240, height: 200);
        colRev.Frame();
        Assert.Equal(RenderBox.MonotonicNone, colRev.El("scroller").Render!.MonotonicChildAxis);

        const string rowRevCss = """
            .hscroller { width: 200px; height: 80px; overflow-x: auto; display: flex; flex-direction: row-reverse; }
            .cell { width: 20px; height: 40px; flex-shrink: 0; background-color: #f59e0b; }
            """;

        var rowRev = new PipelineHarness(BuildHorizontalRow(32), rowRevCss, width: 240, height: 120);
        rowRev.Frame();
        Assert.Equal(RenderBox.MonotonicNone, rowRev.El("scroller").Render!.MonotonicChildAxis);
    }

    [Fact]
    public void Gradients_with_stack_and_heap_stop_counts_and_mask_calc_render_cleanly()
    {
        // 同时验证 BoxPainter 栈上缓冲（<= 16 stops）与堆上回退（> 16 stops）及 BoxPainter.MaskGeometry 零分配 calc/min/max/clamp 求值
        var manyStops = new List<string>();
        for (int i = 0; i < 20; i++)
            manyStops.Add(i % 2 == 0 ? $"#ff0000 {i * 5}%" : $"#0000ff {i * 5}%");

        string css = $$"""
            .g1 { width: 100px; height: 40px; background-image: linear-gradient(90deg, #ff0000, 30%, #00ff00, #0000ff); }
            .g2 { width: 100px; height: 40px; background-image: radial-gradient(circle, {{string.Join(", ", manyStops)}}); }
            .g3 { width: 100px; height: 40px; background-image: conic-gradient(from 45deg, #ff0000, #00ff00, #0000ff); }
            .masked {
                width: 100px; height: 40px; background-color: #2563eb;
                mask-image: linear-gradient(90deg, #000, transparent);
                mask-position: calc(10% + 4px) min(20px, 50%);
                mask-size: clamp(20px, 50%, 80px) max(10px, 25%);
                mask-repeat: no-repeat;
            }
            """;

        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Div { Id = "g1", Class = "g1" },
                new Div { Id = "g2", Class = "g2" },
                new Div { Id = "g3", Class = "g3" },
                new Div { Id = "m", Class = "masked" },
            ]
        }, css, width: 200, height: 200);

        h.Frame();
        using var bmp = h.Render();
        Assert.True(h.Pipeline.Frame.CommandCount > 0);
        Assert.NotNull(h.Pipeline.LayerDescriptionTree);
    }
}
