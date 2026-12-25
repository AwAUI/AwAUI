using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.iOS;
using AwAUI.Platform;
using CoreGraphics;
using Foundation;
using UIKit;
using WebKit;

namespace AwAUI.WebView.iOS;

/// <summary>
/// iOS 平台 <see cref="WKWebView"/> 后端（design/31 §4.5）：
/// 禁用滚动视图自动安全区插补以避免与 AwAUI 安全区重复扣减，支持自定义协议、JS 桥接与快照冻结。
/// </summary>
public sealed class IosWebViewBackend : WebViewBackend
{
    public override string Name => "iOS WKWebView";

    public override WebViewCapabilities Capabilities =>
        WebViewCapabilities.CustomSchemes
        | WebViewCapabilities.PreloadScripts
        | WebViewCapabilities.DevTools
        | WebViewCapabilities.SnapshotCapture
        | WebViewCapabilities.IncognitoProfile
        | WebViewCapabilities.TransparentBackground
        | WebViewCapabilities.ProcessCrashRecovery
        | WebViewCapabilities.CustomSchemeRequestHeaders;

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

        if (hostWindow is not IosWindow)
            throw new WebViewInitializationException(WebViewFailureReason.NativeHostUnsupported,
                "IosWebViewBackend requires an IosWindow host.");

        return Task.FromResult<WebViewInstance>(new IosWebViewInstance(options, events));
    }
}

internal sealed class IosWebViewInstance : WebViewInstance
{
    readonly IWebViewEvents _events;
    readonly WKWebView _webView;
    readonly WKUserContentController _userContentController;
    readonly ScriptHandler _scriptHandler;
    readonly NavDelegate _navDelegate;
    readonly SchemeHandler? _schemeHandler;
    readonly ConcurrentDictionary<string, WebResourceHandler> _resourceHandlers = new(StringComparer.OrdinalIgnoreCase);
    bool _disposed;

    internal IosWebViewInstance(WebViewCreationOptions options, IWebViewEvents events)
    {
        _events = events;
        using var config = new WKWebViewConfiguration
        {
            AllowsInlineMediaPlayback = true,
            MediaTypesRequiringUserActionForPlayback = options.AutoplayPolicy == WebViewAutoplayPolicy.AllowAll
                ? WKAudiovisualMediaTypes.None
                : WKAudiovisualMediaTypes.All,
        };
        if (options.IsIncognito)
            config.WebsiteDataStore = WKWebsiteDataStore.NonPersistentDataStore;

        _userContentController = config.UserContentController;
        _scriptHandler = new ScriptHandler(this);
        _userContentController.AddScriptMessageHandler(_scriptHandler, "awaui");

        if (options.CustomSchemes.Count > 0)
        {
            _schemeHandler = new SchemeHandler(this);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < options.CustomSchemes.Count; i++)
            {
                string scheme = options.CustomSchemes[i].Scheme;
                if (!seen.Add(scheme)) continue;
                if (WKWebView.HandlesUrlScheme(scheme)) continue;
                config.SetUrlSchemeHandler(_schemeHandler, scheme);
            }
        }

        _webView = new WKWebView(CGRect.Empty, config)
        {
            Opaque = false,
            BackgroundColor = UIColor.Clear,
        };
        if (OperatingSystem.IsIOSVersionAtLeast(16, 4))
            _webView.Inspectable = options.EnableDevTools;
        if (!string.IsNullOrEmpty(options.UserAgent))
            _webView.CustomUserAgent = options.UserAgent;

        // 安全区已由 AwAUI 布局扣减，禁止 WKWebView 再次自动插补（design/31 §4.5）
        _webView.ScrollView.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Never;

