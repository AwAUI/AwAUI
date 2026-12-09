using System;
using AwAUI.Render;

namespace AwAUI.Desktop.macOS;

/// <summary>macOS（Cocoa + Metal）桌面后端注册入口。</summary>
public static class MacOSDesktopBackend
{
    /// <summary>在 macOS 进程中将 Cocoa + Metal 后端注册到 <see cref="DesktopPlatform"/>；其他操作系统上为空操作。</summary>
    public static void Register()
    {
        if (!OperatingSystem.IsMacOS()) return;

        DesktopPlatform.Register(
            "macOS",
            "AwAUI.MacOS",
            static () => new AwAUI.MacOS.MacPlatform(),
            static preferGpu => DesktopPlatform.IsGpuRendererEnabled && preferGpu
                ? AwAUI.Rhi.Metal.MetalRenderer.Create(preferGpu: true)
                : new SoftwareRenderBackend());
    }
}
