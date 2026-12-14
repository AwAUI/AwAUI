using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;

namespace AwAUI.UI;

/// <summary>
/// 响应式共享状态 Store 基类：按业务模块拆分状态（如 <c>UserStore</c>、<c>ThemeStore</c>），
/// 复用 AwAUI 原生 <c>[State]</c> / <c>[Computed]</c> 与 <see cref="State{T}"/> / <see cref="Computed{T}"/> 细粒度依赖图，
/// 同时提供生命周期（<see cref="OnInit"/> / <see cref="OnDispose"/>）、副作用托管（<see cref="AddEffect(Action)"/>）、
/// Action 批处理与监控（<see cref="RunAction(string, Action)"/>）、外部选择器订阅（<see cref="Subscribe{TSelected}(Func{TSelected}, Action{TSelected, TSelected}, bool, IEqualityComparer{TSelected}?)"/>）、
/// 零反射状态快照（<see cref="GetSnapshot"/>）以及 <see cref="StoreDevTools"/> 钩子。
/// <para>
/// 修改状态支持两种风格并存：可直接写入响应式属性，或通过 <see cref="RunAction(string, Action)"/> 批处理并记录 Action 轨迹。
/// 与 <c>AwAUI.Mvvm</c> 及组件局部响应式完全共存、互不冲突。
/// </para>
/// </summary>
public abstract class ReactiveStore : IDisposable
{
    readonly List<IDisposable> _disposables = new();
    readonly List<Action> _cleanups = new();
    List<Action<StoreStateChange>>? _stateListeners;
    List<Action<StoreActionEvent>>? _actionListeners;
    bool _initialized;
    bool _disposed;

    /// <summary>Store 显示名（默认使用类型名，供快照与 DevTools 展示）。</summary>
    public virtual string StoreName => GetType().Name;

    /// <summary>Store 当前所属作用域。</summary>
    public StoreScopeKind Scope { get; internal set; } = StoreScopeKind.Standalone;

    /// <summary>是否已完成 <see cref="Initialize"/> 初始化。</summary>
    public bool IsInitialized => _initialized;

    /// <summary>是否已销毁。</summary>
    public bool IsDisposed => _disposed;

    /// <summary>是否存在状态变更监听器（含 DevTools 全局监听）；无监听器时源生成 setter 跳过装箱通知。</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected bool HasStateListeners => (_stateListeners is { Count: > 0 }) || StoreDevTools.HasStateChangedListeners;

    bool HasActionListeners => (_actionListeners is { Count: > 0 }) || StoreDevTools.HasActionListeners;

    /// <summary>
    /// 幂等初始化 Store（调用 <see cref="OnInit"/> 并向 <see cref="StoreDevTools"/> 登记）。
    /// 由 <see cref="Stores"/>、<see cref="StoreRegistry"/> 与 <see cref="StoreProvider{TStore}"/> 自动调用；
    /// 独立 <c>new</c> 创建的实例也可按需显式调用。
    /// </summary>
    public void Initialize()
    {
        ThrowIfDisposed();
        if (_initialized) return;
        _initialized = true;
        OnInit();
        StoreDevTools.NotifyCreated(this);
    }

    internal void EnsureInitialized(StoreScopeKind scope)
    {
        if (_disposed) return;
        if (!_initialized)
        {
            Scope = scope;
            Initialize();
        }
    }

    /// <summary>Store 首次初始化时调用（适合在此注册 <see cref="AddEffect(Action)"/> 或加载初始状态）。</summary>
    protected virtual void OnInit() { }

    /// <summary>Store 销毁时调用（在所有托管副作用和清理回调执行之后）。</summary>
    protected virtual void OnDispose() { }

    /// <summary>释放 Store 托管的全部副作用、订阅与资源，并触发 <see cref="OnDispose"/> 与 DevTools 卸载钩子。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Exception? firstError = null;

        for (int i = _disposables.Count - 1; i >= 0; i--)
        {
            try { _disposables[i].Dispose(); }
            catch (Exception ex) { firstError ??= ex; }
        }
        _disposables.Clear();

        for (int i = _cleanups.Count - 1; i >= 0; i--)
        {
            try { _cleanups[i](); }
            catch (Exception ex) { firstError ??= ex; }
        }
        _cleanups.Clear();

