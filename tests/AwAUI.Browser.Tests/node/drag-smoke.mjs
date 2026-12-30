// HTML5 拖放目标的独立冒烟测试：不加载 WASM，直接导入 awaui-browser.js，装上 DOM 垫片与假的 [JSExport] 回调，
// 然后像 C# 的 OnDrag 那样断言 dragenter / dragover / dragleave / drop 的接线：
//   - 进入 / 悬停只送格式（types），不读内容；preventDefault 与 dataTransfer.dropEffect 跟随回调返回值
//   - 离开调用 OnDragLeave 且不阻止默认行为
//   - 放下时送 text/plain、text/html、text/uri-list、自定义 MIME，并把 File 注册进浏览器文件表（可回读大小）
//
// 用法：node tests/AwAUI.Browser.Tests/node/drag-smoke.mjs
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

const shim = installDomShim({ dpr: 2 });
const { canvas } = shim;

const calls = [];
let nextEffect = 'copy';
const callbacks = {
    OnPaste(handle, text, files) { calls.push({ handle, text, files }); },
    OnDrag(handle, kind, x, y, effectAllowed, modifiers, formats, text, html, uris, custom, files) {
        calls.push({ handle, kind, x, y, effectAllowed, modifiers, formats, text, html, uris, custom, files });
        return kind === 2 ? 'none' : nextEffect;
    },
    OnActivation() { }, OnLifecycle() { }, OnFullscreen() { },
};
globalThis.getDotnetRuntime = () => ({
    getAssemblyExports: async () => ({ AwAUI: { Browser: { Interop: { BrowserCallbacks: callbacks } } } }),
});
await glue.init();

const attached = glue.attachCanvas(1, 'view', false, 0);
check('canvas attached', Array.isArray(attached) && attached.length >= 7, JSON.stringify(attached));

const eventInit = (dataTransfer, extra = {}) => ({
    dataTransfer,
    clientX: canvas.rect.left + 30,
    clientY: canvas.rect.top + 40,
    shiftKey: false, ctrlKey: false, altKey: false, metaKey: false,
    ...extra,
});

const values = {
    'text/plain': 'hello',
    'text/html': '<b>hi</b>',
    'text/uri-list': 'https://example.com/a',
    'application/x-awaui': '{"a":1}',
};
const makeDataTransfer = (overrides = {}) => ({
    types: ['text/plain', 'text/html', 'text/uri-list', 'application/x-awaui', 'Files'],
    effectAllowed: 'copyMove',
    dropEffect: 'none',
    getData(type) { return values[type] ?? ''; },
    files: [{ name: 'a.txt', size: 3, type: 'text/plain' }],
    ...overrides,
});

// 进入：只送格式，不读内容
calls.length = 0;
nextEffect = 'copy';
let dt = makeDataTransfer();
const enter = canvas.fire('dragenter', eventInit(dt));
let call = calls[0];
check('dragenter forwarded with logical position', calls.length === 1 && call.kind === 0 && call.x === 30 && call.y === 40,
    call ? `kind=${call.kind} x=${call.x} y=${call.y}` : 'no call');
check('dragenter carries formats only', call.text === '' && call.html === '' && call.uris === '' && call.files === '' &&
    call.formats.split('\u001f').indexOf('Files') >= 0 && call.formats.split('\u001f').indexOf('text/plain') >= 0,
    `formats=${call.formats}`);
check('dragenter effectAllowed + modifiers', call.effectAllowed === 'copyMove' && call.modifiers === 0);
check('accepted dragenter prevents default and sets dropEffect', enter.defaultPrevented && dt.dropEffect === 'copy',
    `prevented=${enter.defaultPrevented} dropEffect=${dt.dropEffect}`);

// 悬停：效果跟随回调（Move）
calls.length = 0;
nextEffect = 'move';
dt = makeDataTransfer();
const over = canvas.fire('dragover', eventInit(dt, { ctrlKey: true }));
check('dragover sets dropEffect from the selected effect', over.defaultPrevented && dt.dropEffect === 'move', dt.dropEffect);
check('dragover reports modifiers', calls[0].modifiers === 2 && calls[0].effectAllowed === 'copyMove', `mods=${calls[0].modifiers}`);

// 拒绝：不 preventDefault（让浏览器执行自己的默认动作）
calls.length = 0;
nextEffect = 'none';
dt = makeDataTransfer();
const rejected = canvas.fire('dragenter', eventInit(dt));
check('rejected drag does not prevent default', !rejected.defaultPrevented && calls.length === 1);

