using System;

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

    /// <summary>portal 返回已转义的 URI。只解码一次，保留文件名里的空格、百分号和分隔符。</summary>
    public static string? FromFileUri(string text)
    {
        if (text.Length > MaxPathLength * 3 + 32 || text.AsSpan().IndexOfAny('?', '#') >= 0) return null;
        // 只接受本机 authority，按原始路径校验，避免 Uri 预先折叠 ".." 或把 localhost 映射成 UNC。
        int start;
        if (text.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) start = "file://".Length;
        else if (text.StartsWith("file://localhost/", StringComparison.OrdinalIgnoreCase)) start = "file://localhost".Length;
        else return null;

        for (int i = text.IndexOf('%', start); i >= 0; i = text.IndexOf('%', i + 3))
            if (!Uri.IsHexEncoding(text, i)) return null;
        string path = Uri.UnescapeDataString(text[start..]);
        return IsSafePath(path) ? path : null;
    }
}
