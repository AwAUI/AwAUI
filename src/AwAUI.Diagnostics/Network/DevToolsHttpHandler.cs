using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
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
        long? reqKnownLength = request.Content?.Headers.ContentLength;
        long reqBodyBytes = reqKnownLength ?? 0;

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
        {
            if (reqKnownLength is > 0 || request.Content is ByteArrayContent)
                (reqBody, reqBodyBytes, reqTruncated) = await TryReadBoundedBodyAsync(request.Content, maxBody, reqKnownLength, cancellationToken).ConfigureAwait(false);
            else if (reqKnownLength is null)
                reqTruncated = true; // 未知长度流式请求不强制 LoadIntoBufferAsync，避免消耗不可回退的上传流
        }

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
            long? respKnownLength = response.Content?.Headers.ContentLength;
            long respBytes = respKnownLength ?? 0;

            // 仅对非 SSE 响应捕获正文：已知长度且在预算内直接有界缓冲读取；未知长度（chunked）改为非破坏性旁路流捕获，
            // 避免 LoadIntoBufferAsync 在大响应时截断并破坏宿主 HTTP 流。
            bool isEventStream = mimeType is not null && mimeType.Contains("event-stream", StringComparison.OrdinalIgnoreCase);
            if (captureBodies && maxBody > 0 && response.Content is not null && !isEventStream)
            {
                if (respKnownLength == 0)
                {
                    respBody = Array.Empty<byte>();
                }
                else if (respKnownLength is > 0)
                {
                    if (respKnownLength.Value <= (long)maxBody * 4)
                        (respBody, respBytes, respTruncated) = await TryReadBoundedBodyAsync(response.Content, maxBody, respKnownLength, cancellationToken).ConfigureAwait(false);
                    else
                        respTruncated = true;
                }
                else
                {
                    // 未知长度（chunked）：用非破坏性 TapHttpContent 随业务读取旁路采集前 maxBody 字节，读完/释放时上报完成
                    var capturedSingle = singleDomain;
                    var capturedPrimaryId = primaryId;
                    var capturedMulti = multiIds;
                    var capturedContentType = respContentType;
                    response.Content = new TapHttpContent(response.Content, maxBody, (data, totalBytes, truncated) =>
                    {
                        double doneMs = NetworkTiming.ElapsedMs(startTicks, Stopwatch.GetTimestamp());
                        if (capturedSingle is not null)
                            capturedSingle.OnHandlerRequestFinished(capturedPrimaryId!, totalBytes, doneMs, capturedContentType, data, truncated);
                        else
                            for (int i = 0; i < capturedMulti!.Length; i++)
                                capturedMulti[i].Domain.OnHandlerRequestFinished(capturedMulti[i].RequestId, totalBytes, doneMs, capturedContentType, data, truncated);
                    });
                    return response;
                }
            }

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
        HttpContent content, int maxBody, long? knownLength, CancellationToken ct)
    {
        try
        {
            long limit = (long)maxBody * 4;
            if (knownLength is > 0 && knownLength.Value > limit)
                return (null, knownLength.Value, true);

            await content.LoadIntoBufferAsync(limit, ct).ConfigureAwait(false);
            var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            long total = stream.CanSeek ? stream.Length : (knownLength ?? 0);
            int toRead = total > 0 ? (int)Math.Min(total, maxBody) : maxBody;
            var buffer = new byte[toRead];
            int filled = 0;
            while (filled < toRead)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(filled, toRead - filled), ct).ConfigureAwait(false);
                if (n <= 0) break;
                filled += n;
            }
            if (stream.CanSeek) stream.Position = 0;
            if (total <= 0) total = filled;
            bool truncated = total > filled;
            byte[] data = filled == buffer.Length ? buffer : buffer.AsSpan(0, filled).ToArray();
            return (data, total, truncated);
        }
        catch (Exception)
        {
            return (null, knownLength ?? 0, false);
        }
    }

    /// <summary>包装未知长度响应流，在不破坏业务流的前提下旁路记录前 maxBody 字节与总字节数。</summary>
    sealed class TapHttpContent : HttpContent
    {
        readonly HttpContent _inner;
        readonly int _maxBody;
        readonly Action<byte[]?, long, bool> _onCompleted;
        int _completed;

        public TapHttpContent(HttpContent inner, int maxBody, Action<byte[]?, long, bool> onCompleted)
        {
            _inner = inner;
            _maxBody = maxBody;
            _onCompleted = onCompleted;
            foreach (var h in inner.Headers) Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        void Complete(byte[]? data, long totalBytes, bool truncated)
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0)
                _onCompleted(data, totalBytes, truncated);
        }

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            var innerStream = await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return new TapStream(innerStream, _maxBody, Complete);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            using var tap = await CreateContentReadStreamAsync(cancellationToken).ConfigureAwait(false);
            await tap.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long length)
        {
            if (_inner.Headers.ContentLength is { } len)
            {
                length = len;
                return true;
            }
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Complete(null, 0, false);
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    sealed class TapStream : Stream
    {
        readonly Stream _inner;
        readonly int _maxBody;
        readonly Action<byte[]?, long, bool> _onCompleted;
        MemoryStream? _captured;
        long _totalBytes;
        bool _truncated;
        int _done;

        public TapStream(Stream inner, int maxBody, Action<byte[]?, long, bool> onCompleted)
        {
            _inner = inner;
            _maxBody = maxBody;
            _onCompleted = onCompleted;
        }

        void Record(ReadOnlySpan<byte> slice)
        {
            if (slice.IsEmpty) return;
            _totalBytes += slice.Length;
            int current = (int)(_captured?.Length ?? 0);
            int remaining = _maxBody - current;
            if (remaining > 0)
            {
                _captured ??= new MemoryStream(Math.Min(_maxBody, Math.Max(4096, slice.Length)));
                int take = Math.Min(remaining, slice.Length);
                _captured.Write(slice[..take]);
                if (take < slice.Length) _truncated = true;
            }
            else
            {
                _truncated = true;
            }
        }

        void Finish()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            byte[]? data = _captured is { Length: > 0 } ms ? ms.ToArray() : Array.Empty<byte>();
            _captured?.Dispose();
            _captured = null;
            _onCompleted(data, _totalBytes, _truncated);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = _inner.Read(buffer, offset, count);
            if (n > 0) Record(buffer.AsSpan(offset, n));
            else Finish();
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            int n = _inner.Read(buffer);
            if (n > 0) Record(buffer[..n]);
            else Finish();
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (n > 0) Record(buffer.Span[..n]);
            else Finish();
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Finish();
                _inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            Finish();
            await _inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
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
