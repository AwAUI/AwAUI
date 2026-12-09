using AwAUI.Css;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Styles;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace AwAUI.Markup.UnitTests;

/// <summary><see cref="CssMinifier"/> 单元测试：空白/注释压缩、语义敏感场景保留、损坏输入健壮性与运行时级联等价性。</summary>
public class CssMinifierTests
{
    static string M(string css) => CssMinifier.Minify(css);

    [Theory]
    [InlineData("", "")]
    [InlineData("   \n\t\r\n  ", "")]
    [InlineData(".a { color: red; }", ".a{color:red}")]
    [InlineData(".a { color: red; margin: 1px 2px; }", ".a{color:red;margin:1px 2px}")]
    [InlineData(".a { color: red;; ; margin: 0;; }", ".a{color:red;margin:0}")]
    [InlineData(".a, .b > .c + .d ~ .e { color: red; }", ".a,.b>.c+.d~.e{color:red}")]
    [InlineData("col || td { padding: 4px; }", "col||td{padding:4px}")]
    [InlineData(".a { color: red !important; }", ".a{color:red!important}")]
    [InlineData(".a { color: red ! IMPORTANT ; }", ".a{color:red!important}")]
    [InlineData(".a { background: rgba( 0 , 0 , 0 , 0.5 ); }", ".a{background:rgba(0,0,0,0.5)}")]
    public void Basic_rules_and_declarations_are_minified(string css, string expected) => Assert.Equal(expected, M(css));

    [Theory]
    [InlineData(".parent .child { color: red; }", ".parent .child{color:red}")]
    [InlineData(".parent :hover { color: red; }", ".parent :hover{color:red}")]
    [InlineData(".parent:hover { color: red; }", ".parent:hover{color:red}")]
    [InlineData(".parent ::before { content: \"a\"; }", ".parent ::before{content:\"a\"}")]
    [InlineData(".parent [data-slot=\"item\"] { color: red; }", ".parent [data-slot=\"item\"]{color:red}")]
    [InlineData(".parent[data-slot=\"item\"] { color: red; }", ".parent[data-slot=\"item\"]{color:red}")]
    [InlineData("div * { box-sizing: border-box; }", "div *{box-sizing:border-box}")]
    [InlineData(":is( .a , .b ) > :where( .c .d ) { color: red; }", ":is(.a,.b)>:where(.c .d){color:red}")]
    [InlineData("li:nth-child(2n + 1) { color: red; }", "li:nth-child(2n + 1){color:red}")]
    [InlineData("a[data-x=\"y\" i] { color: red; }", "a[data-x=\"y\" i]{color:red}")]
    public void Selector_semantic_whitespace_is_preserved(string css, string expected) => Assert.Equal(expected, M(css));

    [Theory]
    [InlineData(".a { width: calc(100% - 16px); }", ".a{width:calc(100% - 16px)}")]
    [InlineData(".a { padding: calc(var(--spacing) * 4 + 2px); }", ".a{padding:calc(var(--spacing) * 4 + 2px)}")]
    [InlineData(".a { color: color-mix(in oklab, var(--primary) 50%, transparent); }", ".a{color:color-mix(in oklab,var(--primary) 50%,transparent)}")]
    [InlineData(".a { transform: translate(0, 0) scale(0.95); }", ".a{transform:translate(0,0) scale(0.95)}")]
    [InlineData(".a { --empty: ; --other: 1px; }", ".a{--empty: ;--other:1px}")]
    [InlineData(".a { --empty:; }", ".a{--empty:}")]
    [InlineData(".a { --toggle: var(--flag, ); }", ".a{--toggle:var(--flag, )}")]
    [InlineData(".a { --raw: { a: 1; b: 2 }; color: red; }", ".a{--raw:{ a: 1; b: 2 };color:red}")]
    public void Value_and_custom_property_semantics_are_preserved(string css, string expected) => Assert.Equal(expected, M(css));

