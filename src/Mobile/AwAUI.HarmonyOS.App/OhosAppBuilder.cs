using System;
using AwAUI.Graphics;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;
using AwAUI.Rhi.Gles;
using AwAUI.UI;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS NEXT 应用构建器：在 ArkTS <c>XComponent</c> 宿主调用导出的初始化函数时创建平台并挂载应用。
/// 应用只需导出一行入口：
/// <code>
/// [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
/// public static int Init(int width, int height, double density, OhosHostCallbacks* host) =>
///     OhosAppBuilder.Create().Init&lt;MainPage&gt;(width, height, density, host);
/// </code>
/// <para>
/// <see cref="OhosHostCallbacks"/> 是 HostShell / 项目模板宿主（<c>awaui_ohos_napi.cpp</c>）传入的回调表，
/// 平台经 <see cref="OhosHostCallbacksBridge"/> 获得消息框、剪贴板、分享、链接拉起、通知等宿主服务。
/// 只传唤醒回调（<c>delegate* unmanaged[Cdecl]&lt;void&gt;</c>）的重载适用于只做渲染的最小宿主，这些服务都不可用。
/// </para>
/// <para>
/// 默认值：OpenGL ES 3 GPU 渲染（不可用时回退软件渲染，<see cref="UseSoftwareRenderer"/> 强制软件渲染）、系统字体、
/// Fluent 主题（没有其他主题接管时）。样式表、字体、<c>ConfigureHost</c> 等配置与桌面 <c>AwAppBuilder</c> 相同
/// （见 <see cref="AppBuilder{TSelf}"/>）。
/// </para>
/// <para>
/// 同一时刻只有一个运行中的应用：再次初始化会先结束上一个（宿主重建 Surface 时会这样做），<see cref="Shutdown"/> 显式结束。
/// 初始化返回 0 表示成功、-1 表示失败，失败原因见 <see cref="LastInitError"/>。
/// </para>
/// </summary>
public sealed unsafe class OhosAppBuilder : AppBuilder<OhosAppBuilder>
{
    static readonly object s_gate = new();
    static Session? s_current;

    bool _forceSoftware;

    OhosAppBuilder()
    {
    }

    /// <summary>最近一次初始化失败的异常；成功初始化后清空。</summary>
    public static Exception? LastInitError { get; private set; }

    /// <summary>创建构建器。所有装配项都有默认值，见类型说明。</summary>
    public static OhosAppBuilder Create() => new();

    /// <summary>强制软件渲染（不使用 OpenGL ES）。</summary>
    public OhosAppBuilder UseSoftwareRenderer()
    {
        ThrowIfDisposed();
        _forceSoftware = true;
        return this;
    }

    /// <summary>最简入口：<typeparamref name="TRoot"/> 作为整个 XComponent 的主视图；<paramref name="host"/> 为宿主传入的回调表（可为 null）。</summary>
    public int Init<TRoot>(int width, int height, double density, OhosHostCallbacks* host) where TRoot : Node, new()
        => InitCore(width, height, density, CreateBridge(host), static _ => CreateRootApplication<TRoot>());

    /// <summary>主视图需要平台服务（设备类型、系统栏等）时使用：<paramref name="createMainView"/> 在平台与渲染后端就绪后调用。</summary>
    public int Init(int width, int height, double density, OhosHostCallbacks* host, Func<AppHostContext, Node> createMainView)
    {
        if (createMainView is null) throw new ArgumentNullException(nameof(createMainView));
        return InitCore(width, height, density, CreateBridge(host), context => CreateRootApplication(() => createMainView(context)));
    }

    /// <summary>启动 <paramref name="createApplication"/> 创建的应用（例如跨端共享的 <see cref="Application"/>）。</summary>
    public int InitApplication(int width, int height, double density, OhosHostCallbacks* host, Func<AppHostContext, Application> createApplication)
    {
        if (createApplication is null) throw new ArgumentNullException(nameof(createApplication));
        return InitCore(width, height, density, CreateBridge(host), createApplication);
    }

    /// <summary>只有唤醒回调的最小宿主：<typeparamref name="TRoot"/> 作为主视图，消息框、剪贴板、分享等宿主服务不可用。</summary>
    public int Init<TRoot>(int width, int height, double density, delegate* unmanaged[Cdecl]<void> wakeup) where TRoot : Node, new()
        => InitCore(width, height, density, CreateBridge(wakeup), static _ => CreateRootApplication<TRoot>());

