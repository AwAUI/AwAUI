using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary><c>counter-reset / counter-increment / counter-set</c>（CSS Lists 3 §4）、预定义计数器样式与 <c>::marker</c> 的属性过滤。</summary>
public class CounterPropertyTests
{
    [Theory]
    [InlineData("counter-reset", "none", "none")]
    [InlineData("counter-reset", "a", "a 0")]
    [InlineData("counter-reset", "a 2 b", "a 2 b 0")]
    [InlineData("counter-reset", "list-item -3", "list-item -3")]
    [InlineData("counter-reset", "reversed(list-item)", "reversed(list-item)")]
    [InlineData("counter-reset", "reversed(a) 5 b", "reversed(a) 5 b 0")]
    [InlineData("counter-reset", "REVERSED(Sec) 1", "reversed(Sec) 1")]
    [InlineData("counter-reset", "a calc(1 + 2)", "a 3")]
    [InlineData("counter-increment", "a", "a 1")]
    [InlineData("counter-increment", "a -2 b 0", "a -2 b 0")]
    [InlineData("counter-increment", "none", "none")]
    [InlineData("counter-set", "a", "a 0")]
    [InlineData("counter-set", "a 7 a 8", "a 7 a 8")]
    public void Computed_values_round_trip(string property, string value, string expected) => Assert.Equal(expected, Text(property, value));

    [Theory]
    [InlineData("counter-reset", "none a")]
    [InlineData("counter-reset", "a none")]
    [InlineData("counter-reset", "a 1.5")]
    [InlineData("counter-reset", "a 1px")]
    [InlineData("counter-reset", "1")]
    [InlineData("counter-reset", "default")]
    [InlineData("counter-reset", "a inherit")]
    [InlineData("counter-reset", "reversed(a b)")]
    [InlineData("counter-reset", "reversed(none)")]
    [InlineData("counter-reset", "\"a\"")]
    [InlineData("counter-increment", "reversed(a)")]
    [InlineData("counter-set", "reversed(a) 1")]
    [InlineData("counter-increment", "a,b")]
    public void Invalid_values_are_rejected(string property, string value) => Assert.False(IsValid(property, value), value);

    [Fact]
    public void Invalid_value_reports_diagnostic()
    {
        var diags = Diagnostics("counter-reset: a 1.5; counter-increment: b");
        var d = Assert.Single(diags);
        Assert.Equal(CssDiagnosticCodes.InvalidValue, d.Code);
        Assert.Contains("counter-reset", d.Message);
    }

    [Theory]
    // 预定义样式全部支持；其他名称可能由（其他样式表中的）@counter-style 定义，未定义时按规范显示为 decimal，不再警告
    [InlineData("list-style-type: armenian")]
    [InlineData("list-style: inside my-style")]
    [InlineData("content: counter(a, hebrew)")]
    [InlineData("content: counters(a, '.', georgian) ' '")]
    [InlineData("list-style-type: lower-roman")]
    [InlineData("list-style: square inside")]
    [InlineData("list-style: none")]
    [InlineData("list-style-image: none")]
    [InlineData("content: counter(a) counters(b, '.') counter(c, upper-alpha)")]
    [InlineData("content: counters(x, 'lower-roman')")]
    public void Supported_values_do_not_warn(string declaration) => Assert.Empty(Diagnostics(declaration));

    [Fact]
    public void List_style_image_is_supported_without_warnings()
    {
        // 图像标记已绘制（RenderPipeline.MarkerImages.cs），不可用时按规范回退到 list-style-type，不再警告
        Assert.Empty(Diagnostics("list-style-image: url(a.png)"));
        Assert.Empty(Diagnostics("list-style-image: linear-gradient(red, blue)"));
        Assert.Empty(Diagnostics("list-style: url(a.png) disc"));
        Assert.Empty(Diagnostics("list-style: inside url(a.png)"));
    }

