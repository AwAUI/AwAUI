using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AwAUI.Threading;

namespace AwAUI.UI;

/// <summary>
/// 极瘦非泛型响应式槽位（design/39 D86）：专供 <c>[State]</c> 源生成属性使用，
/// 不存泛型值与比较器（原生值直接内联在宿主类字段中），未订阅时不分配，存活体积比 <see cref="State{T}"/> 缩减约 40%。
/// </summary>
internal sealed class ReactiveSlotCell : ReactiveCell
{
    public void BumpAndPropagate()
    {
        var rt = ReactiveRuntime.Current;
        if (rt.ComputingDepth > 0)
            throw new InvalidOperationException("不能在 Computed 的计算函数中写入 [State]：Computed 必须是无副作用的纯计算。");
        if (rt.CurrentObserver is ComponentObserver co) co.Component.ReportStateWriteDuringBuild();
        _version++;
        if (_subs is not null)
        {
            rt.Propagate(this);
            if (rt.BatchDepth == 0) rt.FlushEffects();
        }
        else
        {
            rt.GlobalVersion++;
        }
    }

    /// <summary>引擎内部高频写入通知（如滚动偏移）：单一视觉绑定目标走零传播栈快路径。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void NotifyFast()
    {
        var rt = ReactiveRuntime.Current;
        _version++;
        if (_subs is not null)
        {
            if (_subs.Next is null && _subs.Target is VisualBindingObserver vb)
            {
                rt.GlobalVersion++;
                vb._status = CellStatus.Dirty;
                vb.Schedule();
                return;
            }
            rt.Propagate(this);
            if (rt.BatchDepth == 0) rt.FlushEffects();
        }
        else
        {
            rt.GlobalVersion++;
        }
    }
}

/// <summary>
/// 专供 <c>[Motion]</c> 高频视觉状态使用的直连槽位（design/39 D85/D86）：
/// 同时作为 <see cref="ReactiveCell"/>（供 <c>BindVisual</c> 自动追踪）与 <see cref="IMotionSink"/>（由 <see cref="MotionEngine"/> VSync 直写）。
/// 单一视觉绑定目标时走零 Edge 遍历直通路径。
/// </summary>
internal sealed class MotionSlotCell : ReactiveCell, IMotionSink
{
    readonly Component _owner;
    readonly int _slotIndex;

    public MotionSlotCell(Component owner, int slotIndex)
    {
        _owner = owner;
        _slotIndex = slotIndex;
    }

    public bool IsMotionAlive => _owner.IsMounted && !_owner._unmounting;

    public void OnMotionValue(float value)
    {
        _owner.__SetMotionSlotFromEngine(_slotIndex, value);
    }

    public void OnMotionCompleted(bool cancelled) { }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void NotifyChanged()
    {
        var rt = ReactiveRuntime.Current;
        _version++;
        if (_subs is not null)
        {
            // 快路径：仅有一个 VisualBindingObserver 订阅者（60–120Hz 动画最常见情形）时直接排入视觉绑定队列，省去传播栈操作
            if (_subs.Next is null && _subs.Target is VisualBindingObserver vb)
            {
                rt.GlobalVersion++;
                vb._status = CellStatus.Dirty;
                vb.Schedule();
                return;
            }
            rt.Propagate(this);
            if (rt.BatchDepth == 0) rt.FlushEffects();
        }
        else
        {
            rt.GlobalVersion++;
        }
    }
}

/// <summary>
/// 非 Component 普通 Store / ViewModel 类的 <c>[State]</c> / <c>[Computed]</c> 源生成运行时辅助（design/39 D86）。
/// 不供应用代码直接调用。
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ReactiveSlotHelper
{
    /// <summary>追踪普通 Store 类上第 <paramref name="slot"/> 号 <c>[State]</c> 槽位；无活跃观察者时零分配直接返回。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Track(ref object?[]? slots, int slot, int slotCount)
    {
        var rt = ReactiveRuntime.Current;
        if (rt.CurrentObserver is null) return;
        slots ??= new object?[slotCount];
        var cell = (ReactiveSlotCell?)(slots[slot] ??= new ReactiveSlotCell());
        rt.Track(cell!);
    }

    /// <summary>通知普通 Store 类上第 <paramref name="slot"/> 号 <c>[State]</c> 槽位变化；从未被订阅时零分配跳过。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Notify(object?[]? slots, int slot)
    {
        if (slots is not null && slots[slot] is ReactiveSlotCell cell)
            cell.BumpAndPropagate();
        else
            ReactiveRuntime.Current.GlobalVersion++;
    }

    /// <summary>检查当前线程是否需要经默认 UI 调度器封送写入。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool NeedsMarshal(out IDispatcher? dispatcher)
    {
        var rt = ReactiveRuntime.Current;
        var d = rt.Dispatcher ?? Reactive.DefaultDispatcher;
        if (d is not null && !ReferenceEquals(d, rt.VerifiedDispatcher) && !d.CheckAccess())
        {
            dispatcher = d;
            return true;
        }
        dispatcher = null;
        return false;
    }

    /// <summary>获取或惰性创建普通 Store 类上的 <c>[Computed]</c> 缓存单元并读取值。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T GetComputed<T>(ref object?[]? computedSlots, int slot, int slotCount, Func<T> compute)
    {
        computedSlots ??= new object?[slotCount];
        var cell = (Computed<T>?)computedSlots[slot];
        if (cell is null)
        {
            cell = new Computed<T>(compute);
            computedSlots[slot] = cell;
        }
        return cell.Value;
    }
}
