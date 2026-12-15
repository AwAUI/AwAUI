using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AwAUI.WebView.Browser;

// 本目录（Translation/）只含纯 C# 逻辑：不依赖 JS 互操作，由 tests/AwAUI.WebView.UnitTests 以源码链接方式在普通 .NET 上测试。

/// <summary>
/// 浏览器同源策略下 iframe 后端<b>无法</b>对跨源文档提供的功能（<see cref="WebViewCapabilities"/> 只有正向能力位，
/// 这里把受限项单独、诚实地列出来，见 <see cref="BrowserWebViewBackend.CrossOriginRestrictions"/>）。
/// 对 <see cref="WebViewInstance.LoadHtml"/> 加载的文档与同源文档，这些功能经注入的桥接代理脚本或直接访问实现。
/// </summary>
[Flags]
public enum BrowserWebViewRestrictions
{
    None = 0,

    /// <summary>跨源文档不能执行 <see cref="WebViewController.EvaluateScriptAsync"/>（结果为失败，附带原因）。</summary>
    ScriptEvaluation = 1 << 0,

    /// <summary>跨源文档不能注入预加载脚本，也就没有 <c>window.awaui</c> 桥（页面可自行 <c>parent.postMessage</c>）。</summary>
    PreloadScripts = 1 << 1,

    /// <summary>读不到跨源文档的标题（<see cref="IWebViewEvents.OnTitleChanged"/> 不触发）。</summary>
    TitleTracking = 1 << 2,

    /// <summary>读不到跨源文档内部跳转后的实际 URL：完成事件报告最后一次由宿主发起的地址。</summary>
    UrlTracking = 1 << 3,

    /// <summary>不能拦截或取消跨源文档内部发起的导航（只有宿主发起的导航会触发可取消的 NavigationStarting）。</summary>
    NavigationInterception = 1 << 4,

    /// <summary>后退 / 前进基于宿主维护的历史栈：跨源文档内部的跳转无法观测，不计入历史。</summary>
    InPageHistory = 1 << 5,

    /// <summary>不能停止跨源文档的加载（<c>window.stop()</c> 不在跨源允许列表中）。</summary>
    StopLoading = 1 << 6,

    /// <summary>无法得到主文档的 HTTP 状态码与网络错误（iframe 的 load 事件对错误页同样触发）。</summary>
    HttpStatus = 1 << 7,

    /// <summary>无法拦截新窗口、权限请求、脚本对话框与下载（由浏览器按 iframe 的 sandbox / allow 属性处理）。</summary>
    HostInterception = 1 << 8,

    All = ScriptEvaluation | PreloadScripts | TitleTracking | UrlTracking | NavigationInterception
        | InPageHistory | StopLoading | HttpStatus | HostInterception,
}

/// <summary>iframe 中当前文档相对宿主页面的来源分类。</summary>
internal enum BrowserDocumentKind
{
    /// <summary>尚未导航（about:blank 初始文档）。</summary>
    None,

    /// <summary><see cref="WebViewInstance.LoadHtml"/> 加载、经 sandbox 隔离为不透明源（只能经桥接代理脚本通信）。</summary>
    IsolatedHtml,

    /// <summary><see cref="WebViewInstance.LoadHtml"/> 加载、与宿主同源（可直接访问）。</summary>
    SameOriginHtml,

    /// <summary>与宿主页面同源的 URL 文档（可直接访问）。</summary>
    SameOriginUrl,

    /// <summary>跨源（或不透明源，如 data:）URL 文档：只能 postMessage。</summary>
    CrossOriginUrl,
}

