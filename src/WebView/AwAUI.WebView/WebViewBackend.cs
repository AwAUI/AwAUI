using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.WebView;

/// <summary>WebView Cookie 描述模型。</summary>
public sealed class WebViewCookie
{
    public WebViewCookie(
        string name,
        string value,
        string domain,
        string path = "/",
        DateTimeOffset? expires = null,
        bool isHttpOnly = false,
        bool isSecure = false)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Value = value ?? string.Empty;
        Domain = domain ?? throw new ArgumentNullException(nameof(domain));
        Path = string.IsNullOrEmpty(path) ? "/" : path;
        Expires = expires;
        IsHttpOnly = isHttpOnly;
        IsSecure = isSecure;
    }

    public string Name { get; }
    public string Value { get; }
    public string Domain { get; }
    public string Path { get; }
    public DateTimeOffset? Expires { get; }
    public bool IsHttpOnly { get; }
    public bool IsSecure { get; }
}

/// <summary>Cookie 管理抽象（按平台可选提供；不支持时 <see cref="WebViewInstance.Cookies"/> 为 null）。</summary>
public abstract class WebViewCookieManager
{
    public abstract Task<IReadOnlyList<WebViewCookie>> GetCookiesAsync(Uri? uri = null, CancellationToken ct = default);
    public abstract Task SetCookieAsync(WebViewCookie cookie, CancellationToken ct = default);
    public abstract Task DeleteCookieAsync(string name, string domain, string path = "/", CancellationToken ct = default);
    public abstract Task DeleteAllCookiesAsync(CancellationToken ct = default);
}

/// <summary>
/// 平台 WebView 实例 → <see cref="WebViewController"/> 的回调契约（design/31 §3.5）。
/// 仅由框架实现、平台后端在主线程上调用。
/// </summary>
public interface IWebViewEvents
{
    void OnNavigationStarting(WebNavigationStartingEventArgs e);
    void OnNavigationCompleted(WebNavigationCompletedEventArgs e);
    void OnHistoryStateChanged(bool canGoBack, bool canGoForward);
    void OnTitleChanged(string title);
    void OnWebMessageReceived(string message, string sourceOrigin);
    void OnNewWindowRequested(WebNewWindowRequestedEventArgs e);
    void OnPermissionRequested(WebPermissionRequestedEventArgs e);
    void OnScriptDialogRequested(WebScriptDialogRequestedEventArgs e);
    void OnDownloadRequested(WebDownloadRequestedEventArgs e);
    void OnProcessTerminated(WebProcessTerminationKind kind);
}

/// <summary>
/// 单个平台 WebView 实例的抽象控制面（design/31 §3.5）。
/// 所有方法均在 UI 线程调用；平台实现负责将内核后台线程回调封送回主线程。
/// </summary>
public abstract class WebViewInstance : IDisposable
{
    /// <summary>原生子视图句柄，交给 <see cref="UI.NativeViewHostElement"/> 挂接到平台窗口。</summary>
    public abstract NativeViewHandle NativeHandle { get; }

    /// <summary>
    /// 平台侧用于发送页面消息到宿主的 JS 表达式（形如 <c>window.chrome.webview.postMessage</c>）。
    /// 返回 null 时由后端自行绑定 <c>window.awaui.postMessage</c>，控制器不注入通用垫片。
    /// </summary>
    public virtual string? NativePostMessageExpression => null;

    public abstract void Navigate(Uri uri);
    public abstract void LoadHtml(string html, Uri? baseUri);
    public abstract void GoBack();
    public abstract void GoForward();
    public abstract void Reload();
    public abstract void Stop();
    public abstract void SetZoomFactor(double zoom);
    public abstract void SetBackgroundColor(Color color);
    public abstract void AddPreloadScript(string script);
    public abstract Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct);
    public abstract void PostWebMessage(string message);
    public virtual void RegisterResourceHandler(string scheme, WebResourceHandler handler) { }
    public virtual Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct) => Task.FromResult<Bitmap?>(null);
    public virtual WebViewCookieManager? Cookies => null;
    public virtual Task ClearBrowsingDataAsync(WebViewBrowsingDataKinds kinds, CancellationToken ct) => Task.CompletedTask;
    public virtual void OpenDevTools() { }
    public abstract void Dispose();
}

/// <summary>WebView 创建失败时由后端抛出的结构化异常（控制器会将其映射为 <see cref="WebViewState.Failed"/>）。</summary>
public sealed class WebViewInitializationException : Exception
{
    public WebViewInitializationException(WebViewFailureReason reason, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
    }

    public WebViewFailureReason Reason { get; }
}

/// <summary>平台 WebView 提供者抽象（design/31 §3.5）。</summary>
public abstract class WebViewBackend
{
    public abstract string Name { get; }
    public abstract WebViewCapabilities Capabilities { get; }
    public virtual WebViewPresentationMode PresentationMode => WebViewPresentationMode.NativeOverlay;

    /// <summary>
    /// 在 UI 线程检查当前后端，不创建 WebView。传入目标窗口时同时检查原生宿主。
    /// 部分后端可能加载系统库。结果仅反映检查时的环境。
    /// </summary>
    public WebViewAvailability CheckAvailability(WindowImpl? hostWindow = null)
    {
        try
        {
            if (hostWindow is not null && hostWindow.GetFeature<NativeViewHostManager>() is null)
                return WebViewAvailability.Unavailable(WebViewFailureReason.NativeHostUnsupported);
            return CheckAvailabilityCore(hostWindow);
        }
        catch (WebViewInitializationException ex) when (ex.Reason != WebViewFailureReason.None)
        {
            return WebViewAvailability.Unavailable(ex.Reason);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return WebViewAvailability.Unavailable(WebViewFailureReason.LibraryLoadFailed);
        }
    }

