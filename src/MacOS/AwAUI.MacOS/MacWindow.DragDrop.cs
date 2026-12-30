using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.MacOS.Interop;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>一次进行中的拖放源会话：源允许的效果与等待最终效果的完成源。</summary>
internal sealed class MacDragRequest
{
    public MacDragRequest(DragDropEffects allowed) => Allowed = allowed;

    public DragDropEffects Allowed { get; }

    public TaskCompletionSource<DragDropEffects> Completion { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// 拖动源对象（AwAUIDragSource）与托管请求的对应表。AppKit 在
/// <c>draggingSession:sourceOperationMaskForDraggingContext:</c> 与
/// <c>draggingSession:endedAtPoint:operation:</c> 中只给出 source 的 self 指针。
/// </summary>
internal static class MacDragSessions
{
    static readonly object Gate = new();
    static readonly Dictionary<IntPtr, MacDragRequest> Active = new();

    public static void Register(IntPtr source, MacDragRequest request)
    {
        lock (Gate) Active[source] = request;
    }

    /// <summary>源在拖动过程中回答允许的效果（NSDragOperation 位）。</summary>
    public static ulong OperationMask(IntPtr source)
    {
        lock (Gate)
            return Active.TryGetValue(source, out var request)
                ? MacDragLogic.ToOperation(request.Allowed)
                : MacDragLogic.OperationNone;
    }

    /// <summary>拖动结束：完成等待的任务并释放源对象自己的 +1 引用。</summary>
    public static void Ended(IntPtr source, ulong operation)
    {
        MacDragRequest? request;
        lock (Gate)
        {
            if (!Active.TryGetValue(source, out request)) return;
            Active.Remove(source);
        }
        // 先释放自己的引用；AppKit 在本次回调期间仍持有会话与源
        Send(source, Sel("release"));
        request.Completion.TrySetResult(MacDragLogic.FromOperation(operation) & request.Allowed);
    }

    /// <summary>开始失败时取消登记并释放源对象。</summary>
    public static void Cancel(IntPtr source)
    {
        MacDragRequest? request;
        lock (Gate)
        {
            if (!Active.TryGetValue(source, out request)) return;
            Active.Remove(source);
        }
        Send(source, Sel("release"));
        request.Completion.TrySetResult(DragDropEffects.None);
    }
}

/// <summary>窗口的拖动源能力（<see cref="DragSource"/>）：经 <c>GetFeature&lt;DragSource&gt;()</c> 查询。</summary>
internal sealed class MacDragSource : DragSource
{
    readonly MacWindow _window;

    public MacDragSource(MacWindow window) => _window = window;

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects) =>
        StartDragAsync(data, allowedEffects, visual: null);

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (data.IsEmpty || allowedEffects == DragDropEffects.None)
            return Task.FromResult(DragDropEffects.None);
        return _window.BeginDrag(data, allowedEffects, visual);
    }
}

/// <summary>从 NSDraggingInfo 的 pasteboard 读取 <see cref="DataTransfer"/>。</summary>
internal static class MacDragData
{
    const string TextType = "public.utf8-plain-text";
    const string HtmlType = "public.html";
    const string UrlType = "public.url";
    const string FileUrlType = "public.file-url";
    const string LegacyFilenamesType = "NSFilenamesPboardType";

    const int MaxTypeLength = 256;
    const int MaxPaths = 4096;
    const long MaxCustomBytes = 16L * 1024 * 1024;
    const long MaxCustomTotal = 64L * 1024 * 1024;

    public static DataTransfer Read(IntPtr pasteboard) => Read(pasteboard, preview: true, out _);

