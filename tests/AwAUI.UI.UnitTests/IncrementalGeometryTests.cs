namespace AwAUI.UI.UnitTests;

/// <summary>
/// 绝对几何的增量遍历：只有对齐盒（相对父盒）真的变化了的子树才重新计算，其余元素的
/// <see cref="Element.BoundingRect"/> 保持上一帧的值；父元素整体平移、滚动容器平移仍然逐元素更新。
/// 跳过干净子树不能改变任何结果——用「强制全量遍历」的差分对比验证。
/// </summary>
public class IncrementalGeometryTests
{
    const string Css = """
        .page { position: relative; width: 320px; height: 240px; }
        .card { position: absolute; left: 0; top: 0; width: 30px; height: 20px; background: #ff0000; }
        .row { height: 10px; background: #eeeeee; }
        """;

    static Div Page(int rows, out Div card)
    {
        card = new Div { Id = "card", Class = "card" };
        var page = new Div { Id = "page", Class = "page", Children = { card } };
        for (int i = 0; i < rows; i++) page.Children.Add(new Div { Id = "row-" + i, Class = "row" });
        return page;
    }

    [Fact]
    public void Moving_an_absolute_element_walks_only_its_subtree()
    {
        var page = Page(200, out _);
        var h = new PipelineHarness(page, Css);
        h.Frame();
        int full = h.Pipeline.LastGeometryWalkCount;
        Assert.True(full >= 200, $"首帧应全量遍历，实际访问 {full} 个元素");
        var rows = Enumerable.Range(0, 200).Select(i => h.Box("row-" + i)).ToArray();

        h.El("card").SetStyleOverride("left", "40px");
        h.Frame();

        Assert.Equal(new Rect(40, 0, 30, 20), h.Box("card"));
        for (int i = 0; i < rows.Length; i++) Assert.Equal(rows[i], h.Box("row-" + i));
        Assert.True(h.Pipeline.LastGeometryWalkCount < 20,
            $"只应遍历根与移动元素的子树，实际访问 {h.Pipeline.LastGeometryWalkCount} 个元素");
    }

    [Fact]
    public void Resizing_a_row_moves_following_rows_but_not_absolute_siblings()
    {
        var page = Page(50, out _);
        var h = new PipelineHarness(page, Css);
        h.Frame();
        Assert.Equal(new Rect(0, 10, 320, 10), h.Box("row-1"));

        h.El("row-0").SetStyleOverride("height", "30px");
        h.Frame();

        Assert.Equal(new Rect(0, 0, 320, 30), h.Box("row-0"));
        Assert.Equal(new Rect(0, 30, 320, 10), h.Box("row-1"));
        Assert.Equal(new Rect(0, 510, 320, 10), h.Box("row-49"));
        // 绝对定位相对页面的边框盒：兄弟变高不影响它
        Assert.Equal(new Rect(0, 0, 30, 20), h.Box("card"));
    }

    [Fact]
    public void Hidden_subtree_is_restored_after_being_shown_again()
    {
        var page = Page(10, out _);
        var h = new PipelineHarness(page, Css);
        h.Frame();
        Assert.Equal(new Rect(0, 20, 320, 10), h.Box("row-2"));

        // display:none 的子树由几何遍历隐藏（BoundingRect 归零），恢复后按新的布局重新计算
        h.El("row-1").SetStyleOverride("display", "none");
        h.Frame();
        Assert.Equal(0f, h.Box("row-1").Width);
        Assert.Equal(0f, h.Box("row-1").Height);
        Assert.Equal(new Rect(0, 10, 320, 10), h.Box("row-2")); // 上移

        h.El("row-1").SetStyleOverride("display", null);
        h.Frame();
        Assert.Equal(new Rect(0, 10, 320, 10), h.Box("row-1"));
        Assert.Equal(new Rect(0, 20, 320, 10), h.Box("row-2"));
    }

    // ------------------------------------------------------------ 差分：增量 == 全量

    const string DiffCss = """
        .page { position: relative; width: 320px; height: 240px; }
        .scroller { overflow: auto; width: 300px; height: 200px; }
        .body { height: 900px; }
        .row { height: 12px; background: #eeeeee; }
        .sticky { position: sticky; top: 8px; height: 20px; background: #ff0000; }
        .card { position: absolute; left: 0; top: 0; width: 30px; height: 20px; background: #00ff00; }
        .fixed { position: fixed; left: 5px; top: 5px; width: 10px; height: 10px; background: #0000ff; }
        """;

    static readonly string[] DiffIds =
    [
        "page", "scroller", "body", "sticky", "card", "fixed", "row-0", "row-3", "row-5", "row-10", "row-49",
    ];

    static Div DiffPage()
    {
        var body = new Div { Id = "body", Class = "body" };
        for (int i = 0; i < 50; i++) body.Children.Add(new Div { Id = "row-" + i, Class = "row" });
        body.Children.Add(new Div { Id = "sticky", Class = "sticky" });
        return new Div
        {
            Id = "page",
            Class = "page",
            Children =
            {
                new Div { Id = "scroller", Class = "scroller", Children = { body } },
                new Div { Id = "card", Class = "card" },
                new Div { Id = "fixed", Class = "fixed" },
            },
        };
    }

    [Fact]
    public void Incremental_geometry_matches_forced_full_walk_across_scroll_and_style_changes()
    {
        var incremental = new PipelineHarness(DiffPage(), DiffCss);
        var full = new PipelineHarness(DiffPage(), DiffCss);
        full.Pipeline.ForceFullGeometryWalk = true;

        void Step(int frame)
        {
            incremental.Frame();
            full.Frame();
            foreach (var id in DiffIds)
                Assert.Equal(full.Box(id), incremental.Box(id));
        }

        Step(0); // 首帧
        incremental.El("scroller").ScrollController.JumpTo(new Point(0, 60));
        full.El("scroller").ScrollController.JumpTo(new Point(0, 60));
        Step(1); // 滚动：粘性盒改变视觉位置
        incremental.El("card").SetStyleOverride("left", "40px");
        full.El("card").SetStyleOverride("left", "40px");
        Step(2); // 绝对定位移动（布局变化）
        incremental.El("scroller").ScrollController.JumpTo(new Point(0, 300));
        full.El("scroller").ScrollController.JumpTo(new Point(0, 300));
        Step(3);
        incremental.El("row-5").SetStyleOverride("height", "30px");
        full.El("row-5").SetStyleOverride("height", "30px");
        Step(4); // 内容变高：后面的行整体下移
        incremental.El("scroller").ScrollController.JumpTo(new Point(0, 0));
        full.El("scroller").ScrollController.JumpTo(new Point(0, 0));
        Step(5);
    }
}
