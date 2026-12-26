using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.WebView;

/// <summary>自定义协议/资源拦截请求（design/31 §3.7）。</summary>
public sealed class WebResourceRequest
{
    /// <summary>不可信输入上限：单条请求 URI 最大长度（design/31 §6）。</summary>
    public const int MaxUriLength = 64 * 1024;

    static readonly IReadOnlyDictionary<string, string> EmptyHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> EmptyHeaderValues = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _headerValues;

    public WebResourceRequest(
        Uri uri,
        string method = "GET",
        IReadOnlyDictionary<string, string>? headers = null,
        bool isMainFrame = false)
        : this(uri, method, (IEnumerable<KeyValuePair<string, string>>?)headers, isMainFrame, content: null, contentLength: null)
    {
    }

    public WebResourceRequest(
        Uri uri,
        string method,
        IEnumerable<KeyValuePair<string, string>>? headers,
        bool isMainFrame = false,
        Stream? content = null,
        long? contentLength = null)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (!uri.IsAbsoluteUri)
            throw new ArgumentException("Request URI must be an absolute URI.", nameof(uri));
        if (uri.OriginalString.Length > MaxUriLength)
            throw new ArgumentException($"Request URI exceeds maximum allowed length of {MaxUriLength} characters.", nameof(uri));
        if (contentLength is < 0)
            throw new ArgumentOutOfRangeException(nameof(contentLength), "Content length cannot be negative.");

        Uri = uri;
        Method = string.IsNullOrWhiteSpace(method) ? "GET" : method;
        NormalizeHeaders(headers, out var normalized, out var multiValues);
        Headers = normalized;
        _headerValues = multiValues;
        IsMainFrame = isMainFrame;
        Content = content;
        ContentLength = contentLength;
    }

    static void NormalizeHeaders(
        IEnumerable<KeyValuePair<string, string>>? headers,
        out IReadOnlyDictionary<string, string> singleMap,
        out IReadOnlyDictionary<string, IReadOnlyList<string>> multiMap)
    {
        if (headers is null)
        {
            singleMap = EmptyHeaders;
            multiMap = EmptyHeaderValues;
            return;
        }

        Dictionary<string, List<string>>? grouped = null;
        foreach (var kv in headers)
        {
            if (string.IsNullOrEmpty(kv.Key)) continue;
            grouped ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (!grouped.TryGetValue(kv.Key, out var list))
            {
                list = new List<string>(1);
                grouped[kv.Key] = list;
            }
            list.Add(kv.Value ?? string.Empty);
        }

        if (grouped is null || grouped.Count == 0)
        {
            singleMap = EmptyHeaders;
            multiMap = EmptyHeaderValues;
            return;
        }

        var singles = new Dictionary<string, string>(grouped.Count, StringComparer.OrdinalIgnoreCase);
        var multis = new Dictionary<string, IReadOnlyList<string>>(grouped.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in grouped)
        {
            var list = kv.Value;
            multis[kv.Key] = Array.AsReadOnly(list.ToArray());
            if (list.Count == 1)
            {
                singles[kv.Key] = list[0];
            }
            else
            {
                string joined = list[0];
                for (int i = 1; i < list.Count; i++)
                    joined = joined.Length > 0 ? string.Concat(joined, ", ", list[i]) : list[i];
                singles[kv.Key] = joined;
            }
        }
        singleMap = singles;
        multiMap = multis;
    }

    public Uri Uri { get; }
    public string Method { get; }
    public IReadOnlyDictionary<string, string> Headers { get; }
    public bool IsMainFrame { get; }

    /// <summary>
    /// 请求正文流：<see langword="null"/> 表示当前平台后端无法提供请求正文，
    /// <see cref="Stream.Null"/> 表示已知请求无正文。
    /// </summary>
    public Stream? Content { get; }

    /// <summary>请求正文长度（字节）；长度未知或后端无法提供正文时为 <see langword="null"/>。</summary>
    public long? ContentLength { get; }

    /// <summary>
    /// 按大小写不敏感的名称返回全部同名请求头值（保留原始顺序，不按逗号拆分）。
    /// 不存在时返回空列表。
    /// </summary>
    public IReadOnlyList<string> GetHeaderValues(string name)
    {
        if (string.IsNullOrEmpty(name)) return Array.Empty<string>();
        return _headerValues.TryGetValue(name, out var values) ? values : Array.Empty<string>();
    }
}

/// <summary>自定义协议/资源拦截响应。</summary>
public sealed class WebResourceResponse : IDisposable
{
    readonly WebResourceHeaderDictionary _headers = new();
    int _disposed;

    public WebResourceResponse(Stream content, string contentType = "application/octet-stream", int statusCode = 200, string reasonPhrase = "OK")
        : this(content, contentType, statusCode, reasonPhrase, contentLength: null)
    {
    }

