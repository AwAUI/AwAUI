using System;
using AwAUI.Platform;
using AwAUI.Render;

namespace AwAUI.Desktop.Linux;

/// <summary>Linux（Wayland / X11 自动探测 + OpenGL ES 3）桌面后端注册入口。</summary>
public static class LinuxDesktopBackend
{
    /// <summary>
    /// 在 Linux 进程中注册桌面窗口与渲染后端到 <see cref="DesktopPlatform"/>；其他操作系统上为空操作。
    /// <para>
    /// 可通过环境变量 <c>AWAUI_LINUX_BACKEND=wayland|x11</c> 显式指定；未指定时在 Wayland 可用时优先使用 Wayland，
    /// 否则自动回退至 X11。
    /// </para>
    /// </summary>
    public static void Register()
    {
        if (!OperatingSystem.IsLinux()) return;

        bool preferWayland = ShouldPreferWayland();
        DesktopPlatform.Register(
            "Linux",
            preferWayland ? "AwAUI.Wayland" : "AwAUI.X11",
            static () => CreateLinuxPlatform(),
            static preferGpu => DesktopPlatform.IsGpuRendererEnabled && preferGpu
                ? AwAUI.Rhi.Gles.GlesRenderer.CreateDeferred(preferGpu: true)
                : new SoftwareRenderBackend());
    }

    internal static bool ShouldPreferWayland()
    {
        string? explicitBackend = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        if (string.Equals(explicitBackend, "x11", StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.Equals(explicitBackend, "wayland", StringComparison.OrdinalIgnoreCase))
            return true;
        return AwAUI.Wayland.WaylandPlatform.IsAvailable();
    }

    internal static bool ShouldFallbackToX11ForDecorations(bool supportsServerSideDecorations, string? displayEnv) =>
        !supportsServerSideDecorations && !string.IsNullOrEmpty(displayEnv);

    static PlatformBackend CreateLinuxPlatform()
    {
        string? explicitBackend = Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND");
        if (string.Equals(explicitBackend, "x11", StringComparison.OrdinalIgnoreCase))
            return new AwAUI.X11.X11Platform();

        if (string.Equals(explicitBackend, "wayland", StringComparison.OrdinalIgnoreCase))
            return new AwAUI.Wayland.WaylandPlatform();

        if (AwAUI.Wayland.WaylandPlatform.IsAvailable())
        {
            try
            {
                var wayland = new AwAUI.Wayland.WaylandPlatform();
                // GNOME / Mutter（Ubuntu 默认桌面）不提供 zxdg_decoration_manager_v1 服务端装饰，
                // 若存在 XWayland（DISPLAY），平滑回退到 X11 以提供完整的系统原生标题栏与窗口控制按钮；
                // 支持 SSD 的合成器（KDE / Sway / Hyprland 等）或无 XWayland 环境保持使用原生 Wayland。
                if (ShouldFallbackToX11ForDecorations(
                        wayland.SupportsServerSideDecorations,
                        Environment.GetEnvironmentVariable("DISPLAY")))
                {
                    try
                    {
                        var x11 = new AwAUI.X11.X11Platform();
                        wayland.Dispose();
                        return x11;
                    }
                    catch (PlatformNotSupportedException)
                    {
                        // XWayland 连接失败时保留已建立的 Wayland 会话
                    }
                }
                return wayland;
            }
            catch (PlatformNotSupportedException)
            {
                // Wayland 会话不可连接或缺少必须协议时平滑回退到 X11（XWayland / DISPLAY）
            }
        }

        return new AwAUI.X11.X11Platform();
    }
}
