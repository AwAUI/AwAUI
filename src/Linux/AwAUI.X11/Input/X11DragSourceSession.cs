using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary>拖动源当前持有的指针抓取类型：跟随发起拖动的输入路径（核心 X11 或 XInput2）。</summary>
internal enum X11DragGrabKind
{
    None,
    Core,
    Input2,
}

/// <summary>当前激活的拖动指针抓取描述符。</summary>
internal readonly struct X11DragGrab
{
    public X11DragGrab(X11DragGrabKind kind, int deviceId)
    {
        Kind = kind;
        DeviceId = deviceId;
    }

    public X11DragGrabKind Kind { get; }
    public int DeviceId { get; }
    public bool IsActive => Kind != X11DragGrabKind.None;
    public bool MatchesCore => Kind == X11DragGrabKind.Core;
    public bool MatchesInput2(int deviceId) => Kind == X11DragGrabKind.Input2 && DeviceId == deviceId;
}

/// <summary>
/// XDND 拖动源状态机依赖的 X11 原语（平台实现调用 Xlib / libXi；单元测试用内存假实现）。
/// </summary>
internal abstract class X11DragSourceIO
{
    public abstract ulong WindowHandle { get; }
    public abstract bool IsWindowClosed { get; }
    public abstract bool UsesInput2 { get; }
    public abstract int Input2PointerDevice { get; }
    public abstract int DefaultMasterPointerDevice { get; }
    public abstract int LastRootX { get; }
    public abstract int LastRootY { get; }
    public abstract ulong LastEventTime { get; }
    public abstract KeyModifiers CurrentModifiers { get; }
    public abstract long MonotonicTicks();

    public abstract bool OwnSelection(X11ClipboardData content, ulong time);
    public abstract void ReleaseSelection();

    public abstract bool GrabCorePointer(ulong time);
    public abstract void UngrabCorePointer();

    public abstract int QueryClientPointerDevice();
    public abstract bool GrabInput2Device(int deviceId, ulong time);
    public abstract void UngrabInput2Device(int deviceId);

    public abstract void WriteAtomList(ulong property, List<ulong> values);
    public abstract ulong FindTarget(int rootX, int rootY);
    public abstract void SendEnter(ulong target, ulong time);
    public abstract void SendPosition(ulong target, int rootX, int rootY, ulong time, ulong requestedAction);
    public abstract void SendLeave(ulong target);
    public abstract void SendDrop(ulong target, ulong time);
    public abstract void OnDragGrabCancelled();
    public abstract void Flush();
}

/// <summary>
/// XDND 拖动源的纯状态机（与 Xlib / libXi 解耦，可在非 Linux 宿主上完整单元测试）：
/// 负责选择所有权、按窗口输入路径（XI2 / Core）申请并配对释放指针抓取、目标切换、修饰键动作更新、
/// Escape 取消、超时、设备移除与窗口销毁清理。
/// </summary>
internal sealed class X11DragSourceSession
{
    /// <summary>发送 XdndDrop 后等待 XdndFinished 的时间上限。</summary>
    public static readonly long FinishTimeoutTicks = TimeSpan.FromSeconds(5).Ticks;

    sealed class DraggingState(
        TaskCompletionSource<DragDropEffects> completion,
        DataTransfer data,
        DragDropEffects allowedEffects,
        ulong requestedAction,
        int lastRootX,
        int lastRootY)
    {
        public readonly TaskCompletionSource<DragDropEffects> Completion = completion;
        public readonly DataTransfer Data = data;
        public readonly DragDropEffects AllowedEffects = allowedEffects;
        public ulong RequestedAction = requestedAction;
        public int LastRootX = lastRootX;
        public int LastRootY = lastRootY;
        public ulong Target;
        public bool TargetAccepted;
        public ulong AcceptedAction;
    }

    sealed class AwaitingFinishState(
        TaskCompletionSource<DragDropEffects> completion,
        DataTransfer data,
        ulong target,
        ulong acceptedAction,
        long deadline)
    {
        public readonly TaskCompletionSource<DragDropEffects> Completion = completion;
        public readonly DataTransfer Data = data;
        public readonly ulong Target = target;
        public readonly ulong AcceptedAction = acceptedAction;
        public readonly long Deadline = deadline;
    }

