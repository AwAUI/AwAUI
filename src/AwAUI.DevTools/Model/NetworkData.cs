using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Diagnostics.Json;

namespace AwAUI.DevTools;

/// <summary>Network 面板右侧详情抽屉的子页签。</summary>
internal enum NetworkDetailTab : byte { Headers, Payload, Preview, Response, Timing }

/// <summary>Network 面板的类型快捷筛选。</summary>
internal enum NetworkFilterKind : byte { All, Json, Text, Media, Errors }

/// <summary>Console 面板的级别筛选。</summary>
internal enum ConsoleLevelFilter : byte { All, Error, Warning, Info, Debug }

/// <summary>前端持有的单条网络请求耗时明细（ms）。</summary>
internal sealed class NetworkTimingInfo
{
    public double QueuedMs;
    public double DnsMs;
    public double ConnectMs;
    public double TlsMs;
    public double SendMs;
    public double WaitMs;
    public double ReceiveMs;
    public double TotalMs;

    public static NetworkTimingInfo Parse(JsonValue? value)
    {
        var t = new NetworkTimingInfo();
        if (value is not JsonObject o) return t;
        t.QueuedMs = PerfFrameEntry.ReadNullableDouble(o["queuedMs"]) ?? 0;
        t.DnsMs = PerfFrameEntry.ReadNullableDouble(o["dnsMs"]) ?? 0;
        t.ConnectMs = PerfFrameEntry.ReadNullableDouble(o["connectMs"]) ?? 0;
        t.TlsMs = PerfFrameEntry.ReadNullableDouble(o["tlsMs"]) ?? 0;
        t.SendMs = PerfFrameEntry.ReadNullableDouble(o["sendMs"]) ?? 0;
        t.WaitMs = PerfFrameEntry.ReadNullableDouble(o["waitMs"]) ?? 0;
        t.ReceiveMs = PerfFrameEntry.ReadNullableDouble(o["receiveMs"]) ?? 0;
        t.TotalMs = PerfFrameEntry.ReadNullableDouble(o["totalMs"]) ?? 0;
        return t;
    }
}

/// <summary>前端持有的单条网络请求记录。</summary>
internal sealed class NetworkRequestEntry
{
    public NetworkRequestEntry(string id) => Id = id;

    public string Id { get; }
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public string Protocol { get; set; } = "HTTP/1.1";
    public string ResourceType { get; set; } = "fetch";
    public string? MimeType { get; set; }
    public int Status { get; set; }
    public string? StatusText { get; set; }
    public double TimestampMs { get; set; }
    public double DurationMs { get; set; }
    public long RequestBodyBytes { get; set; }
    public long ResponseBodyBytes { get; set; }
    public bool Completed { get; set; }
    public bool Failed { get; set; }
    public bool Canceled { get; set; }
    public string? ErrorText { get; set; }
    public bool HasHeaders { get; set; }
    public bool HasRequestBody { get; set; }
    public bool HasResponseBody { get; set; }
    public List<KeyValuePair<string, string>> RequestHeaders { get; } = new();
    public List<KeyValuePair<string, string>> ResponseHeaders { get; } = new();
    public List<KeyValuePair<string, string>> QueryParams { get; } = new();
    public NetworkTimingInfo Timing { get; set; } = new();

    // 按需加载的 Body 缓存（Pretty 结果惰性计算一次并复用，滚动/重绘零重复解析）
    public bool RequestBodyLoaded { get; set; }
    public bool RequestBodyLoading { get; set; }
    public string? RequestBodyText { get; set; }
    public bool RequestBodyTruncated { get; set; }
    public string? RequestBodyContentType { get; set; }
    string? _requestBodyPretty;
    bool _requestBodyPrettyComputed;

    public bool ResponseBodyLoaded { get; set; }
    public bool ResponseBodyLoading { get; set; }
    public string? ResponseBodyText { get; set; }
    public bool ResponseBodyBase64 { get; set; }
    public bool ResponseBodyTruncated { get; set; }
    public string? ResponseBodyContentType { get; set; }
    string? _responseBodyPretty;
    bool _responseBodyPrettyComputed;

    public string GetPrettyRequestBody()
    {
        if (!_requestBodyPrettyComputed)
        {
            _requestBodyPrettyComputed = true;
            _requestBodyPretty = TryPrettyJson(RequestBodyText) ?? RequestBodyText ?? "";
        }
        return _requestBodyPretty!;
    }

    public string GetPrettyResponseBody()
    {
        if (!_responseBodyPrettyComputed)
        {
            _responseBodyPrettyComputed = true;
            _responseBodyPretty = TryPrettyJson(ResponseBodyText) ?? ResponseBodyText ?? "";
        }
        return _responseBodyPretty!;
    }

    public string MethodCssClass => Method switch
    {
        "GET" or "get" => "dt-net-col-method dt-method-get",
        "POST" or "post" => "dt-net-col-method dt-method-post",
        "PUT" or "PATCH" or "put" or "patch" => "dt-net-col-method dt-method-put",
        "DELETE" or "delete" => "dt-net-col-method dt-method-delete",
        _ => "dt-net-col-method",
    };

