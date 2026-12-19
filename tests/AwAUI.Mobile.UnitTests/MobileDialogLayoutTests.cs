using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

/// <summary>iOS UIAlertController / Android AlertDialog 共用的消息框按钮布局。</summary>
public class MobileDialogLayoutTests
{
    [Fact]
    public void Confirm_comes_first_and_custom_labels_win()
    {
        var (labels, results, cancel) = MobileDialogLayout.Buttons(new MessageBoxOptions
        {
            Buttons = MessageBoxButtons.OkCancel, ConfirmText = "Delete", CancelText = "Keep",
        });
        Assert.Equal(new[] { "Delete", "Keep" }, labels);
        Assert.Equal(new[] { MessageBoxResult.Ok, MessageBoxResult.Cancel }, results);
        Assert.Equal(1, cancel);
    }

    [Fact]
    public void System_labels_are_used_when_no_custom_text()
    {
        var (labels, results, cancel) = MobileDialogLayout.Buttons(
            new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel },
            ok: "确定", cancel: "取消", yes: "是", no: "否");
        Assert.Equal(new[] { "是", "否", "取消" }, labels);
        Assert.Equal(new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel }, results);
        Assert.Equal(2, cancel);

        var (okLabels, okResults, okCancel) = MobileDialogLayout.Buttons(new MessageBoxOptions { ConfirmText = "" }, ok: "确定");
        Assert.Equal(new[] { "确定" }, okLabels);
        Assert.Equal(new[] { MessageBoxResult.Ok }, okResults);
        Assert.Equal(-1, okCancel);
    }

    [Theory]
    [InlineData(MessageBoxButtons.Ok, MessageBoxResult.None)]
    [InlineData(MessageBoxButtons.OkCancel, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButtons.YesNo, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButtons.YesNoCancel, MessageBoxResult.Cancel)]
    public void Dismissing_maps_to_cancel_only_when_there_is_a_cancel_choice(MessageBoxButtons buttons, MessageBoxResult expected) =>
        Assert.Equal(expected, MobileDialogLayout.DismissResult(new MessageBoxOptions { Buttons = buttons }));
}
