using System;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Rhi.Gles;
using AwAUI.Rhi.Vulkan;
using AwAUI.UI;

namespace AwAUI.Android;

/// <summary>
/// Android 应用构建器：把应用挂到 <see cref="AndroidPlatform"/> 的窗口上。通常不直接使用——继承
/// <see cref="AwAUIActivity"/> 即可，它在 <c>OnCreate</c> 中创建构建器并挂载。
/// <para>
/// 默认值：OpenGL ES 3 GPU 渲染（可通过 <see cref="UseVulkanRenderer"/> 选用 Vulkan，不可用时回退软件渲染）、系统字体、
/// Fluent 主题（没有其他主题接管时）。样式表、字体、<c>ConfigureHost</c> 等配置与桌面 <c>AwAppBuilder</c> 相同
/// （见 <see cref="AppBuilder{TSelf}"/>）。
/// </para>
/// </summary>
public sealed class AndroidAppBuilder : AppBuilder<AndroidAppBuilder>
{
    bool _forceSoftware;
    bool _preferVulkan;

    AndroidAppBuilder()
    {
    }

    /// <summary>创建构建器。所有装配项都有默认值，见类型说明。</summary>
    public static AndroidAppBuilder Create() => new();

    /// <summary>
    /// 选用 Vulkan（也可设置 <c>AWAUI_RENDERER=vulkan</c>）。首次创建窗口渲染目标时初始化设备，
    /// 失败时回退软件渲染并通过 <see cref="RenderBackend.Degraded"/> 报告原因。
    /// </summary>
    public AndroidAppBuilder UseVulkanRenderer()
    {
        ThrowIfDisposed();
        _preferVulkan = true;
        return this;
    }

    /// <summary>强制内置渲染器使用软件渲染，优先于 <see cref="UseVulkanRenderer"/>。</summary>
    public AndroidAppBuilder UseSoftwareRenderer()
    {
        ThrowIfDisposed();
        _forceSoftware = true;
        return this;
    }

    /// <summary>
    /// 挂载 <paramref name="createApplication"/> 创建的应用：在平台、渲染后端与文本引擎就绪后调用一次。
    /// 返回的会话结束应用并释放构建器为它创建的渲染后端。
    /// </summary>
    public IDisposable Attach(AndroidPlatform platform, Func<AppHostContext, Application> createApplication, string[]? args = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        if (createApplication is null) throw new ArgumentNullException(nameof(createApplication));
        ThrowIfDisposed();

        RunPlatformConfiguration(platform);
        RenderBackend? owned = null;
        RenderBackend renderer = Renderer ?? (owned = CreateRenderer());
        // 退回软件渲染时界面照常显示，只是每帧慢十几倍；不写日志就无从查起
        if (owned is not null) owned.Degraded += static message => global::Android.Util.Log.Warn("AwAUI", "renderer degraded: " + message);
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

    RenderBackend CreateRenderer()
    {
        string? environment = Environment.GetEnvironmentVariable(VulkanRenderer.EnvironmentVariable);
        return AndroidRendererSelection.Select(_forceSoftware, _preferVulkan, environment) switch
        {
            AndroidRendererKind.Software => new SoftwareRenderBackend(),
            AndroidRendererKind.Vulkan => VulkanRenderer.CreateDeferred(),
            _ => GlesRenderer.Create(),
        };
    }

    /// <summary>挂载 <typeparamref name="TRoot"/> 作为整个屏幕的主视图。</summary>
    public IDisposable Attach<TRoot>(AndroidPlatform platform) where TRoot : Node, new()
        => Attach(platform, static _ => CreateRootApplication<TRoot>());

    internal static Application ForView(Func<Node> createMainView) => CreateRootApplication(createMainView);

    /// <summary>模拟器与真机都经 adb 把电脑的端口转发到设备回环地址。</summary>
    protected override string? DescribeRemoteDevToolsForwarding(int port) =>
        DescribeRemoteDevToolsForwarding(port, RemoteDevToolsForwarding.DefaultPath);

    protected override string? DescribeRemoteDevToolsForwarding(int port, string path) =>
        "on the computer run `" + RemoteDevToolsForwarding.Adb(port) + "`, then connect " + RemoteDevToolsForwarding.Endpoint(port, path);

    sealed class Session(IDisposable session, RenderBackend? renderer) : IDisposable
    {
        public void Dispose()
        {
            session.Dispose();
            renderer?.Dispose();
        }
    }
}
