using System;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 拖放事件（<c>dragenter</c> / <c>dragover</c> / <c>dragleave</c> / <c>drop</c>，design/04「拖放」）。
/// 平台拖入窗口（<see cref="Platform.IWindowDragDropEvents"/>）与元素内建拖动（<see cref="Element.StartDragAsync"/>）
/// 都派发这一种事件，冒泡。
/// <para>
/// 处理器的 <see cref="Effect"/> 初始为 <see cref="DragDropEffects.None"/>（拒绝）；需要接受时把它设为
/// <see cref="AllowedEffects"/> 中的一个值。平台回调返回目标元素链最终选择的效应，因此通常只需要在
/// <c>dragover</c> 与 <c>drop</c> 上设置。
/// </para>
/// </summary>
public sealed class DragEvent : Event
{
    public DragEvent(string type, DataTransfer data, Point position, DragDropEffects allowedEffects, KeyModifiers modifiers)
        : base(type, bubbles: true)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        Position = position;
        AllowedEffects = allowedEffects;
        Modifiers = modifiers;
    }

    /// <summary>拖动的数据。进入 / 悬停阶段平台可能只提供格式而不提供内容，放下时内容完整。</summary>
    public DataTransfer Data { get; }

    /// <summary>客户区坐标（逻辑像素）。</summary>
    public Point Position { get; }

    /// <summary>拖动源允许的效果。</summary>
    public DragDropEffects AllowedEffects { get; }

    public KeyModifiers Modifiers { get; }

    /// <summary>目标选择的效应；默认 <see cref="DragDropEffects.None"/>（拒绝）。应当只设置为 <see cref="AllowedEffects"/> 的子集。</summary>
    public DragDropEffects Effect { get; set; }
}
