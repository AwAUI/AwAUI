using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.WebView;

/// <summary>
/// 无头确定性 WebView 后端（design/31 §7）：
/// 允许在无窗口 CI 环境下完整测试状态机、异步初始化命令队列、JS Bridge、自定义协议拦截、
/// Origin 白名单、Airspace 快照冻结与进程崩溃恢复。
/// </summary>
public sealed class HeadlessWebViewBackend : WebViewBackend
{
    readonly List<HeadlessWebViewInstance> _instances = new();
    readonly List<(TaskCompletionSource<HeadlessWebViewInstance> Tcs, HeadlessWebViewInstance Instance)> _pendingCreations = new();
    int _nextHandleId = 1;

    public override string Name => "HeadlessWebView";

    public override WebViewCapabilities Capabilities =>
        WebViewCapabilities.CustomSchemes
        | WebViewCapabilities.PreloadScripts
        | WebViewCapabilities.DevTools
        | WebViewCapabilities.SnapshotCapture
        | WebViewCapabilities.IncognitoProfile
        | WebViewCapabilities.CookieManagement
        | WebViewCapabilities.TransparentBackground
        | WebViewCapabilities.ProcessCrashRecovery
        | WebViewCapabilities.CustomSchemeRequestHeaders
        | WebViewCapabilities.CustomSchemeRequestBody
        | WebViewCapabilities.CustomSchemeStreamingResponse;

    /// <summary>所有创建过的无头实例。</summary>
    public IReadOnlyList<HeadlessWebViewInstance> Instances => _instances;

    /// <summary>最近一次 <see cref="InitializeProcess"/> 收到的全局自定义协议快照。</summary>
    public IReadOnlyList<CustomSchemeRegistration> InitializedGlobalSchemes { get; private set; } = Array.Empty<CustomSchemeRegistration>();

    /// <summary>设为 true 时，<see cref="CreateInstanceAsync"/> 挂起直到测试调用 <see cref="CompleteNextInitialization"/>。</summary>
    public bool DeferInitialization { get; set; }

    /// <summary>非 <see cref="WebViewFailureReason.None"/> 时，下一次创建将以该结构化错误失败。</summary>
    public WebViewFailureReason SimulatedFailure { get; set; } = WebViewFailureReason.None;

    public string SimulatedFailureMessage { get; set; } = "Simulated WebView initialization failure.";

    /// <summary>自定义脚本求值器（默认返回 JSON 字符串 <c>"ok"</c>）。</summary>
    public Func<string, WebScriptResult>? ScriptEvaluator { get; set; }

    /// <summary>可选覆盖 <see cref="CheckAvailability"/> 的探测结果（供测试模拟 Available / Unavailable / Indeterminate）。</summary>
    public Func<WindowImpl, WebViewAvailabilityResult>? AvailabilityChecker { get; set; }

    /// <summary>挂起中等待完成的初始化请求数。</summary>
    public int PendingInitializationCount => _pendingCreations.Count;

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

        if (AvailabilityChecker is { } checker)
        {
            var custom = checker(hostWindow);
            return custom is null
                ? WebViewAvailabilityResult.Indeterminate(backend: this)
                : custom.WithBackend(this);
        }

