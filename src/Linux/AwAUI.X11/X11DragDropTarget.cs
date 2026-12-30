using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// XDND version 5 的拖放目标（design/04「拖放」）。窗口创建时写入 <c>XdndAware</c> 属性；
/// 处理 XdndEnter / XdndPosition / XdndLeave / XdndDrop，回复 XdndStatus / XdndFinished。
/// <para>
/// 进入 / 悬停阶段 <see cref="RawDragEvent.Data"/> 只带格式（内容要异步转换），放下时才把选中的数据
/// 转成 <see cref="DataTransfer"/>（<c>text/uri-list</c> → 文件与 URI，UTF8_STRING / text/plain / TEXT / STRING →
/// 文本，<c>text/html</c> → HTML）。根窗口坐标经 XTranslateCoordinates 换成本窗口坐标，再除以缩放。
/// </para>
/// 只在平台线程上运行。所有失败（源窗口消失、属性不可读、超时、INCR 传输）都按拒绝处理，不抛出。
/// </summary>
internal sealed unsafe class X11DragDropTarget
{
    /// <summary>等待 SelectionNotify 的时间上限。</summary>
    public static readonly long DropTimeoutTicks = TimeSpan.FromSeconds(2).Ticks;

    /// <summary>XdndTypeList / XdndActionList 的条目上限（不可信输入）。</summary>
    const int MaxTypeCount = 64;
    const int MaxActionCount = 16;

    readonly X11Window _window;
    readonly X11Platform _platform;
    readonly IntPtr _display;
    readonly XdndAtoms _atoms;

    readonly List<ulong> _types = new();
    DataTransfer _formatData = new(); // 进入 / 悬停阶段只有格式的副本
    DataTransfer? _localData;         // 同窗口拖动时源的数据，放下时直接交付
    ulong _source;
    DragDropEffects _allowed;
    DragDropEffects _lastChosen;
    KeyModifiers _lastModifiers;
    Point _lastPosition;
    ulong _dropAtom;
    long _deadline;
    bool _entered;
    bool _pendingEnter;
    bool _dropPending;
    bool _accepted;

    public X11DragDropTarget(X11Window window)
    {
        _window = window;
        _platform = window.Platform;
        _display = _platform.Display;
        _atoms = X11XdndAtoms.Create(_display);

        // 声明支持 XDND 5（XA_ATOM，32 位，一个值）。必须在映射前写入。
        long version = XdndProtocol.Version;
        XChangeProperty(_display, window.Handle, _atoms.Aware, XA_ATOM, 32, PropModeReplace, (byte*)&version, 1);
    }

    /// <summary>处理本窗口收到的 XDND 客户端消息与选择转换结果；返回 true 表示已消费。</summary>
    public bool HandleEvent(XEvent* ev)
    {
        if (ev->type == ClientMessage)
        {
            if (ev->xclient.window != _window.Handle) return false;
            ulong type = ev->xclient.message_type;
            if (type == _atoms.Enter) { OnEnter(&ev->xclient); return true; }
            if (type == _atoms.Position) { OnPosition(&ev->xclient); return true; }
            if (type == _atoms.Leave) { OnLeave((ulong)ev->xclient.l0); return true; }
            if (type == _atoms.Drop) { OnDrop(&ev->xclient); return true; }
            return false;
        }
        if (ev->type == SelectionNotify)
        {
            var s = ev->xselection;
            if (s.requestor == _window.Handle && s.selection == _atoms.Selection)
            {
                OnSelectionNotify(&ev->xselection);
                return true;
            }
        }
        return false;
    }

    /// <summary>放下后等待数据转换的超时。</summary>
    public long? NextDeadline => _dropPending ? _deadline : (long?)null;

    /// <summary>超时的转换按失败结束。</summary>
    public void CheckTimeout(long now)
    {
        if (_dropPending && now >= _deadline) FinishDrop(false);
    }

