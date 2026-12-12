function notify(state) {
    if (parent !== window) parent.postMessage('workspace:' + state, location.origin);
}

addEventListener('keydown', event => {
    if (event.key === 'Escape') notify('exit');
}, true);

try {
    const { open } = await import('./browser/WorkspaceApp.NetWasm.mjs');
    const heapState = (globalThis.__awauiNetWasmHeap ??= { buf: null, u8: null });
    const app = await open();

    // Adapt the shared browser bridge to the single NetWasm module.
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

    document.getElementById('loading')?.remove();
    notify('ready');
    addEventListener('pagehide', event => {
        if (!event.persisted) app.stop();
    });
} catch (error) {
    console.error('WorkspaceApp.NetWasm failed to start', error);
    document.getElementById('loading').textContent = 'Could not start Northwind Workspace.';
    notify('error');
}
