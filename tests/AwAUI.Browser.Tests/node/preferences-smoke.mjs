// 系统偏好 / 平台设置 / 透明 canvas 的独立冒烟测试：不加载 WASM，直接导入 awaui-browser.js。
//   - preferencesInit：prefers-color-scheme / prefers-reduced-motion 初值与 change 监听
//   - platformSettingsInit / platformSettingsRead：forced-colors / prefers-contrast 与 CSS AccentColor
//   - attachCanvas 的 transparent 参数决定 2D 上下文的 alpha（WindowOptions.TransparentBackground）
//
// 用法：node tests/AwAUI.Browser.Tests/node/preferences-smoke.mjs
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
const { document } = shim;
const preferences = [];
let settingsChanges = 0;
const callbacks = {
    OnPreference(kind, value) { preferences.push({ kind, value }); },
    OnPlatformSettingsChanged() { settingsChanges++; },
    OnDrag() { return 'none'; },
    OnActivation() { }, OnLifecycle() { }, OnFullscreen() { },
};
globalThis.getDotnetRuntime = () => ({
    getAssemblyExports: async () => ({ AwAUI: { Browser: { Interop: { BrowserCallbacks: callbacks } } } }),
});

// CSS 系统色与 matchMedia 的浏览器行为用最小桩模拟（真实浏览器里由 CSSOM 提供）
globalThis.CSS = { supports: () => true };
globalThis.getComputedStyle = () => ({ color: 'rgb(0, 122, 255)' });

await glue.init();

// ---------------------------------------------------------------- 外观 / 减少动效
const initial = glue.preferencesInit();
check('preferencesInit returns dark and reduced flags', Array.isArray(initial) && initial.length === 2,
    JSON.stringify(initial));
check('matchMedia matches -> both true', initial[0] === 1 && initial[1] === 1, JSON.stringify(initial));

const dark = shim.mediaQueries.find((mq) => mq.media === '(prefers-color-scheme: dark)');
const reduced = shim.mediaQueries.find((mq) => mq.media === '(prefers-reduced-motion: reduce)');
check('preference queries registered', !!dark && !!reduced && dark.listenerCount('change') === 1 &&
    reduced.listenerCount('change') === 1);

dark.matches = false;
dark.fire('change');
reduced.matches = false;
reduced.fire('change');
check('appearance change reported', preferences.length === 2 && preferences[0].kind === 0 && preferences[0].value === false,
    JSON.stringify(preferences));
check('reduced motion change reported', preferences[1].kind === 1 && preferences[1].value === false, JSON.stringify(preferences));

// 再次 init 不重复登记监听
glue.preferencesInit();
check('preferencesInit is idempotent', dark.listenerCount('change') === 1 && reduced.listenerCount('change') === 1);

// ---------------------------------------------------------------- 平台设置
const encoded = glue.platformSettingsInit();
check('platformSettingsInit encodes high contrast, support and CSS color',
    encoded === '1|1|rgb(0, 122, 255)|1|1', encoded);
check('platformSettingsRead re-reads without adding listeners', glue.platformSettingsRead() === encoded);

const forced = shim.mediaQueries.find((mq) => mq.media === '(forced-colors: active)');
const contrast = shim.mediaQueries.find((mq) => mq.media === '(prefers-contrast: more)');
const pointer = shim.mediaQueries.find((mq) => mq.media === '(pointer: coarse)');
const anyPointer = shim.mediaQueries.find((mq) => mq.media === '(any-pointer: coarse)');
check('settings queries registered', !!forced && !!contrast && !!pointer && !!anyPointer &&
    forced.listenerCount('change') === 1 && contrast.listenerCount('change') === 1 &&
    pointer.listenerCount('change') === 1 && anyPointer.listenerCount('change') === 1);

forced.matches = false;
contrast.matches = false;
forced.fire('change');
check('settings change reported to C#', settingsChanges === 1, String(settingsChanges));
check('settings read reflects the change', glue.platformSettingsRead() === '0|1|rgb(0, 122, 255)|1|1',
    glue.platformSettingsRead());

// 浏览器不支持 CSS 系统色 / getComputedStyle 时安全降级为不支持（不抛异常）
const savedSupports = globalThis.CSS;
const savedComputed = globalThis.getComputedStyle;
try {
    globalThis.CSS = { supports: () => false };
    check('unsupported AccentColor degrades safely', glue.platformSettingsRead() === '0|0||1|1', glue.platformSettingsRead());
} finally {
    globalThis.CSS = savedSupports;
    globalThis.getComputedStyle = savedComputed;
}

// ---------------------------------------------------------------- 透明背景
const opaque = document.register('opaque', document.createElement('canvas'));
opaque.rect = { left: 0, top: 0, width: 100, height: 50 };
const opaqueResult = glue.attachCanvas(2, 'opaque', false, 0);
check('opaque canvas reports no alpha', opaqueResult[5] === 0, JSON.stringify(opaqueResult));

const transparent = document.register('transparent', document.createElement('canvas'));
transparent.rect = { left: 0, top: 0, width: 100, height: 50 };
const transparentResult = glue.attachCanvas(3, 'transparent', true, 0);
check('transparent canvas requests an alpha context', transparentResult[5] === 1, JSON.stringify(transparentResult));
check('2D context created with alpha: true', transparent.getContext('2d').options.alpha === true);

console.log(failures === 0 ? '# all preference checks passed' : `# ${failures} preference check(s) FAILED`);
process.exit(failures === 0 ? 0 : 1);
