using System;
using System.Collections.Generic;

namespace AwAUI.UI;

/// <summary>响应式 Store 实例的所属作用域。</summary>
public enum StoreScopeKind : byte
{
    /// <summary>直接 <c>new</c> 创建的独立实例。</summary>
    Standalone = 0,

    /// <summary>由全局 <see cref="Stores"/> 或 <see cref="StoreRegistry"/> 托管的共享实例。</summary>
    Global = 1,

    /// <summary>由 <see cref="StoreProvider{TStore}"/> 在组件子树作用域内创建并随卸载销毁的实例。</summary>
    Scoped = 2,
}

/// <summary>
/// 响应式 Store 的不可变状态快照（零反射、NativeAOT 友好）。
/// 由 <see cref="ReactiveStore.GetSnapshot"/> 产出，供调试日志、测试断言与 DevTools 检查使用。
/// </summary>
public sealed class StoreSnapshot
{
    public StoreSnapshot(
        string storeName,
        Type storeType,
        StoreScopeKind scope,
        DateTimeOffset timestamp,
        IReadOnlyDictionary<string, object?> entries)
    {
        StoreName = storeName ?? throw new ArgumentNullException(nameof(storeName));
        StoreType = storeType ?? throw new ArgumentNullException(nameof(storeType));
        Scope = scope;
        Timestamp = timestamp;
        Entries = entries ?? throw new ArgumentNullException(nameof(entries));
    }

    /// <summary>Store 名称（默认类型名，可由 <see cref="ReactiveStore.StoreName"/> 覆盖）。</summary>
    public string StoreName { get; }

    /// <summary>Store 的具体 CLR 类型。</summary>
    public Type StoreType { get; }

    /// <summary>Store 所属作用域。</summary>
    public StoreScopeKind Scope { get; }

    /// <summary>快照采集时间戳（UTC）。</summary>
    public DateTimeOffset Timestamp { get; }

    /// <summary>按成员名记录的当前状态/计算属性值。</summary>
    public IReadOnlyDictionary<string, object?> Entries { get; }
}

/// <summary>Store 单个响应式状态属性变更事件。</summary>
public readonly struct StoreStateChange
{
    public StoreStateChange(
        ReactiveStore store,
        string memberName,
        object? previousValue,
        object? currentValue,
        DateTimeOffset timestamp)
    {
        Store = store;
        MemberName = memberName;
        PreviousValue = previousValue;
        CurrentValue = currentValue;
        Timestamp = timestamp;
    }

    public ReactiveStore Store { get; }
    public string MemberName { get; }
    public object? PreviousValue { get; }
    public object? CurrentValue { get; }
    public DateTimeOffset Timestamp { get; }
}

/// <summary>Store Action 执行生命周期阶段。</summary>
public enum StoreActionPhase : byte
{
    /// <summary>Action 即将执行。</summary>
    Before = 0,

    /// <summary>Action 执行成功完成。</summary>
    After = 1,

    /// <summary>Action 抛出异常失败。</summary>
    Error = 2,
}

/// <summary>Store Action 执行事件（供外部订阅与 DevTools 追踪）。</summary>
public readonly struct StoreActionEvent
{
    public StoreActionEvent(
        ReactiveStore store,
        string actionName,
        StoreActionPhase phase,
        TimeSpan duration,
        Exception? exception,
        DateTimeOffset timestamp)
    {
        Store = store;
        ActionName = actionName;
        Phase = phase;
        Duration = duration;
        Exception = exception;
        Timestamp = timestamp;
    }

    public ReactiveStore Store { get; }
    public string ActionName { get; }
    public StoreActionPhase Phase { get; }
    public TimeSpan Duration { get; }
    public Exception? Exception { get; }
    public DateTimeOffset Timestamp { get; }
}

/// <summary>
/// 响应式 Store 的轻量 DevTools 钩子与存活实例观测入口（零反射、无监听器时零开销）。
/// 使用弱引用登记活跃 Store，不会阻止未显式释放的独立实例被 GC 回收。
/// </summary>
public static class StoreDevTools
{
    static readonly object s_gate = new();
    static readonly List<WeakReference<ReactiveStore>> s_active = new();
    static int s_opsSincePrune;

    /// <summary>任意 <see cref="ReactiveStore"/> 初始化完成时触发。</summary>
    public static event Action<ReactiveStore>? StoreCreated;