        _navDelegate = new NavDelegate(this);
        _webView.NavigationDelegate = _navDelegate;
        NativeHandle = IosNativeViewRegistry.Register(_webView, "ios_wkwebview");
    }

    public override NativeViewHandle NativeHandle { get; }
    public override string NativePostMessageExpression => "window.webkit.messageHandlers.awaui.postMessage";

    static void RunOnMainThread(Action action)
    {
        if (NSThread.IsMain) action();
        else NSRunLoop.Main.BeginInvokeOnMainThread(action);
    }

    static Task<T> RunOnMainThreadAsync<T>(Func<Task<T>> action)
    {
        if (NSThread.IsMain) return action();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        NSRunLoop.Main.BeginInvokeOnMainThread(async () =>
        {
            try { tcs.TrySetResult(await action().ConfigureAwait(false)); }
            catch (OperationCanceledException oce) { tcs.TrySetCanceled(oce.CancellationToken); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public override void Navigate(Uri uri) => RunOnMainThread(() =>
    {
        if (_disposed) return;
        using var nsUrl = new NSUrl(uri.AbsoluteUri);
        using var req = new NSUrlRequest(nsUrl);
        _webView.LoadRequest(req);
    });

    public override void LoadHtml(string html, Uri? baseUri) => RunOnMainThread(() =>
    {
        if (_disposed) return;
        NSUrl? nsBase = baseUri is not null ? new NSUrl(baseUri.AbsoluteUri) : null;
        try { _webView.LoadHtmlString(html, nsBase!); }
        finally { nsBase?.Dispose(); }
    });

    public override void GoBack() => RunOnMainThread(() => { if (!_disposed && _webView.CanGoBack) _webView.GoBack(); });
    public override void GoForward() => RunOnMainThread(() => { if (!_disposed && _webView.CanGoForward) _webView.GoForward(); });
    public override void Reload() => RunOnMainThread(() => { if (!_disposed) _webView.Reload(); });
    public override void Stop() => RunOnMainThread(() => { if (!_disposed) _webView.StopLoading(); });

    public override void SetZoomFactor(double zoom)
    {
        if (_disposed) return;
        _ = EvaluateScriptAsync($"document.documentElement.style.zoom = '{zoom.ToString(System.Globalization.CultureInfo.InvariantCulture)}'", CancellationToken.None);
    }

    public override void SetBackgroundColor(Color color) => RunOnMainThread(() =>
    {
        if (_disposed) return;
        using var uiColor = UIColor.FromRGBA(color.R, color.G, color.B, color.A);
        _webView.Opaque = color.IsOpaque;
        _webView.BackgroundColor = uiColor;
        _webView.ScrollView.BackgroundColor = uiColor;
    });

    public override void AddPreloadScript(string script) => RunOnMainThread(() =>
    {
        if (_disposed || string.IsNullOrEmpty(script)) return;
        using var nsSource = new NSString(script);
        using var userScript = new WKUserScript(nsSource, WKUserScriptInjectionTime.AtDocumentStart, isForMainFrameOnly: false);
        _userContentController.AddUserScript(userScript);
    });

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        if (_disposed) return Task.FromResult(WebScriptResult.Fail("iOS WKWebView has been disposed."));
        return RunOnMainThreadAsync(async () =>
        {
            if (ct.IsCancellationRequested) return await Task.FromCanceled<WebScriptResult>(ct).ConfigureAwait(false);
            if (_disposed) return WebScriptResult.Fail("iOS WKWebView has been disposed.");
            try
            {
                string wrapped = WebViewBridgeProtocol.WrapJsStringLiteral(
                    "(() => { const __r = (0, eval)(", script, "); return __r === undefined ? 'null' : JSON.stringify(__r); })()");
                var res = await _webView.EvaluateJavaScriptAsync(wrapped).ConfigureAwait(false);
                if (res is null || res is NSNull) return WebScriptResult.Ok("null");
                return WebScriptResult.Ok(res.ToString() ?? "null");
            }
            catch (Exception ex)
            {
                return WebScriptResult.Fail(ex.Message);
            }
        });
    }

    public override void PostWebMessage(string message) => RunOnMainThread(() =>
    {
        if (!_disposed)
            _webView.EvaluateJavaScript(WebViewBridgeProtocol.BuildDispatchCall(message), null!);
    });

    public override void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        _resourceHandlers[scheme] = handler;
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        if (_disposed) return Task.FromResult<Bitmap?>(null);
        return RunOnMainThreadAsync(async () =>
        {
            if (ct.IsCancellationRequested) return await Task.FromCanceled<Bitmap?>(ct).ConfigureAwait(false);
            if (_disposed) return null;
            try
            {
                using var cfg = new WKSnapshotConfiguration();
                using var image = await _webView.TakeSnapshotAsync(cfg).ConfigureAwait(false);
                var cg = image?.CGImage;
                if (cg is null || cg.Width <= 0 || cg.Height <= 0) return null;
                int w = (int)cg.Width;
                int h = (int)cg.Height;
                var awBmp = new Bitmap(new PixelSize(w, h), PixelFormat.Rgba8888);
                using var cs = CGColorSpace.CreateSrgb();
                using var ctx = new CGBitmapContext(
                    awBmp.Address,
                    w,
                    h,
                    8,
                    awBmp.RowBytes,
                    cs,
                    CGImageAlphaInfo.PremultipliedLast);
                ctx.DrawImage(new CGRect(0, 0, w, h), cg);
                awBmp.Invalidate();
                return awBmp;
            }
            catch
            {
                return null;
            }
        });
    }

    public override Task ClearBrowsingDataAsync(WebViewBrowsingDataKinds kinds, CancellationToken ct)
    {
        if (_disposed) return Task.CompletedTask;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnMainThread(() =>
        {
            if (_disposed) { tcs.TrySetResult(true); return; }
            var types = new HashSet<NSString>();
            if ((kinds & WebViewBrowsingDataKinds.Cookies) != 0) types.Add(WKWebsiteDataType.Cookies);
            if ((kinds & WebViewBrowsingDataKinds.Cache) != 0) types.Add(WKWebsiteDataType.DiskCache);
            if ((kinds & WebViewBrowsingDataKinds.LocalStorage) != 0) types.Add(WKWebsiteDataType.LocalStorage);
            if ((kinds & WebViewBrowsingDataKinds.IndexedDb) != 0) types.Add(WKWebsiteDataType.IndexedDBDatabases);
            if (types.Count == 0) { tcs.TrySetResult(true); return; }
            using var set = new NSSet<NSString>(System.Linq.Enumerable.ToArray(types));
            _webView.Configuration.WebsiteDataStore.RemoveDataOfTypes(set, NSDate.DistantPast, () => tcs.TrySetResult(true));
        });
        return tcs.Task;
    }

    public override void Dispose() => RunOnMainThread(() =>
    {
        if (_disposed) return;
        _disposed = true;
        IosNativeViewRegistry.Unregister(NativeHandle);
        _schemeHandler?.CancelAllTasks();
        _webView.NavigationDelegate = null!;
        _userContentController.RemoveScriptMessageHandler("awaui");
        _webView.StopLoading();
        _webView.Dispose();
        _navDelegate.Dispose();
        _scriptHandler.Dispose();
        _schemeHandler?.Dispose();
        _userContentController.Dispose();
    });

    sealed class NavDelegate : WKNavigationDelegate
    {
        readonly WeakReference<IosWebViewInstance> _ownerRef;
        public NavDelegate(IosWebViewInstance owner) => _ownerRef = new WeakReference<IosWebViewInstance>(owner);

        bool TryGetOwner(out IosWebViewInstance owner) =>
            _ownerRef.TryGetTarget(out owner!) && !owner._disposed;

        public override void DecidePolicy(WKWebView webView, WKNavigationAction navigationAction, Action<WKNavigationActionPolicy> decisionHandler)
        {
            var policy = WKNavigationActionPolicy.Allow;
            string? urlStr = navigationAction.Request?.Url?.AbsoluteString;
            if (TryGetOwner(out var owner) && urlStr is not null && Uri.TryCreate(urlStr, UriKind.Absolute, out var uri))
            {
                if (navigationAction.TargetFrame is null)
                {
                    var newWin = new WebNewWindowRequestedEventArgs(uri, isUserInitiated: true);
                    owner._events.OnNewWindowRequested(newWin);
                    if (newWin.Handled) policy = WKNavigationActionPolicy.Cancel;
                }
                else
                {
                    var args = new WebNavigationStartingEventArgs(uri, isMainFrame: navigationAction.TargetFrame.MainFrame);
                    owner._events.OnNavigationStarting(args);
                    if (args.Cancel) policy = WKNavigationActionPolicy.Cancel;
                }
            }
            decisionHandler(policy);
        }

        public override void DidFinishNavigation(WKWebView webView, WKNavigation navigation)
        {
            if (!TryGetOwner(out var owner)) return;
            string urlStr = webView.Url?.AbsoluteString ?? "about:blank";
            if (!Uri.TryCreate(urlStr, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");
            owner._events.OnHistoryStateChanged(webView.CanGoBack, webView.CanGoForward);
            owner._events.OnTitleChanged(webView.Title ?? string.Empty);
            owner._events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(uri, isSuccess: true));
        }

        public override void DidFailNavigation(WKWebView webView, WKNavigation navigation, NSError error) =>
            NotifyFail(webView, error);

        public override void DidFailProvisionalNavigation(WKWebView webView, WKNavigation navigation, NSError error) =>
            NotifyFail(webView, error);

        public override void ContentProcessDidTerminate(WKWebView webView)
        {
            if (TryGetOwner(out var owner)) owner._events.OnProcessTerminated(WebProcessTerminationKind.Crashed);
        }

        void NotifyFail(WKWebView webView, NSError? error)
        {
            if (!TryGetOwner(out var owner)) return;
            string urlStr = webView.Url?.AbsoluteString ?? "about:blank";
            if (!Uri.TryCreate(urlStr, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");
            owner._events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(
                uri,
                isSuccess: false,
                errorMessage: error?.LocalizedDescription,
                platformErrorCode: error is null ? null : unchecked((int)error.Code)));
        }
    }

    sealed class ScriptHandler : NSObject, IWKScriptMessageHandler
    {
        readonly WeakReference<IosWebViewInstance> _ownerRef;
        public ScriptHandler(IosWebViewInstance owner) => _ownerRef = new WeakReference<IosWebViewInstance>(owner);

        public void DidReceiveScriptMessage(WKUserContentController userContentController, WKScriptMessage message)
        {
            if (!_ownerRef.TryGetTarget(out var owner) || owner._disposed) return;
            string payload = message.Body?.ToString() ?? string.Empty;
            var sec = message.FrameInfo?.SecurityOrigin;
            string origin = string.Empty;
            if (sec is not null && !string.IsNullOrEmpty(sec.Protocol) && !string.IsNullOrEmpty(sec.Host))
            {
                long port = sec.Port;
                bool isDefaultPort = port <= 0
                    || (string.Equals(sec.Protocol, "http", StringComparison.OrdinalIgnoreCase) && port == 80)
                    || (string.Equals(sec.Protocol, "https", StringComparison.OrdinalIgnoreCase) && port == 443);
                origin = isDefaultPort ? $"{sec.Protocol}://{sec.Host}" : $"{sec.Protocol}://{sec.Host}:{port}";
            }
            owner._events.OnWebMessageReceived(payload, origin);
        }
    }

    sealed class SchemeHandler : NSObject, IWKUrlSchemeHandler
    {
        readonly WeakReference<IosWebViewInstance> _ownerRef;
        readonly Dictionary<IntPtr, CancellationTokenSource> _activeTasks = new();

        public SchemeHandler(IosWebViewInstance owner) => _ownerRef = new WeakReference<IosWebViewInstance>(owner);

        public void CancelAllTasks()
        {
            foreach (var cts in _activeTasks.Values)
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
            _activeTasks.Clear();
        }

        public void StartUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask)
        {
            string? urlStr = urlSchemeTask.Request?.Url?.AbsoluteString;
            if (!_ownerRef.TryGetTarget(out var owner) || owner._disposed
                || urlStr is null || !Uri.TryCreate(urlStr, UriKind.Absolute, out var uri)
                || !owner._resourceHandlers.TryGetValue(uri.Scheme, out var handler))
            {
                using var err = new NSError(NSError.NSUrlErrorDomain, -1002);
                urlSchemeTask.DidFailWithError(err);
                return;
            }

            Dictionary<string, string>? headers = null;
            if (urlSchemeTask.Request?.Headers is { Count: > 0 } nsHeaders)
            {
                headers = new Dictionary<string, string>((int)nsHeaders.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in nsHeaders)
                {
                    string name = kv.Key?.ToString() ?? string.Empty;
                    if (name.Length == 0) continue;
                    string value = kv.Value?.ToString() ?? string.Empty;
                    headers[name] = headers.TryGetValue(name, out var existing) && existing.Length > 0
                        ? string.Concat(existing, ", ", value)
                        : value;
                }
            }

            WebResourceRequest req;
            try { req = new WebResourceRequest(uri, urlSchemeTask.Request?.HttpMethod ?? "GET", headers); }
            catch
            {
                using var err = new NSError(NSError.NSUrlErrorDomain, -1000);
                urlSchemeTask.DidFailWithError(err);
                return;
            }

            var cts = new CancellationTokenSource();
            IntPtr taskHandle = urlSchemeTask.Handle.Handle;
            _activeTasks[taskHandle] = cts;
            _ = CompleteAsync(this, handler, req, urlSchemeTask, taskHandle, urlSchemeTask.Request!.Url!, cts.Token);
        }

        static async Task CompleteAsync(
            SchemeHandler self,
            WebResourceHandler handler,
            WebResourceRequest request,
            IWKUrlSchemeTask task,
            IntPtr taskHandle,
            NSUrl nsUrl,
            CancellationToken ct)
        {
            int status = 404;
            string contentType = "application/octet-stream";
            byte[] bytes = Array.Empty<byte>();
            List<KeyValuePair<string, string>>? extraHeaders = null;
            bool failed = false;

            try
            {
                using var response = await handler.HandleAsync(request, ct).ConfigureAwait(false);
                if (response is not null)
                {
                    status = response.StatusCode;
                    contentType = response.ContentType;
                    using var ms = new MemoryStream();
                    await response.Content.CopyToAsync(ms, ct).ConfigureAwait(false);
                    bytes = ms.ToArray();
                    if (response.Headers.Count > 0)
                    {
                        extraHeaders = new List<KeyValuePair<string, string>>(response.Headers.Count);
                        foreach (var kv in response.Headers) extraHeaders.Add(kv);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                failed = true;
            }

            // WKURLSchemeTask 的回调严格要求在主线程执行，且必须检查是否已被 StopUrlSchemeTask 终止
            NSRunLoop.Main.BeginInvokeOnMainThread(() =>
            {
                if (!self._activeTasks.Remove(taskHandle, out var cts)) return;
                cts.Dispose();
                if (!self._ownerRef.TryGetTarget(out var owner) || owner._disposed) return;
                if (failed)
                {
                    using var err = new NSError(NSError.NSUrlErrorDomain, -1011);
                    task.DidFailWithError(err);
                    return;
                }

                using var headerDict = new NSMutableDictionary<NSString, NSString>();
                using var ctKey = new NSString("Content-Type");
                using var ctVal = new NSString(contentType);
                using var clKey = new NSString("Content-Length");
                using var clVal = new NSString(bytes.Length.ToString());
                headerDict[ctKey] = ctVal;
                headerDict[clKey] = clVal;
                if (extraHeaders is not null)
                {
                    for (int i = 0; i < extraHeaders.Count; i++)
                    {
                        using var k = new NSString(extraHeaders[i].Key);
                        using var v = new NSString(extraHeaders[i].Value);
                        headerDict[k] = v;
                    }
                }

                using var httpResp = new NSHttpUrlResponse(nsUrl, status, "HTTP/1.1", headerDict);
                using var data = NSData.FromArray(bytes);
                task.DidReceiveResponse(httpResp);
                task.DidReceiveData(data);
                task.DidFinish();
            });
        }

        public void StopUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask)
        {
            IntPtr taskHandle = urlSchemeTask.Handle.Handle;
            if (_activeTasks.Remove(taskHandle, out var cts))
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }
    }
}

/// <summary><see cref="IosPlatform"/> 的 WebView 接入扩展方法。</summary>
public static class IosWebViewExtensions
{
    public static IosWebViewBackend UseWebView(
        this IosPlatform platform,
        IEnumerable<CustomSchemeRegistration>? globalSchemes = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var backend = new IosWebViewBackend();
        WebViewRegistry.RegisterDefault(backend, globalSchemes);
        return backend;
    }
}