        _stateListeners?.Clear();
        _actionListeners?.Clear();

        try { OnDispose(); }
        catch (Exception ex) { firstError ??= ex; }

        if (_initialized) StoreDevTools.NotifyDisposed(this);

        if (firstError is not null) throw firstError;
    }

    // ------------------------------------------------------------ 副作用与资源托管

    /// <summary>登记一个随 Store 销毁自动释放的 <see cref="IDisposable"/>（如 <see cref="AsyncResource{T}"/>、定时器或订阅）。</summary>
    protected T TrackDisposable<T>(T disposable) where T : IDisposable
    {
        if (disposable is null) throw new ArgumentNullException(nameof(disposable));
        if (_disposed)
        {
            disposable.Dispose();
            throw new ObjectDisposedException(StoreName);
        }
        _disposables.Add(disposable);
        return disposable;
    }

    /// <summary>登记 Store 销毁时执行的清理回调。</summary>
    protected void OnCleanup(Action cleanup)
    {
        if (cleanup is null) throw new ArgumentNullException(nameof(cleanup));
        ThrowIfDisposed();
        _cleanups.Add(cleanup);
    }

    /// <summary>在 Store 生命期内注册响应式副作用；Store 销毁或手动释放返回值时自动清理。</summary>
    protected IDisposable AddEffect(Action effect)
    {
        if (effect is null) throw new ArgumentNullException(nameof(effect));
        ThrowIfDisposed();
        return TrackManagedSubscription(Reactive.Effect(effect));
    }

    /// <summary>在 Store 生命期内注册带清理函数的响应式副作用；每次重跑前与 Store 销毁时自动清理。</summary>
    protected IDisposable AddEffect(Func<Action?> effect)
    {
        if (effect is null) throw new ArgumentNullException(nameof(effect));
        ThrowIfDisposed();
        return TrackManagedSubscription(Reactive.Effect(effect));
    }

    // ------------------------------------------------------------ Action 执行（批处理 + DevTools 轨迹）

    /// <summary>
    /// 在 <see cref="Reactive.Batch"/> 中执行同步 Action，合并多次状态写入为单次刷新，
    /// 并在存在监听器时广播 <see cref="StoreActionEvent"/>。
    /// </summary>
    protected void RunAction(string actionName, Action action)
    {
        if (actionName is null) throw new ArgumentNullException(nameof(actionName));
        if (action is null) throw new ArgumentNullException(nameof(action));
        ThrowIfDisposed();
        bool notify = HasActionListeners;
        Stopwatch? sw = null;
        if (notify)
        {
            EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Before, TimeSpan.Zero, null, DateTimeOffset.UtcNow));
            sw = Stopwatch.StartNew();
        }
        try
        {
            Reactive.Batch(action);
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.After, sw.Elapsed, null, DateTimeOffset.UtcNow));
            }
        }
        catch (Exception ex)
        {
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Error, sw.Elapsed, ex, DateTimeOffset.UtcNow));
            }
            throw;
        }
    }

    /// <summary>在 <see cref="Reactive.Batch"/> 中执行带返回值的同步 Action。</summary>
    protected TResult RunAction<TResult>(string actionName, Func<TResult> action)
    {
        if (actionName is null) throw new ArgumentNullException(nameof(actionName));
        if (action is null) throw new ArgumentNullException(nameof(action));
        ThrowIfDisposed();
        bool notify = HasActionListeners;
        Stopwatch? sw = null;
        if (notify)
        {
            EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Before, TimeSpan.Zero, null, DateTimeOffset.UtcNow));
            sw = Stopwatch.StartNew();
        }
        try
        {
            TResult result = default!;
            Reactive.Batch(() => { result = action(); });
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.After, sw.Elapsed, null, DateTimeOffset.UtcNow));
            }
            return result;
        }
        catch (Exception ex)
        {
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Error, sw.Elapsed, ex, DateTimeOffset.UtcNow));
            }
            throw;
        }
    }

    /// <summary>执行异步 Action 并广播 <see cref="StoreActionPhase.Before"/> / <see cref="StoreActionPhase.After"/> / <see cref="StoreActionPhase.Error"/> 生命周期事件。</summary>
    protected async Task RunActionAsync(string actionName, Func<Task> action)
    {
        if (actionName is null) throw new ArgumentNullException(nameof(actionName));
        if (action is null) throw new ArgumentNullException(nameof(action));
        ThrowIfDisposed();
        bool notify = HasActionListeners;
        Stopwatch? sw = null;
        if (notify)
        {
            EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Before, TimeSpan.Zero, null, DateTimeOffset.UtcNow));
            sw = Stopwatch.StartNew();
        }
        try
        {
            await action().ConfigureAwait(false);
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.After, sw.Elapsed, null, DateTimeOffset.UtcNow));
            }
        }
        catch (Exception ex)
        {
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Error, sw.Elapsed, ex, DateTimeOffset.UtcNow));
            }
            throw;
        }
    }

    /// <summary>执行带返回值的异步 Action 并广播生命周期事件。</summary>
    protected async Task<TResult> RunActionAsync<TResult>(string actionName, Func<Task<TResult>> action)
    {
        if (actionName is null) throw new ArgumentNullException(nameof(actionName));
        if (action is null) throw new ArgumentNullException(nameof(action));
        ThrowIfDisposed();
        bool notify = HasActionListeners;
        Stopwatch? sw = null;
        if (notify)
        {
            EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Before, TimeSpan.Zero, null, DateTimeOffset.UtcNow));
            sw = Stopwatch.StartNew();
        }
        try
        {
            var result = await action().ConfigureAwait(false);
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.After, sw.Elapsed, null, DateTimeOffset.UtcNow));
            }
            return result;
        }
        catch (Exception ex)
        {
            if (notify)
            {
                sw!.Stop();
                EmitAction(new StoreActionEvent(this, actionName, StoreActionPhase.Error, sw.Elapsed, ex, DateTimeOffset.UtcNow));
            }
            throw;
        }
    }

    // ------------------------------------------------------------ 外部订阅（细粒度选择器 / 状态变更 / Action）

    /// <summary>
    /// 细粒度订阅 Store 的某个状态切片：仅在 <paramref name="selector"/> 的返回值发生变化时触发 <paramref name="listener"/>。
    /// 回调在 <see cref="Reactive.Untrack"/> 内执行，不会意外订阅回调内部读取的其他状态；
    /// 释放返回值或 Store 销毁时自动取消订阅。
    /// </summary>
    public IDisposable Subscribe<TSelected>(
        Func<TSelected> selector,
        Action<TSelected, TSelected> listener,
        bool fireImmediately = false,
        IEqualityComparer<TSelected>? comparer = null)
    {
        if (selector is null) throw new ArgumentNullException(nameof(selector));
        if (listener is null) throw new ArgumentNullException(nameof(listener));
        ThrowIfDisposed();
        var cmp = comparer ?? EqualityComparer<TSelected>.Default;
        bool initialized = false;
        TSelected previous = default!;
        var effect = Reactive.Effect(() =>
        {
            var next = selector();
            if (!initialized)
            {
                initialized = true;
                previous = next;
                if (fireImmediately)
                    Reactive.Untrack(() => listener(next, next));
                return;
            }
            if (cmp.Equals(previous, next)) return;
            var prev = previous;
            previous = next;
            Reactive.Untrack(() => listener(next, prev));
        });
        return TrackManagedSubscription(effect);
    }

    /// <summary>细粒度订阅 Store 的某个状态切片（仅接收最新值的便捷重载）。</summary>
    public IDisposable Subscribe<TSelected>(
        Func<TSelected> selector,
        Action<TSelected> listener,
        bool fireImmediately = false,
        IEqualityComparer<TSelected>? comparer = null)
    {
        if (listener is null) throw new ArgumentNullException(nameof(listener));
        return Subscribe(selector, (next, _) => listener(next), fireImmediately, comparer);
    }

    /// <summary>订阅本 Store 上全部 <c>[State]</c> 属性（或显式调用 <see cref="NotifyStateChanged"/>）的原始变更事件。</summary>
    public IDisposable Subscribe(Action<StoreStateChange> listener)
    {
        if (listener is null) throw new ArgumentNullException(nameof(listener));
        ThrowIfDisposed();
        (_stateListeners ??= new List<Action<StoreStateChange>>()).Add(listener);
        return new ListSubscription<Action<StoreStateChange>>(_stateListeners, listener);
    }

    /// <summary>订阅本 Store 的 Action 生命周期事件（<see cref="RunAction(string, Action)"/> / <see cref="RunActionAsync(string, Func{Task})"/>）。</summary>
    public IDisposable SubscribeActions(Action<StoreActionEvent> listener)
    {
        if (listener is null) throw new ArgumentNullException(nameof(listener));
        ThrowIfDisposed();
        (_actionListeners ??= new List<Action<StoreActionEvent>>()).Add(listener);
        return new ListSubscription<Action<StoreActionEvent>>(_actionListeners, listener);
    }

    /// <summary>
    /// 通知状态属性发生变更（由 <c>[State]</c> 源生成器自动调用；手写 <see cref="State{T}"/> 字段也可按需调用以接入 DevTools）。
    /// 无监听器时零开销直接跳过。
    /// </summary>
    protected void NotifyStateChanged(string memberName, object? previousValue, object? currentValue)
    {
        if (!HasStateListeners) return;
        var change = new StoreStateChange(this, memberName, previousValue, currentValue, DateTimeOffset.UtcNow);
        if (_stateListeners is { Count: > 0 } list)
        {
            var snapshot = list.ToArray();
            for (int i = 0; i < snapshot.Length; i++) snapshot[i](change);
        }
        StoreDevTools.NotifyStateChanged(in change);
    }

    // ------------------------------------------------------------ 状态快照（零反射、AOT 友好）

    /// <summary>
    /// 采集当前 Store 的只读状态快照（在 <see cref="Reactive.Untrack"/> 内运行，不会向当前组件或计算属性登记依赖）。
    /// 对标记了 <c>[State]</c> / <c>[Computed]</c> 的 <c>partial</c> Store 类，源生成器会自动生成 <see cref="CollectSnapshot"/>。
    /// </summary>
    public StoreSnapshot GetSnapshot()
    {
        ThrowIfDisposed();
        var entries = new Dictionary<string, object?>(StringComparer.Ordinal);
        Reactive.Untrack(() => CollectSnapshot(entries));
        return new StoreSnapshot(StoreName, GetType(), Scope, DateTimeOffset.UtcNow, entries);
    }

    /// <summary>
    /// 向 <paramref name="entries"/> 填充用于快照与 DevTools 的键值。
    /// <c>partial</c> 子类若未手动重写本方法，源生成器会自动覆盖并写入所有 <c>[State]</c> 与 <c>[Computed]</c> 成员。
    /// </summary>
    protected virtual void CollectSnapshot(IDictionary<string, object?> entries) { }

    // ------------------------------------------------------------ 内部辅助

    void EmitAction(in StoreActionEvent ev)
    {
        if (_actionListeners is { Count: > 0 } list)
        {
            var snapshot = list.ToArray();
            for (int i = 0; i < snapshot.Length; i++) snapshot[i](ev);
        }
        StoreDevTools.NotifyActionExecuted(in ev);
    }

    IDisposable TrackManagedSubscription(IDisposable inner)
    {
        var handle = new ManagedSubscription(this, inner);
        _disposables.Add(handle);
        return handle;
    }

    void RemoveManagedSubscription(IDisposable handle)
    {
        if (!_disposed) _disposables.Remove(handle);
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(StoreName);
    }

    sealed class ManagedSubscription : IDisposable
    {
        ReactiveStore? _owner;
        IDisposable? _inner;

        public ManagedSubscription(ReactiveStore owner, IDisposable inner)
        {
            _owner = owner;
            _inner = inner;
        }

        public void Dispose()
        {
            var inner = _inner;
            if (inner is null) return;
            _inner = null;
            var owner = _owner;
            _owner = null;
            owner?.RemoveManagedSubscription(this);
            inner.Dispose();
        }
    }

    sealed class ListSubscription<T> : IDisposable
    {
        List<T>? _list;
        T _item;

        public ListSubscription(List<T> list, T item)
        {
            _list = list;
            _item = item;
        }

        public void Dispose()
        {
            var list = _list;
            if (list is null) return;
            _list = null;
            list.Remove(_item);
            _item = default!;
        }
    }
}
