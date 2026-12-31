using AwAUI.MacOS;

namespace AwAUI.Platform.UnitTests;

public class MacFrameClockStartupTests
{
    [Fact]
    public void Metal_resize_before_show_must_not_consume_the_first_frame()
    {
        var clock = new MacFrameClockStartup { Initialized = true };
        Assert.True(clock.DeferFrameUntilShow(metal: true, visible: false));
        Assert.False(clock.NeedsClock(true, metal: true));
        Assert.False(clock.DeferFrameUntilShow(metal: false, visible: false));

        // Show 同步出帧时还没有 DidShow；后续隐藏再激活不属于启动过程。
        Assert.False(clock.DeferFrameUntilShow(metal: true, visible: true));
        clock.DidShow();
        Assert.False(clock.DeferFrameUntilShow(metal: true, visible: false));
    }

    [Fact]
    public void Static_metal_window_needs_no_display_link()
    {
        var clock = new MacFrameClockStartup();
        Assert.False(clock.NeedsClock(true, metal: true));
        clock.DidShow();
        Assert.False(clock.NeedsClock(false, metal: true));
        Assert.False(clock.Initialized);
    }

    [Fact]
    public void Request_during_first_present_or_after_unocclusion_starts_the_clock()
    {
        var clock = new MacFrameClockStartup();
        Assert.False(clock.NeedsClock(true, metal: true));
        clock.DidShow();
        Assert.True(clock.NeedsClock(true, metal: true));
        Assert.False(clock.NeedsClock(false, metal: true));
        clock.DidShow();
        Assert.True(clock.NeedsClock(true, metal: true));
    }

    [Fact]
    public void Software_frames_can_request_a_clock_before_show()
    {
        var clock = new MacFrameClockStartup();
        Assert.True(clock.NeedsClock(true, metal: false));
        Assert.False(clock.NeedsClock(false, metal: false));
    }
}
