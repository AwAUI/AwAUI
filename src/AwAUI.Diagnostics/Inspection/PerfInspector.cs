using System;
using System.Collections.Generic;
using System.Diagnostics;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Inspection;

/// <summary>一个耗时任务（design/20 <c>Perf.frame.longTasks</c>）。</summary>
public sealed class PerfLongTask
{
    public PerfLongTask(string name, double ms)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Ms = ms;
    }

    /// <summary>任务名。</summary>
    public string Name { get; }
    /// <summary>耗时（毫秒）。</summary>
    public double Ms { get; }
}

/// <summary>
/// 一帧的性能采样（design/20 <c>Perf.frame</c>）。各阶段耗时以毫秒计；UI 层无法单独测量的阶段为 null
/// （协议层写成 JSON null），不猜测。
/// </summary>
/// <remarks>
/// 当前 UI 宿主能测到的阶段：<see cref="BuildMs"/>（Build 阶段）、<see cref="StyleMs"/> / <see cref="LayoutMs"/> /
/// <see cref="PaintMs"/>（帧管线三阶段）与 <see cref="RasterMs"/>（光栅化与呈现）。输入、动画、提交、合成、呈现没有单独的计时，
/// 保持 null。脏元素计数只报告样式阶段（<see cref="Styled"/>）与重新录制的元素（<see cref="Painted"/>）；组件重建与布局节点数
/// 没有逐帧计数，保持 0。
/// </remarks>
public sealed class PerfFrameSample
{
    /// <summary>UI 根单调递增的帧号。</summary>
    public long FrameId { get; set; }

    /// <summary>采样的墙钟时间（Unix 毫秒）。</summary>
    public long Timestamp { get; set; }

    /// <summary>输入阶段（毫秒）；不可得时为 null。</summary>
    public double? InputMs { get; set; }
    /// <summary>动画阶段（毫秒）；不可得时为 null。</summary>
    public double? AnimateMs { get; set; }
    /// <summary>Build 阶段（组件重建、协调、提交，毫秒）；不可得时为 null。</summary>
    public double? BuildMs { get; set; }
    /// <summary>样式阶段（毫秒）；不可得时为 null。</summary>
    public double? StyleMs { get; set; }
    /// <summary>布局阶段（毫秒）；不可得时为 null。</summary>
    public double? LayoutMs { get; set; }
    /// <summary>绘制阶段（毫秒）；不可得时为 null。</summary>
    public double? PaintMs { get; set; }
    /// <summary>提交阶段（毫秒）；不可得时为 null。</summary>
    public double? CommitMs { get; set; }
    /// <summary>合成阶段（毫秒）；不可得时为 null。</summary>
    public double? CompositeMs { get; set; }
    /// <summary>光栅化阶段（毫秒）；不可得时为 null。</summary>
    public double? RasterMs { get; set; }
    /// <summary>呈现阶段（毫秒）；不可得时为 null。</summary>
    public double? PresentMs { get; set; }

    /// <summary>本帧总耗时（毫秒）；未显式填写时可由各阶段累加推算。</summary>
    public double? TotalMs { get; set; }

    /// <summary>本帧采样时的实时/滑动窗口帧率（FPS）；不可得时为 null。</summary>
    public double? Fps { get; set; }

    /// <summary>进程 CPU 占用率（0–100%，按 <see cref="Environment.ProcessorCount"/> 归一化）；不可得时为 null。</summary>
    public double? CpuUsagePercent { get; set; }

    /// <summary>本帧重建的组件数；不可得时为 0。</summary>
    public int Components { get; set; }
    /// <summary>本帧重算样式的元素数。</summary>
    public int Styled { get; set; }
    /// <summary>本帧参与布局的元素数；不可得时为 0。</summary>
    public int LaidOut { get; set; }
    /// <summary>本帧重新录制 DisplayList 的元素数。</summary>
    public int Painted { get; set; }

    /// <summary>本帧是否被渲染目标丢弃（交换链未给出可绘制纹理）。</summary>
    public bool Dropped { get; set; }

    /// <summary>本帧的长任务；没有时为 null（省略）。</summary>
    public IReadOnlyList<PerfLongTask>? LongTasks { get; set; }

