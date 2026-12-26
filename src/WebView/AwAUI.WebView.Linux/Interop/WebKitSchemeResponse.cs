using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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
            try { body = WebResourceContentHelper.ReadBody(response); }
            catch { return Error(500); }
            return new WebKitSchemeResponse(
                body,
                response.StatusCode,
                ReasonFor(response.StatusCode, response.ReasonPhrase),
                IsHeaderSafe(response.ContentType) ? response.ContentType : "application/octet-stream",
                FilterHeaders(response));
        }
    }

    internal static IReadOnlyList<KeyValuePair<string, string>> FilterHeaders(WebResourceResponse response)
    {
        var entries = response.GetAllHeaderEntries();
        if (entries.Count == 0) return [];
        var headers = new List<KeyValuePair<string, string>>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var header = entries[i];
            // Content-Type is set through its own API; CR/LF or NUL would corrupt the header block.
            if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                || header.Key.Length == 0 || header.Key.IndexOf(':') >= 0
                || !IsHeaderSafe(header.Key) || !IsHeaderSafe(header.Value))
                continue;
            headers.Add(header);
        }
        return headers;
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

    static bool IsHeaderSafe(string value) => WebResourceContentHelper.IsHeaderSafe(value);

    /// <summary>Reads the rest of the body. Public MemoryStream buffers are used in place without a copy.</summary>
    internal static ArraySegment<byte> ReadAll(Stream content) => WebResourceContentHelper.ReadToEnd(content);
}

/// <summary>
/// 纯托管流式读取状态机（驱动 Linux 自定义 <c>GInputStream</c> 子类的 <c>read_fn</c>/<c>close_fn</c>，跨平台可测）：
/// 严格执行 <see cref="WebResourceResponse.ContentLength"/> 边界、提前 EOF 报错、取消感知与单次释放。
/// </summary>
internal sealed class WebKitManagedInputStreamState : IDisposable
{
    readonly object _gate = new();
    readonly WebResourceResponse _response;
    readonly Stream _stream;
    readonly long? _contentLength;
    readonly long _initialStreamLength;
    readonly CancellationToken _ct;
    readonly CancellationTokenRegistration _cancelRegistration;
    long _position;
    long _remaining;
    bool _faulted;
    bool _closed;
    bool _reading;
    bool _cancelRequested;
    bool _disposed;

    public WebKitManagedInputStreamState(WebResourceResponse response, CancellationToken ct = default)
    {
        _response = response ?? throw new ArgumentNullException(nameof(response));
        _stream = response.Content;
        _contentLength = response.ContentLength;
        _remaining = _contentLength ?? 0;
        _initialStreamLength = ComputeInitialStreamLength(_stream, _contentLength);
        _ct = ct;
        if (ct.CanBeCanceled)
        {
            _cancelRegistration = ct.UnsafeRegister(static state => ((WebKitManagedInputStreamState)state!).OnCancelled(), this);
        }
    }

    static long ComputeInitialStreamLength(Stream stream, long? contentLength)
    {
        if (contentLength.HasValue) return contentLength.Value;
        try
        {
            if (stream.CanSeek) return Math.Max(0, stream.Length - stream.Position);
        }
        catch { }
        return -1;
    }

    /// <summary>传给 WebKit 的 <c>stream_length</c>（未知长度返回 -1）。</summary>
    public long WebKitStreamLength => _initialStreamLength;

