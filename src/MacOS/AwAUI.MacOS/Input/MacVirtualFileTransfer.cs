using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using Microsoft.Win32.SafeHandles;

namespace AwAUI.MacOS;

/// <summary>从 <c>NSFilePromiseReceiver</c> 元数据解析出的单个虚拟文件描述（预览与放下共用，不读文件内容）。</summary>
internal sealed record MacPromisedFileDescriptor(string Name, string? ContentType, string? FileType);

/// <summary>
/// macOS 外部虚拟文件拖入（<c>NSFilePromiseReceiver</c>）的元数据解析、名称净化、UTI 映射与防重复策略。
/// 纯逻辑，由 <c>tests/AwAUI.Platform.UnitTests</c> 源码链接测试。
/// </summary>
internal static class MacFilePromiseMetadata
{
    public const int MaxPromisedFilesPerReceiver = 256;
    public const int MaxTotalPromisedFiles = 4096;
    public const int MaxFileNameLength = 255;

    static readonly Dictionary<string, (string Mime, string Ext)> KnownUtis = new(StringComparer.OrdinalIgnoreCase)
    {
        ["public.png"] = ("image/png", "png"),
        ["public.jpeg"] = ("image/jpeg", "jpg"),
        ["public.jpeg-2000"] = ("image/jp2", "jp2"),
        ["com.compuserve.gif"] = ("image/gif", "gif"),
        ["org.webmproject.webp"] = ("image/webp", "webp"),
        ["public.heic"] = ("image/heic", "heic"),
        ["public.heif"] = ("image/heif", "heif"),
        ["public.tiff"] = ("image/tiff", "tiff"),
        ["com.microsoft.bmp"] = ("image/bmp", "bmp"),
        ["public.svg-image"] = ("image/svg+xml", "svg"),
        ["com.apple.icns"] = ("image/icns", "icns"),
        ["com.adobe.pdf"] = ("application/pdf", "pdf"),
        ["public.plain-text"] = ("text/plain", "txt"),
        ["public.utf8-plain-text"] = ("text/plain", "txt"),
        ["public.utf16-plain-text"] = ("text/plain", "txt"),
        ["public.html"] = ("text/html", "html"),
        ["public.xhtml"] = ("application/xhtml+xml", "xhtml"),
        ["public.json"] = ("application/json", "json"),
        ["public.xml"] = ("application/xml", "xml"),
        ["public.comma-separated-values-text"] = ("text/csv", "csv"),
        ["net.daringfireball.markdown"] = ("text/markdown", "md"),
        ["public.rtf"] = ("application/rtf", "rtf"),
        ["public.zip-archive"] = ("application/zip", "zip"),
        ["org.gnu.gnu-zip-archive"] = ("application/gzip", "gz"),
        ["public.tar-archive"] = ("application/x-tar", "tar"),
        ["public.mpeg-4"] = ("video/mp4", "mp4"),
        ["com.apple.quicktime-movie"] = ("video/quicktime", "mov"),
        ["public.mp3"] = ("audio/mpeg", "mp3"),
        ["public.mpeg-4-audio"] = ("audio/mp4", "m4a"),
        ["com.microsoft.waveform-audio"] = ("audio/wav", "wav"),
        ["org.openxmlformats.wordprocessingml.document"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "docx"),
        ["org.openxmlformats.spreadsheetml.sheet"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xlsx"),
        ["org.openxmlformats.presentationml.presentation"] = ("application/vnd.openxmlformats-officedocument.presentationml.presentation", "pptx"),
        ["public.data"] = ("application/octet-stream", "bin"),
        ["public.item"] = ("application/octet-stream", "bin"),
    };

    static readonly Dictionary<string, string> KnownExtensionsToMime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["png"] = "image/png",
        ["jpg"] = "image/jpeg",
        ["jpeg"] = "image/jpeg",
        ["gif"] = "image/gif",
        ["webp"] = "image/webp",
        ["heic"] = "image/heic",
        ["heif"] = "image/heif",
        ["tif"] = "image/tiff",
        ["tiff"] = "image/tiff",
        ["bmp"] = "image/bmp",
        ["svg"] = "image/svg+xml",
        ["pdf"] = "application/pdf",
        ["txt"] = "text/plain",
        ["html"] = "text/html",
        ["htm"] = "text/html",
        ["json"] = "application/json",
        ["xml"] = "application/xml",
        ["csv"] = "text/csv",
        ["md"] = "text/markdown",
        ["rtf"] = "application/rtf",
        ["zip"] = "application/zip",
        ["gz"] = "application/gzip",
        ["tar"] = "application/x-tar",
        ["mp4"] = "video/mp4",
        ["mov"] = "video/quicktime",
        ["mp3"] = "audio/mpeg",
        ["m4a"] = "audio/mp4",
        ["wav"] = "audio/wav",
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
    };

