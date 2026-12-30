using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>
/// 拖放里与 AppKit 实例无关的映射：<see cref="DragDropEffects"/> ↔ <c>NSDragOperation</c>、
/// 视图坐标（原点左下）→ 客户区逻辑像素（原点左上）、拖放目标注册的 pasteboard 类型。
/// 纯逻辑，由 <c>tests/AwAUI.Platform.UnitTests</c> 源码链接测试。
/// </summary>
internal static class MacDragLogic
{
    // NSDragOperation 位（AppKit）
    public const ulong OperationNone = 0;
    public const ulong OperationCopy = 1;
    public const ulong OperationLink = 2;
    public const ulong OperationGeneric = 4;
    public const ulong OperationPrivate = 8;
    public const ulong OperationMove = 16;
    public const ulong OperationDelete = 32;

    /// <summary>注册到内容视图的 pasteboard 类型（NSString 值）。包含旧式文件名列表以兼容老应用。</summary>
    public static readonly string[] PasteboardTypes =
    {
        "public.utf8-plain-text",
        "public.html",
        "public.file-url",
        "public.url",
        "NSFilenamesPboardType",
    };

    /// <summary>合并静态 pasteboard 类型与运行期从 <c>[NSFilePromiseReceiver readableDraggedTypes]</c> 获取的 promise 类型并去重。</summary>
    public static string[] CombineDraggedTypes(IEnumerable<string>? promiseTypes)
    {
        var list = new List<string>(PasteboardTypes.Length + 8);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in PasteboardTypes)
            if (seen.Add(type)) list.Add(type);
        if (promiseTypes is not null)
        {
            foreach (var type in promiseTypes)
                if (!string.IsNullOrEmpty(type) && seen.Add(type)) list.Add(type);
        }
        return list.ToArray();
    }

    /// <summary>框架效果 → NSDragOperation 位。</summary>
    public static ulong ToOperation(DragDropEffects effects)
    {
        ulong operation = OperationNone;
        if ((effects & DragDropEffects.Copy) != 0) operation |= OperationCopy;
        if ((effects & DragDropEffects.Move) != 0) operation |= OperationMove;
        if ((effects & DragDropEffects.Link) != 0) operation |= OperationLink;
        return operation;
    }

    /// <summary>NSDragOperation 位 → 框架效果。Generic 没有对应语义，按 Copy 处理；Private / Delete 忽略。</summary>
    public static DragDropEffects FromOperation(ulong operation)
    {
        var effects = DragDropEffects.None;
        if ((operation & OperationCopy) != 0) effects |= DragDropEffects.Copy;
        else if ((operation & OperationGeneric) != 0) effects |= DragDropEffects.Copy;
        if ((operation & OperationMove) != 0) effects |= DragDropEffects.Move;
        if ((operation & OperationLink) != 0) effects |= DragDropEffects.Link;
        return effects;
    }

    /// <summary>把视图坐标的 y（原点左下）换成客户区逻辑像素的 y（原点左上）。</summary>
    public static double ClientY(double viewY, double clientHeight) => clientHeight - viewY;

    /// <summary>该 pasteboard 类型是否为 AppKit 文件承诺（NSFilePromiseReceiver / 旧式 NSFilesPromisePboardType）内部类型。</summary>
    public static bool IsPromiseType(string? type) =>
        type is "NSFilesPromisePboardType"
            or "com.apple.NSFilePromiseItemMetaData"
            or "com.apple.pasteboard.promised-file-content-type"
            or "com.apple.pasteboard.promised-file-url"
            or "com.apple.pasteboard.promised-suggested-file-name"
            or "com.apple.pasteboard.promised-file-url-list";

    /// <summary>该 pasteboard 类型是否已经由 <see cref="DataTransfer"/> 的具名属性（Text / Html / Files / Uris）或文件承诺读取。</summary>
    public static bool IsStandardType(string? type) =>
        type is "public.utf8-plain-text" or "public.html" or "public.file-url" or "public.url" or "NSFilenamesPboardType"
        || IsPromiseType(type);
}