    WebResourceResponse(Stream content, string contentType, int statusCode, string reasonPhrase, long? contentLength)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
        ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
        StatusCode = statusCode;
        ReasonPhrase = string.IsNullOrWhiteSpace(reasonPhrase) ? "OK" : reasonPhrase;
        ContentLength = contentLength;
    }

    public int StatusCode { get; }
    public string ReasonPhrase { get; }
    public string ContentType { get; }

    /// <summary>
    /// 已知响应体字节长度；非 <see langword="null"/> 时后端须严格从 <see cref="Content"/> 当前位置读取恰好该字节数，
    /// 提前 EOF 视为读取失败。
    /// </summary>
    public long? ContentLength { get; }

    /// <summary>
    /// 响应头集合（大小写不敏感）。通过索引器写入 <c>Headers[name] = value</c> 会替换该名称的全部已有值；
    /// 如需发送多条同名响应头（如多个 <c>Set-Cookie</c>），请调用 <see cref="AppendHeader"/>。
    /// </summary>
    public IDictionary<string, string> Headers => _headers;
    public Stream Content { get; }

    /// <summary>追加一条响应头（保留已有的同名头，例如多个 <c>Set-Cookie</c>）。</summary>
    public void AppendHeader(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Header name cannot be null or whitespace.", nameof(name));
        _headers.Append(name, value ?? string.Empty);
    }

    /// <summary>按大小写不敏感的名称返回全部同名响应头值（保留追加顺序，不按逗号拆分）。</summary>
    public IReadOnlyList<string> GetHeaderValues(string name) => _headers.GetValues(name);

    /// <summary>全部响应头条目快照（保留同名多值与顺序，供各平台后端输出）。</summary>
    internal IReadOnlyList<KeyValuePair<string, string>> GetAllHeaderEntries() => _headers.Entries;

    public static WebResourceResponse FromText(string text, string contentType = "text/plain; charset=utf-8", int statusCode = 200) =>
        FromBytes(Encoding.UTF8.GetBytes(text ?? string.Empty), contentType, statusCode);

    /// <summary>
    /// 以字节数组构造响应。底层 MemoryStream 只读但公开缓冲（<c>publiclyVisible: true</c>），
    /// 平台后端可经 <see cref="MemoryStream.TryGetBuffer"/> 直接按块转发而无需再拷贝一份。
    /// </summary>
    public static WebResourceResponse FromBytes(byte[] bytes, string contentType = "application/octet-stream", int statusCode = 200)
    {
        bytes ??= Array.Empty<byte>();
        return new(new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true), contentType, statusCode, "OK", bytes.Length);
    }

    /// <summary>
    /// 以有限长度流构造响应。后端严格从 <paramref name="content"/> 当前位置读取恰好 <paramref name="contentLength"/> 字节，
    /// 提前到达流末尾视为读取失败，并在完成、失败或取消时可靠释放 <paramref name="content"/> 一次。
    /// </summary>
    public static WebResourceResponse FromStream(
        Stream content,
        long contentLength,
        string contentType = "application/octet-stream",
        int statusCode = 200,
        string reasonPhrase = "OK")
    {
        if (content is null) throw new ArgumentNullException(nameof(content));
        if (!content.CanRead) throw new ArgumentException("Response content stream must be readable.", nameof(content));
        if (contentLength < 0) throw new ArgumentOutOfRangeException(nameof(contentLength), "Content length cannot be negative.");
        return new(content, contentType, statusCode, reasonPhrase, contentLength);
    }

    public static WebResourceResponse NotFound(string message = "Not Found") =>
        FromText(message, "text/plain; charset=utf-8", 404);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            Content.Dispose();
    }
}

/// <summary>
/// 支持同名多值追加（<see cref="Append"/>）同时维持 <see cref="IDictionary{TKey, TValue}"/> 替换语义的响应头集合。
/// </summary>
internal sealed class WebResourceHeaderDictionary : IDictionary<string, string>
{
    readonly List<KeyValuePair<string, string>> _entries = new();

    public IReadOnlyList<KeyValuePair<string, string>> Entries => _entries;

    public void Append(string name, string value) => _entries.Add(new KeyValuePair<string, string>(name, value));

