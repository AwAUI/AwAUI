using System;
using System.Collections.Generic;

namespace AwAUI.WebView;

/// <summary>WebView 的呈现模式（design/31 §3.1）。</summary>
public enum WebViewPresentationMode
{
    /// <summary>v1 主路径：原生子视图叠加在自绘表面之上。</summary>
    NativeOverlay,

    /// <summary>预留扩展：离屏渲染到外部纹理交由合成器绘制。</summary>
    ExternalTexture,
}

/// <summary>WebView 后端能力位掩码。</summary>
[Flags]
public enum WebViewCapabilities
{
    None = 0,
    CustomSchemes = 1 << 0,
    PreloadScripts = 1 << 1,
    DevTools = 1 << 2,
    SnapshotCapture = 1 << 3,
    IncognitoProfile = 1 << 4,
    CookieManagement = 1 << 5,
    /// <summary>
    /// 底色透明时，网页的透明区域会透出下方的 AwAUI 内容。
    /// Windows 10+ 启用 DirectComposition 合成宿主时支持此能力；回退至传统 HWND 窗口化模式时不支持。
    /// </summary>
    TransparentBackground = 1 << 6,
    ProcessCrashRecovery = 1 << 7,
    /// <summary>自定义协议请求拦截回调中会填充原生请求头（<see cref="WebResourceRequest.Headers"/>，如 <c>Range</c>、<c>If-None-Match</c>）。</summary>
    CustomSchemeRequestHeaders = 1 << 8,
    /// <summary>自定义协议请求拦截回调中会提供原生请求正文（<see cref="WebResourceRequest.Content"/>）。</summary>
    CustomSchemeRequestBody = 1 << 9,
    /// <summary>自定义协议响应支持按需流式读取与有限长度边界校验（<see cref="WebResourceResponse.FromStream"/>）。</summary>
    CustomSchemeStreamingResponse = 1 << 10,
}

/// <summary>WebView 生命周期状态机（design/31 §3.3）。</summary>
public enum WebViewState
{
    Unattached,
    Attaching,
    Initializing,
    Ready,
    Detached,
    Failed,
    Disposed,
}

/// <summary>WebView 初始化失败的结构化原因。</summary>
public enum WebViewFailureReason
{
    None,
    BackendNotRegistered,
    NativeHostUnsupported,
    RuntimeNotFound,
    LibraryLoadFailed,
    InitializationTimeout,
    Cancelled,
    InternalError,
    ThreadingModelUnsupported,
}

/// <summary>WebView 创建前可用性探测的状态。</summary>
public enum WebViewAvailabilityStatus
{
    /// <summary>当前窗口与系统浏览器运行时均已通过探测，可尝试创建 WebView。</summary>
    Available,

    /// <summary>已确定当前窗口或系统浏览器运行时不可用（详见 <see cref="WebViewAvailabilityResult.Reason"/> 与 <see cref="WebViewAvailabilityResult.Message"/>）。</summary>
    Unavailable,

    /// <summary>无法在不实际创建实例或下载运行时的前提下提前确认可用性；调用方仍可尝试初始化并按需降级。</summary>
    Indeterminate,
}

/// <summary>
/// 创建 WebView 前对目标窗口与系统浏览器运行时执行非侵入式探测的结果。
/// </summary>
public sealed class WebViewAvailabilityResult
{
    WebViewAvailabilityResult(
        WebViewAvailabilityStatus status,
        WebViewFailureReason reason,
        string? message,
        WebViewBackend? backend)
    {
        Status = status;
        Reason = reason;
        Message = message;
        Backend = backend;
    }

    /// <summary>三态可用性结论（可用 / 不可用 / 无法提前确定）。</summary>
    public WebViewAvailabilityStatus Status { get; }

    /// <summary>是否已确认可用。</summary>
    public bool IsAvailable => Status == WebViewAvailabilityStatus.Available;

    /// <summary>是否已确定不可用。</summary>
    public bool IsUnavailable => Status == WebViewAvailabilityStatus.Unavailable;

