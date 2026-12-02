using System.Text;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public class WaylandInputLogicTests
{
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
}