/// <summary>JS 胶水与 C# 之间的协议、HTML 组装与各种纯换算（两端常量必须一致）。</summary>
internal static class BrowserWebViewProtocol
{
    /// <summary>
    /// 注入到可控文档（LoadHtml 的 srcdoc 与同源文档）中的桥接代理：提供与其它平台一致的 <c>window.awaui</c>
    /// （<c>postMessage</c> / <c>addEventListener</c> / <c>removeEventListener</c>）与 <c>window.__awaui_dispatch</c>，
    /// 并响应宿主的脚本求值请求、上报标题变化。只接受来自 <c>window.parent</c> 的消息；宿主 → 页面的业务消息是纯字符串，
    /// 控制消息是带 <c>__awaui</c> 字段的对象（与 awaui-webview-browser.js 一致）。
    /// <para>
    /// <paramref name="nonce"/> 是每次 LoadHtml 新生成的随机令牌：宿主在每次 load 后发 <c>ping</c>，代理以 <c>pong</c> 带回令牌；
    /// 只有令牌匹配（即当前文档确实是本次注入的文档，而不是隔离文档内部跳转到的其它站点）后，宿主才会把脚本与业务消息
    /// 以 <c>targetOrigin = "*"</c> 发给它，避免泄露给不透明源之后的未知页面。
    /// </para>
    /// </summary>
    public static string BuildAgentScript(string? nonce) =>
        "(() => {"
        + "if (window.awaui) return;"
        + "const host = window.parent;"
        + "if (!host || host === window) return;"
        + "const nonce = " + WebViewBridgeProtocol.EncodeJsStringLiteral(nonce ?? string.Empty) + ";"
        + "const listeners = new Set();"
        + "const dispatch = (m) => { for (const fn of listeners) { try { fn(m); } catch {} } };"
        + "Object.defineProperty(window, '__awaui_dispatch', { value: dispatch, configurable: false, writable: false });"
        + "const send = (o) => { try { host.postMessage(o, '*'); } catch {} };"
        + "window.awaui = Object.freeze({"
        + "postMessage(p) { send({ __awaui: 'msg', d: typeof p === 'string' ? p : JSON.stringify(p) }); },"
        + "addEventListener(fn) { if (typeof fn === 'function') listeners.add(fn); },"
        + "removeEventListener(fn) { listeners.delete(fn); }"
        + "});"
        + "window.addEventListener('message', (e) => {"
        + "if (e.source !== host) return;"
        + "const m = e.data;"
        + "if (typeof m === 'string') { dispatch(m); return; }"
        + "if (!m || typeof m.__awaui !== 'string') return;"
        + "if (m.__awaui === 'ping') { send({ __awaui: 'pong', n: nonce }); last = null; title(); return; }"
        + "if (m.__awaui !== 'eval') return;"
        + "let r;"
        + "try { const v = (0, eval)(String(m.s)); const j = v === undefined ? 'null' : JSON.stringify(v); r = { __awaui: 'result', id: m.id, ok: true, d: j === undefined ? 'null' : j }; }"
        + "catch (x) { r = { __awaui: 'result', id: m.id, ok: false, d: String(x && x.message !== undefined ? x.message : x) }; }"
        + "send(r);"
        + "});"
        + "let last = null;"
        + "const title = () => { const t = document.title || ''; if (t !== last) { last = t; send({ __awaui: 'title', d: t }); } };"
        + "const watch = () => { title(); try { new MutationObserver(title).observe(document.head || document.documentElement, { subtree: true, childList: true, characterData: true }); } catch {} };"
        + "if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', watch, { once: true }); else watch();"
        + "})();";

    /// <summary>生成桥接代理的随机令牌（32 个十六进制字符）。</summary>
    public static string NewNonce() => Guid.NewGuid().ToString("N");

    /// <summary>LoadHtml 文档隔离时 iframe 的 sandbox 令牌（不含 allow-same-origin：文档成为不透明源，碰不到宿主页面）。</summary>
    public const string IsolatedSandbox =
        "allow-scripts allow-forms allow-popups allow-popups-to-escape-sandbox allow-modals allow-downloads allow-pointer-lock allow-presentation";

    /// <summary>禁用 JavaScript 时的 sandbox 令牌（保留同源以便宿主读取标题与地址）。</summary>
    public const string NoScriptSandbox =
        "allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox allow-modals allow-downloads allow-presentation";

