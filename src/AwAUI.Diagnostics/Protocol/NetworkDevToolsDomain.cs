using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using AwAUI.Diagnostics.Json;
using AwAUI.Diagnostics.Network;

namespace AwAUI.Diagnostics.Protocol;

/// <summary>
/// Network 域：拦截 .NET 进程内所有 HTTP 请求，提供与浏览器 DevTools 一致的网络查询能力。
/// <para>
/// <b>严格懒拦截</b>：在没有任何会话调用 <c>Network.enable</c> 时，不注册 <see cref="DotNetNetworkListener"/>，
/// <see cref="NetworkCaptureGate.IsActive"/> 为 <c>false</c>，零性能与内存开销；
/// 仅当用户打开 Network 面板时调用 <c>Network.enable</c> 激活拦截，离开或关闭时调用 <c>Network.disable</c> 立即卸载。
/// </para>
/// </summary>
public sealed class NetworkDevToolsDomain : DevToolsDomain
{
    static readonly Action<NetworkDevToolsDomain> s_drainCallback = static self => self.DrainOwned();

    readonly object _gate = new();
    readonly Queue<NetworkEntry> _entries = new();
    readonly ConcurrentDictionary<string, NetworkEntry> _byId = new(StringComparer.Ordinal);
    readonly Queue<OutgoingEvent> _outbox = new();
    bool _draining;
    long _nextRequestSeq;
    DotNetNetworkListener? _listener;

    const int MaxOutboxSize = 4096;
    const long MaxTotalBodyBytes = 32L * 1024 * 1024;

    int _maxEntries = 500;
    int _maxBodyBytes = 256 * 1024;
    bool _captureBodies = true;
    long _totalBodyBytes;

    readonly struct OutgoingEvent
    {
        public OutgoingEvent(string eventName, JsonObject payload)
        {
            EventName = eventName;
            Payload = payload;
        }
        public readonly string EventName;
        public readonly JsonObject Payload;
    }

    internal NetworkDevToolsDomain() : base("Network", DiagnosticCategory.Network) { }

    internal int MaxBodyBytes => Volatile.Read(ref _maxBodyBytes);
    internal bool CaptureBodies => Volatile.Read(ref _captureBodies);

    /// <summary>当前是否处于激活拦截状态（仅用于诊断与测试断言）。</summary>
    public bool IsCapturing => IsEnabled && _listener is not null;

    protected override void RegisterMethods(DevToolsMethodTable methods)
    {
        methods.Add("clear", _ => { Clear(); return null; });
        methods.Add("getRequests", _ => GetRequestsJson(), requiresEnable: true);
        methods.Add("getRequestBody", GetRequestBody);
        methods.Add("getResponseBody", GetResponseBody);
        methods.Add("setCaptureOptions", SetCaptureOptions, requiresEnable: true);
    }

    protected override void OnEnabled()
    {
        NetworkCaptureGate.Register(this);
        var listener = new DotNetNetworkListener(this);
        lock (_gate)
        {
            _listener?.Dispose();
            _listener = listener;
        }
    }

    protected override void OnDisabled()
    {
        DotNetNetworkListener? listener;
        lock (_gate)
        {
            listener = _listener;
            _listener = null;
            _outbox.Clear();
        }
        listener?.Dispose();
        NetworkCaptureGate.Unregister(this);
    }

