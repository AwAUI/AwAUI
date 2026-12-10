// WebGL2 解释器的独立冒烟测试：不加载 WASM，导入 awaui-webgl.js，装上记录式假 WebGL2 上下文与假运算时，
// 手工编码一帧小命令缓冲（格式与 C# Encoder/WebGLOpcode.cs 相同），断言解释出的 GL 调用序列与回读的 y 翻转。
//
// 用法：node tests/AwAUI.Browser.Tests/node/webgl-smoke.mjs
import { pathToFileURL } from 'node:url';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = fileURLToPath(new URL('.', import.meta.url));
const repo = resolve(here, '../../..');
const glue = await import(pathToFileURL(join(repo, 'src/Rhi/AwAUI.Rhi.WebGL/wwwroot/awaui-webgl.js')).href);

let failures = 0;
const check = (name, ok, detail = '') => {
    console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? `  (${detail})` : ''}`);
    if (!ok) failures++;
};

// ------------------------------------------------------------------ 假 WebGL2 上下文

const calls = [];
const record = (name) => (...args) => { calls.push({ name, args }); };
const last = (name) => [...calls].reverse().find((c) => c.name === name);
const all = (name) => calls.filter((c) => c.name === name);

const C = {
    DEPTH_TEST: 1, CULL_FACE: 2, SCISSOR_TEST: 3, BLEND: 4, TEXTURE_2D: 5, TEXTURE_MIN_FILTER: 6,
    TEXTURE_MAG_FILTER: 7, TEXTURE_WRAP_S: 8, TEXTURE_WRAP_T: 9, CLAMP_TO_EDGE: 10, NEAREST: 11,
    LINEAR: 12, R8: 13, RGBA8: 14, RGBA32F: 15, COLOR_ATTACHMENT0: 16, FRAMEBUFFER_COMPLETE: 17,
    FRAMEBUFFER: 18, READ_FRAMEBUFFER: 19, DRAW_FRAMEBUFFER: 20, ARRAY_BUFFER: 21, FLOAT: 22,
    UNSIGNED_INT: 23, UNSIGNED_BYTE: 24, RED: 25, RGBA: 26, STATIC_DRAW: 27, DYNAMIC_DRAW: 38, TRIANGLE_STRIP: 28,
    FUNC_ADD: 29, ONE: 30, ONE_MINUS_SRC_ALPHA: 31, COLOR_BUFFER_BIT: 32, NO_ERROR: 0,
    MAX_TEXTURE_SIZE: 33, VERTEX_SHADER: 34, FRAGMENT_SHADER: 35, COMPILE_STATUS: 36, LINK_STATUS: 37,
    TEXTURE0: 100, TEXTURE4: 104, TEXTURE5: 105,
};

let fakeError = 0;
const gl = {
    ...C,
    isContextLost: () => false,
    getError: () => { const e = fakeError; fakeError = 0; return e; },
    getParameter: (p) => p === C.MAX_TEXTURE_SIZE ? 4096 : 0,
    createTexture: () => ({ kind: 'tex' }),
    deleteTexture: record('deleteTexture'),
    bindTexture: record('bindTexture'),
    texParameteri: record('texParameteri'),
    texStorage2D: record('texStorage2D'),
    texSubImage2D: record('texSubImage2D'),
    texImage2D: record('texImage2D'),
    createFramebuffer: () => ({ kind: 'fbo' }),
    deleteFramebuffer: record('deleteFramebuffer'),
    bindFramebuffer: record('bindFramebuffer'),
    framebufferTexture2D: record('framebufferTexture2D'),
    checkFramebufferStatus: () => C.FRAMEBUFFER_COMPLETE,
    createBuffer: () => ({ kind: 'buf' }),
    deleteBuffer: record('deleteBuffer'),
    bindBuffer: record('bindBuffer'),
    bufferData: record('bufferData'),
    bufferSubData: record('bufferSubData'),
    enableVertexAttribArray: record('enableVertexAttribArray'),
    vertexAttribPointer: record('vertexAttribPointer'),
    vertexAttribIPointer: record('vertexAttribIPointer'),
    vertexAttribDivisor: record('vertexAttribDivisor'),
    drawArraysInstanced: record('drawArraysInstanced'),
    viewport: record('viewport'),
    scissor: record('scissor'),
    enable: record('enable'),
    disable: record('disable'),
    clearColor: record('clearColor'),
    clear: record('clear'),
    colorMask: record('colorMask'),
    invalidateFramebuffer: record('invalidateFramebuffer'),
    blendEquation: record('blendEquation'),
    blendFuncSeparate: record('blendFuncSeparate'),
    useProgram: record('useProgram'),
    uniform1i: record('uniform1i'),
    uniform1f: record('uniform1f'),
    uniform2f: record('uniform2f'),
    uniform4f: record('uniform4f'),
    activeTexture: record('activeTexture'),
    pixelStorei: record('pixelStorei'),
    copyTexSubImage2D: record('copyTexSubImage2D'),
    blitFramebuffer: record('blitFramebuffer'),
    readPixels: (x, y, w, h, format, type, pixels) => {
        record('readPixels')(x, y, w, h, format, type);
        for (let i = 0; i < pixels.length; i++) pixels[i] = (i + 1) & 0xff;
    },
    flush: record('flush'),
    createShader: () => { record('createShader')(); return { kind: 'shader' }; },
    deleteShader: record('deleteShader'),
    shaderSource: record('shaderSource'),
    compileShader: record('compileShader'),
    getShaderParameter: () => true,
    getShaderInfoLog: () => '',
    createProgram: () => { record('createProgram')(); return { kind: 'program' }; },
    deleteProgram: record('deleteProgram'),
    attachShader: record('attachShader'),
    linkProgram: record('linkProgram'),
    getProgramParameter: () => true,
    getProgramInfoLog: () => '',
    getUniformLocation: (program, name) => ({ kind: 'uniform', name }),
    createVertexArray: () => ({ kind: 'vao' }),
    deleteVertexArray: record('deleteVertexArray'),
    bindVertexArray: record('bindVertexArray'),
};

const canvasListeners = new Map();
const canvas = {
    width: 0,
    height: 0,
    getContext: (type) => (type === 'webgl2' ? gl : null),
    addEventListener: (name, fn) => canvasListeners.set(name, fn),
    removeEventListener: (name) => canvasListeners.delete(name),
};
globalThis.__awauiCanvases = new Map([[1, canvas]]);

// ------------------------------------------------------------------ 假运行时 / 堆

const HEAP_SIZE = 1 << 16;
const heap = new Uint8Array(HEAP_SIZE);
let runtimeHeapView = heap;
const callbacks = { lost: 0, restored: 0 };
globalThis.getDotnetRuntime = () => ({
    getAssemblyExports: async () => ({
        AwAUI: { Rhi: { WebGL: { Interop: { WebGLCallbacks: {
            OnContextLost: () => { callbacks.lost++; },
            OnContextRestored: () => { callbacks.restored++; },
        } } } } },
    }),
    localHeapViewU8: () => runtimeHeapView,
});

await glue.init();
check('create returns 1', glue.create(1, 'void main(){}', 'void main(){}', true, false, false) === 1);
check('shader sources compiled and program linked', all('createProgram').length === 1 && all('linkProgram').length === 1);
check('max texture size', glue.maxTextureSize(1) === 4096);

// ------------------------------------------------------------------ 编码一帧小命令

class Writer {
    constructor() { this.buffer = new ArrayBuffer(2048); this.view = new DataView(this.buffer); this.length = 0; }
    u8(v) { this.view.setUint8(this.length, v); this.length += 1; return this; }
    i32(v) { this.view.setInt32(this.length, v, true); this.length += 4; return this; }
    f32(v) { this.view.setFloat32(this.length, v, true); this.length += 4; return this; }
    bytes() { return new Uint8Array(this.buffer, 0, this.length); }
}

const CMD_BASE = 0, DATA_BASE = 4096, DEST_BASE = 20000;
const data = new Uint8Array(512);
// 上传数据：两个 RGBA 像素
data.set([1, 2, 3, 4, 5, 6, 7, 8], 0);
// 实例数据（176 字节）与常量（32 字节）放在 16 / 192
const instanceOffset = 16, uniformOffset = 192;
const uniformFloats = new Float32Array(data.buffer, uniformOffset, 8);
uniformFloats.set([0, 0, 2 / 8, 2 / 8, 1, 1, 0, 0]);
// 一个裁剪形状（64 字节）放在 224
const clipOffset = 224;
const clipFloats = new Float32Array(data.buffer, clipOffset, 16);
clipFloats.fill(0.25);

const w = new Writer();
w.u8(1).i32(1).i32(4).i32(4).u8(0).u8(3).u8(1);          // CreateTexture 1 RGBA8 RT
w.u8(1).i32(2).i32(4).i32(4).u8(2).u8(1).u8(0);          // CreateTexture 2 R8 sampled
w.u8(1).i32(3).i32(4).i32(4).u8(2).u8(1).u8(0);          // CreateTexture 3 R8 sampled
w.u8(3).i32(1).i32(0).i32(0).i32(2).i32(1).i32(0).i32(8); // UploadTexture
w.u8(5).i32(0).i32(8).i32(8).u8(1).f32(0.5).f32(0.25).f32(0).f32(0.5); // BeginPass clear
w.u8(7).u8(0).u8(1);                                     // SetPipeline Quad / PremultipliedOver
w.u8(8).i32(1).i32(2).i32(5).i32(3);                     // SetScissor
w.u8(9).u8(0).i32(2).u8(0);                              // SetTexture slot 0 → R8
w.u8(10).u8(0).i32(77).i32(0).i32(176).i32(instanceOffset).i32(176); // instance buffer
w.u8(10).u8(2).i32(78).i32(0).i32(64).i32(clipOffset).i32(64);       // clip shapes
w.u8(11).u8(1).i32(uniformOffset).i32(32);               // uniforms
w.u8(12).i32(4).i32(3).i32(0);                           // Draw
w.u8(6);                                                 // EndPass
w.u8(4).i32(2).i32(0).i32(0).i32(2).i32(1).i32(3).i32(0).i32(0); // CopyTexture 2 → 3
w.u8(13).i32(1).i32(0).i32(0).i32(2).i32(2).i32(DEST_BASE); // ReadPixels 纹理 2×2
w.u8(13).i32(0).i32(1).i32(2).i32(2).i32(2).i32(DEST_BASE + 64); // ReadPixels 默认帧缓冲 2×2
// 纹理渲染目标 1（4×4）内的裁剪：纹理存储已是左上原点，y 不应翻转
w.u8(5).i32(1).i32(4).i32(4).u8(0).f32(0).f32(0).f32(0).f32(0); // BeginPass → 纹理 1
w.u8(8).i32(0).i32(0).i32(2).i32(1);                     // SetScissor (x=0,y=0,w=2,h=1)
w.u8(6);                                                 // EndPass
w.u8(14);                                                // Present
heap.set(w.bytes(), CMD_BASE);
heap.set(data, DATA_BASE);

calls.length = 0;
const status = glue.submit(1, CMD_BASE, w.length, DATA_BASE, data.length);
check('submit succeeds', status === 0, `status=${status}`);

// 纹理
check('two textures created', all('texStorage2D').length === 3);
check('RGBA8 and R8 storage used',
    all('texStorage2D')[0].args[2] === C.RGBA8 && all('texStorage2D')[1].args[2] === C.R8,
    JSON.stringify(all('texStorage2D').map((c) => c.args)));
check('texture upload is RGBA/UNSIGNED_BYTE with packed data',
    (() => { const u = last('texSubImage2D'); return u && u.args[2] === 0 && u.args[3] === 0 && u.args[4] === 2 &&
        u.args[5] === 1 && u.args[6] === C.RGBA && u.args[7] === C.UNSIGNED_BYTE &&
        JSON.stringify([...u.args[8]]) === JSON.stringify([1, 2, 3, 4, 5, 6, 7, 8]); })(),
    JSON.stringify(last('texSubImage2D')?.args.slice(0, 8)));

// 渲染通道 / 清屏
check('default framebuffer bound', all('bindFramebuffer').some((c) => c.args[0] === C.FRAMEBUFFER && c.args[1] === null));
check('canvas resized to pass size', canvas.width === 8 && canvas.height === 8);
check('viewport set for the default pass', (() => { const v = all('viewport')[0]; return v && v.args[0] === 0 && v.args[1] === 0 && v.args[2] === 8 && v.args[3] === 8; })(), JSON.stringify(all('viewport')[0]?.args));
check('viewport set for the texture pass', (() => { const v = all('viewport')[1]; return v && v.args[0] === 0 && v.args[1] === 0 && v.args[2] === 4 && v.args[3] === 4; })(), JSON.stringify(all('viewport')[1]?.args));
check('premultiplied clear color', (() => { const c = last('clearColor'); return c && c.args[0] === 0.5 && c.args[1] === 0.25 && c.args[2] === 0 && c.args[3] === 0.5; })(), JSON.stringify(last('clearColor')?.args));
check('clear issued', !!last('clear'));
check('default framebuffer uses y-flipped projection, texture pass does not',
    (() => { const u = all('uniform1f'); return u.length === 2 && u[0].args[1] === 1 && u[1].args[1] === 0; })(),
    JSON.stringify(all('uniform1f').map((c) => c.args)));

// 管线 / 裁剪
check('blend enabled with premultiplied source over',
    all('enable').some((c) => c.args[0] === C.BLEND) &&
    (() => { const b = last('blendFuncSeparate'); return b && b.args[0] === C.ONE && b.args[1] === C.ONE_MINUS_SRC_ALPHA; })());
check('scissor y is flipped (top-left → bottom-left) in the default framebuffer',
    (() => { const s = all('scissor')[0]; return s && s.args[0] === 1 && s.args[1] === 8 - (2 + 3) && s.args[2] === 5 && s.args[3] === 3; })(),
    JSON.stringify(all('scissor')[0]?.args));
check('scissor y is not flipped inside a texture render pass',
    (() => { const s = all('scissor')[1]; return s && s.args[0] === 0 && s.args[1] === 0 && s.args[2] === 2 && s.args[3] === 1; })(),
    JSON.stringify(all('scissor')[1]?.args));

// 实例属性
check('instance buffer uploaded with 176 bytes', (() => { const b = last('bufferData'); return b && b.args[0] === C.ARRAY_BUFFER && b.args[1].length === 176; })());
check('11 instance attributes bound with stride 176',
    all('vertexAttribPointer').length === 10 &&
    all('vertexAttribPointer').every((c, i) => c.args[1] === 4 && c.args[4] === 176 && c.args[5] === i * 16) &&
    (() => { const p = all('vertexAttribIPointer'); return p.length === 1 && p[0].args[0] === 10 && p[0].args[1] === 4 && p[0].args[3] === 176 && p[0].args[4] === 160; })(),
    JSON.stringify(all('vertexAttribPointer').slice(0, 3).map((c) => c.args)));
check('divisor 1 for all instance attributes', all('vertexAttribDivisor').filter((c) => c.args[1] === 1).length === 11);

// 裁剪形状纹理
check('clip shapes uploaded as 4×N RGBA32F', (() => { const t = all('texImage2D').find((c) => c.args[2] === C.RGBA32F); return t && t.args[3] === 4 && t.args[4] === 1; })());

// 常量与绘制
check('uniforms set (target and dst)', (() => { const u = all('uniform4f'); return u.length >= 2 && u[0].args[3] === 2 / 8; })(), JSON.stringify(all('uniform4f').map((c) => c.args)));
check('instanced triangle strip drawn',
    (() => { const d = last('drawArraysInstanced'); return d && d.args[0] === C.TRIANGLE_STRIP && d.args[1] === 0 && d.args[2] === 4 && d.args[3] === 3; })(),
    JSON.stringify(last('drawArraysInstanced')?.args));

check('texture copy uses blitFramebuffer without flipping texture sources',
    (() => { const b = last('blitFramebuffer'); return b && b.args[0] === 0 && b.args[1] === 0 && b.args[2] === 2 && b.args[3] === 1 &&
        b.args[4] === 0 && b.args[5] === 0 && b.args[6] === 2 && b.args[7] === 1 && b.args[8] === C.COLOR_BUFFER_BIT; })(),
    JSON.stringify(last('blitFramebuffer')?.args));

// 回读：纹理的存储行号就是左上原点行号，源 y 直接就是 0；默认帧缓冲才需要镜像（8 - (2 + 2) = 4）
const reads = all('readPixels');
check('texture readPixels reads at the top-left source origin',
    (() => { const r = reads[0]; return r && r.args[0] === 0 && r.args[1] === 0 && r.args[2] === 2 && r.args[3] === 2; })(),
    JSON.stringify(reads[0]?.args));
const out = [...heap.slice(DEST_BASE, DEST_BASE + 16)];
check('texture readback keeps top-left row order',
    JSON.stringify(out) === JSON.stringify([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16]),
    JSON.stringify(out));
check('default framebuffer readPixels mirrors the source rectangle',
    (() => { const r = reads[1]; return r && r.args[0] === 1 && r.args[1] === 8 - (2 + 2) && r.args[2] === 2 && r.args[3] === 2; })(),
    JSON.stringify(reads[1]?.args));
const fbOut = [...heap.slice(DEST_BASE + 64, DEST_BASE + 80)];
check('default framebuffer readback is flipped to top-left row order',
    JSON.stringify(fbOut) === JSON.stringify([9, 10, 11, 12, 13, 14, 15, 16, 1, 2, 3, 4, 5, 6, 7, 8]),
    JSON.stringify(fbOut));

check('present flushes', !!last('flush'));
check('pooled instance buffer retained across frames', all('deleteBuffer').length === 0, `${all('deleteBuffer').length}`);

// ------------------------------------------------------------------ 上下文丢失 / 恢复

calls.length = 0;
canvasListeners.get('webglcontextlost')({ preventDefault() { } });
check('context lost reported to C#', callbacks.lost === 1);
check('submit while lost returns 1', glue.submit(1, CMD_BASE, 8, DATA_BASE, 0) === 1);

canvasListeners.get('webglcontextrestored')();
check('context restored reported to C#', callbacks.restored === 1);
check('program re-created after restore', all('createProgram').length === 1);
calls.length = 0;
check('submit works after restore', glue.submit(1, CMD_BASE, w.length, DATA_BASE, data.length) === 0);

// 纹理在恢复后由 C# 重新 CreateTexture：解释器接受重复创建
calls.length = 0;
glue.submit(1, CMD_BASE, w.length, DATA_BASE, data.length);
check('frames after restore still execute', all('drawArraysInstanced').length === 1);

glue.dispose(1);
check('pooled buffers deleted on dispose', all('deleteBuffer').length >= 1, `${all('deleteBuffer').length}`);
check('dispose removes the context', glue.maxTextureSize(1) === 0);

console.log(failures === 0 ? '# all webgl checks passed' : `# ${failures} webgl check(s) FAILED`);
process.exit(failures === 0 ? 0 : 1);
