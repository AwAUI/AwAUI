using AwAUI.Mobile;

namespace AwAUI.Mobile.UnitTests;

public class MobileFrameDemandTests
{
    [Fact]
    public void Many_producers_need_one_platform_wakeup_per_tick()
    {
        var demand = new MobileFrameDemand();
        int wakes = 0;
        for (int tick = 1; tick <= 120; tick++)
        {
            Parallel.For(0, 64, _ =>
            {
                if (demand.TryRequest()) Interlocked.Increment(ref wakes);
            });
            Assert.Equal(tick, wakes);
            Assert.True(demand.Requested);
            Assert.True(demand.TryConsume());
            Assert.False(demand.TryConsume());
        }
    }

    [Fact]
    public void Pause_discards_stale_work_until_the_window_can_present_again()
    {
        var demand = new MobileFrameDemand();
        Assert.True(demand.TryRequest());
        demand.Pause();
        Assert.False(demand.Requested);
        Assert.False(demand.TryConsume());
        Assert.False(demand.TryRequest());
        demand.Resume();
        Assert.True(demand.TryRequest());
        demand.Resume(); // SurfaceCreated 和 Foreground 可能连续到达。
        Assert.True(demand.TryConsume());
        Assert.True(demand.TryRequest()); // 帧内重入为下一帧排队。
        Assert.False(demand.TryRequest());
        Assert.True(demand.TryConsume());
    }
}
