using AwAUI.MacOS;

namespace AwAUI.Platform.UnitTests;

public class MacFrameClockStartupTests
{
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