// 离开
calls.length = 0;
const leave = canvas.fire('dragleave', {});
check('dragleave reports leave and does not prevent default',
    calls.length === 1 && calls[0].kind === 2 && !leave.defaultPrevented, `calls=${calls.length}`);

// 放下：完整数据 + 文件注册
calls.length = 0;
nextEffect = 'copy';
dt = makeDataTransfer();
const drop = canvas.fire('drop', eventInit(dt));
call = calls[0];
check('drop carries text, html and uri-list', call.kind === 3 && call.text === 'hello' && call.html === '<b>hi</b>' &&
    call.uris === 'https://example.com/a', `text=${call.text} html=${call.html} uris=${call.uris}`);
check('drop includes custom MIME (encoded), excludes known formats',
    call.custom.indexOf(encodeURIComponent('application/x-awaui') + '\u001f' + encodeURIComponent('{"a":1}')) >= 0 &&
    call.custom.indexOf('text/plain') < 0, call.custom);
check('accepted drop prevents default and sets dropEffect', drop.defaultPrevented && dt.dropEffect === 'copy');

const fileFields = call.files.split('\n')[0].split('\u001f');
const fileHandle = Number(fileFields[0]);
check('dropped file is encoded', call.files.length > 0 && fileHandle > 0 &&
    decodeURIComponent(fileFields[1]) === 'a.txt' && fileFields[2] === '3', call.files);
check('dropped file registered in the browser file table', await glue.storageFileSize(fileHandle) === 3,
    String(await glue.storageFileSize(fileHandle)));

// Directory handles survive the event. Enumerate every batch only on explicit access.
calls.length = 0;
let batches = 0, reads = 0;
const folder = { name: 'Images', isDirectory: true, createReader() {
    const groups = [
        [{ name: 'first.png', isFile: true, file(ok) { reads++; ok({ size: 42 }); } }],
        [{ name: 'more', isDirectory: true }], [],
    ];
    return { readEntries(ok) { ok(groups[batches++]); } };
} };
dt = makeDataTransfer({
    items: [{ kind: 'string' }, { kind: 'file', getAsFile: () => ({ name: 'doc.pdf', size: 20 }) },
        { kind: 'file', webkitGetAsEntry: () => folder }],
});
canvas.fire('drop', eventInit(dt));
const entries = calls[0].files.split('\n').map(s => s.split('\u001f'));
check('drop retains the file and directory separately', entries.length === 2 && entries[0][1] === 'doc.pdf' &&
    entries[1][1] === 'Images' && entries[1][4] === 'directory' && batches === 0);
const children = (await glue.storageFolderChildren(+entries[1][0])).split('\n').map(s => s.split('\u001f'));
check('directories are read in batches without opening files', children.length === 2 && batches === 3 &&
    children[1][4] === 'directory' && reads === 0);
check('a nested file can be read after drop', await glue.storageFileSize(+children[0][0]) === 42 && reads === 1);

// 放下被拒绝时也不 preventDefault
calls.length = 0;
nextEffect = 'none';
dt = makeDataTransfer();
const rejectedDrop = canvas.fire('drop', eventInit(dt));
check('rejected drop does not prevent default', !rejectedDrop.defaultPrevented && calls.length === 1);

// Paste is a separate DOM event. No navigator.clipboard permission is needed.
const input = shim.document.querySelector('textarea');
calls.length = 0;
const paste = input.fire('paste', { clipboardData: makeDataTransfer({
    getData: () => '',
    files: [{ name: '截图.png', type: 'image/png', size: 127 }, { name: 'b.txt', size: 8 }],
}) });
const pasted = calls[0].files.split('\n').map(line => line.split('\u001f'));
check('image-only paste reaches the window without a text payload',
    paste.defaultPrevented && calls.length === 1 && calls[0].text === '' && pasted.length === 2 &&
    decodeURIComponent(pasted[0][1]) === '截图.png' && await glue.storageFileSize(+pasted[0][0]) === 127 &&
    await glue.storageFileSize(+pasted[1][0]) === 8);
input.fire('paste', { clipboardData: makeDataTransfer({ files: [] }) });
check('text paste delivered once', calls.length === 2 && calls[1].text === 'hello' && !calls[1].files);
input.fire('paste', { clipboardData: null });
check('missing clipboard payload ignored', calls.length === 2);

// detach 后监听器随 AbortSignal 移除：再派发不会回调
glue.detach(1, false);
calls.length = 0;
canvas.fire('dragover', eventInit(makeDataTransfer()));
check('detach removes drag listeners', calls.length === 0);

console.log(failures === 0 ? '# all drag checks passed' : `# ${failures} drag check(s) FAILED`);
process.exit(failures === 0 ? 0 : 1);
