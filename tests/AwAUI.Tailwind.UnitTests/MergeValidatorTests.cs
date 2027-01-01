using V = AwAUI.Tailwind.Merge.MergeValidators;

namespace AwAUI.Tailwind.UnitTests;

public class MergeValidatorTests
{
    [Theory]
    [InlineData("1.25", true)]
    [InlineData("01", true)]
    [InlineData("1.", false)]
    [InlineData(".5", false)]
    [InlineData("1.0.1", false)]
    [InlineData("-2", false)]
    [InlineData("２", false)]
    public void Size_and_fraction_use_unsigned_ascii_decimals(string n, bool valid)
    {
        Assert.Equal(valid, V.IsFraction(n + "/2"));
        Assert.Equal(valid, V.IsFraction("1/" + n));
        Assert.Equal(valid, V.IsTshirtSize(n + "xl"));
        Assert.False(V.IsFraction(n + "/1/2"));
    }

    [Theory]
    [InlineData("[length:var(--x)]", true)]
    [InlineData("[color:1px]", false)]
    [InlineData("[1.2px_2px]", true)]
    [InlineData("[1cqmin]", true)]
    [InlineData("[1scqmin]", false)]
    [InlineData("[1dvb]", true)]
    [InlineData("[calc(var(--x))]", true)]
    [InlineData("[prefix_calc(1)]", false)]
    [InlineData("[prefix-clamp(x)]", true)]
    [InlineData("[max()]", false)]
    [InlineData("[oklch(60%_0_0)]", false)]
    [InlineData("[color-mix(in_srgb,red_50%,blue)]", false)]
    [InlineData("[0]", true)]
    [InlineData("[00]", false)]
    public void Length_inference_respects_labels_units_and_function_boundaries(string value, bool expected) =>
        Assert.Equal(expected, V.IsArbitraryLength(value));

    [Fact]
    public void Arbitrary_values_and_variables_handle_empty_labels_and_values()
    {
        Assert.False(V.IsArbitraryValue("[]"));
        Assert.False(V.IsArbitraryVariable("()"));
        Assert.False(V.IsArbitraryVariableLength("(length:)"));
        Assert.True(V.IsArbitraryVariableLength("(length:--x)"));
        Assert.True(V.IsArbitrarySize("[bg-size:var(--x)]"));
        Assert.True(V.IsArbitraryNumber("[1e3]"));
        Assert.True(V.IsArbitraryVariableWeight("(--w)"));
        Assert.True(V.IsArbitraryVariableShadow("(--s)"));
        Assert.False(V.IsArbitraryVariableWeight("(color:--w)"));
        Assert.False(V.IsArbitraryVariableWeight("(a\u212A:--w)"));
        Assert.True(V.IsArbitraryVariableWeight("(\u212A:--w)"));
        Assert.False(V.IsArbitraryVariableWeight("(\u0130:--w)"));
        Assert.False(V.IsArbitraryImage("[url()]"));
        Assert.True(V.IsArbitraryImage("[repeating-conic-gradient(red,blue)]"));
        Assert.True(V.IsArbitraryImage("[url(data:image/png;base64,abcd)]"));
    }

    [Theory]
    [InlineData("[inset_-.5px_0_1px_black]", true)]
    [InlineData("[-0_-1.25rem_red]", true)]
    [InlineData("[1px_0foo]", true)]
    [InlineData("[1._0]", false)]
    [InlineData("[.px_0]", false)]
    [InlineData("[1px_2]", false)]
    [InlineData("[1px_]", false)]
    public void Shadow_needs_two_leading_offsets(string value, bool expected) =>
        Assert.Equal(expected, V.IsArbitraryShadow(value));
}