    public IReadOnlyList<string> GetValues(string name)
    {
        if (string.IsNullOrEmpty(name) || _entries.Count == 0) return Array.Empty<string>();
        List<string>? matched = null;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].Key, name, StringComparison.OrdinalIgnoreCase))
            {
                matched ??= new List<string>(1);
                matched.Add(_entries[i].Value);
            }
        }
        return matched is null ? Array.Empty<string>() : Array.AsReadOnly(matched.ToArray());
    }

    public string this[string key]
    {
        get
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            if (TryGetValue(key, out var value)) return value;
            throw new KeyNotFoundException($"Header '{key}' was not found.");
        }
        set
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            string normalized = value ?? string.Empty;
            int firstIndex = -1;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    if (firstIndex < 0)
                    {
                        firstIndex = i;
                        _entries[i] = new KeyValuePair<string, string>(key, normalized);
                    }
                    else
                    {
                        _entries.RemoveAt(i);
                        i--;
                    }
                }
            }
            if (firstIndex < 0)
                _entries.Add(new KeyValuePair<string, string>(key, normalized));
        }
    }

    public ICollection<string> Keys
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keys = new List<string>();
            for (int i = 0; i < _entries.Count; i++)
            {
                if (seen.Add(_entries[i].Key)) keys.Add(_entries[i].Key);
            }
            return keys;
        }
    }

    public ICollection<string> Values
    {
        get
        {
            var keys = Keys;
            var values = new List<string>(keys.Count);
            foreach (var k in keys) values.Add(this[k]);
            return values;
        }
    }

    public int Count
    {
        get
        {
            if (_entries.Count <= 1) return _entries.Count;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _entries.Count; i++) seen.Add(_entries[i].Key);
            return seen.Count;
        }
    }

    public bool IsReadOnly => false;

    public void Add(string key, string value)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        if (ContainsKey(key)) throw new ArgumentException($"Header '{key}' already exists.", nameof(key));
        _entries.Add(new KeyValuePair<string, string>(key, value ?? string.Empty));
    }

    public void Add(KeyValuePair<string, string> item) => Add(item.Key, item.Value);

    public void Clear() => _entries.Clear();

    public bool Contains(KeyValuePair<string, string> item) =>
        item.Key is not null && TryGetValue(item.Key, out var value) && string.Equals(value, item.Value, StringComparison.Ordinal);

    public bool ContainsKey(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        for (int i = 0; i < _entries.Count; i++)
        {
            if (string.Equals(_entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public void CopyTo(KeyValuePair<string, string>[] array, int arrayIndex)
    {
        if (array is null) throw new ArgumentNullException(nameof(array));
        int idx = arrayIndex;
        foreach (var kv in this) array[idx++] = kv;
    }

    public bool Remove(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        bool removed = false;
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_entries[i].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                _entries.RemoveAt(i);
                removed = true;
            }
        }
        return removed;
    }

    public bool Remove(KeyValuePair<string, string> item) =>
        Contains(item) && Remove(item.Key);

    public bool TryGetValue(string key, out string value)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        bool found = false;
        string acc = string.Empty;
        for (int i = 0; i < _entries.Count; i++)
        {
            if (!string.Equals(_entries[i].Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            if (!found)
            {
                found = true;
                acc = _entries[i].Value;
            }
            else
            {
                acc = acc.Length > 0 ? string.Concat(acc, ", ", _entries[i].Value) : _entries[i].Value;
            }
        }
        value = found ? acc : null!;
        return found;
    }

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinct = new List<KeyValuePair<string, string>>();
        for (int i = 0; i < _entries.Count; i++)
        {
            string k = _entries[i].Key;
            if (seen.Add(k))
                distinct.Add(new KeyValuePair<string, string>(k, this[k]));
        }
        return distinct.GetEnumerator();
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// 受限响应流包装：严格从底层流当前位置读取恰好 <see cref="TotalLength"/> 字节，提前 EOF 抛出 <see cref="EndOfStreamException"/>，
/// 并在释放时确保底层 <see cref="WebResourceResponse"/> 仅释放一次。
/// </summary>
internal sealed class BoundedResponseStream : Stream
{
    readonly WebResourceResponse _response;
    readonly Stream _inner;
    long _remaining;
    long _position;

    public BoundedResponseStream(WebResourceResponse response, long contentLength)
    {
        _response = response ?? throw new ArgumentNullException(nameof(response));
        _inner = response.Content;
        if (contentLength < 0) throw new ArgumentOutOfRangeException(nameof(contentLength));
        TotalLength = contentLength;
        _remaining = contentLength;
    }

    public long TotalLength { get; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => TotalLength;
    public override long Position { get => _position; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (buffer is null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
        if (_remaining == 0 || count == 0) return 0;
        int toRead = (int)Math.Min(count, _remaining);
        int n = _inner.Read(buffer, offset, toRead);
        if (n <= 0)
            throw new EndOfStreamException($"Response stream ended prematurely after {_position} of {TotalLength} bytes.");
        _remaining -= n;
        _position += n;
        return n;
    }

    public override int Read(Span<byte> buffer)
    {
        if (_remaining == 0 || buffer.Length == 0) return 0;
        int toRead = (int)Math.Min(buffer.Length, _remaining);
        int n = _inner.Read(buffer.Slice(0, toRead));
        if (n <= 0)
            throw new EndOfStreamException($"Response stream ended prematurely after {_position} of {TotalLength} bytes.");
        _remaining -= n;
        _position += n;
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_remaining == 0 || buffer.Length == 0) return 0;
        int toRead = (int)Math.Min(buffer.Length, _remaining);
        int n = await _inner.ReadAsync(buffer.Slice(0, toRead), cancellationToken).ConfigureAwait(false);
        if (n <= 0)
            throw new EndOfStreamException($"Response stream ended prematurely after {_position} of {TotalLength} bytes.");
        _remaining -= n;
        _position += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _response.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>跨后端共享的响应流有界读取与响应头校验辅助。</summary>
internal static class WebResourceContentHelper
{
    public static bool IsHeaderSafe(string value) => value.IndexOfAny(['\r', '\n', '\0']) < 0;

    /// <summary>
    /// 同步读取响应体：若 <see cref="WebResourceResponse.ContentLength"/> 非空，则严格从当前位置读取恰好该字节数，
    /// 提前 EOF 抛出 <see cref="EndOfStreamException"/>。
    /// </summary>
    public static ArraySegment<byte> ReadBody(WebResourceResponse response)
    {
        var content = response.Content;
        if (response.ContentLength is long expected)
            return ReadExact(content, expected);
        return ReadToEnd(content);
    }

    /// <summary>从 <paramref name="content"/> 当前位置严格读取恰好 <paramref name="expectedLength"/> 字节。</summary>
    public static ArraySegment<byte> ReadExact(Stream content, long expectedLength)
    {
        if (expectedLength < 0) throw new ArgumentOutOfRangeException(nameof(expectedLength));
        if (expectedLength > int.MaxValue) throw new IOException("Web resource is too large.");
        int len = (int)expectedLength;
        if (len == 0) return ArraySegment<byte>.Empty;

        if (content is MemoryStream memory && memory.TryGetBuffer(out var visible))
        {
            long pos = memory.Position;
            if (pos < 0 || pos > visible.Count || visible.Count - pos < len)
                throw new EndOfStreamException($"Response stream ended prematurely before reading {len} bytes.");
            memory.Position = pos + len;
            return visible.Slice((int)pos, len);
        }

        var buffer = new byte[len];
        int total = 0;
        while (total < len)
        {
            int n = content.Read(buffer, total, len - total);
            if (n <= 0)
                throw new EndOfStreamException($"Response stream ended prematurely after {total} of {len} bytes.");
            total += n;
        }
        return new ArraySegment<byte>(buffer, 0, len);
    }

    /// <summary>读取底层流剩余全部字节（用于未指定 <see cref="WebResourceResponse.ContentLength"/> 的响应）。</summary>
    public static ArraySegment<byte> ReadToEnd(Stream content)
    {
        if (content is MemoryStream memory && memory.TryGetBuffer(out var visible))
        {
            int start = (int)Math.Min(memory.Position, visible.Count);
            return visible.Slice(start);
        }
        long remaining = content.CanSeek ? Math.Max(0, content.Length - content.Position) : -1;
        if (remaining > int.MaxValue) throw new IOException("Web resource is too large.");
        using var copy = remaining >= 0 ? new MemoryStream((int)remaining) : new MemoryStream();
        content.CopyTo(copy);
        return new ArraySegment<byte>(copy.GetBuffer(), 0, (int)copy.Length);
    }

    /// <summary>
    /// 供原生接口只接受键值字典的后端（如 Apple <c>NSHTTPURLResponse</c>、Android <c>WebResourceResponse</c>）使用：
    /// 保留同名多值头（以 <c>", "</c> 折叠而非覆盖），同时过滤不安全的 CR/LF/NUL 字符与重复的 <c>Content-Type</c>。
    /// </summary>
    public static Dictionary<string, string> FoldSafeResponseHeaders(IReadOnlyList<KeyValuePair<string, string>> entries, bool skipContentType = true)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < entries.Count; i++)
        {
            string name = entries[i].Key;
            string value = entries[i].Value;
            if (name.Length == 0 || name.IndexOf(':') >= 0 || !IsHeaderSafe(name) || !IsHeaderSafe(value))
                continue;
            if (skipContentType && name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                continue;
            result[name] = result.TryGetValue(name, out var existing) && existing.Length > 0
                ? string.Concat(existing, ", ", value)
                : value;
        }
        return result;
    }

    /// <summary>尝试从请求头中解析非负 <c>Content-Length</c>。</summary>
    public static long? TryParseContentLength(IReadOnlyList<KeyValuePair<string, string>>? headers)
    {
        if (headers is null) return null;
        for (int i = 0; i < headers.Count; i++)
        {
            if (headers[i].Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(headers[i].Value.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long len)
                && len >= 0)
            {
                return len;
            }
        }
        return null;
    }
}

/// <summary>
/// 自定义协议/虚拟站点资源处理器抽象基类。
/// <see cref="HandleAsync"/> 可能在任意线程上调用（Android 为 Chromium IO 线程，macOS 为线程池），实现须线程安全且不得依赖 UI 线程。
/// </summary>
public abstract class WebResourceHandler
{
    public abstract Task<WebResourceResponse?> HandleAsync(WebResourceRequest request, CancellationToken ct);
}

/// <summary>常用 Web 资源 MIME 映射与安全相对路径解析辅助。</summary>
public static class WebResourceMimeTypes
{
    static readonly Dictionary<string, string> s_map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".map"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
        [".wasm"] = "application/wasm",
        [".txt"] = "text/plain; charset=utf-8",
        [".xml"] = "application/xml; charset=utf-8",
        [".pdf"] = "application/pdf",
    };

    public static string FromPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return "application/octet-stream";
        string ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && s_map.TryGetValue(ext, out var mime)
            ? mime
            : "application/octet-stream";
    }

    /// <summary>
    /// 从请求 URI 中提取安全的相对路径段（检查原始路径与解码后路径，拒绝空字节、反斜杠、<c>..</c> 穿越与绝对盘符）。
    /// </summary>
    public static bool TryExtractSafeRelativePath(Uri uri, string defaultDocument, out string relativePath)
    {
        relativePath = string.Empty;
        if (uri is null || !uri.IsAbsoluteUri) return false;
        string rawPath = ExtractRawPath(uri);
        string unescaped = Uri.UnescapeDataString(rawPath);
        if (unescaped.IndexOf('\0') >= 0 || unescaped.IndexOf('\\') >= 0) return false;
        // 拒绝任何形式的显式或百分号编码的 ".." 段（避免 System.Uri.AbsolutePath 静默规范化掉越界尝试）
        var rawSegments = unescaped.Split('/');
        for (int i = 0; i < rawSegments.Length; i++)
        {
            if (rawSegments[i] == "..") return false;
        }

        string raw = Uri.UnescapeDataString(uri.AbsolutePath ?? "/");
        if (raw.IndexOf('\0') >= 0 || raw.IndexOf('\\') >= 0) return false;
        string trimmed = raw.TrimStart('/');
        if (string.IsNullOrEmpty(trimmed) || raw.EndsWith("/", StringComparison.Ordinal))
            trimmed = string.IsNullOrEmpty(trimmed) ? defaultDocument : trimmed + defaultDocument;

        var segments = trimmed.Split('/');
        var clean = new List<string>(segments.Length);
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == ".." || seg.IndexOf(':') >= 0) return false;
            clean.Add(seg);
        }
        if (clean.Count == 0) return false;
        relativePath = string.Join("/", clean);
        return true;
    }

    static readonly char[] s_queryOrFragment = { '?', '#' };
    static readonly char[] s_pathSeparators = { '/', '\\' };

    static string ExtractRawPath(Uri uri)
    {
        string orig = uri.OriginalString ?? string.Empty;
        int end = orig.IndexOfAny(s_queryOrFragment);
        if (end >= 0) orig = orig.Substring(0, end);
        int schemeSep = orig.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep >= 0)
        {
            int pathStart = orig.IndexOfAny(s_pathSeparators, schemeSep + 3);
            return pathStart >= 0 ? orig.Substring(pathStart) : "/";
        }
        int colon = orig.IndexOf(':');
        return colon >= 0 ? orig.Substring(colon + 1) : orig;
    }
}

