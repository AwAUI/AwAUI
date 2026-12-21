using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;

namespace AwAUI.Media;

/// <summary>媒体来源类型。</summary>
public enum MediaSourceKind
{
    Uri,
    File,
    Stream,
    DataSource,
}

/// <summary>
/// 跨平台媒体播放来源描述（支持网络 URI / 本地文件 / 内存或嵌入资源流，design/32 §2.1）。
/// 对外部输入执行长度与路径基础校验，避免非法 URI 或过长输入进入原生层。
/// </summary>
public sealed class MediaSource : IEquatable<MediaSource>
{
    /// <summary>URI 字符串允许的最大字符长度（64 KB，对齐 WebView 不可信输入边界）。</summary>
    public const int MaxUriLength = 64 * 1024;

    static readonly IReadOnlyDictionary<string, string> s_emptyHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    MediaSource(
        MediaSourceKind kind,
        Uri? uri,
        string? filePath,
        Stream? stream,
        IMediaDataSource? dataSource,
        bool ownsDataSource,
        string? mimeType,
        string? displayName,
        IReadOnlyDictionary<string, string> headers)
    {
        Kind = kind;
        Uri = uri;
        FilePath = filePath;
        Stream = stream;
        DataSource = dataSource;
        OwnsDataSource = ownsDataSource;
        MimeType = mimeType;
        DisplayName = displayName;
        Headers = headers;
    }

    public MediaSourceKind Kind { get; }
    public Uri? Uri { get; }
    public string? FilePath { get; }
    public Stream? Stream { get; }
    public IMediaDataSource? DataSource { get; }
    public bool OwnsDataSource { get; }
    public string? MimeType { get; }
    public string? DisplayName { get; }
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>从网络或本地绝对 URI（<c>http</c> / <c>https</c> / <c>file</c> / <c>rtsp</c> 等）构造媒体源。</summary>
    public static MediaSource FromUri(Uri uri, IReadOnlyDictionary<string, string>? headers = null)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (!uri.IsAbsoluteUri)
            throw new ArgumentException("MediaSource URI must be an absolute URI.", nameof(uri));
        string raw = uri.AbsoluteUri;
        if (raw.Length > MaxUriLength)
            throw new ArgumentException($"MediaSource URI exceeds maximum length ({MaxUriLength}).", nameof(uri));

