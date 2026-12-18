using AwAUI.Platform;

namespace AwAUI.MacOS;

/// <summary>NSAlert 按钮顺序与结果映射（纯逻辑）。第一个按钮是默认（确认）按钮。</summary>
internal static class MacDialogLayout
{
    public static (string[] Labels, MessageBoxResult[] Results, int CancelIndex) Buttons(MessageBoxOptions options)
    {
        string? confirm = string.IsNullOrEmpty(options.ConfirmText) ? null : options.ConfirmText;
        string? cancel = string.IsNullOrEmpty(options.CancelText) ? null : options.CancelText;
        return options.Buttons switch
        {
            MessageBoxButtons.OkCancel => (new[] { confirm ?? "OK", cancel ?? "Cancel" }, new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, 1),
            MessageBoxButtons.YesNo => (new[] { confirm ?? "Yes", cancel ?? "No" }, new[] { MessageBoxResult.Yes, MessageBoxResult.No }, 1),
            MessageBoxButtons.YesNoCancel => (new[] { confirm ?? "Yes", cancel ?? "No", "Cancel" },
                new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel }, 2),
            _ => (new[] { confirm ?? "OK" }, new[] { MessageBoxResult.Ok }, -1),
        };
    }
}
