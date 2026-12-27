using System;
using AwAUI.Headless;
using AwAUI.Platform;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

public class HorizontalEdgeTests
{
    static readonly Point Inside = new(120, 72);

    static Div Strip(ScrollController controller, string extra = "") => new()
    {
        Class = "scroller",
        ScrollController = controller,
        Style = "overflow-x: auto; overflow-y: hidden;" + extra,
        Children = [new Div { Class = "wide", Style = "height: 80px; background-color: #bbf7d0;" }],
    };

    static void Touch(HeadlessWindow window, RawPointerEventType type, int x, int y, int ms) =>
        Pointer(window, type, Inside + new Point(x, y), PointerType.Touch, 7,
            type is RawPointerEventType.Down or RawPointerEventType.Up ? PointerButtons.Left : PointerButtons.None,
            type is RawPointerEventType.Down or RawPointerEventType.Move ? PointerButtons.Left : PointerButtons.None, ms);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Platform_default_is_independent_of_trackpad_interpolation(bool interpolate)
    {
        var platform = new HeadlessPlatform { DefaultTrackpadBounce = true, DefaultInterpolatePreciseWheel = interpolate };
        var c = new ScrollController();
        using var host = CreateHost(platform, Strip(c));
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        host.RunFrame();
        Assert.Same(ScrollPhysics.Overpan, host.Pipeline.DefaultScrollPhysics);
        Assert.Equal(interpolate, host.Pipeline.InterpolatePreciseWheel);
        var window = (HeadlessWindow)host.Window;
        // XI2 只提供来源与增量，DirectManipulation 有相位。
        window.TrackpadScroll(Inside, 0, -96, interpolate ? ScrollPhase.Began : ScrollPhase.None, device: PointerType.Touch);
        Step(host, clock, 20);
        Assert.InRange(-c.MotionX, 12, c.ViewportSize.Width * 0.1);
        if (interpolate) window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        for (int i = 0; i < 90 && c.IsScrolling; i++) Step(host, clock);
        Assert.False(c.IsScrolling);
        Assert.Equal(0, c.MotionX);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Controller_overrides_device_and_window_and_null_restores_inheritance(bool pad)
    {
        var c = new ScrollController();
        var (host, window, clock) = Create(Strip(c));
        using var _ = host;
        host.Pipeline.DefaultScrollPhysics = ScrollPhysics.Overpan;
        void Pull(ScrollPhysics expected)
        {
            if (pad)
                window.TrackpadScroll(Inside, 0, -96, ScrollPhase.Began, device: PointerType.Touch);
            else
            {
                Touch(window, RawPointerEventType.Down, 0, 0, 0);
                Touch(window, RawPointerEventType.Move, 16, 0, 16);
                Touch(window, RawPointerEventType.Move, 112, 0, 32);
            }
            Step(host, clock);
            if (expected == ScrollPhysics.None) Assert.Equal(0, c.MotionX);
            else
            {
                Assert.Same(expected, c._motionPhysics);
                Assert.True(c.MotionX < -4);
            }
            if (pad) window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
            else Touch(window, RawPointerEventType.Up, 112, 0, 240);
            Settle(host, clock);
            Assert.Equal(0, c.MotionX);
        }
        Pull(ScrollPhysics.Overpan);
        if (pad) host.Pipeline.TrackpadScrollPhysics = ScrollPhysics.Stretch;
        else host.Pipeline.TouchScrollPhysics = ScrollPhysics.Stretch;
        Pull(ScrollPhysics.Stretch);
        c.Physics = ScrollPhysics.Elastic;
        Pull(ScrollPhysics.Elastic);
        c.Physics = ScrollPhysics.None;
        Pull(ScrollPhysics.None);
        c.Physics = null;
        Pull(ScrollPhysics.Stretch);
        host.Pipeline.TrackpadScrollPhysics = host.Pipeline.TouchScrollPhysics = null;
        host.Pipeline.DefaultScrollPhysics = ScrollPhysics.None;
        Pull(ScrollPhysics.None);
        c.Physics = ScrollPhysics.Overpan;
        Pull(ScrollPhysics.Overpan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changing_the_preset_takes_effect_on_the_next_gesture(bool local)
    {
        var c = new ScrollController();
        var (host, window, clock) = Create(Strip(c));
        using var _ = host;
        host.Pipeline.DefaultScrollPhysics = ScrollPhysics.Overpan;
        window.TrackpadScroll(Inside, 0, -60, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        double previous = c.OffsetX;
        Assert.True(previous < 0);
        if (local) c.Physics = ScrollPhysics.Stretch;
        else host.Pipeline.DefaultScrollPhysics = ScrollPhysics.Stretch;
        window.TrackpadScroll(Inside, 0, -24, ScrollPhase.Changed, device: PointerType.Touch);
        Step(host, clock);
        Assert.True(c.OffsetX < previous);
        Assert.False(c.HasStretch);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        Settle(host, clock);
        window.TrackpadScroll(Inside, 0, -60, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        Assert.True(c.HasStretch);
        Assert.Equal(0, c.OffsetX);
    }

    [Fact]
    public void Overscroll_behavior_none_disables_only_the_requested_axis()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        var (host, window, clock) = Create(new ListApp
        {
            Controller = c,
            ScrollerStyle = "overscroll-behavior-x: none;",
        }, css: ScrollSupport.Css + " .row { width: 600px; }");
        using var _ = host;
        window.TrackpadScroll(Inside, -72, -72, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        Assert.Equal(0, c.MotionX);
        Assert.True(c.MotionY < -4);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Both_ends_move_the_hit_target_and_return_without_vertical_drift(bool end, bool pad)
    {
        foreach (var physics in new[] { ScrollPhysics.Overpan, ScrollPhysics.Elastic, ScrollPhysics.Stretch })
        {
            var c = new ScrollController();
            var strip = Strip(c, "display: flex; flex-direction: row; touch-action: pan-x;");
            strip.Children = [
                new Div { Id = "left", Style = "width: 64px; flex-shrink: 0; background-color: #bbf7d0;" },
                new Div { Class = "wide", Style = "flex-shrink: 0; background-color: #eef2ff;" },
                new Div { Id = "right", Style = "width: 64px; flex-shrink: 0; background-color: #fde68a;" },
            ];
            var (host, window, clock) = Create(strip);
            using var _ = host;
            host.Pipeline.DefaultScrollPhysics = physics;
            int sign = end ? 1 : -1;
            double edge = end ? c.MaxOffsetX : 0;
            c.JumpTo(edge, 0);
            host.RunFrame();
            var cell = host.Root.RootElement.ById(end ? "right" : "left");
            var rect = cell.BoundingRect;
            var probe = new Point(end ? rect.Left - 2 : rect.Right + 1, Inside.Y);
            var prior = window.Framebuffer!.GetPixel((int)probe.X, (int)probe.Y);
            Assert.False(cell.IsInclusiveAncestorOf(host.Pipeline.HitTest(probe)!));

            if (pad)
                window.TrackpadScroll(Inside, 0, sign * 80, ScrollPhase.Began, device: PointerType.Touch);
            else
            {
                Touch(window, RawPointerEventType.Down, 0, 0, 0);
                Touch(window, RawPointerEventType.Move, -sign * 16, 0, 16);
                Touch(window, RawPointerEventType.Move, -sign * 96, 0, 32);
            }
            Step(host, clock);
            Assert.True(sign * (c.MotionX - edge) > 4);
            Assert.Equal(0, c.MotionY);
            Assert.Equal(physics == ScrollPhysics.Stretch, c.HasStretch);
            Assert.Equal(c.HasStretch ? edge : c.MotionX, c.OffsetX);
            Assert.True(cell.IsInclusiveAncestorOf(host.Pipeline.HitTest(probe)!));
            Assert.NotEqual(prior, window.Framebuffer.GetPixel((int)probe.X, (int)probe.Y));
            Assert.Equal(FullRaster(host), Pixels(window));

            if (pad) window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
            else Touch(window, RawPointerEventType.Up, -sign * 96, 0, 260);
            Settle(host, clock);
            Assert.False(c.IsScrolling);
            Assert.False(c.HasStretch);
            Assert.Equal(edge, c.OffsetX);
            Assert.Equal(0, c.MotionY);
            Assert.Equal(prior, window.Framebuffer.GetPixel((int)probe.X, (int)probe.Y));
            Assert.False(cell.IsInclusiveAncestorOf(host.Pipeline.HitTest(probe)!));
            Assert.Equal(FullRaster(host), Pixels(window));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fling_from_inside_reaches_the_horizontal_edge_and_settles(bool end)
    {
        foreach (var physics in new[] { ScrollPhysics.Overpan, ScrollPhysics.Elastic, ScrollPhysics.Stretch })
        {
            var c = new ScrollController { Physics = physics };
            var (host, window, clock) = Create(Strip(c));
            using var _ = host;
            int sign = end ? 1 : -1;
            double edge = end ? c.MaxOffsetX : 0;
            c.JumpTo(edge - sign * 90, 0);
            host.RunFrame();
            Touch(window, RawPointerEventType.Down, 0, 0, 0);
            Touch(window, RawPointerEventType.Move, -sign * 16, 0, 16);
            Touch(window, RawPointerEventType.Move, -sign * 72, 0, 32);
            Touch(window, RawPointerEventType.Up, -sign * 80, 0, 36);
            Assert.True(sign * (c.MotionX - edge) < 0);
            double peak = 0;
            for (int i = 0; i < 140 && c.IsScrolling; i++)
            {
                Step(host, clock, 8);
                peak = Math.Max(peak, sign * (c.MotionX - edge));
                if (physics == ScrollPhysics.Stretch) Assert.InRange(c.OffsetX, 0, c.MaxOffsetX);
                Assert.Equal(0, c.MotionY);
            }
            Assert.True(peak > 3);
            Assert.False(c.IsScrolling);
            Assert.Equal(edge, c.MotionX);
        }
    }

    [Fact]
    public void A_two_axis_scroller_keeps_both_components_of_the_trackpad_delta()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Overpan };
        var (host, window, clock) = Create(new ListApp { Controller = c }, css: ScrollSupport.Css + " .row { width: 600px; }");
        using var _ = host;
        window.TrackpadScroll(Inside, 2, 72, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        Assert.Equal(72, c.OffsetX);
        Assert.Equal(2, c.OffsetY);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dominant_direction_selects_the_right_nested_scroller_at_the_horizontal_edge(bool vertical)
    {
        var outer = new ScrollController();
        var inner = new ScrollController();
        var (host, window, clock) = Create(new Div
        {
            Class = "scroller",
            ScrollController = outer,
            Children = [
                Strip(inner, "position: relative; left: 0; top: 0; width: 180px; height: 90px;"),
                new Div { Style = "height: 700px;" },
            ],
        });
        using var _ = host;
        host.Pipeline.DefaultScrollPhysics = ScrollPhysics.Overpan;
        Assert.True(inner.MaxOffsetX > 0 && outer.MaxOffsetY > 0);
        window.TrackpadScroll(Inside, vertical ? 72 : 2, vertical ? 2 : -72, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        if (vertical)
        {
            Assert.Equal(0, inner.MotionX);
            Assert.Equal(72, outer.OffsetY);
        }
        else
        {
            Assert.True(inner.MotionX < -8);
            Assert.Equal(0, outer.OffsetY);
        }
    }

    [Fact]
    public void Diagonal_release_cannot_fling_a_hidden_axis()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Overpan };
        var (host, window, clock) = Create(new ListApp
        {
            Controller = c,
            ScrollerStyle = "overflow-x: auto; overflow-y: hidden;",
        }, css: ScrollSupport.Css + " .row { width: 600px; }");
        using var _ = host;
        Assert.True(c.MaxOffsetX > 0 && c.MaxOffsetY > 0);
        Touch(window, RawPointerEventType.Down, 0, 0, 0);
        Touch(window, RawPointerEventType.Move, -18, -16, 16);
        Touch(window, RawPointerEventType.Move, -68, -60, 32);
        Assert.Equal(0, c.MotionY);
        Touch(window, RawPointerEventType.Up, -74, -65, 36);
        Step(host, clock);
        Assert.True(c.MotionX > 50);
        Assert.Equal(0, c.MotionY);
    }
}
