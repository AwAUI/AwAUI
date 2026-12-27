using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.HarmonyOS;
using AwAUI.Platform;
using AwAUI.WebView.HarmonyOS.Interop;

namespace AwAUI.WebView.HarmonyOS;

/// <summary>
/// HarmonyOS / OpenHarmony WebView 混合后端（design/31 §4.6，D57）：
/// 结合 ArkTS 覆盖容器桥与 NDK API 12+ <c>libohweb.so</c> C-API。
/// </summary>
public sealed class OhosWebViewBackend : WebViewBackend
{
    readonly OhosWebViewHostBridge _hostBridge;
    readonly OhosArkWebApi _nativeApi;
    readonly ConcurrentDictionary<string, OhosWebViewInstance> _instancesByTag = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, byte> _registeredSchemes = new(StringComparer.OrdinalIgnoreCase);
    int _nextTagId;

    public OhosWebViewBackend(OhosWebViewHostBridge? hostBridge = null, OhosArkWebApi? nativeApi = null)
    {
        _hostBridge = hostBridge ?? new DefaultOhosWebViewHostBridge();
        _nativeApi = nativeApi ?? new NativeOhosArkWebApi();
    }

    public override string Name => "HarmonyOS ArkWeb (NDK libohweb + ArkTS)";

    public override WebViewCapabilities Capabilities =>
        WebViewCapabilities.CustomSchemes
        | WebViewCapabilities.PreloadScripts
        | WebViewCapabilities.DevTools
        | WebViewCapabilities.IncognitoProfile
        | WebViewCapabilities.TransparentBackground
        | WebViewCapabilities.ProcessCrashRecovery
        | WebViewCapabilities.CustomSchemeStreamingResponse;

    /// <summary>
    /// 启动早期向 <c>libohweb.so</c> 注册全部自定义协议（必须在任何 ArkUI <c>Web</c> 实例创建之前调用）。
    /// </summary>
    public override void InitializeProcess(IReadOnlyList<CustomSchemeRegistration> globalSchemes)
    {
        for (int i = 0; i < globalSchemes.Count; i++)
            TryRegisterCustomSchemeOnce(globalSchemes[i]);
    }

    void TryRegisterCustomSchemeOnce(CustomSchemeRegistration scheme)
    {
        // ArkWeb 禁止注册内置协议，且重复注册在首次创建 Web 后会失败
        if (IsBuiltInScheme(scheme.Scheme)) return;
        if (_registeredSchemes.TryAdd(scheme.Scheme, 1))
            _nativeApi.RegisterCustomScheme(scheme);
    }

