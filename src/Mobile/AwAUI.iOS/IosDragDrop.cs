using System;
using System.Collections.Generic;
using System.IO;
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
/// iOS <see cref="UIDropInteraction"/> 代理：将系统拖放会话映射为 <see cref="IWindowDragDropEvents"/>，
/// 支持外部本地文件（就地 security-scoped <see cref="IosStorageFile"/> / <see cref="IosStorageFolder"/>）
/// 与无路径/临时文件（基于 <see cref="VirtualStorageFile"/> 与 <see cref="IosDropTempStore"/> 的延迟流式读取和生命周期管理），
/// 同时保留原有纯文本、HTML 与非文件 URL 拖入功能。
/// </summary>
internal sealed class IosDropInteractionDelegate : NSObject, IUIDropInteractionDelegate
{
    readonly IosWindow _window;
    readonly UIView _view;
    readonly IosDropTempStore _tempStore = new();
    DataTransfer? _previewTransfer;
    bool _staleSweepStarted;
    bool _disposed;

    public IosDropInteractionDelegate(IosWindow window, UIView view)
    {
        _window = window;
        _view = view;
    }

    [Export("dropInteraction:canHandleSession:")]
    public bool CanHandleSession(UIDropInteraction interaction, IUIDropSession session) =>
        !_disposed && _window.Events is IWindowDragDropEvents;

    [Export("dropInteraction:sessionDidEnter:")]
    public void SessionDidEnter(UIDropInteraction interaction, IUIDropSession session)
    {
        if (_disposed || _window.Events is not IWindowDragDropEvents dragEvents) return;
        EnsureStaleSweepScheduled();
        _previewTransfer = BuildPreviewTransfer(session.Items);
        var pt = session.LocationInView(_view);
        dragEvents.OnDragEnter(new RawDragEvent(
            _previewTransfer,
            new Point((float)pt.X, (float)pt.Y),
            DragDropEffects.Copy | DragDropEffects.Move,
            KeyModifiers.None));
    }

    [Export("dropInteraction:sessionDidUpdate:")]
    public UIDropProposal SessionDidUpdate(UIDropInteraction interaction, IUIDropSession session)
    {
        if (_disposed || _window.Events is not IWindowDragDropEvents dragEvents)
            return new UIDropProposal(UIDropOperation.Cancel);

        _previewTransfer ??= BuildPreviewTransfer(session.Items);
        var pt = session.LocationInView(_view);
        var effect = dragEvents.OnDragOver(new RawDragEvent(
            _previewTransfer,
            new Point((float)pt.X, (float)pt.Y),
            DragDropEffects.Copy | DragDropEffects.Move,
            KeyModifiers.None));

        return new UIDropProposal((UIDropOperation)IosDropItemClassifier.MapDropOperation(effect));
    }

    [Export("dropInteraction:sessionDidExit:")]
    public void SessionDidExit(UIDropInteraction interaction, IUIDropSession session)
    {
        _previewTransfer = null;
        if (!_disposed)
            (_window.Events as IWindowDragDropEvents)?.OnDragLeave();
    }

    [Export("dropInteraction:sessionDidEnd:")]
    public void SessionDidEnd(UIDropInteraction interaction, IUIDropSession session) =>
        _previewTransfer = null;

    [Export("dropInteraction:performDrop:")]
    public void PerformDrop(UIDropInteraction interaction, IUIDropSession session)
    {
        _previewTransfer = null;
        if (_disposed || _window.Events is not IWindowDragDropEvents dragEvents) return;
        EnsureStaleSweepScheduled();

        var pt = session.LocationInView(_view);
        var pos = new Point((float)pt.X, (float)pt.Y);
        var items = session.Items;
        if (items is null || items.Length == 0)
        {
            dragEvents.OnDrop(new RawDragEvent(new DataTransfer(), pos, DragDropEffects.Copy, KeyModifiers.None));
            return;
        }

        // UIKit 要求在 performDrop: 返回前同步发起所有 NSItemProvider 请求以保活 XPC / FileProvider 授权。
        var itemTasks = new Task<LoadedDropItem>[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            var provider = items[i].ItemProvider;
            itemTasks[i] = provider is null
                ? Task.FromResult(LoadedDropItem.Empty)
                : StartLoadItem(provider);
        }

        _ = CompleteDropAsync(itemTasks, pos);
    }

    void EnsureStaleSweepScheduled()
    {
        if (_staleSweepStarted) return;
        _staleSweepStarted = true;
        _ = Task.Run(() => _tempStore.CleanupStaleSessions());
    }