    public static DataTransfer Read(IntPtr pasteboard, bool preview, out MacFilePromiseBatch? promiseBatch)
    {
        promiseBatch = null;
        var data = new DataTransfer();
        if (pasteboard == IntPtr.Zero) return data;

        data.Text = ReadString(pasteboard, TextType);
        data.Html = ReadString(pasteboard, HtmlType);

        var rawPaths = new List<string>();
        var uris = new List<Uri>();

        // 现代格式：NSURL 对象（文件与普通 URL）
        var classes = Send(Class("NSArray"), Sel("arrayWithObject:"), Class("NSURL"));
        var options = Send(Class("NSDictionary"), Sel("dictionary"));
        var objects = Send(pasteboard, Sel("readObjectsForClasses:options:"), classes, options);
        if (objects != IntPtr.Zero)
        {
            int count = Count(objects);
            for (int i = 0; i < count; i++)
            {
                var item = Send(objects, Sel("objectAtIndex:"), (long)i);
                if (item == IntPtr.Zero || SendByte(item, Sel("isKindOfClass:"), Class("NSURL")) == 0) continue;
                if (SendByte(item, Sel("isFileURL")) != 0)
                {
                    if (rawPaths.Count >= MaxPaths) continue;
                    var path = MacStoragePaths.Normalize(GetString(Send(item, Sel("path")), MacStoragePaths.MaxPathLength));
                    if (path is not null) rawPaths.Add(path);
                }
                else
                {
                    TryAddUri(uris, GetString(Send(item, Sel("absoluteString")), Clipboard.MaxTextLength));
                }
            }
        }

        // 旧格式：NSFilenamesPboardType（NSString 路径数组）
        if (rawPaths.Count == 0) ReadLegacyFiles(pasteboard, rawPaths);

        if (rawPaths.Count > 0)
        {
            StorageTransferPaths.ClassifyLocalPaths(
                rawPaths,
                static p => new MacStorageFile(p),
                static p => new MacStorageFolder(p),
                out var files,
                out var folders);
            data.Files = files;
            data.Folders = folders;
        }

        // 外部虚拟文件承诺（NSFilePromiseReceiver）：预览仅构造不读内容的占位 VirtualStorageFile；
        // 放下阶段构造可异步兑现的 VirtualStorageFile 并把批次交给 PerformDrag 在接受后后台兑现。
        var promisedFiles = MacFilePromises.ReadFromPasteboard(pasteboard, rawPaths.Count, preview, out promiseBatch);
        if (promisedFiles.Count > 0)
        {
            if (data.Files.Count == 0)
            {
                data.Files = promisedFiles;
            }
            else
            {
                var merged = new List<StorageFile>(data.Files.Count + promisedFiles.Count);
                merged.AddRange(data.Files);
                merged.AddRange(promisedFiles);
                data.Files = merged;
            }
        }

        // 只有文本形式的 URL（某些应用不提供 NSURL 对象）
        if (uris.Count == 0 && data.Files.Count == 0 && data.Folders.Count == 0)
            TryAddUri(uris, ReadString(pasteboard, UrlType));

        data.Uris = uris;
        ReadCustom(pasteboard, data);
        return data;
    }

    static void ReadLegacyFiles(IntPtr pasteboard, List<string> paths)
    {
        var type = NewString(LegacyFilenamesType);
        var plist = Send(pasteboard, Sel("propertyListForType:"), type);
        Release(type);
        if (plist == IntPtr.Zero || SendByte(plist, Sel("isKindOfClass:"), Class("NSArray")) == 0) return;

        int count = Count(plist);
        for (int i = 0; i < count && paths.Count < MaxPaths; i++)
        {
            var path = MacStoragePaths.Normalize(GetString(Send(plist, Sel("objectAtIndex:"), (long)i), MacStoragePaths.MaxPathLength));
            if (path is not null) paths.Add(path);
        }
    }

    static void ReadCustom(IntPtr pasteboard, DataTransfer data)
    {
        var types = Send(pasteboard, Sel("types"));
        if (types == IntPtr.Zero) return;
        long total = 0;
        int count = Count(types);
        for (int i = 0; i < count; i++)
        {
            var typeName = GetString(Send(types, Sel("objectAtIndex:"), (long)i), MaxTypeLength);
            if (string.IsNullOrEmpty(typeName) || MacDragLogic.IsStandardType(typeName)) continue;
            if (data.Custom.ContainsKey(typeName!)) continue;

            var type = NewString(typeName!);
            var nsData = Send(pasteboard, Sel("dataForType:"), type);
            Release(type);
            if (nsData == IntPtr.Zero) continue;

            ulong length = SendULong(nsData, Sel("length"));
            if (length == 0 || length > (ulong)MaxCustomBytes || total + (long)length > MaxCustomTotal) continue;
            var bytes = new byte[(int)length];
            var source = Send(nsData, Sel("bytes"));
            if (source == IntPtr.Zero) continue;
            Marshal.Copy(source, bytes, 0, bytes.Length);
            data.Custom[typeName!] = bytes;
            total += (long)length;
        }
    }

