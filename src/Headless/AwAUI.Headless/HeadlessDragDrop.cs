using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>一次由无窗口窗口发起的拖动（<see cref="HeadlessDragSource"/>）的参数快照。</summary>
public sealed class HeadlessDragStarted
{
    internal HeadlessDragStarted(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual = null)
    {
        Data = data;
        AllowedEffects = allowedEffects;
        Visual = visual;
    }

    /// <summary>拖动携带的数据（与调用方传入的是同一实例）。</summary>
    public DataTransfer Data { get; }

    /// <summary>源允许的目标效果。</summary>
    public DragDropEffects AllowedEffects { get; }

    /// <summary>可选的拖动预览图与锚点。</summary>
    public DragVisual? Visual { get; }
}

/// <summary>
/// 可脚本化的 <see cref="DragSource"/>（design/04「拖放」）：记录每次拖动的数据与允许效果，
/// 返回可配置的结果（默认从允许效果中取 Copy）。测试用它断言框架是否发起了拖动、携带了什么。
/// <see cref="Handler"/> 可以按数据动态决定结果（例如模拟目标拒绝）。
/// </summary>
public sealed class HeadlessDragSource : DragSource
{
    readonly List<HeadlessDragStarted> _starts = new();

    /// <summary>默认结果；最终返回值为 <c>Result &amp; allowedEffects</c>。默认 <see cref="DragDropEffects.Copy"/>。</summary>
    public DragDropEffects Result { get; set; } = DragDropEffects.Copy;

    /// <summary>可选：按数据与允许效果决定结果（返回值会与允许效果取交集）；为 null 时使用 <see cref="Result"/>。</summary>
    public Func<DataTransfer, DragDropEffects, DragDropEffects>? Handler { get; set; }

    /// <summary>已发起的拖动（按调用顺序）。</summary>
    public IReadOnlyList<HeadlessDragStarted> Starts => _starts;

    /// <summary>发起过的拖动次数。</summary>
    public int StartCount => _starts.Count;

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects) =>
        StartDragAsync(data, allowedEffects, visual: null);

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        _starts.Add(new HeadlessDragStarted(data, allowedEffects, visual));
        var chosen = Handler is null ? Result : Handler(data, allowedEffects);
        chosen &= allowedEffects & (DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        return Task.FromResult(chosen);
    }
}
