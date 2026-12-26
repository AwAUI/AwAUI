using System;
using System.Collections.Generic;
using AwAUI.Headless;
using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// 平台原生触控板高级手势（<see cref="RawGestureEvent"/>、<see cref="IWindowGestureEvents"/>）与 macOS 纯逻辑状态机
/// （<see cref="MacGestureTracker"/>）的单元测试。
/// </summary>
public class TrackpadGestureInputTests
{
    const ulong PhaseBegan = 1;
    const ulong PhaseChanged = 4;
    const ulong PhaseEnded = 8;
    const ulong PhaseCancelled = 16;

    [Fact]
    public void RawGestureEvent_sanitizes_non_finite_and_out_of_range_values()
    {
        var pinch = RawGestureEvent.CreatePinch(RawGesturePhase.Changed, new Point(float.NaN, float.PositiveInfinity),
            scale: -2f, deltaScale: float.NaN, KeyModifiers.Control, TimeSpan.FromSeconds(1));
        Assert.Equal(RawGestureKind.Pinch, pinch.Kind);
        Assert.Equal(RawGesturePhase.Changed, pinch.Phase);
        Assert.Equal(default, pinch.Position);
        Assert.Equal(1f, pinch.Scale);
        Assert.Equal(0f, pinch.DeltaScale);
        Assert.Equal(KeyModifiers.Control, pinch.Modifiers);
        Assert.Equal(2, pinch.FingerCount);

        var clampedHigh = RawGestureEvent.CreatePinch(RawGesturePhase.Changed, new Point(10, 20), 99999f, 5f, KeyModifiers.None, TimeSpan.Zero);
        Assert.Equal(RawGestureEvent.MaxScale, clampedHigh.Scale);
        var clampedLow = RawGestureEvent.CreatePinch(RawGesturePhase.Changed, new Point(10, 20), 0.00001f, -0.5f, KeyModifiers.None, TimeSpan.Zero);
        Assert.Equal(RawGestureEvent.MinScale, clampedLow.Scale);

        var smart = RawGestureEvent.CreateSmartMagnify(new Point(42, 84), KeyModifiers.Meta, TimeSpan.FromMilliseconds(50));
        Assert.Equal(RawGestureKind.SmartMagnify, smart.Kind);
        Assert.Equal(RawGesturePhase.None, smart.Phase);
        Assert.Equal(new Point(42, 84), smart.Position);
        Assert.Equal(KeyModifiers.Meta, smart.Modifiers);
    }

    [Fact]
    public void MacGestureTracker_magnify_accumulates_multiplicative_scale_and_resets_after_end()
    {
        var tracker = new MacGestureTracker();
        var pos = new Point(120, 80);

        var began = tracker.OnMagnify(PhaseBegan, 0.2, pos, KeyModifiers.None, TimeSpan.FromMilliseconds(10));
        Assert.Equal(RawGestureKind.Pinch, began.Kind);
        Assert.Equal(RawGesturePhase.Began, began.Phase);
        Assert.Equal(1.2f, began.Scale, 3);
        Assert.Equal(0.2f, began.DeltaScale, 3);

        var changed = tracker.OnMagnify(PhaseChanged, 0.25, pos, KeyModifiers.None, TimeSpan.FromMilliseconds(20));
        Assert.Equal(RawGesturePhase.Changed, changed.Phase);
        Assert.Equal(1.5f, changed.Scale, 3);
        Assert.Equal(0.3f, changed.DeltaScale, 3);

        var ended = tracker.OnMagnify(PhaseEnded, 0.0, pos, KeyModifiers.None, TimeSpan.FromMilliseconds(30));
        Assert.Equal(RawGesturePhase.Ended, ended.Phase);
        Assert.Equal(1.5f, ended.Scale, 3);
        Assert.Equal(0f, ended.DeltaScale, 3);

        // 下一次手势从 1.0 重新开始
        var next = tracker.OnMagnify(PhaseBegan, -0.1, pos, KeyModifiers.None, TimeSpan.FromMilliseconds(40));
        Assert.Equal(0.9f, next.Scale, 3);
        Assert.Equal(-0.1f, next.DeltaScale, 3);
    }