    /// <summary>本帧有效总耗时（优先返回 <see cref="TotalMs"/>，否则累加所有非空阶段耗时）。</summary>
    public double ComputeTotalMs()
    {
        if (TotalMs is { } total && !double.IsNaN(total) && !double.IsInfinity(total))
            return Math.Max(0, total);
        double sum = 0;
        AddPhase(ref sum, InputMs);
        AddPhase(ref sum, AnimateMs);
        AddPhase(ref sum, BuildMs);
        AddPhase(ref sum, StyleMs);
        AddPhase(ref sum, LayoutMs);
        AddPhase(ref sum, PaintMs);
        AddPhase(ref sum, CommitMs);
        AddPhase(ref sum, CompositeMs);
        AddPhase(ref sum, RasterMs);
        AddPhase(ref sum, PresentMs);
        return sum;
    }

    static void AddPhase(ref double sum, double? value)
    {
        if (value is { } v && !double.IsNaN(v) && !double.IsInfinity(v) && v > 0) sum += v;
    }
}

/// <summary>滑动窗口帧性能汇总（FPS、平均 / P95 / 最大帧耗时、掉帧计数）。</summary>
public sealed class PerfWindowSummary
{
    public double? Fps { get; set; }
    public double? AvgFrameMs { get; set; }
    public double? P95FrameMs { get; set; }
    public double? MaxFrameMs { get; set; }
    public int WindowDroppedFrames { get; set; }
}

/// <summary>
/// 滑动窗口性能统计计算器：纯计算、无状态，适用于协议层 <c>Perf.getMetrics</c> 与前端实时汇总。
/// </summary>
public static class PerfMetricsCalculator
{
    /// <summary>默认 FPS 滑动窗口时长（毫秒）。</summary>
    public const long DefaultFpsWindowMs = 1000;

    /// <summary>
    /// 计算最近一批按时间递增排列的帧采样的 FPS、平均 / P95 / 最大帧耗时及窗口内掉帧数。
    /// </summary>
    public static PerfWindowSummary Compute(IReadOnlyList<PerfFrameSample> samples, long fpsWindowMs = DefaultFpsWindowMs)
    {
        var summary = new PerfWindowSummary();
        if (samples is null || samples.Count == 0) return summary;

        int n = samples.Count;
        var totals = new double[n];
        double sum = 0;
        double max = 0;
        int dropped = 0;
        for (int i = 0; i < n; i++)
        {
            var s = samples[i];
            double ms = s.ComputeTotalMs();
            totals[i] = ms;
            sum += ms;
            if (ms > max) max = ms;
            if (s.Dropped) dropped++;
        }

        Array.Sort(totals);
        int p95Index = Math.Clamp((int)Math.Ceiling(0.95 * n) - 1, 0, n - 1);
        summary.AvgFrameMs = sum / n;
        summary.P95FrameMs = totals[p95Index];
        summary.MaxFrameMs = max;
        summary.WindowDroppedFrames = dropped;
        summary.Fps = ComputeSlidingFps(samples, fpsWindowMs);
        return summary;
    }

    /// <summary>
    /// 基于最近 <paramref name="windowMs"/> 毫秒窗口内的帧时间戳计算滑动窗口 FPS；
    /// 若时间戳跨度为 0（例如同步无头测试在同一毫秒内推入多帧），回退到最新采样的 <see cref="PerfFrameSample.Fps"/>。
    /// </summary>
    public static double? ComputeSlidingFps(IReadOnlyList<PerfFrameSample> samples, long windowMs = DefaultFpsWindowMs)
    {
        if (samples is null || samples.Count == 0) return null;
        var latest = samples[samples.Count - 1];
        if (samples.Count >= 2)
        {
            long cutoff = latest.Timestamp - Math.Max(1, windowMs);
            int first = samples.Count - 1;
            while (first > 0 && samples[first - 1].Timestamp >= cutoff) first--;
            int count = samples.Count - first;
            long spanMs = latest.Timestamp - samples[first].Timestamp;
            if (count >= 2 && spanMs > 0)
            {
                double fps = (count - 1) * 1000.0 / spanMs;
                if (!double.IsNaN(fps) && !double.IsInfinity(fps) && fps >= 0) return fps;
            }
            // 若 1s 窗口里只有 1 帧（例如帧率 < 1 FPS），用最近两帧间隔计算
            long pairSpan = latest.Timestamp - samples[samples.Count - 2].Timestamp;
            if (pairSpan > 0) return 1000.0 / pairSpan;
        }
        return latest.Fps is { } fallback && !double.IsNaN(fallback) && !double.IsInfinity(fallback) && fallback >= 0
            ? fallback
            : null;
    }
}

