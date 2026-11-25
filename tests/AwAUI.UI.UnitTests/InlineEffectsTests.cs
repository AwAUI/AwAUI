using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化上下文第 3 期（design/27 §4 P3）：行内元素上的 opacity / filter / mix-blend-mode 让元素的片段、属于它的文字与原子行内后代
/// 作为一个图层合成；非替换行内盒上的 transform 没有效果；命中、几何与损伤随之正确；开关关闭时不变。
/// TestTextEngine：每字符 1em 的方块字形；字号 10、行高 10 时内容区即行盒。
/// </summary>
public class InlineEffectsTests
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

    // 短语元素在这里只是普通的行内元素（见 InlineTestCss）
    const string Base = InlineTestCss.NeutralPhrasing + "root { font-size: 10px; line-height: 10px; color: #000000 }";

    static PipelineHarness On(Node node, string css = "", float width = 200, float height = 100, float scale = 1, bool inline = true) =>
        new(node, Base + css, width, height, scale, inlineFormatting: inline);

    static void AssertSamePixels(PipelineHarness a, PipelineHarness b)
    {
        using var x = a.Render();
        using var y = b.Render();
        var pa = x.ToRgbaUnpremultiplied();
        var pb = y.ToRgbaUnpremultiplied();
        Assert.Equal(pa.Length, pb.Length);
        int w = (int)(a.Pipeline.Viewport.Width * a.Pipeline.Scale);
        for (int i = 0; i < pa.Length; i++)
            if (pa[i] != pb[i]) Assert.Fail($"pixel ({i / 4 % w},{i / 4 / w}) differs: {pa[i]} vs {pb[i]}");
    }

    static void Near(Color expected, Color actual, int tolerance = 2)
    {
        bool ok = Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance;
        Assert.True(ok, $"expected {expected}, actual {actual}");
    }

    static readonly Color White = Color.Parse("#ffffff"), Black = Color.Parse("#000000");

    static Color Px(Bitmap bmp, int x, int y) => bmp.GetPixel(x, y);

    // ------------------------------------------------------------ opacity

    [Fact]
    public void Opacity_composites_the_fragments_and_text_of_the_element_as_one_layer()
    {
        // 背景（纵向内边距 3 伸出行盒）与文字先合成、再整体半透明：文字处是 50% 的黑（不是半透明黑叠在半透明红上）
        const string css = " .o { opacity: 0.5; background-color: #ff0000; padding: 3px 0 }";
        var h = On(new Div { Id = "c", Children = ["aa ", new Tag("b", "bb") { Id = "b", Class = "o" }, " cc"] }, css);
        using var bmp = h.Render();
        Near(Color.FromRgb(128, 128, 128), Px(bmp, 35, 5));
        // 纵向内边距处只有背景：50% 的红
        Near(Color.FromRgb(255, 128, 128), Px(bmp, 35, 11));
        // 组外的文字不受影响
        Assert.Equal(Black, Px(bmp, 5, 5));
        Assert.Equal(Black, Px(bmp, 65, 5));
        Assert.NotNull(h.El("c").Render!.Flow!.Anonymous[0].Render!.Paragraph!.Effects);
    }

    [Fact]
    public void Nested_groups_multiply_and_descendants_without_effects_join_the_group()
    {
        const string css = " .o { opacity: 0.5 } .r { color: #ff0000 }";
        var h = On(new Div { Children = ["a", new Tag("span", "b", new Tag("i", "c") { Class = "r" }, new Tag("b", "d") { Class = "o" }) { Class = "o" }, "e"] }, css);
        using var bmp = h.Render();
        Assert.Equal(Black, Px(bmp, 5, 5));
        Near(Color.FromRgb(128, 128, 128), Px(bmp, 15, 5));
        // 组内没有效果的后代随组半透明
        Near(Color.FromRgb(255, 128, 128), Px(bmp, 25, 5));
        // 嵌套的组：0.5 × 0.5
        Near(Color.FromRgb(191, 191, 191), Px(bmp, 35, 5), 3);
        Assert.Equal(Black, Px(bmp, 45, 5));
    }

    [Fact]
    public void Text_paragraph_spans_group_like_inline_elements()
    {
        // text + span 与块容器 + 行内元素逐像素相同
        const string css = " .o { opacity: 0.4; background-color: #00ff00; padding: 2px 1px; border-radius: 2px; color: #0000ff }";
        var a = On(new Div { Children = ["aa ", new Tag("span", "bb cc") { Class = "o" }, " dd"] }, css);
        var b = On(new Text { Children = ["aa ", new Span("bb cc") { Class = "o" }, " dd"] }, css);
        AssertSamePixels(a, b);
    }

    [Fact]
    public void Atomic_descendants_are_painted_inside_the_group()
    {
        const string css = " .o { opacity: 0.5 } .ib { display: inline-block; width: 10px; height: 10px; background-color: #0000ff }";
        var h = On(new Div { Children = ["a", new Tag("b", "b", new Tag("span") { Id = "ib", Class = "ib" }) { Class = "o" }, new Tag("span") { Class = "ib" }] }, css);
        Assert.Equal(new Rect(20, 0, 10, 10), h.Box("ib"));
        using var bmp = h.Render();
        Near(Color.FromRgb(128, 128, 255), Px(bmp, 25, 5));
        // 组外的原子盒不变
        Assert.Equal(Color.Parse("#0000ff"), Px(bmp, 35, 5));
        // 命中照旧：原子盒、组内文字
        Assert.Same(h.El("ib"), h.Pipeline.HitTest(new Point(25, 5)));
    }

    [Fact]
    public void Zero_opacity_hides_the_group_but_keeps_hit_testing()
    {
        const string css = " .o { opacity: 0; background-color: #ff0000 } .ib { display: inline-block; width: 10px; height: 10px; background-color: #0000ff }";
        var h = On(new Div { Children = ["a", new Tag("b", "bb", new Tag("span") { Id = "ib", Class = "ib" }) { Id = "b", Class = "o" }, "c"] }, css);
        using var bmp = h.Render();
        for (int x = 11; x < 40; x += 3) Assert.Equal(White, Px(bmp, x, 5));
        Assert.Equal(Black, Px(bmp, 45, 5));
        Assert.Same(h.El("b"), h.Pipeline.HitTest(new Point(15, 5)));
        Assert.Same(h.El("ib"), h.Pipeline.HitTest(new Point(35, 5)));
    }

    // ------------------------------------------------------------ filter / mix-blend-mode / transform

    [Fact]
    public void Filter_applies_to_the_group_and_its_outset_counts_as_ink()
    {
        const string css = " .f { filter: grayscale(1); color: #ff0000 } .bl { filter: blur(2px) }";
        var h = On(new Div { Children = ["a", new Tag("b", "bb") { Class = "f" }, "c"] }, css);
        using (var bmp = h.Render())
        {
            var p = Px(bmp, 15, 5);
            Assert.True(p.R == p.G && p.G == p.B && p.R < 200, $"grayscale: {p}");
        }

        // 模糊：墨迹伸出段落；去掉滤镜时外扩部分计入损伤，增量结果与整树重建相同
        var cls = new State<string>("bl");
        var g = new PipelineHarness(new Lambda { Render = () => new Div { Children = ["a", new Tag("b", "bb") { Class = cls.Value }, "c"] } },
            Base + css + " root { padding: 10px }", 200, 100, inlineFormatting: true);
        using (var bmp = g.Render())
        {
            // 字形之上 3px 处有模糊的晕
            Assert.NotEqual(White, Px(bmp, 25, 8));
        }
        g.Frame();
        cls.Value = "";
        g.Frame();
        Assert.NotNull(g.Pipeline.LastDamage);
        var d = g.Pipeline.LastDamage!.Value;
        Assert.True(d.Top <= 6 && d.Left <= 18, $"damage {d}");
    }

    [Fact]
    public void Mix_blend_mode_blends_the_group_with_the_backdrop()
    {
        // difference：白字在白底上得到黑色
        const string css = " root { background-color: #ffffff } .m { mix-blend-mode: difference; color: #ffffff }";
        var h = On(new Div { Children = ["a", new Tag("b", "bb") { Class = "m" }] }, css);
        using var bmp = h.Render();
        Assert.Equal(Black, Px(bmp, 15, 5));
    }

    [Fact]
    public void Transform_does_not_apply_to_non_replaced_inline_boxes()
    {
        // CSS Transforms 1：非替换的行内盒不是可变换元素；原子行内盒照常变换
        const string css = " .t { transform: translateX(30px) } .ib { display: inline-block }";
        var a = On(new Div { Children = ["a", new Tag("b", "bb") { Id = "b", Class = "t" }, "c"] }, css);
        var b = On(new Div { Children = ["a", new Tag("b", "bb") { Id = "b" }, "c"] }, css);
        AssertSamePixels(a, b);
        Assert.Equal(b.Box("b"), a.Box("b"));
        var c = On(new Div { Children = ["a", new Tag("b", "bb") { Id = "b", Class = "t ib" }, "c"] }, css);
        using var bmp = c.Render();
        Assert.Equal(Black, Px(bmp, 45, 5));
        Assert.Equal(White, Px(bmp, 15, 5));
    }

    // ------------------------------------------------------------ 增量与开关

    [Fact]
    public void Changing_opacity_repaints_only_the_paragraph_and_matches_a_fresh_build()
    {
        const string css = " .o { opacity: 0.5 } .ib { display: inline-block; width: 8px; height: 8px; background-color: #0000ff }";
        var on = new State<bool>(false);
        Node Tree(bool o) => new Div { Children = ["aa ", new Tag("b", "bb", new Tag("span") { Class = "ib" }) { Class = o ? "o" : "" }, " cc"] };
        var h = new PipelineHarness(new Lambda { Render = () => Tree(on.Value) }, Base + css, 200, 100, inlineFormatting: true);
        h.Render().Dispose();
        on.Value = true;
        h.Frame();
        Assert.NotNull(h.Pipeline.LastDamage);
        AssertSamePixels(h, On(Tree(true), css));
        on.Value = false;
        h.Frame();
        AssertSamePixels(h, On(Tree(false), css));
    }

    [Fact]
    public void Switch_off_keeps_opacity_on_the_shrink_to_fit_box()
    {
        const string css = " .o { opacity: 0.5 }";
        Node Tree() => new Div { Id = "c", Children = ["a ", new Span("b") { Id = "s", Class = "o" }, " c"] };
        var off = On(Tree(), css, inline: false);
        // 关闭：span 是自己的段落盒，按层叠上下文半透明
        Assert.Equal(new Rect(0, 10, 10, 10), off.Box("s"));
        using var bmp = off.Render();
        Near(Color.FromRgb(128, 128, 128), Px(bmp, 5, 15));
        Assert.Null(off.El("s").Render!.Paragraph!.Effects);
    }

    // ------------------------------------------------------------ 黄金图

    const string GoldenCss = InlineTestCss.NeutralPhrasing + """
        root { font-size: 10px; line-height: 20px; color: #1f2328; background-color: #ffffff; padding: 8px }
        .row { width: 230px; margin-bottom: 4px }
        .tint { background-color: #dbeafe }
        .ghost { opacity: 0.45; background-color: #f97316; color: #ffffff; padding: 2px 3px; border-radius: 4px }
        .inner { opacity: 0.5; background-color: #1d4ed8; padding: 1px 2px }
        .gray { filter: grayscale(1); color: #dc2626; background-color: #86efac; padding: 2px 2px }
        .soft { filter: blur(1px); color: #7c3aed }
        .mul { mix-blend-mode: multiply; background-color: #facc15; padding: 2px 2px; color: #0f766e }
        .chip { display: inline-block; width: 14px; height: 10px; background-color: #0ea5e9; vertical-align: middle }
        .lead::first-line { color: #b91c1c; font-size: 12px; background-color: #fef3c7 }
        .drop::first-letter { font-size: 22px; color: #ffffff; background-color: #0f766e; padding: 0 3px; margin-right: 2px; border-radius: 3px }
        .quote::first-letter { color: #9333ea; text-decoration: underline }
        """;

    static Node GoldenScene() => new Div
    {
        Children =
        [
            new Div { Class = "row", Children = ["Plain ", new Tag("span", "faded group ", new Tag("b", "nested") { Class = "inner" }, " wraps across the line end") { Class = "ghost" }, " done."] },
            new Div { Class = "row", Children = ["Filter ", new Tag("span", "grayscale") { Class = "gray" }, " and ", new Tag("span", "blurred words") { Class = "soft" }, " here."] },
            new Div { Class = "row tint", Children = ["Blend ", new Tag("span", "multiply ", new Tag("span") { Class = "chip" }, " chip") { Class = "mul" }, " over tint."] },
            new Div { Class = "row lead", Children = ["The first formatted line is styled by the pseudo-element; the rest of the paragraph is not."] },
            new Div { Class = "row drop", Children = ["Drop letter starts this paragraph with a boxed initial over two lines of text."] },
            new Div { Class = "row quote lead", Children = ["\u201cQuoted,\u201d first letter and first line together."] },
        ],
    };

    [Theory]
    [InlineData(1f, "ui-inline-effects-first-line")]
    [InlineData(2f, "ui-inline-effects-first-line@2x")]
    public void Golden_inline_effects_and_first_line(float scale, string name)
    {
        var h = new PipelineHarness(GoldenScene(), GoldenCss, 260, 420, scale, inlineFormatting: true);
        using var bmp = h.Render();
        PipelineGoldenTests.AssertMatches(name, bmp);
    }
}