    public nint Read(Span<byte> destination, bool nativeCancelled, out string? errorMessage)
    {
        errorMessage = null;
        if (destination.Length == 0)
        {
            lock (_gate)
            {
                if (_closed || _faulted || _cancelRequested || nativeCancelled || _ct.IsCancellationRequested)
                {
                    errorMessage = "Resource response stream was cancelled.";
                    return -1;
                }
            }
            return 0;
        }

        int want;
        lock (_gate)
        {
            if (_closed || _faulted || _cancelRequested || nativeCancelled || _ct.IsCancellationRequested)
            {
                errorMessage = _faulted ? "Resource response stream is closed or faulted." : "Resource response stream was cancelled.";
                return -1;
            }
            if (_reading)
            {
                errorMessage = "Concurrent read on response stream is not supported.";
                return -1;
            }
            if (_contentLength.HasValue && _remaining == 0) return 0;
            want = _contentLength.HasValue
                ? (int)Math.Min(destination.Length, _remaining)
                : destination.Length;
            _reading = true;
        }

        bool disposeNow = false;
        try
        {
            int n = _stream.Read(destination.Slice(0, want));
            if (_contentLength.HasValue)
            {
                if (n <= 0)
                {
                    long pos;
                    lock (_gate)
                    {
                        _faulted = true;
                        pos = _position;
                    }
                    errorMessage = $"Response stream ended prematurely after {pos} of {_contentLength.Value} bytes.";
                    return -1;
                }
                lock (_gate)
                {
                    _remaining -= n;
                    _position += n;
                }
                return n;
            }
            else
            {
                if (n > 0)
                {
                    lock (_gate) _position += n;
                }
                return n;
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _faulted = true;
            }
            errorMessage = ex.Message;
            return -1;
        }
        finally
        {
            lock (_gate)
            {
                _reading = false;
                if ((_closed || _cancelRequested) && !_disposed)
                {
                    _closed = true;
                    _disposed = true;
                    disposeNow = true;
                }
            }
            if (disposeNow) DisposeResponseOnce();
        }
    }

    void OnCancelled()
    {
        bool disposeNow = false;
        lock (_gate)
        {
            _cancelRequested = true;
            _closed = true;
            if (!_reading && !_disposed)
            {
                _disposed = true;
                disposeNow = true;
            }
        }
        if (disposeNow) DisposeResponseOnce();
    }

    public void Close()
    {
        bool disposeNow = false;
        lock (_gate)
        {
            _closed = true;
            if (!_reading && !_disposed)
            {
                _disposed = true;
                disposeNow = true;
            }
        }
        if (disposeNow) DisposeResponseOnce();
    }

    void DisposeResponseOnce()
    {
        _cancelRegistration.Unregister();
        try { _response.Dispose(); } catch { }
    }

    public void Dispose() => Close();
}

/// <summary>
/// 动态注册的 GIO <c>GInputStream</c> 子类，将 <see cref="WebResourceResponse"/> 按需流式喂给 WebKitGTK，
/// 由 GIO 内置线程池调用 <c>read_fn</c>/<c>close_fn</c> 而不阻塞 GLib 主循环。
/// </summary>
internal static unsafe class WebKitManagedInputStream
{
    static readonly object s_typeGate = new();
    static nuint s_managedStreamType;
    static uint s_stateQuark;
    static uint s_errorDomain;
    static uint s_gobjectClassSize;

    public static IntPtr Create(WebResourceResponse response, CancellationToken ct, out long streamLength)
    {
        streamLength = -1;
        if (!WebKitGtkNative.SupportsUriSchemeStreamingResponse) return IntPtr.Zero;
        nuint type = EnsureRegistered();
        if (type == 0) return IntPtr.Zero;

        IntPtr instance = WebKitGtkNative.g_object_new_with_properties != null
            ? WebKitGtkNative.g_object_new_with_properties(type, 0, IntPtr.Zero, IntPtr.Zero)
            : WebKitGtkNative.g_object_newv(type, 0, IntPtr.Zero);
        if (instance == IntPtr.Zero) return IntPtr.Zero;

        var state = new WebKitManagedInputStreamState(response, ct);
        streamLength = state.WebKitStreamLength;
        var handle = GCHandle.Alloc(state, GCHandleType.Normal);
        WebKitGtkNative.g_object_set_qdata_full(
            instance,
            s_stateQuark,
            GCHandle.ToIntPtr(handle),
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&OnDestroyState);
        return instance;
    }

