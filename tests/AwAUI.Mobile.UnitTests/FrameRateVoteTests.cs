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

    [Theory]
    [InlineData(true, 120, 80f, 120f, 120f)]
    [InlineData(false, 120, 30f, 60f, 60f)]
    [InlineData(true, 60, 60f, 60f, 60f)]
    [InlineData(false, 60, 30f, 60f, 60f)]
    [InlineData(true, 0, 60f, 60f, 60f)]
    public void Ios_preferred_frame_rate_range_adapts_to_vote_and_screen_cap(
        bool highRefresh, int maxScreenHz, float expectedMin, float expectedMax, float expectedPreferred)
    {
        var (min, max, preferred) = AwAUI.iOS.IosInputMapping.ResolvePreferredFrameRateRange(highRefresh, maxScreenHz);
        Assert.Equal(expectedMin, min);
        Assert.Equal(expectedMax, max);
        Assert.Equal(expectedPreferred, preferred);
    }

    [Fact]
    public void Ios_display_link_pacing_coalesces_duplicate_target_and_drains_late_frame()
    {
        const double period = 1.0 / 120.0; // 8.333ms

        // 1. 正常按时完成（剩余 7.5ms 裕量）：只阻止相同 TargetTimestamp（60Hz→120Hz 重复拍），下一拍正常渲染
        double minNext = AwAUI.iOS.IosInputMapping.ComputeMinNextTargetTimestamp(
            targetTimestamp: 10.0 + period,
            frameStartTimestamp: 10.0,
            frameEndNow: 10.0 + 0.0008);
        Assert.True(AwAUI.iOS.IosInputMapping.ShouldCoalesceDisplayLinkTick(10.0 + period, minNext));
        Assert.False(AwAUI.iOS.IosInputMapping.ShouldCoalesceDisplayLinkTick(10.0 + 2 * period, minNext));

        // 2. 因 nextDrawable 阻塞在目标前 0.1ms 才提交：跳过被占用的下一拍，再下一拍恢复 120Hz
        double drainMinNext = AwAUI.iOS.IosInputMapping.ComputeMinNextTargetTimestamp(
            targetTimestamp: 10.0 + period,
            frameStartTimestamp: 10.0,
            frameEndNow: 10.0 + period - 0.0001);
        Assert.True(AwAUI.iOS.IosInputMapping.ShouldCoalesceDisplayLinkTick(10.0 + 2 * period, drainMinNext));
        Assert.False(AwAUI.iOS.IosInputMapping.ShouldCoalesceDisplayLinkTick(10.0 + 3 * period, drainMinNext));

        // 3. 时钟域不一致时仅保留重复拍保护，不误伤正常帧
        double fallbackMinNext = AwAUI.iOS.IosInputMapping.ComputeMinNextTargetTimestamp(
            targetTimestamp: 10.0 + period,
            frameStartTimestamp: 10.0,
            frameEndNow: 100.0);
        Assert.True(AwAUI.iOS.IosInputMapping.ShouldCoalesceDisplayLinkTick(10.0 + period, fallbackMinNext));
        Assert.False(AwAUI.iOS.IosInputMapping.ShouldCoalesceDisplayLinkTick(10.0 + 2 * period, fallbackMinNext));
    }
}