        var copiedHeaders = CopyHeaders(headers);
        string? filePath = uri.IsFile ? uri.LocalPath : null;
        return new MediaSource(MediaSourceKind.Uri, uri, filePath, null, null, false, null, null, copiedHeaders);
    }

    /// <summary>从字符串构造绝对 URI 媒体源；若传入本地文件路径则自动转交 <see cref="FromFile"/>。</summary>
    public static MediaSource FromUriString(string uriOrPath, IReadOnlyDictionary<string, string>? headers = null)
    {
        if (string.IsNullOrWhiteSpace(uriOrPath))
            throw new ArgumentException("Media source URI or path cannot be empty.", nameof(uriOrPath));
        if (uriOrPath.Length > MaxUriLength)
            throw new ArgumentException($"MediaSource string exceeds maximum length ({MaxUriLength}).", nameof(uriOrPath));

        if ((uriOrPath.IndexOf("://", StringComparison.Ordinal) > 0
             || uriOrPath.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            && Uri.TryCreate(uriOrPath, UriKind.Absolute, out var parsed)
            && parsed.Scheme.Length > 1)
        {
            return FromUri(parsed, headers);
        }
        return FromFile(uriOrPath);
    }

    /// <summary>从本地文件系统路径构造媒体源。</summary>
    public static MediaSource FromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Media file path cannot be empty.", nameof(filePath));
        string fullPath = Path.GetFullPath(filePath);
        var fileUri = new Uri(fullPath);
        return new MediaSource(MediaSourceKind.File, fileUri, fullPath, null, null, false, null, Path.GetFileName(fullPath), s_emptyHeaders);
    }

    /// <summary>从任意可读流构造媒体源（例如嵌入程序集资源或内存音频流）。</summary>
    public static MediaSource FromStream(Stream stream, string mimeType, string? displayName = null)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        if (!stream.CanRead) throw new ArgumentException("Media stream must be readable.", nameof(stream));
        if (string.IsNullOrWhiteSpace(mimeType))
            throw new ArgumentException("MIME type cannot be empty for stream media sources.", nameof(mimeType));
        return new MediaSource(MediaSourceKind.Stream, null, null, stream, null, false, mimeType.Trim(), displayName, s_emptyHeaders);
    }

    /// <summary>
    /// 从自定义渐进/随机访问数据源构造媒体源（无需落盘即可边下载/边解密边播放，Issue #143）。
    /// 当 <paramref name="ownsDataSource"/> 为 <c>true</c> 时，播放器切换源或释放时将自动释放 <paramref name="dataSource"/>。
    /// </summary>
    public static MediaSource FromDataSource(IMediaDataSource dataSource, string? displayName = null, bool ownsDataSource = false)
    {
        if (dataSource is null) throw new ArgumentNullException(nameof(dataSource));
        string? mime = dataSource.MimeType;
        if (string.IsNullOrWhiteSpace(mime))
            throw new ArgumentException("MIME type cannot be empty for custom data source media.", nameof(dataSource));
        if (mime.IndexOf('\r') >= 0 || mime.IndexOf('\n') >= 0)
            throw new ArgumentException("MIME type cannot contain CR or LF characters.", nameof(dataSource));
        if (dataSource.Length is < 0)
            throw new ArgumentOutOfRangeException(nameof(dataSource), "Data source length cannot be negative.");
        return new MediaSource(
            MediaSourceKind.DataSource,
            null,
            null,
            null,
            dataSource,
            ownsDataSource,
            mime.Trim(),
            displayName,
            s_emptyHeaders);
    }

    /// <summary>
    /// 将 <see cref="MediaSourceKind.Uri"/>、<see cref="MediaSourceKind.File"/> 或 <see cref="MediaSourceKind.Stream"/>
    /// 规范化为原生引擎可直接打开的 URI 字符串。
    /// 对于 <see cref="MediaSourceKind.Stream"/>，将内容安全落盘至受控临时文件并返回其 <c>file://</c> URI（调用方负责在释放时删除 <paramref name="tempFilePath"/>）。
    /// 对于 <see cref="MediaSourceKind.DataSource"/>，应使用 <see cref="MediaDataSourceSession"/> 以渐进式桥接打开，不可调用本方法落盘。
    /// </summary>
    public string MaterializeToUriString(out string? tempFilePath)
    {
        tempFilePath = null;
        if (Kind == MediaSourceKind.Uri || Kind == MediaSourceKind.File)
            return Uri!.AbsoluteUri;
        if (Kind == MediaSourceKind.DataSource)
            throw new InvalidOperationException("MediaSourceKind.DataSource must be opened via MediaDataSourceSession without materializing to disk.");

        string ext = GuessExtensionFromMimeType(MimeType);
        string dir = Path.Combine(Path.GetTempPath(), "awaui-media");
        Directory.CreateDirectory(dir);
        string temp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ext);

        try
        {
            if (Stream!.CanSeek) Stream.Position = 0;
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536, FileOptions.SequentialScan))
            {
                byte[] buf = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    int read;
                    while ((read = Stream.Read(buf, 0, buf.Length)) > 0)
                        fs.Write(buf, 0, read);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buf);
                }
            }
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
        tempFilePath = temp;
        return new Uri(temp).AbsoluteUri;
    }

    /// <summary>根据常见音视频 MIME 类型推断临时文件扩展名（方便原生解复用器识别容器格式）。</summary>
    public static string GuessExtensionFromMimeType(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType)) return ".bin";
        string m = mimeType!.Trim().ToLowerInvariant();
        int semi = m.IndexOf(';');
        if (semi >= 0) m = m.Substring(0, semi).Trim();
        return m switch
        {
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            "video/quicktime" => ".mov",
            "video/x-matroska" => ".mkv",
            "video/ogg" => ".ogv",
            "application/x-mpegurl" or "application/vnd.apple.mpegurl" => ".m3u8",
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/mp4" or "audio/aac" or "audio/x-m4a" => ".m4a",
            "audio/wav" or "audio/x-wav" or "audio/wave" => ".wav",
            "audio/ogg" or "audio/opus" => ".ogg",
            "audio/flac" => ".flac",
            "audio/webm" => ".weba",
            _ => ".bin",
        };
    }

    static IReadOnlyDictionary<string, string> CopyHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0) return s_emptyHeaders;
        var dict = new Dictionary<string, string>(headers.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in headers)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            dict[kv.Key.Trim()] = kv.Value ?? string.Empty;
        }
        return dict;
    }

    public bool Equals(MediaSource? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || Kind != other.Kind) return false;
        if (Kind == MediaSourceKind.Stream) return ReferenceEquals(Stream, other.Stream);
        if (Kind == MediaSourceKind.DataSource) return ReferenceEquals(DataSource, other.DataSource);
        if (!Equals(Uri, other.Uri)) return false;
        if (Headers.Count != other.Headers.Count) return false;
        foreach (var kv in Headers)
        {
            if (!other.Headers.TryGetValue(kv.Key, out var v) || !string.Equals(kv.Value, v, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as MediaSource);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = (int)Kind * 397;
            if (Kind == MediaSourceKind.Stream && Stream is not null) return h ^ Stream.GetHashCode();
            if (Kind == MediaSourceKind.DataSource && DataSource is not null) return h ^ DataSource.GetHashCode();
            if (Uri is not null) return h ^ Uri.GetHashCode();
            return h;
        }
    }

    public override string ToString() => Kind switch
    {
        MediaSourceKind.File => FilePath ?? Uri?.AbsoluteUri ?? string.Empty,
        MediaSourceKind.Uri => Uri?.AbsoluteUri ?? string.Empty,
        MediaSourceKind.Stream => $"stream:{MimeType}({DisplayName ?? "unnamed"})",
        MediaSourceKind.DataSource => $"datasource:{MimeType}({DisplayName ?? "unnamed"})",
        _ => string.Empty,
    };
}
