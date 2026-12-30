using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.iOS;

/// <summary>iOS 拖入项（<c>NSItemProvider</c>）的分类结果。</summary>
public enum IosDropItemKind
{
    /// <summary>纯文本 / HTML / 非本地 URL 等内联内容。</summary>
    NonFile,

    /// <summary>普通文件（本地就地文件、系统临时副本或无路径数据表示）。</summary>
    File,

    /// <summary>目录（本地目录或暂存目录副本）。</summary>
    Folder,
}

/// <summary>单个 <c>NSItemProvider</c> 的同步分类计划（决定拖放各阶段应请求的 UTI 与读取路径）。</summary>
public readonly record struct IosDropItemPlan(
    IosDropItemKind Kind,
    string? PreferredFileTypeIdentifier,
    bool UseFileUrlDataFallback,
    bool LoadHtml,
    bool LoadText,
    bool LoadUrl);

/// <summary>悬停阶段（<c>SessionDidEnter</c> / <c>SessionDidUpdate</c>）的轻量元数据快照。</summary>
public readonly record struct IosDropItemPreview(
    IosDropItemPlan Plan,
    string? SuggestedName,
    string? PreferredExtension = null,
    string? PreferredMimeType = null);

/// <summary>
/// iOS 外部文件拖入的纯逻辑分类、文件名/MIME 解析、操作码映射与预览构造。
/// 不引用任何 <c>UIKit.*</c> / <c>Foundation.*</c> 类型，以便桌面 <c>net10.0</c> 测试直接源码链接验证。
/// </summary>
public static class IosDropItemClassifier
{
    public const string UtiFileUrl = "public.file-url";
    public const string UtiUrl = "public.url";
    public const string UtiUrlName = "public.url-name";
    public const string UtiFolder = "public.folder";
    public const string UtiDirectory = "public.directory";
    public const string UtiHtml = "public.html";
    public const string UtiPlainText = "public.plain-text";
    public const string UtiUtf8PlainText = "public.utf8-plain-text";
    public const string UtiData = "public.data";
    public const string UtiItem = "public.item";
    public const string UtiContent = "public.content";

    // UIDropOperation raw values
    public const int DropOperationCancel = 0;
    public const int DropOperationCopy = 2;
    public const int DropOperationMove = 3;

    const string DefaultFileStem = "dropped-file";
    const string DefaultFolderName = "dropped-folder";

