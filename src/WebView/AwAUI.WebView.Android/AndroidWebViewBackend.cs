using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Webkit;
using AwAUI.Android;
using AwAUI.Graphics;
using AwAUI.Platform;
using AndroidBitmap = Android.Graphics.Bitmap;
using AndroidCanvas = Android.Graphics.Canvas;
using AndroidColor = Android.Graphics.Color;
using AndroidNetUri = Android.Net.Uri;
using AndroidWebView = Android.Webkit.WebView;
using AndroidWebResourceResponse = Android.Webkit.WebResourceResponse;

namespace AwAUI.WebView.Android;

/// <summary>
/// Android 平台 WebView 后端（design/31 §4.4）：
/// 封装 <see cref="AndroidWebView"/>、API 23+ <see cref="WebMessagePort"/> 双工桥接（免 <c>@JavascriptInterface</c> 反射）、
/// <c>ShouldInterceptRequest</c> 自定义协议拦截与 <c>OnRenderProcessGone</c> 崩溃通知。
/// </summary>
public sealed class AndroidWebViewBackend : WebViewBackend
{
    public override string Name => "Android WebView";

    public override WebViewCapabilities Capabilities =>
        WebViewCapabilities.CustomSchemes
        | WebViewCapabilities.PreloadScripts
        | WebViewCapabilities.DevTools
        | WebViewCapabilities.SnapshotCapture
        | WebViewCapabilities.CookieManagement
        | WebViewCapabilities.TransparentBackground
        | WebViewCapabilities.ProcessCrashRecovery
        | WebViewCapabilities.CustomSchemeRequestHeaders
        | WebViewCapabilities.CustomSchemeStreamingResponse;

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

        if (hostWindow is not AndroidWindow androidWindow)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"AndroidWebViewBackend requires an AndroidWindow host, got '{hostWindow.GetType().Name}'.",
                this);
        }

        var activity = androidWindow.Activity;
        if (activity.IsFinishing || activity.IsDestroyed)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                "The target Android Activity is finishing or destroyed.",
                this);
        }

        try
        {
            var packageManager = activity.PackageManager;
            if (packageManager is not null && !packageManager.HasSystemFeature(PackageManager.FeatureWebview))
            {
                return WebViewAvailabilityResult.Unavailable(
                    WebViewFailureReason.RuntimeNotFound,
                    "This Android device does not declare the android.software.webview system feature.",
                    this);
            }

            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var webViewPackage = AndroidWebView.CurrentWebViewPackage;
                if (webViewPackage is null)
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.RuntimeNotFound,
                        "No enabled Android System WebView provider package is available on this device.",
                        this);
                }
                return WebViewAvailabilityResult.Available(this);
            }

            return WebViewAvailabilityResult.Indeterminate(
                "Android API levels below 26 cannot verify the active WebView provider package without creating a WebView.",
                this);
        }
        catch (Exception ex)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.RuntimeNotFound,
                $"Failed to query the Android WebView provider package: {ex.Message}",
                this);
        }
    }

    public override Task<WebViewInstance> CreateInstanceAsync(
        WindowImpl hostWindow,
        WebViewCreationOptions options,
        IWebViewEvents events,
        CancellationToken ct)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (events is null) throw new ArgumentNullException(nameof(events));
        ct.ThrowIfCancellationRequested();

        if (hostWindow is not AndroidWindow androidWindow)
            throw new WebViewInitializationException(WebViewFailureReason.NativeHostUnsupported,
                "AndroidWebViewBackend requires an AndroidWindow host.");

        var instance = new AndroidWebViewInstance(androidWindow, options, events);
        return Task.FromResult<WebViewInstance>(instance);
    }
}

internal sealed class AndroidWebViewInstance : WebViewInstance
{
    const string PortBootstrapScript =
        "(() => {"
        + "if (window.__awaui_port_ready) return;"
        + "window.__awaui_port_ready = true;"
        + "const listeners = new Set();"
        + "const dispatch = (msg) => { for (const fn of listeners) { try { fn(msg); } catch {} } };"
        + "Object.defineProperty(window, '__awaui_dispatch', { value: dispatch, configurable: false, writable: false });"
        + "let port = null;"
        + "const queue = [];"
        + "window.addEventListener('message', (ev) => {"
        + "  if (ev.data === '__awaui_port' && ev.ports && ev.ports.length > 0) {"
        + "    port = ev.ports[0];"
        + "    port.onmessage = (m) => dispatch(m.data);"
        + "    while (queue.length > 0) port.postMessage(queue.shift());"
        + "  }"
        + "});"
        + "window.awaui = Object.freeze({"
        + "  postMessage(payload) { const s = typeof payload === 'string' ? payload : JSON.stringify(payload); if (port) port.postMessage(s); else queue.push(s); },"
        + "  addEventListener(fn) { if (typeof fn === 'function') listeners.add(fn); },"
        + "  removeEventListener(fn) { listeners.delete(fn); }"
        + "});"
        + "})();";

