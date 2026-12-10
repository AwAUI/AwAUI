using System;
using AwAUI.Render;

namespace AwAUI.Desktop.Windows;

/// <summary>Windows（Win32 + Direct3D 11）桌面后端注册入口。</summary>
public static class WindowsDesktopBackend
{
    /// <summary>在 Windows 进程中将 Win32 + Direct3D 11 后端注册到 <see cref="DesktopPlatform"/>；其他操作系统上为空操作。</summary>
    public static void Register()
    {
        if (!OperatingSystem.IsWindows()) return;

        DesktopPlatform.Register(
            "Windows",
            "AwAUI.Win32",
            static () => new AwAUI.Win32.Win32Platform(),
            static preferGpu => DesktopPlatform.IsGpuRendererEnabled && preferGpu
                ? AwAUI.Rhi.D3D11.D3D11Renderer.CreateDeferred(preferGpu: true)
                : new SoftwareRenderBackend());
    }
}
