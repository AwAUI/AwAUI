using AwAUI.Mobile;

namespace AwAUI.Mobile.UnitTests;

public class MobileDispatchQueueTests
{
    [Fact]
    public void Busy_callback_yields_to_the_looper_without_reordering_reentrant_posts()
    {
        long clock = 0;
        int wakes = 0;
        var log = new List<int>();
        var queue = new MobileDispatchQueue(() => { wakes++; return true; }, () => clock);
        queue.Post(() =>
        {
            log.Add(1);
            queue.Post(() => log.Add(3));
            Assert.Equal(1, wakes);
            clock += MobileDispatchQueue.SliceTicks;
        });
        queue.Post(() => log.Add(2));
        queue.Drain();
        Assert.Equal(new[] { 1 }, log);
        Assert.Equal(2, wakes);
        queue.Drain();
        Assert.Equal(new[] { 1, 2, 3 }, log);
        Assert.Equal(2, wakes);
    }

    [Fact]
    public void Many_producers_and_a_frozen_clock_still_yield_once_per_batch()
    {
        int wakes = 0;
        int[] runs = new int[MobileDispatchQueue.MaxBatch * 3 + 1];
        var queue = new MobileDispatchQueue(() => { Interlocked.Increment(ref wakes); return true; }, () => 0);
        Parallel.For(0, runs.Length, i => queue.Post(() => runs[i]++));
        Assert.Equal(1, wakes);
        queue.Drain();
        Assert.Equal(MobileDispatchQueue.MaxBatch, runs.Sum());
        Assert.Equal(2, wakes);
        queue.Drain();
        queue.Drain();
        queue.Drain();
        Assert.Equal(4, wakes);
        Assert.All(runs, n => Assert.Equal(1, n));
    }

    [Fact]
    public void Rejected_wake_and_throwing_callback_do_not_latch_the_scheduled_flag()
    {
        int wakes = 0, ran = 0;
        var queue = new MobileDispatchQueue(() => ++wakes != 1, () => 0);
        Assert.Throws<ArgumentNullException>(() => queue.Post(null!));
        queue.Post(() => throw new InvalidOperationException());
        queue.Post(() => ran++);
        Assert.Equal(2, wakes);
        Assert.Throws<InvalidOperationException>(queue.Drain);
        Assert.Equal(3, wakes);
        queue.Drain();
        Assert.Equal(1, ran);
        Assert.Equal(3, wakes);
    }
}
