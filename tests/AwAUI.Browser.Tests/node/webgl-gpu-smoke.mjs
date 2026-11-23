// 真实 WebGL2 的冒烟测试：用无头 Chromium（SwiftShader）编译并链接着色器，跑一帧带可见四边形的命令，
// 回读像素检查默认帧缓冲的清屏色/裁剪、离屏纹理的上下方向、blitFramebuffer 拷贝。
//
// 与 webgl-smoke.mjs（记录式假上下文，验证调用序列）互补：这里验证真实的 GLSL 编译与像素结果。
// 没有可用的 Chromium 时跳过（退出码 0）。浏览器可用 --browser 指定。
//
// 用法：node tests/AwAUI.Browser.Tests/node/webgl-gpu-smoke.mjs [--browser <可执行文件>]
import { existsSync, mkdtempSync, readdirSync, readFileSync, writeFileSync, rmSync } from 'node:fs';
import { homedir, tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { startStaticServer, launchBrowser, openPage } from './cdp.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const repo = resolve(here, '../../..');
const argv = process.argv.slice(2);
const opt = (name, fallback) => { const i = argv.indexOf(name); return i >= 0 && i + 1 < argv.length ? argv[i + 1] : fallback; };

function findBrowser() {
    const explicit = opt('--browser');
    if (explicit) return explicit;
    const cache = join(homedir(), 'Library/Caches/ms-playwright');
    if (existsSync(cache)) {
        for (const d of readdirSync(cache).filter((d) => d.startsWith('chromium_headless_shell')).sort().reverse()) {
            for (const sub of ['chrome-headless-shell-mac-arm64', 'chrome-headless-shell-mac-x64', 'chrome-headless-shell-linux64']) {
                const exe = join(cache, d, sub, 'chrome-headless-shell');
                if (existsSync(exe)) return exe;
            }
        }
    }
    for (const exe of ['/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
        '/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge', '/usr/bin/chromium', '/usr/bin/google-chrome'])
        if (existsSync(exe)) return exe;
    return null;
}

// 从 C# 的原始字符串字面量取出着色器源码（多行 raw string 会去掉紧邻定界符的换行）。
function readShaders() {
    const source = readFileSync(join(repo, 'src/Rhi/AwAUI.Rhi.WebGL/WebGLShaderSources.cs'), 'utf8');
    const grab = (name) => {
        const start = source.indexOf('public const string ' + name + ' = """');
        if (start < 0) throw new Error('missing ' + name);
        const body = source.slice(source.indexOf('"""', start) + 3);
        return body.slice(0, body.indexOf('"""')).replace(/^\r?\n/, '').replace(/\r?\n$/, '');
    };
    return { vertex: grab('VertexSource'), fragment: grab('FragmentSource') };
}

const exe = findBrowser();
if (!exe) {
    console.log('# skipped: no Chromium-based browser found (pass --browser <executable>)');
    process.exit(0);
}

const shaders = readShaders();
if (!shaders.vertex.startsWith('#version 300 es') || !shaders.fragment.startsWith('#version 300 es')) {
    console.log('FAIL  shader sources are not stripped of the raw-string newline');
    process.exit(1);
}

const root = mkdtempSync(join(tmpdir(), 'awaui-webgl-gpu-'));
writeFileSync(join(root, 'awaui-webgl.js'), readFileSync(join(repo, 'src/Rhi/AwAUI.Rhi.WebGL/wwwroot/awaui-webgl.js')));
writeFileSync(join(root, 'shaders.json'), JSON.stringify(shaders));

let failures = 0;
const check = (name, ok, detail = '') => {
    console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? `  (${detail})` : ''}`);
    if (!ok) failures++;
};

const server = await startStaticServer(root);
const browser = await launchBrowser(exe, {
    extraArgs: ['--use-gl=angle', '--use-angle=swiftshader', '--enable-unsafe-swiftshader', '--ignore-gpu-blocklist', '--enable-webgl'],
});
let page;
try {
    page = await openPage(browser.httpBase);
    const logs = [];
    page.on('Runtime.consoleAPICalled', (p) => logs.push(p.args.map((a) => a.value ?? a.description).join(' ')));
    page.on('Runtime.exceptionThrown', (p) => logs.push('EXCEPTION ' + (p.exceptionDetails.exception?.description ?? p.exceptionDetails.text)));
    await page.send('Runtime.enable');
    await page.send('Page.enable');
    const version = await page.send('Browser.getVersion');
    console.log(`# browser: ${version.product}`);
    await page.send('Page.navigate', { url: server.url });

    const result = await page.eval(`(async () => {
        let heap = new Uint8Array(1);
        globalThis.getDotnetRuntime = () => ({ getAssemblyExports: async () => ({}), localHeapViewU8: () => heap });
        const glue = await import('/awaui-webgl.js');
        await glue.init();
        const shaders = await (await fetch('/shaders.json')).json();
        const canvas = document.createElement('canvas');
        canvas.width = 64; canvas.height = 64;
        document.body.appendChild(canvas);
        globalThis.__awauiCanvases = new Map([[1, canvas]]);
        const gl = canvas.getContext('webgl2', { alpha: true, premultipliedAlpha: true });
        if (!gl) return { hasContext: false };
        const out = { hasContext: true, created: glue.create(1, shaders.vertex, shaders.fragment, true, false, false), version: gl.getParameter(gl.VERSION) };
        if (out.created !== 1) return out;

        heap = new Uint8Array(1 << 16);
        const CMD = 0, DATA = 4096;
        const OUT_FB = 40000, OUT_TEX = 41000, OUT_COPY = 42000;
        const data = new Uint8Array(512);
        data.set([1, 2, 3, 4, 5, 6, 7, 8], 0);
        const I1 = 16, I2 = 208, U = 384;
        const instance = (off, x0, y0, x1, y1, r, g, b) => {
            const f = new Float32Array(data.buffer, off, 44);
            f[0] = x0; f[1] = y0; f[2] = x1; f[3] = y1;    // bounds
            f[4] = x0; f[5] = y0; f[6] = x1; f[7] = y1;    // shape (rect)
            f[16] = r; f[17] = g; f[18] = b; f[19] = 1;    // color
            // kinds = 0：shape Rect、paint Solid、blend 关闭（直接写源色）
        };
        instance(I1, 0, 0, 8, 8, 0.2, 0.4, 0.6);           // 默认帧缓冲整幅
        instance(I2, 0, 0, 8, 4, 1.0, 0.0, 0.0);           // 离屏目标上半部
        new Float32Array(data.buffer, U, 8).set([0, 0, 2 / 8, 2 / 8, 1, 1, 0, 0]);

        class Writer {
            constructor() { this.buffer = new ArrayBuffer(4096); this.view = new DataView(this.buffer); this.length = 0; }
            u8(v) { this.view.setUint8(this.length, v); this.length += 1; return this; }
            i32(v) { this.view.setInt32(this.length, v, true); this.length += 4; return this; }
            f32(v) { this.view.setFloat32(this.length, v, true); this.length += 4; return this; }
            bytes() { return new Uint8Array(this.buffer, 0, this.length); }
        }
        const w = new Writer();
        w.u8(1).i32(1).i32(4).i32(4).u8(0).u8(3).u8(1);            // RGBA8 渲染目标 4×4
        w.u8(1).i32(3).i32(8).i32(8).u8(0).u8(3).u8(1);            // RGBA8 渲染目标 8×8
        w.u8(3).i32(1).i32(0).i32(0).i32(2).i32(1).i32(0).i32(8);   // 上传两个纹素
        // 通道 1：默认帧缓冲，清屏，整幅四边形受 scissor (1,2,5,3) 裁剪
        w.u8(5).i32(0).i32(8).i32(8).u8(1).f32(0.5).f32(0.25).f32(0).f32(0.5);
        w.u8(7).u8(0).u8(1);
        w.u8(8).i32(1).i32(2).i32(5).i32(3);
        w.u8(10).u8(0).i32(77).i32(0).i32(176).i32(I1).i32(176);
        w.u8(11).u8(1).i32(U).i32(32);
        w.u8(12).i32(4).i32(1).i32(0);
        w.u8(6);
        // 通道 2：离屏纹理 3，清为透明，四边形盖住上半部
        w.u8(5).i32(3).i32(8).i32(8).u8(1).f32(0).f32(0).f32(0).f32(0);
        w.u8(7).u8(0).u8(1);
        w.u8(10).u8(0).i32(78).i32(0).i32(176).i32(I2).i32(176);
        w.u8(11).u8(1).i32(U).i32(32);
        w.u8(12).i32(4).i32(1).i32(0);
        w.u8(6);
        // blit 到纹理 1，再回读三块像素
        w.u8(4).i32(3).i32(0).i32(0).i32(4).i32(4).i32(1).i32(0).i32(0);
        w.u8(13).i32(0).i32(0).i32(0).i32(8).i32(8).i32(OUT_FB);
        w.u8(13).i32(3).i32(0).i32(0).i32(8).i32(8).i32(OUT_TEX);
        w.u8(13).i32(1).i32(0).i32(0).i32(4).i32(4).i32(OUT_COPY);
        w.u8(14);
        heap.set(w.bytes(), CMD);
        heap.set(data, DATA);

        out.status = glue.submit(1, CMD, w.length, DATA, data.length);
        out.glError = gl.getError();
        const px = (base, x, y, tw) => [...heap.slice(base + (y * tw + x) * 4, base + (y * tw + x) * 4 + 4)];
        out.fb = {
            clear: px(OUT_FB, 0, 0, 8), inside: px(OUT_FB, 1, 2, 8), insideFar: px(OUT_FB, 5, 4, 8),
            outsideX: px(OUT_FB, 0, 2, 8), outsideY: px(OUT_FB, 3, 1, 8), below: px(OUT_FB, 3, 5, 8),
        };
        out.tex = { top: px(OUT_TEX, 0, 0, 8), topMid: px(OUT_TEX, 3, 3, 8), bottom: px(OUT_TEX, 0, 4, 8), bottomLast: px(OUT_TEX, 7, 7, 8) };
        out.copied = { first: px(OUT_COPY, 0, 0, 4), last: px(OUT_COPY, 3, 3, 4) };
        out.contextLost = gl.isContextLost();
        return out;
    })()`);

    if (logs.length) console.log('# console:\n' + logs.join('\n'));
    if (!result.hasContext) {
        console.log('# skipped: this browser build has no WebGL2 context');
        process.exitCode = 0;
    } else {
        console.log(`# ${result.version}`);
        check('device created (real GLSL compiled and linked)', result.created === 1);
        check('frame submitted without GL error', result.status === 0 && result.glError === 0, `status=${result.status} err=${result.glError}`);
        const near = (p, r, g, b, a) => p && Math.abs(p[0] - r) <= 1 && Math.abs(p[1] - g) <= 1 && Math.abs(p[2] - b) <= 1 && Math.abs(p[3] - a) <= 1;
        const CLEAR = [128, 64, 0, 128], QUAD = [51, 102, 153, 255], RED = [255, 0, 0, 255], ZERO = [0, 0, 0, 0];
        check('default fb: premultiplied clear outside the scissor',
            near(result.fb?.clear, ...CLEAR) && near(result.fb?.outsideX, ...CLEAR) && near(result.fb?.below, ...CLEAR), JSON.stringify(result.fb));
        check('default fb: quad drawn inside the scissor with the right y orientation',
            near(result.fb?.inside, ...QUAD) && near(result.fb?.insideFar, ...QUAD), JSON.stringify(result.fb));
        check('default fb: scissor excludes the pixel above the rect', near(result.fb?.outsideY, ...CLEAR), JSON.stringify(result.fb?.outsideY));
        check('offscreen target: top half red, bottom half transparent (storage row 0 = top)',
            near(result.tex?.top, ...RED) && near(result.tex?.topMid, ...RED) && near(result.tex?.bottom, ...ZERO) && near(result.tex?.bottomLast, ...ZERO),
            JSON.stringify(result.tex));
        check('blitFramebuffer copy preserves the top-left pixels',
            near(result.copied?.first, ...RED) && near(result.copied?.last, ...RED), JSON.stringify(result.copied));
        check('context remains healthy', result.contextLost === false);
    }
} finally {
    try { page?.close(); } catch { }
    browser.close();
    server.close();
    rmSync(root, { recursive: true, force: true });
}
console.log(failures === 0 ? '# all real-WebGL2 checks passed' : `# ${failures} real-WebGL2 check(s) FAILED`);
process.exit(failures === 0 ? 0 : 1);
