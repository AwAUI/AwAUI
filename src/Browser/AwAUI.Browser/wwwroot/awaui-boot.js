import { dotnet } from '../../_framework/dotnet.js';

function loadCompressedWasm(type, name, url, hash) {
    if (!url.endsWith('.wasm') || typeof DecompressionStream !== 'function') return url;
    return loadCompressedWasmCore(url, hash);
}

async function loadCompressedWasmCore(url, hash) {
    try {
        const compressed = await fetch(url + '.gz', { cache: 'force-cache' });
        if (compressed.ok) {
            const body = (compressed.headers.get('content-encoding') || '').includes('gzip')
                ? compressed.body
                : compressed.body.pipeThrough(new DecompressionStream('gzip'));
            return new Response(body, {
                status: 200,
                statusText: 'OK',
                headers: { 'content-type': 'application/wasm' },
            });
        }
    } catch {
        // Fall through to the uncompressed asset.
    }

    const init = { cache: 'no-cache' };
    if (hash) init.integrity = hash;
    return fetch(url, init);
}

export async function createAwAuiRuntime() {
    return dotnet
        .withResourceLoader((type, name, url, hash) => loadCompressedWasm(type, name, url, hash))
        .create();
}
