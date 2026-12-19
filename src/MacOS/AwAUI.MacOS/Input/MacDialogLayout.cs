using System;
using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>NSAlert 按钮顺序与结果映射（纯逻辑）。第一个按钮是默认（确认）按钮。</summary>
internal static class MacDialogLayout
{
    /// <summary>自定义文字优先，否则用传入的默认文字（通常来自 <see cref="DefaultLabels"/>）；YesNoCancel 的第三个按钮固定为取消。</summary>
    public static (string[] Labels, MessageBoxResult[] Results, int CancelIndex) Buttons(
        MessageBoxOptions options,
        string ok = "OK", string cancel = "Cancel", string yes = "Yes", string no = "No")
    {
        string? confirmText = string.IsNullOrEmpty(options.ConfirmText) ? null : options.ConfirmText;
        string? cancelText = string.IsNullOrEmpty(options.CancelText) ? null : options.CancelText;
        return options.Buttons switch
        {
            MessageBoxButtons.OkCancel => (new[] { confirmText ?? ok, cancelText ?? cancel }, new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, 1),
            MessageBoxButtons.YesNo => (new[] { confirmText ?? yes, cancelText ?? no }, new[] { MessageBoxResult.Yes, MessageBoxResult.No }, 1),
            MessageBoxButtons.YesNoCancel => (new[] { confirmText ?? yes, cancelText ?? no, cancel },
                new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel }, 2),
            _ => (new[] { confirmText ?? ok }, new[] { MessageBoxResult.Ok }, -1),
        };
    }

    /// <summary>
    /// 默认按钮文字：优先取 AppKit 自己的字符串表，与系统面板（存储 / 打印 / 字体面板）用同一种语言。
    /// <paramref name="lookup"/>(表名, 键) 返回 AppKit 包里的本地化文字，表里没有该键时返回 null。
    /// 好 / 取消取 <c>Common</c> 表（含英文），退回 <c>Localizable</c> 表；是 / 否取 <c>Localizable</c> 表，
    /// 这些都是 AppKit 未公开的表，缺任一项时是 / 否改用共享内置表（按 AppKit 选中的 <paramref name="language"/>），
    /// 避免同一个对话框混用两种语言。
    /// </summary>
    public static (string Ok, string Cancel, string Yes, string No) DefaultLabels(Func<string, string, string?> lookup, string? language)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        string ok = Find(lookup, "OK", "Common", "Localizable") ?? "OK";
        string cancel = Find(lookup, "Cancel", "Common", "Localizable") ?? "Cancel";
        string? yes = Find(lookup, "Yes", "Localizable");
        string? no = Find(lookup, "No", "Localizable");
        if (yes is null || no is null)
            (yes, no) = MessageBoxButtonLabels.YesNo(language);
        return (ok, cancel, yes, no);
    }

    static string? Find(Func<string, string, string?> lookup, string key, params string[] tables)
    {
        foreach (string table in tables)
        {
            string? value = lookup(table, key);
            if (!string.IsNullOrEmpty(value)) return value;
        }
        return null;
    }
}
