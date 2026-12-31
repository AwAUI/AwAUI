using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace AwAUI.Rhi.WebGL.Interop;

/// <summary>
/// C# → JS：<c>wwwroot/awaui-webgl.js</c> 导出的函数。每次提交只有一次 <see cref="Submit"/>，参数是 WASM 线性内存里
/// 命令缓冲与数据块的首地址；JS 端直接在这些地址上建视图，跨边界不复制。
/// </summary>
internal static partial class WebGLInterop
{
    public const string ModuleName = "AwAUI.Rhi.WebGL";

    /// <summary>静态 Web 资产的默认位置（相对 URL 以 _framework/dotnet.runtime.js 为基准解析）。</summary>
    public const string DefaultModuleUrl = "../_content/AwAUI.Rhi.WebGL/awaui-webgl.js";

    /// <summary>取得运行时与 [JSExport] 表（上下文丢失回调经 <see cref="WebGLCallbacks"/> 回到 C#）。</summary>
    [JSImport("init", ModuleName)]
    public static partial Task Init();

    /// <summary>
    /// 为 canvas 句柄创建 WebGL2 上下文与固定管线。opt-in：调用后 canvas 的上下文类型固定为 WebGL2（不能再取 2D）。
    /// GLSL 源码由 C# 传入（<see cref="WebGLShaderSources"/> 是唯一的源，JS 不重复一份）。
    /// 成功返回 1，失败（没有 canvas / 没有 WebGL2 / 着色器链接失败）返回 0。
    /// </summary>
    [JSImport("create", ModuleName)]
    public static partial int Create(int canvasHandle, string vertexSource, string fragmentSource,
        bool alpha, bool antialias, bool preserveDrawingBuffer,
        string perspectiveVertexSource, string perspectiveFragmentSource);

    [JSImport("initTriangleMesh", ModuleName)]
    public static partial int InitTriangleMesh(int canvasHandle, string vertexSource, string fragmentSource);

    /// <summary>GL_MAX_TEXTURE_SIZE；上下文不存在或已丢失时返回 0。</summary>
    [JSImport("maxTextureSize", ModuleName)]
    public static partial int MaxTextureSize(int canvasHandle);

    /// <summary>
    /// 执行一帧。返回 0 = 成功，1 = 上下文丢失（本帧被丢弃），2 = 解释器错误。同步执行（WebGL 调用本身是同步的）。
    /// </summary>
#if NETWASM || AWAUI_NETWASM
    static readonly byte[] s_heapProbe = [0];

    [JSImport("syncHeap", ModuleName)]
    private static partial void SyncHeapCore(ReadOnlySpan<byte> probe);

    [JSImport("submit", ModuleName)]
    private static partial int SubmitRaw(int canvasHandle, int commands, int commandLength, int data, int dataLength);

    public static int Submit(int canvasHandle, IntPtr commands, int commandLength, IntPtr data, int dataLength)
    {
        SyncHeapCore(s_heapProbe);
        return SubmitRaw(canvasHandle, checked((int)commands), commandLength, checked((int)data), dataLength);
    }
#else
    [JSImport("submit", ModuleName)]
    public static partial int Submit(int canvasHandle, IntPtr commands, int commandLength, IntPtr data, int dataLength);
#endif

    /// <summary>释放 JS 侧的上下文状态（纹理、程序、监听器）；浏览器里的 WebGL 上下文本身由页面回收。</summary>
    [JSImport("dispose", ModuleName)]
    public static partial void Dispose(int canvasHandle);
}