    /// <summary>检查后端自身的前置条件。无法在创建前判断的后端可沿用默认的未知结果。</summary>
    protected virtual WebViewAvailability CheckAvailabilityCore(WindowImpl? hostWindow) => WebViewAvailability.Unknown;

    /// <summary>
    /// 进程级早期初始化钩子（例如鸿蒙必须在创建首个 ArkUI <c>Web</c> 前调用 <c>OH_ArkWeb_RegisterCustomSchemes</c>）。
    /// 允许重复调用（实现应保证幂等）。
    /// </summary>
    public virtual void InitializeProcess(IReadOnlyList<CustomSchemeRegistration> globalSchemes) { }

    /// <summary>在目标平台窗口上异步创建一个 WebView 实例。</summary>
    public abstract Task<WebViewInstance> CreateInstanceAsync(
        WindowImpl hostWindow,
        WebViewCreationOptions options,
        IWebViewEvents events,
        CancellationToken ct);
}

/// <summary>
/// 进程级 WebView 后端与全局协议注册表（组合根在启动时注册，组件库按需解析）。
/// 解析顺序：显式传入的后端 → <c>window.GetFeature&lt;WebViewBackend&gt;()</c> → <see cref="DefaultBackend"/>。
/// </summary>
public static class WebViewRegistry
{
    static readonly object s_gate = new();
    static WebViewBackend? s_defaultBackend;
    static readonly List<CustomSchemeRegistration> s_globalSchemes = new();
    static readonly Dictionary<string, WebResourceHandler> s_globalHandlers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前进程注册的默认 WebView 后端。</summary>
    public static WebViewBackend? DefaultBackend
    {
        get { lock (s_gate) return s_defaultBackend; }
    }

    /// <summary>
    /// 在 UI 线程按控件挂载时的顺序检查显式后端、窗口特性与进程默认后端。
    /// 省略窗口时只检查后端及运行时，无法检查当前窗口的原生宿主。不会创建控件或导航。
    /// </summary>
    public static WebViewAvailability CheckAvailability(WindowImpl? window = null, WebViewBackend? explicitBackend = null) =>
        Resolve(window, explicitBackend)?.CheckAvailability(window)
        ?? WebViewAvailability.Unavailable(WebViewFailureReason.BackendNotRegistered);

    /// <summary>已登记的全局自定义协议列表。</summary>
    public static IReadOnlyList<CustomSchemeRegistration> GlobalSchemes
    {
        get { lock (s_gate) return s_globalSchemes.ToArray(); }
    }

    /// <summary>已登记的全局资源处理器快照。</summary>
    public static IReadOnlyDictionary<string, WebResourceHandler> GlobalResourceHandlers
    {
        get { lock (s_gate) return new Dictionary<string, WebResourceHandler>(s_globalHandlers, StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>注册默认后端并执行一次 <see cref="WebViewBackend.InitializeProcess"/>。</summary>
    public static void RegisterDefault(WebViewBackend backend, IEnumerable<CustomSchemeRegistration>? globalSchemes = null)
    {
        if (backend is null) throw new ArgumentNullException(nameof(backend));
        CustomSchemeRegistration[] snapshot;
        lock (s_gate)
        {
            s_defaultBackend = backend;
            if (globalSchemes is not null)
            {
                foreach (var scheme in globalSchemes) AddSchemeLocked(scheme);
            }
            snapshot = s_globalSchemes.ToArray();
        }
        backend.InitializeProcess(snapshot);
    }

    /// <summary>注册全局自定义协议及其默认资源处理器。</summary>
    public static void RegisterGlobalScheme(CustomSchemeRegistration scheme, WebResourceHandler? handler = null)
    {
        WebViewBackend? backend;
        CustomSchemeRegistration[] snapshot;
        lock (s_gate)
        {
            AddSchemeLocked(scheme);
            if (handler is not null) s_globalHandlers[scheme.Scheme] = handler;
            backend = s_defaultBackend;
            snapshot = s_globalSchemes.ToArray();
        }
        backend?.InitializeProcess(snapshot);
    }

    /// <summary>清除全局注册（仅供测试隔离使用）。</summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_defaultBackend = null;
            s_globalSchemes.Clear();
            s_globalHandlers.Clear();
        }
    }

    internal static WebViewBackend? Resolve(WindowImpl? window, WebViewBackend? explicitBackend)
    {
        if (explicitBackend is not null) return explicitBackend;
        if (window?.GetFeature<WebViewBackend>() is { } windowBackend) return windowBackend;
        return DefaultBackend;
    }

    static void AddSchemeLocked(CustomSchemeRegistration scheme)
    {
        for (int i = 0; i < s_globalSchemes.Count; i++)
        {
            if (string.Equals(s_globalSchemes[i].Scheme, scheme.Scheme, StringComparison.Ordinal))
            {
                s_globalSchemes[i] = scheme;
                return;
            }
        }
        s_globalSchemes.Add(scheme);
    }
}
