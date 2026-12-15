using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Extensions.DependencyInjection;

/// <summary>
/// 内置轻量容器的根容器 / 作用域（design/59 §3，D99），实现 BCL <see cref="IServiceProvider"/>。
/// <para>
/// 根容器由 <see cref="AwAuiServiceCollection.BuildServiceProvider"/> 创建，<see cref="CreateScope"/> 派生作用域（作用域是扁平的：
/// 从任何作用域再调用 <see cref="CreateScope"/> 都直接挂在根下）。单例的工厂总是收到根容器，作用域 / 瞬态服务的工厂收到发起解析的作用域。
/// </para>
/// <para>
/// 线程安全：单例与作用域实例按注册条目逐个加锁创建（双重检查），锁的获取顺序沿依赖边，因此无环依赖图不会死锁；
/// 同一线程上的循环依赖在进入工厂之前被检测出来并抛出包含完整路径的 <see cref="InvalidOperationException"/>。
/// </para>
/// <para>
/// 释放：容器只释放它自己通过工厂创建的 <see cref="IDisposable"/> / <see cref="IAsyncDisposable"/> 实例，按创建的逆序；
/// 以现成实例注册的单例由调用方负责。同步 <see cref="Dispose"/> 遇到只实现 <see cref="IAsyncDisposable"/> 的实例时会同步等待它完成。
/// </para>
/// </summary>
public sealed class AwAuiServiceProvider : IServiceProvider, IDisposable, IAsyncDisposable
{
    [ThreadStatic] static List<ServiceEntry>? t_resolving;

    readonly ServiceRegistry _registry;
    readonly AwAuiServiceProvider _root;
    readonly InstanceSlot?[] _slots;
    readonly object _sync = new();
    List<object>? _disposables;
    volatile bool _disposed;

    internal AwAuiServiceProvider(ServiceRegistry registry)
    {
        _registry = registry;
        _root = this;
        _slots = new InstanceSlot?[registry.EntryCount];
    }

    AwAuiServiceProvider(AwAuiServiceProvider root)
    {
        _registry = root._registry;
        _root = root;
        _slots = new InstanceSlot?[_registry.EntryCount];
    }

    /// <summary>是否为根容器（而非 <see cref="CreateScope"/> 派生的作用域）。</summary>
    public bool IsRootScope => ReferenceEquals(_root, this);

    /// <summary>所属根容器（根容器返回自身）。</summary>
    public AwAuiServiceProvider Root => _root;

    /// <summary>是否已释放。</summary>
    public bool IsDisposed => _disposed;

    /// <summary>创建一个新作用域：作用域服务在其中各自唯一，释放作用域时回收它创建的实例。</summary>
    public AwAuiServiceProvider CreateScope()
    {
        ThrowIfDisposed();
        _root.ThrowIfDisposed();
        return new AwAuiServiceProvider(_root);
    }

    /// <summary>
    /// 解析服务；未注册时返回 null。
    /// <para>
    /// 内建可解析类型：<see cref="IServiceProvider"/> / <see cref="AwAuiServiceProvider"/>（返回当前作用域自身），
    /// 以及任何已注册服务 <c>T</c> 的 <c>IEnumerable&lt;T&gt;</c>（按注册顺序返回 <c>T[]</c>）。
    /// 未注册任何实现的 <c>IEnumerable&lt;T&gt;</c> 经本方法返回 null（零反射下无法凭 <see cref="Type"/> 构造空数组），
    /// 泛型扩展 <see cref="AwAuiServiceProviderExtensions.GetServices{T}"/> 会把它规范为空数组。
    /// </para>
    /// </summary>
    public object? GetService(Type serviceType)
    {
        if (serviceType is null) throw new ArgumentNullException(nameof(serviceType));
        ThrowIfDisposed();

        if (_registry.TryGetEntries(serviceType, out var entries))
            return Resolve(entries[entries.Length - 1]);

        if (serviceType == typeof(IServiceProvider) || serviceType == typeof(AwAuiServiceProvider))
            return this;

        if (_registry.TryGetEnumerable(serviceType, out var shape, out var all))
        {
            var items = new object[all.Length];
            for (int i = 0; i < all.Length; i++) items[i] = Resolve(all[i]);
            return shape.CreateArray(items);
        }