    /// <summary>只有唤醒回调的最小宿主，见 <see cref="Init(int, int, double, OhosHostCallbacks*, Func{AppHostContext, Node})"/>。</summary>
    public int Init(int width, int height, double density, delegate* unmanaged[Cdecl]<void> wakeup, Func<AppHostContext, Node> createMainView)
    {
        if (createMainView is null) throw new ArgumentNullException(nameof(createMainView));
        return InitCore(width, height, density, CreateBridge(wakeup), context => CreateRootApplication(() => createMainView(context)));
    }

    /// <summary>只有唤醒回调的最小宿主，见 <see cref="InitApplication(int, int, double, OhosHostCallbacks*, Func{AppHostContext, Application})"/>。</summary>
    public int InitApplication(int width, int height, double density, delegate* unmanaged[Cdecl]<void> wakeup, Func<AppHostContext, Application> createApplication)
    {
        if (createApplication is null) throw new ArgumentNullException(nameof(createApplication));
        return InitCore(width, height, density, CreateBridge(wakeup), createApplication);
    }

    static OhosHostBridge CreateBridge(OhosHostCallbacks* host) =>
        host != null ? new OhosHostCallbacksBridge(host) : new DefaultOhosHostBridge();

    static OhosHostBridge CreateBridge(delegate* unmanaged[Cdecl]<void> wakeup) =>
        wakeup != null ? new NativeWakeupHostBridge(wakeup) : new DefaultOhosHostBridge();

    /// <summary>结束运行中的应用并释放平台；没有运行中的应用时什么也不做。</summary>
    public static void Shutdown()
    {
        Session? previous;
        lock (s_gate)
        {
            previous = s_current;
            s_current = null;
        }
        previous?.Dispose();
    }

    int InitCore(int width, int height, double density, OhosHostBridge bridge, Func<AppHostContext, Application> createApplication)
    {
        Shutdown();
        var session = new Session(this);
        try
        {
            ThrowIfDisposed();
            var platform = new OhosPlatform(bridge, width, height, density);
            session.Platform = platform;
            OhosNativeHost.Attach(platform);
            session.Attached = true;
            RunPlatformConfiguration(platform);

            RenderBackend renderer = Renderer ?? (session.OwnedRenderer = GlesRenderer.Create(preferGpu: !_forceSoftware));
            WindowImpl window = platform.CreateWindow(WindowOptions.Clone());
            session.Application = AttachSingleView(createApplication, window, platform, renderer, Array.Empty<string>());

            lock (s_gate) s_current = session;
            LastInitError = null;
            return 0;
        }
        catch (Exception ex)
        {
            LastInitError = ex;
            session.Dispose();
            return -1;
        }
    }

    /// <summary>模拟器与真机都经 hdc 把电脑的端口转发到设备回环地址。</summary>
    protected override string? DescribeRemoteDevToolsForwarding(int port) =>
        DescribeRemoteDevToolsForwarding(port, RemoteDevToolsForwarding.DefaultPath);

    protected override string? DescribeRemoteDevToolsForwarding(int port, string path) =>
        "on the computer run `" + RemoteDevToolsForwarding.Hdc(port) + "`, then connect " + RemoteDevToolsForwarding.Endpoint(port, path);

    sealed class NativeWakeupHostBridge(delegate* unmanaged[Cdecl]<void> wakeup) : OhosHostBridge
    {
        public override void RequestWakeup() => wakeup();
    }

    /// <summary>一次运行：应用会话、构建器创建的渲染后端、平台与构建器本身，按相反顺序释放。</summary>
    sealed class Session(OhosAppBuilder builder) : IDisposable
    {
        public OhosPlatform? Platform;
        public bool Attached;
        public RenderBackend? OwnedRenderer;
        public IDisposable? Application;

        public void Dispose()
        {
            try
            {
                Application?.Dispose();
                OwnedRenderer?.Dispose();
            }
            finally
            {
                if (Platform is not null)
                {
                    if (Attached) OhosNativeHost.Detach(Platform);
                    Platform.Dispose();
                }
                builder.Dispose();
            }
        }
    }
}
