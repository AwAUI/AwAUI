using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>
/// 响应式依赖图中的节点（<see cref="State{T}"/>、<see cref="Computed{T}"/>、副作用、组件的依赖观察者）。不可在外部派生。
/// <para>
/// 算法：推-拉结合。写入 State 时版本号递增，并沿订阅边把直接观察者标为 Dirty、更远的标为 Check，
/// 副作用与组件只被「排期」而不立即执行；执行前对 Check 状态逐个拉取上游 Computed 并比较版本号，
/// 只有确实变化才重算。因此不会出现中间态（glitch-free），Computed 结果不变时下游也不会重算。
/// Computed 无订阅者时不挂在上游的订阅链上（避免泄漏），读取时用全局版本号快速判断是否可能过期。
/// </para>
/// </summary>
public abstract class ReactiveCell
{
    private protected ReactiveCell() { }

    // ---- 作为数据源
    internal Edge? _subs;
    internal byte _stableWrites;
    internal int _version;

    // ---- 作为观察者
    internal List<Edge>? _deps;
    internal CellStatus _status;
    internal byte _cellFlags;
    internal const byte CellFlagIsComputed = 1;

    // 依赖收尾时的临时标记（同步、不可重入）
    internal long _mark;
    internal Edge? _markEdge;

    /// <summary>观察者当前是否挂在上游订阅链上。</summary>
    internal virtual bool IsLinked => true;

    /// <summary>作为观察者被标脏：副作用与组件在此排期。</summary>
    internal virtual void Schedule() { }

    /// <summary>作为数据源：确保值是最新的（Computed 重写）。</summary>
    internal virtual void Refresh() { }

    internal bool HasSubscribers => _subs is not null;
}

internal enum CellStatus : byte
{
    Clean = 0,
    /// <summary>Computed 重新被观察时全局版本已变化：下次读取需校验依赖，但尚未向新订阅者传播。</summary>
    Unverified = 1,
    Check = 2,
    Dirty = 3,
}

/// <summary>依赖边：source → target。target 的依赖表持有它；target 链接时它同时在 source 的订阅双链表中。</summary>
internal sealed class Edge
{
    public readonly ReactiveCell Source;
    public readonly ReactiveCell Target;
    public int Version;
    public Edge? Prev;
    public Edge? Next;
    public bool Linked;

    public Edge(ReactiveCell source, ReactiveCell target, int version)
    {
        Source = source;
        Target = target;
        Version = version;
    }
}

/// <summary>正在收集依赖的一次执行（稳态下使用游标原地校验 _deps，零列表写入与零循环收尾）。</summary>
internal sealed class TrackingFrame
{
    public ReactiveCell? Observer;
    public List<Edge>? ExpectedDeps;
    public int MatchCursor;
    public bool Mismatched;
    public long StartGlobalVersion;
    public readonly List<(ReactiveCell Source, int Version)> Fallback = new();
}

/// <summary>每个 UI 线程一份的响应式运行时（依赖收集栈、批处理深度、待执行副作用）。</summary>
internal sealed class ReactiveRuntime
{
    [ThreadStatic] static ReactiveRuntime? t_current;

