using System;
using System.Collections.Generic;
using AwAUI.Headless;
using AwAUI.Platform;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 原生触控板高级手势（Pinch / Rotate / Swipe / SmartMagnify）与 macOS 触控板越界橡皮筋回弹的端到端测试。
/// </summary>
public partial class TrackpadGestureAndBounceTests
{
    static readonly Point Inside = new(100, 100);

    sealed partial class GestureScene : Component
    {
        public string? TargetStyle { get; set; }
        public Action<PinchEvent>? OnTargetPinch { get; set; }
        public Action<PinchEvent>? OnParentPinch { get; set; }
        public Action<RotateEvent>? OnTargetRotate { get; set; }
        public Action<SwipeEvent>? OnTargetSwipe { get; set; }
        public Action<SmartMagnifyEvent>? OnTargetSmartMagnify { get; set; }

        protected override Node Build() => new Div
        {
            Id = "parent",
            Style = "position: absolute; left: 0; top: 0; width: 300px; height: 240px;",
            OnPinch = OnParentPinch,
            Children =
            [
                new Div
                {
                    Id = "target",
                    Style = "position: absolute; left: 20px; top: 20px; width: 120px; height: 120px;" + (TargetStyle ?? ""),
                    OnPinch = OnTargetPinch,
                    OnRotate = OnTargetRotate,
                    OnSwipe = OnTargetSwipe,
                    OnSmartMagnify = OnTargetSmartMagnify,
                },
            ],
        };
    }