    static DataTransfer BuildPreviewTransfer(UIDragItem[]? items)
    {
        if (items is null || items.Length == 0) return new DataTransfer();

        var previews = new List<IosDropItemPreview>(items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            var provider = items[i].ItemProvider;
            if (provider is null) continue;
            var plan = ClassifyProvider(provider);
            ResolveUtTypeHints(plan.PreferredFileTypeIdentifier, out string? ext, out string? mime);
            previews.Add(new IosDropItemPreview(plan, provider.SuggestedName, ext, mime));
        }

        return IosDropItemClassifier.BuildPreviewTransfer(previews);
    }

    static IosDropItemPlan ClassifyProvider(NSItemProvider provider) =>
        IosDropItemClassifier.Classify(
            provider.RegisteredTypeIdentifiers,
            provider.SuggestedName,
            conformsToFileUrl: provider.HasItemConformingTo(UTTypes.FileUrl.Identifier),
            conformsToFolder: provider.HasItemConformingTo(UTTypes.Folder.Identifier),
            conformsToUrl: provider.HasItemConformingTo(UTTypes.Url.Identifier),
            conformsToHtml: provider.HasItemConformingTo(UTTypes.Html.Identifier),
            conformsToPlainText: provider.HasItemConformingTo(UTTypes.PlainText.Identifier));

    static void ResolveUtTypeHints(string? typeIdentifier, out string? preferredExtension, out string? preferredMimeType)
    {
        preferredExtension = null;
        preferredMimeType = null;
        if (string.IsNullOrWhiteSpace(typeIdentifier)) return;
        try
        {
            using var ut = UTType.CreateFromIdentifier(typeIdentifier!);
            preferredExtension = ut?.PreferredFilenameExtension;
            preferredMimeType = ut?.PreferredMimeType;
        }
        catch
        {
            // 未知或自定义 UTI 回退到静态映射表。
        }
    }

    Task<LoadedDropItem> StartLoadItem(NSItemProvider provider)
    {
        var plan = ClassifyProvider(provider);
        string? suggestedName = provider.SuggestedName;
        ResolveUtTypeHints(plan.PreferredFileTypeIdentifier, out string? preferredExt, out string? preferredMime);

        Task<LoadedStorageResult>? storageTask = null;
        if (plan.Kind is IosDropItemKind.File or IosDropItemKind.Folder)
        {
            storageTask = StartLoadStorageItem(provider, plan, suggestedName, preferredExt, preferredMime);
        }

        Task<NSData?>? htmlTask = plan.LoadHtml ? LoadDataAsync(provider, UTTypes.Html.Identifier) : null;
        Task<NSData?>? textTask = plan.LoadText ? LoadDataAsync(provider, UTTypes.PlainText.Identifier) : null;
        Task<NSData?>? urlTask = plan.LoadUrl ? LoadDataAsync(provider, UTTypes.Url.Identifier) : null;

        return AwaitLoadedItemAsync(storageTask, htmlTask, textTask, urlTask);
    }

    Task<LoadedStorageResult> StartLoadStorageItem(
        NSItemProvider provider,
        IosDropItemPlan plan,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime)
    {
        if (plan.PreferredFileTypeIdentifier is { } fileTypeId)
        {
            // 优先就地文件表示：isInPlace=true 零拷贝延迟读取；isInPlace=false 在回调返回前克隆到受管暂存目录。
            var primaryTask = LoadInPlaceFileRepresentationAsync(
                provider,
                fileTypeId,
                suggestedName,
                preferredExt,
                preferredMime);
            return ResolveWithFallbacksAsync(primaryTask, provider, plan, fileTypeId, suggestedName, preferredExt, preferredMime);
        }

        if (plan.UseFileUrlDataFallback)
        {
            var fileUrlDataTask = LoadDataAsync(provider, UTTypes.FileUrl.Identifier);
            return ResolveFromFileUrlDataAsync(fileUrlDataTask, suggestedName, preferredExt, preferredMime, typeIdentifier: null);
        }

        return Task.FromResult(LoadedStorageResult.Empty);
    }

