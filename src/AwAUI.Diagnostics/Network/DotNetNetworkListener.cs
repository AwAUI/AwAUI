using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Network;

/// <summary>
/// 100% Native AOT 安全的 .NET 全进程 HTTP 请求监听器（零反射）。
/// <para>
/// 结合 <see cref="ActivityListener"/>（<c>System.Net.Http</c>）与 <see cref="EventListener"/>
/// （<c>System.Net.Http</c> / <c>System.Net.NameResolution</c> / <c>System.Net.Sockets</c> / <c>System.Net.Security</c>），
/// 无需修改任何业务代码即可自动拦截进程内所有 <see cref="System.Net.Http.HttpClient"/> / <c>SocketsHttpHandler</c> / gRPC 请求，
/// 并采集浏览器级 Waterfall 阶段耗时（DNS / TCP / TLS / Send / TTFB / Download）。
/// </para>
/// <para>
/// <b>严格懒激活</b>：仅在 <see cref="NetworkDevToolsDomain.OnEnabled"/> 时实例化，在 <see cref="NetworkDevToolsDomain.OnDisabled"/>
/// 时立即 <see cref="Dispose"/> 并卸载所有订阅，未打开 Network 面板时完全零开销。
/// </para>
/// </summary>
internal sealed class DotNetNetworkListener : IDisposable
{
    readonly NetworkDevToolsDomain _domain;
    readonly ActivityListener _activityListener;
    readonly HttpEventListener _eventListener;
    readonly ConcurrentDictionary<string, string> _correlationToRequestId = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<Guid, string> _eventActivityToRequestId = new();
    volatile bool _disposed;

