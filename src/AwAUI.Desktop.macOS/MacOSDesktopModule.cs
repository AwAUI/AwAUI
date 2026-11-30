using System.Runtime.CompilerServices;
using AwAUI.Render;

namespace AwAUI.Desktop.macOS;

/// <summary>在程序集加载时向 <see cref="DesktopPlatform"/> 注册 macOS（Cocoa + Metal）后端。</summary>
internal static class MacOSDesktopModule
{
#pragma warning disable CA2255 // 平台元包在模块加载时向 AwAUI.Desktop 注册对应后端工厂
    [ModuleInitializer]
    internal static void Initialize()
    {
        DesktopPlatform.Register(
            "macOS",
            "AwAUI.MacOS",
            static () => new AwAUI.MacOS.MacPlatform(),
            static preferGpu => preferGpu
                ? AwAUI.Rhi.Metal.MetalRenderer.Create(preferGpu: true)
                : new SoftwareRenderBackend());
    }
#pragma warning restore CA2255
}
