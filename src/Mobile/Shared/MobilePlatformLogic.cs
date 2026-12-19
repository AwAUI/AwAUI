using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.Mobile;

/// <summary>
/// 移动端 Launcher 的 URI 安全校验（Android / iOS 共用，纯逻辑、可直接在 net10.0 单元测试）。
/// 仅允许明确的绝对 URI 白名单方案，拒绝危险或未知协议。
/// </summary>
public static class MobileLauncherValidation
{
    public static bool CanLaunchUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true }) return false;
        string raw = uri.OriginalString;
        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsControl(raw[i])) return false;
        }
        return uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals("tel", StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals("sms", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 移动端文件类型与 MIME / UTType 映射（Android SAF 与 iOS UIDocumentPicker 共用，纯逻辑）。
/// </summary>
public static class MobileFileTypeMapping
{
    static readonly Dictionary<string, string> s_extToMime = new(StringComparer.OrdinalIgnoreCase)
    {
        ["txt"] = "text/plain",
        ["log"] = "text/plain",
        ["md"] = "text/markdown",
        ["csv"] = "text/csv",
        ["htm"] = "text/html",
        ["html"] = "text/html",
        ["css"] = "text/css",
        ["js"] = "application/javascript",
        ["json"] = "application/json",
        ["xml"] = "application/xml",
        ["pdf"] = "application/pdf",
        ["zip"] = "application/zip",
        ["gz"] = "application/gzip",
        ["tar"] = "application/x-tar",
        ["png"] = "image/png",
        ["jpg"] = "image/jpeg",
        ["jpeg"] = "image/jpeg",
        ["gif"] = "image/gif",
        ["webp"] = "image/webp",
        ["bmp"] = "image/bmp",
        ["svg"] = "image/svg+xml",
        ["ico"] = "image/x-icon",
        ["heic"] = "image/heic",
        ["heif"] = "image/heif",
        ["mp3"] = "audio/mpeg",
        ["wav"] = "audio/wav",
        ["ogg"] = "audio/ogg",
        ["m4a"] = "audio/mp4",
        ["flac"] = "audio/flac",
        ["mp4"] = "video/mp4",
        ["mov"] = "video/quicktime",
        ["webm"] = "video/webm",
        ["mkv"] = "video/x-matroska",
        ["doc"] = "application/msword",
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["xls"] = "application/vnd.ms-excel",
        ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["ppt"] = "application/vnd.ms-powerpoint",
        ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ["ttf"] = "font/ttf",
        ["otf"] = "font/otf",
        ["woff"] = "font/woff",
        ["woff2"] = "font/woff2",
    };

    static readonly Dictionary<string, string> s_extToUti = new(StringComparer.OrdinalIgnoreCase)
    {
        ["txt"] = "public.plain-text",
        ["log"] = "public.plain-text",
        ["md"] = "net.daringfireball.markdown",
        ["csv"] = "public.comma-separated-values-text",
        ["htm"] = "public.html",
        ["html"] = "public.html",
        ["css"] = "public.css",
        ["js"] = "com.netscape.javascript-source",
        ["json"] = "public.json",
        ["xml"] = "public.xml",
        ["pdf"] = "com.adobe.pdf",
        ["zip"] = "public.zip-archive",
        ["gz"] = "org.gnu.gnu-zip-archive",
        ["png"] = "public.png",
        ["jpg"] = "public.jpeg",
        ["jpeg"] = "public.jpeg",
        ["gif"] = "com.compuserve.gif",
        ["webp"] = "org.webmproject.webp",
        ["bmp"] = "com.microsoft.bmp",
        ["svg"] = "public.svg-image",
        ["heic"] = "public.heic",
        ["mp3"] = "public.mp3",
        ["wav"] = "com.microsoft.waveform-audio",
        ["mp4"] = "public.mpeg-4",
        ["mov"] = "com.apple.quicktime-movie",
    };

    static readonly Dictionary<string, string> s_mimeToUti = new(StringComparer.OrdinalIgnoreCase)
    {
        ["*/*"] = "public.item",
        ["text/*"] = "public.text",
        ["text/plain"] = "public.plain-text",
        ["text/html"] = "public.html",
        ["text/csv"] = "public.comma-separated-values-text",
        ["application/json"] = "public.json",
        ["application/xml"] = "public.xml",
        ["application/pdf"] = "com.adobe.pdf",
        ["application/zip"] = "public.zip-archive",
        ["image/*"] = "public.image",
        ["image/png"] = "public.png",
        ["image/jpeg"] = "public.jpeg",
        ["image/gif"] = "com.compuserve.gif",
        ["image/svg+xml"] = "public.svg-image",
        ["audio/*"] = "public.audio",
        ["audio/mpeg"] = "public.mp3",
        ["video/*"] = "public.movie",
        ["video/mp4"] = "public.mpeg-4",
    };

    /// <summary>从文件名或通配符模式（如 <c>*.png</c>、<c>.png</c>、<c>png</c>）提取小写扩展名；无效或通配符 <c>*</c> 返回 null。</summary>
    public static string? NormalizeExtension(string? patternOrExtension)
    {
        if (string.IsNullOrWhiteSpace(patternOrExtension)) return null;
        string s = patternOrExtension!.Trim();
        if (s == "*" || s == "*.*" || s == ".") return null;
        int dot = s.LastIndexOf('.');
        if (dot >= 0) s = s.Substring(dot + 1);
        s = s.Trim();
        if (s.Length == 0 || s == "*") return null;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!(char.IsLetterOrDigit(c) || c == '+' || c == '-' || c == '_'))
                return null;
        }
        return s.ToLowerInvariant();
    }

    /// <summary>根据扩展名或文件名猜测 MIME 类型；未知时返回 <c>application/octet-stream</c>。</summary>
    public static string GuessMimeType(string? extensionOrName, string fallback = "application/octet-stream")
    {
        string? ext = NormalizeExtension(extensionOrName);
        if (ext is not null && s_extToMime.TryGetValue(ext, out string? mime))
            return mime;
        return fallback;
    }

    /// <summary>解析 Android SAF 所需的 MIME 类型数组；无有效限制时返回 <c>["*/*"]</c>。</summary>
    public static string[] ResolveMimeTypes(IList<FilePickerFileType>? fileTypes, string? defaultExtension = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        if (fileTypes is not null)
        {
            for (int i = 0; i < fileTypes.Count; i++)
            {
                var ft = fileTypes[i];
                if (ft is null) continue;
                for (int m = 0; m < ft.MimeTypes.Count; m++)
                {
                    string? mime = ft.MimeTypes[m]?.Trim();
                    if (string.IsNullOrEmpty(mime)) continue;
                    if (mime == "*/*") return new[] { "*/*" };
                    if (seen.Add(mime!)) result.Add(mime!);
                }
                for (int p = 0; p < ft.Patterns.Count; p++)
                {
                    string? pat = ft.Patterns[p]?.Trim();
                    if (pat == "*" || pat == "*.*") return new[] { "*/*" };
                    string? ext = NormalizeExtension(pat);
                    if (ext is not null && s_extToMime.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                        result.Add(mapped);
                }
            }
        }

        if (result.Count == 0 && !string.IsNullOrWhiteSpace(defaultExtension))
        {
            string? ext = NormalizeExtension(defaultExtension);
            if (ext is not null && s_extToMime.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                result.Add(mapped);
        }

        return result.Count > 0 ? result.ToArray() : new[] { "*/*" };
    }

    /// <summary>解析保存对话框建议文件名（自动补全 <paramref name="defaultExtension"/>）。</summary>
    public static string ResolveSuggestedFileName(string? suggestedFileName, string? defaultExtension, string fallback = "untitled")
    {
        string name = string.IsNullOrWhiteSpace(suggestedFileName) ? fallback : suggestedFileName!.Trim();
        string? ext = NormalizeExtension(defaultExtension);
        if (ext is not null && !name.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase) && name.IndexOf('.') < 0)
            name = name + "." + ext;
        return name;
    }

    /// <summary>解析 iOS <c>UIDocumentPickerViewController</c> 所需的 Uniform Type Identifier 列表。</summary>
    public static string[] ResolveUniformTypeIdentifiers(IList<FilePickerFileType>? fileTypes, string? defaultExtension = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        if (fileTypes is not null)
        {
            for (int i = 0; i < fileTypes.Count; i++)
            {
                var ft = fileTypes[i];
                if (ft is null) continue;
                for (int u = 0; u < ft.AppleUniformTypeIdentifiers.Count; u++)
                {
                    string? uti = ft.AppleUniformTypeIdentifiers[u]?.Trim();
                    if (!string.IsNullOrEmpty(uti) && seen.Add(uti!))
                        result.Add(uti!);
                }
                for (int m = 0; m < ft.MimeTypes.Count; m++)
                {
                    string? mime = ft.MimeTypes[m]?.Trim();
                    if (string.IsNullOrEmpty(mime)) continue;
                    if (s_mimeToUti.TryGetValue(mime!, out string? mapped) && seen.Add(mapped))
                        result.Add(mapped);
                }
                for (int p = 0; p < ft.Patterns.Count; p++)
                {
                    string? pat = ft.Patterns[p]?.Trim();
                    if (pat == "*" || pat == "*.*")
                    {
                        if (seen.Add("public.item")) result.Add("public.item");
                        continue;
                    }
                    string? ext = NormalizeExtension(pat);
                    if (ext is not null && s_extToUti.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                        result.Add(mapped);
                }
            }
        }

        if (result.Count == 0 && !string.IsNullOrWhiteSpace(defaultExtension))
        {
            string? ext = NormalizeExtension(defaultExtension);
            if (ext is not null && s_extToUti.TryGetValue(ext, out string? mapped) && seen.Add(mapped))
                result.Add(mapped);
        }

        return result.Count > 0 ? result.ToArray() : new[] { "public.item" };
    }
}

/// <summary>移动端屏幕几何与字体缩放换算辅助（纯逻辑）。</summary>
public static class MobileScreenGeometry
{
    /// <summary>从屏幕完整逻辑边界中扣除系统栏 / 刘海安全区边距，得到有效工作区。</summary>
    public static Rect ComputeWorkingArea(Rect bounds, Thickness safeAreaInsets)
    {
        double left = Math.Max(0, Sanitize(safeAreaInsets.Left));
        double top = Math.Max(0, Sanitize(safeAreaInsets.Top));
        double right = Math.Max(0, Sanitize(safeAreaInsets.Right));
        double bottom = Math.Max(0, Sanitize(safeAreaInsets.Bottom));

        double x = bounds.X + left;
        double y = bounds.Y + top;
        double width = Math.Max(0, bounds.Width - left - right);
        double height = Math.Max(0, bounds.Height - top - bottom);
        return new Rect((float)x, (float)y, (float)width, (float)height);
    }

    /// <summary>规范化系统文本缩放倍数（Android <c>fontScale</c> / iOS Dynamic Type）。</summary>
    public static double NormalizeFontScale(double rawScale)
    {
        if (double.IsNaN(rawScale) || double.IsInfinity(rawScale) || rawScale <= 0)
            return 1.0;
        if (rawScale < 0.25) return 0.25;
        if (rawScale > 8.0) return 8.0;
        return rawScale;
    }

    static double Sanitize(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : v;
}

/// <summary>移动端无障碍角色、状态与动作的纯逻辑映射（Android TalkBack / iOS VoiceOver 共用）。</summary>
public static class MobileAccessibilityMapping
{
    public static bool HasState(AccessibilityNodeSnapshot node, string state)
    {
        if (node is null) return false;
        var states = node.States;
        for (int i = 0; i < states.Count; i++)
        {
            if (string.Equals(states[i], state, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool HasAction(AccessibilityNodeSnapshot node, AccessibilityActionKind action)
    {
        if (node is null) return false;
        var actions = node.Actions;
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i] == action) return true;
        }
        return false;
    }

    /// <summary>把 ARIA 角色映射为 Android <c>AccessibilityNodeInfo.ClassName</c>。</summary>
    public static string MapAndroidClassName(string? role) => (role ?? string.Empty).ToLowerInvariant() switch
    {
        "button" or "menuitem" => "android.widget.Button",
        "checkbox" or "menuitemcheckbox" => "android.widget.CheckBox",
        "radio" or "menuitemradio" => "android.widget.RadioButton",
        "switch" => "android.widget.Switch",
        "textbox" or "searchbox" or "combobox" or "spinbutton" => "android.widget.EditText",
        "slider" => "android.widget.SeekBar",
        "progressbar" => "android.widget.ProgressBar",
        "img" or "image" => "android.widget.ImageView",
        "list" or "listbox" or "menu" => "android.widget.ListView",
        "grid" or "table" => "android.widget.GridView",
        "tablist" => "android.widget.TabWidget",
        "tab" => "android.app.ActionBar$Tab",
        "link" or "heading" or "text" or "status" or "alert" => "android.widget.TextView",
        _ => "android.view.View",
    };

    public static bool IsCheckable(AccessibilityNodeSnapshot node)
    {
        if (node is null) return false;
        if (HasState(node, "checked") || HasState(node, "mixed") || HasAction(node, AccessibilityActionKind.Toggle))
            return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is
            "checkbox" or "switch" or "radio" or "menuitemcheckbox" or "menuitemradio";
    }

    public static bool IsClickable(AccessibilityNodeSnapshot node)
    {
        if (node is null || HasState(node, "disabled")) return false;
        if (HasAction(node, AccessibilityActionKind.Invoke) || HasAction(node, AccessibilityActionKind.Toggle))
            return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is
            "button" or "link" or "checkbox" or "switch" or "radio" or "tab" or "menuitem" or "menuitemcheckbox" or "menuitemradio" or "option";
    }

    public static bool IsEditable(AccessibilityNodeSnapshot node)
    {
        if (node is null) return false;
        if (node.Text is not null || HasAction(node, AccessibilityActionKind.SetValue)) return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is "textbox" or "searchbox" or "combobox" or "spinbutton";
    }

    public static bool IsScrollable(AccessibilityNodeSnapshot node)
    {
        if (node is null) return false;
        if (HasAction(node, AccessibilityActionKind.ScrollIntoView) || HasAction(node, AccessibilityActionKind.Increment) || HasAction(node, AccessibilityActionKind.Decrement))
            return true;
        return (node.Role ?? string.Empty).ToLowerInvariant() is "list" or "listbox" or "grid" or "table" or "tree" or "scrollbar";
    }

    public static bool IsHeading(AccessibilityNodeSnapshot node) =>
        node is not null && (string.Equals(node.Role, "heading", StringComparison.OrdinalIgnoreCase) || node.HeadingLevel is > 0);

    public static bool IsFocusable(AccessibilityNodeSnapshot node)
    {
        if (node is null || HasState(node, "disabled")) return false;
        return HasState(node, "focused")
            || HasAction(node, AccessibilityActionKind.Focus)
            || IsClickable(node)
            || IsEditable(node);
    }

    /// <summary>生成实时区域播报文本；无有效文本时返回 null。</summary>
    public static string? BuildLiveRegionAnnouncement(AccessibilityNodeSnapshot node)
    {
        if (node is null || node.LiveRegion == AccessibilityPoliteness.Off) return null;
        if (!string.IsNullOrWhiteSpace(node.Name)) return node.Name;
        if (!string.IsNullOrWhiteSpace(node.Value)) return node.Value;
        if (!string.IsNullOrWhiteSpace(node.Description)) return node.Description;
        return null;
    }

    /// <summary>判断文本指定位置附近是否属于从右到左（RTL）书写方向（希伯来语、阿拉伯语、叙利亚语等）。</summary>
    public static bool IsRightToLeftAt(string? text, int index)
    {
        if (string.IsNullOrEmpty(text)) return false;
        int len = text!.Length;
        int start = Math.Max(0, Math.Min(index, len - 1));
        for (int i = start; i < len; i++)
        {
            int dir = ClassifyDirection(text[i]);
            if (dir != 0) return dir < 0;
        }
        for (int i = start - 1; i >= 0; i--)
        {
            int dir = ClassifyDirection(text[i]);
            if (dir != 0) return dir < 0;
        }
        return false;
    }

    static int ClassifyDirection(char c)
    {
        // Strong RTL blocks: Hebrew (0590-05FF), Arabic (0600-06FF), Syriac/Thaana/NKo (0700-08FF),
        // Hebrew/Arabic Presentation Forms (FB1D-FDFF, FE70-FEFF)
        if ((c >= 0x0590 && c <= 0x08FF)
            || (c >= 0xFB1D && c <= 0xFDFF)
            || (c >= 0xFE70 && c <= 0xFEFF))
            return -1;
        if (char.IsLetter(c))
            return 1;
        return 0;
    }
}

/// <summary>
/// 移动端原生消息框的按钮布局（iOS UIAlertController、Android AlertDialog 与 HarmonyOS showDialog 共用，纯逻辑）。
/// 确认按钮在前；自定义文字优先，否则用传入的系统默认文字；YesNoCancel 的第三个按钮固定为取消。
/// HarmonyOS 的确认按钮在最右，用 <see cref="ButtonsConfirmLast"/>。
/// </summary>
public static class MobileDialogLayout
{
    /// <summary>按钮文字、对应结果，以及取消按钮的下标（没有取消按钮时为 -1）。</summary>
    public static (string[] Labels, MessageBoxResult[] Results, int CancelIndex) Buttons(
        MessageBoxOptions options,
        string ok = "OK", string cancel = "Cancel", string yes = "Yes", string no = "No")
    {
        ArgumentNullException.ThrowIfNull(options);
        string? confirmText = string.IsNullOrEmpty(options.ConfirmText) ? null : options.ConfirmText;
        string? cancelText = string.IsNullOrEmpty(options.CancelText) ? null : options.CancelText;
        return options.Buttons switch
        {
            MessageBoxButtons.OkCancel => (new[] { confirmText ?? ok, cancelText ?? cancel },
                new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, 1),
            MessageBoxButtons.YesNo => (new[] { confirmText ?? yes, cancelText ?? no },
                new[] { MessageBoxResult.Yes, MessageBoxResult.No }, 1),
            MessageBoxButtons.YesNoCancel => (new[] { confirmText ?? yes, cancelText ?? no, cancel },
                new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel }, 2),
            _ => (new[] { confirmText ?? ok }, new[] { MessageBoxResult.Ok }, -1),
        };
    }

    /// <summary>
    /// 确认按钮放在最后的布局（HarmonyOS 弹窗习惯：取消 / 否在左，确认在右）：<see cref="Buttons"/> 的逆序，取消下标随之调整。
    /// </summary>
    public static (string[] Labels, MessageBoxResult[] Results, int CancelIndex) ButtonsConfirmLast(
        MessageBoxOptions options,
        string ok = "OK", string cancel = "Cancel", string yes = "Yes", string no = "No")
    {
        var (labels, results, cancelIndex) = Buttons(options, ok, cancel, yes, no);
        Array.Reverse(labels);
        Array.Reverse(results);
        return (labels, results, cancelIndex < 0 ? -1 : labels.Length - 1 - cancelIndex);
    }

    /// <summary>用户用返回键 / 点外部关闭对话框时的结果：有取消按钮时视为取消，否则为 <see cref="MessageBoxResult.None"/>。</summary>
    public static MessageBoxResult DismissResult(MessageBoxOptions options) =>
        options.Buttons == MessageBoxButtons.Ok ? MessageBoxResult.None : MessageBoxResult.Cancel;

    /// <summary>
    /// 「是 / 否」按钮的默认文字。系统没有可用的本地化版本：Android 的 <c>android.R.string.yes / no</c> 在 AOSP 中就是
    /// 「OK / Cancel」的别名（YesNoCancel 会显示成「确定 / 取消 / 取消」），UIKit 的字符串表也只有 No 没有 Yes。
    /// 按界面语言（<c>zh-Hans</c>、<c>zh_CN</c>、<c>ja</c> 这类标签，取主语言子标签）查内置表，未收录的语言用英文。
    /// </summary>
    public static (string Yes, string No) YesNoLabels(string? language)
    {
        string primary = language ?? "";
        int separator = primary.IndexOfAny(new[] { '-', '_' });
        if (separator >= 0) primary = primary.Substring(0, separator);
        return primary.ToLowerInvariant() switch
        {
            "zh" => ("是", "否"),
            "ja" => ("はい", "いいえ"),
            "ko" => ("예", "아니요"),
            "de" => ("Ja", "Nein"),
            "fr" => ("Oui", "Non"),
            "es" => ("Sí", "No"),
            "it" => ("Sì", "No"),
            "pt" => ("Sim", "Não"),
            "ru" => ("Да", "Нет"),
            _ => ("Yes", "No"),
        };
    }
}
