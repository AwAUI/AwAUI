using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;

namespace AwAUI.iOS;

/// <summary>
/// iOS 文件与目录选择器（<see cref="UIDocumentPickerViewController"/>，design/24 §3.6）。
/// </summary>
public sealed class IosStorageProvider : StorageProvider, IDisposable
{
    readonly IosPlatform _platform;
    readonly IosDispatcher _dispatcher;
    bool _disposed;

    public IosStorageProvider(IosPlatform platform, IosDispatcher dispatcher)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
    {
        if (_disposed) return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
        options ??= new FilePickerOptions();

        var tcs = new TaskCompletionSource<IReadOnlyList<StorageFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMain(() =>
        {
            var presenter = FindPresenter();
            if (_disposed || presenter is null)
            {
                tcs.TrySetResult(Array.Empty<StorageFile>());
                return;
            }

            UTType[] contentTypes = ResolveUTTypes(options.FileTypes, options.DefaultExtension);
            var picker = new UIDocumentPickerViewController(contentTypes, asCopy: true)
            {
                AllowsMultipleSelection = options.AllowMultiple,
            };

            PickerDelegate? del = null;
            del = new PickerDelegate(
                onPicked: urls =>
                {
                    var list = new List<StorageFile>(urls.Length);
                    for (int i = 0; i < urls.Length; i++)
                    {
                        if (urls[i] is { } url)
                            list.Add(new IosStorageFile(url, securityScoped: false));
                    }
                    tcs.TrySetResult(list);
                    _ = del;
                },
                onCancelled: () =>
                {
                    tcs.TrySetResult(Array.Empty<StorageFile>());
                    _ = del;
                });
            picker.Delegate = del;
            presenter.PresentViewController(picker, animated: true, completionHandler: null);
        });
        return tcs.Task;
    }

    public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options)
    {
        if (_disposed) return Task.FromResult<StorageFolder?>(null);

        var tcs = new TaskCompletionSource<StorageFolder?>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMain(() =>
        {
            var presenter = FindPresenter();
            if (_disposed || presenter is null)
            {
                tcs.TrySetResult(null);
                return;
            }

            var picker = new UIDocumentPickerViewController(new[] { UTTypes.Folder }, asCopy: false)
            {
                AllowsMultipleSelection = false,
            };

            PickerDelegate? del = null;
            del = new PickerDelegate(
                onPicked: urls =>
                {
                    StorageFolder? folder = urls.Length > 0 && urls[0] is { } url
                        ? new IosStorageFolder(url, securityScoped: true)
                        : null;
                    tcs.TrySetResult(folder);
                    _ = del;
                },
                onCancelled: () =>
                {
                    tcs.TrySetResult(null);
                    _ = del;
                });
            picker.Delegate = del;
            presenter.PresentViewController(picker, animated: true, completionHandler: null);
        });
        return tcs.Task;
    }

    public override async Task<StorageFile?> SaveFileAsync(FilePickerOptions options)
    {
        if (_disposed) return null;
        options ??= new FilePickerOptions();

        var folder = await OpenFolderAsync(options).ConfigureAwait(false);
        if (folder is not IosStorageFolder iosFolder) return null;

        string fileName = MobileFileTypeMapping.ResolveSuggestedFileName(options.SuggestedFileName, options.DefaultExtension);
        NSUrl? fileUrl = iosFolder.FolderUrl.Append(fileName, isDirectory: false);
        return fileUrl is null ? null : new IosStorageFile(fileUrl, securityScoped: true, parentScopeUrl: iosFolder.FolderUrl);
    }

    public override Task<StorageFile?> TryGetFileFromPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Task.FromResult<StorageFile?>(null);
        var url = NSUrl.CreateFileUrl(path, isDir: false, relativeToUrl: null);
        return Task.FromResult<StorageFile?>(new IosStorageFile(url, securityScoped: false));
    }

    public override Task<StorageFolder?> TryGetFolderFromPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return Task.FromResult<StorageFolder?>(null);
        var url = NSUrl.CreateFileUrl(path, isDir: true, relativeToUrl: null);
        return Task.FromResult<StorageFolder?>(new IosStorageFolder(url, securityScoped: false));
    }

    UIViewController? FindPresenter()
    {
        var vc = _platform.CurrentWindow?.NativeWindow.RootViewController;
        while (vc?.PresentedViewController is { } presented)
            vc = presented;
        return vc;
    }

    static UTType[] ResolveUTTypes(IList<FilePickerFileType>? fileTypes, string? defaultExtension)
    {
        string[] ids = MobileFileTypeMapping.ResolveUniformTypeIdentifiers(fileTypes, defaultExtension);
        var list = new List<UTType>(ids.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            var ut = UTType.CreateFromIdentifier(ids[i]);
            if (ut is not null) list.Add(ut);
        }
        if (list.Count == 0) list.Add(UTTypes.Item);
        return list.ToArray();
    }

    void RunOnMain(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }

    public void Dispose() => _disposed = true;

    sealed class PickerDelegate : UIDocumentPickerDelegate
    {
        readonly Action<NSUrl[]> _onPicked;
        readonly Action _onCancelled;

        public PickerDelegate(Action<NSUrl[]> onPicked, Action onCancelled)
        {
            _onPicked = onPicked;
            _onCancelled = onCancelled;
        }

        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl[] urls) =>
            _onPicked(urls ?? Array.Empty<NSUrl>());

        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl url) =>
            _onPicked(url is not null ? new[] { url } : Array.Empty<NSUrl>());

        public override void WasCancelled(UIDocumentPickerViewController controller) =>
            _onCancelled();
    }
}

