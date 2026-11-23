using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Platform;

namespace AwAUI.Browser;

// 本文件属于 Translation/：只用 netstandard2.0 可用的 API，可由 tests/AwAUI.Browser.Tests 以源码链接方式在普通 .NET 上测试。

/// <summary>
/// HTML5 拖放数据在 JS 与 C# 之间的编码与语义转换（design/04「拖放」）。
/// <para>
/// DOM 的 <c>DataTransfer.types</c> 是一个只读的格式列表；进入 / 悬停阶段浏览器不允许读取内容（安全模型），
/// 放下时才能 <c>getData</c>。JS 端把格式列表用 <see cref="FormatSeparator"/> 连接后交给这里；放下时另外把
/// <c>text/plain / text/html / text/uri-list</c> 原样送出，其余 MIME 类型用「名称 + 值」的 URI 转义记录送出。
/// 文件由 JS 注册到既有的浏览器文件表，再按 <see cref="BrowserStorageCodec"/> 的格式送来。
/// </para>
/// </summary>
internal static class BrowserDragCodec
{
    /// <summary>拖放事件的种类（与 JS 常量一致）。</summary>
    public const int EnterKind = 0, OverKind = 1, LeaveKind = 2, DropKind = 3;

    public const char FormatSeparator = '\u001f';
    public const char RecordSeparator = '\n';

    public const string TextFormat = "text/plain";
    public const string HtmlFormat = "text/html";
    public const string UriListFormat = "text/uri-list";
    public const string FilesFormat = "Files";

    static readonly DragDropEffects AllEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;

    /// <summary>解析 JS 端送来的格式列表；空项与重复项被忽略。</summary>
    public static IReadOnlyList<string> ParseFormats(string? formats)
    {
        if (string.IsNullOrEmpty(formats)) return Array.Empty<string>();
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var format in formats!.Split(FormatSeparator))
        {
            if (format.Length == 0 || !seen.Add(format)) continue;
            result.Add(format);
        }
        return result;
    }

    /// <summary>
    /// 把 DOM 的 <c>DataTransfer.effectAllowed</c> 映射为源允许的效果集合。
    /// 未知值、空串与 <c>uninitialized</c> 按「全部允许」处理：外部应用（文件管理器、其他浏览器）拖入时该字段常常不可靠。
    /// </summary>
    public static DragDropEffects FromEffectAllowed(string? effectAllowed)
    {
        switch ((effectAllowed ?? string.Empty).ToLowerInvariant())
        {
            case "none": return DragDropEffects.None;
            case "copy": return DragDropEffects.Copy;
            case "copylink": return DragDropEffects.Copy | DragDropEffects.Link;
            case "copymove": return DragDropEffects.Copy | DragDropEffects.Move;
            case "link": return DragDropEffects.Link;
            case "linkmove": return DragDropEffects.Link | DragDropEffects.Move;
            case "move": return DragDropEffects.Move;
            case "all":
            case "uninitialized":
            case "":
            default:
                return AllEffects;
        }
    }

    /// <summary>处理器返回的效果必须落在源允许的集合内；非法位被清除，交集为空表示拒绝。</summary>
    public static DragDropEffects Sanitize(DragDropEffects chosen, DragDropEffects allowed) =>
        chosen & allowed & AllEffects;

    /// <summary>
    /// 把选中的效果映射为 DOM 的 <c>dropEffect</c> 字符串。一次放下只能执行一个效果，
    /// 多个位同时存在时按 Copy → Move → Link 的优先级取第一个（处理器应只返回一个效果）。
    /// </summary>
    public static string ToDropEffectName(DragDropEffects effect)
    {
        if ((effect & DragDropEffects.Copy) != 0) return "copy";
        if ((effect & DragDropEffects.Move) != 0) return "move";
        if ((effect & DragDropEffects.Link) != 0) return "link";
        return "none";
    }

    /// <summary>JS 端修饰键位（1 Shift、2 Ctrl、4 Alt、8 Meta、16 AltGraph）→ <see cref="KeyModifiers"/>；未知位被清除。</summary>
    public static KeyModifiers ToModifiers(int value) => (KeyModifiers)(value & 0x1F);

    /// <summary>
    /// 进入 / 悬停阶段的数据：只带格式，不带内容。每个格式都以空字节登记到 <see cref="DataTransfer.Custom"/>，
    /// 因此 <see cref="DataTransfer.IsEmpty"/> 为 false，但 Text / Html / Uris / Files 仍为空。
    /// </summary>
    public static DataTransfer DecodeFormatOnly(string? formats)
    {
        var data = new DataTransfer();
        foreach (var format in ParseFormats(formats)) data.Custom[format] = Array.Empty<byte>();
        return data;
    }

    /// <summary>
    /// 放下阶段的完整数据。三个标准文本格式进入专用字段；其余 MIME 类型（不含 <c>Files</c>）按 UTF-8
    /// 写入 <see cref="DataTransfer.Custom"/>。空串与缺失视为没有该格式。
    /// </summary>
    public static DataTransfer DecodeDrop(string? formats, string? text, string? html, string? uriList, string? custom)
    {
        var data = new DataTransfer();
        if (!string.IsNullOrEmpty(text)) data.Text = text;
        if (!string.IsNullOrEmpty(html)) data.Html = html;
        data.Uris = ParseUriList(uriList);
        foreach (var pair in ParseCustom(custom))
        {
            switch (pair.Key)
            {
                case TextFormat:
                case HtmlFormat:
                case UriListFormat:
                case FilesFormat:
                    continue; // 已由专用字段 / 文件表表示
                default:
                    data.Custom[pair.Key] = Encoding.UTF8.GetBytes(pair.Value);
                    break;
            }
        }
        return data;
    }

    /// <summary>
    /// 解析 <c>text/uri-list</c>：每行一个绝对 URI，空行与以 <c>#</c> 开头的注释被忽略。
    /// <c>file:</c> URI 被跳过 —— 本地文件由 <see cref="DataTransfer.Files"/> 表达。
    /// </summary>
    public static IReadOnlyList<Uri> ParseUriList(string? value)
    {
        if (string.IsNullOrEmpty(value)) return Array.Empty<Uri>();
        var uris = new List<Uri>();
        foreach (var raw in value!.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (!Uri.TryCreate(line, UriKind.Absolute, out var uri)) continue;
            if (string.Equals(uri.Scheme, Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase)) continue;
            uris.Add(uri);
        }
        return uris;
    }

    /// <summary>解析「名称 U+001F 值」记录（两者都经过 encodeURIComponent / UnescapeDataString）；非法记录被跳过。</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseCustom(string? payload)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrEmpty(payload)) return result;
        foreach (var record in payload!.Split(RecordSeparator))
        {
            if (record.Length == 0) continue;
            int separator = record.IndexOf(FormatSeparator);
            if (separator <= 0) continue;
            string name, value;
            try
            {
                name = Uri.UnescapeDataString(record.Substring(0, separator));
                value = Uri.UnescapeDataString(record.Substring(separator + 1));
            }
            catch (FormatException)
            {
                continue; // 非法百分号转义
            }
            if (name.Length == 0) continue;
            result.Add(new KeyValuePair<string, string>(name, value));
        }
        return result;
    }
}
