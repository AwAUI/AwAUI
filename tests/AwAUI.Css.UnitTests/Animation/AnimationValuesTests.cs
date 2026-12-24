using AwAUI.Css.Animation;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;

namespace AwAUI.Css.UnitTests.Animation;

public class AnimationValuesTests
{
    const string Pulse = """
        @keyframes pulse {
            from { opacity: .2; transform: translateX(0px) scale(1); background-color: red; width: 10px }
            50% { opacity: .6; transform: translateX(50px) scale(1.1); background-color: orange; width: 20px }
            to { opacity: 1; transform: translateX(100px) scale(1.2); background-color: blue; width: 30px }
        }
        .a { animation: pulse 1s linear infinite; color: black }
        """;

    [Theory]
    [InlineData(0)]
    [InlineData(0.001)]
    public void Two_hundred_elements_sample_without_allocations_including_loop_events(double phaseStep)
    {
        const int count = 200;
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(Pulse));
        var animator = new CssAnimator(engine);
        var root = new El("body");
        var states = new CssAnimationState?[count];
        var samples = new CssAnimationValues[count];
        var events = new List<CssAnimationEvent>(count);
        var parent = engine.Resolve(root, null);
        for (int i = 0; i < count; i++)
        {
            var el = new El("div", null, "a");
            root.Add(el);
            animator.Resolve(el, parent, PseudoElementKind.None, null, true, ref states[i], 0, events);
        }
        events.Clear();
        double sum = 0;
        int iterations = 0;
        void Advance(int frame)
        {
            for (int i = 0; i < count; i++)
            {
                var value = animator.TickValues(states[i]!, frame / 60d + i * phaseStep, events);
                samples[i] = value;
                var matrix = value.GetTransformMatrix(202, 129);
                sum += value.Opacity + value.Width.Value.Length + value.BackgroundColor.Value.R + matrix.M41 + matrix.M11;
            }
            iterations += events.Count;
            events.Clear();
            animator.ClearFrameCaches();
        }
        for (int f = 1; f <= 120; f++) Advance(f);
        var saved = samples[^1];
        var transform = saved.GetTransformMatrix(202, 129);
        // 其他线程触发 GC 时，本线程分配块中未用完的部分（不足 8 KB）会一次性计入本线程的分配量。
        // 这种误差不会在下一轮重复，而每帧都有的分配每一轮都会出现，因此只要求其中一轮为 0。
        int frame = 120;
        long bytes = long.MaxValue;
        for (int round = 0; round < 3 && bytes != 0; round++)
        {
            iterations = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++) Advance(++frame);
            bytes = Math.Min(bytes, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(count * 2, iterations);
        }
        Assert.Equal(0, bytes);
        Assert.True(sum > 0);
        Advance(frame + 10);
        Assert.Equal(transform, saved.GetTransformMatrix(202, 129));
        Assert.NotEqual(transform, samples[^1].GetTransformMatrix(202, 129));
    }

    [Fact]
    public void Sharing_preserves_timing_events_and_previous_snapshots_across_both_APIs()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse(Pulse));
        var animator = new CssAnimator(engine);
        var first = new El("div", null, "a");
        var second = new El("div", null, "a");
        var root = new El("body").Add(first, second);
        var parent = engine.Resolve(root, null);
        var events = new List<CssAnimationEvent>();
        CssAnimationState? a = null, b = null;
        animator.Resolve(first, parent, PseudoElementKind.None, null, true, ref a, 0, events);
        animator.Resolve(second, parent, PseudoElementKind.None, null, true, ref b, 0, events);
        events.Clear();
        var old = animator.Tick(a!, .25, events);
        var same = animator.Tick(b!, .25, events);
        Assert.Same(old, same);
        var sample = animator.TickValues(a!, .75, events);
        var later = animator.Tick(b!, .75, events);
        Assert.True(ComputedStyle.ValueEquals(later, sample.ToComputedStyle()));
        Assert.Equal(15, old.Width.Value.Length);
        Assert.Equal(25, later.Width.Value.Length);
        animator.ClearFrameCaches();
        animator.TickValues(a!, 1.25, events);
        animator.TickValues(b!, 1.25, events);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(CssAnimationEventType.AnimationIteration, e.Type));
        Assert.True(ComputedStyle.ValueEquals(old, b!.CurrentStyle!));
        Assert.Equal(25, sample.Width.Value.Length);
        Assert.Equal(15, animator.Tick(a!, 1.25, events).Width.Value.Length);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void Matching_rules_do_not_share_element_dependent_endpoints()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse("""
            @keyframes grow { from { width: 10px } to { width: attr(data-end px) } }
            .a { animation: grow 1s linear infinite }
            """));
        var animator = new CssAnimator(engine);
        var first = new El("div", null, "a").Attr("data-end", "30");
        var second = new El("div", null, "a").Attr("data-end", "70");
        var parent = engine.Resolve(new El("body").Add(first, second), null);
        CssAnimationState? a = null, b = null;
        animator.Resolve(first, parent, PseudoElementKind.None, null, true, ref a, 0, null);
        animator.Resolve(second, parent, PseudoElementKind.None, null, true, ref b, 0, null);
        Assert.Equal(20, animator.Tick(a!, .5, null).Width.Value.Length);
        Assert.Equal(40, animator.Tick(b!, .5, null).Width.Value.Length);
        Assert.Equal(20, animator.TickValues(a!, .5, null).Width.Value.Length);
        Assert.Equal(40, animator.TickValues(b!, .5, null).Width.Value.Length);
    }

    [Fact]
    public void Values_follow_replaced_and_removed_keyframes_without_restarting_the_clock()
    {
        var h = new AnimationHarness(Pulse, "a");
        h.Resolve(0);
        var old = h.Animator.TickValues(h.State!, .25, h.Events);
        var sheet = h.Engine.StyleSheets[0];
        var updated = h.Engine.ReplaceStyleSheet(sheet, StyleSheet.Parse(Pulse.Replace("20px", "40px")))!;
        h.Resolve(.25);
        var current = h.Animator.TickValues(h.State!, .25, h.Events);
        Assert.Equal(25, current.Width.Value.Length);
        Assert.Equal(15, old.ToComputedStyle().Width.Value.Length);
        h.Engine.ReplaceStyleSheet(updated, StyleSheet.Parse(".a { animation: pulse 1s linear infinite }"));
        h.Resolve(.5);
        Assert.Null(h.State);
        Assert.Equal(2, h.Events.Count);
        Assert.Equal(CssAnimationEventType.AnimationStart, h.Events[0].Type);
        Assert.Equal(CssAnimationEventType.AnimationCancel, h.Events[1].Type);
        Assert.Equal(.5, h.Events[1].ElapsedTime);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".a { width: 17px !important; animation-direction: alternate-reverse; animation-timing-function: steps(5) }")]
    [InlineData("@keyframes pulse { 65% { transform: translateY(75%) scale(2); height: 28px; background-color: red } }")]
    [InlineData("@keyframes pulse { from { transform: rotate(15deg) } to { transform: translateX(70%) } }")]
    [InlineData("@keyframes pulse { from { left: 0px } to { left: 100px } }")]
    [InlineData(".a { animation: pulse 750ms ease 250ms 2 alternate both }")]
    public void Values_and_lazy_snapshot_agree_with_tick(string extra)
    {
        var direct = new AnimationHarness(Pulse + extra, "a");
        var reference = new AnimationHarness(Pulse + extra, "a");
        direct.Resolve(0);
        reference.Resolve(0);
        foreach (double t in new[] { 0, .033, .24, .25, .49999, .5, .65, .85, 1, 1.45, 2.1 })
        {
            var expected = reference.Tick(t);
            var state = direct.State!;
            var v = direct.Animator.TickValues(state, t, direct.Events);
            Assert.Equal(expected.Opacity, v.Opacity);
            Assert.Equal(expected.Width, v.Width);
            Assert.Equal(expected.Height, v.Height);
            Assert.Equal(expected.BackgroundColor, v.BackgroundColor);
            Assert.Equal(expected.Transform.ToMatrix(173, 107), v.GetTransformMatrix(173, 107));
            Assert.True(ComputedStyle.ValueEquals(expected, v.ToComputedStyle()));
            Assert.True(ComputedStyle.ValueEquals(expected, state.CurrentStyle!));
            Assert.Same(state.CurrentStyle, state.CurrentStyle);
            Assert.Equal(reference.EventLog(), direct.EventLog());
        }
    }
}
