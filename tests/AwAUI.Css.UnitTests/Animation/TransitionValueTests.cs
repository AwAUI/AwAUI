using AwAUI.Css.Animation;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Animation;

public class TransitionValueTests
{
    [Theory]
    [InlineData("opacity:.2;transform:translateY(3px)", "opacity:.8;transform:translateX(54%)")]
    [InlineData("width:5px;height:20px", "width:221px;height:70%")]
    [InlineData("background-color:#c8643233", "background-color:#135a")]
    [InlineData("transform:none", "transform:rotate(65deg)")]
    [InlineData("color:red;opacity:.9", "color:blue;opacity:.4")]
    public void Values_match_Tick_through_delay_reversal_and_end(string from, string to)
    {
        string css = "div{transition:all 1s linear 100ms;" + from + "}.on{" + to + "}";
        var direct = new AnimationHarness(css, "");
        var full = new AnimationHarness(css, "");
        foreach (var h in new[] { direct, full }) { h.Resolve(0); h.SetClasses("on", 0); }
        Assert.NotNull(direct.State);
        var saved = direct.Animator.TickValues(direct.State, 0.05, direct.Events);
        var start = full.Tick(0.05);
        foreach (double t in new[] { 0.1, 0.45, 0.65, 0.85, 1.6 })
        {
            var v = direct.Animator.TickValues(direct.State!, t, direct.Events);
            var expected = full.Tick(t);
            var actual = direct.State!.CurrentStyle!;
            Assert.Same(actual, direct.State.CurrentStyle);
            Assert.Equal(expected.Width, actual.Width);
            Assert.Equal(expected.Height, actual.Height);
            Assert.Equal(expected.BackgroundColor, actual.BackgroundColor);
            Assert.Equal(expected.Color, actual.Color);
            Assert.Equal(expected.Opacity, v.Opacity);
            Assert.Equal(expected.Transform, actual.Transform);
            Assert.Equal(expected.Transform.ToMatrix(111, 31), v.GetTransformMatrix(111, 31));
            Assert.Equal(full.EventLog(), direct.EventLog());
            if (t == 0.45)
            {
                direct.Style = actual;
                direct.SetClasses("", t);
                full.SetClasses("", t);
            }
        }
        Assert.True(direct.State.IsEmpty);
        Assert.Equal(start.Transform, saved.ToComputedStyle().Transform);
        Assert.Equal(start.Width, saved.Width);
    }

    [Fact]
    public void Cached_and_evicted_Oklab_endpoints_match_reference_including_alpha_and_overshoot()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse("div{background-color:#1f7060ba;transition:background-color 1s linear(0, 1.3 50%, 1)}" +
            string.Concat(Enumerable.Range(1, 20).Select(i => $".c{i}{{background-color:rgb({i*10} 15 30 / {i*4}%)}}"))));
        var animator = new CssAnimator(engine);
        var root = new El("body");
        var parent = engine.Resolve(root, null);
        var states = new CssAnimationState?[20];
        var starts = new CssColor[20];
        for (int i = 0; i < states.Length; i++)
        {
            var el = new El("div", classes: $"c{i + 1}");
            root.Add(el);
            var before = engine.Resolve(el, parent);
            starts[i] = before.BackgroundColor;
            el.SetClasses("");
            animator.Resolve(el, parent, PseudoElementKind.None, before, true, ref states[i], 0, null);
        }
        foreach (double t in new[] { 0.1, 0.5, 0.85 })
        {
            for (int i = 0; i < states.Length; i++)
            {
                var state = states[i]!;
                var basis = state.BaseStyle!;
                var p = basis.TransitionTimingFunction[0].Evaluate(t);
                var a = WideColor.FromSrgb(starts[i].Value);
                var b = WideColor.FromSrgb(basis.BackgroundColor.Value);
                var mixed = CssColorMath.Interpolate(a, b, p, CssColorSpace.Oklab, CssHueInterpolation.Shorter);
                var expected = CssColorMath.ToSrgbClipped(mixed.Space, mixed.C0, mixed.C1, mixed.C2, Math.Clamp(mixed.Alpha, 0, 1));
                Assert.Equal(new CssColor(expected), animator.Tick(state, t, null).BackgroundColor);
            }
            animator.ClearFrameCaches();
        }
    }

    [Fact]
    public void Staggered_transitions_do_not_materialize_styles_during_steady_state_sampling()
    {
        var h = new AnimationHarness("div{transition:all 10s linear;width:25px;height:10px;transform:translateX(0)}" +
            ".on{width:500px;height:200px;opacity:.1;transform:translateX(80px)}", "");
        h.Resolve(0);
        h.SetClasses("on", 0);
        float sum = 0;
        void Step(double t)
        {
            var v = h.Animator.TickValues(h.State!, t, h.Events);
            sum += v.Width.Value.Length + v.Height.Value.Length + v.GetTransformMatrix(200, 100).M41 + v.Opacity;
            h.Animator.ClearFrameCaches();
        }
        for (int i = 0; i < 100; i++) Step(i / 100d);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 100; i < 500; i++) Step(i / 100d);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, bytes);
        Assert.True(sum > 0);
        Assert.NotNull(h.State!.CurrentStyle);
    }
}
