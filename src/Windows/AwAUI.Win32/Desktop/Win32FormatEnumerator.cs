using System;
using System.Runtime.InteropServices;

namespace AwAUI.Win32;

/// <summary>
/// 拖动源 <c>IDataObject</c> 的最小 <c>IEnumFORMATETC</c>（手写 vtable，design/11）：只枚举构造时给出的格式表。
/// <para>
/// 生命周期完全由 COM 客户端持有：<c>EnumFormatEtc</c> / <c>Clone</c> 返回的 +1 引用就是唯一引用，
/// 因此最后一个 <c>Release</c> 在 <see cref="Win32ComObject.OnFinalRelease"/> 中释放 GCHandle 与接口块。
/// </para>
/// </summary>
internal sealed unsafe class Win32FormatEnumerator : Win32ComObject
{
    static readonly Guid s_iidEnumFormatEtc = new("00000103-0000-0000-C000-000000000046");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int NextCallback(IntPtr self, uint count, Win32FormatEtc* formats, uint* fetched);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SkipCallback(IntPtr self, uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ResetCallback(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CloneCallback(IntPtr self, out IntPtr clone);

    static readonly NextCallback s_next = Next;
    static readonly SkipCallback s_skip = Skip;
    static readonly ResetCallback s_reset = Reset;
    static readonly CloneCallback s_clone = Clone;

    static readonly IntPtr s_vtable = BuildVtable(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release), Fn(s_next), Fn(s_skip), Fn(s_reset), Fn(s_clone));

    readonly Win32FormatEtc[] _formats;
    int _index;

    internal Win32FormatEnumerator(Win32FormatEtc[] formats, int index = 0)
    {
        if (formats is null) throw new ArgumentNullException(nameof(formats));
        _formats = (Win32FormatEtc[])formats.Clone();
        _index = index <= 0 ? 0 : Math.Min(index, _formats.Length);
    }

    protected override Guid InterfaceId => s_iidEnumFormatEtc;
    protected override IntPtr Vtable => s_vtable;

    protected override void OnFinalRelease() => DisposeCom();

    static int Next(IntPtr self, uint count, Win32FormatEtc* formats, uint* fetched)
    {
        try { return FromPointer<Win32FormatEnumerator>(self).OnNext(count, formats, fetched); }
        catch
        {
            if (fetched is not null) *fetched = 0;
            return Win32OleConstants.E_FAIL;
        }
    }

    int OnNext(uint count, Win32FormatEtc* formats, uint* fetched)
    {
        if (count > 0 && formats is null) return Win32OleConstants.E_INVALIDARG;
        uint copied = 0;
        while (copied < count && _index < _formats.Length)
        {
            formats[copied] = _formats[_index];
            copied++;
            _index++;
        }
        if (fetched is not null) *fetched = copied;
        return copied == count ? Win32OleConstants.S_OK : Win32OleConstants.S_FALSE;
    }

    static int Skip(IntPtr self, uint count)
    {
        try { return FromPointer<Win32FormatEnumerator>(self).OnSkip(count); }
        catch { return Win32OleConstants.E_FAIL; }
    }

    int OnSkip(uint count)
    {
        if (count == 0) return Win32OleConstants.S_OK;
        int remaining = _formats.Length - _index;
        if (remaining <= 0 || count > (uint)remaining)
        {
            _index = _formats.Length;
            return Win32OleConstants.S_FALSE;
        }
        _index += (int)count;
        return Win32OleConstants.S_OK;
    }

    static int Reset(IntPtr self)
    {
        try
        {
            FromPointer<Win32FormatEnumerator>(self)._index = 0;
            return Win32OleConstants.S_OK;
        }
        catch { return Win32OleConstants.E_FAIL; }
    }

    static int Clone(IntPtr self, out IntPtr clone)
    {
        clone = IntPtr.Zero;
        try
        {
            var source = FromPointer<Win32FormatEnumerator>(self);
            // 新对象从引用计数 1 开始，这个 +1 就是返回给 COM 客户端的引用。
            var copy = new Win32FormatEnumerator(source._formats, source._index);
            clone = copy.InterfacePointer;
            return clone == IntPtr.Zero ? Win32OleConstants.E_FAIL : Win32OleConstants.S_OK;
        }
        catch
        {
            clone = IntPtr.Zero;
            return Win32OleConstants.E_FAIL;
        }
    }
}