    public void UpdateUrl(string url)
    {
        Url = url;
        QueryParams.Clear();
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            Host = uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
            var path = uri.AbsolutePath;
            if (string.IsNullOrEmpty(path) || path == "/") Name = Host;
            else
            {
                int slash = path.LastIndexOf('/');
                var seg = slash >= 0 && slash + 1 < path.Length ? path.Substring(slash + 1) : path;
                Name = string.IsNullOrEmpty(uri.Query) ? seg : seg + uri.Query;
            }
            ParseQuery(uri.Query, QueryParams);
        }
        else
        {
            Name = url;
            Host = "";
        }
    }

    static void ParseQuery(string query, List<KeyValuePair<string, string>> target)
    {
        if (string.IsNullOrEmpty(query)) return;
        int start = query[0] == '?' ? 1 : 0;
        while (start < query.Length)
        {
            int amp = query.IndexOf('&', start);
            int end = amp >= 0 ? amp : query.Length;
            if (end > start)
            {
                int eq = query.IndexOf('=', start, end - start);
                if (eq >= 0)
                {
                    string k = Unescape(query.Substring(start, eq - start));
                    string v = Unescape(query.Substring(eq + 1, end - eq - 1));
                    target.Add(new KeyValuePair<string, string>(k, v));
                }
                else
                {
                    target.Add(new KeyValuePair<string, string>(Unescape(query.Substring(start, end - start)), ""));
                }
            }
            start = end + 1;
        }
    }

    static string Unescape(string s)
    {
        try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
        catch (Exception) { return s; }
    }

    public static void ParseHeaders(JsonValue? value, List<KeyValuePair<string, string>> target)
    {
        if (value is not JsonArray arr) return;
        target.Clear();
        foreach (var item in arr)
        {
            if (item is JsonObject o && o.GetStringOrDefault("name") is { } n)
                target.Add(new KeyValuePair<string, string>(n, o.GetStringOrDefault("value") ?? ""));
        }
    }

    /// <summary>尝试将 JSON 文本美化缩进，用于 Preview 页签展示。</summary>
    public static string? TryPrettyJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '[')) return null;
        try
        {
            var sb = new StringBuilder(trimmed.Length + 64);
            int indent = 0;
            bool inString = false;
            bool escape = false;
            foreach (char c in trimmed)
            {
                if (inString)
                {
                    sb.Append(c);
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                switch (c)
                {
                    case '"':
                        inString = true;
                        sb.Append(c);
                        break;
                    case '{':
                    case '[':
                        sb.Append(c).Append('\n');
                        indent++;
                        AppendIndent(sb, indent);
                        break;
                    case '}':
                    case ']':
                        sb.Append('\n');
                        if (indent > 0) indent--;
                        AppendIndent(sb, indent);
                        sb.Append(c);
                        break;
                    case ',':
                        sb.Append(c).Append('\n');
                        AppendIndent(sb, indent);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    case ' ':
                    case '\t':
                    case '\r':
                    case '\n':
                        break;
                    default:
                        sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
        catch (Exception)
        {
            return null;
        }
    }

    static void AppendIndent(StringBuilder sb, int level)
    {
        for (int i = 0; i < level; i++) sb.Append("  ");
    }
}

/// <summary>Network 面板过滤后的缓存视图与时间轴汇总（仅在数据或筛选条件变化时重算，滚动/选中零分配）。</summary>
internal sealed class NetworkFilteredView
{
    public static readonly NetworkFilteredView Empty = new(Array.Empty<NetworkRequestEntry>(), double.MaxValue, 100, 0, 0);

    public NetworkFilteredView(IReadOnlyList<NetworkRequestEntry> rows, double minTs, double spanMs, long totalBytes, double avgMs)
    {
        Rows = rows;
        MinTs = minTs;
        SpanMs = spanMs;
        TotalBytes = totalBytes;
        AvgMs = avgMs;
    }

    public IReadOnlyList<NetworkRequestEntry> Rows { get; }
    public double MinTs { get; }
    public double SpanMs { get; }
    public long TotalBytes { get; }
    public double AvgMs { get; }
}

/// <summary>Console 面板中的一条日志或命令输出。</summary>
internal sealed class ConsoleLogEntry
{
    public ConsoleLogEntry(long seq, string level, string message, double timestampMs, string? source = null, string? exception = null)
    {
        Seq = seq;
        Level = level;
        Message = message;
        TimestampMs = timestampMs;
        Source = source;
        Exception = exception;
    }

    public long Seq { get; }
    public string Level { get; }
    public string Message { get; }
    public double TimestampMs { get; }
    public string? Source { get; }
    public string? Exception { get; }
}

/// <summary>Console 域已注册的一条调试命令摘要。</summary>
internal sealed class ConsoleCommandInfo
{
    public ConsoleCommandInfo(string name, string description)
    {
        Name = name;
        Description = description;
    }

    public string Name { get; }
    public string Description { get; }
}
