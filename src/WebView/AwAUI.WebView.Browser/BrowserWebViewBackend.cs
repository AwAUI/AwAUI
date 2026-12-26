using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Platform;
using AwAUI.WebView.Browser.Interop;

namespace AwAUI.WebView.Browser;

/// <summary><see cref="BrowserWebViewBackend"/> 的配置。</summary>
public sealed class BrowserWebViewOptions
{
    /// <summary>
    /// awaui-webview-browser.js 的 URL；默认指向本包的静态 Web 资产（<c>_content/AwAUI.WebView.Browser/awaui-webview-browser.js</c>），
    /// 相对 URL 以 <c>_framework/</c> 为基准（与 <see cref="BrowserPlatform.CreateAsync"/> 的胶水模块一致）。
    /// </summary>
    public string? ModuleUrl { get; set; }

    /// <summary>
    /// 是否把 <see cref="WebViewController.LoadHtml"/> 加载的 HTML 隔离为不透明源（iframe <c>sandbox</c> 不含 <c>allow-same-origin</c>，默认 true）。
    /// <para>
    /// 浏览器中 srcdoc 文档默认与宿主页面同源，能直接访问宿主的 DOM 与 .NET 运行时；隔离后它与其它平台一样只能经
    /// <c>window.awaui</c> 消息桥通信。代价是隔离文档内不能使用 localStorage / Cookie 等依赖源的存储。
    /// 只加载完全可信的 HTML 时可设为 false。
    /// </para>
    /// </summary>
    public bool IsolateHtmlContent { get; set; } = true;
}

/// <summary>
/// Web（WebAssembly）平台的 WebView 后端（design/59 §4.1，D100）：每个实例是一个叠放在 canvas 之上的 <c>&lt;iframe&gt;</c>，
/// 经 <see cref="NativeViewHostManager"/>（AwAUI.Browser 的 DOM 覆盖层）与控件的布局边界、裁剪、圆角与可见性保持同步。
/// <para>
/// 支持：URL 导航、HTML 字符串加载（srcdoc，可选 <c>&lt;base href&gt;</c>）、宿主维护的后退 / 前进 / 重新加载、
/// <c>postMessage</c> 双向消息桥（页面侧 API 与其它平台一致：<c>window.awaui.postMessage</c> / <c>addEventListener</c>）、
/// 视觉缩放与底色。受浏览器同源策略限制，跨源文档不能执行脚本、注入预加载脚本或读取标题 / 地址，
/// 这些限制经 <see cref="Capabilities"/>（只声明真正可保证的能力）与 <see cref="CrossOriginRestrictions"/> 诚实声明。
/// </para>
/// </summary>
public sealed class BrowserWebViewBackend : WebViewBackend
{
    readonly string? _moduleUrl;
    readonly bool _isolateHtml;

    public BrowserWebViewBackend(BrowserWebViewOptions? options = null)
    {
        _moduleUrl = options?.ModuleUrl;
        _isolateHtml = options?.IsolateHtmlContent ?? true;
    }

    public override string Name => "Browser iframe";

    protected override WebViewAvailability CheckAvailabilityCore(WindowImpl? hostWindow)
    {
        if (!OperatingSystem.IsBrowser())
            return WebViewAvailability.Unavailable(WebViewFailureReason.LibraryLoadFailed);
        if (hostWindow is not null and not BrowserWindow)
            return WebViewAvailability.Unavailable(WebViewFailureReason.NativeHostUnsupported);
        // 查询不触发 JS 模块导入，也不创建 iframe。
        return BrowserWebViewModule.IsLoaded ? WebViewAvailability.Available : WebViewAvailability.Unknown;
    }

    /// <summary>只声明 <see cref="WebViewCapabilities.TransparentBackground"/>，其余能力在浏览器中无法保证，见 <see cref="BrowserWebViewCapabilityInfo.Declared"/>。</summary>
    public override WebViewCapabilities Capabilities => BrowserWebViewCapabilityInfo.Declared;

