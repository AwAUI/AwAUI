using AwAUI.Headless;
using AwAUI.Platform;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

/// <summary>滚轮平滑滚动时长与缓动的可配置性（Issue #273）。</summary>
public class WheelAnimationTests
{
    static readonly Point Inside = new(100, 100);

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(33)]
    public void Notches_arriving_just_before_each_frame_keep_moving_on_both_axes(double intervalMs)
    {
        var (host, window, clock) = Create(new ListApp(), css: ScrollSupport.Css + ".row { width: 600px; }");
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        var connection = new RecordingConnection();
        c.NestedConnection = connection;
        // 浏览器通常在 rAF 之前派发 wheel。如果每次都从上一帧重新起步，连续输入期间将完全不动。
        window.WheelNotches(Inside, 0.25f, right: 0.125f);
        for (int i = 1; i < 12; i++)
        {
            var before = c.Offset;
            clock.Advance(TimeSpan.FromMilliseconds(intervalMs));
            window.WheelNotches(Inside, 0.25f, right: 0.125f);
            host.RunFrame();
            Assert.True(c.Offset.X > before.X && c.Offset.Y > before.Y);
        }
        Settle(host, clock);
        Assert.Equal(new Point(150, 300), c.Offset);
        Assert.Equal(12, connection.PostScrollCalls.Count);
        Assert.All(connection.PostScrollCalls, call => Assert.Equal(new System.Numerics.Vector2(12.5f, 25), call.Consumed));
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Wheel_reversal_discards_only_the_pending_distance_on_the_reversed_axis()
    {
        var (host, window, clock) = Create(new ListApp(), css: ScrollSupport.Css + ".row { width: 600px; }");
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        window.WheelNotches(Inside, 1, right: 1);
        Step(host, clock, 32);
        float before = c.Offset.Y;
        Assert.InRange(before, 26, 74);
        clock.Advance(TimeSpan.FromMilliseconds(16));
        window.WheelNotches(Inside, -0.25f);
        Step(host, clock);
        Assert.True(c.Offset.Y < before);
        Settle(host, clock);
        Assert.Equal(before - 25, c.Offset.Y, 3);
        Assert.Equal(100, c.Offset.X, 3);
    }

    [Theory]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(0, 0)]
    [InlineData(8.33, 0)]
    [InlineData(16.67, 0)]
    [InlineData(33, 33)]
    [InlineData(75, 50)]
    [InlineData(100, 0)]
    public void Browser_precise_wheel_only_interpolates_slow_samples(double intervalMs, double durationMs)
    {
        var animation = ScrollPhysics.BrowserPreciseWheelAnimation(intervalMs, double.PositiveInfinity);
        Assert.Equal(TimeSpan.FromMilliseconds(durationMs), animation.Duration);
    }

    [Theory]
    [InlineData(16, 28, 0)]
    [InlineData(28, 5, 0)]
    [InlineData(47, 19, 33)]
    [InlineData(33, 95, 0)]
    public void Browser_precise_wheel_tolerates_dispatch_jitter_and_resets_after_a_pause(double previous, double interval, double ms)
    {
        Assert.Equal(TimeSpan.FromMilliseconds(ms), ScrollPhysics.BrowserPreciseWheelAnimation(interval, previous).Duration);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Precise_input_keeps_a_misclassified_first_wheel_sample_and_the_untouched_axis(bool instant)
    {
        var ctl = new ScrollController { PreciseWheelAnimation = instant ? ScrollAnimation.Instant : null };
        var (host, window, clock) = Create(new ListApp { Controller = ctl }, css: ScrollSupport.Css + ".row { width: 600px; }");
        var connection = new RecordingConnection();
        ctl.NestedConnection = connection;
        window.WheelNotches(Inside, 0.4f, right: 0.5f);
        Step(host, clock);
        window.TrackpadScroll(Inside, 31, 0, ScrollPhase.None);
        window.TrackpadScroll(Inside, 25, 0, ScrollPhase.None);
        Settle(host, clock);
        Assert.Equal(96, ctl.OffsetY, 3);
        Assert.Equal(50, ctl.OffsetX, 3);
        Assert.Equal(31, connection.PostScrollCalls[1].Consumed.Y, 3);
        Assert.Equal(25, connection.PostScrollCalls[2].Consumed.Y, 3);
    }

    static ScrollController LongWheel() => new()
    {
        WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(600), ScrollEasing.Linear),
        PreciseWheelAnimation = ScrollAnimation.Instant,
    };

    [Theory]
    [InlineData(80, 102)]
    [InlineData(120, 22)]
    public void Precise_input_only_inherits_the_wheel_target_within_the_same_gesture(int delayMs, double expected)
    {
        var ctl = LongWheel();
        var (host, window, clock) = Create(new ListApp { Controller = ctl });
        window.WheelNotches(Inside, 1);
        Step(host, clock, delayMs);
        Assert.Equal(100.0 * delayMs / 600, ctl.OffsetY, 3);
        window.TrackpadScroll(Inside, 2, 0, ScrollPhase.None);
        Assert.Equal(expected, ctl.OffsetY, 3);
        Settle(host, clock);
        Assert.Equal(expected, ctl.OffsetY, 3);
    }

    [Fact]
    public void Precise_input_checks_the_last_wheel_sample_on_each_axis()
    {
        var ctl = LongWheel();
        var (host, window, clock) = Create(new ListApp { Controller = ctl }, css: ScrollSupport.Css + ".row { width: 600px; }");
        window.WheelNotches(Inside, 1);
        Step(host, clock, 60);
        window.WheelNotches(Inside, 0, right: 1);
        Step(host, clock, 60);
        window.TrackpadScroll(Inside, 2, 2, ScrollPhase.None);
        Assert.Equal(102, ctl.OffsetX, 3);
        Assert.Equal(22, ctl.OffsetY, 3);
    }

    [Fact]
    public void A_stale_wheel_target_at_the_edge_does_not_block_a_new_precise_gesture()
    {
        var ctl = LongWheel();
        var (host, window, clock) = Create(new ListApp { Controller = ctl });
        double start = ctl.MaxOffsetY - 100;
        ctl.JumpTo(0, start);
        host.RunFrame();
        window.WheelNotches(Inside, 1);
        Step(host, clock, 120);
        Assert.Equal(start + 20, ctl.OffsetY, 3);
        window.TrackpadScroll(Inside, 2, 0, ScrollPhase.None);
        Assert.Equal(start + 22, ctl.OffsetY, 3);
    }

    [Fact]
    public void Precise_input_cancels_a_programmatic_target_instead_of_adding_to_it()
    {
        var ctl = new ScrollController { PreciseWheelAnimation = ScrollAnimation.Instant };
        var (host, window, clock) = Create(new ListApp { Controller = ctl });
        var animation = ctl.ScrollTo(0, 500, new ScrollAnimation(TimeSpan.FromMilliseconds(200), ScrollEasing.Linear));
        Step(host, clock, 20);
        Assert.Equal(50, ctl.OffsetY, 3);
        window.TrackpadScroll(Inside, 12, 0, ScrollPhase.None);
        Settle(host, clock);
        Assert.True(animation.IsCompleted);
        Assert.Equal(62, ctl.OffsetY, 3);
    }

    sealed class CustomDesktopPhysics : DesktopPhysics
    {
        public ScrollAnimation Wheel { get; init; } = ScrollAnimation.DefaultWheel;
        public Func<double, ScrollAnimation>? PreciseFactory { get; init; }
        public List<double> ObservedElapsedMs { get; } = new();
        public int WheelCalls { get; private set; }
        public int PreciseCalls { get; private set; }

        public override ScrollAnimation GetWheelAnimation()
        {
            WheelCalls++;
            return Wheel;
        }

        public override ScrollAnimation GetPreciseWheelAnimation(double elapsedMs)
        {
            PreciseCalls++;
            ObservedElapsedMs.Add(elapsedMs);
            return PreciseFactory is not null ? PreciseFactory(elapsedMs) : base.GetPreciseWheelAnimation(elapsedMs);
        }
    }

    sealed class NullReturningPhysics : DesktopPhysics
    {
        public override ScrollAnimation GetWheelAnimation() => null!;
        public override ScrollAnimation GetPreciseWheelAnimation(double elapsedMs) => null!;
    }

    [Fact]
    public void Default_whole_notch_and_precise_wheel_animations_match_existing_defaults()
    {
        // ScrollPhysics 静态默认值验证
        var physics = new DesktopPhysics();
        var defaultWheel = physics.GetWheelAnimation();
        Assert.Equal(TimeSpan.FromMilliseconds(DesktopPhysics.WheelAnimationMs), defaultWheel.Duration);
        Assert.Equal(ScrollEasing.EaseOut, defaultWheel.Easing);

        Assert.Equal(TimeSpan.FromMilliseconds(16), physics.GetPreciseWheelAnimation(double.PositiveInfinity).Duration);
        Assert.Equal(ScrollEasing.Linear, physics.GetPreciseWheelAnimation(double.PositiveInfinity).Easing);
        Assert.Equal(TimeSpan.FromMilliseconds(16), physics.GetPreciseWheelAnimation(double.NaN).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(16), physics.GetPreciseWheelAnimation(0).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(16), physics.GetPreciseWheelAnimation(-5).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(8), physics.GetPreciseWheelAnimation(4).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(32), physics.GetPreciseWheelAnimation(32).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(50), physics.GetPreciseWheelAnimation(60).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(50), physics.GetPreciseWheelAnimation(80).Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(16), physics.GetPreciseWheelAnimation(81).Duration);

        // 端到端普通滚轮：140 ms 三次缓出（t = 70 ms 时 1 - 0.5^3 = 0.875）
        var (host, window, clock) = Create(new ListApp());
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        window.WheelNotches(Inside, 1);
        Step(host, clock, 70);
        Assert.Equal(87.5, c.OffsetY, 2);
        Step(host, clock, 70);
        Assert.Equal(100, c.OffsetY, 2);
        Assert.False(c.IsScrolling);

        // 端到端无相位精确滚轮：首事件 16 ms 线性，间隔 32 ms 的下一事件为 32 ms 线性
        var (host2, window2, clock2) = Create(new ListApp());
        var c2 = host2.Root.RootElement.ById("scroller").ScrollController;
        window2.TrackpadScroll(Inside, 40, 0, ScrollPhase.None);
        Step(host2, clock2, 8);
        Assert.Equal(20, c2.OffsetY, 2);
        Step(host2, clock2, 24);
        Assert.Equal(40, c2.OffsetY, 2);
        // 距首事件 32 ms：时长应为 32 ms 线性（推进 16 ms 到达一半）
        window2.TrackpadScroll(Inside, 40, 0, ScrollPhase.None);
        Step(host2, clock2, 16);
        Assert.Equal(60, c2.OffsetY, 2);
        Step(host2, clock2, 16);
        Assert.Equal(80, c2.OffsetY, 2);
    }

    [Fact]
    public void ScrollController_WheelAnimation_controls_duration_and_easing_for_vertical_and_horizontal_wheel()
    {
        const string css = ScrollSupport.Css + " .row { width: 600px; }";
        var ctl = new ScrollController
        {
            WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(200), ScrollEasing.Linear),
        };
        var (host, window, clock) = Create(new ListApp { Controller = ctl }, css: css);

        // 200 ms 线性：50 ms -> 25%，100 ms -> 50%，200 ms -> 100%
        window.WheelNotches(Inside, 1);
        Step(host, clock, 50);
        Assert.Equal(25, ctl.OffsetY, 2);
        Step(host, clock, 50);
        Assert.Equal(50, ctl.OffsetY, 2);
        Step(host, clock, 100);
        Assert.Equal(100, ctl.OffsetY, 2);
        Assert.False(ctl.IsScrolling);

        // 切换为 200 ms 缓入缓出：50 ms (s=0.25) -> 4*0.25^3 = 0.0625，100 ms -> 0.5
        ctl.WheelAnimation = new ScrollAnimation { Duration = TimeSpan.FromMilliseconds(200), Easing = ScrollEasing.EaseInOut };
        window.WheelNotches(Inside, 1, modifiers: KeyModifiers.Shift);
        Step(host, clock, 50);
        Assert.Equal(6.25, ctl.OffsetX, 2);
        Step(host, clock, 50);
        Assert.Equal(50, ctl.OffsetX, 2);
        Step(host, clock, 100);
        Assert.Equal(100, ctl.OffsetX, 2);
    }

    [Fact]
    public void ScrollController_PreciseWheelAnimation_controls_phase_less_precise_wheel_duration_and_easing()
    {
        var ctl = new ScrollController
        {
            PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(100), ScrollEasing.EaseOut),
        };
        var (host, window, clock) = Create(new ListApp { Controller = ctl });

        // 100 ms 三次缓出：50 ms 时 1 - 0.5^3 = 0.875 -> 35 px
        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.None);
        Assert.Equal(0, ctl.OffsetY, 3);
        Step(host, clock, 50);
        Assert.Equal(35, ctl.OffsetY, 2);
        Step(host, clock, 50);
        Assert.Equal(40, ctl.OffsetY, 2);

        // 中途叠加：从当前模拟位置向新目标 80 继续按 100 ms 缓出
        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.None);
        Step(host, clock, 50);
        Assert.Equal(75, ctl.OffsetY, 2);
        Settle(host, clock);
        Assert.Equal(80, ctl.OffsetY, 2);
    }

    [Fact]
    public void Custom_DesktopPhysics_subclass_overrides_wheel_and_precise_wheel_animations_and_receives_elapsed_ms()
    {
        var physics = new CustomDesktopPhysics
        {
            Wheel = new ScrollAnimation(TimeSpan.FromMilliseconds(400), ScrollEasing.Linear),
            PreciseFactory = elapsedMs => double.IsPositiveInfinity(elapsedMs)
                ? new ScrollAnimation(TimeSpan.FromMilliseconds(80), ScrollEasing.Linear)
                : new ScrollAnimation(TimeSpan.FromMilliseconds(Math.Clamp(elapsedMs * 2, 20, 120)), ScrollEasing.EaseOut),
        };
        var ctl = new ScrollController { Physics = physics };
        var (host, window, clock) = Create(new ListApp { Controller = ctl });

        // 普通滚轮：400 ms 线性，100 ms -> 25 px
        window.WheelNotches(Inside, 1);
        Assert.Equal(1, physics.WheelCalls);
        Step(host, clock, 100);
        Assert.Equal(25, ctl.OffsetY, 2);
        Settle(host, clock);
        Assert.Equal(100, ctl.OffsetY, 2);

        // 无相位精确滚轮首事件：elapsedMs = +∞ -> 80 ms 线性，20 ms -> +10 px
        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.None);
        Assert.Single(physics.ObservedElapsedMs);
        Assert.True(double.IsPositiveInfinity(physics.ObservedElapsedMs[0]));
        Step(host, clock, 20);
        Assert.Equal(110, ctl.OffsetY, 2);

        // 20 ms 后的第二个事件：elapsedMs = 20 -> 40 ms 缓出，推进 20 ms 时走完 87.5%
        // 事件时刻模拟位置为 110，旧目标 140，新目标 180（增量 70），20 ms 后到达 110 + 70 * 0.875 = 171.25
        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.None);
        Assert.Equal(2, physics.ObservedElapsedMs.Count);
        Assert.Equal(20, physics.ObservedElapsedMs[1], 1);
        Step(host, clock, 20);
        Assert.Equal(171.25, ctl.OffsetY, 2);
        Settle(host, clock);
        Assert.Equal(180, ctl.OffsetY, 2);
    }

    [Fact]
    public void Precedence_is_ScrollController_over_RenderPipeline_over_ScrollPhysics_and_applies_to_overlay_popups()
    {
        var defaultPhysics = new CustomDesktopPhysics
        {
            Wheel = new ScrollAnimation(TimeSpan.FromMilliseconds(400), ScrollEasing.Linear),
            PreciseFactory = _ => new ScrollAnimation(TimeSpan.FromMilliseconds(400), ScrollEasing.Linear),
        };
        var controllerPhysics = new CustomDesktopPhysics
        {
            Wheel = new ScrollAnimation(TimeSpan.FromMilliseconds(300), ScrollEasing.Linear),
            PreciseFactory = _ => new ScrollAnimation(TimeSpan.FromMilliseconds(300), ScrollEasing.Linear),
        };

        var mainCtl = new ScrollController();
        var popupCtl = new ScrollController();
        var app = new Lambda
        {
            Render = () => new Div
            {
                Children =
                [
                    new Div
                    {
                        Id = "main",
                        Style = "position:absolute; left:10px; top:10px; width:120px; height:100px; overflow:auto;",
                        ScrollController = mainCtl,
                        Children = [new Div { Style = "height:1000px;" }],
                    },
                    new Portal
                    {
                        Children =
                        [
                            new Div
                            {
                                Id = "popup-scroller",
                                Style = "position:absolute; left:150px; top:10px; width:120px; height:100px; overflow:auto;",
                                ScrollController = popupCtl,
                                Children = [new Div { Style = "height:1000px;" }],
                            },
                        ],
                    },
                ],
            },
        };

        var (host, window, clock) = Create(app, w: 300, h: 200, css: ":root { background:#fff; }");
        var mainPt = new Point(50, 50);
        var popupPt = new Point(200, 50);

        // 1. 仅配置 DefaultScrollPhysics (400 ms Linear)：主容器与弹层滚动容器均生效
        host.Pipeline.DefaultScrollPhysics = defaultPhysics;
        window.WheelNotches(mainPt, 1);
        Step(host, clock, 100);
        Assert.Equal(25, mainCtl.OffsetY, 2);
        Settle(host, clock);

        window.WheelNotches(popupPt, 1);
        Step(host, clock, 100);
        Assert.Equal(25, popupCtl.OffsetY, 2);
        Settle(host, clock);

        // 2. ScrollController.Physics (300 ms Linear) 优先于 DefaultScrollPhysics (400 ms Linear)
        mainCtl.Physics = controllerPhysics;
        mainCtl.JumpTo(0, 0);
        host.RunFrame();
        window.WheelNotches(mainPt, 1);
        Step(host, clock, 150);
        Assert.Equal(50, mainCtl.OffsetY, 2);
        Settle(host, clock);

        // 3. RenderPipeline.WheelAnimation (200 ms Linear) 优先于 Physics，且作用于主容器和弹层
        host.Pipeline.WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(200), ScrollEasing.Linear);
        mainCtl.JumpTo(0, 0);
        popupCtl.JumpTo(0, 0);
        host.RunFrame();

        window.WheelNotches(mainPt, 1);
        Step(host, clock, 100);
        Assert.Equal(50, mainCtl.OffsetY, 2);
        Settle(host, clock);

        window.WheelNotches(popupPt, 1);
        Step(host, clock, 100);
        Assert.Equal(50, popupCtl.OffsetY, 2);
        Settle(host, clock);

        // 4. ScrollController.WheelAnimation (100 ms Linear) 优先于 RenderPipeline.WheelAnimation (200 ms Linear)
        mainCtl.WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(100), ScrollEasing.Linear);
        mainCtl.JumpTo(0, 0);
        host.RunFrame();
        window.WheelNotches(mainPt, 1);
        Step(host, clock, 50);
        Assert.Equal(50, mainCtl.OffsetY, 2);
        Settle(host, clock);

        // 5. PreciseWheelAnimation 同样的优先级链（ScrollController > RenderPipeline > Physics）
        mainCtl.JumpTo(0, 0);
        popupCtl.JumpTo(0, 0);
        host.RunFrame();

        // DefaultScrollPhysics (400 ms) vs controllerPhysics (300 ms)
        window.TrackpadScroll(popupPt, 100, 0, ScrollPhase.None);
        Step(host, clock, 100);
        Assert.Equal(25, popupCtl.OffsetY, 2);
        Settle(host, clock);

        window.TrackpadScroll(mainPt, 100, 0, ScrollPhase.None);
        Step(host, clock, 150);
        Assert.Equal(50, mainCtl.OffsetY, 2);
        Settle(host, clock);

        // RenderPipeline.PreciseWheelAnimation (200 ms Linear) 覆盖 Physics 并作用于弹层
        host.Pipeline.PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(200), ScrollEasing.Linear);
        mainCtl.JumpTo(0, 0);
        popupCtl.JumpTo(0, 0);
        host.RunFrame();

        window.TrackpadScroll(popupPt, 100, 0, ScrollPhase.None);
        Step(host, clock, 100);
        Assert.Equal(50, popupCtl.OffsetY, 2);
        Settle(host, clock);

        // ScrollController.PreciseWheelAnimation (100 ms Linear) 覆盖 RenderPipeline
        mainCtl.PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(100), ScrollEasing.Linear);
        window.TrackpadScroll(mainPt, 100, 0, ScrollPhase.None);
        Step(host, clock, 50);
        Assert.Equal(50, mainCtl.OffsetY, 2);
        Settle(host, clock);
    }

    [Fact]
    public void Reduced_motion_SmoothScrolling_false_remains_instant_despite_custom_wheel_animations()
    {
        var physics = new CustomDesktopPhysics
        {
            Wheel = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
            PreciseFactory = _ => new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
        };
        var ctl = new ScrollController
        {
            Physics = physics,
            WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
            PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
        };
        var (host, window, _) = Create(new ListApp { Controller = ctl }, smooth: false);
        host.Pipeline.WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut);
        host.Pipeline.PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut);

        // 普通滚轮立即跳到目标
        window.WheelNotches(Inside, 1);
        Assert.Equal(100, ctl.OffsetY, 3);
        Assert.False(ctl.IsScrolling);

        // 无相位精确滚轮直接跟随、不走插值动画
        window.TrackpadScroll(Inside, 35, 0, ScrollPhase.None);
        Assert.Equal(135, ctl.OffsetY, 3);
        Assert.Equal(0, physics.PreciseCalls);
    }

    [Fact]
    public void Phased_trackpad_input_is_unaffected_by_custom_wheel_animations_with_or_without_interpolation()
    {
        var physics = new CustomDesktopPhysics
        {
            Wheel = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
            PreciseFactory = _ => new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
        };
        var ctl = new ScrollController
        {
            Physics = physics,
            WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
            PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
        };

        // 1. InterpolatePreciseWheel == false（macOS / Linux / Headless 默认）：带相位触控板直接跟随
        var (host, window, _) = Create(new ListApp { Controller = ctl });
        host.Pipeline.WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut);
        host.Pipeline.PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut);

        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.Began);
        Assert.Equal(40, ctl.OffsetY, 3);
        window.TrackpadScroll(Inside, 25, 0, ScrollPhase.Changed);
        Assert.Equal(65, ctl.OffsetY, 3);
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        window.TrackpadScroll(Inside, 15, 0, ScrollPhase.None, ScrollPhase.Began);
        Assert.Equal(80, ctl.OffsetY, 3);
        Assert.Equal(0, physics.PreciseCalls);

        // 2. InterpolatePreciseWheel == true（Win32 DirectManipulation）：带相位触控板仍按内置 16 ms 线性插值，不受 500 ms 覆盖影响
        var physics2 = new CustomDesktopPhysics
        {
            PreciseFactory = _ => new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
        };
        var ctl2 = new ScrollController
        {
            Physics = physics2,
            PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut),
        };
        var (host2, window2, clock2) = Create(new ListApp { Controller = ctl2 });
        host2.Pipeline.InterpolatePreciseWheel = true;
        host2.Pipeline.PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(500), ScrollEasing.EaseInOut);

        window2.TrackpadScroll(Inside, 40, 0, ScrollPhase.Began);
        Assert.Equal(0, ctl2.OffsetY, 3);
        // 内置首事件 16 ms 线性：8 ms 时到 20 px，16 ms 时到 40 px（若是 500 ms EaseInOut 则远小于 1 px）
        Step(host2, clock2, 8);
        Assert.Equal(20, ctl2.OffsetY, 2);
        Step(host2, clock2, 8);
        Assert.Equal(40, ctl2.OffsetY, 2);
        Assert.Equal(0, physics2.PreciseCalls);
    }

    [Fact]
    public void Zero_and_negative_durations_and_null_physics_returns_are_handled_safely_without_NaN()
    {
        var ctl = new ScrollController();
        var (host, window, clock) = Create(new ListApp { Controller = ctl });

        // 0 时长普通滚轮：立即跳到目标，无 NaN
        ctl.WheelAnimation = ScrollAnimation.Instant;
        window.WheelNotches(Inside, 1);
        Assert.Equal(100, ctl.OffsetY, 3);
        Assert.False(ctl.IsScrolling);
        Assert.False(double.IsNaN(ctl.OffsetY));

        // 负时长普通滚轮：立即跳到目标，无 NaN
        ctl.WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(-50), ScrollEasing.EaseOut);
        window.WheelNotches(Inside, 1);
        Assert.Equal(200, ctl.OffsetY, 3);
        Assert.False(ctl.IsScrolling);

        // 0 时长无相位精确滚轮：立即跳到目标，无 NaN
        ctl.PreciseWheelAnimation = ScrollAnimation.Instant;
        window.TrackpadScroll(Inside, 30, 0, ScrollPhase.None);
        Assert.Equal(230, ctl.OffsetY, 3);
        Assert.False(double.IsNaN(ctl.OffsetY));
        Settle(host, clock);

        // 负时长无相位精确滚轮：立即跳到目标，无 NaN
        ctl.PreciseWheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(-20), ScrollEasing.Linear);
        window.TrackpadScroll(Inside, 25, 0, ScrollPhase.None);
        Assert.Equal(255, ctl.OffsetY, 3);
        Assert.False(double.IsNaN(ctl.OffsetY));
        Settle(host, clock);

        // 自定义物理误返回 null 时安全回退到默认动画
        ctl.WheelAnimation = null;
        ctl.PreciseWheelAnimation = null;
        ctl.Physics = new NullReturningPhysics();
        window.WheelNotches(Inside, 1);
        Step(host, clock, 70);
        Assert.Equal(255 + 87.5, ctl.OffsetY, 2);
        Settle(host, clock);
        Assert.Equal(355, ctl.OffsetY, 2);

        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.None);
        Step(host, clock, 8);
        Assert.Equal(375, ctl.OffsetY, 2);
        Settle(host, clock);
        Assert.Equal(395, ctl.OffsetY, 2);
    }

    [Fact]
    public void Custom_wheel_animation_does_not_alter_keyboard_scrolling()
    {
        var ctl = new ScrollController { WheelAnimation = ScrollAnimation.Instant };
        var (host, window, clock) = Create(new ListApp { Controller = ctl });
        host.Pipeline.WheelAnimation = ScrollAnimation.Instant;

        host.Root.RootElement.ById("row-0").Focus();
        host.RunFrame();

        window.TypeKey(PhysicalKey.ArrowDown);
        // 键盘方向键仍走 140 ms 平滑动画，不会因 WheelAnimation = Instant 立即跳满 40 px
        Assert.True(ctl.IsScrolling);
        Assert.Equal(0, ctl.OffsetY, 3);
        Step(host, clock, 70);
        Assert.Equal(35, ctl.OffsetY, 2); // 40 * (1 - 0.5^3)
        Settle(host, clock);
        Assert.Equal(40, ctl.OffsetY, 2);
    }
}