        return WebViewAvailabilityResult.Available(this);
    }

    public override void InitializeProcess(IReadOnlyList<CustomSchemeRegistration> globalSchemes)
    {
        var copy = new CustomSchemeRegistration[globalSchemes.Count];
        for (int i = 0; i < globalSchemes.Count; i++) copy[i] = globalSchemes[i];
        InitializedGlobalSchemes = copy;
    }

    public override async Task<WebViewInstance> CreateInstanceAsync(
        WindowImpl hostWindow,
        WebViewCreationOptions options,
        IWebViewEvents events,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (SimulatedFailure != WebViewFailureReason.None)
            throw new WebViewInitializationException(SimulatedFailure, SimulatedFailureMessage);

        var id = Interlocked.Increment(ref _nextHandleId);
        var instance = new HeadlessWebViewInstance(
            new NativeViewHandle(new IntPtr(0x1000 + id), $"headless_wv_{id}"),
            options,
            events,
            ScriptEvaluator);
        _instances.Add(instance);

        if (!DeferInitialization)
        {
            instance.InitializationCompleted = true;
            return instance;
        }

        var tcs = new TaskCompletionSource<HeadlessWebViewInstance>();
        _pendingCreations.Add((tcs, instance));
        using (ct.Register(static s => ((TaskCompletionSource<HeadlessWebViewInstance>)s!).TrySetCanceled(), tcs))
        {
            return await tcs.Task.ConfigureAwait(false);
        }
    }

    /// <summary>在 <see cref="DeferInitialization"/> 模式下手动放行最早一个等待中的初始化任务。</summary>
    public HeadlessWebViewInstance CompleteNextInitialization()
    {
        if (_pendingCreations.Count == 0)
            throw new InvalidOperationException("No deferred WebView initialization is pending.");
        var (tcs, instance) = _pendingCreations[0];
        _pendingCreations.RemoveAt(0);
        instance.InitializationCompleted = true;
        tcs.TrySetResult(instance);
        return instance;
    }

    /// <summary>在 <see cref="DeferInitialization"/> 模式下让最早一个等待中的初始化以指定原因失败。</summary>
    public void FailNextInitialization(WebViewFailureReason reason, string message)
    {
        if (_pendingCreations.Count == 0)
            throw new InvalidOperationException("No deferred WebView initialization is pending.");
        var (tcs, _) = _pendingCreations[0];
        _pendingCreations.RemoveAt(0);
        tcs.TrySetException(new WebViewInitializationException(reason, message));
    }
}

/// <summary>无头 WebView 实例，记录所有宿主下发命令并提供页面侧事件模拟方法。</summary>
public sealed class HeadlessWebViewInstance : WebViewInstance
{
    readonly IWebViewEvents _events;
    readonly Func<string, WebScriptResult>? _evaluator;
    readonly List<Uri> _navigatedUris = new();
    readonly List<(string Html, Uri? BaseUri)> _loadedHtml = new();
    readonly List<string> _preloadScripts = new();
    readonly List<string> _evaluatedScripts = new();
    readonly List<string> _postedMessages = new();
    readonly Dictionary<string, WebResourceHandler> _resourceHandlers = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Uri> _history = new();
    readonly HeadlessWebViewCookieManager _cookies = new();
    readonly CancellationTokenSource _disposeCts = new();
    int _historyIndex = -1;

    internal HeadlessWebViewInstance(
        NativeViewHandle handle,
        WebViewCreationOptions options,
        IWebViewEvents events,
        Func<string, WebScriptResult>? evaluator)
    {
        NativeHandle = handle;
        CreationOptions = options;
        _events = events;
        _evaluator = evaluator;
    }

    internal bool InitializationCompleted { get; set; }

    public override NativeViewHandle NativeHandle { get; }
    public override string? NativePostMessageExpression => "window.__headless_post";
    public WebViewCreationOptions CreationOptions { get; }
    public override WebViewCookieManager Cookies => _cookies;
    public HeadlessWebViewCookieManager HeadlessCookies => _cookies;

    public IReadOnlyList<Uri> NavigatedUris => _navigatedUris;
    public IReadOnlyList<(string Html, Uri? BaseUri)> LoadedHtml => _loadedHtml;
    public IReadOnlyList<string> PreloadScripts => _preloadScripts;
    public IReadOnlyList<string> EvaluatedScripts => _evaluatedScripts;
    public IReadOnlyList<string> PostedMessages => _postedMessages;
    public IReadOnlyDictionary<string, WebResourceHandler> ResourceHandlers => _resourceHandlers;
    public double ZoomFactor { get; private set; } = 1.0;
    public Color? BackgroundColor { get; private set; }
    public int ReloadCount { get; private set; }
    public int StopCount { get; private set; }
    public int OpenDevToolsCount { get; private set; }
    public WebViewBrowsingDataKinds LastClearedDataKinds { get; private set; }
    public bool IsDisposed { get; private set; }

