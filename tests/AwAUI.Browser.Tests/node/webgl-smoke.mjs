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
    getUniformLocation: (program, name) => ({ kind: 'uniform', program, name }),
    createVertexArray: () => ({ kind: 'vao' }),
    deleteVertexArray: record('deleteVertexArray'),
    bindVertexArray: record('bindVertexArray'),
};

const canvasListeners = new Map();
const canvas = {
    width: 0,
    height: 0,
    getContext: (type, options) => (type === 'webgl2' && !options?.failIfMajorPerformanceCaveat ? gl : null),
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
check('opt-in major caveat rejection leaves canvas available for software rendering',
    glue.create(1, 'void main(){}', 'void main(){}', true, false, false, null, null, true) === 0);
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
check('three textures created', all('texStorage2D').length === 3);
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

// ------------------------------------------------------------------ 裁剪缓冲的别名和复用
glue.create(1, 'vs', 'fs', true, false, false);
const clips = new Writer();
const setRange = (slot, id, offset, length) => clips.u8(10).u8(slot).i32(id).i32(offset).i32(length).i32(0).i32(4 * 176);
setRange(0, 1, 0, 4 * 176);
setRange(2, 1, 0, 4 * 176);     // 实例占位，字节数恰好可以整除 64
setRange(2, 2, 0, 64);
setRange(2, 2, 0, 64);          // 同一帧的下一次绑定
setRange(2, 1, 64, 64);         // 同一个实例缓冲中的不同范围仍要上传
setRange(2, 2, 64, 128);        // 起点相同、长度变化
heap.set(clips.bytes(), CMD_BASE);
calls.length = 0;
check('clip ranges accepted', glue.submit(1, CMD_BASE, clips.length, DATA_BASE, 4 * 176) === 0);
const rows = all('texImage2D').map(c => c.args[4]);
check('placeholder instances never uploaded as clip shapes', rows.join() === '1,2' && all('texImage2D')[0].args[8] === null);
const uploads = all('texSubImage2D');
check('real clip ranges still uploaded, including subranges of the instance buffer', uploads.length === 3 &&
    uploads.every(c => c.args[5] === 1) && uploads[2].args[8].byteOffset === DATA_BASE + 64);
check('same clip texture reused across passes', new Set(all('bindTexture').map(c => c.args[1])).size === 1);
glue.dispose(1);

// 离屏纹理和 R8 遮罩按各边的尺寸分配。普通图片、小图和纹理上限保持原样。
glue.create(1, 'vs', 'fs', true, false, false);
const masks = new Writer();
const mask = (id, width, height, format = 2, rt = 1) =>
    masks.u8(1).i32(id).i32(width).i32(height).u8(format).u8(rt ? 3 : 1).u8(rt);
mask(1, 576, 256);
mask(2, 576, 256, 2, 0);
mask(3, 576, 256, 0);
mask(4, 1024, 256);
mask(5, 576, 192);
mask(6, 576, 32);
mask(7, 192, 256);
mask(8, 128, 256, 0, 0);
mask(9, 2048, 2048);
mask(10, 16, 64);
heap.set(masks.bytes(), CMD_BASE);
calls.length = 0;
check('mask storage allocated', glue.submit(1, CMD_BASE, masks.length, DATA_BASE, 0) === 0);
check('pad only eligible power-of-two edges of mask and target storage',
    all('texStorage2D').map(c => c.args.slice(3, 5).join('x')).join() ===
        '576x257,576x257,576x257,1025x257,576x192,576x33,192x257,128x256,2048x2048,16x64');
glue.dispose(1);

// ------------------------------------------------------------------ 纯色与完整程序切换
const shader = '#version 300 es\n#define AWAUI_SIMPLE 0\n#define AWAUI_PAINT 1\n#define AWAUI_BLEND 1\nuniform highp sampler2D u_layer;\nvoid main(){}';
calls.length = 0;
check('solid variant and perspective can coexist', glue.create(1, 'vs', shader, true, false, false, 'pvs', 'pfs') === 1);
const [full, solid, perspective] = all('linkProgram').map(c => c.args[0]);
check('full shader is retained alongside the solid variant', full && solid && perspective &&
    all('shaderSource').some(c => c.args[1] === shader) &&
    all('shaderSource').some(c => c.args[1].includes('#define AWAUI_SIMPLE 1')));

check('image shader is not linked on a solid-only page', all('linkProgram').length === 3);
const kinds = [
    [1, 256, 0, 0], [2, 1, 0, 0], [3, 0, 0, 0], [4, 0, 0, 0], [5, 0, 0, 0], [6, 0, 0, 0],
    [7, 0, 0, 0], [0, 5, 0, 0], [1, 0, 0, 2], [8, 0, 0, 0],
    [0, 5 | 16 | 512, 0, 0], [1, 0, 0, 0], [2, 3, 0, 0],
    [0, 1, 0, 4], [0, 0, 0, 7], [0, 4, 0, 27], [0, 1, 0, 28], [0, 6, 0, 0], [7, 0, 8, 0], [7, 0, 9, 0],
    [4, 0, 0, 2], [3, 0, 0, 0],
];
const size = kinds.length * 176;
const mix = new Writer();
mix.u8(5).i32(0).i32(80).i32(40).u8(0).f32(0).f32(0).f32(0).f32(0);
mix.u8(11).u8(1).i32(0).i32(32);
mix.u8(10).u8(0).i32(1).i32(0).i32(size).i32(32).i32(size);
const draw = (first, count = 1) => mix.u8(12).i32(4).i32(count).i32(first);
draw(0); draw(0, 2); draw(2, 4); draw(6); draw(7); draw(8); draw(9);
// 同一缓冲的后续引用没有数据，范围偏移与 firstInstance 同时生效。
mix.u8(10).u8(0).i32(1).i32(176).i32(size - 176).i32(0).i32(0);
draw(0); draw(1);
mix.u8(7).u8(4).u8(0);
draw(0);
mix.u8(7).u8(0).u8(1);
draw(1); draw(0);
draw(9, 2); draw(9, 3); draw(6, 2);
draw(12); draw(13); draw(14); draw(15); draw(16); draw(11, 3); draw(17); draw(18); draw(4, 2);
draw(19); draw(19, 2); draw(20);
mix.u8(6);
runtimeHeapView = heap.subarray(64);
runtimeHeapView.set(mix.bytes(), CMD_BASE);
new Float32Array(heap.buffer, 64 + DATA_BASE, 8).set([1, 2, 3, 4, 5, 6, 7, 8]);
new Uint8Array(heap.buffer, 64 + DATA_BASE + 32, size).fill(0);
new DataView(heap.buffer).setFloat32(64 + DATA_BASE + 32 + 21 * 176 + 136, 1, true);
kinds.forEach((k, i) => new Uint32Array(heap.buffer, 64 + DATA_BASE + 32 + i * 176 + 160, 4).set(k));
calls.length = 0;
check('mixed shader frame on offset heap succeeds', glue.submit(1, CMD_BASE, mix.length, DATA_BASE, 32 + size) === 0);
let current;
const draws = [];
for (const c of calls) {
    if (c.name === 'useProgram') current = c.args[0];
    if (c.name === 'drawArraysInstanced') draws.push(current);
}
const [gradient, filter, bitmap, paint, layer] = all('linkProgram').map(c => c.args[0]);
check('optional shaders link only on first use', gradient && paint && filter && bitmap && layer && all('linkProgram').length === 5 &&
    all('shaderSource').some(c => c.args[1].includes('#define AWAUI_SIMPLE 6')) &&
    all('shaderSource').some(c => c.args[1].includes('#define AWAUI_SIMPLE 5')) &&
    all('shaderSource').some(c => c.args[1].includes('#define AWAUI_SIMPLE 4')) &&
    all('shaderSource').some(c => c.args[1].includes('#define AWAUI_SIMPLE 3')) &&
    all('shaderSource').some(c => c.args[1].includes('#define AWAUI_SIMPLE 2')));
check('a gradient without blending skips blend modes', draws[0] === solid && draws[1] === gradient);
check('coverage, layer and shadows share the solid shader', draws[2] === solid);
check('only isolated filter passes use the filter program',
    draws[3] === filter && draws[21] === filter && draws[23] === full);
check('unknown shapes, effects, blends and paints keep the full shader',
    draws.length === 27 && [6, 18, 19, 22].every(i => draws[i] === full));
check('image, gradient and blended batches use the narrowest compatible program',
    draws[4] === bitmap && draws[12] === bitmap && draws[13] === gradient &&
    [5, 14, 15, 16, 17, 20].every(i => draws[i] === paint));
check('only a single Src layer uses the dedicated composite shader', draws[24] === layer && draws[25] === paint);
const solidBindings = name => all('uniform1i').filter(c => c.args[0].program === solid && c.args[0].name === name).map(c => c.args[1]);
check('mask, layer and clip samplers switch independently within one frame',
    solidBindings('u_layer').includes(0) && solidBindings('u_layer').includes(6) &&
    solidBindings('u_clip').includes(5) && solidBindings('u_clip').at(-1) === 2 &&
    solidBindings('u_coverage').includes(5) && solidBindings('u_coverage').at(-1) === 0);
check('reused buffer respects range and first instance', draws[7] === gradient && draws[8] === solid && all('bufferData').length === 1);
check('perspective bypasses the solid shader', draws[9] === perspective && draws[10] === solid && draws[11] === gradient);
check('switches restore the target, orientation and destination for each program',
    [full, solid, perspective, bitmap, paint, filter, gradient, layer].every(p =>
        all('uniform2f').some(c => c.args[0].program === p && c.args[1] === 80 && c.args[2] === 40) &&
        all('uniform1f').some(c => c.args[0].program === p && c.args[1] === 1) &&
        all('uniform4f').some(c => c.args[0].program === p && c.args[0].name === 'u_target' && c.args[4] === 4) &&
        all('uniform4f').some(c => c.args[0].program === p && c.args[0].name === 'u_dst' && c.args[4] === 8)));
calls.length = 0;
canvasListeners.get('webglcontextlost')({ preventDefault() {} });
canvasListeners.get('webglcontextrestored')();
check('restore links all optional programs lazily again', all('linkProgram').length === 3 &&
    glue.submit(1, CMD_BASE, mix.length, DATA_BASE, 32 + size) === 0 && all('linkProgram').length === 8);
glue.dispose(1);
check('each restored program released once', all('deleteProgram').length === 8 &&
    all('linkProgram').every(p => all('deleteProgram').some(d => d.args[0] === p.args[0])));

calls.length = 0;
check('old shaders with only solid and bitmap variants can still render gradients',
    glue.create(1, 'vs', shader.replace('AWAUI_PAINT', 'PREVIOUS').replace('AWAUI_BLEND', 'PREVIOUS_BLEND').replace('u_layer', 'u_previous'), true, false, false, 'pvs', 'pfs') === 1 &&
    glue.submit(1, CMD_BASE, mix.length, DATA_BASE, 32 + size) === 0 &&
    !all('shaderSource').some(c => c.args[1].match(/#define AWAUI_SIMPLE [3456]/)));
glue.dispose(1);

calls.length = 0;
let linked = 0;
const originalStatus = gl.getProgramParameter, originalError = console.error;
try {
    gl.getProgramParameter = () => ++linked !== 2;
    console.error = record('linkError');
    check('optional shader link failure preserves device', glue.create(1, 'vs', shader, true, false, false, 'pvs', 'pfs') === 1);
} finally {
    gl.getProgramParameter = originalStatus;
    console.error = originalError;
}
const rejected = all('linkProgram')[1].args[0];
check('rejected variant never used', glue.submit(1, CMD_BASE, mix.length, DATA_BASE, 32 + size) === 0 &&
    all('linkError').length === 1 && all('useProgram').every(c => c.args[0] !== rejected));
glue.dispose(1);

// 本帧先创建完整、纯色和透视程序，再按需创建渐变、滤镜、位图、混合与合成程序。
for (const [name, index] of [['gradient', 3], ['filter', 4], ['image', 5], ['blend', 6], ['layer', 7]]) {
    calls.length = 0;
    linked = 0;
    try {
        gl.getProgramParameter = () => linked++ !== index;
        console.error = record('linkError');
        check('failed ' + name + ' variant falls back without retrying every draw',
            glue.create(1, 'vs', shader, true, false, false, 'pvs', 'pfs') === 1 &&
            glue.submit(1, CMD_BASE, mix.length, DATA_BASE, 32 + size) === 0 &&
            all('linkError').length === 1 && linked === 8 &&
            all('useProgram').every(c => c.args[0] !== all('linkProgram')[index].args[0]));
    } finally {
        gl.getProgramParameter = originalStatus;
        console.error = originalError;
        glue.dispose(1);
    }
}

calls.length = 0;
check('an older shader paired with the current adapter still uses the full program',
    glue.create(1, 'vs', shader.replace('AWAUI_SIMPLE', 'AWAUI_SOLID'), true, false, false, 'pvs', 'pfs') === 1 &&
    glue.submit(1, CMD_BASE, mix.length, DATA_BASE, 32 + size) === 0 && all('linkProgram').length === 2);
glue.dispose(1);
runtimeHeapView = heap;

// ------------------------------------------------------------------ 回归：Canvas → 离屏纹理 → Canvas 连续提交 + TriangleMesh 混合
calls.length = 0;
check('create succeeds for consecutive offscreen target and triangle blend regression',
    glue.create(1, 'vs', 'fs', true, false, false) === 1 &&
    glue.initTriangleMesh(1, 'tvs', 'tfs') === 1);
const submitPass = (target, createTarget = false, triangleBlend = false) => {
    const p = new Writer();
    if (createTarget) p.u8(1).i32(target).i32(8).i32(8).u8(0).u8(1).u8(1); // OP_CREATE_TEXTURE RGBA RT
    p.u8(5).i32(target).i32(8).i32(8).u8(1).f32(1).f32(0).f32(0).f32(1);   // OP_BEGIN_PASS clear
    if (triangleBlend) p.u8(7).u8(10).u8(1);                               // OP_SET_PIPELINE TriangleMesh + Blend
    p.u8(6);                                                               // OP_END_PASS
    heap.set(p.bytes(), CMD_BASE);
    return glue.submit(1, CMD_BASE, p.length, DATA_BASE, 0);
};
calls.length = 0;
const seq = [submitPass(0), submitPass(1, true, true), submitPass(0)];
const clearTargets = [];
let boundFb = undefined;
for (const c of calls) {
    if (c.name === 'bindFramebuffer' && c.args[0] === C.FRAMEBUFFER) boundFb = c.args[1];
    if (c.name === 'clear') clearTargets.push(boundFb);
}
check('consecutive canvas → offscreen texture → canvas submits all succeed',
    JSON.stringify(seq) === JSON.stringify([0, 0, 0]), JSON.stringify(seq));
check('consecutive passes bind default → offscreen FBO → default framebuffer',
    clearTargets.length === 3 && clearTargets[0] === null && clearTargets[1]?.kind === 'fbo' && clearTargets[2] === null,
    JSON.stringify(clearTargets));
check('triangle mesh pipeline enables blending when blendMode is 1',
    all('enable').some(c => c.args[0] === C.BLEND) &&
    (() => { const b = last('blendFuncSeparate'); return b && b.args[0] === C.ONE && b.args[1] === C.ONE_MINUS_SRC_ALPHA; })());
glue.dispose(1);

console.log(failures === 0 ? '# all webgl checks passed' : `# ${failures} webgl check(s) FAILED`);
process.exit(failures === 0 ? 0 : 1);
