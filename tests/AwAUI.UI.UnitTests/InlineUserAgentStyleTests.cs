using System.Runtime.CompilerServices;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 行内格式化开启时随 <see cref="InlineStyleSheet"/> 加入的 HTML 短语元素与标题的 UA 外观（design/27 §6「默认化的阻碍」）：
/// 计算值、像素，以及关闭模式下这些标签没有任何外观（与引入之前相同）。两种模式都显式指定，默认与 <c>AWAUI_NEW_LAYOUT=1</c> 的测试运行都覆盖。
/// <para>
/// 外边距折叠的对比材料（<c>ui-ua-margins-*</c> 黄金图）：块级标签的上下外边距没有加入 UA 样式（块流不折叠，相邻外边距会叠加），
/// 三张图分别是「不加外边距」（当前默认）、「加 HTML 的外边距但不折叠」与「按折叠结果手工给出外边距」（与浏览器的位置相同），供决定 §7 决策点 2 时参考。
/// </para>
/// </summary>
public class InlineUserAgentStyleTests
{
    /// <summary>任意标签的元素。</summary>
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

    const string Base = "root { font-size: 12px; line-height: 16px; color: #000000 }";

    static PipelineHarness Harness(Node node, bool inline, string css = "", float width = 400, float height = 300, TextEngine? engine = null) =>
        new(node, Base + css, width, height, engine: engine, inlineFormatting: inline, tableLayout: false);

    /// <summary>黄金图用真实字体（仓库内的 Noto Sans，所有通用族都映射到它；粗体 / 斜体由引擎合成），外观差异才看得出来。</summary>
    static TextEngine NotoSans([CallerFilePath] string file = "")
    {
        var fonts = new FontCollection();
        fonts.RegisterFile(Path.Combine(Path.GetDirectoryName(file)!, "..", "TestFiles", "Fonts", "NotoSans-Regular.ttf"));
        foreach (var generic in new[] { "sans-serif", "serif", "monospace" }) fonts.SetGenericFamily(generic, "Noto Sans");
        return new DefaultTextEngine(fonts);
    }

    static string V(Element e, CssPropertyId id) => e.ComputedStyle!.GetPropertyValueText(id);

    static Node Phrasing() => new Div
    {
        Id = "p",
        Children =
        [
            new Tag("b", "b") { Id = "b" }, new Tag("strong", "s", new Tag("b", "bb") { Id = "bb" }) { Id = "strong" },
            new Tag("i", "i") { Id = "i" }, new Tag("em", "em") { Id = "em" }, new Tag("cite", "c") { Id = "cite" },
            new Tag("var", "v") { Id = "var" }, new Tag("dfn", "d") { Id = "dfn" },
            new Tag("code", "c") { Id = "code" }, new Tag("kbd", "k") { Id = "kbd" }, new Tag("samp", "s") { Id = "samp" }, new Tag("tt", "t") { Id = "tt" },
            new Tag("small", "sm") { Id = "small" }, new Tag("sub", "2") { Id = "sub" }, new Tag("sup", "3") { Id = "sup" },
            new Tag("u", "u") { Id = "u" }, new Tag("ins", "in") { Id = "ins" },
            new Tag("s", "s") { Id = "s" }, new Tag("del", "de") { Id = "del" }, new Tag("strike", "st") { Id = "strike" },
            new Tag("abbr", "ab") { Id = "abbr-title", Attributes = { ["title"] = "Abbreviation" } }, new Tag("abbr", "ab") { Id = "abbr" },
            new Tag("mark", "m") { Id = "mark" }, new Tag("q", "q") { Id = "q" },
            new Tag("a", "link") { Id = "link", Attributes = { ["href"] = "https://example.com/" } }, new Tag("a", "anchor") { Id = "anchor" },
            new Tag("span", "plain") { Id = "span" },
        ],
    };

