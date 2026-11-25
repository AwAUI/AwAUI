using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化上下文第 3 期（design/27 §4 P3）：<c>::first-line</c> 与 <c>::first-letter</c>（CSS Pseudo-Elements 4）。首行样式按第一行的实际断行
/// 应用、断点随宽度变化；首字母含前导与紧随的标点、是一个带盒属性的行内盒；行内后代自己设置的值保留；增量与整树重建相同；开关关闭时不生效。
/// TestTextEngine：每字符 1em 的方块字形。
/// </summary>
public class InlineFirstLineTests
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

    const string Base = "root { font-size: 10px; line-height: 1; color: #000000 }";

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

    static readonly Color Red = Color.Parse("#ff0000"), Green = Color.Parse("#00ff00"), Black = Color.Parse("#000000"), White = Color.Parse("#ffffff");

    // ------------------------------------------------------------ ::first-line

    [Fact]
    public void First_line_style_applies_to_the_first_formatted_line_only()
    {
        const string css = " .c { width: 50px } .c::first-line { color: #ff0000 }";
        var h = On(new Div { Class = "c", Children = ["aaaa bbbb cccc"] }, css);
        using var bmp = h.Render();
        Assert.Equal(Red, bmp.GetPixel(5, 5));
        Assert.Equal(Red, bmp.GetPixel(35, 5));
        Assert.Equal(Black, bmp.GetPixel(5, 15));
        Assert.Equal(Black, bmp.GetPixel(5, 25));
    }

    [Fact]
    public void First_line_metrics_decide_where_the_first_line_breaks()
    {
        // 首行 20px：「aa bb」占 100px；其余 10px。断点按首行样式求出（全部 10px 时第一行能放下 8 个词）
        const string css = " .c { width: 100px } .c::first-line { font-size: 20px }";
        var h = On(new Div { Id = "c", Class = "c", Children = ["aa bb ", new Tag("b", "cc") { Id = "b" }, " dd ee"] }, css);
        Assert.Equal(new Rect(0, 20, 20, 10), h.Box("b"));
        Assert.Equal(30, h.Box("c").Height);
        using var bmp = h.Render();
        // 首行的字是 20px 高
        Assert.Equal(Black, bmp.GetPixel(5, 15));
        Assert.Equal(Black, bmp.GetPixel(95, 15));
        // 固有宽度：max-content 的第一行是整段（全部按首行样式），min-content 取最宽的词（首行的 40px）
        var shrink = On(new Div { Children = [new Div { Id = "c", Class = "c", Style = "width: auto; display: inline-block", Children = ["aa bb cc"] }] }, css);
        Assert.Equal(160, shrink.Box("c").Width);
        Assert.Equal(20, shrink.Box("c").Height);
        var min = On(new Div { Children = [new Div { Id = "c", Class = "c", Style = "width: min-content", Children = ["aa bb cc"] }] }, css);
        Assert.Equal(40, min.Box("c").Width);
        Assert.Equal(40, min.Box("c").Height);
    }

    [Fact]
    public void First_line_break_follows_width_changes_incrementally()
    {
        const string css = " .c::first-line { font-size: 20px; color: #ff0000 } .r { color: #0000ff }";
        var width = new State<int>(100);
        Node Tree(int w) => new Div { Id = "c", Class = "c", Style = $"width: {w}px", Children = ["aa bb ", new Tag("b", "cc dd") { Id = "b", Class = "r" }, " ee ff gg"] };
        var h = new PipelineHarness(new Lambda { Render = () => Tree(width.Value) }, Base + css, 200, 100, inlineFormatting: true);
        foreach (int w in new[] { 160, 70, 130, 100 })
        {
            width.Value = w;
            h.Frame();
            var fresh = On(Tree(w), css);
            Assert.Equal(fresh.Box("b"), h.Box("b"));
            Assert.Equal(fresh.Box("c"), h.Box("c"));
            AssertSamePixels(h, fresh);
        }
    }

    [Fact]
    public void Descendants_keep_their_own_values_and_inherit_the_rest_from_the_first_line()
    {
        const string css = " .c { width: 60px } .c::first-line { color: #ff0000; font-size: 20px } .g { color: #00ff00 } .s { font-size: 12px }";
        var h = On(new Div { Class = "c", Children = [new Tag("b", "a") { Class = "g" }, new Tag("i", "b"), new Tag("u", "c") { Id = "u", Class = "s" }] }, css);
        using var bmp = h.Render();
        // b 自己设了颜色：保留绿色，字号取首行的 20px
        Assert.Equal(Green, bmp.GetPixel(5, 15));
        Assert.Equal(Green, bmp.GetPixel(15, 15));
        // i 什么都没设：红色 20px
        Assert.Equal(Red, bmp.GetPixel(25, 15));
        // u 自己设了 12px：保留字号，颜色取首行的。（近似：后代的值与容器相同时视为继承来的，换成首行的值）
        Assert.Equal(12, h.Box("u").Width);
        Assert.Equal(Red, bmp.GetPixel(45, 15));
    }

    [Fact]
    public void First_line_background_and_decoration_cover_the_first_line()
    {
        const string css = " .c { width: 50px; line-height: 20px } .c::first-line { background-color: #00ff00; text-decoration: underline }";
        var h = On(new Div { Class = "c", Children = ["aa bb cc"] }, css);
        using var bmp = h.Render();
        // 字形（内容区 10px）之外、行内的空白处是首行的背景
        Assert.Equal(Green, bmp.GetPixel(25, 7));
        Assert.Equal(White, bmp.GetPixel(25, 27));
        Assert.Equal(White, bmp.GetPixel(55, 7));
    }

    [Fact]
    public void First_line_only_applies_when_the_container_starts_with_inline_content()
    {
        const string css = " .c::first-line { color: #ff0000 }";
        var h = On(new Div { Class = "c", Children = [new Div { Children = ["aa"] }, "bb"] }, css);
        using var bmp = h.Render();
        // 第一个在流内容是块：不传给它（与规范的出入，见 RenderPipeline.FirstLine.cs），之后的匿名段落也不是首行
        Assert.Equal(Black, bmp.GetPixel(5, 5));
        Assert.Equal(Black, bmp.GetPixel(5, 15));
    }

    // ------------------------------------------------------------ ::first-letter

    [Fact]
    public void First_letter_is_an_inline_box_with_its_own_style()
    {
        const string css = " .c::first-letter { color: #ff0000; font-size: 20px; padding: 0 5px; background-color: #00ff00 }";
        var h = On(new Div { Class = "c", Children = ["abc def"] }, css);
        using var bmp = h.Render();
        Assert.Equal(Green, bmp.GetPixel(2, 5));
        Assert.Equal(Red, bmp.GetPixel(10, 15));
        Assert.Equal(Green, bmp.GetPixel(27, 5));
        // 其余文字在 30 之后、字号不变
        Assert.Equal(Black, bmp.GetPixel(32, 15));
        Assert.Equal(White, bmp.GetPixel(32, 5));
    }

    [Fact]
    public void First_letter_includes_surrounding_punctuation_and_skips_leading_white_space()
    {
        const string css = " .c::first-letter { color: #ff0000 }";
        var h = On(new Div { Class = "c", Children = ["  «A», b"] }, css);
        using var bmp = h.Render();
        // «A», 四个字符都是首字母（前导标点 + 字母 + 紧随的标点）
        for (int x = 5; x < 40; x += 10) Assert.Equal(Red, bmp.GetPixel(x, 5));
        Assert.Equal(Black, bmp.GetPixel(55, 5));
    }

    [Fact]
    public void First_letter_inside_an_inline_keeps_its_values_and_hits_the_inline()
    {
        const string css = " .c::first-letter { font-size: 20px; padding-left: 3px } .g { color: #00ff00 }";
        var h = On(new Div { Id = "c", Class = "c", Children = [new Tag("b", "Hello") { Id = "b", Class = "g" }] }, css);
        using var bmp = h.Render();
        Assert.Equal(Green, bmp.GetPixel(10, 15));
        Assert.Same(h.El("b"), h.Pipeline.HitTest(new Point(1, 15)));
        Assert.Same(h.El("b"), h.Pipeline.HitTest(new Point(10, 15)));
    }

    [Fact]
    public void First_letter_does_not_apply_after_an_atomic_inline()
    {
        const string css = " .c::first-letter { color: #ff0000 } .ib { display: inline-block; width: 10px; height: 10px }";
        var h = On(new Div { Class = "c", Children = [new Tag("span") { Class = "ib" }, "ab"] }, css);
        using var bmp = h.Render();
        Assert.Equal(Black, bmp.GetPixel(15, 5));
    }

    [Fact]
    public void Changing_the_pseudo_rules_rebuilds_the_paragraph()
    {
        var cls = new State<string>("c");
        const string css = " .c::first-letter { color: #ff0000 } .d::first-line { color: #0000ff }";
        Node Tree(string c) => new Div { Class = c, Children = ["ab cd"] };
        var h = new PipelineHarness(new Lambda { Render = () => Tree(cls.Value) }, Base + css, 200, 100, inlineFormatting: true);
        foreach (var c in new[] { "d", "c d", "", "c" })
        {
            cls.Value = c;
            h.Frame();
            AssertSamePixels(h, On(Tree(c), css));
        }
    }

    [Fact]
    public void Switch_off_ignores_first_line_and_first_letter()
    {
        const string css = " .c::first-line { color: #ff0000 } .c::first-letter { font-size: 20px }";
        var off = On(new Div { Class = "c", Children = ["ab"] }, css, inline: false);
        var plain = On(new Div { Children = ["ab"] }, "", inline: false);
        AssertSamePixels(off, plain);
    }

    [Fact]
    public void First_line_works_with_atomic_inlines_percent_edges_and_long_paragraphs()
    {
        // 原子行内盒在第二行：首行 20px 时它下移；百分比间距按最终宽度；长段落（探测前缀）与短段落的首行断点一致
        const string css = " .c::first-line { font-size: 20px } .ib { display: inline-block; width: 10px; height: 10px; background-color: #0000ff } .pp { padding: 0 5% }";
        var width = new State<int>(100);
        var words = string.Join(" ", Enumerable.Range(0, 300).Select(i => "ab"));
        Node Tree(int w) => new Div { Id = "c", Class = "c", Style = $"width: {w}px", Children = ["aa ", new Tag("b", "bb") { Class = "pp" }, " cc ", new Tag("span") { Id = "ib", Class = "ib" }, " " + words] };
        var h = new PipelineHarness(new Lambda { Render = () => Tree(width.Value) }, Base + css, 300, 2000, inlineFormatting: true);
        foreach (int w in new[] { 100, 180, 90, 250 })
        {
            width.Value = w;
            h.Frame();
            var fresh = On(Tree(w), css, 300, 2000);
            Assert.Equal(fresh.Box("ib"), h.Box("ib"));
            Assert.Equal(fresh.Box("c"), h.Box("c"));
        }
        // 首行只有「aa bb」：原子盒在第二行（y = 20）
        width.Value = 120;
        h.Frame();
        Assert.Equal(20, h.Box("ib").Y);
    }
}
