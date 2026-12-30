using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Provider;
using AwAUI.Mobile;
using AwAUI.Platform;
using AndroidUri = Android.Net.Uri;

namespace AwAUI.Android;

/// <summary>
/// Android 文件与目录选择器（Storage Access Framework，design/24 §2.6）。
/// 不依赖 AndroidX：通过 <see cref="Activity.StartActivityForResult(Intent?, int)"/> 发起系统选择器，并在
/// <see cref="AndroidPlatform.HandleActivityResult"/> 收到结果后完成异步任务。
/// </summary>
public sealed class AndroidStorageProvider : StorageProvider, IDisposable
{
    const int BaseRequestCode = 0x5A00;
    readonly Activity _activity;
    readonly AndroidDispatcher _dispatcher;
    readonly Dictionary<int, PendingRequest> _pending = new();
    int _nextRequestCode = BaseRequestCode;
    bool _disposed;

    public AndroidStorageProvider(Activity activity, AndroidDispatcher dispatcher)
    {
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
    {
        if (_disposed) return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
        options ??= new FilePickerOptions();

        var tcs = new TaskCompletionSource<IReadOnlyList<StorageFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMain(() =>
        {
            if (_disposed)
            {
                tcs.TrySetResult(Array.Empty<StorageFile>());
                return;
            }
            string[] mimes = MobileFileTypeMapping.ResolveMimeTypes(options.FileTypes, options.DefaultExtension);
            using var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType(mimes.Length == 1 ? mimes[0] : "*/*");
            if (mimes.Length > 1)
                intent.PutExtra(Intent.ExtraMimeTypes, mimes);
            if (options.AllowMultiple)
                intent.PutExtra(Intent.ExtraAllowMultiple, true);
            if (!string.IsNullOrEmpty(options.Title))
                intent.PutExtra(Intent.ExtraTitle, options.Title);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantPersistableUriPermission);

            StartRequest(intent, new PendingRequest(
                onCompleted: (resultCode, data) =>
                {
                    if (resultCode != Result.Ok || data is null)
                    {
                        tcs.TrySetResult(Array.Empty<StorageFile>());
                        return;
                    }
                    var files = ExtractFiles(data);
                    tcs.TrySetResult(files);
                },
                onCancelled: () => tcs.TrySetResult(Array.Empty<StorageFile>())));
        });
        return tcs.Task;
    }

