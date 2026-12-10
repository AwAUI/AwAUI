import { open } from './browser/ShadcnGallery.NetWasm.mjs';

const loading = document.getElementById('loading');
const loadingText = document.getElementById('loading-text');

try {
    const heapState = (globalThis.__awauiNetWasmHeap ??= { buf: null, u8: null });
    const app = await open();

    // 为复用的 awaui-browser.js 与 awaui-webgl.js 提供与 Mono 兼容的运行时入口：
    // 1. localHeapViewU8() 在 buffer 未初始化或发生 memory.grow() 分离时经 SyncHeap() 自动刷新零拷贝视图；
    // 2. getAssemblyExports() 把 NetWasm 扁平导出的 [JSExport] 回调映射到原命名空间结构。
    globalThis.getDotnetRuntime = () => ({
        localHeapViewU8() {
            if (heapState.buf === null || heapState.buf.byteLength === 0) {
                app.SyncHeap();
            }
            return heapState.u8;
        },
        async getAssemblyExports(name) {
            if (name === 'AwAUI.Browser') {
                return { AwAUI: { Browser: { Interop: { BrowserCallbacks: app } } } };
            }
            if (name === 'AwAUI.Rhi.WebGL') {
                return { AwAUI: { Rhi: { WebGL: { Interop: { WebGLCallbacks: app } } } } };
            }
            return {};
        },
    });

    await app.start();

    window.addEventListener('pagehide', () => {
        try { app.stop(); } catch { /* ignore */ }
    });

    if (loading) {
        requestAnimationFrame(() => {
            loading.classList.add('hide');
            setTimeout(() => loading.remove(), 220);
        });
    }
} catch (err) {
    console.error('Failed to start AwAUI Shadcn Gallery (NetWasm):', err);
    if (loadingText) {
        loadingText.textContent = 'Failed to load AwAUI NetWasm runtime. Check console for details.';
    }
}
