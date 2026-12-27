using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// XDND version 5 的拖动源（design/04「拖放」）。开始拖动时按窗口的输入路径（XInput2 使用
/// <c>XIGrabDevice</c>/<c>XIUngrabDevice</c>，传统核心输入使用 <c>XGrabPointer</c>/<c>XUngrabPointer</c>）
/// 取得指针抓取与 <c>XdndSelection</c> 的所有权，用 <see cref="X11SelectionServer"/> 按需提供
/// <c>text/uri-list</c> / <c>text/html</c> / 文本；指针下的 XdndAware 窗口经 XdndEnter / XdndPosition / XdndDrop
/// 接收数据，请求的动作由目标在 XdndStatus 中确认。
/// <para>
/// 拖动是异步状态机（逻辑见 <see cref="X11DragSourceSession"/>）：<see cref="StartDragAsync"/> 立即返回任务，
/// 平台消息循环继续处理指针移动 / 抬起、目标的 XdndStatus / XdndFinished 与选择请求；任务在放下完成、取消或超时时结束。
/// 与 X11 窗口一样，所有状态只在平台线程上读写。未实现 XdndProxy 重定向与大对象的 INCR 服务端（选择服务器本身支持 INCR）。
/// </para>
/// </summary>
internal sealed unsafe class X11DragSource : DragSource
{
    /// <summary>发送 XdndDrop 后等待 XdndFinished 的时间上限。</summary>
    public static readonly long FinishTimeoutTicks = X11DragSourceSession.FinishTimeoutTicks;

    readonly X11Window _window;
    readonly X11Platform _platform;
    readonly IntPtr _display;
    readonly XdndAtoms _atoms;
    readonly X11SelectionAtoms _selectionAtoms;
    readonly X11DragSourceSession _session;

