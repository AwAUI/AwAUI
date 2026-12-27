using AwAUI.Linux.Gtk;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

public class GtkInputTests
{
    [Theory]
    [InlineData(false, 6, true)]
    [InlineData(true, 4, true)]
    [InlineData(true, 6, false)]
    [InlineData(false, 4, false)]
    [InlineData(true, 0, false)]
    public void Smooth_scroll_only_marks_a_touchpad_for_the_matching_gdk_version(bool gtk4, int source, bool touchpad)
    {
        var input = new GtkInput();
        bool identified = GtkInput.IsTouchpad(gtk4, source);
        Assert.Equal(touchpad, identified);
        var scroll = input.Wheel(null, 0, 1, pixels: true, KeyModifiers.None, default, identified);
        Assert.Equal(touchpad ? PointerType.Touch : PointerType.Mouse, scroll.Device);
        Assert.Equal(ScrollPhase.None, scroll.ScrollPhase);
        Assert.Equal(-1f, scroll.WheelDeltaY);
        var stop = input.Wheel(null, 0, 0, pixels: false, KeyModifiers.None, default, identified, stop: true);
        Assert.Equal(touchpad ? ScrollPhase.Ended : ScrollPhase.None, stop.ScrollPhase);
        Assert.Equal(touchpad, stop.PreciseWheel);
    }

    [Theory]
    [InlineData(1, PointerButtons.Left)]
    [InlineData(2, PointerButtons.Middle)]
    [InlineData(3, PointerButtons.Right)]
    [InlineData(8, PointerButtons.X1)]
    [InlineData(9, PointerButtons.X2)]
    public void Click_reports_changed_button_and_post_event_state(uint button, PointerButtons expected)
    {
        var input = new GtkInput();
        var position = new Point(12.5f, 34.75f);
        var down = input.Button(true, button, position, KeyModifiers.Shift, default);
        var up = input.Button(false, button, position, KeyModifiers.Shift, default);

        Assert.NotNull(down);
        Assert.Equal(RawPointerEventType.Down, down.Value.Type);
        Assert.Equal(position, down.Value.Position);
        Assert.Equal(KeyModifiers.Shift, down.Value.Modifiers);
        Assert.Equal(expected, down.Value.ChangedButton);
        Assert.Equal(expected, down.Value.Buttons);
        Assert.NotNull(up);
        Assert.Equal(RawPointerEventType.Up, up.Value.Type);
        Assert.Equal(expected, up.Value.ChangedButton);
        Assert.Equal(PointerButtons.None, up.Value.Buttons);
    }

    [Fact]
    public void Drag_keeps_other_buttons_until_cancel_and_ignores_late_release()
    {
        var input = new GtkInput();
        input.Button(true, 1, default, default, default);
        input.Button(true, 3, default, default, default);
        var move = input.Pointer(RawPointerEventType.Move, new Point(20, 30), default, default);
        Assert.Equal(PointerButtons.Left | PointerButtons.Right, move.Buttons);
        Assert.Equal(PointerButtons.Left, input.Button(false, 3, move.Position, default, default)?.Buttons);

        var cancel = input.Cancel(default);
        Assert.NotNull(cancel);
        Assert.Equal(RawPointerEventType.Cancel, cancel.Value.Type);
        Assert.Equal(move.Position, cancel.Value.Position);
        Assert.Equal(PointerButtons.None, cancel.Value.Buttons);
        Assert.Null(input.Button(false, 1, default, default, default));
        Assert.Null(input.Cancel(default));
    }

    [Fact]
    public void Wheel_preserves_surface_pixels_and_converts_notches()
    {
        var input = new GtkInput();
        var position = new Point(12, 30);
        input.Pointer(RawPointerEventType.Move, position, default, default);
        var wheel = input.Wheel(null, -1, 0.5, false, KeyModifiers.Control, default);
        Assert.Equal(position, wheel.Position);
        Assert.Equal(WheelDeltaMode.Line, wheel.WheelDeltaMode);
        Assert.False(wheel.PreciseWheel);
        Assert.Equal(100f, wheel.WheelDeltaX);
        Assert.Equal(-50f, wheel.WheelDeltaY);
        Assert.Equal(KeyModifiers.Control, wheel.Modifiers);

        var smooth = input.Wheel(new Point(20, 42), 0.25, -3.5, true, default, default);
        Assert.Equal(new Point(20, 42), smooth.Position);
        Assert.True(smooth.PreciseWheel);
        Assert.Equal(WheelDeltaMode.Pixel, smooth.WheelDeltaMode);
        Assert.Equal(-0.25f, smooth.WheelDeltaX);
        Assert.Equal(3.5f, smooth.WheelDeltaY);
    }

    [Fact]
    public void Wheel_during_drag_uses_the_pointer_state_of_its_own_window()
    {
        var first = new GtkInput();
        var second = new GtkInput();
        first.Button(true, 1, new Point(18, 30), default, default);
        second.Pointer(RawPointerEventType.Enter, new Point(54, 60), default, default);

        var drag = first.Wheel(null, 0, 1, false, default, default);
        var hover = second.Wheel(null, 0, 1, false, default, default);
        Assert.Equal(new Point(18, 30), drag.Position);
        Assert.Equal(PointerButtons.Left, drag.Buttons);
        Assert.Equal(new Point(54, 60), hover.Position);
        Assert.Equal(PointerButtons.None, hover.Buttons);
    }

    [Fact]
    public void Key_tracks_layout_and_repeat_until_release_or_focus_loss()
    {
        var input = new GtkInput();
        var first = input.Key(true, 38, 'q', "q", default, default);
        Assert.Equal(PhysicalKey.KeyA, first.Key);
        Assert.Equal("q", first.LogicalKey);
        Assert.False(first.IsRepeat);
        Assert.True(input.Key(true, 38, 'q', "q", default, default).IsRepeat);
        Assert.Equal(RawKeyEventType.Up, input.Key(false, 38, 'q', "q", default, default).Type);
        Assert.False(input.Key(true, 38, 'q', "q", default, default).IsRepeat);
        input.ClearKeys();
        Assert.False(input.Key(true, 38, 'q', "q", default, default).IsRepeat);
    }

    [Fact]
    public void Modifiers_follow_the_key_transition_and_distinguish_alt_graph()
    {
        var input = new GtkInput();
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Shift, GtkInput.Modifiers(5));
        Assert.Equal(KeyModifiers.Meta, GtkInput.Modifiers(1 << 26));
        Assert.Equal(KeyModifiers.Shift, input.Key(true, 50, 0xffe1, null, default, default).Modifiers);
        Assert.Equal(KeyModifiers.None, input.Key(false, 50, 0xffe1, null, KeyModifiers.Shift, default).Modifiers);
        Assert.Equal(KeyModifiers.AltGraph, input.Key(true, 108, 0xfe03, null, default, default).Modifiers);
    }
}
