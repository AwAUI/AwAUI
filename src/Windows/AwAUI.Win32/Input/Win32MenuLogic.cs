using System;
using System.Globalization;
using System.Text;

namespace AwAUI.Win32;

// 纯逻辑：原生菜单的显示文本（助记符、快捷键文本）。不引用互操作，可跨平台测试。

/// <summary>
/// Win32 原生菜单的文本换算。<see cref="NativeMenuItem.Gesture"/> 使用 <c>aria-keyshortcuts</c> 拼写
/// （<c>Control+S</c>、<c>Meta+Shift+Z</c>），Windows 菜单把它显示为制表符后的 <c>Ctrl+S</c> 形式。
/// </summary>
internal static class Win32MenuLogic
{
    /// <summary>菜单项的命令 ID 上限（WM_COMMAND 的低 16 位；保留高位给系统与滚动条命令）。</summary>
    public const int MaxCommandId = 0xEFFF;

    /// <summary>菜单项显示文本：<c>Text</c> + 制表符 + 快捷键文本；没有快捷键时只有文本。</summary>
    public static string ItemText(string? text, string? gesture)
    {
        string label = text ?? string.Empty;
        string? accelerator = FormatAccelerator(gesture);
        return accelerator is null ? label : label + "\t" + accelerator;
    }

    /// <summary>
    /// aria-keyshortcuts → Windows 菜单的快捷键文本（例如 <c>Control+Shift+S</c> → <c>Ctrl+Shift+S</c>）。
    /// 无法解析或为空时返回 null。修饰键按 Windows 习惯的顺序 Ctrl / Win / Shift / Alt 输出。
    /// </summary>
    public static string? FormatAccelerator(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return null;
        string[] parts = gesture!.Trim().Split('+');
        if (parts.Length == 0) return null;

        bool shift = false, control = false, alt = false, meta = false, altGraph = false;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string modifier = parts[i].Trim();
            if (Equals(modifier, "Shift")) shift = true;
            else if (Equals(modifier, "Control") || Equals(modifier, "Ctrl")) control = true;
            else if (Equals(modifier, "Alt")) alt = true;
            else if (Equals(modifier, "Meta") || Equals(modifier, "Super") || Equals(modifier, "Win")) meta = true;
            else if (Equals(modifier, "AltGraph") || Equals(modifier, "AltGr")) altGraph = true;
            else return null; // 未知修饰键：宁可只显示文本，也不显示错误快捷键
        }

        string? key = FormatKey(parts[parts.Length - 1].Trim());
        if (key is null) return null;

        var sb = new StringBuilder();
        if (control) sb.Append("Ctrl+");
        if (meta) sb.Append("Win+");
        if (shift) sb.Append("Shift+");
        if (alt) sb.Append("Alt+");
        if (altGraph) sb.Append("AltGr+");
        sb.Append(key);
        return sb.ToString();
    }

    static string? FormatKey(string key)
    {
        if (key.Length == 0) return null;
        switch (key)
        {
            case "ArrowLeft": return "Left";
            case "ArrowRight": return "Right";
            case "ArrowUp": return "Up";
            case "ArrowDown": return "Down";
            case "Escape": return "Esc";
            case "Delete": return "Del";
            case "Backspace": return "Backspace";
            case "Enter": return "Enter";
            case "Tab": return "Tab";
            case "Space": return "Space";
            case "PageUp": return "PgUp";
            case "PageDown": return "PgDn";
            case "Insert": return "Ins";
            case "Home": return "Home";
            case "End": return "End";
            case "Plus": return "+";
            case "Minus": return "-";
            case "Comma": return ",";
            case "Period": return ".";
            case "Slash": return "/";
            case "Backslash": return "\\";
            case "Semicolon": return ";";
            case "Quote": return "'";
            case "BracketLeft": return "[";
            case "BracketRight": return "]";
            case "Backquote": return "`";
        }
        if (key.Length == 1)
        {
            char c = key[0];
            if (c >= 'a' && c <= 'z') return char.ToUpperInvariant(c).ToString(CultureInfo.InvariantCulture);
            if (char.IsLetterOrDigit(c)) return key;
            return key;
        }
        // F1–F24 与小键盘键名按原样显示
        if ((key.Length >= 2 && key[0] == 'F') || key.StartsWith("Numpad", StringComparison.Ordinal)) return key;
        return null;
    }

    static bool Equals(string value, string expected) =>
        string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
}
