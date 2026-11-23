using System;
using System.Collections.Generic;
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
}