    [Fact]
    public void Phrasing_elements_get_the_html_user_agent_appearance()
    {
        var h = Harness(Phrasing(), inline: true);

        Assert.Equal(700, h.El("b").ComputedStyle!.FontWeight);
        // bolder 相对父元素：700 → 900（CSS Fonts 4 §2.2 的表）
        Assert.Equal(900, h.El("bb").ComputedStyle!.FontWeight);
        foreach (var id in new[] { "i", "em", "cite", "var", "dfn" }) Assert.Equal("italic", V(h.El(id), CssPropertyId.FontStyle));
        foreach (var id in new[] { "code", "kbd", "samp", "tt" })
        {
            Assert.Equal("monospace", V(h.El(id), CssPropertyId.FontFamily));
            // 不做 monospace 的 13px 怪癖：与周围文字同字号
            Assert.Equal(12, h.El(id).ComputedStyle!.FontSize);
        }
        Assert.Equal(10, h.El("small").ComputedStyle!.FontSize, 0.01f);
        Assert.Equal("sub", V(h.El("sub"), CssPropertyId.VerticalAlign));
        Assert.Equal("super", V(h.El("sup"), CssPropertyId.VerticalAlign));
        Assert.Equal(10, h.El("sup").ComputedStyle!.FontSize, 0.01f);
        Assert.Equal("normal", V(h.El("sup"), CssPropertyId.LineHeight));
        foreach (var id in new[] { "u", "ins" }) Assert.Equal("underline", V(h.El(id), CssPropertyId.TextDecorationLine));
        foreach (var id in new[] { "s", "del", "strike" }) Assert.Equal("line-through", V(h.El(id), CssPropertyId.TextDecorationLine));
        Assert.Equal("underline", V(h.El("abbr-title"), CssPropertyId.TextDecorationLine));
        Assert.Equal("dotted", V(h.El("abbr-title"), CssPropertyId.TextDecorationStyle));
        Assert.Equal("none", V(h.El("abbr"), CssPropertyId.TextDecorationLine));
        // mark：系统颜色 Mark / MarkText（浅色方案下为 #ffff00 / #000000）
        var mark = h.El("mark").ComputedStyle!;
        Assert.Equal(Color.Parse("#ffff00"), mark.ResolveColor(mark.BackgroundColor));
        Assert.Equal(Color.Parse("#000000"), mark.ResolveColor(mark.Color));
        // 链接：只有带 href 的 a（:any-link）
        var link = h.El("link").ComputedStyle!;
        Assert.Equal(Color.Parse("#0000ee"), link.ResolveColor(link.Color));
        Assert.Equal("underline", V(h.El("link"), CssPropertyId.TextDecorationLine));
        Assert.Equal("pointer", V(h.El("link"), CssPropertyId.Cursor));
        var anchor = h.El("anchor").ComputedStyle!;
        Assert.Equal(Color.Parse("#000000"), anchor.ResolveColor(anchor.Color));
        Assert.Equal("none", V(h.El("anchor"), CssPropertyId.TextDecorationLine));
        // span 没有外观
        Assert.Equal(400, h.El("span").ComputedStyle!.FontWeight);
        Assert.Equal("normal", V(h.El("span"), CssPropertyId.FontStyle));
    }

    [Fact]
    public void Switch_off_leaves_the_phrasing_elements_without_appearance()
    {
        var h = Harness(Phrasing(), inline: false);
        foreach (var id in new[] { "b", "strong", "bb", "i", "em", "code", "small", "sub", "u", "s", "abbr-title", "mark", "q", "link" })
        {
            var s = h.El(id).ComputedStyle!;
            Assert.Equal(400, s.FontWeight);
            Assert.Equal("normal", V(h.El(id), CssPropertyId.FontStyle));
            Assert.Equal(12, s.FontSize);
            Assert.Equal("none", V(h.El(id), CssPropertyId.TextDecorationLine));
            Assert.Equal("baseline", V(h.El(id), CssPropertyId.VerticalAlign));
            Assert.Equal(Color.Parse("#000000"), s.ResolveColor(s.Color));
            Assert.Equal(0, s.ResolveColor(s.BackgroundColor).A);
            Assert.Equal("inline", V(h.El(id), CssPropertyId.Display));
        }
        // q 没有生成引号：收缩适应的盒只含一个字
        Assert.Equal(12, h.Box("q").Width);
    }

    /// <summary>不含默认样式表的管线也不加入 InlineStyleSheet：p 仍是 inline，b 没有粗体（迁移说明 §1.3）。</summary>
    [Fact]
    public void Pipelines_without_the_default_sheet_get_no_user_agent_appearance()
    {
        var h = new PipelineHarness(new Div { Children = [new Tag("p", "p") { Id = "para" }, new Tag("b", "b") { Id = "b" }] }, Base, 200, 100,
            defaultSheet: false, inlineFormatting: true, tableLayout: false);
        Assert.Equal("inline", V(h.El("para"), CssPropertyId.Display));
        Assert.Equal(400, h.El("b").ComputedStyle!.FontWeight);
        // div 也没有 display: block：两个元素与文字排在同一行
        Assert.Equal(h.Box("para").Y, h.Box("b").Y);
    }

    [Fact]
    public void Quotes_wrap_q_with_the_generated_quotation_marks()
    {
        var on = Harness(new Div { Id = "c", Children = ["a", new Tag("q", "b") { Id = "q" }, "c"] }, inline: true);
        // “b” 两侧各多一个字形：TestTextEngine 每字 1em，q 的包围盒宽 3 个字
        Assert.Equal(36, on.Box("q").Width);
        var reference = Harness(new Div { Id = "c", Children = ["a“b”c"] }, inline: true);
        using var x = on.Render();
        using var y = reference.Render();
        Assert.Equal(y.ToRgbaUnpremultiplied(), x.ToRgbaUnpremultiplied());
    }