    /// <summary>测试可配置下一次 <see cref="CaptureSnapshotAsync"/> 返回的位图；null 时返回 4×4 浅灰位图。</summary>
    public Bitmap? NextSnapshot { get; set; }

    public override void Navigate(Uri uri)
    {
        var starting = new WebNavigationStartingEventArgs(uri, isMainFrame: true, isUserInitiated: false);
        _events.OnNavigationStarting(starting);
        if (starting.Cancel) return;

        _navigatedUris.Add(uri);
        if (_historyIndex + 1 < _history.Count)
            _history.RemoveRange(_historyIndex + 1, _history.Count - (_historyIndex + 1));
        _history.Add(uri);
        _historyIndex = _history.Count - 1;
        NotifyHistory();
        _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(uri, isSuccess: true));
    }

    public override void LoadHtml(string html, Uri? baseUri)
    {
        var target = baseUri ?? new Uri("about:blank");
        var starting = new WebNavigationStartingEventArgs(target, isMainFrame: true, isUserInitiated: false);
        _events.OnNavigationStarting(starting);
        if (starting.Cancel) return;

        _loadedHtml.Add((html, baseUri));
        _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(target, isSuccess: true));
    }

    public override void GoBack()
    {
        if (_historyIndex <= 0) return;
        _historyIndex--;
        NotifyHistory();
        var uri = _history[_historyIndex];
        _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(uri, isSuccess: true));
    }

    public override void GoForward()
    {
        if (_historyIndex + 1 >= _history.Count) return;
        _historyIndex++;
        NotifyHistory();
        var uri = _history[_historyIndex];
        _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(uri, isSuccess: true));
    }

    public override void Reload() => ReloadCount++;
    public override void Stop() => StopCount++;
    public override void SetZoomFactor(double zoom) => ZoomFactor = zoom;
    public override void SetBackgroundColor(Color color) => BackgroundColor = color;
    public override void AddPreloadScript(string script) => _preloadScripts.Add(script);

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        _evaluatedScripts.Add(script);
        var result = _evaluator is not null ? _evaluator(script) : WebScriptResult.Ok("\"ok\"");
        return Task.FromResult(result);
    }

    public override void PostWebMessage(string message) => _postedMessages.Add(message);

    public override void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        _resourceHandlers[scheme] = handler;
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        if (NextSnapshot is not null) return Task.FromResult<Bitmap?>(NextSnapshot);
        var bmp = new Bitmap(new PixelSize(4, 4), PixelFormat.Rgba8888);
        for (int y = 0; y < 4; y++)
        {
            var row = bmp.GetRow(y);
            for (int x = 0; x < row.Length; x += 4)
            {
                row[x] = 200;
                row[x + 1] = 200;
                row[x + 2] = 200;
                row[x + 3] = 255;
            }
        }
        bmp.Invalidate();
        return Task.FromResult<Bitmap?>(bmp);
    }

    public override Task ClearBrowsingDataAsync(WebViewBrowsingDataKinds kinds, CancellationToken ct)
    {
        LastClearedDataKinds = kinds;
        if ((kinds & WebViewBrowsingDataKinds.Cookies) != 0) _cookies.ClearSync();
        return Task.CompletedTask;
    }

    public override void OpenDevTools() => OpenDevToolsCount++;

    // ------------------------------------------------------------ 页面侧事件模拟

    public void SimulateWebMessageFromPage(string message, string sourceOrigin) =>
        _events.OnWebMessageReceived(message, sourceOrigin);

    public void SimulateTitleChanged(string title) => _events.OnTitleChanged(title);

    public WebNewWindowRequestedEventArgs SimulateNewWindowRequested(Uri uri, bool isUserInitiated = true)
    {
        var args = new WebNewWindowRequestedEventArgs(uri, isUserInitiated);
        _events.OnNewWindowRequested(args);
        return args;
    }

    public WebPermissionRequestedEventArgs SimulatePermissionRequested(string origin, WebPermissionKind kind)
    {
        var args = new WebPermissionRequestedEventArgs(origin, kind);
        _events.OnPermissionRequested(args);
        return args;
    }

    public WebScriptDialogRequestedEventArgs SimulateScriptDialog(WebScriptDialogKind kind, string origin, string message, string? defaultPrompt = null)
    {
        var args = new WebScriptDialogRequestedEventArgs(kind, origin, message, defaultPrompt);
        _events.OnScriptDialogRequested(args);
        return args;
    }

    public WebDownloadRequestedEventArgs SimulateDownload(Uri uri, string fileName, string? mimeType = null, long? totalBytes = null)
    {
        var args = new WebDownloadRequestedEventArgs(uri, fileName, mimeType, totalBytes);
        _events.OnDownloadRequested(args);
        return args;
    }

    public void SimulateProcessTerminated(WebProcessTerminationKind kind) =>
        _events.OnProcessTerminated(kind);

    public async Task<WebResourceResponse?> SimulateResourceRequestAsync(WebResourceRequest request, CancellationToken ct = default)
    {
        if (IsDisposed) return null;
        if (!_resourceHandlers.TryGetValue(request.Uri.Scheme, out var handler))
            return null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, ct);
        WebResourceResponse? response = null;
        try
        {
            response = await handler.HandleAsync(request, linked.Token).ConfigureAwait(false);
            if (IsDisposed || linked.IsCancellationRequested)
            {
                response?.Dispose();
                return null;
            }
            return response;
        }
        catch (OperationCanceledException)
        {
            response?.Dispose();
            return null;
        }
    }

    void NotifyHistory() => _events.OnHistoryStateChanged(_historyIndex > 0, _historyIndex + 1 < _history.Count);

    public override void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        try { _disposeCts.Cancel(); } catch { }
    }
}

