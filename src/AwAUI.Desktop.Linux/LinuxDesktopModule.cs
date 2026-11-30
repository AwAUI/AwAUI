using System.Runtime.CompilerServices;
using AwAUI.Render;

namespace AwAUI.Desktop.Linux;

/// <summary>在程序集加载时向 <see cref="DesktopPlatform"/> 注册 Linux（X11 + GLES3）后端。</summary>
internal static class LinuxDesktopModule
{
#pragma warning disable CA2255 // 平台元包在模块加载时向 AwAUI.Desktop 注册对应后端工厂
    [ModuleInitializer]
    internal static void Initialize()
    {
        DesktopPlatform.Register(
            "Linux",
            "AwAUI.X11",
            static () => new AwAUI.X11.X11Platform(),
            static preferGpu => preferGpu
                ? AwAUI.Rhi.Gles.GlesRenderer.CreateDeferred(preferGpu: true)
                : new SoftwareRenderBackend());
    }
#pragma warning restore CA2255
}
