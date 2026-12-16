using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace AwAUI.WebView.Linux.Interop;

/// <summary>
/// A <see cref="WebResourceResponse"/> flattened into what <c>WebKitURISchemeResponse</c> takes:
/// body bytes, status, reason phrase, content type and extra headers. Touches no GLib object, so any thread may build it.
/// </summary>
internal sealed class WebKitSchemeResponse
{
    WebKitSchemeResponse(ArraySegment<byte> body, int statusCode, string reasonPhrase, string contentType, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        Body = body;
        StatusCode = statusCode;
        ReasonPhrase = reasonPhrase;
        ContentType = contentType;
        Headers = headers;
    }

    public ArraySegment<byte> Body { get; }
    public int StatusCode { get; }
    public string ReasonPhrase { get; }
    public string ContentType { get; }
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    /// <summary>Resolves a finished handler task. Handler exceptions become 500 and a null response becomes 404.</summary>
    public static WebKitSchemeResponse FromCompletedTask(Task<WebResourceResponse?> task)
    {
        WebResourceResponse? response;
        try { response = task.GetAwaiter().GetResult(); }
        catch { return Error(500); }
        return response is null ? Error(404) : From(response);
    }

    public static WebKitSchemeResponse From(WebResourceResponse response)
    {
        using (response)
        {
            ArraySegment<byte> body;
            try { body = ReadAll(response.Content); }
            catch { return Error(500); }
            var headers = new List<KeyValuePair<string, string>>(response.Headers.Count);
            foreach (var header in response.Headers)
            {
                // Content-Type is set through its own API; CR/LF or NUL would corrupt the header block.
                if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                    || header.Key.Length == 0 || header.Key.IndexOf(':') >= 0
                    || !IsHeaderSafe(header.Key) || !IsHeaderSafe(header.Value))
                    continue;
                headers.Add(header);
            }
            return new WebKitSchemeResponse(
                body,
                response.StatusCode,
                ReasonFor(response.StatusCode, response.ReasonPhrase),
                IsHeaderSafe(response.ContentType) ? response.ContentType : "application/octet-stream",
                headers);
        }
    }

    public static WebKitSchemeResponse Error(int statusCode) =>
        new(ArraySegment<byte>.Empty, statusCode, ReasonFor(statusCode, null), "text/plain; charset=utf-8", []);

    /// <summary>The response constructor defaults the phrase to "OK" whatever the status, so replace that for errors.</summary>
    internal static string ReasonFor(int statusCode, string? phrase)
    {
        if (!string.IsNullOrWhiteSpace(phrase) && (statusCode is >= 200 and < 300 || phrase != "OK") && IsHeaderSafe(phrase!))
            return phrase!;
        return statusCode switch
        {
            >= 200 and < 300 => "OK",
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            500 => "Internal Server Error",
            _ => statusCode < 400 ? "OK" : "Error",
        };
    }

    static bool IsHeaderSafe(string value) => value.IndexOfAny(['\r', '\n', '\0']) < 0;

    /// <summary>Reads the rest of the body. Public MemoryStream buffers are used in place without a copy.</summary>
    internal static ArraySegment<byte> ReadAll(Stream content)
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
}

/// <summary>How one custom scheme is registered with the WebKit web context and its security manager.</summary>
internal readonly record struct WebKitSchemeRegistration(string Scheme, bool Secure, bool CorsEnabled)
{
    /// <summary>
    /// Maps the cross-platform registrations (same semantics as the WebView2 backend):
    /// <list type="bullet">
    /// <item><c>IsSecure</c> → secure context (WebView2 <c>TreatAsSecure</c>);</item>
    /// <item><c>AllowCors</c>/<c>AllowFetch</c> → CORS-enabled, which module scripts and fetch need even same-origin
    /// (WebView2 <c>AllowedOrigins</c>).</item>
    /// </list>
    /// Built-in schemes are skipped (WebKit refuses to override them) and duplicates collapse case-insensitively.
    /// </summary>
    public static IReadOnlyList<WebKitSchemeRegistration> Plan(IEnumerable<CustomSchemeRegistration> schemes)
    {
        var plan = new List<WebKitSchemeRegistration>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scheme in schemes)
        {
            if (IsBuiltInScheme(scheme.Scheme) || !seen.Add(scheme.Scheme)) continue;
            plan.Add(From(scheme));
        }
        return plan;
    }

    public static WebKitSchemeRegistration From(CustomSchemeRegistration scheme) =>
        new(scheme.Scheme.ToLowerInvariant(), scheme.IsSecure, scheme.AllowCors || scheme.AllowFetch);

    internal static bool IsBuiltInScheme(string scheme) =>
        scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("file", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("about", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("data", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("blob", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("ws", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("wss", StringComparison.OrdinalIgnoreCase);
}