    /// <summary>是否无法提前确认（仍允许尝试初始化）。</summary>
    public bool IsIndeterminate => Status == WebViewAvailabilityStatus.Indeterminate;

    /// <summary>是否允许尝试初始化（<see cref="WebViewAvailabilityStatus.Available"/> 或 <see cref="WebViewAvailabilityStatus.Indeterminate"/> 时为 true）。</summary>
    public bool CanAttemptInitialization => Status != WebViewAvailabilityStatus.Unavailable;

    /// <summary>当 <see cref="Status"/> 为 <see cref="WebViewAvailabilityStatus.Unavailable"/> 时的结构化不可用原因；其它状态为 <see cref="WebViewFailureReason.None"/>。</summary>
    public WebViewFailureReason Reason { get; }

    /// <summary>可选的人类可读诊断说明（不可用时总是提供非空信息，便于展示提示或记录日志）。</summary>
    public string? Message { get; }

    /// <summary>本次探测解析到的后端；未注册后端或窗口尚未绑定宿主时可能为 null。</summary>
    public WebViewBackend? Backend { get; }

    /// <summary>解析到的后端声明的能力位；未解析到后端时为 <see cref="WebViewCapabilities.None"/>。</summary>
    public WebViewCapabilities Capabilities => Backend?.Capabilities ?? WebViewCapabilities.None;

    public static WebViewAvailabilityResult Available(WebViewBackend? backend = null, string? message = null) =>
        new(WebViewAvailabilityStatus.Available, WebViewFailureReason.None, message, backend);

    public static WebViewAvailabilityResult Unavailable(
        WebViewFailureReason reason,
        string message,
        WebViewBackend? backend = null)
    {
        if (reason == WebViewFailureReason.None)
            throw new ArgumentException("Unavailable result must specify a non-None WebViewFailureReason.", nameof(reason));
        string normalizedMessage = string.IsNullOrWhiteSpace(message) ? reason.ToString() : message;
        return new(WebViewAvailabilityStatus.Unavailable, reason, normalizedMessage, backend);
    }

    public static WebViewAvailabilityResult Indeterminate(string? message = null, WebViewBackend? backend = null) =>
        new(WebViewAvailabilityStatus.Indeterminate, WebViewFailureReason.None, message, backend);

    internal WebViewAvailabilityResult WithBackend(WebViewBackend backend)
    {
        if (backend is null) throw new ArgumentNullException(nameof(backend));
        if (ReferenceEquals(Backend, backend) || Backend is not null) return this;
        return new WebViewAvailabilityResult(Status, Reason, Message, backend);
    }
}

/// <summary>元素从视觉树卸载时的处理策略。</summary>
public enum WebViewDetachPolicy
{
    /// <summary>卸载时立即销毁原生 WebView 实例以释放内存（默认）。</summary>
    DisposeOnDetach,

    /// <summary>卸载时仅摘除显示槽位但保留原生实例，再次挂载时恢复页面状态（适合 Tab 切换）。</summary>
    KeepAlive,
}

/// <summary>媒体自动播放策略。</summary>
public enum WebViewAutoplayPolicy
{
    UserGestureRequired,
    AllowAll,
    DenyAll,
}

/// <summary>底层浏览器渲染进程异常终止的原因。</summary>
public enum WebProcessTerminationKind
{
    Unknown,
    Crashed,
    Killed,
    OutOfMemory,
}

/// <summary>网页请求的敏感系统权限类型。</summary>
public enum WebPermissionKind
{
    Unknown,
    Camera,
    Microphone,
    Geolocation,
    Notifications,
    ClipboardRead,
    ClipboardWrite,
}

/// <summary>对网页权限请求的决策。</summary>
public enum WebPermissionDecision
{
    Default,
    Allow,
    Deny,
}

/// <summary>JavaScript 对话框类型。</summary>
public enum WebScriptDialogKind
{
    Alert,
    Confirm,
    Prompt,
    BeforeUnload,
}

/// <summary>清理浏览数据的范围。</summary>
[Flags]
public enum WebViewBrowsingDataKinds
{
    None = 0,
    Cookies = 1 << 0,
    Cache = 1 << 1,
    LocalStorage = 1 << 2,
    IndexedDb = 1 << 3,
    All = Cookies | Cache | LocalStorage | IndexedDb,
}

