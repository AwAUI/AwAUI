using AwAUI.Tailwind.Internal;

namespace AwAUI.Tailwind.UnitTests;

public class CompilerGrammarTests
{
    [Theory]
    [InlineData(".2", true)]
    [InlineData("+.5E-12", true)]
    [InlineData("-1e+２", true)]
    [InlineData("3.", false)]
    [InlineData("1e", false)]
    [InlineData("1e+", false)]
    [InlineData("1.2.3", false)]
    [InlineData("１.５", true)]
    public void Data_types_share_the_same_number_grammar(string n, bool valid)
    {
        Assert.Equal(valid, DataTypes.IsNumber(n + "\n"));
        Assert.Equal(valid, DataTypes.IsLength(n + "em"));
        Assert.Equal(valid, DataTypes.IsLength(n + "cqmax"));
        Assert.Equal(valid, DataTypes.IsVector(".5  " + n + " 0"));
        Assert.Equal(valid, DataTypes.IsAngle(n + "turn"));
        Assert.Equal(valid, DataTypes.IsFraction(n + "\u2002/\t2"));
        Assert.Equal(valid, DataTypes.IsPercentage(n + "%"));
    }

    [Fact]
    public void Function_boundaries_and_whitespace_remain_compatible()
    {
        Assert.True(DataTypes.IsColor("oKLcH(0 0 0)"));
        Assert.False(DataTypes.IsColor("not-rgb("));
        Assert.True(DataTypes.IsLength("--SPACING(2)"));
        Assert.True(DataTypes.IsNumber("xcalc(2)"));
        Assert.False(DataTypes.IsVector("0\t1 2"));
        Assert.True(DataTypes.IsUrl("url(a\nb)\n"));
        Assert.False(DataTypes.IsUrl("url(a)\r\n"));
        Assert.True(DataTypes.IsLength("1Q"));
        Assert.False(DataTypes.IsLength("1q"));
        var c = TailwindCompiler.Create("@import \"tailwindcss\"; @source inline(\"mt-{6..2..-2}\"); .x{@apply flex\u2002underline;}");
        string css = c.Build([]);
        Assert.Contains(".mt-6", css);
        Assert.Contains(".mt-2", css);
        Assert.DoesNotContain(".mt-3", css);
        Assert.Contains("display: flex", css);
        Assert.Contains("text-decoration-line: underline", css);
    }
}
