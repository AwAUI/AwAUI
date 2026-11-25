using System.Runtime.CompilerServices;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化路径（design/27）的内存与分配回归：移除的子树不被管线的暂存缓冲与侧表保留（WeakReference + GC），
/// 没有行内内容的块容器重新同步不分配，宽度变化帧的分配与关闭模式同一量级。
/// </summary>
public class InlineMemoryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    sealed class Tag : ElementNode
    {
        readonly string _tag;

        public Tag(string tag, params Node[] children)
        {
            _tag = tag;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    /// <summary>覆盖 P0–P3、表格与列表的样式：行内盒装饰、百分比间距、图层组（含滤镜中的原子盒）、首行 / 首字母、文字裁剪、块中行内、标记与计数器、合并边框的表格。</summary>
    const string Css = """
        .deco { background-color: #fde68a; padding: 1px 5%; border: 1px solid #000; box-shadow: 0 0 2px #000; outline: 1px solid red; }
        .op { opacity: 0.5; }
        .blur { filter: blur(1px); }
        .ib { display: inline-block; width: 10px; height: 8px; background-color: #00f; }
        .fx::first-line { font-weight: 700; color: #0f766e; }
        .fx::first-letter { padding-right: 2px; color: #b91c1c; }
        .clip { background-image: linear-gradient(#f00, #00f); background-clip: text; color: transparent; }
        .gen::before { content: "[" counter(c) "]"; color: #888; }
        .gen::after { content: "!"; padding: 0 2px; background-color: #eee; }
        .list { counter-reset: c; }
        .li { display: list-item; list-style-position: inside; list-style-type: decimal; counter-increment: c; }
        .tbl { border-collapse: collapse; }
        .tbl td { border: 1px solid #000; }
        .split { background-color: #ddd; }
        """;

    static Node Rich(string id) => new Div
    {
        Id = id, Class = "fx list",
        Children =
        [
            "Lead text ",
            new Span("decorated") { Id = id + "-deco", Class = "deco" },
            " and ",
            new Span { Id = id + "-op", Class = "op blur", Children = [new Span("faded ") { Class = "gen" }, new Div { Id = id + "-atomic", Class = "ib" }] },
            new Span("clipped") { Class = "clip" },
            new Span { Id = id + "-split", Class = "split", Children = ["before ", new Div { Id = id + "-block", Children = ["block in inline"] }, " after"] },
            new Div { Class = "li gen", Children = ["item one ", new Span("x") { Class = "deco" }] },
            new Div { Class = "li", Id = id + "-li", Children = ["item two"] },
            new Tag("table", new Tag("tbody", new Tag("tr", new Tag("td", "cell") { Id = id + "-td" }, new Tag("td", new Span("b") { Class = "op" })))) { Class = "tbl" },
            " tail",
        ],
    };

    static void Collect(params WeakReference[] refs)
    {
        for (int i = 0; i < 4 && refs.Any(r => r.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference[] Probe(PipelineHarness h, params string[] ids) =>
        [.. ids.Select(id => new WeakReference(h.El(id))), .. ids.Select(id => new WeakReference(h.El(id).Render))];

    static void AssertCollected(WeakReference[] refs, string[] ids)
    {
        Collect(refs);
        for (int i = 0; i < refs.Length; i++)
            Assert.False(refs[i].IsAlive, $"{(i < ids.Length ? "element" : "render box")} {ids[i % ids.Length]} is still reachable");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Removed_rich_inline_subtree_is_collectable(bool keepSibling)
    {
        var show = new State<bool>(true);
        var h = new PipelineHarness(new Lambda
        {
            // keepSibling：宿主在移除后仍有行内内容（匿名段落重建），否则宿主只剩块级盒 / 什么都没有
            Render = () => new Div
            {
                Id = "host", Class = "fx",
                Children = show.Value
                    ? keepSibling ? ["keep ", Rich("r"), new Span("kept") { Class = "deco op" }] : [Rich("r")]
                    : keepSibling ? ["keep ", new Span("kept") { Class = "deco op" }] : [],
            },
        }, Css, 400, 600, inlineFormatting: true, tableLayout: true);
        h.Move(30, 8);
        h.Frame();
        string[] ids = ["r", "r-deco", "r-op", "r-atomic", "r-split", "r-block", "r-li", "r-td"];
        var refs = Probe(h, ids);
        show.Value = false;
        h.Frame();
        h.Move(31, 9);
        h.Frame();
        AssertCollected(refs, ids);
    }

    /// <summary>
    /// 只移除容器中的一个行内元素（容器留在树中）：它所在的图层组里带滤镜的原子行内盒的墨迹外扩登记、区间表与装饰表都不再引用它。
    /// </summary>
    [Fact]
    public void Removed_inline_element_with_filtered_atomic_is_collectable()
    {
        var show = new State<bool>(true);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Id = "host", Class = "fx",
                Children = show.Value
                    ? ["a ", new Span { Id = "group", Class = "blur deco", Children = ["in group ", new Div { Id = "atomic", Class = "ib" }] }, " z"]
                    : ["a ", " z"],
            },
        }, Css, inlineFormatting: true, tableLayout: true);
        h.Frame();
        string[] ids = ["group", "atomic"];
        var refs = Probe(h, ids);
        show.Value = false;
        h.Frame();
        AssertCollected(refs, ids);
    }

    /// <summary>只有 ::first-line / ::first-letter（没有 ::before / ::marker）的页面：移除的容器的首行登记随之清理。</summary>
    [Fact]
    public void Removed_first_line_container_is_collectable_without_other_pseudo_elements()
    {
        var show = new State<bool>(true);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Id = "host",
                Children = show.Value ? [new Div { Id = "p", Class = "fx", Children = ["First line text that wraps around"] }] : [],
            },
        }, ".fx::first-line { font-weight: 700; } .fx::first-letter { color: #f00; }", 120, 200, inlineFormatting: true, tableLayout: false);
        h.Frame();
        string[] ids = ["p"];
        var refs = Probe(h, ids);
        show.Value = false;
        h.Frame();
        // 再执行一帧（帧开始时清理离开树的伪元素登记）
        h.Root.RunFrame();
        AssertCollected(refs, ids);
    }

    /// <summary>
    /// 布局类变化重新同步只有块级子元素的容器：不建段落样式、不分配（与 <see cref="NewLayoutKnownIssuesTests"/> 中与关闭模式的对照互补，这里断言绝对上限）。
    /// </summary>
    [Fact]
    public void Resync_of_block_only_containers_does_not_allocate_paragraph_state()
    {
        static double PerFrame(bool inline)
        {
            var h = new PipelineHarness(new Div
            {
                Children = [.. Enumerable.Range(0, 20).Select(i => (Node)new Div { Class = "box", Children = [.. Enumerable.Range(0, 20).Select(j => (Node)new Div { Class = "leaf", Children = [new Div { Class = "x" }] })] })],
            }, ".leaf { height: 4px } @media (max-width: 380px) { .x { padding: 1px } .box { margin: 1px } }", 400, 300, inlineFormatting: inline, tableLayout: false);
            for (int i = 0; i < 60; i++)
            {
                h.Pipeline.SetViewport(new Size(i % 2 == 0 ? 400 : 363, 300), 1);
                h.Root.RunFrame();
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                h.Pipeline.SetViewport(new Size(i % 2 == 0 ? 400 : 363, 300), 1);
                h.Root.RunFrame();
            }
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 100.0;
        }

        double off = PerFrame(false), on = PerFrame(true);
        output.WriteLine($"relayout of 421 block containers: off {off:F0} B/frame, on {on:F0} B/frame");
        // 421 个容器：每个容器哪怕只多一个对象（≥ 24 B）也会超出 4 KB 的余量
        Assert.True(on <= off + 4096, $"relayout allocates {on:F0} B/frame with inline formatting vs {off:F0} B/frame without");
    }

    sealed class Inline : ElementNode
    {
        readonly string _tag;

        public Inline(string tag, string text)
        {
            _tag = tag;
            Children.Add(text);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    /// <summary>
    /// 宽度变化帧（40 段混合行内内容重新断行、重绘）：开启行内格式化后的分配不超过关闭时的 2.5 倍（修复前约 7 倍：每次查询选区矩形 /
    /// 行内盒片段都新建并扩容视觉单元列表）。实测约 1.6 倍，余量留给机器与运行时差异。
    /// </summary>
    [Fact]
    public void Width_change_frames_allocate_within_a_small_factor_of_the_switch_off()
    {
        double PerFrame(bool inline)
        {
            var width = new State<int>(520);
            var h = new PipelineHarness(new Lambda
            {
                Render = () =>
                {
                    var list = new NodeList();
                    for (int i = 0; i < 40; i++)
                        list.Add(new Div
                        {
                            Key = i, Class = "p",
                            Children =
                            [
                                "Paragraph " + i + " opens with plain words before ", new Inline("b", "bold words") { Key = 1 }, ", a ",
                                new Inline("a", "link that wraps") { Key = 2, Class = "lk" }, " and ", new Inline("span", "a highlighted phrase") { Key = 3, Class = "hl" },
                                " then ", new Inline("i", "muted tail") { Key = 4 }, " to finish the paragraph.",
                            ],
                        });
                    return new Div { Style = $"width: {width.Value}px", Children = list };
                },
            }, ".p { margin-bottom: 6px; } .hl { background-color: #fde68a; padding: 1px 2px; } .lk { color: #1d4ed8; text-decoration: underline; }",
                640, 2400, inlineFormatting: inline, tableLayout: false);
            int j = 0;
            for (int i = 0; i < 20; i++)
            {
                width.Value = 480 + (++j % 2) * 40;
                h.Frame();
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 40; i++)
            {
                width.Value = 480 + (++j % 2) * 40;
                h.Frame();
            }
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 40.0;
        }

        double off = PerFrame(false), on = PerFrame(true);
        output.WriteLine($"width change: off {off / 1024:F1} KB/frame, on {on / 1024:F1} KB/frame ({on / off:F2}x)");
        Assert.True(on <= off * 2.5, $"width change allocates {on / 1024:F1} KB/frame with inline formatting vs {off / 1024:F1} KB/frame without");
    }
}
