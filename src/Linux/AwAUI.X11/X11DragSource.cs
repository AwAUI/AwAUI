using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// XDND version 5 的拖动源（design/04「拖放」）。开始拖动时取得指针抓取与 <c>XdndSelection</c> 的所有权，
/// 用 <see cref="X11SelectionServer"/> 按需提供 <c>text/uri-list</c> / <c>text/html</c> / 文本；
/// 指针下的 XdndAware 窗口经 XdndEnter / XdndPosition / XdndDrop 接收数据，请求的动作由目标在 XdndStatus 中确认。
/// <para>
/// 拖动是异步状态机：<see cref="StartDragAsync"/> 立即返回任务，平台消息循环继续处理 MotionNotify / ButtonRelease、
/// 目标的 XdndStatus / XdndFinished 与选择请求；任务在放下完成、取消或超时时结束。
/// 与 X11 窗口一样，所有状态只在平台线程上读写。未实现 XdndProxy 重定向与大对象的 INCR 服务端（选择服务器本身支持 INCR）。
/// </para>
/// </summary>
internal sealed unsafe class X11DragSource : DragSource
{
    /// <summary>发送 XdndDrop 后等待 XdndFinished 的时间上限。</summary>
    public static readonly long FinishTimeoutTicks = TimeSpan.FromSeconds(5).Ticks;

    sealed class DraggingState(TaskCompletionSource<DragDropEffects> completion, DataTransfer data, ulong requestedAction)
    {
        public readonly TaskCompletionSource<DragDropEffects> Completion = completion;
        public readonly DataTransfer Data = data;
        public readonly ulong RequestedAction = requestedAction;
        public ulong Target;
        public bool TargetAccepted;
        public ulong AcceptedAction;
    }

    sealed class AwaitingFinishState(TaskCompletionSource<DragDropEffects> completion, DataTransfer data, ulong target, ulong acceptedAction, long deadline)
    {
        public readonly TaskCompletionSource<DragDropEffects> Completion = completion;
        public readonly DataTransfer Data = data;
        public readonly ulong Target = target;
        public readonly ulong AcceptedAction = acceptedAction;
        public readonly long Deadline = deadline;
    }

    internal union DragPhase(DraggingState, AwaitingFinishState);

    readonly X11Window _window;
    readonly X11Platform _platform;
    readonly IntPtr _display;
    readonly XdndAtoms _atoms;
    readonly X11SelectionAtoms _selectionAtoms;

    XlibSelectionIO? _io;
    X11SelectionServer? _server;
    DragPhase _phase;
    bool _ownsSelection;