/// <summary>包装 iOS <see cref="NSUrl"/>（支持 security-scoped 资源访问）的 <see cref="StorageFile"/>。</summary>
public sealed class IosStorageFile : StorageFile
{
    readonly NSUrl _url;
    readonly NSUrl? _scopeUrl;
    readonly bool _securityScoped;
    readonly string? _contentType;

    public IosStorageFile(NSUrl url, bool securityScoped, NSUrl? parentScopeUrl = null, string? contentType = null)
    {
        _url = url ?? throw new ArgumentNullException(nameof(url));
        _securityScoped = securityScoped;
        _scopeUrl = parentScopeUrl ?? url;
        _contentType = string.IsNullOrWhiteSpace(contentType) ? null : contentType!.Trim();
    }

    public NSUrl FileUrl => _url;

    public override string Name => _url.LastPathComponent ?? System.IO.Path.GetFileName(Path);
    public override string Path => _url.Path ?? _url.AbsoluteString ?? string.Empty;
    public override string? ContentType => _contentType ?? ResolveContentType(Name);

    static string? ResolveContentType(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        string guessed = MobileFileTypeMapping.GuessMimeType(fileName, fallback: string.Empty);
        return guessed.Length > 0 ? guessed : null;
    }

    public override Task<Stream> OpenReadAsync()
    {
        string path = _url.Path ?? throw new IOException($"File URL '{_url}' does not represent a local path.");
        bool accessed = _securityScoped && (_scopeUrl?.StartAccessingSecurityScopedResource() ?? false);
        try
        {
            var inner = File.OpenRead(path);
            return Task.FromResult<Stream>(accessed ? new SecurityScopedStream(inner, _scopeUrl!) : inner);
        }
        catch
        {
            if (accessed) _scopeUrl?.StopAccessingSecurityScopedResource();
            throw;
        }
    }

    public override Task<Stream> OpenWriteAsync()
    {
        string path = _url.Path ?? throw new IOException($"File URL '{_url}' does not represent a local path.");
        bool accessed = _securityScoped && (_scopeUrl?.StartAccessingSecurityScopedResource() ?? false);
        try
        {
            var inner = File.Create(path);
            return Task.FromResult<Stream>(accessed ? new SecurityScopedStream(inner, _scopeUrl!) : inner);
        }
        catch
        {
            if (accessed) _scopeUrl?.StopAccessingSecurityScopedResource();
            throw;
        }
    }

    public override Task<long> GetSizeAsync()
    {
        string? path = _url.Path;
        if (string.IsNullOrEmpty(path)) return Task.FromResult(-1L);
        bool accessed = _securityScoped && (_scopeUrl?.StartAccessingSecurityScopedResource() ?? false);
        try
        {
            return Task.FromResult(File.Exists(path) ? new FileInfo(path!).Length : -1L);
        }
        finally
        {
            if (accessed) _scopeUrl?.StopAccessingSecurityScopedResource();
        }
    }

    sealed class SecurityScopedStream : Stream
    {
        readonly Stream _inner;
        readonly NSUrl _scopeUrl;
        bool _disposed;

        public SecurityScopedStream(Stream inner, NSUrl scopeUrl)
        {
            _inner = inner;
            _scopeUrl = scopeUrl;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (disposing) _inner.Dispose();
            }
            finally
            {
                _scopeUrl.StopAccessingSecurityScopedResource();
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary>包装 iOS 目录 <see cref="NSUrl"/> 的 <see cref="StorageFolder"/>。</summary>
public sealed class IosStorageFolder : StorageFolder
{
    readonly NSUrl _url;
    readonly bool _securityScoped;

    public IosStorageFolder(NSUrl url, bool securityScoped)
    {
        _url = url ?? throw new ArgumentNullException(nameof(url));
        _securityScoped = securityScoped;
    }

    public NSUrl FolderUrl => _url;

    public override string Name => _url.LastPathComponent ?? System.IO.Path.GetFileName(Path.TrimEnd('/'));
    public override string Path => _url.Path ?? _url.AbsoluteString ?? string.Empty;

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        string? path = _url.Path;
        if (string.IsNullOrEmpty(path)) return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

        bool accessed = _securityScoped && _url.StartAccessingSecurityScopedResource();
        try
        {
            if (!Directory.Exists(path)) return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
            var list = new List<StorageFile>();
            foreach (var file in Directory.EnumerateFiles(path!))
            {
                var fileUrl = NSUrl.CreateFileUrl(file, isDir: false, relativeToUrl: null);
                list.Add(new IosStorageFile(fileUrl, _securityScoped, parentScopeUrl: _url));
            }
            return Task.FromResult<IReadOnlyList<StorageFile>>(list);
        }
        finally
        {
            if (accessed) _url.StopAccessingSecurityScopedResource();
        }
    }

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync()
    {
        string? path = _url.Path;
        if (string.IsNullOrEmpty(path)) return Task.FromResult<IReadOnlyList<StorageFolder>>(Array.Empty<StorageFolder>());

        bool accessed = _securityScoped && _url.StartAccessingSecurityScopedResource();
        try
        {
            if (!Directory.Exists(path)) return Task.FromResult<IReadOnlyList<StorageFolder>>(Array.Empty<StorageFolder>());
            var list = new List<StorageFolder>();
            foreach (var dir in Directory.EnumerateDirectories(path!))
            {
                var dirUrl = NSUrl.CreateFileUrl(dir, isDir: true, relativeToUrl: null);
                list.Add(new IosStorageFolder(dirUrl, _securityScoped));
            }
            return Task.FromResult<IReadOnlyList<StorageFolder>>(list);
        }
        finally
        {
            if (accessed) _url.StopAccessingSecurityScopedResource();
        }
    }
}
