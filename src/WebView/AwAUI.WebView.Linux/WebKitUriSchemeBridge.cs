using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.WebView.Linux.Interop;

namespace AwAUI.WebView.Linux;

/// <summary>
/// Serves custom schemes (<see cref="WebViewCreationOptions.CustomSchemes"/>) through <see cref="WebResourceHandler"/>s.
/// A scheme is registered once per <c>WebKitWebContext</c>; requests are routed to the owning view's handlers.
/// All GLib/WebKit calls happen on the main loop thread; handlers that finish later complete via <c>g_idle_add</c>.
/// </summary>
internal static unsafe class WebKitUriSchemeBridge
{
    const int SOUP_MESSAGE_HEADERS_RESPONSE = 1;
    const int RequestBodyChunkBytes = 64 * 1024;

    static readonly IntPtr s_onRequestPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnRequest;
    static readonly IntPtr s_onIdleFinishPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int>)&OnIdleFinish;
    static readonly object s_gate = new();
    static readonly HashSet<(IntPtr Context, string Scheme)> s_registered = new();

    /// <summary>
    /// Registers schemes and their security policy on <paramref name="context"/>. Call it before the first load;
    /// WebKit only allows a scheme handler to be installed once per context, so repeats are ignored.
    /// </summary>
    internal static void Register(IntPtr context, IReadOnlyList<WebKitSchemeRegistration> schemes)
    {
        if (context == IntPtr.Zero || schemes.Count == 0 || !WebKitGtkNative.SupportsUriSchemes) return;
        IntPtr security = WebKitGtkNative.webkit_web_context_get_security_manager != null
            ? WebKitGtkNative.webkit_web_context_get_security_manager(context)
            : IntPtr.Zero;
        lock (s_gate)
        {
            for (int i = 0; i < schemes.Count; i++)
            {
                var scheme = schemes[i];
                if (!s_registered.Add((context, scheme.Scheme))) continue;
                fixed (byte* name = Encoding.UTF8.GetBytes(scheme.Scheme + "\0"))
                {
                    if (security != IntPtr.Zero)
                    {
                        if (scheme.Secure && WebKitGtkNative.webkit_security_manager_register_uri_scheme_as_secure != null)
                            WebKitGtkNative.webkit_security_manager_register_uri_scheme_as_secure(security, name);
                        if (scheme.CorsEnabled && WebKitGtkNative.webkit_security_manager_register_uri_scheme_as_cors_enabled != null)
                            WebKitGtkNative.webkit_security_manager_register_uri_scheme_as_cors_enabled(security, name);
                    }
                    // The context keeps the handler for its lifetime; no user data, so no destroy notify.
                    WebKitGtkNative.webkit_web_context_register_uri_scheme(context, name, s_onRequestPtr, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnRequest(IntPtr request, IntPtr userData)
    {
        if (request == IntPtr.Zero) return;
        try
        {
            Dispatch(request);
        }
        catch
        {
            // Every request must be finished exactly once; Dispatch only throws before it finishes.
            try { FinishBuffered(request, WebKitSchemeResponse.Error(500)); } catch { }
        }
    }

    static void Dispatch(IntPtr request)
    {
        string url = WebKitGtkNative.ReadUtf8(WebKitGtkNative.webkit_uri_scheme_request_get_uri(request));
        string method = WebKitGtkNative.webkit_uri_scheme_request_get_http_method != null
            ? WebKitGtkNative.ReadUtf8(WebKitGtkNative.webkit_uri_scheme_request_get_http_method(request))
            : string.Empty;
        if (method.Length == 0) method = "GET";
        IntPtr webView = WebKitGtkNative.webkit_uri_scheme_request_get_web_view(request);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !LinuxWebViewInstance.TryGetResourceHandler(webView, uri.Scheme, out var handler, out string currentUri, out CancellationToken ct, out IntPtr cancellable))
        {
            FinishBuffered(request, WebKitSchemeResponse.Error(404));
            return;
        }

        if (uri.OriginalString.Length > WebResourceRequest.MaxUriLength)
        {
            FinishBuffered(request, WebKitSchemeResponse.Error(400));
            return;
        }

        var headers = ReadRequestHeaderEntries(request);
        bool isMainFrame = string.Equals(currentUri, url, StringComparison.Ordinal);

        // Request body: if WebKitGTK 2.40+ exposes a GInputStream, ref it and read off the main loop before invoking the handler.
        IntPtr nativeBodyStream = IntPtr.Zero;
        Stream? syncBody = null;
        long? syncBodyLength = null;
        if (WebKitGtkNative.SupportsUriSchemeRequestBody)
        {
            nativeBodyStream = WebKitGtkNative.webkit_uri_scheme_request_get_http_body(request);
            if (nativeBodyStream != IntPtr.Zero)
            {
                WebKitGtkNative.g_object_ref(nativeBodyStream);
            }
            else
            {
                long? headerLen = WebResourceContentHelper.TryParseContentLength(headers);
                if (headerLen is > 0)
                {
                    syncBody = null;
                    syncBodyLength = null;
                }
                else
                {
                    syncBody = Stream.Null;
                    syncBodyLength = 0;
                }
            }
        }

        if (nativeBodyStream != IntPtr.Zero)
        {
            WebKitGtkNative.g_object_ref(request);
            IntPtr refCancellable = cancellable != IntPtr.Zero ? WebKitGtkNative.g_object_ref(cancellable) : IntPtr.Zero;
            _ = RunWithNativeBodyAsync(request, handler, uri, method, headers, isMainFrame, nativeBodyStream, refCancellable, ct);
            return;
        }

        Task<WebResourceResponse?> pending;
        try
        {
            var resourceRequest = new WebResourceRequest(uri, method, headers, isMainFrame, syncBody, syncBodyLength);
            pending = handler.HandleAsync(resourceRequest, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (ArgumentException)
        {
            FinishBuffered(request, WebKitSchemeResponse.Error(400));
            return;
        }
        catch
        {
            FinishBuffered(request, WebKitSchemeResponse.Error(500));
            return;
        }

        if (pending.IsCompleted)
        {
            CompleteSynchronously(request, pending, ct);
            return;
        }

        // Keep the request alive until the handler is done, then finish it back on the main loop.
        WebKitGtkNative.g_object_ref(request);
        _ = CompleteLaterAsync(request, pending, ct);
    }

    static void CompleteSynchronously(IntPtr request, Task<WebResourceResponse?> pending, CancellationToken ct)
    {
        if (WebKitGtkNative.SupportsUriSchemeStreamingResponse)
        {
            WebResourceResponse? response;
            try { response = pending.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch { FinishBuffered(request, WebKitSchemeResponse.Error(500)); return; }

            if (ct.IsCancellationRequested)
            {
                try { response?.Dispose(); } catch { }
                return;
            }
            if (response is null)
            {
                FinishBuffered(request, WebKitSchemeResponse.Error(404));
                return;
            }
            FinishStreaming(request, response, ct);
            return;
        }

        if (ct.IsCancellationRequested)
        {
            DisposeCompletedTaskResponse(pending);
            return;
        }
        FinishBuffered(request, WebKitSchemeResponse.FromCompletedTask(pending));
    }

    static async Task RunWithNativeBodyAsync(
        IntPtr request,
        WebResourceHandler handler,
        Uri uri,
        string method,
        List<KeyValuePair<string, string>>? headers,
        bool isMainFrame,
        IntPtr nativeBodyStream,
        IntPtr refCancellable,
        CancellationToken ct)
    {
        PendingFinish? finish = null;
        try
        {
            var (bodyContent, bodyLength) = await Task.Run(() => ReadGInputStream(nativeBodyStream, refCancellable, ct)).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                finish = PendingFinish.Cancelled(request);
                return;
            }

            var resourceRequest = new WebResourceRequest(uri, method, headers, isMainFrame, bodyContent, bodyLength);
            var pending = handler.HandleAsync(resourceRequest, ct);
            finish = await ResolvePendingAsync(request, pending, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            finish = PendingFinish.Cancelled(request);
        }
        catch
        {
            finish = ct.IsCancellationRequested
                ? PendingFinish.Cancelled(request)
                : PendingFinish.Buffered(request, WebKitSchemeResponse.Error(500));
        }
        finally
        {
            WebKitGtkNative.g_object_unref(nativeBodyStream);
            if (refCancellable != IntPtr.Zero) WebKitGtkNative.g_object_unref(refCancellable);
            PostIdleFinish(finish ?? PendingFinish.Cancelled(request));
        }
    }

    static (Stream? Content, long? ContentLength) ReadGInputStream(IntPtr stream, IntPtr cancellable, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var chunk = new byte[RequestBodyChunkBytes];
        fixed (byte* pChunk = chunk)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                IntPtr error = IntPtr.Zero;
                nint n = WebKitGtkNative.g_input_stream_read(stream, pChunk, (nuint)chunk.Length, cancellable, &error);
                if (error != IntPtr.Zero)
                {
                    if (WebKitGtkNative.g_error_free != null) WebKitGtkNative.g_error_free(error);
                    return (null, null);
                }
                if (n < 0) return (null, null);
                if (n == 0) break;
                ms.Write(chunk, 0, (int)n);
            }
        }
        if (ms.Length == 0) return (Stream.Null, 0);
        var bytes = ms.ToArray();
        return (new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true), bytes.Length);
    }

    static async Task CompleteLaterAsync(IntPtr request, Task<WebResourceResponse?> pending, CancellationToken ct)
    {
        var finish = await ResolvePendingAsync(request, pending, ct).ConfigureAwait(false);
        PostIdleFinish(finish);
    }

    internal static async Task<PendingFinish> ResolvePendingAsync(
        IntPtr request,
        Task<WebResourceResponse?> pending,
        CancellationToken ct,
        bool? useStreamingOverride = null)
    {
        bool useStreaming = useStreamingOverride ?? WebKitGtkNative.SupportsUriSchemeStreamingResponse;
        WebResourceResponse? response;
        try
        {
            response = await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return PendingFinish.Cancelled(request);
        }
        catch
        {
            return ct.IsCancellationRequested
                ? PendingFinish.Cancelled(request)
                : PendingFinish.Buffered(request, WebKitSchemeResponse.Error(500));
        }

        if (ct.IsCancellationRequested)
        {
            try { response?.Dispose(); } catch { }
            return PendingFinish.Cancelled(request);
        }

        if (response is null)
            return PendingFinish.Buffered(request, WebKitSchemeResponse.Error(404));

        if (useStreaming)
            return PendingFinish.Streaming(request, response, ct);

        try
        {
            var buffered = await Task.Run(() => WebKitSchemeResponse.From(response)).ConfigureAwait(false);
            return ct.IsCancellationRequested
                ? PendingFinish.Cancelled(request)
                : PendingFinish.Buffered(request, buffered);
        }
        catch
        {
            try { response.Dispose(); } catch { }
            return ct.IsCancellationRequested
                ? PendingFinish.Cancelled(request)
                : PendingFinish.Buffered(request, WebKitSchemeResponse.Error(500));
        }
    }

    static void PostIdleFinish(PendingFinish finish)
    {
        var state = GCHandle.Alloc(finish);
        if (WebKitGtkNative.g_idle_add(s_onIdleFinishPtr, GCHandle.ToIntPtr(state)) == 0)
        {
            finish.DisposeStreamingResponse();
            state.Free();
        }
    }

    static void DisposeCompletedTaskResponse(Task<WebResourceResponse?> task)
    {
        if (task.Status != TaskStatus.RanToCompletion) return;
        try { task.Result?.Dispose(); } catch { }
    }

    internal sealed class PendingFinish
    {
        PendingFinish(IntPtr request, bool isCancelled, WebKitSchemeResponse? bufferedResponse, WebResourceResponse? streamingResponse, CancellationToken ct)
        {
            Request = request;
            IsCancelled = isCancelled;
            BufferedResponse = bufferedResponse;
            StreamingResponse = streamingResponse;
            CancellationToken = ct;
        }

        public IntPtr Request { get; }
        public bool IsCancelled { get; }
        public WebKitSchemeResponse? BufferedResponse { get; }
        public WebResourceResponse? StreamingResponse { get; }
        public CancellationToken CancellationToken { get; }

        public static PendingFinish Cancelled(IntPtr request) => new(request, true, null, null, CancellationToken.None);
        public static PendingFinish Buffered(IntPtr request, WebKitSchemeResponse response) => new(request, false, response, null, CancellationToken.None);
        public static PendingFinish Streaming(IntPtr request, WebResourceResponse response, CancellationToken ct) => new(request, false, null, response, ct);

        public void DisposeStreamingResponse()
        {
            try { StreamingResponse?.Dispose(); } catch { }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int OnIdleFinish(IntPtr data)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(data);
            var pending = (PendingFinish)handle.Target!;
            handle.Free();
            try
            {
                if (pending.IsCancelled || pending.CancellationToken.IsCancellationRequested)
                {
                    pending.DisposeStreamingResponse();
                }
                else if (pending.StreamingResponse is { } streaming)
                {
                    FinishStreaming(pending.Request, streaming, pending.CancellationToken);
                }
                else if (pending.BufferedResponse is { } buffered)
                {
                    FinishBuffered(pending.Request, buffered);
                }
            }
            finally
            {
                WebKitGtkNative.g_object_unref(pending.Request);
            }
        }
        catch { }
        return 0; // G_SOURCE_REMOVE
    }

    /// <summary>Answers one request with an on-demand bounded <c>GInputStream</c>. Must run on the main loop thread.</summary>
    static void FinishStreaming(IntPtr request, WebResourceResponse response, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            response.Dispose();
            return;
        }

        bool isSuccess = response.StatusCode is >= 200 and < 300;
        if (!isSuccess && !WebKitGtkNative.SupportsUriSchemeResponses)
        {
            var err = WebKitSchemeResponse.Error(response.StatusCode);
            response.Dispose();
            FinishError(request, err);
            return;
        }

        IntPtr stream = WebKitManagedInputStream.Create(response, ct, out long streamLength);
        if (stream == IntPtr.Zero)
        {
            // Fallback to bounded buffered delivery if custom GInputStream registration failed.
            FinishBuffered(request, WebKitSchemeResponse.From(response));
            return;
        }

        // Ownership of `response` now belongs to `stream` (disposed once on close/finalize).
        string contentType = WebResourceContentHelper.IsHeaderSafe(response.ContentType)
            ? response.ContentType
            : "application/octet-stream";
        string reasonPhrase = WebKitSchemeResponse.ReasonFor(response.StatusCode, response.ReasonPhrase);
        var headers = WebKitSchemeResponse.FilterHeaders(response);
        int statusCode = response.StatusCode;

        try
        {
            fixed (byte* ctBytes = Encoding.UTF8.GetBytes(contentType + "\0"))
            {
                if (!WebKitGtkNative.SupportsUriSchemeResponses)
                {
                    WebKitGtkNative.webkit_uri_scheme_request_finish(request, stream, streamLength, ctBytes);
                    return;
                }

                IntPtr schemeResponse = WebKitGtkNative.webkit_uri_scheme_response_new(stream, streamLength);
                if (schemeResponse == IntPtr.Zero)
                {
                    FinishError(request, WebKitSchemeResponse.Error(500));
                    return;
                }
                try
                {
                    fixed (byte* reason = Encoding.UTF8.GetBytes(reasonPhrase + "\0"))
                        WebKitGtkNative.webkit_uri_scheme_response_set_status(schemeResponse, (uint)statusCode, reason);
                    WebKitGtkNative.webkit_uri_scheme_response_set_content_type(schemeResponse, ctBytes);
                    SetHeaders(schemeResponse, headers);
                    WebKitGtkNative.webkit_uri_scheme_request_finish_with_response(request, schemeResponse);
                }
                finally
                {
                    WebKitGtkNative.g_object_unref(schemeResponse);
                }
            }
        }
        finally
        {
            // The request/response took their own reference to the stream.
            WebKitGtkNative.g_object_unref(stream);
        }
    }

    /// <summary>Answers one request using a buffered memory stream. Must run on the main loop thread.</summary>
    static void FinishBuffered(IntPtr request, WebKitSchemeResponse response)
    {
        if (!response.IsSuccess && !WebKitGtkNative.SupportsUriSchemeResponses)
        {
            // Before WebKitGTK 2.36 the status is always 200, so report errors as a failed load instead.
            FinishError(request, response);
            return;
        }

        IntPtr stream = CreateStream(response.Body);
        if (stream == IntPtr.Zero)
        {
            FinishError(request, response);
            return;
        }

        try
        {
            fixed (byte* contentType = Encoding.UTF8.GetBytes(response.ContentType + "\0"))
            {
                if (!WebKitGtkNative.SupportsUriSchemeResponses)
                {
                    WebKitGtkNative.webkit_uri_scheme_request_finish(request, stream, response.Body.Count, contentType);
                    return;
                }

                IntPtr schemeResponse = WebKitGtkNative.webkit_uri_scheme_response_new(stream, response.Body.Count);
                if (schemeResponse == IntPtr.Zero)
                {
                    FinishError(request, response);
                    return;
                }
                try
                {
                    fixed (byte* reason = Encoding.UTF8.GetBytes(response.ReasonPhrase + "\0"))
                        WebKitGtkNative.webkit_uri_scheme_response_set_status(schemeResponse, (uint)response.StatusCode, reason);
                    WebKitGtkNative.webkit_uri_scheme_response_set_content_type(schemeResponse, contentType);
                    SetHeaders(schemeResponse, response.Headers);
                    WebKitGtkNative.webkit_uri_scheme_request_finish_with_response(request, schemeResponse);
                }
                finally
                {
                    WebKitGtkNative.g_object_unref(schemeResponse);
                }
            }
        }
        finally
        {
            // The request/response took their own reference to the stream.
            WebKitGtkNative.g_object_unref(stream);
        }
    }

    static IntPtr CreateStream(ArraySegment<byte> body)
    {
        IntPtr bytes;
        fixed (byte* data = body.Array)
            bytes = WebKitGtkNative.g_bytes_new(body.Count == 0 ? null : data + body.Offset, (nuint)body.Count);
        if (bytes == IntPtr.Zero) return IntPtr.Zero;
        try { return WebKitGtkNative.g_memory_input_stream_new_from_bytes(bytes); }
        finally { WebKitGtkNative.g_bytes_unref(bytes); }
    }

    static void SetHeaders(IntPtr schemeResponse, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        if (headers.Count == 0 || WebKitGtkNative.webkit_uri_scheme_response_set_http_headers == null
            || WebKitGtkNative.soup_message_headers_new == null || WebKitGtkNative.soup_message_headers_append == null)
            return;
        IntPtr soupHeaders = WebKitGtkNative.soup_message_headers_new(SOUP_MESSAGE_HEADERS_RESPONSE);
        if (soupHeaders == IntPtr.Zero) return;
        for (int i = 0; i < headers.Count; i++)
        {
            fixed (byte* name = Encoding.UTF8.GetBytes(headers[i].Key + "\0"))
            fixed (byte* value = Encoding.UTF8.GetBytes(headers[i].Value + "\0"))
                WebKitGtkNative.soup_message_headers_append(soupHeaders, name, value);
        }
        // Transfer full: the response owns the header block from here on.
        WebKitGtkNative.webkit_uri_scheme_response_set_http_headers(schemeResponse, soupHeaders);
    }

    static void FinishError(IntPtr request, WebKitSchemeResponse response)
    {
        if (WebKitGtkNative.webkit_uri_scheme_request_finish_error == null || WebKitGtkNative.g_error_new_literal == null
            || WebKitGtkNative.g_quark_from_string == null)
            return;
        uint domain;
        fixed (byte* name = "awaui-webview-resource-error\0"u8)
            domain = WebKitGtkNative.g_quark_from_string(name);
        IntPtr error;
        fixed (byte* message = Encoding.UTF8.GetBytes($"{response.StatusCode} {response.ReasonPhrase}\0"))
            error = WebKitGtkNative.g_error_new_literal(domain, response.StatusCode, message);
        if (error == IntPtr.Zero) return;
        WebKitGtkNative.webkit_uri_scheme_request_finish_error(request, error);
        if (WebKitGtkNative.g_error_free != null) WebKitGtkNative.g_error_free(error);
    }

    static List<KeyValuePair<string, string>>? ReadRequestHeaderEntries(IntPtr request)
    {
        if (request == IntPtr.Zero || !WebKitGtkNative.SupportsUriSchemeRequestHeaders) return null;
        IntPtr soupHeaders = WebKitGtkNative.webkit_uri_scheme_request_get_http_headers(request);
        if (soupHeaders == IntPtr.Zero) return null;

        var entries = new List<KeyValuePair<string, string>>();
        var handle = GCHandle.Alloc(entries);
        try
        {
            delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr, void> cb = &OnRequestHeader;
            WebKitGtkNative.soup_message_headers_foreach(soupHeaders, (IntPtr)cb, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return entries.Count > 0 ? entries : null;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnRequestHeader(byte* namePtr, byte* valuePtr, IntPtr userData)
    {
        if (namePtr == null || userData == IntPtr.Zero) return;
        try
        {
            if (GCHandle.FromIntPtr(userData).Target is not List<KeyValuePair<string, string>> entries) return;
            string name = WebKitGtkNative.ReadUtf8(namePtr);
            string value = valuePtr != null ? WebKitGtkNative.ReadUtf8(valuePtr) : string.Empty;
            CollectRequestHeaderEntry(entries, name, value);
        }
        catch { }
    }

    internal static void CollectRequestHeaderEntry(List<KeyValuePair<string, string>> entries, string name, string value)
    {
        if (string.IsNullOrEmpty(name)) return;
        entries.Add(new KeyValuePair<string, string>(name, value));
    }

    internal static void CollectRequestHeader(Dictionary<string, string> headers, string name, string value)
    {
        if (string.IsNullOrEmpty(name)) return;
        headers[name] = headers.TryGetValue(name, out var existing) && existing.Length > 0
            ? string.Concat(existing, ", ", value)
            : value;
    }
}