    static string? ReadString(IntPtr pasteboard, string typeName)
    {
        var type = NewString(typeName);
        var value = Send(pasteboard, Sel("stringForType:"), type);
        Release(type);
        var text = GetString(value, Clipboard.MaxTextLength);
        return string.IsNullOrEmpty(text) ? null : text;
    }

    static void TryAddUri(List<Uri> uris, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)) uris.Add(uri);
    }

    static int Count(IntPtr array) =>
        array == IntPtr.Zero ? 0 : (int)Math.Min(SendULong(array, Sel("count")), int.MaxValue);
}

/// <summary>构造 NSDraggingItem 列表（NSPasteboardItem + 1×1 的拖动图像）。</summary>
internal static unsafe class MacDragItems
{
    const string TextType = "public.utf8-plain-text";
    const string HtmlType = "public.html";
    const string UrlType = "public.url";
    const string FileUrlType = "public.file-url";

    /// <summary>返回 +1 的 NSMutableArray；没有任何数据时返回 0。调用方负责 Release。</summary>
    public static IntPtr Create(DataTransfer data, IntPtr view, IntPtr currentEvent, DragVisual? visual = null)
    {
        var list = Send(Send(Class("NSMutableArray"), Sel("alloc")), Sel("init"));
        bool any = false;
        DragVisual? pendingVisual = visual;

        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in data.Files)
        {
            var path = MacStoragePaths.Normalize(file?.Path);
            if (path is null || !seenPaths.Add(path)) continue;
            AddFileUrlItem(list, path, view, currentEvent, ref pendingVisual);
            any = true;
        }

        foreach (var folder in data.Folders)
        {
            var path = MacStoragePaths.Normalize(folder?.Path);
            if (path is null || !seenPaths.Add(path)) continue;
            AddFileUrlItem(list, path, view, currentEvent, ref pendingVisual);
            any = true;
        }

        foreach (var uri in data.Uris)
        {
            var item = NewPasteboardItem();
            SetString(item, uri.AbsoluteUri, UrlType);
            AddDraggingItem(list, item, view, currentEvent, pendingVisual);
            pendingVisual = null;
            Release(item);
            any = true;
        }

        if (data.Text is not null || data.Html is not null || data.Custom.Count > 0)
        {
            var item = NewPasteboardItem();
            if (data.Text is not null) SetString(item, data.Text, TextType);
            if (data.Html is not null) SetString(item, data.Html, HtmlType);
            foreach (var pair in data.Custom)
            {
                if (pair.Value is { Length: > 0 }) SetData(item, pair.Value, pair.Key);
            }
            AddDraggingItem(list, item, view, currentEvent, pendingVisual);
            pendingVisual = null;
            Release(item);
            any = true;
        }