    static bool IsBuiltInScheme(string scheme) =>
        string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, "file", StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, "ftp", StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, "about", StringComparison.OrdinalIgnoreCase)
        || string.Equals(scheme, "data", StringComparison.OrdinalIgnoreCase);

    public override WebViewAvailabilityResult CheckAvailability(WindowImpl hostWindow)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));
        if (hostWindow.GetFeature<NativeViewHostManager>() is null)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"Window '{hostWindow.GetType().Name}' does not provide a NativeViewHostManager feature.",
                this);
        }

        if (hostWindow is not OhosWindow)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"OhosWebViewBackend requires an OhosWindow host, got '{hostWindow.GetType().Name}'.",
                this);
        }

        bool? runtimeAvailable = _nativeApi.IsRuntimeAvailable();
        if (runtimeAvailable == true)
            return WebViewAvailabilityResult.Available(this);
        if (runtimeAvailable == false)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.LibraryLoadFailed,
                "HarmonyOS ArkWeb native library (libohweb.so) could not be loaded or is missing required exports.",
                this);
        }

        return WebViewAvailabilityResult.Indeterminate(
            "HarmonyOS ArkWeb runtime availability could not be confirmed ahead of initialization.",
            this);
    }

    public override async Task<WebViewInstance> CreateInstanceAsync(
        WindowImpl hostWindow,
        WebViewCreationOptions options,
        IWebViewEvents events,
        CancellationToken ct)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (events is null) throw new ArgumentNullException(nameof(events));
        ct.ThrowIfCancellationRequested();

        // 若调用方把自定义协议写在实例配置里，尽量在首次创建 ArkUI Web 之前去重注册
        for (int i = 0; i < options.CustomSchemes.Count; i++)
            TryRegisterCustomSchemeOnce(options.CustomSchemes[i]);

        int id = Interlocked.Increment(ref _nextTagId);
        string webTag = "awaui_wv_" + id;
        var instance = new OhosWebViewInstance(this, webTag, _hostBridge, _nativeApi, events);
        _instancesByTag[webTag] = instance;
        try
        {
            await instance.AttachAndWaitControllerAsync(options, ct).ConfigureAwait(false);
            return instance;
        }
        catch
        {
            _instancesByTag.TryRemove(webTag, out _);
            instance.Dispose();
            throw;
        }
    }

    /// <summary>由 ArkTS NAPI 桥接回调：某个 <paramref name="webTag"/> 的 <c>onControllerAttached</c> 已触发。</summary>
    public void NotifyControllerAttached(string webTag)
    {
        if (_instancesByTag.TryGetValue(webTag, out var inst)) inst.NotifyControllerAttached();
    }

    /// <summary>由 ArkTS NAPI 或 WebMessagePort 回调：收到网页发来的消息。</summary>
    public void NotifyWebMessageReceived(string webTag, string message, string sourceOrigin)
    {
        if (_instancesByTag.TryGetValue(webTag, out var inst)) inst.NotifyWebMessageReceived(message, sourceOrigin);
    }

    /// <summary>由 ArkTS NAPI 回调：页面标题变化。</summary>
    public void NotifyTitleChanged(string webTag, string title)
    {
        if (_instancesByTag.TryGetValue(webTag, out var inst)) inst.NotifyTitleChanged(title);
    }

    /// <summary>由 ArkTS NAPI 回调：导航开始（返回 true 表示取消本次导航）。</summary>
    public bool NotifyNavigationStarting(string webTag, Uri uri, bool isMainFrame = true)
    {
        if (!_instancesByTag.TryGetValue(webTag, out var inst)) return false;
        return inst.NotifyNavigationStarting(uri, isMainFrame);
    }

    /// <summary>由 ArkTS NAPI 回调：导航完成与历史栈状态更新；statusCode 为 0 时表示未知。</summary>
    public void NotifyNavigationCompleted(
        string webTag,
        Uri uri,
        bool isSuccess,
        bool canGoBack,
        bool canGoForward,
        int statusCode = 0,
        string? error = null,
        int? platformErrorCode = null)
    {
        if (_instancesByTag.TryGetValue(webTag, out var inst))
            inst.NotifyNavigationCompleted(uri, isSuccess, canGoBack, canGoForward, statusCode, error, platformErrorCode);
    }

    /// <summary>由 ArkTS NAPI 回调：ArkWeb 渲染进程异常退出（<c>onRenderExited</c>）。</summary>
    public void NotifyRenderExited(string webTag, WebProcessTerminationKind kind = WebProcessTerminationKind.Crashed)
    {
        if (_instancesByTag.TryGetValue(webTag, out var inst)) inst.NotifyRenderExited(kind);
    }

    internal void Unregister(string webTag) => _instancesByTag.TryRemove(webTag, out _);
}

internal sealed class OhosWebViewInstance : WebViewInstance
{
    readonly OhosWebViewBackend _backend;
    readonly string _webTag;
    readonly OhosWebViewHostBridge _hostBridge;
    readonly OhosArkWebApi _nativeApi;
    readonly IWebViewEvents _events;
    readonly TaskCompletionSource<bool> _attachedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Uri _lastUri = new("about:blank");
    bool _arkTsNavActive;
    bool _disposed;

    internal OhosWebViewInstance(
        OhosWebViewBackend backend,
        string webTag,
        OhosWebViewHostBridge hostBridge,
        OhosArkWebApi nativeApi,
        IWebViewEvents events)
    {
        _backend = backend;
        _webTag = webTag;
        _hostBridge = hostBridge;
        _nativeApi = nativeApi;
        _events = events;
        NativeHandle = new NativeViewHandle(IntPtr.Zero, webTag);
    }

    public override NativeViewHandle NativeHandle { get; }
    public override string NativePostMessageExpression => "window.__awaui_ohos_post";

    internal async Task AttachAndWaitControllerAsync(WebViewCreationOptions options, CancellationToken ct)
    {
        _nativeApi.RegisterComponentCallbacks(
            _webTag,
            onControllerAttached: NotifyControllerAttached,
            onPageBegin: () =>
            {
                if (!_disposed && !_arkTsNavActive)
                    _events.OnNavigationStarting(new WebNavigationStartingEventArgs(_lastUri, isMainFrame: true));
            },
            onPageEnd: () =>
            {
                if (!_disposed && !_arkTsNavActive)
                    _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(_lastUri, isSuccess: true));
            },
            onDestroy: () => { });