    static readonly HashSet<string> s_inlineTextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        UtiPlainText,
        UtiUtf8PlainText,
        "public.utf16-plain-text",
        "public.utf16-external-plain-text",
        "public.text",
        "com.apple.traditional-mac-plain-text",
        UtiHtml,
        "public.rtf",
        "com.apple.flat-rtfd",
        "com.apple.rtfd",
    };

    static readonly HashSet<string> s_nonFileMetadataTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        UtiFileUrl,
        UtiUrl,
        UtiUrlName,
        "com.apple.uikit.attributedstring",
        "com.apple.mapkit.map-item",
    };

    static readonly HashSet<string> s_genericContainerTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        UtiData,
        UtiItem,
        UtiContent,
    };

    static readonly Dictionary<string, string> s_utiToExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["public.plain-text"] = "txt",
        ["public.utf8-plain-text"] = "txt",
        ["public.text"] = "txt",
        ["net.daringfireball.markdown"] = "md",
        ["public.comma-separated-values-text"] = "csv",
        ["public.html"] = "html",
        ["public.css"] = "css",
        ["com.netscape.javascript-source"] = "js",
        ["public.json"] = "json",
        ["public.xml"] = "xml",
        ["public.rtf"] = "rtf",
        ["com.adobe.pdf"] = "pdf",
        ["public.zip-archive"] = "zip",
        ["org.gnu.gnu-zip-archive"] = "gz",
        ["public.png"] = "png",
        ["public.jpeg"] = "jpg",
        ["com.compuserve.gif"] = "gif",
        ["org.webmproject.webp"] = "webp",
        ["com.microsoft.bmp"] = "bmp",
        ["public.svg-image"] = "svg",
        ["public.heic"] = "heic",
        ["public.heif"] = "heif",
        ["public.tiff"] = "tiff",
        ["public.mp3"] = "mp3",
        ["com.microsoft.waveform-audio"] = "wav",
        ["public.mpeg-4"] = "mp4",
        ["com.apple.quicktime-movie"] = "mov",
        ["public.mpeg-4-audio"] = "m4a",
    };

    static readonly Dictionary<string, string> s_utiToMime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["public.plain-text"] = "text/plain",
        ["public.utf8-plain-text"] = "text/plain",
        ["public.text"] = "text/plain",
        ["net.daringfireball.markdown"] = "text/markdown",
        ["public.comma-separated-values-text"] = "text/csv",
        ["public.html"] = "text/html",
        ["public.css"] = "text/css",
        ["com.netscape.javascript-source"] = "application/javascript",
        ["public.json"] = "application/json",
        ["public.xml"] = "application/xml",
        ["public.rtf"] = "application/rtf",
        ["com.adobe.pdf"] = "application/pdf",
        ["public.zip-archive"] = "application/zip",
        ["org.gnu.gnu-zip-archive"] = "application/gzip",
        ["public.png"] = "image/png",
        ["public.jpeg"] = "image/jpeg",
        ["com.compuserve.gif"] = "image/gif",
        ["org.webmproject.webp"] = "image/webp",
        ["com.microsoft.bmp"] = "image/bmp",
        ["public.svg-image"] = "image/svg+xml",
        ["public.heic"] = "image/heic",
        ["public.heif"] = "image/heif",
        ["public.tiff"] = "image/tiff",
        ["public.image"] = "image/*",
        ["public.mp3"] = "audio/mpeg",
        ["com.microsoft.waveform-audio"] = "audio/wav",
        ["public.mpeg-4-audio"] = "audio/mp4",
        ["public.audio"] = "audio/*",
        ["public.mpeg-4"] = "video/mp4",
        ["com.apple.quicktime-movie"] = "video/quicktime",
        ["public.movie"] = "video/*",
    };

    /// <summary>将 <see cref="DragDropEffects"/> 映射为 iOS <c>UIDropOperation</c> 原始值。</summary>
    public static int MapDropOperation(DragDropEffects effect)
    {
        if (effect == DragDropEffects.None) return DropOperationCancel;
        if ((effect & DragDropEffects.Copy) != 0) return DropOperationCopy;
        if ((effect & DragDropEffects.Move) != 0) return DropOperationMove;
        if ((effect & DragDropEffects.Link) != 0) return DropOperationCopy;
        return DropOperationCancel;
    }

    /// <summary>根据 <c>NSItemProvider</c> 暴露的类型与建议文件名决定拖放读取计划。</summary>
    public static IosDropItemPlan Classify(
        IReadOnlyList<string>? typeIdentifiers,
        string? suggestedName,
        bool conformsToFileUrl,
        bool conformsToFolder,
        bool conformsToUrl,
        bool conformsToHtml,
        bool conformsToPlainText)
    {
        string? specificFileType = null;
        string? genericFileType = null;
        string? inlineTextType = null;
        string? folderType = null;

        if (typeIdentifiers is not null)
        {
            for (int i = 0; i < typeIdentifiers.Count; i++)
            {
                string? raw = typeIdentifiers[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string uti = raw!.Trim();

                if (string.Equals(uti, UtiFolder, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(uti, UtiDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    folderType ??= uti;
                    continue;
                }

                if (s_nonFileMetadataTypes.Contains(uti))
                    continue;

                if (s_genericContainerTypes.Contains(uti))
                {
                    genericFileType ??= uti;
                    continue;
                }

                if (s_inlineTextTypes.Contains(uti))
                {
                    inlineTextType ??= uti;
                    continue;
                }

                specificFileType ??= uti;
            }
        }

        if (conformsToFolder && specificFileType is null)
        {
            return new IosDropItemPlan(
                Kind: IosDropItemKind.Folder,
                PreferredFileTypeIdentifier: folderType ?? UtiFolder,
                UseFileUrlDataFallback: conformsToFileUrl,
                LoadHtml: false,
                LoadText: false,
                LoadUrl: false);
        }

        if (conformsToFileUrl)
        {
            string? preferred = specificFileType ?? inlineTextType ?? genericFileType;
            return new IosDropItemPlan(
                Kind: IosDropItemKind.File,
                PreferredFileTypeIdentifier: preferred,
                UseFileUrlDataFallback: true,
                LoadHtml: false,
                LoadText: false,
                LoadUrl: false);
        }

        if (specificFileType is not null || genericFileType is not null)
        {
            return new IosDropItemPlan(
                Kind: IosDropItemKind.File,
                PreferredFileTypeIdentifier: specificFileType ?? genericFileType,
                UseFileUrlDataFallback: false,
                LoadHtml: false,
                LoadText: false,
                LoadUrl: conformsToUrl);
        }

        // 无 public.file-url 且仅有文本/HTML/RTF UTI：
        // - 浏览器拖链接会带 public.url 和网页标题作为 SuggestedName，必须保持为 URL/文本，不误判为文件；
        // - 纯文本选区拖动没有 SuggestedName，保持为文本/HTML；
        // - Files.app 或第三方文档提供器拖入 .txt/.html 文件时无 web URL 且带有 SuggestedName，按文件处理。
        if (!conformsToUrl && !string.IsNullOrWhiteSpace(suggestedName) && inlineTextType is not null)
        {
            return new IosDropItemPlan(
                Kind: IosDropItemKind.File,
                PreferredFileTypeIdentifier: inlineTextType,
                UseFileUrlDataFallback: false,
                LoadHtml: false,
                LoadText: false,
                LoadUrl: false);
        }

        return new IosDropItemPlan(
            Kind: IosDropItemKind.NonFile,
            PreferredFileTypeIdentifier: null,
            UseFileUrlDataFallback: false,
            LoadHtml: conformsToHtml,
            LoadText: conformsToPlainText,
            LoadUrl: conformsToUrl);
    }

    /// <summary>为 <c>SessionDidEnter</c> / <c>SessionDidUpdate</c> 构造只含格式与元数据的预览 <see cref="DataTransfer"/>。</summary>
    public static DataTransfer BuildPreviewTransfer(IReadOnlyList<IosDropItemPreview>? items)
    {
        var transfer = new DataTransfer();
        if (items is null || items.Count == 0) return transfer;

        List<StorageFile>? files = null;
        List<StorageFolder>? folders = null;
        List<Uri>? uris = null;

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var plan = item.Plan;

            if (plan.Kind == IosDropItemKind.Folder)
            {
                folders ??= new List<StorageFolder>();
                string folderName = ResolveFolderName(item.SuggestedName, sourceName: null);
                folders.Add(new IosPreviewStorageFolder(folderName));
                continue;
            }

            if (plan.Kind == IosDropItemKind.File)
            {
                files ??= new List<StorageFile>();
                string fileName = ResolveFileName(
                    item.SuggestedName,
                    sourceName: null,
                    item.PreferredExtension,
                    plan.PreferredFileTypeIdentifier);
                string? contentType = ResolveContentType(
                    item.PreferredMimeType,
                    fileName,
                    plan.PreferredFileTypeIdentifier);
                files.Add(new VirtualStorageFile(
                    fileName,
                    static () => Task.FromException<Stream>(
                        new InvalidOperationException("Dropped file content is only available after the drop completes.")),
                    size: -1,
                    contentType: contentType));
            }

            if (plan.LoadHtml && transfer.Html is null) transfer.Html = string.Empty;
            if (plan.LoadText && transfer.Text is null) transfer.Text = string.Empty;
            if (plan.LoadUrl)
            {
                uris ??= new List<Uri>();
                if (uris.Count == 0) uris.Add(new Uri("about:blank"));
            }
        }

        if (files is not null) transfer.Files = files;
        if (folders is not null) transfer.Folders = folders;
        if (uris is not null) transfer.Uris = uris;
        return transfer;
    }

    /// <summary>
    /// 解析并清洗拖入文件名，自动补全来自源路径或 UTType 的扩展名，确保满足 <see cref="VirtualStorageFile"/> 的名称约束。
    /// </summary>
    public static string ResolveFileName(
        string? suggestedName,
        string? sourceName,
        string? preferredExtension = null,
        string? typeIdentifier = null,
        string fallbackStem = DefaultFileStem)
    {
        string? candidate = SanitizeSingleName(suggestedName);
        string? fromSource = SanitizeSingleName(sourceName);

        string name = candidate ?? fromSource ?? SanitizeSingleName(fallbackStem) ?? DefaultFileStem;

        string? ext = ExtractExtension(name);
        if (ext is null)
        {
            string? resolvedExt = (fromSource is not null ? ExtractExtension(fromSource) : null)
                ?? MobileFileTypeMapping.NormalizeExtension(preferredExtension)
                ?? (typeIdentifier is not null && s_utiToExtension.TryGetValue(typeIdentifier, out string? mapped) ? mapped : null);
            if (resolvedExt is not null)
                name = name + "." + resolvedExt;
        }

        return name;
    }

    /// <summary>解析并清洗拖入目录名。</summary>
    public static string ResolveFolderName(string? suggestedName, string? sourceName, string fallback = DefaultFolderName) =>
        SanitizeSingleName(suggestedName)
        ?? SanitizeSingleName(sourceName)
        ?? SanitizeSingleName(fallback)
        ?? DefaultFolderName;

    /// <summary>解析拖入文件的 MIME 类型（优先系统 UTType 报告值，其次扩展名映射与 UTI 映射）。</summary>
    public static string? ResolveContentType(string? utiMimeType, string? fileName, string? typeIdentifier)
    {
        if (!string.IsNullOrWhiteSpace(utiMimeType))
            return utiMimeType!.Trim();

        if (!string.IsNullOrWhiteSpace(fileName))
        {
            string guessed = MobileFileTypeMapping.GuessMimeType(fileName, fallback: string.Empty);
            if (guessed.Length > 0) return guessed;
        }

        if (!string.IsNullOrWhiteSpace(typeIdentifier)
            && s_utiToMime.TryGetValue(typeIdentifier!.Trim(), out string? mapped))
        {
            return mapped;
        }

        return null;
    }

    /// <summary>从 <c>public.file-url</c> UTF-8 字符串解析安全的本地 POSIX 文件路径。</summary>
    public static bool TryParseLocalFileUri(string? raw, out string localPath)
    {
        localPath = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw!.Trim();
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsControl(trimmed[i])) return false;
        }

        // System.Uri 构造会自动折叠 /../ 路径段，因此在解析前先对原始及解码后的路径检查目录穿越。
        if (ContainsParentTraversal(trimmed)) return false;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || !uri.IsFile)
            return false;

        if (!string.IsNullOrEmpty(uri.Host) && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            return false;

        string unescaped;
        try
        {
            unescaped = Uri.UnescapeDataString(uri.AbsolutePath);
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (unescaped.Length == 0 || unescaped[0] != '/') return false;
        for (int i = 0; i < unescaped.Length; i++)
        {
            if (char.IsControl(unescaped[i])) return false;
        }

        if (ContainsParentTraversal(unescaped)) return false;

        localPath = unescaped.Length > 1 ? unescaped.TrimEnd('/') : unescaped;
        return localPath.Length > 0;
    }

    static bool ContainsParentTraversal(string value)
    {
        string decoded;
        try { decoded = Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return true; }

        int queryOrFragment = decoded.IndexOfAny(['?', '#']);
        string pathPart = queryOrFragment >= 0 ? decoded.Substring(0, queryOrFragment) : decoded;
        string[] segments = pathPart.Replace('\\', '/').Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            if (segments[i] == "..") return true;
        }
        return false;
    }

    static string? SanitizeSingleName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string normalized = raw!.Replace('\\', '/').Trim().TrimEnd('/');
        int slash = normalized.LastIndexOf('/');
        if (slash >= 0) normalized = normalized.Substring(slash + 1);
        if (normalized.Length == 0) return null;

        var sb = new StringBuilder(normalized.Length);
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c == '\0' || char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                sb.Append('_');
            else
                sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        while (cleaned.StartsWith('.')) cleaned = cleaned.Substring(1).TrimStart();
        if (cleaned.Length == 0 || cleaned is "." or "..") return null;
        return cleaned;
    }

    static string? ExtractExtension(string fileName)
    {
        int dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot >= fileName.Length - 1) return null;
        return MobileFileTypeMapping.NormalizeExtension(fileName.Substring(dot + 1));
    }
}

