using System;
using System.Runtime.InteropServices;

namespace AwAUI.Win32;

// 手写 COM vtable（design/11：netstandard2.0 没有 ComWrappers）。这里给拖放用的小型 COM 对象提供
// 引用计数与 { vtable, GCHandle } 接口块；回调经 GCHandle 取回托管对象，与 Accessibility/Win32UiaComProvider.cs 同一模式。

/// <summary>手写 COM 对象的基类：接口块、引用计数与 QueryInterface。</summary>
internal closed unsafe class Win32ComObject
{
    static readonly Guid s_iunknown = new("00000000-0000-0000-C000-000000000046");

    readonly GCHandle _handle;
    readonly object _gate = new();
    IntPtr _block;
    int _refCount = 1; // 托管宿主持有一枚引用
    bool _disposed;

    protected Win32ComObject()
    {
        _handle = GCHandle.Alloc(this, GCHandleType.Normal);
    }

    /// <summary>该对象实现的主要接口 IID（QueryInterface 也接受 IUnknown）。</summary>
    protected abstract Guid InterfaceId { get; }

    /// <summary>静态 vtable（进程生命周期内不释放）。</summary>
    protected abstract IntPtr Vtable { get; }

    /// <summary>COM 接口指针；销毁后返回 <see cref="IntPtr.Zero"/>。</summary>
    internal IntPtr InterfacePointer
    {
        get
        {
            lock (_gate)
            {
                if (_disposed) return IntPtr.Zero;
                if (_block == IntPtr.Zero)
                {
                    _block = Marshal.AllocHGlobal(IntPtr.Size * 2);
                    Marshal.WriteIntPtr(_block, 0, Vtable);
                    Marshal.WriteIntPtr(_block, IntPtr.Size, GCHandle.ToIntPtr(_handle));
                }
                return _block;
            }
        }
    }

    internal static T FromPointer<T>(IntPtr self) where T : Win32ComObject
    {
        var handle = Marshal.ReadIntPtr(self, IntPtr.Size);
        return (T)GCHandle.FromIntPtr(handle).Target!;
    }

    internal uint AddRefCore() => (uint)System.Threading.Interlocked.Increment(ref _refCount);

    internal uint ReleaseCore()
    {
        int count = System.Threading.Interlocked.Decrement(ref _refCount);
        if (count <= 0)
        {
            lock (_gate)
            {
                if (_block != IntPtr.Zero) { Marshal.FreeHGlobal(_block); _block = IntPtr.Zero; }
            }
            OnFinalRelease();
            return 0;
        }
        return (uint)count;
    }

    /// <summary>
    /// 最后一个 COM 引用释放后调用。宿主自己持有一枚引用的对象（用 using / <see cref="DisposeCom"/> 释放）无需处理；
    /// 完全由 COM 持有生命周期的对象（例如 <see cref="Win32FormatEnumerator"/>）在这里释放 GCHandle。
    /// </summary>
    protected virtual void OnFinalRelease() { }

    internal int QueryInterfaceCore(ref Guid iid, out IntPtr interfacePointer)
    {
        lock (_gate)
        {
            if (_disposed) { interfacePointer = IntPtr.Zero; return Win32OleConstants.E_NOINTERFACE; }
            if (iid == InterfaceId || iid == s_iunknown)
            {
                AddRefCore();
                interfacePointer = InterfacePointer;
                return Win32OleConstants.S_OK;
            }
        }
        interfacePointer = IntPtr.Zero;
        return Win32OleConstants.E_NOINTERFACE;
    }

    /// <summary>宿主放弃对象：释放接口块与 GCHandle。必须在原生侧（RegisterDragDrop / DoDragDrop）不再使用之后调用。</summary>
    internal void DisposeCom()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_block != IntPtr.Zero) { Marshal.FreeHGlobal(_block); _block = IntPtr.Zero; }
        }
        if (_handle.IsAllocated) _handle.Free();
    }

    /// <summary>由各个 vtable 回调共用的静态回调：QueryInterface / AddRef / Release。</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    protected delegate int QueryInterfaceDelegate(IntPtr self, ref Guid iid, out IntPtr interfacePointer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    protected delegate uint AddRefDelegate(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    protected delegate uint ReleaseDelegate(IntPtr self);

    protected static readonly QueryInterfaceDelegate s_queryInterface = QueryInterfaceThunk;
    protected static readonly AddRefDelegate s_addRef = AddRefThunk;
    protected static readonly ReleaseDelegate s_release = ReleaseThunk;

    static int QueryInterfaceThunk(IntPtr self, ref Guid iid, out IntPtr interfacePointer) =>
        QueryInterfaceCallback(self, ref iid, out interfacePointer);

    static uint AddRefThunk(IntPtr self) => AddRefCallback(self);

    static uint ReleaseThunk(IntPtr self) => ReleaseCallback(self);

    protected static int QueryInterfaceCallback(IntPtr self, ref Guid iid, out IntPtr interfacePointer)
    {
        try { return FromPointer<Win32ComObject>(self).QueryInterfaceCore(ref iid, out interfacePointer); }
        catch { interfacePointer = IntPtr.Zero; return Win32OleConstants.E_FAIL; }
    }

    protected static uint AddRefCallback(IntPtr self)
    {
        try { return FromPointer<Win32ComObject>(self).AddRefCore(); }
        catch { return 0; }
    }

    protected static uint ReleaseCallback(IntPtr self)
    {
        try { return FromPointer<Win32ComObject>(self).ReleaseCore(); }
        catch { return 0; }
    }

    /// <summary>
    /// 取委托的原生函数指针。泛型重载让调用点静态保留委托类型：CLR 与 NativeAOT 都能生成反向
    /// P/Invoke 存根（非泛型重载类型被擦除，在 NativeAOT 下不可用）。
    /// </summary>
    protected static IntPtr Fn<T>(T method) where T : Delegate =>
        Marshal.GetFunctionPointerForDelegate(method);

    /// <summary>把静态方法指针组成 vtable。</summary>
    protected static IntPtr BuildVtable(params IntPtr[] methods)
    {
        var pointer = Marshal.AllocHGlobal(methods.Length * IntPtr.Size);
        for (int i = 0; i < methods.Length; i++)
            Marshal.WriteIntPtr(pointer, i * IntPtr.Size, methods[i]);
        return pointer;
    }
}
