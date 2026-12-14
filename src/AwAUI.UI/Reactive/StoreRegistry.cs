using System;
using System.Collections.Generic;

namespace AwAUI.UI;

/// <summary>
/// 响应式 Store 容器注册表（零反射、NativeAOT 友好）：
/// 按类型管理一组共享 Store 单例，支持惰性工厂注册、直接实例注册、按类型重置与整体销毁。
/// <para>
/// 应用既可直接使用全局默认实例 <see cref="Stores.Default"/>（类似 Pinia / Zustand，免顶层 Provider 一行读取），
/// 也可通过 <c>Provide(new StoreRegistry(), child)</c> 在多窗口或单元测试中实现完全隔离的 Store 容器。
/// </para>
/// </summary>
public sealed class StoreRegistry : IDisposable
{
    readonly object _gate = new();
    readonly Dictionary<Type, object> _instances = new();
    readonly Dictionary<Type, Func<object>> _factories = new();
    bool _disposed;

    /// <summary>是否已销毁。</summary>
    public bool IsDisposed => _disposed;

    /// <summary>
    /// 注册 <typeparamref name="TStore"/> 的惰性工厂；在首次 <see cref="Get{TStore}()"/> 时创建实例。
    /// 若该类型此前已存在实例，会先销毁旧实例。
    /// </summary>
    public StoreRegistry Register<TStore>(Func<TStore> factory) where TStore : class
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        object? previous = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            _factories[typeof(TStore)] = () => factory() ?? throw new InvalidOperationException("Store 工厂不能返回 null: " + typeof(TStore).Name);
            if (_instances.TryGetValue(typeof(TStore), out previous))
                _instances.Remove(typeof(TStore));
        }
        DisposeIfDisposable(previous);
        return this;
    }

    /// <summary>直接注册已创建的 <typeparamref name="TStore"/> 实例（若已存在旧实例会先销毁旧实例）。</summary>
    public StoreRegistry Register<TStore>(TStore instance) where TStore : class
    {
        if (instance is null) throw new ArgumentNullException(nameof(instance));
        object? previous = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_instances.TryGetValue(typeof(TStore), out previous) && ReferenceEquals(previous, instance))
                return this;
            _instances[typeof(TStore)] = instance;
        }
        if (instance is ReactiveStore rs) rs.EnsureInitialized(StoreScopeKind.Global);
        DisposeIfDisposable(previous);
        return this;
    }

    /// <summary>
    /// 获取 <typeparamref name="TStore"/> 单例；尚未创建时优先使用已注册工厂，否则调用无参构造函数惰性创建并初始化。
    /// </summary>
    public TStore Get<TStore>() where TStore : class, new() => Get(() => new TStore());

    /// <summary>
    /// 获取 <typeparamref name="TStore"/> 单例；尚未创建时优先使用已注册工厂，否则调用 <paramref name="factory"/> 创建并初始化。
    /// 适合带构造函数依赖的 Store，全程零反射。
    /// </summary>
    public TStore Get<TStore>(Func<TStore> factory) where TStore : class
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        object? created = null;
        TStore resolved;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_instances.TryGetValue(typeof(TStore), out var existing))
                return (TStore)existing;

            if (_factories.TryGetValue(typeof(TStore), out var registeredFactory))
            {
                created = registeredFactory();
                resolved = (TStore)created;
            }
            else
            {
                resolved = factory() ?? throw new InvalidOperationException("Store 工厂不能返回 null: " + typeof(TStore).Name);
                created = resolved;
            }
            _instances[typeof(TStore)] = resolved;
        }
        if (created is ReactiveStore rs) rs.EnsureInitialized(StoreScopeKind.Global);
        return resolved;
    }

    /// <summary>尝试获取已创建或已注册的 <typeparamref name="TStore"/> 实例；不存在时不自动创建并返回 false。</summary>
    public bool TryGet<TStore>(out TStore store) where TStore : class
    {
        Func<object>? registeredFactory = null;
        lock (_gate)
        {
            if (_disposed)
            {
                store = default!;
                return false;
            }
            if (_instances.TryGetValue(typeof(TStore), out var existing))
            {
                store = (TStore)existing;
                return true;
            }
            _factories.TryGetValue(typeof(TStore), out registeredFactory);
        }
        if (registeredFactory is not null)
        {
            store = Get<TStore>(() => (TStore)registeredFactory());
            return true;
        }
        store = default!;
        return false;
    }

    /// <summary>移除并销毁已创建的 <typeparamref name="TStore"/> 实例（保留已注册工厂，下次 <c>Get</c> 会重新创建）。</summary>
    public bool Reset<TStore>() where TStore : class
    {
        object? removed;
        lock (_gate)
        {
            if (!_instances.TryGetValue(typeof(TStore), out removed)) return false;
            _instances.Remove(typeof(TStore));
        }
        DisposeIfDisposable(removed);
        return true;
    }

    /// <summary>移除 <typeparamref name="TStore"/> 的实例与工厂定义，并销毁已有实例。</summary>
    public bool Remove<TStore>() where TStore : class
    {
        object? removed;
        bool existed;
        lock (_gate)
        {
            existed = _instances.TryGetValue(typeof(TStore), out removed);
            if (existed) _instances.Remove(typeof(TStore));
            existed |= _factories.Remove(typeof(TStore));
        }
        DisposeIfDisposable(removed);
        return existed;
    }

    /// <summary>销毁所有已创建的 Store 实例并清空工厂注册（容器本身仍可继续使用）。</summary>
    public void Clear()
    {
        object[] toDispose;
        lock (_gate)
        {
            toDispose = new object[_instances.Count];
            int i = 0;
            foreach (var v in _instances.Values) toDispose[i++] = v;
            _instances.Clear();
            _factories.Clear();
        }
        DisposeAll(toDispose);
    }

    /// <summary>销毁容器及其中全部 Store 实例。</summary>
    public void Dispose()
    {
        object[] toDispose;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            toDispose = new object[_instances.Count];
            int i = 0;
            foreach (var v in _instances.Values) toDispose[i++] = v;
            _instances.Clear();
            _factories.Clear();
        }
        DisposeAll(toDispose);
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(StoreRegistry));
    }

    static void DisposeIfDisposable(object? obj)
    {
        if (obj is IDisposable d) d.Dispose();
    }

    static void DisposeAll(object[] items)
    {
        Exception? first = null;
        for (int i = items.Length - 1; i >= 0; i--)
        {
            if (items[i] is IDisposable d)
            {
                try { d.Dispose(); }
                catch (Exception ex) { first ??= ex; }
            }
        }
        if (first is not null) throw first;
    }
}

