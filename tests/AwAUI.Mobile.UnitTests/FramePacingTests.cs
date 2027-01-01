using AwAUI.Samples.MobileBench;

namespace AwAUI.Mobile.UnitTests;

public class FramePacingTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(999, 990, 999)]
    [InlineData(1000, 990, 999)]
    [InlineData(1001, 991, 1000)]
    [InlineData(2000, 1980, 1998)]
    public void Tail_percentiles_use_nearest_rank_and_keep_the_maximum(int count, int p99, int p999)
    {
        var stats = FramePacing.Statistics(Enumerable.Range(1, count).Reverse().Select(x => (double)x).ToList());
        Assert.Equal(p99, stats.P99);
        Assert.Equal(p999, stats.P999);
        Assert.Equal(count, stats.Max);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(144)]
    public void N_measured_frames_use_N_intervals_at_the_requested_rate(int hz)
    {
        var pacing = new FramePacing(hz, 120);
        var start = TimeSpan.FromDays(2);
        pacing.Begin(start);
        for (int i = 1; i <= 120; i++)
            pacing.Add(start + TimeSpan.FromSeconds((double)i / hz), 1, true);
        Assert.Equal(120, pacing.Intervals);
        Assert.Equal(120, pacing.Rendered);
        Assert.Equal(0, pacing.MissedTicks);
        Assert.Equal(1000.0 / hz, pacing.IntervalStats().P99, 3);
    }

    [Fact]
    public void Regressing_clock_does_not_invent_a_second_gap()
    {
        var pacing = new FramePacing(120, 3);
        pacing.Begin(TimeSpan.FromMilliseconds(100));
        pacing.Add(TimeSpan.FromMilliseconds(108.33), 1, true);
        pacing.Add(TimeSpan.FromMilliseconds(99), 1, true);
        pacing.Add(TimeSpan.FromMilliseconds(116.66), 1, true);
        Assert.Equal(1, pacing.InvalidIntervals);
        Assert.Equal(2, pacing.Intervals);
        Assert.Equal(0, pacing.MissedTicks);
        Assert.Equal(TimeSpan.FromMilliseconds(100), pacing.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(116.66), pacing.End);
        Assert.Throws<ArgumentOutOfRangeException>(() => new FramePacing(0, 1));
    }

    [Fact]
    public void Slow_work_skipped_ticks_and_no_new_content_are_independent()
    {
        var pacing = new FramePacing(120, 4);
        pacing.Begin(TimeSpan.Zero);
        pacing.Add(TimeSpan.FromMilliseconds(8.33), 10, true);
        pacing.Add(TimeSpan.FromMilliseconds(33.33), 1, true);
        pacing.Add(TimeSpan.FromMilliseconds(41.67), 0.1, false);
        pacing.Add(TimeSpan.FromMilliseconds(41.67), 1, true);
        Assert.Equal(1, pacing.OverBudget);
        Assert.Equal(2, pacing.MissedTicks);
        Assert.Equal(3, pacing.Rendered);
        Assert.Equal(1, pacing.InvalidIntervals);
        Assert.Equal(25, pacing.IntervalStats().P99, 3);
        pacing.Begin(TimeSpan.FromHours(1));
        Assert.Equal(0, pacing.Intervals);
        Assert.Equal(0, pacing.MissedTicks);
        Assert.Equal(0, pacing.OverBudget);
        Assert.Equal(0, pacing.Rendered);
        Assert.Equal(0, pacing.InvalidIntervals);
    }
}