    [Fact]
    public void Typed_access_last_occurrence_wins_and_is_not_inherited()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse("div { counter-reset: reversed(x) a 1 a 2; counter-increment: list-item 3 } span { color: red }"));
        var root = new El("div").Add(new El("span"));
        var rs = engine.Resolve(root, null);
        var reset = rs.CounterReset;
        Assert.Equal(3, reset.Count);
        Assert.True(reset.Items[0].IsReversed);
        Assert.False(reset.Items[0].HasValue);
        Assert.True(reset.TryGet("a", out var a));
        Assert.Equal(2, a.Value);
        Assert.True(reset.IsShadowed(1));
        Assert.False(reset.IsShadowed(2));
        Assert.False(reset.TryGet("A", out _));
        Assert.True(rs.CounterIncrement.TryGet("list-item", out var li));
        Assert.Equal(3, li.Value);
        // 不继承
        var child = engine.Resolve(root[0], rs);
        Assert.True(child.CounterReset.IsNone);
        Assert.True(child.CounterIncrement.IsNone);
        Assert.Same(CssCounterList.None, ComputedStyle.Initial.CounterSet);
    }

    [Theory]
    [InlineData(1, null, "1")]
    [InlineData(-7, "decimal", "-7")]
    [InlineData(7, "decimal-leading-zero", "07")]
    // pad 2 "0"：负号计入长度（CSS Counter Styles 3 的 pad 描述符），所以 -7 不再补零
    [InlineData(-7, "decimal-leading-zero", "-7")]
    [InlineData(123, "decimal-leading-zero", "123")]
    [InlineData(1994, "upper-roman", "MCMXCIV")]
    [InlineData(4, "lower-roman", "iv")]
    [InlineData(0, "lower-roman", "0")]
    [InlineData(4000, "upper-roman", "4000")]
    [InlineData(1, "lower-alpha", "a")]
    [InlineData(26, "lower-latin", "z")]
    [InlineData(27, "lower-alpha", "aa")]
    [InlineData(703, "UPPER-ALPHA", "AAA")]
    [InlineData(0, "lower-alpha", "0")]
    [InlineData(-1, "upper-alpha", "-1")]
    [InlineData(3, "lower-greek", "γ")]
    [InlineData(25, "lower-greek", "αα")]
    [InlineData(5, "disc", "•")]
    [InlineData(5, "circle", "◦")]
    [InlineData(5, "square", "▪")]
    [InlineData(1, "disclosure-closed", "▸")]
    [InlineData(5, "none", "")]
    [InlineData(10, "cjk-decimal", "一〇")]
    [InlineData(12, "arabic-indic", "١٢")]
    [InlineData(2, "hiragana", "い")]
    [InlineData(3, "my-custom-style", "3")]
    public void Counter_styles_format_values(int value, string? style, string expected) => Assert.Equal(expected, CssCounterStyles.Format(value, style));

    [Fact]
    public void Marker_text_adds_the_style_suffix()
    {
        Assert.Equal("3. ", CssCounterStyles.MarkerText(new CssListStyleType("decimal", null), 3));
        Assert.Equal("c. ", CssCounterStyles.MarkerText(new CssListStyleType("lower-alpha", null), 3));
        Assert.Equal("• ", CssCounterStyles.MarkerText(new CssListStyleType("disc", null), 3));
        Assert.Equal("三、", CssCounterStyles.MarkerText(new CssListStyleType("cjk-decimal", null), 3));
        Assert.Equal("-> ", CssCounterStyles.MarkerText(new CssListStyleType(null, "-> "), 3));
        Assert.Null(CssCounterStyles.MarkerText(CssListStyleType.None, 3));
    }

    [Fact]
    public void Marker_pseudo_element_only_accepts_marker_properties()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(
            "li { color: green; text-align: center; padding-left: 9px }"
            + " li::marker { color: red; font-size: 20px; font-weight: 700; content: counter(list-item) ')'; white-space: pre;"
            + " background-color: blue; padding-left: 5px; margin-left: 3px; display: block; position: absolute; opacity: 0.5;"
            + " text-align: right; --x: 1; transition-duration: 1s; letter-spacing: 2px }"));
        var li = new El("li");
        var ls = engine.Resolve(li, null);
        var ms = engine.Resolve(li, ls, PseudoElementKind.Marker, null);
        Assert.Equal(Color.FromRgb(255, 0, 0), ms.ResolveColor(ms.Color));
        Assert.Equal(20f, ms.FontSize);
        Assert.Equal(700f, ms.FontWeight);
        Assert.Equal(CssContentKind.List, ms.Content.Kind);
        Assert.Equal(CssWhiteSpace.Pre, ms.WhiteSpace);
        Assert.Equal(2f, ms.LetterSpacing);
        Assert.Equal(1000f, ms.TransitionDuration[0]);
        Assert.NotNull(ms.CustomProperties.GetText("--x"));
        // 不适用于 ::marker 的属性被忽略：非继承属性保持初始值，继承属性取列表项的值
        Assert.True(ms.ResolveColor(ms.BackgroundColor).IsTransparent);
        Assert.Equal(0f, ms.PaddingLeft.Resolve(0));
        Assert.Equal(CssDisplay.Inline, ms.Display);
        Assert.Equal(CssPosition.Static, ms.Position);
        Assert.Equal(1f, ms.Opacity);
        Assert.Equal(CssTextAlign.Center, ms.TextAlign);
        // 普通元素与其他伪元素不受影响
        var before = engine.Resolve(li, ls, PseudoElementKind.Before, null);
        Assert.Equal(9f, ls.PaddingLeft.Resolve(0));
        Assert.Equal(Color.FromRgb(0, 128, 0), before.ResolveColor(before.Color));
    }
}
