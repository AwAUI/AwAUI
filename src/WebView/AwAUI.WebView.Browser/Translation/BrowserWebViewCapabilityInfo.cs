namespace AwAUI.WebView.Browser;

/// <summary>
/// iframe 后端声明的能力（<see cref="BrowserWebViewBackend.Capabilities"/> 与 <see cref="BrowserWebViewBackend.CrossOriginRestrictions"/> 的唯一来源，
/// 单元测试据此校验声明是否诚实）。
/// </summary>
internal static class BrowserWebViewCapabilityInfo
{
    /// <summary>
    /// 浏览器 iframe 真正能保证的能力只有透明底色（iframe 元素本身透明，<see cref="WebViewInstance.SetBackgroundColor"/> 设置其宿主容器底色）。
    /// 不声明：<see cref="WebViewCapabilities.CustomSchemes"/>（页面无法拦截 iframe 的网络请求）、
    /// <see cref="WebViewCapabilities.PreloadScripts"/>（只对 LoadHtml 与同源文档有效，跨源文档无法注入）、
    /// <see cref="WebViewCapabilities.DevTools"/>（不能以编程方式打开浏览器开发者工具）、
    /// <see cref="WebViewCapabilities.SnapshotCapture"/>（跨源 iframe 不可读像素）、
    /// <see cref="WebViewCapabilities.IncognitoProfile"/> / <see cref="WebViewCapabilities.CookieManagement"/>（共享宿主页面的浏览器配置文件，跨源 Cookie 不可访问）、
    /// <see cref="WebViewCapabilities.ProcessCrashRecovery"/>（页面无法观测 iframe 渲染进程崩溃）。
    /// </summary>
    public const WebViewCapabilities Declared = WebViewCapabilities.TransparentBackground;

    /// <summary>跨源文档上不可用的功能（同源文档与 LoadHtml 文档经桥接代理可用）。</summary>
    public const BrowserWebViewRestrictions CrossOriginRestrictions = BrowserWebViewRestrictions.All;

    /// <summary>无论文档来源都不可用的功能。</summary>
    public const BrowserWebViewRestrictions AlwaysUnavailable =
        BrowserWebViewRestrictions.HttpStatus | BrowserWebViewRestrictions.HostInterception;
}
