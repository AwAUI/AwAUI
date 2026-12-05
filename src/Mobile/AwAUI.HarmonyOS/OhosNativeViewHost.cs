using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>
/// HarmonyOS 窗口级原生子视图宿主管理器（design/31 §4.6）：
/// 在单帧布局事务内汇总所有变更槽位，通过一次 <see cref="OhosHostBridge.CommitNativeViewLayouts"/>
/// 批量提交到 ArkTS 覆盖容器，避免滚动与折叠屏展开时频繁跨 NAPI 边界。
/// </summary>
internal sealed class OhosNativeViewHostManager : NativeViewHostManager
{
    readonly OhosHostBridge _bridge;
    readonly List<OhosNativeViewSlot> _slots = new();
    readonly List<OhosNativeViewSlotLayout> _pendingBatch = new();
    bool _inTransaction;

    internal OhosNativeViewHostManager(OhosHostBridge bridge) => _bridge = bridge;

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        if (handle.IsEmpty)
            throw new ArgumentException("HarmonyOS NativeViewHandle must specify a Tag or native handle.", nameof(handle));

        _bridge.AttachNativeView(handle);
        var slot = new OhosNativeViewSlot(this, _bridge, handle);
        _slots.Add(slot);
        return slot;
    }

    public override void BeginLayoutTransaction()
    {
        if (_inTransaction) return;
        _inTransaction = true;
        _pendingBatch.Clear();
    }

    public override void EndLayoutTransaction()
    {
        if (!_inTransaction) return;
        _inTransaction = false;
        if (_pendingBatch.Count > 0)
        {
            _bridge.CommitNativeViewLayouts(_pendingBatch.ToArray());
            _pendingBatch.Clear();
        }
    }

    internal void EnqueueLayout(NativeViewHandle handle, in NativeViewLayout layout)
    {
        var item = new OhosNativeViewSlotLayout(handle, layout);
        if (_inTransaction)
        {
            _pendingBatch.Add(item);
        }
        else
        {
            _bridge.CommitNativeViewLayouts(new[] { item });
        }
    }

    internal void Remove(OhosNativeViewSlot slot)
    {
        _slots.Remove(slot);
        // 清理事务中待提交的已摘除槽位，防止 EndLayoutTransaction 在 ArkTS 侧复活僵尸槽位
        for (int i = _pendingBatch.Count - 1; i >= 0; i--)
        {
            if (_pendingBatch[i].Handle == slot.Handle) _pendingBatch.RemoveAt(i);
        }
    }

    internal void DisposeAll()
    {
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Dispose();
        _slots.Clear();
    }
}

internal sealed class OhosNativeViewSlot : NativeViewSlot
{
    readonly OhosNativeViewHostManager _owner;
    readonly OhosHostBridge _bridge;
    bool _disposed;

    internal OhosNativeViewSlot(OhosNativeViewHostManager owner, OhosHostBridge bridge, NativeViewHandle handle)
    {
        _owner = owner;
        _bridge = bridge;
        Handle = handle;
    }

    public override NativeViewHandle Handle { get; }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed) return;
        _owner.EnqueueLayout(Handle, in layout);
    }

    public override void Focus()
    {
        if (!_disposed) _bridge.FocusNativeView(Handle);
    }

    public override void Blur()
    {
        if (!_disposed) _bridge.BlurNativeView(Handle);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        _bridge.DetachNativeView(Handle);
    }
}