/// <summary>内存 Cookie 管理器（供无头测试使用）。</summary>
public sealed class HeadlessWebViewCookieManager : WebViewCookieManager
{
    readonly List<WebViewCookie> _cookies = new();

    public override Task<IReadOnlyList<WebViewCookie>> GetCookiesAsync(Uri? uri = null, CancellationToken ct = default)
    {
        if (uri is null) return Task.FromResult<IReadOnlyList<WebViewCookie>>(_cookies.ToArray());
        var matched = new List<WebViewCookie>();
        for (int i = 0; i < _cookies.Count; i++)
        {
            var c = _cookies[i];
            if (string.Equals(c.Domain, uri.Host, StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith("." + c.Domain.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
            {
                matched.Add(c);
            }
        }
        return Task.FromResult<IReadOnlyList<WebViewCookie>>(matched);
    }

    public override Task SetCookieAsync(WebViewCookie cookie, CancellationToken ct = default)
    {
        if (cookie is null) throw new ArgumentNullException(nameof(cookie));
        for (int i = 0; i < _cookies.Count; i++)
        {
            if (string.Equals(_cookies[i].Name, cookie.Name, StringComparison.Ordinal)
                && string.Equals(_cookies[i].Domain, cookie.Domain, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_cookies[i].Path, cookie.Path, StringComparison.Ordinal))
            {
                _cookies[i] = cookie;
                return Task.CompletedTask;
            }
        }
        _cookies.Add(cookie);
        return Task.CompletedTask;
    }

    public override Task DeleteCookieAsync(string name, string domain, string path = "/", CancellationToken ct = default)
    {
        for (int i = _cookies.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_cookies[i].Name, name, StringComparison.Ordinal)
                && string.Equals(_cookies[i].Domain, domain, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_cookies[i].Path, path, StringComparison.Ordinal))
            {
                _cookies.RemoveAt(i);
            }
        }
        return Task.CompletedTask;
    }

    public override Task DeleteAllCookiesAsync(CancellationToken ct = default)
    {
        _cookies.Clear();
        return Task.CompletedTask;
    }

    internal void ClearSync() => _cookies.Clear();
}
