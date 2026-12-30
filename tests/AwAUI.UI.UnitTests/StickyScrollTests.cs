using AwAUI.Headless;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// <c>position: sticky</c> 的端到端行为（design/08）：静态空间、滚动偏移下的视觉位置、包含块约束、裁剪与命中测试。
/// 几何在滚动时由 <see cref="RenderPipeline"/> 的纯滚动遍历更新，不重新布局。
/// </summary>
public class StickyScrollTests
{
    const string Css = ScrollSupport.Css + """
        .body { height: 500px; }
        .spacer { height: 100px; }
        .sticky { position: sticky; top: 10px; height: 20px; background-color: #ef4444; }
        .low { top: 140px; }
        .bottom-sticky { position: sticky; bottom: 10px; height: 20px; background-color: #3b82f6; }
        .high-spacer { height: 400px; }
        .tail { height: 300px; }
        """;

    static Node Scroller(params Node[] children) => new Div { Id = "scroller", Class = "scroller", Children = new NodeList(children) };

    static Node App(Node scroller) => new Lambda { Render = () => scroller };

    static (UIHost Host, HeadlessWindow Window, ManualUIClock Clock) Make(string css, Node tree, float w = 320, float h = 240)
        => ScrollSupport.Create(App(tree), w: w, h: h, css: css, smooth: false);

    static void Scroll(UIHost host, float x, float y)
    {
        host.Root.RootElement.ById("scroller").ScrollController.JumpTo(new Point(x, y));
        host.RunFrame();
    }

    static float Top(UIHost host, string id) => host.Root.RootElement.ById(id).BoundingRect.Y;

    [Fact]
    public void Mixed_scroll_offsets_match_full_ink_and_hit_tests_on_reversal()
    {
        const string css = Css + """
            .mixed { position: relative; width: 420px; height: 460px; background-color: #fff; }
            .pinned { left: 9px; width: 100px; overflow: visible; }
            .badge { position: absolute; top: -12px; left: 87px; width: 48px; height: 40px; background-color: #25d366; }
            .fixed { position: fixed; top: 99px; left: 68px; width: 28px; height: 19px; background-color: #555; }
            .normal { height: 45px; background-color: #777; }
            """;
        static Node Tree() => Scroller(
            new Div
            {
                Id = "mixed", Class = "mixed",
                Children =
                [
                    new Div { Class = "spacer" },
                    new Div { Id = "pin", Class = "sticky pinned", Children = [new Div { Id = "badge", Class = "badge" }] },
                    new Div { Id = "normal", Class = "normal" },
                    new Div { Id = "fixed", Class = "fixed" },
                ],
            },
            new Div { Class = "tail" });
        var (host, window, _) = Make(css, Tree());
        var (full, reference, _) = Make(css, Tree());
        full.Pipeline.ForceFullGeometryWalk = true;
        foreach (var (x, y) in new[] { (4, 17), (62, 90), (119, 149), (127, 437), (0, 476), (19, 185), (0, 0) })
        {
            Scroll(host, x, y);
            Scroll(full, x, y);
            Assert.False(host.LastFrame.Pipeline.LayoutRan);
            Assert.Equal(ScrollSupport.Pixels(reference), ScrollSupport.Pixels(window));
            foreach (var id in new[] { "scroller", "mixed", "pin", "badge", "fixed", "normal" })
                Assert.Equal(full.Root.RootElement.ById(id).Render!.Ink, host.Root.RootElement.ById(id).Render!.Ink);
            foreach (var pt in new[] { new Point(49, 52), new Point(137, 48), new Point(76, 106), new Point(212, 173) })
                Assert.Equal(full.Pipeline.HitTest(pt)?.Id, host.Pipeline.HitTest(pt)?.Id);
        }
    }

    [Theory]
    [InlineData(-400)]
    [InlineData(200)]
    public void Scrolling_a_projected_sibling_of_a_sticky_row_matches_full_ink(int z)
    {
        string css = ScrollSupport.Css + $$"""
            .scroller { perspective: 400px; }
            #row-0 { position: sticky; top: 0; }
            #row-7 { transform: translateZ({{z}}px); background-color: red; }
            """;
        var (host, window, _) = ScrollSupport.Create(new ScrollSupport.ListApp(), css: css);
        var (full, reference, _) = ScrollSupport.Create(new ScrollSupport.ListApp(), css: css);
        full.Pipeline.ForceFullGeometryWalk = true;

        foreach (int y in new[] { 60, 100, 150, 190, 220, 250, 300, 190, 0 })
        {
            Scroll(host, 0, y);
            Scroll(full, 0, y);
            Assert.False(host.LastFrame.Pipeline.LayoutRan);
            Assert.Equal(ScrollSupport.Pixels(reference), ScrollSupport.Pixels(window));
            foreach (string id in new[] { "row-7", "scroller" })
                Assert.Equal(full.Root.RootElement.ById(id).Render!.Ink, host.Root.RootElement.ById(id).Render!.Ink);
        }
    }

