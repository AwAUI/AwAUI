using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 拖动源的 <c>IDataObject</c>：手写 vtable，提供实际存在的格式——CF_UNICODETEXT、CF_HDROP、"HTML Format"、
/// CFSTR_INETURLW（第一个非文件 URL）以及应用自定义格式（RegisterClipboardFormatW）。
/// 数据在构造时一次性编码为字节，GetData 时复制到新的 HGLOBAL，所有权交给目标（由它 ReleaseStgMedium）。
/// EnumFormatEtc 用同一份格式表返回最小的 <c>IEnumFORMATETC</c>。
/// </summary>
internal sealed unsafe class Win32DragDataObject : Win32ComObject, IDisposable
{
    static readonly Guid s_iidDataObject = new("0000010e-0000-0000-C000-000000000046");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetDataCallback(IntPtr self, Win32FormatEtc* format, Win32StgMedium* medium);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetDataHereCallback(IntPtr self, Win32FormatEtc* format, Win32StgMedium* medium);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int QueryGetDataCallback(IntPtr self, Win32FormatEtc* format);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetCanonicalFormatEtcCallback(IntPtr self, Win32FormatEtc* input, Win32FormatEtc* output);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SetDataCallback(IntPtr self, Win32FormatEtc* format, Win32StgMedium* medium, int release);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int EnumFormatEtcCallback(IntPtr self, uint direction, out IntPtr enumerator);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int AdviseCallback(IntPtr self, Win32FormatEtc* format, uint flags, IntPtr adviseSink, out uint connection);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int UnadviseCallback(IntPtr self, uint connection);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int EnumAdviseCallback(IntPtr self, out IntPtr enumerator);

    static readonly GetDataCallback s_getData = GetData;
    static readonly GetDataHereCallback s_getDataHere = GetDataHere;
    static readonly QueryGetDataCallback s_queryGetData = QueryGetData;
    static readonly GetCanonicalFormatEtcCallback s_getCanonicalFormatEtc = GetCanonicalFormatEtc;
    static readonly SetDataCallback s_setData = SetData;
    static readonly EnumFormatEtcCallback s_enumFormatEtc = EnumFormatEtc;
    static readonly AdviseCallback s_dAdvise = DAdvise;
    static readonly UnadviseCallback s_dUnadvise = DUnadvise;
    static readonly EnumAdviseCallback s_enumDAdvise = EnumDAdvise;

    static readonly IntPtr s_vtable = BuildVtable(
        Fn(s_queryInterface), Fn(s_addRef), Fn(s_release),
        Fn(s_getData), Fn(s_getDataHere), Fn(s_queryGetData), Fn(s_getCanonicalFormatEtc), Fn(s_setData), Fn(s_enumFormatEtc),
        Fn(s_dAdvise), Fn(s_dUnadvise), Fn(s_enumDAdvise));

    sealed class StoredEntry
    {
        public Win32FormatEtc Format;
        public Win32StgMedium Medium;
    }

    readonly Win32FormatEtc[] _formats;
    readonly byte[][] _payloads;
    readonly object _storeGate = new();
    readonly List<StoredEntry> _stored = new();