    public static ReactiveRuntime Current
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => t_current ?? CreateForThread();
    }

    static ReactiveRuntime CreateForThread() => t_current = new ReactiveRuntime();

    /// <summary>每次写入递增：无订阅者的 Computed 用它快速判断是否可能过期。</summary>
    public long GlobalVersion;

    IDispatcher? _dispatcher;
    internal IDispatcher? VerifiedDispatcher;

    public IDispatcher? Dispatcher
    {
        get => _dispatcher;
        set
        {
            _dispatcher = value;
            VerifiedDispatcher = value is not null && value.CheckAccess() ? value : null;
        }
    }

    readonly List<TrackingFrame> _framePool = new();
    int _depth;
    public TrackingFrame? Top;

    public int BatchDepth;
    public int ComputingDepth;
    List<ReactiveCell> _pendingEffects = new();
    List<ReactiveCell> _pendingEffectsSpare = new();
    bool _flushing;
    long _markCounter;
    readonly List<ReactiveCell> _propagateStack = new();
    readonly List<Edge> _edgeScratch = new();

    public const int MaxEffectIterations = 1000;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TrackingFrame PushFrame(ReactiveCell? observer)
    {
        if (_depth == _framePool.Count) GrowFramePool();
        var f = _framePool[_depth++];
        f.Observer = observer;
        var deps = observer?._deps;
        f.ExpectedDeps = deps;
        f.MatchCursor = 0;
        f.Mismatched = deps is null;
        f.StartGlobalVersion = GlobalVersion;
        Top = f;
        return f;
    }

    void GrowFramePool() => _framePool.Add(new TrackingFrame());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PopFrame()
    {
        var f = Top!;
        _depth--;
        f.Observer = null;
        f.ExpectedDeps = null;
        if (f.Fallback.Count > 0) f.Fallback.Clear();
        Top = _depth > 0 ? _framePool[_depth - 1] : null;
    }

    /// <summary>当前执行中的观察者（无追踪时为 null）。</summary>
    public ReactiveCell? CurrentObserver => Top?.Observer;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Track(ReactiveCell source)
    {
        var f = Top;
        if (f is null || f.Observer is null) return;
        if (!f.Mismatched)
        {
            var deps = f.ExpectedDeps!;
            int cursor = f.MatchCursor;
            if (cursor < deps.Count)
            {
                var edge = deps[cursor];
                if (ReferenceEquals(edge.Source, source))
                {
                    edge.Version = source._version;
                    f.MatchCursor = cursor + 1;
                    return;
                }
            }
        }
        TrackUnmatched(f, source);
    }

    static void TrackUnmatched(TrackingFrame f, ReactiveCell source)
    {
        if (!f.Mismatched)
        {
            var deps = f.ExpectedDeps!;
            int cursor = f.MatchCursor;
            if (cursor > 0 && ReferenceEquals(deps[cursor - 1].Source, source))
                return; // 连续重复读取同一 State：原地去重，仍留在零分配快速路径
            // 序列发生变化：把已匹配前缀回填到 Fallback，转入通用收尾路径
            var fb = f.Fallback;
            for (int i = 0; i < cursor; i++)
                fb.Add((deps[i].Source, deps[i].Version));
            f.Mismatched = true;
        }
        f.Fallback.Add((source, source._version));
    }

    /// <summary>
    /// 一次执行结束：把收集到的依赖与旧依赖表对比，复用未变的边、链接新增的、断开不再使用的。O(依赖数)。
    /// 返回执行期间是否有依赖被改写（读后写），此时观察者应重新排期。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool FinishTracking(ReactiveCell observer, TrackingFrame frame)
    {
        var old = observer._deps;
        // 极速路径：依赖序列与上次完全匹配（含连续重复读取去重），已在 Track() 中原地更新完版本号
        if (!frame.Mismatched && old is not null && frame.MatchCursor == old.Count)
        {
            if (GlobalVersion == frame.StartGlobalVersion)
                return false; // 期间无任何 State 写入，绝不可能出现读后写过期（O(1) 零循环）
            return HasStaleRead(old);
        }
        return ReconcileDependencies(observer, frame, old);
    }

    static bool HasStaleRead(List<Edge> deps)
    {
        for (int i = 0; i < deps.Count; i++)
        {
            var e = deps[i];
            if (e.Source._version != e.Version) return true;
        }
        return false;
    }

    bool ReconcileDependencies(ReactiveCell observer, TrackingFrame frame, List<Edge>? old)
    {
        // 若未触发 Mismatched 但读取的依赖变少了（MatchCursor < old.Count），先把已匹配前缀拷入 Fallback
        var collected = frame.Fallback;
        if (!frame.Mismatched && old is not null)
        {
            for (int i = 0; i < frame.MatchCursor; i++)
                collected.Add((old[i].Source, old[i].Version));
        }

        long oldMark = ++_markCounter;
        if (old is not null)
        {
            for (int i = 0; i < old.Count; i++)
            {
                var e = old[i];
                e.Source._mark = oldMark;
                e.Source._markEdge = e;
            }
        }
        long newMark = ++_markCounter;
        bool linked = observer.IsLinked;
        // 收集到暂存表，最后拷回旧表：同一 State 被读取多次时不走快速路径，也不必每次分配新表
        var next = _edgeScratch;
        next.Clear();
        bool stale = false;
        for (int i = 0; i < collected.Count; i++)
        {
            var (s, ver) = collected[i];
            if (s._mark == newMark) continue; // 重复读取：保留第一次读到的版本
            Edge e;
            if (s._mark == oldMark)
            {
                e = s._markEdge!;
                e.Version = ver;
            }
            else
            {
                e = new Edge(s, observer, ver);
                if (linked) Link(e);
            }
            s._mark = newMark;
            s._markEdge = null;
            next.Add(e);
            if (s._version != e.Version) stale = true;
        }
        if (old is not null)
        {
            for (int i = 0; i < old.Count; i++)
            {
                var e = old[i];
                if (e.Source._mark != newMark)
                {
                    e.Source._markEdge = null;
                    if (e.Linked) Unlink(e);
                }
            }
        }
        if (old is null)
        {
            observer._deps = new List<Edge>(next);
        }
        else
        {
            old.Clear();
            old.AddRange(next);
        }
        next.Clear();
        return stale;
    }

    public static void Link(Edge e)
    {
        if (e.Linked) return;
        var s = e.Source;
        if (s._stableWrites != 0) InvalidateBindings(s);
        bool first = s._subs is null;
        e.Prev = null;
        e.Next = s._subs;
        if (s._subs is not null) s._subs.Prev = e;
        s._subs = e;
        e.Linked = true;
        if (first && (s._cellFlags & ReactiveCell.CellFlagIsComputed) != 0) ((IComputedCell)s).OnBecameObserved();
    }

    public static void Unlink(Edge e)
    {
        if (!e.Linked) return;
        var s = e.Source;
        if (s._stableWrites != 0) InvalidateBindings(s);
        if (e.Prev is not null) e.Prev.Next = e.Next;
        else s._subs = e.Next;
        if (e.Next is not null) e.Next.Prev = e.Prev;
        e.Prev = e.Next = null;
        e.Linked = false;
        if (s._subs is null && (s._cellFlags & ReactiveCell.CellFlagIsComputed) != 0) ((IComputedCell)s).OnBecameUnobserved();
    }

    /// <summary>断开观察者的全部依赖（副作用销毁、组件卸载）。</summary>
    public static void UnlinkAll(ReactiveCell observer)
    {
        var deps = observer._deps;
        if (deps is null) return;
        for (int i = 0; i < deps.Count; i++)
            if (deps[i].Linked) Unlink(deps[i]);
        observer._deps = null;
    }

    // 频繁写入同一数据源时，沿 Edge.Next 串行追踪大量离散对象的开销明显。
    // 只给订阅关系稳定的高扇出元素绑定建连续索引，弱键避免延长图的生命周期。
    const byte StableWrites = 8;
    const byte SkipIndex = byte.MaxValue;

    sealed class BindingFanout(int count)
    {
        public static readonly ConditionalWeakTable<ReactiveCell, BindingFanout> Table = new();
        public readonly (ElementBindingObserver Binding, Element Element, Edge Edge)[] Items =
            new (ElementBindingObserver, Element, Edge)[count];
        public bool Valid = true;
    }

    static void InvalidateBindings(ReactiveCell source)
    {
        if (source._stableWrites == StableWrites && BindingFanout.Table.TryGetValue(source, out var old))
        {
            old.Valid = false;
            BindingFanout.Table.Remove(source);
        }
        source._stableWrites = 0;
    }

    static BindingFanout? GetBindings(ReactiveCell source)
    {
        if (source._stableWrites == StableWrites)
            return BindingFanout.Table.TryGetValue(source, out var cached) ? cached : null;
        if (++source._stableWrites < StableWrites) return null;

        // 单项三个引用，64 位平台下整个数组最多 72 KiB。混合订阅保留通用的传播栈。
        source._stableWrites = SkipIndex;
        int count = 0;
        for (var e = source._subs; e is not null; e = e.Next)
            if (e.Target is not ElementBindingObserver || ++count > 3072) return null;
        if (count < 256) return null;

        var fanout = new BindingFanout(count);
        int index = 0;
        for (var e = source._subs; e is not null; e = e.Next)
        {
            if (index == count || e.Target is not ElementBindingObserver target) return null;
            fanout.Items[index++] = (target, target.Element, e);
        }
        if (index != count || source._stableWrites != SkipIndex) return null;
        BindingFanout.Table.Add(source, fanout);
        source._stableWrites = StableWrites;
        return fanout;
    }

    Edge? MarkBindings(BindingFanout fanout)
    {
        foreach (ref readonly var item in fanout.Items.AsSpan())
        {
            var binding = item.Binding;
            var previous = binding._status;
            if (previous == CellStatus.Dirty) continue;
            binding._status = CellStatus.Dirty;
            if (previous > CellStatus.Unverified) continue;
            // Element 不变，根和线程调度器仍须逐次判断。请求帧可同步执行用户代码，甚至注销当前边。
            item.Element.Root?.ScheduleAttachedBinding(binding, this);
            if (!fanout.Valid) return item.Edge.Next;
        }
        return null;
    }

    /// <summary>数据源变化：直接观察者标 Dirty，其后的标 Check；副作用与组件排期。迭代实现，不受链长限制。</summary>
    public void Propagate(ReactiveCell source)
    {
        GlobalVersion++;
        var stack = _propagateStack;
        int baseCount = stack.Count;
        var next = source._subs;
        if (next?.Next is not null && source._stableWrites != SkipIndex && GetBindings(source) is { } bindings)
            next = MarkBindings(bindings);
        for (var e = next; e is not null; e = e.Next) Mark(e.Target, CellStatus.Dirty, stack);
        while (stack.Count > baseCount)
        {
            var c = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            for (var e = c._subs; e is not null; e = e.Next) Mark(e.Target, CellStatus.Check, stack);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Mark(ReactiveCell target, CellStatus level, List<ReactiveCell> stack)
    {
        var previous = target._status;
        if (previous >= level) return;
        target._status = level;
        if (previous > CellStatus.Unverified) return;
        if (target is ElementBindingObserver binding) binding.Schedule(this);
        else if ((target._cellFlags & ReactiveCell.CellFlagIsComputed) != 0) stack.Add(target);
        else target.Schedule();
    }

    /// <summary>观察者处于 Check 时：逐个拉取上游并比较版本，判断是否真的需要重算。</summary>
    public static bool DependenciesChanged(ReactiveCell observer)
    {
        var deps = observer._deps;
        if (deps is null) return false;
        for (int i = 0; i < deps.Count; i++)
        {
            var e = deps[i];
            e.Source.Refresh();
            if (e.Source._version != e.Version) return true;
        }
        return false;
    }

    /// <summary>观察者是否需要执行（并在不需要时把状态清为 Clean）。</summary>
    public static bool ShouldRun(ReactiveCell observer)
    {
        switch (observer._status)
        {
            case CellStatus.Dirty:
                return true;
            case CellStatus.Check:
                if (DependenciesChanged(observer)) return true;
                observer._status = CellStatus.Clean;
                return false;
            default:
                return false;
        }
    }

    /// <summary>排期副作用；由写入方在传播结束后调用 <see cref="FlushEffects"/>（传播途中执行会看到中间态）。</summary>
    public void EnqueueEffect(ReactiveCell effect) => _pendingEffects.Add(effect);

    public void FlushEffects()
    {
        if (_pendingEffects.Count == 0 || _flushing) return;
        _flushing = true;
        try
        {
            int iterations = 0;
            while (_pendingEffects.Count > 0)
            {
                if (++iterations > MaxEffectIterations)
                {
                    _pendingEffects.Clear();
                    throw new InvalidOperationException(
                        "AW1005: 副作用之间的 State 写入形成了循环（超过 " + MaxEffectIterations + " 轮仍未稳定）。检查副作用是否写入了自己读取的 State。");
                }
                var batch = _pendingEffects;
                _pendingEffects = _pendingEffectsSpare;
                _pendingEffectsSpare = batch;
                try
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        try
                        {
                            ((EffectCell)batch[i]).RunIfNeeded();
                        }
                        catch
                        {
                            // 未执行的副作用保留到下一次刷新，否则它们的状态停在非 Clean 而永远不会再排期
                            for (int j = i + 1; j < batch.Count; j++) _pendingEffects.Add(batch[j]);
                            throw;
                        }
                    }
                }
                finally
                {
                    batch.Clear();
                }
            }
        }
        finally
        {
            _flushing = false;
        }
    }
}

/// <summary>Computed 的非泛型视图。</summary>
internal interface IComputedCell
{
    void OnBecameObserved();
    void OnBecameUnobserved();
}
