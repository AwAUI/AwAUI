using AwAUI.Css.Animation;
using AwAUI.Css.UnitTests.Cascade;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Animation;

public class AnimatedDispatchTests
{
    [Fact]
    public void Compact_values_round_trip_through_object_dispatch_and_computed_style()
    {
        (CssPropertyId Id, object Value)[] cases =
        [
            (CssPropertyId.ListStyleType, new CssListStyleType(null, "→ ")),
            (CssPropertyId.ListStyleType, new CssListStyleType("disc", "fallback")),
            (CssPropertyId.ScrollbarColor, CssScrollbarColor.Auto),
            (CssPropertyId.ScrollbarColor, new CssScrollbarColor(new CssColor(Color.White), CssColor.CurrentColor)),
            (CssPropertyId.BorderImageSlice, new CssBorderImageSlice(1.25f, 20, 3.75f, 40, 10, true)),
            (CssPropertyId.GridColumnEnd, new CssGridLine(CssGridLineKind.Span, 4, "named")),
            (CssPropertyId.GridRowStart, new CssGridLine(CssGridLineKind.Line, -2, null)),
            (CssPropertyId.ScrollSnapType, new CssScrollSnapType(CssScrollSnapAxis.Both, true)),
            (CssPropertyId.ScrollSnapAlign, new CssScrollSnapAlign(CssScrollSnapAlignment.Center, CssScrollSnapAlignment.End)),
            (CssPropertyId.BorderImageRepeat, new CssBorderImageRepeat(CssBorderImageRepeatStyle.Space, CssBorderImageRepeatStyle.Round)),
            (CssPropertyId.Stroke, new CssSvgPaint(CssSvgPaintKind.Url, CssColor.CurrentColor, "#pattern")),
            (CssPropertyId.Fill, new CssSvgPaint(CssSvgPaintKind.Color, CssColor.CurrentColor)),
            (CssPropertyId.Fill, new CssSvgPaint(CssSvgPaintKind.Url, new CssColor(new Color(.1f, .2f, .3f, .4f)), "#shade")),
        ];
        foreach (var (id, value) in cases)
        {
            var b = new StyleBuilder();
            b.ResetGroupsFrom(ComputedStyle.Initial);
            AnimationDispatch.SetValue(b, id, value);
            var source = new ComputedStyle(b);
            var sample = AnimationDispatch.GetAnimatedValue(source, id);
            Assert.Equal(value, sample.Value);
            Assert.Equal(AnimatedValue.FromObject(value), sample);
            Assert.Equal(value.GetHashCode(), sample.GetHashCode());
            b.ResetGroupsFrom(source);
            AnimationDispatch.SetAnimatedValue(b, id, in sample);
            Assert.False(b.AnyGroupOwned);
        }
    }

    [Fact]
    public void Vector_comparison_preserves_float_operator_and_deferred_color_semantics()
    {
        var color = new CssColor(new Color(-0f, .2f, .3f, .4f));
        Assert.Equal(new CssColor(new Color(0, .2f, .3f, .4f)), color);
        var invalid = new CssColor(new Color(0, float.NaN, 0));
        Assert.False(invalid.EqualsByRef(in invalid));
        Assert.False(CssColor.CurrentColor.Equals(default(CssColor)));
        Assert.Equal(CssColor.CurrentColor, new AnimatedValue(CssColor.CurrentColor).AsColor());
        Assert.Equal(BitConverter.SingleToInt32Bits(-0f), BitConverter.SingleToInt32Bits(new AnimatedValue(color).AsColor().Value.R));
    }

    [Fact]
    public void Compact_reads_do_not_box_in_the_sampling_loop()
    {
        var style = CascadeTestHelper.One("x{grid-row:2/span 3; scroll-snap-type:x mandatory; scroll-snap-align:start end; border-image-repeat:round space; fill:red; stroke:currentColor}", new El("x"));
        CssPropertyId[] ids = [CssPropertyId.GridRowEnd, CssPropertyId.ScrollSnapType, CssPropertyId.ScrollSnapAlign,
            CssPropertyId.BorderImageRepeat, CssPropertyId.Fill, CssPropertyId.Stroke, CssPropertyId.BorderImageSlice,
            CssPropertyId.ListStyleType, CssPropertyId.ScrollbarColor];
        var values = new AnimatedValue[ids.Length];
        for (int i = 0; i < ids.Length; i++) values[i] = AnimationDispatch.GetAnimatedValue(style, ids[i]);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 0; n < 200; n++)
            for (int i = 0; i < ids.Length; i++) values[i] = AnimationDispatch.GetAnimatedValue(style, ids[i]);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, bytes);
        GC.KeepAlive(values);
    }

    [Fact]
    public void Missing_names_reordering_and_replace_tracks_keep_the_underlying_value_and_clock()
    {
        const string css = """
            @keyframes first { to { width: 30px } }
            @keyframes second { to { width: 60px } }
            div { width: 10px; animation: first 1s linear, unknown 1s linear, second 1s linear; }
            .reverse { animation-name: second, none, first }
            .off { animation-name: unknown }
            """;
        var h = new AnimationHarness(css, "");
        h.Resolve(0);
        Assert.Equal(2, h.State!.AnimationCount);
        Assert.Equal(40f, h.Tick(.5).Width.Value.Length, 3);
        Assert.Equal(32.5f, h.SetClasses("reverse", .5).Width.Value.Length, 3);
        Assert.Equal(10f, h.SetClasses("off", .6).Width.Value.Length, 3);
        Assert.True(h.State is null || h.State.IsEmpty);
        Assert.Equal(2, h.Events.Count(e => e.Type == CssAnimationEventType.AnimationCancel));
    }
}
