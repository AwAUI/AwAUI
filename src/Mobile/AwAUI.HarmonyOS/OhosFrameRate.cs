using System;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS LTPO 动态刷新率范围（对应 NDK <c>DisplaySoloist_ExpectedRateRange</c>，范围 [0, 120] Hz）。
/// 构造时自动规范化并保证 <c>0 &lt;= Min &lt;= Expected &lt;= Max &lt;= 120</c>。
/// </summary>
public readonly struct OhosFrameRateRange : IEquatable<OhosFrameRateRange>
{
    public const int MinAllowedHz = 0;
    public const int MaxAllowedHz = 120;

    /// <summary>空闲降频预设（30–60Hz，期望 30Hz）。</summary>
    public static OhosFrameRateRange Idle => new(30, 60, 30);

    /// <summary>标准 60Hz 锁定预设（60–60Hz，期望 60Hz）。</summary>
    public static OhosFrameRateRange Standard => new(60, 60, 60);

    /// <summary>LTPO 自适应预设（30–120Hz，期望 90Hz）。</summary>
    public static OhosFrameRateRange Adaptive => new(30, 120, 90);

    /// <summary>高刷动画 / 滚动预设（60–120Hz，期望 120Hz）。</summary>
    public static OhosFrameRateRange HighRefresh => new(60, 120, 120);

    public OhosFrameRateRange(int min, int max, int expected)
    {
        int clampedMin = Math.Clamp(min, MinAllowedHz, MaxAllowedHz);
        int clampedMax = Math.Clamp(max, MinAllowedHz, MaxAllowedHz);
        if (clampedMax < clampedMin)
            (clampedMin, clampedMax) = (clampedMax, clampedMin);
        int clampedExpected = Math.Clamp(expected, clampedMin, clampedMax);

        Min = clampedMin;
        Max = clampedMax;
        Expected = clampedExpected;
    }

    /// <summary>最低允许刷新率（Hz，[0, 120]）。</summary>
    public int Min { get; }

    /// <summary>最高允许刷新率（Hz，[0, 120]）。</summary>
    public int Max { get; }

    /// <summary>期望刷新率（Hz，保证位于 [<see cref="Min"/>, <see cref="Max"/>] 内）。</summary>
    public int Expected { get; }

    public bool Equals(OhosFrameRateRange other) =>
        Min == other.Min && Max == other.Max && Expected == other.Expected;

    public override bool Equals(object? obj) =>
        obj is OhosFrameRateRange other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Min, Max, Expected);

    public static bool operator ==(OhosFrameRateRange left, OhosFrameRateRange right) => left.Equals(right);

    public static bool operator !=(OhosFrameRateRange left, OhosFrameRateRange right) => !left.Equals(right);

    public override string ToString() => $"[{Min}, {Max}]Hz (expected {Expected}Hz)";
}
