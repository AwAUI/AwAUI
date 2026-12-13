using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.WebView.MacOS.Interop;
using static AwAUI.WebView.MacOS.Interop.WebKitObjC;

namespace AwAUI.WebView.MacOS;

/// <summary>
/// macOS 平台 WebView 后端（design/31 §4.2，D56）：
/// 基于系统内置 <c>WKWebView</c> 与裸 <c>objc_msgSend</c> 实现，零外部依赖、支持 NativeAOT。
/// </summary>
public sealed class MacWebViewBackend : WebViewBackend
{
    public override string Name => "macOS WKWebView";

    public override WebViewCapabilities Capabilities =>
        WebViewCapabilities.CustomSchemes
        | WebViewCapabilities.PreloadScripts
        | WebViewCapabilities.DevTools
        | WebViewCapabilities.SnapshotCapture
        | WebViewCapabilities.IncognitoProfile
        | WebViewCapabilities.TransparentBackground
        | WebViewCapabilities.ProcessCrashRecovery;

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

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, "MacWebViewBackend can only run on macOS.");

        if (!EnsureWebKitLoaded())
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, "Failed to load /System/Library/Frameworks/WebKit.framework/WebKit.");

        var instance = new MacWebViewInstance(options, events);
        return Task.FromResult<WebViewInstance>(instance);
    }
}

/// <summary>单个 macOS <c>WKWebView</c> 实例控制面。</summary>
internal sealed unsafe class MacWebViewInstance : WebViewInstance
{
    const long WKNavigationActionPolicyCancel = 0;
    const long WKNavigationActionPolicyAllow = 1;
    const long WKUserScriptInjectionTimeAtDocumentStart = 0;

