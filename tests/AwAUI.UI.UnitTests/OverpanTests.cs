using AwAUI.Headless;
using AwAUI.Platform;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

public class OverpanTests
{
    static readonly Point Inside = new(100, 100);

    [Theory]
    [InlineData(150)]
    [InlineData(422)]
    [InlineData(643)]
    [InlineData(1400)]
    public void Pull_scales_with_viewport_and_reverses_without_hysteresis(double viewport)
    {
        var p = ScrollPhysics.Overpan;
        var m = new ScrollMetrics(0, 0, 2000, viewport);
        double pull = p.ApplyDrag(m, -viewport * 0.5);
        Assert.InRange(-pull / viewport, 0.07, 0.08);
        Assert.InRange(-p.ApplyDrag(m, -viewport * 5) / viewport, 0.099, 0.1);
        Assert.Equal(24, pull + p.ApplyDrag(m.WithPixels(pull), viewport * 0.5 + 24), 7);
        Assert.Equal(0, p.ApplyDrag(m, double.PositiveInfinity));
        Assert.Equal(0, p.ApplyDrag(new ScrollMetrics(0, 0, 80, 0), -40));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Release_returns_from_the_peak_without_a_second_visible_bounce(int sign)
    {
        // WinUI UWP Gallery 的一次回弹，643px 视口，采样间隔 100ms。
        double edge = sign > 0 ? 1600 : 0;
        var sim = ScrollPhysics.Overpan.CreateFling(new ScrollMetrics(edge + sign * 63, 0, 1600, 643), 0)!;
        Assert.Equal(edge + sign * 63, sim.Position(0), 6);
        Assert.InRange(sign * (sim.Position(0.1) - edge), 20, 24);
        Assert.InRange(sign * (sim.Position(0.2) - edge), 2, 4);
        double previous = 63;
        for (int frame = 0; frame < 96; frame++)
        {
            double current = sign * (sim.Sample(frame / 240.0, out _) - edge);
            Assert.InRange(current, 0, previous);
            previous = current;
        }
        Assert.Equal(0, previous);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void Windows_touch_and_trackpad_share_the_edge_but_the_thumb_stays_put(double scale)
    {
        var c = new ScrollController();
        using var host = CreateHost(HeadlessPlatform.CreateClassic(scale), new ListApp { Controller = c });
        var window = (HeadlessWindow)host.Window;
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        host.RunFrame();
        Assert.Same(ScrollPhysics.Overpan, host.Pipeline.DefaultScrollPhysics);
        var thumb = host.Pipeline.ScrollbarGeometryFor(c.Element!).ThumbY;
        window.TrackpadScroll(Inside, -90, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock, 20);
        double pad = c.OffsetY;
        Assert.InRange(-pad, 11, c.ViewportSize.Height * 0.1);
        Assert.Equal(thumb, host.Pipeline.ScrollbarGeometryFor(c.Element!).ThumbY);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        Settle(host, clock);
        Assert.Equal(0, c.OffsetY);
        Pointer(window, RawPointerEventType.Down, Inside, PointerType.Touch, 7, PointerButtons.Left, PointerButtons.Left, 0);
        Pointer(window, RawPointerEventType.Move, Inside + new Point(0, 18), PointerType.Touch, 7, buttons: PointerButtons.Left, ms: 16);
        Pointer(window, RawPointerEventType.Move, Inside + new Point(0, 108), PointerType.Touch, 7, buttons: PointerButtons.Left, ms: 32);
        Step(host, clock);
        Assert.Equal(pad, c.OffsetY, 3);
        Assert.Equal(FullRaster(host), Pixels(window));
        Pointer(window, RawPointerEventType.Up, Inside + new Point(0, 108), PointerType.Touch, 7, PointerButtons.Left, ms: 250);
        Settle(host, clock);
        Assert.Equal(0, c.OffsetY);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void System_inertia_hitting_an_edge_returns_before_the_tail_ends(bool smooth, bool bottom)
    {
        var c = new ScrollController();
        var (host, window, clock) = Create(new ListApp { Controller = c }, smooth: smooth);
        using var _ = host;
        host.Pipeline.TrackpadBounceEnabled = host.Pipeline.InterpolatePreciseWheel = true;
        int sign = bottom ? 1 : -1;
        double edge = bottom ? c.MaxOffset.Y : 0;
        c.JumpTo(0, edge - sign * 30);
        host.RunFrame();
        window.TrackpadScroll(Inside, sign * 10, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        double peak = 0;
        for (int i = 0; i < 40; i++)
        {
            window.TrackpadScroll(Inside, sign * (i < 3 ? 28 : 5), 0, ScrollPhase.None,
                i == 0 ? ScrollPhase.Began : ScrollPhase.Changed, device: PointerType.Touch);
            Step(host, clock);
            double over = sign * (c.OffsetY - edge);
            peak = Math.Max(peak, over);
            if (i >= 25) Assert.Equal(edge, c.OffsetY, 4);
        }
        Assert.InRange(peak, 0.08 * c.ViewportSize.Height, 0.1 * c.ViewportSize.Height);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.None, ScrollPhase.Ended, device: PointerType.Touch);
        Settle(host, clock);
        Assert.False(c.IsScrolling);
        window.TrackpadScroll(Inside, -sign * 20, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock, 20);
        Assert.Equal(edge - sign * 20, c.OffsetY, 4);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Diagonal_momentum_keeps_the_other_axis_moving_after_impact(bool smooth)
    {
        var c = new ScrollController { Physics = ScrollPhysics.Overpan };
        var (host, window, clock) = Create(new ListApp { Controller = c },
            css: ScrollSupport.Css + " .row { width: 600px; }", smooth: smooth);
        using var _ = host;
        host.Pipeline.InterpolatePreciseWheel = true;
        c.JumpTo(40, c.MaxOffsetY - 6);
        Step(host, clock);
        window.TrackpadScroll(Inside, 20, 6, ScrollPhase.None, ScrollPhase.Began);
        Step(host, clock);
        for (int i = 0; i < 30; i++)
        {
            window.TrackpadScroll(Inside, 5, 6, ScrollPhase.None, ScrollPhase.Changed);
            Step(host, clock);
            Assert.Equal(40 + (i + 2) * 6, c.OffsetX, 3);
            if (i == 2) Assert.True(c.OffsetY > c.MaxOffsetY + 10);
        }
        Assert.Equal(c.MaxOffsetY, c.OffsetY, 4);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.None, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.False(c.IsScrolling);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Grabbing_a_return_cancels_system_inertia_and_starts_from_the_displayed_position()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Overpan };
        var (host, window, clock) = Create(new ListApp { Controller = c });
        using var _ = host;
        host.Pipeline.InterpolatePreciseWheel = true;
        window.TrackpadScroll(Inside, -40, 0, ScrollPhase.None, ScrollPhase.Began);
        Step(host, clock, 125);
        double caught = c.OffsetY;
        Assert.True(caught < -2);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.MayBegin);
        Step(host, clock, 16);
        Assert.Equal(caught, c.OffsetY);
        window.TrackpadScroll(Inside, 6, 0, ScrollPhase.Began);
        Step(host, clock, 16);
        Assert.InRange(c.OffsetY, caught + 0.1, -0.1);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.Equal(0, c.OffsetY);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stationary_trackpad_contact_holds_the_edge_without_requesting_frames(bool sendsEnd)
    {
        var c = new ScrollController();
        var (host, window, clock) = Create(new ListApp { Controller = c });
        using var _ = host;
        host.Pipeline.TrackpadBounceEnabled = host.Pipeline.InterpolatePreciseWheel = true;
        window.SimulatedTrackpadScrollContact = true;
        window.TrackpadScroll(Inside, -90, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock, 20);
        double held = c.OffsetY;
        Assert.True(held < -10);
        // DirectManipulation 不会为静止的手指补发零增量。超过插值、丢包和手势兜底时限。
        foreach (int delay in new[] { 65, 90, 200, 350, 450 })
        {
            Step(host, clock, delay);
            Assert.Equal(held, c.OffsetY);
            Assert.True(c.IsScrolling);
        }
        Assert.False(host.Pipeline.NeedsAnimationFrame);

        window.SimulatedTrackpadScrollContact = false;
        if (sendsEnd)
        {
            window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
            Step(host, clock, 32);
            Assert.InRange(c.OffsetY, held + 0.1, -0.1);
        }
        else Step(host, clock, 350);
        Settle(host, clock);
        Assert.Equal(0, c.OffsetY);
        Assert.False(c.IsScrolling);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void A_fling_at_the_edge_only_bounces_when_pointing_outward(int sign)
    {
        double edge = sign > 0 ? 1600 : 0;
        var m = new ScrollMetrics(edge, 0, 1600, 643);
        var p = ScrollPhysics.Overpan;
        var outward = p.CreateFling(m, sign * 5500)!;
        Assert.Equal(edge, outward.Position(0));
        Assert.InRange(sign * (outward.Position(0.05) - edge), 61, 64.3);
        Assert.Equal(edge, outward.Sample(0.4, out bool settled));
        Assert.True(settled);
        var inward = p.CreateFling(m, -sign * 1300)!;
        Assert.InRange(sign * (edge - inward.Position(0.1)), 110, 130);
        Assert.Null(p.CreateFling(m, sign * 10));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Horizontal_overpan_keeps_the_thumb_at_the_correct_edge(bool rtl, bool end)
    {
        var c = new ScrollController { Physics = ScrollPhysics.Overpan };
        var (host, window, clock) = Create(new ListApp { Controller = c, ScrollerStyle = rtl ? "direction: rtl" : null },
            css: ScrollSupport.Css + " .row { width: 600px; }");
        using var _ = host;
        host.Pipeline.InterpolatePreciseWheel = true;
        double edge = end ? c.MaxOffsetX : 0;
        c.JumpTo(edge, 0);
        host.RunFrame();
        var thumb = host.Pipeline.ScrollbarGeometryFor(c.Element!).ThumbX;
        Assert.True(thumb.Width > 0);
        int sign = end ? 1 : -1;
        window.TrackpadScroll(Inside, 0, sign * (rtl ? -100 : 100), ScrollPhase.Began);
        Step(host, clock, 20);
        Assert.InRange(sign * (c.OffsetX - edge), 12, c.ViewportSize.Width * 0.1);
        Assert.Equal(thumb, host.Pipeline.ScrollbarGeometryFor(c.Element!).ThumbX);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.Equal(edge, c.OffsetX);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Reducing_motion_before_impact_does_not_reveal_a_hidden_spring_when_reenabled()
    {
        var c = new ScrollController { Physics = ScrollPhysics.Overpan };
        var (host, window, clock) = Create(new ListApp { Controller = c });
        using var _ = host;
        host.Pipeline.InterpolatePreciseWheel = true;
        c.JumpTo(0, 8);
        host.RunFrame();
        window.TrackpadScroll(Inside, -40, 0, ScrollPhase.None, ScrollPhase.Began);
        Step(host, clock, 1);
        Assert.InRange(c.OffsetY, 1, 7);
        host.Pipeline.SetPrefersReducedMotion(true);
        Step(host, clock, 32);
        Assert.Equal(0, c.OffsetY);
        host.Pipeline.SetPrefersReducedMotion(false);
        Step(host, clock, 16);
        Assert.Equal(0, c.OffsetY);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.None, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.False(c.IsScrolling);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(240)]
    public void Fling_is_bounded_and_settles_even_if_frames_are_missed(int hz)
    {
        var m = new ScrollMetrics(745, 0, 800, 643);
        var sim = ScrollPhysics.Overpan.CreateFling(m, 5800)!;
        double peak = 0;
        for (int i = 0; i < hz; i++)
        {
            double x = sim.Sample((double)i / hz, out bool done);
            peak = Math.Max(peak, x - m.MaxScrollExtent);
            if (done) break;
        }
        Assert.InRange(peak, 61, 64.3);
        Assert.Equal(800, sim.Sample(0.5, out bool settled));
        Assert.True(settled);
    }
}