    /// <summary>禁用 JavaScript 且隔离 LoadHtml 文档时的 sandbox 令牌。</summary>
    public const string IsolatedNoScriptSandbox =
        "allow-forms allow-popups allow-popups-to-escape-sandbox allow-modals allow-downloads allow-presentation";

    /// <summary>LoadHtml 无基准地址时报告的文档地址。</summary>
    public static readonly Uri SrcdocUri = new("about:srcdoc");

    /// <summary>
    /// iframe 导航时使用的 sandbox 属性；null 表示不设置（普通 iframe，URL 文档按其真实来源运行）。
    /// sandbox 在导航时生效，因此每次导航前按文档类型重新设置。
    /// </summary>
    public static string? SandboxFor(bool isHtml, bool allowJavaScript, bool isolateHtml)
    {
        if (isHtml && isolateHtml) return allowJavaScript ? IsolatedSandbox : IsolatedNoScriptSandbox;
        if (!allowJavaScript) return NoScriptSandbox;
        return null;
    }

    /// <summary>iframe 的权限策略 <c>allow</c> 属性（只有自动播放受 <see cref="WebViewAutoplayPolicy"/> 控制；全屏始终允许）。</summary>
    public static string AllowAttributeFor(WebViewAutoplayPolicy policy) =>
        policy == WebViewAutoplayPolicy.AllowAll ? "fullscreen; autoplay" : "fullscreen";