        if (!any || Count(list) == 0)
        {
            Release(list);
            return IntPtr.Zero;
        }
        return list;
    }

    static void AddFileUrlItem(IntPtr list, string path, IntPtr view, IntPtr currentEvent, ref DragVisual? pendingVisual)
    {
        var item = NewPasteboardItem();
        var nsPath = NewString(path);
        var url = Send(Class("NSURL"), Sel("fileURLWithPath:"), nsPath);
        Release(nsPath);
        if (url != IntPtr.Zero)
        {
            var absolute = GetString(Send(url, Sel("absoluteString")), MacStoragePaths.MaxPathLength);
            if (absolute is not null) SetString(item, absolute, FileUrlType);
        }
        AddDraggingItem(list, item, view, currentEvent, pendingVisual);
        pendingVisual = null;
        Release(item);
    }

    static int Count(IntPtr array) =>
        array == IntPtr.Zero ? 0 : (int)Math.Min(SendULong(array, Sel("count")), int.MaxValue);

    static IntPtr NewPasteboardItem() =>
        Send(Send(Class("NSPasteboardItem"), Sel("alloc")), Sel("init"));

    static void SetString(IntPtr item, string value, string typeName)
    {
        var type = NewString(typeName);
        var text = NewString(value);
        SendByte(item, Sel("setString:forType:"), text, type);
        Release(text);
        Release(type);
    }

    static void SetData(IntPtr item, byte[] bytes, string typeName)
    {
        fixed (byte* p = bytes)
        {
            var nsData = Send(Class("NSData"), Sel("dataWithBytes:length:"), (char*)p, (ulong)bytes.Length);
            if (nsData == IntPtr.Zero) return;
            var type = NewString(typeName);
            SendByte(item, Sel("setData:forType:"), nsData, type);
            Release(type);
        }
    }

    static void AddDraggingItem(IntPtr list, IntPtr pasteboardItem, IntPtr view, IntPtr currentEvent, DragVisual? visual)
    {
        var draggingItem = Send(Send(Class("NSDraggingItem"), Sel("alloc")), Sel("initWithPasteboardWriter:"), pasteboardItem);
        if (draggingItem == IntPtr.Zero) return;

        IntPtr image = IntPtr.Zero;
        double frameWidth = 1;
        double frameHeight = 1;
        double anchorX = 0;
        double anchorY = 0;
        if (visual?.Image is { Width: > 0, Height: > 0 } bmp)
        {
            image = MacImages.CreateNSImage(bmp);
            if (image != IntPtr.Zero)
            {
                frameWidth = bmp.Width;
                frameHeight = bmp.Height;
                anchorX = visual.Anchor.X;
                anchorY = visual.Anchor.Y;
            }
        }
        if (image == IntPtr.Zero)
            image = SendSize(Send(Class("NSImage"), Sel("alloc")), Sel("initWithSize:"), new NSSize(1, 1));
        try
        {
            var windowPoint = SendPoint(currentEvent, Sel("locationInWindow"));
            var local = SendPoint(view, Sel("convertPoint:fromView:"), windowPoint, IntPtr.Zero);
            bool flipped = SendByte(view, Sel("isFlipped")) != 0;
            double originX = local.X - anchorX;
            double originY = flipped ? local.Y - anchorY : local.Y - (frameHeight - anchorY);
            SendVoidRectObj(draggingItem, Sel("setDraggingFrame:contents:"), new NSRect(originX, originY, frameWidth, frameHeight), image);
            Send(list, Sel("addObject:"), draggingItem);
        }
        finally
        {
            if (image != IntPtr.Zero) Release(image);
            Release(draggingItem);
        }
    }
}

// 拖放目标（窗口内容视图）与拖放源入口。视图的 draggingDestination 回调在 MacPlatform 里注册。
public sealed partial class MacWindow
{
    MacDragSource? _dragSource;

    /// <summary>
    /// 当前拖动目标会话缓存的 pasteboard 内容。<c>draggingUpdated:</c> 在每个指针刻度都会调用，
    /// 而一次会话的 pasteboard 内容不变，因此在 <c>draggingEntered:</c> 读一次后复用；退出 / 放下时清空。
    /// </summary>
    DataTransfer? _dragData;
    bool _dragHasFilePromises;

    /// <summary>动态注册的 pasteboard 类型：文本、HTML、文件 URL、普通 URL 与 NSFilePromiseReceiver 可读类型。</summary>
    internal void RegisterDragTypes()
    {
        var types = Send(Class("NSMutableArray"), Sel("array"));
        var allTypes = MacDragLogic.CombineDraggedTypes(MacFilePromises.GetReadableDraggedTypes());
        foreach (var name in allTypes)
        {
            var value = NewString(name);
            Send(types, Sel("addObject:"), value);
            Release(value);
        }
        Send(_view, Sel("registerForDraggedTypes:"), types);
    }

