using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace AwAUI.WebView.Browser.Interop;

/// <summary>
/// C# → JS：wwwroot/awaui-webview-browser.js 导出的函数（编译期生成的 [JSImport] 封送代码，无反射）。
/// 每个 WebView 由一个整数编号标识，同时是 <c>globalThis.__awauiNativeViews</c> 中的键，
/// AwAUI.Browser 的原生子视图覆盖层按它找到 iframe 的宿主元素。
/// </summary>
internal static partial class BrowserWebViewInterop
{
    public const string ModuleName = "AwAUI.WebView.Browser";

    /// <summary>静态 Web 资产的默认位置（相对 URL 以 _framework/dotnet.runtime.js 为基准解析，与 AwAUI.Browser 一致）。</summary>
    public const string DefaultModuleUrl = "../_content/AwAUI.WebView.Browser/awaui-webview-browser.js";

    /// <summary>取得运行时与本程序集的 [JSExport] 表，登记全局 message 监听。</summary>
    [JSImport("init", ModuleName)]
    public static partial Task Init();

    /// <summary>宿主页面的 <c>location.origin</c>（用于判断 iframe 文档是否同源）。</summary>
    [JSImport("hostOrigin", ModuleName)]
    public static partial string? HostOrigin();

    /// <summary>创建宿主 div + iframe 并登记到共享原生视图表；返回编号（失败为 0）。</summary>
    [JSImport("create", ModuleName)]
    public static partial int Create(string allow, string? backgroundCss);

    /// <summary>导航到 URL；<paramref name="sandbox"/> 为 null 时移除 sandbox 属性。</summary>
    [JSImport("navigate", ModuleName)]
    public static partial void Navigate(int id, string url, string? sandbox);

    /// <summary>以 srcdoc 加载 HTML。<paramref name="isolated"/> 时只有 <paramref name="nonce"/> 匹配的桥接代理才会收到脚本与消息。</summary>
    [JSImport("loadHtml", ModuleName)]
    public static partial void LoadHtml(int id, string srcdoc, string? sandbox, string? nonce, bool isolated);

    [JSImport("stop", ModuleName)]
    public static partial void Stop(int id);

    [JSImport("setZoom", ModuleName)]
    public static partial void SetZoom(int id, double zoom);

    [JSImport("setBackground", ModuleName)]
    public static partial void SetBackground(int id, string css);

    /// <summary>执行脚本；结果编码见 <see cref="BrowserWebViewProtocol.DecodeScriptResult"/>。</summary>
    [JSImport("evaluate", ModuleName)]
    public static partial Task<string> Evaluate(int id, string script);

    /// <summary>向页面投递字符串消息（<c>contentWindow.postMessage(message, targetOrigin)</c>）。</summary>
    [JSImport("postMessage", ModuleName)]
    public static partial void PostMessage(int id, string message, string targetOrigin);

    /// <summary>在已加载的同源文档中执行一段脚本（load 之后补注入桥接代理与预加载脚本）；不可访问时返回 false。</summary>
    [JSImport("injectScript", ModuleName)]
    public static partial bool InjectScript(int id, string code);

    /// <summary>移除 iframe 与其裁剪容器并从共享表注销；未完成的脚本以失败结束。</summary>
    [JSImport("dispose", ModuleName)]
    public static partial void Dispose(int id);
}
