import { open } from './browser/AwAUICrossApp.NetWasm.mjs';

const heapState = (globalThis.__awauiNetWasmHeap ??= { buf: null, u8: null });
const app = await open();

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