    /// <summary>
    /// 当 pasteboard 的所有 item 都已经给出具体本地 <c>public.file-url</c> 时跳过 file promise，
    /// 避免同一份文件同时作为本地 <c>MacStorageFile</c> 与虚拟 <see cref="VirtualStorageFile"/> 重复出现；
    /// 混合拖放（部分本地文件 + 部分虚拟文件）或纯虚拟拖放则继续读取 promise。
    /// </summary>
    public static bool ShouldReadPromises(int localPathCount, int pasteboardItemCount, int fileUrlItemCount)
    {
        if (localPathCount <= 0) return true;
        if (pasteboardItemCount > 0 && fileUrlItemCount >= pasteboardItemCount) return false;
        return true;
    }

    /// <summary>从 <c>NSFilePromiseReceiver</c> 的 <c>fileNames</c> 与 <c>fileTypes</c> 构建至少一个文件描述符。</summary>
    public static IReadOnlyList<MacPromisedFileDescriptor> BuildDescriptors(
        IReadOnlyList<string>? fileNames,
        IReadOnlyList<string>? fileTypes,
        Func<string, (string? Mime, string? Ext)>? utiResolver = null)
    {
        int nameCount = fileNames?.Count ?? 0;
        int typeCount = fileTypes?.Count ?? 0;
        int count = Math.Min(Math.Max(1, Math.Max(nameCount, typeCount)), MaxPromisedFilesPerReceiver);
        var result = new MacPromisedFileDescriptor[count];

        for (int i = 0; i < count; i++)
        {
            string? rawName = i < nameCount ? fileNames![i] : null;
            string? rawType = i < typeCount
                ? fileTypes![i]
                : (typeCount > 0 ? fileTypes![typeCount - 1] : null);

            TryInferMimeAndExtension(rawType, out var mime, out var ext, utiResolver);
            string safeName = SanitizeFileName(rawName, ext, i);
            if (mime is null)
            {
                string? nameExt = CleanExtension(Path.GetExtension(safeName));
                if (nameExt is not null && KnownExtensionsToMime.TryGetValue(nameExt, out var mapped))
                    mime = mapped;
            }
            result[i] = new MacPromisedFileDescriptor(safeName, mime, rawType);
        }

        return result;
    }

