namespace AwAUI.UI.UnitTests;

/// <summary>
/// 子元素集合变化（<see cref="ElementDirtyFlags.Children"/>）：父元素重录，但受损区域只来自插入 / 移除 / 移动的子元素，
/// 不是整个父元素的墨迹。
/// </summary>
public class ChildrenDamageTests
{
    const string Css = ".list { display: flex; flex-direction: column; } .row { height: 20px; background-color: #3366ff; }";

    static PipelineHarness List(State<int> count) => new(new Lambda
    {
        Render = () =>
        {
            var rows = new NodeList();
            for (int i = 0; i < count.Value; i++) rows.Add(new Div { Key = i, Class = "row" });
            return new Div { Class = "list", Children = rows };
        },
    }, Css, width: 400, height: 300);

    [Fact]
    public void Dense_updates_match_full_ink_after_move_clip_and_scroll()
    {
        var size = new State<int>(10);
        PipelineHarness Create(bool force)
        {
            var page = new Div { Id = "clip", Style = "height:120px;overflow:auto" };
            for (int i = 0; i < 180; ++i)
                page.Children.Add(new Div
                {
                    Children =
                    [
                        new Div { Class = "row", BindStyle = () => $"width:{size.Value}px;height:{size.Value}px" },
                        new Div { Id = "static" + i, Class = "row", Children = [new Text("unchanged")] },
                    ],
                });
            var h = new PipelineHarness(page, Css, scale: 1.5f);
            h.Pipeline.ForceFullGeometryWalk = force;
            h.Frame();
            return h;
        }
        var incremental = Create(false);
        var full = Create(true);
        foreach (var width in new[] { 25, 60, 12, 10 })
        {
            size.Value = width;
            foreach (var h in new[] { incremental, full })
            {
                h.Frame();
                h.El("clip").ScrollController.JumpTo(0, width == 60 ? 4200 : 0);
                h.Frame();
            }
            for (int i = 0; i < 180; ++i)
                Assert.Equal(full.El("static" + i).Render!.Ink, incremental.El("static" + i).Render!.Ink);
            using var a = incremental.Render();
            using var b = full.Render();
            Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
        }
    }

    [Fact]
    public void Appending_a_row_damages_only_the_new_row()
    {
        var count = new State<int>(5);
        var h = List(count);
        h.Frame();
        count.Value = 6;
        h.Frame();
        var d = Assert.IsType<Rect>(h.Pipeline.LastDamage);
        // 新行位于 y = 100..120；父容器（400 × 120）没有自身外观变化，不整体计入
        Assert.True(d.Top >= 99 && d.Bottom <= 121, d.ToString());
    }

    [Fact]
    public void Removing_a_row_damages_the_removed_row_and_the_rows_that_moved_up()
    {
        var count = new State<int>(5);
        var h = List(count);
        h.Frame();
        count.Value = 4;
        h.Frame();
        var d = Assert.IsType<Rect>(h.Pipeline.LastDamage);
        Assert.True(d.Top >= 79 && d.Bottom <= 101, d.ToString());
    }
}
