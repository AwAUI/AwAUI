using System.Text;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public class WaylandInputLogicTests
{
    [Fact]
    public void Layer_drag_can_restart_without_a_motion_between_release_and_press()
    {
        var grab = new WaylandPointerGrab();
        var start = new Point(440, 746);
        var end = new Point(506, 623);
        var local = new Point(260, 109);
        var dragged = new Point(326, -14);
        grab.Begin(start, local);
        Assert.Equal(dragged, grab.Motion(dragged, grabbed: true));
        Assert.Equal(local, grab.End(end, dragged));
        grab.Begin(end, local);
        Assert.Equal(local - (end - start), grab.Motion(local, grabbed: true));
        Assert.Equal(local, grab.End(start, local - (end - start)));
        Assert.Equal(local, grab.Motion(local, grabbed: false));
    }

    [Fact]
    public void Layer_drag_recognizes_rounded_margins_and_respects_fresh_surface_coordinates()
    {
        var grab = new WaylandPointerGrab();
        var local = new Point(80, 38);
        var origin = new Point(40, 63);
        grab.Begin(default, local);
        Assert.Equal(local, grab.End(origin, local));
        grab.Begin(origin, local);
        var rounded = local + new Point(.25f, -.5f);
        Assert.Equal(rounded, grab.End(default, rounded - origin));
        Assert.Equal(origin, grab.Motion(origin, grabbed: false));
        Assert.Equal(local, grab.Motion(local, grabbed: true));
    }

    [Fact]
    public void KeyRepeat_waits_for_delay_then_repeats_at_rate()
    {
        var repeat = new WaylandKeyRepeat();
        repeat.Configure(rate: 20, delayMilliseconds: 500);
        repeat.KeyDown(30, 0);

        Assert.Equal(0, repeat.TakeDueCount(499 * TimeSpan.TicksPerMillisecond));
        Assert.Equal(1, repeat.TakeDueCount(500 * TimeSpan.TicksPerMillisecond));
        Assert.Equal(0, repeat.TakeDueCount(525 * TimeSpan.TicksPerMillisecond));
        Assert.Equal(1, repeat.TakeDueCount(550 * TimeSpan.TicksPerMillisecond));

        repeat.KeyUp(30);
        Assert.Equal(0, repeat.TakeDueCount(10_000 * TimeSpan.TicksPerMillisecond));
    }

    [Fact]
    public void KeyRepeat_new_key_restarts_delay_and_zero_rate_disables()
    {
        var repeat = new WaylandKeyRepeat();
        repeat.Configure(10, 100);
        repeat.KeyDown(1, 0);
        repeat.KeyDown(2, 90 * TimeSpan.TicksPerMillisecond);
        Assert.Equal(0, repeat.TakeDueCount(100 * TimeSpan.TicksPerMillisecond));
        Assert.Equal(1, repeat.TakeDueCount(190 * TimeSpan.TicksPerMillisecond));

        repeat.Configure(0, 100);
        Assert.Null(repeat.RepeatedKey);
    }

    [Fact]
    public void AxisTracker_finger_motion_begins_changes_and_axis_stop_ends()
    {
        var tracker = new WaylandAxisTracker();
        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxis(10, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL, 5);
        var frame = tracker.EndFrame(TimeSpan.Zero);
        Assert.Single(frame);
        Assert.Equal(ScrollPhase.Began, frame[0].Phase);

        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxis(20, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL, 5);
        tracker.OnAxisStop(20, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL);
        frame = tracker.EndFrame(TimeSpan.Zero);
        Assert.Single(frame);
        Assert.Equal(ScrollPhase.Ended, frame[0].Phase);

        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxisStop(30, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL);
        Assert.Empty(tracker.EndFrame(TimeSpan.Zero));
    }

    [Fact]
    public void AxisTracker_stop_without_final_motion_emits_zero_ended_event()
    {
        var tracker = new WaylandAxisTracker();
        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxis(10, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL, 5);
        Assert.Single(tracker.EndFrame(TimeSpan.Zero));

        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxisStop(20, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL);
        var frame = tracker.EndFrame(TimeSpan.FromMilliseconds(20));
        Assert.Single(frame);
        Assert.Equal(ScrollPhase.Ended, frame[0].Phase);
        Assert.Equal(0, frame[0].Value);
    }

    [Fact]
    public void AxisTracker_wheel_frames_have_no_synthetic_phase()
    {
        var tracker = new WaylandAxisTracker();
        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_WHEEL);
        tracker.OnAxis(10, WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL, 15);
        tracker.OnAxisDiscrete(WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL, 1);
        var frame = tracker.EndFrame(TimeSpan.Zero);
        Assert.Single(frame);
        Assert.Equal(ScrollPhase.None, frame[0].Phase);
        Assert.Equal(1, frame[0].DiscreteSteps);
    }

    [Fact]
    public void AxisTracker_combined_frame_merges_diagonal_motion_and_waits_for_all_axes_to_stop()
    {
        var tracker = new WaylandAxisTracker();
        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxis(10, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL, 8);
        tracker.OnAxis(10, WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL, -4);
        var f1 = tracker.EndCombinedFrame(TimeSpan.Zero);
        Assert.NotNull(f1);
        Assert.Equal(ScrollPhase.Began, f1!.Value.Phase);
        Assert.Equal(8, f1.Value.VerticalValue);
        Assert.Equal(-4, f1.Value.HorizontalValue);

        var raw = WaylandInput.MapCombinedAxisWheel(
            new Point(20, 30), f1.Value, WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER, PointerButtons.None, KeyModifiers.None);
        Assert.Equal(PointerType.Touch, raw.Device);
        Assert.Equal(WheelDeltaMode.Pixel, raw.WheelDeltaMode);
        Assert.True(raw.PreciseWheel);
        Assert.Equal(4f, raw.WheelDeltaX);
        Assert.Equal(-8f, raw.WheelDeltaY);

        // One axis stops while the other still moves -> stays Changed, does not emit premature Ended.
        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxisStop(20, WaylandNative.WL_POINTER_AXIS_HORIZONTAL_SCROLL);
        tracker.OnAxis(20, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL, 6);
        var f2 = tracker.EndCombinedFrame(TimeSpan.Zero);
        Assert.NotNull(f2);
        Assert.Equal(ScrollPhase.Changed, f2!.Value.Phase);

        // Remaining active axis stops -> emits unified Ended.
        tracker.OnAxisSource(WaylandNative.WL_POINTER_AXIS_SOURCE_FINGER);
        tracker.OnAxisStop(30, WaylandNative.WL_POINTER_AXIS_VERTICAL_SCROLL);
        var f3 = tracker.EndCombinedFrame(TimeSpan.Zero);
        Assert.NotNull(f3);
        Assert.Equal(ScrollPhase.Ended, f3!.Value.Phase);
        Assert.Equal(0, f3.Value.VerticalValue);
        Assert.Equal(0, f3.Value.HorizontalValue);
    }

    [Fact]
    public void Touch_mapping_uses_primary_button_during_contact()
    {
        Assert.Equal((PointerButtons.Left, PointerButtons.Left), WaylandTouchMapping.ButtonsFor(RawPointerEventType.Down));
        Assert.Equal((PointerButtons.None, PointerButtons.Left), WaylandTouchMapping.ButtonsFor(RawPointerEventType.Move));
        Assert.Equal((PointerButtons.Left, PointerButtons.None), WaylandTouchMapping.ButtonsFor(RawPointerEventType.Up));
    }

    [Fact]
    public void Utf16_and_utf8_indices_convert_across_multibyte_text()
    {
        const string text = "a中😀z";
        Assert.Equal(0, WaylandTextInputLogic.Utf16IndexToUtf8ByteIndex(text, 0));
        Assert.Equal(1, WaylandTextInputLogic.Utf16IndexToUtf8ByteIndex(text, 1));
        Assert.Equal(4, WaylandTextInputLogic.Utf16IndexToUtf8ByteIndex(text, 2));
        Assert.Equal(8, WaylandTextInputLogic.Utf16IndexToUtf8ByteIndex(text, 4));
        Assert.Equal(1, WaylandTextInputLogic.Utf8ByteCountToUtf16Length(text, 1, 3));
        Assert.Equal(2, WaylandTextInputLogic.Utf8ByteCountToUtf16Length(text, 2, 4));
    }

    [Fact]
    public void DeleteRange_uses_utf8_byte_counts_around_caret()
    {
        const string document = "ab中文cd";
        int caret = 3; // after 中
        var range = WaylandTextInputLogic.DeleteRange(document, caret, beforeBytes: 3, afterBytes: 3);
        Assert.Equal(new TextInputRange(2, 4), range);
    }

    [Fact]
    public void PreeditSelection_maps_byte_offsets_and_negative_offsets_to_caret_end()
    {
        const string preedit = "ni中";
        Assert.Equal(new TextInputRange(2, 3), WaylandTextInputLogic.PreeditSelection(preedit, 2, 5));
        Assert.Equal(TextInputRange.Caret(preedit.Length), WaylandTextInputLogic.PreeditSelection(preedit, -1, -1));
    }

    [Fact]
    public void SurroundingText_removes_composition_and_adjusts_selection()
    {
        const string document = "hello PREEDIT world";
        var result = WaylandTextInputLogic.CreateSurroundingText(
            document,
            new TextInputRange(16, 16),
            new TextInputRange(6, 13));
        Assert.Equal("hello  world", result.Text);
        Assert.Equal(9, result.CursorUtf16Index);
    }

    [Fact]
    public void SurroundingText_stays_within_protocol_byte_limit()
    {
        string document = new string('中', 3000);
        var result = WaylandTextInputLogic.CreateSurroundingText(document, TextInputRange.Caret(1500), null);
        Assert.True(Encoding.UTF8.GetByteCount(result.Text) <= WaylandTextInputLogic.MaxSurroundingTextBytes);
        Assert.True(result.CursorUtf8Index <= WaylandTextInputLogic.MaxSurroundingTextBytes);
    }

    [Fact]
    public void ContentType_password_maps_to_password_purpose_and_sensitive_hints()
    {
        var (hint, purpose) = WaylandTextInputLogic.MapContentType(new TextInputOptions(TextInputContentType.Password));
        Assert.Equal(8u, purpose);
        Assert.True((hint & 0x80) != 0);
        Assert.True((hint & 0x40) != 0);
    }

    [Fact]
    public void GestureTracker_translates_pinch_rotate_swipe_and_hold_maybegin()
    {
        var tracker = new WaylandGestureTracker();
        var pos = new Point(100, 50);

        var pBegin = tracker.OnPinchBegin(10, fingers: 2, pos, KeyModifiers.None);
        Assert.Equal(RawGestureKind.Pinch, pBegin.Kind);
        Assert.Equal(RawGesturePhase.Began, pBegin.Phase);
        Assert.Equal(1f, pBegin.Scale, 3);

        // 纯缩放不发旋转
        tracker.OnPinchUpdate(20, scale: 1.25, rotationDeltaDegrees: 0.0, pos, KeyModifiers.None, out var pUpd1, out var rUpd1);
        Assert.Equal(1.25f, pUpd1.Scale, 3);
        Assert.Equal(0.25f, pUpd1.DeltaScale, 3);
        Assert.Null(rUpd1);

        // 带旋转分量时同时产出 Rotate(Began -> Ended)
        tracker.OnPinchUpdate(30, scale: 1.5, rotationDeltaDegrees: 12.5, pos, KeyModifiers.Shift, out var pUpd2, out var rUpd2);
        Assert.Equal(1.5f, pUpd2.Scale, 3);
        Assert.NotNull(rUpd2);
        Assert.Equal(RawGesturePhase.Began, rUpd2!.Value.Phase);
        Assert.Equal(12.5f, rUpd2.Value.RotationDegrees, 3);

        tracker.OnPinchEnd(40, cancelled: false, pos, KeyModifiers.None, out var pEnd, out var rEnd);
        Assert.Equal(RawGesturePhase.Ended, pEnd.Phase);
        Assert.NotNull(rEnd);
        Assert.Equal(RawGesturePhase.Ended, rEnd!.Value.Phase);
        Assert.Equal(12.5f, rEnd.Value.RotationDegrees, 3);

        var sBegin = tracker.OnSwipeBegin(50, fingers: 3, pos, KeyModifiers.None);
        var sUpd = tracker.OnSwipeUpdate(60, dx: 24.5, dy: -3.0, pos, KeyModifiers.None);
        var sEnd = tracker.OnSwipeEnd(70, cancelled: true, pos, KeyModifiers.None);
        Assert.Equal(RawGesturePhase.Began, sBegin.Phase);
        Assert.Equal(3, sBegin.FingerCount);
        Assert.Equal(24.5f, sUpd.DeltaX, 3);
        Assert.Equal(-3f, sUpd.DeltaY, 3);
        Assert.Equal(RawGesturePhase.Cancelled, sEnd.Phase);

        var hold = WaylandGestureTracker.OnHoldBegin(80, pos, PointerButtons.None, KeyModifiers.None);
        Assert.Equal(RawPointerEventType.Wheel, hold.Type);
        Assert.Equal(ScrollPhase.MayBegin, hold.ScrollPhase);
    }
}