        _hostBridge.CreateWebComponent(_webTag, options);
        using (ct.Register(static s => ((TaskCompletionSource<bool>)s!).TrySetCanceled(), _attachedTcs))
            await _attachedTcs.Task.ConfigureAwait(false);
    }

    internal void NotifyControllerAttached() => _attachedTcs.TrySetResult(true);
    internal void NotifyWebMessageReceived(string message, string origin) { if (!_disposed) _events.OnWebMessageReceived(message, origin); }
    internal void NotifyTitleChanged(string title) { if (!_disposed) _events.OnTitleChanged(title); }
    internal void NotifyRenderExited(WebProcessTerminationKind kind) { if (!_disposed) _events.OnProcessTerminated(kind); }

    internal bool NotifyNavigationStarting(Uri uri, bool isMainFrame)
    {
        if (_disposed) return false;
        _arkTsNavActive = true;
        var args = new WebNavigationStartingEventArgs(uri, isMainFrame);
        _events.OnNavigationStarting(args);
        if (!args.Cancel && isMainFrame) _lastUri = uri;
        return args.Cancel;
    }

    internal void NotifyNavigationCompleted(
        Uri uri,
        bool isSuccess,
        bool canGoBack,
        bool canGoForward,
        int statusCode,
        string? error,
        int? platformErrorCode)
    {
        if (_disposed) return;
        _arkTsNavActive = true;
        _lastUri = uri;
        _events.OnHistoryStateChanged(canGoBack, canGoForward);
        _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(
            uri,
            isSuccess,
            statusCode > 0 ? statusCode : null,
            error,
            platformErrorCode));
    }

    public override void Navigate(Uri uri)
    {
        if (_disposed) return;
        _lastUri = uri;
        _hostBridge.LoadUrl(_webTag, uri.AbsoluteUri);
    }

    public override void LoadHtml(string html, Uri? baseUri)
    {
        if (_disposed) return;
        _lastUri = baseUri ?? new Uri("about:blank");
        _hostBridge.LoadData(_webTag, html, baseUri?.AbsoluteUri);
    }

    public override void GoBack() { if (!_disposed) _hostBridge.GoBack(_webTag); }
    public override void GoForward() { if (!_disposed) _hostBridge.GoForward(_webTag); }
    public override void Reload() { if (!_disposed) _nativeApi.Refresh(_webTag); }
    public override void Stop() { if (!_disposed) _hostBridge.Stop(_webTag); }
    public override void SetZoomFactor(double zoom) { if (!_disposed) _hostBridge.SetZoomFactor(_webTag, zoom); }

    public override void SetBackgroundColor(Color color)
    {
        if (_disposed) return;
        static uint B(float v) => (uint)Math.Round(Math.Max(0f, Math.Min(1f, v)) * 255f);
        uint argb = (B(color.A) << 24) | (B(color.R) << 16) | (B(color.G) << 8) | B(color.B);
        _hostBridge.SetBackgroundColor(_webTag, argb);
    }

    public override void AddPreloadScript(string script)
    {
        if (!_disposed) _hostBridge.AddDocumentStartScript(_webTag, script);
    }

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct) =>
        _disposed
            ? Task.FromResult(WebScriptResult.Fail("ArkWeb instance has been disposed."))
            : _nativeApi.RunJavaScriptAsync(_webTag, script, ct);

    public override void PostWebMessage(string message)
    {
        if (_disposed) return;
        _ = _nativeApi.RunJavaScriptAsync(_webTag, WebViewBridgeProtocol.BuildDispatchCall(message), CancellationToken.None);
    }

    public override void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        if (!_disposed) _nativeApi.SetSchemeHandler(_webTag, scheme, handler);
    }

    public override Task ClearBrowsingDataAsync(WebViewBrowsingDataKinds kinds, CancellationToken ct)
    {
        if (!_disposed) _hostBridge.ClearBrowsingData(_webTag, kinds);
        return Task.CompletedTask;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _attachedTcs.TrySetCanceled();
        _backend.Unregister(_webTag);
        _nativeApi.RemoveSchemeHandlers(_webTag);
        _nativeApi.UnregisterComponentCallbacks(_webTag);
        _hostBridge.DestroyWebComponent(_webTag);
    }
}

/// <summary><see cref="OhosPlatform"/> 的 WebView 接入扩展方法。</summary>
public static class OhosWebViewExtensions
{
    public static OhosWebViewBackend UseWebView(
        this OhosPlatform platform,
        OhosWebViewHostBridge? hostBridge = null,
        OhosArkWebApi? nativeApi = null,
        IEnumerable<CustomSchemeRegistration>? globalSchemes = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var backend = new OhosWebViewBackend(hostBridge, nativeApi);
        WebViewRegistry.RegisterDefault(backend, globalSchemes);
        return backend;
    }
}