/// <summary>
/// 进程 CPU 占用率采样器：基于 <see cref="Process.TotalProcessorTime"/> 与单调时钟差分，
/// 并按 <see cref="Environment.ProcessorCount"/> 归一化到 <c>[0, 100]</c>。
/// 在 Browser / WASI 或受限环境下优雅降级返回 <c>null</c>。
/// </summary>
public sealed class ProcessCpuSampler
{
    readonly object _gate = new();
    readonly Func<TimeSpan?> _readCpuTime;
    readonly Func<TimeSpan> _readWallTime;
    readonly int _processorCount;
    readonly TimeSpan _minInterval;
    bool _initialized;
    bool _unsupported;
    TimeSpan _lastCpuTime;
    TimeSpan _lastWallTime;
    double? _lastValue;

    public ProcessCpuSampler(TimeSpan? minSampleInterval = null)
        : this(ReadCurrentProcessCpuTime, ReadMonotonicWallTime, Math.Max(1, Environment.ProcessorCount), minSampleInterval ?? TimeSpan.FromMilliseconds(200))
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
            _unsupported = true;
    }

    /// <summary>用于确定性测试的构造函数：注入 CPU 时间、墙钟时间与逻辑核心数。</summary>
    public ProcessCpuSampler(Func<TimeSpan?> readCpuTime, Func<TimeSpan> readWallTime, int processorCount, TimeSpan? minSampleInterval = null)
    {
        _readCpuTime = readCpuTime ?? throw new ArgumentNullException(nameof(readCpuTime));
        _readWallTime = readWallTime ?? throw new ArgumentNullException(nameof(readWallTime));
        _processorCount = Math.Max(1, processorCount);
        _minInterval = minSampleInterval is { } interval && interval > TimeSpan.Zero ? interval : TimeSpan.Zero;
    }

    /// <summary>采样当前进程 CPU 占用率（0–100%）；首帧建立基线或平台不支持时返回 <c>null</c>。</summary>
    public double? Sample()
    {
        lock (_gate)
        {
            if (_unsupported) return null;

            TimeSpan wallNow = _readWallTime();
            if (_initialized && _minInterval > TimeSpan.Zero && (wallNow - _lastWallTime) < _minInterval)
                return _lastValue;

            TimeSpan? cpuNullable;
            try
            {
                cpuNullable = _readCpuTime();
            }
            catch (PlatformNotSupportedException)
            {
                _unsupported = true;
                return null;
            }
            catch (NotSupportedException)
            {
                _unsupported = true;
                return null;
            }
            catch (Exception)
            {
                return _lastValue;
            }

            if (cpuNullable is not { } cpuNow)
            {
                _unsupported = true;
                return null;
            }

            if (!_initialized)
            {
                _initialized = true;
                _lastCpuTime = cpuNow;
                _lastWallTime = wallNow;
                return null;
            }

            double wallMs = (wallNow - _lastWallTime).TotalMilliseconds;
            double cpuMs = (cpuNow - _lastCpuTime).TotalMilliseconds;
            _lastCpuTime = cpuNow;
            _lastWallTime = wallNow;

            if (wallMs <= 0) return _lastValue;
            if (cpuMs < 0) cpuMs = 0;

            double percent = cpuMs / (wallMs * _processorCount) * 100.0;
            if (double.IsNaN(percent) || double.IsInfinity(percent)) return _lastValue;
            _lastValue = Math.Clamp(percent, 0.0, 100.0);
            return _lastValue;
        }
    }

    static TimeSpan? ReadCurrentProcessCpuTime()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi()) return null;
        using var process = Process.GetCurrentProcess();
        return process.TotalProcessorTime;
    }

    static TimeSpan ReadMonotonicWallTime() => Stopwatch.GetElapsedTime(0);
}