    [Theory]
    [InlineData(".a { content: \"  hello /* not comment */  \"; }", ".a{content:\"  hello /* not comment */  \"}")]
    [InlineData(".a { content: 'a  b'; }", ".a{content:'a  b'}")]
    [InlineData(".a { background: url( data:image/svg+xml;utf8,<svg><!-- x --></svg> ) no-repeat; }", ".a{background:url(data:image/svg+xml;utf8,<svg><!-- x --></svg>) no-repeat}")]
    [InlineData(".a { background: url( \"a  b.png\" ) center; }", ".a{background:url(\"a  b.png\") center}")]
    [InlineData(".a { background: url(http://example.com/a/*b); }", ".a{background:url(http://example.com/a/*b)}")]
    [InlineData(".foo\\3a bar { content: \"\\2022 \"; }", ".foo\\3a bar{content:\"\\2022 \"}")]
    [InlineData(".foo\\3a\nbar { color: red; }", ".foo\\3a bar{color:red}")]
    public void Strings_urls_and_escapes_are_preserved(string css, string expected) => Assert.Equal(expected, M(css));

    [Theory]
    [InlineData("/* header */\n.a { /* inner */ color: /* mid */ red; }", ".a{color:red}")]
    [InlineData("/*! MIT License */\n.a { color: red; }", "/*! MIT License */.a{color:red}")]
    [InlineData(".a { margin: 10px/*c*/20px; }", ".a{margin:10px 20px}")]
    [InlineData(".a { margin: 10px/*c*//*d*/20px; }", ".a{margin:10px 20px}")]
    [InlineData(".a { padding: 0/*c*/.5rem; }", ".a{padding:0 .5rem}")]
    [InlineData("a/*c*/.b { color: red; }", "a.b{color:red}")]
    public void Comments_are_stripped_safely_and_license_comments_kept(string css, string expected) => Assert.Equal(expected, M(css));

    [Theory]
    [InlineData("@media screen and (min-width: 600px) and (max-width: 900px) { .a { color: red; } }", "@media screen and (min-width:600px) and (max-width:900px){.a{color:red}}")]
    [InlineData("@supports not (display: grid) { .a { display: flex; } }", "@supports not (display:grid){.a{display:flex}}")]
    [InlineData("@container card (width >= 28rem) { .a { display: flex; } }", "@container card (width >= 28rem){.a{display:flex}}")]
    [InlineData("@layer base, components, utilities;", "@layer base,components,utilities;")]
    [InlineData("@layer { .a { color: red; } }", "@layer{.a{color:red}}")]
    [InlineData("@keyframes spin { from { transform: rotate(0deg); } 50%, to { transform: rotate(360deg); } }", "@keyframes spin{from{transform:rotate(0deg)}50%,to{transform:rotate(360deg)}}")]
    [InlineData("@font-face { font-family: \"Inter\"; src: url(\"inter.woff2\") format(\"woff2\"); }", "@font-face{font-family:\"Inter\";src:url(\"inter.woff2\") format(\"woff2\")}")]
    [InlineData("@import \"./tokens.css\";", "@import \"./tokens.css\";")]
    public void At_rules_are_minified_safely(string css, string expected) => Assert.Equal(expected, M(css));

    [Fact]
    public void Nested_rules_preserve_required_semicolons_and_strip_trailing_ones()
    {
        const string css = """
            .card {
              color: red;
              & > .title {
                font-weight: bold;
              }
              :hover {
                opacity: 0.8;
              }
              @media (hover: hover) {
                border-color: blue;
              }
              padding: 8px;
            }
            """;
        Assert.Equal(".card{color:red;&>.title{font-weight:bold}:hover{opacity:0.8}@media (hover:hover){border-color:blue}padding:8px}", M(css));
    }

    [Fact]
    public void Minified_css_produces_identical_computed_styles_in_AwAUI_Css()
    {
        const string css = """
            /* Theme tokens */
            :root {
              --gap: 4px;
              --brand: #3366ff;
            }

            .panel > .item {
              padding: calc(var(--gap) * 3 + 2px);
              color: var(--brand);
              background-color: color-mix(in oklab, var(--brand) 50%, transparent);
            }

            .panel .nested {
              margin-top: 10px !important;
            }

            @media (min-width: 200px) and (max-width: 800px) {
              .panel > .item {
                font-size: 18px;
              }
            }
            """;

        string minified = M(css);
        Assert.True(minified.Length < css.Length);
        Assert.DoesNotContain('\n', minified);

        var origSheet = StyleSheet.Parse(css, "orig");
        var minSheet = StyleSheet.Parse(minified, "min");
        Assert.Empty(origSheet.Diagnostics);
        Assert.Empty(minSheet.Diagnostics);

        static (ComputedStyle Item, ComputedStyle Nested) Compute(StyleSheet sheet)
        {
            var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = false };
            pipeline.AddStyleSheet(sheet);
            pipeline.SetViewport(new Size(400, 300), 1);
            var root = new UIRoot { Pipeline = pipeline };
            root.Mount(new Div
            {
                Class = "panel",
                Children =
                [
                    new Div { Id = "item", Class = "item", Children = [new Span { Id = "nested", Class = "nested", Children = ["hi"] }] },
                ],
            });
            root.RunFrame();
            var item = root.RootElement.FindAll(e => e.Id == "item").Single().ComputedStyle!;
            var nested = root.RootElement.FindAll(e => e.Id == "nested").Single().ComputedStyle!;
            return (item, nested);
        }