    public DotNetNetworkListener(NetworkDevToolsDomain domain)
    {
        _domain = domain ?? throw new ArgumentNullException(nameof(domain));
        _activityListener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "System.Net.Http",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = OnActivityStarted,
            ActivityStopped = OnActivityStopped,
        };
        ActivitySource.AddActivityListener(_activityListener);
        _eventListener = new HttpEventListener(this);
    }

    void OnActivityStarted(Activity activity)
    {
        if (_disposed) return;
        if (activity.OperationName != "System.Net.Http.HttpRequestOut") return;
        try
        {
            string? activityKey = activity.Id;
            if (string.IsNullOrEmpty(activityKey)) return;

            // 若当前请求已被 DevToolsHttpHandler 捕获，只需关联 ActivityId，不重复创建条目
            if (NetworkCaptureGate.CurrentHandlerRequestId.Value is { } handlerReqId)
            {
                _correlationToRequestId[activityKey] = handlerReqId;
                return;
            }

            string method = "GET";
            string? urlFull = null;
            string? serverAddress = null;
            int serverPort = 0;
            foreach (var kv in activity.TagObjects)
            {
                if (kv.Value is null) continue;
                switch (kv.Key)
                {
                    case "http.request.method": method = kv.Value.ToString() ?? "GET"; break;
                    case "url.full": urlFull = kv.Value.ToString(); break;
                    case "server.address": serverAddress = kv.Value.ToString(); break;
                    case "server.port": serverPort = ConvertTagInt(kv.Value); break;
                }
            }
            string url = !string.IsNullOrEmpty(urlFull)
                ? urlFull
                : (string.IsNullOrEmpty(serverAddress) ? "" : (serverPort > 0 ? $"https://{serverAddress}:{serverPort}/" : $"https://{serverAddress}/"));
            double startTsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long startTicks = Stopwatch.GetTimestamp();

            string reqId = _domain.OnListenerRequestStarted(activityKey, method, url, startTsMs, startTicks);
            _correlationToRequestId[activityKey] = reqId;
        }
        catch (Exception)
        {
            // 诊断绝不向业务代码抛异常
        }
    }

    void OnActivityStopped(Activity activity)
    {
        if (_disposed) return;
        if (activity.OperationName != "System.Net.Http.HttpRequestOut") return;
        try
        {
            string? activityKey = activity.Id;
            if (string.IsNullOrEmpty(activityKey)) return;
            if (!_correlationToRequestId.TryRemove(activityKey, out string? reqId)) return;

            string? method = null;
            string? urlFull = null;
            string? serverAddress = null;
            int serverPort = 0;
            int statusCode = 0;
            string? protocolVersion = null;
            string? errorType = null;
            foreach (var kv in activity.TagObjects)
            {
                if (kv.Value is null) continue;
                switch (kv.Key)
                {
                    case "http.request.method": method = kv.Value.ToString(); break;
                    case "url.full": urlFull = kv.Value.ToString(); break;
                    case "server.address": serverAddress = kv.Value.ToString(); break;
                    case "server.port": serverPort = ConvertTagInt(kv.Value); break;
                    case "http.response.status_code": statusCode = ConvertTagInt(kv.Value); break;
                    case "network.protocol.version": protocolVersion = kv.Value.ToString(); break;
                    case "error.type": errorType = kv.Value.ToString(); break;
                }
            }
            string? url = !string.IsNullOrEmpty(urlFull)
                ? urlFull
                : (string.IsNullOrEmpty(serverAddress) ? null : (serverPort > 0 ? $"https://{serverAddress}:{serverPort}/" : $"https://{serverAddress}/"));
            string? protocol = protocolVersion switch
            {
                "1.1" => "HTTP/1.1",
                "2" or "2.0" => "HTTP/2.0",
                "3" or "3.0" => "HTTP/3.0",
                "1.0" => "HTTP/1.0",
                { Length: > 0 } v => "HTTP/" + v,
                _ => null,
            };
            string? errorText = activity.Status == ActivityStatusCode.Error
                ? (activity.StatusDescription ?? errorType ?? "Request failed")
                : errorType;
            double durationMs = activity.Duration.TotalMilliseconds;

            _domain.OnListenerActivityStopped(reqId, method, url, statusCode, protocol, errorText, durationMs);
        }
        catch (Exception)
        {
            // 忽略诊断异常
        }
    }

    void OnEventWritten(EventWrittenEventArgs e)
    {
        if (_disposed) return;
        string sourceName = e.EventSource.Name;
        string? eventName = e.EventName;
        if (string.IsNullOrEmpty(eventName)) return;

        try
        {
            string? reqId = ResolveRequestId(e.ActivityId);
            if (reqId is null) return;
            long nowTicks = Stopwatch.GetTimestamp();

            if (sourceName == "System.Net.Http")
            {
                switch (eventName)
                {
                    case "RequestStart":
                    {
                        string scheme = PayloadString(e, 0) ?? "http";
                        string host = PayloadString(e, 1) ?? "";
                        int port = PayloadInt(e, 2);
                        string pathAndQuery = PayloadString(e, 3) ?? "/";
                        int vMajor = PayloadInt(e, 4);
                        int vMinor = PayloadInt(e, 5);
                        string protocol = vMajor > 0 ? NetworkEntry.FormatHttpVersion(vMajor, vMinor) : "HTTP/1.1";
                        string url = BuildUrl(scheme, host, port, pathAndQuery);

                        if (e.ActivityId != Guid.Empty) _eventActivityToRequestId[e.ActivityId] = reqId;
                        _domain.OnListenerEventTiming(reqId, eventName, nowTicks, url: url, protocol: protocol);
                        break;
                    }
                    case "RequestStop":
                    {
                        _domain.OnListenerEventTiming(reqId, eventName, nowTicks);
                        if (e.ActivityId != Guid.Empty) _eventActivityToRequestId.TryRemove(e.ActivityId, out _);
                        break;
                    }
                    case "RequestFailed":
                    {
                        string? err = PayloadString(e, 0);
                        _domain.OnListenerEventTiming(reqId, eventName, nowTicks, errorText: err);
                        if (e.ActivityId != Guid.Empty) _eventActivityToRequestId.TryRemove(e.ActivityId, out _);
                        break;
                    }
                    case "RequestHeadersStart":
                    case "RequestHeadersStop":
                    case "RequestContentStart":
                    case "RequestContentStop":
                    case "ResponseHeadersStart":
                    case "ResponseHeadersStop":
                    case "ResponseContentStart":
                    case "ResponseContentStop":
                    case "ConnectionEstablished":
                    {
                        int statusCode = eventName == "ResponseHeadersStop" ? PayloadInt(e, 0) : 0;
                        _domain.OnListenerEventTiming(reqId, eventName, nowTicks, statusCode: statusCode);
                        break;
                    }
                }
            }
            else
            {
                if (sourceName == "System.Net.NameResolution" && eventName is "ResolutionStart" or "ResolutionStop")
                    _domain.OnListenerEventTiming(reqId, eventName, nowTicks);
                else if (sourceName == "System.Net.Sockets" && eventName is "ConnectStart" or "ConnectStop")
                    _domain.OnListenerEventTiming(reqId, eventName, nowTicks);
                else if (sourceName == "System.Net.Security" && eventName is "HandshakeStart" or "HandshakeStop")
                    _domain.OnListenerEventTiming(reqId, eventName, nowTicks);
            }
        }
        catch (Exception)
        {
            // 诊断绝不向业务代码抛异常
        }
    }

    string? ResolveRequestId(Guid eventActivityId)
    {
        if (NetworkCaptureGate.CurrentHandlerRequestId.Value is { Length: > 0 } handlerId)
            return handlerId;
        for (var act = Activity.Current; act is not null; act = act.Parent)
        {
            if (act.Id is { Length: > 0 } actId && _correlationToRequestId.TryGetValue(actId, out string? byAct))
                return byAct;
        }
        if (eventActivityId != Guid.Empty && _eventActivityToRequestId.TryGetValue(eventActivityId, out string? byEvt))
            return byEvt;
        return null;
    }

    static int ConvertTagInt(object value) => value switch
    {
        int i => i,
        long l => (int)l,
        _ => int.TryParse(value.ToString(), out int parsed) ? parsed : 0,
    };

    static string BuildUrl(string scheme, string host, int port, string pathAndQuery)
    {
        if (string.IsNullOrEmpty(host)) return pathAndQuery;
        bool defaultPort = (scheme == "http" && port == 80) || (scheme == "https" && port == 443) || port <= 0;
        string p = string.IsNullOrEmpty(pathAndQuery) ? "/" : (pathAndQuery[0] == '/' ? pathAndQuery : "/" + pathAndQuery);
        return defaultPort ? $"{scheme}://{host}{p}" : $"{scheme}://{host}:{port}{p}";
    }

    static string? PayloadString(EventWrittenEventArgs e, int index)
    {
        var p = e.Payload;
        if (p is null || index < 0 || index >= p.Count) return null;
        return p[index]?.ToString();
    }

    static int PayloadInt(EventWrittenEventArgs e, int index)
    {
        var p = e.Payload;
        if (p is null || index < 0 || index >= p.Count || p[index] is null) return 0;
        return p[index] switch
        {
            int i => i,
            byte b => b,
            short s => s,
            long l => (int)l,
            _ => int.TryParse(p[index]?.ToString(), out int v) ? v : 0,
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activityListener.Dispose();
        _eventListener.Dispose();
        _correlationToRequestId.Clear();
        _eventActivityToRequestId.Clear();
    }

    sealed class HttpEventListener : EventListener
    {
        readonly object _sourcesGate = new();
        readonly List<EventSource> _enabledSources = new();
        DotNetNetworkListener? _owner;
        volatile bool _disposed;

        public HttpEventListener(DotNetNetworkListener owner)
        {
            _owner = owner;
            // Base ctor may already have observed EventSources before _owner was set;
            // they are already enabled via OnEventSourceCreated.
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (_disposed) return;
            if (eventSource.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Sockets" or "System.Net.Security")
            {
                try
                {
                    EnableEvents(eventSource, EventLevel.Informational);
                    lock (_sourcesGate) _enabledSources.Add(eventSource);
                }
                catch (Exception)
                {
                    // 忽略单个 EventSource 启用异常
                }
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (_disposed) return;
            _owner?.OnEventWritten(eventData);
        }

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner = null;
            List<EventSource> snapshot;
            lock (_sourcesGate)
            {
                snapshot = new List<EventSource>(_enabledSources);
                _enabledSources.Clear();
            }
            foreach (var src in snapshot)
            {
                try { DisableEvents(src); }
                catch (Exception) { }
            }
            base.Dispose();
        }
    }
}