    /// <summary>
    /// iframe 能加载的地址：http / https / about / data / blob。<c>javascript:</c> 会在 iframe 中执行脚本（与宿主同源时等同注入），
    /// <c>file:</c> 与自定义协议在浏览器中无法加载，都拒绝。
    /// </summary>
    public static bool IsNavigable(Uri uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return false;
        string scheme = uri.Scheme;
        return string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scheme, "about", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scheme, "data", StringComparison.OrdinalIgnoreCase)
            || string.Equals(scheme, "blob", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 地址的 Origin（<c>scheme://host[:port]</c>，默认端口省略）；about / data / blob 等不透明源返回 null。
    /// blob: 地址的源是其内层地址的源。
    /// </summary>
    public static string? OriginOf(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return null;
        if (string.Equals(uri.Scheme, "blob", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(uri.AbsolutePath, UriKind.Absolute, out var inner) && !string.Equals(inner.Scheme, "blob", StringComparison.OrdinalIgnoreCase)
                ? OriginOf(inner)
                : null;
        }
        if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return null;
        string origin = WebViewBridgeProtocol.NormalizeOrigin(uri.GetLeftPart(UriPartial.Authority));
        return origin.Length == 0 ? null : origin;
    }

    /// <summary>按宿主页面的 Origin 分类当前文档。</summary>
    public static BrowserDocumentKind Classify(Uri? documentUri, bool isHtml, bool isolateHtml, string? hostOrigin)
    {
        if (isHtml) return isolateHtml ? BrowserDocumentKind.IsolatedHtml : BrowserDocumentKind.SameOriginHtml;
        if (documentUri is null) return BrowserDocumentKind.None;
        string? origin = OriginOf(documentUri);
        string host = WebViewBridgeProtocol.NormalizeOrigin(hostOrigin);
        if (origin is not null && host.Length > 0 && string.Equals(origin, host, StringComparison.Ordinal))
            return BrowserDocumentKind.SameOriginUrl;
        if (string.Equals(documentUri.Scheme, "about", StringComparison.OrdinalIgnoreCase)
            && string.Equals(documentUri.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase))
            return BrowserDocumentKind.None;
        return BrowserDocumentKind.CrossOriginUrl;
    }

    /// <summary>
    /// 宿主 → 页面 <c>postMessage</c> 的 targetOrigin：同源文档用 <c>"/"</c>（与调用方同源）；跨源 URL 文档用其 Origin
    /// （页面自行跳到别的源后消息会被浏览器丢弃，不会泄露）；不透明源（隔离的 LoadHtml、data:）只能用 <c>"*"</c>。
    /// </summary>
    public static string TargetOriginFor(BrowserDocumentKind kind, Uri? documentUri) => kind switch
    {
        BrowserDocumentKind.SameOriginHtml or BrowserDocumentKind.SameOriginUrl => "/",
        BrowserDocumentKind.CrossOriginUrl => OriginOf(documentUri) ?? "*",
        _ => "*",
    };

    /// <summary>文档类型是否可由宿主执行脚本（直接访问或经桥接代理）。</summary>
    public static bool IsScriptable(BrowserDocumentKind kind, bool allowJavaScript) =>
        allowJavaScript && kind is BrowserDocumentKind.IsolatedHtml or BrowserDocumentKind.SameOriginHtml or BrowserDocumentKind.SameOriginUrl;

    /// <summary>
    /// 组装 LoadHtml 的 srcdoc：在 <c>&lt;head&gt;</c> 开头（没有 head 时在 <c>&lt;html&gt;</c> 或 doctype 之后，否则在最前面）
    /// 插入 <c>&lt;base href&gt;</c>、桥接代理与预加载脚本，使它们先于页面自身的任何脚本执行（等价于其它平台的 DocumentStart 注入）。
    /// 脚本经 <see cref="WebViewBridgeProtocol.EncodeJsStringLiteral"/> 编码后间接 eval，任何 <c>&lt;/script&gt;</c> 都无法闭合注入块。
    /// </summary>
    public static string ComposeHtml(string html, Uri? baseUri, string? agentScript, IReadOnlyList<string>? preloadScripts)
    {
        html ??= string.Empty;
        var prefix = new StringBuilder();
        if (baseUri is not null && baseUri.IsAbsoluteUri)
        {
            prefix.Append("<base href=\"").Append(EscapeAttribute(baseUri.AbsoluteUri)).Append("\">");
        }
        if (!string.IsNullOrEmpty(agentScript)) AppendScript(prefix, agentScript!);
        if (preloadScripts is not null)
        {
            for (int i = 0; i < preloadScripts.Count; i++)
                if (!string.IsNullOrEmpty(preloadScripts[i])) AppendScript(prefix, preloadScripts[i]);
        }
        if (prefix.Length == 0) return html;
        int at = FindInsertionPoint(html);
        return html.Substring(0, at) + prefix.ToString() + html.Substring(at);
    }

    /// <summary>把若干脚本合并为一段可在已加载文档中执行的脚本（同源文档在 load 后补注入时使用）。</summary>
    public static string CombineScripts(string? agentScript, IReadOnlyList<string>? preloadScripts)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(agentScript)) sb.Append(agentScript).Append('\n');
        if (preloadScripts is not null)
        {
            for (int i = 0; i < preloadScripts.Count; i++)
            {
                if (string.IsNullOrEmpty(preloadScripts[i])) continue;
                // 每段独立 try，一段出错不影响后续脚本
                sb.Append("try { (0, eval)(").Append(WebViewBridgeProtocol.EncodeJsStringLiteral(preloadScripts[i])).Append("); } catch (e) { console.error(e); }\n");
            }
        }
        return sb.ToString();
    }

    static void AppendScript(StringBuilder sb, string script) =>
        sb.Append("<script>(0, eval)(").Append(WebViewBridgeProtocol.EncodeJsStringLiteral(script)).Append(");</script>");

    internal static int FindInsertionPoint(string html)
    {
        int head = FindTagEnd(html, "head");
        if (head >= 0) return head;
        int root = FindTagEnd(html, "html");
        if (root >= 0) return root;
        int doctype = FindTagEnd(html, "!doctype");
        if (doctype >= 0) return doctype;
        return 0;
    }