    internal Win32DragDataObject(DataTransfer data)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        var selected = Win32DragDropLogic.SelectFormats(data);
        var formats = new List<Win32FormatEtc>(selected.Count);
        var payloads = new List<byte[]>(selected.Count);
        var seen = new HashSet<ushort>();
        foreach (var format in selected)
        {
            ushort id = ResolveFormat(format);
            if (id == 0 || !seen.Add(id)) continue;
            formats.Add(new Win32FormatEtc
            {
                cfFormat = id,
                ptd = IntPtr.Zero,
                dwAspect = Win32OleConstants.DVASPECT_CONTENT,
                lindex = -1,
                tymed = Win32OleConstants.TYMED_HGLOBAL,
            });
            payloads.Add(format.Bytes);
        }
        _formats = formats.ToArray();
        _payloads = payloads.ToArray();
    }

    /// <summary>把纯逻辑选出的格式解析为剪贴板格式 ID；注册失败 / 超出 FORMATETC 的 16 位范围时返回 0（跳过）。</summary>
    static ushort ResolveFormat(Win32DragFormat format) => format switch
    {
        Win32UnicodeTextDragFormat => (ushort)Win32OleConstants.CF_UNICODETEXT,
        Win32HDropDragFormat => (ushort)Win32OleConstants.CF_HDROP,
        Win32RegisteredDragFormat reg => Win32DataObjectReader.ClipboardFormat(reg.Name) is var id && id > 0 && id <= ushort.MaxValue ? (ushort)id : (ushort)0,
    };

    int IndexOf(ushort format)
    {
        for (int i = 0; i < _formats.Length; i++)
            if (_formats[i].cfFormat == format) return i;
        return -1;
    }

    protected override Guid InterfaceId => s_iidDataObject;
    protected override IntPtr Vtable => s_vtable;

    public void Dispose() => DisposeCom();

    protected override void OnFinalRelease()
    {
        lock (_storeGate)
        {
            for (int i = 0; i < _stored.Count; i++)
            {
                var med = _stored[i].Medium;
                Ole32.ReleaseStgMedium(&med);
            }
            _stored.Clear();
        }
    }

    static int GetData(IntPtr self, Win32FormatEtc* format, Win32StgMedium* medium)
    {
        try { return FromPointer<Win32DragDataObject>(self).OnGetData(format, medium); }
        catch { return Win32OleConstants.E_FAIL; }
    }

    int OnGetData(Win32FormatEtc* format, Win32StgMedium* medium)
    {
        if (format is null || medium is null) return Win32OleConstants.E_INVALIDARG;
        *medium = default;

        lock (_storeGate)
        {
            for (int i = 0; i < _stored.Count; i++)
            {
                var entry = _stored[i];
                if (entry.Format.cfFormat != format->cfFormat
                    || entry.Format.dwAspect != format->dwAspect
                    || entry.Format.lindex != format->lindex)
                    continue;
                if ((entry.Medium.tymed & format->tymed) == 0)
                    return Win32OleConstants.DV_E_TYMED;
                return CloneStoredMedium(entry.Medium, medium);
            }
        }

        int index = IndexOf(format->cfFormat);
        if (index < 0) return Win32OleConstants.DV_E_FORMATETC;
        int validation = Win32DragDropLogic.ValidateHGlobalFormatEtc(*format);
        if (validation != Win32OleConstants.S_OK) return validation;

        var handle = AllocateGlobal(_payloads[index]);
        if (handle == IntPtr.Zero) return unchecked((int)0x8007000E); // E_OUTOFMEMORY
        medium->tymed = Win32OleConstants.TYMED_HGLOBAL;
        medium->data = handle;
        medium->pUnkForRelease = IntPtr.Zero;
        return Win32OleConstants.S_OK;
    }

    int CloneStoredMedium(in Win32StgMedium stored, Win32StgMedium* dest)
    {
        if (stored.tymed == Win32OleConstants.TYMED_HGLOBAL && stored.data != IntPtr.Zero)
        {
            IntPtr copy = DuplicateGlobal(stored.data);
            if (copy != IntPtr.Zero)
            {
                dest->tymed = Win32OleConstants.TYMED_HGLOBAL;
                dest->data = copy;
                dest->pUnkForRelease = IntPtr.Zero;
                return Win32OleConstants.S_OK;
            }
        }

        // For non-HGLOBAL mediums (e.g. TYMED_ISTREAM / TYMED_GDI stored by IDragSourceHelper),
        // share the handle and bind lifetime to this IDataObject via pUnkForRelease.
        IntPtr selfPtr = InterfacePointer;
        if (selfPtr == IntPtr.Zero) return Win32OleConstants.E_FAIL;
        AddRefCore();
        dest->tymed = stored.tymed;
        dest->data = stored.data;
        dest->pUnkForRelease = selfPtr;
        return Win32OleConstants.S_OK;
    }

    static int GetDataHere(IntPtr self, Win32FormatEtc* format, Win32StgMedium* medium) => Win32OleConstants.E_NOTIMPL;

    static int QueryGetData(IntPtr self, Win32FormatEtc* format)
    {
        try
        {
            if (format is null) return Win32OleConstants.E_INVALIDARG;
            var owner = FromPointer<Win32DragDataObject>(self);
            lock (owner._storeGate)
            {
                for (int i = 0; i < owner._stored.Count; i++)
                {
                    var entry = owner._stored[i];
                    if (entry.Format.cfFormat == format->cfFormat
                        && entry.Format.dwAspect == format->dwAspect
                        && entry.Format.lindex == format->lindex)
                    {
                        return (entry.Medium.tymed & format->tymed) != 0
                            ? Win32OleConstants.S_OK
                            : Win32OleConstants.DV_E_TYMED;
                    }
                }
            }
            if (owner.IndexOf(format->cfFormat) < 0) return Win32OleConstants.DV_E_FORMATETC;
            return Win32DragDropLogic.ValidateHGlobalFormatEtc(*format);
        }
        catch { return Win32OleConstants.E_FAIL; }
    }

    static int GetCanonicalFormatEtc(IntPtr self, Win32FormatEtc* input, Win32FormatEtc* output)
    {
        if (input is null || output is null) return Win32OleConstants.E_INVALIDARG;
        *output = *input;
        output->ptd = IntPtr.Zero;
        return Win32OleConstants.DATA_S_SAMEFORMATETC;
    }

    static int SetData(IntPtr self, Win32FormatEtc* format, Win32StgMedium* medium, int release)
    {
        try { return FromPointer<Win32DragDataObject>(self).OnSetData(format, medium, release != 0); }
        catch { return Win32OleConstants.E_FAIL; }
    }

    int OnSetData(Win32FormatEtc* format, Win32StgMedium* medium, bool release)
    {
        if (format is null || medium is null) return Win32OleConstants.E_INVALIDARG;

        Win32StgMedium owned;
        if (release)
        {
            owned = *medium;
        }
        else if (medium->tymed == Win32OleConstants.TYMED_HGLOBAL && medium->data != IntPtr.Zero)
        {
            IntPtr copy = DuplicateGlobal(medium->data);
            if (copy == IntPtr.Zero) return unchecked((int)0x8007000E); // E_OUTOFMEMORY
            owned = new Win32StgMedium
            {
                tymed = Win32OleConstants.TYMED_HGLOBAL,
                data = copy,
                pUnkForRelease = IntPtr.Zero,
            };
        }
        else
        {
            return Win32OleConstants.E_NOTIMPL;
        }

        var storedFormat = *format;
        storedFormat.ptd = IntPtr.Zero;
        storedFormat.tymed = owned.tymed;

        lock (_storeGate)
        {
            for (int i = 0; i < _stored.Count; i++)
            {
                var existing = _stored[i];
                if (existing.Format.cfFormat == storedFormat.cfFormat
                    && existing.Format.dwAspect == storedFormat.dwAspect
                    && existing.Format.lindex == storedFormat.lindex)
                {
                    var oldMed = existing.Medium;
                    existing.Format = storedFormat;
                    existing.Medium = owned;
                    Ole32.ReleaseStgMedium(&oldMed);
                    return Win32OleConstants.S_OK;
                }
            }
            _stored.Add(new StoredEntry { Format = storedFormat, Medium = owned });
        }
        return Win32OleConstants.S_OK;
    }

    static int EnumFormatEtc(IntPtr self, uint direction, out IntPtr enumerator)
    {
        enumerator = IntPtr.Zero;
        // 拖动源只提供 DATADIR_GET 枚举；DATADIR_SET 按 COM 约定不支持。
        if (direction != Win32OleConstants.DATADIR_GET) return Win32OleConstants.E_NOTIMPL;
        try
        {
            var owner = FromPointer<Win32DragDataObject>(self);
            Win32FormatEtc[] formats;
            lock (owner._storeGate)
            {
                if (owner._stored.Count == 0)
                {
                    formats = owner._formats;
                }
                else
                {
                    var list = new List<Win32FormatEtc>(owner._formats.Length + owner._stored.Count);
                    var seen = new HashSet<ushort>();
                    for (int i = 0; i < owner._stored.Count; i++)
                    {
                        list.Add(owner._stored[i].Format);
                        seen.Add(owner._stored[i].Format.cfFormat);
                    }
                    for (int i = 0; i < owner._formats.Length; i++)
                    {
                        if (seen.Add(owner._formats[i].cfFormat))
                            list.Add(owner._formats[i]);
                    }
                    formats = list.ToArray();
                }
            }
            var item = new Win32FormatEnumerator(formats);
            enumerator = item.InterfacePointer;
            if (enumerator == IntPtr.Zero) return Win32OleConstants.E_FAIL;
            return Win32OleConstants.S_OK;
        }
        catch
        {
            enumerator = IntPtr.Zero;
            return Win32OleConstants.E_FAIL;
        }
    }

    static int DAdvise(IntPtr self, Win32FormatEtc* format, uint flags, IntPtr adviseSink, out uint connection)
    {
        connection = 0;
        return Win32OleConstants.OLE_E_ADVISENOTSUPPORTED;
    }

    static int DUnadvise(IntPtr self, uint connection) => Win32OleConstants.OLE_E_ADVISENOTSUPPORTED;

    static int EnumDAdvise(IntPtr self, out IntPtr enumerator)
    {
        enumerator = IntPtr.Zero;
        return Win32OleConstants.OLE_E_ADVISENOTSUPPORTED;
    }

    /// <summary>把字节复制进新的 GMEM_MOVEABLE 块；失败返回 0。</summary>
    internal static IntPtr AllocateGlobal(byte[] bytes)
    {
        if (bytes.Length == 0) return IntPtr.Zero;
        var handle = Kernel32.GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(ulong)bytes.Length);
        if (handle == IntPtr.Zero) return IntPtr.Zero;
        var p = Kernel32.GlobalLock(handle);
        if (p is null)
        {
            Kernel32.GlobalFree(handle);
            return IntPtr.Zero;
        }
        try
        {
            Marshal.Copy(bytes, 0, (IntPtr)p, bytes.Length);
        }
        finally
        {
            Kernel32.GlobalUnlock(handle);
        }
        return handle;
    }

    static IntPtr DuplicateGlobal(IntPtr source)
    {
        long size = (long)(ulong)Kernel32.GlobalSize(source);
        if (size <= 0 || size > Win32DragDropLogic.MaxCustomBytes) return IntPtr.Zero;
        var srcPtr = Kernel32.GlobalLock(source);
        if (srcPtr is null) return IntPtr.Zero;
        try
        {
            var copy = new byte[size];
            Marshal.Copy((IntPtr)srcPtr, copy, 0, (int)size);
            return AllocateGlobal(copy);
        }
        finally
        {
            Kernel32.GlobalUnlock(source);
        }
    }
}
