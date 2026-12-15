using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Diagnostics.Network;

/// <summary>
/// 可选的 <see cref="DelegatingHandler"/>，用于在用户打开 DevTools Network 面板时为 .NET <see cref="HttpClient"/>
/// 补充完整的 Request/Response Headers 与 Request/Response Body。
/// <para>
/// <b>严格懒拦截</b>：当没有打开 Network 面板时（<see cref="NetworkCaptureGate.IsActive"/> 为 <c>false</c>），
/// <see cref="SendAsync"/> 直接透传给 <see cref="DelegatingHandler.SendAsync"/>，零分配、零流缓冲、零性能开销。
/// </para>
/// </summary>
public sealed class DevToolsHttpHandler : DelegatingHandler
{
    public DevToolsHttpHandler() : base(new SocketsHttpHandler()) { }

    public DevToolsHttpHandler(HttpMessageHandler innerHandler) : base(innerHandler) { }

    /// <summary>创建一个挂载了 DevTools 网络拦截器的 <see cref="HttpClient"/>。</summary>
    public static HttpClient CreateClient(HttpMessageHandler? innerHandler = null) =>
        new(innerHandler is null ? new DevToolsHttpHandler() : new DevToolsHttpHandler(innerHandler));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // 热路径：未打开 Network 面板时单次 volatile 读取即直接穿透，零开销
        if (!NetworkCaptureGate.IsActive)
            return base.SendAsync(request, cancellationToken);