    void OnEnter(XClientMessageEvent* c)
    {
        ulong source = (ulong)c->l0;
        if (source == 0) { Reset(true); return; }
        if (_source != 0 && _source != source) Reset(true);

        XdndProtocol.ParseEnter(c->l1, c->l2, c->l3, c->l4, out int version, out bool supportsTypeList, out var inlineTypes);
        if (version < 1) { Reset(true); return; }

        _types.Clear();
        if (supportsTypeList)
        {
            var listed = ReadAtomList(source, _atoms.TypeList, MaxTypeCount);
            for (int i = 0; i < listed.Length; i++) _types.Add(listed[i]);
        }
        if (_types.Count == 0)
            for (int i = 0; i < inlineTypes.Length; i++) _types.Add(inlineTypes[i]);

        var actions = ReadAtomList(source, _atoms.ActionList, MaxActionCount);
        _allowed = XdndProtocol.AllowedEffects(actions, _atoms);
        // 进入 / 悬停阶段不转换内容，只按 XdndTypeList 登记格式（与 BrowserDragCodec.DecodeFormatOnly 一致）。
        _formatData = XdndProtocol.CreateFormatOnlyTransfer(_types, _atoms);
        // 同窗口拖动走同一条 XDND 消息路径，但放下时直接交付源的数据：不必转换自己的选择，
        // 也不受目标端未实现 INCR 的限制。
        _localData = source == _window.Handle ? _window.ActiveDragData : null;
        _source = source;
        _pendingEnter = true;
        _entered = false;
        _dropPending = false;
        _accepted = false;
        _dropAtom = 0;
        _deadline = 0;
        _lastChosen = DragDropEffects.None;
    }

    void OnPosition(XClientMessageEvent* c)
    {
        ulong source = (ulong)c->l0;
        if (_source == 0 || source != _source) return;

        XdndProtocol.DecodePosition(c->l2, out int rootX, out int rootY);
        int clientX = rootX, clientY = rootY;
        ulong child;
        if (XTranslateCoordinates(_display, _window.RootWindow, _window.Handle, rootX, rootY, &clientX, &clientY, &child) == 0)
        {
            clientX = rootX;
            clientY = rootY;
        }
        double scale = _window.RenderScale;
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1;
        var position = new Point((float)(clientX / scale), (float)(clientY / scale));

        var requested = XdndProtocol.ToEffect((ulong)c->l4, _atoms);
        var allowed = _allowed;
        if (allowed == DragDropEffects.None) allowed = requested != DragDropEffects.None ? requested : XdndProtocol.AskEffects;
        _allowed = allowed;

        var listener = _window.Events as IWindowDragDropEvents;
        DragDropEffects chosen = DragDropEffects.None;
        if (listener is not null)
        {
            var e = new RawDragEvent(_formatData, position, allowed, ReadModifiers());
            chosen = _pendingEnter ? listener.OnDragEnter(e) : listener.OnDragOver(e);
            chosen &= allowed;
            _pendingEnter = false;
            _entered = true;
            _lastModifiers = e.Modifiers;
        }
        else
        {
            _pendingEnter = true;
            _entered = false;
        }

        _accepted = chosen != DragDropEffects.None;
        _lastChosen = chosen;
        _lastPosition = position;
        SendStatus(source, _accepted, chosen);
        XFlush(_display);
    }

    void OnLeave(ulong source)
    {
        if (_source == 0 || source != _source) return;
        Reset(true);
    }