/// <summary>
/// 全局响应式 Store 入口（类似 Pinia / Zustand）：无需包裹顶层 Provider，
/// 任意组件或业务代码可直接通过 <see cref="Get{TStore}()"/> 一行读取或修改全局共享状态。
/// <para>
/// 需要页面级/多实例隔离时，在父组件中使用 <see cref="Component.ProvideStore{TStore}(Func{TStore}, Node)"/>
/// 或 <see cref="StoreProvider{TStore}"/> 覆盖即可；后代组件调用 <c>UseStore&lt;TStore&gt;()</c> 时自动优先命中最近作用域。
/// </para>
/// </summary>
public static class Stores
{
    /// <summary>进程级默认全局 <see cref="StoreRegistry"/>。</summary>
    public static StoreRegistry Default { get; } = new();

    /// <summary>注册全局 <typeparamref name="TStore"/> 的惰性创建工厂。</summary>
    public static void Register<TStore>(Func<TStore> factory) where TStore : class => Default.Register(factory);

    /// <summary>注册已创建的全局 <typeparamref name="TStore"/> 实例。</summary>
    public static void Register<TStore>(TStore instance) where TStore : class => Default.Register(instance);

    /// <summary>获取全局 <typeparamref name="TStore"/> 单例（不存在时自动惰性创建并初始化）。</summary>
    public static TStore Get<TStore>() where TStore : class, new() => Default.Get<TStore>();

    /// <summary>使用自定义工厂获取全局 <typeparamref name="TStore"/> 单例（零反射）。</summary>
    public static TStore Get<TStore>(Func<TStore> factory) where TStore : class => Default.Get(factory);

    /// <summary>尝试获取已注册或已创建的全局 <typeparamref name="TStore"/>。</summary>
    public static bool TryGet<TStore>(out TStore store) where TStore : class => Default.TryGet(out store);

    /// <summary>重置并销毁指定类型的全局 Store 实例（下次访问时重新创建）。</summary>
    public static bool Reset<TStore>() where TStore : class => Default.Reset<TStore>();

    /// <summary>移除并销毁指定类型的全局 Store 实例与工厂。</summary>
    public static bool Remove<TStore>() where TStore : class => Default.Remove<TStore>();

    /// <summary>清空并销毁全部全局 Store 实例与工厂（适合测试隔离或登出清理）。</summary>
    public static void Clear() => Default.Clear();
}
