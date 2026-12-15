using System;
using System.Runtime.CompilerServices;
using AwAUI.Desktop;
using AwAUI.UI;

namespace AwAUI.Extensions.Hosting;

/// <summary>
/// <see cref="AwAppBuilder"/> 的 DI 与托管扩展（design/59 §3，D99）。
/// <para>
/// 接线方式：<c>UseServiceProvider / UseHosting / UseHost</c> 经 <see cref="AwAppBuilder.ConfigureHost(Action{UIHost})"/>
/// 把容器附加到每个窗口宿主（含独立 UI 线程窗口）；终结方法 <see cref="RunHosted{TApp}"/> 在
/// <see cref="Application.Initialize"/> 之前把容器附加到应用实例、同步启动托管服务，消息循环结束后逆序停止并释放宿主。
/// </para>
/// <example>
/// <code>
/// // 内置容器 + 托管服务
/// return AwAppBuilder.Create()
///     .UsePlatformDetect()
///     .UseHosting(h =&gt; h
///         .ConfigureServices(s =&gt; s.AddSingleton&lt;TodoRepository&gt;())
///         .AddHostedService&lt;SyncService&gt;())
///     .RunHosted&lt;App&gt;(args);
///
/// // 外部容器（Microsoft.Extensions.DependencyInjection）
/// var provider = services.BuildServiceProvider();
/// return AwAppBuilder.Create().UsePlatformDetect().UseServiceProvider(provider).RunHosted&lt;App&gt;(args);
/// </code>
/// </example>
/// <para>
/// 仍可使用普通的 <see cref="AwAppBuilder.Run{TApp}(string[])"/>：此时容器在第一个窗口宿主配置完成时才附加到应用、
/// 托管服务在那时启动并在 <see cref="ApplicationLifetime.Exit"/> 时停止，因此 <see cref="Application.Initialize"/> 与
/// 第一个窗口的首次构建还拿不到应用级容器。推荐使用 <see cref="RunHosted{TApp}"/>。
/// </para>
/// </summary>
public static class AwAppBuilderHostingExtensions
{
    static readonly ConditionalWeakTable<AwAppBuilder, HostingState> s_states = new();

    /// <summary>使用外部容器（例如 <c>Microsoft.Extensions.DependencyInjection</c> 构建的 <see cref="IServiceProvider"/>）；调用方拥有并负责释放它。</summary>
    public static AwAppBuilder UseServiceProvider(this AwAppBuilder builder, IServiceProvider services)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        Configure(builder, state => state.Services = services);
        return builder;
    }

    /// <summary>
    /// 配置并使用 <see cref="AwAuiHost"/>：宿主在运行时（<see cref="RunHosted{TApp}"/> 或首个窗口）才构建，
    /// 托管服务随应用启停，应用退出后宿主（含内置容器）被释放。
    /// </summary>
    public static AwAppBuilder UseHosting(this AwAppBuilder builder, Action<AwAuiHostBuilder> configure)
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        Configure(builder, state => state.HostFactory = () =>
        {
            var hostBuilder = new AwAuiHostBuilder();
            configure(hostBuilder);
            return hostBuilder.Build();
        });
        return builder;
    }

    /// <summary>使用调用方构建好的 <see cref="AwAuiHost"/>：托管服务随应用启停；宿主默认由调用方释放。</summary>
    /// <param name="builder">应用构建器。</param>
    /// <param name="host">尚未启动的宿主。</param>
    /// <param name="disposeOnExit">应用退出后是否释放宿主（默认 false）。</param>
    public static AwAppBuilder UseHost(this AwAppBuilder builder, AwAuiHost host, bool disposeOnExit = false)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        Configure(builder, state =>
        {
            state.Host = host;
            state.Services = host.Services;
            state.OwnsHost = disposeOnExit;
        });
        return builder;
    }

    /// <summary>
    /// 托管启动：创建 <typeparamref name="TApp"/>，附加应用级容器并启动托管服务后进入 <see cref="AwAppBuilder.RunApplication"/>，
    /// 退出后逆序停止托管服务。返回退出码。
    /// </summary>
    public static int RunHosted<TApp>(this AwAppBuilder builder, params string[] args) where TApp : Application, new()
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        return builder.RunHosted(new TApp(), args);
    }

    /// <summary>托管启动一个已构造好的应用实例；语义同 <see cref="RunHosted{TApp}"/>。</summary>
    public static int RunHosted(this AwAppBuilder builder, Application application, params string[] args)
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
                builder.Dispose();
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

    static void Configure(AwAppBuilder builder, Action<HostingState> apply)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (s_states.TryGetValue(builder, out _))
            throw new InvalidOperationException("A service provider or host has already been configured for this AwAppBuilder.");
        var state = new HostingState();
        apply(state);
        s_states.Add(builder, state);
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

        public void OnHostConfigured(UIHost uiHost)
        {
            IServiceProvider services;
            lock (this)
            {
                if (!Running && !_fallbackStarted) StartFallback();
                services = Services!;
            }
            ServiceProviderContext.Attach(uiHost, services);
        }

        /// <summary>
        /// 未经 <see cref="RunHosted{TApp}"/> 启动（普通 <c>Run&lt;TApp&gt;()</c>）时的退化路径：
        /// 首个窗口宿主配置时附加应用级容器、启动托管服务，并在生命周期退出时停止。
        /// 没有运行中的应用（<see cref="AwAppBuilder.CreateHost"/> 等无生命周期场景）时只附加窗口宿主，不启动托管服务。
        /// </summary>
        void StartFallback()
        {
            var host = EnsureHost();
            var application = Application.Current;
            if (application?.Lifetime is not { } lifetime) return;

            _fallbackStarted = true;
            if (!ServiceProviderContext.TryGet(application, out _)) ServiceProviderContext.Attach(application, Services!);
            if (host is null) return;

            host.Start();
            lifetime.Exit += _ =>
            {
                lock (this)
                {
                    try { host.Stop(); }
                    finally
                    {
                        ServiceProviderContext.Detach(application);
                        if (OwnsHost) host.Dispose();
                    }
                }
            };
        }
    }
}
