using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Framebuffer;
using static AwAUI.Framebuffer.FramebufferNative;

namespace AwAUI.Platform.UnitTests;

public class FramebufferMouseTests
{
    readonly FramebufferMouseDecoder _decoder = new(new PixelSize(1024, 600));
    readonly List<RawPointerEvent> _events = new();
    void Send(ushort type, ushort code, int value) =>
        _decoder.Process(new FramebufferInputEvent(type, code, value), _events.Add);
    void Sync() => Send(EV_SYN, SYN_REPORT, 0);

    [Fact]
    public void Combines_axes_and_dispatches_move_before_button_at_report_position()
    {
        Send(EV_KEY, BTN_LEFT, 1);
        Send(EV_REL, REL_Y, -120);
        Send(EV_REL, REL_X, 60);
        Send(EV_REL, REL_X, 10);
        Assert.Empty(_events);
        Sync();
        Assert.Equal(2, _events.Count);
        Assert.Equal(RawPointerEventType.Move, _events[0].Type);
        Assert.Equal(PointerButtons.None, _events[0].Buttons);
        Assert.Equal(RawPointerEventType.Down, _events[1].Type);
        Assert.Equal(PointerButtons.Left, _events[1].Buttons);
        Assert.All(_events, e =>
        {
            Assert.Equal(PointerType.Mouse, e.Device);
            Assert.Equal(0, e.PointerId);
            Assert.Equal(new Point(582, 180), e.Position);
        });
    }

    [Fact]
    public void Drag_clamps_without_overflow_and_releases_only_changed_button()
    {
        Send(EV_KEY, BTN_RIGHT, 1);
        Send(EV_KEY, BTN_LEFT, 1);
        Send(EV_KEY, BTN_LEFT, 2);
        Sync();
        Send(EV_REL, REL_X, int.MaxValue);
        Send(EV_REL, REL_Y, int.MinValue);
        Sync();
        Send(EV_KEY, BTN_LEFT, 0);
        Sync();
        Assert.Equal(4, _events.Count);
        Assert.Equal(new Point(1023, 0), _events[2].Position);
        Assert.Equal(PointerButtons.Left | PointerButtons.Right, _events[2].Buttons);
        Assert.Equal(PointerButtons.Left, _events[3].ChangedButton);
        Assert.Equal(PointerButtons.Right, _events[3].Buttons);
        Assert.Equal(RawPointerEventType.Up, _events[3].Type);
    }

    [Fact]
    public void Wheel_uses_logical_pixels_up_and_left_positive()
    {
        Send(EV_REL, REL_WHEEL, 2);
        Send(EV_REL, REL_HWHEEL, 1);
        Sync();
        Sync();
        var e = Assert.Single(_events);
        Assert.Equal(RawPointerEventType.Wheel, e.Type);
        Assert.Equal(WheelDeltaMode.Line, e.WheelDeltaMode);
        Assert.Equal(WheelDeltas.NotchesToPixels(2, 3), e.WheelDeltaY);
        Assert.Equal(-WheelDeltas.NotchesToPixels(1, 3), e.WheelDeltaX);
    }

    [Fact]
    public void Dropped_report_and_disconnect_cancel_drag_without_click()
    {
        Send(EV_KEY, BTN_MIDDLE, 1);
        Sync();
        Send(EV_REL, REL_X, 20);
        Send(EV_SYN, SYN_DROPPED, 0);
        Send(EV_KEY, BTN_LEFT, 1);
        Sync();
        Assert.Equal(new Point(512, 300), _decoder.Position);
        Assert.Equal(RawPointerEventType.Cancel, _events[1].Type);
        Send(EV_KEY, BTN_SIDE, 1);
        Sync();
        _decoder.Disconnect(_events.Add);
        Assert.Equal(5, _events.Count);
        Assert.Equal(PointerButtons.X1, _events[2].Buttons);
        Assert.Equal(RawPointerEventType.Cancel, _events[3].Type);
        Assert.Equal(RawPointerEventType.Leave, _events[4].Type);
        Assert.Equal(PointerButtons.None, _decoder.Buttons);
    }

    [Fact]
    public void Only_relative_xy_with_a_mouse_button_qualifies()
    {
        var keys = new byte[64];
        Assert.False(FramebufferInputDevice.IsMouse([3], keys));
        keys[BTN_LEFT / 8] = 1;
        Assert.False(FramebufferInputDevice.IsMouse([0x40], keys));
        Assert.True(FramebufferInputDevice.IsMouse([0x43, 1], keys));
    }

    [Fact]
    public void Evdev_layout_uses_two_native_words_even_with_64_bit_libc_time()
    {
        int timestamp = IntPtr.Size == 4 ? 8 : 16;
        Assert.Equal(timestamp, Marshal.OffsetOf<FramebufferInputDevice.InputEvent>(nameof(FramebufferInputDevice.InputEvent.Type)).ToInt32());
        Assert.Equal(timestamp + 4, Marshal.OffsetOf<FramebufferInputDevice.InputEvent>(nameof(FramebufferInputDevice.InputEvent.Value)).ToInt32());
        Assert.Equal(timestamp + 8, Marshal.SizeOf<FramebufferInputDevice.InputEvent>());
    }

    [Theory]
    [InlineData(CursorShape.Hand)]
    [InlineData(CursorShape.Arrow)]
    public void Cursor_is_clipped_at_screen_edges(CursorShape shape)
    {
        var screen = new PixelRect(0, 0, 1024, 600);
        var bounds = FramebufferCursor.Bounds(new Point(1023, 599), shape);
        Assert.Equal(1, bounds.Intersect(screen).Height);
        var rows = FramebufferCursor.Pixels(shape);
        Assert.Equal(bounds.Height, rows.Length);
        foreach (var row in rows) Assert.True(row.Length <= bounds.Width);
        Assert.Equal(0, FramebufferCursor.Bounds(default, shape).Intersect(screen).X);
    }
}
