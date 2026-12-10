// NetWasm 线性内存视图同步：C# 经 ReadOnlySpan<byte> 零拷贝传入当前 WebAssembly.Memory 视图，
// 当 memory.grow() 导致旧 ArrayBuffer 分离（byteLength === 0）时自动刷新为新 Uint8Array。
export function syncHeap(view) {
    const state = (globalThis.__awauiNetWasmHeap ??= { buf: null, u8: null });
    if (view.buffer !== state.buf) {
        state.buf = view.buffer;
        state.u8 = new Uint8Array(view.buffer);
    }
}