    public X11DragSource(X11Window window)
    {
        _window = window;
        _platform = window.Platform;
        _display = _platform.Display;
        _atoms = X11XdndAtoms.Create(_display);
        _selectionAtoms = new X11SelectionAtoms(
            _atoms.Selection,
            InternAtom(_display, "TARGETS"),
            _atoms.Utf8String,
            _atoms.TextPlainUtf8,
            XA_STRING,
            _atoms.Text,
            _atoms.Incr,
            XA_ATOM,
            _atoms.Property,
            _atoms.Html,
            0,
            _atoms.UriList);
        _platform.RegisterDragSource(this);
    }

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        var tcs = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Start()
        {
            try { StartCore(data, allowedEffects, tcs); }
            catch (Exception e)
            {
                try { Console.Error.WriteLine("[AwAUI.X11] drag start failed: " + e.Message); } catch { }
                if (_phase.Value is not null) Finish(DragDropEffects.None);
                else
                {
                    ReleaseOwnership();
                    tcs.TrySetResult(DragDropEffects.None);
                }
            }
        }
        if (_platform.Dispatcher.CheckAccess()) Start();
        else _platform.Dispatcher.Post(Start);
        return tcs.Task;
    }

    /// <summary>选择服务器的窗口；平台据此把 SelectionRequest 路由到这里。</summary>
    public bool OwnsWindow(ulong window) => _io is not null && window == _io.Window;

    /// <summary>拖动进行中（指针抓取有效）。Escape 取消等操作据此判断。</summary>
    internal bool IsActive => _phase.Value is not null;

    /// <summary>正在拖动的数据；同窗口拖放时目标直接取用，避免选择转换。未拖动时为 null。</summary>
    internal DataTransfer? ActiveDragData => _phase switch
    {
        DraggingState d => d.Data,
        AwaitingFinishState w => w.Data,
        _ => null,
    };

    /// <summary>拖动结束后等待目标确认的截止时间。</summary>
    public long? NextDeadline => _phase is AwaitingFinishState w ? w.Deadline : null;

    void StartCore(DataTransfer data, DragDropEffects allowedEffects, TaskCompletionSource<DragDropEffects> tcs)
    {
        if (_phase.Value is not null || _window.IsClosed || allowedEffects == DragDropEffects.None)
        {
            tcs.TrySetResult(DragDropEffects.None);
            return;
        }
        EnsureSelection();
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

        ulong time = _platform.LastEventTime;
        if (!_server!.Own(content, time))
        {
            tcs.TrySetResult(DragDropEffects.None);
            return;
        }
        _ownsSelection = true;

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
        WriteAtomList(_atoms.TypeList, types);

        var actions = new List<ulong>(3);
        if ((allowedEffects & DragDropEffects.Copy) != 0) actions.Add(_atoms.ActionCopy);
        if ((allowedEffects & DragDropEffects.Move) != 0) actions.Add(_atoms.ActionMove);
        if ((allowedEffects & DragDropEffects.Link) != 0) actions.Add(_atoms.ActionLink);
        WriteAtomList(_atoms.ActionList, actions);

        ulong requestedAction = XdndProtocol.ToAction(allowedEffects, _atoms);
        int grab = XGrabPointer(_display, _window.Handle, 0, (uint)(ButtonReleaseMask | PointerMotionMask),
            GrabModeAsync, GrabModeAsync, 0, 0, time);
        if (grab != GrabSuccess)
        {
            ReleaseOwnership();
            XFlush(_display);
            tcs.TrySetResult(DragDropEffects.None);
            return;
        }

        var drag = new DraggingState(tcs, data, requestedAction);
        _phase = drag;
        UpdateTarget(drag, _window.LastRootX, _window.LastRootY, time);
        XFlush(_display);
    }

    void EnsureSelection()
    {
        if (_io is null)
        {
            _io = new XlibSelectionIO(_platform) { Atoms = _selectionAtoms };
            _server = new X11SelectionServer(_io, _selectionAtoms);
        }
    }

    /// <summary>指针移动（来自抓取期间的 MotionNotify）：切换到新的目标并发送位置。</summary>
    internal void OnMotion(int rootX, int rootY, ulong time)
    {
        if (_phase is not DraggingState drag) return;
        UpdateTarget(drag, rootX, rootY, time);
        XFlush(_display);
    }

    /// <summary>指针抬起：向接受的目标发送 XdndDrop，否则结束为 None。</summary>
    internal void OnButtonReleased(ulong time)
    {
        if (_phase is not DraggingState drag) return;
        if (drag.Target != 0 && drag.TargetAccepted)
        {
            SendDrop(drag.Target, time);
            _phase = new AwaitingFinishState(drag.Completion, drag.Data, drag.Target, drag.AcceptedAction,
                LibC.MonotonicTicks() + FinishTimeoutTicks);
            XFlush(_display);
            return;
        }
        Finish(DragDropEffects.None);
    }

    /// <summary>目标的 XdndStatus / XdndFinished（消息发到源窗口）。返回 true 表示已消费。</summary>
    internal bool HandleClientMessage(XEvent* ev)
    {
        if (ev->type != ClientMessage) return false;
        ulong type = ev->xclient.message_type;
        if (type == _atoms.Status)
        {
            if (_phase is not DraggingState drag || drag.Target == 0 || (ulong)ev->xclient.l0 != drag.Target) return false;
            XdndProtocol.TryParseStatus(ev->xclient.l1, ev->xclient.l4, out bool accepted, out ulong action);
            drag.TargetAccepted = accepted;
            drag.AcceptedAction = accepted ? (action != 0 ? action : drag.RequestedAction) : 0;
            return true;
        }
        if (type == _atoms.Finished)
        {
            (ulong target, ulong acceptedAction) = _phase switch
            {
                DraggingState d => (d.Target, d.AcceptedAction),
                AwaitingFinishState w => (w.Target, w.AcceptedAction),
                _ => (0UL, 0UL),
            };
            if (target == 0 || (ulong)ev->xclient.l0 != target) return false;
            XdndProtocol.TryParseFinished(ev->xclient.l1, ev->xclient.l2, out bool success, out ulong action);
            var effect = success ? XdndProtocol.ToEffect(action != 0 ? action : acceptedAction, _atoms) : DragDropEffects.None;
            Finish(effect);
            return true;
        }
        return false;
    }

    /// <summary>选择服务器窗口上的 SelectionRequest / SelectionClear / INCR 通知。</summary>
    internal bool HandleEvent(XEvent* ev)
    {
        if (_io is null || _server is null) return false;
        long now = LibC.MonotonicTicks();
        switch (ev->type)
        {
            case SelectionRequest when ev->xselectionrequest.owner == _io.Window:
            {
                var r = ev->xselectionrequest;
                _server.OnSelectionRequest(r.requestor, r.selection, r.target, r.property, r.time, now);
                XFlush(_display);
                return true;
            }
            case SelectionClear when ev->xselectionclear.window == _io.Window:
                _server.OnSelectionClear(ev->xselectionclear.selection);
                return true;
            case PropertyNotify when ev->xproperty.state == PropertyDelete:
                _server.OnPropertyDeleted(ev->xproperty.window, ev->xproperty.atom, now);
                XFlush(_display);
                return true;
        }
        return false;
    }

    public void CheckTimeout(long now)
    {
        if (_phase is AwaitingFinishState waiting && now >= waiting.Deadline) Finish(DragDropEffects.None);
    }

    /// <summary>
    /// 取消拖动（Escape）。已发出 XdndDrop 后不再取消：目标正在取数据，
    /// 此时释放选择所有权会破坏这次放下。
    /// </summary>
    public void Cancel()
    {
        if (_phase is DraggingState) Finish(DragDropEffects.None);
    }

    public void Dispose()
    {
        Finish(DragDropEffects.None);
        _platform.UnregisterDragSource(this);
        _io?.Dispose();
        _io = null;
        _server = null;
    }

    void UpdateTarget(DraggingState drag, int rootX, int rootY, ulong time)
    {
        ulong target = FindTarget(rootX, rootY);
        if (target == drag.Target)
        {
            if (target != 0) SendPosition(target, rootX, rootY, time, drag.RequestedAction);
            return;
        }
        if (drag.Target != 0) SendLeave(drag.Target);
        drag.Target = 0;
        drag.TargetAccepted = false;
        drag.AcceptedAction = 0;
        if (target == 0) return;
        SendEnter(target, time);
        drag.Target = target;
        SendPosition(target, rootX, rootY, time, drag.RequestedAction);
    }

    void Finish(DragDropEffects effect)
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
        XUngrabPointer(_display, 0); // CurrentTime
        ReleaseOwnership();
        if (leaveTarget != 0) SendLeave(leaveTarget);
        XFlush(_display);
        completion.TrySetResult(effect);
    }

    void ReleaseOwnership()
    {
        if (!_ownsSelection) return;
        _ownsSelection = false;
        if (_server is not null) _server.Clear();
        XSetSelectionOwner(_display, _atoms.Selection, 0, 0); // None, CurrentTime
    }

    void WriteAtomList(ulong property, List<ulong> values)
    {
        if (values.Count == 0)
        {
            XDeleteProperty(_display, _window.Handle, property);
            return;
        }
        var data = new long[values.Count];
        for (int i = 0; i < values.Count; i++) data[i] = (long)values[i];
        fixed (long* p = data)
            XChangeProperty(_display, _window.Handle, property, XA_ATOM, 32, PropModeReplace, (byte*)p, data.Length);
    }

    void SendEnter(ulong target, ulong time)
    {
        var ev = NewMessage(target, _atoms.Enter);
        ev.xclient.l0 = (long)_window.Handle;
        ev.xclient.l1 = ((long)XdndProtocol.Version << 24) | 1; // 版本 5，支持 XdndTypeList
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void SendPosition(ulong target, int rootX, int rootY, ulong time, ulong requestedAction)
    {
        var ev = NewMessage(target, _atoms.Position);
        ev.xclient.l0 = (long)_window.Handle;
        ev.xclient.l1 = 0;
        ev.xclient.l2 = XdndProtocol.EncodePosition(rootX, rootY);
        ev.xclient.l3 = (long)time;
        ev.xclient.l4 = (long)requestedAction;
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void SendLeave(ulong target)
    {
        var ev = NewMessage(target, _atoms.Leave);
        ev.xclient.l0 = (long)_window.Handle;
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void SendDrop(ulong target, ulong time)
    {
        var ev = NewMessage(target, _atoms.Drop);
        ev.xclient.l0 = (long)_window.Handle;
        ev.xclient.l1 = 0;
        ev.xclient.l2 = (long)time;
        XSendEvent(_display, target, 0, 0, &ev);
    }

    XEvent NewMessage(ulong target, ulong type)
    {
        var ev = default(XEvent);
        ev.xclient.type = ClientMessage;
        ev.xclient.window = target;
        ev.xclient.message_type = type;
        ev.xclient.format = 32;
        return ev;
    }

    /// <summary>
    /// 找到指针下最近的 XdndAware 窗口。源窗口本身也作为目标返回：同窗口拖动由目标端直接交付数据，
    /// 不需要独立的顶层窗口。出错或没有时返回 0。
    /// </summary>
    ulong FindTarget(int rootX, int rootY)
    {
        XErrors.Trap();
        try
        {
            ulong root, child = 0;
            int rx, ry, wx, wy;
            uint mask;
            if (XQueryPointer(_display, _window.RootWindow, &root, &child, &rx, &ry, &wx, &wy, &mask) == 0)
                return 0;
            ulong current = child;
            for (int depth = 0; depth < 16 && current != 0; depth++)
            {
                ulong r, c = 0;
                int x1, y1, x2, y2;
                uint m;
                if (XQueryPointer(_display, current, &r, &c, &x1, &y1, &x2, &y2, &m) == 0 || c == 0) break;
                current = c;
            }
            for (int depth = 0; depth < 32 && current != 0 && current != _window.RootWindow; depth++)
            {
                if (GetXdndAware(current) > 0) return current;
                ulong r, parent = 0;
                ulong* children = null;
                uint count = 0;
                if (XQueryTree(_display, current, &r, &parent, &children, &count) == 0) break;
                if (children != null) XFree(children);
                if (parent == 0 || parent == _window.RootWindow) break;
                current = parent;
            }
            return 0;
        }
        finally
        {
            XErrors.Untrap();
        }
    }

    int GetXdndAware(ulong window)
    {
        ulong actualType = 0, count = 0, after = 0;
        int format = 0;
        byte* data = null;
        int status = XGetWindowProperty(_display, window, _atoms.Aware, 0, 1, 0, AnyPropertyType,
            &actualType, &format, &count, &after, &data);
        try
        {
            if (status != 0 || data == null || actualType != XA_ATOM || format != 32 || count == 0) return 0;
            return (int)Math.Min(int.MaxValue, ((long*)data)[0]);
        }
        finally
        {
            if (data != null) XFree(data);
        }
    }
}
