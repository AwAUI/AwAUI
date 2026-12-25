using System;
using System.Collections.Generic;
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
            try { Finish(request, WebKitSchemeResponse.Error(500)); } catch { }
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
            || !LinuxWebViewInstance.TryGetResourceHandler(webView, uri.Scheme, out var handler, out string currentUri))
        {
            Finish(request, WebKitSchemeResponse.Error(404));
            return;
        }

        Task<WebResourceResponse?> pending;
        try
        {
            var headers = ReadRequestHeaders(request);
            // While a main-frame load is in flight the view's URI already points at it.
            var resourceRequest = new WebResourceRequest(uri, method, headers, isMainFrame: string.Equals(currentUri, url, StringComparison.Ordinal));
            pending = handler.HandleAsync(resourceRequest, CancellationToken.None);
        }
        catch (ArgumentException)
        {
            Finish(request, WebKitSchemeResponse.Error(400));
            return;
        }
        catch
        {
            Finish(request, WebKitSchemeResponse.Error(500));
            return;
        }

        if (pending.IsCompleted)
        {
            Finish(request, WebKitSchemeResponse.FromCompletedTask(pending));
            return;
        }

        // Keep the request alive until the handler is done, then finish it back on the main loop.
        WebKitGtkNative.g_object_ref(request);
        _ = CompleteLaterAsync(request, pending);
    }

    static async Task CompleteLaterAsync(IntPtr request, Task<WebResourceResponse?> pending)
    {
        WebKitSchemeResponse response;
        try
        {
            // Body reads are synchronous, so keep them on the thread pool.
            response = await Task.Run(async () =>
            {
                try { await pending.ConfigureAwait(false); } catch { }
                return WebKitSchemeResponse.FromCompletedTask(pending);
            }).ConfigureAwait(false);
        }
        catch
        {
            response = WebKitSchemeResponse.Error(500);
        }

        var state = GCHandle.Alloc(new PendingFinish(request, response));
        if (WebKitGtkNative.g_idle_add(s_onIdleFinishPtr, GCHandle.ToIntPtr(state)) == 0)
        {
            // No main loop source could be added; the request (and its reference) cannot be finished safely.
            state.Free();
        }
    }

    sealed record PendingFinish(IntPtr Request, WebKitSchemeResponse Response);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int OnIdleFinish(IntPtr data)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(data);
            var pending = (PendingFinish)handle.Target!;
            handle.Free();
            try { Finish(pending.Request, pending.Response); }
            finally { WebKitGtkNative.g_object_unref(pending.Request); }
        }
        catch { }
        return 0; // G_SOURCE_REMOVE
    }

    /// <summary>Answers one request. Must run on the main loop thread.</summary>
    static void Finish(IntPtr request, WebKitSchemeResponse response)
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

    static Dictionary<string, string>? ReadRequestHeaders(IntPtr request)
    {
        if (request == IntPtr.Zero || !WebKitGtkNative.SupportsUriSchemeRequestHeaders) return null;
        IntPtr soupHeaders = WebKitGtkNative.webkit_uri_scheme_request_get_http_headers(request);
        if (soupHeaders == IntPtr.Zero) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var handle = GCHandle.Alloc(headers);
        try
        {
            delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr, void> cb = &OnRequestHeader;
            WebKitGtkNative.soup_message_headers_foreach(soupHeaders, (IntPtr)cb, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return headers.Count > 0 ? headers : null;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnRequestHeader(byte* namePtr, byte* valuePtr, IntPtr userData)
    {
        if (namePtr == null || userData == IntPtr.Zero) return;
        try
        {
            if (GCHandle.FromIntPtr(userData).Target is not Dictionary<string, string> headers) return;
            string name = WebKitGtkNative.ReadUtf8(namePtr);
            string value = valuePtr != null ? WebKitGtkNative.ReadUtf8(valuePtr) : string.Empty;
            CollectRequestHeader(headers, name, value);
        }
        catch { }
    }

    internal static void CollectRequestHeader(Dictionary<string, string> headers, string name, string value)
    {
        if (string.IsNullOrEmpty(name)) return;
        headers[name] = headers.TryGetValue(name, out var existing) && existing.Length > 0
            ? string.Concat(existing, ", ", value)
            : value;
    }
}
