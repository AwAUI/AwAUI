using System.Runtime.CompilerServices;
using AwAUI.Render;

namespace AwAUI.Desktop.Windows;

/// <summary>在程序集加载时向 <see cref="DesktopPlatform"/> 注册 Windows（Win32 + D3D11）后端。</summary>
internal static class WindowsDesktopModule
{
#pragma warning disable CA2255 // 平台元包在模块加载时向 AwAUI.Desktop 注册对应后端工厂
    [ModuleInitializer]
    internal static void Initialize()
    {
        DesktopPlatform.Register(
            "Windows",
            "AwAUI.Win32",
            static () => new AwAUI.Win32.Win32Platform(),
            static preferGpu => preferGpu
                ? AwAUI.Rhi.D3D11.D3D11Renderer.Create(preferGpu: true)
                : new SoftwareRenderBackend());
    }
#pragma warning restore CA2255
}
