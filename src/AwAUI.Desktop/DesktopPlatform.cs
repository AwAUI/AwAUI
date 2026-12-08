using System;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;

namespace AwAUI.Desktop;

/// <summary>
/// 桌面平台与渲染后端工厂。
/// <para>
/// 优先使用运行时通过 <see cref="Register"/> 注册的后端（由 <c>AwAUI.Desktop.Windows / macOS / Linux</c>
/// 注入应用程序集的启动钩子注册）；仓库内通过 <c>AwAUIDesktopTargetOS</c> 构建时回退到编译期静态选择的后端。
/// </para>
/// </summary>
public static class DesktopPlatform
{
    sealed class BackendRegistration
    {
        public BackendRegistration(
            string targetOs,
            string backendAssembly,
            Func<PlatformBackend> platformFactory,
            Func<bool, RenderBackend> rendererFactory)
        {
            TargetOS = targetOs;
            BackendAssembly = backendAssembly;
            PlatformFactory = platformFactory;
            RendererFactory = rendererFactory;
        }

        public string TargetOS { get; }
        public string BackendAssembly { get; }
        public Func<PlatformBackend> PlatformFactory { get; }
        public Func<bool, RenderBackend> RendererFactory { get; }
    }

    static readonly object Gate = new();
    static volatile BackendRegistration? s_registered;

    /// <summary>
    /// 注册当前进程的桌面平台与渲染后端工厂（供 <c>AwAUI.Desktop.*</c> 平台元包的模块初始化器调用）。
    /// </summary>
    public static void Register(
        string targetOs,
        string backendAssembly,
        Func<PlatformBackend> platformFactory,
        Func<bool, RenderBackend> rendererFactory)
    {
        if (string.IsNullOrWhiteSpace(targetOs))
            throw new ArgumentException("Target OS must not be null or empty.", nameof(targetOs));
        if (string.IsNullOrWhiteSpace(backendAssembly))
            throw new ArgumentException("Backend assembly name must not be null or empty.", nameof(backendAssembly));
        if (platformFactory is null) throw new ArgumentNullException(nameof(platformFactory));
        if (rendererFactory is null) throw new ArgumentNullException(nameof(rendererFactory));

        lock (Gate)
        {
            s_registered = new BackendRegistration(targetOs, backendAssembly, platformFactory, rendererFactory);
        }
    }

    /// <summary>当前生效的目标平台名（如 <c>Windows</c>、<c>macOS</c>、<c>Linux</c> 或 <c>unsupported</c>）。</summary>
    public static string TargetOS => s_registered?.TargetOS ?? CompileTimeTargetOS;

    /// <summary>当前生效的平台程序集名（诊断与错误信息使用）。</summary>
    public static string BackendAssembly => s_registered?.BackendAssembly ?? CompileTimeBackendAssembly;

    /// <summary>创建当前目标平台的窗口后端。</summary>
    public static PlatformBackend Create()
    {
        if (s_registered is { } reg)
            return reg.PlatformFactory();

#if AWAUI_DESKTOP_WIN32
        return new AwAUI.Win32.Win32Platform();
#elif AWAUI_DESKTOP_MACOS
        return new AwAUI.MacOS.MacPlatform();
#elif AWAUI_DESKTOP_X11
        return new AwAUI.X11.X11Platform();
#else
        throw new PlatformNotSupportedException(
            "AwAUI.Desktop 没有为目标平台引用窗口后端。请通过 NuGet PackageReference 引用 AwAUI.Desktop.Windows / AwAUI.Desktop.macOS / AwAUI.Desktop.Linux，"
            + "或在项目中显式调用 UsePlatform(...) 传入自定义 PlatformBackend。");
#endif
    }

    /// <summary>创建当前目标平台的渲染后端。</summary>
    public static RenderBackend CreateRenderer(bool preferGpu = false)
    {
        if (s_registered is { } reg)
            return reg.RendererFactory(preferGpu);

#if AWAUI_DESKTOP_WIN32
        return preferGpu ? AwAUI.Rhi.D3D11.D3D11Renderer.Create(preferGpu: true) : new SoftwareRenderBackend();
#elif AWAUI_DESKTOP_MACOS
        return preferGpu ? AwAUI.Rhi.Metal.MetalRenderer.Create(preferGpu: true) : new SoftwareRenderBackend();
#elif AWAUI_DESKTOP_X11
        return preferGpu ? AwAUI.Rhi.Gles.GlesRenderer.CreateDeferred(preferGpu: true) : new SoftwareRenderBackend();
#else
        return new SoftwareRenderBackend();
#endif
    }

#if AWAUI_DESKTOP_WIN32
    const string CompileTimeTargetOS = "Windows";
    const string CompileTimeBackendAssembly = "AwAUI.Win32";
#elif AWAUI_DESKTOP_MACOS
    const string CompileTimeTargetOS = "macOS";
    const string CompileTimeBackendAssembly = "AwAUI.MacOS";
#elif AWAUI_DESKTOP_X11
    const string CompileTimeTargetOS = "Linux";
    const string CompileTimeBackendAssembly = "AwAUI.X11";
#else
    const string CompileTimeTargetOS = "unsupported";
    const string CompileTimeBackendAssembly = "(none)";
#endif
}
