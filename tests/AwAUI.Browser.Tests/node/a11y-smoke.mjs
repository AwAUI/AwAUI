// 影子 ARIA DOM 的独立冒烟测试：不加载 WASM，直接导入 awaui-browser.js，装上 DOM 垫片与假的 [JSExport] 回调，
// 然后像 C# 桥那样调用 a11yAttach / a11yUpdate / a11yDetach，断言影子树结构、焦点、动作回传、live region 与清理。
//
// 用法：node tests/AwAUI.Browser.Tests/node/a11y-smoke.mjs
import { pathToFileURL } from 'node:url';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { installDomShim } from './dom-shim.mjs';

const here = fileURLToPath(new URL('.', import.meta.url));
const repo = resolve(here, '../../..');
const glue = await import(pathToFileURL(join(repo, 'src/Browser/AwAUI.Browser/wwwroot/awaui-browser.js')).href);

let failures = 0;
const check = (name, ok, detail = '') => {
    console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? `  (${detail})` : ''}`);
    if (!ok) failures++;
};
const tick = () => new Promise((r) => setTimeout(r, 0));

const shim = installDomShim({ dpr: 2 });
const { document, canvas } = shim;

const actions = [];
const focuses = [];
const keys = [];
const callbacks = {
    OnA11yAction(handle, nodeId, kind, value) { actions.push({ handle, nodeId, kind, value }); },
    OnA11yFocus(handle, nodeId) { focuses.push({ handle, nodeId }); },
    OnKey(handle, down, code, key, keyCode) { keys.push({ handle, down, code, key, keyCode }); return true; },
    OnActivation() { }, OnLifecycle() { }, OnFullscreen() { },
};
let lifetime = new AbortController();
globalThis.getDotnetRuntime = () => ({
    awauiLifetime: lifetime.signal,
    getAssemblyExports: async () => ({ AwAUI: { Browser: { Interop: { BrowserCallbacks: callbacks } } } }),
});
await glue.init();

const attached = glue.attachCanvas(1, 'view', false, 0);
check('canvas attached', Array.isArray(attached) && attached.length >= 7, JSON.stringify(attached));
check('a11y attach', glue.a11yAttach(1) === true);

const container = document.body.children.find((el) => el.getAttribute('data-awaui-a11y') === '1');
check('container exists', !!container);
check('container hidden with opacity, not display/visibility/aria-hidden',
    container.style.position === 'absolute' && container.style.opacity === '0' &&
    container.style.pointerEvents === 'none' && container.style.display === undefined &&
    container.style.visibility === undefined && container.getAttribute('aria-hidden') === null,
    `${container.style.position} opacity=${container.style.opacity}`);

const find = (root, id) => {
    if (!root) return null;
    if (root.getAttribute && root.getAttribute('data-awaui-id') === id) return root;
    for (const child of root.children || []) {
        const hit = find(child, id);
        if (hit) return hit;
    }
    return null;
};

const model = (liveName) => ({
    v: 1, sv: 1, r: 'root',
    n: [
        { i: 'root', r: 'application', b: [0, 0, 640, 440], c: ['btn', 'txt', 'slider', 'live'] },
        { i: 'btn', r: 'button', nm: '关闭', st: ['focused'], a: [0, 1, 2], b: [10, 20, 80, 30] },
        { i: 'txt', r: 'textbox', nm: '搜索', v: 'abc', a: [1, 3], b: [10, 60, 120, 24] },
        { i: 'slider', r: 'slider', nm: '音量', v: '5', a: [1, 4, 5], b: [10, 90, 120, 20] },
        { i: 'live', r: 'status', nm: liveName, lv: 1, b: [10, 120, 120, 20] },
    ],
});

check('a11y update', glue.a11yUpdate(1, JSON.stringify(model('已保存'))) === true);

const rootEl = find(container, 'root');
const btn = find(container, 'btn');
const txt = find(container, 'txt');
const slider = find(container, 'slider');
const live = find(container, 'live');
check('nodes created and linked', !!rootEl && !!btn && !!txt && !!slider && !!live && rootEl.children.length === 4,
    `root children=${rootEl?.children.length}`);
check('root role mapped to application', rootEl.getAttribute('role') === 'application');
check('button name and roving tabindex', btn.getAttribute('role') === 'button' && btn.textContent === '关闭' && btn.getAttribute('tabindex') === '0');
check('non-focused focusable proxies keep tabindex=-1', txt.getAttribute('tabindex') === '-1' && slider.getAttribute('tabindex') === '-1');
const proxyTextarea = document.querySelector('textarea');
check('IME proxy textarea is not aria-hidden and tracks active descendant',
    !!proxyTextarea && proxyTextarea.getAttribute('aria-hidden') === null &&
    proxyTextarea.getAttribute('aria-activedescendant') === btn.getAttribute('id') &&
    proxyTextarea.getAttribute('aria-label') === '关闭',
    `aria-hidden=${proxyTextarea?.getAttribute('aria-hidden')} ad=${proxyTextarea?.getAttribute('aria-activedescendant')} label=${proxyTextarea?.getAttribute('aria-label')}`);
check('bounds applied', btn.style.left === '10px' && btn.style.top === '20px' && btn.style.width === '80px' && btn.style.height === '30px',
    `${btn.style.left},${btn.style.top} ${btn.style.width}x${btn.style.height}`);
check('textbox is editable and shows value',
    txt.getAttribute('contenteditable') === 'true' && txt.textContent === 'abc' && txt.getAttribute('aria-label') === '搜索');
check('slider value exposed', slider.getAttribute('aria-valuetext') === '5' && slider.getAttribute('aria-valuenow') === '5');
check('live region role / aria-live', live.getAttribute('role') === 'status' && live.getAttribute('aria-live') === 'polite' &&
    live.getAttribute('aria-atomic') === 'true' && live.textContent === '已保存', live.getAttribute('role'));

// Scroll must keep focus, editable text and action targets intact. A rejected
// patch cannot move an earlier node, and a full model may restore old bounds.
const move = (...bounds) => glue.a11yUpdate(1, JSON.stringify({ v: 1, bounds }));
const moved = ['btn', [12, -2.25, 80, 30]];
check('unknown bounds target rejects patch atomically',
    !move(moved, ['unknown', [1, 2, 3, 4]]) && btn.style.top === '20px');
check('invalid coordinates rejected', !move(['btn', ['junk', 2, 3, 4]]) && !move(['btn', [1]]));
check('bounds-only update preserves nodes and focus',
    move(moved, ['txt', [10, 30, 120, 24]]) && btn.style.top === '-2.25px' &&
    btn.style.left === '12px' && btn.getAttribute('tabindex') === '0' &&
    txt.style.top === '30px' && txt.textContent === 'abc' && find(container, 'btn') === btn);
check('full model restores bounds after partial update',
    glue.a11yUpdate(1, JSON.stringify(model('已保存'))) && btn.style.top === '20px' && txt.style.top === '60px');

const edit = (edits, moves = []) => glue.a11yUpdate(1, JSON.stringify({ v: 1, edits, moves }));
const rename = ['btn', '关闭 (2)', '关闭对话框', null, true];
check('unknown node or malformed edit cannot commit part of a patch',
    !edit([rename, ['missing', null, null, null, false]], [moved]) &&
    !edit([rename, ['txt', 'X', '', {}, false]], [moved]) &&
    !edit([rename], [['txt', [1, 2, 'bad', 4]]]) &&
    !edit([['btn', 'test', null, null, 1]]) &&
    btn.style.top === '20px' && btn.textContent === '关闭');
check('local edit preserves focus, updates descriptions, selection, editable value and IME proxy',
    edit([rename, ['txt', '搜索', null, 'new', false], ['slider', '音量', null, '8', false]], [moved]) &&
    btn.style.top === '-2.25px' && btn.getAttribute('aria-selected') === 'true' &&
    btn.getAttribute('aria-description') === '关闭对话框' && btn.getAttribute('tabindex') === '0' &&
    btn.textContent === '关闭 (2)' && proxyTextarea.getAttribute('aria-label') === '关闭 (2)' &&
    txt.textContent === 'new' && txt.getAttribute('tabindex') === '-1' && slider.getAttribute('aria-valuenow') === '8');
check('clear local values and selection',
    edit([['txt', null, null, null, false], ['btn', null, null, null, false]]) &&
    txt.textContent === '' && btn.getAttribute('aria-selected') === null && btn.getAttribute('aria-description') === null);
check('later full update restores text and coordinates without remounting',
    glue.a11yUpdate(1, JSON.stringify(model('已保存'))) && btn.style.top === '20px' &&
    btn.textContent === '关闭' && txt.textContent === 'abc' && slider.getAttribute('aria-valuenow') === '5' &&
    proxyTextarea.getAttribute('aria-label') === '关闭' && find(container, 'btn') === btn);

// 点击 → Invoke
actions.length = 0;
btn.fire('click');
check('click invokes', actions.length === 1 && actions[0].nodeId === 'btn' && actions[0].kind === 0, JSON.stringify(actions));

// 键盘 → Increment / Invoke
actions.length = 0;
slider.fire('keydown', { key: 'ArrowUp' });
check('ArrowUp increments', actions.length === 1 && actions[0].nodeId === 'slider' && actions[0].kind === 4, JSON.stringify(actions));

// contenteditable 输入 → SetValue
actions.length = 0;
txt.textContent = 'xyz';
txt.fire('input');
check('contenteditable input sets value', actions.length === 1 && actions[0].nodeId === 'txt' && actions[0].kind === 3 &&
    actions[0].value === 'xyz', JSON.stringify(actions));

// 没有声明动作的节点不产生动作
actions.length = 0;
rootEl.fire('click');
check('node without actions is ignored', actions.length === 0);

// DOM 焦点 → C# Focus
btn.focus();
check('DOM focus reports node', focuses.length === 1 && focuses[0].nodeId === 'btn' && document.activeElement === btn, JSON.stringify(focuses));
check('aria-activedescendant points at focused node', container.getAttribute('aria-activedescendant') === btn.getAttribute('id'),
    container.getAttribute('aria-activedescendant'));

// live region：文本变化先清空再写
check('live update', glue.a11yUpdate(1, JSON.stringify(model('已更新'))) === true);
check('live text cleared before rewrite', live.textContent === '', `"${live.textContent}"`);
await tick();
check('live text rewritten', live.textContent === '已更新', `"${live.textContent}"`);
actions.length = 0;
check('patch queues a live announcement and preserves DOM focus',
    edit([rename, ['live', '两项已保存', null, null, false]]) && live.textContent === '' &&
    document.activeElement === btn && focuses.length === 1 &&
    container.getAttribute('aria-activedescendant') === btn.getAttribute('id'));
btn.fire('click');
live.fire('click');
check('patch keeps the original action mapping',
    actions.length === 1 && actions[0].nodeId === 'btn' && actions[0].kind === 0);
await tick();
check('live patch is announced', live.textContent === '两项已保存');

// Tab 在影子树代理上转发给框架 OnKey 并 preventDefault
keys.length = 0;
const tabEvent = btn.fire('keydown', { key: 'Tab', code: 'Tab' });
check('Tab on proxy forwards to OnKey and prevents default',
    keys.length === 1 && keys[0].key === 'Tab' && tabEvent.defaultPrevented,
    JSON.stringify(keys));

// 无聚焦节点时第一个可聚焦代理获得 roving tabindex="0"
const unfocusedModel = model('已保存');
unfocusedModel.n[1].st = [];
check('unfocused update', glue.a11yUpdate(1, JSON.stringify(unfocusedModel)) === true);
check('first focusable proxy receives tabindex=0 when nothing is focused',
    btn.getAttribute('tabindex') === '0' && txt.getAttribute('tabindex') === '-1');

// 密码框代理：不设 contenteditable（避免掩码圆点经 input 回写覆盖真密码），但仍可 roving 聚焦并标 aria-roledescription=password
const pwdModel = {
    v: 1, sv: 3, r: 'root',
    n: [
        { i: 'root', r: 'application', b: [0, 0, 640, 440], c: ['pwd'] },
        { i: 'pwd', r: 'textbox', nm: '密码', v: '••••••', st: ['password'], a: [1, 3], b: [10, 20, 120, 24] },
    ],
};
check('password model update', glue.a11yUpdate(1, JSON.stringify(pwdModel)) === true);
const pwdEl = find(container, 'pwd');
const masked = pwdEl.textContent;
check('password text patch is rejected before applying any movement',
    !edit([['pwd', '密码', null, 'changed', false]], [['pwd', [30, 40, 120, 24]]]) &&
    pwdEl.style.top === '20px' && pwdEl.textContent === masked && pwdEl.getAttribute('aria-label') === '密码');
actions.length = 0;
pwdEl.textContent = '••••••a';
pwdEl.fire('input');
check('password proxy is not contenteditable, has roledescription, keeps roving tabindex, and ignores input',
    pwdEl.getAttribute('contenteditable') === null &&
    pwdEl.getAttribute('aria-roledescription') === 'password' &&
    pwdEl.getAttribute('tabindex') === '0' &&
    actions.length === 0,
    `ce=${pwdEl.getAttribute('contenteditable')} rd=${pwdEl.getAttribute('aria-roledescription')} ti=${pwdEl.getAttribute('tabindex')} actions=${actions.length}`);

// 恢复常规模型验证元素复用
check('restore standard model', glue.a11yUpdate(1, JSON.stringify(model('已更新'))) === true);
const btn2 = find(container, 'btn');
check('node element reused across updates', glue.a11yUpdate(1, JSON.stringify(model('已更新'))) === true && find(container, 'btn') === btn2);

// 移除节点
const smaller = { v: 1, sv: 2, r: 'root', n: [{ i: 'root', r: 'application', b: [0, 0, 640, 440], c: [] }] };
check('a11y update removes stale nodes', glue.a11yUpdate(1, JSON.stringify(smaller)) === true && find(container, 'btn') === null && rootEl.children.length === 0);

// 非法模型
check('invalid json rejected', glue.a11yUpdate(1, '{not json') === false);
check('unknown format version rejected', glue.a11yUpdate(1, JSON.stringify({ v: 99, n: [] })) === false);

// 清理
glue.a11yDetach(1);
check('detach removes container and listeners',
    document.body.children.indexOf(container) < 0 && document.body.children.every((el) => el.getAttribute('data-awaui-a11y') !== '1'));

// 环境变量关闭
try {
    process.env.AWAUI_BROWSER_A11Y = '0';
    check('AWAUI_BROWSER_A11Y=0 disables attach', glue.a11yAttach(1) === false);
} finally {
    delete process.env.AWAUI_BROWSER_A11Y;
}
check('a11y re-enabled after environment reset', glue.a11yAttach(1) === true);
glue.a11yDetach(1);

// 窗口 detach 顺带清理影子树
check('second attach', glue.a11yAttach(1) === true);
const container2 = document.body.children.find((el) => el.getAttribute('data-awaui-a11y') === '1');
check('attach recreated container', !!container2);
glue.detach(1, false);
check('window detach removes shadow tree', document.body.children.indexOf(container2) < 0);

let events = 0;
callbacks.OnFullscreen = () => events++;
const locations = [];
callbacks.OnHistoryLocationChanged = path => locations.push(path);
globalThis.window = new EventTarget();
window.location = { pathname: '/arc', search: '?dark=1', hash: '#usage' };
for (let i = 0; i < 3; i++) {
    if (i) {
        lifetime = new AbortController();
        await glue.init();
    }
    glue.attachCanvas(1, canvas.id, false, 0);
    glue.a11yAttach(1);
    document.fire('fullscreenchange');
    check('one listener per runtime', events === i + 1);
    glue.historyInit();
    glue.historyInit();
    window.dispatchEvent(new Event('popstate'));
    check('history uses the current runtime once', locations.length === i + 1 && locations[i] === '/arc?dark=1#usage');
    glue.scheduleDrain();
    lifetime.abort();
    window.dispatchEvent(new Event('hashchange'));
    check('no callbacks after shutdown', locations.length === i + 1);
    await tick();
    check('shutdown releases windows, inputs and ARIA nodes',
        !globalThis.__awauiCanvases.has(1) && !document.querySelector('textarea') &&
        document.body.children.every(el => el.getAttribute('data-awaui-a11y') == null));
    glue.shutdown(); // idempotent
}
delete globalThis.window;

console.log(failures === 0 ? '# all a11y checks passed' : `# ${failures} a11y check(s) FAILED`);
process.exit(failures === 0 ? 0 : 1);