/// <summary>自定义 URI 协议注册项（必须在引擎实例化前声明，如 <c>awaui-asset</c> / <c>app</c>）。</summary>
public readonly struct CustomSchemeRegistration : IEquatable<CustomSchemeRegistration>
{
    public CustomSchemeRegistration(
        string scheme,
        bool isStandard = true,
        bool isSecure = true,
        bool allowCors = true,
        bool allowFetch = true)
    {
        if (!IsValidScheme(scheme))
            throw new ArgumentException($"Invalid custom URI scheme '{scheme}'.", nameof(scheme));
        Scheme = scheme.ToLowerInvariant();
        IsStandard = isStandard;
        IsSecure = isSecure;
        AllowCors = allowCors;
        AllowFetch = allowFetch;
    }

    public string Scheme { get; }
    public bool IsStandard { get; }
    public bool IsSecure { get; }
    public bool AllowCors { get; }
    public bool AllowFetch { get; }

    public static bool IsValidScheme(string? scheme)
    {
        if (string.IsNullOrEmpty(scheme) || scheme!.Length > 64) return false;
        char first = scheme[0];
        if (!((first >= 'a' && first <= 'z') || (first >= 'A' && first <= 'Z'))) return false;
        for (int i = 1; i < scheme.Length; i++)
        {
            char c = scheme[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                || c == '+' || c == '-' || c == '.';
            if (!ok) return false;
        }
        return true;
    }

    public bool Equals(CustomSchemeRegistration other) =>
        string.Equals(Scheme, other.Scheme, StringComparison.Ordinal)
        && IsStandard == other.IsStandard
        && IsSecure == other.IsSecure
        && AllowCors == other.AllowCors
        && AllowFetch == other.AllowFetch;

    public override bool Equals(object? obj) => obj is CustomSchemeRegistration other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = StringComparer.Ordinal.GetHashCode(Scheme ?? string.Empty);
            h = (h * 397) ^ (IsStandard ? 1 : 0);
            h = (h * 397) ^ (IsSecure ? 1 : 0);
            h = (h * 397) ^ (AllowCors ? 1 : 0);
            h = (h * 397) ^ (AllowFetch ? 1 : 0);
            return h;
        }
    }

    public static bool operator ==(CustomSchemeRegistration left, CustomSchemeRegistration right) => left.Equals(right);
    public static bool operator !=(CustomSchemeRegistration left, CustomSchemeRegistration right) => !left.Equals(right);
}

/// <summary>
/// WebView 创建期配置（design/31 §3.2）：实例创建开始时复制冻结，之后对原对象的修改不影响已创建实例。
/// </summary>
public sealed class WebViewCreationOptions
{
    /// <summary>Browser data directory, when supported by the backend.</summary>
    public string? ProfileDirectory { get; set; }

    /// <summary>
    /// Requests a private browsing profile where supported. On Windows, instances using the same profile directory may share an InPrivate profile; per-instance isolation is not guaranteed.
    /// </summary>
    public bool IsIncognito { get; set; }
    public string? UserAgent { get; set; }
    public bool EnableDevTools { get; set; }
    public bool AllowJavaScript { get; set; } = true;
    public WebViewAutoplayPolicy AutoplayPolicy { get; set; } = WebViewAutoplayPolicy.UserGestureRequired;

    /// <summary>
    /// 默认底色；为 null 时自动跟随当前窗口浅色/深色偏好，避免加载瞬间白屏闪烁。
    /// 透明底色只有在后端声明 <see cref="WebViewCapabilities.TransparentBackground"/> 时才会透出 AwAUI 内容；
    /// Windows 10+ 默认经 DirectComposition 合成宿主支持逐像素透明（若禁用了合成模式或回退至窗口化宿主，则透明区域仍显示为不透明底色）。
    /// </summary>
    public Color? DefaultBackgroundColor { get; set; }

    public WebViewDetachPolicy DetachPolicy { get; set; } = WebViewDetachPolicy.DisposeOnDetach;