/// <summary>悬停预览阶段的占位目录句柄。</summary>
internal sealed class IosPreviewStorageFolder : StorageFolder
{
    public IosPreviewStorageFolder(string name) => Name = name;
    public override string Name { get; }
    public override string Path => string.Empty;
}

/// <summary>
/// 管理单个暂存拖入文件或目录的生命周期租约：
/// <list type="bullet">
/// <item>调用方每次 <see cref="StorageFile.OpenReadAsync"/> 都会打开新的只读流，支持校验、预览、上传多次独立读取；</item>
/// <item>流打开期间保持强引用并递增计数，即使提前触发释放也推迟到最后一个流关闭后再删除临时目录；</item>
/// <item>当所有 <see cref="VirtualStorageFile"/> / 流引用都被释放并经 GC 回收时，终结器负责兜底清理临时目录。</item>
/// </list>
/// </summary>
internal sealed class IosStagedDropLease
{
    readonly object _gate = new();
    readonly Action? _onDeleted;
    int _openStreams;
    bool _deletePending;
    bool _deleted;

    public IosStagedDropLease(string entryDirectory, string payloadPath, bool isDirectory, Action? onDeleted = null)
    {
        EntryDirectory = entryDirectory ?? throw new ArgumentNullException(nameof(entryDirectory));
        PayloadPath = payloadPath ?? throw new ArgumentNullException(nameof(payloadPath));
        IsDirectory = isDirectory;
        _onDeleted = onDeleted;
    }

