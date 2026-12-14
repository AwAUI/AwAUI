using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.UI;

namespace AwAUI.WebView;

/// <summary>
/// 声明式跨平台 WebView 组件（design/31 §3.4）：
/// 组合 <see cref="NativeViewHost"/> 参与标准 CSS 布局、裁剪与焦点管理，
/// 并将声明式属性（<see cref="Source"/>、<see cref="Html"/>、<see cref="ZoomFactor"/>）与事件桥接到 <see cref="WebViewController"/>。
/// </summary>
public sealed class WebView : Component
{
    WebViewController? _ownedController;
    WebViewController? _boundController;
    NativeViewHostElement? _hostElement;
    Uri? _lastNavigatedSource;
    string? _lastLoadedHtml;
    Uri? _lastHtmlBaseUri;
    double? _lastZoomFactor;
    Action<NativeViewHostElement, UIHost?>? _hostChangedHandler;

    // ------------------------------------------------------------ 布局与外观 Props

    public string? Id { get; set; }
    public ClassValue Class { get; set; }
    public StyleValue Style { get; set; }
    public float? Width { get; set; }
    public float? Height { get; set; }
    public Role Role { get; set; }
    public string? AriaLabel { get; set; }
    public int? TabIndex { get; set; }
    public bool SuppressNativeView { get; set; }

    /// <summary>当 AwAUI 覆盖层（模态对话框/浮层等）遮挡本 WebView 时自动抓取快照并隐藏原生视图（默认 true）。</summary>
    public bool AutoFreezeOnOverlay { get; set; } = true;

    // ------------------------------------------------------------ WebView Props

    /// <summary>外部命令式控制器；省略时组件自动创建并管理一个内部控制器。</summary>
    public WebViewController? Controller { get; set; }

    /// <summary>未传入外部 <see cref="Controller"/> 时使用的创建期配置。</summary>
    public WebViewCreationOptions? CreationOptions { get; set; }

    /// <summary>显式指定后端（优先级高于窗口特性与 <see cref="WebViewRegistry.DefaultBackend"/>，常用于测试）。</summary>
    public WebViewBackend? Backend { get; set; }

    /// <summary>声明式目标 URL；变更时自动调用 <see cref="WebViewController.Navigate"/>。</summary>
    public Uri? Source { get; set; }

    /// <summary>声明式内联 HTML；当 <see cref="Source"/> 为 null 且此值非空时调用 <see cref="WebViewController.LoadHtml"/>。</summary>
    public string? Html { get; set; }

    /// <summary><see cref="Html"/> 的基准 URI。</summary>
    public Uri? HtmlBaseUri { get; set; }

    /// <summary>声明式缩放比例；为 null 时不覆盖控制器自身的 <see cref="WebViewController.ZoomFactor"/>。</summary>
    public double? ZoomFactor { get; set; }

    // ------------------------------------------------------------ 声明式事件 Props

    public Action<WebViewStateChangedEventArgs>? OnStateChanged { get; set; }
    public Action<WebViewInitializationFailedEventArgs>? OnInitializationFailed { get; set; }
    public Action<WebNavigationStartingEventArgs>? OnNavigationStarting { get; set; }
    public Action<WebNavigationCompletedEventArgs>? OnNavigationCompleted { get; set; }
    public Action<WebMessageReceivedEventArgs>? OnWebMessageReceived { get; set; }
    public Action<WebNewWindowRequestedEventArgs>? OnNewWindowRequested { get; set; }
    public Action<WebPermissionRequestedEventArgs>? OnPermissionRequested { get; set; }
    public Action<WebScriptDialogRequestedEventArgs>? OnScriptDialogRequested { get; set; }
    public Action<WebDownloadRequestedEventArgs>? OnDownloadRequested { get; set; }
    public Action<WebProcessTerminatedEventArgs>? OnProcessTerminated { get; set; }
    public Action<string>? OnTitleChanged { get; set; }

    /// <summary>当前生效的控制器（外部传入或内部托管）。</summary>
    public WebViewController EffectiveController => EnsureBoundController();