    [Fact]
    public void MacGestureTracker_rotate_flips_appkit_ccw_sign_to_clockwise_positive()
    {
        var tracker = new MacGestureTracker();
        var pos = new Point(50, 60);

        // AppKit rotation > 0 为逆时针；AwAUI 顺时针为正
        var began = tracker.OnRotate(PhaseBegan, nsRotationCounterClockwise: -15f, pos, KeyModifiers.None, TimeSpan.FromMilliseconds(10));
        Assert.Equal(RawGestureKind.Rotate, began.Kind);
        Assert.Equal(RawGesturePhase.Began, began.Phase);
        Assert.Equal(15f, began.RotationDegrees, 3);
        Assert.Equal(15f, began.DeltaRotationDegrees, 3);

        var changed = tracker.OnRotate(PhaseChanged, nsRotationCounterClockwise: 5f, pos, KeyModifiers.Shift, TimeSpan.FromMilliseconds(20));
        Assert.Equal(10f, changed.RotationDegrees, 3);
        Assert.Equal(-5f, changed.DeltaRotationDegrees, 3);
        Assert.Equal(KeyModifiers.Shift, changed.Modifiers);

        var cancelled = tracker.OnRotate(PhaseCancelled, 0f, pos, KeyModifiers.None, TimeSpan.FromMilliseconds(30));
        Assert.Equal(RawGesturePhase.Cancelled, cancelled.Phase);
        Assert.Equal(10f, cancelled.RotationDegrees, 3);
    }

    [Fact]
    public void MacGestureTracker_swipe_flips_appkit_direction_to_right_and_down_positive()
    {
        // AppKit swipeWithEvent: deltaX = -1 表示向右轻扫，deltaY = +1 表示向上轻扫
        var swipeRight = MacGestureTracker.OnSwipe(-1.0, 0.0, new Point(10, 20), KeyModifiers.None, TimeSpan.FromMilliseconds(100));
        Assert.Equal(RawGestureKind.Swipe, swipeRight.Kind);
        Assert.Equal(RawGesturePhase.None, swipeRight.Phase);
        Assert.Equal(1f, swipeRight.DeltaX, 3);
        Assert.Equal(0f, swipeRight.DeltaY, 3);

        var swipeUp = MacGestureTracker.OnSwipe(0.0, 1.0, new Point(10, 20), KeyModifiers.None, TimeSpan.FromMilliseconds(120));
        Assert.Equal(0f, swipeUp.DeltaX, 3);
        Assert.Equal(-1f, swipeUp.DeltaY, 3);
    }

