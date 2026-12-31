using System;
using System.Diagnostics;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Imaging;

namespace AwAUI.UI;

/// <summary>
/// DevTools <c>Perf</c> 域的数据源（design/20 <c>Perf.frame</c>）：把 <see cref="UIHost.LastFrame"/>、
/// <see cref="RenderPipeline.LastTimings"/>、单调帧率滑动窗口、进程 CPU 占用率、渲染慢放控制与逐帧截图接缝
/// 转成协议层所需的采样与能力。
/// </summary>
/// <remarks>
/// 只有宿主实际测量的阶段有值：Build、Style、Layout、Paint、Raster。输入、动画、提交、合成、呈现没有单独的计时（null）；
/// 组件重建没有逐帧计数（0）。<see cref="PerfFrameSample.Dropped"/> 由 <see cref="UIHost.DroppedFrames"/>
/// 的增量得出（真的被渲染目标丢弃的帧）。只在 UI 线程上使用。
/// </remarks>
internal sealed class ElementPerfInspector : PerfInspector
{
    const int FpsRingCapacity = 120;
    const double DefaultThumbnailMaxEdge = 1280.0;

    readonly UIHost _host;
    readonly ProcessCpuSampler _cpuSampler = new();
    readonly long[] _frameTicks = new long[FpsRingCapacity];
    int _tickHead;
    int _tickCount;
    long _lastDroppedFrames;

    public ElementPerfInspector(UIHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _lastDroppedFrames = host.DroppedFrames;
    }

    public override PerfFrameSample? CaptureFrame()
    {
        var frame = _host.LastFrame;
        var timings = frame.Pipeline;
        long dropped = _host.DroppedFrames;
        bool wasDropped = dropped != _lastDroppedFrames;
        _lastDroppedFrames = dropped;

        long nowTicks = Stopwatch.GetTimestamp();
        double? fps = RecordAndComputeFps(nowTicks);
        double? cpu = _cpuSampler.Sample();

        return new PerfFrameSample
        {
            FrameId = frame.Frame,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            BuildMs = frame.BuildMs,
            StyleMs = timings.StyleMs,
            LayoutMs = timings.LayoutMs,
            PaintMs = timings.PaintMs,
            RasterMs = frame.RasterMs,
            TotalMs = frame.TotalMs,
            Fps = fps,
            CpuUsagePercent = cpu,
            Components = 0,
            Styled = timings.StyledElements,
            LaidOut = timings.LayoutRan ? _host.Pipeline.LastLayoutNodeCount : 0,
            Painted = timings.RecordedElements,
            Dropped = wasDropped,
        };
    }

    public override double? SampleCpuUsagePercent() => _cpuSampler.Sample();

    public override long? GetTotalDroppedFrames() => _host.DroppedFrames;

    public override PerfFramePacing GetFramePacing()
    {
        var (fps, scale, paused) = _host.GetFramePacing();
        return new PerfFramePacing
        {
            TargetFps = fps,
            TimeScale = scale,
            Paused = paused,
            Supported = true,
        };
    }

    public override bool TrySetFramePacing(bool targetFpsSpecified, double? targetFps, double? timeScale, bool? paused, out PerfFramePacing current)
    {
        var (fps, scale, p) = _host.SetFramePacing(targetFpsSpecified, targetFps, timeScale, paused);
        current = new PerfFramePacing
        {
            TargetFps = fps,
            TimeScale = scale,
            Paused = p,
            Supported = true,
        };
        return true;
    }

    public override long? StepFrame(int count = 1) => _host.StepFrame(count);

    public override byte[]? CaptureFrameScreenshot(float scale, out int width, out int height)
    {
        width = 0;
        height = 0;
        var viewport = _host.Pipeline.Viewport;
        double edge = Math.Max(viewport.Width, viewport.Height);
        if (!(edge > 0)) return null;
        float requested = scale > 0 ? scale : (float)Math.Min(1, DefaultThumbnailMaxEdge / edge);
        // 限制自定义倍率下的离屏缓冲尺寸，避免在大屏上逐帧分配超大纹理。
        using var bitmap = _host.CaptureSnapshot(Math.Min(requested, (float)(2048 / edge)));
        if (bitmap is null) return null;
        width = bitmap.Size.Width;
        height = bitmap.Size.Height;
        return PngCodec.Encode(bitmap);
    }

    double? RecordAndComputeFps(long nowTicks)
    {
        if (_tickCount < FpsRingCapacity)
        {
            _frameTicks[(_tickHead + _tickCount) % FpsRingCapacity] = nowTicks;
            _tickCount++;
        }
        else
        {
            _frameTicks[_tickHead] = nowTicks;
            _tickHead = (_tickHead + 1) % FpsRingCapacity;
        }
        if (_tickCount < 2) return null;

        long windowTicks = Stopwatch.Frequency; // 1 second window
        long cutoff = nowTicks - windowTicks;
        int first = _tickCount - 1;
        while (first > 0)
        {
            long prev = _frameTicks[(_tickHead + first - 1) % FpsRingCapacity];
            if (prev < cutoff) break;
            first--;
        }
        int inWindow = _tickCount - first;
        long firstTicks = _frameTicks[(_tickHead + first) % FpsRingCapacity];
        if (inWindow >= 2 && nowTicks > firstTicks)
        {
            double spanSec = (nowTicks - firstTicks) / (double)Stopwatch.Frequency;
            if (spanSec > 0) return (inWindow - 1) / spanSec;
        }
        long prevTicks = _frameTicks[(_tickHead + _tickCount - 2) % FpsRingCapacity];
        if (nowTicks > prevTicks)
        {
            double pairSec = (nowTicks - prevTicks) / (double)Stopwatch.Frequency;
            if (pairSec > 0) return 1.0 / pairSec;
        }
        return null;
    }
}
