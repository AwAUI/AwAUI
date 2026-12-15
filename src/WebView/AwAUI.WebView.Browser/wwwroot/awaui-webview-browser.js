// AwAUI.WebView.Browser 的 JS 胶水（ES 模块）。由 C# 经 JSHost.ImportAsync 以模块名 "AwAUI.WebView.Browser" 加载，
// 导出的函数对应 Interop/BrowserWebViewInterop.cs 的 [JSImport]；iframe 事件经 Interop/BrowserWebViewCallbacks.cs 的 [JSExport] 回到 C#。
//
// 每个 WebView 是「宿主 div + iframe」：宿主 div 登记到 globalThis.__awauiNativeViews（编号 → 元素），
// AwAUI.Browser 的原生子视图覆盖层按 C# NativeViewHandle.Handle（= 编号）把它放进覆盖 canvas 的裁剪容器并同步几何。
//
// 消息约定（与 Translation/BrowserWebViewProtocol.cs 的桥接代理一致）：
//   宿主 ↔ 页面的业务消息是纯字符串；控制消息是带 __awaui 字段的对象：
//   页面 → 宿主  { __awaui: 'msg', d } / { __awaui: 'title', d } / { __awaui: 'result', id, ok, d } / { __awaui: 'pong', n }
//   宿主 → 页面  { __awaui: 'ping' } / { __awaui: 'eval', id, s }
//   脚本结果编码  '1' + JSON 成功，'0' + 信息 失败，'2' 跨源不可执行
// 同源（含未隔离的 srcdoc）文档直接经 contentWindow 访问；隔离的 srcdoc（不透明源）只经桥接代理，且只在代理以
// 本次注入的随机令牌应答 ping 之后才发送脚本与消息（防止隔离文档内部跳转到其它站点后泄露给它）。

const RESULT_OK = '1', RESULT_FAIL = '0', RESULT_CROSS_ORIGIN = '2';
const EVAL_TIMEOUT_MS = 30000;
const MAX_OUTBOX = 256;

let runtime = null;
let cb = null; // C# 的 BrowserWebViewCallbacks
const registry = globalThis.__awauiNativeViews ?? (globalThis.__awauiNativeViews = new Map());
const views = new Map(); // 编号 → 视图状态

export async function init() {
    if (cb) return;
    runtime = globalThis.getDotnetRuntime(0);
    const exports = await runtime.getAssemblyExports('AwAUI.WebView.Browser');
    cb = exports.AwAUI.WebView.Browser.Interop.BrowserWebViewCallbacks;
    if (typeof globalThis.addEventListener === 'function') globalThis.addEventListener('message', onWindowMessage);
}

export function hostOrigin() {
    try { return String(globalThis.location?.origin ?? ''); } catch { return ''; }
}

// 原生视图编号在所有包之间共享（AwAUI.Media.Browser 使用同一个计数器）
function nextNativeViewId() {
    const id = ((globalThis.__awauiNativeViewSeq | 0) + 1) | 0;
    globalThis.__awauiNativeViewSeq = id;
    return id;
}

export function create(allow, backgroundCss) {
    if (typeof document === 'undefined') return 0;
    const host = document.createElement('div');
    host.setAttribute('data-awaui-webview', '');
    const hs = host.style;
    hs.overflow = 'hidden';
    hs.pointerEvents = 'auto'; // 覆盖层容器是 pointer-events:none，iframe 自己接收输入
    if (backgroundCss) hs.background = backgroundCss;

    const iframe = document.createElement('iframe');
    iframe.setAttribute('allow', allow || 'fullscreen');
    iframe.setAttribute('allowfullscreen', '');
    iframe.setAttribute('referrerpolicy', 'strict-origin-when-cross-origin');
    iframe.setAttribute('title', 'WebView');
    const fs = iframe.style;
    fs.position = 'absolute';
    fs.left = '0';
    fs.top = '0';
    fs.width = '100%';
    fs.height = '100%';
    fs.border = '0';
    fs.margin = '0';
    fs.padding = '0';
    fs.display = 'block';
    fs.background = 'transparent';
    fs.transformOrigin = '0 0';
    host.appendChild(iframe);

    const id = nextNativeViewId();
    const v = {
        id, host, iframe, started: false, everLoaded: false, sandbox: null, targetUrl: null,
        isolated: false, nonce: null, agentOk: false,
        pending: new Map(), evalSeq: 0, outbox: [],
    };
    iframe.addEventListener('load', () => onLoad(v));
    views.set(id, v);
    registry.set(id, host);
    return id;
}

function viewBySource(source) {
    if (!source) return null;
    for (const v of views.values()) {
        try { if (v.iframe.contentWindow === source) return v; } catch { }
    }
    return null;
}