    // ------------------------------------------------------------ 纵向

    [Fact]
    public void Top_sticky_scrolls_normally_then_sticks_and_leaves_with_the_containing_block()
    {
        var tree = Scroller(
            new Div
            {
                Id = "body", Class = "body",
                Children =
                [
                    new Div { Id = "spacer", Class = "spacer" },
                    new Div { Id = "sticky", Class = "sticky" },
                ],
            },
            new Div { Id = "tail", Class = "tail" });
        var (host, window, _) = Make(Css, tree);

        // 滚动容器边框 2：视口 (22,32) 196×146，粘性行 top:10 → 粘附线 y = 42；静态位置 32+100 = 132
        Assert.Equal(132, Top(host, "sticky"), 0.5f);
        Scroll(host, 0, 50);
        Assert.Equal(82, Top(host, "sticky"), 0.5f);   // 阈值前随内容滚动
        Scroll(host, 0, 90);
        Assert.Equal(42, Top(host, "sticky"), 0.5f);   // 到达 top inset
        // 增量绘制与整帧光栅化一致：粘性盒画在视觉位置，并被滚动容器裁剪
        Assert.Equal(ScrollSupport.FullRaster(host), ScrollSupport.Pixels(window));
        Scroll(host, 0, 300);
        Assert.Equal(42, Top(host, "sticky"), 0.5f);   // 粘住
        Assert.Equal(ScrollSupport.FullRaster(host), ScrollSupport.Pixels(window));
        // 包含块的末端 532；滚动 500 后它在 32：粘性盒被它的结束边带走（32 − 20 = 12）
        Scroll(host, 0, 500);
        Assert.Equal(12, Top(host, "sticky"), 0.5f);
        Scroll(host, 0, 550);
        Assert.Equal(-38, Top(host, "sticky"), 0.5f);
        Assert.False(host.LastFrame.Pipeline.LayoutRan);
    }

    [Fact]
    public void Bottom_sticky_sticks_at_the_end_inset_and_resumes_normal_flow()
    {
        var tree = Scroller(
            new Div
            {
                Id = "body", Class = "body",
                Children =
                [
                    new Div { Class = "high-spacer" },
                    new Div { Id = "sticky", Class = "bottom-sticky" },
                ],
            },
            new Div { Class = "tail" });
        var (host, _, _) = Make(Css, tree);

        // 静态 y = 32 + 400 = 432；视口底 178，bottom:10 → 粘附线 178 − 10 − 20 = 148
        Assert.Equal(148, Top(host, "sticky"), 0.5f);
        Scroll(host, 0, 200);
        Assert.Equal(148, Top(host, "sticky"), 0.5f);
        Scroll(host, 0, 284);
        Assert.Equal(148, Top(host, "sticky"), 0.5f);
        Scroll(host, 0, 350);
        Assert.Equal(82, Top(host, "sticky"), 0.5f);   // 阈值后随内容滚出
    }

    // ------------------------------------------------------------ 纵向 + 横向 inset

    [Fact]
    public void Simultaneous_top_and_left_insets_offset_both_axes()
    {
        const string css = ScrollSupport.Css + """
            .hbody { height: 500px; }
            .hspace { height: 100px; }
            .hrow { position: sticky; top: 10px; left: 10px; width: 40px; height: 20px; background-color: #22c55e; }
            """;
        var tree = Scroller(new Div
        {
            Id = "body", Class = "hbody",
            Children =
            [
                new Div { Class = "hspace" },
                new Div { Id = "sticky", Class = "hrow" },
            ],
        }, new Div { Class = "wide" });
        var (host, _, _) = Make(css, tree);

        // 静态 (22, 132)；视口 (22,32,196,146)。left inset 使盒一开始就内缩到 x = 32（内容左缘与视口重合），
        // 纵向仍随内容滚动，直到 top inset 的粘附线 y = 42
        var r = host.Root.RootElement.ById("sticky").BoundingRect;
        Assert.Equal(32, r.X, 0.5f);
        Assert.Equal(132, r.Y, 0.5f);
        Scroll(host, 0, 90);
        r = host.Root.RootElement.ById("sticky").BoundingRect;
        Assert.Equal(32, r.X, 0.5f);
        Assert.Equal(42, r.Y, 0.5f);
        Scroll(host, 90, 0);
        r = host.Root.RootElement.ById("sticky").BoundingRect;
        Assert.Equal(32, r.X, 0.5f);
        Assert.Equal(132, r.Y, 0.5f);
    }

