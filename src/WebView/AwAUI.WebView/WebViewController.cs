using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.WebView;

/// <summary>
/// 命令式 WebView 控制器（design/31 §3.3–3.4）：
/// 维护跨平台统一生命周期状态机（<see cref="WebViewState"/>）、初始化前命令队列、
/// Origin 白名单与消息上限校验、主题底色联动以及 Airspace 快照冻结。
/// </summary>
public sealed class WebViewController : IWebViewEvents, IDisposable
{
    readonly WebViewCreationOptions _options;
    readonly List<string> _pendingPreloadScripts = new();
    readonly List<KeyValuePair<string, WebResourceHandler>> _pendingResourceHandlers = new();
    readonly List<PendingScriptCall> _pendingScripts = new();
    readonly List<string> _pendingMessages = new();

    WebViewCreationOptions? _frozenOptions;
    WebViewState _state = WebViewState.Unattached;
    WebViewFailureReason _failureReason = WebViewFailureReason.None;
    string? _failureMessage;
    WebViewCapabilities _capabilities = WebViewCapabilities.None;
    NativeViewHostElement? _hostElement;
    UIHost? _uiHost;
    WindowImpl? _instanceWindow;
    AwAUI.Threading.IDispatcher? _dispatcher;
    IAppearancePreference? _appearance;
    WebViewInstance? _instance;
    CancellationTokenSource? _initCts;
    int _initGeneration;

    PendingNavigation? _pendingNavigation;
    double _zoomFactor = 1.0;
    bool _zoomDirty;
    Color? _backgroundColor;
    bool _backgroundDirty;
    Bitmap? _frozenSnapshot;
    bool _manuallyFrozen;
    int _manualFreezeGeneration;
    bool _autoFreezeOnOverlay = true;
    bool _overlayOccluded;
    bool _autoFrozenByOverlay;
    int _overlayFreezeGeneration;

    public WebViewController(WebViewCreationOptions? creationOptions = null)
    {
        _options = creationOptions ?? new WebViewCreationOptions();
        _backgroundColor = _options.DefaultBackgroundColor;
    }

    /// <summary>
    /// 在创建或挂载 WebView 之前，非侵入式地检查目标平台窗口与系统浏览器运行时是否可用。
    /// 等价于 <see cref="WebViewRegistry.CheckAvailability(WindowImpl, WebViewBackend?)"/>。
    /// </summary>
    public static WebViewAvailabilityResult CheckAvailability(WindowImpl hostWindow, WebViewBackend? explicitBackend = null) =>
        WebViewRegistry.CheckAvailability(hostWindow, explicitBackend);

    /// <inheritdoc cref="WebViewRegistry.CheckAvailability(Window, WebViewBackend?)"/>
    public static WebViewAvailabilityResult CheckAvailability(Window window, WebViewBackend? explicitBackend = null) =>
        WebViewRegistry.CheckAvailability(window, explicitBackend);

    /// <inheritdoc cref="WebViewRegistry.CheckAvailability(UIHost, WebViewBackend?)"/>
    public static WebViewAvailabilityResult CheckAvailability(UIHost host, WebViewBackend? explicitBackend = null) =>
        WebViewRegistry.CheckAvailability(host, explicitBackend);

    /// <inheritdoc cref="WebViewRegistry.CheckAvailability(UIRoot, WebViewBackend?)"/>
    public static WebViewAvailabilityResult CheckAvailability(UIRoot root, WebViewBackend? explicitBackend = null) =>
        WebViewRegistry.CheckAvailability(root, explicitBackend);

    public WebViewState State => _state;
    public WebViewFailureReason FailureReason => _failureReason;
    /// <summary>Detailed message for the most recent initialization failure, or null when no failure has occurred.</summary>
    public string? FailureMessage => _failureMessage;
    /// <summary>Capabilities advertised by the backend resolved for this controller (None before attachment).</summary>
    public WebViewCapabilities Capabilities => _capabilities;
    public Uri? Source { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public bool CanGoBack { get; private set; }
    public bool CanGoForward { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsFrozenToSnapshot => _frozenSnapshot is not null;

    /// <summary>是否启用覆盖层（<see cref="OverlayRoot"/> 模态对话框/浮层等）自动快照防遮挡（默认 true）。</summary>
    public bool AutoFreezeOnOverlay
    {
        get => _autoFreezeOnOverlay;
        set
        {
            if (_autoFreezeOnOverlay == value) return;
            _autoFreezeOnOverlay = value;
            if (!value)
            {
                EndOverlayAutoFreeze();
            }
            else if (_overlayOccluded)
            {
                BeginOverlayAutoFreeze();
            }
        }
    }

    /// <summary>当前是否处于由更高层覆盖层触发的自动冻结/防遮挡状态。</summary>
    public bool IsAutoFrozenByOverlay => _autoFrozenByOverlay;

    /// <summary>因超过 <see cref="WebViewCreationOptions.MaxWebMessageBytes"/> 被丢弃的入站消息计数。</summary>
    public long DroppedOversizedMessageCount { get; private set; }

    /// <summary>因不在 <see cref="WebViewCreationOptions.AllowedMessageOrigins"/> 白名单内被拦截的入站消息计数。</summary>
    public long BlockedOriginMessageCount { get; private set; }

    /// <summary>当前控制器绑定的原生子视图句柄；未就绪或已卸载时为空。</summary>
    public NativeViewHandle CurrentHandle => _instance is not null && _state == WebViewState.Ready ? _instance.NativeHandle : NativeViewHandle.Empty;

    internal Bitmap? FrozenSnapshot => _frozenSnapshot;

    /// <summary>当前活跃实例的 Cookie 管理器；尚未就绪或平台不支持时为 null。</summary>
    public WebViewCookieManager? Cookies => _instance?.Cookies;

    public double ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            double clamped = SanitizeZoom(value);
            if (_zoomFactor.Equals(clamped)) return;
            _zoomFactor = clamped;
            if (_state == WebViewState.Ready && _instance is not null)
                _instance.SetZoomFactor(clamped);
            else if (_state != WebViewState.Disposed)
                _zoomDirty = true;
        }
    }