/// <summary>
/// 本地静态目录资源处理器（带严格目录逃逸与符号链接/重解析点防护，防止读取目录外文件）。
/// </summary>
public sealed class StaticFolderResourceHandler : WebResourceHandler
{
    readonly string _rootDir;
    readonly string _rootPrefix;
    readonly string _defaultDocument;

    public StaticFolderResourceHandler(string rootDirectory, string defaultDocument = "index.html")
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Root directory cannot be empty.", nameof(rootDirectory));
        string full = ResolveCanonicalRoot(Path.GetFullPath(rootDirectory));
        string sep = Path.DirectorySeparatorChar.ToString();
        _rootPrefix = full.EndsWith(sep, StringComparison.Ordinal) ? full : full + Path.DirectorySeparatorChar;
        _rootDir = full.Length > 1 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
        if (_rootDir.Length == 2 && _rootDir[1] == ':') _rootDir = _rootPrefix;
        _defaultDocument = string.IsNullOrWhiteSpace(defaultDocument) ? "index.html" : defaultDocument;
    }

    public override Task<WebResourceResponse?> HandleAsync(WebResourceRequest request, CancellationToken ct)
    {
        if (!WebResourceMimeTypes.TryExtractSafeRelativePath(request.Uri, _defaultDocument, out string rel))
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403));

        string candidate = Path.GetFullPath(Path.Combine(_rootPrefix, rel.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!candidate.StartsWith(_rootPrefix, comparison))
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403));

        if (!File.Exists(candidate))
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.NotFound());

        if (!IsPathStrictlyWithinRoot(candidate, comparison))
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403));

        try
        {
            // 后端按大块（≥64 KB）顺序读取并分块转发：关闭 FileStream 内部 4 KB 缓冲以免多一次拷贝，
            // SequentialScan 提示内核预读，Asynchronous 让 Windows 走重叠 I/O
            var stream = new FileStream(candidate, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                BufferSize = 0,
                Options = FileOptions.SequentialScan | FileOptions.Asynchronous,
            });
            return Task.FromResult<WebResourceResponse?>(new WebResourceResponse(stream, WebResourceMimeTypes.FromPath(candidate), 200));
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403));
        }
        catch (FileNotFoundException)
        {
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.NotFound());
        }
        catch (DirectoryNotFoundException)
        {
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.NotFound());
        }
    }

    static string ResolveCanonicalRoot(string fullPath)
    {
#if NET8_0_OR_GREATER
        try
        {
            var target = Directory.ResolveLinkTarget(fullPath, returnFinalTarget: true);
            if (target is not null) return Path.GetFullPath(target.FullName);
        }
        catch { }
#endif
        return fullPath;
    }

    bool IsPathStrictlyWithinRoot(string candidate, StringComparison comparison)
    {
        try
        {
            // 检查目标文件及所有中间目录段是否包含符号链接/NTFS 联接点逃逸
            string? current = candidate;
            while (!string.IsNullOrEmpty(current) && current!.Length >= _rootPrefix.Length)
            {
                var attrs = File.GetAttributes(current);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
#if NET8_0_OR_GREATER
                    FileSystemInfo? resolved = (attrs & FileAttributes.Directory) != 0
                        ? Directory.ResolveLinkTarget(current, returnFinalTarget: true)
                        : File.ResolveLinkTarget(current, returnFinalTarget: true);
                    if (resolved is null) return false;
                    string resolvedFull = Path.GetFullPath(resolved.FullName);
                    if (!resolvedFull.StartsWith(_rootPrefix, comparison)
                        && !string.Equals(resolvedFull, _rootDir, comparison))
                        return false;
#else
                    // netstandard2.0 无安全解析链接目标 API：保守拒绝任何符号链接/联接点
                    return false;
#endif
                }
                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, comparison)) break;
                current = parent;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>程序集内嵌资源处理器（适合将本地 HTML/JS/CSS 打包进单文件 / NativeAOT 产物）。</summary>
