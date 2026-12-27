using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.WebView.HarmonyOS.Interop;

/// <summary>OpenHarmony NDK API 12+ <c>ArkWeb_NativeAPIVariantKind</c>（<c>web/arkweb_interface.h</c>）。</summary>
public enum ArkWebNativeApiKind : int
{
    Component = 0,
    Controller = 1,
    WebMessagePort = 2,
    WebMessage = 3,
    CookieManager = 4,
    JavaScriptValue = 5,
}

/// <summary><c>ArkWeb_CustomSchemeOption</c> 位标志（<c>web/arkweb_scheme_handler.h</c>）。</summary>
[Flags]
public enum ArkWebCustomSchemeOption : int
{
    None = 0,
    Standard = 1 << 0,
    Local = 1 << 1,
    DisplayIsolated = 1 << 2,
    Secure = 1 << 3,
    CorsEnabled = 1 << 4,
    CspBypassing = 1 << 5,
    FetchEnabled = 1 << 6,
    CodeCacheEnabled = 1 << 7,
}

[StructLayout(LayoutKind.Sequential)]
internal struct ArkWebAnyNativeAPI
{
    public nuint Size;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ArkWebComponentAPI
{
    public nuint Size;
    public IntPtr OnControllerAttached;
    public IntPtr OnPageBegin;
    public IntPtr OnPageEnd;
    public IntPtr OnDestroy;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ArkWebJavaScriptObject
{
    public IntPtr Buffer;
    public nuint Size;
    public IntPtr Callback;
    public IntPtr UserData;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ArkWebJavaScriptBridgeData
{
    public IntPtr Buffer;
    public nuint Size;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ArkWebControllerAPI
{
    public nuint Size;
    public IntPtr RunJavaScript;
    public IntPtr RegisterJavaScriptProxy;
    public IntPtr DeleteJavaScriptRegister;
    public IntPtr Refresh;
    public IntPtr RegisterAsyncJavaScriptProxy;
    public IntPtr CreateWebMessagePorts;
    public IntPtr DestroyWebMessagePorts;
    public IntPtr PostWebMessage;
}

/// <summary>OpenHarmony NDK API 12+ <c>libohweb.so</c> 纯 blittable P/Invoke 声明。</summary>
internal static unsafe class LibOhWeb
{
    const string Lib = "libohweb.so";

    [DllImport(Lib, ExactSpelling = true)]
    public static extern IntPtr OH_ArkWeb_GetNativeAPI(ArkWebNativeApiKind type);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWeb_RegisterCustomSchemes(byte* scheme, int option);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void OH_ArkWeb_CreateSchemeHandler(out IntPtr schemeHandler);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void OH_ArkWeb_DestroySchemeHandler(IntPtr schemeHandler);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern byte OH_ArkWeb_SetSchemeHandler(byte* scheme, byte* webTag, IntPtr schemeHandler);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWeb_ClearSchemeHandlers(byte* webTag);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebSchemeHandler_SetOnRequestStart(IntPtr schemeHandler, IntPtr onRequestStart);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebSchemeHandler_SetOnRequestStop(IntPtr schemeHandler, IntPtr onRequestStop);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void OH_ArkWebResourceRequest_GetUrl(IntPtr request, out IntPtr url);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void OH_ArkWebResourceRequest_GetMethod(IntPtr request, out IntPtr method);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern byte OH_ArkWebResourceRequest_IsMainFrame(IntPtr request);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResourceRequest_Destroy(IntPtr request);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void OH_ArkWeb_ReleaseString(IntPtr str);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void OH_ArkWeb_CreateResponse(out IntPtr response);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern void OH_ArkWeb_DestroyResponse(IntPtr response);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResponse_SetError(IntPtr response, int errorCode);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResponse_SetStatus(IntPtr response, int status);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResponse_SetStatusText(IntPtr response, byte* statusText);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResponse_SetMimeType(IntPtr response, byte* mimeType);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResponse_SetCharset(IntPtr response, byte* charset);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResponse_SetHeaderByName(IntPtr response, byte* name, byte* value, byte overwrite);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResourceHandler_DidReceiveResponse(IntPtr resourceHandler, IntPtr response);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResourceHandler_DidReceiveData(IntPtr resourceHandler, byte* buffer, long bufLen);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResourceHandler_DidFinish(IntPtr resourceHandler);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResourceHandler_DidFailWithError(IntPtr resourceHandler, int errorCode);

    [DllImport(Lib, ExactSpelling = true)]
    public static extern int OH_ArkWebResourceHandler_Destroy(IntPtr resourceHandler);
}

/// <summary>
/// 面向 <c>libohweb.so</c> 的薄抽象基类（design/31 §4.6）：
/// 生产环境由 <see cref="NativeOhosArkWebApi"/> 直调 NDK C-API；桌面单元测试可派生内存替身完整验证全部协议与状态机。
/// </summary>
public abstract class OhosArkWebApi
{
    public static ArkWebCustomSchemeOption MapSchemeOptions(CustomSchemeRegistration reg)
    {
        ArkWebCustomSchemeOption opt = ArkWebCustomSchemeOption.None;
        if (reg.IsStandard) opt |= ArkWebCustomSchemeOption.Standard;
        if (reg.IsSecure) opt |= ArkWebCustomSchemeOption.Secure;
        if (reg.AllowCors) opt |= ArkWebCustomSchemeOption.CorsEnabled;
        if (reg.AllowFetch) opt |= ArkWebCustomSchemeOption.FetchEnabled;
        return opt;
    }

    /// <summary>非侵入式探测底层 <c>libohweb.so</c> 运行时是否可用；无法提前判断时返回 <see langword="null"/>。</summary>
    public virtual bool? IsRuntimeAvailable() => null;

    public abstract bool RegisterCustomScheme(CustomSchemeRegistration scheme);

    public abstract void RegisterComponentCallbacks(
        string webTag,
        Action onControllerAttached,
        Action onPageBegin,
        Action onPageEnd,
        Action onDestroy);

    public abstract void UnregisterComponentCallbacks(string webTag);

    public abstract bool SetSchemeHandler(string webTag, string scheme, WebResourceHandler handler);

    public abstract void RemoveSchemeHandlers(string webTag);

    public abstract Task<WebScriptResult> RunJavaScriptAsync(string webTag, string script, CancellationToken ct);

    public abstract void Refresh(string webTag);
}

/// <summary>生产实现：C# NativeAOT 直调鸿蒙 NDK API 12+ <c>libohweb.so</c>。</summary>
public sealed unsafe class NativeOhosArkWebApi : OhosArkWebApi
{
    sealed class ComponentHooks
    {
        public Action? OnControllerAttached;
        public Action? OnPageBegin;
        public Action? OnPageEnd;
        public Action? OnDestroy;
    }

    sealed class SchemeBinding
    {
        public SchemeBinding(string webTag, IntPtr nativeHandler, WebResourceHandler managedHandler)
        {
            WebTag = webTag;
            NativeHandler = nativeHandler;
            ManagedHandler = managedHandler;
        }
        public string WebTag { get; }
        public IntPtr NativeHandler { get; }
        public WebResourceHandler ManagedHandler { get; }
    }

    sealed class SchemeRequestState
    {
        public readonly object Gate = new();
        public readonly CancellationTokenSource Cts = new();
        public readonly string WebTag;
        public IntPtr ResourceRequest;
        public IntPtr ResourceHandler;
        public bool Stopped;
        public bool WorkerCompleted;
        public bool NativeDestroyed;

        public SchemeRequestState(string webTag, IntPtr resourceRequest, IntPtr resourceHandler)
        {
            WebTag = webTag;
            ResourceRequest = resourceRequest;
            ResourceHandler = resourceHandler;
        }

        public void TryDestroyNativeLocked()
        {
            if (NativeDestroyed || !Stopped || !WorkerCompleted) return;
            NativeDestroyed = true;
            if (ResourceHandler != IntPtr.Zero)
            {
                LibOhWeb.OH_ArkWebResourceHandler_Destroy(ResourceHandler);
                ResourceHandler = IntPtr.Zero;
            }
            if (ResourceRequest != IntPtr.Zero)
            {
                LibOhWeb.OH_ArkWebResourceRequest_Destroy(ResourceRequest);
                ResourceRequest = IntPtr.Zero;
            }
            Cts.Dispose();
        }
    }

    static readonly ConcurrentDictionary<string, ComponentHooks> s_componentHooks = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<IntPtr, SchemeBinding> s_schemeByNativePtr = new();
    static readonly ConcurrentDictionary<IntPtr, SchemeRequestState> s_activeRequests = new();
    static readonly ConcurrentDictionary<long, (string WebTag, TaskCompletionSource<WebScriptResult> Tcs)> s_pendingJs = new();
    static long s_jsTokenSeq;
    readonly ConcurrentDictionary<string, List<IntPtr>> _schemePtrsByTag = new(StringComparer.Ordinal);

    static bool HasApiMember(IntPtr apiPtr, nuint memberOffset)
    {
        if (apiPtr == IntPtr.Zero) return false;
        nuint structSize = ((ArkWebAnyNativeAPI*)apiPtr)->Size;
        return structSize >= memberOffset + (nuint)IntPtr.Size;
    }

    static IntPtr ReadApiMember(IntPtr apiPtr, nuint memberOffset) =>
        HasApiMember(apiPtr, memberOffset) ? *(IntPtr*)((byte*)apiPtr + memberOffset) : IntPtr.Zero;

    public override bool? IsRuntimeAvailable()
    {
        if (!NativeLibrary.TryLoad("libohweb.so", out IntPtr handle))
            return false;
        try
        {
            return NativeLibrary.TryGetExport(handle, nameof(LibOhWeb.OH_ArkWeb_GetNativeAPI), out _);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    public override bool RegisterCustomScheme(CustomSchemeRegistration scheme)
    {
        var bytes = Encoding.UTF8.GetBytes(scheme.Scheme + "\0");
        int option = (int)MapSchemeOptions(scheme);
        fixed (byte* p = bytes)
            return LibOhWeb.OH_ArkWeb_RegisterCustomSchemes(p, option) == 0;
    }

    public override void RegisterComponentCallbacks(
        string webTag,
        Action onControllerAttached,
        Action onPageBegin,
        Action onPageEnd,
        Action onDestroy)
    {
        s_componentHooks[webTag] = new ComponentHooks
        {
            OnControllerAttached = onControllerAttached,
            OnPageBegin = onPageBegin,
            OnPageEnd = onPageEnd,
            OnDestroy = onDestroy,
        };

        IntPtr apiPtr = LibOhWeb.OH_ArkWeb_GetNativeAPI(ArkWebNativeApiKind.Component);
        if (apiPtr == IntPtr.Zero) return;

        IntPtr onAttachedPtr = ReadApiMember(apiPtr, (nuint)Marshal.OffsetOf<ArkWebComponentAPI>(nameof(ArkWebComponentAPI.OnControllerAttached)));
        IntPtr onPageBeginPtr = ReadApiMember(apiPtr, (nuint)Marshal.OffsetOf<ArkWebComponentAPI>(nameof(ArkWebComponentAPI.OnPageBegin)));
        IntPtr onPageEndPtr = ReadApiMember(apiPtr, (nuint)Marshal.OffsetOf<ArkWebComponentAPI>(nameof(ArkWebComponentAPI.OnPageEnd)));
        IntPtr onDestroyPtr = ReadApiMember(apiPtr, (nuint)Marshal.OffsetOf<ArkWebComponentAPI>(nameof(ArkWebComponentAPI.OnDestroy)));

        var tagBytes = Encoding.UTF8.GetBytes(webTag + "\0");
        fixed (byte* pTag = tagBytes)
        {
            if (onAttachedPtr != IntPtr.Zero)
            {
                var fn = (delegate* unmanaged[Cdecl]<byte*, delegate* unmanaged[Cdecl]<byte*, void*, void>, void*, void>)onAttachedPtr;
                fn(pTag, &OnNativeControllerAttached, null);
            }
            if (onPageBeginPtr != IntPtr.Zero)
            {
                var fn = (delegate* unmanaged[Cdecl]<byte*, delegate* unmanaged[Cdecl]<byte*, void*, void>, void*, void>)onPageBeginPtr;
                fn(pTag, &OnNativePageBegin, null);
            }
            if (onPageEndPtr != IntPtr.Zero)
            {
                var fn = (delegate* unmanaged[Cdecl]<byte*, delegate* unmanaged[Cdecl]<byte*, void*, void>, void*, void>)onPageEndPtr;
                fn(pTag, &OnNativePageEnd, null);
            }
            if (onDestroyPtr != IntPtr.Zero)
            {
                var fn = (delegate* unmanaged[Cdecl]<byte*, delegate* unmanaged[Cdecl]<byte*, void*, void>, void*, void>)onDestroyPtr;
                fn(pTag, &OnNativeDestroy, null);
            }
        }
    }

    public override void UnregisterComponentCallbacks(string webTag)
    {
        s_componentHooks.TryRemove(webTag, out _);
        foreach (var kv in s_pendingJs)
        {
            if (string.Equals(kv.Value.WebTag, webTag, StringComparison.Ordinal)
                && s_pendingJs.TryRemove(kv.Key, out var entry))
            {
                entry.Tcs.TrySetResult(WebScriptResult.Fail("ArkWeb component was unregistered."));
            }
        }
    }

    public override bool SetSchemeHandler(string webTag, string scheme, WebResourceHandler handler)
    {
        IntPtr nativeHandler = IntPtr.Zero;
        LibOhWeb.OH_ArkWeb_CreateSchemeHandler(out nativeHandler);
        if (nativeHandler == IntPtr.Zero)
            return false;

        s_schemeByNativePtr[nativeHandler] = new SchemeBinding(webTag, nativeHandler, handler);
        LibOhWeb.OH_ArkWebSchemeHandler_SetOnRequestStart(nativeHandler, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, byte*, void>)&OnNativeSchemeRequestStart);
        LibOhWeb.OH_ArkWebSchemeHandler_SetOnRequestStop(nativeHandler, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnNativeSchemeRequestStop);

        var schemeBytes = Encoding.UTF8.GetBytes(scheme + "\0");
        var tagBytes = Encoding.UTF8.GetBytes(webTag + "\0");
        byte ok;
        fixed (byte* pScheme = schemeBytes)
        fixed (byte* pTag = tagBytes)
            ok = LibOhWeb.OH_ArkWeb_SetSchemeHandler(pScheme, pTag, nativeHandler);

        if (ok == 0)
        {
            s_schemeByNativePtr.TryRemove(nativeHandler, out _);
            LibOhWeb.OH_ArkWeb_DestroySchemeHandler(nativeHandler);
            return false;
        }

        var list = _schemePtrsByTag.GetOrAdd(webTag, static _ => new List<IntPtr>());
        lock (list) list.Add(nativeHandler);
        return true;
    }

    public override void RemoveSchemeHandlers(string webTag)
    {
        // Cancel all in-flight scheme requests belonging to this WebView instance before destroying handlers.
        foreach (var kv in s_activeRequests)
        {
            if (string.Equals(kv.Value.WebTag, webTag, StringComparison.Ordinal))
            {
                lock (kv.Value.Gate)
                {
                    try { kv.Value.Cts.Cancel(); } catch { }
                }
            }
        }

        if (!_schemePtrsByTag.TryRemove(webTag, out var list)) return;
        // 必须先向 ArkWeb 解绑该 webTag 下的全部 SchemeHandler，再销毁原生对象，防止 IO 线程 UAF
        var tagBytes = Encoding.UTF8.GetBytes(webTag + "\0");
        fixed (byte* pTag = tagBytes)
            LibOhWeb.OH_ArkWeb_ClearSchemeHandlers(pTag);

        lock (list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                s_schemeByNativePtr.TryRemove(list[i], out _);
                LibOhWeb.OH_ArkWeb_DestroySchemeHandler(list[i]);
            }
            list.Clear();
        }
    }

    public override Task<WebScriptResult> RunJavaScriptAsync(string webTag, string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        IntPtr apiPtr = LibOhWeb.OH_ArkWeb_GetNativeAPI(ArkWebNativeApiKind.Controller);
        IntPtr runJsPtr = ReadApiMember(apiPtr, (nuint)Marshal.OffsetOf<ArkWebControllerAPI>(nameof(ArkWebControllerAPI.RunJavaScript)));
        if (runJsPtr == IntPtr.Zero)
            return Task.FromResult(WebScriptResult.Fail("libohweb.so ArkWeb_ControllerAPI.runJavaScript is unavailable."));

        var tcs = new TaskCompletionSource<WebScriptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        long token = Interlocked.Increment(ref s_jsTokenSeq);
        s_pendingJs[token] = (webTag, tcs);
        if (ct.CanBeCanceled)
        {
            ct.Register(static state =>
            {
                long id = (long)state!;
                if (s_pendingJs.TryRemove(id, out var entry))
                    entry.Tcs.TrySetCanceled();
            }, token);
        }

        var scriptBytes = Encoding.UTF8.GetBytes(script);
        var tagBytes = Encoding.UTF8.GetBytes(webTag + "\0");
        fixed (byte* pTag = tagBytes)
        fixed (byte* pScript = scriptBytes)
        {
            var jsObj = new ArkWebJavaScriptObject
            {
                Buffer = (IntPtr)pScript,
                Size = (nuint)scriptBytes.Length,
                Callback = (IntPtr)(delegate* unmanaged[Cdecl]<byte*, ArkWebJavaScriptBridgeData*, void*, void>)&OnNativeRunJsCallback,
                UserData = new IntPtr(token),
            };
            var fn = (delegate* unmanaged[Cdecl]<byte*, ArkWebJavaScriptObject*, void>)runJsPtr;
            fn(pTag, &jsObj);
        }

        return tcs.Task;
    }

    public override void Refresh(string webTag)
    {
        IntPtr apiPtr = LibOhWeb.OH_ArkWeb_GetNativeAPI(ArkWebNativeApiKind.Controller);
        IntPtr refreshPtr = ReadApiMember(apiPtr, (nuint)Marshal.OffsetOf<ArkWebControllerAPI>(nameof(ArkWebControllerAPI.Refresh)));
        if (refreshPtr == IntPtr.Zero) return;
        var tagBytes = Encoding.UTF8.GetBytes(webTag + "\0");
        fixed (byte* pTag = tagBytes)
        {
            var fn = (delegate* unmanaged[Cdecl]<byte*, void>)refreshPtr;
            fn(pTag);
        }
    }

    static string ReadUtf8(byte* ptr)
    {
        if (ptr is null) return string.Empty;
        int len = 0;
        while (ptr[len] != 0) len++;
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(ptr, len);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnNativeControllerAttached(byte* webTag, void* userData)
    {
        try
        {
            if (s_componentHooks.TryGetValue(ReadUtf8(webTag), out var h)) h.OnControllerAttached?.Invoke();
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnNativePageBegin(byte* webTag, void* userData)
    {
        try
        {
            if (s_componentHooks.TryGetValue(ReadUtf8(webTag), out var h)) h.OnPageBegin?.Invoke();
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnNativePageEnd(byte* webTag, void* userData)
    {
        try
        {
            if (s_componentHooks.TryGetValue(ReadUtf8(webTag), out var h)) h.OnPageEnd?.Invoke();
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnNativeDestroy(byte* webTag, void* userData)
    {
        try
        {
            if (s_componentHooks.TryGetValue(ReadUtf8(webTag), out var h)) h.OnDestroy?.Invoke();
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnNativeRunJsCallback(byte* webTag, ArkWebJavaScriptBridgeData* data, void* userData)
    {
        if (userData is null) return;
        long token = ((IntPtr)userData).ToInt64();
        if (!s_pendingJs.TryRemove(token, out var entry)) return;
        try
        {
            if (data is null || data->Buffer == IntPtr.Zero || data->Size == 0)
            {
                entry.Tcs.TrySetResult(WebScriptResult.Ok("null"));
                return;
            }
            string result = Encoding.UTF8.GetString((byte*)data->Buffer, checked((int)data->Size));
            entry.Tcs.TrySetResult(WebScriptResult.Ok(result));
        }
        catch (Exception ex)
        {
            entry.Tcs.TrySetResult(WebScriptResult.Fail(ex.Message));
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnNativeSchemeRequestStart(IntPtr schemeHandler, IntPtr resourceRequest, IntPtr resourceHandler, byte* intercept)
    {
        try
        {
            if (!s_schemeByNativePtr.TryGetValue(schemeHandler, out var binding))
            {
                if (intercept is not null) *intercept = 0;
                return;
            }

            LibOhWeb.OH_ArkWebResourceRequest_GetUrl(resourceRequest, out IntPtr urlPtr);
            LibOhWeb.OH_ArkWebResourceRequest_GetMethod(resourceRequest, out IntPtr methodPtr);
            bool isMainFrame = LibOhWeb.OH_ArkWebResourceRequest_IsMainFrame(resourceRequest) != 0;
            string url = ReadUtf8((byte*)urlPtr);
            string method = ReadUtf8((byte*)methodPtr);
            if (urlPtr != IntPtr.Zero) LibOhWeb.OH_ArkWeb_ReleaseString(urlPtr);
            if (methodPtr != IntPtr.Zero) LibOhWeb.OH_ArkWeb_ReleaseString(methodPtr);

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                if (intercept is not null) *intercept = 0;
                return;
            }

            WebResourceRequest req;
            try { req = new WebResourceRequest(uri, method, null, isMainFrame); }
            catch
            {
                if (intercept is not null) *intercept = 0;
                return;
            }

            var state = new SchemeRequestState(binding.WebTag, resourceRequest, resourceHandler);
            s_activeRequests[resourceRequest] = state;
            if (intercept is not null) *intercept = 1;
            _ = CompleteSchemeRequestAsync(binding.ManagedHandler, req, state);
        }
        catch
        {
            if (intercept is not null) *intercept = 0;
        }
    }

    const int SchemeChunkBytes = 128 * 1024;

    static async Task CompleteSchemeRequestAsync(WebResourceHandler handler, WebResourceRequest request, SchemeRequestState state)
    {
        bool sentResponse = false;
        byte[]? rented = null;
        try
        {
            using var response = await handler.HandleAsync(request, state.Cts.Token).ConfigureAwait(false);
            if (state.Stopped || state.Cts.IsCancellationRequested) return;

            lock (state.Gate)
            {
                if (state.Stopped || state.Cts.IsCancellationRequested || state.ResourceHandler == IntPtr.Zero) return;
                LibOhWeb.OH_ArkWeb_CreateResponse(out IntPtr nativeResp);
                try
                {
                    int status = response?.StatusCode ?? 404;
                    string statusText = response?.ReasonPhrase ?? "Not Found";
                    ParseMimeAndCharset(response?.ContentType, out string pureMime, out string? charset);

                    LibOhWeb.OH_ArkWebResponse_SetStatus(nativeResp, status);
                    fixed (byte* pText = Encoding.UTF8.GetBytes(statusText + "\0"))
                        LibOhWeb.OH_ArkWebResponse_SetStatusText(nativeResp, pText);
                    fixed (byte* pMime = Encoding.UTF8.GetBytes(pureMime + "\0"))
                        LibOhWeb.OH_ArkWebResponse_SetMimeType(nativeResp, pMime);
                    if (!string.IsNullOrEmpty(charset))
                    {
                        fixed (byte* pCharset = Encoding.UTF8.GetBytes(charset + "\0"))
                            LibOhWeb.OH_ArkWebResponse_SetCharset(nativeResp, pCharset);
                    }

                    if (response is not null)
                    {
                        var entries = response.GetAllHeaderEntries();
                        for (int i = 0; i < entries.Count; i++)
                        {
                            var kv = entries[i];
                            if (kv.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
                                || kv.Key.Length == 0 || kv.Key.IndexOf(':') >= 0
                                || !WebResourceContentHelper.IsHeaderSafe(kv.Key)
                                || !WebResourceContentHelper.IsHeaderSafe(kv.Value))
                                continue;
                            fixed (byte* pName = Encoding.UTF8.GetBytes(kv.Key + "\0"))
                            fixed (byte* pVal = Encoding.UTF8.GetBytes(kv.Value + "\0"))
                                LibOhWeb.OH_ArkWebResponse_SetHeaderByName(nativeResp, pName, pVal, overwrite: 0);
                        }
                    }

                    LibOhWeb.OH_ArkWebResourceHandler_DidReceiveResponse(state.ResourceHandler, nativeResp);
                    sentResponse = true;
                }
                finally
                {
                    if (nativeResp != IntPtr.Zero) LibOhWeb.OH_ArkWeb_DestroyResponse(nativeResp);
                }
            }

            if (response is not null)
            {
                long? explicitLength = response.ContentLength;
                long remaining = explicitLength ?? 0;
                long totalRead = 0;
                int chunkSize = explicitLength is long known
                    ? (int)Math.Clamp(known, 1, SchemeChunkBytes)
                    : SchemeChunkBytes;
                if (!explicitLength.HasValue || remaining > 0)
                    rented = ArrayPool<byte>.Shared.Rent(chunkSize);

                while (!explicitLength.HasValue || remaining > 0)
                {
                    if (state.Stopped || state.Cts.IsCancellationRequested) return;
                    int want = explicitLength.HasValue ? (int)Math.Min(chunkSize, remaining) : chunkSize;
                    int n = await response.Content.ReadAsync(rented.AsMemory(0, want), state.Cts.Token).ConfigureAwait(false);
                    if (n <= 0)
                    {
                        if (explicitLength.HasValue)
                            throw new EndOfStreamException($"Response stream ended prematurely after {totalRead} of {explicitLength.Value} bytes.");
                        break;
                    }
                    totalRead += n;
                    if (explicitLength.HasValue) remaining -= n;

                    lock (state.Gate)
                    {
                        if (state.Stopped || state.Cts.IsCancellationRequested || state.ResourceHandler == IntPtr.Zero) return;
                        fixed (byte* pBuf = rented)
                            LibOhWeb.OH_ArkWebResourceHandler_DidReceiveData(state.ResourceHandler, pBuf, n);
                    }
                }
            }

            lock (state.Gate)
            {
                if (!state.Stopped && !state.Cts.IsCancellationRequested && state.ResourceHandler != IntPtr.Zero)
                    LibOhWeb.OH_ArkWebResourceHandler_DidFinish(state.ResourceHandler);
            }
        }
        catch (OperationCanceledException) when (state.Stopped || state.Cts.IsCancellationRequested)
        {
            // Cancelled; do not write into stopped native handler.
        }
        catch
        {
            lock (state.Gate)
            {
                if (!state.Stopped && !state.Cts.IsCancellationRequested && state.ResourceHandler != IntPtr.Zero)
                {
                    if (!sentResponse)
                    {
                        LibOhWeb.OH_ArkWeb_CreateResponse(out IntPtr errResp);
                        if (errResp != IntPtr.Zero)
                        {
                            try
                            {
                                LibOhWeb.OH_ArkWebResponse_SetError(errResp, -2);
                                LibOhWeb.OH_ArkWebResourceHandler_DidReceiveResponse(state.ResourceHandler, errResp);
                            }
                            finally
                            {
                                LibOhWeb.OH_ArkWeb_DestroyResponse(errResp);
                            }
                        }
                    }
                    LibOhWeb.OH_ArkWebResourceHandler_DidFailWithError(state.ResourceHandler, -2);
                }
            }
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
            lock (state.Gate)
            {
                state.WorkerCompleted = true;
                state.TryDestroyNativeLocked();
            }
        }
    }

    static void ParseMimeAndCharset(string? contentType, out string mime, out string? charset)
    {
        charset = null;
        if (string.IsNullOrWhiteSpace(contentType))
        {
            mime = "application/octet-stream";
            return;
        }
        int semi = contentType!.IndexOf(';');
        if (semi < 0)
        {
            mime = contentType.Trim();
            return;
        }
        mime = contentType.Substring(0, semi).Trim();
        string rest = contentType.Substring(semi + 1);
        int idx = rest.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string val = rest.Substring(idx + 8).Trim();
            int nextSemi = val.IndexOf(';');
            if (nextSemi >= 0) val = val.Substring(0, nextSemi).Trim();
            val = val.Trim('"');
            if (val.Length > 0) charset = val;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnNativeSchemeRequestStop(IntPtr schemeHandler, IntPtr resourceRequest)
    {
        try
        {
            if (s_activeRequests.TryRemove(resourceRequest, out var state))
            {
                lock (state.Gate)
                {
                    state.Stopped = true;
                    try { state.Cts.Cancel(); } catch { }
                    state.TryDestroyNativeLocked();
                }
            }
            else if (resourceRequest != IntPtr.Zero)
            {
                LibOhWeb.OH_ArkWebResourceRequest_Destroy(resourceRequest);
            }
        }
        catch { }
    }
}