    /// <summary>拖动源的窗口入口（GetFeature&lt;DragSource&gt;() 使用）。</summary>
    internal Task<DragDropEffects> BeginDrag(DataTransfer data, DragDropEffects allowedEffects, DragVisual? visual = null)
    {
        if (_closed || !_platform.Dispatcher.CheckAccess()) return Task.FromResult(DragDropEffects.None);

        var app = Send(Class("NSApplication"), Sel("sharedApplication"));
        var current = Send(app, Sel("currentEvent"));
        if (current == IntPtr.Zero) return Task.FromResult(DragDropEffects.None);

        IntPtr source = IntPtr.Zero;
        var pool = objc_autoreleasePoolPush();
        try
        {
            var items = MacDragItems.Create(data, _view, current, visual);
            if (items == IntPtr.Zero) return Task.FromResult(DragDropEffects.None);

            source = Send(Send(Class("AwAUIDragSource"), Sel("alloc")), Sel("init"));
            if (source == IntPtr.Zero)
            {
                Release(items);
                return Task.FromResult(DragDropEffects.None);
            }

            var request = new MacDragRequest(allowedEffects);
            MacDragSessions.Register(source, request);
            Send(_view, Sel("beginDraggingSessionWithItems:event:source:"), items, current, source);
            Release(items);
            return request.Completion.Task;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (source != IntPtr.Zero) MacDragSessions.Cancel(source);
            // 原生调用失败时放弃这次拖动，而不是让异常穿过事件处理
            return Task.FromResult(DragDropEffects.None);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>draggingEntered: / draggingUpdated: 的回调目标。返回 NSDragOperation 位。</summary>
    internal ulong HandleDragOperation(IntPtr selector, IntPtr sender)
    {
        if (Events is not IWindowDragDropEvents events)
        {
            _dragData = null;
            _dragHasFilePromises = false;
            return MacDragLogic.OperationNone;
        }

        bool entered = selector == Sel("draggingEntered:");
        RawDragEvent raw;
        try
        {
            // 进入时读一次 pasteboard（预览模式绝不兑现 file promise）；后续 draggingUpdated: 复用同一 DataTransfer。
            if (entered || _dragData is null)
            {
                _dragData = MacDragData.Read(Send(sender, Sel("draggingPasteboard")), preview: true, out _);
                _dragHasFilePromises = ContainsVirtualFiles(_dragData);
            }
            raw = CreateDragEvent(sender, _dragData);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _dragData = null;
            _dragHasFilePromises = false;
            return MacDragLogic.OperationNone;
        }

        var result = entered ? events.OnDragEnter(raw) : events.OnDragOver(raw);
        return MacDragLogic.ToOperation(result & raw.AllowedEffects);
    }

    /// <summary>draggingExited: 的回调目标。</summary>
    internal void HandleDragLeave()
    {
        _dragData = null;
        _dragHasFilePromises = false;
        (Events as IWindowDragDropEvents)?.OnDragLeave();
    }

    /// <summary>performDragOperation: 的回调目标：只有目标选择了非 None 的效果才接受放下。</summary>
    internal bool PerformDrag(IntPtr sender)
    {
        if (Events is not IWindowDragDropEvents events)
        {
            _dragData = null;
            _dragHasFilePromises = false;
            return false;
        }

        RawDragEvent raw;
        MacFilePromiseBatch? promiseBatch = null;
        bool batchHandled = false;
        try
        {
            // 含有 file promise 时必须重新以放下模式读取（构造可异步兑现的 VirtualStorageFile）；
            // 否则若进入阶段已有非空缓存就直接复用。
            var data = !_dragHasFilePromises && _dragData is { IsEmpty: false }
                ? _dragData
                : MacDragData.Read(Send(sender, Sel("draggingPasteboard")), preview: false, out promiseBatch);
            raw = CreateDragEvent(sender, data);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (promiseBatch is not null) MacFilePromises.AbortDropBatch(promiseBatch);
            _dragData = null;
            _dragHasFilePromises = false;
            return false;
        }
        finally
        {
            _dragData = null; // 会话结束（无论接受与否）
            _dragHasFilePromises = false;
        }

        try
        {
            var result = events.OnDrop(raw) & raw.AllowedEffects;
            bool accepted = result != DragDropEffects.None;
            if (promiseBatch is not null)
            {
                if (accepted)
                    MacFilePromises.StartDropBatch(promiseBatch);
                else
                    MacFilePromises.AbortDropBatch(promiseBatch);
                batchHandled = true;
            }
            return accepted;
        }
        finally
        {
            if (promiseBatch is not null && !batchHandled)
                MacFilePromises.AbortDropBatch(promiseBatch);
        }
    }

    static bool ContainsVirtualFiles(DataTransfer data)
    {
        foreach (var file in data.Files)
            if (file is VirtualStorageFile) return true;
        return false;
    }

    RawDragEvent CreateDragEvent(IntPtr sender, DataTransfer data)
    {
        var allowed = MacDragLogic.FromOperation(SendULong(sender, Sel("draggingSourceOperationMask")));
        var location = SendPoint(sender, Sel("draggingLocation"));
        var local = SendPoint(_view, Sel("convertPoint:fromView:"), location, IntPtr.Zero);
        var position = new Point((float)local.X,
            (float)MacDragLogic.ClientY(local.Y, ClientSize.Height));
        var modifiers = KeyMap.Modifiers(SendULong(Class("NSEvent"), Sel("modifierFlags")));
        return new RawDragEvent(data, position, allowed, modifiers);
    }
}
