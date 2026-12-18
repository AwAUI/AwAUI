using System;
using System.Collections.Generic;
using AwAUI.Extensions.DependencyInjection;

namespace AwAUI.Extensions.Hosting;

/// <summary>
/// <see cref="AwAuiHost"/> 的构建器（design/59 §3，D99）：注册服务与托管服务，选择内置容器或外部容器。
/// <para>
/// 默认用内置容器（<see cref="Services"/> → <see cref="AwAuiServiceCollection.BuildServiceProvider"/>）；
/// 也可经 <see cref="UseServiceProvider"/> 直接接入外部容器（例如 <c>Microsoft.Extensions.DependencyInjection</c> 构建的
/// <see cref="IServiceProvider"/>），或经 <see cref="UseServiceProviderFactory"/> 把 <see cref="Services"/> 中的注册转交给外部容器。
/// 托管服务不进入容器，由宿主经工厂创建并拥有，因此对任何容器都可用。
/// </para>
/// <example>
/// <code>
/// var host = AwAuiHost.CreateBuilder()
///     .ConfigureServices(s =&gt; s.AddSingleton&lt;IClock, SystemClock&gt;())
///     .AddHostedService(sp =&gt; new SyncService(sp.GetRequiredService&lt;IClock&gt;()))
///     .Build();
/// </code>
/// </example>
/// </summary>
public sealed class AwAuiHostBuilder
{
    readonly List<HostedServiceRegistration> _hostedServices = new();
    Func<AwAuiServiceCollection, IServiceProvider>? _providerFactory;
    IServiceProvider? _externalProvider;
    bool _ownsExternalProvider;
    TimeSpan _shutdownTimeout = TimeSpan.FromSeconds(10);
    bool _built;

    /// <summary>创建构建器。</summary>
    public AwAuiHostBuilder()
    {
    }

    /// <summary>内置容器的服务注册表（使用外部容器时仅在 <see cref="UseServiceProviderFactory"/> 中有意义）。</summary>
    public AwAuiServiceCollection Services { get; } = new();

    /// <summary>
    /// 构建内置容器时是否注册平台服务（<see cref="PlatformServiceCollectionExtensions.AddPlatformServices"/>）。默认 true；
    /// 自行注册的同类型服务优先。使用外部容器或 <see cref="UseServiceProviderFactory"/> 时请自行调用。
    /// </summary>
    public bool RegisterPlatformServices { get; set; } = true;

    /// <summary>内置容器的构建选项。</summary>
    public AwAuiServiceProviderOptions ServiceProviderOptions { get; } = new();

    /// <summary>停止托管服务的总超时（默认 10 秒）；超时后传给 <see cref="AwAuiHostedService.StopAsync"/> 的令牌被取消。</summary>
    public TimeSpan ShutdownTimeout
    {
        get => _shutdownTimeout;
        set
        {
            if (value < TimeSpan.Zero && value != System.Threading.Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(value));
            _shutdownTimeout = value;
        }
    }

    /// <summary>配置内置容器的服务注册。</summary>
    public AwAuiHostBuilder ConfigureServices(Action<AwAuiServiceCollection> configure)
    {
        ThrowIfBuilt();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        configure(Services);
        return this;
    }

    /// <summary>
    /// 使用外部构建好的容器（例如 <c>Microsoft.Extensions.DependencyInjection</c> 的 <c>BuildServiceProvider()</c> 结果）。
    /// <see cref="Services"/> 中的注册此时被忽略。
    /// </summary>
    /// <param name="services">外部容器。</param>
    /// <param name="disposeWithHost">宿主释放时是否一并释放它（默认 false：调用方拥有外部容器）。</param>
    public AwAuiHostBuilder UseServiceProvider(IServiceProvider services, bool disposeWithHost = false)
    {
        ThrowIfBuilt();
        _externalProvider = services ?? throw new ArgumentNullException(nameof(services));
        _ownsExternalProvider = disposeWithHost;
        _providerFactory = null;
        return this;
    }

