using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>鸿蒙跨应用拖放发起请求（通过宿主桥传递给 ArkTS UDMF / <c>dragController</c>）。</summary>
public readonly struct OhosDragStartRequest
{
    public OhosDragStartRequest(
        string? text,
        string? html,
        IReadOnlyList<string>? filePaths,
        DragDropEffects allowedEffects)
    {
        Text = text;
        Html = html;
        FilePaths = filePaths ?? Array.Empty<string>();
        AllowedEffects = allowedEffects;
    }

    public string? Text { get; }
    public string? Html { get; }
    public IReadOnlyList<string> FilePaths { get; }
    public DragDropEffects AllowedEffects { get; }
}

/// <summary>
/// HarmonyOS 跨应用拖放源（<see cref="DragSource"/>）与入站拖放事件路由：
/// 出站通过 <see cref="OhosHostBridge.StartDragDrop"/> 发起系统 UDMF 拖动，
/// 入站把 ArkUI <c>XComponent</c> 的 <c>onDragEnter/Move/Leave/Drop</c> 物理像素坐标换算为 DIPs 后派发给 <see cref="IWindowDragDropEvents"/>。
/// </summary>
public sealed class OhosDragSource : DragSource
{
    readonly OhosWindow _window;
    readonly OhosHostBridge _hostBridge;
    readonly object _gate = new();
    TaskCompletionSource<DragDropEffects>? _pendingDrag;
    DragDropEffects _pendingAllowed;
    DataTransfer _activeTransfer = new();