    /// <summary>运行期覆盖 WebView 默认底色。</summary>
    public void SetBackgroundColor(Color color)
    {
        _backgroundColor = color;
        if (_state == WebViewState.Ready && _instance is not null)
            _instance.SetBackgroundColor(color);
        else if (_state != WebViewState.Disposed)
            _backgroundDirty = true;
    }

    public event Action<WebViewStateChangedEventArgs>? StateChanged;
    public event Action<WebViewInitializationFailedEventArgs>? InitializationFailed;
    public event Action<WebNavigationStartingEventArgs>? NavigationStarting;
    public event Action<WebNavigationCompletedEventArgs>? NavigationCompleted;
    public event Action<WebMessageReceivedEventArgs>? WebMessageReceived;
    public event Action<WebNewWindowRequestedEventArgs>? NewWindowRequested;
    public event Action<WebPermissionRequestedEventArgs>? PermissionRequested;
    public event Action<WebScriptDialogRequestedEventArgs>? ScriptDialogRequested;
    public event Action<WebDownloadRequestedEventArgs>? DownloadRequested;
    public event Action<WebProcessTerminatedEventArgs>? ProcessTerminated;
    public event Action<string>? TitleChanged;

    // ------------------------------------------------------------ 导航与脚本命令

    public void Navigate(Uri uri)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (_state == WebViewState.Disposed) return;
        Source = uri;
        if (_state == WebViewState.Ready && _instance is not null)
        {
            _instance.Navigate(uri);
            return;
        }
        // 初始化前多次导航只保留最后一次，避免多余请求与闪烁（design/31 §3.3）
        _pendingNavigation = PendingNavigation.ForUri(uri);
    }

    public void LoadHtml(string html, Uri? baseUri = null)
    {
        if (html is null) throw new ArgumentNullException(nameof(html));
        if (_state == WebViewState.Disposed) return;
        Source = baseUri;
        if (_state == WebViewState.Ready && _instance is not null)
        {
            _instance.LoadHtml(html, baseUri);
            return;
        }
        _pendingNavigation = PendingNavigation.ForHtml(html, baseUri);
    }

    public void GoBack()
    {
        if (_state == WebViewState.Ready) _instance?.GoBack();
    }

    public void GoForward()
    {
        if (_state == WebViewState.Ready) _instance?.GoForward();
    }

    public void Reload()
    {
        if (_state == WebViewState.Ready) _instance?.Reload();
    }

    public void Stop()
    {
        if (_state == WebViewState.Ready) _instance?.Stop();
    }

    public void AddPreloadScript(string script)
    {
        if (string.IsNullOrEmpty(script)) return;
        if (_state == WebViewState.Disposed) return;
        if (_state == WebViewState.Ready && _instance is not null)
        {
            _instance.AddPreloadScript(script);
            return;
        }
        _pendingPreloadScripts.Add(script);
    }

    public void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        if (!CustomSchemeRegistration.IsValidScheme(scheme))
            throw new ArgumentException($"Invalid URI scheme '{scheme}'.", nameof(scheme));
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        if (_state == WebViewState.Disposed) return;
        string normalized = scheme.ToLowerInvariant();
        if (_state == WebViewState.Ready && _instance is not null)
        {
            _instance.RegisterResourceHandler(normalized, handler);
            return;
        }
        _pendingResourceHandlers.Add(new KeyValuePair<string, WebResourceHandler>(normalized, handler));
    }

    public Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct = default)
    {
        if (script is null) throw new ArgumentNullException(nameof(script));
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        if (_state == WebViewState.Disposed)
            return Task.FromResult(WebScriptResult.Fail("WebViewController has been disposed."));
        if (_state == WebViewState.Failed)
            return Task.FromResult(WebScriptResult.Fail(
                string.IsNullOrEmpty(_failureMessage)
                    ? $"WebView initialization failed ({_failureReason})."
                    : $"WebView initialization failed ({_failureReason}): {_failureMessage}"));

        if (_state == WebViewState.Ready && _instance is not null)
            return _instance.EvaluateScriptAsync(script, ct);

        var tcs = new TaskCompletionSource<WebScriptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = new PendingScriptCall(script, ct, tcs);
        if (ct.CanBeCanceled)
        {
            call.Registration = ct.Register(static state =>
            {
                var c = (PendingScriptCall)state!;
                c.Tcs.TrySetCanceled(c.Token);
            }, call);
        }
        _pendingScripts.Add(call);
        return tcs.Task;
    }

    public void PostWebMessage(string message)
    {
        if (message is null) throw new ArgumentNullException(nameof(message));
        if (_state == WebViewState.Disposed || _state == WebViewState.Failed) return;
        if (_state == WebViewState.Ready && _instance is not null)
        {
            _instance.PostWebMessage(message);
            return;
        }
        _pendingMessages.Add(message);
    }

    /// <summary>
    /// 截取当前页面为位图（调用方拥有返回的 Bitmap 并负责 Dispose）；未就绪、已释放或后端不支持快照时返回 null。
    /// 可从后台线程调用：绑定宿主后会自动切回 UI 线程执行平台快照。
    /// </summary>
    public Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        var instance = _instance;
        if (_state != WebViewState.Ready || instance is null) return Task.FromResult<Bitmap?>(null);

        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            return instance.CaptureSnapshotAsync(ct);

        var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration ctr = ct.CanBeCanceled
            ? ct.Register(static s => ((TaskCompletionSource<Bitmap?>)s!).TrySetCanceled(), tcs)
            : default;
        dispatcher.Post(() => _ = CaptureSnapshotViaDispatcherAsync(instance, ct, tcs, ctr));
        return tcs.Task;
    }

    async Task CaptureSnapshotViaDispatcherAsync(WebViewInstance instance, CancellationToken ct, TaskCompletionSource<Bitmap?> tcs, CancellationTokenRegistration ctr)
    {
        Bitmap? bitmap = null;
        try
        {
            if (!ct.IsCancellationRequested && _state == WebViewState.Ready && ReferenceEquals(_instance, instance))
                bitmap = await instance.CaptureSnapshotAsync(ct).ConfigureAwait(false);

            if (!tcs.TrySetResult(bitmap) && bitmap is not null)
                bitmap.Dispose();
        }
        catch (OperationCanceledException)
        {
            bitmap?.Dispose();
            tcs.TrySetCanceled(ct);
        }
        catch
        {
            bitmap?.Dispose();
            tcs.TrySetResult(null);
        }
        finally
        {
            ctr.Dispose();
        }
    }

    /// <summary>Airspace 弹窗兜底：截取当前网页位图并隐藏原生视图，弹窗关闭后调用 <see cref="ResumeFromSnapshot"/> 恢复。</summary>
    public async Task<bool> SuspendToSnapshotAsync(CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return false;
        var instance = _instance;
        if (_state != WebViewState.Ready || instance is null) return false;
        int manualGen = ++_manualFreezeGeneration;
        var bitmap = await CaptureSnapshotAsync(ct).ConfigureAwait(false);
        if (bitmap is null) return false;
        var applied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(() =>
        {
            if (_state != WebViewState.Ready
                || !ReferenceEquals(_instance, instance)
                || manualGen != _manualFreezeGeneration
                || ct.IsCancellationRequested)
            {
                bitmap.Dispose();
                applied.TrySetResult(false);
                return;
            }
            _manuallyFrozen = true;
            _overlayFreezeGeneration++;
            var old = _frozenSnapshot;
            _frozenSnapshot = bitmap;
            _hostElement?.SetAutoSuppressed(false);
            _hostElement?.SetSnapshot(bitmap);
            if (old is not null && !ReferenceEquals(old, bitmap)) old.Dispose();
            applied.TrySetResult(true);
        });
        return await applied.Task.ConfigureAwait(false);
    }

    /// <summary>恢复原生视图显示并释放冻结快照位图。</summary>
    public void ResumeFromSnapshot()
    {
        _manualFreezeGeneration++;
        _manuallyFrozen = false;
        if (_autoFrozenByOverlay) return;
        ClearFrozenSnapshot();
    }

    void ClearFrozenSnapshot()
    {
        var snap = _frozenSnapshot;
        if (snap is null) return;
        _frozenSnapshot = null;
        _hostElement?.SetSnapshot(null);
        snap.Dispose();
    }

    void OnHostOverlayOcclusionChanged(NativeViewHostElement hostElement, bool occluded)
    {
        if (!ReferenceEquals(_hostElement, hostElement)) return;
        _overlayOccluded = occluded;
        if (occluded)
        {
            if (_autoFreezeOnOverlay) BeginOverlayAutoFreeze();
        }
        else
        {
            EndOverlayAutoFreeze();
        }
    }

    void BeginOverlayAutoFreeze()
    {
        if (_state != WebViewState.Ready || _instance is null || _hostElement is null) return;
        if (_autoFrozenByOverlay) return;
        _autoFrozenByOverlay = true;
        if (_manuallyFrozen && _frozenSnapshot is not null) return;

        int gen = ++_overlayFreezeGeneration;
        var instance = _instance;
        _ = CaptureOverlaySnapshotAsync(instance, gen);
    }

    async Task CaptureOverlaySnapshotAsync(WebViewInstance instance, int generation)
    {
        Bitmap? bitmap = null;
        try
        {
            bitmap = await instance.CaptureSnapshotAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            bitmap = null;
        }

        RunOnUiThread(() =>
        {
            if (_state != WebViewState.Ready || !_autoFrozenByOverlay || generation != _overlayFreezeGeneration)
            {
                bitmap?.Dispose();
                return;
            }

            if (bitmap is not null)
            {
                var old = _frozenSnapshot;
                _frozenSnapshot = bitmap;
                _hostElement?.SetAutoSuppressed(false);
                _hostElement?.SetSnapshot(bitmap);
                if (old is not null && !ReferenceEquals(old, bitmap)) old.Dispose();
            }
            else if (_frozenSnapshot is null)
            {
                // 后端暂未提供快照位图时，回退为临时隐藏原生视图，确保弹窗不被 Airspace 穿透
                _hostElement?.SetAutoSuppressed(true);
            }
        });
    }

    void EndOverlayAutoFreeze()
    {
        _overlayFreezeGeneration++;
        if (!_autoFrozenByOverlay) return;
        _autoFrozenByOverlay = false;
        _hostElement?.SetAutoSuppressed(false);
        if (!_manuallyFrozen) ClearFrozenSnapshot();
    }

    public Task ClearBrowsingDataAsync(WebViewBrowsingDataKinds kinds, CancellationToken ct = default)
    {
        if (_state == WebViewState.Ready && _instance is not null)
            return _instance.ClearBrowsingDataAsync(kinds, ct);
        return Task.CompletedTask;
    }

    public void OpenDevTools()
    {
        if (_state == WebViewState.Ready) _instance?.OpenDevTools();
    }

    // ------------------------------------------------------------ 宿主生命周期接入

    internal void AttachHost(NativeViewHostElement hostElement, UIHost uiHost, WebViewBackend? explicitBackend)
    {
        if (_state == WebViewState.Disposed) return;
        if (ReferenceEquals(_hostElement, hostElement) && ReferenceEquals(_uiHost, uiHost)) return;

        if (_hostElement is { } prevHost)
        {
            prevHost.OverlayOcclusionChanged -= OnHostOverlayOcclusionChanged;
            prevHost.SetAutoSuppressed(false);
            prevHost.SetHandle(NativeViewHandle.Empty);
            prevHost.SetSnapshot(null);
        }

        _hostElement = hostElement;
        _uiHost = uiHost;
        _dispatcher = uiHost.Dispatcher;
        _overlayOccluded = hostElement.IsOccludedByOverlay;
        hostElement.OverlayOcclusionChanged += OnHostOverlayOcclusionChanged;
        SubscribeAppearance(uiHost.Window);

        bool sameWindow = ReferenceEquals(_instanceWindow, uiHost.Window);

        // 同窗口复挂路径（Ready 重挂或 KeepAlive Detached 复挂）：复用已有原生实例，避免重复创建与句柄泄漏
        if (_instance is not null && sameWindow && (_state == WebViewState.Detached || _state == WebViewState.Ready))
        {
            hostElement.SetHandle(_instance.NativeHandle);
            hostElement.SetSnapshot(_frozenSnapshot);
            if (_state != WebViewState.Ready) SetState(WebViewState.Ready);
            FlushPendingCommands();
            if (_overlayOccluded && _autoFreezeOnOverlay) BeginOverlayAutoFreeze();
            return;
        }

        // 若正在同一窗口上初始化，等待中的异步创建完成后会自动绑定到新的 _hostElement
        if (_state == WebViewState.Initializing && sameWindow) return;

        // 切换到了不同窗口：取消旧窗口的初始化并释放旧实例
        if (!sameWindow && (_instance is not null || _state == WebViewState.Initializing))
        {
            _initGeneration++;
            _initCts?.Cancel();
            _initCts?.Dispose();
            _initCts = null;
            DisposeInstance();
        }

        var backend = WebViewRegistry.Resolve(uiHost.Window, explicitBackend);
        _capabilities = backend?.Capabilities ?? WebViewCapabilities.None;
        if (backend is null)
        {
            FailInitialization(WebViewFailureReason.BackendNotRegistered, "No WebViewBackend has been registered.");
            return;
        }

        if (uiHost.Window.GetFeature<NativeViewHostManager>() is null)
        {
            FailInitialization(WebViewFailureReason.NativeHostUnsupported,
                $"Window '{uiHost.Window.GetType().Name}' does not provide a NativeViewHostManager feature.");
            return;
        }

        _failureReason = WebViewFailureReason.None;
        _failureMessage = null;
        _instanceWindow = uiHost.Window;
        SetState(WebViewState.Attaching);
        if (_state == WebViewState.Disposed || !ReferenceEquals(_hostElement, hostElement)) return;

        var frozen = _options.Clone();
        MergeGlobalSchemes(frozen);
        if (frozen.DefaultBackgroundColor is null)
            frozen.DefaultBackgroundColor = _backgroundColor ?? DefaultThemeBackground(_appearance);
        _frozenOptions = frozen;

        _initCts?.Cancel();
        _initCts?.Dispose();
        var cts = new CancellationTokenSource();
        _initCts = cts;
        var token = cts.Token;
        int generation = ++_initGeneration;

        SetState(WebViewState.Initializing);
        if (_state == WebViewState.Disposed || generation != _initGeneration) return;
        _ = InitializeInstanceAsync(backend, uiHost.Window, frozen, generation, token);
    }

    internal void DetachHost(NativeViewHostElement hostElement)
    {
        if (!ReferenceEquals(_hostElement, hostElement)) return;
        hostElement.OverlayOcclusionChanged -= OnHostOverlayOcclusionChanged;
        hostElement.SetAutoSuppressed(false);
        _overlayOccluded = false;
        EndOverlayAutoFreeze();
        UnsubscribeAppearance();
        _hostElement = null;
        _uiHost = null;
        hostElement.SetHandle(NativeViewHandle.Empty);
        hostElement.SetSnapshot(null);

        if (_state == WebViewState.Disposed) return;

        var detachPolicy = (_frozenOptions ?? _options).DetachPolicy;
        if (detachPolicy == WebViewDetachPolicy.KeepAlive)
        {
            if (_state == WebViewState.Ready) SetState(WebViewState.Detached);
            return;
        }

        // DisposeOnDetach：取消进行中的初始化、清理冻结快照并释放原生实例
        _initGeneration++;
        _manualFreezeGeneration++;
        _manuallyFrozen = false;
        _initCts?.Cancel();
        _initCts?.Dispose();
        _initCts = null;
        DisposeInstance();
        _instanceWindow = null;
        ClearFrozenSnapshot();
        if (_state != WebViewState.Unattached) SetState(WebViewState.Unattached);
    }

    async Task InitializeInstanceAsync(
        WebViewBackend backend,
        WindowImpl window,
        WebViewCreationOptions frozenOptions,
        int generation,
        CancellationToken ct)
    {
        WebViewInstance? created = null;
        WebViewFailureReason failureReason = WebViewFailureReason.None;
        string? failureMessage = null;
        Exception? failureException = null;
        try
        {
            created = await backend.CreateInstanceAsync(window, frozenOptions, this, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            failureReason = WebViewFailureReason.Cancelled;
            failureMessage = "WebView initialization was cancelled.";
        }
        catch (WebViewInitializationException ex)
        {
            failureReason = ex.Reason;
            failureMessage = ex.Message;
            failureException = ex;
        }
        catch (Exception ex)
        {
            failureReason = WebViewFailureReason.InternalError;
            failureMessage = ex.Message;
            failureException = ex;
        }

        RunOnUiThread(() => CompleteInitializationOnUiThread(created, backend.Capabilities, frozenOptions, generation, failureReason, failureMessage, failureException));
    }

    void CompleteInitializationOnUiThread(
        WebViewInstance? created,
        WebViewCapabilities capabilities,
        WebViewCreationOptions frozenOptions,
        int generation,
        WebViewFailureReason failureReason,
        string? failureMessage,
        Exception? failureException)
    {
        if (failureReason != WebViewFailureReason.None)
        {
            if (generation == _initGeneration && _state == WebViewState.Initializing)
                FailInitialization(failureReason, failureMessage ?? failureReason.ToString(), failureException);
            return;
        }

        if (created is null)
        {
            if (generation == _initGeneration && _state == WebViewState.Initializing)
                FailInitialization(WebViewFailureReason.InternalError, "WebViewBackend returned a null instance.");
            return;
        }

        if (_state == WebViewState.Disposed || generation != _initGeneration)
        {
            created.Dispose();
            return;
        }

        // Linux 在实际创建时才会根据宿主确定 WebKit 端口及其能力。
        _capabilities = capabilities;
        _instance = created;
        ConfigureFreshInstance(created, frozenOptions);

        if (_hostElement is null)
        {
            // KeepAlive 模式下在初始化期间被摘离：保留实例，等复挂时立即切到 Ready
            if (frozenOptions.DetachPolicy == WebViewDetachPolicy.KeepAlive)
            {
                SetState(WebViewState.Detached);
                return;
            }
            DisposeInstance();
            SetState(WebViewState.Unattached);
            return;
        }

        _hostElement.SetHandle(created.NativeHandle);
        if (_frozenSnapshot is not null) _hostElement.SetSnapshot(_frozenSnapshot);
        SetState(WebViewState.Ready);
        FlushPendingCommands();
        if (_overlayOccluded && _autoFreezeOnOverlay) BeginOverlayAutoFreeze();
    }

    void RunOnUiThread(Action action)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Post(action);
    }

    void ConfigureFreshInstance(WebViewInstance instance, WebViewCreationOptions frozenOptions)
    {
        // 1. 注入统一 window.awaui 桥接垫片（先于一切用户脚本与导航）
        if (frozenOptions.InjectBridgeScript && instance.NativePostMessageExpression is { } expr && !string.IsNullOrWhiteSpace(expr))
        {
            instance.AddPreloadScript(WebViewBridgeProtocol.BuildPreloadScript(expr));
        }

        // 2. 绑定全局默认资源处理器
        foreach (var kv in WebViewRegistry.GlobalResourceHandlers)
        {
            instance.RegisterResourceHandler(kv.Key, kv.Value);
        }

        // 3. 应用初始化背景色与已配置的缩放/底色覆盖（覆盖 DisposeOnDetach 重建后的状态恢复）
        if ((_backgroundColor ?? frozenOptions.DefaultBackgroundColor) is { } bg)
        {
            instance.SetBackgroundColor(bg);
            _backgroundDirty = false;
        }
        if (!_zoomFactor.Equals(1.0))
        {
            instance.SetZoomFactor(_zoomFactor);
            _zoomDirty = false;
        }
    }

    void FlushPendingCommands()
    {
        var instance = _instance;
        if (instance is null || _state != WebViewState.Ready) return;

        // 先注册协议处理器与预加载脚本，再执行首次导航
        for (int i = 0; i < _pendingResourceHandlers.Count; i++)
            instance.RegisterResourceHandler(_pendingResourceHandlers[i].Key, _pendingResourceHandlers[i].Value);
        _pendingResourceHandlers.Clear();

        for (int i = 0; i < _pendingPreloadScripts.Count; i++)
            instance.AddPreloadScript(_pendingPreloadScripts[i]);
        _pendingPreloadScripts.Clear();

        if (_zoomDirty)
        {
            _zoomDirty = false;
            instance.SetZoomFactor(_zoomFactor);
        }

        if (_backgroundDirty && _backgroundColor is { } bg)
        {
            _backgroundDirty = false;
            instance.SetBackgroundColor(bg);
        }

        if (_pendingNavigation is { } nav)
        {
            _pendingNavigation = null;
            if (nav.IsHtml) instance.LoadHtml(nav.Html!, nav.Uri);
            else if (nav.Uri is not null) instance.Navigate(nav.Uri);
            if (_state != WebViewState.Ready || !ReferenceEquals(_instance, instance)) return;
        }

        if (_pendingScripts.Count > 0)
        {
            var batch = _pendingScripts.ToArray();
            _pendingScripts.Clear();
            for (int i = 0; i < batch.Length; i++)
            {
                var call = batch[i];
                call.Registration.Dispose();
                if (call.Token.IsCancellationRequested || call.Tcs.Task.IsCompleted) continue;
                if (_state != WebViewState.Ready || !ReferenceEquals(_instance, instance))
                {
                    call.Tcs.TrySetResult(WebScriptResult.Fail("WebViewController is no longer ready."));
                    continue;
                }
                ForwardQueuedScript(instance, call);
            }
        }

        if (_pendingMessages.Count > 0 && _state == WebViewState.Ready && ReferenceEquals(_instance, instance))
        {
            var batch = _pendingMessages.ToArray();
            _pendingMessages.Clear();
            for (int i = 0; i < batch.Length; i++)
            {
                if (_state != WebViewState.Ready || !ReferenceEquals(_instance, instance)) break;
                instance.PostWebMessage(batch[i]);
            }
        }
    }

    static async void ForwardQueuedScript(WebViewInstance instance, PendingScriptCall call)
    {
        try
        {
            var result = await instance.EvaluateScriptAsync(call.Script, call.Token).ConfigureAwait(false);
            call.Tcs.TrySetResult(result);
        }
        catch (OperationCanceledException)
        {
            call.Tcs.TrySetCanceled(call.Token);
        }
        catch (Exception ex)
        {
            call.Tcs.TrySetResult(WebScriptResult.Fail(ex.Message));
        }
    }

    void FailInitialization(WebViewFailureReason reason, string message, Exception? ex = null)
    {
        _failureReason = reason;
        _failureMessage = message;
        SetState(WebViewState.Failed);
        FailPendingScripts($"WebView initialization failed ({reason}): {message}");
        InitializationFailed?.Invoke(new WebViewInitializationFailedEventArgs(reason, message, ex));
    }

    void FailPendingScripts(string errorMessage)
    {
        if (_pendingScripts.Count == 0) return;
        for (int i = 0; i < _pendingScripts.Count; i++)
        {
            var call = _pendingScripts[i];
            call.Registration.Dispose();
            call.Tcs.TrySetResult(WebScriptResult.Fail(errorMessage));
        }
        _pendingScripts.Clear();
    }

    void SetState(WebViewState next)
    {
        if (_state == next) return;
        var prev = _state;
        _state = next;
        StateChanged?.Invoke(new WebViewStateChangedEventArgs(prev, next));
    }

    void SubscribeAppearance(WindowImpl window)
    {
        UnsubscribeAppearance();
        _appearance = window.GetFeature<IAppearancePreference>();
        if (_appearance is not null) _appearance.PrefersDarkChanged += OnPrefersDarkChanged;
    }

    void UnsubscribeAppearance()
    {
        if (_appearance is not null)
        {
            _appearance.PrefersDarkChanged -= OnPrefersDarkChanged;
            _appearance = null;
        }
    }

    void OnPrefersDarkChanged(bool prefersDark)
    {
        if (_options.DefaultBackgroundColor is not null || _backgroundColor is not null) return;
        if (_state == WebViewState.Ready && _instance is not null)
            _instance.SetBackgroundColor(prefersDark ? Color.FromRgb(24, 24, 27) : Color.White);
    }

    static Color DefaultThemeBackground(IAppearancePreference? appearance) =>
        appearance is { PrefersDark: true } ? Color.FromRgb(24, 24, 27) : Color.White;

    static void MergeGlobalSchemes(WebViewCreationOptions target)
    {
        var globals = WebViewRegistry.GlobalSchemes;
        for (int i = 0; i < globals.Count; i++)
        {
            var g = globals[i];
            bool exists = false;
            for (int j = 0; j < target.CustomSchemes.Count; j++)
            {
                if (string.Equals(target.CustomSchemes[j].Scheme, g.Scheme, StringComparison.Ordinal))
                {
                    exists = true;
                    break;
                }
            }
            if (!exists) target.CustomSchemes.Add(g);
        }
    }

    static double SanitizeZoom(double zoom)
    {
        if (double.IsNaN(zoom) || double.IsInfinity(zoom)) return 1.0;
        if (zoom < 0.25) return 0.25;
        if (zoom > 5.0) return 5.0;
        return zoom;
    }

    // ------------------------------------------------------------ IWebViewEvents

    void IWebViewEvents.OnNavigationStarting(WebNavigationStartingEventArgs e)
    {
        if (_state == WebViewState.Disposed) return;
        NavigationStarting?.Invoke(e);
        if (!e.Cancel && e.IsMainFrame)
        {
            IsLoading = true;
            Source = e.Uri;
        }
    }

    void IWebViewEvents.OnNavigationCompleted(WebNavigationCompletedEventArgs e)
    {
        if (_state == WebViewState.Disposed) return;
        IsLoading = false;
        Source = e.Uri;
        NavigationCompleted?.Invoke(e);
    }

    void IWebViewEvents.OnHistoryStateChanged(bool canGoBack, bool canGoForward)
    {
        if (_state == WebViewState.Disposed) return;
        CanGoBack = canGoBack;
        CanGoForward = canGoForward;
    }

    void IWebViewEvents.OnTitleChanged(string title)
    {
        if (_state == WebViewState.Disposed) return;
        string normalized = title ?? string.Empty;
        if (string.Equals(Title, normalized, StringComparison.Ordinal)) return;
        Title = normalized;
        TitleChanged?.Invoke(normalized);
    }

    void IWebViewEvents.OnWebMessageReceived(string message, string sourceOrigin)
    {
        if (_state == WebViewState.Disposed) return;
        string payload = message ?? string.Empty;
        var opts = _frozenOptions ?? _options;

        if (IsOversized(payload, opts.MaxWebMessageBytes))
        {
            DroppedOversizedMessageCount++;
            return;
        }

        if (!IsMessageOriginAllowed(sourceOrigin, opts))
        {
            BlockedOriginMessageCount++;
            return;
        }

        WebMessageReceived?.Invoke(new WebMessageReceivedEventArgs(payload, sourceOrigin ?? string.Empty));
    }

    /// <summary>
    /// UTF-8 字节数上限校验：每个 UTF-16 码元编码为 1–3 字节，因此 <c>len &gt; max</c> 必然超限、<c>3·len ≤ max</c> 必然不超限，
    /// 只有落在两者之间时才需要完整扫描计数（常见的小消息与超大消息都不再整串遍历）。
    /// </summary>
    static bool IsOversized(string payload, int maxBytes)
    {
        if (maxBytes <= 0) return false;
        long len = payload.Length;
        if (len > maxBytes) return true;
        if (len * 3 <= maxBytes) return false;
        return Encoding.UTF8.GetByteCount(payload) > maxBytes;
    }

    // Origin 白名单预规范化缓存（按创建期配置冻结；每条消息只做一次哈希查找而非逐项 Uri 解析）
    WebViewCreationOptions? _originCacheOptions;
    HashSet<string>? _allowedOriginSet;
    bool _allowAnyOrigin;
    string? _lastSourceOrigin;
    bool _lastSourceAllowed;

    bool IsMessageOriginAllowed(string? sourceOrigin, WebViewCreationOptions opts)
    {
        if (!ReferenceEquals(_originCacheOptions, opts))
        {
            _originCacheOptions = opts;
            _lastSourceOrigin = null;
            var allowed = opts.AllowedMessageOrigins;
            _allowAnyOrigin = allowed.Count == 0;
            _allowedOriginSet = null;
            if (!_allowAnyOrigin)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < allowed.Count; i++)
                {
                    string entry = allowed[i];
                    if (string.Equals(entry, "*", StringComparison.Ordinal))
                    {
                        _allowAnyOrigin = true;
                        break;
                    }
                    string normalized = WebViewBridgeProtocol.NormalizeOrigin(entry);
                    if (normalized.Length > 0) set.Add(normalized);
                }
                if (!_allowAnyOrigin) _allowedOriginSet = set;
            }
        }

        if (_allowAnyOrigin) return true;
        string source = sourceOrigin ?? string.Empty;
        // 绝大多数消息来自同一文档：命中上一条来源时直接复用判定结果
        if (_lastSourceOrigin is not null && string.Equals(_lastSourceOrigin, source, StringComparison.Ordinal))
            return _lastSourceAllowed;

        string normalizedSource = WebViewBridgeProtocol.NormalizeOrigin(source);
        bool ok = normalizedSource.Length > 0 && _allowedOriginSet!.Contains(normalizedSource);
        _lastSourceOrigin = source;
        _lastSourceAllowed = ok;
        return ok;
    }

    void IWebViewEvents.OnNewWindowRequested(WebNewWindowRequestedEventArgs e)
    {
        if (_state == WebViewState.Disposed) return;
        NewWindowRequested?.Invoke(e);
    }

    void IWebViewEvents.OnPermissionRequested(WebPermissionRequestedEventArgs e)
    {
        if (_state == WebViewState.Disposed) return;
        PermissionRequested?.Invoke(e);
    }

    void IWebViewEvents.OnScriptDialogRequested(WebScriptDialogRequestedEventArgs e)
    {
        if (_state == WebViewState.Disposed) return;
        ScriptDialogRequested?.Invoke(e);
    }

    void IWebViewEvents.OnDownloadRequested(WebDownloadRequestedEventArgs e)
    {
        if (_state == WebViewState.Disposed) return;
        DownloadRequested?.Invoke(e);
    }

    void IWebViewEvents.OnProcessTerminated(WebProcessTerminationKind kind)
    {
        if (_state == WebViewState.Disposed) return;
        var args = new WebProcessTerminatedEventArgs(kind);
        ProcessTerminated?.Invoke(args);
        if (args.ShouldReload && _state == WebViewState.Ready) _instance?.Reload();
    }

    // ------------------------------------------------------------ Dispose

    void DisposeInstance()
    {
        var inst = _instance;
        _instance = null;
        inst?.Dispose();
    }

    public void Dispose()
    {
        if (_state == WebViewState.Disposed) return;
        var prevState = _state;
        _state = WebViewState.Disposed;
        _initGeneration++;
        _manualFreezeGeneration++;
        _overlayFreezeGeneration++;
        _initCts?.Cancel();
        _initCts?.Dispose();
        _initCts = null;
        UnsubscribeAppearance();
        if (_hostElement is { } host)
        {
            host.OverlayOcclusionChanged -= OnHostOverlayOcclusionChanged;
            host.SetAutoSuppressed(false);
            host.SetHandle(NativeViewHandle.Empty);
            host.SetSnapshot(null);
            _hostElement = null;
        }
        _overlayOccluded = false;
        _autoFrozenByOverlay = false;
        _manuallyFrozen = false;
        _uiHost = null;
        _instanceWindow = null;
        var snap = _frozenSnapshot;
        _frozenSnapshot = null;
        snap?.Dispose();
        DisposeInstance();
        _pendingNavigation = null;
        _pendingPreloadScripts.Clear();
        _pendingResourceHandlers.Clear();
        _pendingMessages.Clear();
        FailPendingScripts("WebViewController was disposed.");
        StateChanged?.Invoke(new WebViewStateChangedEventArgs(prevState, WebViewState.Disposed));
    }

    readonly struct PendingNavigation
    {
        PendingNavigation(Uri? uri, string? html, bool isHtml)
        {
            Uri = uri;
            Html = html;
            IsHtml = isHtml;
        }

        public Uri? Uri { get; }
        public string? Html { get; }
        public bool IsHtml { get; }

        public static PendingNavigation ForUri(Uri uri) => new(uri, null, isHtml: false);
        public static PendingNavigation ForHtml(string html, Uri? baseUri) => new(baseUri, html, isHtml: true);
    }

    sealed class PendingScriptCall
    {
        public PendingScriptCall(string script, CancellationToken token, TaskCompletionSource<WebScriptResult> tcs)
        {
            Script = script;
            Token = token;
            Tcs = tcs;
        }

        public string Script { get; }
        public CancellationToken Token { get; }
        public TaskCompletionSource<WebScriptResult> Tcs { get; }
        public CancellationTokenRegistration Registration;
    }
}