public sealed class EmbeddedAssemblyResourceHandler : WebResourceHandler
{
    readonly Assembly _assembly;
    readonly string _resourcePrefix;
    readonly string _defaultDocument;

    public EmbeddedAssemblyResourceHandler(Assembly assembly, string resourcePrefix, string defaultDocument = "index.html")
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        _resourcePrefix = (resourcePrefix ?? string.Empty).Trim('.');
        _defaultDocument = string.IsNullOrWhiteSpace(defaultDocument) ? "index.html" : defaultDocument;
    }

    public override Task<WebResourceResponse?> HandleAsync(WebResourceRequest request, CancellationToken ct)
    {
        if (!WebResourceMimeTypes.TryExtractSafeRelativePath(request.Uri, _defaultDocument, out string rel))
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.FromText("Forbidden", statusCode: 403));

        string dotted = rel.Replace('/', '.');
        string name = string.IsNullOrEmpty(_resourcePrefix) ? dotted : _resourcePrefix + "." + dotted;
        var stream = _assembly.GetManifestResourceStream(name);
        if (stream is null)
            return Task.FromResult<WebResourceResponse?>(WebResourceResponse.NotFound());

        return Task.FromResult<WebResourceResponse?>(new WebResourceResponse(stream, WebResourceMimeTypes.FromPath(rel), 200));
    }
}