    static readonly ConcurrentDictionary<IntPtr, MacWebViewInstance> s_byDelegate = new();
    static readonly ConcurrentDictionary<IntPtr, MacWebViewInstance> s_byScriptHandler = new();
    static readonly ConcurrentDictionary<IntPtr, MacWebViewInstance> s_bySchemeHandler = new();
    static readonly object s_classRegGate = new();
    static bool s_classesRegistered;

#if NET8_0_OR_GREATER
    static readonly IntPtr s_evalBlockInvokePtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnEvalCompleted;
    static readonly IntPtr s_snapshotBlockInvokePtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnSnapshotCompleted;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void DecidePolicyCallback(IntPtr self, IntPtr sel, IntPtr webView, IntPtr navigationAction, IntPtr decisionHandler);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void NavFinishedCallback(IntPtr self, IntPtr sel, IntPtr webView, IntPtr navigation);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void NavFailedCallback(IntPtr self, IntPtr sel, IntPtr webView, IntPtr navigation, IntPtr error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ProcessTerminatedCallback(IntPtr self, IntPtr sel, IntPtr webView);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ScriptMessageCallback(IntPtr self, IntPtr sel, IntPtr userContentController, IntPtr message);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void SchemeTaskCallback(IntPtr self, IntPtr sel, IntPtr webView, IntPtr urlSchemeTask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void EvalCompletionBlockCallback(IntPtr block, IntPtr result, IntPtr error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void SnapshotCompletionBlockCallback(IntPtr block, IntPtr nsImage, IntPtr error);

    static readonly EvalCompletionBlockCallback s_evalBlockInvoke = OnEvalCompleted;
    static readonly SnapshotCompletionBlockCallback s_snapshotBlockInvoke = OnSnapshotCompleted;
    static readonly IntPtr s_evalBlockInvokePtr = Marshal.GetFunctionPointerForDelegate(s_evalBlockInvoke);
    static readonly IntPtr s_snapshotBlockInvokePtr = Marshal.GetFunctionPointerForDelegate(s_snapshotBlockInvoke);
#endif

    readonly IWebViewEvents _events;
    readonly ConcurrentDictionary<string, WebResourceHandler> _resourceHandlers = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<IntPtr, byte> _activeSchemeTasks = new();
    IntPtr _webView;
    IntPtr _userContentController;
    IntPtr _navDelegate;
    IntPtr _scriptHandler;
    IntPtr _schemeHandler;
    bool _disposed;

    internal MacWebViewInstance(WebViewCreationOptions options, IWebViewEvents events)
    {
        _events = events;
        EnsureDelegateClassesRegistered();

        IntPtr pool = objc_autoreleasePoolPush();
        IntPtr config = IntPtr.Zero;
        try
        {
            config = Send(Send(Class("WKWebViewConfiguration"), Sel("alloc")), Sel("init"));
            if (options.IsIncognito)
            {
                IntPtr nonPersistent = Send(Class("WKWebsiteDataStore"), Sel("nonPersistentDataStore"));
                SendVoid(config, Sel("setWebsiteDataStore:"), nonPersistent);
            }

            IntPtr prefs = Send(config, Sel("preferences"));
            if (prefs != IntPtr.Zero)
            {
                if (options.EnableDevTools)
                {
                    IntPtr yesNum = SendBoolObj(Class("NSNumber"), Sel("numberWithBool:"), 1);
                    SendVoid(prefs, Sel("setValue:forKey:"), yesNum, ToNSString("developerExtrasEnabled"));
                }
                if (!options.AllowJavaScript && SendByte(prefs, Sel("respondsToSelector:"), Sel("setJavaScriptEnabled:")) != 0)
                    SendVoidBool(prefs, Sel("setJavaScriptEnabled:"), 0);
            }

            if (options.AutoplayPolicy == WebViewAutoplayPolicy.AllowAll
                && SendByte(config, Sel("respondsToSelector:"), Sel("setMediaTypesRequiringUserActionForPlayback:")) != 0)
            {
                SendVoidULong(config, Sel("setMediaTypesRequiringUserActionForPlayback:"), 0);
            }

            _userContentController = Retain(Send(config, Sel("userContentController")));
            _scriptHandler = Send(Send(Class("AwAUIWKScriptHandler"), Sel("alloc")), Sel("init"));
            s_byScriptHandler[_scriptHandler] = this;
            SendVoid(_userContentController, Sel("addScriptMessageHandler:name:"), _scriptHandler, ToNSString("awaui"));

            if (options.CustomSchemes.Count > 0)
            {
                _schemeHandler = Send(Send(Class("AwAUIWKSchemeHandler"), Sel("alloc")), Sel("init"));
                s_bySchemeHandler[_schemeHandler] = this;
                IntPtr wkCls = Class("WKWebView");
                bool canCheckHandles = SendByte(wkCls, Sel("respondsToSelector:"), Sel("handlesURLScheme:")) != 0;
                var seenSchemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < options.CustomSchemes.Count; i++)
                {
                    string scheme = options.CustomSchemes[i].Scheme;
                    if (!seenSchemes.Add(scheme)) continue;
                    // 跳过 WebKit 内置已处理协议（http/https/file/data/about/blob/ftp 等），避免 NSInvalidArgumentException
                    if (canCheckHandles && SendByte(wkCls, Sel("handlesURLScheme:"), ToNSString(scheme)) != 0)
                        continue;
                    if (string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(scheme, "file", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(scheme, "about", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(scheme, "data", StringComparison.OrdinalIgnoreCase))
                        continue;
                    SendVoid(config, Sel("setURLSchemeHandler:forURLScheme:"), _schemeHandler, ToNSString(scheme));
                }
            }

            _webView = Send(Send(Class("WKWebView"), Sel("alloc")), Sel("initWithFrame:configuration:"), new NSRect(0, 0, 1, 1), config);
            Release(config);
            config = IntPtr.Zero;
            if (_webView == IntPtr.Zero)
                throw new WebViewInitializationException(WebViewFailureReason.InternalError, "WKWebView initialization returned nil.");

            if (!string.IsNullOrEmpty(options.UserAgent)
                && SendByte(_webView, Sel("respondsToSelector:"), Sel("setCustomUserAgent:")) != 0)
            {
                SendVoid(_webView, Sel("setCustomUserAgent:"), ToNSString(options.UserAgent));
            }

            // 关闭默认白色底板绘制，避免深色主题首次加载闪烁（design/31 §4.2）
            IntPtr noNum = SendBoolObj(Class("NSNumber"), Sel("numberWithBool:"), 0);
            SendVoid(_webView, Sel("setValue:forKey:"), noNum, ToNSString("drawsBackground"));

            _navDelegate = Send(Send(Class("AwAUIWKNavDelegate"), Sel("alloc")), Sel("init"));
            s_byDelegate[_navDelegate] = this;
            SendVoid(_webView, Sel("setNavigationDelegate:"), _navDelegate);

            NativeHandle = new NativeViewHandle(_webView);
        }
        catch
        {
            if (config != IntPtr.Zero) Release(config);
            Dispose();
            throw;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public override NativeViewHandle NativeHandle { get; }

    public override string NativePostMessageExpression => "window.webkit.messageHandlers.awaui.postMessage";

    public override void Navigate(Uri uri)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr req = Send(Class("NSURLRequest"), Sel("requestWithURL:"), ToNSUrl(uri));
            Send(_webView, Sel("loadRequest:"), req);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public override void LoadHtml(string html, Uri? baseUri)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr url = baseUri is not null ? ToNSUrl(baseUri) : IntPtr.Zero;
            Send(_webView, Sel("loadHTMLString:baseURL:"), ToNSString(html), url);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public override void GoBack() { if (!_disposed && _webView != IntPtr.Zero) Send(_webView, Sel("goBack")); }
    public override void GoForward() { if (!_disposed && _webView != IntPtr.Zero) Send(_webView, Sel("goForward")); }
    public override void Reload() { if (!_disposed && _webView != IntPtr.Zero) Send(_webView, Sel("reload")); }
    public override void Stop() { if (!_disposed && _webView != IntPtr.Zero) SendVoid(_webView, Sel("stopLoading")); }

    public override void SetZoomFactor(double zoom)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        if (SendByte(_webView, Sel("respondsToSelector:"), Sel("setPageZoom:")) != 0)
            SendVoidDouble(_webView, Sel("setPageZoom:"), zoom);
    }

    public override void SetBackgroundColor(Color color)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            SendVoidBool(_webView, Sel("setWantsLayer:"), 1);
            IntPtr layer = Send(_webView, Sel("layer"));
            if (layer != IntPtr.Zero)
            {
                IntPtr cgColor = CGColorCreateGenericRGB(color.R, color.G, color.B, color.A);
                if (cgColor != IntPtr.Zero)
                {
                    try { SendVoid(layer, Sel("setBackgroundColor:"), cgColor); }
                    finally { CGColorRelease(cgColor); }
                }
            }
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public override void AddPreloadScript(string script)
    {
        if (_disposed || _userContentController == IntPtr.Zero) return;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr userScript = Send(
                Send(Class("WKUserScript"), Sel("alloc")),
                Sel("initWithSource:injectionTime:forMainFrameOnly:"),
                ToNSString(script),
                WKUserScriptInjectionTimeAtDocumentStart,
                (byte)0);
            SendVoid(_userContentController, Sel("addUserScript:"), userScript);
            Release(userScript);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        if (_disposed || _webView == IntPtr.Zero)
            return Task.FromResult(WebScriptResult.Fail("WKWebView has been disposed."));

        var tcs = new TaskCompletionSource<WebScriptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ct.CanBeCanceled)
            ct.Register(static s => ((TaskCompletionSource<WebScriptResult>)s!).TrySetCanceled(), tcs);

        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            // 用间接 eval 兼容表达式与多语句脚本，并始终返回 JSON 字符串（含 "null"）避免 NSNull 变成 "<null>"
            string literal = WebViewBridgeProtocol.EncodeJsStringLiteral(script);
            string wrapped = "(() => { const __r = (0, eval)(" + literal + "); return __r === undefined ? 'null' : JSON.stringify(__r); })()";
            IntPtr block = AllocContextBlock(s_evalBlockInvokePtr, tcs);
            SendVoid(_webView, Sel("evaluateJavaScript:completionHandler:"), ToNSString(wrapped), block);
        }
        finally { objc_autoreleasePoolPop(pool); }
        return tcs.Task;
    }

    public override void PostWebMessage(string message)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            SendVoid(_webView, Sel("evaluateJavaScript:completionHandler:"), ToNSString(WebViewBridgeProtocol.BuildDispatchCall(message)), IntPtr.Zero);
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    public override void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        _resourceHandlers[scheme] = handler;
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        if (_disposed || _webView == IntPtr.Zero) return Task.FromResult<Bitmap?>(null);
        if (SendByte(_webView, Sel("respondsToSelector:"), Sel("takeSnapshotWithConfiguration:completionHandler:")) == 0)
            return Task.FromResult<Bitmap?>(null);

        var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ct.CanBeCanceled)
            ct.Register(static s => ((TaskCompletionSource<Bitmap?>)s!).TrySetCanceled(), tcs);
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr block = AllocContextBlock(s_snapshotBlockInvokePtr, tcs);
            SendVoid(_webView, Sel("takeSnapshotWithConfiguration:completionHandler:"), IntPtr.Zero, block);
        }
        finally { objc_autoreleasePoolPop(pool); }
        return tcs.Task;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activeSchemeTasks.Clear();
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            if (_webView != IntPtr.Zero)
            {
                SendVoid(_webView, Sel("setNavigationDelegate:"), IntPtr.Zero);
                SendVoid(_webView, Sel("stopLoading"));
            }
            if (_userContentController != IntPtr.Zero)
            {
                SendVoid(_userContentController, Sel("removeScriptMessageHandlerForName:"), ToNSString("awaui"));
                Release(_userContentController);
                _userContentController = IntPtr.Zero;
            }
            if (_navDelegate != IntPtr.Zero)
            {
                s_byDelegate.TryRemove(_navDelegate, out _);
                Release(_navDelegate);
                _navDelegate = IntPtr.Zero;
            }
            if (_scriptHandler != IntPtr.Zero)
            {
                s_byScriptHandler.TryRemove(_scriptHandler, out _);
                Release(_scriptHandler);
                _scriptHandler = IntPtr.Zero;
            }
            if (_schemeHandler != IntPtr.Zero)
            {
                s_bySchemeHandler.TryRemove(_schemeHandler, out _);
                Release(_schemeHandler);
                _schemeHandler = IntPtr.Zero;
            }
            if (_webView != IntPtr.Zero)
            {
                Release(_webView);
                _webView = IntPtr.Zero;
            }
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    // ------------------------------------------------------------ ObjC 回调桥接

    static void EnsureDelegateClassesRegistered()
    {
        if (s_classesRegistered) return;
        lock (s_classRegGate)
        {
            if (s_classesRegistered) return;
#if NET8_0_OR_GREATER
            IntPtr impDecide = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnDecidePolicy;
            IntPtr impFinish = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnDidFinishNavigation;
            IntPtr impFail = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnDidFailNavigation;
            IntPtr impTerm = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnProcessTerminated;
            IntPtr impMsg = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnScriptMessage;
            IntPtr impStart = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnStartSchemeTask;
            IntPtr impStop = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnStopSchemeTask;
#else
            DecidePolicyCallback dDecide = OnDecidePolicy; PinDelegate(dDecide);
            NavFinishedCallback dFinish = OnDidFinishNavigation; PinDelegate(dFinish);
            NavFailedCallback dFail = OnDidFailNavigation; PinDelegate(dFail);
            ProcessTerminatedCallback dTerm = OnProcessTerminated; PinDelegate(dTerm);
            ScriptMessageCallback dMsg = OnScriptMessage; PinDelegate(dMsg);
            SchemeTaskCallback dStart = OnStartSchemeTask; PinDelegate(dStart);
            SchemeTaskCallback dStop = OnStopSchemeTask; PinDelegate(dStop);
            IntPtr impDecide = Marshal.GetFunctionPointerForDelegate(dDecide);
            IntPtr impFinish = Marshal.GetFunctionPointerForDelegate(dFinish);
            IntPtr impFail = Marshal.GetFunctionPointerForDelegate(dFail);
            IntPtr impTerm = Marshal.GetFunctionPointerForDelegate(dTerm);
            IntPtr impMsg = Marshal.GetFunctionPointerForDelegate(dMsg);
            IntPtr impStart = Marshal.GetFunctionPointerForDelegate(dStart);
            IntPtr impStop = Marshal.GetFunctionPointerForDelegate(dStop);
#endif
            RegisterClass("AwAUIWKNavDelegate", "NSObject", new (string, string, IntPtr)[]
            {
                ("webView:decidePolicyForNavigationAction:decisionHandler:", "v@:@@@", impDecide),
                ("webView:didFinishNavigation:", "v@:@@", impFinish),
                ("webView:didFailNavigation:withError:", "v@:@@@", impFail),
                ("webView:didFailProvisionalNavigation:withError:", "v@:@@@", impFail),
                ("webViewWebContentProcessDidTerminate:", "v@:@", impTerm),
            });
            RegisterClass("AwAUIWKScriptHandler", "NSObject", new (string, string, IntPtr)[]
            {
                ("userContentController:didReceiveScriptMessage:", "v@:@@", impMsg),
            });
            RegisterClass("AwAUIWKSchemeHandler", "NSObject", new (string, string, IntPtr)[]
            {
                ("webView:startURLSchemeTask:", "v@:@@", impStart),
                ("webView:stopURLSchemeTask:", "v@:@@", impStop),
            });
            s_classesRegistered = true;
        }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnDecidePolicy(IntPtr self, IntPtr sel, IntPtr webView, IntPtr navigationAction, IntPtr decisionHandler)
    {
        long policy = WKNavigationActionPolicyAllow;
        try
        {
            if (s_byDelegate.TryGetValue(self, out var inst) && !inst._disposed)
            {
                IntPtr req = Send(navigationAction, Sel("request"));
                IntPtr nsUrl = req != IntPtr.Zero ? Send(req, Sel("URL")) : IntPtr.Zero;
                string urlStr = nsUrl != IntPtr.Zero ? FromNSString(Send(nsUrl, Sel("absoluteString"))) : string.Empty;
                if (Uri.TryCreate(urlStr, UriKind.Absolute, out var uri))
                {
                    IntPtr targetFrame = Send(navigationAction, Sel("targetFrame"));
                    if (targetFrame == IntPtr.Zero)
                    {
                        var newWin = new WebNewWindowRequestedEventArgs(uri, isUserInitiated: true);
                        inst._events.OnNewWindowRequested(newWin);
                        if (newWin.Handled) policy = WKNavigationActionPolicyCancel;
                    }
                    else
                    {
                        bool isMainFrame = SendByte(targetFrame, Sel("isMainFrame")) != 0;
                        var args = new WebNavigationStartingEventArgs(uri, isMainFrame: isMainFrame);
                        inst._events.OnNavigationStarting(args);
                        if (args.Cancel) policy = WKNavigationActionPolicyCancel;
                    }
                }
            }
        }
        catch { }
        InvokeLongDecisionBlock(decisionHandler, policy);
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnDidFinishNavigation(IntPtr self, IntPtr sel, IntPtr webView, IntPtr navigation)
    {
        try
        {
            if (!s_byDelegate.TryGetValue(self, out var inst) || inst._disposed) return;
            IntPtr nsUrl = Send(webView, Sel("URL"));
            string urlStr = nsUrl != IntPtr.Zero ? FromNSString(Send(nsUrl, Sel("absoluteString"))) : "about:blank";
            if (!Uri.TryCreate(urlStr, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");

            bool canBack = SendByte(webView, Sel("canGoBack")) != 0;
            bool canFwd = SendByte(webView, Sel("canGoForward")) != 0;
            inst._events.OnHistoryStateChanged(canBack, canFwd);

            string title = FromNSString(Send(webView, Sel("title")));
            inst._events.OnTitleChanged(title);
            inst._events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(uri, isSuccess: true));
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnDidFailNavigation(IntPtr self, IntPtr sel, IntPtr webView, IntPtr navigation, IntPtr error)
    {
        try
        {
            if (!s_byDelegate.TryGetValue(self, out var inst) || inst._disposed) return;
            IntPtr nsUrl = Send(webView, Sel("URL"));
            string urlStr = nsUrl != IntPtr.Zero ? FromNSString(Send(nsUrl, Sel("absoluteString"))) : "about:blank";
            if (!Uri.TryCreate(urlStr, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");
            string errText = error != IntPtr.Zero ? FromNSString(Send(error, Sel("localizedDescription"))) : "Navigation failed.";
            int? platformErrorCode = error != IntPtr.Zero
                ? unchecked((int)Send(error, Sel("code")).ToInt64())
                : null;
            inst._events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(
                uri,
                isSuccess: false,
                errorMessage: errText,
                platformErrorCode: platformErrorCode));
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnProcessTerminated(IntPtr self, IntPtr sel, IntPtr webView)
    {
        try
        {
            if (s_byDelegate.TryGetValue(self, out var inst) && !inst._disposed)
                inst._events.OnProcessTerminated(WebProcessTerminationKind.Crashed);
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnScriptMessage(IntPtr self, IntPtr sel, IntPtr userContentController, IntPtr message)
    {
        try
        {
            if (!s_byScriptHandler.TryGetValue(self, out var inst) || inst._disposed) return;
            IntPtr body = Send(message, Sel("body"));
            string payload = body != IntPtr.Zero ? FromNSString(Send(body, Sel("description"))) : string.Empty;
            string origin = string.Empty;
            IntPtr frameInfo = Send(message, Sel("frameInfo"));
            if (frameInfo != IntPtr.Zero)
            {
                IntPtr secOrigin = Send(frameInfo, Sel("securityOrigin"));
                if (secOrigin != IntPtr.Zero)
                {
                    string proto = FromNSString(Send(secOrigin, Sel("protocol")));
                    string host = FromNSString(Send(secOrigin, Sel("host")));
                    if (!string.IsNullOrEmpty(proto) && !string.IsNullOrEmpty(host))
                        origin = proto + "://" + host;
                }
            }
            inst._events.OnWebMessageReceived(payload, origin);
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnStartSchemeTask(IntPtr self, IntPtr sel, IntPtr webView, IntPtr urlSchemeTask)
    {
        try
        {
            if (!s_bySchemeHandler.TryGetValue(self, out var inst) || inst._disposed)
            {
                FailSchemeTask(urlSchemeTask, -999);
                return;
            }
            IntPtr req = Send(urlSchemeTask, Sel("request"));
            IntPtr nsUrl = req != IntPtr.Zero ? Send(req, Sel("URL")) : IntPtr.Zero;
            string urlStr = nsUrl != IntPtr.Zero ? FromNSString(Send(nsUrl, Sel("absoluteString"))) : string.Empty;
            string method = req != IntPtr.Zero ? FromNSString(Send(req, Sel("HTTPMethod"))) : "GET";
            if (!Uri.TryCreate(urlStr, UriKind.Absolute, out var uri) || !inst._resourceHandlers.TryGetValue(uri.Scheme, out var handler))
            {
                FailSchemeTask(urlSchemeTask, -1002);
                return;
            }

            WebResourceRequest resourceRequest;
            try { resourceRequest = new WebResourceRequest(uri, method); }
            catch
            {
                FailSchemeTask(urlSchemeTask, -1000);
                return;
            }

            inst._activeSchemeTasks[urlSchemeTask] = 1;
            IntPtr retainedTask = Retain(urlSchemeTask);
            IntPtr retainedUrl = Retain(nsUrl);
            _ = HandleSchemeTaskAsync(inst, handler, resourceRequest, retainedTask, retainedUrl);
        }
        catch
        {
            try { FailSchemeTask(urlSchemeTask, -1); } catch { }
        }
    }

    static void FailSchemeTask(IntPtr urlSchemeTask, long errorCode)
    {
        if (urlSchemeTask == IntPtr.Zero) return;
        IntPtr err = CreateNSError("NSURLErrorDomain", errorCode);
        if (err != IntPtr.Zero) SendVoid(urlSchemeTask, Sel("didFailWithError:"), err);
    }

    static async Task HandleSchemeTaskAsync(
        MacWebViewInstance inst,
        WebResourceHandler handler,
        WebResourceRequest request,
        IntPtr task,
        IntPtr nsUrl)
    {
        int status = 404;
        string contentType = "application/octet-stream";
        byte[] bytes = Array.Empty<byte>();
        List<KeyValuePair<string, string>>? extraHeaders = null;

        try
        {
            using var response = await handler.HandleAsync(request, CancellationToken.None).ConfigureAwait(false);
            if (response is not null)
            {
                status = response.StatusCode;
                contentType = response.ContentType;
                using var ms = new MemoryStream();
                await response.Content.CopyToAsync(ms).ConfigureAwait(false);
                bytes = ms.ToArray();
                if (response.Headers.Count > 0)
                {
                    extraHeaders = new List<KeyValuePair<string, string>>(response.Headers.Count);
                    foreach (var kv in response.Headers) extraHeaders.Add(kv);
                }
            }
        }
        catch
        {
            status = 500;
            contentType = "text/plain; charset=utf-8";
            bytes = Array.Empty<byte>();
        }

        // WKURLSchemeTask 的回调必须在主队列调用，且须避开已被 stopURLSchemeTask 取消的任务
        DispatchMainAsync(() =>
        {
            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                if (!inst._disposed && inst._activeSchemeTasks.TryRemove(task, out _))
                {
                    IntPtr headers = Send(Class("NSMutableDictionary"), Sel("dictionary"));
                    SendVoid(headers, Sel("setObject:forKey:"), ToNSString(contentType), ToNSString("Content-Type"));
                    SendVoid(headers, Sel("setObject:forKey:"), ToNSString(bytes.Length.ToString()), ToNSString("Content-Length"));
                    if (extraHeaders is not null)
                    {
                        for (int i = 0; i < extraHeaders.Count; i++)
                            SendVoid(headers, Sel("setObject:forKey:"), ToNSString(extraHeaders[i].Value), ToNSString(extraHeaders[i].Key));
                    }

                    IntPtr httpResp = SendHttpResponse(
                        Send(Class("NSHTTPURLResponse"), Sel("alloc")),
                        Sel("initWithURL:statusCode:HTTPVersion:headerFields:"),
                        nsUrl,
                        status,
                        ToNSString("HTTP/1.1"),
                        headers);

                    if (httpResp != IntPtr.Zero)
                    {
                        SendVoid(task, Sel("didReceiveResponse:"), httpResp);
                        SendVoid(task, Sel("didReceiveData:"), ToNSData(bytes));
                        SendVoid(task, Sel("didFinish"));
                        Release(httpResp);
                    }
                    else
                    {
                        FailSchemeTask(task, -1011);
                    }
                }
            }
            catch { }
            finally
            {
                Release(nsUrl);
                Release(task);
                objc_autoreleasePoolPop(pool);
            }
        });
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnStopSchemeTask(IntPtr self, IntPtr sel, IntPtr webView, IntPtr urlSchemeTask)
    {
        try
        {
            if (s_bySchemeHandler.TryGetValue(self, out var inst))
                inst._activeSchemeTasks.TryRemove(urlSchemeTask, out _);
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnEvalCompleted(IntPtr block, IntPtr result, IntPtr error)
    {
        try
        {
            var tcs = TakeContextAndFreeBlock<TaskCompletionSource<WebScriptResult>>(block);
            if (error != IntPtr.Zero)
            {
                tcs.TrySetResult(WebScriptResult.Fail(FromNSString(Send(error, Sel("localizedDescription")))));
                return;
            }
            if (result == IntPtr.Zero || SendByte(result, Sel("isKindOfClass:"), Class("NSNull")) != 0)
            {
                tcs.TrySetResult(WebScriptResult.Ok("null"));
                return;
            }
            tcs.TrySetResult(WebScriptResult.Ok(FromNSString(Send(result, Sel("description")))));
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnSnapshotCompleted(IntPtr block, IntPtr nsImage, IntPtr error)
    {
        try
        {
            var tcs = TakeContextAndFreeBlock<TaskCompletionSource<Bitmap?>>(block);
            if (error != IntPtr.Zero || nsImage == IntPtr.Zero)
            {
                tcs.TrySetResult(null);
                return;
            }
            try
            {
                tcs.TrySetResult(ConvertNSImageToBitmap(nsImage));
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        }
        catch { }
    }
}
