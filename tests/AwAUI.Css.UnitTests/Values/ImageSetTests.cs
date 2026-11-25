using AwAUI.Css.Media;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary><c>image-set()</c>（CSS Images 4 §2.2）：解析、计算值文本与按设备像素比的选择。</summary>
public class ImageSetTests
{
    static CssEnvironment Dpr(double resolution) => new(new MediaEnvironment { Resolution = resolution });

    static ImageSet Set(string value, double dpr = 1)
    {
        var s = Compute("background-image", value, Dpr(dpr));
        return Assert.IsType<ImageSet>(s.BackgroundImage.Layers[0]);
    }

    static string? SelectedUrl(string value, double dpr) => (Set(value, dpr).Selected as UrlImage)?.Url;

    [Theory]
    [InlineData("image-set(\"a.png\" 1x, \"b.png\" 2x)", "image-set(url(\"a.png\") 1x, url(\"b.png\") 2x)")]
    [InlineData("-webkit-image-set(url(a.png) 1x, url(b.png) 2x)", "image-set(url(\"a.png\") 1x, url(\"b.png\") 2x)")]
    [InlineData("image-set(\"a.png\")", "image-set(url(\"a.png\") 1x)")]                                   // 分辨率省略为 1x
    [InlineData("image-set(\"a.png\" 2dppx, \"b.png\" 192dpi)", "image-set(url(\"a.png\") 2x, url(\"b.png\") 2x)")]
    [InlineData("image-set(\"a.png\" 2X)", "image-set(url(\"a.png\") 2x)")]
    [InlineData("image-set(url(c) type(\"image/webp\") 3x)", "image-set(url(\"c\") 3x type(\"image/webp\"))")]  // resolution || type 任意顺序
    [InlineData("image-set(url(c) 3x type(\"image/webp\"))", "image-set(url(\"c\") 3x type(\"image/webp\"))")]
    [InlineData("image-set(linear-gradient(red, blue) 1x, \"b.png\" 2x)", "image-set(linear-gradient(180deg, rgb(255, 0, 0), rgb(0, 0, 255)) 1x, url(\"b.png\") 2x)")]
    [InlineData("IMAGE-SET(\"a.png\" 1x)", "image-set(url(\"a.png\") 1x)")]
    public void Computed_value_text(string value, string expected) => Assert.Equal(expected, Text("background-image", value));

    [Theory]
    [InlineData("image-set()")]
    [InlineData("image-set(\"a.png\" 1x,)")]
    [InlineData("image-set(, \"a.png\")")]
    [InlineData("image-set(\"a.png\" 1x 2x)")]                    // 两个分辨率
    [InlineData("image-set(\"a.png\" type(\"image/png\") type(\"image/png\"))")]
    [InlineData("image-set(\"a.png\" -1x)")]                      // 分辨率不能为负
    [InlineData("image-set(\"a.png\" 1px)")]                      // 不是分辨率单位
    [InlineData("image-set(\"a.png\" 1)")]
    [InlineData("image-set(\"a.png\" type(image/png))")]          // type() 的参数是字符串
    [InlineData("image-set(\"a.png\" type(\"a\", \"b\"))")]
    [InlineData("image-set(image-set(\"a.png\" 1x) 1x)")]         // 不能嵌套
    [InlineData("image-set(1px 1x)")]
    [InlineData("image-set(\"a.png\" 1x \"b.png\" 2x)")]          // 候选之间要有逗号
    public void Invalid_syntax(string value) => Assert.False(IsValid("background-image", value), value);

    [Fact]
    public void Accepted_wherever_an_image_is()
    {
        Assert.True(IsValid("background", "image-set(\"a.png\" 1x, \"b.png\" 2x) red"));
        Assert.True(IsValid("mask-image", "image-set(\"m.png\" 1x)"));
        // list-style-image 的值有效且已支持（图像标记），没有诊断
        var diags = new List<CssDiagnostic>();
        var block = PropertyDeclarationBlock.Parse(StyleSheet.ParseDeclarations("list-style-image: image-set(\"m.png\" 1x)"), diags);
        Assert.False(block.IsEmpty);
        Assert.Empty(diags);
        Assert.True(IsValid("border-image-source", "image-set(\"m.png\" 1x)"));
        Assert.True(IsValid("content", "image-set(\"m.png\" 1x)"));
        Assert.True(IsValid("background-image", "image-set(\"a.png\" 1x), linear-gradient(red, blue)"));
    }

