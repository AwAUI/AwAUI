using AwAUI.MacOS;

namespace AwAUI.Platform.UnitTests;

public class MacStartupPresentationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_a_submitted_frame_can_flush_and_only_changed_flags_are_restored(bool alreadyTransactional)
    {
        var startup = new MacStartupPresentation(1);
        Assert.True(startup.Pending);
        Assert.True(startup.CanPrepare(1));
        Assert.False(startup.CanPrepare(2));
        startup.Prepare(alreadyTransactional);
        Assert.True(startup.Pending);
        Assert.False(startup.CanPrepare(1));
        Assert.False(startup.CanFlush(1, true, false));
        startup.OnPresented();
        Assert.False(startup.Pending);
        Assert.True(startup.CanFlush(1, true, false));
        Assert.False(startup.CanFlush(1, false, false));
        Assert.Equal(!alreadyTransactional, startup.End(1, false));
        Assert.False(startup.Pending);
        Assert.False(startup.CanFlush(1, true, false));
        Assert.False(startup.End(1, false));
    }

    [Fact]
    public void Unprepared_or_dropped_frame_cannot_flush()
    {
        var startup = new MacStartupPresentation(1);
        startup.OnPresented();
        Assert.False(startup.CanFlush(1, true, false));
        Assert.False(startup.End(1, false));
        startup = new MacStartupPresentation(1);
        startup.Prepare(false);
        Assert.False(startup.CanFlush(1, true, false));
        Assert.True(startup.End(1, false));
        startup.OnPresented();
        Assert.False(startup.Pending);
        Assert.False(startup.CanFlush(1, true, false));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    public void Closing_replacing_the_layer_or_entering_live_resize_skips_flush_and_restore(int layer, bool liveResize)
    {
        var startup = new MacStartupPresentation(1);
        startup.Prepare(false);
        startup.OnPresented();
        Assert.False(startup.CanFlush(layer, true, liveResize));
        Assert.False(startup.End(layer, liveResize));
    }
}