    internal union DragPhase(DraggingState, AwaitingFinishState);

    readonly X11DragSourceIO _io;
    readonly XdndAtoms _atoms;
    readonly X11SelectionAtoms _selectionAtoms;

    DragPhase _phase;
    X11DragGrab _grab;
    bool _ownsSelection;
    bool _disposed;

    public X11DragSourceSession(X11DragSourceIO io, XdndAtoms atoms, X11SelectionAtoms selectionAtoms)
    {
        _io = io;
        _atoms = atoms;
        _selectionAtoms = selectionAtoms;
    }

    public bool IsActive => _phase.Value is not null;

    public X11DragGrab ActiveGrab => _grab;

    public bool OwnsSelection => _ownsSelection;

    public DataTransfer? ActiveDragData => _phase switch
    {
        DraggingState d => d.Data,
        AwaitingFinishState w => w.Data,
        _ => null,
    };

    public long? NextDeadline => _phase is AwaitingFinishState w ? w.Deadline : null;

    public void Start(DataTransfer data, DragDropEffects allowedEffects, TaskCompletionSource<DragDropEffects> tcs)
    {
        if (_disposed || _phase.Value is not null || _io.IsWindowClosed || allowedEffects == DragDropEffects.None)
        {
            tcs.TrySetResult(DragDropEffects.None);
            return;
        }
        var content = new X11ClipboardData
        {
            Text = data.Text,
            Html = data.Html,
            UriList = XdndData.BuildUriList(data),
        };
        if (content.IsEmpty)
        {
            tcs.TrySetResult(DragDropEffects.None);
            return;
        }

        ulong time = _io.LastEventTime;
        if (!_io.OwnSelection(content, time))
        {
            tcs.TrySetResult(DragDropEffects.None);
            return;
        }
        _ownsSelection = true;

        if (!TryAcquirePointerGrab(time))
        {
            ReleaseOwnership();
            _io.Flush();
            tcs.TrySetResult(DragDropEffects.None);
            return;
        }

        var types = new List<ulong>(8) { _selectionAtoms.Targets };
        if (content.UriList is not null) types.Add(_selectionAtoms.UriList);
        if (content.Html is not null) types.Add(_selectionAtoms.Html);
        if (content.Text is not null)
        {
            types.Add(_selectionAtoms.Utf8String);
            types.Add(_selectionAtoms.TextPlainUtf8);
            types.Add(_selectionAtoms.Text);
            types.Add(_selectionAtoms.String);
        }
        _io.WriteAtomList(_atoms.TypeList, types);

        var actions = new List<ulong>(3);
        if ((allowedEffects & DragDropEffects.Copy) != 0) actions.Add(_atoms.ActionCopy);
        if ((allowedEffects & DragDropEffects.Move) != 0) actions.Add(_atoms.ActionMove);
        if ((allowedEffects & DragDropEffects.Link) != 0) actions.Add(_atoms.ActionLink);
        _io.WriteAtomList(_atoms.ActionList, actions);

        ulong requestedAction = XdndProtocol.ResolveRequestedAction(allowedEffects, _io.CurrentModifiers, _atoms);
        int rootX = _io.LastRootX;
        int rootY = _io.LastRootY;
        var drag = new DraggingState(tcs, data, allowedEffects, requestedAction, rootX, rootY);
        _phase = drag;
        UpdateTarget(drag, rootX, rootY, time);
        _io.Flush();
    }

    /// <summary>启动期间发生异常时的完整回滚：释放抓取、释放选择所有权并结束任务。</summary>
    public void FailStart(TaskCompletionSource<DragDropEffects> tcs)
    {
        if (_phase.Value is not null)
        {
            Finish(DragDropEffects.None, notifyCancel: false);
            return;
        }
        ReleaseGrab();
        ReleaseOwnership();
        if (!_io.IsWindowClosed) _io.Flush();
        tcs.TrySetResult(DragDropEffects.None);
    }