/// <summary>
/// 统一 <c>window.awaui</c> JS ↔ C# 桥接垫片生成、安全字面量转义与 Origin 白名单校验（design/31 §3.6）。
/// </summary>
public static class WebViewBridgeProtocol
{
    /// <summary>生成在 DocumentStart 注入的极简桥接脚本。</summary>
    public static string BuildPreloadScript(string nativePostExpression)
    {
        if (string.IsNullOrWhiteSpace(nativePostExpression))
            throw new ArgumentException("Native post expression cannot be empty.", nameof(nativePostExpression));

        return "(() => {"
            + "if (window.awaui) return;"
            + "const listeners = new Set();"
            + "const dispatch = (msg) => { for (const fn of listeners) { try { fn(msg); } catch {} } };"
            + "Object.defineProperty(window, '__awaui_dispatch', { value: dispatch, configurable: false, writable: false });"
            + "window.awaui = Object.freeze({"
            + "postMessage(payload) { const s = typeof payload === 'string' ? payload : JSON.stringify(payload); " + nativePostExpression + "(s); },"
            + "addEventListener(fn) { if (typeof fn === 'function') listeners.add(fn); },"
            + "removeEventListener(fn) { listeners.delete(fn); }"
            + "});"
            + "})();";
    }

    const string DispatchCallPrefix = "window.__awaui_dispatch && window.__awaui_dispatch(";
    const string DispatchCallSuffix = ");";

    /// <summary>构造安全调用 <c>window.__awaui_dispatch(...)</c> 的 JS 片段（防止换行/引号/U+2028/U+2029 注入）。</summary>
    public static string BuildDispatchCall(string message) =>
        EncodeJsStringLiteralCore(message ?? string.Empty, DispatchCallPrefix, DispatchCallSuffix);

    /// <summary>
    /// 计算 <see cref="BuildDispatchCall"/> 编码结果所需的 UTF-16 字符数（不含 NUL 终止符），
    /// 供平台后端配合栈上缓冲或 <see cref="System.Buffers.ArrayPool{T}"/> 实现零托管分配的单向投递（#259）。
    /// </summary>
    public static int GetDispatchCallLength(string message)
    {
        string value = message ?? string.Empty;
        long extra = CountEscapeExtra(value);
        long total = (long)DispatchCallPrefix.Length + value.Length + extra + DispatchCallSuffix.Length + 2;
        if (total > int.MaxValue) throw new OutOfMemoryException("Encoded JavaScript string literal is too large.");
        return (int)total;
    }

    /// <summary>
    /// 尝试单遍将与 <see cref="BuildDispatchCall"/> 完全一致的 JS 调用片段直接写入 <paramref name="destination"/>。
    /// 若空间充足则写入并返回 <c>true</c>（<paramref name="written"/> 为写入字符数）；
    /// 若空间不足则不写入并返回 <c>false</c>（<paramref name="written"/> 为所需精确字符数，调用方可直接据此租借缓冲并调用
    /// <see cref="WriteDispatchCall(string, int, Span{char})"/>，无需再次扫描转义长度）。
    /// </summary>
    public static bool TryWriteDispatchCall(string message, Span<char> destination, out int written)
    {
        string value = message ?? string.Empty;
        long extra = CountEscapeExtra(value);
        long total = (long)DispatchCallPrefix.Length + value.Length + extra + DispatchCallSuffix.Length + 2;
        if (total > int.MaxValue) throw new OutOfMemoryException("Encoded JavaScript string literal is too large.");
        int required = (int)total;
        written = required;
        if (destination.Length < required) return false;
        WriteDispatchCallCore(value, extra == 0, destination);
        return true;
    }

    /// <summary>
    /// 使用已知精确长度（来自 <see cref="GetDispatchCallLength"/> 或 <see cref="TryWriteDispatchCall"/>）写入 JS 调用片段，
    /// 避免对大消息重复扫描转义字符。
    /// </summary>
    public static int WriteDispatchCall(string message, int expectedLength, Span<char> destination)
    {
        string value = message ?? string.Empty;
        if (expectedLength < 0 || destination.Length < expectedLength)
            throw new ArgumentException($"Destination span too small: need {expectedLength} chars, got {destination.Length}.", nameof(destination));
        int unescapedTotal = DispatchCallPrefix.Length + value.Length + DispatchCallSuffix.Length + 2;
        WriteDispatchCallCore(value, clean: expectedLength == unescapedTotal, destination);
        return expectedLength;
    }