    public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options)
    {
        if (_disposed) return Task.FromResult<StorageFile?>(null);
        options ??= new FilePickerOptions();

        var tcs = new TaskCompletionSource<StorageFile?>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMain(() =>
        {
            if (_disposed)
            {
                tcs.TrySetResult(null);
                return;
            }
            string suggested = MobileFileTypeMapping.ResolveSuggestedFileName(options.SuggestedFileName, options.DefaultExtension);
            string[] mimes = MobileFileTypeMapping.ResolveMimeTypes(options.FileTypes, options.DefaultExtension);
            string mime = mimes[0] == "*/*" ? MobileFileTypeMapping.GuessMimeType(suggested) : mimes[0];

            using var intent = new Intent(Intent.ActionCreateDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType(mime);
            intent.PutExtra(Intent.ExtraTitle, suggested);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantPersistableUriPermission);

            StartRequest(intent, new PendingRequest(
                onCompleted: (resultCode, data) =>
                {
                    if (resultCode != Result.Ok || data?.Data is not { } uri)
                    {
                        tcs.TrySetResult(null);
                        return;
                    }
                    TryTakePersistablePermission(uri, data.Flags);
                    tcs.TrySetResult(new AndroidStorageFile(_activity, uri));
                },
                onCancelled: () => tcs.TrySetResult(null)));
        });
        return tcs.Task;
    }

    public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options)
    {
        if (_disposed) return Task.FromResult<StorageFolder?>(null);
        options ??= new FilePickerOptions();

        var tcs = new TaskCompletionSource<StorageFolder?>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMain(() =>
        {
            if (_disposed)
            {
                tcs.TrySetResult(null);
                return;
            }
            using var intent = new Intent(Intent.ActionOpenDocumentTree);
            if (!string.IsNullOrEmpty(options.Title))
                intent.PutExtra(Intent.ExtraTitle, options.Title);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission
                | ActivityFlags.GrantWriteUriPermission
                | ActivityFlags.GrantPersistableUriPermission
                | ActivityFlags.GrantPrefixUriPermission);

            StartRequest(intent, new PendingRequest(
                onCompleted: (resultCode, data) =>
                {
                    if (resultCode != Result.Ok || data?.Data is not { } uri)
                    {
                        tcs.TrySetResult(null);
                        return;
                    }
                    TryTakePersistablePermission(uri, data.Flags);
                    tcs.TrySetResult(new AndroidStorageFolder(_activity, uri));
                },
                onCancelled: () => tcs.TrySetResult(null)));
        });
        return tcs.Task;
    }

    public override Task<StorageFile?> TryGetFileFromPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult<StorageFile?>(null);
        if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = AndroidUri.Parse(path);
            return Task.FromResult<StorageFile?>(uri is not null ? new AndroidStorageFile(_activity, uri) : null);
        }
        if (File.Exists(path))
            return Task.FromResult<StorageFile?>(new LocalAndroidStorageFile(path));
        return Task.FromResult<StorageFile?>(null);
    }

    public override Task<StorageFolder?> TryGetFolderFromPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult<StorageFolder?>(null);
        if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = AndroidUri.Parse(path);
            return Task.FromResult<StorageFolder?>(uri is not null ? new AndroidStorageFolder(_activity, uri) : null);
        }
        if (Directory.Exists(path))
            return Task.FromResult<StorageFolder?>(new LocalAndroidStorageFolder(path));
        return Task.FromResult<StorageFolder?>(null);
    }

    internal bool HandleActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        if (!_pending.Remove(requestCode, out var pending))
            return false;
        pending.OnCompleted(resultCode, data);
        return true;
    }

    void StartRequest(Intent intent, PendingRequest request)
    {
        int code = _nextRequestCode++;
        if (_nextRequestCode > 0x7FFF) _nextRequestCode = BaseRequestCode;
        _pending[code] = request;
        try
        {
#pragma warning disable CA1422 // 无 AndroidX 依赖下直接使用 Activity.StartActivityForResult
            _activity.StartActivityForResult(intent, code);
#pragma warning restore CA1422
        }
        catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException)
        {
            _pending.Remove(code);
            request.OnCancelled();
        }
    }

    IReadOnlyList<StorageFile> ExtractFiles(Intent data)
    {
        var list = new List<StorageFile>();
        var flags = data.Flags;
        if (data.ClipData is { } clip && clip.ItemCount > 0)
        {
            for (int i = 0; i < clip.ItemCount; i++)
            {
                var uri = clip.GetItemAt(i)?.Uri;
                if (uri is null) continue;
                TryTakePersistablePermission(uri, flags);
                list.Add(new AndroidStorageFile(_activity, uri));
            }
        }
        else if (data.Data is { } singleUri)
        {
            TryTakePersistablePermission(singleUri, flags);
            list.Add(new AndroidStorageFile(_activity, singleUri));
        }
        return list;
    }

    void TryTakePersistablePermission(AndroidUri uri, ActivityFlags flags)
    {
        var resolver = _activity.ContentResolver;
        if (resolver is null) return;
        ActivityFlags mode = flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        if (mode == 0) mode = ActivityFlags.GrantReadUriPermission;
        try
        {
            resolver.TakePersistableUriPermission(uri, mode);
        }
        catch (Java.Lang.SecurityException)
        {
            // 部分文档提供者不授予持久化权限，忽略并保留当前会话权限。
        }
    }

    void RunOnMain(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var pending in _pending.Values)
            pending.OnCancelled();
        _pending.Clear();
    }

    sealed class PendingRequest
    {
        public PendingRequest(Action<Result, Intent?> onCompleted, Action onCancelled)
        {
            OnCompleted = onCompleted;
            OnCancelled = onCancelled;
        }

        public Action<Result, Intent?> OnCompleted { get; }
        public Action OnCancelled { get; }
    }
}

/// <summary>包装 Android SAF <c>content://</c> URI 的 <see cref="StorageFile"/>。</summary>
public sealed class AndroidStorageFile : StorageFile
{
    readonly Context _context;
    readonly AndroidUri _uri;
    readonly string _name;
    readonly long _cachedSize;

