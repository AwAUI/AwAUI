using System;
using AwAUI.Graphics;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.Render;

namespace AwAUI.Desktop.Linux;

/// <summary>Linux（Framebuffer / Wayland / X11 自动探测 + OpenGL ES 3 / Vulkan）桌面后端注册入口。</summary>
public static class LinuxDesktopBackend
{
    /// <summary>
    /// 在 Linux 进程中注册桌面窗口与渲染后端到 <see cref="DesktopPlatform"/>；其他操作系统上为空操作。
    /// <para>
    /// 可通过环境变量 <c>AWAUI_LINUX_BACKEND=framebuffer|fbdev|wayland|x11</c> 显式指定；未指定时在 Wayland 可用时优先使用 Wayland，
    /// 否则自动回退至 X11。
    /// </para>
    /// <para>设置 <c>AWAUI_RENDERER=vulkan</c> 可选用 Vulkan；关闭 GPU 或指定 <c>software</c> 时使用软件渲染。</para>
    /// </summary>
    public static void Register()
    {
        if (!OperatingSystem.IsLinux()) return;

        bool preferWayland = ShouldPreferWayland();
        DesktopPlatform.Register(
            "Linux",
            IsFramebufferRequested() ? "AwAUI.Framebuffer" : preferWayland ? "AwAUI.Wayland" : "AwAUI.X11",
            static () => CreateLinuxPlatform(),
            static preferGpu => CreateRenderBackend(DesktopPlatform.IsGpuRendererEnabled && preferGpu));
    }

    static RenderBackend CreateRenderBackend(bool useGpu)
    {
        if (IsFramebufferRequested()) useGpu = false;
        RenderBackend backend = !useGpu
            ? new SoftwareRenderBackend()
            : string.Equals(Environment.GetEnvironmentVariable(Rhi.Vulkan.VulkanRenderer.EnvironmentVariable)?.Trim(), "vulkan", StringComparison.OrdinalIgnoreCase)
                ? Rhi.Vulkan.VulkanRenderer.CreateDeferred()
                : Rhi.Gles.GlesRenderer.CreateDeferred();
        if (!LinuxDiagnosticsLog.IsEnabled) return backend;
        if (backend is Rhi.Vulkan.VulkanRenderBackend vulkan)
        {
            LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux", "renderer: Vulkan (deferred until the first window surface)");
            vulkan.DeviceCreated += static device => LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux",
                $"renderer: Vulkan device '{device.Name}'");
        }
        else if (backend is Rhi.Gles.GlesRenderBackend gles)
        {
            LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux", "renderer: OpenGL ES (deferred until the first window surface)");
            gles.DeviceCreated += static device => LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux",
                $"renderer: OpenGL ES device GL_RENDERER='{device.Name}' GL_VENDOR='{device.GlVendor}' GL_VERSION='{device.GlVersion}'");
        }
        else
        {
            string why = !useGpu
                ? (DesktopPlatform.IsGpuRendererEnabled ? "GPU not preferred for this host" : "GPU renderer disabled (UseGpuRenderer(false) / --software)")
                : "AWAUI_RENDERER=software";
            LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux", "renderer: " + backend.Name + " (" + why + ")");
        }
        backend.Degraded += static message => LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux", "renderer degraded: " + message);
        return backend;
    }

    internal static bool ShouldPreferWayland()
    {
        string? explicitBackend = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        if (IsFramebufferRequested()) return false;
        if (string.Equals(explicitBackend, "x11", StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.Equals(explicitBackend, "wayland", StringComparison.OrdinalIgnoreCase))
            return true;
        return AwAUI.Wayland.WaylandPlatform.IsAvailable();
    }

    internal static bool ShouldFallbackToX11ForDecorations(
        bool supportsServerSideDecorations,
        string? displayEnv,
        bool preferWaylandWithoutServerDecorations = false) =>
        !preferWaylandWithoutServerDecorations && !supportsServerSideDecorations && !string.IsNullOrEmpty(displayEnv);

    static PlatformBackend CreateLinuxPlatform()
    {
        LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux", "session: " + LinuxDiagnosticsLog.DescribeSession());
        string? explicitBackend = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        if (IsFramebufferRequested())
            return Chosen(new AwAUI.Framebuffer.FramebufferPlatform(), "AWAUI_LINUX_BACKEND=framebuffer/fbdev");
        if (string.Equals(explicitBackend, "x11", StringComparison.OrdinalIgnoreCase))
            return Chosen(new AwAUI.X11.X11Platform(), "AWAUI_LINUX_BACKEND=x11");

        if (string.Equals(explicitBackend, "wayland", StringComparison.OrdinalIgnoreCase))
            return Chosen(new AwAUI.Wayland.WaylandPlatform(), "AWAUI_LINUX_BACKEND=wayland");

        bool preferWaylandWithoutSsd = DesktopPlatform.PreferWaylandWithoutServerDecorations;
        string reason = "no Wayland compositor reachable";
        if (AwAUI.Wayland.WaylandPlatform.IsAvailable())
        {
            try
            {
                var wayland = new AwAUI.Wayland.WaylandPlatform();
                // GNOME / Mutter（Ubuntu 默认桌面）不提供 zxdg_decoration_manager_v1 服务端装饰，
                // 若存在 XWayland（DISPLAY）且应用未声明自绘标题栏（UseClientSideWindowDecorations），
                // 平滑回退到 X11 以提供完整的系统原生标题栏与窗口控制按钮；
                // 支持 SSD 的合成器（KDE / Sway / Hyprland 等）、自绘标题栏应用或无 XWayland 环境保持使用原生 Wayland。
                if (ShouldFallbackToX11ForDecorations(
                        wayland.SupportsServerSideDecorations,
                        Environment.GetEnvironmentVariable("DISPLAY"),
                        preferWaylandWithoutSsd))
                {
                    try
                    {
                        var x11 = new AwAUI.X11.X11Platform();
                        wayland.Dispose();
                        return Chosen(x11, "Wayland compositor has no server-side decorations (zxdg_decoration_manager_v1); using X11 via DISPLAY (XWayland)");
                    }
                    catch (PlatformNotSupportedException e)
                    {
                        // XWayland 连接失败时保留已建立的 Wayland 会话
                        return Chosen(wayland, "no server-side decorations, but X11 fallback failed: " + e.Message);
                    }
                }
                return Chosen(wayland, wayland.SupportsServerSideDecorations
                    ? "Wayland compositor with server-side decorations"
                    : preferWaylandWithoutSsd
                        ? "Wayland compositor without server-side decorations (kept native Wayland via UseClientSideWindowDecorations)"
                        : "Wayland compositor without server-side decorations and no DISPLAY for X11 fallback");
            }
            catch (PlatformNotSupportedException e)
            {
                // Wayland 会话不可连接或缺少必须协议时平滑回退到 X11（XWayland / DISPLAY）
                reason = "Wayland unusable: " + e.Message;
            }
        }

        return Chosen(new AwAUI.X11.X11Platform(), reason);
    }

    static PlatformBackend Chosen(PlatformBackend backend, string reason)
    {
        LinuxDiagnosticsLog.Write("AwAUI.Desktop.Linux", "backend: " + backend.Name + " (" + reason + ")");
        return backend;
    }

    static bool IsFramebufferRequested()
    {
        string? value = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        return string.Equals(value, "framebuffer", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "fbdev", StringComparison.OrdinalIgnoreCase);
    }
}
