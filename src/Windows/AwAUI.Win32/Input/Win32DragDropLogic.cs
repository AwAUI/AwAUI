using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.Win32;

// 本目录（Input/）只含与 Win32 API 无关的纯逻辑：由测试以源码链接方式在任何系统上编译运行，
// 只能使用 netstandard2.0 可用的 API，不能引用 Interop/ 中的 P/Invoke。

/// <summary>OLE 拖放使用的常量与 HRESULT（winerror.h / oleidl.h / objidl.h），纯数值，便于跨平台测试。</summary>
internal static class Win32OleConstants
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_INVALIDARG = unchecked((int)0x80070057);
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int DV_E_FORMATETC = unchecked((int)0x80040064);
    public const int DV_E_LINDEX = unchecked((int)0x80040068);
    public const int DV_E_TYMED = unchecked((int)0x80040069);
    public const int DV_E_DVASPECT = unchecked((int)0x8004006B);
    public const int OLE_E_ADVISENOTSUPPORTED = unchecked((int)0x80040003);
    public const int CO_E_NOTINITIALIZED = unchecked((int)0x800401F0);
    public const int DATA_S_SAMEFORMATETC = 0x00040130;
    public const int DRAGDROP_S_DROP = 0x00040100;
    public const int DRAGDROP_S_CANCEL = 0x00040101;
    public const int DRAGDROP_S_USEDEFAULTCURSORS = 0x00040102;

    // 剪贴板格式（winuser.h）
    public const uint CF_UNICODETEXT = 13;
    public const uint CF_HDROP = 15;

    // IEnumFORMATETC::Next 的 pceltFetched / EnumFormatEtc 的 lDirection
    public const uint DATADIR_GET = 1;
    public const uint DATADIR_SET = 2;

    // FORMATETC / STGMEDIUM
    public const uint DVASPECT_CONTENT = 1;
    public const uint TYMED_HGLOBAL = 1;

    // DROPEFFECT / OLE 拖放的效果位
    public const uint DROPEFFECT_NONE = 0;
    public const uint DROPEFFECT_COPY = 1;
    public const uint DROPEFFECT_MOVE = 2;
    public const uint DROPEFFECT_LINK = 4;

    // DoDragDrop / QueryContinueDrag 的键状态位（oleidl.h）
    public const int MK_LBUTTON = 0x0001;
    public const int MK_RBUTTON = 0x0002;
    public const int MK_SHIFT = 0x0004;
    public const int MK_CONTROL = 0x0008;
    public const int MK_MBUTTON = 0x0010;
    public const int MK_ALT = 0x0020;

    // GMEM_MOVEABLE / GlobalAlloc
    public const uint GMEM_MOVEABLE = 0x0002;
}

/// <summary>POINTL（objidl.h）：8 字节，屏幕物理像素。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Win32PointL
{
    public int X;
    public int Y;
}

/// <summary>
/// FORMATETC（objidl.h）。x64 为 32 字节，x86 为 20 字节：cfFormat(2) + 填充 + ptd(指针) +
/// dwAspect(4) + lindex(4) + tymed(4)。顺序布局与 SDK 一致。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Win32FormatEtc
{
    public ushort cfFormat;
    public IntPtr ptd;
    public uint dwAspect;
    public int lindex;
    public uint tymed;
}

/// <summary>
/// STGMEDIUM（objidl.h）。x64 为 24 字节，x86 为 12 字节：tymed(4) + 填充 + 联合体指针 + pUnkForRelease。
/// TYMED_HGLOBAL 时 <see cref="data"/> 是 HGLOBAL。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Win32StgMedium
{
    public uint tymed;
    public IntPtr data;
    public IntPtr pUnkForRelease;
}

/// <summary>DROPFILES（shellapi.h）：20 字节，文件列表紧随其后（pFiles 为字节偏移）。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Win32DropFiles
{
    public uint pFiles;
    public int ptX;
    public int ptY;
    public int fNC;
    public int fWide;
}

/// <summary>
/// 一个待提供的剪贴板格式及其 HGLOBAL 内容（C# 15 封闭继承层次）。纯数据（不含 P/Invoke），格式名到格式 ID 的解析由窗口后端完成，
/// 因此选择与编码逻辑可以在任意系统上测试。
/// </summary>
internal closed class Win32DragFormat(byte[] bytes)
{
    /// <summary>写入 HGLOBAL 的字节。</summary>
    public byte[] Bytes { get; } = bytes ?? throw new ArgumentNullException(nameof(bytes));
}

/// <summary>CF_UNICODETEXT（UTF-16、NUL 结尾）。</summary>
internal sealed class Win32UnicodeTextDragFormat(byte[] bytes) : Win32DragFormat(bytes);

