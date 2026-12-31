using AwAUI.Css.Animation;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Animation;

public class TransitionSharingTests
{
    [Fact]
    public void Longhand_bits_deduplicate_sort_and_clear_across_all_words()
    {
        LonghandSet set = default;
        for (int i = CssProperties.LonghandCount - 1; i >= 0; i--)
        {
            var id = (CssPropertyId)i;
            Assert.True(set.Add(id));
            Assert.False(set.Add(id));
            Assert.True(set.Contains(id));
        }
        Assert.Equal(CssProperties.LonghandCount, set.Count);
        Assert.Equal(Enumerable.Range(0, set.Count).Select(i => (CssPropertyId)i), set.ToSortedList());
        set.Clear();
        Assert.Empty(set.ToSortedList());
        Assert.Equal(0, set.Count);
    }

    [Fact]
    public void Composition_slots_do_not_leak_between_samples_with_reordered_properties()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse("""
            @keyframes wide { from, to { width: 12px; height: 8px; font-size: 20px; line-height: 2 } }
            @keyframes extra { from, to { width: 4px; height: 3px } }
            @keyframes narrow { from, to { height: 2px } }
            .a { animation: wide 1s infinite, extra 1s infinite; animation-composition: replace, add; padding: 1em }
            .b { animation: narrow 1s infinite, extra 1s infinite; animation-composition: replace, add; width: 3px }
            """));
        var animator = new CssAnimator(engine);
        var a = new El("div", classes: "a");
        var b = new El("div", classes: "b");
        var parent = engine.Resolve(new El("body").Add(a, b), null);
        CssAnimationState? sa = null, sb = null;
        animator.Resolve(a, parent, PseudoElementKind.None, null, true, ref sa, 0, null);
        animator.Resolve(b, parent, PseudoElementKind.None, null, true, ref sb, 0, null);
        for (int i = 1; i <= 3; i++)
        {
            var first = animator.Tick(sa!, i * .1, null);
            var second = animator.Tick(sb!, i * .1, null);
            Assert.Equal(16f, first.Width.Value.Length);
            Assert.Equal(11f, first.Height.Value.Length);
            Assert.Equal(20f, first.PaddingTop.Length);
            Assert.Equal(7f, second.Width.Value.Length);
            Assert.Equal(5f, second.Height.Value.Length);
            Assert.Equal(parent.FontSize, second.FontSize);
        }
    }

    const string Css = """
        div { color: blue; background-color: blue; opacity: 1; transform: none; transition: all 1s linear; }
        .from { color: red; background-color: red; opacity: 0; transform: translateX(50%); }
        .fg { color: red }
        .bg { background-color: red }
        .wide { width: 200px }
        .mixed { transition: opacity 250ms linear, transform 1s linear }
        """;

    readonly CssAnimator _animator;
    readonly El _root = new("body");
    readonly ComputedStyle _parent;
    readonly List<CssAnimationEvent> _events = new();

    public TransitionSharingTests()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(Css));
        _animator = new CssAnimator(engine);
        _parent = engine.Resolve(_root, null);
    }

    CssAnimationState Start(string from, string to = "", double now = 0)
    {
        var el = new El("div", classes: from);
        _root.Add(el);
        CssAnimationState? state = null;
        var before = _animator.Resolve(el, _parent, PseudoElementKind.None, null, true, ref state, now, _events);
        el.SetClasses(to);
        _animator.Resolve(el, _parent, PseudoElementKind.None, before, true, ref state, now, _events);
        return Assert.IsType<CssAnimationState>(state);
    }

    [Fact]
    public void Siblings_share_samples_but_not_timeline_events_or_frame_lifetime()
    {
        var a = Start("from");
        var b = Start("from");
        Assert.Same(a.BaseStyle, b.BaseStyle);
        Assert.Equal(4, a.TransitionCount);
        Assert.Equal(8, _events.Count(e => e.Type == CssAnimationEventType.TransitionStart));
        Assert.Empty(a.PendingFiniteMotion.Intersect(b.PendingFiniteMotion));
        _events.Clear();
        var first = _animator.Tick(a, 0.5, _events);
        Assert.Same(first, _animator.Tick(b, 0.5, _events));
        Assert.Equal(25, first.Transform.ToMatrix(100, 100).M41, 4);
        Assert.Equal(50, first.Transform.ToMatrix(200, 100).M41, 4);
        _animator.ClearFrameCaches();
        var next = _animator.Tick(a, 0.5, _events);
        Assert.NotSame(first, next);
        Assert.Equal(first.Transform, next.Transform);
        Assert.Same(next, _animator.Tick(b, 0.5, _events));
        _animator.Tick(a, 1, _events);
        Assert.True(a.IsEmpty);
        Assert.Equal(4, b.TransitionCount);
        Assert.Equal(4, _events.Count);
        _animator.Tick(b, 1, _events);
        Assert.Equal(8, _events.Count);
        Assert.All(_events, e => Assert.Equal(CssAnimationEventType.TransitionEnd, e.Type));
    }

    [Fact]
    public void Equal_values_on_different_properties_do_not_alias()
    {
        var a = Start("fg");
        var b = Start("bg");
        Assert.Same(a.BaseStyle, b.BaseStyle);
        var foreground = _animator.Tick(a, 0.5, null);
        var background = _animator.Tick(b, 0.5, null);
        Assert.Equal(foreground.Color, background.BackgroundColor);
        Assert.NotEqual(foreground.Color, background.Color);
        Assert.Equal(a.BaseStyle!.BackgroundColor, foreground.BackgroundColor);
        Assert.Equal(b.BaseStyle!.Color, background.Color);
    }

    [Fact]
    public void A_finished_track_does_not_reuse_the_previous_property_set()
    {
        var a = Start("from", "mixed");
        Assert.Equal(2, a.TransitionCount);
        Assert.Equal(0.5f, _animator.Tick(a, 0.125, null).Opacity);
        _events.Clear();
        var partial = _animator.Tick(a, 0.25, _events);
        Assert.Equal(1f, partial.Opacity);
        Assert.Equal(37.5f, partial.Transform.ToMatrix(100, 100).M41, 4);
        Assert.Equal("opacity", Assert.Single(_events).Name);
        Assert.Equal("transform", Assert.Single(a.TransitioningProperties));
    }

    [Fact]
    public void Transform_reversal_samples_old_and_new_tracks_at_the_same_time()
    {
        var h = new AnimationHarness("div { transition: transform 1s linear } .on { transform: translateX(50%) }", "");
        h.Resolve(0);
        h.SetClasses("on", 0);
        h.Animator.ClearFrameCaches();
        Assert.Equal(25f, h.SetClasses("", 0.5).Transform.ToMatrix(100, 100).M41, 4);
        Assert.Equal(12.5f, h.Tick(0.75).Transform.ToMatrix(100, 100).M41, 4);
        Assert.True(h.Tick(1).Transform.IsNone);
        Assert.Equal("trun:transform@0 tstart:transform@0 tcancel:transform@0.5 trun:transform@0 tstart:transform@0 tend:transform@0.5", h.EventLog());
    }

    [Fact]
    public void Different_basis_and_staggered_times_keep_their_own_results()
    {
        var a = Start("from");
        var b = Start("from wide", "wide");
        var late = Start("from", now: 0.25);
        var first = _animator.Tick(a, 0.5, null);
        Assert.Equal("200px", _animator.Tick(b, 0.5, null).GetPropertyValueText("width"));
        Assert.Equal("auto", first.GetPropertyValueText("width"));
        Assert.Same(a.BaseStyle, late.BaseStyle);
        Assert.Equal(0.5f, _animator.Tick(a, 0.5, null).Opacity);
        var second = _animator.Tick(late, 0.5, null);
        Assert.Equal(0.25f, second.Opacity);
        Assert.Equal(37.5f, second.Transform.ToMatrix(100, 100).M41, 4);
        Assert.Equal(0.5f, first.Opacity);
    }
}