    /// <summary>找到第一个 <c>&lt;name</c>（后跟空白、<c>&gt;</c> 或 <c>/</c>）开始标签的结束位置（<c>&gt;</c> 之后）；没有时返回 -1。跳过注释。</summary>
    static int FindTagEnd(string html, string name)
    {
        int i = 0;
        while (i < html.Length)
        {
            int lt = html.IndexOf('<', i);
            if (lt < 0 || lt + 1 + name.Length > html.Length) return -1;
            if (string.CompareOrdinal(html, lt, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                if (end < 0) return -1;
                i = end + 3;
                continue;
            }
            if (string.Compare(html, lt + 1, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                int after = lt + 1 + name.Length;
                char c = after < html.Length ? html[after] : '>';
                if (c == '>' || c == '/' || char.IsWhiteSpace(c))
                {
                    int gt = FindTagClose(html, after);
                    return gt < 0 ? -1 : gt + 1;
                }
            }
            i = lt + 1;
        }
        return -1;
    }

    /// <summary>从 <paramref name="start"/> 起找标签结束的 <c>&gt;</c>，跳过引号内的属性值。</summary>
    static int FindTagClose(string html, int start)
    {
        char quote = '\0';
        for (int i = start; i < html.Length; i++)
        {
            char c = html[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c == '"' || c == '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i;
            }
        }
        return -1;
    }

    static string EscapeAttribute(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        foreach (char c in value)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '"': sb.Append("&quot;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>颜色 → CSS <c>rgba()</c>（分量限制到 0..1，非有限值按 0）。</summary>
    public static string ToCssColor(Color color)
    {
        static int Channel(float v) => (int)Math.Round(Clamp01(v) * 255f, MidpointRounding.AwayFromZero);
        float a = Clamp01(color.A);
        return "rgba(" + Channel(color.R).ToString(CultureInfo.InvariantCulture)
            + "," + Channel(color.G).ToString(CultureInfo.InvariantCulture)
            + "," + Channel(color.B).ToString(CultureInfo.InvariantCulture)
            + "," + Math.Round(a, 4).ToString(CultureInfo.InvariantCulture) + ")";
    }

    static float Clamp01(float v) => float.IsNaN(v) || v <= 0f ? 0f : v >= 1f ? 1f : v;

    /// <summary>缩放比例（iframe 以 CSS transform 视觉缩放，跨源文档同样有效）；非法值按 1，限制到 [0.25, 5]。</summary>
    public static double SanitizeZoom(double zoom)
    {
        if (double.IsNaN(zoom) || double.IsInfinity(zoom) || zoom <= 0) return 1.0;
        return zoom < 0.25 ? 0.25 : zoom > 5.0 ? 5.0 : zoom;
    }

    /// <summary>
    /// 解码 JS 端脚本求值结果：首字符 <c>'1'</c> 表示成功，其后是 JSON；<c>'0'</c> 表示失败，其后是错误信息；
    /// <c>'2'</c> 表示文档跨源、无法执行（见 <see cref="CrossOriginScriptError"/>）。
    /// </summary>
    public static WebScriptResult DecodeScriptResult(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return WebScriptResult.Fail("The browser returned no script result.");
        string payload = encoded!.Substring(1);
        return encoded[0] switch
        {
            '1' => WebScriptResult.Ok(payload.Length == 0 ? "null" : payload),
            '2' => WebScriptResult.Fail(CrossOriginScriptError),
            _ => WebScriptResult.Fail(payload.Length == 0 ? "Script evaluation failed." : payload),
        };
    }

    /// <summary>跨源文档执行脚本时的失败信息。</summary>
    public const string CrossOriginScriptError =
        "The document in the browser WebView is cross-origin; scripts can only run in same-origin documents or in HTML loaded with LoadHtml (same-origin policy).";

    /// <summary>禁用 JavaScript 时执行脚本的失败信息。</summary>
    public const string ScriptDisabledError = "JavaScript is disabled for this WebView (WebViewCreationOptions.AllowJavaScript = false).";
}
