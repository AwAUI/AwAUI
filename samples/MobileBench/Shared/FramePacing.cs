using System;
using System.Collections.Generic;

namespace AwAUI.Samples.MobileBench;

/// <summary>帧钟间隔、工作预算和渲染目标拒绝提交是三个不同的指标。只在测量结束后排序。</summary>
internal sealed class FramePacing(int targetHz, int capacity)
{
    readonly double _budgetMs = targetHz > 0 ? 1000.0 / targetHz : throw new ArgumentOutOfRangeException(nameof(targetHz));
    readonly List<double> _intervals = new(capacity);
    public TimeSpan Start { get; private set; }
    public TimeSpan End { get; private set; }

    public int OverBudget { get; private set; }
    public long MissedTicks { get; private set; }
    public int InvalidIntervals { get; private set; }
    public int Rendered { get; private set; }
    public int Intervals => _intervals.Count;

    // 使用最后一次预热回调作起点，N 次测量有 N 个完整间隔。
    public void Begin(TimeSpan lastWarmup)
    {
        Start = End = lastWarmup;
        _intervals.Clear();
        OverBudget = InvalidIntervals = Rendered = 0;
        MissedTicks = 0;
    }

    public void Add(TimeSpan tick, double workMs, bool rendered)
    {
        if (workMs > _budgetMs) OverBudget++;
        if (rendered) Rendered++;
        double elapsed = (tick - End).TotalMilliseconds;
        if (elapsed <= 0)
        {
            InvalidIntervals++;
            return;
        }
        End = tick;
        _intervals.Add(elapsed);
        // 目标节拍的缺口估算，不是物理屏幕丢帧计数；动态降频也会反映在这里。
        MissedTicks += Math.Max(0L, (long)Math.Floor(elapsed / _budgetMs + 0.5) - 1);
    }

    public (double P50, double P95, double P99, double P999, double Max) IntervalStats() => Statistics(_intervals);

    public static (double P50, double P95, double P99, double P999, double Max) Statistics(List<double> values)
    {
        if (values.Count == 0) return default;
        values.Sort();
        return (At(500), At(950), At(990), At(999), values[^1]);

        // nearest rank：第 1000 帧才开始区分 P99.9 与最大值。
        double At(int permille) => values[(int)((permille * (long)values.Count - 1) / 1000)];
    }

}