    [Fact]
    public void Trackpad_pinch_dispatches_without_recognizer_latches_target_and_bubbles()
    {
        var targetEvents = new List<PinchEvent>();
        var parentEvents = new List<PinchEvent>();
        var scene = new GestureScene
        {
            OnTargetPinch = e => targetEvents.Add(e),
            OnParentPinch = e => parentEvents.Add(e),
        };
        var (_, window, _) = Create(scene);

        // 在目标内开始捏合，随后光标移出目标区域：仍锁定在初始目标上直到结束
        window.SendGesture(RawGestureEvent.CreatePinch(RawGesturePhase.Began, new Point(60, 60), 1.0f, 0f, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        window.SendGesture(RawGestureEvent.CreatePinch(RawGesturePhase.Changed, new Point(250, 200), 1.35f, 0.35f, KeyModifiers.Meta, TimeSpan.FromMilliseconds(20)));
        window.SendGesture(RawGestureEvent.CreatePinch(RawGesturePhase.Ended, new Point(250, 200), 1.35f, 0f, KeyModifiers.None, TimeSpan.FromMilliseconds(30)));

        Assert.Equal(3, targetEvents.Count);
        Assert.Equal(3, parentEvents.Count);
        Assert.Equal(GesturePhase.Started, targetEvents[0].Phase);
        Assert.Equal(GestureSource.Trackpad, targetEvents[0].Source);
        Assert.Equal(GesturePhase.Changed, targetEvents[1].Phase);
        Assert.Equal(1.35f, targetEvents[1].Scale, 3);
        Assert.Equal(0.35f, targetEvents[1].DeltaScale, 3);
        Assert.Equal(KeyModifiers.Meta, targetEvents[1].Modifiers);
        Assert.Equal(GesturePhase.Ended, targetEvents[2].Phase);
    }

    [Fact]
    public void Trackpad_rotate_and_smart_magnify_dispatch_directly()
    {
        var rotates = new List<RotateEvent>();
        var smarts = new List<SmartMagnifyEvent>();
        var scene = new GestureScene
        {
            OnTargetRotate = e => rotates.Add(e),
            OnTargetSmartMagnify = e => smarts.Add(e),
        };
        var (_, window, _) = Create(scene);

        window.SendGesture(RawGestureEvent.CreateRotate(RawGesturePhase.Began, new Point(60, 60), 12f, 12f, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        window.SendGesture(RawGestureEvent.CreateRotate(RawGesturePhase.Ended, new Point(60, 60), 25f, 13f, KeyModifiers.None, TimeSpan.FromMilliseconds(20)));
        window.SendGesture(RawGestureEvent.CreateSmartMagnify(new Point(65, 65), KeyModifiers.Shift, TimeSpan.FromMilliseconds(30)));

        Assert.Equal(2, rotates.Count);
        Assert.Equal(GesturePhase.Started, rotates[0].Phase);
        Assert.Equal(12f, rotates[0].AngleDegrees, 3);
        Assert.Equal(GestureSource.Trackpad, rotates[0].Source);
        Assert.Equal(GesturePhase.Ended, rotates[1].Phase);
        Assert.Equal(25f, rotates[1].AngleDegrees, 3);

        Assert.Single(smarts);
        Assert.Equal(new Point(65, 65), smarts[0].Focus);
        Assert.Equal(GestureSource.Trackpad, smarts[0].Source);
        Assert.Equal(KeyModifiers.Shift, smarts[0].Modifiers);
    }

    [Fact]
    public void Trackpad_discrete_and_continuous_swipe_resolve_direction_and_respect_cancellation()
    {
        var swipes = new List<SwipeEvent>();
        var scene = new GestureScene { OnTargetSwipe = e => swipes.Add(e) };
        var (_, window, _) = Create(scene);

        // 离散轻扫（macOS swipeWithEvent:）
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.None, new Point(60, 60), 1f, 0f, KeyModifiers.None, TimeSpan.FromMilliseconds(10), fingerCount: 3));
        Assert.Single(swipes);
        Assert.Equal(SwipeDirection.Right, swipes[0].Direction);
        Assert.Equal(GestureSource.Trackpad, swipes[0].Source);
        Assert.Equal(3, swipes[0].FingerCount);

        // 连续轻扫（Wayland zwp_pointer_gesture_swipe_v1）：累积足够位移后在 Ended 派发
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.Began, new Point(60, 60), 0f, 0f, KeyModifiers.None, TimeSpan.FromMilliseconds(100), fingerCount: 3));
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.Changed, new Point(60, 60), -20f, 2f, KeyModifiers.None, TimeSpan.FromMilliseconds(120), fingerCount: 3));
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.Changed, new Point(60, 60), -30f, 3f, KeyModifiers.None, TimeSpan.FromMilliseconds(150), fingerCount: 3));
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.Ended, new Point(60, 60), 0f, 0f, KeyModifiers.None, TimeSpan.FromMilliseconds(160), fingerCount: 3));
        Assert.Equal(2, swipes.Count);
        Assert.Equal(SwipeDirection.Left, swipes[1].Direction);
        Assert.Equal(-50f, swipes[1].Distance.X, 2);

        // 取消的连续轻扫不派发 SwipeEvent
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.Began, new Point(60, 60), 0f, 0f, KeyModifiers.None, TimeSpan.FromMilliseconds(200), fingerCount: 3));
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.Changed, new Point(60, 60), 0f, -60f, KeyModifiers.None, TimeSpan.FromMilliseconds(220), fingerCount: 3));
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.Cancelled, new Point(60, 60), 0f, 0f, KeyModifiers.None, TimeSpan.FromMilliseconds(230), fingerCount: 3));
        Assert.Equal(2, swipes.Count);
    }

    [Fact]
    public void Touch_action_none_and_modal_block_suppress_trackpad_gestures()
    {
        int count = 0;
        var scene = new GestureScene
        {
            TargetStyle = "touch-action: none;",
            OnTargetPinch = _ => count++,
            OnTargetRotate = _ => count++,
            OnTargetSwipe = _ => count++,
            OnTargetSmartMagnify = _ => count++,
        };
        var (host, window, _) = Create(scene);

        window.SendGesture(RawGestureEvent.CreatePinch(RawGesturePhase.Began, new Point(60, 60), 1.2f, 0.2f, KeyModifiers.None, TimeSpan.Zero));
        window.SendGesture(RawGestureEvent.CreateRotate(RawGesturePhase.Began, new Point(60, 60), 10f, 10f, KeyModifiers.None, TimeSpan.Zero));
        window.SendGesture(RawGestureEvent.CreateSwipe(RawGesturePhase.None, new Point(60, 60), 1f, 0f, KeyModifiers.None, TimeSpan.Zero));
        window.SendGesture(RawGestureEvent.CreateSmartMagnify(new Point(60, 60), KeyModifiers.None, TimeSpan.Zero));
        Assert.Equal(0, count);

        // 非 touch-action: none 但处于模态阻塞时同样拦截
        int modalCount = 0;
        var (modalHost, modalWindow, _) = Create(new GestureScene { OnTargetSmartMagnify = _ => modalCount++ });
        modalHost.IsModalBlocked = true;
        modalWindow.SendGesture(RawGestureEvent.CreateSmartMagnify(new Point(60, 60), KeyModifiers.None, TimeSpan.Zero));
        Assert.Equal(0, modalCount);
        _ = host;
    }

    [Fact]
    public void Trackpad_bounce_overscrolls_with_damping_and_springs_back_on_release()
    {
        var platform = new HeadlessPlatform();
        var host = CreateHost(platform, new ListApp());
        var window = (HeadlessWindow)host.Window;
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        host.Pipeline.TrackpadBounceEnabled = true;
        host.RunFrame();

        var c = host.Root.RootElement.ById("scroller").ScrollController;
        Assert.Equal(0, c.Offset.Y);

        // 在顶部向上拉（platform deltaY > 0 => offset 减小至负值，进入橡皮筋越界）
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 20, WheelDeltaMode.Pixel, true,
            ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 60, WheelDeltaMode.Pixel, true,
            ScrollPhase.Changed, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(26)));
        host.RunFrame();

        // 已越界（y < 0），且受橡皮筋阻尼限制（幅度严格小于原始 80px）
        Assert.True(c.Offset.Y < -10f, $"Expected negative overscroll, got {c.Offset.Y}");
        Assert.True(c.Offset.Y > -80f, $"Expected damped overscroll, got {c.Offset.Y}");

        // 手指抬起：立刻启动弹簧回弹并最终归零
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 0, WheelDeltaMode.Pixel, true,
            ScrollPhase.Ended, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(42)));
        Assert.True(c.IsScrolling);
        Settle(host, clock);
        Assert.Equal(0, c.Offset.Y, 2);
        Assert.False(c.IsScrolling);
    }

    [Fact]
    public void Trackpad_bounce_respects_overscroll_behavior_none_and_mouse_wheel_never_bounces()
    {
        var (host, window, clock) = Create(new ListApp());
        host.Pipeline.TrackpadBounceEnabled = true;
        var c = host.Root.RootElement.ById("scroller").ScrollController;

        // 普通分格滚轮（ScrollPhase.None）绝不越界回弹
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 100, WheelDeltaMode.Line, false,
            ScrollPhase.None, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        Step(host, clock);
        Assert.Equal(0, c.Offset.Y);

        // overscroll-behavior: none 禁止触控板越界
        c.OverscrollBehaviorY = OverscrollBehavior.None;
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 50, WheelDeltaMode.Pixel, true,
            ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(30)));
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 50, WheelDeltaMode.Pixel, true,
            ScrollPhase.Changed, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(46)));
        host.RunFrame();
        Assert.Equal(0, c.Offset.Y);
    }

    [Fact]
    public void Trackpad_bounce_momentum_overscroll_springs_back_and_maybegin_does_not_strand_offset()
    {
        var (host, window, clock) = Create(new ListApp());
        host.Pipeline.TrackpadBounceEnabled = true;
        var c = host.Root.RootElement.ById("scroller").ScrollController;

        // 惯性冲过顶部边界，然后惯性结束
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 10, WheelDeltaMode.Pixel, true,
            ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 0, WheelDeltaMode.Pixel, true,
            ScrollPhase.Ended, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(20)));
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 40, WheelDeltaMode.Pixel, true,
            ScrollPhase.None, ScrollPhase.Began, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(30)));
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 40, WheelDeltaMode.Pixel, true,
            ScrollPhase.None, ScrollPhase.Changed, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(46)));
        host.RunFrame();
        Assert.True(c.Offset.Y < 0f);

        // 惯性结束启动回弹
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 0, WheelDeltaMode.Pixel, true,
            ScrollPhase.None, ScrollPhase.Ended, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(62)));
        Step(host, clock);

        // 回弹中途手指放上（MayBegin）暂停动画但随后未拖动直接松开：兜底仍须弹回 0，不能卡在负数
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 0, WheelDeltaMode.Pixel, true,
            ScrollPhase.MayBegin, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(78)));
        Settle(host, clock);
        Assert.Equal(0, c.Offset.Y, 2);
    }

    [Fact]
    public void Trackpad_bounce_bottom_overscroll_springs_back_and_disabled_bounce_clamps()
    {
        var (host, window, clock) = Create(new ListApp());
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        float max = c.MaxOffset.Y;

        // 默认 TrackpadBounceEnabled = false：底部越界拖动直接钳制
        c.JumpTo(new Point(0, max));
        host.RunFrame();
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, -60, WheelDeltaMode.Pixel, true,
            ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        host.RunFrame();
        Assert.Equal(max, c.Offset.Y, 2);

        // 开启回弹：在底部继续向下滚（platform deltaY < 0 => offset > max）进入橡皮筋越界，松手弹回 max
        host.Pipeline.TrackpadBounceEnabled = true;
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, -30, WheelDeltaMode.Pixel, true,
            ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(30)));
        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, -60, WheelDeltaMode.Pixel, true,
            ScrollPhase.Changed, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(46)));
        host.RunFrame();
        Assert.True(c.Offset.Y > max + 10f, $"Expected bottom overscroll > {max + 10f}, got {c.Offset.Y}");
        Assert.True(c.Offset.Y < max + 90f, $"Expected damped bottom overscroll, got {c.Offset.Y}");

        window.SendPointer(RawPointerEvent.CreateWheel(Inside, 0, 0, WheelDeltaMode.Pixel, true,
            ScrollPhase.Ended, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(62)));
        Settle(host, clock);
        Assert.Equal(max, c.Offset.Y, 2);
    }

    [Fact]
    public void Trackpad_bounce_chains_to_outer_scroller_before_bouncing_when_overscroll_behavior_is_auto()
    {
        var (host, window, _) = Create(new ListApp { Nested = true });
        host.Pipeline.TrackpadBounceEnabled = true;
        var root = host.Root.RootElement;
        var outer = root.ById("scroller").ScrollController;
        var inner = root.ById("inner").ScrollController;
        inner.JumpTo(new Point(0, inner.MaxOffset.Y));
        host.RunFrame();
        var over = root.ById("inner").BoundingRect.Center;

        // 内层已到底部且 overscroll-behavior: auto，外层仍可向下滚：应先滚动外层而非内层越界
        window.SendPointer(RawPointerEvent.CreateWheel(over, 0, -50, WheelDeltaMode.Pixel, true,
            ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        host.RunFrame();
        Assert.Equal(inner.MaxOffset.Y, inner.Offset.Y, 2);
        Assert.Equal(50, outer.Offset.Y, 2);
    }
}