    public AndroidStorageFile(Context context, AndroidUri uri, string? displayName = null, long size = -1)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _uri = uri ?? throw new ArgumentNullException(nameof(uri));
        if (displayName is not null && size >= 0)
        {
            _name = displayName;
            _cachedSize = size;
        }
        else
        {
            (_name, _cachedSize) = QueryMetadata(context, uri, displayName, size);
        }
    }

    /// <summary>底层 Android <see cref="AndroidUri"/>。</summary>
    public AndroidUri ContentUri => _uri;

    public override string Name => _name;
    public override string Path => _uri.ToString() ?? string.Empty;
    public override string? ContentType
    {
        get
        {
            try { return _context.ContentResolver?.GetType(_uri); }
            catch (Exception ex) when (ex is Java.Lang.SecurityException or Java.Lang.IllegalArgumentException) { return null; }
        }
    }

    public override Task<Stream> OpenReadAsync()
    {
        var stream = _context.ContentResolver?.OpenInputStream(_uri)
            ?? throw new IOException($"Unable to open read stream for URI '{_uri}'.");
        return Task.FromResult(stream);
    }

    public override Task<Stream> OpenWriteAsync()
    {
        var resolver = _context.ContentResolver
            ?? throw new IOException($"ContentResolver is unavailable for URI '{_uri}'.");
        var stream = resolver.OpenOutputStream(_uri, "wt")
            ?? resolver.OpenOutputStream(_uri)
            ?? throw new IOException($"Unable to open write stream for URI '{_uri}'.");
        return Task.FromResult(stream);
    }

    public override Task<long> GetSizeAsync()
    {
        if (_cachedSize >= 0) return Task.FromResult(_cachedSize);
        var (_, size) = QueryMetadata(_context, _uri, _name, -1);
        return Task.FromResult(size);
    }

    static (string Name, long Size) QueryMetadata(Context context, AndroidUri uri, string? fallbackName, long fallbackSize)
    {
        string name = fallbackName ?? uri.LastPathSegment ?? "file";
        long size = fallbackSize;
        try
        {
            using var cursor = context.ContentResolver?.Query(
                uri,
                new[] { IOpenableColumns.DisplayName, IOpenableColumns.Size },
                null,
                null,
                null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                int nameCol = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                if (nameCol >= 0 && !cursor.IsNull(nameCol))
                {
                    string? queried = cursor.GetString(nameCol);
                    if (!string.IsNullOrEmpty(queried)) name = queried!;
                }
                int sizeCol = cursor.GetColumnIndex(IOpenableColumns.Size);
                if (sizeCol >= 0 && !cursor.IsNull(sizeCol))
                    size = cursor.GetLong(sizeCol);
            }
        }
        catch (Exception ex) when (ex is Java.Lang.SecurityException or Java.Lang.IllegalArgumentException)
        {
            // 某些非标准 provider 不支持 OpenableColumns 查询，保留回退值。
        }
        return (name, size);
    }
}

/// <summary>包装 Android SAF 目录树 URI 的 <see cref="StorageFolder"/>。</summary>
public sealed class AndroidStorageFolder : StorageFolder
{
    readonly Context _context;
    readonly AndroidUri _treeUri;
    readonly string _documentId;
    readonly string _name;

    public AndroidStorageFolder(Context context, AndroidUri treeUri, string? documentId = null, string? displayName = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _treeUri = treeUri ?? throw new ArgumentNullException(nameof(treeUri));
        _documentId = documentId ?? DocumentsContract.GetTreeDocumentId(treeUri) ?? string.Empty;
        _name = displayName ?? ExtractFolderName(_documentId, treeUri);
    }

    public AndroidUri TreeUri => _treeUri;
    public override string Name => _name;
    public override string Path => _treeUri.ToString() ?? string.Empty;

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync() =>
        Task.FromResult<IReadOnlyList<StorageFile>>(EnumerateChildren().Files);

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync() =>
        Task.FromResult<IReadOnlyList<StorageFolder>>(EnumerateChildren().Folders);

