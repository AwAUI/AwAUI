using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Inspection;

/// <summary>DisplayList 的导出形式（design/20 <c>Render.getDisplayList</c> 的 <c>format</c>）。</summary>
public enum DisplayListFormat
{
    /// <summary>只返回包围盒与命令数等概要信息。</summary>
    Summary,
    /// <summary>逐命令的结构化列表（操作码、包围盒、归属节点与摘要）。</summary>
    Commands,
    /// <summary>序列化的 DisplayList 命令流（二进制旁路）。</summary>
    Binary,
}

/// <summary>
/// 一个合成层（design/20 <c>Render.getLayerTree</c> 的 <c>Layer</c>）。当前管线不维护层树，
/// UI 层只报告一个 <c>root</c> 层并在 <see cref="Note"/> 中说明。
/// </summary>
public sealed class RenderLayerInfo
{
    public RenderLayerInfo(string id, string kind)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Kind = kind ?? throw new ArgumentNullException(nameof(kind));
    }

    /// <summary>层 id；单层实现固定为 <c>root</c>。</summary>
    public string Id { get; }
    /// <summary>层类型（<c>root</c> 等）。</summary>
    public string Kind { get; }
    /// <summary>产生该层的元素 id；没有对应元素时为 0（省略）。</summary>
    public long NodeId { get; set; }
    /// <summary>层包围盒（逻辑像素）。</summary>
    public Rect Bounds { get; set; }
    /// <summary>提升原因；没有真实层树时为空。</summary>
    public IReadOnlyList<string> Reasons { get; set; } = Array.Empty<string>();
    /// <summary>该层占用的纹理内存（字节）；不可得时为 null（省略）。</summary>
    public long? MemoryBytes { get; set; }
    /// <summary>最近一次重绘该层的帧版本。</summary>
    public long RepaintedFrame { get; set; }
    /// <summary>子层；单层实现为空。</summary>
    public IReadOnlyList<RenderLayerInfo> Children { get; set; } = Array.Empty<RenderLayerInfo>();
    /// <summary>面向人的补充说明（例如「当前管线没有层树」）；为 null 时省略。</summary>
    public string? Note { get; set; }
}

/// <summary>DisplayList 中的一条命令（design/20 <c>Render.getDisplayList</c> 的 <c>Command</c>）。</summary>
public sealed class RenderDisplayListCommand
{
    public RenderDisplayListCommand(int index, string op, string summary)
    {
        Index = index;
        Op = op ?? throw new ArgumentNullException(nameof(op));
        Summary = summary ?? throw new ArgumentNullException(nameof(summary));
    }

    /// <summary>命令序号（从 0 开始）。</summary>
    public int Index { get; }
    /// <summary>操作码名（DisplayList 的 <c>DrawOp</c> 枚举名，例如 <c>FillRect</c>）。</summary>
    public string Op { get; }
    /// <summary>面向人的摘要（例如 <c>FillRect (0,0,20x20)</c>）。</summary>
    public string Summary { get; }
    /// <summary>命令的局部包围盒；该操作码没有可导出的包围盒时为 null（省略）。</summary>
    public Rect? Bounds { get; set; }
    /// <summary>命令归属的元素 id（来自 <c>Annotation</c> 命令）；未知时为 0（省略）。</summary>
    public long NodeId { get; set; }
}

/// <summary>
/// 最近一帧 DisplayList 的导出（design/20 <c>Render.getDisplayList</c> 的结果）。
/// </summary>
public sealed class RenderDisplayListInfo
{
    /// <summary>整帧的保守包围盒（逻辑像素）。</summary>
    public Rect Bounds { get; set; }

    /// <summary>顶层命令数（不展开嵌套 DisplayList）。</summary>
    public int CommandCount { get; set; }

    /// <summary><see cref="DisplayListFormat.Commands"/> 格式下的逐命令列表；其他格式为 null。</summary>
    public IReadOnlyList<RenderDisplayListCommand>? Commands { get; set; }

    /// <summary>
    /// <see cref="DisplayListFormat.Binary"/> 格式下的命令流字节。只含命令流（<c>DisplayList.CommandBytes</c>），
    /// 资源表（位图、字形串、路径等）不在其中 —— design/13 的导出格式尚未实现。
    /// </summary>
    public ReadOnlyMemory<byte> Binary { get; set; }
}

