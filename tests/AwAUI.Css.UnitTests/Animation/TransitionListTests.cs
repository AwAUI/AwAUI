using AwAUI.Css.UnitTests.Cascade;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Animation;

public class TransitionListTests
{
    [Fact]
    public void Only_top_level_commas_separate_shorthand_columns()
    {
        var s = CascadeTestHelper.One("""
            x { transition: opacity 1s cubic-bezier(.2, .4, .5, .7), width 2s 1s allow-discrete;
                animation: a 1s steps(4, end), b 3s reverse;
                animation-direction: reverse, alternate, normal;
                background: url('a,b') center / 2px 4px no-repeat, red;
                mask: none padding-box, none content-box; }
            """, new El("x"));
        Assert.Equal(new[] { "opacity", "width" }, s.TransitionProperty);
        Assert.Equal(new[] { 1000f, 2000f }, s.TransitionDuration);
        Assert.Equal(1000f, s.TransitionDelay[1]);
        Assert.Equal(CssTransitionBehavior.AllowDiscrete, s.TransitionBehavior[1]);
        Assert.Equal(new[] { "a", "b" }, s.AnimationName);
        Assert.Equal(new[] { CssAnimationDirection.Reverse, CssAnimationDirection.Alternate, CssAnimationDirection.Normal }, s.AnimationDirection);
        Assert.Equal(2, s.BackgroundRepeat.Count);
        Assert.Equal(2, s.MaskClip.Count);
    }

    [Theory]
    [InlineData("animation-direction: reverse, , normal")]
    [InlineData("transition: none, opacity 1s")]
    [InlineData("background-repeat: repeat,")]
    [InlineData("mask: , none")]
    public void Invalid_lists_do_not_publish_partial_columns(string text)
    {
        var diagnostics = new List<CssDiagnostic>();
        var style = CssInlineStyle.Parse(text, diagnostics);
        Assert.NotEmpty(diagnostics);
        Assert.Empty(style.Block.Normal);
    }
}