        return SendCapturedAsync(request, cancellationToken);
    }

    async Task<HttpResponseMessage> SendCapturedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var domains = NetworkCaptureGate.ActiveDomains;
        if (domains.Length == 0)
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        long startTicks = Stopwatch.GetTimestamp();
        double startTsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string method = request.Method.Method;
        string url = request.RequestUri?.AbsoluteUri ?? request.RequestUri?.ToString() ?? string.Empty;
        string protocol = FormatVersion(request.Version);

        var reqHeaders = CollectHeaders(request.Headers, request.Content?.Headers);
        string? reqContentType = request.Content?.Headers.ContentType?.ToString();

        byte[]? reqBody = null;
        bool reqTruncated = false;
        long reqBodyBytes = request.Content?.Headers.ContentLength ?? 0;

        int maxBody = 0;
        bool captureBodies = false;
        for (int i = 0; i < domains.Length; i++)
        {
            if (domains[i].CaptureBodies)
            {
                captureBodies = true;
                int mb = domains[i].MaxBodyBytes;
                if (mb > maxBody) maxBody = mb;
            }
        }

        if (captureBodies && maxBody > 0 && request.Content is not null)
            (reqBody, reqBodyBytes, reqTruncated) = await TryReadBoundedBodyAsync(request.Content, maxBody, reqBodyBytes, cancellationToken).ConfigureAwait(false);

        // 常见单会话快速路径（避免分配 domainIds 数组）
        Protocol.NetworkDevToolsDomain? singleDomain = domains.Length == 1 ? domains[0] : null;
        string? primaryId;
        (Protocol.NetworkDevToolsDomain Domain, string RequestId)[]? multiIds = null;

        if (singleDomain is not null)
        {
            primaryId = singleDomain.OnHandlerRequestStarted(
                method, url, protocol, startTsMs, startTicks,
                reqHeaders, reqContentType, reqBody, reqBodyBytes, reqTruncated);
        }
        else
        {
            multiIds = new (Protocol.NetworkDevToolsDomain, string)[domains.Length];
            primaryId = null;
            for (int i = 0; i < domains.Length; i++)
            {
                string id = domains[i].OnHandlerRequestStarted(
                    method, url, protocol, startTsMs, startTicks,
                    reqHeaders, reqContentType, reqBody, reqBodyBytes, reqTruncated);
                multiIds[i] = (domains[i], id);
                primaryId ??= id;
            }
        }

        string? previousId = NetworkCaptureGate.CurrentHandlerRequestId.Value;
        NetworkCaptureGate.CurrentHandlerRequestId.Value = primaryId;
        try
        {
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                double totalMs = NetworkTiming.ElapsedMs(startTicks, Stopwatch.GetTimestamp());
                bool canceled = ex is OperationCanceledException && cancellationToken.IsCancellationRequested;
                string errText = ex.GetType().Name + ": " + ex.Message;
                if (singleDomain is not null)
                    singleDomain.OnHandlerRequestFailed(primaryId!, errText, canceled, totalMs);
                else
                    for (int i = 0; i < multiIds!.Length; i++)
                        multiIds[i].Domain.OnHandlerRequestFailed(multiIds[i].RequestId, errText, canceled, totalMs);
                throw;
            }

            var respHeaders = CollectHeaders(response.Headers, response.Content?.Headers);
            string? respContentType = response.Content?.Headers.ContentType?.ToString();
            string? mimeType = response.Content?.Headers.ContentType?.MediaType;
            string respProtocol = FormatVersion(response.Version);
            int statusCode = (int)response.StatusCode;
            string statusText = response.ReasonPhrase ?? response.StatusCode.ToString();

            if (singleDomain is not null)
                singleDomain.OnHandlerResponseReceived(primaryId!, statusCode, statusText, respProtocol, mimeType, respHeaders);
            else
                for (int i = 0; i < multiIds!.Length; i++)
                    multiIds[i].Domain.OnHandlerResponseReceived(multiIds[i].RequestId, statusCode, statusText, respProtocol, mimeType, respHeaders);

            byte[]? respBody = null;
            bool respTruncated = false;
            long respBytes = response.Content?.Headers.ContentLength ?? 0;

            // 仅对非 SSE 且在合理内存预算内的响应做非破坏性缓冲捕获，避免大文件下载触发 OOM
            bool isEventStream = mimeType is not null && mimeType.Contains("event-stream", StringComparison.OrdinalIgnoreCase);
            bool withinSafeLimit = respBytes <= 0 || respBytes <= (long)maxBody * 4;
            if (captureBodies && maxBody > 0 && response.Content is not null && !isEventStream && withinSafeLimit)
                (respBody, respBytes, respTruncated) = await TryReadBoundedBodyAsync(response.Content, maxBody, respBytes, cancellationToken).ConfigureAwait(false);
            else if (!withinSafeLimit)
                respTruncated = true;

            double durationMs = NetworkTiming.ElapsedMs(startTicks, Stopwatch.GetTimestamp());
            if (singleDomain is not null)
                singleDomain.OnHandlerRequestFinished(primaryId!, respBytes, durationMs, respContentType, respBody, respTruncated);
            else
                for (int i = 0; i < multiIds!.Length; i++)
                    multiIds[i].Domain.OnHandlerRequestFinished(multiIds[i].RequestId, respBytes, durationMs, respContentType, respBody, respTruncated);

            return response;
        }
        finally
        {
            NetworkCaptureGate.CurrentHandlerRequestId.Value = previousId;
        }
    }

    static async Task<(byte[]? Data, long TotalBytes, bool Truncated)> TryReadBoundedBodyAsync(
        HttpContent content, int maxBody, long knownLength, CancellationToken ct)
    {
        try
        {
            // 若已知长度超出安全缓冲上限，直接跳过缓冲，不触发大对象堆（LOH）分配
            if (knownLength > (long)maxBody * 4)
                return (null, knownLength, true);

            await content.LoadIntoBufferAsync((long)maxBody * 4).ConfigureAwait(false);
            using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            long total = stream.CanSeek ? stream.Length : knownLength;
            int toRead = total > 0 ? (int)Math.Min(total, maxBody) : maxBody;
            var buffer = new byte[toRead];
            int offset = 0;
            while (offset < toRead)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(offset, toRead - offset), ct).ConfigureAwait(false);
                if (n == 0) break;
                offset += n;
            }
            if (stream.CanSeek) stream.Position = 0;

            bool truncated = total > maxBody;
            if (offset == toRead && !truncated)
            {
                // 检查是否还有未读字节
                byte[] probe = new byte[1];
                if (await stream.ReadAsync(probe.AsMemory(0, 1), ct).ConfigureAwait(false) > 0)
                {
                    truncated = true;
                    if (stream.CanSeek) stream.Position = 0;
                }
            }
            if (offset < buffer.Length)
            {
                var trimmed = new byte[offset];
                Buffer.BlockCopy(buffer, 0, trimmed, 0, offset);
                buffer = trimmed;
            }
            return (buffer, total > 0 ? total : offset, truncated);
        }
        catch (Exception)
        {
            return (null, knownLength, false);
        }
    }

    static List<KeyValuePair<string, string>> CollectHeaders(HttpHeaders primary, HttpContentHeaders? content)
    {
        var list = new List<KeyValuePair<string, string>>(12);
        Append(primary, list);
        if (content is not null) Append(content, list);
        return list;
    }

    static void Append(HttpHeaders headers, List<KeyValuePair<string, string>> target)
    {
        foreach (var kv in headers)
        {
            // 99% 的 HTTP 头只有单个值：避免 string.Join 分配中间对象
            using var e = kv.Value.GetEnumerator();
            if (!e.MoveNext()) continue;
            string first = e.Current;
            if (!e.MoveNext())
            {
                target.Add(new KeyValuePair<string, string>(kv.Key, first));
                continue;
            }
            var sb = new StringBuilder(first.Length + 32);
            sb.Append(first);
            do
            {
                sb.Append(", ").Append(e.Current);
            }
            while (e.MoveNext());
            target.Add(new KeyValuePair<string, string>(kv.Key, sb.ToString()));
        }
    }

    static string FormatVersion(Version? v) =>
        v is null ? "HTTP/1.1" : NetworkEntry.FormatHttpVersion(v.Major, v.Minor);
}
