using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Linux.Shared;
using AwAUI.Threading;
using Native = AwAUI.Linux.Gtk.Interop.GtkNative.FileChooser;

namespace AwAUI.Linux.Gtk;

public sealed unsafe partial class GtkWindow : ILinuxFileChooserParent
{
    IntPtr _exportSurface;
    TaskCompletionSource<string>? _exportReady;
    byte[]? _exportHandle;

    IDispatcher ILinuxFileChooserParent.Dispatcher => _platform.Dispatcher;

    bool ILinuxFileChooserParent.TryExport(TaskCompletionSource<string> ready)
    {
        if (_closed || !_visible || _exportSurface != IntPtr.Zero) return false;
        IntPtr surface = Native.Surface(_gtkWindow);
        if (surface == IntPtr.Zero) return false;
        nuint xid = Native.Xid(surface);
        if (xid != 0) return ready.TrySetResult($"x11:{xid:x}");
        if (!Native.CanExport(surface)) return false;

        _exportSurface = surface;
        _exportReady = ready;
        var callback = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, void>)&OnExported;
        if (Native.Export(surface, callback, _gtkWindow, IntPtr.Zero) != 0) return true;
        _exportSurface = IntPtr.Zero;
        _exportReady = null;
        return false;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnExported(IntPtr surface, byte* handle, IntPtr widget)
    {
        if (!s_byWidget.TryGetValue(widget, out var window) || window._exportSurface != surface || window._exportReady is null)
        {
            if (Native.DropHandle != null && handle != null) Native.DropHandle(surface, handle);
            return;
        }
        string? id = Marshal.PtrToStringUTF8((IntPtr)handle);
        if (Native.DropHandle != null && !string.IsNullOrEmpty(id)) window._exportHandle = Encoding.UTF8.GetBytes(id + "\0");
        window._exportReady.TrySetResult(string.IsNullOrEmpty(id) ? "" : "wayland:" + id);
    }

    void ILinuxFileChooserParent.Unexport()
    {
        IntPtr surface = _exportSurface;
        if (surface == IntPtr.Zero) return;
        _exportSurface = IntPtr.Zero;
        _exportReady = null;
        if (Native.Surface(_gtkWindow) == surface)
        {
            // GTK 4.12 起按句柄释放，旧的 unexport_handle 不再执行任何操作。
            if (Native.DropHandle == null) Native.Unexport(surface);
            else if (_exportHandle is not null)
            {
                fixed (byte* id = _exportHandle) Native.DropHandle(surface, id);
            }
        }
        _exportHandle = null;
    }
}