    /// <summary>
    /// 将与 <see cref="BuildDispatchCall"/> 完全一致的 JS 调用片段直接写入 <paramref name="destination"/>，返回写入字符数。
    /// </summary>
    public static int WriteDispatchCall(string message, Span<char> destination)
    {
        if (!TryWriteDispatchCall(message, destination, out int required))
            throw new ArgumentException($"Destination span too small: need {required} chars, got {destination.Length}.", nameof(destination));
        return required;
    }

    static void WriteDispatchCallCore(string value, bool clean, Span<char> destination)
    {
        DispatchCallPrefix.AsSpan().CopyTo(destination);
        int pos = DispatchCallPrefix.Length;
        destination[pos++] = '"';
        if (clean)
        {
            value.AsSpan().CopyTo(destination.Slice(pos));
            pos += value.Length;
        }
        else
        {
            pos += WriteEscaped(value, destination.Slice(pos));
        }
        destination[pos++] = '"';
        DispatchCallSuffix.AsSpan().CopyTo(destination.Slice(pos));
    }

    /// <summary>将任意字符串编码为安全双引号 JS 字符串字面量。</summary>
    public static string EncodeJsStringLiteral(string value) =>
        EncodeJsStringLiteralCore(value ?? throw new ArgumentNullException(nameof(value)), string.Empty, string.Empty);

    /// <summary>
    /// 输出 <c>prefix + 字面量(value) + suffix</c>，只分配一次最终字符串
    /// （等价于 <c>prefix + EncodeJsStringLiteral(value) + suffix</c>，但省掉中间字面量与拼接两份整串拷贝）。
    /// </summary>
    public static string WrapJsStringLiteral(string prefix, string value, string suffix) =>
        EncodeJsStringLiteralCore(
            value ?? throw new ArgumentNullException(nameof(value)),
            prefix ?? string.Empty,
            suffix ?? string.Empty);

    // 需要转义的字符：引号、反斜杠、'<'（防 </script> 截断）、行分隔符 U+2028/U+2029 与全部 C0 控制字符
    static readonly SearchValues<char> s_jsEscapeChars = SearchValues.Create(BuildEscapeSet());

    static string BuildEscapeSet()
    {
        var chars = new char[32 + 5];
        for (int i = 0; i < 32; i++) chars[i] = (char)i;
        chars[32] = '\\';
        chars[33] = '"';
        chars[34] = '<';
        chars[35] = (char)0x2028;
        chars[36] = (char)0x2029;
        return new string(chars);
    }

    // ASCII 转义长度表：0 = 原样输出，2 = 双字符转义（\" \\ \b \t \n \f \r），6 = \uXXXX
    static ReadOnlySpan<byte> EscapeLengthTable =>
    [
        6, 6, 6, 6, 6, 6, 6, 6, 2, 2, 2, 6, 2, 2, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 6, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    ];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int EscapedLength(char c) =>
        c < 128
            ? Unsafe.Add(ref MemoryMarshal.GetReference(EscapeLengthTable), (nint)c)
            : (uint)(c - 0x2028) <= 1u ? 6 : 0;

    /// <summary>
    /// 两遍编码、只分配最终字符串一次（旧实现：StringBuilder 缓冲 + ToString + 前后缀拼接三份整串拷贝）。
    /// <para>
    /// 计数遍：Vector128 一次分类 8 个码元，分别累加“双字符转义”和“\uXXXX 转义”两类命中数，与转义密度无关，
    /// 引号密集的 JSON 也不会退化成逐命中调用。写入遍自适应：稀疏区用 <see cref="SearchValues{T}"/> 整段跳过并批量拷贝；
    /// 一旦命中就切到查表逐字符写，连续 <see cref="DenseExitRun"/> 个干净字符后再切回 SIMD 跳段。
    /// </para>
    /// </summary>
    static string EncodeJsStringLiteralCore(string value, string prefix, string suffix)
    {
        long extra = CountEscapeExtra(value);
        long total = (long)prefix.Length + value.Length + extra + suffix.Length + 2;
        if (total > int.MaxValue) throw new OutOfMemoryException("Encoded JavaScript string literal is too large.");

        return string.Create((int)total, (value, prefix, suffix, clean: extra == 0), static (dst, s) =>
        {
            s.prefix.AsSpan().CopyTo(dst);
            int pos = s.prefix.Length;
            dst[pos++] = '"';
            if (s.clean)
            {
                // 无需转义（最常见）：整段 memcpy，跳过写入遍的再次扫描
                s.value.AsSpan().CopyTo(dst.Slice(pos));
                pos += s.value.Length;
            }
            else
            {
                pos += WriteEscaped(s.value, dst.Slice(pos));
            }
            dst[pos++] = '"';
            s.suffix.AsSpan().CopyTo(dst.Slice(pos));
        });
    }

