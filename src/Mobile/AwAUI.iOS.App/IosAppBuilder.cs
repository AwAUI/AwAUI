using System;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Rhi.Metal;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUI.iOS;

/// <summary>
/// iOS / iPadOS 应用构建器：启动 UIKit 消息循环，并在每次场景（或应用）就绪时挂载应用。
/// <code>
/// public static void Main(string[] args) => IosAppBuilder.Create().Run&lt;MainPage&gt;(args);
/// </code>
/// <para>
/// 默认值：Metal GPU 渲染（不可用时回退软件渲染；<see cref="UseSoftwareRenderer"/> 或 <c>--software</c> 参数强制软件渲染）、
/// 平台提供的系统字体、Fluent 主题（没有其他主题接管时）。样式表、字体、<c>ConfigureHost</c> 等配置与桌面
/// <c>AwAppBuilder</c> 相同（见 <see cref="AppBuilder{TSelf}"/>）。
/// </para>
/// <para>
/// <c>Run</c> 不会返回：它进入 <c>UIApplication.Main</c>。每次挂载都会新建应用实例与渲染后端，构建器的配置在挂载之间共享。
/// </para>
/// </summary>
public sealed class IosAppBuilder : AppBuilder<IosAppBuilder>
{
    bool _forceSoftware;

    IosAppBuilder()
    {
    }

    /// <summary>创建构建器。所有装配项都有默认值，见类型说明。</summary>
    public static IosAppBuilder Create() => new();

    /// <summary>强制软件渲染（不使用 Metal）。</summary>
    public IosAppBuilder UseSoftwareRenderer()
    {
        ThrowIfDisposed();
        _forceSoftware = true;
        return this;
    }

    /// <summary>最简入口：<typeparamref name="TRoot"/> 作为整个屏幕的主视图。</summary>
    public void Run<TRoot>(string[]? args = null, Action<WindowOptions>? configureWindow = null) where TRoot : Node, new()
        => RunCore(args, _ => CreateRootApplication<TRoot>(configureWindow));

    /// <summary>
    /// 主视图需要平台服务（触觉反馈、系统栏等）或渲染后端信息时使用：<paramref name="createMainView"/> 在每次挂载时、
    /// 平台与渲染后端就绪后调用。
    /// </summary>
    public void Run(string[] args, Func<AppHostContext, Node> createMainView)
    {
        if (createMainView is null) throw new ArgumentNullException(nameof(createMainView));
        RunCore(args, context => CreateRootApplication(() => createMainView(context)));
    }

    /// <summary>启动 <typeparamref name="TApp"/>；应用重写 <see cref="Application.CreateMainView"/> 或在初始化时设置主视图。</summary>
    public void Run<TApp>(params string[] args) where TApp : Application, new()
        => RunCore(args, static _ => new TApp());

    /// <summary>启动由 <paramref name="createApplication"/> 创建的应用；每次挂载创建一个新实例。</summary>
    public void RunApplication(Func<AppHostContext, Application> createApplication, params string[] args)
    {
        if (createApplication is null) throw new ArgumentNullException(nameof(createApplication));
        RunCore(args, createApplication);
    }

    void RunCore(string[]? args, Func<AppHostContext, Application> createApplication)
    {
        ThrowIfDisposed();
        args ??= Array.Empty<string>();
        bool software = _forceSoftware || Array.IndexOf(args, AppLaunchOptions.SoftwareRendererArgument) >= 0;
        IosApplication.Run(args, platform => Attach(platform, createApplication, args, software));
    }

    IDisposable Attach(IosPlatform platform, Func<AppHostContext, Application> createApplication, string[] args, bool software)
    {
        RunPlatformConfiguration(platform);
        RenderBackend? owned = null;
        RenderBackend renderer = Renderer ?? (owned = MetalRenderer.Create(preferGpu: !software));
        try
        {
            WindowImpl window = platform.CreateWindow(WindowOptions.Clone());
            IDisposable session = AttachSingleView(createApplication, window, platform, renderer, args);
            return new Session(session, owned);
        }
        catch
        {
            owned?.Dispose();
            throw;
        }
    }

    /// <summary>模拟器与电脑共用回环地址，直接连接；真机经 USB 转发（libimobiledevice 的 iproxy）。</summary>
    protected override string? DescribeRemoteDevToolsForwarding(int port) =>
        DescribeRemoteDevToolsForwarding(port, RemoteDevToolsForwarding.DefaultPath);

    protected override string? DescribeRemoteDevToolsForwarding(int port, string path) =>
        "simulator: connect " + RemoteDevToolsForwarding.Endpoint(port, path) + " directly; device: run `" + RemoteDevToolsForwarding.IProxy(port) + "` first";

    /// <summary>平台提供的系统字体（UIKit 字体目录不可直接枚举）。</summary>
    protected override FontCollection CreateFontCollection(PlatformBackend? platform) =>
        new() { SystemFonts = platform?.GetService<SystemFontProvider>() ?? SystemFonts.Default };

    sealed class Session(IDisposable session, RenderBackend? renderer) : IDisposable
    {
        public void Dispose()
        {
            session.Dispose();
            renderer?.Dispose();
        }
    }
}
