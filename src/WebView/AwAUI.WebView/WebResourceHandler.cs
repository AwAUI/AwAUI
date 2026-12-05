using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
        Headers = headers ?? EmptyHeaders;
        IsMainFrame = isMainFrame;
    }

    static readonly IReadOnlyDictionary<string, string> EmptyHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
        new(new MemoryStream(Encoding.UTF8.GetBytes(text ?? string.Empty), writable: false), contentType, statusCode);

    public static WebResourceResponse FromBytes(byte[] bytes, string contentType = "application/octet-stream", int statusCode = 200) =>
        new(new MemoryStream(bytes ?? Array.Empty<byte>(), writable: false), contentType, statusCode);

    public static WebResourceResponse NotFound(string message = "Not Found") =>
        FromText(message, "text/plain; charset=utf-8", 404);

    public void Dispose() => Content.Dispose();
}

/// <summary>自定义协议/虚拟站点资源处理器抽象基类。</summary>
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

    static string ExtractRawPath(Uri uri)
    {
        string orig = uri.OriginalString ?? string.Empty;
        int end = orig.IndexOfAny(new[] { '?', '#' });
        if (end >= 0) orig = orig.Substring(0, end);
        int schemeSep = orig.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep >= 0)
        {
            int pathStart = orig.IndexOfAny(new[] { '/', '\\' }, schemeSep + 3);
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
            var stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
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

    /// <summary>构造安全调用 <c>window.__awaui_dispatch(...)</c> 的 JS 片段（防止换行/引号/U+2028/U+2029 注入）。</summary>
    public static string BuildDispatchCall(string message) =>
        "window.__awaui_dispatch && window.__awaui_dispatch(" + EncodeJsStringLiteral(message ?? string.Empty) + ");";

    /// <summary>将任意字符串编码为安全双引号 JS 字符串字面量。</summary>
    public static string EncodeJsStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        sb.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '<': sb.Append("\\u003C"); break;
                case '\u2028': sb.Append("\\u2028"); break;
                case '\u2029': sb.Append("\\u2029"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)c).ToString("X4"));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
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