    void OnDrop(XClientMessageEvent* c)
    {
        ulong source = (ulong)c->l0;
        if (_source == 0 || source != _source || !_entered || !_accepted)
        {
            if (_source != 0 && source == _source)
            {
                SendFinished(source, false, DragDropEffects.None);
                Reset(true); // 已交付过 OnDragEnter：必须补发 OnDragLeave
            }
            return;
        }

        // 同窗口拖动：源就在本进程内，直接把数据交给监听者，跳过选择转换（内容完整，且不受 INCR 限制）。
        if (_localData is DataTransfer local)
        {
            var localListener = _window.Events as IWindowDragDropEvents;
            DragDropEffects localChosen = DragDropEffects.None;
            if (localListener is not null)
            {
                var le = new RawDragEvent(local, _lastPosition, _allowed, _lastModifiers);
                localChosen = localListener.OnDrop(le) & _allowed;
            }
            _lastChosen = localChosen;
            SendFinished(source, localChosen != DragDropEffects.None, localChosen);
            Reset(localListener is null); // OnDrop 已交付时不补发 leave
            XFlush(_display);
            return;
        }

        var kind = XdndProtocol.ChoosePayload(_types, _atoms, out ulong targetAtom);
        if (kind == XdndPayloadKind.None || targetAtom == 0)
        {
            SendFinished(source, false, DragDropEffects.None);
            Reset(true); // 已交付过 OnDragEnter：必须补发 OnDragLeave
            return;
        }

        ulong time = (ulong)c->l2;
        if (time == 0) time = _platform.LastEventTime;
        _dropAtom = targetAtom;
        _dropPending = true;
        _deadline = LibC.MonotonicTicks() + DropTimeoutTicks;
        XDeleteProperty(_display, _window.Handle, _atoms.Property);
        int status = XConvertSelection(_display, _atoms.Selection, targetAtom, _atoms.Property, _window.Handle, time);
        if (status == 0)
        {
            FinishDrop(false);
            return;
        }
        XFlush(_display);
    }

    void OnSelectionNotify(XSelectionEvent* s)
    {
        if (!_dropPending) return;
        if (s->property == 0)
        {
            FinishDrop(false);
            return;
        }
        if (!TryReadProperty(_display, _window.Handle, s->property, true, XdndData.MaxBytes, out ulong type, out _, out var bytes, out long after)
            || after > 0 || type == _atoms.Incr)
        {
            // INCR 传输未实现：大对象按拒绝处理（in-app 拖放不受影响）
            FinishDrop(false);
            return;
        }

        var data = BuildData(_dropAtom, bytes);
        var listener = _window.Events as IWindowDragDropEvents;
        DragDropEffects chosen = DragDropEffects.None;
        bool delivered = false;
        if (listener is not null && data is not null)
        {
            var e = new RawDragEvent(data, _lastPosition, _allowed, _lastModifiers);
            chosen = listener.OnDrop(e) & _allowed;
            delivered = true;
        }
        _lastChosen = chosen;
        SendFinished(_source, chosen != DragDropEffects.None, chosen);
        Reset(!delivered); // 监听者 / 数据缺失时算失败，补发 OnDragLeave
        XFlush(_display);
    }

    DataTransfer? BuildData(ulong atom, byte[] bytes)
    {
        if (atom == _atoms.UriList)
        {
            var parsed = XdndData.ParseUriList(XdndData.DecodeUtf8Text(bytes));
            if (parsed.IsEmpty) return null;
            StorageTransferPaths.ClassifyLocalPaths(
                parsed.Files,
                static p => new LinuxStorageFile(p),
                static p => new LinuxStorageFolder(p),
                out var files,
                out var folders);
            return new DataTransfer { Files = files, Folders = folders, Uris = parsed.Uris };
        }
        if (atom == _atoms.Html)
        {
            string? html = XdndData.DecodeUtf8Text(bytes);
            return html is null ? null : new DataTransfer { Html = html };
        }
        string? text = atom == _atoms.String || atom == _atoms.Text
            ? XdndData.DecodeLatin1Text(bytes)
            : XdndData.DecodeUtf8Text(bytes);
        return text is null ? null : new DataTransfer { Text = text };
    }

    void FinishDrop(bool success)
    {
        if (_source != 0) SendFinished(_source, success, success ? _lastChosen : DragDropEffects.None);
        Reset(true); // 转换失败 / 超时：已交付的 OnDragEnter 必须以 OnDragLeave 结束
        XFlush(_display);
    }