function accessibleDocument(v) {
    try {
        const d = v.iframe.contentDocument;
        // 访问 location.href 也会在跨源时抛出：两者都成功才视为同源可读
        if (d && v.iframe.contentWindow && typeof v.iframe.contentWindow.location.href === 'string') return d;
    } catch { }
    return null;
}

function applySandbox(v, sandbox) {
    const f = v.iframe;
    if (sandbox == null) {
        if (f.hasAttribute('sandbox')) f.removeAttribute('sandbox');
    } else if (f.getAttribute('sandbox') !== sandbox) {
        f.setAttribute('sandbox', sandbox);
    }
    const changed = v.sandbox !== sandbox;
    v.sandbox = sandbox;
    return changed;
}

// 新文档开始：已发给旧文档的脚本不会再有结果；尚未发送的脚本与消息等新文档的代理应答后再发
function resetDocumentState(v) {
    v.agentOk = false;
    for (const [callId, p] of v.pending) {
        if (p.sent) finishEval(v, callId, RESULT_FAIL + 'The WebView navigated before the script completed.');
    }
}

export function navigate(id, url, sandbox) {
    const v = views.get(id);
    if (!v) return;
    v.started = true;
    v.targetUrl = url;
    v.isolated = false;
    v.nonce = null;
    v.outbox.length = 0;
    resetDocumentState(v);
    const sandboxChanged = applySandbox(v, sandbox);
    const f = v.iframe;
    const hadSrcdoc = f.hasAttribute('srcdoc');
    if (hadSrcdoc) f.removeAttribute('srcdoc');
    // 已加载过 URL 文档且 sandbox 未变：location.replace 不在页面的会话历史中新增记录（跨源也允许）
    if (!hadSrcdoc && !sandboxChanged && v.everLoaded) {
        try {
            f.contentWindow.location.replace(url);
            return;
        } catch { /* 回退为设置 src */ }
    }
    f.src = url;
}

export function loadHtml(id, srcdoc, sandbox, nonce, isolated) {
    const v = views.get(id);
    if (!v) return;
    v.started = true;
    v.targetUrl = 'about:srcdoc';
    v.isolated = !!isolated;
    v.nonce = nonce || null;
    v.outbox.length = 0;
    resetDocumentState(v);
    applySandbox(v, sandbox);
    v.iframe.srcdoc = srcdoc;
}

function onLoad(v) {
    if (!views.has(v.id) || !v.started) return; // 插入文档时初始 about:blank 的 load
    const doc = accessibleDocument(v);
    let href = null, title = null;
    if (doc) {
        try { href = String(v.iframe.contentWindow.location.href); } catch { href = null; }
        // 从 srcdoc 切到 URL 时移除 srcdoc 属性会先短暂加载 about:blank：忽略它，等真正的目标文档
        if (href === 'about:blank' && v.targetUrl !== 'about:blank') return;
        try { title = String(doc.title ?? ''); } catch { title = null; }
    }
    v.everLoaded = v.targetUrl !== 'about:srcdoc';
    resetDocumentState(v);
    if (v.isolated && !doc) {
        // 让本次注入的桥接代理以令牌应答；应答前不发送脚本与消息
        try { v.iframe.contentWindow.postMessage({ __awaui: 'ping' }, '*'); } catch { }
    }
    try { cb?.OnLoad(v.id, href, title, !!doc); } catch (e) { console.error(e); }
}

function onWindowMessage(e) {
    const v = viewBySource(e.source);
    if (!v) return;
    const data = e.data;
    const origin = typeof e.origin === 'string' ? e.origin : 'null';
    if (data && typeof data === 'object' && typeof data.__awaui === 'string') {
        switch (data.__awaui) {
            case 'msg':
                cb?.OnMessage(v.id, String(data.d ?? ''), origin);
                return;
            case 'title':
                if (!v.isolated || v.agentOk || accessibleDocument(v)) cb?.OnTitle(v.id, String(data.d ?? ''));
                return;
            case 'pong':
                if (v.isolated && v.nonce && data.n === v.nonce) {
                    v.agentOk = true;
                    flushIsolated(v);
                }
                return;
            case 'result': {
                const p = v.pending.get(data.id);
                if (!p || !p.sent) return;
                finishEval(v, data.id, (data.ok ? RESULT_OK : RESULT_FAIL) + String(data.d ?? (data.ok ? 'null' : '')));
                return;
            }
            default:
                return;
        }
    }
    // 不认识桥接协议的页面直接 parent.postMessage：字符串原样上交，其它可结构化克隆的值转 JSON
    let text;
    if (typeof data === 'string') {
        text = data;
    } else {
        try { text = JSON.stringify(data); } catch { return; }
        if (text === undefined) return;
    }
    cb?.OnMessage(v.id, text, origin);
}

