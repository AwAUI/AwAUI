using System;
using System.Collections;
using System.Collections.Generic;

namespace AwAUI.Extensions.DependencyInjection;

/// <summary>
/// 内置轻量容器的服务注册表（design/59 §3，D99）：零反射、NativeAOT 安全。
/// <para>
/// 实例只来自工厂委托 <c>Func&lt;IServiceProvider, T&gt;</c> 或现成实例；需要构造函数风格的语法糖时使用
/// <c>new()</c> 约束的泛型重载（编译期绑定无参构造函数，不做运行时构造函数发现）。
/// 同一服务类型多次注册时，单值解析取最后一次注册，<c>IEnumerable&lt;T&gt;</c> 按注册顺序返回全部。
/// </para>
/// <example>
/// <code>
/// var services = new AwAuiServiceCollection()
///     .AddSingleton&lt;IClock&gt;(_ =&gt; new SystemClock())
///     .AddScoped&lt;DocumentSession&gt;(sp =&gt; new DocumentSession(sp.GetRequiredService&lt;IClock&gt;()))
///     .AddTransient&lt;ExportJob, ExportJob&gt;();
/// using var provider = services.BuildServiceProvider();
/// </code>
/// </example>
/// </summary>
public sealed class AwAuiServiceCollection : IReadOnlyList<AwAuiServiceDescriptor>
{
    readonly List<AwAuiServiceDescriptor> _items = new();

    /// <summary>注册条目数。</summary>
    public int Count => _items.Count;

    /// <summary>按注册顺序读取条目。</summary>
    public AwAuiServiceDescriptor this[int index] => _items[index];

    /// <summary>追加一条注册。</summary>
    public AwAuiServiceCollection Add(AwAuiServiceDescriptor descriptor)
    {
        _items.Add(descriptor ?? throw new ArgumentNullException(nameof(descriptor)));
        return this;
    }

    /// <summary>仅当该服务类型尚无任何注册时追加（供库提供可被应用覆盖的默认实现）。</summary>
    public AwAuiServiceCollection TryAdd(AwAuiServiceDescriptor descriptor)
    {
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));
        if (!Contains(descriptor.ServiceType)) _items.Add(descriptor);
        return this;
    }

    /// <summary>是否已注册 <paramref name="serviceType"/>。</summary>
    public bool Contains(Type serviceType)
    {
        if (serviceType is null) throw new ArgumentNullException(nameof(serviceType));
        foreach (var item in _items)
            if (item.ServiceType == serviceType) return true;
        return false;
    }

    /// <summary>是否已注册 <typeparamref name="TService"/>。</summary>
    public bool Contains<TService>() where TService : class => Contains(typeof(TService));

    /// <summary>移除 <paramref name="serviceType"/> 的全部注册，返回移除条数。</summary>
    public int RemoveAll(Type serviceType)
    {
        if (serviceType is null) throw new ArgumentNullException(nameof(serviceType));
        return _items.RemoveAll(d => d.ServiceType == serviceType);
    }

    /// <summary>清空全部注册。</summary>
    public void Clear() => _items.Clear();

    // ------------------------------------------------------------ Singleton

    /// <summary>以工厂注册单例（首次解析时创建，随根容器释放）。</summary>
    public AwAuiServiceCollection AddSingleton<TService>(Func<IServiceProvider, TService> factory) where TService : class =>
        Add(AwAuiServiceDescriptor.Singleton(factory));

    /// <summary>以现成实例注册单例（调用方拥有该实例，容器不会释放它）。</summary>
    public AwAuiServiceCollection AddSingleton<TService>(TService instance) where TService : class =>
        Add(AwAuiServiceDescriptor.Singleton(instance));

    /// <summary>以 <typeparamref name="TImplementation"/> 的无参构造注册单例（编译期绑定，零反射）。</summary>
    public AwAuiServiceCollection AddSingleton<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService, new() =>
        Add(AwAuiServiceDescriptor.Singleton<TService>(static _ => new TImplementation()));

    /// <summary>以 <typeparamref name="TService"/> 自身的无参构造注册单例。</summary>
    public AwAuiServiceCollection AddSingleton<TService>() where TService : class, new() =>
        Add(AwAuiServiceDescriptor.Singleton(static _ => new TService()));

    // ------------------------------------------------------------ Scoped

    /// <summary>以工厂注册作用域服务（每个作用域一个实例，随作用域释放）。</summary>
    public AwAuiServiceCollection AddScoped<TService>(Func<IServiceProvider, TService> factory) where TService : class =>
        Add(AwAuiServiceDescriptor.Scoped(factory));

    /// <summary>以 <typeparamref name="TImplementation"/> 的无参构造注册作用域服务。</summary>
    public AwAuiServiceCollection AddScoped<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService, new() =>
        Add(AwAuiServiceDescriptor.Scoped<TService>(static _ => new TImplementation()));

    /// <summary>以 <typeparamref name="TService"/> 自身的无参构造注册作用域服务。</summary>
    public AwAuiServiceCollection AddScoped<TService>() where TService : class, new() =>
        Add(AwAuiServiceDescriptor.Scoped(static _ => new TService()));

    // ------------------------------------------------------------ Transient

    /// <summary>以工厂注册瞬态服务（每次解析新建；可释放实例由发起解析的作用域回收）。</summary>
    public AwAuiServiceCollection AddTransient<TService>(Func<IServiceProvider, TService> factory) where TService : class =>
        Add(AwAuiServiceDescriptor.Transient(factory));

    /// <summary>以 <typeparamref name="TImplementation"/> 的无参构造注册瞬态服务。</summary>
    public AwAuiServiceCollection AddTransient<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService, new() =>
        Add(AwAuiServiceDescriptor.Transient<TService>(static _ => new TImplementation()));

    /// <summary>以 <typeparamref name="TService"/> 自身的无参构造注册瞬态服务。</summary>
    public AwAuiServiceCollection AddTransient<TService>() where TService : class, new() =>
        Add(AwAuiServiceDescriptor.Transient(static _ => new TService()));

    // ------------------------------------------------------------ Build

    /// <summary>
    /// 构建根容器。构建时对注册表做快照，之后对本集合的修改不影响已构建的容器。
    /// </summary>
    public AwAuiServiceProvider BuildServiceProvider(AwAuiServiceProviderOptions? options = null) =>
        new(new ServiceRegistry(_items, options ?? new AwAuiServiceProviderOptions()));

    /// <inheritdoc />
    public IEnumerator<AwAuiServiceDescriptor> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>内置容器的构建选项。</summary>
public sealed class AwAuiServiceProviderOptions
{
    /// <summary>
    /// 是否校验作用域（默认 false）：开启后，从根容器解析 <see cref="AwAuiServiceLifetime.Scoped"/> 服务、
    /// 或在单例的构造链中消费作用域服务（"俘获依赖"）都会抛出 <see cref="InvalidOperationException"/>。
    /// 关闭时根容器被当作一个作用域，作用域服务在根上表现为单例。
    /// </summary>
    public bool ValidateScopes { get; set; }
}