    internal OhosDragSource(OhosWindow window, OhosHostBridge hostBridge)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _hostBridge = hostBridge ?? throw new ArgumentNullException(nameof(hostBridge));
    }

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (data.IsEmpty || allowedEffects == DragDropEffects.None)
            return Task.FromResult(DragDropEffects.None);

        string? text = !string.IsNullOrEmpty(data.Text) ? Clipboard.LimitLength(data.Text!) : null;
        string? html = !string.IsNullOrEmpty(data.Html) ? Clipboard.LimitLength(data.Html!) : null;

        List<string>? filePaths = null;
        if (data.Files.Count > 0)
        {
            filePaths = new List<string>(data.Files.Count);
            for (int i = 0; i < data.Files.Count; i++)
            {
                string path = data.Files[i].Path;
                if (!string.IsNullOrWhiteSpace(path))
                    filePaths.Add(path);
            }
        }

        if (text is null && html is null && (filePaths is null || filePaths.Count == 0) && data.Uris.Count > 0)
            text = Clipboard.LimitLength(data.Uris[0].AbsoluteUri);

        if (text is null && html is null && (filePaths is null || filePaths.Count == 0))
            return Task.FromResult(DragDropEffects.None);

        var request = new OhosDragStartRequest(text, html, filePaths, allowedEffects);

        var tcs = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<DragDropEffects>? previous;
        lock (_gate)
        {
            previous = _pendingDrag;
            _pendingDrag = tcs;
            _pendingAllowed = allowedEffects;
        }
        previous?.TrySetResult(DragDropEffects.None);

        bool started;
        try
        {
            started = _hostBridge.StartDragDrop(request);
        }
        catch
        {
            started = false;
        }

        if (!started)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pendingDrag, tcs))
                {
                    _pendingDrag = null;
                    _pendingAllowed = DragDropEffects.None;
                }
            }
            tcs.TrySetResult(DragDropEffects.None);
            return Task.FromResult(DragDropEffects.None);
        }

        return tcs.Task;
    }

    /// <summary>由宿主在系统拖动结束时回调（成功放下或取消），完成挂起的 <see cref="StartDragAsync"/>。</summary>
    public void NotifyDragEnded(bool accepted)
    {
        TaskCompletionSource<DragDropEffects>? pending;
        DragDropEffects allowed;
        lock (_gate)
        {
            pending = _pendingDrag;
            allowed = _pendingAllowed;
            _pendingDrag = null;
            _pendingAllowed = DragDropEffects.None;
        }

        if (pending is null) return;
        pending.TrySetResult(accepted ? ResolvePrimaryEffect(allowed) : DragDropEffects.None);
    }

    /// <summary>入站拖动进入窗口（物理像素坐标自动按 <see cref="OhosWindow.RenderScale"/> 换算为逻辑像素）。</summary>
    public DragDropEffects NotifyDragEnter(
        float physicalX,
        float physicalY,
        string? text,
        string? html,
        IReadOnlyList<string>? filePaths,
        DragDropEffects allowedEffects,
        OhosKeyModifierFlags modifiers = OhosKeyModifierFlags.None)
    {
        var transfer = BuildInboundTransfer(text, html, filePaths);
        _activeTransfer = transfer;
        var dragEvents = _window.Events as IWindowDragDropEvents;
        if (dragEvents is null) return DragDropEffects.None;

        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, _window.RenderScale);
        var mods = OhosInputMapping.MapModifiers(modifiers);
        var effect = dragEvents.OnDragEnter(new RawDragEvent(transfer, pos, allowedEffects, mods));
        return effect & allowedEffects;
    }

    /// <summary>入站拖动在窗口内移动。</summary>
    public DragDropEffects NotifyDragOver(
        float physicalX,
        float physicalY,
        DragDropEffects allowedEffects,
        OhosKeyModifierFlags modifiers = OhosKeyModifierFlags.None)
    {
        var dragEvents = _window.Events as IWindowDragDropEvents;
        if (dragEvents is null) return DragDropEffects.None;

        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, _window.RenderScale);
        var mods = OhosInputMapping.MapModifiers(modifiers);
        var effect = dragEvents.OnDragOver(new RawDragEvent(_activeTransfer, pos, allowedEffects, mods));
        return effect & allowedEffects;
    }

    /// <summary>入站拖动离开窗口。</summary>
    public void NotifyDragLeave()
    {
        _activeTransfer = new DataTransfer();
        (_window.Events as IWindowDragDropEvents)?.OnDragLeave();
    }

    /// <summary>入站拖动在窗口内放下（物理像素坐标自动换算为逻辑像素）。</summary>
    public DragDropEffects NotifyDrop(
        float physicalX,
        float physicalY,
        string? text,
        string? html,
        IReadOnlyList<string>? filePaths,
        DragDropEffects allowedEffects,
        OhosKeyModifierFlags modifiers = OhosKeyModifierFlags.None)
    {
        var transfer = BuildInboundTransfer(text, html, filePaths);
        if (transfer.IsEmpty && !_activeTransfer.IsEmpty)
            transfer = _activeTransfer;
        _activeTransfer = new DataTransfer();

        var dragEvents = _window.Events as IWindowDragDropEvents;
        if (dragEvents is null) return DragDropEffects.None;

        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, _window.RenderScale);
        var mods = OhosInputMapping.MapModifiers(modifiers);
        var effect = dragEvents.OnDrop(new RawDragEvent(transfer, pos, allowedEffects, mods));
        return effect & allowedEffects;
    }

    static DragDropEffects ResolvePrimaryEffect(DragDropEffects allowed)
    {
        if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        if ((allowed & DragDropEffects.Move) != 0) return DragDropEffects.Move;
        if ((allowed & DragDropEffects.Link) != 0) return DragDropEffects.Link;
        return DragDropEffects.None;
    }

    static DataTransfer BuildInboundTransfer(string? text, string? html, IReadOnlyList<string>? filePaths)
    {
        var transfer = new DataTransfer();
        if (!string.IsNullOrEmpty(text))
            transfer.Text = Clipboard.LimitLength(text!);
        if (!string.IsNullOrEmpty(html))
            transfer.Html = Clipboard.LimitLength(html!);

        if (filePaths is not null && filePaths.Count > 0)
        {
            var files = new List<StorageFile>(filePaths.Count);
            for (int i = 0; i < filePaths.Count; i++)
            {
                string? raw = filePaths[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                files.Add(new OhosStorageFile(raw.Trim()));
            }
            if (files.Count > 0)
                transfer.Files = files;
        }

        return transfer;
    }
}
