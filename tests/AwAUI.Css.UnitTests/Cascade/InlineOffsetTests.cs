namespace AwAUI.Css.UnitTests.Cascade;

public class InlineOffsetTests
{
    [Theory]
    [InlineData("top", "top")]
    [InlineData("left", "left")]
    [InlineData("inset-inline-start", "right")]
    public void Same_width_pixel_change_preserves_sources_and_cascade(string property, string physical)
    {
        string Text(int n) => $"position:absolute; direction:rtl; overflow:clip; {property}: {n}px; height:10px";
        var template = CssInlineStyle.Parse(Text(123));
        var offset = template.WithPixelOffset(Text(456));
        Assert.NotNull(offset);
        var reference = CssInlineStyle.Parse(Text(456));
        Assert.Equal(reference.Text, offset.Text);
        Assert.Equal(reference.Declarations.Count, offset.Declarations.Count);
        for (int i = 0; i < reference.Declarations.Count; i++)
        {
            var d = reference.Declarations[i];
            var actual = offset.Declarations[i];
            Assert.Equal(d.ValueText, actual.ValueText);
            Assert.Equal(d.Range, actual.Range);
            Assert.Equal(d.NameRange, actual.NameRange);
            Assert.Equal(d.ValueRange, actual.ValueRange);
        }
        Assert.Equal("123px", template.Declarations[3].ValueText);
        var engine = CascadeTestHelper.Engine("");
        var parent = engine.Resolve(new El("body"), null);
        var el = new El("div") { Inline = offset };
        Assert.Equal("456px", engine.Resolve(el, parent).GetPropertyValueText(physical));
        el.Inline = template;
        Assert.Equal("123px", engine.Resolve(el, parent).GetPropertyValueText(physical));
    }

    [Theory]
    [InlineData("top:123px", "top:89px")]
    [InlineData("top:123px", "top:٠١٢px")]
    [InlineData("top:123px", "top:-12px")]
    [InlineData("top:123px", "top:1e5px")]
    [InlineData("top:12345678px", "top:12345679px")]
    [InlineData("top:123px;unknown:foo", "top:456px;unknown:foo")]
    [InlineData("top:123px", "top:1.5px")]
    [InlineData("top:123px", "top:123em")]
    [InlineData("top:123px", "top:1;2px")]
    [InlineData("top:123px", "top:12xpx")]
    [InlineData("inset:123px", "inset:789px")]
    [InlineData("top:123px!important", "top:456px!important")]
    [InlineData("top:123px;left:0", "top:456px;left:1")]
    public void Other_changes_fall_back_to_full_parsing(string old, string next)
    {
        const string Prefix = "position:absolute;";
        Assert.Null(CssInlineStyle.Parse(Prefix + old).WithPixelOffset(Prefix + next));
    }

    [Fact]
    public void Excessively_long_template_and_unparsed_styles_are_not_reused()
    {
        string prefix = "position:absolute;" + new string(' ', 256);
        Assert.Null(CssInlineStyle.Parse(prefix + "top:100px").WithPixelOffset(prefix + "top:200px"));
        var declarations = CssInlineStyle.ParseDeclarations("position:absolute;top:100px");
        Assert.Null(new CssInlineStyle(declarations).WithPixelOffset("position:absolute;top:200px"));
    }
}
