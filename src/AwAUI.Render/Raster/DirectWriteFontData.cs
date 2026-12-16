using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace AwAUI.Render.Raster;

/// <summary>
/// IDWriteInMemoryFontFileLoader 的 ownerObject。只为大字体保留不可移动的地址；
/// DirectWrite 可能在字型被释放后继续缓存文件，最后一次 Release 才能解除固定。
/// </summary>
internal sealed unsafe class DirectWriteFontData
{
    // MemoryManager.Pin 可以只返回裸指针（如 FontFileData），因此还要保留映射本身。
    readonly ReadOnlyMemory<byte> _data;
    MemoryHandle _pin;

    DirectWriteFontData(ReadOnlyMemory<byte> data)
    {
        _data = data;
        _pin = data.Pin();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Owner
    {
        public nint Vtable;
        public nint Handle;
        public int References;
    }

    static readonly nint s_vtable = CreateVtable();
    static nint CreateVtable()
    {
        var table = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(DirectWriteFontData), 3 * sizeof(nint));
        table[0] = (nint)(delegate* unmanaged[Stdcall]<Owner*, Guid*, void**, int>)&QueryInterface;
        table[1] = (nint)(delegate* unmanaged[Stdcall]<Owner*, uint>)&AddRef;
        table[2] = (nint)(delegate* unmanaged[Stdcall]<Owner*, uint>)&Release;
        return (nint)table;
    }

    public static int CreateFile(nint loader, nint factory, ReadOnlyMemory<byte> data, nint* file)
    {
        var create = (delegate* unmanaged[Stdcall]<nint, nint, byte*, uint, nint, nint*, int>)(*(nint**)loader)[4];
        // 小数组不长期固定在 SOH。映射文件和大型数组复用原地址，不再复制整个 TTC。
        DirectWriteFontData? memory = null;
        if (data.Length >= 85_000)
        {
            try { memory = new DirectWriteFontData(data); }
            catch (NotSupportedException) { } // 自定义 MemoryManager 不支持固定，交给 DirectWrite 复制。
        }
        if (memory is null)
        {
            fixed (byte* bytes = data.Span)
                return create(loader, factory, bytes, (uint)data.Length, 0, file);
        }
        Owner* owner = null;
        try
        {
            owner = (Owner*)NativeMemory.AllocZeroed((nuint)sizeof(Owner));
            owner->Vtable = s_vtable;
            owner->References = 1;
            owner->Handle = GCHandle.ToIntPtr(GCHandle.Alloc(memory));
            return create(loader, factory, (byte*)memory._pin.Pointer, (uint)data.Length, (nint)owner, file);
        }
        finally
        {
            if (owner != null && owner->Handle != 0) DropReference(owner);
            else
            {
                NativeMemory.Free(owner);
                memory._pin.Dispose();
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryInterface(Owner* owner, Guid* iid, void** result)
    {
        if (result == null) return unchecked((int)0x80004003); // E_POINTER
        *result = null;
        if (iid == null || *iid != new Guid("00000000-0000-0000-C000-000000000046"))
            return unchecked((int)0x80004002); // E_NOINTERFACE
        Interlocked.Increment(ref owner->References);
        *result = owner;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static uint AddRef(Owner* owner) => (uint)Interlocked.Increment(ref owner->References);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static uint Release(Owner* owner) => DropReference(owner);

    static uint DropReference(Owner* owner)
    {
        int count = Interlocked.Decrement(ref owner->References);
        if (count == 0)
        {
            var handle = GCHandle.FromIntPtr(owner->Handle);
            var memory = (DirectWriteFontData)handle.Target!;
            handle.Free();
            NativeMemory.Free(owner);
            memory._pin.Dispose();
            GC.KeepAlive(memory._data);
        }
        return (uint)count;
    }
}