    [Fact]
    public void Left_sticky_honours_the_scrollport_and_containing_block_end_edge()
    {
        const string css = ScrollSupport.Css + """
            .hbody { display: flex; width: 600px; height: 150px; }
            .hspacer { width: 100px; height: 20px; flex: none; }
            .hl { position: sticky; left: 10px; width: 20px; height: 20px; flex: none; background-color: #22c55e; }
            .wide { width: 800px; height: 10px; }
            """;
        var tree = Scroller(
            new Div
            {
                Id = "body", Class = "hbody",
                Children =
                [
                    new Div { Class = "hspacer" },
                    new Div { Id = "sticky", Class = "hl" },
                ],
            },
            new Div { Class = "wide" });
        var (host, _, _) = Make(css, tree);
        Assert.Equal(122, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
        Scroll(host, 50, 0);
        Assert.Equal(72, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
        Scroll(host, 90, 0);
        Assert.Equal(32, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
        Scroll(host, 200, 0);
        Assert.Equal(32, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
        // 包含块右端 622：滚动 590 后它在 32，粘性盒随之移出（32 − 20 = 12）
        Scroll(host, 590, 0);
        Assert.Equal(12, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
    }

    [Fact]
    public void Right_sticky_resolves_against_the_right_scrollport_edge()
    {
        const string css = ScrollSupport.Css + """
            .hbody { display: flex; width: 600px; height: 150px; }
            .hspacer { width: 400px; height: 20px; flex: none; }
            .hr { position: sticky; right: 10px; width: 20px; height: 20px; flex: none; background-color: #3b82f6; }
            .wide { width: 800px; height: 10px; }
            """;
        var tree = Scroller(
            new Div
            {
                Id = "body", Class = "hbody",
                Children =
                [
                    new Div { Class = "hspacer" },
                    new Div { Id = "sticky", Class = "hr" },
                ],
            },
            new Div { Class = "wide" });
        var (host, _, _) = Make(css, tree);
        // 静态 x = 422；视口右 218，right:10 → 粘附线 218 − 10 − 20 = 188
        Assert.Equal(188, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
        Scroll(host, 234, 0);
        Assert.Equal(188, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
        Scroll(host, 300, 0);
        Assert.Equal(122, host.Root.RootElement.ById("sticky").BoundingRect.X, 0.5f);
    }

    // ------------------------------------------------------------ 命中测试 / 裁剪 / 回归

    [Fact]
    public void Hit_testing_follows_the_visual_sticky_position()
    {
        var tree = Scroller(
            new Div
            {
                Id = "body", Class = "body",
                Children =
                [
                    new Div { Id = "spacer", Class = "spacer" },
                    new Div { Id = "sticky", Class = "sticky" },
                ],
            },
            new Div { Class = "tail" });
        var (host, _, _) = Make(Css, tree);
        // 静止时 y=50 仍属于 spacer
        Assert.Equal("spacer", host.Pipeline.HitTest(new Point(50, 50))?.Id);
        Scroll(host, 0, 90);
        // 粘住后视觉位置在 42..62：命中粘性元素，而不是它静态时所在的区域
        Assert.Equal("sticky", host.Pipeline.HitTest(new Point(50, 50))?.Id);
        Assert.NotEqual("sticky", host.Pipeline.HitTest(new Point(50, 140))?.Id);
    }

    [Fact]
    public void The_scrollport_clips_the_sticky_element_for_hit_testing()
    {
        const string css = ScrollSupport.Css + """
            .body { height: 500px; }
            .spacer { height: 100px; }
            .sticky { position: sticky; top: 140px; height: 20px; background-color: #ef4444; }
            """;
        var tree = Scroller(new Div
        {
            Id = "body", Class = "body",
            Children =
            [
                new Div { Class = "spacer" },
                new Div { Id = "sticky", Class = "sticky" },
            ],
        });
        var (host, _, _) = Make(css, tree);
        // 静态 132 → 粘附线 32+140 = 172，盒 172..192；视口底 178
        Assert.Equal(172, Top(host, "sticky"), 0.5f);
        Assert.Equal("sticky", host.Pipeline.HitTest(new Point(50, 175))?.Id);
        // 视口外的部分被裁剪，不能命中
        Assert.NotEqual("sticky", host.Pipeline.HitTest(new Point(50, 185))?.Id);
    }

    [Fact]
    public void Sticky_without_insets_and_static_siblings_are_unaffected()
    {
        const string css = ScrollSupport.Css + """
            .body { height: 500px; }
            .no-inset { position: sticky; height: 20px; }
            .plain { height: 20px; }
            """;
        var tree = Scroller(new Div
        {
            Id = "body", Class = "body",
            Children =
            [
                new Div { Id = "plain", Class = "plain" },
                new Div { Id = "no-inset", Class = "no-inset" },
            ],
        });
        var (host, _, _) = Make(css, tree);
        Assert.Equal(Position.Sticky, RenderBox.Get(host.Root.RootElement.ById("no-inset")).Layout!.Style.Position);
        Assert.Equal(32, Top(host, "plain"), 0.5f);
        Assert.Equal(52, Top(host, "no-inset"), 0.5f);
        Scroll(host, 0, 100);
        // 没有 inset 的 sticky 与 static 一样随内容滚动
        Assert.Equal(-68, Top(host, "plain"), 0.5f);
        Assert.Equal(-48, Top(host, "no-inset"), 0.5f);
    }

    [Fact]
    public void Nested_scroll_containers_resolve_against_the_nearest_scrollport()
    {
        const string css = ScrollSupport.Css + """
            .outer-body { height: 600px; }
            .inner { height: 80px; overflow: auto; margin: 0; }
            .inner-body { height: 300px; }
            .inner-space { height: 100px; }
            .inner-sticky { position: sticky; top: 5px; height: 20px; background-color: #a855f7; }
            """;
        var tree = Scroller(new Div
        {
            Id = "outer-body", Class = "outer-body",
            Children =
            [
                new Div
                {
                    Id = "inner", Class = "inner",
                    Children =
                    [
                        new Div
                        {
                            Id = "inner-body", Class = "inner-body",
                            Children =
                            [
                                new Div { Class = "inner-space" },
                                new Div { Id = "sticky", Class = "inner-sticky" },
                            ],
                        },
                    ],
                },
            ],
        });
        var (host, _, _) = Make(css, tree);
        var inner = host.Root.RootElement.ById("inner");
        host.Root.RootElement.ById("inner").ScrollController.JumpTo(new Point(0, 120));
        host.RunFrame();
        // 内层视口顶部 = inner 边框盒顶部；top:5 相对它，而不受外层滚动影响
        Assert.Equal(inner.BoundingRect.Y + 5, Top(host, "sticky"), 0.5f);
        Scroll(host, 0, 40);
        Assert.Equal(inner.BoundingRect.Y + 5, Top(host, "sticky"), 0.5f);
    }

    [Fact]
    public void Unmounting_sticky_subtrees_prunes_sticky_registrations_without_retaining_detached_rows()
    {
        var startIndex = new State<int>(0);
        Node BuildTree()
        {
            int s = startIndex.Value;
            var rows = new NodeList(10);
            for (int i = 0; i < 10; i++)
            {
                int rowNum = s + i;
                rows.Add(new Div
                {
                    Key = $"row-{rowNum}",
                    Class = "row",
                    Children =
                    [
                        new Div { Class = "sticky" },
                    ],
                });
            }
            return Scroller(new Div { Id = "body", Class = "body", Children = rows });
        }

        var (host, _, _) = ScrollSupport.Create(new Lambda { Render = BuildTree }, w: 320, h: 240, css: Css, smooth: false);
        Assert.Equal(10, host.Pipeline.TrackedStickyElementCount);

        WeakReference CaptureFirstRowWeakRef()
        {
            var body = host.Root.RootElement.ById("body");
            return new WeakReference(body.Children[0]);
        }

        var firstRowRef = CaptureFirstRowWeakRef();

        // 模拟虚拟列表反复翻页卸载旧的 sticky 行子树
        for (int page = 1; page <= 20; page++)
        {
            startIndex.Value = page * 10;
            host.RunFrame();
        }

        Assert.Equal(10, host.Pipeline.TrackedStickyElementCount);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(firstRowRef.IsAlive);
    }
}