    /// <summary>清空服务端已记录的网络请求缓存。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _byId.Clear();
            _totalBodyBytes = 0;
        }
    }

    // ------------------------------------------------------------ 来自 DotNetNetworkListener（零配置全进程自动拦截）

    internal string OnListenerRequestStarted(string correlationKey, string method, string url, double startTsMs, long startTicks)
    {
        var entry = CreateEntry(method, url, "HTTP/1.1", startTsMs, startTicks, managedByHandler: false, correlationKey: correlationKey);
        EnqueueEvent("requestWillBeSent", BuildRequestWillBeSentJson(entry));
        return entry.Id;
    }

    internal void OnListenerEventTiming(string requestId, string eventName, long nowTicks, string? url = null, string? protocol = null, int statusCode = 0, string? errorText = null)
    {
        if (!_byId.TryGetValue(requestId, out var entry)) return;

        bool emitResponse = false;
        lock (entry.Sync)
        {
            if (!string.IsNullOrEmpty(url) && (string.IsNullOrEmpty(entry.Url) || (!entry.ManagedByHandler && entry.Url.Contains("?*", StringComparison.Ordinal))))
                NetworkEntry.PopulateUrlParts(entry, url);
            if (!string.IsNullOrEmpty(protocol))
                entry.Protocol = protocol;

            var t = entry.Timing;
            switch (eventName)
            {
                case "ResolutionStart":
                    t.DnsStartTicks = nowTicks;
                    break;
                case "ResolutionStop":
                    if (t.DnsStartTicks > 0) t.DnsMs += NetworkTiming.ElapsedMs(t.DnsStartTicks, nowTicks);
                    t.DnsStartTicks = 0;
                    break;
                case "ConnectStart":
                    t.ConnectStartTicks = nowTicks;
                    break;
                case "ConnectStop":
                    if (t.ConnectStartTicks > 0) t.ConnectMs += NetworkTiming.ElapsedMs(t.ConnectStartTicks, nowTicks);
                    t.ConnectStartTicks = 0;
                    break;
                case "HandshakeStart":
                    t.TlsStartTicks = nowTicks;
                    break;
                case "HandshakeStop":
                    if (t.TlsStartTicks > 0) t.TlsMs += NetworkTiming.ElapsedMs(t.TlsStartTicks, nowTicks);
                    t.TlsStartTicks = 0;
                    break;
                case "RequestHeadersStart":
                    if (t.RequestHeadersStartTicks == 0)
                    {
                        t.RequestHeadersStartTicks = nowTicks;
                        double preSend = NetworkTiming.ElapsedMs(t.StartTicks, nowTicks);
                        double connParts = t.DnsMs + t.ConnectMs + t.TlsMs;
                        t.QueuedMs = Math.Max(0, preSend - connParts);
                    }
                    break;
                case "RequestHeadersStop":
                case "RequestContentStop":
                    t.RequestContentEndTicks = nowTicks;
                    if (t.RequestHeadersStartTicks > 0)
                        t.SendMs = NetworkTiming.ElapsedMs(t.RequestHeadersStartTicks, nowTicks);
                    break;
                case "ResponseHeadersStart":
                    if (t.ResponseHeadersStartTicks == 0)
                    {
                        t.ResponseHeadersStartTicks = nowTicks;
                        long waitOrigin = t.RequestContentEndTicks > 0 ? t.RequestContentEndTicks : (t.RequestHeadersStartTicks > 0 ? t.RequestHeadersStartTicks : t.StartTicks);
                        t.WaitMs = NetworkTiming.ElapsedMs(waitOrigin, nowTicks);
                    }
                    break;
                case "ResponseHeadersStop":
                    if (statusCode > 0 && entry.StatusCode == 0)
                    {
                        entry.StatusCode = statusCode;
                        if (!entry.ManagedByHandler && !entry.ResponseReceivedEmitted)
                        {
                            entry.ResponseReceivedEmitted = true;
                            emitResponse = true;
                        }
                    }
                    break;
                case "ResponseContentStop":
                    t.ResponseContentEndTicks = nowTicks;
                    if (t.ResponseHeadersStartTicks > 0)
                        t.ReceiveMs = NetworkTiming.ElapsedMs(t.ResponseHeadersStartTicks, nowTicks);
                    break;
                case "RequestFailed":
                    if (!string.IsNullOrEmpty(errorText))
                        entry.ErrorText ??= errorText;
                    break;
                case "RequestStop":
                    if (t.ResponseHeadersStartTicks > 0 && t.ReceiveMs <= 0)
                        t.ReceiveMs = NetworkTiming.ElapsedMs(t.ResponseHeadersStartTicks, nowTicks);
                    break;
            }
        }

        if (emitResponse)
            EnqueueEvent("responseReceived", BuildResponseReceivedJson(entry));
    }

    internal void OnListenerActivityStopped(string requestId, string? method, string? url, int statusCode, string? protocol, string? errorText, double durationMs)
    {
        if (!_byId.TryGetValue(requestId, out var entry)) return;

        bool managedByHandler;
        bool emitResponse = false;
        bool failed = false;

        lock (entry.Sync)
        {
            managedByHandler = entry.ManagedByHandler;
            if (!string.IsNullOrEmpty(method) && entry.Method == "HTTP") entry.Method = method;
            if (!string.IsNullOrEmpty(url) && string.IsNullOrEmpty(entry.Url)) NetworkEntry.PopulateUrlParts(entry, url);
            if (!string.IsNullOrEmpty(protocol)) entry.Protocol = protocol;
            if (statusCode > 0 && entry.StatusCode == 0) entry.StatusCode = statusCode;
            if (durationMs > 0) entry.Timing.TotalMs = durationMs;
            else entry.Timing.TotalMs = NetworkTiming.ElapsedMs(entry.Timing.StartTicks, Stopwatch.GetTimestamp());

            if (managedByHandler) return; // DevToolsHttpHandler 负责推送最终 response/finish/fail

            if (!string.IsNullOrEmpty(errorText) && entry.StatusCode == 0)
            {
                entry.Failed = true;
                entry.ErrorText = errorText;
                entry.Completed = true;
                failed = true;
            }
            else
            {
                if (!entry.ResponseReceivedEmitted && entry.StatusCode > 0)
                {
                    entry.ResponseReceivedEmitted = true;
                    emitResponse = true;
                }
                entry.ResourceType = NetworkEntry.ClassifyResourceType(entry.MimeType, entry.Url);
                entry.Completed = true;
            }
        }

        if (failed)
        {
            EnqueueEvent("loadingFailed", BuildLoadingFailedJson(entry));
        }
        else
        {
            if (emitResponse) EnqueueEvent("responseReceived", BuildResponseReceivedJson(entry));
            EnqueueEvent("loadingFinished", BuildLoadingFinishedJson(entry));
        }
    }

    // ------------------------------------------------------------ 来自 DevToolsHttpHandler（完整 Headers + Body）

    internal string OnHandlerRequestStarted(
        string method,
        string url,
        string protocol,
        double startTsMs,
        long startTicks,
        List<KeyValuePair<string, string>> requestHeaders,
        string? requestContentType,
        byte[]? requestBody,
        long requestBodyBytes,
        bool requestBodyTruncated)
    {
        var entry = CreateEntry(method, url, protocol, startTsMs, startTicks, managedByHandler: true, correlationKey: null);
        lock (entry.Sync)
        {
            entry.HasHeaders = true;
            entry.RequestHeaders.AddRange(requestHeaders);
            entry.RequestContentType = requestContentType;
            entry.RequestBody = requestBody;
            entry.RequestBodyBytes = requestBodyBytes;
            entry.RequestBodyTruncated = requestBodyTruncated;
        }
        if (requestBody is { Length: > 0 }) TrackBodyBytes(requestBody.Length);
        EnqueueEvent("requestWillBeSent", BuildRequestWillBeSentJson(entry));
        return entry.Id;
    }

    internal void OnHandlerResponseReceived(
        string requestId,
        int statusCode,
        string statusText,
        string protocol,
        string? mimeType,
        List<KeyValuePair<string, string>> responseHeaders)
    {
        if (!_byId.TryGetValue(requestId, out var entry)) return;

        lock (entry.Sync)
        {
            entry.StatusCode = statusCode;
            entry.StatusText = statusText;
            entry.Protocol = protocol;
            entry.MimeType = mimeType;
            entry.ResourceType = NetworkEntry.ClassifyResourceType(mimeType, entry.Url);
            entry.HasHeaders = true;
            entry.ResponseHeaders.Clear();
            entry.ResponseHeaders.AddRange(responseHeaders);
            entry.ResponseReceivedEmitted = true;
        }
        EnqueueEvent("responseReceived", BuildResponseReceivedJson(entry));
    }

    internal void OnHandlerRequestFinished(
        string requestId,
        long responseBodyBytes,
        double durationMs,
        string? responseContentType,
        byte[]? responseBody,
        bool responseBodyTruncated)
    {
        if (!_byId.TryGetValue(requestId, out var entry)) return;

        lock (entry.Sync)
        {
            entry.ResponseBodyBytes = responseBodyBytes;
            entry.ResponseContentType = responseContentType;
            entry.ResponseBody = responseBody;
            entry.ResponseBodyTruncated = responseBodyTruncated;
            entry.Timing.TotalMs = durationMs;
            entry.Completed = true;
        }
        if (responseBody is { Length: > 0 }) TrackBodyBytes(responseBody.Length);
        EnqueueEvent("loadingFinished", BuildLoadingFinishedJson(entry));
    }

    internal void OnHandlerRequestFailed(string requestId, string errorText, bool canceled, double durationMs)
    {
        if (!_byId.TryGetValue(requestId, out var entry)) return;

        lock (entry.Sync)
        {
            entry.Failed = true;
            entry.Canceled = canceled;
            entry.ErrorText = errorText;
            entry.Timing.TotalMs = durationMs;
            entry.Completed = true;
        }
        EnqueueEvent("loadingFailed", BuildLoadingFailedJson(entry));
    }

    // ------------------------------------------------------------ 内部存储与协议方法

    NetworkEntry CreateEntry(string method, string url, string protocol, double startTsMs, long startTicks, bool managedByHandler, string? correlationKey)
    {
        string id = "req-" + Interlocked.Increment(ref _nextRequestSeq).ToString(CultureInfo.InvariantCulture);
        var entry = new NetworkEntry(id, startTsMs, startTicks)
        {
            Method = string.IsNullOrEmpty(method) ? "GET" : method,
            Protocol = protocol,
            ManagedByHandler = managedByHandler,
            CorrelationKey = correlationKey,
        };
        NetworkEntry.PopulateUrlParts(entry, url);
        entry.ResourceType = NetworkEntry.ClassifyResourceType(null, url);

        lock (_gate)
        {
            _byId[id] = entry;
            _entries.Enqueue(entry);
            TrimEntriesLocked();
        }
        return entry;
    }

    void TrimEntriesLocked()
    {
        int max = Volatile.Read(ref _maxEntries);
        while (_entries.Count > max)
        {
            var oldest = _entries.Dequeue();
            _byId.TryRemove(oldest.Id, out _);
            ReleaseEntryBodies(oldest);
        }
    }

    void TrackBodyBytes(long added)
    {
        if (added <= 0) return;
        lock (_gate)
        {
            _totalBodyBytes += added;
            if (_totalBodyBytes <= MaxTotalBodyBytes) return;
            foreach (var e in _entries)
            {
                if (_totalBodyBytes <= MaxTotalBodyBytes) break;
                ReleaseEntryBodies(e);
            }
        }
    }

    void ReleaseEntryBodies(NetworkEntry entry)
    {
        long freed = 0;
        lock (entry.Sync)
        {
            if (entry.RequestBody is { } req)
            {
                freed += req.Length;
                entry.RequestBody = null;
            }
            if (entry.ResponseBody is { } resp)
            {
                freed += resp.Length;
                entry.ResponseBody = null;
            }
        }
        if (freed > 0) _totalBodyBytes = Math.Max(0, _totalBodyBytes - freed);
    }

    JsonValue GetRequestsJson()
    {
        NetworkEntry[] snapshot;
        lock (_gate) snapshot = _entries.ToArray();
        var arr = new JsonArray();
        foreach (var entry in snapshot) arr.Add(BuildFullSummaryJson(entry));
        return new JsonObject
        {
            ["requests"] = arr,
            ["capturing"] = IsCapturing,
        };
    }

    JsonValue GetRequestBody(DevToolsCallContext ctx)
    {
        string id = ctx.GetString("requestId");
        if (!_byId.TryGetValue(id, out var entry))
            throw DevToolsProtocolException.InvalidParams($"Unknown requestId '{id}'.");

        lock (entry.Sync)
            return BuildBodyResultJson(entry.RequestBody, entry.RequestContentType, entry.RequestBodyBytes, entry.RequestBodyTruncated);
    }

    JsonValue GetResponseBody(DevToolsCallContext ctx)
    {
        string id = ctx.GetString("requestId");
        if (!_byId.TryGetValue(id, out var entry))
            throw DevToolsProtocolException.InvalidParams($"Unknown requestId '{id}'.");

        lock (entry.Sync)
            return BuildBodyResultJson(entry.ResponseBody, entry.ResponseContentType ?? entry.MimeType, entry.ResponseBodyBytes, entry.ResponseBodyTruncated);
    }

    JsonValue? SetCaptureOptions(DevToolsCallContext ctx)
    {
        if (ctx.Params["maxEntries"] is JsonNumber me && me.TryGetInt64(out long maxE) && maxE > 0)
        {
            Volatile.Write(ref _maxEntries, (int)Math.Clamp(maxE, 10, 5000));
            lock (_gate) TrimEntriesLocked();
        }
        if (ctx.Params["maxBodyBytes"] is JsonNumber mb && mb.TryGetInt64(out long maxB) && maxB >= 0)
            Volatile.Write(ref _maxBodyBytes, (int)Math.Clamp(maxB, 0, 8 * 1024 * 1024));
        if (ctx.Params["captureBodies"] is JsonBoolean cb)
            Volatile.Write(ref _captureBodies, cb.GetBoolean());
        return null;
    }

    static JsonObject BuildBodyResultJson(byte[]? data, string? contentType, long totalBytes, bool truncated)
    {
        var o = new JsonObject
        {
            ["available"] = data is not null,
            ["size"] = totalBytes,
            ["truncated"] = truncated,
        };
        if (contentType is not null) o["contentType"] = contentType;
        if (data is null)
        {
            o["body"] = "";
            o["base64Encoded"] = false;
            return o;
        }
        if (NetworkEntry.IsTextualContentType(contentType))
        {
            o["body"] = Encoding.UTF8.GetString(data);
            o["base64Encoded"] = false;
        }
        else
        {
            o["body"] = Convert.ToBase64String(data);
            o["base64Encoded"] = true;
        }
        return o;
    }

    static JsonObject BuildRequestWillBeSentJson(NetworkEntry entry)
    {
        lock (entry.Sync)
        {
            var o = new JsonObject
            {
                ["requestId"] = entry.Id,
                ["method"] = entry.Method,
                ["url"] = entry.Url,
                ["protocol"] = entry.Protocol,
                ["resourceType"] = entry.ResourceType,
                ["timestamp"] = entry.Timing.StartTimestampMs,
                ["hasHeaders"] = entry.HasHeaders,
                ["hasRequestBody"] = entry.RequestBody is { Length: > 0 },
                ["requestBodyBytes"] = entry.RequestBodyBytes,
            };
            if (entry.RequestHeaders.Count > 0)
                o["requestHeaders"] = HeadersToJson(entry.RequestHeaders);
            return o;
        }
    }

    static JsonObject BuildResponseReceivedJson(NetworkEntry entry)
    {
        lock (entry.Sync)
        {
            var o = new JsonObject
            {
                ["requestId"] = entry.Id,
                ["status"] = entry.StatusCode,
                ["protocol"] = entry.Protocol,
                ["resourceType"] = entry.ResourceType,
                ["hasHeaders"] = entry.HasHeaders,
                ["timing"] = TimingToJson(entry.Timing),
            };
            if (entry.StatusText is not null) o["statusText"] = entry.StatusText;
            if (entry.MimeType is not null) o["mimeType"] = entry.MimeType;
            if (entry.ResponseHeaders.Count > 0)
                o["responseHeaders"] = HeadersToJson(entry.ResponseHeaders);
            return o;
        }
    }

    static JsonObject BuildLoadingFinishedJson(NetworkEntry entry)
    {
        lock (entry.Sync)
        {
            return new JsonObject
            {
                ["requestId"] = entry.Id,
                ["method"] = entry.Method,
                ["url"] = entry.Url,
                ["status"] = entry.StatusCode,
                ["protocol"] = entry.Protocol,
                ["resourceType"] = entry.ResourceType,
                ["encodedDataLength"] = entry.ResponseBodyBytes,
                ["durationMs"] = Math.Round(entry.Timing.TotalMs, 2),
                ["hasRequestBody"] = entry.RequestBody is { Length: > 0 },
                ["hasResponseBody"] = entry.ResponseBody is { Length: > 0 },
                ["timing"] = TimingToJson(entry.Timing),
            };
        }
    }

    static JsonObject BuildLoadingFailedJson(NetworkEntry entry)
    {
        lock (entry.Sync)
        {
            return new JsonObject
            {
                ["requestId"] = entry.Id,
                ["errorText"] = entry.ErrorText ?? "Request failed",
                ["canceled"] = entry.Canceled,
                ["durationMs"] = Math.Round(entry.Timing.TotalMs, 2),
                ["timing"] = TimingToJson(entry.Timing),
            };
        }
    }

    static JsonObject BuildFullSummaryJson(NetworkEntry entry)
    {
        lock (entry.Sync)
        {
            var o = new JsonObject
            {
                ["requestId"] = entry.Id,
                ["method"] = entry.Method,
                ["url"] = entry.Url,
                ["protocol"] = entry.Protocol,
                ["status"] = entry.StatusCode,
                ["resourceType"] = entry.ResourceType,
                ["timestamp"] = entry.Timing.StartTimestampMs,
                ["durationMs"] = Math.Round(entry.Timing.TotalMs, 2),
                ["requestBodyBytes"] = entry.RequestBodyBytes,
                ["encodedDataLength"] = entry.ResponseBodyBytes,
                ["completed"] = entry.Completed,
                ["failed"] = entry.Failed,
                ["canceled"] = entry.Canceled,
                ["hasHeaders"] = entry.HasHeaders,
                ["hasRequestBody"] = entry.RequestBody is { Length: > 0 },
                ["hasResponseBody"] = entry.ResponseBody is { Length: > 0 },
                ["timing"] = TimingToJson(entry.Timing),
            };
            if (entry.StatusText is not null) o["statusText"] = entry.StatusText;
            if (entry.MimeType is not null) o["mimeType"] = entry.MimeType;
            if (entry.ErrorText is not null) o["errorText"] = entry.ErrorText;
            if (entry.RequestHeaders.Count > 0) o["requestHeaders"] = HeadersToJson(entry.RequestHeaders);
            if (entry.ResponseHeaders.Count > 0) o["responseHeaders"] = HeadersToJson(entry.ResponseHeaders);
            return o;
        }
    }

    static JsonArray HeadersToJson(List<KeyValuePair<string, string>> headers)
    {
        var arr = new JsonArray();
        foreach (var kv in headers)
            arr.Add(new JsonObject { ["name"] = kv.Key, ["value"] = kv.Value });
        return arr;
    }

    static JsonObject TimingToJson(NetworkTiming t) => new()
    {
        ["queuedMs"] = Math.Round(t.QueuedMs, 2),
        ["dnsMs"] = Math.Round(t.DnsMs, 2),
        ["connectMs"] = Math.Round(t.ConnectMs, 2),
        ["tlsMs"] = Math.Round(t.TlsMs, 2),
        ["sendMs"] = Math.Round(t.SendMs, 2),
        ["waitMs"] = Math.Round(t.WaitMs, 2),
        ["receiveMs"] = Math.Round(t.ReceiveMs, 2),
        ["totalMs"] = Math.Round(t.TotalMs, 2),
    };

    // ------------------------------------------------------------ 异步有序发件队列（不阻塞 HTTP 线程）

    void EnqueueEvent(string eventName, JsonObject payload)
    {
        if (!IsEnabled) return;
        bool startDrain = false;
        lock (_gate)
        {
            if (_outbox.Count >= MaxOutboxSize) _outbox.Dequeue();
            _outbox.Enqueue(new OutgoingEvent(eventName, payload));
            if (!_draining)
            {
                _draining = true;
                startDrain = true;
            }
        }
        if (startDrain)
            ThreadPool.UnsafeQueueUserWorkItem(s_drainCallback, this, preferLocal: false);
    }

    void DrainOwned()
    {
        for (int sent = 0; ; sent++)
        {
            OutgoingEvent item;
            lock (_gate)
            {
                if (_outbox.Count == 0)
                {
                    _draining = false;
                    return;
                }
                if (sent == 128)
                {
                    ThreadPool.UnsafeQueueUserWorkItem(s_drainCallback, this, preferLocal: false);
                    return;
                }
                item = _outbox.Dequeue();
            }
            try
            {
                Emit(item.EventName, item.Payload);
            }
            catch (Exception)
            {
                // 忽略传输异常
            }
        }
    }
}