    public IList<CustomSchemeRegistration> CustomSchemes { get; } = new List<CustomSchemeRegistration>();

    /// <summary>
    /// JS Bridge 入站消息的 Origin 白名单（例如 <c>https://example.com</c> 或 <c>app://local</c>）。
    /// 空列表表示允许全部来源；配置后仅白名单内的 Origin 允许送达 <see cref="WebViewController.WebMessageReceived"/>。
    /// </summary>
    public IList<string> AllowedMessageOrigins { get; } = new List<string>();

    /// <summary>入站单条消息的最大 UTF-8 字节数（默认 4 MB，防止不可信页面内存放大攻击）。</summary>
    public int MaxWebMessageBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>是否自动在 DocumentStart 注入统一的 <c>window.awaui</c> 消息桥垫片（默认 true）。</summary>
    public bool InjectBridgeScript { get; set; } = true;

    public WebViewCreationOptions Clone()
    {
        var copy = new WebViewCreationOptions
        {
            ProfileDirectory = ProfileDirectory,
            IsIncognito = IsIncognito,
            UserAgent = UserAgent,
            EnableDevTools = EnableDevTools,
            AllowJavaScript = AllowJavaScript,
            AutoplayPolicy = AutoplayPolicy,
            DefaultBackgroundColor = DefaultBackgroundColor,
            DetachPolicy = DetachPolicy,
            MaxWebMessageBytes = MaxWebMessageBytes,
            InjectBridgeScript = InjectBridgeScript,
        };
        for (int i = 0; i < CustomSchemes.Count; i++) copy.CustomSchemes.Add(CustomSchemes[i]);
        for (int i = 0; i < AllowedMessageOrigins.Count; i++) copy.AllowedMessageOrigins.Add(AllowedMessageOrigins[i]);
        return copy;
    }
}

/// <summary>执行 JavaScript 的结果。</summary>
public readonly struct WebScriptResult
{
    public WebScriptResult(bool succeeded, string? jsonResult, string? errorMessage = null)
    {
        Succeeded = succeeded;
        JsonResult = jsonResult;
        ErrorMessage = errorMessage;
    }

    public bool Succeeded { get; }
    public string? JsonResult { get; }
    public string? ErrorMessage { get; }

    public static WebScriptResult Ok(string? jsonResult) => new(true, jsonResult);
    public static WebScriptResult Fail(string errorMessage) => new(false, null, errorMessage);
}

public sealed class WebViewStateChangedEventArgs
{
    public WebViewStateChangedEventArgs(WebViewState previousState, WebViewState currentState)
    {
        PreviousState = previousState;
        CurrentState = currentState;
    }

    public WebViewState PreviousState { get; }
    public WebViewState CurrentState { get; }
}

public sealed class WebViewInitializationFailedEventArgs
{
    public WebViewInitializationFailedEventArgs(WebViewFailureReason reason, string message, Exception? exception = null)
    {
        Reason = reason;
        Message = message;
        Exception = exception;
    }

    public WebViewFailureReason Reason { get; }
    public string Message { get; }
    public Exception? Exception { get; }
}

public sealed class WebNavigationStartingEventArgs
{
    public WebNavigationStartingEventArgs(Uri uri, bool isMainFrame = true, bool isUserInitiated = true, bool isRedirect = false)
    {
        Uri = uri ?? throw new ArgumentNullException(nameof(uri));
        IsMainFrame = isMainFrame;
        IsUserInitiated = isUserInitiated;
        IsRedirect = isRedirect;
    }

    public Uri Uri { get; }
    public bool IsMainFrame { get; }
    public bool IsUserInitiated { get; }
    public bool IsRedirect { get; }
    public bool Cancel { get; set; }
}