    /// <summary>任意 <see cref="ReactiveStore"/> 销毁时触发。</summary>
    public static event Action<ReactiveStore>? StoreDisposed;

    /// <summary>任意 <see cref="ReactiveStore"/> 上发生状态属性写入时触发。</summary>
    public static event Action<StoreStateChange>? StateChanged;

    /// <summary>任意 <see cref="ReactiveStore"/> 执行 <c>RunAction</c> / <c>RunActionAsync</c> 各阶段时触发。</summary>
    public static event Action<StoreActionEvent>? ActionExecuted;

    internal static bool HasStateChangedListeners => UIDevToolsOptions.IsDiagnosticsEnabled && StateChanged is not null;

    internal static bool HasActionListeners => UIDevToolsOptions.IsDiagnosticsEnabled && ActionExecuted is not null;

    internal static void NotifyCreated(ReactiveStore store)
    {
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return;
        lock (s_gate)
        {
            MaybePruneLocked(store);
            s_active.Add(new WeakReference<ReactiveStore>(store));
        }
        InvokeSafe(StoreCreated, store);
    }

    internal static void NotifyDisposed(ReactiveStore store)
    {
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return;
        lock (s_gate)
        {
            RemoveStoreLocked(store);
            MaybePruneLocked(null);
        }
        InvokeSafe(StoreDisposed, store);
    }

    internal static void NotifyStateChanged(in StoreStateChange change)
    {
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return;
        if (StateChanged is { } handler)
        {
            try { handler(change); }
            catch (Exception) { /* 诊断监听异常不得破坏 Store 运行 */ }
        }
    }

    internal static void NotifyActionExecuted(in StoreActionEvent actionEvent)
    {
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return;
        if (ActionExecuted is { } handler)
        {
            try { handler(actionEvent); }
            catch (Exception) { /* 诊断监听异常不得破坏 Store 运行 */ }
        }
    }

    static void InvokeSafe(Action<ReactiveStore>? handler, ReactiveStore store)
    {
        if (handler is null) return;
        try { handler(store); }
        catch (Exception) { /* 诊断监听异常不得破坏 Store 生命周期 */ }
    }

    /// <summary>返回当前存活（已初始化且未销毁）的全部 <see cref="ReactiveStore"/> 实例快照。</summary>
    public static IReadOnlyList<ReactiveStore> GetActiveStores()
    {
        lock (s_gate)
        {
            var result = new List<ReactiveStore>(s_active.Count);
            for (int i = s_active.Count - 1; i >= 0; i--)
            {
                if (s_active[i].TryGetTarget(out var store) && !store.IsDisposed)
                {
                    result.Add(store);
                }
                else
                {
                    s_active.RemoveAt(i);
                }
            }
            result.Reverse();
            return result;
        }
    }

    /// <summary>采集当前全部活跃 Store 的只读状态快照（不会污染响应式依赖追踪）。</summary>
    public static IReadOnlyList<StoreSnapshot> CaptureAllSnapshots()
    {
        var stores = GetActiveStores();
        var snapshots = new List<StoreSnapshot>(stores.Count);
        for (int i = 0; i < stores.Count; i++)
        {
            var s = stores[i];
            if (!s.IsDisposed) snapshots.Add(s.GetSnapshot());
        }
        return snapshots;
    }

    static void RemoveStoreLocked(ReactiveStore store)
    {
        for (int i = s_active.Count - 1; i >= 0; i--)
        {
            if (s_active[i].TryGetTarget(out var target) && ReferenceEquals(target, store))
            {
                s_active.RemoveAt(i);
                return;
            }
        }
    }

    static void MaybePruneLocked(ReactiveStore? exclude)
    {
        int threshold = Math.Max(32, s_active.Count / 2);
        if (exclude is null && ++s_opsSincePrune < threshold) return;
        if (exclude is not null && ++s_opsSincePrune < threshold)
        {
            RemoveStoreLocked(exclude);
            return;
        }
        s_opsSincePrune = 0;
        for (int i = s_active.Count - 1; i >= 0; i--)
        {
            if (!s_active[i].TryGetTarget(out var target) || target.IsDisposed || ReferenceEquals(target, exclude))
            {
                s_active.RemoveAt(i);
            }
        }
    }
}