    [Fact]
    public void Link_colors_follow_the_color_scheme()
    {
        var h = Harness(new Div
        {
            Children =
            [
                new Div { Class = "dark", Children = [new Tag("a", "x") { Id = "dark", Attributes = { ["href"] = "#" } }] },
                new Div { Children = [new Tag("a", "x") { Id = "light", Attributes = { ["href"] = "#" } }] },
                new Tag("mark", "m") { Id = "mark", Class = "dark" },
            ],
        }, inline: true, css: " .dark { color-scheme: dark }");
        var dark = h.El("dark").ComputedStyle!;
        var light = h.El("light").ComputedStyle!;
        // LinkText 在深色方案下取浅色的值（与 Chromium 相同），不需要 light-dark()
        Assert.Equal(Color.Parse("#9e9eff"), dark.ResolveColor(dark.Color));
        Assert.Equal(Color.Parse("#0000ee"), light.ResolveColor(light.Color));
        var mark = h.El("mark").ComputedStyle!;
        Assert.Equal(Color.Parse("#665a00"), mark.ResolveColor(mark.BackgroundColor));
    }

    [Fact]
    public void Headings_and_block_elements_get_sizes_and_horizontal_indents_but_no_block_margins()
    {
        var h = Harness(new Div
        {
            Children =
            [
                new Tag("h1", "h1") { Id = "h1" }, new Tag("h2", "h2") { Id = "h2" }, new Tag("h3", "h3") { Id = "h3" },
                new Tag("h4", "h4") { Id = "h4" }, new Tag("h5", "h5") { Id = "h5" }, new Tag("h6", "h6") { Id = "h6" },
                new Tag("p", "p") { Id = "para" }, new Tag("hr") { Id = "hr" }, new Tag("pre", "a  b") { Id = "pre" },
                new Tag("blockquote", "q") { Id = "bq" }, new Tag("figure", "f") { Id = "figure" },
                new Tag("dl", new Tag("dt", "t"), new Tag("dd", "d") { Id = "dd" }) { Id = "dl" },
            ],
        }, inline: true);

        float[] sizes = [24, 18, 14.04f, 12, 9.96f, 8.04f];
        for (int i = 0; i < 6; i++)
        {
            var s = h.El("h" + (i + 1)).ComputedStyle!;
            Assert.Equal(sizes[i], s.FontSize, 0.01f);
            Assert.Equal(700, s.FontWeight);
            Assert.Equal("0px", V(h.El("h" + (i + 1)), CssPropertyId.MarginTop));
        }
        foreach (var id in new[] { "para", "bq", "figure", "dl" })
        {
            Assert.Equal("block", V(h.El(id), CssPropertyId.Display));
            Assert.Equal("0px", V(h.El(id), CssPropertyId.MarginTop));
            Assert.Equal("0px", V(h.El(id), CssPropertyId.MarginBottom));
        }
        Assert.Equal("40px", V(h.El("bq"), CssPropertyId.MarginLeft));
        Assert.Equal("40px", V(h.El("bq"), CssPropertyId.MarginRight));
        Assert.Equal("40px", V(h.El("figure"), CssPropertyId.MarginLeft));
        Assert.Equal("40px", V(h.El("dd"), CssPropertyId.MarginLeft));
        Assert.Equal("pre", V(h.El("pre"), CssPropertyId.WhiteSpace));
        Assert.Equal("monospace", V(h.El("pre"), CssPropertyId.FontFamily));

        // hr：灰色 inset 1px，上下 0.5em
        var hr = h.El("hr");
        Assert.Equal("inset", V(hr, CssPropertyId.BorderTopStyle));
        Assert.Equal(1, hr.ComputedStyle!.BorderTopWidth);
        Assert.Equal("6px", V(hr, CssPropertyId.MarginTop));
        Assert.Equal("6px", V(hr, CssPropertyId.MarginBottom));
        Assert.Equal(2, hr.BoundingRect.Height);
        Assert.Equal(400, hr.BoundingRect.Width);
    }

    /// <summary>短语元素与标题的整体外观（真实字体；等宽族也映射到 Noto Sans，所以 code 看不出等宽）。</summary>
    [Fact]
    public void Golden_user_agent_phrasing_and_headings()
    {
        var h = Harness(new Div
        {
            Children =
            [
                new Tag("h1", "Heading 1"), new Tag("h3", "Heading 3"), new Tag("h6", "Heading 6"),
                new Tag("p", "x", new Tag("sub", "2"), " y", new Tag("sup", "3"), " ", new Tag("small", "small"), " ", new Tag("u", "under"), " ",
                    new Tag("del", "deleted"), " ", new Tag("abbr", "abbr") { Attributes = { ["title"] = "t" } }),
                new Tag("p", new Tag("mark", "marked"), " ", new Tag("q", "quoted"), " ", new Tag("a", "a link") { Attributes = { ["href"] = "#" } },
                    " ", new Tag("code", "code"), " ", new Tag("b", "bold"), " ", new Tag("em", "em")),
                new Tag("hr"),
                new Tag("blockquote", "quoted block"),
            ],
        }, inline: true, css: " root { background-color: #ffffff; line-height: 1.25 }", width: 360, height: 240, engine: NotoSans());
        using var bmp = h.Render();
        PipelineGoldenTests.AssertMatches("ui-ua-phrasing", bmp);
    }