    public void OnCoreMotion(int rootX, int rootY, ulong time, KeyModifiers modifiers)
    {
        if (_phase is not DraggingState drag || !_grab.MatchesCore) return;
        OnMotionCore(drag, rootX, rootY, time, modifiers);
    }

    public void OnInput2Motion(int deviceId, int rootX, int rootY, ulong time, KeyModifiers modifiers)
    {
        if (_phase is not DraggingState drag || !_grab.MatchesInput2(deviceId)) return;
        OnMotionCore(drag, rootX, rootY, time, modifiers);
    }

    public void OnModifiersChanged(KeyModifiers modifiers, ulong time)
    {
        if (_phase is not DraggingState drag) return;
        ulong nextAction = XdndProtocol.ResolveRequestedAction(drag.AllowedEffects, modifiers, _atoms);
        if (nextAction == drag.RequestedAction) return;
        drag.RequestedAction = nextAction;
        if (drag.Target != 0)
        {
            _io.SendPosition(drag.Target, drag.LastRootX, drag.LastRootY, time, drag.RequestedAction);
            _io.Flush();
        }
    }

    public void OnCoreButtonReleased(ulong time)
    {
        if (_phase is not DraggingState drag || !_grab.MatchesCore) return;
        CompleteButtonRelease(drag, time);
    }

    public void OnInput2ButtonReleased(int deviceId, ulong time)
    {
        if (_phase is not DraggingState drag || !_grab.MatchesInput2(deviceId)) return;
        CompleteButtonRelease(drag, time);
    }

    public bool HandleStatus(ulong target, long flags, long action)
    {
        if (_phase is not DraggingState drag || drag.Target == 0 || target != drag.Target) return false;
        XdndProtocol.TryParseStatus(flags, action, out bool accepted, out ulong acceptedAction);
        drag.TargetAccepted = accepted;
        drag.AcceptedAction = accepted ? (acceptedAction != 0 ? acceptedAction : drag.RequestedAction) : 0;
        return true;
    }

    public bool HandleFinished(ulong target, long flags, long action)
    {
        (ulong activeTarget, ulong acceptedAction) = _phase switch
        {
            DraggingState d => (d.Target, d.AcceptedAction),
            AwaitingFinishState w => (w.Target, w.AcceptedAction),
            _ => (0UL, 0UL),
        };
        if (activeTarget == 0 || target != activeTarget) return false;
        XdndProtocol.TryParseFinished(flags, action, out bool success, out ulong performedAction);
        var effect = success
            ? XdndProtocol.ToEffect(performedAction != 0 ? performedAction : acceptedAction, _atoms)
            : DragDropEffects.None;
        Finish(effect, notifyCancel: false);
        return true;
    }

    public void CheckTimeout(long now)
    {
        if (_phase is AwaitingFinishState waiting && now >= waiting.Deadline)
            Finish(DragDropEffects.None, notifyCancel: false);
    }

    /// <summary>
    /// 取消拖动（Escape / 隐藏窗口）。已发出 XdndDrop 后不再取消：目标正在取数据，
    /// 此时释放选择所有权会破坏这次放下。返回是否实际取消了正在进行的拖动。
    /// </summary>
    public bool Cancel()
    {
        if (_phase is DraggingState)
        {
            Finish(DragDropEffects.None, notifyCancel: true);
            return true;
        }
        return false;
    }

