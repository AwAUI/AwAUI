using System;
using System.Text;

namespace AwAUI.X11;

/// <summary>
/// AT-SPI2 可访问对象路径：<c>/org/a11y/atspi/accessible/&lt;稳定 id&gt;</c>。应用根固定为
/// <c>.../root</c>；其他 id 以段前缀 <c>n</c> + 可逆转义编码（仅 A-Za-z0-9 原样保留，
/// 其余 UTF-8 字节写成 <c>_xx</c>），因此任何 ARIA id 都能成为合法且不冲突的对象路径。
/// </summary>
internal static class X11AccessibilityPaths
{
    public const string Prefix = "/org/a11y/atspi/accessible/";
    public const string Root = "/org/a11y/atspi/accessible/root";
    const char NodeMarker = 'n';

    /// <summary>根节点用 <see cref="Root"/>，其余节点用带 <c>n</c> 前缀的编码路径。</summary>
    public static string ForNode(string? id, string? rootId)
    {
        if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(rootId)
            && string.Equals(id, rootId, StringComparison.Ordinal))
            return Root;
        return Prefix + NodeMarker + EncodeId(id ?? "");
    }

    /// <summary>把任意 id 编码为一个对象路径段（非空，只含 [A-Za-z0-9_]）。</summary>
    public static string EncodeId(string id)
    {
        if (id is null) throw new ArgumentNullException(nameof(id));
        if (id.Length == 0) return "_";
        byte[] bytes = Encoding.UTF8.GetBytes(id);
        var sb = new StringBuilder(bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if (b >= (byte)'a' && b <= (byte)'z' || b >= (byte)'A' && b <= (byte)'Z'
                || b >= (byte)'0' && b <= (byte)'9')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('_');
                sb.Append("0123456789abcdef"[b >> 4]);
                sb.Append("0123456789abcdef"[b & 0xF]);
            }
        }
        return sb.ToString();
    }

    /// <summary>还原 <see cref="EncodeId"/> 的结果。格式不合法时返回 false。</summary>
    public static bool TryDecodeId(string encoded, out string? id)
    {
        id = null;
        if (string.IsNullOrEmpty(encoded)) return false;
        if (encoded == "_") { id = ""; return true; }
        var bytes = new System.Collections.Generic.List<byte>(encoded.Length);
        for (int i = 0; i < encoded.Length; i++)
        {
            char c = encoded[i];
            if (c == '_')
            {
                if (i + 2 >= encoded.Length) return false;
                int hi = HexValue(encoded[i + 1]);
                int lo = HexValue(encoded[i + 2]);
                if (hi < 0 || lo < 0) return false;
                bytes.Add((byte)((hi << 4) | lo));
                i += 2;
            }
            else if (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9')
            {
                bytes.Add((byte)c);
            }
            else
            {
                return false;
            }
        }
        id = Encoding.UTF8.GetString(bytes.ToArray());
        return true;
    }

    /// <summary>对象路径 → 节点 id；根路径返回 <paramref name="rootId"/>（可能为 null）。</summary>
    public static bool TryGetNodeId(string path, string? rootId, out string? id)
    {
        id = null;
        if (string.IsNullOrEmpty(path)) return false;
        if (string.Equals(path, Root, StringComparison.Ordinal))
        {
            id = rootId;
            return rootId is not null;
        }
        if (!path!.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        string segment = path.Substring(Prefix.Length);
        if (segment.Length < 2 || segment[0] != NodeMarker) return false;
        return TryDecodeId(segment.Substring(1), out id);
    }

    static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }
}
