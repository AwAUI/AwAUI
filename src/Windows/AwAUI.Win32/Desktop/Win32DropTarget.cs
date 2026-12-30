using System;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 窗口作为 OLE 拖放目标：手写 IDropTarget vtable（design/04「拖放」）。RegisterDragDrop 要求窗口线程已
/// <c>OleInitialize</c>；注册失败时窗口只是不接受拖放，不影响其他功能。回调把屏幕物理像素换算为客户区 DIP，
/// 并把读取到的格式交给 <c>Events as IWindowDragDropEvents</c>。
/// </summary>
internal sealed unsafe class Win32DropTarget : Win32ComObject, IDisposable
{
    static readonly Guid s_iidDropTarget = new("00000122-0000-0000-C000-000000000046");
    static readonly Guid s_clsidDragDropHelper = new("4657278A-411B-11d2-839A-00C04FD918D0");
    static readonly Guid s_iidDropTargetHelper = new("4657278B-411B-11d2-839A-00C04FD918D0");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int DragEnterCallback(IntPtr self, IntPtr dataObject, uint keyState, Win32PointL point, ref uint effect);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int DragOverCallback(IntPtr self, uint keyState, Win32PointL point, ref uint effect);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int DragLeaveCallback(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int DropCallback(IntPtr self, IntPtr dataObject, uint keyState, Win32PointL point, ref uint effect);

    static readonly DragEnterCallback s_dragEnter = DragEnter;
    static readonly DragOverCallback s_dragOver = DragOver;
    static readonly DragLeaveCallback s_dragLeave = DragLeave;
    static readonly DropCallback s_drop = Drop;

    static readonly IntPtr s_vtable = BuildVtable(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_dragEnter), Fn(s_dragOver), Fn(s_dragLeave), Fn(s_drop));

    readonly Win32Window _window;
    DataTransfer? _data;
    DragDropEffects _allowed = DragDropEffects.None;
    IntPtr _activeDataObject;
    bool _hostEntered;
    bool _slotEntered;
    volatile bool _detached;
    IntPtr _dropTargetHelper;
    bool _helperProbed;

    internal Win32DropTarget(Win32Window window) => _window = window;

    protected override Guid InterfaceId => s_iidDropTarget;
    protected override IntPtr Vtable => s_vtable;

    public void Dispose()
    {
        _detached = true;
        _data = null;
        _allowed = DragDropEffects.None;
        _hostEntered = false;
        _slotEntered = false;
        ReleaseActiveDataObject();
        DisposeCom();
    }

