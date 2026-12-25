using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.UI;

namespace AwAUI.Desktop;

/// <summary>
/// 桌面平台与渲染后端工厂。
/// <para>
/// 优先使用运行时通过 <see cref="Register"/> 注册的后端（由 <c>AwAUI.Desktop.Windows / macOS / Linux</c>
/// 注入应用程序集的启动注册钩子）；仓库内的示例与冒烟测试走同一条注册路径，
/// 只有在显式传入 <c>AwAUIDesktopTargetOS</c> 构建时才回退到编译期静态选择的后端。
/// 命令行含 <c>--headless</c> 或环境变量 <c>AWAUI_PLATFORM=headless</c> 时，改用无窗口离屏后端搭配软件渲染。
/// </para>
/// </summary>
public static class DesktopPlatform
{
    public const string GpuRendererSwitchName = "AwAUI.Desktop.GpuRenderer.Enabled";
    public const string HeadlessSwitchName = "AwAUI.Desktop.Headless.Enabled";

    /// <summary>
    /// GPU 渲染后端裁剪开关 <c>AwAUI.Desktop.GpuRenderer.Enabled</c>（默认 <c>true</c>）。
    /// 纯软件渲染的 NativeAOT 发布设为 <c>false</c> 时，可由 ILLink / ILC 彻底裁剪平台 GPU RHI 与着色器字节码。
    /// </summary>
    [FeatureSwitchDefinition(GpuRendererSwitchName)]
    public static bool IsGpuRendererEnabled { get; } =
        !AppContext.TryGetSwitch(GpuRendererSwitchName, out bool enabled) || enabled;

    /// <summary>
    /// 无窗口离屏后端裁剪开关 <c>AwAUI.Desktop.Headless.Enabled</c>（默认 <c>true</c>）。
    /// <c>SizeOptimized</c> 预设或显式设置 <c>AwAUIHeadless=false</c> 时为 <c>false</c>，由裁剪器去掉 <c>AwAUI.Headless</c>。
    /// </summary>
    [FeatureSwitchDefinition(HeadlessSwitchName)]
    public static bool IsHeadlessEnabled { get; } =
        !AppContext.TryGetSwitch(HeadlessSwitchName, out bool enabled) || enabled;

    static bool UseHeadless => IsHeadlessEnabled && AppLaunchOptions.HeadlessRequested;

    /// <summary>
    /// Linux 下应用自行绘制窗口标题栏与装饰（如 <see cref="WindowDecorations.ExtendClientArea"/> /
    /// <see cref="WindowDecorations.None"/>）时设为 <c>true</c>：在 GNOME / Mutter 等不提供服务端装饰协议
    /// （<c>zxdg_decoration_manager_v1</c>）的 Wayland 会话中优先保留原生 Wayland，不再为系统标题栏回退 X11。
    /// 显式设置的环境变量 <c>AWAUI_LINUX_BACKEND=framebuffer|fbdev|x11|wayland</c> 仍始终优先；其他平台上为空操作。
    /// </summary>
    public static bool PreferWaylandWithoutServerDecorations { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static PlatformBackend CreateHeadlessPlatform() => new AwAUI.Headless.HeadlessPlatform();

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

    /// <summary>当前生效的目标平台名（如 <c>Windows</c>、<c>macOS</c>、<c>Linux</c>、<c>Headless</c> 或 <c>unsupported</c>）。</summary>
    public static string TargetOS => UseHeadless ? "Headless" : s_registered?.TargetOS ?? CompileTimeTargetOS;

    /// <summary>当前生效的平台程序集名（诊断与错误信息使用）。</summary>
    public static string BackendAssembly => UseHeadless ? "AwAUI.Headless" : s_registered?.BackendAssembly ?? CompileTimeBackendAssembly;

    /// <summary>创建当前目标平台的窗口后端。</summary>
    public static PlatformBackend Create()
    {
        if (UseHeadless)
            return CreateHeadlessPlatform();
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

    /// <summary>
    /// 创建当前目标平台的渲染后端。<paramref name="preferGpu"/> 为 true 时仍会在以下情况得到软件渲染：
    /// GPU 裁剪开关关闭（MSBuild 属性 <c>AwAUIGpuRenderer=false</c>）、进程参数含 <c>--software</c>、
    /// 或 <c>AWAUI_RENDERER=software</c>（见 <see cref="AppLaunchOptions"/>）。
    /// </summary>
    public static RenderBackend CreateRenderer(bool preferGpu = false)
    {
        if (UseHeadless)
            return new SoftwareRenderBackend();
        bool useGpu = IsGpuRendererEnabled && preferGpu && !AppLaunchOptions.SoftwareRendererRequested;
        if (s_registered is { } reg)
            return reg.RendererFactory(useGpu);

#if AWAUI_DESKTOP_WIN32
        return useGpu ? AwAUI.Rhi.D3D11.D3D11Renderer.CreateDeferred(preferGpu: true) : new SoftwareRenderBackend();
#elif AWAUI_DESKTOP_MACOS
        return useGpu ? AwAUI.Rhi.Metal.MetalRenderer.Create(preferGpu: true) : new SoftwareRenderBackend();
#elif AWAUI_DESKTOP_X11
        return useGpu ? AwAUI.Rhi.Gles.GlesRenderer.CreateDeferred(preferGpu: true) : new SoftwareRenderBackend();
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