/// <summary>Completion result for a main-frame navigation.</summary>
public sealed class WebNavigationCompletedEventArgs
{
    /// <summary>Creates the normalized result for a completed navigation.</summary>
    /// <param name="uri">The final main-frame URI.</param>
    /// <param name="isSuccess">Whether the backend reports that navigation succeeded; this is independent of the HTTP status.</param>
    /// <param name="httpStatusCode">HTTP status for the main document, or null when the backend cannot provide one.</param>
    /// <param name="errorMessage">Platform-provided details for a failed navigation, when available.</param>
    /// <param name="platformErrorCode">Native error code for a failed navigation, or null when unavailable.</param>
    public WebNavigationCompletedEventArgs(
        Uri uri,
        bool isSuccess,
        int? httpStatusCode = null,
        string? errorMessage = null,
        int? platformErrorCode = null)
    {
        Uri = uri ?? throw new ArgumentNullException(nameof(uri));
        IsSuccess = isSuccess;
        HttpStatusCode = httpStatusCode;
        ErrorMessage = errorMessage;
        PlatformErrorCode = platformErrorCode;
    }

    public Uri Uri { get; }
    /// <summary>Whether the backend reports that navigation succeeded; this is independent of the HTTP status.</summary>
    public bool IsSuccess { get; }
    /// <summary>The main-document HTTP status when the backend exposes it; null when no status is available.</summary>
    public int? HttpStatusCode { get; }
    /// <summary>Platform-provided details for a failed navigation, when available.</summary>
    public string? ErrorMessage { get; }
    /// <summary>Platform-native navigation error code; its meaning is backend-specific.</summary>
    public int? PlatformErrorCode { get; }
}

public sealed class WebMessageReceivedEventArgs
{
    public WebMessageReceivedEventArgs(string message, string sourceOrigin)
    {
        Message = message ?? string.Empty;
        SourceOrigin = sourceOrigin ?? string.Empty;
    }

    public string Message { get; }
    public string SourceOrigin { get; }
}

public sealed class WebNewWindowRequestedEventArgs
{
    public WebNewWindowRequestedEventArgs(Uri uri, bool isUserInitiated = true)
    {
        Uri = uri ?? throw new ArgumentNullException(nameof(uri));
        IsUserInitiated = isUserInitiated;
    }

    public Uri Uri { get; }
    public bool IsUserInitiated { get; }
    public bool Handled { get; set; }
}

public sealed class WebPermissionRequestedEventArgs
{
    public WebPermissionRequestedEventArgs(string origin, WebPermissionKind kind)
    {
        Origin = origin ?? string.Empty;
        Kind = kind;
    }

    public string Origin { get; }
    public WebPermissionKind Kind { get; }
    public WebPermissionDecision Decision { get; set; } = WebPermissionDecision.Default;
}

public sealed class WebScriptDialogRequestedEventArgs
{
    public WebScriptDialogRequestedEventArgs(WebScriptDialogKind kind, string origin, string message, string? defaultPromptText = null)
    {
        Kind = kind;
        Origin = origin ?? string.Empty;
        Message = message ?? string.Empty;
        DefaultPromptText = defaultPromptText;
    }

    public WebScriptDialogKind Kind { get; }
    public string Origin { get; }
    public string Message { get; }
    public string? DefaultPromptText { get; }
    public bool Handled { get; set; }
    public bool Accepted { get; set; }
    public string? ResultText { get; set; }
}

public sealed class WebDownloadRequestedEventArgs
{
    public WebDownloadRequestedEventArgs(Uri uri, string suggestedFileName, string? mimeType = null, long? totalBytes = null)
    {
        Uri = uri ?? throw new ArgumentNullException(nameof(uri));
        SuggestedFileName = suggestedFileName ?? string.Empty;
        MimeType = mimeType;
        TotalBytes = totalBytes;
    }

    public Uri Uri { get; }
    public string SuggestedFileName { get; }
    public string? MimeType { get; }
    public long? TotalBytes { get; }
    public bool Cancel { get; set; }
    public string? TargetPath { get; set; }
}

public sealed class WebProcessTerminatedEventArgs
{
    public WebProcessTerminatedEventArgs(WebProcessTerminationKind kind)
    {
        Kind = kind;
    }

    public WebProcessTerminationKind Kind { get; }

    /// <summary>处理器设为 true 时，控制器自动尝试重新加载当前页面。</summary>
    public bool ShouldReload { get; set; }
}