        var (origItem, origNested) = Compute(origSheet);
        var (minItem, minNested) = Compute(minSheet);
        Assert.Equal(14f, minItem.PaddingTop.Resolve(0));
        Assert.Equal(origItem.PaddingTop.Resolve(0), minItem.PaddingTop.Resolve(0));
        Assert.Equal(origItem.ResolveColor(origItem.Color), minItem.ResolveColor(minItem.Color));
        Assert.Equal(origItem.ResolveColor(origItem.BackgroundColor), minItem.ResolveColor(minItem.BackgroundColor));
        Assert.Equal(18f, minItem.FontSize);
        Assert.Equal(origItem.FontSize, minItem.FontSize);
        Assert.Equal(10f, minNested.MarginTop.Value.Resolve(0));
        Assert.Equal(origNested.MarginTop.Value.Resolve(0), minNested.MarginTop.Value.Resolve(0));
    }

    [Fact]
    public void MarkupCompiler_option_controls_component_css_minification()
    {
        const string awaui = """
            <div class="box">x</div>
            <style>
                /* comment */
                .box > span { color: red; }
            </style>
            <style global>
                /* global */
                .g { margin: 0; }
            </style>
            """;

        var plain = MarkupCompiler.Compile(awaui, "Demo.awaui", new CSharpEmitOptions { Namespace = "N", MinifyCss = false });
        Assert.Contains("/* comment */", plain.ScopedStyleSheet);
        Assert.Contains("/* global */", plain.GlobalStyleSheet);

        var mini = MarkupCompiler.Compile(awaui, "Demo.awaui", new CSharpEmitOptions { Namespace = "N", MinifyCss = true });
        Assert.Equal($".box>span[{mini.StyleScope}]{{color:red}}", mini.ScopedStyleSheet);
        Assert.Equal(".g{margin:0}", mini.GlobalStyleSheet);
    }

    [Theory]
    [InlineData("}}}")]
    [InlineData(".a {")]
    [InlineData(".a { .b {")]
    [InlineData("@media {")]
    [InlineData("\"unterminated")]
    [InlineData("'unterminated")]
    [InlineData("/* unterminated")]
    [InlineData(".a { background: url(unterminated")]
    [InlineData(".a { color: \\")]
    [InlineData("<!-- .a { color: red; } -->")]
    public void Broken_css_never_throws(string css)
    {
        var result = M(css);
        Assert.NotNull(result);
    }

    [Fact]
    public void Deep_nesting_and_random_inputs_are_linear_and_safe()
    {
        string deep = string.Concat(Enumerable.Repeat(".a { ", 100_000)) + string.Concat(Enumerable.Repeat("} ", 100_000));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string minified = M(deep);
        Assert.Equal(string.Concat(Enumerable.Repeat(".a{", 100_000)) + new string('}', 100_000), minified);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());

        string[] pieces = { ".a", " ", ">", "+", "~", "{", "}", ";", ":", "::before", "(", ")", "[", "]", "\"", "'", "/*", "/*!", "*/", "@media", "@keyframes", ",", "&", "--x:", "\\", "\\3a ", "url(", "!important", "\n", "<!--", "-->" };
        var rng = new Random(5678);
        for (int i = 0; i < 3000; i++)
        {
            var sb = new System.Text.StringBuilder();
            int n = rng.Next(1, 40);
            for (int j = 0; j < n; j++) sb.Append(pieces[rng.Next(pieces.Length)]);
            Assert.NotNull(M(sb.ToString()));
        }
    }
}
