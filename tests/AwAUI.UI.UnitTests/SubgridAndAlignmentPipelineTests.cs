using AwAUI.Layout;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 端到端管线测试（CSS → 级联 → <see cref="LayoutMapper"/> → <see cref="LayoutEngine"/> → <see cref="RenderPipeline"/>）：
/// Box Alignment 溢出保护（<c>safe</c>/<c>unsafe</c>）、<c>last baseline</c> 以及 CSS Grid Level 2 <c>subgrid</c>。
/// </summary>
public class SubgridAndAlignmentPipelineTests
{
    [Fact]
    public void Safe_alignment_in_flex_and_grid_prevents_start_overflow_end_to_end()
    {
        var h = new PipelineHarness(
            new Div
            {
                Children =
                [
                    new Div { Id = "fsafe", Children = [new Div { Id = "a" }] },
                    new Div { Id = "funsafe", Children = [new Div { Id = "b" }] },
                    new Div { Id = "gsafe", Children = [new Div { Id = "c" }] },
                ],
            },
            "#fsafe { display: flex; width: 100px; height: 40px; justify-content: safe center; align-items: safe end; }" +
            "#funsafe { display: flex; width: 100px; height: 40px; justify-content: unsafe center; }" +
            "#a, #b { width: 160px; height: 60px; flex-shrink: 0; }" +
            "#gsafe { display: grid; width: 100px; height: 40px; grid-template-columns: 60px; grid-template-rows: 30px; place-items: safe end safe center; }" +
            "#c { width: 100px; height: 50px; }",
            width: 300, height: 300);

        Assert.Equal(0, h.Box("a").X);
        Assert.Equal(0, h.Box("a").Y);
        Assert.Equal(-30, h.Box("b").X);
        Assert.Equal(0, h.Box("c").X);
        Assert.Equal(h.Box("gsafe").Y, h.Box("c").Y);
    }

    [Fact]
    public void Last_baseline_aligns_multi_line_text_items_end_to_end()
    {
        var h = new PipelineHarness(
            new Div
            {
                Id = "row",
                Children =
                [
                    new Div { Id = "tall", Children = [new Text("line1") { Id = "t1" }, new Text("line2") { Id = "t2" }] },
                    new Div { Id = "short", Children = [new Text("one") { Id = "t3" }] },
                ],
            },
            "#row { display: flex; width: 200px; align-items: last baseline; } text { font-size: 10px; line-height: 20px; }",
            width: 300, height: 200);

        // tall 有 2 行文本（高 40），short 有 1 行文本（高 20）→ last baseline 对齐末行，short 向下偏移 20
        Assert.Equal(0, h.Box("tall").Y);
        Assert.Equal(20, h.Box("short").Y);
    }

    [Fact]
    public void Subgrid_end_to_end_with_gap_inheritance_override_and_named_lines()
    {
        var h = new PipelineHarness(
            new Div
            {
                Id = "grid",
                Children =
                [
                    new Div
                    {
                        Id = "sub1",
                        Children = [new Div { Id = "s1a" }, new Div { Id = "s1b" }],
                    },
                    new Div
                    {
                        Id = "sub2",
                        Children = [new Div { Id = "s2a" }, new Div { Id = "s2b" }],
                    },
                ],
            },
            "#grid { display: grid; width: 320px; grid-template-columns: [a] 100px [b] 100px [c] 100px [d]; column-gap: 10px; row-gap: 8px; grid-auto-rows: 30px; }" +
            "#sub1 { display: grid; grid-column: 1 / 4; grid-template-columns: subgrid; }" +
            "#s1a { grid-column: a / b; } #s1b { grid-column: c / d; }" +
            "#sub2 { display: grid; grid-column: 1 / 3; grid-template-columns: subgrid; column-gap: 0px; }",
            width: 400, height: 200);

        // sub1 继承 column-gap: 10px 与父网格线名 a/b/c/d
        Assert.Equal(new Rect(0, 0, 100, 30), h.Box("s1a"));
        Assert.Equal(new Rect(220, 0, 100, 30), h.Box("s1b"));
        // sub2 显式覆盖 column-gap: 0px → 每列向中间扩展 5px，各宽 105px，无缝拼接
        Assert.Equal(new Rect(0, 38, 105, 30), h.Box("s2a"));
        Assert.Equal(new Rect(105, 38, 105, 30), h.Box("s2b"));

        // 确认 LayoutMapper 正确区分 gap: normal（继承）与 gap: 0px（显式）
        Assert.False(RenderBox.Get(h.El("sub1")).Layout!.Style.HasExplicitColumnGap);
        Assert.True(RenderBox.Get(h.El("sub2")).Layout!.Style.HasExplicitColumnGap);
        Assert.True(RenderBox.Get(h.El("sub1")).Layout!.Style.GridTemplateColumns!.IsSubgrid);
    }

    [Fact]
    public void Subgrid_in_non_grid_parent_falls_back_to_none_end_to_end()
    {
        var h = new PipelineHarness(
            new Div
            {
                Id = "parent",
                Children =
                [
                    new Div
                    {
                        Id = "sub",
                        Children = [new Div { Id = "a" }, new Div { Id = "b" }],
                    },
                ],
            },
            "#parent { display: block; width: 200px; }" +
            "#sub { display: grid; grid-template-columns: subgrid; }" +
            "#a { width: 50px; height: 20px; } #b { width: 60px; height: 30px; }",
            width: 300, height: 200);

        Assert.Equal(new Rect(0, 0, 50, 20), h.Box("a"));
        Assert.Equal(new Rect(0, 20, 60, 30), h.Box("b"));
    }
}