    // ------------------------------------------------------------ 外边距折叠的对比材料（design/27 §7 决策点 2）

    /// <summary>典型的文档内容：标题、段落、列表、引用、二级标题、段落（只有兄弟之间相邻，没有父子之间的外边距穿透）。</summary>
    static Node Document() => new Div
    {
        Class = "doc",
        Children =
        [
            new Tag("h1", "Release notes") { Id = "m0" },
            new Tag("p", "Inline formatting is on.") { Id = "m1" },
            new Tag("p", "Tables use the table algorithm.") { Id = "m2" },
            new Tag("ul", new Tag("li", "Phrasing styles"), new Tag("li", "Native tables")) { Id = "m3" },
            new Tag("blockquote", "Margins do not collapse.") { Id = "m4" },
            new Tag("h2", "Next steps") { Id = "m5" },
            new Tag("p", "Decide on margin collapsing.") { Id = "m6" },
        ],
    };

    const string DocCss = " root { font-size: 16px; line-height: 1.25; background-color: #ffffff } .doc { padding: 8px }"
                          + " .doc > * { background-color: #e0ecff }";

    /// <summary>HTML 的 UA 外边距（em 相对各自的字号）：h1 0.67em × 32px、p / ul / blockquote 1em × 16px、h2 0.83em × 24px。</summary>
    const string HtmlMargins = " h1 { margin-block: 0.67em } h2 { margin-block: 0.83em } p, ul, blockquote { margin-block: 1em }";

    // 按 CSS 2.1 §8.3.1 折叠后相邻兄弟之间的距离 = max(上一个的下外边距, 下一个的上外边距)：
    // h1↔p max(21.44, 16) = 21.44；p↔p、p↔ul、ul↔blockquote 16；blockquote↔h2 max(16, 19.92) = 19.92；h2↔p 19.92。
    // 第一个的上外边距与最后一个的下外边距留在 .doc 的内边距之内（有内边距，不穿透）
    // 每个间距只写在后一个元素的上外边距上
    const string CollapsedMargins = " h1 { margin-top: 21.44px } #m1 { margin-top: 21.44px } #m2, #m3, #m4 { margin-top: 16px }"
                                    + " h2 { margin-top: 19.92px } #m6 { margin-top: 19.92px; margin-bottom: 16px }";

    static float[] Tops(PipelineHarness h) => [.. Enumerable.Range(0, 7).Select(i => h.Box("m" + i).Y)];

    [Fact]
    public void Margin_collapsing_comparison_material()
    {
        var none = Harness(Document(), inline: true, css: DocCss, width: 360, height: 600, engine: NotoSans());
        var uncollapsed = Harness(Document(), inline: true, css: DocCss + HtmlMargins, width: 360, height: 600, engine: NotoSans());
        var collapsed = Harness(Document(), inline: true, css: DocCss + CollapsedMargins, width: 360, height: 600, engine: NotoSans());

        // 不折叠时相邻外边距叠加：6 处相邻间距各多出较小的那个外边距（都是 16px），最后一段比折叠的结果低 96px
        float[] a = Tops(uncollapsed), b = Tops(collapsed);
        Assert.Equal(21.44f + 16, a[1] - uncollapsed.Box("m0").Height - a[0], 0.6f);
        Assert.Equal(21.44f, b[1] - collapsed.Box("m0").Height - b[0], 0.6f);
        Assert.Equal(96, a[6] - b[6], 1f);
        // 手工给出的折叠结果与浏览器的位置相同（Edge 无头模式，同一份文档与 HTML 的 UA 外边距，块高相同：行高 1.25）
        float[] browser = [29.44f, 90.88f, 126.88f, 162.88f, 218.88f, 258.78f, 308.69f];
        for (int i = 0; i < 7; i++) Assert.InRange(b[i], browser[i] - 1, browser[i] + 1);

        using (var x = none.Render()) PipelineGoldenTests.AssertMatches("ui-ua-margins-none", x);
        using (var x = uncollapsed.Render()) PipelineGoldenTests.AssertMatches("ui-ua-margins-uncollapsed", x);
        using (var x = collapsed.Render()) PipelineGoldenTests.AssertMatches("ui-ua-margins-collapsed-reference", x);
    }
}
