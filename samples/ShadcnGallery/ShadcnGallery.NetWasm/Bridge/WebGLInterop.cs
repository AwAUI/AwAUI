using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using ShadcnGallery.NetWasm.Bridge;

namespace AwAUI.Rhi.WebGL.Interop;

/// <summary>
/// NetWasm 适配版 <c>WebGLInterop</c>：与 <c>AwAUI.Rhi.WebGL.Interop.WebGLInterop</c> 保持相同契约，
/// 模块通过 <c>NetWasmJavaScriptModule</c> 静态绑定到 <c>wwwroot/netwasm-webgl.mjs</c>。
/// </summary>
internal static partial class WebGLInterop
{
    public const string ModuleName = "AwAUI.Rhi.WebGL";
    public const string DefaultModuleUrl = "";

    [JSImport("init", ModuleName)]
    public static partial Task Init();

    [JSImport("create", ModuleName)]
    public static partial int Create(int canvasHandle, string vertexSource, string fragmentSource,
        bool alpha, bool antialias, bool preserveDrawingBuffer,
        string perspectiveVertexSource, string perspectiveFragmentSource);

    [JSImport("maxTextureSize", ModuleName)]
    public static partial int MaxTextureSize(int canvasHandle);

    [JSImport("submit", ModuleName)]
    private static partial int SubmitRaw(int canvasHandle, int commands, int commandLength, int data, int dataLength);

    public static int Submit(int canvasHandle, IntPtr commands, int commandLength, IntPtr data, int dataLength)
    {
        NetWasmHeap.EnsureSynced();
        return SubmitRaw(canvasHandle, checked((int)commands), commandLength, checked((int)data), dataLength);
    }

    [JSImport("dispose", ModuleName)]
    public static partial void Dispose(int canvasHandle);
}