    readonly AndroidWindow _window;
    readonly IWebViewEvents _events;
    readonly AndroidWebView _webView;
    readonly Handler _mainHandler = new(Looper.MainLooper!);
    readonly Client _client;
    readonly ChromeClient _chromeClient;
    readonly List<string> _preloadScripts = new();
    readonly ConcurrentDictionary<string, WebResourceHandler> _resourceHandlers = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<int, TaskCompletionSource<WebScriptResult>> _pendingScripts = new();
    readonly AndroidWebViewCookieManager _cookieManager = new();
    readonly CancellationTokenSource _disposeCts = new();
    int _scriptSeq;
    WebMessagePort? _nativePort;
    PortCallback? _portCallback;
    string? _lastNavigationError;
    int? _lastNavigationHttpStatusCode;
    int? _lastNavigationPlatformErrorCode;
    bool _disposed;

    internal AndroidWebViewInstance(AndroidWindow window, WebViewCreationOptions options, IWebViewEvents events)
    {
        _window = window;
        _events = events;
        if (options.EnableDevTools) AndroidWebView.SetWebContentsDebuggingEnabled(true);

        _webView = new AndroidWebView(window.Activity);
        var settings = _webView.Settings;
        settings.JavaScriptEnabled = options.AllowJavaScript;
        settings.DomStorageEnabled = true;
        settings.MediaPlaybackRequiresUserGesture = options.AutoplayPolicy != WebViewAutoplayPolicy.AllowAll;
        settings.SetSupportMultipleWindows(true);
        if (!string.IsNullOrEmpty(options.UserAgent)) settings.UserAgentString = options.UserAgent;

        _client = new Client(this);
        _chromeClient = new ChromeClient(this);
        _webView.SetWebViewClient(_client);
        _webView.SetWebChromeClient(_chromeClient);
        NativeHandle = AndroidNativeViewRegistry.Register(_webView, "android_wv");
    }

    public override NativeViewHandle NativeHandle { get; }
    public override WebViewCookieManager Cookies => _cookieManager;

    void RunOnUiThread(Action action)
    {
        if (Looper.MyLooper() == Looper.MainLooper) action();
        else _mainHandler.Post(action);
    }

    public override void Navigate(Uri uri) => RunOnUiThread(() =>
    {
        if (!_disposed) _webView.LoadUrl(uri.AbsoluteUri);
    });

    public override void LoadHtml(string html, Uri? baseUri) => RunOnUiThread(() =>
    {
        if (!_disposed)
            _webView.LoadDataWithBaseURL(baseUri?.AbsoluteUri ?? "about:blank", html, "text/html", "utf-8", null);
    });

    public override void GoBack() => RunOnUiThread(() => { if (!_disposed && _webView.CanGoBack()) _webView.GoBack(); });
    public override void GoForward() => RunOnUiThread(() => { if (!_disposed && _webView.CanGoForward()) _webView.GoForward(); });
    public override void Reload() => RunOnUiThread(() => { if (!_disposed) _webView.Reload(); });
    public override void Stop() => RunOnUiThread(() => { if (!_disposed) _webView.StopLoading(); });

    public override void SetZoomFactor(double zoom) => RunOnUiThread(() =>
    {
        if (!_disposed) _webView.Settings.TextZoom = Math.Max(25, Math.Min(500, (int)Math.Round(zoom * 100.0)));
    });

    public override void SetBackgroundColor(Color color) => RunOnUiThread(() =>
    {
        if (_disposed) return;
        static int B(float v) => (int)Math.Round(Math.Max(0f, Math.Min(1f, v)) * 255f);
        _webView.SetBackgroundColor(AndroidColor.Argb(B(color.A), B(color.R), B(color.G), B(color.B)));
    });

    public override void AddPreloadScript(string script) => RunOnUiThread(() =>
    {
        if (!_disposed && !string.IsNullOrEmpty(script)) _preloadScripts.Add(script);
    });

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        if (_disposed) return Task.FromResult(WebScriptResult.Fail("Android WebView has been disposed."));