    XlibSelectionIO? _io;
    X11SelectionServer? _server;
    bool _disposed;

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
        _session = new X11DragSourceSession(new XlibDragSourceIO(this), _atoms, _selectionAtoms);
        _platform.RegisterDragSource(this);
    }

    public override Task<DragDropEffects> StartDragAsync(DataTransfer data, DragDropEffects allowedEffects)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        var tcs = new TaskCompletionSource<DragDropEffects>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Start()
        {
            try
            {
                if (_window.HasTouchOnlyPointerState)
                {
                    tcs.TrySetResult(DragDropEffects.None);
                    return;
                }
                _session.Start(data, allowedEffects, tcs);
            }
            catch (Exception e)
            {
                try { Console.Error.WriteLine("[AwAUI.X11] drag start failed: " + e.Message); } catch { }
                _session.FailStart(tcs);
            }
        }
        if (_platform.Dispatcher.CheckAccess()) Start();
        else _platform.Dispatcher.Post(Start);
        return tcs.Task;
    }

    /// <summary>选择服务器的窗口；平台据此把 SelectionRequest 路由到这里。</summary>
    public bool OwnsWindow(ulong window) => _io is not null && window == _io.Window;

    /// <summary>拖动进行中（指针抓取或等待目标完成期间）。Escape 取消与修饰键更新据此判断。</summary>
    internal bool IsActive => _session.IsActive;

    /// <summary>正在拖动的数据；同窗口拖放时目标直接取用，避免选择转换。未拖动时为 null。</summary>
    internal DataTransfer? ActiveDragData => _session.ActiveDragData;

    /// <summary>拖动结束后等待目标确认的截止时间。</summary>
    public long? NextDeadline => _session.NextDeadline;

    /// <summary>核心 X11 路径的指针移动（MotionNotify）。</summary>
    internal void OnCoreMotion(int rootX, int rootY, ulong time, KeyModifiers modifiers) =>
        _session.OnCoreMotion(rootX, rootY, time, modifiers);

    /// <summary>XInput2 路径的指针移动（XI_Motion）。</summary>
    internal void OnInput2Motion(int deviceId, int rootX, int rootY, ulong time, KeyModifiers modifiers) =>
        _session.OnInput2Motion(deviceId, rootX, rootY, time, modifiers);

    /// <summary>拖动期间键盘修饰键变化（Ctrl / Shift / Alt）：按新动作补发 XdndPosition。</summary>
    internal void OnModifiersChanged(KeyModifiers modifiers, ulong time) =>
        _session.OnModifiersChanged(modifiers, time);

    /// <summary>核心 X11 路径的指针抬起（ButtonRelease）。</summary>
    internal void OnCoreButtonReleased(ulong time) => _session.OnCoreButtonReleased(time);

    /// <summary>XInput2 路径的指针抬起（XI_ButtonRelease）。</summary>
    internal void OnInput2ButtonReleased(int deviceId, ulong time) => _session.OnInput2ButtonReleased(deviceId, time);

    /// <summary>XI2 设备拓扑变化时检查被抓取的主指针设备是否仍然存在。</summary>
    internal void OnInput2HierarchyChanged(Func<int, bool> deviceStillExists) =>
        _session.OnInput2HierarchyChanged(deviceStillExists);

    /// <summary>目标的 XdndStatus / XdndFinished（消息发到源窗口）。返回 true 表示已消费。</summary>
    internal bool HandleClientMessage(XEvent* ev)
    {
        if (ev->type != ClientMessage) return false;
        ulong type = ev->xclient.message_type;
        if (type == _atoms.Status)
            return _session.HandleStatus((ulong)ev->xclient.l0, ev->xclient.l1, ev->xclient.l4);
        if (type == _atoms.Finished)
            return _session.HandleFinished((ulong)ev->xclient.l0, ev->xclient.l1, ev->xclient.l2);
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

    public void CheckTimeout(long now) => _session.CheckTimeout(now);

    /// <summary>
    /// 取消拖动（Escape / 隐藏窗口）。已发出 XdndDrop 后不再取消：目标正在取数据，
    /// 此时释放选择所有权会破坏这次放下。返回是否实际取消了正在进行的拖动。
    /// </summary>
    public bool Cancel() => _session.Cancel();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Dispose();
        _platform.UnregisterDragSource(this);
        _io?.Dispose();
        _io = null;
        _server = null;
    }

    void EnsureSelection()
    {
        if (_io is null)
        {
            _io = new XlibSelectionIO(_platform) { Atoms = _selectionAtoms };
            _server = new X11SelectionServer(_io, _selectionAtoms);
        }
    }

    bool OwnSelectionCore(X11ClipboardData content, ulong time)
    {
        EnsureSelection();
        return _server!.Own(content, time);
    }

    void ReleaseSelectionCore()
    {
        if (_server is not null) _server.Clear();
        XSetSelectionOwner(_display, _atoms.Selection, 0, CurrentTime);
    }

    bool GrabCorePointerCore(ulong time)
    {
        const int GrabInvalidTime = 2;
        if (TryGrabCorePointer(time, out int grab, out int error)) return true;
        if (error == 0 && grab == GrabInvalidTime && time != CurrentTime &&
            TryGrabCorePointer(CurrentTime, out grab, out error))
            return true;
        if (LinuxDiagnosticsLog.IsEnabled)
        {
            LinuxDiagnosticsLog.Write("AwAUI.X11", string.Create(CultureInfo.InvariantCulture,
                $"drag core XGrabPointer failed: status={grab} xerror={error}"));
        }
        return false;
    }

    bool TryGrabCorePointer(ulong time, out int grab, out int error)
    {
        grab = -1;
        XErrors.Trap();
        try
        {
            grab = XGrabPointer(_display, _window.Handle, 0, (uint)(ButtonReleaseMask | PointerMotionMask),
                GrabModeAsync, GrabModeAsync, 0, 0, time);
        }
        finally
        {
            error = XErrors.Untrap();
        }
        return error == 0 && grab == GrabSuccess;
    }

    void UngrabCorePointerCore() => XUngrabPointer(_display, CurrentTime);

    int QueryClientPointerCore()
    {
        int deviceId = 0;
        int ok = 0;
        int error;
        XErrors.Trap();
        try
        {
            ok = Xi.XIGetClientPointer(_display, _window.Handle, &deviceId);
        }
        catch (DllNotFoundException) { return 0; }
        catch (EntryPointNotFoundException) { return 0; }
        finally
        {
            error = XErrors.Untrap();
        }
        return error == 0 && ok != 0 ? deviceId : 0;
    }

    bool GrabInput2DeviceCore(int deviceId, ulong time)
    {
        if (!X11Input2Logic.IsSpecificDeviceId(deviceId)) return false;
        byte* mask = stackalloc byte[4];
        int length = X11Input2Logic.BuildDragGrabEventMask(new Span<byte>(mask, 4));
        var eventMask = new Xi.XIEventMask { deviceid = deviceId, mask_len = length, mask = mask };
        if (TryGrabInput2Device(deviceId, time, &eventMask, out int grab, out int error)) return true;
        if (error == 0 && grab == Xi.XIGrabInvalidTime && time != CurrentTime &&
            TryGrabInput2Device(deviceId, CurrentTime, &eventMask, out grab, out error))
            return true;
        if (LinuxDiagnosticsLog.IsEnabled)
        {
            LinuxDiagnosticsLog.Write("AwAUI.X11", string.Create(CultureInfo.InvariantCulture,
                $"drag XI2 XIGrabDevice(device={deviceId}) failed: status={grab} xerror={error}"));
        }
        return false;
    }

    bool TryGrabInput2Device(int deviceId, ulong time, Xi.XIEventMask* eventMask, out int grab, out int error)
    {
        grab = -1;
        XErrors.Trap();
        try
        {
            // paired_device_mode = XIGrabModeAsync 保持配对主键盘异步派发，使 Escape 取消与 Ctrl/Shift/Alt 修饰键照常到达。
            // owner_events = 0 使拖动期间跨窗口移动与抬起都投递到 _window.Handle。
            grab = Xi.XIGrabDevice(_display, deviceId, _window.Handle, time, 0,
                Xi.XIGrabModeAsync, Xi.XIGrabModeAsync, 0, eventMask);
        }
        catch (DllNotFoundException)
        {
            error = -1;
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            error = -1;
            return false;
        }
        finally
        {
            error = XErrors.Untrap();
        }
        return error == 0 && grab == Xi.XIGrabSuccess;
    }

    void UngrabInput2DeviceCore(int deviceId)
    {
        if (!X11Input2Logic.IsSpecificDeviceId(deviceId)) return;
        try { Xi.XIUngrabDevice(_display, deviceId, CurrentTime); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    void WriteAtomListCore(ulong property, List<ulong> values)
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

    void SendEnterCore(ulong target, ulong time)
    {
        var ev = NewMessage(target, _atoms.Enter);
        ev.xclient.l0 = (long)_window.Handle;
        ev.xclient.l1 = ((long)XdndProtocol.Version << 24) | 1; // 版本 5，支持 XdndTypeList
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void SendPositionCore(ulong target, int rootX, int rootY, ulong time, ulong requestedAction)
    {
        var ev = NewMessage(target, _atoms.Position);
        ev.xclient.l0 = (long)_window.Handle;
        ev.xclient.l1 = 0;
        ev.xclient.l2 = XdndProtocol.EncodePosition(rootX, rootY);
        ev.xclient.l3 = (long)time;
        ev.xclient.l4 = (long)requestedAction;
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void SendLeaveCore(ulong target)
    {
        var ev = NewMessage(target, _atoms.Leave);
        ev.xclient.l0 = (long)_window.Handle;
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void SendDropCore(ulong target, ulong time)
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
    ulong FindTargetCore(int rootX, int rootY)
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

    sealed class XlibDragSourceIO(X11DragSource owner) : X11DragSourceIO
    {
        public override ulong WindowHandle => owner._window.Handle;
        public override bool IsWindowClosed => owner._window.IsClosed;
        public override bool UsesInput2 => owner._window.UsesInput2;
        public override int Input2PointerDevice => owner._window.Input2PointerDevice;
        public override int DefaultMasterPointerDevice => owner._platform.Input2Devices?.DefaultMasterPointerId ?? 0;
        public override int LastRootX => owner._window.LastRootX;
        public override int LastRootY => owner._window.LastRootY;
        public override ulong LastEventTime => owner._platform.LastEventTime;
        public override KeyModifiers CurrentModifiers => owner._window.LastModifiers;
        public override long MonotonicTicks() => LibC.MonotonicTicks();
        public override bool OwnSelection(X11ClipboardData content, ulong time) => owner.OwnSelectionCore(content, time);
        public override void ReleaseSelection() => owner.ReleaseSelectionCore();
        public override bool GrabCorePointer(ulong time) => owner.GrabCorePointerCore(time);
        public override void UngrabCorePointer() => owner.UngrabCorePointerCore();
        public override int QueryClientPointerDevice() => owner.QueryClientPointerCore();
        public override bool GrabInput2Device(int deviceId, ulong time) => owner.GrabInput2DeviceCore(deviceId, time);
        public override void UngrabInput2Device(int deviceId) => owner.UngrabInput2DeviceCore(deviceId);
        public override void WriteAtomList(ulong property, List<ulong> values) => owner.WriteAtomListCore(property, values);
        public override ulong FindTarget(int rootX, int rootY) => owner.FindTargetCore(rootX, rootY);
        public override void SendEnter(ulong target, ulong time) => owner.SendEnterCore(target, time);
        public override void SendPosition(ulong target, int rootX, int rootY, ulong time, ulong requestedAction) =>
            owner.SendPositionCore(target, rootX, rootY, time, requestedAction);
        public override void SendLeave(ulong target) => owner.SendLeaveCore(target);
        public override void SendDrop(ulong target, ulong time) => owner.SendDropCore(target, time);
        public override void OnDragGrabCancelled() => owner._window.OnDragGrabCancelled();
        public override void Flush() => XFlush(owner._display);
    }
}