    async Task<LoadedStorageResult> ResolveWithFallbacksAsync(
        Task<LoadedStorageResult> primaryTask,
        NSItemProvider provider,
        IosDropItemPlan plan,
        string fileTypeId,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime)
    {
        var primary = await primaryTask.ConfigureAwait(false);
        if (primary.HasValue || _disposed) return primary;

        var copyResult = await LoadFileRepresentationAsync(
            provider,
            fileTypeId,
            suggestedName,
            preferredExt,
            preferredMime).ConfigureAwait(false);
        if (copyResult.HasValue || _disposed) return copyResult;

        if (plan.UseFileUrlDataFallback)
        {
            var urlResult = await ResolveFromFileUrlDataAsync(
                LoadDataAsync(provider, UTTypes.FileUrl.Identifier),
                suggestedName,
                preferredExt,
                preferredMime,
                fileTypeId).ConfigureAwait(false);
            if (urlResult.HasValue || _disposed) return urlResult;
        }

        if (plan.Kind == IosDropItemKind.File)
        {
            using var data = await LoadDataAsync(provider, fileTypeId).ConfigureAwait(false);
            if (data is not null && !_disposed)
            {
                var file = StageNsDataAsVirtualFile(data, suggestedName, preferredExt, preferredMime, fileTypeId);
                if (file is not null) return LoadedStorageResult.FromFile(file);
            }
        }

        return LoadedStorageResult.Empty;
    }

