using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Linux.Shared;
using AwAUI.Platform;

namespace AwAUI.X11;

/// <summary><c>text/uri-list</c> 的两类条目：本机文件路径与其他 URI。</summary>
internal sealed class XdndUriList
{
    public static readonly XdndUriList Empty = new(Array.Empty<string>(), Array.Empty<Uri>());

    public XdndUriList(IReadOnlyList<string> files, IReadOnlyList<Uri> uris)
    {
        Files = files;
        Uris = uris;
    }

    /// <summary>本机文件路径（已去重、已按安全规则过滤）。</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>非本机文件的 URI（远端 file: 与其他安全的绝对 URI）。</summary>
    public IReadOnlyList<Uri> Uris { get; }

    public bool IsEmpty => Files.Count == 0 && Uris.Count == 0;
}

/// <summary>
/// 拖放数据的纯逻辑：<c>text/uri-list</c> 的生成与解析、文本解码。
/// 来自其他程序的数据视为不可信：条目数、单条长度与总长度都有上限；
/// 本机文件路径走 <see cref="LinuxLaunchRules"/> 的安全检查，其他 URI 只接受只读 / 可安全交给应用的 scheme。
/// </summary>
internal static class XdndData
{
    /// <summary>一次拖放传输的字节上限（8 MB，与剪贴板的 uri-list 一致）。</summary>
    public const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>条目数上限。</summary>
    public const int MaxItems = 4096;

    /// <summary>单条路径 / URI 的长度上限。</summary>
    public const int MaxItemLength = 4096;

    /// <summary>
    /// 解析 <c>text/uri-list</c>：忽略注释行（<c>#</c>）与空行。<c>file:</c> URI 中主机为空或 localhost 的
    /// 作为本机文件（经安全路径检查），其余绝对 URI 作为 <see cref="XdndUriList.Uris"/>。
    /// 结果按出现顺序去重。
    /// </summary>
    public static XdndUriList ParseUriList(string? text)
    {
        if (string.IsNullOrEmpty(text)) return XdndUriList.Empty;
        string source = text!;
        if (source.Length > MaxBytes) source = source.Substring(0, MaxBytes);

        var files = new List<string>();
        var uris = new List<Uri>();
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        var seenUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (var raw in source.Split('\n'))
        {
            if (count >= MaxItems) break;
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line.Length > MaxItemLength) continue;
            if (HasParentSegment(line)) continue;

            if (!Uri.TryCreate(line, UriKind.Absolute, out var uri)) continue;
            if (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
            {
                if (!uri.IsFile) continue;
                if (!string.IsNullOrEmpty(uri.Host) && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    // 远端文件：不是本机文件，但作为 URI 仍有意义
                    if (seenUris.Add(uri.AbsoluteUri)) { uris.Add(uri); count++; }
                    continue;
                }
                // POSIX 路径按原文解码；不用 Uri.LocalPath（随宿主系统而变，Windows 上会把 localhost 映射成 UNC）
                if (LinuxStoragePath.FromFileUri(line) is not { } path) continue;
                if (path.Length == 0 || path.Length > MaxItemLength) continue;
                if (!LinuxLaunchRules.IsSafePath(path)) continue;
                if (seenFiles.Add(path)) { files.Add(path); count++; }
                continue;
            }
            if (!IsSupportedUriSchema(uri.Scheme)) continue;
            if (seenUris.Add(uri.AbsoluteUri)) { uris.Add(uri); count++; }
        }
        if (files.Count == 0 && uris.Count == 0) return XdndUriList.Empty;
        return new XdndUriList(files, uris);
    }

    /// <summary>
    /// 为拖动源生成 <c>text/uri-list</c>：本机文件（<see cref="StorageFile.Path"/>）在前，其他 URI 在后。
    /// 没有任何有效条目时返回 null。
    /// </summary>
    public static string? BuildUriList(DataTransfer? data)
    {
        if (data is null) return null;
        var sb = new StringBuilder();
        int count = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (data.Files is { } files)
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (count >= MaxItems || sb.Length >= MaxBytes) break;
                string? path = files[i]?.Path;
                if (path is null || path.Length == 0 || path.Length > MaxItemLength) continue;
                if (!LinuxLaunchRules.IsSafePath(path)) continue;
                // 与宿主系统无关的 POSIX 编码（new Uri(path) 在 Windows 上不接受 "/tmp/x"）
                if (LinuxStoragePath.ToFileUri(path) is not { } line || line.Length > MaxItemLength + 16) continue;
                if (!seen.Add(line)) continue;
                if (sb.Length + line.Length + 2 > MaxBytes) break;
                sb.Append(line).Append("\r\n");
                count++;
            }
        }
        if (data.Uris is { } uris)
        {
            for (int i = 0; i < uris.Count; i++)
            {
                if (count >= MaxItems || sb.Length >= MaxBytes) break;
                var uri = uris[i];
                if (uri is null || !uri.IsAbsoluteUri) continue;
                if (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase)) continue; // 文件由 Path 列表负责
                if (!IsSupportedUriSchema(uri.Scheme)) continue;
                string line = uri.AbsoluteUri;
                if (line.Length > MaxItemLength + 16) continue;
                if (!seen.Add(line)) continue;
                if (sb.Length + line.Length + 2 > MaxBytes) break;
                sb.Append(line).Append("\r\n");
                count++;
            }
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>UTF-8 文本解码，带长度上限与换行规范化；空文本返回 null。</summary>
    public static string? DecodeUtf8Text(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        return Normalize(Encoding.UTF8.GetString(bytes));
    }

    /// <summary>Latin-1（STRING / TEXT 旧式目标）解码；空文本返回 null。</summary>
    public static string? DecodeLatin1Text(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        int length = Math.Min(bytes.Length, Clipboard.MaxTextLength);
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = (char)bytes[i];
        return Normalize(new string(chars));
    }

    static string? Normalize(string text)
    {
        text = Clipboard.NormalizeNewlines(text);
        text = Clipboard.LimitLength(text);
        return text.Length == 0 ? null : text;
    }

    static bool IsSupportedUriSchema(string scheme)
    {
        // 拖放数据可能被应用直接交给系统打开：只放行只读 / 通信类的 scheme
        switch (scheme.ToLowerInvariant())
        {
            case "http":
            case "https":
            case "ftp":
            case "ftps":
            case "sftp":
            case "ssh":
            case "mailto":
            case "tel":
            case "magnet":
            case "smb":
                return true;
            default:
                return false;
        }
    }

    static bool HasParentSegment(string line)
    {
        if (line.IndexOf("/../", StringComparison.Ordinal) >= 0) return true;
        if (line.EndsWith("/..", StringComparison.Ordinal)) return true;
        if (line.IndexOf("/..?", StringComparison.Ordinal) >= 0) return true;
        return line.IndexOf("/..#", StringComparison.Ordinal) >= 0;
    }
}
