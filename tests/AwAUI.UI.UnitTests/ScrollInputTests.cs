using AwAUI.Headless;
using AwAUI.Platform;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

/// <summary>滚轮、触控板、键盘、焦点、滚动条与触摸拖动的端到端行为（design/21「滚轮、触控板、键盘」「嵌套滚动」）。</summary>
public class ScrollInputTests
{
    static readonly Point Inside = new(100, 100);

    [Fact]
    public void Wheel_animates_smoothly_accumulates_and_reports_scroll_once_per_frame_then_scroll_end()
    {
        var events = new List<Point>();
        var app = new ListApp { OnScrolled = e => events.Add(e.Offset) };
        var (host, window, clock) = Create(app);
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        int ends = 0;
        c.ScrollEnd += () => ends++;
        window.WheelNotches(Inside, 1);
        Assert.True(c.IsScrolling);
        Step(host, clock);
        float first = c.Offset.Y;
        Assert.InRange(first, 1, 99);
        // 动画中的第二格叠加到目标上：共 200
        window.WheelNotches(Inside, 1);
        Settle(host, clock);
        Assert.Equal(200, c.Offset.Y, 3);
        Assert.False(c.IsScrolling);
        Assert.Equal(1, ends);
        Assert.Equal(200, events[events.Count - 1].Y, 3);
        // 每帧最多一次
        Assert.True(events.Count <= 20, events.Count.ToString());
        for (int i = 1; i < events.Count; i++) Assert.True(events[i].Y > events[i - 1].Y);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Wheel_chains_from_the_inner_scroller_to_the_outer_one_unless_overscroll_behavior_contains_it()
    {
        var app = new ListApp { Nested = true };
        var (host, window, clock) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var outer = root.ById("scroller").ScrollController;
        var inner = root.ById("inner").ScrollController;
        var over = root.ById("inner").BoundingRect.Center;
        Assert.Equal(250 - 80, inner.MaxOffset.Y, 0.5f);
        window.WheelNotches(over, 1);
        host.RunFrame();
        Assert.Equal(100, inner.Offset.Y);
        Assert.Equal(0, outer.Offset.Y);
        window.WheelNotches(over, 1);
        host.RunFrame();
        Assert.Equal(170, inner.Offset.Y);
        Assert.Equal(0, outer.Offset.Y);
        // 内层滚到头：交给外层
        window.WheelNotches(over, 1);
        host.RunFrame();
        Assert.Equal(170, inner.Offset.Y);
        Assert.Equal(100, outer.Offset.Y);
        // 向上滚：指针下现在是普通行，外层先滚
        window.WheelNotches(new Point(100, 60), -1);
        host.RunFrame();
        Assert.Equal(0, outer.Offset.Y);
        Assert.Equal(170, inner.Offset.Y);

        // overscroll-behavior: contain —— 内层滚到头也不传给外层
        inner.OverscrollBehaviorY = OverscrollBehavior.Contain;
        over = root.ById("inner").BoundingRect.Center;
        window.WheelNotches(over, 1);
        host.RunFrame();
        Assert.Equal(0, outer.Offset.Y);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Shift_wheel_scrolls_horizontally_and_horizontal_wheel_does_not_scroll_a_vertical_only_scroller()
    {
        const string css = ScrollSupport.Css + ".row { width: 600px; }";
        var (host, window, _) = Create(new ListApp(), css: css, smooth: false);
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        Assert.Equal(600 - 196, c.MaxOffset.X, 0.5f);
        window.WheelNotches(Inside, 1, modifiers: KeyModifiers.Shift);
        host.RunFrame();
        Assert.Equal(new Point(100, 0), c.Offset);
        window.WheelNotches(Inside, 0, right: -1);
        host.RunFrame();
        Assert.Equal(new Point(0, 0), c.Offset);

        var (host2, window2, _) = Create(new ListApp(), smooth: false);
        var c2 = host2.Root.RootElement.ById("scroller").ScrollController;
        window2.WheelNotches(Inside, 0, right: 1);
        host2.RunFrame();
        Assert.Equal(new Point(0, 0), c2.Offset);
    }

    [Fact]
    public void Trackpad_gesture_follows_deltas_directly_stays_latched_and_ends_after_momentum()
    {
        var app = new ListApp { Nested = true };
        var (host, window, clock) = Create(app);
        // 直接跟随是 SmoothScrolling = false 的显式路径；默认路径由下面的帧间插值用例覆盖。
        host.Pipeline.SmoothScrolling = false;
        var root = host.Root.RootElement;
        var outer = root.ById("scroller").ScrollController;
        var inner = root.ById("inner").ScrollController;
        var over = root.ById("inner").BoundingRect.Center;
        int ends = 0;
        inner.ScrollEnd += () => ends++;
        window.TrackpadScroll(over, 0, 0, ScrollPhase.MayBegin);
        window.TrackpadScroll(over, 30, 0, ScrollPhase.Began);
        host.RunFrame();
        // 直接跟随：没有平滑
        Assert.Equal(30, inner.Offset.Y);
        Assert.True(inner.IsScrolling);
        for (int i = 0; i < 10; i++)
        {
            window.TrackpadScroll(over, 30, 0, ScrollPhase.Changed);
            Step(host, clock, 8);
        }
        // 锁定在内层：滚到头之后的增量不传给外层
        Assert.Equal(170, inner.Offset.Y);
        Assert.Equal(0, outer.Offset.Y);
        window.TrackpadScroll(over, 0, 0, ScrollPhase.Ended);
        Step(host, clock, 8);
        window.TrackpadScroll(over, -10, 0, ScrollPhase.None, ScrollPhase.Began);
        Step(host, clock, 8);
        Assert.Equal(160, inner.Offset.Y);
        window.TrackpadScroll(over, -5, 0, ScrollPhase.None, ScrollPhase.Changed);
        Step(host, clock, 8);
        Assert.Equal(155, inner.Offset.Y);
        Assert.Equal(0, ends);
        window.TrackpadScroll(over, 0, 0, ScrollPhase.None, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.False(inner.IsScrolling);
        Assert.Equal(1, ends);
        Assert.Equal(155, inner.Offset.Y);
        // 惯性结束后解除锁定：新的手势从指针处重新选择
        window.TrackpadScroll(new Point(100, 170), 40, 0, ScrollPhase.Began);
        host.RunFrame();
        Assert.Equal(40, outer.Offset.Y);
    }

    [Fact]
    public void Phase_less_precise_wheel_interpolates_between_frames_and_accumulates()
    {
        var (host, window, clock) = Create(new ListApp());
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        int ends = 0;
        c.ScrollEnd += () => ends++;

        window.TrackpadScroll(Inside, 30, 0, ScrollPhase.None);
        Assert.True(c.IsScrolling);
        // 输入不再同步把 offset 跳满：本帧先记录目标，下一帧开始推进。
        Assert.Equal(0, c.Offset.Y);
        Step(host, clock, 4);
        double first = c.Offset.Y;
        Assert.InRange(first, 0.1, 29.9);
        Step(host, clock, 4);
        double second = c.Offset.Y;
        Assert.True(second > first);
        Assert.InRange(second, first + 0.1, 29.9);
        Step(host, clock, 8);
        Assert.Equal(30, c.Offset.Y, 3);

        // 第二段增量叠加到第一个 target 上，从事件时间点的逻辑位置继续追赶，不会跳帧或丢距离。
        window.TrackpadScroll(Inside, 30, 0, ScrollPhase.None);
        Step(host, clock, 4);
        Assert.InRange(c.Offset.Y, 30.1, 59.9);
        Settle(host, clock);
        Assert.Equal(60, c.Offset.Y, 3);
        Assert.False(c.IsScrolling);
        Assert.Equal(1, ends);
    }

    [Fact]
    public void Phase_less_precise_wheel_keeps_the_other_axis_moving_on_diagonal_input()
    {
        const string css = ScrollSupport.Css + " .row { width: 600px; }";
        var (host, window, clock) = Create(new ListApp(), css: css);
        var c = host.Root.RootElement.ById("scroller").ScrollController;

        window.TrackpadScroll(Inside, 0, 30, ScrollPhase.None);
        Step(host, clock, 4);
        double x = c.OffsetX;
        Assert.InRange(x, 0.1, 29.9);

        window.TrackpadScroll(Inside, 30, 0, ScrollPhase.None);
        Step(host, clock, 4);
        Assert.True(c.OffsetX > x);
        Assert.InRange(c.OffsetY, 0.1, 29.9);

        Settle(host, clock);
        Assert.Equal(30, c.OffsetX, 3);
        Assert.Equal(30, c.OffsetY, 3);
    }

    [Fact]
    public void Phase_less_precise_wheel_stream_has_no_stalled_frame_after_start()
    {
        var (host, window, clock) = Create(new ListApp());
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        var samples = new List<double>();

        // 8 个事件、每 32ms 一个；渲染每 16ms 一帧。稳定后每帧应推进半个事件的增量。
        for (int i = 0; i < 8; i++)
        {
            window.TrackpadScroll(Inside, 30, 0, ScrollPhase.None);
            Step(host, clock, 16);
            samples.Add(c.Offset.Y);
            Step(host, clock, 16);
            samples.Add(c.Offset.Y);
        }
        Settle(host, clock);
        Assert.Equal(240, c.Offset.Y, 3);

        // 第一个事件没有历史间隔，允许起步阶段停一帧；之后每帧都必须继续推进。
        for (int i = 2; i < samples.Count; i++)
        {
            Assert.True(samples[i] > samples[i - 1]);
            Assert.InRange(samples[i] - samples[i - 1], 0.1, 20);
        }
    }

    [Fact]
    public void Trackpad_zero_delta_ended_wakes_the_frame_loop()
    {
        var (host, window, clock) = Create(new ListApp());
        host.Pipeline.InterpolatePreciseWheel = true;
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        int ends = 0;
        c.ScrollEnd += () => ends++;

        window.TrackpadScroll(Inside, 100, 0, ScrollPhase.Began);
        // 让插值追完，帧循环随之休眠（此时再没有待处理动画）。
        Settle(host, clock);
        Assert.Equal(100, c.Offset.Y, 1);
        ends = 0;

        // 手指停顿后抬手：Ended 的增量是 0，仍必须唤醒帧循环并按截止时间收尾 ScrollEnd。
        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        Assert.True(host.Pipeline.NeedsAnimationFrame, "zero-delta Ended must request a frame");
        Step(host, clock, 120);
        Assert.Equal(1, ends);
    }

    [Fact]
    public void Trackpad_phased_low_frequency_events_interpolate_between_frames()
    {
        var (host, window, clock) = Create(new ListApp());
        // 模拟 DirectManipulation 平台：低频率输入需要帧间插值。
        host.Pipeline.InterpolatePreciseWheel = true;
        var c = host.Root.RootElement.ById("scroller").ScrollController;

        // DirectManipulation 在 Windows 上可能每 30–50ms 才给一次较大的增量；按帧插值而不是一帧跳满。
        window.TrackpadScroll(Inside, 100, 0, ScrollPhase.Began);
        Assert.True(c.IsScrolling);
        Assert.Equal(0, c.Offset.Y);
        Step(host, clock, 8);
        Assert.InRange(c.Offset.Y, 0.1, 99.9);

        window.TrackpadScroll(Inside, 100, 0, ScrollPhase.Changed);
        Step(host, clock, 4);
        Assert.InRange(c.Offset.Y, 50.1, 199.9);

        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.Equal(200, c.Offset.Y, 3);
    }

    [Fact]
    public void Trackpad_phased_reverse_input_discards_pending_forward_target_immediately()
    {
        var (host, window, clock) = Create(new ListApp());
        // 模拟 DirectManipulation 平台：低频率输入需要帧间插值。
        host.Pipeline.InterpolatePreciseWheel = true;
        var c = host.Root.RootElement.ById("scroller").ScrollController;

        window.TrackpadScroll(Inside, 100, 0, ScrollPhase.Began);
        Step(host, clock, 4);
        double beforeReverse = c.Offset.Y;
        Assert.InRange(beforeReverse, 1, 99);

        window.TrackpadScroll(Inside, -30, 0, ScrollPhase.Changed);
        Step(host, clock, 4);
        Assert.True(c.Offset.Y < beforeReverse);
        Assert.InRange(c.Offset.Y, 0, beforeReverse - 0.1);

        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended);
        Settle(host, clock);
        Assert.Equal(0, c.Offset.Y, 3);
    }

    [Fact]
    public void Trackpad_phased_bounce_interpolates_overscroll_and_springs_back()
    {
        var (host, window, clock) = Create(new ListApp());
        host.Pipeline.TrackpadBounceEnabled = true;
        host.Pipeline.InterpolatePreciseWheel = true;
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        double max = c.MaxOffset.Y;
        c.JumpTo(0, max - 10);
        host.RunFrame();

        window.TrackpadScroll(Inside, 20, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock, 8);
        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.Changed, device: PointerType.Touch);
        Step(host, clock, 8);
        Assert.InRange(c.Offset.Y - max, 8, 10);
        double overscroll = c.Offset.Y;

        window.TrackpadScroll(Inside, 0, 0, ScrollPhase.Ended, device: PointerType.Touch);
        // 平台随后发来的 momentum 不能把已经开始的回弹打断或推迟。
        window.TrackpadScroll(Inside, 80, 0, ScrollPhase.None, ScrollPhase.Began, device: PointerType.Touch);
        window.TrackpadScroll(Inside, 80, 0, ScrollPhase.None, ScrollPhase.Changed, device: PointerType.Touch);
        // 越界抬手必须立即开始回位，不能等 100ms 的 momentum 交接窗口。
        Step(host, clock, 16);
        Step(host, clock, 16);
        Assert.True(c.Offset.Y < overscroll);
        Settle(host, clock);
        Assert.Equal(max, c.Offset.Y, 1);
    }

    [Fact]
    public void Trackpad_missing_end_event_bounces_after_inactivity_and_changed_input_takes_over()
    {
        var (host, window, clock) = Create(new ListApp());
        host.Pipeline.TrackpadBounceEnabled = true;
        host.Pipeline.InterpolatePreciseWheel = true;
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        double max = c.MaxOffset.Y;
        c.JumpTo(0, max - 10);
        host.RunFrame();

        window.TrackpadScroll(Inside, 20, 0, ScrollPhase.Began, device: PointerType.Touch);
        Step(host, clock, 8);
        window.TrackpadScroll(Inside, 40, 0, ScrollPhase.Changed, device: PointerType.Touch);
        Step(host, clock, 8);
        double overscroll = c.Offset.Y;
        Assert.InRange(overscroll - max, 8, 10);

        // 没有 Ended：50ms 无输入后必须自动回弹。
        Step(host, clock, 60);
        Step(host, clock, 40);
        Assert.True(c.Offset.Y < overscroll);
        Settle(host, clock);
        Assert.Equal(max, c.Offset.Y, 1);

        // 回弹完成后，即使平台没发 Began，Changed 的新手指输入也不能被旧状态吞掉。
        window.TrackpadScroll(Inside, -20, 0, ScrollPhase.Changed, device: PointerType.Touch);
        Step(host, clock, 16);
        Assert.True(c.Offset.Y < max - 1);
    }

    [Fact]
    public void Wheel_event_reaches_elements_and_prevent_default_cancels_scrolling()
    {
        var seen = new List<float>();
        bool prevent = true;
        var app = new ListApp { OnScrollerWheel = e => { seen.Add(e.DeltaY); if (prevent) e.PreventDefault(); } };
        var (host, window, _) = Create(app, smooth: false);
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        window.WheelNotches(Inside, 1);
        host.RunFrame();
        Assert.Equal(new[] { 100f }, seen); // DOM 约定：正值向下
        Assert.Equal(0, c.Offset.Y);
        prevent = false;
        window.WheelNotches(Inside, 1);
        host.RunFrame();
        Assert.Equal(100, c.Offset.Y);
    }

    [Fact]
    public void Keyboard_scrolls_the_focused_elements_scroller_when_the_key_is_not_consumed()
    {
        var app = new ListApp();
        var (host, window, clock) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var c = root.ById("scroller").ScrollController;
        // 点击一行（指针聚焦不滚动）
        var row1 = root.ById("row-1").BoundingRect.Center;
        Pointer(window, RawPointerEventType.Down, row1, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, row1, changed: PointerButtons.Left);
        host.RunFrame();
        Assert.Equal("row-1", host.Root.FocusManager.FocusedElement?.Id);
        Assert.Equal(0, c.Offset.Y);
        window.TypeKey(PhysicalKey.ArrowDown);
        host.RunFrame();
        Assert.Equal(40, c.Offset.Y);
        window.TypeKey(PhysicalKey.PageDown);
        host.RunFrame();
        Assert.Equal(40 + 146 * 0.875f, c.Offset.Y, 2);
        window.TypeKey(PhysicalKey.End);
        host.RunFrame();
        Assert.Equal(c.MaxOffset.Y, c.Offset.Y);
        window.TypeKey(PhysicalKey.Space, KeyModifiers.Shift);
        host.RunFrame();
        Assert.Equal(c.MaxOffset.Y - 146 * 0.875f, c.Offset.Y, 2);
        window.TypeKey(PhysicalKey.Home);
        host.RunFrame();
        Assert.Equal(0, c.Offset.Y);
        window.TypeKey(PhysicalKey.Space);
        host.RunFrame();
        Assert.Equal(146 * 0.875f, c.Offset.Y, 2);
    }

    [Fact]
    public void Keydown_handler_preventing_default_and_inputs_keep_their_keys()
    {
        bool prevent = false;
        var app = new Lambda
        {
            Render = () => new Div
            {
                Id = "scroller", Class = "scroller",
                OnKeyDown = e => { if (prevent) e.PreventDefault(); },
                Children = [new Input { Id = "field" }, new Div { Id = "row-0", Class = "row", TabIndex = 0 }, .. Enumerable.Range(1, 20).Select(i => (Node)new Div { Class = "row" })],
            },
        };
        var (host, window, _) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var c = root.ById("scroller").ScrollController;
        root.ById("field").Focus();
        host.RunFrame();
        window.TypeKey(PhysicalKey.End);
        window.TypeKey(PhysicalKey.Space);
        host.RunFrame();
        Assert.Equal(0, c.Offset.Y);
        root.ById("row-0").Focus();
        prevent = true;
        window.TypeKey(PhysicalKey.ArrowDown);
        host.RunFrame();
        Assert.Equal(0, c.Offset.Y);
        prevent = false;
        window.TypeKey(PhysicalKey.ArrowDown);
        host.RunFrame();
        Assert.Equal(40, c.Offset.Y);
    }

    [Fact]
    public void Focus_navigation_scrolls_the_focused_element_into_view()
    {
        var app = new ListApp { Rows = 30 };
        var (host, window, clock) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var c = root.ById("scroller").ScrollController;
        var vp = root.ById("scroller").BoundingRect;
        for (int i = 0; i < 8; i++) window.TypeKey(PhysicalKey.Tab);
        host.RunFrame();
        Assert.Equal("row-7", host.Root.FocusManager.FocusedElement?.Id);
        var r = root.ById("row-7").BoundingRect;
        // 最小滚动量：行的下边缘贴着视口下边缘（内边距盒 = 边框盒内缩 2）
        Assert.Equal(vp.Bottom - 2, r.Bottom, 0.5f);
        Assert.Equal(8 * 30 - 146, c.Offset.Y, 0.5f);
        // 程序聚焦一个上方的行：滚回去，行的上边缘贴着视口上边缘
        root.ById("row-1").Focus();
        host.RunFrame();
        Assert.Equal(vp.Top + 2, root.ById("row-1").BoundingRect.Top, 0.5f);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void ScrollTo_animates_and_completes_its_task_and_jump_interrupts_it()
    {
        var ctl = new ScrollController();
        var app = new ListApp { Controller = ctl };
        var (host, window, clock) = Create(app);
        Assert.Same(ctl, host.Root.RootElement.ById("scroller").ScrollController);
        var task = ctl.ScrollTo(new Point(0, 600));
        Assert.False(task.IsCompleted);
        Step(host, clock, 150);
        Assert.InRange(ctl.Offset.Y, 100, 500); // 缓入缓出的中点附近
        Settle(host, clock);
        Assert.True(task.IsCompleted);
        Assert.Equal(600, ctl.Offset.Y);
        // 超出范围的目标被钳制
        var t2 = ctl.ScrollTo(new Point(0, 99999), new ScrollAnimation { Duration = TimeSpan.FromMilliseconds(100), Easing = ScrollEasing.Linear });
        Step(host, clock, 50);
        Assert.Equal(600 + (ctl.MaxOffset.Y - 600) / 2, ctl.Offset.Y, 1);
        ctl.JumpTo(new Point(0, 10));
        Assert.True(t2.IsCompleted);
        host.RunFrame();
        Assert.Equal(10, ctl.Offset.Y);
        Assert.Equal(32 - 10, host.Root.RootElement.ById("row-0").BoundingRect.Y, 0.5f);
        Assert.True(ctl.ScrollTo(new Point(0, 10)).IsCompleted);
    }

    [Fact]
    public void ScrollIntoView_aligns_the_element_after_layout()
    {
        var ctl = new ScrollController();
        var (host, window, clock) = Create(new ListApp { Controller = ctl });
        var root = host.Root.RootElement;
        var vp = root.ById("scroller").BoundingRect;
        var t = ctl.ScrollIntoView(root.ById("row-20"));
        int frames = Settle(host, clock);
        Assert.True(t.IsCompleted, $"{t.Status} {ctl} frames {frames}");
        Assert.Equal(vp.Bottom - 2, root.ById("row-20").BoundingRect.Bottom, 0.5f);
        ctl.ScrollIntoView(root.ById("row-10"), ScrollAlignment.Start);
        Settle(host, clock);
        Assert.Equal(vp.Top + 2, root.ById("row-10").BoundingRect.Top, 0.5f);
        ctl.ScrollIntoView(root.ById("row-10"), ScrollAlignment.Center);
        Settle(host, clock);
        Assert.Equal(vp.Center.Y, root.ById("row-10").BoundingRect.Center.Y, 0.5f);
        // 不是后代：立即完成
        Assert.True(ctl.ScrollIntoView(root).IsCompleted);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Classic_scrollbar_thumb_drag_and_track_click_scroll_the_content()
    {
        var platform = new HeadlessPlatform { DefaultScrollbarStyle = ScrollbarStyle.Classic };
        var host = CreateHost(platform, new ListApp());
        host.Root.Clock = new ManualUIClock();
        host.Pipeline.SmoothScrolling = false;
        Assert.Equal(ScrollbarStyle.Classic, host.Pipeline.ScrollbarStyle);
        host.RunFrame();
        var window = (HeadlessWindow)host.Window;
        var root = host.Root.RootElement;
        var scroller = root.ById("scroller");
        var c = scroller.ScrollController;
        var b = scroller.BoundingRect;
        // 纵向轨道：内边距盒右侧 12 像素；滑块长度 = 146 · 146 / 1200
        float trackX = b.Right - 2 - 6;
        float thumbLen = Math.Max(20, 146f * 146 / 1200);
        var thumbCenter = new Point(trackX, b.Top + 2 + thumbLen / 2);
        Assert.Same(scroller, host.Pipeline.HitTest(thumbCenter));
        // 经典滚动条常驻：轨道像素是浅灰（不是行的背景色）
        var px = window.Framebuffer!.GetPixel((int)trackX, (int)(b.Top + 140));
        Assert.Equal(Color.FromRgb(0xF1, 0xF1, 0xF1), px);
        int clicks = 0;
        Pointer(window, RawPointerEventType.Down, thumbCenter, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Assert.True(c.IsScrolling);
        Pointer(window, RawPointerEventType.Move, thumbCenter + new Point(0, 40), buttons: PointerButtons.Left);
        host.RunFrame();
        float expected = 40 * c.MaxOffset.Y / (146 - thumbLen);
        Assert.Equal(expected, c.Offset.Y, 1);
        // 拖到轨道之外：钳制
        Pointer(window, RawPointerEventType.Move, thumbCenter + new Point(30, 500), buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, thumbCenter + new Point(30, 500), changed: PointerButtons.Left);
        host.RunFrame();
        Assert.Equal(c.MaxOffset.Y, c.Offset.Y);
        Assert.False(c.IsScrolling);
        Assert.Equal(0, clicks);
        // 点击滑块上方的轨道：向上翻一页
        Pointer(window, RawPointerEventType.Down, new Point(trackX, b.Top + 10), changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, new Point(trackX, b.Top + 10), changed: PointerButtons.Left);
        host.RunFrame();
        Assert.Equal(c.MaxOffset.Y - 146 * 0.875f, c.Offset.Y, 1);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Overlay_scrollbar_appears_while_scrolling_and_fades_out()
    {
        var (host, window, clock) = Create(new ListApp(), smooth: false);
        var b = host.Root.RootElement.ById("scroller").BoundingRect;
        var probe = new Point(b.Right - 2 - 4, b.Top + 2 + 20);
        var before = window.Framebuffer!.GetPixel((int)probe.X, (int)probe.Y);
        // 覆盖式滚动条隐藏时不参与命中
        Assert.Equal("row-0", host.Pipeline.HitTest(probe)?.Id);
        window.WheelNotches(Inside, 0.3f);
        host.RunFrame();
        var during = window.Framebuffer!.GetPixel((int)probe.X, (int)probe.Y);
        Assert.NotEqual(before, during);
        Assert.Equal("scroller", host.Pipeline.HitTest(probe)?.Id);
        Assert.Equal(FullRaster(host), Pixels(window));
        // 1 秒后开始淡出，0.3 秒淡完
        for (int i = 0; i < 100; i++) Step(host, clock, 20);
        Assert.False(host.Pipeline.NeedsAnimationFrame);
        var after = window.Framebuffer!.GetPixel((int)probe.X, (int)probe.Y);
        Assert.NotEqual(during, after);
        Assert.Equal("row-1", host.Pipeline.HitTest(probe)?.Id);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Touch_drag_scrolls_cancels_the_click_and_flings()
    {
        int clicks = 0, cancels = 0;
        var app = new ListApp { OnRowClick = _ => clicks++, OnRowCancel = _ => cancels++ };
        var (host, window, clock) = Create(app);
        var c = host.Root.RootElement.ById("scroller").ScrollController;
        // 轻点：仍然是点击
        Pointer(window, RawPointerEventType.Down, Inside, PointerType.Touch, 5, PointerButtons.Left, PointerButtons.Left, 0);
        Pointer(window, RawPointerEventType.Move, Inside + new Point(2, -3), PointerType.Touch, 5, buttons: PointerButtons.Left, ms: 30);
        Pointer(window, RawPointerEventType.Up, Inside + new Point(2, -3), PointerType.Touch, 5, PointerButtons.Left, ms: 60);
        Assert.Equal(1, clicks);
        Assert.Equal(0, c.Offset.Y);

        // 拖动：越过触摸容差后变成滚动，按下的行收到 pointercancel，抬起不产生 click
        double t = 1000;
        var p = Inside;
        Pointer(window, RawPointerEventType.Down, p, PointerType.Touch, 6, PointerButtons.Left, PointerButtons.Left, t);
        for (int i = 0; i < 10; i++)
        {
            t += 10;
            p += new Point(0, -12);
            Pointer(window, RawPointerEventType.Move, p, PointerType.Touch, 6, buttons: PointerButtons.Left, ms: t);
        }
        Assert.Equal(1, cancels);
        Assert.True(c.IsScrolling);
        // 第一次越过容差（12 > 8）只确定滚动，之后 9 次移动各 12 像素
        Assert.Equal(108, c.Offset.Y, 1);
        clock.Advance(TimeSpan.FromMilliseconds(t));
        Pointer(window, RawPointerEventType.Up, p, PointerType.Touch, 6, PointerButtons.Left, ms: t + 5);
        Assert.Equal(1, clicks);
        // 松手速度约 1200 px/s：惯性继续向下滚动
        Settle(host, clock);
        Assert.True(c.Offset.Y > 150, c.Offset.Y.ToString());
        Assert.False(c.IsScrolling);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Bouncing_physics_overscrolls_while_dragging_and_springs_back()
    {
        var ctl = new ScrollController { Physics = new BouncingPhysics() };
        var (host, window, clock) = Create(new ListApp { Controller = ctl });
        double t = 0;
        var p = Inside;
        Pointer(window, RawPointerEventType.Down, p, PointerType.Touch, 7, PointerButtons.Left, PointerButtons.Left, t);
        for (int i = 0; i < 8; i++)
        {
            t += 16;
            p += new Point(0, 20); // 手指向下：越过顶部
            Pointer(window, RawPointerEventType.Move, p, PointerType.Touch, 7, buttons: PointerButtons.Left, ms: t);
            Step(host, clock, 16);
        }
        Assert.True(ctl.Offset.Y < 0);
        // 橡皮筋阻尼：越界距离小于手指移动的距离
        Assert.True(ctl.Offset.Y > -140, ctl.Offset.Y.ToString());
        var row0 = host.Root.RootElement.ById("row-0").BoundingRect;
        Assert.True(row0.Top > 32);
        Assert.Equal(FullRaster(host), Pixels(window));
        // 停住再松手：弹簧回到 0
        t += 100;
        Pointer(window, RawPointerEventType.Move, p, PointerType.Touch, 7, buttons: PointerButtons.Left, ms: t);
        Pointer(window, RawPointerEventType.Up, p, PointerType.Touch, 7, PointerButtons.Left, ms: t + 1);
        Settle(host, clock);
        Assert.Equal(0, ctl.Offset.Y);
        Assert.Equal(32, host.Root.RootElement.ById("row-0").BoundingRect.Top);
        Assert.Equal(FullRaster(host), Pixels(window));
    }

    [Fact]
    public void Controller_reassignment_keeps_the_position_and_detaches_cleanly()
    {
        var which = new State<int>(0);
        var a = new ScrollController();
        var app = new Lambda { Render = () => new ListApp { Controller = which.Value == 0 ? null : a } };
        var (host, _, _) = Create(app, smooth: false);
        var el = host.Root.RootElement.ById("scroller");
        el.ScrollController.JumpTo(new Point(0, 300));
        host.RunFrame();
        which.Value = 1; // 换成一个没用过的控制器：接过当前位置
        host.RunFrame();
        Assert.Same(a, el.ScrollController);
        Assert.Equal(300, a.Offset.Y);
        Assert.Same(el, a.Element);
        a.JumpTo(new Point(0, 120));
        host.RunFrame();
        which.Value = 0; // 不再指定：元素换回自己的控制器，位置保留
        host.RunFrame();
        Assert.NotSame(a, el.ScrollController);
        Assert.Null(a.Element);
        Assert.Equal(120, el.ScrollController.Offset.Y);
    }

    [Fact]
    public void Trackpad_latch_clears_on_click_cancelled_momentum_and_expired_ended()
    {
        var app = new ListApp { Nested = true };
        var (host, window, clock) = Create(app);
        host.Pipeline.SmoothScrolling = false;
        var root = host.Root.RootElement;
        var outer = root.ById("scroller").ScrollController;
        var inner = root.ById("inner").ScrollController;
        var innerPt = root.ById("inner").BoundingRect.Center;
        var outerPt = new Point(100, 170);

        // 1. Slow trackpad scroll on inner (Ended with NO momentum) -> expires after 200ms -> Changed on outer targets outer
        window.TrackpadScroll(innerPt, 20, 0, ScrollPhase.Began);
        host.RunFrame();
        window.TrackpadScroll(innerPt, 0, 0, ScrollPhase.Ended);
        Step(host, clock, 220);
        window.TrackpadScroll(outerPt, 35, 0, ScrollPhase.Changed);
        host.RunFrame();
        Assert.Equal(20, inner.Offset.Y);
        Assert.Equal(35, outer.Offset.Y);

        // 2. Cancelled momentum releases latch and gesture cleanly, and orphaned Changed momentum is ignored
        window.TrackpadScroll(innerPt, 15, 0, ScrollPhase.Began);
        host.RunFrame();
        window.TrackpadScroll(innerPt, 0, 0, ScrollPhase.Ended);
        Step(host, clock, 8);
        window.TrackpadScroll(innerPt, 10, 0, ScrollPhase.None, ScrollPhase.Began);
        Step(host, clock, 8);
        window.TrackpadScroll(innerPt, 0, 0, ScrollPhase.None, ScrollPhase.Cancelled);
        Step(host, clock, 120);
        Assert.False(inner.IsScrolling);
        // Orphaned momentum over outer must NOT scroll outer
        window.TrackpadScroll(outerPt, 50, 0, ScrollPhase.None, ScrollPhase.Changed);
        host.RunFrame();
        Assert.Equal(35, outer.Offset.Y);

        // 3. PointerDown breaks an active latch immediately
        window.TrackpadScroll(innerPt, 10, 0, ScrollPhase.Began);
        host.RunFrame();
        Pointer(window, RawPointerEventType.Down, outerPt, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, outerPt, changed: PointerButtons.Left);
        host.RunFrame();
        window.TrackpadScroll(outerPt, 25, 0, ScrollPhase.Changed);
        host.RunFrame();
        Assert.Equal(60, outer.Offset.Y);
    }

    [Fact]
    public void Overlay_scrollbar_thumb_drags_on_first_click_even_after_fade_out()
    {
        var (host, window, clock) = Create(new ListApp(), smooth: false);
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Overlay;
        host.RunFrame();
        var el = host.Root.RootElement.ById("scroller");
        var ctl = el.ScrollController;
        // Let overlay scrollbar fade out completely (opacity == 0)
        Step(host, clock, 2000);
        var r = el.BoundingRect;
        var thumbStart = new Point(r.Right - 4f, r.Top + 12f);
        // Direct Down -> Move -> Up without a prior hover frame must still grab the thumb and scroll
        Pointer(window, RawPointerEventType.Down, thumbStart, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Move, new Point(thumbStart.X, thumbStart.Y + 60f), buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, new Point(thumbStart.X, thumbStart.Y + 60f), changed: PointerButtons.Left);
        host.RunFrame();
        Assert.True(ctl.Offset.Y > 80, $"Expected overlay thumb drag to scroll immediately on first click, got {ctl.Offset.Y}.");
    }

    [Fact]
    public void Scrollbar_thumb_keeps_following_the_pointer_when_the_content_grows_during_the_drag()
    {
        var height = new State<int>(1000);
        var app = new Lambda
        {
            Render = () => new Div
            {
                Id = "scroller",
                Style = "width:200px; height:200px; overflow-y:auto",
                Children = [new Div { Style = "height:" + height.Value + "px" }],
            },
        };
        var (host, window, _) = Create(app, smooth: false);
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Classic;
        host.RunFrame();
        var el = host.Root.RootElement.ById("scroller");
        var c = el.ScrollController;
        c.JumpTo(0, c.MaxOffset.Y);
        host.RunFrame();
        var r = el.BoundingRect;
        var grab = new Point(r.Right - 6f, r.Bottom - 10f);
        Pointer(window, RawPointerEventType.Down, grab, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Move, grab + new Point(0, -40), buttons: PointerButtons.Left);
        host.RunFrame();
        double before = c.OffsetY / c.MaxOffset.Y;
        Assert.Equal(1 - 40.0 / 160, before, 0.01);

        height.Value = 3000;
        host.RunFrame();
        // 滑块变短，指针没动：再移动 1 像素时滑块仍在指针附近，而不是按旧的像素偏移跳走
        Pointer(window, RawPointerEventType.Move, grab + new Point(0, -41), buttons: PointerButtons.Left);
        host.RunFrame();
        Assert.Equal(1 - 41.0 / 180, c.OffsetY / c.MaxOffset.Y, 0.01);
        Pointer(window, RawPointerEventType.Up, grab + new Point(0, -41), changed: PointerButtons.Left);
    }

    [Fact]
    public void Sibling_layout_does_not_drop_nested_scroller_scroll_geometry()
    {
        // Reproduces GalleryShell layout: left pane has a non-scrolling wrapper <div> around the scrolling sidebar,
        // while the right sibling pane triggers layout (e.g., switching pages / mounting a new page).
        var rightHeight = new State<int>(100);
        var app = new Lambda
        {
            Render = () => new Div
            {
                Style = "display:flex; width:400px; height:200px; overflow:hidden",
                Children =
                [
                    // Non-scrolling wrapper around the scroll container (exactly like GallerySidebar's root Div)
                    new Div
                    {
                        Id = "sidebar-wrap",
                        Style = "display:flex; flex-direction:column; width:160px; height:200px",
                        Children =
                        [
                            new Div
                            {
                                Id = "sidebar-scroll",
                                Style = "flex:1; min-height:0; overflow-y:auto",
                                Children =
                                [
                                    new Div { Id = "item-0", Style = "height:60px" },
                                    new Div { Id = "item-1", Style = "height:60px" },
                                    new Div { Id = "item-2", Style = "height:60px" },
                                    new Div { Id = "item-3", Style = "height:60px" },
                                    new Div { Id = "item-4", Style = "height:60px" },
                                    new Div { Id = "item-5", Style = "height:60px" },
                                ],
                            },
                        ],
                    },
                    // Sibling page pane that runs layout when switching pages
                    new Div
                    {
                        Id = "right-pane",
                        Style = $"flex:1; height:{rightHeight.Value}px",
                    },
                ],
            },
        };

        var (host, window, _) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var sidebar = root.ById("sidebar-scroll");
        var item0 = root.ById("item-0");
        float initialTop = item0.BoundingRect.Top;

        // Same frame: right sibling triggers layout (simulating page switch) AND user scrolls left sidebar
        rightHeight.Value = 180;
        window.TrackpadScroll(new Point(80, 100), 80, 0, ScrollPhase.Began);
        host.RunFrame();

        Assert.Equal(80, sidebar.ScrollController.Offset.Y);
        // Geometry MUST actually move on this exact frame (not get dropped by UpdateGeometry pruning sidebar-wrap!)
        Assert.Equal(initialTop - 80f, item0.BoundingRect.Top, 1);
    }

    [Fact]
    public void Focus_reveal_does_not_scroll_overflow_hidden_container()
    {
        // 复现表格单元格 / 裁剪容器（overflow: hidden）内聚焦按钮时，不应触发用户无法滚回的意外偏移（Issue #237）
        var app = new Lambda
        {
            Render = () => new Div
            {
                Id = "cell",
                Style = "width:100px; height:40px; overflow:hidden",
                Children =
                [
                    new Button
                    {
                        Id = "btn",
                        Style = "margin-left:70px; margin-top:20px; width:80px; height:36px",
                        Children = { "Action" },
                    },
                ],
            },
        };
        var (host, _, _) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var cell = root.ById("cell");
        var btn = root.ById("btn");
        var beforeBtn = btn.BoundingRect;

        btn.Focus();
        host.RunFrame();

        Assert.Same(btn, host.Root.FocusManager.FocusedElement);
        Assert.Equal(0, cell.ScrollController.Offset.X);
        Assert.Equal(0, cell.ScrollController.Offset.Y);
        Assert.Equal(beforeBtn, btn.BoundingRect);
    }

    [Fact]
    public void Focus_reveal_respects_per_axis_overflow_hidden_and_still_scrolls_outer_auto_container()
    {
        // 外层 overflow-x: hidden; overflow-y: auto，内层表格单元格 overflow: hidden，聚焦底部的溢出按钮：
        // 内层 overflow: hidden 两轴都不动；外层只滚动用户可滚动的 Y 轴，不滚动 overflow-x: hidden 的 X 轴。
        var rows = new NodeList();
        for (int i = 0; i < 8; i++)
        {
            rows.Add(new Div
            {
                Id = "cell-" + i,
                Style = "width:120px; height:40px; overflow:hidden",
                Children =
                [
                    new Button
                    {
                        Id = "btn-" + i,
                        Style = "margin-left:80px; width:100px; height:32px",
                        Children = { "Row " + i },
                    },
                ],
            });
        }

        var app = new Lambda
        {
            Render = () => new Div
            {
                Id = "scroller",
                Style = "width:160px; height:120px; overflow-x:hidden; overflow-y:auto",
                Children = [new Div { Style = "width:260px", Children = rows }],
            },
        };
        var (host, _, _) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var scroller = root.ById("scroller");
        var cell7 = root.ById("cell-7");
        var btn7 = root.ById("btn-7");

        btn7.Focus();
        host.RunFrame();

        Assert.Equal(0, cell7.ScrollController.Offset.X);
        Assert.Equal(0, cell7.ScrollController.Offset.Y);
        Assert.Equal(0, scroller.ScrollController.Offset.X);
        Assert.True(scroller.ScrollController.Offset.Y > 0, $"Expected outer auto Y axis to scroll, got {scroller.ScrollController.Offset.Y}");
        var vp = scroller.BoundingRect;
        Assert.True(btn7.BoundingRect.Bottom <= vp.Bottom + 0.5f);
    }

    [Fact]
    public void Programmatic_ScrollIntoView_still_scrolls_overflow_hidden_container()
    {
        // 显式编程 ScrollIntoView 仍遵循 CSS Overflow 语义（overflow: hidden 是可程序滚动容器）
        var ctl = new ScrollController();
        var app = new Lambda
        {
            Render = () => new Div
            {
                Id = "hidden-box",
                Style = "width:100px; height:80px; overflow:hidden",
                ScrollController = ctl,
                Children =
                [
                    new Div { Style = "height:120px" },
                    new Div { Id = "target", Style = "height:40px" },
                ],
            },
        };
        var (host, _, clock) = Create(app, smooth: false);
        var root = host.Root.RootElement;
        var task = ctl.ScrollIntoView(root.ById("target"));
        Settle(host, clock);

        Assert.True(task.IsCompleted);
        Assert.Equal(80, ctl.Offset.Y, 0.5f);
    }

    [Fact]
    public void Scrollbar_track_click_and_thumb_drag_work_inside_translated_ancestor()
    {
        // 复现 Issue #279：DialogContent 携带 translate(-50%, -50%) 时，点击滑块上/下轨道与拖动滑块都必须按同一坐标系计算
        var app = new Lambda
        {
            Render = () => new Div
            {
                Style = "position:relative; width:400px; height:400px",
                Children =
                [
                    new Div
                    {
                        Id = "dialog",
                        Style = "position:absolute; left:200px; top:200px; width:200px; height:200px; transform:translate(-50%, -50%)",
                        Children =
                        [
                            new Div
                            {
                                Id = "scroller",
                                Style = "width:200px; height:200px; overflow-y:scroll",
                                Children = [new Div { Style = "height:2000px" }],
                            },
                        ],
                    },
                ],
            },
        };
        var (host, window, clock) = Create(app, w: 400, h: 400, smooth: false);
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Classic;
        host.RunFrame();

        var scroller = host.Root.RootElement.ById("scroller");
        var c = scroller.ScrollController;
        c.JumpTo(0, 900);
        host.RunFrame();

        var geo = host.Pipeline.ScrollbarGeometryFor(scroller);
        var transform = host.Pipeline.GetElementTransform(scroller);
        Assert.False(transform.IsIdentity);
        Assert.False(geo.ThumbY.IsEmpty);

        // 把布局空间的轨道/滑块坐标映射到窗口坐标（即用户真实点击的位置）
        static Point ToWindow(Point local, System.Numerics.Matrix3x2 m) =>
            new(local.X * m.M11 + local.Y * m.M21 + m.M31, local.X * m.M12 + local.Y * m.M22 + m.M32);

        float trackMidX = (geo.TrackY.Left + geo.TrackY.Right) * 0.5f;
        var aboveThumb = ToWindow(new Point(trackMidX, (geo.TrackY.Top + geo.ThumbY.Top) * 0.5f), transform);
        var belowThumb = ToWindow(new Point(trackMidX, (geo.ThumbY.Bottom + geo.TrackY.Bottom) * 0.5f), transform);

        // 点击滑块上方轨道 → 向上翻一页
        double beforeUp = c.Offset.Y;
        Pointer(window, RawPointerEventType.Down, aboveThumb, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, aboveThumb, changed: PointerButtons.Left);
        Settle(host, clock);
        Assert.True(c.Offset.Y < beforeUp - 50, $"Expected page up from {beforeUp}, got {c.Offset.Y}");

        // 回到中间，点击滑块下方轨道 → 向下翻一页
        c.JumpTo(0, 900);
        host.RunFrame();
        double beforeDown = c.Offset.Y;
        Pointer(window, RawPointerEventType.Down, belowThumb, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, belowThumb, changed: PointerButtons.Left);
        Settle(host, clock);
        Assert.True(c.Offset.Y > beforeDown + 50, $"Expected page down from {beforeDown}, got {c.Offset.Y}");

        // 回到中间，直接按住滑块并向下拖动 → 滑块跟随指针移动
        c.JumpTo(0, 900);
        host.RunFrame();
        geo = host.Pipeline.ScrollbarGeometryFor(scroller);
        var thumbCenter = ToWindow(geo.ThumbY.Center, transform);
        Pointer(window, RawPointerEventType.Down, thumbCenter, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Move, thumbCenter + new Point(0, 30), buttons: PointerButtons.Left);
        host.RunFrame();
        double afterDragDown = c.Offset.Y;
        Assert.True(afterDragDown > 900 + 100, $"Expected thumb drag down to increase offset beyond 1000, got {afterDragDown}");
        Pointer(window, RawPointerEventType.Move, thumbCenter + new Point(0, -30), buttons: PointerButtons.Left);
        host.RunFrame();
        Assert.True(c.Offset.Y < 900 - 100, $"Expected thumb drag up to decrease offset below 800, got {c.Offset.Y}");
        Pointer(window, RawPointerEventType.Up, thumbCenter + new Point(0, -30), changed: PointerButtons.Left);
    }

    [Fact]
    public void Scrollbar_thumb_drag_and_overlay_hover_respect_ancestor_scale_and_translate()
    {
        // 祖先同时有 translate + scale(0.5) 时，拖动滑块 20 窗口像素应等价于 40 布局像素，
        // 且淡出隐藏的覆盖式滚动条在悬停或点击轨道时也能正确命中与翻页。
        var app = new Lambda
        {
            Render = () => new Div
            {
                Style = "position:relative; width:400px; height:400px",
                Children =
                [
                    new Div
                    {
                        Id = "panel",
                        Style = "position:absolute; left:200px; top:200px; width:200px; height:200px; transform:translate(-50%, -50%) scale(0.5)",
                        Children =
                        [
                            new Div
                            {
                                Id = "scroller",
                                Style = "width:200px; height:200px; overflow-y:auto",
                                Children = [new Div { Style = "height:2000px" }],
                            },
                        ],
                    },
                ],
            },
        };
        var (host, window, clock) = Create(app, w: 400, h: 400, smooth: false);
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Overlay;
        host.RunFrame();

        var scroller = host.Root.RootElement.ById("scroller");
        var c = scroller.ScrollController;
        c.JumpTo(0, 900);
        host.RunFrame();

        // 让覆盖式滚动条淡出，测试几何回退分支（UpdateHover + TryScrollbarDown）
        Step(host, clock, 2000);
        Step(host, clock, 500);

        var geo = host.Pipeline.ScrollbarGeometryFor(scroller);
        var transform = host.Pipeline.GetElementTransform(scroller);
        static Point ToWindow(Point local, System.Numerics.Matrix3x2 m) =>
            new(local.X * m.M11 + local.Y * m.M21 + m.M31, local.X * m.M12 + local.Y * m.M22 + m.M32);

        float trackMidX = (geo.TrackY.Left + geo.TrackY.Right) * 0.5f;
        var belowThumb = ToWindow(new Point(trackMidX, (geo.ThumbY.Bottom + geo.TrackY.Bottom) * 0.5f), transform);

        // 悬停到淡出的覆盖式滚动条轨道上（带 translate + scale）→ 触发悬停并显示
        Pointer(window, RawPointerEventType.Move, belowThumb);
        host.RunFrame();
        Assert.Equal(2, c._scrollbarHover);

        // 点击滑块下方轨道 → 向下翻页
        double before = c.Offset.Y;
        Pointer(window, RawPointerEventType.Down, belowThumb, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, belowThumb, changed: PointerButtons.Left);
        Settle(host, clock);
        Assert.True(c.Offset.Y > before + 50, $"Expected overlay page down from {before}, got {c.Offset.Y}");

        // 拖动滑块 20 窗口像素（scale=0.5 → 40 布局像素）
        c.JumpTo(0, 900);
        host.RunFrame();
        geo = host.Pipeline.ScrollbarGeometryFor(scroller);
        double free = geo.TrackY.Height - geo.ThumbY.Height;
        double expectedDelta = 40.0 * c.MaxOffsetY / free;
        var thumbCenter = ToWindow(geo.ThumbY.Center, transform);
        Pointer(window, RawPointerEventType.Down, thumbCenter, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Move, thumbCenter + new Point(0, 20), buttons: PointerButtons.Left);
        host.RunFrame();
        Assert.Equal(900 + expectedDelta, c.Offset.Y, 2.0);
        Pointer(window, RawPointerEventType.Up, thumbCenter + new Point(0, 20), changed: PointerButtons.Left);
    }

    [Fact]
    public void Scrollbar_track_click_with_empty_thumb_does_not_scroll_or_leak_click()
    {
        // Classic 样式下 overflow-y: scroll 且内容不溢出时，轨道存在但 thumb 为空（Rect.Empty），点击轨道不应触发翻页
        bool contentClicked = false;
        var app = new Lambda
        {
            Render = () => new Div
            {
                Id = "scroller",
                Style = "width:200px; height:200px; overflow-y:scroll",
                OnClick = _ => contentClicked = true,
                Children = [new Div { Style = "height:80px" }],
            },
        };
        var (host, window, clock) = Create(app, w: 400, h: 400, smooth: false);
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Classic;
        host.RunFrame();

        var scroller = host.Root.RootElement.ById("scroller");
        var c = scroller.ScrollController;
        var geo = host.Pipeline.ScrollbarGeometryFor(scroller);
        Assert.False(geo.TrackY.IsEmpty);
        Assert.True(geo.ThumbY.IsEmpty);

        var trackPoint = geo.TrackY.Center;
        Pointer(window, RawPointerEventType.Down, trackPoint, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, trackPoint, changed: PointerButtons.Left);
        Settle(host, clock);

        Assert.Equal(0, c.Offset.Y);
        Assert.False(c.IsScrolling);
        Assert.False(contentClicked);
    }

    [Theory]
    [InlineData(ScrollbarStyle.Classic)]
    [InlineData(ScrollbarStyle.Overlay)]
    public void Modal_scrollbar_thumb_drag_and_release_does_not_lock_subsequent_clicks(ScrollbarStyle style)
    {
        int clicks = 0;
        var (host, window, _) = Create(new ListApp { OnRowClick = _ => clicks++ },
            css: ScrollSupport.Css + ".row { width: 600px; }", smooth: false);
        host.Pipeline.ScrollbarStyle = style;
        host.RunFrame();

        var el = host.Root.RootElement.ById("scroller");
        using var modal = host.Root.DisableOutsidePointerEvents(el);
        var c = el.ScrollController;
        var geo = host.Pipeline.ScrollbarGeometryFor(el);
        var thumb = geo.ThumbX.Center;
        // 拖出滚动容器与模态区域外再松手，确认捕获者所属子树仍放行释放
        var outside = new Point(el.BoundingRect.Right + 60, el.BoundingRect.Bottom + 40);

        Pointer(window, RawPointerEventType.Down, thumb, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Assert.True(c.IsScrolling);
        Pointer(window, RawPointerEventType.Move, outside, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, outside, changed: PointerButtons.Left);

        Assert.False(c.IsScrolling);
        Assert.True(c.OffsetX > 0, $"Expected horizontal thumb drag inside modal ({style}) to scroll, got {c.OffsetX}");
        host.RunFrame();

        Pointer(window, RawPointerEventType.Down, Inside, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, Inside, changed: PointerButtons.Left);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void Modal_touch_scroll_completes_and_subsequent_higher_modal_cancels_active_scroll_without_fling()
    {
        int clicks = 0;
        var app = new Lambda
        {
            Render = () => new Div
            {
                Style = "width:260px; height:220px",
                Children =
                [
                    new Div
                    {
                        Id = "scroller",
                        Style = "width:200px; height:150px; overflow:auto; border:2px solid #000",
                        Children =
                        [
                            .. Enumerable.Range(0, 40)
                                .Select(i => (Node)new Div
                                {
                                    Class = "row",
                                    Style = "height:30px",
                                    OnClick = _ => clicks++,
                                }),
                        ],
                    },
                    new Div { Id = "other-modal", Style = "width:20px; height:20px" },
                ],
            },
        };
        var (host, window, clock) = Create(app, w: 260, h: 220, smooth: false);
        var root = host.Root.RootElement;
        var el = root.ById("scroller");
        var otherScope = root.ById("other-modal");
        var c = el.ScrollController;

        // 1. 模态层内正常触摸拖动滚动并松手
        using (host.Root.DisableOutsidePointerEvents(el))
        {
            Pointer(window, RawPointerEventType.Down, new Point(100, 120), PointerType.Touch, id: 7, changed: PointerButtons.Left, buttons: PointerButtons.Left);
            Step(host, clock, 16);
            Pointer(window, RawPointerEventType.Move, new Point(100, 80), PointerType.Touch, id: 7, buttons: PointerButtons.Left);
            Step(host, clock, 16);
            Pointer(window, RawPointerEventType.Move, new Point(100, 40), PointerType.Touch, id: 7, buttons: PointerButtons.Left);
            Step(host, clock, 16);
            Pointer(window, RawPointerEventType.Up, new Point(100, 40), PointerType.Touch, id: 7, changed: PointerButtons.Left);
            Settle(host, clock);

            Assert.True(c.OffsetY > 0);
            Assert.False(c.IsScrolling);
        }

        // 2. 滚动条滑块拖动中途弹出更高模态层：屏蔽移动，松手时结束跟踪且不锁死后续点击
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Classic;
        host.RunFrame();

        var thumb = host.Pipeline.ScrollbarGeometryFor(el).ThumbY.Center;
        double offsetBeforeHigherModal = c.OffsetY;
        Pointer(window, RawPointerEventType.Down, thumb, id: 1, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Assert.True(c.IsScrolling);

        using (host.Root.DisableOutsidePointerEvents(otherScope))
        {
            Pointer(window, RawPointerEventType.Move, thumb + new Point(0, 60), id: 1, buttons: PointerButtons.Left);
            Assert.Equal(offsetBeforeHigherModal, c.OffsetY, 3);
            Pointer(window, RawPointerEventType.Up, thumb + new Point(0, 60), id: 1, changed: PointerButtons.Left);
            Assert.False(c.IsScrolling);
        }

        // 3. 触摸滚动中途弹出更高模态层：松手按取消处理，不启动惯性
        Pointer(window, RawPointerEventType.Down, new Point(100, 120), PointerType.Touch, id: 9, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Step(host, clock, 16);
        Pointer(window, RawPointerEventType.Move, new Point(100, 70), PointerType.Touch, id: 9, buttons: PointerButtons.Left);
        Step(host, clock, 16);
        double offsetBeforeTouchBlock = c.OffsetY;
        using (host.Root.DisableOutsidePointerEvents(otherScope))
        {
            Pointer(window, RawPointerEventType.Move, new Point(100, 20), PointerType.Touch, id: 9, buttons: PointerButtons.Left);
            Assert.Equal(offsetBeforeTouchBlock, c.OffsetY, 3);
            Pointer(window, RawPointerEventType.Up, new Point(100, 20), PointerType.Touch, id: 9, changed: PointerButtons.Left);
            Step(host, clock, 32);
            Assert.Equal(offsetBeforeTouchBlock, c.OffsetY, 3);
            Assert.False(c.IsScrolling);
        }

        // 后续鼠标点击恢复正常
        Pointer(window, RawPointerEventType.Down, new Point(100, 80), id: 1, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Pointer(window, RawPointerEventType.Up, new Point(100, 80), id: 1, changed: PointerButtons.Left);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void Subtree_removal_during_thumb_drag_clears_pressed_state()
    {
        var show = new State<bool>(true);
        var app = new Lambda
        {
            Render = () => show.Value
                ? new Div
                {
                    Key = "scroller",
                    Id = "scroller",
                    Style = "width:200px; height:200px; overflow-y:scroll",
                    Children = [new Div { Style = "height:1000px" }],
                }
                : new Div { Key = "empty", Id = "empty", Style = "width:200px; height:200px" },
        };
        var (host, window, _) = Create(app, w: 300, h: 300, smooth: false);
        host.Pipeline.ScrollbarStyle = ScrollbarStyle.Classic;
        host.RunFrame();

        var el = host.Root.RootElement.ById("scroller");
        var c = el.ScrollController;
        var thumb = host.Pipeline.ScrollbarGeometryFor(el).ThumbY.Center;
        Pointer(window, RawPointerEventType.Down, thumb, changed: PointerButtons.Left, buttons: PointerButtons.Left);
        Assert.NotEqual(0, c._scrollbarPressed);

        show.Value = false;
        host.RunFrame();
        Assert.False(el.IsAttached);
        Assert.Equal(0, c._scrollbarPressed);
    }
}
