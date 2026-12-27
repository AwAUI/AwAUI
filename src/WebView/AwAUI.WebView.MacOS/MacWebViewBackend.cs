using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.MacOS;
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
        | WebViewCapabilities.ProcessCrashRecovery
        | WebViewCapabilities.CustomSchemeRequestHeaders
        | WebViewCapabilities.CustomSchemeRequestBody
        | WebViewCapabilities.CustomSchemeStreamingResponse;

    public override WebViewAvailabilityResult CheckAvailability(WindowImpl hostWindow)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));
        return EvaluateAvailability(
            isMacOs: RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
            hasNativeHost: hostWindow.GetFeature<NativeViewHostManager>() is not null,
            isMacWindow: hostWindow is MacWindow,
            hasWindowHandle: hostWindow.TryGetPlatformHandle() is not null,
            windowTypeName: hostWindow.GetType().Name,
            loadWebKit: EnsureWebKitLoaded,
            backend: this);
    }

    internal static WebViewAvailabilityResult EvaluateAvailability(
        bool isMacOs,
        bool hasNativeHost,
        bool isMacWindow,
        bool hasWindowHandle,
        string windowTypeName,
        Func<bool> loadWebKit,
        WebViewBackend backend)
    {
        if (!isMacOs)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.LibraryLoadFailed,
                "MacWebViewBackend can only run on macOS.",
                backend);
        }

        if (!hasNativeHost)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"Window '{windowTypeName}' does not provide a NativeViewHostManager feature.",
                backend);
        }

        if (!isMacWindow)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"MacWebViewBackend requires a MacWindow host, got '{windowTypeName}'.",
                backend);
        }

        if (!hasWindowHandle)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                "The target MacWindow is closed or has no native NSWindow handle.",
                backend);
        }

        if (!loadWebKit())
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.LibraryLoadFailed,
                "Failed to load /System/Library/Frameworks/WebKit.framework/WebKit.",
                backend);
        }

        return WebViewAvailabilityResult.Available(backend);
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
    delegate void ObserveTitleCallback(IntPtr self, IntPtr sel, IntPtr keyPath, IntPtr obj, IntPtr change, IntPtr context);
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
    readonly ConcurrentDictionary<IntPtr, CancellationTokenSource> _activeSchemeTasks = new();
    readonly CancellationTokenSource _disposeCts = new();
    IntPtr _webView;
    IntPtr _userContentController;
    IntPtr _navDelegate;
    IntPtr _scriptHandler;
    IntPtr _schemeHandler;
    bool _observingTitle;
    bool _supportsUnderPageBackgroundColor;
    bool _drawsBackground = true;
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

            _supportsUnderPageBackgroundColor = SendByte(_webView, Sel("respondsToSelector:"), Sel("setUnderPageBackgroundColor:")) != 0;
            if (options.DefaultBackgroundColor is { } defaultBg)
            {
                SetBackgroundColor(defaultBg);
            }
            else
            {
                // 未指定底色时先关闭默认白色底板绘制，待后续 SetBackgroundColor 决定是否恢复不透明快路径（design/31 §4.2）
                SetDrawsBackground(false);
            }

            _navDelegate = Send(Send(Class("AwAUIWKNavDelegate"), Sel("alloc")), Sel("init"));
            s_byDelegate[_navDelegate] = this;
            SendVoid(_webView, Sel("setNavigationDelegate:"), _navDelegate);

            // WKWebView.title can arrive after didFinishNavigation and change without navigation.
            SendVoid(_webView, Sel("addObserver:forKeyPath:options:context:"), _navDelegate, ToNSString("title"), 0, _navDelegate);
            _observingTitle = true;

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

    void SetDrawsBackground(bool draws)
    {
        if (_drawsBackground == draws || _webView == IntPtr.Zero) return;
        _drawsBackground = draws;
        IntPtr flag = SendBoolObj(Class("NSNumber"), Sel("numberWithBool:"), draws ? (byte)1 : (byte)0);
        SendVoid(_webView, Sel("setValue:forKey:"), flag, ToNSString("drawsBackground"));
    }

    public override void SetBackgroundColor(Color color)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            // 不透明底色在 macOS 12+ 上使用原生 underPageBackgroundColor + drawsBackground=YES，
            // 既避免深色主题首次加载白闪，又让 WebKit 保持不透明 GPU 合成快路径（避免整块 alpha 混合导致滚动卡顿）。
            bool useOpaqueNativeBacking = color.A >= 0.999f && _supportsUnderPageBackgroundColor;
            if (useOpaqueNativeBacking)
            {
                IntPtr nsColorCls = Class("NSColor");
                if (nsColorCls != IntPtr.Zero)
                {
                    IntPtr nsColor = SendRgba(nsColorCls, Sel("colorWithSRGBRed:green:blue:alpha:"), color.R, color.G, color.B, color.A);
                    if (nsColor != IntPtr.Zero)
                        SendVoid(_webView, Sel("setUnderPageBackgroundColor:"), nsColor);
                }
                SetDrawsBackground(true);
            }
            else
            {
                SetDrawsBackground(false);
            }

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

        var call = new PendingNativeCall<WebScriptResult>(ct);
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr block = AllocContextBlock(s_evalBlockInvokePtr, call);
            if (script.Length >= EvalCallAsyncThresholdChars && TryGetCallAsyncSupport(out IntPtr pageWorld))
            {
                // macOS 11+ 且脚本较大：脚本作为参数 s 原样传入（NSString→JS 字符串直通），不再做 JS 字面量转义，
                // 也不必让 JS 引擎解析一个与脚本等长的字符串字面量
                IntPtr args = Send(Class("NSDictionary"), Sel("dictionaryWithObject:forKey:"), ToNSString(script), s_argKeyScript);
                SendVoid(_webView, Sel("callAsyncJavaScript:arguments:inFrame:inContentWorld:completionHandler:"),
                    ToNSString(EvalFunctionBody), args, IntPtr.Zero, pageWorld, block);
            }
            else
            {
                // 用间接 eval 兼容表达式与多语句脚本，并始终返回 JSON 字符串（含 "null"）避免 NSNull 变成 "<null>"
                string wrapped = WebViewBridgeProtocol.WrapJsStringLiteral(
                    "(() => { const __r = (0, eval)(", script, "); return __r === undefined ? 'null' : JSON.stringify(__r); })()");
                SendVoid(_webView, Sel("evaluateJavaScript:completionHandler:"), ToNSString(wrapped), block);
            }
        }
        finally { objc_autoreleasePoolPop(pool); }
        return call.Task;
    }

    // callAsyncJavaScript 以参数直通载荷，省去 JS 字面量转义（托管侧约 4 倍载荷的临时分配）与 JS 引擎对等长字面量的解析，
    // 但每次调用额外构造 async 函数并经过一次 Promise 决议（小载荷约慢 15–25 µs）。macOS 实测交叉点：
    //   PostWebMessage：4 KB 时两条路径耗时持平，16 KB 起 callAsync 快 25–55%，故 2 KB 起切换（同时消除大消息的托管分配）；
    //   EvaluateScript：64 KB 内 callAsync 均更慢（被 eval 本身的成本主导），仅在超大脚本时为内存峰值切换。
    const int PostCallAsyncThresholdChars = 2 * 1024;
    const int EvalCallAsyncThresholdChars = 256 * 1024;

    const string EvalFunctionBody = "const __r = (0, eval)(s); return __r === undefined ? 'null' : JSON.stringify(__r);";
    const string DispatchFunctionBody = "window.__awaui_dispatch && window.__awaui_dispatch(m);";

    static int s_callAsyncState; // 0 = 未探测，1 = 支持，-1 = 不支持
    static IntPtr s_pageWorld;
    static IntPtr s_argKeyScript;
    static IntPtr s_argKeyMessage;

    /// <summary>探测并缓存 <c>callAsyncJavaScript:arguments:…</c>（macOS 11+）与页面内容世界（桥接垫片注入在 pageWorld）。</summary>
    static bool TryGetCallAsyncSupport(out IntPtr pageWorld)
    {
        if (s_callAsyncState == 0)
        {
            IntPtr wkCls = Class("WKWebView");
            IntPtr worldCls = Class("WKContentWorld");
            bool ok = worldCls != IntPtr.Zero
                && SendByte(wkCls, Sel("instancesRespondToSelector:"), Sel("callAsyncJavaScript:arguments:inFrame:inContentWorld:completionHandler:")) != 0;
            if (ok)
            {
                s_pageWorld = Retain(Send(worldCls, Sel("pageWorld")));
                s_argKeyScript = Retain(ToNSString("s"));
                s_argKeyMessage = Retain(ToNSString("m"));
                ok = s_pageWorld != IntPtr.Zero;
            }
            s_callAsyncState = ok ? 1 : -1;
        }
        pageWorld = s_pageWorld;
        return s_callAsyncState > 0;
    }

    public override void PostWebMessage(string message)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            if (message.Length >= PostCallAsyncThresholdChars && TryGetCallAsyncSupport(out IntPtr pageWorld))
            {
                // 大消息作为参数 m 直通：零 JS 字面量转义、零托管中间字符串，大消息不再触发整串 JS 解析
                IntPtr args = Send(Class("NSDictionary"), Sel("dictionaryWithObject:forKey:"), ToNSString(message), s_argKeyMessage);
                SendVoid(_webView, Sel("callAsyncJavaScript:arguments:inFrame:inContentWorld:completionHandler:"),
                    ToNSString(DispatchFunctionBody), args, IntPtr.Zero, pageWorld, IntPtr.Zero);
            }
            else
            {
                SendVoid(_webView, Sel("evaluateJavaScript:completionHandler:"), ToNSString(WebViewBridgeProtocol.BuildDispatchCall(message)), IntPtr.Zero);
            }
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

        var call = new PendingNativeCall<Bitmap?>(ct);
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr block = AllocContextBlock(s_snapshotBlockInvokePtr, call);
            SendVoid(_webView, Sel("takeSnapshotWithConfiguration:completionHandler:"), IntPtr.Zero, block);
        }
        finally { objc_autoreleasePoolPop(pool); }
        return call.Task;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }
        foreach (var kv in _activeSchemeTasks)
        {
            if (_activeSchemeTasks.TryRemove(kv.Key, out var cts))
            {
                try { cts.Cancel(); } catch { }
            }
        }
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            if (_webView != IntPtr.Zero)
            {
                if (_observingTitle)
                    SendVoid(_webView, Sel("removeObserver:forKeyPath:context:"), _navDelegate, ToNSString("title"), _navDelegate);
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
            IntPtr impTitle = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnTitleObserved;
            IntPtr impFinish = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnDidFinishNavigation;
            IntPtr impFail = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnDidFailNavigation;
            IntPtr impTerm = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnProcessTerminated;
            IntPtr impMsg = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnScriptMessage;
            IntPtr impStart = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnStartSchemeTask;
            IntPtr impStop = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)&OnStopSchemeTask;