    /// <summary>截取当前页面为位图（调用方负责 Dispose）；未就绪或后端不支持时返回 null。</summary>
    public Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct = default) =>
        EffectiveController.CaptureSnapshotAsync(ct);

    protected override Node Build()
    {
        var controller = EnsureBoundController();
        SyncDeclarativeProps(controller);
        return new NativeViewHost
        {
            Id = Id,
            Class = Class,
            Style = Style,
            Width = Width,
            Height = Height,
            Role = Role,
            AriaLabel = AriaLabel,
            TabIndex = TabIndex,
            Handle = controller.CurrentHandle,
            Snapshot = controller.FrozenSnapshot,
            SuppressNativeView = SuppressNativeView,
            OnHostChanged = _hostChangedHandler ??= HandleHostChanged,
        };
    }

    protected override void OnUnmount()
    {
        if (_boundController is { } ctrl && _hostElement is { } host)
        {
            ctrl.DetachHost(host);
        }
        _hostElement = null;
        UnbindController();
        if (_ownedController is not null)
        {
            _ownedController.Dispose();
            _ownedController = null;
        }
    }

    protected override bool PropsEqual(Component other)
    {
        if (other is not WebView o) return false;
        return string.Equals(Id, o.Id, StringComparison.Ordinal)
            && Class.Equals(o.Class)
            && Style.Equals(o.Style)
            && Width == o.Width
            && Height == o.Height
            && Role == o.Role
            && string.Equals(AriaLabel, o.AriaLabel, StringComparison.Ordinal)
            && TabIndex == o.TabIndex
            && SuppressNativeView == o.SuppressNativeView
            && AutoFreezeOnOverlay == o.AutoFreezeOnOverlay
            && ReferenceEquals(Controller, o.Controller)
            && ReferenceEquals(CreationOptions, o.CreationOptions)
            && ReferenceEquals(Backend, o.Backend)
            && UriEqualsWithFragment(Source, o.Source)
            && string.Equals(Html, o.Html, StringComparison.Ordinal)
            && UriEqualsWithFragment(HtmlBaseUri, o.HtmlBaseUri)
            && ZoomFactor == o.ZoomFactor
            && Equals(OnStateChanged, o.OnStateChanged)
            && Equals(OnInitializationFailed, o.OnInitializationFailed)
            && Equals(OnNavigationStarting, o.OnNavigationStarting)
            && Equals(OnNavigationCompleted, o.OnNavigationCompleted)
            && Equals(OnWebMessageReceived, o.OnWebMessageReceived)
            && Equals(OnNewWindowRequested, o.OnNewWindowRequested)
            && Equals(OnPermissionRequested, o.OnPermissionRequested)
            && Equals(OnScriptDialogRequested, o.OnScriptDialogRequested)
            && Equals(OnDownloadRequested, o.OnDownloadRequested)
            && Equals(OnProcessTerminated, o.OnProcessTerminated)
            && Equals(OnTitleChanged, o.OnTitleChanged);
    }

    protected override void AdoptProps(Component other)
    {
        var o = (WebView)other;
        Id = o.Id;
        Class = o.Class;
        Style = o.Style;
        Width = o.Width;
        Height = o.Height;
        Role = o.Role;
        AriaLabel = o.AriaLabel;
        TabIndex = o.TabIndex;
        SuppressNativeView = o.SuppressNativeView;
        AutoFreezeOnOverlay = o.AutoFreezeOnOverlay;
        Controller = o.Controller;
        CreationOptions = o.CreationOptions;
        Backend = o.Backend;
        Source = o.Source;
        Html = o.Html;
        HtmlBaseUri = o.HtmlBaseUri;
        ZoomFactor = o.ZoomFactor;
        OnStateChanged = o.OnStateChanged;
        OnInitializationFailed = o.OnInitializationFailed;
        OnNavigationStarting = o.OnNavigationStarting;
        OnNavigationCompleted = o.OnNavigationCompleted;
        OnWebMessageReceived = o.OnWebMessageReceived;
        OnNewWindowRequested = o.OnNewWindowRequested;
        OnPermissionRequested = o.OnPermissionRequested;
        OnScriptDialogRequested = o.OnScriptDialogRequested;
        OnDownloadRequested = o.OnDownloadRequested;
        OnProcessTerminated = o.OnProcessTerminated;
        OnTitleChanged = o.OnTitleChanged;
    }

    WebViewController EnsureBoundController()
    {
        WebViewController desired;
        if (Controller is not null)
        {
            desired = Controller;
        }
        else
        {
            _ownedController ??= new WebViewController(CreationOptions);
            desired = _ownedController;
        }

        if (ReferenceEquals(_boundController, desired)) return desired;

        if (_boundController is { } prev)
        {
            if (_hostElement is { } host) prev.DetachHost(host);
            UnbindController();
            if (ReferenceEquals(prev, _ownedController) && !ReferenceEquals(desired, _ownedController))
            {
                _ownedController.Dispose();
                _ownedController = null;
            }
        }

        _boundController = desired;
        _lastNavigatedSource = null;
        _lastLoadedHtml = null;
        _lastHtmlBaseUri = null;
        _lastZoomFactor = null;
        BindControllerEvents(desired);

        if (_hostElement is { Root.Host: { } uiHost } currentHost)
        {
            desired.AttachHost(currentHost, uiHost, Backend);
        }
        return desired;
    }

    void SyncDeclarativeProps(WebViewController controller)
    {
        controller.AutoFreezeOnOverlay = AutoFreezeOnOverlay;
        if (ZoomFactor is double z && _lastZoomFactor != z)
        {
            _lastZoomFactor = z;
            controller.ZoomFactor = z;
        }

        if (Source is not null)
        {
            if (!UriEqualsWithFragment(_lastNavigatedSource, Source))
            {
                _lastNavigatedSource = Source;
                _lastLoadedHtml = null;
                controller.Navigate(Source);
            }
        }
        else if (Html is not null)
        {
            if (!string.Equals(_lastLoadedHtml, Html, StringComparison.Ordinal) || !UriEqualsWithFragment(_lastHtmlBaseUri, HtmlBaseUri))
            {
                _lastLoadedHtml = Html;
                _lastHtmlBaseUri = HtmlBaseUri;
                _lastNavigatedSource = null;
                controller.LoadHtml(Html, HtmlBaseUri);
            }
        }
    }

    static bool UriEqualsWithFragment(Uri? a, Uri? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (!a.IsAbsoluteUri || !b.IsAbsoluteUri)
            return string.Equals(a.OriginalString, b.OriginalString, StringComparison.Ordinal);
        return string.Equals(a.AbsoluteUri, b.AbsoluteUri, StringComparison.Ordinal);
    }

    void HandleHostChanged(NativeViewHostElement element, UIHost? uiHost)
    {
        if (uiHost is null)
        {
            // 卸载阶段 Reconciler 先执行 OnUnmount 再执行 Element.OnRootChanged(oldRoot, null)：
            // 切勿在此处调用 EnsureBoundController()，否则会复活 _ownedController 或永久重订阅外部 Controller。
            _boundController?.DetachHost(element);
            if (ReferenceEquals(_hostElement, element)) _hostElement = null;
            return;
        }
        var controller = EnsureBoundController();
        _hostElement = element;
        controller.AttachHost(element, uiHost, Backend);
    }

    void BindControllerEvents(WebViewController c)
    {
        c.StateChanged += ForwardStateChanged;
        c.InitializationFailed += ForwardInitializationFailed;
        c.NavigationStarting += ForwardNavigationStarting;
        c.NavigationCompleted += ForwardNavigationCompleted;
        c.WebMessageReceived += ForwardWebMessageReceived;
        c.NewWindowRequested += ForwardNewWindowRequested;
        c.PermissionRequested += ForwardPermissionRequested;
        c.ScriptDialogRequested += ForwardScriptDialogRequested;
        c.DownloadRequested += ForwardDownloadRequested;
        c.ProcessTerminated += ForwardProcessTerminated;
        c.TitleChanged += ForwardTitleChanged;
    }

    void UnbindController()
    {
        var c = _boundController;
        if (c is null) return;
        _boundController = null;
        c.StateChanged -= ForwardStateChanged;
        c.InitializationFailed -= ForwardInitializationFailed;
        c.NavigationStarting -= ForwardNavigationStarting;
        c.NavigationCompleted -= ForwardNavigationCompleted;
        c.WebMessageReceived -= ForwardWebMessageReceived;
        c.NewWindowRequested -= ForwardNewWindowRequested;
        c.PermissionRequested -= ForwardPermissionRequested;
        c.ScriptDialogRequested -= ForwardScriptDialogRequested;
        c.DownloadRequested -= ForwardDownloadRequested;
        c.ProcessTerminated -= ForwardProcessTerminated;
        c.TitleChanged -= ForwardTitleChanged;
    }

    void ForwardStateChanged(WebViewStateChangedEventArgs e) => OnStateChanged?.Invoke(e);
    void ForwardInitializationFailed(WebViewInitializationFailedEventArgs e) => OnInitializationFailed?.Invoke(e);
    void ForwardNavigationStarting(WebNavigationStartingEventArgs e) => OnNavigationStarting?.Invoke(e);
    void ForwardNavigationCompleted(WebNavigationCompletedEventArgs e) => OnNavigationCompleted?.Invoke(e);
    void ForwardWebMessageReceived(WebMessageReceivedEventArgs e) => OnWebMessageReceived?.Invoke(e);
    void ForwardNewWindowRequested(WebNewWindowRequestedEventArgs e) => OnNewWindowRequested?.Invoke(e);
    void ForwardPermissionRequested(WebPermissionRequestedEventArgs e) => OnPermissionRequested?.Invoke(e);
    void ForwardScriptDialogRequested(WebScriptDialogRequestedEventArgs e) => OnScriptDialogRequested?.Invoke(e);
    void ForwardDownloadRequested(WebDownloadRequestedEventArgs e) => OnDownloadRequested?.Invoke(e);
    void ForwardProcessTerminated(WebProcessTerminatedEventArgs e) => OnProcessTerminated?.Invoke(e);
    void ForwardTitleChanged(string title) => OnTitleChanged?.Invoke(title);
}
