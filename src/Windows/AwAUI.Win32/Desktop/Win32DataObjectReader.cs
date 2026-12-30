using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 从拖动源的 <c>IDataObject</c> 读取 <see cref="DataTransfer"/>（CF_UNICODETEXT、CF_HDROP、"HTML Format"、
/// CFSTR_INETURLW/UniformResourceLocatorW）。
/// 直接调用原生 vtable（design/11：不使用运行时 COM 封送）；所有数据都以 GlobalSize 为界，失败时返回空数据而不是抛异常。
/// </summary>
internal static unsafe class Win32DataObjectReader
{
    // IDataObject::GetData 在 vtable 中的下标（IUnknown 的 3 个方法之后）
    const int GetDataIndex = 3;

    static uint s_htmlFormat;

    /// <summary>注册的 "HTML Format" 剪贴板格式 ID；注册失败时为 0。</summary>
    internal static uint HtmlFormat() => ClipboardFormat(Win32ClipboardHtml.FormatName);

    /// <summary>RegisterClipboardFormatW；名称为空 / 过长或注册失败时返回 0。</summary>
    internal static uint ClipboardFormat(string? name)
    {
        if (name is null || name.Length == 0 || name.Length > Win32DragDropLogic.MaxFormatNameLength) return 0;
        if (name == Win32ClipboardHtml.FormatName && s_htmlFormat != 0) return s_htmlFormat;
        try
        {
            uint format;
            fixed (char* p = name)
                format = User32.RegisterClipboardFormatW(p);
            if (name == Win32ClipboardHtml.FormatName) s_htmlFormat = format;
            return format;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    /// <summary>读取所有受支持的格式；<paramref name="dataObject"/> 为 0 时返回空数据。</summary>
    public static DataTransfer Read(IntPtr dataObject, bool dropping = false)
    {
        var data = new DataTransfer();
        if (dataObject == IntPtr.Zero) return data;
        try
        {
            var text = ReadRaw(dataObject, CF_UNICODETEXT);
            if (text is not null) data.Text = Win32DragDropLogic.DecodeUnicodeText(text);

            uint html = HtmlFormat();
            if (html != 0)
            {
                var bytes = ReadRaw(dataObject, html);
                if (bytes is not null) data.Html = Win32ClipboardHtml.Decode(bytes);
            }

            var drop = ReadRaw(dataObject, CF_HDROP);
            if (drop is not null)
            {
                var paths = Win32DragDropLogic.ParseHDrop(drop);
                if (paths.Count > 0)
                {
                    StorageTransferPaths.ClassifyLocalPaths(
                        paths,
                        static p => new Win32StorageFile(p),
                        static p => new Win32StorageFolder(p),
                        out var files,
                        out var folders);
                    data.Files = files;
                    data.Folders = folders;
                }
            }

            if (data.Files.Count == 0 && data.Folders.Count == 0 &&
                ReadRaw(dataObject, ClipboardFormat("FileGroupDescriptorW")) is { Length: >= 4 } descriptors)
            {
                // Never fetch file contents on hover. Copy during Drop on the OLE apartment,
                // before the source can revoke the IDataObject or its temporary streams.
                if (!dropping) data.Custom["Files"] = Array.Empty<byte>();
                else
                {
                    uint contents = ClipboardFormat("FileContents");
                    data.Files = Win32VirtualFiles.Read(descriptors, (index, size, limit) =>
                        ReadRaw(dataObject, contents, index, size, limit));
                }
            }

            // CFSTR_INETURLW（UniformResourceLocatorW）：宽字符 NUL 结尾的 URL。只读取第一个项。
            uint url = ClipboardFormat(Win32DragDropLogic.InternetUrlFormat);
            if (url != 0)
            {
                var bytes = ReadRaw(dataObject, url);
                string? value = Win32DragDropLogic.DecodeWideStringZ(bytes);
                if (!string.IsNullOrEmpty(value) && Uri.TryCreate(value, UriKind.Absolute, out var uri))
                    data.Uris = new[] { uri };
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // 拖动源损坏 / 已退出：当作没有数据，窗口保持安全的「拒绝」行为
        }
        return data;
    }

    const uint TymedStream = 4;

    static byte[]? ReadRaw(IntPtr dataObject, uint format, int index = -1, long expected = -1, int limit = Clipboard.MaxTextLength)
    {
        if (format == 0 || format > ushort.MaxValue) return null;
        try
        {
            var vtable = Marshal.ReadIntPtr(dataObject);
            if (vtable == IntPtr.Zero) return null;
            var entry = Marshal.ReadIntPtr(vtable, GetDataIndex * IntPtr.Size);
            if (entry == IntPtr.Zero) return null;
            // 直接用非托管函数指针调用 vtable。不能用 Marshal.GetDelegateForFunctionPointer：同一进程内
            // （应用内拖放）拖动源的 vtable 由 Marshal.GetFunctionPointerForDelegate 生成，反向查询会命中
            // 运行时缓存并返回原始委托（Win32DragDataObject.GetDataCallback）；把它转换成这里的委托类型
            // 会抛 InvalidCastException，于是所有格式都被当作「没有数据」。
            var getData = (delegate* unmanaged[Stdcall]<IntPtr, Win32FormatEtc*, Win32StgMedium*, int>)entry;
            var fetc = new Win32FormatEtc
            {
                cfFormat = (ushort)format,
                ptd = IntPtr.Zero,
                dwAspect = Win32OleConstants.DVASPECT_CONTENT,
                lindex = index,
                tymed = index < 0 ? Win32OleConstants.TYMED_HGLOBAL : TymedStream,
            };
            var medium = default(Win32StgMedium);
            int hr = getData(dataObject, &fetc, &medium);
            if (hr < 0 && index >= 0)
            {
                medium = default;
                fetc.tymed = Win32OleConstants.TYMED_HGLOBAL;
                hr = getData(dataObject, &fetc, &medium);
            }
            if (hr < 0) return null;
            try
            {
                if (medium.data == IntPtr.Zero) return null;
                if (index >= 0 && medium.tymed == TymedStream) return ReadStream(medium.data, expected, limit);
                if (medium.tymed != Win32OleConstants.TYMED_HGLOBAL) return null;
                var p = Kernel32.GlobalLock(medium.data);
                if (p is null) return null;
                try
                {
                    long size = (long)(ulong)Kernel32.GlobalSize(medium.data);
                    if (size <= 0) return null;
                    if (index >= 0 && (size < expected || (expected < 0 && size > limit))) return null;
                    int length = expected >= 0 ? (int)expected : (int)Math.Min(size, limit);
                    var bytes = new byte[length];
                    Marshal.Copy((IntPtr)p, bytes, 0, length);
                    return bytes;
                }
                finally
                {
                    Kernel32.GlobalUnlock(medium.data);
                }
            }
            finally
            {
                Ole32.ReleaseStgMedium(&medium);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    static byte[]? ReadStream(IntPtr stream, long expected, int limit)
    {
        var methods = *(IntPtr**)stream;
        if (methods == null) return null;
        var read = (delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)methods[3];
        if (read == null) return null;
        // Some providers hand over the stream at the end of their last write.
        // A sequential stream can reject Seek and still support Read.
        var seek = (delegate* unmanaged[Stdcall]<IntPtr, long, uint, ulong*, int>)methods[5];
        if (seek != null) _ = seek(stream, 0, 0, null);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        fixed (byte* p = buffer)
        {
            while (expected < 0 || output.Length < expected)
            {
                uint request = (uint)Math.Min(buffer.Length, (expected < 0 ? limit + 1L : expected) - output.Length);
                uint actual = 0;
                int hr = read(stream, p, request, &actual);
                if (hr < 0 || actual > request || output.Length + actual > limit) return null;
                if (actual == 0) break;
                output.Write(buffer, 0, (int)actual);
                if (hr == 1) break; // S_FALSE at end of stream
            }
        }
        return output.ToArray();
    }
}
