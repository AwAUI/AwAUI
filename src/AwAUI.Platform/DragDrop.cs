using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Graphics;

namespace AwAUI.Platform;

/// <summary>拖放操作的效果（design/04「拖放」）。源声明允许的集合，目标从中选择一个。</summary>
[Flags]
public enum DragDropEffects
{
    None = 0,
    Copy = 1,
    Move = 2,
    Link = 4,
}

/// <summary>
/// 一次拖放（或跨应用传输）携带的数据：与 <see cref="Clipboard"/> 相同的格式集合。
/// 平台后端在进入窗口时填充可同步获得的格式；文件以 <see cref="StorageFile"/> 表示。
/// </summary>
public sealed class DataTransfer
{
    /// <summary>纯文本；没有时为 null。</summary>
    public string? Text { get; set; }

    /// <summary>HTML 片段；没有时为 null。</summary>
    public string? Html { get; set; }

    /// <summary>URI 列表（text/uri-list 中不是本地文件的项）。</summary>
    public IReadOnlyList<Uri> Uris { get; set; } = Array.Empty<Uri>();

    /// <summary>普通文件列表；目录放在 <see cref="Folders"/> 中，不作为普通文件上传。</summary>
    public IReadOnlyList<StorageFile> Files { get; set; } = Array.Empty<StorageFile>();

    /// <summary>拖入的目录列表。</summary>
    public IReadOnlyList<StorageFolder> Folders { get; set; } = Array.Empty<StorageFolder>();

    /// <summary>应用自定义格式（格式名 → 字节）。格式名建议用 MIME 类型。</summary>
    public IDictionary<string, byte[]> Custom { get; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

    /// <summary>没有任何数据。</summary>
    public bool IsEmpty =>
        Text is null
        && Html is null
        && (Uris is null || Uris.Count == 0)
        && (Files is null || Files.Count == 0)
        && (Folders is null || Folders.Count == 0)
        && Custom.Count == 0;
}

/// <summary>平台 → 框架的一次拖放事件：位置为窗口客户区逻辑像素。</summary>
public sealed class RawDragEvent
{
    public RawDragEvent(DataTransfer data, Point position, DragDropEffects allowedEffects, KeyModifiers modifiers)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        Position = position;
        AllowedEffects = allowedEffects;
        Modifiers = modifiers;
    }

    /// <summary>拖动的数据。进入 / 悬停阶段平台可能只提供格式而不提供内容（Web），放下时内容完整。</summary>
    public DataTransfer Data { get; }

    public Point Position { get; }

    /// <summary>拖动源允许的效果。</summary>
    public DragDropEffects AllowedEffects { get; }

    public KeyModifiers Modifiers { get; }
}

/// <summary>
/// 窗口作为拖放目标时的可选回调（design/04「拖放」）。与 <see cref="IWindowLifecycleEvents"/> 一样用
/// <c>Events as IWindowDragDropEvents</c> 查询；未实现时窗口不接受拖放。
/// 返回值是目标选择的效果（必须是 <see cref="RawDragEvent.AllowedEffects"/> 的子集，None 表示拒绝）。
/// </summary>
public interface IWindowDragDropEvents
{
    DragDropEffects OnDragEnter(RawDragEvent e);
    DragDropEffects OnDragOver(RawDragEvent e);
    void OnDragLeave();
    DragDropEffects OnDrop(RawDragEvent e);
}

/// <summary>
/// Optional drag preview image and hotspot anchor displayed under the pointer during a drag session (#287).
/// </summary>
public sealed class DragVisual
{
    /// <summary>The bitmap displayed under the pointer while dragging.</summary>
    public required Bitmap Image { get; init; }

    /// <summary>The point inside <see cref="Image"/> kept under the pointer, in logical pixels.</summary>
    public Point Anchor { get; init; }
}

/// <summary>
/// 从窗口发起拖动（跨应用）。经 <c>WindowImpl.GetFeature&lt;DragSource&gt;()</c> 查询；平台不支持时为 null，
/// 此时框架只做应用内拖放。必须在指针按下 / 移动事件的处理过程中调用。
/// </summary>
public abstract class DragSource
{
    /// <summary>开始一次拖动，返回目标最终执行的效果（取消或被拒绝时为 None）。</summary>
    public abstract Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects);

    /// <summary>
    /// 开始一次带可选拖动预览图的拖动，返回目标最终执行的效果（取消或被拒绝时为 None）。
    /// 未覆写的平台实现默认忽略 <paramref name="visual"/> 并委托给两参重载。
    /// </summary>
    public virtual Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual) =>
        StartDragAsync(data, allowedEffects);
}