    /// <summary>
    /// 由自定义工厂把 <see cref="Services"/> 构建成任意 <see cref="IServiceProvider"/>（例如逐条转交给外部容器）。
    /// 工厂产出的容器归宿主所有，宿主释放时释放它。
    /// </summary>
    public AwAuiHostBuilder UseServiceProviderFactory(Func<AwAuiServiceCollection, IServiceProvider> factory)
    {
        ThrowIfBuilt();
        _providerFactory = factory ?? throw new ArgumentNullException(nameof(factory));
        _externalProvider = null;
        _ownsExternalProvider = false;
        return this;
    }

    /// <summary>注册托管服务：构建宿主时用最终容器调用 <paramref name="factory"/> 创建，实例归宿主所有（宿主释放时释放）。</summary>
    public AwAuiHostBuilder AddHostedService<THostedService>(Func<IServiceProvider, THostedService> factory) where THostedService : AwAuiHostedService
    {
        ThrowIfBuilt();
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        _hostedServices.Add(new HostedServiceRegistration(factory, null));
        return this;
    }

    /// <summary>以无参构造注册托管服务（编译期绑定，零反射），实例归宿主所有。</summary>
    public AwAuiHostBuilder AddHostedService<THostedService>() where THostedService : AwAuiHostedService, new() =>
        AddHostedService(static _ => new THostedService());

    /// <summary>注册现成的托管服务实例（调用方拥有，宿主不释放它）。</summary>
    public AwAuiHostBuilder AddHostedService(AwAuiHostedService instance)
    {
        ThrowIfBuilt();
        if (instance is null) throw new ArgumentNullException(nameof(instance));
        _hostedServices.Add(new HostedServiceRegistration(null, instance));
        return this;
    }

    /// <summary>构建宿主：创建容器并按注册顺序创建托管服务（尚未启动）。构建器只能构建一次。</summary>
    public AwAuiHost Build()
    {
        ThrowIfBuilt();
        _built = true;

        IServiceProvider provider;
        bool ownsProvider;
        if (_externalProvider is not null)
        {
            provider = _externalProvider;
            ownsProvider = _ownsExternalProvider;
        }
        else if (_providerFactory is not null)
        {
            provider = _providerFactory(Services) ?? throw new InvalidOperationException("The service provider factory returned null.");
            ownsProvider = true;
        }
        else
        {
            if (RegisterPlatformServices) Services.AddPlatformServices();
            provider = Services.BuildServiceProvider(ServiceProviderOptions);
            ownsProvider = true;
        }

        var hosted = new List<AwAuiHostedService>(_hostedServices.Count);
        var owned = new List<AwAuiHostedService>();
        try
        {
            foreach (var registration in _hostedServices)
            {
                if (registration.Instance is { } instance)
                {
                    hosted.Add(instance);
                    continue;
                }
                var created = registration.Factory!(provider) ?? throw new InvalidOperationException("A hosted service factory returned null.");
                hosted.Add(created);
                owned.Add(created);
            }
        }
        catch
        {
            AwAuiHost.DisposeQuietly(owned, ownsProvider ? provider : null);
            throw;
        }

        return new AwAuiHost(provider, ownsProvider, hosted, owned, _shutdownTimeout);
    }

    void ThrowIfBuilt()
    {
        if (_built) throw new InvalidOperationException("The host has already been built; AwAuiHostBuilder is single-use.");
    }

    sealed class HostedServiceRegistration
    {
        public HostedServiceRegistration(Func<IServiceProvider, AwAuiHostedService>? factory, AwAuiHostedService? instance)
        {
            Factory = factory;
            Instance = instance;
        }

        public Func<IServiceProvider, AwAuiHostedService>? Factory { get; }

        public AwAuiHostedService? Instance { get; }
    }
}