    void SendStatus(ulong target, bool accepted, DragDropEffects chosen)
    {
        if (target == 0) return;
        var ev = default(XEvent);
        ev.xclient.type = ClientMessage;
        ev.xclient.window = target;
        ev.xclient.message_type = _atoms.Status;
        ev.xclient.format = 32;
        ev.xclient.l0 = (long)_window.Handle;
        ev.xclient.l1 = accepted ? 1 : 0;
        ev.xclient.l2 = 0;
        ev.xclient.l3 = 0;
        ev.xclient.l4 = accepted ? (long)XdndProtocol.ToAction(chosen, _atoms) : 0;
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void SendFinished(ulong target, bool success, DragDropEffects chosen)
    {
        if (target == 0) return;
        var ev = default(XEvent);
        ev.xclient.type = ClientMessage;
        ev.xclient.window = target;
        ev.xclient.message_type = _atoms.Finished;
        ev.xclient.format = 32;
        ev.xclient.l0 = (long)_window.Handle;
        ev.xclient.l1 = success ? 1 : 0;
        ev.xclient.l2 = success ? (long)XdndProtocol.ToAction(chosen, _atoms) : 0;
        ev.xclient.l3 = 0;
        ev.xclient.l4 = 0;
        XSendEvent(_display, target, 0, 0, &ev);
    }

    void Reset(bool notifyLeave)
    {
        bool wasEntered = _entered;
        _source = 0;
        _types.Clear();
        _formatData = new DataTransfer();
        _localData = null;
        _allowed = DragDropEffects.None;
        _entered = false;
        _pendingEnter = false;
        _dropPending = false;
        _accepted = false;
        _dropAtom = 0;
        _deadline = 0;
        _lastChosen = DragDropEffects.None;
        if (notifyLeave && wasEntered) (_window.Events as IWindowDragDropEvents)?.OnDragLeave();
    }

    KeyModifiers ReadModifiers()
    {
        ulong root, child;
        int rootX, rootY, winX, winY;
        uint mask = 0;
        int ok = XQueryPointer(_display, _window.RootWindow, &root, &child, &rootX, &rootY, &winX, &winY, &mask);
        return ok != 0 ? KeyMap.Modifiers(mask) : KeyModifiers.None;
    }

    ulong[] ReadAtomList(ulong window, ulong property, int maxCount)
    {
        if (window == 0 || property == 0) return Array.Empty<ulong>();
        XErrors.Trap();
        ulong actualType = 0, count = 0, after = 0;
        int format = 0;
        byte* data = null;
        int status = XGetWindowProperty(_display, window, property, 0, maxCount, 0, AnyPropertyType,
            &actualType, &format, &count, &after, &data);
        XSync(_display, 0);
        int error = XErrors.Untrap();
        try
        {
            if (error != 0 || status != 0 || data == null || actualType != XA_ATOM || format != 32 || count == 0)
                return Array.Empty<ulong>();
            int n = (int)Math.Min(count, (ulong)maxCount);
            var result = new ulong[n];
            long* p = (long*)data;
            for (int i = 0; i < n; i++) result[i] = (ulong)p[i];
            return result;
        }
        finally
        {
            if (data != null) XFree(data);
        }
    }

    /// <summary>读取属性（最多 <paramref name="maxBytes"/>），8 / 16 / 32 位格式都按字节返回。</summary>
    static bool TryReadProperty(IntPtr display, ulong window, ulong property, bool delete, long maxBytes,
        out ulong type, out int format, out byte[] data, out long bytesAfter)
    {
        type = 0;
        format = 0;
        data = Array.Empty<byte>();
        bytesAfter = 0;
        if (window == 0 || property == 0) return false;
        XErrors.Trap();
        ulong actualType = 0, nitems = 0, after = 0;
        int actualFormat = 0;
        byte* prop = null;
        long length = Math.Max(1, (maxBytes + 3) / 4);
        int status = XGetWindowProperty(display, window, property, 0, length, delete ? 1 : 0, AnyPropertyType,
            &actualType, &actualFormat, &nitems, &after, &prop);
        XSync(display, 0);
        int error = XErrors.Untrap();
        try
        {
            if (error != 0 || status != 0) return false;
            type = actualType;
            format = actualFormat;
            bytesAfter = (long)Math.Min(after, (ulong)long.MaxValue);
            long unit = actualFormat == 32 ? 8 : actualFormat == 16 ? 2 : 1;
            long bytes = (long)Math.Min(nitems, (ulong)int.MaxValue) * unit;
            if (bytes > maxBytes) return false;
            if (prop != null && bytes > 0)
            {
                data = new byte[bytes];
                Marshal.Copy((IntPtr)prop, data, 0, (int)bytes);
            }
            return true;
        }
        finally
        {
            if (prop != null) XFree(prop);
        }
    }
}