    /// <summary>跨源文档上不可用的功能（同源文档与 LoadHtml 文档经桥接代理可用，<see cref="BrowserWebViewRestrictions.HttpStatus"/> 与 <see cref="BrowserWebViewRestrictions.HostInterception"/> 始终不可用）。</summary>
    public BrowserWebViewRestrictions CrossOriginRestrictions => BrowserWebViewCapabilityInfo.CrossOriginRestrictions;

    /// <summary>无论文档来源都不可用的功能。</summary>
    public BrowserWebViewRestrictions AlwaysUnavailable => BrowserWebViewCapabilityInfo.AlwaysUnavailable;

    /// <summary>LoadHtml 文档是否隔离为不透明源（见 <see cref="BrowserWebViewOptions.IsolateHtmlContent"/>）。</summary>
    public bool IsolateHtmlContent => _isolateHtml;

    /// <summary>浏览器无法拦截 iframe 的网络请求，自定义协议不生效；保留为空操作。</summary>
    public override void InitializeProcess(System.Collections.Generic.IReadOnlyList<CustomSchemeRegistration> globalSchemes) { }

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

        if (!OperatingSystem.IsBrowser())
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, "BrowserWebViewBackend requires the browser-wasm runtime.");

        try
        {
            await BrowserWebViewModule.EnsureLoadedAsync(_moduleUrl).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed,
                "Failed to load the AwAUI.WebView.Browser JS module: " + e.Message, e);
        }
        ct.ThrowIfCancellationRequested();

        string? background = options.DefaultBackgroundColor is { } bg ? BrowserWebViewProtocol.ToCssColor(bg) : null;
        int id = BrowserWebViewInterop.Create(BrowserWebViewProtocol.AllowAttributeFor(options.AutoplayPolicy), background);
        if (id <= 0)
            throw new WebViewInitializationException(WebViewFailureReason.InternalError, "Failed to create the <iframe> element (no DOM document).");
        return new BrowserWebViewInstance(id, options, events, _isolateHtml, BrowserWebViewModule.HostOrigin);
    }
}

/// <summary>JS 模块的一次性加载（多个 WebView 共享；失败后允许重试）。</summary>
internal static class BrowserWebViewModule
{
    static Task? s_load;

    public static bool IsLoaded => s_load?.IsCompletedSuccessfully == true;

    /// <summary>宿主页面的 Origin（模块加载后可用）。</summary>
    public static string HostOrigin { get; private set; } = string.Empty;

    public static Task EnsureLoadedAsync(string? moduleUrl)
    {
        var existing = s_load;
        if (existing is not null && !existing.IsFaulted && !existing.IsCanceled) return existing;
        var task = LoadAsync(moduleUrl);
        s_load = task;
        return task;
    }

    static async Task LoadAsync(string? moduleUrl)
    {
#if !AWAUI_NETWASM
        await JSHost.ImportAsync(BrowserWebViewInterop.ModuleName, moduleUrl ?? BrowserWebViewInterop.DefaultModuleUrl).ConfigureAwait(true);
#endif
        await BrowserWebViewInterop.Init().ConfigureAwait(true);
        HostOrigin = BrowserWebViewInterop.HostOrigin() ?? string.Empty;
    }
}

/// <summary><see cref="BrowserPlatform"/> 的 WebView 接入扩展方法（与 Android / iOS 的 <c>UseWebView</c> 一致）。</summary>
public static class BrowserWebViewExtensions
{
    /// <summary>创建 <see cref="BrowserWebViewBackend"/> 并注册为进程默认后端（<see cref="WebViewRegistry.RegisterDefault"/>）。</summary>
    public static BrowserWebViewBackend UseWebView(this BrowserPlatform platform, BrowserWebViewOptions? options = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var backend = new BrowserWebViewBackend(options);
        WebViewRegistry.RegisterDefault(backend);
        return backend;
    }
}