        var tcs = new TaskCompletionSource<WebScriptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id = Interlocked.Increment(ref _scriptSeq);
        _pendingScripts[id] = tcs;
        if (ct.CanBeCanceled)
        {
            ct.Register(static state =>
            {
                var (owner, seq) = ((AndroidWebViewInstance, int))state!;
                if (owner._pendingScripts.TryRemove(seq, out var pending))
                    pending.TrySetCanceled();
            }, (this, id));
        }

        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                if (_pendingScripts.TryRemove(id, out var pending))
                    pending.TrySetResult(WebScriptResult.Fail("Android WebView has been disposed."));
                return;
            }
            _webView.EvaluateJavascript(script, new JsValueCallback(this, id));
        });
        return tcs.Task;
    }

    public override void PostWebMessage(string message) => RunOnUiThread(() =>
    {
        if (_disposed) return;
        if (_nativePort is not null)
        {
            try
            {
                using var wm = new WebMessage(message);
                _nativePort.PostMessage(wm);
                return;
            }
            catch
            {
                CloseNativePort();
            }
        }
        _webView.EvaluateJavascript(WebViewBridgeProtocol.BuildDispatchCall(message), null);
    });

    public override void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        _resourceHandlers[scheme] = handler;
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        if (_disposed) return Task.FromResult<Bitmap?>(null);

        var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(() =>
        {
            if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return; }
            if (_disposed || _webView.Width <= 0 || _webView.Height <= 0) { tcs.TrySetResult(null); return; }
            try
            {
                int w = _webView.Width;
                int h = _webView.Height;
                using var androidBmp = AndroidBitmap.CreateBitmap(w, h, AndroidBitmap.Config.Argb8888!);
                if (androidBmp is null) { tcs.TrySetResult(null); return; }
                using var canvas = new AndroidCanvas(androidBmp);
                canvas.Translate(-_webView.ScrollX, -_webView.ScrollY);
                _webView.Draw(canvas);

                var pixels = new int[w * h];
                androidBmp.GetPixels(pixels, 0, w, 0, 0, w, h);
                var awBmp = new Bitmap(new PixelSize(w, h), PixelFormat.Rgba8888);
                for (int y = 0; y < h; y++)
                {
                    var row = awBmp.GetRow(y);
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int argb = pixels[rowOff + x];
                        int dst = x * 4;
                        byte a = (byte)((argb >> 24) & 0xFF);
                        byte r = (byte)((argb >> 16) & 0xFF);
                        byte g = (byte)((argb >> 8) & 0xFF);
                        byte b = (byte)(argb & 0xFF);
                        if (a == 255)
                        {
                            row[dst + 0] = r;
                            row[dst + 1] = g;
                            row[dst + 2] = b;
                            row[dst + 3] = 255;
                        }
                        else
                        {
                            // Android GetPixels 返回非预乘 ARGB，转换为 AwAUI 预乘 RGBA8888
                            row[dst + 0] = (byte)((r * a + 127) / 255);
                            row[dst + 1] = (byte)((g * a + 127) / 255);
                            row[dst + 2] = (byte)((b * a + 127) / 255);
                            row[dst + 3] = a;
                        }
                    }
                }
                awBmp.Invalidate();
                tcs.TrySetResult(awBmp);
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        });
        return tcs.Task;
    }

    public override Task ClearBrowsingDataAsync(WebViewBrowsingDataKinds kinds, CancellationToken ct)
    {
        if (_disposed) return Task.CompletedTask;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(() =>
        {
            if (!_disposed)
            {
                if ((kinds & WebViewBrowsingDataKinds.Cache) != 0) _webView.ClearCache(true);
                if ((kinds & WebViewBrowsingDataKinds.Cookies) != 0) _cookieManager.DeleteAllCookiesSync();
            }
            tcs.TrySetResult(true);
        });
        return tcs.Task;
    }

    void CloseNativePort()
    {
        var port = _nativePort;
        _nativePort = null;
        if (port is not null)
        {
            try { port.Close(); } catch { }
            port.Dispose();
        }
        _portCallback?.Dispose();
        _portCallback = null;
    }

    void InjectBridgeAndPreloadScripts(string currentUrl, bool attachPort)
    {
        if (_disposed) return;
        for (int i = 0; i < _preloadScripts.Count; i++)
            _webView.EvaluateJavascript(_preloadScripts[i], null);

        if (!attachPort)
        {
            _webView.EvaluateJavascript(PortBootstrapScript, null);
            return;
        }

        // 在 PortBootstrapScript 执行完成回调里再投递 WebMessagePort，消除页面 listener 尚未注册的竞态
        _webView.EvaluateJavascript(PortBootstrapScript, new BootstrapReadyCallback(this, currentUrl));
    }

    void AttachMessagePortAfterBootstrap(string currentUrl)
    {
        if (_disposed) return;
        try
        {
            CloseNativePort();
            var channel = _webView.CreateWebMessageChannel();
            if (channel is { Length: >= 2 })
            {
                _nativePort = channel[0];
                _portCallback = new PortCallback(this, WebViewBridgeProtocol.NormalizeOrigin(currentUrl));
                _nativePort.SetWebMessageCallback(_portCallback);
                using var target = AndroidNetUri.Parse("*")!;
                using var wm = new WebMessage("__awaui_port", new[] { channel[1] });
                _webView.PostWebMessage(wm, target);
                channel[1].Dispose();
            }
        }
        catch
        {
            CloseNativePort();
        }
    }

    void FailAllPendingScripts(string reason)
    {
        foreach (var key in _pendingScripts.Keys)
        {
            if (_pendingScripts.TryRemove(key, out var tcs))
                tcs.TrySetResult(WebScriptResult.Fail(reason));
        }
    }

    public override void Dispose() => RunOnUiThread(() =>
    {
        if (_disposed) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }
        FailAllPendingScripts("Android WebView has been disposed.");
        CloseNativePort();
        AndroidNativeViewRegistry.Unregister(NativeHandle);
        _webView.StopLoading();
        _webView.SetWebChromeClient(null);
        // Android 要求先从父 ViewGroup 移除后再调用 Destroy()
        if (_webView.Parent is ViewGroup parent) parent.RemoveView(_webView);
        _webView.Destroy();
        _webView.Dispose();
        _client.Dispose();
        _chromeClient.Dispose();
        _mainHandler.Dispose();
    });

    sealed class BootstrapReadyCallback : Java.Lang.Object, IValueCallback
    {
        readonly AndroidWebViewInstance _owner;
        readonly string _url;

        public BootstrapReadyCallback(AndroidWebViewInstance owner, string url)
        {
            _owner = owner;
            _url = url;
        }

        public void OnReceiveValue(Java.Lang.Object? value)
        {
            try { _owner.AttachMessagePortAfterBootstrap(_url); }
            finally { Dispose(); }
        }
    }

    sealed class PortCallback : WebMessagePort.WebMessageCallback
    {
        readonly AndroidWebViewInstance _owner;
        readonly string _origin;

        public PortCallback(AndroidWebViewInstance owner, string origin)
        {
            _owner = owner;
            _origin = origin;
        }

        public override void OnMessage(WebMessagePort? port, WebMessage? message)
        {
            if (!_owner._disposed && message?.Data is { } text)
                _owner._events.OnWebMessageReceived(text, _origin);
        }
    }

    sealed class JsValueCallback : Java.Lang.Object, IValueCallback
    {
        readonly AndroidWebViewInstance _owner;
        readonly int _id;

        public JsValueCallback(AndroidWebViewInstance owner, int id)
        {
            _owner = owner;
            _id = id;
        }

        public void OnReceiveValue(Java.Lang.Object? value)
        {
            try
            {
                if (_owner._pendingScripts.TryRemove(_id, out var tcs))
                    tcs.TrySetResult(WebScriptResult.Ok(value?.ToString() ?? "null"));
            }
            finally
            {
                Dispose();
            }
        }
    }

    sealed class Client : WebViewClient
    {
        readonly AndroidWebViewInstance _owner;
        public Client(AndroidWebViewInstance owner) => _owner = owner;

        public override bool ShouldOverrideUrlLoading(AndroidWebView? view, IWebResourceRequest? request)
        {
            string? url = request?.Url?.ToString();
            if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            var args = new WebNavigationStartingEventArgs(
                uri,
                isMainFrame: request?.IsForMainFrame ?? true,
                isUserInitiated: request?.HasGesture ?? false,
                isRedirect: request?.IsRedirect ?? false);
            _owner._events.OnNavigationStarting(args);
            return args.Cancel;
        }

        public override void OnPageStarted(AndroidWebView? view, string? url, AndroidBitmap? favicon)
        {
            base.OnPageStarted(view, url, favicon);
            if (_owner._disposed) return;
            _owner._lastNavigationError = null;
            _owner._lastNavigationHttpStatusCode = null;
            _owner._lastNavigationPlatformErrorCode = null;
            _owner.InjectBridgeAndPreloadScripts(url ?? "about:blank", attachPort: false);
        }

        public override void OnReceivedError(AndroidWebView? view, IWebResourceRequest? request, WebResourceError? error)
        {
            base.OnReceivedError(view, request, error);
            if (!_owner._disposed && request is { IsForMainFrame: true })
            {
                _owner._lastNavigationError = error?.Description?.ToString() ?? "Navigation failed.";
                _owner._lastNavigationPlatformErrorCode = error is null ? null : (int)error.ErrorCode;
            }
        }

        public override void OnReceivedHttpError(
            AndroidWebView? view,
            IWebResourceRequest? request,
            AndroidWebResourceResponse? errorResponse)
        {
            base.OnReceivedHttpError(view, request, errorResponse);
            if (_owner._disposed || request?.IsForMainFrame != true) return;
            int statusCode = errorResponse?.StatusCode ?? 0;
            _owner._lastNavigationHttpStatusCode = statusCode > 0 ? statusCode : null;
        }

        public override void OnPageFinished(AndroidWebView? view, string? url)
        {
            base.OnPageFinished(view, url);
            if (_owner._disposed) return;
            string resolved = url ?? "about:blank";
            _owner.InjectBridgeAndPreloadScripts(resolved, attachPort: true);
            if (!Uri.TryCreate(resolved, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");
            string? err = _owner._lastNavigationError;
            int? statusCode = _owner._lastNavigationHttpStatusCode;
            int? platformErrorCode = _owner._lastNavigationPlatformErrorCode;
            _owner._lastNavigationError = null;
            _owner._lastNavigationHttpStatusCode = null;
            _owner._lastNavigationPlatformErrorCode = null;
            _owner._events.OnHistoryStateChanged(_owner._webView.CanGoBack(), _owner._webView.CanGoForward());
            _owner._events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(
                uri,
                err is null,
                statusCode,
                err,
                platformErrorCode));
        }

        public override AndroidWebResourceResponse? ShouldInterceptRequest(AndroidWebView? view, IWebResourceRequest? request)
        {
            WebResourceResponse? response = null;
            try
            {
                if (_owner._disposed) return null;
                string? url = request?.Url?.ToString();
                if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
                if (!_owner._resourceHandlers.TryGetValue(uri.Scheme, out var handler)) return null;

                List<KeyValuePair<string, string>>? reqHeaders = null;
                if (request?.RequestHeaders is { Count: > 0 } nativeHeaders)
                {
                    reqHeaders = new List<KeyValuePair<string, string>>(nativeHeaders.Count);
                    foreach (var kv in nativeHeaders)
                    {
                        if (string.IsNullOrEmpty(kv.Key)) continue;
                        reqHeaders.Add(new KeyValuePair<string, string>(kv.Key, kv.Value ?? string.Empty));
                    }
                }

                CancellationToken ct = _owner._disposeCts.Token;
                var req = new WebResourceRequest(
                    uri,
                    request?.Method ?? "GET",
                    reqHeaders,
                    request?.IsForMainFrame ?? false,
                    content: null,
                    contentLength: null);
                response = handler.HandleAsync(req, ct).GetAwaiter().GetResult();
                if (response is null) return null;
                if (_owner._disposed || ct.IsCancellationRequested)
                {
                    response.Dispose();
                    response = null;
                    return null;
                }

                ParseMimeAndCharset(response.ContentType, out string pureMime, out string? encoding);
                var headers = WebResourceContentHelper.FoldSafeResponseHeaders(response.GetAllHeaderEntries(), skipContentType: true);
                if (response.ContentLength is long contentLength && !headers.ContainsKey("Content-Length"))
                    headers["Content-Length"] = contentLength.ToString(System.Globalization.CultureInfo.InvariantCulture);

                int status = response.StatusCode is >= 100 and <= 599 ? response.StatusCode : 200;
                string reason = string.IsNullOrWhiteSpace(response.ReasonPhrase) ? "OK" : response.ReasonPhrase;
                Stream responseStream = response.ContentLength is long boundedLen
                    ? new BoundedResponseStream(response, boundedLen)
                    : response.Content;
                var result = new AndroidWebResourceResponse(pureMime, encoding, status, reason, headers, responseStream);
                response = null; // 所有权已转移给 AndroidWebResourceResponse
                return result;
            }
            catch
            {
                response?.Dispose();
                return null;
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

        public override bool OnRenderProcessGone(AndroidWebView? view, RenderProcessGoneDetail? detail)
        {
            if (_owner._disposed) return true;
            _owner.FailAllPendingScripts("Android WebView render process terminated.");
            var kind = OperatingSystem.IsAndroidVersionAtLeast(26) && detail is not null && detail.DidCrash()
                ? WebProcessTerminationKind.Crashed
                : WebProcessTerminationKind.Killed;
            _owner._events.OnProcessTerminated(kind);
            return true;
        }
    }

    sealed class ChromeClient : WebChromeClient
    {
        readonly AndroidWebViewInstance _owner;
        public ChromeClient(AndroidWebViewInstance owner) => _owner = owner;

        public override void OnReceivedTitle(AndroidWebView? view, string? title)
        {
            if (!_owner._disposed) _owner._events.OnTitleChanged(title ?? string.Empty);
        }

        public override void OnPermissionRequest(PermissionRequest? request)
        {
            if (_owner._disposed || request is null) return;
            var args = new WebPermissionRequestedEventArgs(request.Origin?.ToString() ?? string.Empty, WebPermissionKind.Unknown);
            _owner._events.OnPermissionRequested(args);
            if (args.Decision == WebPermissionDecision.Allow) request.Grant(request.GetResources());
            else if (args.Decision == WebPermissionDecision.Deny) request.Deny();
            else base.OnPermissionRequest(request);
        }
    }
}

internal sealed class AndroidWebViewCookieManager : WebViewCookieManager
{
    public override Task<IReadOnlyList<WebViewCookie>> GetCookiesAsync(Uri? uri = null, CancellationToken ct = default)
    {
        var list = new List<WebViewCookie>();
        var mgr = CookieManager.Instance;
        if (mgr is null || uri is null) return Task.FromResult<IReadOnlyList<WebViewCookie>>(list);
        string? raw = mgr.GetCookie(uri.AbsoluteUri);
        if (!string.IsNullOrEmpty(raw))
        {
            foreach (string part in raw.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                list.Add(new WebViewCookie(part.Substring(0, eq).Trim(), part.Substring(eq + 1).Trim(), uri.Host));
            }
        }
        return Task.FromResult<IReadOnlyList<WebViewCookie>>(list);
    }

    public override Task SetCookieAsync(WebViewCookie cookie, CancellationToken ct = default)
    {
        var mgr = CookieManager.Instance;
        if (mgr is not null)
        {
            string host = cookie.Domain.TrimStart('.');
            string url = (cookie.IsSecure ? "https://" : "http://") + host;
            var sb = new System.Text.StringBuilder();
            sb.Append(cookie.Name).Append('=').Append(cookie.Value);
            sb.Append("; Path=").Append(cookie.Path);
            if (!string.IsNullOrEmpty(cookie.Domain)) sb.Append("; Domain=").Append(cookie.Domain);
            if (cookie.Expires is { } exp) sb.Append("; Expires=").Append(exp.UtcDateTime.ToString("R"));
            if (cookie.IsSecure) sb.Append("; Secure");
            if (cookie.IsHttpOnly) sb.Append("; HttpOnly");
            mgr.SetCookie(url, sb.ToString());
            mgr.Flush();
        }
        return Task.CompletedTask;
    }

    public override Task DeleteCookieAsync(string name, string domain, string path = "/", CancellationToken ct = default)
    {
        var mgr = CookieManager.Instance;
        if (mgr is not null)
        {
            string host = domain.TrimStart('.');
            string header = $"{name}=; Max-Age=0; Path={path}; Domain={domain}";
            mgr.SetCookie("https://" + host, header);
            mgr.SetCookie("http://" + host, header);
            mgr.Flush();
        }
        return Task.CompletedTask;
    }

    public override Task DeleteAllCookiesAsync(CancellationToken ct = default)
    {
        DeleteAllCookiesSync();
        return Task.CompletedTask;
    }

    internal void DeleteAllCookiesSync()
    {
        var mgr = CookieManager.Instance;
        mgr?.RemoveAllCookies(null);
        mgr?.Flush();
    }
}

/// <summary><see cref="AndroidPlatform"/> 的 WebView 接入扩展方法。</summary>
public static class AndroidWebViewExtensions
{
    public static AndroidWebViewBackend UseWebView(
        this AndroidPlatform platform,
        IEnumerable<CustomSchemeRegistration>? globalSchemes = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var backend = new AndroidWebViewBackend();
        WebViewRegistry.RegisterDefault(backend, globalSchemes);
        return backend;
    }
}