    /// <summary>将 UTI、MIME 或裸扩展名解析为 MIME 类型与文件扩展名（不含点）。</summary>
    public static bool TryInferMimeAndExtension(
        string? fileType,
        out string? mimeType,
        out string? extension,
        Func<string, (string? Mime, string? Ext)>? utiResolver = null)
    {
        mimeType = null;
        extension = null;
        if (string.IsNullOrWhiteSpace(fileType)) return false;

        string trimmed = fileType!.Trim();

        if (utiResolver is not null)
        {
            try
            {
                var resolved = utiResolver(trimmed);
                if (!string.IsNullOrWhiteSpace(resolved.Mime)) mimeType = resolved.Mime!.Trim();
                extension = CleanExtension(resolved.Ext);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
            }
        }

        if (KnownUtis.TryGetValue(trimmed, out var known))
        {
            mimeType ??= known.Mime;
            extension ??= known.Ext;
        }
        else if (trimmed.IndexOf('/') > 0 && trimmed.IndexOfAny([' ', '\r', '\n', '\0']) < 0)
        {
            mimeType ??= trimmed;
        }
        else if (!trimmed.Contains('.') && CleanExtension(trimmed) is { } bareExt)
        {
            extension ??= bareExt;
            if (mimeType is null && KnownExtensionsToMime.TryGetValue(bareExt, out var mapped))
                mimeType = mapped;
        }

        return mimeType is not null || extension is not null;
    }

    /// <summary>
    /// 净化外部拖放来源提供的建议文件名，确保满足 <see cref="VirtualStorageFile"/> 约束（不含路径分隔符、NUL、控制字符，非 "." / ".."）。
    /// </summary>
    public static string SanitizeFileName(string? rawName, string? fallbackExtension = null, int index = 0)
    {
        string? cleanExt = CleanExtension(fallbackExtension);
        string? candidate = null;

        if (!string.IsNullOrWhiteSpace(rawName))
        {
            // 仅取最后一段，剔除潜在路径遍历前缀
            string normalized = rawName!.Replace('\\', '/');
            int slash = normalized.LastIndexOf('/');
            string leaf = (slash >= 0 ? normalized.Substring(slash + 1) : normalized).Trim();

            if (leaf.Length > 0 && leaf is not "." and not "..")
            {
                char[] buf = new char[Math.Min(leaf.Length, MaxFileNameLength)];
                int len = 0;
                for (int i = 0; i < leaf.Length && len < buf.Length; i++)
                {
                    char c = leaf[i];
                    if (c < 0x20 || c == 0x7F || c == '\0' || c == '/' || c == '\\') continue;
                    buf[len++] = c;
                }
                string cleaned = new string(buf, 0, len).Trim();
                if (cleaned.Length > 0 && cleaned is not "." and not "..")
                    candidate = cleaned;
            }
        }

        if (candidate is null)
        {
            string stem = index > 0 ? $"promised-file-{index + 1}" : "promised-file";
            return cleanExt is not null ? $"{stem}.{cleanExt}" : stem;
        }

        if (cleanExt is not null && !Path.HasExtension(candidate) && candidate.Length + 1 + cleanExt.Length <= MaxFileNameLength)
            return $"{candidate}.{cleanExt}";

        return candidate;
    }

    internal static string? CleanExtension(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext)) return null;
        string trimmed = ext!.Trim().TrimStart('.');
        if (trimmed.Length == 0 || trimmed.Length > 32) return null;
        foreach (char c in trimmed)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok) return null;
        }
        return trimmed.ToLowerInvariant();
    }
}

/// <summary>
/// 已兑现的虚拟文件句柄：通过 POSIX 打开后立即删除（unlink-on-open）保活数据，
/// 每次 <see cref="OpenStream"/> 创建独立游标的只读流，支持校验、预览、上传多次并发读取。
/// </summary>
internal sealed class MacCapturedFile
{
    readonly SafeFileHandle _handle;

    public MacCapturedFile(SafeFileHandle handle, long length)
    {
        _handle = handle ?? throw new ArgumentNullException(nameof(handle));
        Length = length >= 0 ? length : 0;
    }

    public long Length { get; }

    public Stream OpenStream() => new MacPromisedFileStream(_handle, Length);
}

/// <summary>基于共享 <see cref="SafeFileHandle"/> 与独立偏移的只读随机访问流（与 iOS 端一致的零拷贝模式）。</summary>
internal sealed class MacPromisedFileStream : Stream
{
    SafeFileHandle? _file;
    readonly long _length;
    long _offset;

