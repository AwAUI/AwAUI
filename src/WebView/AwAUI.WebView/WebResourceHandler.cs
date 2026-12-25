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

    public WebResourceRequest(
        Uri uri,
        string method = "GET",
        IReadOnlyDictionary<string, string>? headers = null,
        bool isMainFrame = false)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (!uri.IsAbsoluteUri)
            throw new ArgumentException("Request URI must be an absolute URI.", nameof(uri));
        if (uri.OriginalString.Length > MaxUriLength)
            throw new ArgumentException($"Request URI exceeds maximum allowed length of {MaxUriLength} characters.", nameof(uri));
        Uri = uri;
        Method = string.IsNullOrWhiteSpace(method) ? "GET" : method;
        Headers = NormalizeHeaders(headers);
        IsMainFrame = isMainFrame;
    }

    static readonly IReadOnlyDictionary<string, string> EmptyHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    static IReadOnlyDictionary<string, string> NormalizeHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0) return EmptyHeaders;
        if (headers is Dictionary<string, string> dict && ReferenceEquals(dict.Comparer, StringComparer.OrdinalIgnoreCase))
            return dict;
        var copy = new Dictionary<string, string>(headers.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in headers)
        {
            if (string.IsNullOrEmpty(kv.Key)) continue;
            copy[kv.Key] = kv.Value ?? string.Empty;
        }
        return copy.Count > 0 ? copy : EmptyHeaders;
    }

    public Uri Uri { get; }
    public string Method { get; }
    public IReadOnlyDictionary<string, string> Headers { get; }
    public bool IsMainFrame { get; }
}

/// <summary>自定义协议/资源拦截响应。</summary>
public sealed class WebResourceResponse : IDisposable
{
    public WebResourceResponse(Stream content, string contentType = "application/octet-stream", int statusCode = 200, string reasonPhrase = "OK")
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
        ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType;
        StatusCode = statusCode;
        ReasonPhrase = string.IsNullOrWhiteSpace(reasonPhrase) ? "OK" : reasonPhrase;
    }

    public int StatusCode { get; }
    public string ReasonPhrase { get; }
    public string ContentType { get; }
    public IDictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public Stream Content { get; }

    public static WebResourceResponse FromText(string text, string contentType = "text/plain; charset=utf-8", int statusCode = 200) =>
        FromBytes(Encoding.UTF8.GetBytes(text ?? string.Empty), contentType, statusCode);

    /// <summary>
    /// 以字节数组构造响应。底层 MemoryStream 只读但公开缓冲（<c>publiclyVisible: true</c>），
    /// 平台后端可经 <see cref="MemoryStream.TryGetBuffer"/> 直接按块转发而无需再拷贝一份。
    /// </summary>
    public static WebResourceResponse FromBytes(byte[] bytes, string contentType = "application/octet-stream", int statusCode = 200)
    {
        bytes ??= Array.Empty<byte>();
        return new(new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true), contentType, statusCode);
    }

    public static WebResourceResponse NotFound(string message = "Not Found") =>
        FromText(message, "text/plain; charset=utf-8", 404);

    public void Dispose() => Content.Dispose();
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
