using System;
using System.Text;

namespace AwAUI.Linux.Shared;

/// <summary>选择器、剪贴板和启动器共用的本机路径校验。</summary>
internal static class LinuxStoragePath
{
    const int MaxPathLength = 4096;

    public static bool HasControlCharacters(string text)
    {
        foreach (var c in text)
            if (c < 0x20 || c == 0x7F) return true;
        return false;
    }

    public static bool IsSafePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/' || path.Length > MaxPathLength) return false;
        if (HasControlCharacters(path)) return false;
        // 外部程序可能按自己的规则规范化路径，拒绝有歧义的 ".." 段。
        return !path.Contains("/../", StringComparison.Ordinal) && !path.EndsWith("/..", StringComparison.Ordinal);
    }

    /// <summary>
    /// 把本机文件 URI 解码为路径（portal 结果、<c>text/uri-list</c> 条目）。只解码一次，保留文件名里的空格、百分号和分隔符。
    /// 不经过 <see cref="Uri.LocalPath"/>：它随宿主系统而变（Windows 上会把 <c>file://localhost/x</c> 映射成 UNC 路径），
    /// 而这里解析的总是 POSIX 路径。
    /// </summary>
    public static string? FromFileUri(string text)
    {
        if (text.Length > MaxPathLength * 3 + 32 || text.AsSpan().IndexOfAny('?', '#') >= 0) return null;
        // 只接受本机 authority，按原始路径校验，避免 Uri 预先折叠 ".." 或把 localhost 映射成 UNC。
        int start;
        if (text.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) start = "file://".Length;
        else if (text.StartsWith("file://localhost/", StringComparison.OrdinalIgnoreCase)) start = "file://localhost".Length;
        else if (text.StartsWith("file:/", StringComparison.OrdinalIgnoreCase) && text.Length > 6 && text[6] != '/') start = "file:".Length; // RFC 8089 的 file:/path
        else return null;

        for (int i = text.IndexOf('%', start); i >= 0; i = text.IndexOf('%', i + 3))
            if (!Uri.IsHexEncoding(text, i)) return null;
        string path = Uri.UnescapeDataString(text[start..]);
        return IsSafePath(path) ? path : null;
    }

    /// <summary>
    /// 把 POSIX 绝对路径编码为 <c>file:///</c> URI（RFC 8089 / 3986）：路径的 UTF-8 字节中，非保留字符、子分隔符、
    /// <c>:</c>、<c>@</c> 与 <c>/</c> 原样保留，其余百分号编码（大写十六进制）。路径不以 <c>/</c> 开头时返回 null。
    /// 不使用 <c>new Uri(path)</c>：它随宿主系统而变，Windows 上 <c>/tmp/x</c> 不是绝对路径。安全检查由调用方负责。
    /// </summary>
    public static string? ToFileUri(string? path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/') return null;
        byte[] bytes = Encoding.UTF8.GetBytes(path);
        var sb = new StringBuilder("file://", 7 + bytes.Length + bytes.Length / 2);
        foreach (byte b in bytes)
        {
            if (IsUriPathChar(b)) sb.Append((char)b);
            else sb.Append('%').Append("0123456789ABCDEF"[b >> 4]).Append("0123456789ABCDEF"[b & 0xF]);
        }
        return sb.ToString();
    }

    static bool IsUriPathChar(byte b) =>
        b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
            or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~'                                         // unreserved
            or (byte)'!' or (byte)'$' or (byte)'&' or (byte)'\'' or (byte)'(' or (byte)')'
            or (byte)'*' or (byte)'+' or (byte)',' or (byte)';' or (byte)'='                            // sub-delims
            or (byte)':' or (byte)'@' or (byte)'/';
}
