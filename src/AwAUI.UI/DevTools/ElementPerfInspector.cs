using System;
using AwAUI.Diagnostics.Inspection;

namespace AwAUI.UI;

/// <summary>
/// DevTools <c>Perf</c> 域的数据源（design/20 <c>Perf.frame</c>）：把 <see cref="UIHost.LastFrame"/> 与
/// <see cref="RenderPipeline.LastTimings"/> 转成 <see cref="PerfFrameSample"/>。
/// </summary>
/// <remarks>
/// 只有宿主实际测量的阶段有值：Build、Style、Layout、Paint、Raster。输入、动画、提交、合成、呈现没有单独的计时（null）；
/// 组件重建与布局节点数没有逐帧计数（0）。<see cref="PerfFrameSample.Dropped"/> 由 <see cref="UIHost.DroppedFrames"/>
/// 的增量得出（真的被渲染目标丢弃的帧）。只在 UI 线程上使用。
/// </remarks>
internal sealed class ElementPerfInspector : PerfInspector
{
    readonly UIHost _host;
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
        return new PerfFrameSample
        {
            FrameId = frame.Frame,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            BuildMs = frame.BuildMs,
            StyleMs = timings.StyleMs,
            LayoutMs = timings.LayoutMs,
            PaintMs = timings.PaintMs,
            RasterMs = frame.RasterMs,
            Components = 0,
            Styled = timings.StyledElements,
            LaidOut = timings.LayoutRan ? _host.Pipeline.LastLayoutNodeCount : 0,
            Painted = timings.RecordedElements,
            Dropped = wasDropped,
        };
    }
}
