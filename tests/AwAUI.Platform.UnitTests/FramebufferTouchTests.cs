using System.Collections.Generic;
using AwAUI.Framebuffer;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

public class FramebufferTouchTests
{
    [Fact]
    public void Legacy_touch_sequence_emits_down_move_and_up()
    {
        var decoder = new FramebufferTouchDecoder(100, 50,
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
        var decoder = new FramebufferTouchDecoder(10, 10,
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

    static void Send(FramebufferTouchDecoder decoder, List<RawPointerEvent> events,
        ushort type, ushort code, int value) =>
        decoder.Process(new FramebufferInputEvent(type, code, value), events.Add);
}
