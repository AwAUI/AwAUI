using System;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Vulkan;

/// <summary>
/// 组合根的 Vulkan 渲染后端选择入口（与 <c>MetalRenderer</c> / <c>GlesRenderer</c> 对齐）：
/// <code>
/// using var backend = VulkanRenderer.Create(preferGpu: !args.Contains("--software"));
/// </code>
/// 有可用的 Vulkan 1.0 驱动时返回 <see cref="GpuRenderBackend"/>，否则返回 <see cref="SoftwareRenderBackend"/>。
/// 环境变量 <c>AWAUI_RENDERER=software</c> 强制软件后端。
/// </summary>
public static class VulkanRenderer
{
    /// <summary>选择后端的环境变量名。值为 <c>software</c> 时总是返回软件后端。</summary>
    public const string EnvironmentVariable = "AWAUI_RENDERER";

    /// <summary>当前进程能否创建 Vulkan 1.0 设备。</summary>
    public static bool IsSupported => VulkanDevice.IsSupported;

    /// <summary>创建 GPU（Vulkan）后端；不支持或初始化失败时返回 null。</summary>
    public static GpuRenderBackend? TryCreate()
    {
        var device = VulkanDevice.TryCreate();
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

    /// <summary>GPU 可用且 <paramref name="preferGpu"/> 为 true 时返回 GPU 后端，否则返回软件后端。</summary>
    public static RenderBackend Create(bool preferGpu = true)
    {
        if (preferGpu && !SoftwareForced(ReadEnvironment()) && TryCreate() is { } gpu) return gpu;
        return new SoftwareRenderBackend();
    }

    /// <summary>为特定原生表面创建 Vulkan GPU 后端；不支持或失败时返回 null。</summary>
    public static GpuRenderBackend? TryCreateForSurface(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        return TryCreateForSurface(surface, out _);
    }

    internal static GpuRenderBackend? TryCreateForSurface(NativeSurface surface, out string? failureReason)
    {
        failureReason = null;
        VulkanDevice device;
        try
        {
            device = VulkanDevice.CreateForSurface(surface);
        }
        catch (NotSupportedException e) { failureReason = e.Message; return null; }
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
    /// 组合根用于窗口呈现的延迟入口：返回 <see cref="VulkanRenderBackend"/>，在首次
    /// <see cref="RenderBackend.CreateRenderTarget"/> 时按窗口表面创建设备；初始化失败或设备丢失时
    /// 自动回退软件渲染并通过 <see cref="RenderBackend.Degraded"/> 上报诊断。
    /// </summary>
    public static RenderBackend CreateDeferred(bool preferGpu = true)
    {
        if (preferGpu && !SoftwareForced(ReadEnvironment())) return new VulkanRenderBackend();
        return new SoftwareRenderBackend();
    }

    /// <summary>GPU 可用且 <paramref name="preferGpu"/> 为 true 时返回与表面匹配的 GPU 后端，否则返回软件后端。</summary>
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
