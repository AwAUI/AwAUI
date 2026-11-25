using System.Diagnostics;

namespace AwAUI.UI;

/// <summary>帧计时：用时间戳差值代替每帧新建 <see cref="Stopwatch"/> 对象。</summary>
internal static class FrameClock
{
    static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

    /// <summary>从 <see cref="Stopwatch.GetTimestamp"/> 取得的 <paramref name="start"/> 到现在经过的毫秒数。</summary>
    public static double ElapsedMs(long start) => (Stopwatch.GetTimestamp() - start) * TicksToMs;
}
