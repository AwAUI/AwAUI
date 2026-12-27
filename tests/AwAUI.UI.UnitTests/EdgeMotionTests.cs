using AwAUI.Headless;
using AwAUI.Platform;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

public class EdgeMotionTests
{
    static readonly Point Inside = new(110, 86);

    sealed class CustomStretch : ScrollPhysics
    {
        public override OverscrollMode Overscroll => OverscrollMode.Stretch;

        public override double ApplyDrag(in ScrollMetrics m, double delta) => delta / 4;

        public override Simulation CreateFling(in ScrollMetrics m, double velocity) =>
            new SpringSimulation(BouncingPhysics.Spring, m.Pixels, m.MinScrollExtent, 0);
    }

    [Fact]
    public void Custom_stretch_controls_drag_and_release_without_moving_the_logical_offset()
    {
        var c = new ScrollController { Physics = new CustomStretch() };
        var (host, window, clock) = Create(new ListApp { Controller = c });
        using var _ = host;
        window.TrackpadScroll(Inside, -40, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        Assert.Equal(-10, c.MotionY);
        Assert.Equal(0, c.OffsetY);

        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        Step(host, clock, 50);
        var expected = new SpringSimulation(BouncingPhysics.Spring, -10, 0, 0);
        Assert.Equal(expected.Position(0.05), c.MotionY, 6);
        Settle(host, clock);
        Assert.False(c.HasStretch);
        Assert.Equal(0, c.OffsetY);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(24)]
    [InlineData(96)]
    public void Crossing_and_reversing_the_edge_are_independent_of_packet_size(int updates)
    {
        foreach (var physics in new[] { ScrollPhysics.Overpan, ScrollPhysics.Elastic, ScrollPhysics.Stretch })
        {
            foreach (int sign in new[] { 1, -1 })
            {
                double edge = sign > 0 ? 800 : 0;
                var start = new ScrollMetrics(edge - sign * 12, 0, 800, 400);
                var m = start;
                for (int i = 0; i < updates; i++)
                    m = m.WithPixels(m.Pixels + EdgeMotion.Apply(physics, m, sign * 108.0 / updates));
                double displacement = sign * (m.Pixels - edge);
                Assert.InRange(displacement, 0.01, 96);
                Assert.Equal(start.Pixels + EdgeMotion.Apply(physics, start, sign * 108), m.Pixels, 7);
                Assert.Equal(start.Pixels, m.Pixels + EdgeMotion.Apply(physics, m, -sign * 108), 7);
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Stretch_only_transforms_content_and_hit_testing(bool bottom, bool positioned)
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        var (host, window, clock) = Create(new ListApp { Controller = c },
            css: positioned ? ScrollSupport.Css + ".row { position:relative; }" : ScrollSupport.Css);
        using var _ = host;
        var edge = bottom ? c.MaxOffsetY : 0;
        c.JumpTo(0, edge);
        host.RunFrame();
        var row = host.Root.RootElement.ById(bottom ? "row-38" : "row-1");
        var rect = row.BoundingRect;
        var probe = new Point(150, bottom ? rect.Top - 2 : rect.Bottom + 1);
        var prior = window.Framebuffer!.GetPixel(150, (int)probe.Y);
        var inside = window.Framebuffer.GetPixel(150, (int)(bottom ? rect.Top + 3 : rect.Bottom - 4));
        Assert.NotEqual(inside, prior);
        Assert.False(row.IsInclusiveAncestorOf(host.Pipeline.HitTest(probe)!));

        window.TrackpadScroll(Inside, bottom ? 100 : -100, 0, ScrollPhase.Began);
        Step(host, clock);
        Assert.Equal(edge, c.OffsetY);
        Assert.True(c.HasStretch);
        Assert.Equal(rect, row.BoundingRect);
        Assert.True(row.IsInclusiveAncestorOf(host.Pipeline.HitTest(probe)!));
        Assert.Equal(inside, window.Framebuffer.GetPixel(150, (int)probe.Y));
        Assert.Null(host.Pipeline.LastScrollShift);
        Assert.Equal(FullRaster(host), Pixels(window));

        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.False(c.HasStretch);
        Assert.Equal(edge, c.OffsetY);
        Assert.False(c.IsScrolling);
        Assert.Equal(prior, window.Framebuffer.GetPixel(150, (int)probe.Y));
        Assert.False(row.IsInclusiveAncestorOf(host.Pipeline.HitTest(probe)!));
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Touch_drag_can_grab_a_returning_edge_without_jumping(bool stretch)
    {
        var c = new ScrollController { Physics = stretch ? ScrollPhysics.Stretch : ScrollPhysics.Elastic };
        var (host, window, clock) = Create(new ListApp { Controller = c, ScrollerStyle = "overscroll-behavior:contain" });
        using var _ = host;
        Touch(window, RawPointerEventType.Down, 0, 0);
        Touch(window, RawPointerEventType.Move, 14, 20);
        Touch(window, RawPointerEventType.Move, 74, 92);
        Assert.True(c.MotionY < -5);
        if (stretch) Assert.Equal(0, c.OffsetY);
        Touch(window, RawPointerEventType.Up, 74, 280);
        Step(host, clock, 48);
        double current = c.MotionY;
        Assert.True(current < -1);
        Touch(window, RawPointerEventType.Down, 0, 330);
        Step(host, clock, 80);
        Assert.Equal(current, c.MotionY, 5);
        Touch(window, RawPointerEventType.Move, -4, 420);
        Assert.InRange(c.MotionY, current + 0.01, -0.01);
        Touch(window, RawPointerEventType.Cancel, -4, 432);
        Settle(host, clock);
        Assert.Equal(0, c.MotionY);
        Assert.False(c.IsScrolling);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Identified_phaseless_touchpad_bounces_but_a_precision_mouse_does_not(bool smooth)
    {
        var (host, window, clock) = Create(new ListApp(), smooth: smooth);
        using var _ = host;
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        host.Pipeline.TrackpadBounceEnabled = true;
        window.TrackpadScroll(Inside, -64, 0, ScrollPhase.None, device: PointerType.Mouse);
        Step(host, clock, 20);
        Assert.Equal(0, c.OffsetY);
        window.TrackpadScroll(Inside, -64, 0, ScrollPhase.None, device: PointerType.Touch);
        Step(host, clock, 24);
        Assert.True(c.OffsetY < -8);
        Step(host, clock, 96);
        Settle(host, clock);
        Assert.Equal(0, c.OffsetY);
        Assert.False(c.IsScrolling);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reduced_motion_and_css_none_suppress_edge_feedback(bool reduced)
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        var (host, window, clock) = Create(new ListApp { Controller = c });
        using var _ = host;
        if (reduced) host.Pipeline.SetPrefersReducedMotion(true);
        else c.OverscrollBehaviorY = OverscrollBehavior.None;
        Touch(window, RawPointerEventType.Down, 0, 0);
        Touch(window, RawPointerEventType.Move, 18, 20);
        Touch(window, RawPointerEventType.Move, 56, 40);
        Touch(window, RawPointerEventType.Up, 56, 60);
        window.TrackpadScroll(Inside, -120, 0, ScrollPhase.Began);
        Step(host, clock);
        Assert.Equal(0, c.MotionY);
        Assert.False(c.HasStretch);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(240)]
    public void Fling_hands_off_to_the_edge_and_settles_at_all_refresh_rates(int hz)
    {
        var m = new ScrollMetrics(770, 0, 800, 400);
        foreach (var physics in new[] { ScrollPhysics.Overpan, ScrollPhysics.Elastic, ScrollPhysics.Stretch })
        {
            var sim = EdgeMotion.Release(physics, m, 2300)!;
            double peak = 0;
            for (int i = 0; i < hz; i++)
            {
                double at = (double)i / hz;
                double x = sim.Sample(at, out bool done);
                Assert.True(double.IsFinite(x));
                peak = Math.Max(peak, x - m.MaxScrollExtent);
                if (!done) continue;
                Assert.Equal(m.MaxScrollExtent, x);
                break;
            }
            Assert.True(sim.IsDone(1));
            Assert.InRange(peak, 0.5, 100);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reduced_motion_clears_an_edge_even_during_a_gesture(bool afterRelease)
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        var (host, window, clock) = Create(new ListApp { Controller = c });
        using var _ = host;
        Touch(window, RawPointerEventType.Down, 0, 0);
        Touch(window, RawPointerEventType.Move, 20, 16);
        Touch(window, RawPointerEventType.Move, 68, 32);
        if (afterRelease) Touch(window, RawPointerEventType.Up, 68, 48);
        Step(host, clock);
        Assert.True(c.HasStretch);
        host.Pipeline.SetPrefersReducedMotion(true);
        Step(host, clock);
        Assert.False(c.HasStretch);
        Assert.Equal(0, c.MotionY);
        Assert.Equal(FullRaster(host), Pixels(window));
        if (!afterRelease)
        {
            Touch(window, RawPointerEventType.Move, 80, 64);
            Assert.Equal(0, c.MotionY);
            host.Pipeline.SetPrefersReducedMotion(false);
            Touch(window, RawPointerEventType.Move, 90, 80);
            Assert.True(c.HasStretch);
            Assert.Equal(0, c.OffsetY);
            Touch(window, RawPointerEventType.Up, 90, 96);
        }
        Settle(host, clock);
        Assert.False(c.IsScrolling);
        Assert.Equal(0, c.MotionY);
    }

    [Fact]
    public void Stretch_is_available_on_the_root_viewport_with_visible_overflow()
    {
        var (host, window, clock) = Create(new Div
        {
            Children =
            [
                new Div { Id = "first", Style = "height: 80px; background-color: #ee7700;" },
                new Div { Style = "height: 800px; background-color: #2288ff;" },
            ],
        });
        using var _ = host;
        var root = host.Root.RootElement;
        var c = root.ScrollController;
        host.Pipeline.TrackpadScrollPhysics = ScrollPhysics.Stretch;
        var probe = new Point(110, 82);
        var before = window.Framebuffer!.GetPixel(110, 82);
        window.TrackpadScroll(Inside, -120, 0, ScrollPhase.Began);
        Step(host, clock);
        Assert.True(c.HasStretch);
        Assert.Equal(0, c.OffsetY);
        Assert.NotEqual(before, window.Framebuffer.GetPixel(110, 82));
        Assert.Same(root.ById("first"), host.Pipeline.HitTest(probe));
        Assert.Equal(FullRaster(host), Pixels(window));
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Cancelled);
        Settle(host, clock);
        Assert.False(c.HasStretch);
        Assert.Equal(before, window.Framebuffer.GetPixel(110, 82));
    }

    [Theory]
    [InlineData(OverscrollBehavior.Auto)]
    [InlineData(OverscrollBehavior.None)]
    [InlineData(OverscrollBehavior.Contain)]
    public void Nested_scroll_chains_or_stays_on_the_inner_edge(OverscrollBehavior behavior)
    {
        var outer = new ScrollController { Physics = ScrollPhysics.Elastic };
        var (host, window, clock) = Create(new ListApp { Controller = outer, Nested = true });
        using var _ = host;
        outer.JumpTo(0, 30);
        host.RunFrame();
        var inner = host.Root.RootElement.ById("inner");
        var c = inner.ScrollController;
        c.Physics = ScrollPhysics.Stretch;
        c.OverscrollBehaviorY = behavior;
        window.TrackpadScroll(inner.BoundingRect.Center, -20, 0, ScrollPhase.Began);
        Step(host, clock);
        Assert.Equal(behavior == OverscrollBehavior.Auto ? 10 : 30, outer.OffsetY);
        Assert.Equal(behavior == OverscrollBehavior.Contain, c.HasStretch);
        Assert.Equal(0, c.OffsetY);
    }

    [Fact]
    public void Horizontal_pull_has_no_vertical_feedback_and_jump_stops_the_return()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        var (host, window, clock) = Create(new ListApp { Rows = 2, Controller = c },
            css: ScrollSupport.Css + ".row { width: 600px; }");
        using var _ = host;
        window.TrackpadScroll(Inside, -2, -72, ScrollPhase.Began);
        Step(host, clock);
        Assert.True(c.MotionX < -4);
        Assert.Equal(0, c.MotionY);
        Assert.Equal(0, c.OffsetX);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        Step(host, clock);
        c.JumpTo(50, 0);
        Settle(host, clock);
        Assert.False(c.HasStretch);
        Assert.Equal(50, c.MotionX);
    }

    [Theory]
    [InlineData(false, OverscrollBehavior.Auto)]
    [InlineData(true, OverscrollBehavior.Auto)]
    [InlineData(false, OverscrollBehavior.Contain)]
    [InlineData(true, OverscrollBehavior.Contain)]
    [InlineData(false, OverscrollBehavior.None)]
    [InlineData(true, OverscrollBehavior.None)]
    public void Only_auto_chains_past_an_inner_scroller_without_edge_feedback(bool trackpad, OverscrollBehavior behavior)
    {
        var outer = new ScrollController { Physics = ScrollPhysics.Overpan };
        var (host, window, clock) = Create(new ListApp { Controller = outer, Nested = true });
        using var _ = host;
        var inner = host.Root.RootElement.ById("inner");
        inner.ScrollController.Physics = ScrollPhysics.None;
        inner.ScrollController.OverscrollBehaviorY = behavior;
        var point = inner.BoundingRect.Center;

        if (trackpad)
            window.TrackpadScroll(point, -40, 0, ScrollPhase.Began, device: PointerType.Touch);
        else
        {
            Pointer(window, RawPointerEventType.Down, point, PointerType.Touch, 7, PointerButtons.Left, PointerButtons.Left);
            Pointer(window, RawPointerEventType.Move, point + new Point(0, 18), PointerType.Touch, 7, buttons: PointerButtons.Left, ms: 16);
            Pointer(window, RawPointerEventType.Move, point + new Point(0, 58), PointerType.Touch, 7, buttons: PointerButtons.Left, ms: 32);
        }
        Step(host, clock);
        Assert.Equal(0, inner.ScrollController.MotionY);
        if (behavior == OverscrollBehavior.Auto) Assert.True(outer.OffsetY < 0);
        else Assert.Equal(0, outer.OffsetY);

        if (trackpad) window.TrackpadScroll(point, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        else Pointer(window, RawPointerEventType.Up, point + new Point(0, 58), PointerType.Touch, 7, PointerButtons.Left, ms: 120);
        Settle(host, clock);
        Assert.Equal(0, outer.OffsetY);
        Assert.False(outer.IsScrolling);
    }

    static void Touch(HeadlessWindow w, RawPointerEventType type, int dy, double ms) =>
        Pointer(w, type, Inside + new Point(0, dy), PointerType.Touch, 7,
            type is RawPointerEventType.Down or RawPointerEventType.Up ? PointerButtons.Left : PointerButtons.None,
            type is RawPointerEventType.Down or RawPointerEventType.Move ? PointerButtons.Left : PointerButtons.None, ms);

    [Fact]
    public void Drag_past_limit_recovers_on_inward_reversal_without_sticking()
    {
        // 模拟拖动越界期间视口缩小，使当前越界量 |past| >= limit。
        var shrunk = new ScrollMetrics(-55, 0, 400, 300);
        Assert.Equal(0, EdgeMotion.Drag(shrunk, -20, limit: 50, response: 0.6));
        double step1 = EdgeMotion.Drag(shrunk, 15, limit: 50, response: 0.6);
        Assert.Equal(15, step1, 6);
        double after1 = shrunk.Pixels + step1;
        Assert.Equal(-40, after1, 6);
        // 回到 (-limit, limit) 内后可以继续顺畅回拉到边界 0。
        double step2 = EdgeMotion.Drag(shrunk.WithPixels(after1), 500, limit: 50, response: 0.6);
        Assert.True(after1 + step2 > 0);
        // 非有限视口 / 上限不产生 NaN。
        Assert.Equal(0, EdgeMotion.Drag(shrunk, 10, limit: double.NaN, response: 0.6));
        Assert.Equal(0, EdgeMotion.Drag(shrunk, 10, limit: 0, response: 0.6));
    }

    [Fact]
    public void Nested_scroll_inside_stretched_ancestor_disables_scroll_shift_and_matches_full_raster()
    {
        var outer = new ScrollController { Physics = ScrollPhysics.Stretch };
        var (host, window, clock) = Create(new ListApp { Controller = outer, Nested = true });
        using var _ = host;
        host.Pipeline.ScrollShiftOptimization = true;
        // 按住拉动外层容器进入拉伸状态（指针位于 .scroller 内、.inner 下方）
        window.TrackpadScroll(new Point(110, 150), -60, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        Assert.True(outer.HasStretch);

        // 在外层保持拉伸的情况下滚动内层容器：必须禁用位块搬移并与全量重绘逐像素一致
        var inner = host.Root.RootElement.ById("inner").ScrollController;
        inner.JumpTo(0, 40);
        host.RunFrame();
        Assert.Null(host.Pipeline.LastScrollShift);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    sealed class StoppingConnection(ScrollController controller) : NestedScrollConnection
    {
        public override System.Numerics.Vector2 OnPreScroll(System.Numerics.Vector2 available, ScrollSource source)
        {
            controller.Stop();
            return default;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreScroll_calling_Stop_during_trackpad_overscroll_does_not_throw(bool interpolate)
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        c.NestedConnection = new StoppingConnection(c);
        var (host, window, clock) = Create(new ListApp { Controller = c });
        using var _ = host;
        host.Pipeline.InterpolatePreciseWheel = interpolate;
        window.TrackpadScroll(Inside, -40, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        Settle(host, clock);
        Assert.False(c.HasStretch);
        Assert.Equal(0, c.OffsetY);
    }

    [Fact]
    public void Stretch_clears_when_metrics_change_during_gesture()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        var rows = new State<int>(20);
        var app = new Lambda { Render = () => new ListApp { Rows = rows.Value, Controller = c } };
        var (host, window, clock) = Create(app);
        using var _ = host;
        window.TrackpadScroll(Inside, -50, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        Assert.True(c.HasStretch);

        // 手势期间内容收缩导致度量变化：拉伸状态应被清理，不残留变形
        rows.Value = 1;
        host.RunFrame();
        Assert.False(c.HasStretch);
    }

    [Fact]
    public void Detached_stretched_controller_clears_stretch_and_bounce_state()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Stretch };
        var show = new State<bool>(true);
        var app = new Lambda
        {
            Render = () => show.Value
                ? new Div
                {
                    Id = "scroller",
                    Class = "scroller",
                    ScrollController = c,
                    Children = [new Div { Style = "height: 600px;" }],
                }
                : new Div { Id = "empty" },
        };
        var (host, window, clock) = Create(app);
        using var _ = host;
        window.TrackpadScroll(Inside, -50, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        Assert.True(c.HasStretch);

        show.Value = false;
        Step(host, clock);
        Assert.False(c.HasStretch);
        Assert.False(c.IsScrolling);
    }
}