function flushIsolated(v) {
    const w = v.iframe.contentWindow;
    if (!w) return;
    const queued = v.outbox.splice(0, v.outbox.length);
    for (const m of queued) {
        try { w.postMessage(m, '*'); } catch { }
    }
    for (const [callId, p] of v.pending) {
        if (!p.sent) sendEval(v, callId, p);
    }
}

function sendEval(v, callId, p) {
    p.sent = true;
    try {
        v.iframe.contentWindow.postMessage({ __awaui: 'eval', id: callId, s: p.script }, '*');
    } catch (x) {
        finishEval(v, callId, RESULT_FAIL + errorText(x));
    }
}

function finishEval(v, callId, encoded) {
    const p = v.pending.get(callId);
    if (!p) return;
    v.pending.delete(callId);
    clearTimeout(p.timer);
    p.resolve(encoded);
}

function errorText(x) {
    try { return String(x && x.message !== undefined ? x.message : x); } catch { return 'Script error.'; }
}

export function evaluate(id, script) {
    const v = views.get(id);
    if (!v) return Promise.resolve(RESULT_FAIL + 'The browser WebView has been disposed.');
    const doc = accessibleDocument(v);
    if (doc) {
        // 同源：在 iframe 的 realm 中间接 eval（与其它平台一样把结果转为 JSON 字符串）
        try {
            const r = v.iframe.contentWindow.eval(String(script));
            const j = r === undefined ? 'null' : JSON.stringify(r);
            return Promise.resolve(RESULT_OK + (j === undefined ? 'null' : j));
        } catch (x) {
            return Promise.resolve(RESULT_FAIL + errorText(x));
        }
    }
    if (!v.isolated) return Promise.resolve(RESULT_CROSS_ORIGIN);
    return new Promise((resolve) => {
        const callId = ++v.evalSeq;
        const p = { resolve, script: String(script), sent: false, timer: 0 };
        p.timer = setTimeout(() => finishEval(v, callId, RESULT_FAIL + 'Timed out waiting for the WebView document to respond.'), EVAL_TIMEOUT_MS);
        v.pending.set(callId, p);
        if (v.agentOk) sendEval(v, callId, p);
    });
}

export function postMessage(id, message, targetOrigin) {
    const v = views.get(id);
    if (!v) return;
    const w = v.iframe.contentWindow;
    if (v.isolated && !accessibleDocument(v)) {
        if (v.agentOk && w) {
            try { w.postMessage(String(message), '*'); } catch { }
        } else {
            v.outbox.push(String(message));
            if (v.outbox.length > MAX_OUTBOX) v.outbox.shift();
        }
        return;
    }
    if (!w) return;
    try { w.postMessage(String(message), targetOrigin || '/'); } catch { /* targetOrigin 不匹配时浏览器静默丢弃 */ }
}

export function injectScript(id, code) {
    const v = views.get(id);
    if (!v) return false;
    const doc = accessibleDocument(v);
    if (!doc) return false;
    try {
        const s = doc.createElement('script');
        s.textContent = String(code);
        (doc.head || doc.documentElement).appendChild(s);
        s.remove();
        return true;
    } catch { }
    try {
        v.iframe.contentWindow.eval(String(code)); // 文档的 CSP 禁止内联脚本时的回退
        return true;
    } catch {
        return false;
    }
}

export function stop(id) {
    const v = views.get(id);
    if (!v) return;
    try { v.iframe.contentWindow?.stop(); } catch { /* 跨源文档不允许 */ }
}

export function setZoom(id, zoom) {
    const v = views.get(id);
    if (!v) return;
    const z = Number.isFinite(zoom) && zoom > 0 ? zoom : 1;
    const fs = v.iframe.style;
    // 视觉缩放：iframe 按 1/z 放大布局尺寸再整体 scale(z)，跨源文档同样有效
    fs.width = z === 1 ? '100%' : `${100 / z}%`;
    fs.height = z === 1 ? '100%' : `${100 / z}%`;
    fs.transform = z === 1 ? '' : `scale(${z})`;
}

export function setBackground(id, css) {
    const v = views.get(id);
    if (v) v.host.style.background = css || '';
}

export function dispose(id) {
    const v = views.get(id);
    if (!v) return;
    views.delete(id);
    registry.delete(id);
    for (const callId of [...v.pending.keys()]) finishEval(v, callId, RESULT_FAIL + 'The browser WebView has been disposed.');
    v.outbox.length = 0;
    const container = v.host.parentElement;
    v.host.remove();
    // AwAUI.Browser 的裁剪容器只包含这一个元素：一并移除
    if (container && container.hasAttribute('data-awaui-native-view') && container.childElementCount === 0) container.remove();
}