/// <summary>CF_HDROP（DROPFILES + 文件列表）。</summary>
internal sealed class Win32HDropDragFormat(byte[] bytes) : Win32DragFormat(bytes);

/// <summary>按名称注册的格式：HTML Format、CFSTR_INETURLW 或应用自定义格式。</summary>
internal sealed class Win32RegisteredDragFormat(string name, byte[] bytes) : Win32DragFormat(bytes)
{
    public string Name { get; } = name;
}

/// <summary>
/// OLE 拖放的纯逻辑：效果位映射、CF_UNICODETEXT 与 CF_HDROP 的编解码、客户区坐标换算。
/// 读取侧把拖放数据视为不可信：所有偏移与长度都以实际字节数为界，路径经 <see cref="Win32Path"/> 校验。
/// </summary>
internal static class Win32DragDropLogic
{
    /// <summary>一次拖放中文件数量的上限（与剪贴板一致）。</summary>
    public const int MaxFiles = 4096;

    /// <summary>CFSTR_INETURLW：以宽字符 NUL 结尾字符串提供的 URL（urlmon 注册的格式名）。</summary>
    public const string InternetUrlFormat = "UniformResourceLocatorW";

    /// <summary>RegisterClipboardFormatW 接受的最大名称长度。</summary>
    public const int MaxFormatNameLength = 255;

    /// <summary>单个自定义格式写入 HGLOBAL 的字节上限（与读取侧一致）。</summary>
    public const int MaxCustomBytes = 16 * 1024 * 1024;

    /// <summary>校验 IDataObject::GetData / QueryGetData 请求的 FORMATETC 是否与只提供 HGLOBAL 内容的拖动源兼容。</summary>
    public static int ValidateHGlobalFormatEtc(in Win32FormatEtc format)
    {
        if (format.dwAspect != Win32OleConstants.DVASPECT_CONTENT) return Win32OleConstants.DV_E_DVASPECT;
        if (format.lindex != -1) return Win32OleConstants.DV_E_LINDEX;
        if ((format.tymed & Win32OleConstants.TYMED_HGLOBAL) == 0) return Win32OleConstants.DV_E_TYMED;
        return Win32OleConstants.S_OK;
    }

    /// <summary>OLE DROPEFFECT → <see cref="DragDropEffects"/>；未知位被丢弃。</summary>
    public static DragDropEffects ToEffects(uint oleEffects)
    {
        var effects = DragDropEffects.None;
        if ((oleEffects & Win32OleConstants.DROPEFFECT_COPY) != 0) effects |= DragDropEffects.Copy;
        if ((oleEffects & Win32OleConstants.DROPEFFECT_MOVE) != 0) effects |= DragDropEffects.Move;
        if ((oleEffects & Win32OleConstants.DROPEFFECT_LINK) != 0) effects |= DragDropEffects.Link;
        return effects;
    }

    /// <summary><see cref="DragDropEffects"/> → OLE DROPEFFECT。</summary>
    public static uint ToOleEffects(DragDropEffects effects)
    {
        uint ole = Win32OleConstants.DROPEFFECT_NONE;
        if ((effects & DragDropEffects.Copy) != 0) ole |= Win32OleConstants.DROPEFFECT_COPY;
        if ((effects & DragDropEffects.Move) != 0) ole |= Win32OleConstants.DROPEFFECT_MOVE;
        if ((effects & DragDropEffects.Link) != 0) ole |= Win32OleConstants.DROPEFFECT_LINK;
        return ole;
    }

    /// <summary>OLE 键状态 + 当前 Win 键状态 → <see cref="KeyModifiers"/>。</summary>
    public static KeyModifiers ToModifiers(int keyState, bool meta)
    {
        var modifiers = KeyModifiers.None;
        if ((keyState & Win32OleConstants.MK_SHIFT) != 0) modifiers |= KeyModifiers.Shift;
        if ((keyState & Win32OleConstants.MK_CONTROL) != 0) modifiers |= KeyModifiers.Control;
        if ((keyState & Win32OleConstants.MK_ALT) != 0) modifiers |= KeyModifiers.Alt;
        if (meta) modifiers |= KeyModifiers.Meta;
        return modifiers;
    }

    /// <summary>屏幕物理像素 → 客户区逻辑像素（DIP）。比例无效（≤ 0 / NaN / ∞）时按 1 处理。</summary>
    public static Point ClientDips(int x, int y, double scale)
    {
        double s = scale;
        if (double.IsNaN(s) || double.IsInfinity(s) || s <= 0) s = 1;
        return new Point((float)(x / s), (float)(y / s));
    }

