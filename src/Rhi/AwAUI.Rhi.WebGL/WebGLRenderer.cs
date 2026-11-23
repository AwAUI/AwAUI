using System;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.WebGL;

/// <summary>
/// 组合根的渲染后端选择（WebGL 版）：opt-in，调用方先附加 canvas 且不取 2D 上下文
/// （AwAUI.Browser 的 <c>BrowserWindowOptions.WebGL = true</c>），再
/// <code>
/// using var backend = await WebGLRenderer.CreateAsync(window.Handle);
/// </code>
/// WebGL2 可用且未被 <c>AWAUI_RENDERER=software</c> 禁用时得到 <see cref="GpuRenderBackend"/>（GPU），否则得到
/// <see cref="SoftwareRenderBackend"/>——与现有的 2D canvas 软件呈现完全相同，不改变原有路径。
/// <para>
/// 设备上下文丢失时 <see cref="GpuDevice.DeviceLost"/> 触发，<see cref="GpuRenderBackend"/> 丢弃全部设备资源；
/// 交换链在丢失期间返回 null（丢帧），上下文恢复后自动继续。浏览器不允许一个 canvas 从 WebGL 切回 2D，
/// 因此这种情况下不能切换到软件呈现；需要自动回退的应用应在创建 GPU 设备失败时（本方法返回软件后端）才使用软件路径。
/// </para>
/// </summary>
public static class WebGLRenderer
{
    /// <summary>选择后端的环境变量名；值为 <c>software</c> 时总是返回软件后端。</summary>
    public const string EnvironmentVariable = "AWAUI_RENDERER";

    /// <summary>创建 WebGL2 GPU 后端；不可用、被禁用或初始化失败时返回 null。</summary>
    public static async Task<GpuRenderBackend?> TryCreateAsync(int canvasHandle, string? moduleUrl = null,
        bool alpha = true, bool preserveDrawingBuffer = false)
    {
        if (SoftwareForced(ReadEnvironment())) return null;
        var device = await WebGLDevice.TryCreateAsync(canvasHandle, moduleUrl, alpha, antialias: false,
            preserveDrawingBuffer).ConfigureAwait(true);
        if (device is null) return null;
        try
        {
            return new GpuRenderBackend(device, ownsDevice: true);
        }
        catch (GpuException)
        {
            // 图集 / 查找表纹理创建失败：与设备创建失败同样处理，调用方改用软件
            device.Dispose();
            return null;
        }
    }

    /// <summary>
    /// GPU 可用且 <paramref name="preferGpu"/> 时返回 GPU 后端，否则返回软件后端。
    /// 调用方用 <see cref="RenderBackend.Capabilities"/> 的 <see cref="BackendCapabilities.Gpu"/> 位得知选择结果。
    /// </summary>
    public static async Task<RenderBackend> CreateAsync(int canvasHandle, bool preferGpu = true, string? moduleUrl = null,
        bool alpha = true, bool preserveDrawingBuffer = false)
    {
        if (preferGpu && await TryCreateAsync(canvasHandle, moduleUrl, alpha, preserveDrawingBuffer).ConfigureAwait(true) is { } gpu)
            return gpu;
        return new SoftwareRenderBackend();
    }

    internal static bool SoftwareForced(string? value) =>
        value is not null && string.Equals(value.Trim(), "software", StringComparison.OrdinalIgnoreCase);

    static string? ReadEnvironment()
    {
        try { return Environment.GetEnvironmentVariable(EnvironmentVariable); }
        catch (System.Security.SecurityException) { return null; }
    }
}
