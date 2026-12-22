using AwAUI.Mobile;
using Xunit;

namespace AwAUI.Mobile.UnitTests;

public class FrameRateVoteTests
{
    const long Ms = 1_000_000;

    [Fact]
    public void Continuous_frames_raise_once_and_idle_withdraws()
    {
        var vote = new FrameRateVote();
        Assert.False(vote.OnFrame(1000 * Ms));   // 单独一帧（例如时钟走字）不升频
        Assert.True(vote.OnFrame(1016 * Ms));
        Assert.False(vote.OnFrame(1024 * Ms));
        Assert.False(vote.OnIdleCheck(1500 * Ms));
        Assert.True(vote.OnIdleCheck(2024 * Ms));
        Assert.False(vote.Raised);
        Assert.False(vote.OnIdleCheck(4000 * Ms));
    }

    [Fact]
    public void Sparse_frames_never_raise()
    {
        var vote = new FrameRateVote();
        for (int i = 0; i < 10; i++) Assert.False(vote.OnFrame(i * 500 * Ms));
    }

    [Fact]
    public void A_new_surface_votes_again()
    {
        var vote = new FrameRateVote();
        vote.OnFrame(0);
        Assert.True(vote.OnFrame(16 * Ms));
        vote.Reset();
        Assert.True(vote.OnFrame(32 * Ms));
    }
}