    /// <summary>
    /// 选择拖动源实际要提供的格式（按固定顺序：文本、文件、HTML、URL、自定义）：
    /// <list type="bullet">
    /// <item>文本：<see cref="DataTransfer.Text"/>；没有文本但有 HTML 时用 HTML 的纯文本。</item>
    /// <item>文件：合法的绝对路径编码为 CF_HDROP。</item>
    /// <item>HTML：注册格式 "HTML Format"。</item>
    /// <item>URL：只提供第一个非文件 URI，注册格式 "UniformResourceLocatorW"（CFSTR_INETURLW），宽字符 NUL 结尾。</item>
    /// <item>自定义：每个非空名称 / 非空内容按名称注册；已经以标准格式提供的同名项被忽略（避免重复）。</item>
    /// </list>
    /// 空数据、非法项和不支持的数据返回空列表，不抛异常。
    /// </summary>
    public static IReadOnlyList<Win32DragFormat> SelectFormats(DataTransfer? data)
    {
        var formats = new List<Win32DragFormat>();
        if (data is null) return formats;

        string? text = data.Text;
        if (text is null && data.Html is not null) text = Win32ClipboardHtml.ToPlainText(data.Html);
        if (!string.IsNullOrEmpty(text))
            formats.Add(new Win32UnicodeTextDragFormat(EncodeUnicodeText(text)));

        var paths = new List<string>();
        foreach (var file in data.Files)
        {
            if (file is null) continue;
            if (Win32Path.IsSafeAbsolutePath(file.Path)) paths.Add(file.Path);
        }
        var drop = BuildHDrop(paths);
        if (drop is not null) formats.Add(new Win32HDropDragFormat(drop));

        bool hasHtml = !string.IsNullOrEmpty(data.Html);
        if (hasHtml)
            formats.Add(new Win32RegisteredDragFormat(Win32ClipboardHtml.FormatName, Win32ClipboardHtml.Encode(data.Html!)));

        bool hasUrl = false;
        if (data.Uris.Count > 0 && data.Uris[0] is { } uri)
        {
            string url = uri.AbsoluteUri;
            if (!string.IsNullOrEmpty(url))
            {
                formats.Add(new Win32RegisteredDragFormat(InternetUrlFormat, EncodeWideStringZ(url)));
                hasUrl = true;
            }
        }

        foreach (var pair in data.Custom)
        {
            string? name = pair.Key;
            byte[]? bytes = pair.Value;
            if (name is null || name.Length == 0 || bytes is null || bytes.Length == 0) continue;
            if (name.Length > MaxFormatNameLength || bytes.Length > MaxCustomBytes) continue;
            // 已经以标准格式提供同名内容时不重复登记（否则目标会看到两个相同格式 ID）。
            if (hasHtml && string.Equals(name, Win32ClipboardHtml.FormatName, StringComparison.Ordinal)) continue;
            if (hasUrl && string.Equals(name, InternetUrlFormat, StringComparison.Ordinal)) continue;
            formats.Add(new Win32RegisteredDragFormat(name, bytes));
        }
        return formats;
    }

    /// <summary>宽字符、NUL 结尾的字符串（CFSTR_INETURLW 的内容）；空串返回空数组。</summary>
    public static byte[] EncodeWideStringZ(string? text)
    {
        if (text is null || text.Length == 0) return Array.Empty<byte>();
        int length = Math.Min(text.Length, Clipboard.MaxTextLength);
        var bytes = new byte[(length + 1) * 2];
        Encoding.Unicode.GetBytes(text, 0, length, bytes, 0);
        return bytes;
    }

    /// <summary>宽字符、NUL 结尾的字符串 → string。没有内容（空块、全 NUL）时返回 null，长度以 <see cref="Clipboard.MaxTextLength"/> 为界。</summary>
    public static string? DecodeWideStringZ(byte[]? data)
    {
        if (data is null || data.Length < 2) return null;
        int capacity = data.Length / 2;
        int length = 0;
        while (length < capacity && (data[length * 2] != 0 || data[length * 2 + 1] != 0)) length++;
        if (length == 0) return null;
        length = Math.Min(length, Clipboard.MaxTextLength);
        var chars = new char[length];
        for (int i = 0; i < length; i++)
            chars[i] = (char)(data[i * 2] | (data[i * 2 + 1] << 8));
        return new string(chars);
    }

