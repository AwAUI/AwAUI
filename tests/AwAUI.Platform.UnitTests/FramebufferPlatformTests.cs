using AwAUI.Framebuffer;

namespace AwAUI.Platform.UnitTests;

public class FramebufferPlatformTests
{
    [Fact]
    public void Explicit_shutdown_keeps_dispatching_without_a_window()
    {
        var platform = new FramebufferPlatform { ExitOnLastWindowClose = false };
        bool dispatched = false;
        using var watchdog = new Timer(_ => platform.Exit(), null, 5000, Timeout.Infinite);
        using var post = new Timer(_ => platform.Dispatcher.Post(() =>
        {
            dispatched = platform.Dispatcher.CheckAccess();
            platform.Exit();
        }));
        platform.Dispatcher.Post(() => post.Change(30, Timeout.Infinite));
        platform.Run();
        Assert.True(dispatched);
    }

    [Fact]
    public void Default_shutdown_returns_without_waiting_for_a_window()
    {
        var platform = new FramebufferPlatform();
        bool dispatched = false;
        platform.Dispatcher.Post(() => dispatched = true);
        platform.Run();
        Assert.False(dispatched);
    }

    [Theory]
    [InlineData(0, 100, 116)]   // first frame
    [InlineData(116, 117, 132)] // small poll overshoot
    [InlineData(132, 148, 164)] // a full frame behind
    [InlineData(164, 500, 516)] // idle
    public void Frame_deadline_preserves_cadence_or_restarts_at_frame_start(long due, long start, long expected)
    {
        Assert.Equal(expected, FramebufferPlatform.NextFrameDeadline(due, start, 16));
    }
}
