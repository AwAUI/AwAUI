using AwAUI.Css.Cascade;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>
/// border-image（CSS Backgrounds 3 §6）的长属性、<c>border-image</c> 简写与 <c>-webkit-border-image</c>，以及 <c>-webkit-background-clip</c> 别名：
/// 语法、计算值（em、百分比保留、数）、序列化与不继承。
/// </summary>
public class BorderImagePropertyTests
{
    [Theory]
    [InlineData("border-image-source", "none", "none")]
    [InlineData("border-image-source", "url(a.png)", "url(\"a.png\")")]
    [InlineData("border-image-slice", "10", "10")]
    [InlineData("border-image-slice", "10 20%", "10 20%")]
    [InlineData("border-image-slice", "fill 1 2 3", "1 2 3 fill")]
    [InlineData("border-image-slice", "1 2 3 2 fill", "1 2 3 fill")]
    [InlineData("border-image-slice", "calc(2 * 3)", "6")]
    [InlineData("border-image-width", "auto 2 10px 5%", "auto 2 10px 5%")]
    [InlineData("border-image-width", "1 1", "1")]
    [InlineData("border-image-outset", "1px 2", "1px 2")]
    [InlineData("border-image-repeat", "round space", "round space")]
    [InlineData("border-image-repeat", "repeat repeat", "repeat")]
    public void Longhands_parse_and_serialize(string property, string value, string expected)
        => Assert.Equal(expected, Text(property, value));

    [Fact]
    public void Shorthand_and_webkit_alias_expand_to_longhands()
    {
        var e = new StyleEngine();
        e.AddStyleSheet(StyleSheet.Parse(".a { border-image: url(a.png) 10 20% fill / 2 auto 3px / 4px 1 round space }"
                                         + " .b { -webkit-border-image: linear-gradient(red, blue) 5 }"
                                         + " .c { border-image: url(a.png) 7; border-image: none } .d { border-image: repeat url(x.png) }"
                                         + " .e { border-image: url(a.png) 10 / / 2px }"));
        var a = e.Resolve(new El("div", classes: "a"), null);
        Assert.Equal("url(\"a.png\")", a.BorderImageSource.ToString());
        Assert.Equal("10 20% fill", a.BorderImageSlice.ToString());
        Assert.True(a.BorderImageSlice.Fill);
        Assert.Equal("2 auto 3px", a.BorderImageWidth.ToString());
        Assert.Equal(CssBorderImageLengthKind.Auto, a.BorderImageWidth.Right.Kind);
        Assert.Equal("4px 1", a.BorderImageOutset.ToString());
        Assert.Equal(CssBorderImageRepeatStyle.Round, a.BorderImageRepeat.Horizontal);
        Assert.Equal(CssBorderImageRepeatStyle.Space, a.BorderImageRepeat.Vertical);
        // -webkit-border-image：没有 fill 也保留中间（WebKit 的旧行为）
        var b = e.Resolve(new El("div", classes: "b"), null);
        Assert.IsType<LinearGradient>(b.BorderImageSource.Layers[0]);
        Assert.True(b.BorderImageSlice.Fill);
        Assert.Equal(5, b.BorderImageSlice.Top);
        // 省略的子属性取初始值
        var c = e.Resolve(new El("div", classes: "c"), null);
        Assert.Null(c.BorderImageSource.Layers[0]);
        Assert.Equal("100%", c.BorderImageSlice.ToString());
        Assert.Equal("1", c.BorderImageWidth.ToString());
        Assert.Equal("0", c.BorderImageOutset.ToString());
        Assert.Equal("stretch", c.BorderImageRepeat.ToString());
        Assert.Equal("repeat", e.Resolve(new El("div", classes: "d"), null).BorderImageRepeat.ToString());
        // 省略 width、只给 outset
        var x = e.Resolve(new El("div", classes: "e"), null);
        Assert.Equal("1", x.BorderImageWidth.ToString());
        Assert.Equal("2px", x.BorderImageOutset.ToString());
    }

    [Theory]
    [InlineData("border-image-slice", "-1")]
    [InlineData("border-image-slice", "1 2 3 4 5")]
    [InlineData("border-image-slice", "1 fill 2")]
    [InlineData("border-image-slice", "10px")]
    [InlineData("border-image-slice", "fill")]
    [InlineData("border-image-width", "-2px")]
    [InlineData("border-image-outset", "auto")]
    [InlineData("border-image-outset", "10%")]
    [InlineData("border-image-repeat", "stretch repeat round")]
    [InlineData("border-image-source", "url(a.png), url(b.png)")]
    [InlineData("border-image", "url(a.png) url(b.png)")]
    [InlineData("border-image", "10 / / ")]
    [InlineData("border-image", "round round round")]
    public void Invalid_values_are_rejected(string property, string value) => Assert.False(IsValid(property, value), $"{property}: {value}");

    [Fact]
    public void Lengths_compute_em_and_the_properties_are_not_inherited()
    {
        var e = new StyleEngine();
        e.AddStyleSheet(StyleSheet.Parse(".p { font-size: 20px; border-image-width: 1em 50%; border-image-outset: 0.5em 2 }"));
        var parent = new El("div", classes: "p");
        var child = new El("div");
        parent.Add(child);
        var ps = e.Resolve(parent, null);
        Assert.Equal(20, ps.BorderImageWidth.Top.Length.Resolve(0));
        Assert.Equal(50, ps.BorderImageWidth.Right.Length.Resolve(100));
        Assert.Equal(10, ps.BorderImageOutset.Top.Length.Resolve(0));
        Assert.Equal(2, ps.BorderImageOutset.Right.Number);
        var cs = e.Resolve(child, ps);
        Assert.Equal("1", cs.BorderImageWidth.ToString());
        Assert.Equal("0", cs.BorderImageOutset.ToString());
        Assert.True(cs.BorderImageOutset.IsZero);
    }

    [Fact]
    public void Slice_resolves_percentages_against_the_image_and_clamps()
    {
        var s = Compute("border-image-slice", "25% 200 10 50%").BorderImageSlice;
        Assert.Equal(25, s.Resolve(0, 200, 100));     // 上：25% × 高 100
        Assert.Equal(200, s.Resolve(1, 200, 100));    // 右：200 ≤ 宽 200
        Assert.Equal(10, s.Resolve(2, 200, 100));
        Assert.Equal(100, s.Resolve(3, 200, 100));    // 左：50% × 宽 200
        Assert.Equal(100, Compute("border-image-slice", "500").BorderImageSlice.Resolve(0, 50, 100)); // 超出按 100%
    }

    [Fact]
    public void Webkit_background_clip_is_an_alias()
    {
        Assert.Equal(CssBackgroundClip.Text, Compute("-webkit-background-clip", "text").BackgroundClip[0]);
        Assert.Equal(CssBackgroundClip.PaddingBox, Compute("-webkit-background-clip", "padding-box").BackgroundClip[0]);
        Assert.True(IsValid("border-image", "conic-gradient(red, blue) 1 / 2px"));
    }
}
