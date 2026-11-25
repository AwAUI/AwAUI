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

    /// <summary>
    /// 为特定原生表面创建 GPU 后端（无论是否偏好 GPU；不支持时返回 null）。
    /// 与 <see cref="Create"/> 的区别是用表面所属的原生显示创建 EGL 设备（X11 的 <c>Display*</c>、Wayland 的 <c>wl_display*</c>），
    /// 这样 <see cref="GpuDevice.CreateSwapchain"/> 能共享同一个 EGLDisplay。渲染到窗口时应当用这个入口。
    /// </summary>
    public static GpuRenderBackend? TryCreateForSurface(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        return TryCreateForSurface(surface, out _);
    }

    /// <summary>
    /// <see cref="TryCreateForSurface(NativeSurface)"/> 的实现：失败时经 <paramref name="failureReason"/> 给出原因，
    /// 供延迟创建的组合根把 EGL 初始化失败上报成诊断。
    /// </summary>
    internal static GpuRenderBackend? TryCreateForSurface(NativeSurface surface, out string? failureReason)
    {
        failureReason = null;
        GlesDevice device;
        try
        {
            device = GlesDevice.CreateForSurface(surface);
        }
        catch (NotSupportedException e) { failureReason = e.Message; return null; }   // EGL 不可用或表面不提供原生窗口
        catch (GpuException e) { failureReason = e.Message; return null; }
        try
        {
            return new GpuRenderBackend(device);
        }
        catch (GpuException e)
        {
            device.Dispose();
            failureReason = e.Message;
            return null;
        }
    }

    /// <summary>
    /// 组合根用于窗口呈现的延迟入口：返回 <see cref="GlesRenderBackend"/>，它在第一次
    /// <see cref="RenderBackend.CreateRenderTarget"/> 时才用窗口表面所属的原生显示创建 EGL 设备
    /// （上下文与交换链因此共享同一个 EGLDisplay 与 config）。
    /// EGL / OpenGL ES 初始化失败时退回软件并上报 <see cref="RenderBackend.Degraded"/>，所以调用总是成功。
    /// <para>
    /// <see cref="Create"/> 用默认显示（pbuffer）创建设备，适合离屏渲染；渲染到 X11 / Wayland 窗口请用本入口
    /// （桌面组合根的 <c>UseGpuRenderer()</c> 即使用它），不要在窗口路径先调用 <see cref="Create"/>。
    /// </para>
    /// </summary>
    public static RenderBackend CreateDeferred(bool preferGpu = true)
    {
        if (preferGpu && !SoftwareForced(ReadEnvironment())) return new GlesRenderBackend();
        return new SoftwareRenderBackend();
    }

    /// <summary>
    /// GPU 可用且 <paramref name="preferGpu"/> 时返回与 <paramref name="surface"/> 绑定的 GPU 后端，否则返回软件后端。
    /// 窗口呈现用这个入口；离屏 / 默认显示用 <see cref="Create"/>。
    /// </summary>
    public static RenderBackend CreateForSurface(NativeSurface surface, bool preferGpu = true)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        if (preferGpu && !SoftwareForced(ReadEnvironment()) && TryCreateForSurface(surface) is { } gpu) return gpu;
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