/// <summary>
/// 渲染统计（design/20 <c>Render.getStats</c>）。无法从当前渲染后端得到的字段为 null（协议层写成 JSON null），
/// 不猜测。
/// </summary>
public sealed class RenderStatsInfo
{
    /// <summary>合成层数；没有层树时为 1（单个根层）。</summary>
    public int Layers { get; set; } = 1;
    /// <summary>纹理内存（字节）；后端不报告时为 null。</summary>
    public long? TextureBytes { get; set; }
    /// <summary>图集页数；后端不报告时为 null。</summary>
    public int? AtlasPages { get; set; }
    /// <summary>Draw call 数（软件后端即重放的命令数）。</summary>
    public long DrawCalls { get; set; }
    /// <summary>批次数；后端不报告时为 null。</summary>
    public int? Batches { get; set; }
    /// <summary>能力降级事件（design/06「渲染后端」）；没有时为空数组。</summary>
    public IReadOnlyList<string> Degradations { get; set; } = Array.Empty<string>();
}

/// <summary>
/// 渲染检查接缝：<c>Render</c> 域（design/20 <c>Render / Perf</c>）的数据源。UI 层基于 <c>RenderPipeline</c>
/// 最近一帧的 <c>DisplayList</c> 与渲染后端实现派生类，赋给 <see cref="Protocol.DevToolsTarget.Render"/>。
/// </summary>
/// <remarks>
/// <para>线程与错误约定同 <see cref="InspectableTree"/>：方法只在目标的 UI 线程上调用；以 id 查找的对象不存在时返回 null / false；
/// 不支持的操作抛 <see cref="NotSupportedException"/>（-32004），无法解析的参数抛 <see cref="FormatException"/>（-32005）。</para>
/// <para><b>层树</b>：当前帧管线不维护层树（只有一个顶层 DisplayList），<see cref="GetLayerTree"/> 如实返回单个 <c>root</c> 层，
/// 在 <see cref="RenderLayerInfo.Note"/> 中说明，不伪造子层。</para>
/// <para><b>二进制</b>：<see cref="GetDisplayList"/> 的 <see cref="DisplayListFormat.Binary"/> 只导出命令流；资源表未序列化。</para>
/// <para><b>回放与截图</b>：<see cref="Replay"/> / <see cref="CaptureScreenshot"/> 用渲染后端把 DisplayList 光栅化到离屏位图并编码为 PNG。
/// 回放到第 N 条时向下取整到最近的状态栈平衡边界（不会在 Save/Restore、PushLayer/PopLayer 中间截断）。</para>
/// </remarks>
public abstract class RenderInspector
{
    internal DevToolsTarget? Owner;

    /// <summary>所属目标（赋给 <see cref="Protocol.DevToolsTarget.Render"/> 后设置）。</summary>
    public DevToolsTarget? Target => Owner;

    /// <summary>层树；当前实现总是返回单个 <c>root</c> 层。没有可检查的帧时返回 null。</summary>
    public abstract RenderLayerInfo? GetLayerTree();

    /// <summary>
    /// 最近一帧的 DisplayList。<paramref name="nodeId"/> 为 0（不过滤）或某个元素 id：只包含归属该元素的命令
    /// （依赖 <c>Annotation</c> 命令；当前绘制管线不产生注解，此时结果为空）。<paramref name="layerId"/> 只接受 <c>root</c>。
    /// 没有可检查的帧时返回 null。
    /// </summary>
    public abstract RenderDisplayListInfo? GetDisplayList(long nodeId, string? layerId, DisplayListFormat format);

    /// <summary>
    /// 把 <paramref name="layerId"/> 的 DisplayList 回放到第 <paramref name="toCommand"/> 条并光栅化为 PNG 图像；
    /// 层不存在或帧为空时返回 null。<paramref name="scale"/> 为设备缩放。
    /// </summary>
    public abstract byte[]? Replay(string layerId, int toCommand, float scale);

    /// <summary>
    /// 截图：<paramref name="nodeId"/> 为 0 时整帧，否则裁剪到该元素的边框盒；节点没有布局盒时返回 null。
    /// 返回 PNG 编码的图像；<paramref name="scale"/> 为设备缩放。
    /// </summary>
    public abstract byte[]? CaptureScreenshot(long nodeId, float scale);

    /// <summary>
    /// 设置一个调试叠加选项；当前实现做不到的项返回 false（协议层返回 -32004）。关闭（false）总是成功。
    /// </summary>
    public abstract bool TrySetDebugOption(string name, bool value);

    /// <summary>渲染统计。</summary>
    public abstract RenderStatsInfo GetStats();
}
