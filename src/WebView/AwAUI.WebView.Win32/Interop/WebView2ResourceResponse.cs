using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.WebView.Win32.Interop;

/// <summary>
/// A <see cref="WebResourceResponse"/> flattened into what <c>ICoreWebView2Environment::CreateWebResourceResponse</c>
/// takes: body bytes, status, reason phrase and a CRLF-separated header block.
/// Building it touches no COM, so it can run on any thread.
/// </summary>
internal readonly struct WebView2ResourceResponse
{
    WebView2ResourceResponse(ArraySegment<byte> body, int statusCode, string reasonPhrase, string headers)
    {
        Body = body;
        StatusCode = statusCode;
        ReasonPhrase = reasonPhrase;
        Headers = headers;
    }

    public ArraySegment<byte> Body { get; }
    public int StatusCode { get; }
    public string ReasonPhrase { get; }
    public string Headers { get; }

    /// <summary>Resolves a finished handler task. Handler exceptions become 500 and a null response becomes 404.</summary>
    public static WebView2ResourceResponse FromCompletedTask(Task<WebResourceResponse?> task)
    {
        WebResourceResponse? response;
        try { response = task.GetAwaiter().GetResult(); }
        catch { return Error(500); }
        return response is null ? Error(404) : From(response);
    }

    public static WebView2ResourceResponse From(WebResourceResponse response)
    {
        using (response)
        {
            ArraySegment<byte> body;
            try { body = WebResourceContentHelper.ReadBody(response); }
            catch { return Error(500); }
            return new WebView2ResourceResponse(
                body,
                response.StatusCode,
                ReasonFor(response.StatusCode, response.ReasonPhrase),
                BuildHeaders(response));
        }
    }

    public static WebView2ResourceResponse Error(int statusCode) =>
        new(ArraySegment<byte>.Empty, statusCode, ReasonFor(statusCode, null), "Content-Type: text/plain; charset=utf-8");

    /// <summary>
    /// Awaits a resource handler task for streaming delivery, disposing any late response automatically if
    /// <paramref name="ct"/> has been cancelled (for example when the WebView is disposed).
    /// </summary>
    internal static async Task<StreamingResolution> ResolveForStreamingAsync(
        Task<WebResourceResponse?> pending,
        CancellationToken ct)
    {
        WebResourceResponse? response;
        try
        {
            response = await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return StreamingResolution.Cancelled;
        }
        catch
        {
            return ct.IsCancellationRequested ? StreamingResolution.Cancelled : StreamingResolution.Error(500);
        }

        if (ct.IsCancellationRequested)
        {
            try { response?.Dispose(); } catch { }
            return StreamingResolution.Cancelled;
        }

        return response is null
            ? StreamingResolution.Error(404)
            : StreamingResolution.FromResponse(response);
    }

    internal static StreamingResolution ResolveCompletedForStreaming(
        Task<WebResourceResponse?> pending,
        CancellationToken ct)
    {
        WebResourceResponse? response;
        try
        {
            response = pending.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return StreamingResolution.Cancelled;
        }
        catch
        {
            return ct.IsCancellationRequested ? StreamingResolution.Cancelled : StreamingResolution.Error(500);
        }

        if (ct.IsCancellationRequested)
        {
            try { response?.Dispose(); } catch { }
            return StreamingResolution.Cancelled;
        }

        return response is null
            ? StreamingResolution.Error(404)
            : StreamingResolution.FromResponse(response);
    }

    internal readonly struct StreamingResolution
    {
        StreamingResolution(bool isCancelled, WebResourceResponse? response, int statusCode, string reasonPhrase, string headers)
        {
            IsCancelled = isCancelled;
            Response = response;
            StatusCode = statusCode;
            ReasonPhrase = reasonPhrase;
            Headers = headers;
        }

        public bool IsCancelled { get; }
        public WebResourceResponse? Response { get; }
        public int StatusCode { get; }
        public string ReasonPhrase { get; }
        public string Headers { get; }

        public static StreamingResolution Cancelled => new(true, null, 0, string.Empty, string.Empty);

        public static StreamingResolution Error(int statusCode) =>
            new(false, null, statusCode, ReasonFor(statusCode, null), "Content-Type: text/plain; charset=utf-8");

        public static StreamingResolution FromResponse(WebResourceResponse response) =>
            new(false, response, response.StatusCode, ReasonFor(response.StatusCode, response.ReasonPhrase), BuildHeaders(response));

        public void DisposeResponse()
        {
            try { Response?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// The response constructor defaults the phrase to "OK" whatever the status, so replace that for errors.
    /// </summary>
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

    internal static string BuildHeaders(WebResourceResponse response)
    {
        var builder = new StringBuilder();
        builder.Append("Content-Type: ").Append(IsHeaderSafe(response.ContentType) ? response.ContentType : "application/octet-stream");
        var entries = response.GetAllHeaderEntries();
        for (int i = 0; i < entries.Count; i++)
        {
            var header = entries[i];
            // Content-Type is the typed property; CR/LF would let a value inject extra headers.
            if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                || header.Key.Length == 0 || header.Key.IndexOf(':') >= 0
                || !IsHeaderSafe(header.Key) || !IsHeaderSafe(header.Value))
                continue;
            builder.Append("\r\n").Append(header.Key).Append(": ").Append(header.Value);
        }
        return builder.ToString();
    }

    static bool IsHeaderSafe(string value) => WebResourceContentHelper.IsHeaderSafe(value);

    /// <summary>Reads the rest of the body. Public MemoryStream buffers are used in place without a copy.</summary>
    internal static ArraySegment<byte> ReadAll(Stream content) => WebResourceContentHelper.ReadToEnd(content);
}