    /// <summary>返回编码后相对原串多出的码元数（Σ 转义长度 − 1）。</summary>
    static long CountEscapeExtra(string value)
    {
        ref char start = ref MemoryMarshal.GetReference(value.AsSpan());
        int length = value.Length;
        int i = 0;
        long extra = 0;

        if (Vector128.IsHardwareAccelerated && length >= Vector128<ushort>.Count)
        {
            ref ushort src = ref Unsafe.As<char, ushort>(ref start);
            var v20 = Vector128.Create((ushort)0x20);
            var v8 = Vector128.Create((ushort)8);
            var v11 = Vector128.Create((ushort)11);
            var quote = Vector128.Create((ushort)'"');
            var backslash = Vector128.Create((ushort)'\\');
            var lt = Vector128.Create((ushort)'<');
            var lsMask = Vector128.Create((ushort)0xFFFE);
            var ls = Vector128.Create((ushort)0x2028);
            var v6 = Vector128.Create((ushort)6);

            // 每个 lane 每块最多 +1，4096 块内不会溢出 ushort，按批横向求和
            int lastBlock = length - Vector128<ushort>.Count;
            while (i <= lastBlock)
            {
                Vector128<ushort> shortAcc = Vector128<ushort>.Zero;
                Vector128<ushort> longAcc = Vector128<ushort>.Zero;
                int batchEnd = Math.Min(lastBlock, i + 4095 * Vector128<ushort>.Count);
                for (; i <= batchEnd; i += Vector128<ushort>.Count)
                {
                    var v = Vector128.LoadUnsafe(ref src, (nuint)i);
                    var ctrl = Vector128.LessThan(v, v20);
                    // \b(8) \t(9) \n(10) \f(12) \r(13)：(v - 8) < 6 且 v != 11
                    var simpleCtrl = Vector128.LessThan(v - v8, v6) & ~Vector128.Equals(v, v11);
                    var shortHit = simpleCtrl | Vector128.Equals(v, quote) | Vector128.Equals(v, backslash);
                    var longHit = (ctrl & ~simpleCtrl) | Vector128.Equals(v, lt) | Vector128.Equals(v & lsMask, ls);
                    // 命中 lane 为 0xFFFF（即 −1），相减等价于 +1
                    shortAcc -= shortHit;
                    longAcc -= longHit;
                }
                extra += Vector128.Sum(Vector128.WidenLower(shortAcc) + Vector128.WidenUpper(shortAcc));
                extra += 5L * Vector128.Sum(Vector128.WidenLower(longAcc) + Vector128.WidenUpper(longAcc));
            }
        }

        for (; i < length; i++)
        {
            int e = EscapedLength(Unsafe.Add(ref start, i));
            if (e != 0) extra += e - 1;
        }
        return extra;
    }

    /// <summary>写入遍：密集区连续出现这么多个无需转义的字符后，切回 SIMD 跳段。</summary>
    const int DenseExitRun = 32;

    static int WriteEscaped(string value, Span<char> dst)
    {
        var src = value.AsSpan();
        ref char d = ref MemoryMarshal.GetReference(dst);
        int pos = 0;
        int i = 0;
        while (i < src.Length)
        {
            int j = src.Slice(i).IndexOfAny(s_jsEscapeChars);
            if (j < 0)
            {
                src.Slice(i).CopyTo(dst.Slice(pos));
                return pos + (src.Length - i);
            }
            src.Slice(i, j).CopyTo(dst.Slice(pos));
            pos += j;
            i += j;

            int clean = 0;
            while (i < src.Length && clean < DenseExitRun)
            {
                char c = src[i++];
                int e = EscapedLength(c);
                if (e == 0)
                {
                    Unsafe.Add(ref d, pos++) = c;
                    clean++;
                    continue;
                }
                clean = 0;
                Unsafe.Add(ref d, pos) = '\\';
                if (e == 2)
                {
                    Unsafe.Add(ref d, pos + 1) = c switch
                    {
                        '\\' => '\\',
                        '"' => '"',
                        '\r' => 'r',
                        '\n' => 'n',
                        '\t' => 't',
                        '\b' => 'b',
                        _ => 'f',
                    };
                    pos += 2;
                }
                else
                {
                    const string Hex = "0123456789ABCDEF";
                    Unsafe.Add(ref d, pos + 1) = 'u';
                    Unsafe.Add(ref d, pos + 2) = Hex[(c >> 12) & 0xF];
                    Unsafe.Add(ref d, pos + 3) = Hex[(c >> 8) & 0xF];
                    Unsafe.Add(ref d, pos + 4) = Hex[(c >> 4) & 0xF];
                    Unsafe.Add(ref d, pos + 5) = Hex[c & 0xF];
                    pos += 6;
                }
            }
        }
        return pos;
    }

    /// <summary>规范化 Origin（小写 scheme + host + 非默认端口，去除末尾斜杠）。</summary>
    public static string NormalizeOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return string.Empty;
        string trimmed = origin!.Trim().TrimEnd('/');
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
        {
            string scheme = uri.Scheme.ToLowerInvariant();
            string host = uri.Host.ToLowerInvariant();
            bool defaultPort = (scheme == "http" && uri.Port == 80)
                || (scheme == "https" && uri.Port == 443)
                || uri.Port <= 0;
            return defaultPort ? $"{scheme}://{host}" : $"{scheme}://{host}:{uri.Port}";
        }
        return trimmed.ToLowerInvariant();
    }

    /// <summary>校验入站消息的 <paramref name="sourceOrigin"/> 是否在白名单中（空白名单允许所有来源）。</summary>
    public static bool IsOriginAllowed(string? sourceOrigin, IReadOnlyList<string> allowedOrigins)
    {
        if (allowedOrigins is null || allowedOrigins.Count == 0) return true;
        string normalizedSource = NormalizeOrigin(sourceOrigin);
        if (normalizedSource.Length == 0) return false;
        for (int i = 0; i < allowedOrigins.Count; i++)
        {
            string allowed = allowedOrigins[i];
            if (string.Equals(allowed, "*", StringComparison.Ordinal)) return true;
            if (string.Equals(NormalizeOrigin(allowed), normalizedSource, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