        return null;
    }

    object Resolve(ServiceEntry entry)
    {
        var descriptor = entry.Descriptor;
        switch (descriptor.Lifetime)
        {
            case AwAuiServiceLifetime.Singleton:
                if (descriptor.Instance is { } instance) return instance;
                return _root.GetOrCreate(entry);

            case AwAuiServiceLifetime.Scoped:
                if (_registry.Options.ValidateScopes) ValidateScopedResolution(entry);
                return GetOrCreate(entry);

            default:
                return Create(entry, track: true);
        }
    }

    void ValidateScopedResolution(ServiceEntry entry)
    {
        var stack = t_resolving;
        if (stack is not null)
        {
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                var owner = stack[i].Descriptor;
                if (owner.Lifetime == AwAuiServiceLifetime.Singleton)
                    throw new InvalidOperationException(
                        "Cannot consume scoped service '" + entry.Descriptor.ServiceType.FullName + "' from singleton '" + owner.ServiceType.FullName + "'.");
            }
        }
        if (IsRootScope)
            throw new InvalidOperationException(
                "Cannot resolve scoped service '" + entry.Descriptor.ServiceType.FullName + "' from the root provider; create a scope with CreateScope().");
    }

    /// <summary>在本作用域（单例时为根）上按条目取得或创建唯一实例。</summary>
    object GetOrCreate(ServiceEntry entry)
    {
        var slot = Volatile.Read(ref _slots[entry.Index]);
        if (slot is null)
        {
            Interlocked.CompareExchange(ref _slots[entry.Index], new InstanceSlot(), null);
            slot = _slots[entry.Index]!;
        }
        if (slot.Created) return slot.Value!;

        // 先查环再进锁：Monitor 可重入，同线程循环依赖若不提前拦截会无限递归。
        EnterResolution(entry);
        try
        {
            lock (slot)
            {
                if (slot.Created) return slot.Value!;
                ThrowIfDisposed();
                var value = Invoke(entry);
                TrackDisposable(value);
                slot.Value = value;
                slot.Created = true;
                return value;
            }
        }
        finally
        {
            ExitResolution();
        }
    }

    object Create(ServiceEntry entry, bool track)
    {
        EnterResolution(entry);
        try
        {
            var value = Invoke(entry);
            if (track) TrackDisposable(value);
            return value;
        }
        finally
        {
            ExitResolution();
        }
    }

    object Invoke(ServiceEntry entry)
    {
        var factory = entry.Descriptor.Factory!;
        // 单例工厂总是拿到根容器（与 Microsoft.Extensions.DependencyInjection 一致），避免单例意外俘获某个作用域。
        return factory(this) ?? throw new InvalidOperationException(
            "The factory registered for service '" + entry.Descriptor.ServiceType.FullName + "' returned null.");
    }

    static void EnterResolution(ServiceEntry entry)
    {
        var stack = t_resolving ??= new List<ServiceEntry>();
        int at = stack.IndexOf(entry);
        if (at >= 0)
        {
            var path = new StringBuilder();
            for (int i = at; i < stack.Count; i++)
                path.Append(stack[i].Descriptor.ServiceType.FullName).Append(" -> ");
            path.Append(entry.Descriptor.ServiceType.FullName);
            throw new InvalidOperationException(
                "A circular dependency was detected while resolving service '" + entry.Descriptor.ServiceType.FullName + "': " + path + ".");
        }
        stack.Add(entry);
    }

    static void ExitResolution()
    {
        var stack = t_resolving!;
        stack.RemoveAt(stack.Count - 1);
    }

    void TrackDisposable(object value)
    {
        if (value is not IDisposable && value is not IAsyncDisposable) return;
        bool disposedMeanwhile;
        lock (_sync)
        {
            disposedMeanwhile = _disposed;
            if (!disposedMeanwhile) (_disposables ??= new List<object>()).Add(value);
        }
        if (disposedMeanwhile)
        {
            // 构造期间容器已被释放：新实例无人接管，立即回收后报告。
            DisposeOne(value);
            throw new ObjectDisposedException(nameof(AwAuiServiceProvider));
        }
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AwAuiServiceProvider));
    }

    List<object>? BeginDispose()
    {
        lock (_sync)
        {
            if (_disposed) return null;
            _disposed = true;
            var list = _disposables;
            _disposables = null;
            return list ?? new List<object>();
        }
    }

    /// <summary>按创建的逆序释放本作用域创建的实例；可重复调用。所有实例都会尝试释放，异常在最后汇总抛出。</summary>
    public void Dispose()
    {
        var list = BeginDispose();
        if (list is null) return;
        List<Exception>? errors = null;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            try { DisposeOne(list[i]); }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        ThrowErrors(errors);
    }

    /// <summary>异步释放：优先调用 <see cref="IAsyncDisposable.DisposeAsync"/>，按创建的逆序；可重复调用。</summary>
    public async ValueTask DisposeAsync()
    {
        var list = BeginDispose();
        if (list is null) return;
        List<Exception>? errors = null;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            try
            {
                if (list[i] is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else ((IDisposable)list[i]).Dispose();
            }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        ThrowErrors(errors);
    }

    static void DisposeOne(object value)
    {
        if (value is IDisposable disposable)
        {
            disposable.Dispose();
            return;
        }
        var pending = ((IAsyncDisposable)value).DisposeAsync();
        if (!pending.IsCompletedSuccessfully) pending.AsTask().GetAwaiter().GetResult();
    }

    static void ThrowErrors(List<Exception>? errors)
    {
        if (errors is null) return;
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        throw new AggregateException("One or more services failed to dispose.", errors);
    }

    /// <summary>单例 / 作用域实例的懒创建槽。</summary>
    sealed class InstanceSlot
    {
        public object? Value;
        public volatile bool Created;
    }
}