    [Fact]
    public void HeadlessWindow_forwards_gestures_and_exposes_simulated_trackpad_bounce()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(200, 120) });
        Assert.False(window.SupportsTrackpadBounce);
        window.SimulatedTrackpadBounce = true;
        Assert.True(window.SupportsTrackpadBounce);

        var recorded = new List<RawGestureEvent>();
        window.Events = new RecordingEvents(recorded);
        var ev = RawGestureEvent.CreateSmartMagnify(new Point(80, 40), KeyModifiers.None, TimeSpan.FromMilliseconds(5));
        window.SendGesture(ev);
        Assert.Single(recorded);
        Assert.Equal(RawGestureKind.SmartMagnify, recorded[0].Kind);
    }

    [Fact]
    public void Win32_DirectManipulation_scroll_and_inertia_emit_exact_phases_and_dpi_scaled_deltas()
    {
        var tracker = new Win32DirectManipulationTracker();
        var outputs = new List<Win32DirectManipulationOutput>();
        var pos = new Point(100, 120);

        // Ready -> Running
        Assert.False(tracker.OnStatusChanged(Win32DirectManipulationStatus.Running, Win32DirectManipulationStatus.Ready,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10), outputs.Add));
        Assert.True(tracker.NeedsUpdate);
        Assert.Empty(outputs);

        // 首帧建立基准矩阵
        tracker.OnContentUpdated(1f, 0f, 0f, renderScale: 2.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(12), outputs.Add);
        Assert.Empty(outputs);
        Assert.False(tracker.HasScrollContact);

        // 两指滑动：物理像素 (20, -40) @ 2x DPI => 逻辑像素 (10, -20)
        tracker.OnContentUpdated(1f, 20f, -40f, renderScale: 2.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(20), outputs.Add);
        tracker.OnContentUpdated(1f, 20f, -80f, renderScale: 2.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(36), outputs.Add);
        Assert.Equal(2, outputs.Count);
        Assert.False(outputs[0].IsGesture);
        Assert.Equal(ScrollPhase.Began, outputs[0].PointerEvent.ScrollPhase);
        Assert.Equal(ScrollPhase.None, outputs[0].PointerEvent.MomentumPhase);
        Assert.Equal(10f, outputs[0].PointerEvent.WheelDeltaX, 3);
        Assert.Equal(-20f, outputs[0].PointerEvent.WheelDeltaY, 3);
        Assert.True(outputs[0].PointerEvent.PreciseWheel);
        Assert.Equal(ScrollPhase.Changed, outputs[1].PointerEvent.ScrollPhase);
        Assert.Equal(-20f, outputs[1].PointerEvent.WheelDeltaY, 3);

        // 双指停住时没有多余的零位移事件，接触状态仍保持。
        tracker.OnContentUpdated(1f, 20f, -80f, renderScale: 2.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(45), outputs.Add);
        Assert.Equal(2, outputs.Count);
        Assert.True(tracker.HasScrollContact);

        // Running -> Inertia：结束手指相位，随后进入系统惯性相位
        Assert.False(tracker.OnStatusChanged(Win32DirectManipulationStatus.Inertia, Win32DirectManipulationStatus.Running,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(50), outputs.Add));
        Assert.Equal(3, outputs.Count);
        Assert.False(tracker.HasScrollContact);
        Assert.Equal(ScrollPhase.Ended, outputs[2].PointerEvent.ScrollPhase);
        Assert.Equal(ScrollPhase.None, outputs[2].PointerEvent.MomentumPhase);

        tracker.OnContentUpdated(1f, 20f, -100f, renderScale: 2.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(66), outputs.Add);
        tracker.OnContentUpdated(1f, 20f, -110f, renderScale: 2.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(82), outputs.Add);
        Assert.Equal(ScrollPhase.None, outputs[3].PointerEvent.ScrollPhase);
        Assert.Equal(ScrollPhase.Began, outputs[3].PointerEvent.MomentumPhase);
        Assert.Equal(-10f, outputs[3].PointerEvent.WheelDeltaY, 3);
        Assert.Equal(ScrollPhase.Changed, outputs[4].PointerEvent.MomentumPhase);
        Assert.Equal(-5f, outputs[4].PointerEvent.WheelDeltaY, 3);

        // Inertia -> Ready：结束惯性并请求重置内容变换
        Assert.True(tracker.OnStatusChanged(Win32DirectManipulationStatus.Ready, Win32DirectManipulationStatus.Inertia,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(100), outputs.Add));
        Assert.False(tracker.NeedsUpdate);
        Assert.Equal(6, outputs.Count);
        Assert.Equal(ScrollPhase.Ended, outputs[5].PointerEvent.MomentumPhase);
    }

    [Fact]
    public void Win32_DirectManipulation_pinch_emits_gesture_without_scrolling_and_handles_cancellation()
    {
        var tracker = new Win32DirectManipulationTracker();
        var outputs = new List<Win32DirectManipulationOutput>();
        var pos = new Point(200, 150);

        tracker.OnStatusChanged(Win32DirectManipulationStatus.Running, Win32DirectManipulationStatus.Ready,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10), outputs.Add);
        tracker.OnContentUpdated(1f, 0f, 0f, renderScale: 1.5, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(12), outputs.Add);
        // 缩放伴随少量伴生平移：应锁定为 Pinch，不误发滚轮滚动
        tracker.OnContentUpdated(1.25f, 4f, -3f, renderScale: 1.5, pos, PointerButtons.None, KeyModifiers.Control, TimeSpan.FromMilliseconds(24), outputs.Add);
        tracker.OnContentUpdated(1.5f, 8f, -6f, renderScale: 1.5, pos, PointerButtons.None, KeyModifiers.Control, TimeSpan.FromMilliseconds(40), outputs.Add);

        Assert.Equal(2, outputs.Count);
        Assert.False(tracker.HasScrollContact);
        Assert.True(outputs[0].IsGesture);
        Assert.Equal(RawGestureKind.Pinch, outputs[0].GestureEvent.Kind);
        Assert.Equal(RawGesturePhase.Began, outputs[0].GestureEvent.Phase);
        Assert.Equal(1.25f, outputs[0].GestureEvent.Scale, 3);
        Assert.Equal(0.25f, outputs[0].GestureEvent.DeltaScale, 3);

        Assert.True(outputs[1].IsGesture);
        Assert.Equal(RawGesturePhase.Changed, outputs[1].GestureEvent.Phase);
        Assert.Equal(1.5f, outputs[1].GestureEvent.Scale, 3);
        Assert.Equal(0.25f, outputs[1].GestureEvent.DeltaScale, 3);

        // Suspended -> 发出 Cancelled
        Assert.False(tracker.OnStatusChanged(Win32DirectManipulationStatus.Suspended, Win32DirectManipulationStatus.Running,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(55), outputs.Add));
        Assert.Equal(3, outputs.Count);
        Assert.True(outputs[2].IsGesture);
        Assert.Equal(RawGesturePhase.Cancelled, outputs[2].GestureEvent.Phase);
        Assert.False(tracker.IsActive);
    }

    [Fact]
    public void Win32_DirectManipulation_inertia_interrupted_by_new_finger_ends_previous_momentum_cleanly()
    {
        var tracker = new Win32DirectManipulationTracker();
        var outputs = new List<Win32DirectManipulationOutput>();
        var pos = new Point(50, 50);

        tracker.OnStatusChanged(Win32DirectManipulationStatus.Running, Win32DirectManipulationStatus.Ready,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(10), outputs.Add);
        tracker.OnContentUpdated(1f, 0f, 0f, 1.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(12), outputs.Add);
        tracker.OnContentUpdated(1f, 0f, 15f, 1.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(20), outputs.Add);
        tracker.OnStatusChanged(Win32DirectManipulationStatus.Inertia, Win32DirectManipulationStatus.Running,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(30), outputs.Add);
        tracker.OnContentUpdated(1f, 0f, 25f, 1.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(46), outputs.Add);

        // 惯性中手指重新放上（Inertia -> Running）
        outputs.Clear();
        tracker.OnStatusChanged(Win32DirectManipulationStatus.Running, Win32DirectManipulationStatus.Inertia,
            pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(60), outputs.Add);
        Assert.Single(outputs);
        Assert.Equal(ScrollPhase.Ended, outputs[0].PointerEvent.MomentumPhase);

        // 新一轮手势从新基准开始
        tracker.OnContentUpdated(1f, 0f, 25f, 1.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(62), outputs.Add);
        tracker.OnContentUpdated(1f, 0f, 15f, 1.0, pos, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(78), outputs.Add);
        Assert.Equal(2, outputs.Count);
        Assert.Equal(ScrollPhase.Began, outputs[1].PointerEvent.ScrollPhase);
        Assert.Equal(-10f, outputs[1].PointerEvent.WheelDeltaY, 3);
    }

    sealed class RecordingEvents : IWindowEvents, IWindowGestureEvents
    {
        readonly List<RawGestureEvent> _gestures;
        public RecordingEvents(List<RawGestureEvent> gestures) => _gestures = gestures;
        public void OnFrame(TimeSpan timestamp) { }
        public void OnResized(Size clientSize, double scale) { }
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) { }
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested() => true;
        public void OnClosed() { }
        public void OnGesture(in RawGestureEvent e) => _gestures.Add(e);
    }
}