    /// <summary>XI2 设备拓扑变化：如果正在抓取的主指针设备被移除，避免拖动悬挂或向失效设备发 XIUngrabDevice。</summary>
    public void OnInput2HierarchyChanged(Func<int, bool> deviceStillExists)
    {
        if (_phase is not DraggingState || _grab.Kind != X11DragGrabKind.Input2) return;
        if (deviceStillExists(_grab.DeviceId)) return;
        // 服务器在移除设备时已结束其抓取，不再发 XIUngrabDevice，但仍需通知窗口清理按下状态
        Finish(DragDropEffects.None, notifyCancel: true, releaseGrab: false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Finish(DragDropEffects.None, notifyCancel: false);
        ReleaseGrab();
        ReleaseOwnership();
    }

    bool TryAcquirePointerGrab(ulong time)
    {
        if (_io.UsesInput2)
        {
            int deviceId = _io.Input2PointerDevice;
            if (!X11Input2Logic.IsSpecificDeviceId(deviceId))
            {
                deviceId = X11Input2Logic.ResolvePointerGrabDeviceId(
                    deviceId,
                    _io.QueryClientPointerDevice(),
                    _io.DefaultMasterPointerDevice);
            }
            if (!X11Input2Logic.IsSpecificDeviceId(deviceId)) return false;
            if (!_io.GrabInput2Device(deviceId, time)) return false;
            _grab = new X11DragGrab(X11DragGrabKind.Input2, deviceId);
            return true;
        }
        if (!_io.GrabCorePointer(time)) return false;
        _grab = new X11DragGrab(X11DragGrabKind.Core, 0);
        return true;
    }

    void OnMotionCore(DraggingState drag, int rootX, int rootY, ulong time, KeyModifiers modifiers)
    {
        drag.LastRootX = rootX;
        drag.LastRootY = rootY;
        drag.RequestedAction = XdndProtocol.ResolveRequestedAction(drag.AllowedEffects, modifiers, _atoms);
        UpdateTarget(drag, rootX, rootY, time);
        _io.Flush();
    }

    void CompleteButtonRelease(DraggingState drag, ulong time)
    {
        if (drag.Target != 0 && drag.TargetAccepted)
        {
            // 按钮已抬起，不再需要指针抓取；释放后目标应用即可正常响应指针，选择所有权保持到 XdndFinished / 超时。
            ReleaseGrab();
            _io.SendDrop(drag.Target, time);
            _phase = new AwaitingFinishState(
                drag.Completion,
                drag.Data,
                drag.Target,
                drag.AcceptedAction,
                _io.MonotonicTicks() + FinishTimeoutTicks);
            _io.Flush();
            return;
        }
        Finish(DragDropEffects.None, notifyCancel: false);
    }

    void UpdateTarget(DraggingState drag, int rootX, int rootY, ulong time)
    {
        ulong target = _io.FindTarget(rootX, rootY);
        if (target == drag.Target)
        {
            if (target != 0) _io.SendPosition(target, rootX, rootY, time, drag.RequestedAction);
            return;
        }
        if (drag.Target != 0) _io.SendLeave(drag.Target);
        drag.Target = 0;
        drag.TargetAccepted = false;
        drag.AcceptedAction = 0;
        if (target == 0) return;
        _io.SendEnter(target, time);
        drag.Target = target;
        _io.SendPosition(target, rootX, rootY, time, drag.RequestedAction);
    }

    void Finish(DragDropEffects effect, bool notifyCancel, bool releaseGrab = true)
    {
        if (_phase.Value is null) return;
        var phase = _phase;
        _phase = default;
        TaskCompletionSource<DragDropEffects> completion;
        ulong leaveTarget = 0;
        switch (phase)
        {
            case DraggingState d:
                // 没有发出 XdndDrop（抬起时目标拒绝、取消、窗口销毁）就结束：目标仍需 XdndLeave。
                completion = d.Completion;
                leaveTarget = d.Target;
                break;
            case AwaitingFinishState w:
                completion = w.Completion;
                break;
            default:
                return;
        }
        bool hadGrab = _grab.IsActive;
        if (releaseGrab) ReleaseGrab();
        else _grab = default;
        ReleaseOwnership();
        if (leaveTarget != 0 && !(leaveTarget == _io.WindowHandle && _io.IsWindowClosed))
            _io.SendLeave(leaveTarget);
        _io.Flush();
        if (notifyCancel && hadGrab && !_io.IsWindowClosed)
            _io.OnDragGrabCancelled();
        completion.TrySetResult(effect);
    }

    void ReleaseGrab()
    {
        var grab = _grab;
        _grab = default;
        if (grab.Kind == X11DragGrabKind.Input2) _io.UngrabInput2Device(grab.DeviceId);
        else if (grab.Kind == X11DragGrabKind.Core) _io.UngrabCorePointer();
    }

    void ReleaseOwnership()
    {
        if (!_ownsSelection) return;
        _ownsSelection = false;
        _io.ReleaseSelection();
    }
}