/// <summary>注册表中的一条条目（按 <see cref="Index"/> 定位实例槽）。</summary>
internal sealed class ServiceEntry
{
    public ServiceEntry(AwAuiServiceDescriptor descriptor, int index)
    {
        Descriptor = descriptor;
        Index = index;
    }

    public AwAuiServiceDescriptor Descriptor { get; }

    public int Index { get; }
}

/// <summary>构建期快照的不可变注册表：按服务类型与 <c>IEnumerable&lt;T&gt;</c> 类型分别索引。</summary>
internal sealed class ServiceRegistry
{
    readonly Dictionary<Type, ServiceEntry[]> _byType;
    readonly Dictionary<Type, (ServiceTypeShape Shape, ServiceEntry[] Entries)> _byEnumerable;

    public ServiceRegistry(IReadOnlyList<AwAuiServiceDescriptor> descriptors, AwAuiServiceProviderOptions options)
    {
        Options = new AwAuiServiceProviderOptions { ValidateScopes = options.ValidateScopes };
        var groups = new Dictionary<Type, List<ServiceEntry>>();
        var shapes = new Dictionary<Type, ServiceTypeShape>();
        for (int i = 0; i < descriptors.Count; i++)
        {
            var descriptor = descriptors[i];
            if (!groups.TryGetValue(descriptor.ServiceType, out var list))
            {
                groups[descriptor.ServiceType] = list = new List<ServiceEntry>();
                shapes[descriptor.ServiceType] = descriptor.Shape;
            }
            list.Add(new ServiceEntry(descriptor, i));
        }

        EntryCount = descriptors.Count;
        _byType = new Dictionary<Type, ServiceEntry[]>(groups.Count);
        _byEnumerable = new Dictionary<Type, (ServiceTypeShape, ServiceEntry[])>(groups.Count);
        foreach (var pair in groups)
        {
            var entries = pair.Value.ToArray();
            _byType[pair.Key] = entries;
            var shape = shapes[pair.Key];
            _byEnumerable[shape.EnumerableType] = (shape, entries);
        }
    }

    public AwAuiServiceProviderOptions Options { get; }

    public int EntryCount { get; }

    public bool TryGetEntries(Type serviceType, out ServiceEntry[] entries) =>
        _byType.TryGetValue(serviceType, out entries!);

    public bool TryGetEnumerable(Type enumerableType, out ServiceTypeShape shape, out ServiceEntry[] entries)
    {
        if (_byEnumerable.TryGetValue(enumerableType, out var found))
        {
            shape = found.Shape;
            entries = found.Entries;
            return true;
        }
        shape = null!;
        entries = null!;
        return false;
    }
}
