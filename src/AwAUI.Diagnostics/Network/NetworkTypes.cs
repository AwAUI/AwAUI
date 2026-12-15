using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace AwAUI.Diagnostics.Network;

/// <summary>Network 域的捕获配置。</summary>
public sealed class NetworkCaptureOptions
{
    /// <summary>服务端环形缓冲保留的最大请求条数。</summary>
    public int MaxEntries { get; set; } = 500;

    /// <summary>单条请求/响应体最大缓存字节数（超出截断，防止大文件或流式响应占满内存）。</summary>
    public int MaxBodyBytes { get; set; } = 256 * 1024;

    /// <summary>是否缓存请求与响应体（仅对接入 <see cref="DevToolsHttpHandler"/> 的客户端生效）。</summary>
    public bool CaptureBodies { get; set; } = true;
}

/// <summary>单条 HTTP 请求各阶段的耗时（毫秒），对标浏览器 DevTools Waterfall。</summary>
public sealed class NetworkTiming
{
    /// <summary>请求开始的 Unix 毫秒时间戳。</summary>
    public double StartTimestampMs { get; set; }

    /// <summary>内部高精度计时起点（<see cref="Stopwatch.GetTimestamp"/>）。</summary>
    internal long StartTicks { get; set; }

    internal long DnsStartTicks;
    internal long ConnectStartTicks;
    internal long TlsStartTicks;
    internal long RequestHeadersStartTicks;
    internal long RequestContentEndTicks;
    internal long ResponseHeadersStartTicks;
    internal long ResponseContentEndTicks;

    /// <summary>排队 / 等待连接耗时（ms）。</summary>
    public double QueuedMs { get; set; }

    /// <summary>DNS 解析耗时（ms）。</summary>
    public double DnsMs { get; set; }

    /// <summary>TCP 连接耗时（ms）。</summary>
    public double ConnectMs { get; set; }

    /// <summary>TLS 握手耗时（ms）。</summary>
    public double TlsMs { get; set; }

    /// <summary>发送请求头与请求体耗时（ms）。</summary>
    public double SendMs { get; set; }

    /// <summary>等待服务器首字节耗时 TTFB（ms）。</summary>
    public double WaitMs { get; set; }

    /// <summary>下载响应头与响应体耗时（ms）。</summary>
    public double ReceiveMs { get; set; }

    /// <summary>总耗时（ms）。</summary>
    public double TotalMs { get; set; }

    internal static double ElapsedMs(long startTicks, long endTicks) =>
        startTicks > 0 && endTicks > startTicks
            ? (endTicks - startTicks) * 1000.0 / Stopwatch.Frequency
            : 0;
}

/// <summary>服务端记录的一条 .NET HTTP 请求完整快照。</summary>
internal sealed class NetworkEntry
{
    public NetworkEntry(string id, double startTimestampMs, long startTicks)
    {
        Id = id;
        Timing = new NetworkTiming
        {
            StartTimestampMs = startTimestampMs,
            StartTicks = startTicks,
        };
    }

    public readonly object Sync = new();
    public string Id { get; }
    public string? CorrelationKey { get; set; }
    public bool ManagedByHandler { get; set; }

    public string Method { get; set; } = "GET";
    public string Url { get; set; } = string.Empty;
    public string Scheme { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; }
    public string PathAndQuery { get; set; } = string.Empty;
    public string Protocol { get; set; } = "HTTP/1.1";

    public int StatusCode { get; set; }
    public string? StatusText { get; set; }
    public string? MimeType { get; set; }
    public string ResourceType { get; set; } = "other";

    public long RequestBodyBytes { get; set; }
    public long ResponseBodyBytes { get; set; }

    public bool ResponseReceivedEmitted { get; set; }
    public bool Completed { get; set; }
    public bool Failed { get; set; }
    public bool Canceled { get; set; }
    public string? ErrorText { get; set; }

    public bool HasHeaders { get; set; }
    public List<KeyValuePair<string, string>> RequestHeaders { get; } = new();
    public List<KeyValuePair<string, string>> ResponseHeaders { get; } = new();

    public byte[]? RequestBody { get; set; }
    public bool RequestBodyTruncated { get; set; }
    public string? RequestContentType { get; set; }

    public byte[]? ResponseBody { get; set; }
    public bool ResponseBodyTruncated { get; set; }
    public string? ResponseContentType { get; set; }

    public NetworkTiming Timing { get; }

    public static string ClassifyResourceType(string? mimeType, string? url)
    {
        if (!string.IsNullOrEmpty(mimeType))
        {
            ReadOnlySpan<char> m = mimeType.AsSpan();
            if (m.Contains("json", StringComparison.OrdinalIgnoreCase)) return "json";
            if (m.Contains("html", StringComparison.OrdinalIgnoreCase)) return "html";
            if (m.Contains("xml", StringComparison.OrdinalIgnoreCase)) return "xml";
            if (m.Contains("javascript", StringComparison.OrdinalIgnoreCase) || m.Contains("ecmascript", StringComparison.OrdinalIgnoreCase)) return "script";
            if (m.Contains("css", StringComparison.OrdinalIgnoreCase)) return "stylesheet";
            if (m.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return "image";
            if (m.StartsWith("font/", StringComparison.OrdinalIgnoreCase) || m.Contains("woff", StringComparison.OrdinalIgnoreCase)) return "font";
            if (m.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) return "text";
            if (m.Contains("grpc", StringComparison.OrdinalIgnoreCase)) return "grpc";
            if (m.Contains("event-stream", StringComparison.OrdinalIgnoreCase)) return "eventsource";
            if (m.Contains("octet-stream", StringComparison.OrdinalIgnoreCase) || m.Contains("protobuf", StringComparison.OrdinalIgnoreCase)) return "binary";
        }
        if (!string.IsNullOrEmpty(url))
        {
            ReadOnlySpan<char> span = url.AsSpan();
            int q = span.IndexOf('?');
            ReadOnlySpan<char> path = q >= 0 ? span.Slice(0, q) : span;
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return "json";
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                return "image";
            if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)) return "html";
            if (path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) return "stylesheet";
            if (path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)) return "script";
            if (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return "xml";
        }
        return "fetch";
    }

    public static bool IsTextualContentType(string? contentType)
    {
        if (string.IsNullOrEmpty(contentType)) return true;
        ReadOnlySpan<char> ct = contentType.AsSpan();
        return ct.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || ct.Contains("json", StringComparison.OrdinalIgnoreCase)
            || ct.Contains("xml", StringComparison.OrdinalIgnoreCase)
            || ct.Contains("javascript", StringComparison.OrdinalIgnoreCase)
            || ct.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
            || ct.Contains("svg", StringComparison.OrdinalIgnoreCase)
            || ct.Contains("graphql", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatHttpVersion(int major, int minor) => (major, minor) switch
    {
        (1, 1) => "HTTP/1.1",
        (2, 0) => "HTTP/2.0",
        (3, 0) => "HTTP/3.0",
        (1, 0) => "HTTP/1.0",
        _ => $"HTTP/{major}.{minor}",
    };

    public static void PopulateUrlParts(NetworkEntry entry, string url)
    {
        entry.Url = url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            entry.Scheme = uri.Scheme;
            entry.Host = uri.Host;
            entry.Port = uri.Port;
            entry.PathAndQuery = uri.PathAndQuery;
        }
    }
}
