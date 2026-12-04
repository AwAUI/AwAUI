using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Views;
using AwAUI.Platform;
using AndroidUri = Android.Net.Uri;

namespace AwAUI.Android;

/// <summary>
/// Android 跨应用拖放源（<see cref="DragSource"/>）：通过 <see cref="View.StartDragAndDrop"/> 发起系统拖动。
/// </summary>
internal sealed class AndroidDragSource : DragSource
{
    readonly AndroidWindow _window;
    TaskCompletionSource<DragDropEffects>? _pendingDrag;
    DragDropEffects _pendingAllowed;

    public AndroidDragSource(AndroidWindow window) => _window = window;

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (data.IsEmpty || allowedEffects == DragDropEffects.None)
            return Task.FromResult(DragDropEffects.None);

        var clip = BuildClipData(data);
        if (clip is null) return Task.FromResult(DragDropEffects.None);

        _pendingDrag?.TrySetResult(DragDropEffects.None);
        var tcs = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingDrag = tcs;
        _pendingAllowed = allowedEffects;

        var view = _window.View;
        using var shadow = new View.DragShadowBuilder(view);
        DragFlags flags = DragFlags.Global;
        if (data.Files.Count > 0)
            flags |= DragFlags.GlobalUriRead;

        bool started = view.StartDragAndDrop(clip, shadow, null, (int)flags);
        if (!started)
        {
            _pendingDrag = null;
            return Task.FromResult(DragDropEffects.None);
        }
        return tcs.Task;
    }

    internal void NotifyDragEnded(bool accepted)
    {
        var pending = _pendingDrag;
        _pendingDrag = null;
        if (pending is null) return;
        pending.TrySetResult(accepted ? ResolvePrimaryEffect(_pendingAllowed) : DragDropEffects.None);
    }

    static DragDropEffects ResolvePrimaryEffect(DragDropEffects allowed)
    {
        if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        if ((allowed & DragDropEffects.Move) != 0) return DragDropEffects.Move;
        if ((allowed & DragDropEffects.Link) != 0) return DragDropEffects.Link;
        return DragDropEffects.None;
    }

    static ClipData? BuildClipData(DataTransfer data)
    {
        if (!string.IsNullOrEmpty(data.Html))
            return ClipData.NewHtmlText("AwAUI", data.Text ?? data.Html, data.Html);
        if (!string.IsNullOrEmpty(data.Text))
            return ClipData.NewPlainText("AwAUI", data.Text);
        if (data.Uris.Count > 0)
        {
            var uri = AndroidUri.Parse(data.Uris[0].AbsoluteUri);
            if (uri is not null)
                return ClipData.NewRawUri("AwAUI", uri);
        }
        if (data.Files.Count > 0)
        {
            AndroidUri? uri = data.Files[0] is AndroidStorageFile asf
                ? asf.ContentUri
                : AndroidUri.Parse(data.Files[0].Path);
            if (uri is not null)
                return ClipData.NewRawUri("AwAUI", uri);
        }
        return null;
    }
}

/// <summary>
/// Android 拖放目标监听（<see cref="View.IOnDragListener"/>）：把系统 <see cref="DragEvent"/> 路由到
/// <see cref="IWindowDragDropEvents"/>。
/// </summary>
internal sealed class AndroidDragDropListener : Java.Lang.Object, View.IOnDragListener
{
    readonly AndroidWindow _window;
    readonly Activity _activity;
    readonly AndroidDragSource _dragSource;
    DataTransfer _activeTransfer = new();

    public AndroidDragDropListener(AndroidWindow window, Activity activity, AndroidDragSource dragSource)
    {
        _window = window;
        _activity = activity;
        _dragSource = dragSource;
    }

    public bool OnDrag(View? v, DragEvent? e)
    {
        if (e is null) return false;
        var dragEvents = _window.Events as IWindowDragDropEvents;
        double scale = _window.RenderScale;
        var pos = new Point((float)(e.GetX() / scale), (float)(e.GetY() / scale));

        switch (e.Action)
        {
            case DragAction.Started:
                _activeTransfer = new DataTransfer();
                return dragEvents is not null;

            case DragAction.Entered:
                if (dragEvents is null) return false;
                dragEvents.OnDragEnter(new RawDragEvent(_activeTransfer, pos, DragDropEffects.Copy | DragDropEffects.Move, KeyModifiers.None));
                return true;

            case DragAction.Location:
                if (dragEvents is null) return false;
                dragEvents.OnDragOver(new RawDragEvent(_activeTransfer, pos, DragDropEffects.Copy | DragDropEffects.Move, KeyModifiers.None));
                return true;

            case DragAction.Exited:
                dragEvents?.OnDragLeave();
                return true;

            case DragAction.Drop:
            {
                if (dragEvents is null) return false;
                IDisposable? permission = null;
                try
                {
                    if (OperatingSystem.IsAndroidVersionAtLeast(24))
                        permission = _activity.RequestDragAndDropPermissions(e);
                    var transfer = ExtractDataTransfer(e.ClipData);
                    var effect = dragEvents.OnDrop(new RawDragEvent(transfer, pos, DragDropEffects.Copy | DragDropEffects.Move, KeyModifiers.None));
                    return effect != DragDropEffects.None;
                }
                finally
                {
                    permission?.Dispose();
                }
            }

            case DragAction.Ended:
                _dragSource.NotifyDragEnded(e.Result);
                return true;

            default:
                return false;
        }
    }

    DataTransfer ExtractDataTransfer(ClipData? clip)
    {
        var transfer = new DataTransfer();
        if (clip is null || clip.ItemCount == 0) return transfer;

        var uris = new List<Uri>();
        var files = new List<StorageFile>();

        for (int i = 0; i < clip.ItemCount; i++)
        {
            var item = clip.GetItemAt(i);
            if (item is null) continue;
            if (transfer.Html is null && !string.IsNullOrEmpty(item.HtmlText))
                transfer.Html = Clipboard.LimitLength(item.HtmlText!);
            if (transfer.Text is null && !string.IsNullOrEmpty(item.Text))
                transfer.Text = Clipboard.LimitLength(item.Text!);
            if (item.Uri is { } androidUri)
            {
                string? raw = androidUri.ToString();
                if (!string.IsNullOrEmpty(raw))
                {
                    if (raw!.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                    {
                        files.Add(new AndroidStorageFile(_activity, androidUri));
                    }
                    else if (Uri.TryCreate(raw, UriKind.Absolute, out var parsed))
                    {
                        uris.Add(parsed);
                    }
                }
            }
        }

        if (uris.Count > 0) transfer.Uris = uris;
        if (files.Count > 0) transfer.Files = files;
        return transfer;
    }
}
