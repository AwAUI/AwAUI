using System.Collections.Generic;
using AwAUI.Framebuffer;
using AwAUI.Platform;
using static AwAUI.Framebuffer.FramebufferNative;

namespace AwAUI.Platform.UnitTests;

public class FramebufferTouchTests
{
    [Fact]
    public void Legacy_touch_sequence_emits_down_move_and_up()
    {
        var decoder = new FramebufferTouchDecoder(100, 50, FramebufferTouchMode.Legacy,
            new FramebufferNative.FbInputAbsInfo { Minimum = 0, Maximum = 1000 },
            new FramebufferNative.FbInputAbsInfo { Minimum = 0, Maximum = 500 },
            new FramebufferNative.FbInputAbsInfo { Minimum = 0, Maximum = 255 });
        var events = new List<RawPointerEvent>();

        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_X, 500);
        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_Y, 250);
        Send(decoder, events, FramebufferNative.EV_KEY, FramebufferNative.BTN_TOUCH, 1);
        Send(decoder, events, FramebufferNative.EV_SYN, FramebufferNative.SYN_REPORT, 0);
        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_X, 1000);
        Send(decoder, events, FramebufferNative.EV_SYN, FramebufferNative.SYN_REPORT, 0);
        Send(decoder, events, FramebufferNative.EV_KEY, FramebufferNative.BTN_TOUCH, 0);
        Send(decoder, events, FramebufferNative.EV_SYN, FramebufferNative.SYN_REPORT, 0);

        Assert.Collection(events,
            e =>
            {
                Assert.Equal(RawPointerEventType.Down, e.Type);
                Assert.Equal(PointerType.Touch, e.Device);
                Assert.Equal(49.5f, e.Position.X);
                Assert.Equal(24.5f, e.Position.Y);
                Assert.Equal(PointerButtons.Left, e.Buttons);
            },
            e =>
            {
                Assert.Equal(RawPointerEventType.Move, e.Type);
                Assert.Equal(99f, e.Position.X);
                Assert.Equal(PointerButtons.Left, e.Buttons);
            },
            e =>
            {
                Assert.Equal(RawPointerEventType.Up, e.Type);
                Assert.Equal(PointerButtons.None, e.Buttons);
            });
    }

    [Fact]
    public void Type_b_tracking_id_creates_a_stable_pointer_id()
    {
        var decoder = new FramebufferTouchDecoder(10, 10, FramebufferTouchMode.TypeB,
            new FramebufferNative.FbInputAbsInfo { Minimum = 0, Maximum = 9 },
            new FramebufferNative.FbInputAbsInfo { Minimum = 0, Maximum = 9 },
            default);
        var events = new List<RawPointerEvent>();

        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_MT_SLOT, 0);
        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_MT_TRACKING_ID, 17);
        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_MT_POSITION_X, 9);
        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_MT_POSITION_Y, 9);
        Send(decoder, events, FramebufferNative.EV_SYN, FramebufferNative.SYN_REPORT, 0);
        Send(decoder, events, FramebufferNative.EV_ABS, FramebufferNative.ABS_MT_TRACKING_ID, -1);
        Send(decoder, events, FramebufferNative.EV_SYN, FramebufferNative.SYN_REPORT, 0);

        Assert.Equal(2, events.Count);
        Assert.Equal(18, events[0].PointerId);
        Assert.Equal(18, events[1].PointerId);
        Assert.Equal(RawPointerEventType.Down, events[0].Type);
        Assert.Equal(RawPointerEventType.Up, events[1].Type);
        Assert.Equal(9f, events[0].Position.X);
        Assert.Equal(9f, events[0].Position.Y);
    }

    [Fact]
    public void Probe_requires_a_legacy_touch_key_or_complete_type_b_axes()
    {
        var keys = Bits(BTN_TOUCH);
        var legacy = Bits(ABS_X, ABS_Y);
        Assert.Null(FramebufferInputDevice.SelectTouchMode(legacy, []));
        Assert.Equal(FramebufferTouchMode.Legacy, FramebufferInputDevice.SelectTouchMode(legacy, keys));
        Assert.Equal(FramebufferTouchMode.Legacy, FramebufferInputDevice.SelectTouchMode(legacy, Bits(BTN_TOOL_FINGER)));
        var typeA = Bits(ABS_X, ABS_Y, ABS_MT_POSITION_X, ABS_MT_POSITION_Y, ABS_MT_TRACKING_ID);
        Assert.Null(FramebufferInputDevice.SelectTouchMode(typeA, keys));
        Assert.Null(FramebufferInputDevice.SelectTouchMode(Bits(ABS_MT_POSITION_X, ABS_MT_POSITION_Y, ABS_MT_SLOT), keys));
        var typeB = Bits(ABS_MT_SLOT, ABS_MT_TRACKING_ID, ABS_MT_POSITION_X, ABS_MT_POSITION_Y);
        Assert.Equal(FramebufferTouchMode.TypeB, FramebufferInputDevice.SelectTouchMode(typeB, []));

        static byte[] Bits(params ushort[] codes)
        {
            var bits = new byte[64];
            foreach (var code in codes) bits[code / 8] |= (byte)(1 << (code % 8));
            return bits;
        }
    }

    [Fact]
    public void Type_b_ignores_legacy_axes_keys_and_other_slots()
    {
        var decoder = Decoder(FramebufferTouchMode.TypeB);
        var events = new List<RawPointerEvent>();
        Send(decoder, events, EV_KEY, BTN_TOUCH, 1);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_ABS, ABS_MT_TRACKING_ID, 4);
        Send(decoder, events, EV_ABS, ABS_MT_POSITION_X, 50);
        Send(decoder, events, EV_ABS, ABS_MT_POSITION_Y, 25);
        Send(decoder, events, EV_ABS, ABS_X, 500);
        Send(decoder, events, EV_ABS, ABS_Y, 250);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_ABS, ABS_MT_SLOT, 1);
        Send(decoder, events, EV_ABS, ABS_MT_TRACKING_ID, 5);
        Send(decoder, events, EV_ABS, ABS_MT_POSITION_X, 95);
        Send(decoder, events, EV_KEY, BTN_TOUCH, 0);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        var down = Assert.Single(events);
        Assert.Equal(RawPointerEventType.Down, down.Type);
        Assert.Equal(5, down.PointerId);
        Assert.Equal(new Point(50, 25), down.Position);
    }

    [Fact]
    public void Dropped_legacy_report_cancels_at_last_position_and_requires_fresh_press()
    {
        var decoder = Decoder(FramebufferTouchMode.Legacy);
        var events = new List<RawPointerEvent>();
        Send(decoder, events, EV_ABS, ABS_X, 25);
        Send(decoder, events, EV_ABS, ABS_MT_POSITION_X, 75);
        Send(decoder, events, EV_ABS, ABS_MT_TRACKING_ID, 8);
        Send(decoder, events, EV_KEY, BTN_TOUCH, 1);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_ABS, ABS_X, 60);
        Send(decoder, events, EV_SYN, SYN_DROPPED, 0);
        Send(decoder, events, EV_KEY, BTN_TOUCH, 0);
        Send(decoder, events, EV_KEY, BTN_TOUCH, 1);
        Assert.True(Send(decoder, events, EV_SYN, SYN_REPORT, 0));
        decoder.Resynchronize(0, 50, 75);
        Send(decoder, events, EV_ABS, ABS_Y, 25);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_KEY, BTN_TOUCH, 0);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_KEY, BTN_TOUCH, 1);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Assert.Equal([RawPointerEventType.Down, RawPointerEventType.Cancel, RawPointerEventType.Down],
            events.Select(e => e.Type));
        Assert.Equal(1, events[1].PointerId);
        Assert.Equal(PointerButtons.None, events[1].Buttons);
        Assert.Equal(new Point(25, 0), events[1].Position);
        Assert.Equal(new Point(50, 25), events[2].Position);
    }

    [Fact]
    public void Legacy_finger_key_ignores_other_buttons_and_a_release_after_cancellation()
    {
        var decoder = new FramebufferTouchDecoder(10, 10, FramebufferTouchMode.Legacy,
            new() { Maximum = 9 }, new() { Maximum = 9 }, default, BTN_TOOL_FINGER);
        var events = new List<RawPointerEvent>();
        Send(decoder, events, EV_KEY, BTN_TOOL_FINGER, 1);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_KEY, BTN_TOUCH, 0);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        decoder.Cancel(events.Add);
        Send(decoder, events, EV_KEY, BTN_TOOL_FINGER, 0);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Assert.Equal([RawPointerEventType.Down, RawPointerEventType.Cancel], events.Select(e => e.Type));
    }

    [Fact]
    public void Type_b_recovers_current_slot_and_disconnect_cancels_only_once()
    {
        var decoder = Decoder(FramebufferTouchMode.TypeB);
        var events = new List<RawPointerEvent>();
        Send(decoder, events, EV_ABS, ABS_MT_TRACKING_ID, 17);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_SYN, SYN_DROPPED, 0);
        Send(decoder, events, EV_ABS, ABS_MT_TRACKING_ID, -1);
        Assert.True(Send(decoder, events, EV_SYN, SYN_REPORT, 0));
        decoder.Resynchronize(1, 25, 50);
        Send(decoder, events, EV_ABS, ABS_MT_TRACKING_ID, 19);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        Send(decoder, events, EV_ABS, ABS_MT_SLOT, 0);
        Send(decoder, events, EV_ABS, ABS_MT_TRACKING_ID, 20);
        Send(decoder, events, EV_SYN, SYN_REPORT, 0);
        decoder.Cancel(events.Add);
        decoder.Cancel(events.Add);
        Assert.Equal([RawPointerEventType.Down, RawPointerEventType.Cancel, RawPointerEventType.Down, RawPointerEventType.Cancel],
            events.Select(e => e.Type));
        Assert.Equal([18L, 18L, 21L, 21L], events.Select(e => e.PointerId));
        Assert.Equal(new Point(25, 50), events[3].Position);
    }

    static FramebufferTouchDecoder Decoder(FramebufferTouchMode mode) =>
        new(101, 101, mode, new() { Maximum = 100 }, new() { Maximum = 100 }, default);

    static bool Send(FramebufferTouchDecoder decoder, List<RawPointerEvent> events,
        ushort type, ushort code, int value) =>
        decoder.Process(new FramebufferInputEvent(type, code, value), events.Add);
}
