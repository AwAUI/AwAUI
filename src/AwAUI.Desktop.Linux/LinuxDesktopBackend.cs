using System;
using AwAUI.Render;

namespace AwAUI.Desktop.Linux;

/// <summary>Linux（X11 + OpenGL ES 3）桌面后端注册入口。</summary>
public static class LinuxDesktopBackend
{
    /// <summary>在 Linux 进程中将 X11 + OpenGL ES 3 后端注册到 <see cref="DesktopPlatform"/>；其他操作系统上为空操作。</summary>
    public static void Register()
    {
        if (!OperatingSystem.IsLinux()) return;

        DesktopPlatform.Register(
            "Linux",
            "AwAUI.X11",
            static () => new AwAUI.X11.X11Platform(),
            static preferGpu => DesktopPlatform.IsGpuRendererEnabled && preferGpu
                ? AwAUI.Rhi.Gles.GlesRenderer.CreateDeferred(preferGpu: true)
                : new SoftwareRenderBackend());
    }
}