    public string EntryDirectory { get; }
    public string PayloadPath { get; }
    public bool IsDirectory { get; }

    public bool IsDeleted
    {
        get { lock (_gate) return _deleted; }
    }

    public Task<Stream> OpenReadAsync() => OpenReadAsync(PayloadPath);

    internal Task<Stream> OpenReadAsync(string filePath)
    {
        lock (_gate)
        {
            if (_deleted || _deletePending)
                return Task.FromException<Stream>(new IOException("The temporary dropped file is no longer available."));
            _openStreams++;
        }

        try
        {
            var inner = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Task.FromResult<Stream>(new LeaseTrackedStream(inner, this));
        }
        catch (Exception ex)
        {
            ReleaseStreamRef();
            return Task.FromException<Stream>(ex);
        }
    }

    /// <summary>请求释放此临时目录；若有活跃读取流则推迟到最后一个流关闭时删除。</summary>
    public void Release()
    {
        bool deleteNow = false;
        lock (_gate)
        {
            if (_deleted) return;
            _deletePending = true;
            if (_openStreams == 0)
            {
                _deleted = true;
                deleteNow = true;
            }
        }

        if (deleteNow)
        {
            GC.SuppressFinalize(this);
            DeleteDirectoryBestEffort(EntryDirectory);
            _onDeleted?.Invoke();
        }
    }