    [Theory]
    [InlineData(1, "a.png")]
    [InlineData(1.5, "b.png")]     // 取不低于设备像素比的最小分辨率
    [InlineData(2, "b.png")]
    [InlineData(2.5, "c.png")]
    [InlineData(4, "c.png")]       // 都不够时取最大的
    [InlineData(0.5, "a.png")]
    public void Selects_by_device_pixel_ratio(double dpr, string expected)
        => Assert.Equal(expected, SelectedUrl("image-set(\"c.png\" 3x, \"a.png\" 1x, \"b.png\" 2x)", dpr));

    [Fact]
    public void Selected_resolution_and_index()
    {
        var set = Set("image-set(\"a.png\" 1x, \"b.png\" 2x)", 2);
        Assert.Equal(1, set.SelectedIndex);
        Assert.Equal(2, set.SelectedResolution);
        Assert.Equal(2, set.Options.Count);
        Assert.Null(set.Options[0].Type);
    }

    [Fact]
    public void Unsupported_types_are_skipped()
    {
        const string v = "image-set(url(a.avif) type(\"image/avif\") 2x, url(b.webp) type(\"image/webp\") 2x, url(c.png) 1x)";
        Assert.Equal("b.webp", SelectedUrl(v, 2));
        Assert.Equal("c.png", SelectedUrl(v, 1));
        Assert.Equal("c.png", SelectedUrl("image-set(url(a.jxl) type(\"image/jxl\") 1x, url(c.png) 1x)", 1));
        Assert.Equal("c.png", SelectedUrl("image-set(url(c.png) type(\"IMAGE/PNG\") 1x)", 1));
    }

    [Fact]
    public void No_supported_option_selects_nothing()
    {
        var set = Set("image-set(url(a.avif) type(\"image/avif\"))");
        Assert.Equal(-1, set.SelectedIndex);
        Assert.Null(set.Selected);
        Assert.Equal(1, set.SelectedResolution);
    }

    [Fact]
    public void Ties_pick_the_first_option()
    {
        Assert.Equal("a.png", SelectedUrl("image-set(\"a.png\" 2x, \"b.png\" 2x)", 2));
        Assert.Equal("a.png", SelectedUrl("image-set(\"a.png\" 1x, \"b.png\" 96dpi)", 1));
    }

    [Fact]
    public void Gradient_options_are_computed()
    {
        var set = Set("image-set(linear-gradient(red, blue) 1x, \"b.png\" 2x)", 1);
        Assert.IsType<LinearGradient>(set.Selected);
    }

    [Fact]
    public void Selection_depends_on_the_environment()
    {
        var env = Dpr(1);
        var e = new AwAUI.Css.Cascade.StyleEngine(env);
        e.AddStyleSheet(StyleSheet.Parse("div { background-image: image-set(\"a.png\" 1x, \"b.png\" 2x) }"));
        var el = new El("div");
        var s1 = e.Resolve(el, null);
        Assert.Equal("a.png", ((UrlImage)((ImageSet)s1.BackgroundImage.Layers[0]!).Selected!).Url);
        Assert.True((s1.Flags & (ComputedStyleFlags.DependsOnViewport | ComputedStyleFlags.DependsOnEnvironment)) != 0);
        env.Media.Resolution = 2;
        e.EnvironmentChanged();
        var s2 = e.Resolve(el, null);
        Assert.Equal("b.png", ((UrlImage)((ImageSet)s2.BackgroundImage.Layers[0]!).Selected!).Url);
    }

    [Fact]
    public void Select_helper()
    {
        var options = new[]
        {
            new ImageSetOption(new UrlImage("a"), 1, null),
            new ImageSetOption(new UrlImage("b"), 2, "image/x-unknown"),
            new ImageSetOption(new UrlImage("c"), 3, null),
        };
        Assert.Equal(2, ImageSet.Select(options, 2));
        Assert.Equal(1, ImageSet.Select(options, 2, _ => true));
        Assert.Equal(0, ImageSet.Select(options, double.NaN));   // 无效的设备像素比按 1
        Assert.Equal(-1, ImageSet.Select(Array.Empty<ImageSetOption>(), 1));
        Assert.True(ImageSet.IsSupportedType("image/svg+xml"));
        Assert.True(ImageSet.IsSupportedType(" image/png; charset=x"));
        Assert.False(ImageSet.IsSupportedType("image/avif"));
    }

    [Fact]
    public void Equality()
    {
        Assert.Equal(Set("image-set(\"a.png\" 1x, \"b.png\" 2x)"), Set("-webkit-image-set(url(a.png) 1x, url(b.png) 2x)"));
        Assert.NotEqual(Set("image-set(\"a.png\" 1x, \"b.png\" 2x)", 1), Set("image-set(\"a.png\" 1x, \"b.png\" 2x)", 2));
    }
}