    /// <summary>
    /// 解析 CF_UNICODETEXT / 用户拖动文本的字节：小端 UTF-16、以 NUL 结尾、上限 <see cref="Clipboard.MaxTextLength"/> 个码元，
    /// 不切开代理对，换行规范为 LF。没有内容时返回 null。
    /// </summary>
    public static string? DecodeUnicodeText(byte[]? data)
    {
        if (data is null || data.Length < 2) return null;
        int capacity = data.Length / 2;
        int length = 0;
        while (length < capacity && (data[length * 2] != 0 || data[length * 2 + 1] != 0)) length++;
        if (length == 0) return null;
        int max = Math.Min(length, Clipboard.MaxTextLength);
        if (max > 0)
        {
            char last = (char)(data[(max - 1) * 2] | (data[(max - 1) * 2 + 1] << 8));
            if (char.IsHighSurrogate(last)) max--;
        }
        var chars = new char[max];
        for (int i = 0; i < max; i++)
            chars[i] = (char)(data[i * 2] | (data[i * 2 + 1] << 8));
        return Clipboard.NormalizeNewlines(new string(chars));
    }

    /// <summary>文本 → CF_UNICODETEXT 字节（CRLF、NUL 结尾）。</summary>
    public static byte[] EncodeUnicodeText(string? text)
    {
        string normalized = Win32ClipboardText.ToCrLf(Clipboard.LimitLength(text ?? string.Empty));
        var bytes = new byte[(normalized.Length + 1) * 2];
        Encoding.Unicode.GetBytes(normalized, 0, normalized.Length, bytes, 0);
        return bytes;
    }

    /// <summary>CF_HDROP 字节 → 绝对路径列表。偏移 / 长度越界、路径非法或重复 NUL 提前结束时安全返回已有项。</summary>
    public static IReadOnlyList<string> ParseHDrop(byte[]? data)
    {
        if (data is null || data.Length < 20) return Array.Empty<string>();
        uint offset = ReadUInt32(data, 0);
        int wide = ReadInt32(data, 16);
        if (offset < 20 || offset >= data.Length) return Array.Empty<string>();

        var paths = new List<string>();
        if (wide != 0)
        {
            int chars = (data.Length - (int)offset) / 2;
            int at = 0;
            while (at < chars && paths.Count < MaxFiles)
            {
                int end = at;
                while (end < chars && ReadUInt16(data, (int)offset + end * 2) != 0) end++;
                if (end == at) break; // 双 NUL 结束
                int length = end - at;
                if (length <= Win32Path.MaxPath)
                {
                    var buffer = new char[length];
                    for (int i = 0; i < length; i++)
                        buffer[i] = (char)ReadUInt16(data, (int)offset + (at + i) * 2);
                    string path = new string(buffer);
                    if (Win32Path.IsSafeAbsolutePath(path)) paths.Add(path);
                }
                at = end + 1;
            }
        }
        else
        {
            int bytes = data.Length - (int)offset;
            int at = 0;
            while (at < bytes && paths.Count < MaxFiles)
            {
                int end = at;
                while (end < bytes && data[(int)offset + end] != 0) end++;
                if (end == at) break;
                int length = end - at;
                if (length <= Win32Path.MaxPath)
                {
                    string path = Encoding.UTF8.GetString(data, (int)offset + at, length);
                    if (Win32Path.IsSafeAbsolutePath(path)) paths.Add(path);
                }
                at = end + 1;
            }
        }
        return paths;
    }

    /// <summary>绝对路径列表 → CF_HDROP 字节（20 字节头 + UTF-16 双 NUL 结尾列表）；没有合法路径或超过上限时返回 null。</summary>
    public static byte[]? BuildHDrop(IReadOnlyList<string>? paths)
    {
        if (paths is null) return null;
        var valid = new List<string>();
        long chars = 1; // 末尾第二个 NUL
        for (int i = 0; i < paths.Count && valid.Count < MaxFiles; i++)
        {
            string? path = paths[i];
            if (!Win32Path.IsSafeAbsolutePath(path)) continue;
            chars += path!.Length + 1;
            if (chars > Clipboard.MaxTextLength) return null;
            valid.Add(path!);
        }
        if (valid.Count == 0) return null;

        string list = string.Join("\0", valid) + "\0\0";
        int header = 20;
        var data = new byte[header + list.Length * 2];
        WriteUInt32(data, 0, (uint)header);
        WriteInt32(data, 16, 1);
        Encoding.Unicode.GetBytes(list, 0, list.Length, data, header);
        return data;
    }

    static ushort ReadUInt16(byte[] data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));

    static uint ReadUInt32(byte[] data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    static int ReadInt32(byte[] data, int offset) => unchecked((int)ReadUInt32(data, offset));

    static void WriteUInt32(byte[] data, int offset, uint value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }

    static void WriteInt32(byte[] data, int offset, int value) => WriteUInt32(data, offset, unchecked((uint)value));
}
