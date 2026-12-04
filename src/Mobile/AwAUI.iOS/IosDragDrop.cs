using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;

namespace AwAUI.iOS;

/// <summary>
/// iOS 跨应用拖放源（<see cref="DragSource"/>）：缓存待拖动数据并与 <see cref="UIDragInteraction"/> 配合完成系统拖动。
/// </summary>
internal sealed class IosDragSource : DragSource
{
    DataTransfer? _pendingData;
    DragDropEffects _pendingAllowed;
    TaskCompletionSource<DragDropEffects>? _pendingTask;

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (data.IsEmpty || allowedEffects == DragDropEffects.None)
            return Task.FromResult(DragDropEffects.None);

        _pendingTask?.TrySetResult(DragDropEffects.None);
        _pendingData = data;
        _pendingAllowed = allowedEffects;
        _pendingTask = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _pendingTask.Task;
    }

    internal UIDragItem[] BuildDragItems()
    {
        var data = _pendingData;
        if (data is null || data.IsEmpty) return Array.Empty<UIDragItem>();

        var items = new List<UIDragItem>();
        if (!string.IsNullOrEmpty(data.Text))
        {
            var provider = new NSItemProvider(new NSString(data.Text!));
            items.Add(new UIDragItem(provider));
        }
        else if (!string.IsNullOrEmpty(data.Html))
        {
            var provider = new NSItemProvider();
            var bytes = NSData.FromString(data.Html!, NSStringEncoding.UTF8);
            if (bytes is not null)
            {
                provider.RegisterDataRepresentation(
                    UTTypes.Html.Identifier,
                    NSItemProviderRepresentationVisibility.All,
                    completionHandler =>
                    {
                        completionHandler(bytes, null);
                        return new NSProgress();
                    });
                items.Add(new UIDragItem(provider));
            }
        }
        else if (data.Uris.Count > 0)
        {
            var nsUrl = NSUrl.FromString(data.Uris[0].AbsoluteUri);
            if (nsUrl is not null)
                items.Add(new UIDragItem(new NSItemProvider(nsUrl)));
        }

        return items.ToArray();
    }

    internal void NotifySessionEnded(UIDropOperation operation)
    {
        var pending = _pendingTask;
        var allowed = _pendingAllowed;
        _pendingTask = null;
        _pendingData = null;
        if (pending is null) return;

        DragDropEffects effect = operation switch
        {
            UIDropOperation.Copy => (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None,
            UIDropOperation.Move => (allowed & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.None,
            _ => DragDropEffects.None,
        };
        pending.TrySetResult(effect);
    }
}

/// <summary>iOS <see cref="UIDragInteraction"/> 代理。</summary>
internal sealed class IosDragInteractionDelegate : NSObject, IUIDragInteractionDelegate
{
    readonly IosDragSource _source;

    public IosDragInteractionDelegate(IosDragSource source) => _source = source;

    public UIDragItem[] GetItemsForBeginningSession(UIDragInteraction interaction, IUIDragSession session) =>
        _source.BuildDragItems();

    [Export("dragInteraction:session:didEndWithOperation:")]
    public void SessionDidEnd(UIDragInteraction interaction, IUIDragSession session, UIDropOperation operation) =>
        _source.NotifySessionEnded(operation);
}

/// <summary>
/// iOS <see cref="UIDropInteraction"/> 代理：将系统拖放会话映射为 <see cref="IWindowDragDropEvents"/>。
/// </summary>
internal sealed class IosDropInteractionDelegate : NSObject, IUIDropInteractionDelegate
{
    readonly IosWindow _window;
    readonly UIView _view;

    public IosDropInteractionDelegate(IosWindow window, UIView view)
    {
        _window = window;
        _view = view;
    }

    [Export("dropInteraction:canHandleSession:")]
    public bool CanHandleSession(UIDropInteraction interaction, IUIDropSession session) =>
        _window.Events is IWindowDragDropEvents;

    [Export("dropInteraction:sessionDidEnter:")]
    public void SessionDidEnter(UIDropInteraction interaction, IUIDropSession session)
    {
        if (_window.Events is not IWindowDragDropEvents dragEvents) return;
        var pt = session.LocationInView(_view);
        dragEvents.OnDragEnter(new RawDragEvent(
            new DataTransfer(),
            new Point((float)pt.X, (float)pt.Y),
            DragDropEffects.Copy | DragDropEffects.Move,
            KeyModifiers.None));
    }

    [Export("dropInteraction:sessionDidUpdate:")]
    public UIDropProposal SessionDidUpdate(UIDropInteraction interaction, IUIDropSession session)
    {
        if (_window.Events is not IWindowDragDropEvents dragEvents)
            return new UIDropProposal(UIDropOperation.Cancel);

        var pt = session.LocationInView(_view);
        var effect = dragEvents.OnDragOver(new RawDragEvent(
            new DataTransfer(),
            new Point((float)pt.X, (float)pt.Y),
            DragDropEffects.Copy | DragDropEffects.Move,
            KeyModifiers.None));

        UIDropOperation op = effect switch
        {
            DragDropEffects.Copy => UIDropOperation.Copy,
            DragDropEffects.Move => UIDropOperation.Move,
            _ => UIDropOperation.Cancel,
        };
        return new UIDropProposal(op);
    }

    [Export("dropInteraction:sessionDidExit:")]
    public void SessionDidExit(UIDropInteraction interaction, IUIDropSession session) =>
        (_window.Events as IWindowDragDropEvents)?.OnDragLeave();

    [Export("dropInteraction:performDrop:")]
    public void PerformDrop(UIDropInteraction interaction, IUIDropSession session)
    {
        if (_window.Events is not IWindowDragDropEvents dragEvents) return;
        var pt = session.LocationInView(_view);
        var pos = new Point((float)pt.X, (float)pt.Y);
        var items = session.Items;
        if (items is null || items.Length == 0)
        {
            dragEvents.OnDrop(new RawDragEvent(new DataTransfer(), pos, DragDropEffects.Copy, KeyModifiers.None));
            return;
        }

        _ = LoadAndDispatchDropAsync(items, pos);
    }

    async Task LoadAndDispatchDropAsync(UIDragItem[] items, Point pos)
    {
        var transfer = new DataTransfer();
        var uris = new List<Uri>();

        for (int i = 0; i < items.Length; i++)
        {
            var provider = items[i].ItemProvider;
            if (provider is null) continue;

            if (transfer.Html is null && provider.HasItemConformingTo(UTTypes.Html.Identifier))
            {
                var data = await LoadDataAsync(provider, UTTypes.Html.Identifier).ConfigureAwait(false);
                if (data is not null)
                {
                    string? html = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
                    if (!string.IsNullOrEmpty(html))
                        transfer.Html = Clipboard.LimitLength(html!);
                }
            }

            if (transfer.Text is null && provider.HasItemConformingTo(UTTypes.PlainText.Identifier))
            {
                var data = await LoadDataAsync(provider, UTTypes.PlainText.Identifier).ConfigureAwait(false);
                if (data is not null)
                {
                    string? text = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
                    if (!string.IsNullOrEmpty(text))
                        transfer.Text = Clipboard.LimitLength(text!);
                }
            }

            if (provider.HasItemConformingTo(UTTypes.Url.Identifier))
            {
                var data = await LoadDataAsync(provider, UTTypes.Url.Identifier).ConfigureAwait(false);
                if (data is not null)
                {
                    string? raw = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
                    if (!string.IsNullOrEmpty(raw) && Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                        uris.Add(uri);
                }
            }
        }

        if (uris.Count > 0) transfer.Uris = uris;

        NSRunLoop.Main.BeginInvokeOnMainThread(() =>
        {
            (_window.Events as IWindowDragDropEvents)?.OnDrop(new RawDragEvent(
                transfer,
                pos,
                DragDropEffects.Copy | DragDropEffects.Move,
                KeyModifiers.None));
        });
    }

    static Task<NSData?> LoadDataAsync(NSItemProvider provider, string typeIdentifier)
    {
        var tcs = new TaskCompletionSource<NSData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.LoadDataRepresentation(typeIdentifier, (data, _) => tcs.TrySetResult(data));
        return tcs.Task;
    }
}
