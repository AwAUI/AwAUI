using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>
/// 无头窗口的原生子视图宿主管理器（design/31 §7）：
/// 记录所有挂接槽位、事务提交次数、布局历史与焦点状态，并提供脚本化原生焦点回调以便端到端测试。
/// </summary>
public sealed class HeadlessNativeViewHostManager : NativeViewHostManager
{
    readonly List<HeadlessNativeViewSlot> _slots = new();

    /// <summary>为 false 时 <see cref="HeadlessWindow.GetFeature{T}"/> 返回 null，用于模拟不支持原生嵌入的平台。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>所有曾经挂接过的槽位（含已释放的，便于测试断言释放行为）。</summary>
    public IReadOnlyList<HeadlessNativeViewSlot> Slots => _slots;

    /// <summary>当前仍处于活跃（未释放）状态的槽位。</summary>
    public IReadOnlyList<HeadlessNativeViewSlot> ActiveSlots
    {
        get
        {
            var active = new List<HeadlessNativeViewSlot>();
            for (int i = 0; i < _slots.Count; i++)
                if (!_slots[i].IsDisposed) active.Add(_slots[i]);
            return active;
        }
    }

    /// <summary>已提交的批量布局事务数（<see cref="BeginLayoutTransaction"/>/<see cref="EndLayoutTransaction"/> 配对次数）。</summary>
    public int TransactionCount { get; private set; }

    /// <summary>当前是否处于批量布局事务内部。</summary>
    public bool InTransaction { get; private set; }

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        var slot = new HeadlessNativeViewSlot(this, handle);
        _slots.Add(slot);
        return slot;
    }

    public override void BeginLayoutTransaction()
    {
        if (InTransaction) throw new InvalidOperationException("Layout transaction already open.");
        InTransaction = true;
    }

    public override void EndLayoutTransaction()
    {
        if (!InTransaction) throw new InvalidOperationException("No active layout transaction.");
        InTransaction = false;
        TransactionCount++;
    }
}

/// <summary>无头原生子视图槽位：记录每次布局同步与焦点变更，并允许测试模拟原生侧焦点事件。</summary>
public sealed class HeadlessNativeViewSlot : NativeViewSlot
{
    readonly HeadlessNativeViewHostManager _owner;
    readonly List<NativeViewLayout> _history = new();

    internal HeadlessNativeViewSlot(HeadlessNativeViewHostManager owner, NativeViewHandle handle)
    {
        _owner = owner;
        Handle = handle;
    }

    public override NativeViewHandle Handle { get; }

    public NativeViewLayout? LastLayout => _history.Count > 0 ? _history[_history.Count - 1] : null;

    public IReadOnlyList<NativeViewLayout> LayoutHistory => _history;

    public int UpdateCount => _history.Count;

    public int FocusCount { get; private set; }

    public int BlurCount { get; private set; }

    public bool IsFocused { get; private set; }

    public bool IsDisposed { get; private set; }

    /// <summary>最近一次 <see cref="UpdateLayout"/> 是否在 <see cref="NativeViewHostManager.BeginLayoutTransaction"/> 事务内发生。</summary>
    public bool LastUpdateInTransaction { get; private set; }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (IsDisposed) throw new ObjectDisposedException(nameof(HeadlessNativeViewSlot));
        LastUpdateInTransaction = _owner.InTransaction;
        _history.Add(layout);
    }

    public override void Focus()
    {
        if (IsDisposed) return;
        IsFocused = true;
        FocusCount++;
    }

    public override void Blur()
    {
        if (IsDisposed) return;
        IsFocused = false;
        BlurCount++;
    }

    /// <summary>测试脚本：模拟用户点击原生子视图（例如 WebView 内部），触发原生获得焦点回调。</summary>
    public void SimulateNativeFocus()
    {
        if (IsDisposed) return;
        IsFocused = true;
        Events?.OnNativeFocused();
    }

    /// <summary>测试脚本：模拟原生子视图失去焦点。</summary>
    public void SimulateNativeBlur()
    {
        if (IsDisposed) return;
        IsFocused = false;
        Events?.OnNativeBlurred();
    }

    /// <summary>测试脚本：模拟用户在原生子视图内按 Tab / Shift+Tab 移出焦点链。</summary>
    public void SimulateNativeFocusExit(bool forward = true)
    {
        if (IsDisposed) return;
        IsFocused = false;
        Events?.OnNativeFocusExitRequested(forward);
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        IsFocused = false;
    }
}
