using System;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// 组合根的渲染后端选择（与 <c>MetalRenderer</c> 对应的 GLES 版本）：
/// <code>
/// using var backend = GlesRenderer.Create(preferGpu: !args.Contains("--software"));
/// </code>
/// 有可用的 EGL + OpenGL ES 3.0 时返回 <see cref="GpuRenderBackend"/>，否则返回 <see cref="SoftwareRenderBackend"/>。
/// 环境变量 <c>AWAUI_RENDERER=software</c> 强制软件后端。
/// <para>
/// 渲染到 X11 / Wayland 窗口时必须用该窗口的原生显示创建 <see cref="GlesDevice"/>（<see cref="GlesDevice.CreateForSurface"/>），
/// 因为 EGL 上下文不能跨原生连接共享。设备丢失（<see cref="GpuDevice.DeviceLost"/>）之后由调用方丢弃设备并重建；
/// 需要自动回退到软件后端的组合根可以在事件里切换（Metal 的 <c>MetalRenderBackend</c> 是那层包装的参考实现）。
/// </para>
/// </summary>
public static class GlesRenderer
{
    /// <summary>选择后端的环境变量名。值为 <c>software</c> 时 <see cref="Create"/> 总是返回软件后端。</summary>
    public const string EnvironmentVariable = "AWAUI_RENDERER";

    /// <summary>当前进程能否创建 OpenGL ES 3.0 设备。</summary>
    public static bool IsSupported => GlesDevice.IsSupported;

    /// <summary>创建 GPU（OpenGL ES）后端；不支持或初始化失败时返回 null。</summary>
    public static GpuRenderBackend? TryCreate()
    {
        var device = GlesDevice.TryCreate();
        if (device is null) return null;
        try
        {
            return new GpuRenderBackend(device);
        }
        catch (GpuException)
        {
            device.Dispose();
            return null;
        }
    }

    /// <summary>GPU 可用且 <paramref name="preferGpu"/> 时返回 GPU 后端，否则返回软件后端。</summary>
    public static RenderBackend Create(bool preferGpu = true)
    {
        if (preferGpu && !SoftwareForced(ReadEnvironment()) && TryCreate() is { } gpu) return gpu;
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