#else
            DecidePolicyCallback dDecide = OnDecidePolicy; PinDelegate(dDecide);
            ObserveTitleCallback dTitle = OnTitleObserved; PinDelegate(dTitle);
            NavFinishedCallback dFinish = OnDidFinishNavigation; PinDelegate(dFinish);
            NavFailedCallback dFail = OnDidFailNavigation; PinDelegate(dFail);
            ProcessTerminatedCallback dTerm = OnProcessTerminated; PinDelegate(dTerm);
            ScriptMessageCallback dMsg = OnScriptMessage; PinDelegate(dMsg);
            SchemeTaskCallback dStart = OnStartSchemeTask; PinDelegate(dStart);
            SchemeTaskCallback dStop = OnStopSchemeTask; PinDelegate(dStop);
            IntPtr impDecide = Marshal.GetFunctionPointerForDelegate(dDecide);
            IntPtr impTitle = Marshal.GetFunctionPointerForDelegate(dTitle);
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
                ("observeValueForKeyPath:ofObject:change:context:", "v@:@@@^v", impTitle),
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
    static void OnTitleObserved(IntPtr self, IntPtr sel, IntPtr keyPath, IntPtr webView, IntPtr change, IntPtr context)
    {
        try
        {
            if (context != self || !s_byDelegate.TryGetValue(self, out var inst) || inst._disposed || inst._webView != webView) return;
            inst._events.OnTitleChanged(FromNSString(Send(webView, Sel("title"))));
        }
        catch { }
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
                    {
                        // WKSecurityOrigin.port 为 0 表示协议默认端口；非默认端口必须保留，
                        // 否则 http://localhost:5173 之类的白名单永远匹配不上（旧实现丢弃端口）
                        long port = SendLong(secOrigin, Sel("port"));
                        origin = port > 0 ? proto + "://" + host + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) : proto + "://" + host;
                    }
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

            if (uri.OriginalString.Length > WebResourceRequest.MaxUriLength)
            {
                FailSchemeTask(urlSchemeTask, -1000);
                return;
            }

            var headers = ReadRequestHeaders(req);
            TryExtractRequestBodySync(req, headers, out Stream? syncBody, out long? syncContentLength, out IntPtr retainedBodyStream);

            var taskCts = CancellationTokenSource.CreateLinkedTokenSource(inst._disposeCts.Token);
            inst._activeSchemeTasks[urlSchemeTask] = taskCts;
            if (inst._disposed)
            {
                if (inst._activeSchemeTasks.TryRemove(urlSchemeTask, out _))
                {
                    try { taskCts.Cancel(); } catch { }
                }
                taskCts.Dispose();
                if (retainedBodyStream != IntPtr.Zero) Release(retainedBodyStream);
                FailSchemeTask(urlSchemeTask, -999);
                return;
            }

            IntPtr retainedTask = Retain(urlSchemeTask);
            IntPtr retainedUrl = Retain(nsUrl);
            _ = HandleSchemeTaskAsync(inst, handler, uri, method, headers, syncBody, syncContentLength, retainedBodyStream, retainedTask, retainedUrl, taskCts);
        }
        catch
        {
            try { FailSchemeTask(urlSchemeTask, -1); } catch { }
        }
    }

    internal static List<KeyValuePair<string, string>>? ReadRequestHeaders(IntPtr req)
    {
        if (req == IntPtr.Zero) return null;
        IntPtr dict = Send(req, Sel("allHTTPHeaderFields"));
        if (dict == IntPtr.Zero) return null;
        IntPtr keys = Send(dict, Sel("allKeys"));
        if (keys == IntPtr.Zero) return null;
        nuint count = SendNUInt(keys, Sel("count"));
        if (count == 0) return null;
        var headers = new List<KeyValuePair<string, string>>((int)Math.Min(count, 256));
        IntPtr objectAtIndex = Sel("objectAtIndex:");
        IntPtr objectForKey = Sel("objectForKey:");
        for (nuint i = 0; i < count; i++)
        {
            IntPtr keyObj = SendAt(keys, objectAtIndex, i);
            if (keyObj == IntPtr.Zero) continue;
            string name = FromNSString(keyObj);
            if (name.Length == 0) continue;
            IntPtr valObj = Send(dict, objectForKey, keyObj);
            string value = valObj != IntPtr.Zero ? FromNSString(valObj) : string.Empty;
            headers.Add(new KeyValuePair<string, string>(name, value));
        }
        return headers.Count > 0 ? headers : null;
    }

    /// <summary>
    /// 在主线程回调内提取 <c>NSURLRequest</c> 请求体：
    /// 若存在内存 <c>HTTPBody</c> 则直接复制；若为 <c>HTTPBodyStream</c> 则 retain 留待线程池读取；
    /// 两者皆空时结合 <c>Content-Length</c> 区分“已知无正文（Stream.Null）”与“无法提供（null）”。
    /// </summary>
    internal static bool TryExtractRequestBodySync(
        IntPtr req,
        IReadOnlyList<KeyValuePair<string, string>>? headers,
        out Stream? content,
        out long? contentLength,
        out IntPtr retainedBodyStream)
    {
        retainedBodyStream = IntPtr.Zero;
        if (req == IntPtr.Zero)
        {
            content = null;
            contentLength = null;
            return true;
        }

        IntPtr bodyData = Send(req, Sel("HTTPBody"));
        if (bodyData != IntPtr.Zero)
        {
            nuint len = SendNUInt(bodyData, Sel("length"));
            if (len == 0)
            {
                content = Stream.Null;
                contentLength = 0;
                return true;
            }
            if (len > int.MaxValue)
            {
                content = null;
                contentLength = null;
                return true;
            }
            IntPtr bytesPtr = Send(bodyData, Sel("bytes"));
            if (bytesPtr == IntPtr.Zero)
            {
                content = Stream.Null;
                contentLength = 0;
                return true;
            }
            var copy = new byte[(int)len];
            Marshal.Copy(bytesPtr, copy, 0, copy.Length);
            content = new MemoryStream(copy, 0, copy.Length, writable: false, publiclyVisible: true);
            contentLength = copy.Length;
            return true;
        }

        IntPtr bodyStream = Send(req, Sel("HTTPBodyStream"));
        if (bodyStream != IntPtr.Zero)
        {
            retainedBodyStream = Retain(bodyStream);
            content = null;
            contentLength = WebResourceContentHelper.TryParseContentLength(headers);
            return false;
        }

        // 两者都为 nil：若请求头声明了正数 Content-Length 说明底层未能给出正文（返回 null），否则明确为空正文（Stream.Null）
        long? headerLen = WebResourceContentHelper.TryParseContentLength(headers);
        if (headerLen is > 0)
        {
            content = null;
            contentLength = null;
            return true;
        }

        content = Stream.Null;
        contentLength = 0;
        return true;
    }

    internal static (Stream? Content, long? ContentLength) ReadRetainedNSInputStream(IntPtr bodyStream, CancellationToken ct)
    {
        if (bodyStream == IntPtr.Zero) return (Stream.Null, 0);
        const nuint NSStreamStatusNotOpen = 0;
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            if (SendNUInt(bodyStream, Sel("streamStatus")) == NSStreamStatusNotOpen)
                SendVoid(bodyStream, Sel("open"));

            using var ms = new MemoryStream();
            var chunk = s_schemeBufferPool.Rent(64 * 1024);
            try
            {
                IntPtr readSel = Sel("read:maxLength:");
                fixed (byte* pChunk = chunk)
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        nint n = SendRead(bodyStream, readSel, pChunk, (nuint)chunk.Length);
                        if (n < 0) return (null, null);
                        if (n == 0) break;
                        ms.Write(chunk, 0, (int)n);
                    }
                }
            }
            finally
            {
                s_schemeBufferPool.Return(chunk);
            }

            if (ms.Length == 0) return (Stream.Null, 0);
            var bytes = ms.ToArray();
            return (new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true), bytes.Length);
        }
        finally
        {
            try { SendVoid(bodyStream, Sel("close")); } catch { }
            Release(bodyStream);
            objc_autoreleasePoolPop(pool);
        }
    }

    static void FailSchemeTask(IntPtr urlSchemeTask, long errorCode)
    {
        if (urlSchemeTask == IntPtr.Zero) return;
        IntPtr err = CreateNSError("NSURLErrorDomain", errorCode);
        if (err != IntPtr.Zero) SendVoid(urlSchemeTask, Sel("didFailWithError:"), err);
    }

    /// <summary>单块转发上限：峰值内存与主线程往返次数的折中（32 MB 资源 → 64 次往返，瞬时占用 ≤ 1 块）。</summary>
    const int SchemeChunkBytes = 512 * 1024;

    /// <summary>长度未知的流（网络/压缩流等）使用的读缓冲。</summary>
    const int SchemeUnknownLengthChunkBytes = 128 * 1024;

    /// <summary>
    /// 私有有界缓冲池：每个尺寸档最多保留 4 个数组（最坏常驻约 4 MB）。
    /// 不用 ArrayPool.Shared——它按“核数 × 32”保留大数组，实测 500 个并发小请求后常驻 166 MB 且不会主动归还。
    /// </summary>
    static readonly ArrayPool<byte> s_schemeBufferPool = ArrayPool<byte>.Create(SchemeChunkBytes, 4);

    /// <summary>
    /// 流式转发自定义协议响应（旧实现：MemoryStream 增长扩容 + ToArray + NSData 三次整包拷贝，32 MB 资源约 100 MB 托管分配且全部进 LOH）。
    /// <list type="bullet">
    /// <item>公开缓冲的 MemoryStream（<see cref="WebResourceResponse.FromBytes"/> / <see cref="WebResourceResponse.FromText"/>）直接按块切片，零托管拷贝；</item>
    /// <item>其他流（文件、内嵌资源、网络）用 <see cref="ArrayPool{T}"/> 单块缓冲循环读取，零托管分配；</item>
    /// <item>声明 <see cref="WebResourceResponse.ContentLength"/> 时严格只读恰好该字节数，提前 EOF 视为失败；</item>
    /// <item>每块在主队列上送达后才读取下一块（背压），且第一块与响应头、最后一块与 didFinish 合并在同一次往返，小资源仍只需一次主线程跳转。</item>
    /// </list>
    /// </summary>
    static async Task HandleSchemeTaskAsync(
        MacWebViewInstance inst,
        WebResourceHandler handler,
        Uri uri,
        string method,
        List<KeyValuePair<string, string>>? requestHeaders,
        Stream? syncBody,
        long? syncContentLength,
        IntPtr retainedBodyStream,
        IntPtr task,
        IntPtr nsUrl,
        CancellationTokenSource taskCts)
    {
        CancellationToken ct = taskCts.Token;
        WebResourceResponse? response = null;
        byte[]? rented = null;
        bool headersSent = false;
        IntPtr bodyStreamToRelease = retainedBodyStream;
        try
        {
            int status;
            string contentType;
            long? headerContentLength;
            long? explicitLength = null;
            IReadOnlyList<KeyValuePair<string, string>>? extraHeaders = null;
            bool handlerFailed = false;
            // 立即让出到线程池：处理器自身的文件探测/打开（StaticFolderResourceHandler 每次请求要做存在性检查与逐级符号链接校验）
            // 以及请求正文流读取、响应读流、NSData 拷贝全部离开 UI 线程。处理器本就须线程无关（Android 后端在 Chromium IO 线程上调用）。
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            if (ct.IsCancellationRequested || inst._disposed) return;

            Stream? bodyContent = syncBody;
            long? bodyLength = syncContentLength;
            if (bodyStreamToRelease != IntPtr.Zero)
            {
                IntPtr streamPtr = bodyStreamToRelease;
                bodyStreamToRelease = IntPtr.Zero;
                (bodyContent, bodyLength) = ReadRetainedNSInputStream(streamPtr, ct);
            }

            var request = new WebResourceRequest(uri, method, requestHeaders, isMainFrame: false, content: bodyContent, contentLength: bodyLength);
            try
            {
                response = await handler.HandleAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                response = null;
                handlerFailed = true;
            }

            if (ct.IsCancellationRequested || inst._disposed) return;

            if (response is not null)
            {
                status = response.StatusCode;
                contentType = response.ContentType;
                explicitLength = response.ContentLength;
                headerContentLength = explicitLength ?? TryGetRemainingLength(response.Content);
                var allHeaders = response.GetAllHeaderEntries();
                if (allHeaders.Count > 0) extraHeaders = allHeaders;
            }
            else
            {
                status = handlerFailed ? 500 : 404;
                contentType = handlerFailed ? "text/plain; charset=utf-8" : "application/octet-stream";
                explicitLength = 0;
                headerContentLength = 0;
            }

            var content = response?.Content;
            ArraySegment<byte> visible = default;
            bool zeroCopy = content is MemoryStream ms && ms.TryGetBuffer(out visible);
            int visibleOffset = 0;
            if (zeroCopy)
            {
                var ms2 = (MemoryStream)content!;
                visibleOffset = (int)Math.Min(ms2.Position, visible.Count);
                if (explicitLength is long reqLen && visible.Count - visibleOffset < reqLen)
                    throw new EndOfStreamException($"Response stream ended prematurely before reading {reqLen} bytes.");
            }
            // 缓冲按实际长度裁剪：2 KB 资源只租 2 KB，不再为每个小请求占用整块
            int chunkSize = headerContentLength is long known
                ? (int)Math.Clamp(known, 1, SchemeChunkBytes)
                : SchemeUnknownLengthChunkBytes;
            long remaining = explicitLength ?? 0;
            long totalRead = 0;
            if (!zeroCopy && content is not null && (!explicitLength.HasValue || remaining > 0))
            {
                rented = s_schemeBufferPool.Rent(chunkSize);
            }

            while (true)
            {
                if (ct.IsCancellationRequested || inst._disposed) return;

                ArraySegment<byte> chunk;
                bool eof;
                if (content is null || (explicitLength.HasValue && remaining == 0))
                {
                    chunk = default;
                    eof = true;
                }
                else if (zeroCopy)
                {
                    int available = visible.Count - visibleOffset;
                    int count = explicitLength.HasValue
                        ? (int)Math.Min(SchemeChunkBytes, remaining)
                        : Math.Min(SchemeChunkBytes, available);
                    chunk = new ArraySegment<byte>(visible.Array!, visible.Offset + visibleOffset, count);
                    visibleOffset += count;
                    if (explicitLength.HasValue)
                    {
                        remaining -= count;
                        eof = remaining == 0;
                    }
                    else
                    {
                        eof = visibleOffset >= visible.Count;
                    }
                }
                else if (explicitLength.HasValue)
                {
                    int want = (int)Math.Min(chunkSize, remaining);
                    int filled = 0;
                    while (filled < want)
                    {
                        int n = await content.ReadAsync(rented.AsMemory(filled, want - filled), ct).ConfigureAwait(false);
                        if (n <= 0)
                            throw new EndOfStreamException($"Response stream ended prematurely after {totalRead + filled} of {explicitLength.Value} bytes.");
                        filled += n;
                    }
                    chunk = new ArraySegment<byte>(rented!, 0, filled);
                    totalRead += filled;
                    remaining -= filled;
                    eof = remaining == 0;
                }
                else
                {
                    int filled = 0;
                    while (filled < chunkSize)
                    {
                        int n = await content.ReadAsync(rented.AsMemory(filled, chunkSize - filled), ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        filled += n;
                    }
                    chunk = new ArraySegment<byte>(rented!, 0, filled);
                    totalRead += filled;
                    // 已知长度时读满即结束，省掉一次只为确认 EOF 的空读与主线程往返（小资源保持单次往返）
                    eof = filled < chunkSize || (headerContentLength is long expected && totalRead >= expected);
                }

                bool sendHeaders = !headersSent;
                // 在线程池上完成本块的 NSData 拷贝（alloc/init 返回 +1 引用，不依赖 autorelease pool），主线程只做转交与释放
                IntPtr data = chunk.Count > 0 ? CreateRetainedNSData(chunk.AsSpan()) : IntPtr.Zero;
                bool delivered = await RunOnMainAsync(() =>
                {
                    if (inst._disposed || ct.IsCancellationRequested || !inst._activeSchemeTasks.ContainsKey(task))
                    {
                        Release(data);
                        return false;
                    }
                    if (sendHeaders && !SendSchemeResponseHeaders(task, nsUrl, status, contentType, headerContentLength, extraHeaders))
                    {
                        Release(data);
                        inst._activeSchemeTasks.TryRemove(task, out _);
                        FailSchemeTask(task, -1011);
                        return false;
                    }
                    if (data != IntPtr.Zero)
                    {
                        SendVoid(task, Sel("didReceiveData:"), data);
                        Release(data);
                    }
                    if (eof)
                    {
                        inst._activeSchemeTasks.TryRemove(task, out _);
                        SendVoid(task, Sel("didFinish"));
                    }
                    return true;
                }).ConfigureAwait(false);

                headersSent = true;
                // 任务已被 stopURLSchemeTask 取消或实例已释放：立即停止读取剩余内容
                if (!delivered || eof) break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 已取消或实例已释放：不向失效 WKURLSchemeTask 写入
        }
        catch
        {
            // 读流中途失败（含提前 EOF）：响应头可能已发出，统一以失败结束任务，避免 WebKit 一直等待
            if (!ct.IsCancellationRequested && !inst._disposed)
            {
                await RunOnMainAsync(() =>
                {
                    if (!inst._disposed && !ct.IsCancellationRequested && inst._activeSchemeTasks.TryRemove(task, out _))
                        FailSchemeTask(task, headersSent ? -1005 : -1011);
                    return true;
                }).ConfigureAwait(false);
            }
        }
        finally
        {
            try { response?.Dispose(); } catch { }
            if (rented is not null) s_schemeBufferPool.Return(rented);
            if (bodyStreamToRelease != IntPtr.Zero) Release(bodyStreamToRelease);
            inst._activeSchemeTasks.TryRemove(task, out _);
            taskCts.Dispose();
            DispatchMainAsync(() =>
            {
                Release(nsUrl);
                Release(task);
            });
        }
    }

    static IntPtr CreateRetainedNSData(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* p = bytes)
            return SendBytes(Send(Class("NSData"), Sel("alloc")), Sel("initWithBytes:length:"), p, (nuint)bytes.Length);
    }

    static long? TryGetRemainingLength(Stream stream)
    {
        try
        {
            if (stream.CanSeek) return Math.Max(0, stream.Length - stream.Position);
        }
        catch { }
        return null;
    }

    internal static Dictionary<string, string> BuildSchemeResponseHeaders(
        string contentType,
        long? contentLength,
        IReadOnlyList<KeyValuePair<string, string>>? extraHeaders)
    {
        var result = extraHeaders is not null
            ? WebResourceContentHelper.FoldSafeResponseHeaders(extraHeaders, skipContentType: true)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        result["Content-Type"] = WebResourceContentHelper.IsHeaderSafe(contentType) ? contentType : "application/octet-stream";
        if (contentLength is long len)
            result["Content-Length"] = len.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return result;
    }

    static bool SendSchemeResponseHeaders(IntPtr task, IntPtr nsUrl, int status, string contentType, long? contentLength, IReadOnlyList<KeyValuePair<string, string>>? extraHeaders)
    {
        var merged = BuildSchemeResponseHeaders(contentType, contentLength, extraHeaders);
        IntPtr headers = Send(Class("NSMutableDictionary"), Sel("dictionary"));
        foreach (var kv in merged)
            SendVoid(headers, Sel("setObject:forKey:"), ToNSString(kv.Value), ToNSString(kv.Key));

        IntPtr httpResp = SendHttpResponse(
            Send(Class("NSHTTPURLResponse"), Sel("alloc")),
            Sel("initWithURL:statusCode:HTTPVersion:headerFields:"),
            nsUrl,
            status,
            ToNSString("HTTP/1.1"),
            headers);
        if (httpResp == IntPtr.Zero) return false;
        SendVoid(task, Sel("didReceiveResponse:"), httpResp);
        Release(httpResp);
        return true;
    }

    /// <summary>在 GCD 主队列执行 <paramref name="work"/>（含 autorelease pool），返回其结果；续体运行在线程池上。</summary>
    static Task<bool> RunOnMainAsync(Func<bool> work)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatchMainAsync(() =>
        {
            IntPtr pool = objc_autoreleasePoolPush();
            try { tcs.TrySetResult(work()); }
            catch { tcs.TrySetResult(false); }
            finally { objc_autoreleasePoolPop(pool); }
        });
        return tcs.Task;
    }

    /// <summary>
    /// 原生异步调用（evaluateJavaScript / takeSnapshot）的托管上下文：完成时同步注销取消回调。
    /// 旧实现丢弃 <c>ct.Register</c> 返回值，长生命周期令牌上每次调用都会永久累积一个回调节点及其 TCS（实测约 216 B/次）。
    /// </summary>
    sealed class PendingNativeCall<T>
    {
        readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration _registration;

        public PendingNativeCall(CancellationToken ct)
        {
            if (ct.CanBeCanceled)
                _registration = ct.UnsafeRegister(static (s, token) => ((PendingNativeCall<T>)s!)._tcs.TrySetCanceled(token), this);
        }

        public Task<T> Task => _tcs.Task;

        public bool Complete(T result)
        {
            _registration.Dispose();
            return _tcs.TrySetResult(result);
        }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnStopSchemeTask(IntPtr self, IntPtr sel, IntPtr webView, IntPtr urlSchemeTask)
    {
        try
        {
            if (s_bySchemeHandler.TryGetValue(self, out var inst)
                && inst._activeSchemeTasks.TryRemove(urlSchemeTask, out var taskCts))
            {
                try { taskCts.Cancel(); } catch { }
            }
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
            var call = TakeContextAndFreeBlock<PendingNativeCall<WebScriptResult>>(block);
            if (error != IntPtr.Zero)
            {
                call.Complete(WebScriptResult.Fail(FromNSString(Send(error, Sel("localizedDescription")))));
                return;
            }
            if (result == IntPtr.Zero || SendByte(result, Sel("isKindOfClass:"), Class("NSNull")) != 0)
            {
                call.Complete(WebScriptResult.Ok("null"));
                return;
            }
            call.Complete(WebScriptResult.Ok(FromNSString(Send(result, Sel("description")))));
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
            var call = TakeContextAndFreeBlock<PendingNativeCall<Bitmap?>>(block);
            if (error != IntPtr.Zero || nsImage == IntPtr.Zero || call.Task.IsCompleted)
            {
                call.Complete(null);
                return;
            }
            // 主线程只取出 CGImage（+1 引用）；整页栅格化（Retina 下十余 MB、数毫秒）交给线程池，
            // 避免恰在浮层弹出动画期间（自动冻结的典型时机）阻塞 UI 线程造成掉帧
            IntPtr cgImage = CopyCGImage(nsImage);
            if (cgImage == IntPtr.Zero)
            {
                call.Complete(null);
                return;
            }
            ThreadPool.UnsafeQueueUserWorkItem(static state =>
            {
                var (pending, image) = state;
                Bitmap? bitmap = null;
                try
                {
                    if (!pending.Task.IsCompleted) bitmap = ConvertCGImageToBitmap(image);
                }
                catch
                {
                    bitmap = null;
                }
                finally
                {
                    CGImageRelease(image);
                }
                // 调用方已取消时结果无人接收：立即释放整页位图，避免数十 MB 非托管内存等待终结器
                if (!pending.Complete(bitmap)) bitmap?.Dispose();
            }, (call, cgImage), preferLocal: false);
        }
        catch { }
    }
}
