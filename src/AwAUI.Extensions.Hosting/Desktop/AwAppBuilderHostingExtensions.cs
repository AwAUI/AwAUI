using System;
using System.Runtime.CompilerServices;
using AwAUI.UI;

namespace AwAUI.Extensions.Hosting;

/// <summary>
/// 应用构建器（<see cref="AppBuilder{TSelf}"/>：桌面、浏览器、iOS、Android、HarmonyOS）的 DI 与托管扩展（design/59 §3，D99）。
/// <para>
/// 接线方式：<c>UseServiceProvider / UseHosting / UseHost</c> 经 <c>ConfigureApplication</c> 在 <see cref="Application.Initialize"/>
/// 之前把容器附加到应用实例并启动托管服务，经 <c>ConfigureHost</c> 附加到每个窗口宿主（含独立 UI 线程窗口），
/// 应用退出（<see cref="ApplicationLifetime.Exit"/>）时逆序停止并释放宿主。因此普通的 <c>Run&lt;TApp&gt;()</c> / <c>Run&lt;TRoot&gt;()</c> /
/// 浏览器与移动端入口都直接可用；<see cref="RunHosted{TApp}"/> 额外保证消息循环结束后同步停止托管服务。
/// <c>UseHosting</c> 构建的内置容器默认注册全部平台服务（见 <see cref="PlatformServiceCollectionExtensions.AddPlatformServices"/>）。
/// </para>
/// <example>
/// <code>
/// // 内置容器 + 托管服务
/// return AwAppBuilder.Create()
///     .UseHosting(h =&gt; h
///         .ConfigureServices(s =&gt; s.AddSingleton&lt;TodoRepository&gt;())
///         .AddHostedService&lt;SyncService&gt;())
///     .RunHosted&lt;App&gt;(args);
///
/// // 外部容器（Microsoft.Extensions.DependencyInjection）
/// var provider = services.BuildServiceProvider();
/// return AwAppBuilder.Create().UseServiceProvider(provider).RunHosted&lt;App&gt;(args);
/// </code>
/// </example>
/// </summary>
public static class AwAppBuilderHostingExtensions
{
    static readonly ConditionalWeakTable<object, HostingState> s_states = new();