    public MacPromisedFileStream(SafeFileHandle handle, long length)
    {
        _file = handle ?? throw new ArgumentNullException(nameof(handle));
        _length = length;
    }

    public override bool CanRead => _file is not null;
    public override bool CanSeek => _file is not null;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _offset;
        set
        {
            ObjectDisposedException.ThrowIf(_file is null, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _offset = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var file = _file;
        ObjectDisposedException.ThrowIf(file is null, this);
        int read = RandomAccess.Read(file, buffer, _offset);
        _offset += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => checked(Position + offset),
        SeekOrigin.End => checked(Length + offset),
        _ => throw new ArgumentOutOfRangeException(nameof(origin)),
    };

    protected override void Dispose(bool disposing)
    {
        _file = null;
        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// 文件承诺的安全临时暂存目录生命周期管理：
/// 1) 创建受限权限（Unix 0700）的独立批次目录；
/// 2) 仅在目标路径确认严格位于本批次目录内且非符号链接时执行打开后立即 unlink；
/// 3) 批次所有接收器完成、失败或超时后立即删除批次目录；
/// 4) 新建批次时顺带清理超过阈值时间的历史遗留目录。
/// </summary>
internal sealed class MacPromiseStagingDirectory : IDisposable
{
    public const string DefaultFolderName = "awaui-file-promises";
    public static readonly TimeSpan DefaultStaleAge = TimeSpan.FromHours(2);

    int _disposed;

    MacPromiseStagingDirectory(string directoryPath) => DirectoryPath = directoryPath;

    public string DirectoryPath { get; }

    public static string DefaultBaseRoot => Path.Combine(Path.GetTempPath(), DefaultFolderName);

    public static MacPromiseStagingDirectory Create(string? baseRoot = null, TimeSpan? staleAge = null)
    {
        string root = string.IsNullOrWhiteSpace(baseRoot) ? DefaultBaseRoot : baseRoot!;
        EnsurePrivateDirectory(root);
        SweepStaleDirectories(root, staleAge ?? DefaultStaleAge);

        string batchName = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
        string batchDir = Path.Combine(root, batchName);
        EnsurePrivateDirectory(batchDir);
        return new MacPromiseStagingDirectory(batchDir);
    }

    /// <summary>检查 <paramref name="candidatePath"/> 是否严格位于 <paramref name="stagingDir"/> 之下（防穿越与前缀碰撞）。</summary>
    public static bool IsPathInsideStagingDirectory(string stagingDir, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(stagingDir) || string.IsNullOrWhiteSpace(candidatePath)) return false;
        try
        {
            string root = Path.GetFullPath(stagingDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(candidatePath);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (full.Length <= root.Length) return false;
            if (!full.StartsWith(root, comparison)) return false;
            char boundary = full[root.Length];
            return boundary == Path.DirectorySeparatorChar || boundary == Path.AltDirectorySeparatorChar;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// 打开拖放源写入的文件并封装为 <see cref="MacCapturedFile"/>。
    /// 若该文件严格位于本批次暂存目录且不是符号链接，则在打开句柄后立即从文件系统删除（POSIX unlink-on-open），
    /// 避免在磁盘留下残余文件，同时绝不误删外部真实用户文件。
    /// </summary>
    public MacCapturedFile CaptureDeliveredFile(string deliveredPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deliveredPath);
        if (Directory.Exists(deliveredPath))
            throw new IOException($"Promised item '{Path.GetFileName(deliveredPath)}' resolved to a directory instead of a file.");

        // Leave nested paths to the batch cleanup. A component of a nested path
        // may be a link into a directory outside the batch.
        bool safeToUnlink = IsPathInsideStagingDirectory(DirectoryPath, deliveredPath)
            && Path.GetDirectoryName(Path.GetFullPath(deliveredPath)) == Path.GetFullPath(DirectoryPath)
            && !IsSymbolicLink(DirectoryPath) && !IsSymbolicLink(deliveredPath);
        var handle = File.OpenHandle(deliveredPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            long length = RandomAccess.GetLength(handle);
            var captured = new MacCapturedFile(handle, length);
            if (safeToUnlink)
            {
                try { File.Delete(deliveredPath); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return captured;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public void TryDeleteDirectory()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            if (Directory.Exists(DirectoryPath))
                Directory.Delete(DirectoryPath, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => TryDeleteDirectory();

    public static int SweepStaleDirectories(string baseRoot, TimeSpan staleAge, DateTimeOffset? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(baseRoot) || !Directory.Exists(baseRoot) || IsSymbolicLink(baseRoot)) return 0;
        // 统一在 UTC DateTime 上相减，macOS 路径用 getattrlist 直接读 mtime，
        // 避免 DirectoryInfo.LastWriteTimeUtc 内部经本地时区转换拉入整套 TimeZoneInfo / TimeSpanParse（~100 KB）。
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).UtcDateTime;
        int removed = 0;
        try
        {
            foreach (string entry in Directory.EnumerateDirectories(baseRoot))
            {
                try
                {
                    var name = Path.GetFileName(entry).AsSpan();
                    int separator = name.IndexOf('-');
                    if (separator <= 0 || !int.TryParse(name[..separator], out int pid) || pid <= 0
                        || !Guid.TryParseExact(name[(separator + 1)..], "N", out _) || IsSymbolicLink(entry))
                        continue;
                    if (!TryGetDirectoryLastWriteTimeUtc(entry, out var lastWriteUtc))
                        continue;
                    if (nowUtc - lastWriteUtc >= staleAge)
                    {
                        Directory.Delete(entry, recursive: true);
                        removed++;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return removed;
    }

    static bool TryGetDirectoryLastWriteTimeUtc(string path, out DateTime utc)
    {
#if NET6_0_OR_GREATER
        if (OperatingSystem.IsMacOS())
            return TryGetMacDirectoryLastWriteTimeUtc(path, out utc);
#endif
        utc = new DirectoryInfo(path).LastWriteTimeUtc;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MacAttrList
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint CommonAttr;
        public uint VolAttr;
        public uint DirAttr;
        public uint FileAttr;
        public uint ForkAttr;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct MacObjTypeModTimeBuf
    {
        public uint Length;
        public uint ObjType;
        public long Sec;
        public long Nsec;
    }

    static unsafe bool TryGetMacDirectoryLastWriteTimeUtc(string path, out DateTime utc)
    {
        const ushort AttrBitMapCount = 5;
        const uint AttrCmnObjType = 0x00000008u;
        const uint AttrCmnModTime = 0x00000400u;
        const uint FsoptNoFollow = 0x00000001u;
        const uint VDir = 2u;
        const long UnixEpochTicks = 621355968000000000L;

        utc = default;
        byte[] utf8 = Encoding.UTF8.GetBytes(path + "\0");
        var attrList = new MacAttrList
        {
            BitmapCount = AttrBitMapCount,
            CommonAttr = AttrCmnObjType | AttrCmnModTime,
        };
        MacObjTypeModTimeBuf buf = default;
        fixed (byte* pPath = utf8)
        {
            if (getattrlist(pPath, &attrList, &buf, (nuint)sizeof(MacObjTypeModTimeBuf), FsoptNoFollow) != 0)
                return false;
        }
        if (buf.ObjType != VDir)
            return false;
        long ticks = UnixEpochTicks + buf.Sec * TimeSpan.TicksPerSecond + buf.Nsec / 100L;
        if ((ulong)ticks > (ulong)DateTime.MaxValue.Ticks)
            return false;
        utc = new DateTime(ticks, DateTimeKind.Utc);
        return true;
    }

    [DllImport("/usr/lib/libSystem.dylib", SetLastError = true)]
    static extern unsafe int getattrlist(byte* path, MacAttrList* attrList, MacObjTypeModTimeBuf* attrBuf, nuint attrBufSize, uint options);

    static bool IsSymbolicLink(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // 无法确认时保守视为不删除
        }
    }

    static void EnsurePrivateDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (IsSymbolicLink(path)) throw new IOException("Cannot stage promised files in a symbolic link.");
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
            }
        }
        else
        {
            Directory.CreateDirectory(path);
        }
    }
}

/// <summary>单个待兑现的虚拟文件槽位：未到达前异步等待，不阻塞主线程；到达后支持多次独立读取。</summary>
internal sealed class MacVirtualFileSlot
{
    readonly TaskCompletionSource<MacCapturedFile> _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public MacVirtualFileSlot(MacPromisedFileDescriptor descriptor)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        File = new VirtualStorageFile(descriptor.Name, OpenReadAsync, size: -1, contentType: descriptor.ContentType);
    }

    public MacPromisedFileDescriptor Descriptor { get; }
    public VirtualStorageFile File { get; }
    public bool IsCompleted => _ready.Task.IsCompleted;

    public async Task<Stream> OpenReadAsync()
    {
        var captured = await _ready.Task.ConfigureAwait(false);
        return captured.OpenStream();
    }

    public bool TrySetCaptured(MacCapturedFile captured) => _ready.TrySetResult(captured);
    public bool TrySetException(Exception error) => _ready.TrySetException(error);
    public bool TrySetCanceled() => _ready.TrySetCanceled();
}

/// <summary>单个 <c>NSFilePromiseReceiver</c> 在一次放下批次中的槽位与生命周期状态。</summary>
internal sealed class MacFilePromiseReceiverEntry
{
    readonly object _gate = new();
    readonly MacVirtualFileSlot[] _slots;
    readonly bool[] _claimed;
    int _completed;
    int _copiedToHeap;
    IntPtr _nativeReceiver;

    public MacFilePromiseReceiverEntry(
        MacFilePromiseBatch batch,
        int index,
        IReadOnlyList<MacPromisedFileDescriptor> descriptors,
        IntPtr nativeReceiver = default)
    {
        Batch = batch ?? throw new ArgumentNullException(nameof(batch));
        Index = index;
        _nativeReceiver = nativeReceiver;
        _slots = new MacVirtualFileSlot[descriptors.Count];
        _claimed = new bool[descriptors.Count];
        for (int i = 0; i < descriptors.Count; i++)
            _slots[i] = new MacVirtualFileSlot(descriptors[i]);
    }

    public MacFilePromiseBatch Batch { get; }
    public int Index { get; }
    public IReadOnlyList<MacVirtualFileSlot> Slots => _slots;
    public IntPtr NativeReceiver => Volatile.Read(ref _nativeReceiver);
    public bool WasCopiedToHeap => Volatile.Read(ref _copiedToHeap) != 0;

    public void MarkCopiedToHeap() => Volatile.Write(ref _copiedToHeap, 1);

    /// <summary>原子取出原生 receiver 指针用于释放（确保只释放一次）。</summary>
    public IntPtr TakeNativeReceiver() => Interlocked.Exchange(ref _nativeReceiver, IntPtr.Zero);

    /// <summary>在后台队列收到一个兑现文件或错误时调用。</summary>
    public void OnFileDelivered(string? deliveredPath, string? errorMessage)
    {
        MacVirtualFileSlot? slot = ClaimSlot(deliveredPath);
        if (slot is null) return;

        if (!string.IsNullOrEmpty(errorMessage))
        {
            slot.TrySetException(new IOException($"Failed to receive promised file '{slot.Descriptor.Name}': {errorMessage}"));
        }
        else if (string.IsNullOrWhiteSpace(deliveredPath))
        {
            slot.TrySetException(new IOException($"Promised file '{slot.Descriptor.Name}' completed without a file path."));
        }
        else
        {
            var staging = Batch.StagingDirectory;
            if (staging is null)
            {
                slot.TrySetException(new IOException("File promise staging directory is unavailable."));
            }
            else
            {
                try
                {
                    var captured = staging.CaptureDeliveredFile(deliveredPath!);
                    slot.TrySetCaptured(captured);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    slot.TrySetException(e is IOException ? e : new IOException($"Failed to open promised file '{slot.Descriptor.Name}'.", e));
                }
            }
        }

        // Another callback can have claimed its slot while still opening the file.
        // Keep staging alive until every callback has published its result.
        for (int i = 0; i < _slots.Length; i++)
            if (!_slots[i].IsCompleted) return;
        Complete();
    }

    /// <summary>原生 block 销毁、超时或启动失败时结束该 receiver，将所有尚未兑现的槽位标记失败。</summary>
    public void Complete(Exception? failureForRemaining = null)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0) return;
        var error = failureForRemaining ?? new IOException("The drag source did not deliver the promised file.");
        for (int i = 0; i < _slots.Length; i++)
        {
            if (!_slots[i].IsCompleted)
                _slots[i].TrySetException(error);
        }
        Batch.OnReceiverFinished();
    }

    internal void CancelAll()
    {
        Interlocked.Exchange(ref _completed, 1);
        for (int i = 0; i < _slots.Length; i++)
            _slots[i].TrySetCanceled();
    }

    MacVirtualFileSlot? ClaimSlot(string? deliveredPath)
    {
        string? deliveredName = string.IsNullOrEmpty(deliveredPath) ? null : Path.GetFileName(deliveredPath);
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(deliveredName))
            {
                for (int i = 0; i < _slots.Length; i++)
                {
                    if (!_claimed[i] && string.Equals(_slots[i].Descriptor.Name, deliveredName, StringComparison.OrdinalIgnoreCase))
                    {
                        _claimed[i] = true;
                        return _slots[i];
                    }
                }
            }

            for (int i = 0; i < _slots.Length; i++)
            {
                if (!_claimed[i])
                {
                    _claimed[i] = true;
                    return _slots[i];
                }
            }
            return null;
        }
    }

}

/// <summary>
/// 一次放下操作中全部 <c>NSFilePromiseReceiver</c> 的异步协调器与临时目录拥有者。
/// 预览阶段绝不创建此对象；放下被拒绝时直接 <see cref="Abort"/>，不创建临时目录。
/// </summary>
internal sealed class MacFilePromiseBatch
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    readonly List<MacFilePromiseReceiverEntry> _receivers = new();
    readonly List<VirtualStorageFile> _virtualFiles = new();
    int _remainingReceivers;
    int _state; // 0 = pending, 1 = started, 2 = finished/aborted
    Timer? _timeoutTimer;
    MacPromiseStagingDirectory? _staging;

    public IReadOnlyList<MacFilePromiseReceiverEntry> Receivers => _receivers;
    public IReadOnlyList<VirtualStorageFile> VirtualFiles => _virtualFiles;
    public MacPromiseStagingDirectory? StagingDirectory => Volatile.Read(ref _staging);

    /// <summary>创建仅用于拖动预览（DragEnter/DragOver）的只读占位虚拟文件；读取内容时明确失败，绝不触发兑现。</summary>
    public static VirtualStorageFile CreatePreviewFile(MacPromisedFileDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return new VirtualStorageFile(
            descriptor.Name,
            static () => Task.FromException<Stream>(new InvalidOperationException("Promised file content is not available during drag preview.")),
            size: -1,
            contentType: descriptor.ContentType);
    }

    public MacFilePromiseReceiverEntry AddReceiver(IReadOnlyList<MacPromisedFileDescriptor> descriptors, IntPtr nativeReceiver = default)
    {
        var entry = new MacFilePromiseReceiverEntry(this, _receivers.Count, descriptors, nativeReceiver);
        _receivers.Add(entry);
        foreach (var slot in entry.Slots)
            _virtualFiles.Add(slot.File);
        return entry;
    }

    /// <summary>放下被目标拒绝或发生异常时中止批次：不创建临时目录，取消全部槽位并释放原生 receiver。</summary>
    public void Abort(Action<IntPtr>? releaseNativeReceiver = null)
    {
        if (Interlocked.Exchange(ref _state, 2) == 2) return;
        DisposeTimer();
        foreach (var receiver in _receivers)
        {
            receiver.CancelAll();
            ReleaseNative(receiver, releaseNativeReceiver);
        }
        Interlocked.Exchange(ref _staging, null)?.TryDeleteDirectory();
    }

    /// <summary>放下被接受后启动异步接收：创建暂存目录、配置超时并逐个启动 receiver（不阻塞调用线程）。</summary>
    public void Start(
        Action<MacFilePromiseReceiverEntry, string> startReceiver,
        Action<IntPtr>? releaseNativeReceiver = null,
        string? stagingBaseRoot = null,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(startReceiver);
        if (Interlocked.CompareExchange(ref _state, 1, 0) != 0) return;
        if (_receivers.Count == 0)
        {
            Volatile.Write(ref _state, 2);
            return;
        }

        MacPromiseStagingDirectory staging;
        try
        {
            staging = MacPromiseStagingDirectory.Create(stagingBaseRoot);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            FailAll(new IOException("Failed to create temporary staging directory for promised files.", e), releaseNativeReceiver);
            return;
        }

        Volatile.Write(ref _staging, staging);
        Volatile.Write(ref _remainingReceivers, _receivers.Count);

        var effectiveTimeout = timeout ?? DefaultTimeout;
        if (effectiveTimeout > TimeSpan.Zero && effectiveTimeout != Timeout.InfiniteTimeSpan)
        {
            _timeoutTimer = new Timer(
                static state => ((MacFilePromiseBatch)state!).OnTimeout(),
                this,
                effectiveTimeout,
                Timeout.InfiniteTimeSpan);
        }

        foreach (var receiver in _receivers)
        {
            try
            {
                startReceiver(receiver, staging.DirectoryPath);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                ReleaseNative(receiver, releaseNativeReceiver);
                receiver.Complete(new IOException("Failed to start receiving promised file.", e));
            }
        }
    }

    public void FailAll(Exception error, Action<IntPtr>? releaseNativeReceiver = null)
    {
        if (Interlocked.Exchange(ref _state, 2) == 2) return;
        DisposeTimer();
        foreach (var receiver in _receivers)
        {
            ReleaseNative(receiver, releaseNativeReceiver);
            receiver.Complete(error);
        }
        Interlocked.Exchange(ref _staging, null)?.TryDeleteDirectory();
    }

    internal void OnReceiverFinished()
    {
        if (Interlocked.Decrement(ref _remainingReceivers) <= 0)
            FinishCleanup();
    }

    void OnTimeout()
    {
        var timeoutError = new TimeoutException("Timed out waiting for the drag source to deliver the promised file.");
        foreach (var receiver in _receivers)
            receiver.Complete(timeoutError);
        FinishCleanup();
    }

    void FinishCleanup()
    {
        Volatile.Write(ref _state, 2);
        DisposeTimer();
        Interlocked.Exchange(ref _staging, null)?.TryDeleteDirectory();
    }

    void DisposeTimer() => Interlocked.Exchange(ref _timeoutTimer, null)?.Dispose();

    static void ReleaseNative(MacFilePromiseReceiverEntry entry, Action<IntPtr>? releaseNativeReceiver)
    {
        if (releaseNativeReceiver is null) return;
        var ptr = entry.TakeNativeReceiver();
        if (ptr != IntPtr.Zero) releaseNativeReceiver(ptr);
    }
}