    void ReleaseStreamRef()
    {
        bool deleteNow = false;
        lock (_gate)
        {
            if (_openStreams > 0) _openStreams--;
            if (_openStreams == 0 && _deletePending && !_deleted)
            {
                _deleted = true;
                deleteNow = true;
            }
        }

        if (deleteNow)
        {
            GC.SuppressFinalize(this);
            DeleteDirectoryBestEffort(EntryDirectory);
            _onDeleted?.Invoke();
        }
    }

    ~IosStagedDropLease()
    {
        if (!_deleted)
            DeleteDirectoryBestEffort(EntryDirectory);
    }

    internal static void DeleteDirectoryBestEffort(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 临时清理不得在终结器或关闭路径抛异常。
        }
    }

    sealed class LeaseTrackedStream : Stream
    {
        readonly Stream _inner;
        readonly IosStagedDropLease _lease;
        int _disposed;

        public LeaseTrackedStream(Stream inner, IosStagedDropLease lease)
        {
            _inner = inner;
            _lease = lease;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => _inner.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                if (disposing) _inner.Dispose();
            }
            finally
            {
                _lease.ReleaseStreamRef();
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary>包装暂存拖入目录的 <see cref="StorageFolder"/>：子文件与子目录共享同一份 <see cref="IosStagedDropLease"/>。</summary>
internal sealed class IosStagedStorageFolder : StorageFolder
{
    readonly string _directoryPath;
    readonly IosStagedDropLease _lease;

    public IosStagedStorageFolder(string name, string directoryPath, IosStagedDropLease lease)
    {
        Name = name;
        _directoryPath = directoryPath;
        _lease = lease;
    }

    public override string Name { get; }
    public override string Path => string.Empty;

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        if (_lease.IsDeleted || !Directory.Exists(_directoryPath))
            return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

        var list = new List<StorageFile>();
        foreach (string filePath in Directory.EnumerateFiles(_directoryPath))
        {
            if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0) continue;
            string rawName = System.IO.Path.GetFileName(filePath);
            string safeName = IosDropItemClassifier.ResolveFileName(rawName, sourceName: null);
            string? contentType = IosDropItemClassifier.ResolveContentType(null, safeName, null);
            long size = TryGetFileLength(filePath);
            string capturedPath = filePath;
            var lease = _lease;
            list.Add(new VirtualStorageFile(safeName, () => lease.OpenReadAsync(capturedPath), size, contentType));
        }
        return Task.FromResult<IReadOnlyList<StorageFile>>(list);
    }

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync()
    {
        if (_lease.IsDeleted || !Directory.Exists(_directoryPath))
            return Task.FromResult<IReadOnlyList<StorageFolder>>(Array.Empty<StorageFolder>());

        var list = new List<StorageFolder>();
        foreach (string dirPath in Directory.EnumerateDirectories(_directoryPath))
        {
            if ((File.GetAttributes(dirPath) & FileAttributes.ReparsePoint) != 0) continue;
            string rawName = System.IO.Path.GetFileName(dirPath);
            string safeName = IosDropItemClassifier.ResolveFolderName(rawName, sourceName: null);
            list.Add(new IosStagedStorageFolder(safeName, dirPath, _lease));
        }
        return Task.FromResult<IReadOnlyList<StorageFolder>>(list);
    }

    static long TryGetFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return -1L; }
    }
}