    /// <summary>使用外部容器（例如 <c>Microsoft.Extensions.DependencyInjection</c> 构建的 <see cref="IServiceProvider"/>）；调用方拥有并负责释放它。</summary>
    public static TSelf UseServiceProvider<TSelf>(this AppBuilder<TSelf> builder, IServiceProvider services) where TSelf : AppBuilder<TSelf>
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        Configure(builder, state => state.Services = services);
        return (TSelf)builder;
    }

    /// <summary>
    /// 配置并使用 <see cref="AwAuiHost"/>：宿主在运行时（<see cref="RunHosted{TApp}"/> 或首个窗口）才构建，
    /// 托管服务随应用启停，应用退出后宿主（含内置容器）被释放。
    /// </summary>
    public static TSelf UseHosting<TSelf>(this AppBuilder<TSelf> builder, Action<AwAuiHostBuilder> configure) where TSelf : AppBuilder<TSelf>
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        Configure(builder, state => state.HostFactory = () =>
        {
            var hostBuilder = new AwAuiHostBuilder();
            configure(hostBuilder);
            return hostBuilder.Build();
        });
        return (TSelf)builder;
    }

    /// <summary>使用调用方构建好的 <see cref="AwAuiHost"/>：托管服务随应用启停；宿主默认由调用方释放。</summary>
    /// <param name="builder">应用构建器。</param>
    /// <param name="host">尚未启动的宿主。</param>
    /// <param name="disposeOnExit">应用退出后是否释放宿主（默认 false）。</param>
    public static TSelf UseHost<TSelf>(this AppBuilder<TSelf> builder, AwAuiHost host, bool disposeOnExit = false) where TSelf : AppBuilder<TSelf>
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        Configure(builder, state =>
        {
            state.Host = host;
            state.Services = host.Services;
            state.OwnsHost = disposeOnExit;
        });
        return (TSelf)builder;
    }

    /// <summary>
    /// 托管启动（桌面）：创建 <typeparamref name="TApp"/>，附加应用级容器并启动托管服务后进入 <see cref="IApplicationRunner.RunApplication"/>，
    /// 退出后逆序停止托管服务。返回退出码。
    /// </summary>
    public static int RunHosted<TApp>(this IApplicationRunner builder, params string[] args) where TApp : Application, new()
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        return builder.RunHosted(new TApp(), args);
    }

    /// <summary>托管启动一个已构造好的应用实例；语义同 <see cref="RunHosted{TApp}"/>。</summary>
    public static int RunHosted(this IApplicationRunner builder, Application application, params string[] args)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (application is null) throw new ArgumentNullException(nameof(application));
        if (!s_states.TryGetValue(builder, out var state))
            throw new InvalidOperationException("RunHosted requires UseServiceProvider(...), UseHosting(...) or UseHost(...) to be configured first.");

        AwAuiHost? host;
        IServiceProvider services;
        lock (state)
        {
            if (state.Running) throw new InvalidOperationException("The hosted application is already running.");
            host = state.EnsureHost();
            services = state.Services!;
            state.Running = true;
        }

        ServiceProviderContext.Attach(application, services);
        try
        {
            try
            {
                // 在 Application.Initialize 之前启动：初始化代码与首个窗口即可使用托管服务准备好的状态。
                host?.Start();
            }
            catch
            {
                (builder as IDisposable)?.Dispose();
                throw;
            }

            int exitCode;
            try
            {
                exitCode = builder.RunApplication(application, args);
            }
            catch
            {
                // 主异常优先：停止失败不覆盖应用异常。
                try { host?.Stop(); }
                catch { }
                throw;
            }
            host?.Stop();
            return exitCode;
        }
        finally
        {
            ServiceProviderContext.Detach(application);
            lock (state)
            {
                state.Running = false;
                if (state.OwnsHost) host?.Dispose();
            }
        }
    }

    static void Configure<TSelf>(AppBuilder<TSelf> builder, Action<HostingState> apply) where TSelf : AppBuilder<TSelf>
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (s_states.TryGetValue(builder, out _))
            throw new InvalidOperationException("A service provider or host has already been configured for this builder.");
        var state = new HostingState();
        apply(state);
        s_states.Add(builder, state);
        builder.ConfigureApplication(state.OnApplicationPrepared);
        builder.ConfigureHost(state.OnHostConfigured);
    }

    /// <summary>单个构建器的托管状态（窗口宿主可能在独立 UI 线程上配置，读写都在 lock(this) 下）。</summary>
    sealed class HostingState
    {
        public IServiceProvider? Services;
        public Func<AwAuiHost>? HostFactory;
        public AwAuiHost? Host;
        public bool OwnsHost;
        public bool Running;
        bool _fallbackStarted;

        public AwAuiHost? EnsureHost()
        {
            if (Host is null && HostFactory is { } factory)
            {
                HostFactory = null;
                Host = factory();
                Services = Host.Services;
                OwnsHost = true;
            }
            return Host;
        }

        Application? _application;
        bool _exitHooked;

        /// <summary>应用初始化之前（未经 <see cref="RunHosted{TApp}"/>）：附加应用级容器并启动托管服务。</summary>
        public void OnApplicationPrepared(Application application)
        {
            lock (this)
            {
                if (Running || _fallbackStarted) return;
                _application = application;
                StartFallback(application);
            }
        }

        public void OnHostConfigured(UIHost uiHost)
        {
            IServiceProvider services;
            lock (this)
            {
                if (!Running && !_fallbackStarted && Application.Current is { Lifetime: not null } current) StartFallback(current);
                if (!Running) HookExit();
                services = Services!;
            }
            ServiceProviderContext.Attach(uiHost, services);
        }

        /// <summary>
        /// 未经 <see cref="RunHosted{TApp}"/> 启动（普通 <c>Run&lt;TApp&gt;()</c>、浏览器与移动端入口）时：附加应用级容器、启动托管服务，
        /// 并在生命周期退出时停止（生命周期在单视图平台上稍后才附加，见 <see cref="HookExit"/>）。
        /// </summary>
        void StartFallback(Application application)
        {
            var host = EnsureHost();
            _fallbackStarted = true;
            _application = application;
            if (!ServiceProviderContext.TryGet(application, out _)) ServiceProviderContext.Attach(application, Services!);
            host?.Start();
            HookExit();
        }

        void HookExit()
        {
            if (_exitHooked || !_fallbackStarted || _application?.Lifetime is not { } lifetime) return;
            _exitHooked = true;
            var application = _application;
            var host = Host;
            lifetime.Exit += _ =>
            {
                lock (this)
                {
                    try { host?.Stop(); }
                    finally
                    {
                        ServiceProviderContext.Detach(application);
                        if (OwnsHost) host?.Dispose();
                    }
                }
            };
        }
    }
}