    Task<LoadedStorageResult> LoadInPlaceFileRepresentationAsync(
        NSItemProvider provider,
        string typeIdentifier,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime)
    {
        var tcs = new TaskCompletionSource<LoadedStorageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            provider.LoadInPlaceFileRepresentation(typeIdentifier, (url, isInPlace, error) =>
            {
                if (_disposed || error is not null || url is null)
                {
                    tcs.TrySetResult(LoadedStorageResult.Empty);
                    return;
                }

                // isInPlace == false 时系统会在本回调返回后立即删除 url 指向的临时文件，必须在此同步完成暂存。
                tcs.TrySetResult(MaterializeFileUrl(url, isInPlace, suggestedName, preferredExt, preferredMime, typeIdentifier));
            });
        }
        catch
        {
            tcs.TrySetResult(LoadedStorageResult.Empty);
        }
        return tcs.Task;
    }

    Task<LoadedStorageResult> LoadFileRepresentationAsync(
        NSItemProvider provider,
        string typeIdentifier,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime)
    {
        var tcs = new TaskCompletionSource<LoadedStorageResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            provider.LoadFileRepresentation(typeIdentifier, (url, error) =>
            {
                if (_disposed || error is not null || url is null)
                {
                    tcs.TrySetResult(LoadedStorageResult.Empty);
                    return;
                }

                tcs.TrySetResult(MaterializeFileUrl(url, isInPlace: false, suggestedName, preferredExt, preferredMime, typeIdentifier));
            });
        }
        catch
        {
            tcs.TrySetResult(LoadedStorageResult.Empty);
        }
        return tcs.Task;
    }

    async Task<LoadedStorageResult> ResolveFromFileUrlDataAsync(
        Task<NSData?> dataTask,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime,
        string? typeIdentifier)
    {
        using var data = await dataTask.ConfigureAwait(false);
        if (data is null || _disposed) return LoadedStorageResult.Empty;

        string? raw = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
        if (!IosDropItemClassifier.TryParseLocalFileUri(raw, out string localPath))
            return LoadedStorageResult.Empty;

        return CreateLocalStorageFromPath(localPath, suggestedName, preferredExt, preferredMime, typeIdentifier);
    }

    LoadedStorageResult MaterializeFileUrl(
        NSUrl url,
        bool isInPlace,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime,
        string? typeIdentifier)
    {
        if (!url.IsFileUrl) return LoadedStorageResult.Empty;
        string? localPath = url.Path;
        if (string.IsNullOrEmpty(localPath)) return LoadedStorageResult.Empty;

        bool accessed = url.StartAccessingSecurityScopedResource();
        try
        {
            bool isDir = url.HasDirectoryPath || Directory.Exists(localPath);
            if (isInPlace)
            {
                if (isDir)
                    return LoadedStorageResult.FromFolder(new IosStorageFolder(url, securityScoped: true));

                string resolvedName = IosDropItemClassifier.ResolveFileName(
                    url.LastPathComponent,
                    suggestedName,
                    preferredExt,
                    typeIdentifier);
                string? contentType = IosDropItemClassifier.ResolveContentType(preferredMime, resolvedName, typeIdentifier);
                return LoadedStorageResult.FromFile(new IosStorageFile(url, securityScoped: true, contentType: contentType));
            }

            if (isDir)
            {
                string folderName = IosDropItemClassifier.ResolveFolderName(suggestedName, url.LastPathComponent);
                var stagedFolder = _tempStore.StageFolder(folderName, destPath => CopyUrlOrDirectory(url, localPath!, destPath));
                return LoadedStorageResult.FromFolder(stagedFolder);
            }

            string fileName = IosDropItemClassifier.ResolveFileName(
                suggestedName,
                url.LastPathComponent,
                preferredExt,
                typeIdentifier);
            string? fileContentType = IosDropItemClassifier.ResolveContentType(preferredMime, fileName, typeIdentifier);
            try
            {
                // 优先复用 IosDropFile：在回调返回前以只读句柄捕获系统临时文件，
                // 零拷贝且即使系统立刻 unlink 路径也能通过 SafeFileHandle 保持延迟可读。
                return LoadedStorageResult.FromFile(
                    IosDropFile.Capture(localPath!, fileName, extension: null, fileContentType));
            }
            catch
            {
                long? knownSize = TryGetLocalFileSize(localPath!);
                var stagedFile = _tempStore.StageFile(
                    fileName,
                    destPath => CopyUrlOrFile(url, localPath!, destPath),
                    knownSize,
                    fileContentType);
                return LoadedStorageResult.FromFile(stagedFile);
            }
        }
        catch
        {
            return LoadedStorageResult.Empty;
        }
        finally
        {
            if (accessed) url.StopAccessingSecurityScopedResource();
        }
    }

    static LoadedStorageResult CreateLocalStorageFromPath(
        string localPath,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime,
        string? typeIdentifier)
    {
        try
        {
            if (Directory.Exists(localPath))
            {
                var dirUrl = NSUrl.CreateFileUrl(localPath, isDir: true, relativeToUrl: null);
                return LoadedStorageResult.FromFolder(new IosStorageFolder(dirUrl, securityScoped: true));
            }

            if (File.Exists(localPath))
            {
                var fileUrl = NSUrl.CreateFileUrl(localPath, isDir: false, relativeToUrl: null);
                string fileName = IosDropItemClassifier.ResolveFileName(
                    System.IO.Path.GetFileName(localPath),
                    suggestedName,
                    preferredExt,
                    typeIdentifier);
                string? contentType = IosDropItemClassifier.ResolveContentType(preferredMime, fileName, typeIdentifier);
                return LoadedStorageResult.FromFile(new IosStorageFile(fileUrl, securityScoped: true, contentType: contentType));
            }
        }
        catch
        {
            // 路径不可访问时忽略
        }

        return LoadedStorageResult.Empty;
    }

    StorageFile? StageNsDataAsVirtualFile(
        NSData data,
        string? suggestedName,
        string? preferredExt,
        string? preferredMime,
        string typeIdentifier)
    {
        try
        {
            string fileName = IosDropItemClassifier.ResolveFileName(
                suggestedName,
                sourceName: null,
                preferredExt,
                typeIdentifier);
            string? contentType = IosDropItemClassifier.ResolveContentType(preferredMime, fileName, typeIdentifier);
            ulong length = (ulong)data.Length;
            if (length <= (ulong)IosDropTempStore.DefaultInlineMemoryThresholdBytes)
            {
                byte[] bytes = length == 0 ? Array.Empty<byte>() : data.ToArray();
                return _tempStore.StageBytes(fileName, bytes, contentType);
            }

            long knownSize = length <= long.MaxValue ? (long)length : -1L;
            return _tempStore.StageFile(
                fileName,
                destPath =>
                {
                    if (!data.Save(destPath, false, out var saveError))
                        throw new IOException(saveError?.LocalizedDescription ?? "Failed to write dropped NSData to temporary storage.");
                },
                knownSize,
                contentType);
        }
        catch
        {
            return null;
        }
    }

    static void CopyUrlOrFile(NSUrl sourceUrl, string sourcePath, string destinationPath)
    {
        var destUrl = NSUrl.CreateFileUrl(destinationPath, isDir: false, relativeToUrl: null);
        if (NSFileManager.DefaultManager.Copy(sourceUrl, destUrl, out _))
            return;
        File.Copy(sourcePath, destinationPath, overwrite: true);
    }

    static void CopyUrlOrDirectory(NSUrl sourceUrl, string sourcePath, string destinationPath)
    {
        var destUrl = NSUrl.CreateFileUrl(destinationPath, isDir: true, relativeToUrl: null);
        if (NSFileManager.DefaultManager.Copy(sourceUrl, destUrl, out _))
            return;
        IosDropTempStore.CopyDirectoryRecursive(sourcePath, destinationPath);
    }

    static long? TryGetLocalFileSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : null; }
        catch { return null; }
    }

    static async Task<LoadedDropItem> AwaitLoadedItemAsync(
        Task<LoadedStorageResult>? storageTask,
        Task<NSData?>? htmlTask,
        Task<NSData?>? textTask,
        Task<NSData?>? urlTask)
    {
        StorageFile? file = null;
        StorageFolder? folder = null;
        string? html = null;
        string? text = null;
        Uri? uri = null;

        if (storageTask is not null)
        {
            try
            {
                var storage = await storageTask.ConfigureAwait(false);
                file = storage.File;
                folder = storage.Folder;
            }
            catch
            {
                // 单项加载失败不阻断其余拖入项
            }
        }

        if (htmlTask is not null)
        {
            try
            {
                using var data = await htmlTask.ConfigureAwait(false);
                if (data is not null)
                {
                    string? raw = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
                    if (!string.IsNullOrEmpty(raw))
                        html = Clipboard.LimitLength(raw!);
                }
            }
            catch { }
        }

        if (textTask is not null)
        {
            try
            {
                using var data = await textTask.ConfigureAwait(false);
                if (data is not null)
                {
                    string? raw = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
                    if (!string.IsNullOrEmpty(raw))
                        text = Clipboard.LimitLength(raw!);
                }
            }
            catch { }
        }

        if (urlTask is not null)
        {
            try
            {
                using var data = await urlTask.ConfigureAwait(false);
                if (data is not null)
                {
                    string? raw = NSString.FromData(data, NSStringEncoding.UTF8)?.ToString();
                    if (!string.IsNullOrEmpty(raw))
                    {
                        if (Uri.TryCreate(raw, UriKind.Absolute, out var parsed) && !parsed.IsFile)
                        {
                            uri = parsed;
                        }
                        else if (file is null && folder is null
                            && IosDropItemClassifier.TryParseLocalFileUri(raw, out string localPath))
                        {
                            var local = CreateLocalStorageFromPath(localPath, null, null, null, null);
                            file = local.File;
                            folder = local.Folder;
                        }
                    }
                }
            }
            catch { }
        }

        return new LoadedDropItem(file, folder, html, text, uri);
    }

    async Task CompleteDropAsync(Task<LoadedDropItem>[] itemTasks, Point pos)
    {
        LoadedDropItem[] loaded;
        try
        {
            loaded = await Task.WhenAll(itemTasks).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        if (_disposed) return;

        var transfer = new DataTransfer();
        var uris = new List<Uri>();
        var files = new List<StorageFile>();
        var folders = new List<StorageFolder>();

        for (int i = 0; i < loaded.Length; i++)
        {
            var item = loaded[i];
            if (transfer.Html is null && !string.IsNullOrEmpty(item.Html))
                transfer.Html = item.Html;
            if (transfer.Text is null && !string.IsNullOrEmpty(item.Text))
                transfer.Text = item.Text;
            if (item.Uri is not null)
                uris.Add(item.Uri);
            if (item.File is not null)
                files.Add(item.File);
            if (item.Folder is not null)
                folders.Add(item.Folder);
        }

        if (uris.Count > 0) transfer.Uris = uris;
        if (files.Count > 0) transfer.Files = files;
        if (folders.Count > 0) transfer.Folders = folders;

        NSRunLoop.Main.BeginInvokeOnMainThread(() =>
        {
            if (_disposed) return;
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
        try
        {
            provider.LoadDataRepresentation(typeIdentifier, (data, _) => tcs.TrySetResult(data));
        }
        catch
        {
            tcs.TrySetResult(null);
        }
        return tcs.Task;
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            _previewTransfer = null;
            if (disposing)
                _tempStore.Dispose();
        }
        base.Dispose(disposing);
    }

    readonly record struct LoadedStorageResult(StorageFile? File, StorageFolder? Folder)
    {
        public static readonly LoadedStorageResult Empty = default;
        public bool HasValue => File is not null || Folder is not null;
        public static LoadedStorageResult FromFile(StorageFile file) => new(file, null);
        public static LoadedStorageResult FromFolder(StorageFolder folder) => new(null, folder);
    }

    readonly record struct LoadedDropItem(StorageFile? File, StorageFolder? Folder, string? Html, string? Text, Uri? Uri)
    {
        public static readonly LoadedDropItem Empty = default;
    }
}