/// <summary>
/// iOS 外部拖入临时文件暂存仓：按窗口会话隔离临时目录、复用 <see cref="VirtualStorageFile"/> 提供延迟流式读取，
/// 并在窗口关闭、租约回收及下次启动清理陈旧会话时自动回收磁盘空间。
/// </summary>
internal sealed class IosDropTempStore : IDisposable
{
    public const string StagingRootName = "awaui-ios-drop";
    public const int DefaultInlineMemoryThresholdBytes = 256 * 1024;
    public static readonly TimeSpan DefaultStaleSessionAge = TimeSpan.FromHours(6);

    readonly object _gate = new();
    readonly List<WeakReference<IosStagedDropLease>> _leases = new();
    readonly string _rootDirectory;
    readonly string _sessionId;
    readonly string _sessionDirectory;
    readonly TimeSpan _staleSessionAge;
    int _entryCounter;
    bool _disposed;

    public IosDropTempStore(string? rootDirectory = null, TimeSpan? staleSessionAge = null)
    {
        _rootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), StagingRootName)
            : rootDirectory!;
        _sessionId = Guid.NewGuid().ToString("N");
        _sessionDirectory = System.IO.Path.Combine(_rootDirectory, _sessionId);
        _staleSessionAge = staleSessionAge ?? DefaultStaleSessionAge;
    }

    public string RootDirectory => _rootDirectory;
    public string SessionId => _sessionId;
    public string SessionDirectory => _sessionDirectory;

    /// <summary>清理前次被系统强制终止等遗留的过期临时会话目录。</summary>
    public int CleanupStaleSessions(DateTimeOffset? nowUtc = null)
    {
        int removed = 0;
        if (!Directory.Exists(_rootDirectory)) return 0;

        DateTime cutoffUtc = (nowUtc ?? DateTimeOffset.UtcNow).UtcDateTime - _staleSessionAge;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(_rootDirectory))
            {
                string name = System.IO.Path.GetFileName(dir);
                if (!Guid.TryParseExact(name, "N", out _) || string.Equals(name, _sessionId, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    DateTime lastWriteUtc = Directory.GetLastWriteTimeUtc(dir);
                    if (lastWriteUtc <= cutoffUtc)
                    {
                        Directory.Delete(dir, recursive: true);
                        removed++;
                    }
                }
                catch
                {
                    // 忽略并发占用或权限异常
                }
            }
        }
        catch
        {
            // 忽略根目录枚举失败
        }
        return removed;
    }

    /// <summary>把外部临时文件物化到受管暂存目录，并返回可重复延迟读取的 <see cref="VirtualStorageFile"/>。</summary>
    public VirtualStorageFile StageFile(
        string fileName,
        Action<string> materializeToPath,
        long? knownSize = null,
        string? contentType = null)
    {
        if (materializeToPath is null) throw new ArgumentNullException(nameof(materializeToPath));
        string safeName = IosDropItemClassifier.ResolveFileName(fileName, sourceName: null);
        (string entryDir, string destPath) = AllocateEntry(safeName);

        try
        {
            materializeToPath(destPath);
            if (!File.Exists(destPath))
                throw new IOException($"Staged drop file was not created at '{destPath}'.");

            long size = knownSize is >= 0 ? knownSize.Value : new FileInfo(destPath).Length;
            var lease = RegisterLease(entryDir, destPath, isDirectory: false);
            return new VirtualStorageFile(safeName, lease.OpenReadAsync, size, contentType);
        }
        catch
        {
            IosStagedDropLease.DeleteDirectoryBestEffort(entryDir);
            throw;
        }
    }

    /// <summary>把内存数据表示包装为 <see cref="VirtualStorageFile"/>：小文件直接常驻内存，大文件自动落盘暂存。</summary>
    public VirtualStorageFile StageBytes(
        string fileName,
        byte[] bytes,
        string? contentType = null,
        int inlineMemoryThresholdBytes = DefaultInlineMemoryThresholdBytes)
    {
        if (bytes is null) throw new ArgumentNullException(nameof(bytes));
        string safeName = IosDropItemClassifier.ResolveFileName(fileName, sourceName: null);

        if (bytes.Length <= inlineMemoryThresholdBytes)
        {
            return new VirtualStorageFile(
                safeName,
                () => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false)),
                bytes.Length,
                contentType);
        }

        return StageFile(safeName, path => File.WriteAllBytes(path, bytes), bytes.Length, contentType);
    }

    /// <summary>把外部临时目录物化到受管暂存目录，并返回共享租约的 <see cref="StorageFolder"/>。</summary>
    public StorageFolder StageFolder(string folderName, Action<string> materializeToPath)
    {
        if (materializeToPath is null) throw new ArgumentNullException(nameof(materializeToPath));
        string safeName = IosDropItemClassifier.ResolveFolderName(folderName, sourceName: null);
        (string entryDir, string destPath) = AllocateEntry(safeName);

        try
        {
            materializeToPath(destPath);
            if (!Directory.Exists(destPath) || (File.GetAttributes(destPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Staged drop folder was not created at '{destPath}'.");

            var lease = RegisterLease(entryDir, destPath, isDirectory: true);
            return new IosStagedStorageFolder(safeName, destPath, lease);
        }
        catch
        {
            IosStagedDropLease.DeleteDirectoryBestEffort(entryDir);
            throw;
        }
    }

    /// <summary>跨卷或无 APFS 克隆可用时的递归目录复制回退。</summary>
    public static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        int folders = 0, files = 0;
        CopyFolder(sourceDir, destinationDir, 0);

        void CopyFolder(string source, string destination, int depth)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) return;
            if (depth > FolderEnumerationOptions.DefaultMaxDepth || ++folders > FolderEnumerationOptions.DefaultMaxFolders)
                throw new IOException("Dropped directory exceeds the folder traversal limits.");
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                if (++files > FolderEnumerationOptions.DefaultMaxFiles)
                    throw new IOException("Dropped directory exceeds the file count limit.");
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
            }
            foreach (var child in Directory.EnumerateDirectories(source))
                CopyFolder(child, Path.Combine(destination, Path.GetFileName(child)), depth + 1);
        }
    }

    (string EntryDir, string PayloadPath) AllocateEntry(string safeName)
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(IosDropTempStore));
        }

        int id = Interlocked.Increment(ref _entryCounter);
        string entryDir = System.IO.Path.Combine(_sessionDirectory, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(entryDir);
        return (entryDir, System.IO.Path.Combine(entryDir, safeName));
    }

    IosStagedDropLease RegisterLease(string entryDir, string payloadPath, bool isDirectory)
    {
        var lease = new IosStagedDropLease(entryDir, payloadPath, isDirectory, TryDeleteEmptySessionDirectory);
        bool disposed;
        lock (_gate)
        {
            disposed = _disposed;
            if (!disposed)
            {
                PruneDeadLeasesLocked();
                _leases.Add(new WeakReference<IosStagedDropLease>(lease));
            }
        }

        if (disposed)
        {
            lease.Release();
            throw new ObjectDisposedException(nameof(IosDropTempStore));
        }

        return lease;
    }

    void PruneDeadLeasesLocked()
    {
        for (int i = _leases.Count - 1; i >= 0; i--)
        {
            if (!_leases[i].TryGetTarget(out var target) || target.IsDeleted)
                _leases.RemoveAt(i);
        }
    }

    void TryDeleteEmptySessionDirectory()
    {
        bool disposed;
        lock (_gate) disposed = _disposed;
        if (!disposed) return;

        try
        {
            if (Directory.Exists(_sessionDirectory) && !HasAnyFileSystemEntries(_sessionDirectory))
                Directory.Delete(_sessionDirectory, recursive: false);
        }
        catch
        {
            // 忽略并发清理竞争
        }
    }

    static bool HasAnyFileSystemEntries(string directory)
    {
        using var enumerator = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
        return enumerator.MoveNext();
    }

    public void Dispose()
    {
        List<IosStagedDropLease> active;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            active = new List<IosStagedDropLease>(_leases.Count);
            for (int i = 0; i < _leases.Count; i++)
            {
                if (_leases[i].TryGetTarget(out var lease))
                    active.Add(lease);
            }
            _leases.Clear();
        }

        for (int i = 0; i < active.Count; i++)
            active[i].Release();

        TryDeleteEmptySessionDirectory();
    }
}