    static nuint EnsureRegistered()
    {
        if (s_managedStreamType != 0) return s_managedStreamType;
        lock (s_typeGate)
        {
            if (s_managedStreamType != 0) return s_managedStreamType;
            nuint parentType = WebKitGtkNative.g_input_stream_get_type();
            if (parentType == 0) return 0;
            nuint gobjectType = WebKitGtkNative.g_type_parent(parentType);
            if (gobjectType == 0) return 0;

            GTypeQuery objQuery = default;
            WebKitGtkNative.g_type_query(gobjectType, &objQuery);
            GTypeQuery streamQuery = default;
            WebKitGtkNative.g_type_query(parentType, &streamQuery);
            if (objQuery.ClassSize == 0 || streamQuery.ClassSize < objQuery.ClassSize + (uint)(3 * IntPtr.Size) || streamQuery.InstanceSize == 0)
                return 0;

            s_gobjectClassSize = objQuery.ClassSize;
            fixed (byte* qName = "awaui-managed-input-stream-state\0"u8)
                s_stateQuark = WebKitGtkNative.g_quark_from_string(qName);
            fixed (byte* dName = "awaui-managed-input-stream-error\0"u8)
                s_errorDomain = WebKitGtkNative.g_quark_from_string(dName);

            fixed (byte* typeName = "AwAUIManagedInputStream\0"u8)
            {
                s_managedStreamType = WebKitGtkNative.g_type_register_static_simple(
                    parentType,
                    typeName,
                    streamQuery.ClassSize,
                    (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnClassInit,
                    streamQuery.InstanceSize,
                    IntPtr.Zero,
                    0);
            }
            return s_managedStreamType;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnClassInit(IntPtr gClass, IntPtr classData)
    {
        // GInputStreamClass layout: { GObjectClass parent_class; read_fn; skip; close_fn; ... }
        byte* p = (byte*)gClass + s_gobjectClassSize;
        *(IntPtr*)(p + 0 * IntPtr.Size) = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, IntPtr, IntPtr*, nint>)&OnRead;
        *(IntPtr*)(p + 2 * IntPtr.Size) = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, int>)&OnClose;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static nint OnRead(IntPtr stream, byte* buffer, nuint count, IntPtr cancellable, IntPtr* error)
    {
        try
        {
            IntPtr data = WebKitGtkNative.g_object_get_qdata(stream, s_stateQuark);
            if (data == IntPtr.Zero || GCHandle.FromIntPtr(data).Target is not WebKitManagedInputStreamState state)
                return 0;
            bool nativeCancelled = cancellable != IntPtr.Zero
                && WebKitGtkNative.g_cancellable_is_cancelled != null
                && WebKitGtkNative.g_cancellable_is_cancelled(cancellable) != 0;
            int maxRead = (int)Math.Min(count, int.MaxValue);
            nint result = state.Read(new Span<byte>(buffer, maxRead), nativeCancelled, out string? errorMessage);
            if (result < 0 && error != null && WebKitGtkNative.g_error_new_literal != null)
            {
                fixed (byte* msg = Encoding.UTF8.GetBytes((errorMessage ?? "Stream read failed.") + "\0"))
                    *error = WebKitGtkNative.g_error_new_literal(s_errorDomain, 1, msg);
            }
            return result;
        }
        catch
        {
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int OnClose(IntPtr stream, IntPtr cancellable, IntPtr* error)
    {
        try
        {
            IntPtr data = WebKitGtkNative.g_object_get_qdata(stream, s_stateQuark);
            if (data != IntPtr.Zero && GCHandle.FromIntPtr(data).Target is WebKitManagedInputStreamState state)
                state.Close();
        }
        catch { }
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnDestroyState(IntPtr data)
    {
        if (data == IntPtr.Zero) return;
        try
        {
            var handle = GCHandle.FromIntPtr(data);
            if (handle.Target is WebKitManagedInputStreamState state)
                state.Dispose();
            handle.Free();
        }
        catch { }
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