    void SetActiveDataObject(IntPtr dataObject)
    {
        if (_activeDataObject == dataObject) return;
        ReleaseActiveDataObject();
        if (dataObject == IntPtr.Zero) return;
        IntPtr vtable = Marshal.ReadIntPtr(dataObject);
        IntPtr addRefPtr = Marshal.ReadIntPtr(vtable, 1 * IntPtr.Size);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)addRefPtr)(dataObject);
        _activeDataObject = dataObject;
    }

    void ReleaseActiveDataObject()
    {
        IntPtr obj = _activeDataObject;
        if (obj == IntPtr.Zero) return;
        _activeDataObject = IntPtr.Zero;
        IntPtr vtable = Marshal.ReadIntPtr(obj);
        IntPtr releasePtr = Marshal.ReadIntPtr(vtable, 2 * IntPtr.Size);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)releasePtr)(obj);
    }

    POINT ScreenToClientPx(Win32PointL point)
    {
        var pt = new POINT { X = point.X, Y = point.Y };
        User32.ScreenToClient(_window.Handle, &pt);
        return pt;
    }

    protected override void OnFinalRelease()
    {
        ReleaseHelper();
    }

    IntPtr EnsureHelper()
    {
        if (_dropTargetHelper != IntPtr.Zero || _helperProbed) return _dropTargetHelper;
        _helperProbed = true;
        Guid clsid = s_clsidDragDropHelper;
        Guid iid = s_iidDropTargetHelper;
        if (Ole32.CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out IntPtr helper) >= 0)
            _dropTargetHelper = helper;
        return _dropTargetHelper;
    }

    void ReleaseHelper()
    {
        var helper = _dropTargetHelper;
        if (helper == IntPtr.Zero) return;
        _dropTargetHelper = IntPtr.Zero;
        IntPtr vtable = Marshal.ReadIntPtr(helper);
        IntPtr releasePtr = Marshal.ReadIntPtr(vtable, 2 * IntPtr.Size);
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)releasePtr;
        release(helper);
    }

    void NotifyHelperDragEnter(IntPtr dataObject, Win32PointL point, uint effect)
    {
        var helper = EnsureHelper();
        if (helper == IntPtr.Zero) return;
        try
        {
            IntPtr vtable = Marshal.ReadIntPtr(helper);
            IntPtr fn = Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size);
            var call = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, Win32PointL*, uint, int>)fn;
            call(helper, _window.Handle, dataObject, &point, effect);
        }
        catch { /* Shell drag image helper is best-effort */ }
    }

    void NotifyHelperDragLeave()
    {
        var helper = _dropTargetHelper;
        if (helper == IntPtr.Zero) return;
        try
        {
            IntPtr vtable = Marshal.ReadIntPtr(helper);
            IntPtr fn = Marshal.ReadIntPtr(vtable, 4 * IntPtr.Size);
            var call = (delegate* unmanaged[Stdcall]<IntPtr, int>)fn;
            call(helper);
        }
        catch { }
    }

    void NotifyHelperDragOver(Win32PointL point, uint effect)
    {
        var helper = _dropTargetHelper;
        if (helper == IntPtr.Zero) return;
        try
        {
            IntPtr vtable = Marshal.ReadIntPtr(helper);
            IntPtr fn = Marshal.ReadIntPtr(vtable, 5 * IntPtr.Size);
            var call = (delegate* unmanaged[Stdcall]<IntPtr, Win32PointL*, uint, int>)fn;
            call(helper, &point, effect);
        }
        catch { }
    }

    void NotifyHelperDrop(IntPtr dataObject, Win32PointL point, uint effect)
    {
        var helper = _dropTargetHelper;
        if (helper == IntPtr.Zero) return;
        try
        {
            IntPtr vtable = Marshal.ReadIntPtr(helper);
            IntPtr fn = Marshal.ReadIntPtr(vtable, 6 * IntPtr.Size);
            var call = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Win32PointL*, uint, int>)fn;
            call(helper, dataObject, &point, effect);
        }
        catch { }
    }

    static int DragEnter(IntPtr self, IntPtr dataObject, uint keyState, Win32PointL point, ref uint effect)
    {
        try { return FromPointer<Win32DropTarget>(self).OnDragEnter(dataObject, keyState, point, ref effect); }
        catch { effect = Win32OleConstants.DROPEFFECT_NONE; return Win32OleConstants.E_FAIL; }
    }

    static int DragOver(IntPtr self, uint keyState, Win32PointL point, ref uint effect)
    {
        try { return FromPointer<Win32DropTarget>(self).OnDragOver(keyState, point, ref effect); }
        catch { effect = Win32OleConstants.DROPEFFECT_NONE; return Win32OleConstants.E_FAIL; }
    }

    static int DragLeave(IntPtr self)
    {
        try { return FromPointer<Win32DropTarget>(self).OnDragLeave(); }
        catch { return Win32OleConstants.E_FAIL; }
    }

    static int Drop(IntPtr self, IntPtr dataObject, uint keyState, Win32PointL point, ref uint effect)
    {
        try { return FromPointer<Win32DropTarget>(self).OnDrop(dataObject, keyState, point, ref effect); }
        catch { effect = Win32OleConstants.DROPEFFECT_NONE; return Win32OleConstants.E_FAIL; }
    }

    int OnDragEnter(IntPtr dataObject, uint keyState, Win32PointL point, ref uint effect)
    {
        if (_detached)
        {
            effect = Win32OleConstants.DROPEFFECT_NONE;
            return Win32OleConstants.S_OK;
        }
        SetActiveDataObject(dataObject);
        _allowed = Win32DragDropLogic.ToEffects(effect);
        if (_window.NativeViewHostOrNull is { HasCompositionSlots: true } host)
        {
            var clientPt = ScreenToClientPx(point);
            if (host.TryDispatchDragEnter(dataObject, keyState, clientPt.X, clientPt.Y, ref effect))
            {
                _hostEntered = false;
                _slotEntered = true;
                NotifyHelperDragEnter(dataObject, point, effect);
                return Win32OleConstants.S_OK;
            }
        }
        _slotEntered = false;
        _data = Win32DataObjectReader.Read(dataObject);
        var events = _window.DragDropEvents;
        if (events is null)
        {
            effect = Win32OleConstants.DROPEFFECT_NONE;
            NotifyHelperDragEnter(dataObject, point, effect);
            return Win32OleConstants.S_OK;
        }
        _hostEntered = true;
        var result = events.OnDragEnter(CreateEvent(point, keyState, _allowed));
        effect = Win32DragDropLogic.ToOleEffects(result & _allowed);
        NotifyHelperDragEnter(dataObject, point, effect);
        return Win32OleConstants.S_OK;
    }

    int OnDragOver(uint keyState, Win32PointL point, ref uint effect)
    {
        if (_detached)
        {
            effect = Win32OleConstants.DROPEFFECT_NONE;
            return Win32OleConstants.S_OK;
        }
        if (_window.NativeViewHostOrNull is { HasCompositionSlots: true } host)
        {
            var clientPt = ScreenToClientPx(point);
            if (host.TryDispatchDragOver(_activeDataObject, keyState, clientPt.X, clientPt.Y, ref effect))
            {
                if (_hostEntered)
                {
                    _hostEntered = false;
                    _window.DragDropEvents?.OnDragLeave();
                }
                _slotEntered = true;
                NotifyHelperDragOver(point, effect);
                return Win32OleConstants.S_OK;
            }
        }
        bool exitedSlot = _slotEntered;
        _slotEntered = false;
        var events = _window.DragDropEvents;
        if (events is null)
        {
            effect = Win32OleConstants.DROPEFFECT_NONE;
            NotifyHelperDragOver(point, effect);
            return Win32OleConstants.S_OK;
        }
        // DragOver 的 effect 入参是目标上一次选择的效果；允许集合来自 DragEnter。
        var allowed = _allowed != DragDropEffects.None ? _allowed : Win32DragDropLogic.ToEffects(effect);
        if (_data is null && _activeDataObject != IntPtr.Zero)
            _data = Win32DataObjectReader.Read(_activeDataObject);
        var data = _data ?? new DataTransfer();
        DragDropEffects result;
        if (exitedSlot && !_hostEntered)
        {
            _hostEntered = true;
            result = events.OnDragEnter(CreateEvent(point, keyState, allowed, data));
        }
        else
        {
            result = events.OnDragOver(CreateEvent(point, keyState, allowed, data));
        }
        effect = Win32DragDropLogic.ToOleEffects(result & allowed);
        NotifyHelperDragOver(point, effect);
        return Win32OleConstants.S_OK;
    }

    int OnDragLeave()
    {
        _data = null;
        _allowed = DragDropEffects.None;
        bool wasSlotEntered = _slotEntered;
        _hostEntered = false;
        _slotEntered = false;
        ReleaseActiveDataObject();
        _window.NativeViewHostOrNull?.HandleDragLeave();
        NotifyHelperDragLeave();
        if (_detached) return Win32OleConstants.S_OK;
        if (!wasSlotEntered) _window.DragDropEvents?.OnDragLeave();
        return Win32OleConstants.S_OK;
    }

    int OnDrop(IntPtr dataObject, uint keyState, Win32PointL point, ref uint effect)
    {
        if (_detached)
        {
            _data = null;
            _allowed = DragDropEffects.None;
            _hostEntered = false;
            _slotEntered = false;
            ReleaseActiveDataObject();
            effect = Win32OleConstants.DROPEFFECT_NONE;
            return Win32OleConstants.S_OK;
        }
        if (_window.NativeViewHostOrNull is { HasCompositionSlots: true } host)
        {
            var clientPt = ScreenToClientPx(point);
            if (host.TryDispatchDrop(dataObject, keyState, clientPt.X, clientPt.Y, ref effect))
            {
                if (_hostEntered)
                {
                    _hostEntered = false;
                    _window.DragDropEvents?.OnDragLeave();
                }
                _slotEntered = false;
                _data = null;
                _allowed = DragDropEffects.None;
                ReleaseActiveDataObject();
                NotifyHelperDrop(dataObject, point, effect);
                return Win32OleConstants.S_OK;
            }
        }
        var source = dataObject != IntPtr.Zero ? dataObject : _activeDataObject;
        var data = source != IntPtr.Zero ? Win32DataObjectReader.Read(source, dropping: true) : _data ?? new DataTransfer();
        _data = null;
        var allowed = _allowed != DragDropEffects.None ? _allowed : Win32DragDropLogic.ToEffects(effect);
        _allowed = DragDropEffects.None;
        _hostEntered = false;
        _slotEntered = false;
        ReleaseActiveDataObject();
        var events = _window.DragDropEvents;
        if (events is null)
        {
            effect = Win32OleConstants.DROPEFFECT_NONE;
            NotifyHelperDrop(dataObject, point, effect);
            return Win32OleConstants.S_OK;
        }
        var result = events.OnDrop(CreateEvent(point, keyState, allowed, data));
        effect = Win32DragDropLogic.ToOleEffects(result & allowed);
        NotifyHelperDrop(dataObject, point, effect);
        return Win32OleConstants.S_OK;
    }

    RawDragEvent CreateEvent(Win32PointL point, uint keyState, DragDropEffects allowed, DataTransfer? data = null)
    {
        var position = _window.ClientDipsFromScreen(point.X, point.Y);
        bool meta = User32.GetKeyState(VK_LWIN) < 0 || User32.GetKeyState(VK_RWIN) < 0;
        var modifiers = Win32DragDropLogic.ToModifiers((int)keyState, meta);
        return new RawDragEvent(data ?? _data ?? new DataTransfer(), position, allowed, modifiers);
    }
}
