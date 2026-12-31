#if NETWASM || AWAUI_NETWASM
using System;
using System.Runtime.InteropServices.JavaScript;

namespace AwAUI.Browser.Interop;

/// <summary>
/// NetWasm 线性内存视图同步桥：通过零拷贝 <see cref="ReadOnlySpan{T}"/> 把当前活动的
/// <c>WebAssembly.Memory.buffer</c> 暴露给 <c>awaui-browser.js</c> 与 <c>awaui-webgl.js</c>。
/// JS 侧在检测到 <c>buffer.byteLength === 0</c>（发生过 <c>memory.grow</c>）时也会通过 <see cref="SyncHeap"/> 自动刷新。
/// </summary>
internal static partial class NetWasmHeap
{
    static readonly byte[] s_probe = [0];

    [JSImport("syncHeap", "AwAUI.NetWasm")]
    private static partial void SyncHeapCore(ReadOnlySpan<byte> probe);

    internal static void EnsureSynced() => SyncHeapCore(s_probe);

    [JSExport("SyncHeap")]
    public static void SyncHeap() => SyncHeapCore(s_probe);
}
#endif