/// <summary>渲染慢放与帧步进状态（对应 <c>Perf.getFramePacing</c> / <c>Perf.setFramePacing</c>）。</summary>
public sealed class PerfFramePacing
{
    /// <summary>目标帧率上限（FPS，例如 1 表示每秒 1 帧）；null 表示不限制帧率。</summary>
    public double? TargetFps { get; set; }

    /// <summary>动画与过渡虚拟时间倍率（1.0 为原速，小于 1.0 为慢放）。</summary>
    public double TimeScale { get; set; } = 1.0;

    /// <summary>是否暂停渲染循环（仅通过单帧步进或恢复继续）。</summary>
    public bool Paused { get; set; }

    /// <summary>当前宿主是否支持帧慢放与单帧步进控制。</summary>
    public bool Supported { get; set; }
}

/// <summary>录制期间按帧捕获的一张渲染截图（Chrome 风格 Filmstrip）。</summary>
public sealed class PerfFrameScreenshot
{
    public long Id { get; init; }
    public long FrameId { get; init; }
    public long Timestamp { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] PngBytes { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// 性能检查接缝：<c>Perf</c> 域（design/20 <c>Render / Perf</c>）的数据源。UI 层基于 <c>UIHost.LastFrame</c> 与
/// <c>RenderPipeline.LastTimings</c> 实现派生类，赋给 <see cref="Protocol.DevToolsTarget.Perf"/>。宿主每帧调用
/// <c>PerfDevToolsDomain.NotifyFrame</c> 推送采样。
/// </summary>
/// <remarks>
/// 线程与错误约定同 <see cref="InspectableTree"/>：只在目标的 UI 线程上调用。返回 null 表示当前没有可用的帧。
/// </remarks>
public abstract class PerfInspector
{
    internal DevToolsTarget? Owner;

    /// <summary>所属目标（赋给 <see cref="Protocol.DevToolsTarget.Perf"/> 后设置）。</summary>
    public DevToolsTarget? Target => Owner;

    /// <summary>采样最近一帧；还没有执行过帧时返回 null。</summary>
    public abstract PerfFrameSample? CaptureFrame();

    /// <summary>按需采样进程 CPU 占用率（0–100%）；不可得或平台不支持时返回 null。</summary>
    public virtual double? SampleCpuUsagePercent() => null;

    /// <summary>宿主累计掉帧总数；不可得时返回 null（协议层回退到样本内掉帧累计）。</summary>
    public virtual long? GetTotalDroppedFrames() => null;

    /// <summary>读取当前渲染慢放与暂停配置；不支持时返回 <see cref="PerfFramePacing.Supported"/> 为 false。</summary>
    public virtual PerfFramePacing GetFramePacing() => new() { Supported = false };

    /// <summary>
    /// 更新渲染慢放与暂停配置。<paramref name="targetFps"/> 为 null 且 <paramref name="targetFpsSpecified"/> 为 true 时清除帧率上限；
    /// <paramref name="timeScale"/> 为 null 时自动跟随 <paramref name="targetFps"/> 或恢复 1.0；<paramref name="paused"/> 为 null 时保持当前暂停态。
    /// </summary>
    public virtual bool TrySetFramePacing(bool targetFpsSpecified, double? targetFps, double? timeScale, bool? paused, out PerfFramePacing current)
    {
        current = GetFramePacing();
        return false;
    }

    /// <summary>在暂停或慢放状态下立即推进 <paramref name="count"/> 帧；不支持时返回 null。</summary>
    public virtual long? StepFrame(int count = 1) => null;

    /// <summary>
    /// 捕获当前帧的缩略截图 PNG（<paramref name="scale"/> 小于等于 0 时由实现按合理缩略尺寸自动选择缩放）；
    /// 尚无帧或不可用时返回 null。
    /// </summary>
    public virtual byte[]? CaptureFrameScreenshot(float scale, out int width, out int height)
    {
        width = 0;
        height = 0;
        return null;
    }
}