    (List<StorageFile> Files, List<StorageFolder> Folders) EnumerateChildren()
    {
        var files = new List<StorageFile>();
        var folders = new List<StorageFolder>();
        if (string.IsNullOrEmpty(_documentId)) return (files, folders);

        var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(_treeUri, _documentId);
        if (childrenUri is null) return (files, folders);

        try
        {
            using var cursor = _context.ContentResolver?.Query(
                childrenUri,
                new[]
                {
                    DocumentsContract.Document.ColumnDocumentId,
                    DocumentsContract.Document.ColumnDisplayName,
                    DocumentsContract.Document.ColumnMimeType,
                    DocumentsContract.Document.ColumnSize,
                },
                null,
                null,
                null);
            if (cursor is null) return (files, folders);

            int idCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDocumentId);
            int nameCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnDisplayName);
            int mimeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnMimeType);
            int sizeCol = cursor.GetColumnIndex(DocumentsContract.Document.ColumnSize);

            while (cursor.MoveToNext())
            {
                if (idCol < 0 || cursor.IsNull(idCol)) continue;
                string? childId = cursor.GetString(idCol);
                if (string.IsNullOrEmpty(childId)) continue;
                string? displayName = nameCol >= 0 && !cursor.IsNull(nameCol) ? cursor.GetString(nameCol) : childId;
                string? mime = mimeCol >= 0 && !cursor.IsNull(mimeCol) ? cursor.GetString(mimeCol) : null;
                long size = sizeCol >= 0 && !cursor.IsNull(sizeCol) ? cursor.GetLong(sizeCol) : -1;

                if (string.Equals(mime, DocumentsContract.Document.MimeTypeDir, StringComparison.OrdinalIgnoreCase))
                {
                    folders.Add(new AndroidStorageFolder(_context, _treeUri, childId!, displayName));
                }
                else
                {
                    var docUri = DocumentsContract.BuildDocumentUriUsingTree(_treeUri, childId);
                    if (docUri is not null)
                        files.Add(new AndroidStorageFile(_context, docUri, displayName, size));
                }
            }
        }
        catch (Exception ex) when (ex is Java.Lang.SecurityException or Java.Lang.IllegalArgumentException)
        {
            // 权限不足或目录已失效：返回已枚举项。
        }

        return (files, folders);
    }

    static string ExtractFolderName(string documentId, AndroidUri uri)
    {
        if (!string.IsNullOrEmpty(documentId))
        {
            int slash = documentId.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < documentId.Length) return documentId.Substring(slash + 1);
            int colon = documentId.LastIndexOf(':');
            if (colon >= 0 && colon + 1 < documentId.Length) return documentId.Substring(colon + 1);
            return documentId;
        }
        return uri.LastPathSegment ?? "Folder";
    }
}

internal sealed class LocalAndroidStorageFile : StorageFile
{
    readonly string _path;
    public LocalAndroidStorageFile(string path) => _path = path;
    public override string Name => System.IO.Path.GetFileName(_path);
    public override string Path => _path;
    public override Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(File.OpenRead(_path));
    public override Task<Stream> OpenWriteAsync() => Task.FromResult<Stream>(File.Create(_path));
    public override Task<long> GetSizeAsync() => Task.FromResult(File.Exists(_path) ? new FileInfo(_path).Length : -1L);
}

internal sealed class LocalAndroidStorageFolder : StorageFolder
{
    readonly string _path;
    public LocalAndroidStorageFolder(string path) => _path = path;
    public override string Name => System.IO.Path.GetFileName(_path.TrimEnd(System.IO.Path.DirectorySeparatorChar));
    public override string Path => _path;

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        if (!Directory.Exists(_path)) return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
        var list = new List<StorageFile>();
        foreach (var file in Directory.EnumerateFiles(_path))
            list.Add(new LocalAndroidStorageFile(file));
        return Task.FromResult<IReadOnlyList<StorageFile>>(list);
    }

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync()
    {
        if (!Directory.Exists(_path)) return Task.FromResult<IReadOnlyList<StorageFolder>>(Array.Empty<StorageFolder>());
        var list = new List<StorageFolder>();
        foreach (var dir in Directory.EnumerateDirectories(_path))
            list.Add(new LocalAndroidStorageFolder(dir));
        return Task.FromResult<IReadOnlyList<StorageFolder>>(list);
    }
}
