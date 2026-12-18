using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Linux.Shared;
using AwAUI.Threading;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

public sealed unsafe partial class WaylandWindow : ILinuxFileChooserParent
{
    IntPtr _exported;
    IntPtr* _exportListener;
    TaskCompletionSource<string>? _exportReady;

    IDispatcher ILinuxFileChooserParent.Dispatcher => _platform.Dispatcher;

    bool ILinuxFileChooserParent.TryExport(TaskCompletionSource<string> ready)
    {
        // xdg-foreign v2 只接受 xdg_toplevel；导出 layer_surface 会导致整条连接因协议错误断开。
        if (!IsVisible || _xdgToplevel == IntPtr.Zero || _exported != IntPtr.Zero) return false;
        _exported = _platform.ExportToplevel(_wlSurface);
        if (_exported == IntPtr.Zero) return false;
        _exportReady = ready;
        _exportListener = AllocTable(1, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, byte*, void>)&ExportedHandle);
        return wl_proxy_add_listener(_exported, _exportListener, GCHandle.ToIntPtr(_selfHandle)) == 0;
    }

    [UnmanagedCallersOnly]
    static void ExportedHandle(IntPtr data, IntPtr proxy, byte* handle)
    {
        if (FromUserData(data) is not { } window || window._exported != proxy) return;
        string? id = Marshal.PtrToStringUTF8((IntPtr)handle);
        window._exportReady?.TrySetResult(string.IsNullOrEmpty(id) ? "" : "wayland:" + id);
    }

    void ILinuxFileChooserParent.Unexport()
    {
        if (_exported == IntPtr.Zero) return;
        _exportReady = null;
        MarshalDestroy(_exported, ZXDG_EXPORTED_V2_DESTROY);
        _exported = IntPtr.Zero;
        FreeTable(ref _exportListener);
    }
}
