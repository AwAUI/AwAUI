using System;
using System.Collections.Generic;

namespace AwAUI.Extensions.DependencyInjection;

/// <summary>服务生命周期（design/59 §3，D99）。</summary>
public enum AwAuiServiceLifetime
{
    /// <summary>根容器内唯一实例：首次解析时创建（线程安全），随根容器释放。</summary>
    Singleton = 0,

    /// <summary>每个作用域内唯一实例：随所属作用域释放；根容器本身也是一个作用域。</summary>
    Scoped = 1,

    /// <summary>每次解析都创建新实例；可释放的实例由发起解析的作用域跟踪并在其释放时回收。</summary>
    Transient = 2,
}

/// <summary>
/// 一条服务注册：服务类型、生命周期，以及工厂委托或现成实例二选一。
/// <para>
/// 容器不做任何基于反射的构造函数激活：实例只来自 <see cref="Factory"/> 或 <see cref="Instance"/>，
/// 因此在裁剪与 NativeAOT 下零警告。描述只能经泛型工厂方法创建，以便在编译期捕获 <c>IEnumerable&lt;T&gt;</c> 的数组形状。
/// </para>
/// </summary>
public sealed class AwAuiServiceDescriptor
{
    AwAuiServiceDescriptor(Type serviceType, AwAuiServiceLifetime lifetime, Func<IServiceProvider, object>? factory, object? instance, ServiceTypeShape shape)
    {
        ServiceType = serviceType;
        Lifetime = lifetime;
        Factory = factory;
        Instance = instance;
        Shape = shape;
    }

    /// <summary>注册的服务类型（解析键）。</summary>
    public Type ServiceType { get; }

    /// <summary>生命周期。</summary>
    public AwAuiServiceLifetime Lifetime { get; }

    /// <summary>创建实例的工厂；以现成实例注册时为 null。</summary>
    public Func<IServiceProvider, object>? Factory { get; }

    /// <summary>以现成实例注册的单例（容器不负责释放它）；以工厂注册时为 null。</summary>
    public object? Instance { get; }

    /// <summary>编译期捕获的服务类型形状：构造强类型数组以支持 <c>IEnumerable&lt;T&gt;</c> 解析。</summary>
    internal ServiceTypeShape Shape { get; }

    /// <summary>以工厂注册单例。</summary>
    public static AwAuiServiceDescriptor Singleton<TService>(Func<IServiceProvider, TService> factory) where TService : class =>
        Create(AwAuiServiceLifetime.Singleton, factory);

    /// <summary>以现成实例注册单例（调用方拥有该实例，容器释放时不会释放它）。</summary>
    public static AwAuiServiceDescriptor Singleton<TService>(TService instance) where TService : class =>
        new(typeof(TService), AwAuiServiceLifetime.Singleton, null, instance ?? throw new ArgumentNullException(nameof(instance)), ServiceTypeShape<TService>.Instance);

    /// <summary>以工厂注册作用域服务。</summary>
    public static AwAuiServiceDescriptor Scoped<TService>(Func<IServiceProvider, TService> factory) where TService : class =>
        Create(AwAuiServiceLifetime.Scoped, factory);

    /// <summary>以工厂注册瞬态服务。</summary>
    public static AwAuiServiceDescriptor Transient<TService>(Func<IServiceProvider, TService> factory) where TService : class =>
        Create(AwAuiServiceLifetime.Transient, factory);

    /// <summary>按生命周期以工厂注册服务。</summary>
    public static AwAuiServiceDescriptor Describe<TService>(AwAuiServiceLifetime lifetime, Func<IServiceProvider, TService> factory) where TService : class =>
        Create(lifetime, factory);

    static AwAuiServiceDescriptor Create<TService>(AwAuiServiceLifetime lifetime, Func<IServiceProvider, TService> factory) where TService : class
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        if (lifetime is < AwAuiServiceLifetime.Singleton or > AwAuiServiceLifetime.Transient)
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        return new AwAuiServiceDescriptor(typeof(TService), lifetime, factory, null, ServiceTypeShape<TService>.Instance);
    }

    /// <inheritdoc />
    public override string ToString() =>
        ServiceType.Name + " (" + Lifetime + (Instance is not null ? ", instance)" : ", factory)");
}

/// <summary>服务类型形状：在泛型注册点捕获 <c>T[]</c> 的构造方式，避免运行时 <c>Array.CreateInstance</c> / <c>MakeGenericType</c>。</summary>
internal abstract class ServiceTypeShape
{
    /// <summary><c>IEnumerable&lt;T&gt;</c> 的封闭类型（解析键）。</summary>
    public abstract Type EnumerableType { get; }

    /// <summary>用已解析的实例构造强类型数组 <c>T[]</c>。</summary>
    public abstract object CreateArray(IReadOnlyList<object> items);
}

internal sealed class ServiceTypeShape<T> : ServiceTypeShape where T : class
{
    public static readonly ServiceTypeShape<T> Instance = new();

    public override Type EnumerableType => typeof(IEnumerable<T>);

    public override object CreateArray(IReadOnlyList<object> items)
    {
        if (items.Count == 0) return Array.Empty<T>();
        var array = new T[items.Count];
        for (int i = 0; i < array.Length; i++) array[i] = (T)items[i];
        return array;
    }
}
