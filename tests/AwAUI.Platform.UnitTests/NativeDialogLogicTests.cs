using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>原生消息框的纯逻辑：Win32 MessageBoxW 标志 / 返回值、macOS NSAlert 按钮布局。</summary>
public class NativeDialogLogicTests
{
    [Fact]
    public void Win32_flags_combine_buttons_icon_default_and_modality()
    {
        var confirm = new MessageBoxOptions { Buttons = MessageBoxButtons.OkCancel, Kind = MessageBoxKind.Warning, IsDestructive = true };
        Assert.Equal(0x1u | 0x30u | 0x100u | 0x10000u, Win32DialogFlags.Compute(confirm, hasOwner: true));
        // 没有 owner：任务模态
        Assert.Equal(0x0u | 0x40u | 0x2000u | 0x10000u, Win32DialogFlags.Compute(new MessageBoxOptions(), hasOwner: false));
        Assert.Equal(0x3u | 0x10u | 0x10000u,
            Win32DialogFlags.Compute(new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel, Kind = MessageBoxKind.Error }, hasOwner: true));
    }

    [Theory]
    [InlineData(1, MessageBoxButtons.OkCancel, MessageBoxResult.Ok)]
    [InlineData(2, MessageBoxButtons.OkCancel, MessageBoxResult.Cancel)]
    [InlineData(2, MessageBoxButtons.Ok, MessageBoxResult.None)]
    [InlineData(6, MessageBoxButtons.YesNo, MessageBoxResult.Yes)]
    [InlineData(7, MessageBoxButtons.YesNo, MessageBoxResult.No)]
    [InlineData(0, MessageBoxButtons.Ok, MessageBoxResult.None)]
    public void Win32_results_map_to_message_box_results(int native, MessageBoxButtons buttons, MessageBoxResult expected) =>
        Assert.Equal(expected, Win32DialogFlags.MapResult(native, buttons));

    [Fact]
    public void Mac_alert_puts_confirm_first_and_uses_custom_labels()
    {
        var (labels, results, cancel) = MacDialogLayout.Buttons(new MessageBoxOptions
        {
            Buttons = MessageBoxButtons.OkCancel, ConfirmText = "Delete", CancelText = "Keep",
        });
        Assert.Equal(new[] { "Delete", "Keep" }, labels);
        Assert.Equal(new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, results);
        Assert.Equal(1, cancel);

        var (yncLabels, yncResults, yncCancel) = MacDialogLayout.Buttons(new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel });
        Assert.Equal(new[] { "Yes", "No", "Cancel" }, yncLabels);
        Assert.Equal(MessageBoxResult.Cancel, yncResults[yncCancel]);

        var (okLabels, _, okCancel) = MacDialogLayout.Buttons(new MessageBoxOptions());
        Assert.Equal(new[] { "OK" }, okLabels);
        Assert.Equal(-1, okCancel);
    }
}
