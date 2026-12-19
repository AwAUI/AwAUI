using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

/// <summary>iOS UIAlertController / Android AlertDialog / HarmonyOS showDialog 共用的消息框按钮布局。</summary>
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

    [Fact]
    public void Confirm_last_layout_reverses_order_and_moves_cancel_index()
    {
        var (labels, results, cancel) = MobileDialogLayout.ButtonsConfirmLast(new MessageBoxOptions
        {
            Buttons = MessageBoxButtons.OkCancel, ConfirmText = "删除",
        }, cancel: "取消");
        Assert.Equal(new[] { "取消", "删除" }, labels);
        Assert.Equal(new[] { MessageBoxResult.Cancel, MessageBoxResult.Ok }, results);
        Assert.Equal(0, cancel);

        var (ync, yncResults, yncCancel) = MobileDialogLayout.ButtonsConfirmLast(
            new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel }, cancel: "取消", yes: "是", no: "否");
        Assert.Equal(new[] { "取消", "否", "是" }, ync);
        Assert.Equal(new[] { MessageBoxResult.Cancel, MessageBoxResult.No, MessageBoxResult.Yes }, yncResults);
        Assert.Equal(0, yncCancel);

        var (yn, ynResults, ynCancel) = MobileDialogLayout.ButtonsConfirmLast(new MessageBoxOptions { Buttons = MessageBoxButtons.YesNo });
        Assert.Equal(new[] { "No", "Yes" }, yn);
        Assert.Equal(new[] { MessageBoxResult.No, MessageBoxResult.Yes }, ynResults);
        Assert.Equal(0, ynCancel);

        var (ok, okResults, okCancel) = MobileDialogLayout.ButtonsConfirmLast(new MessageBoxOptions());
        Assert.Equal(new[] { "OK" }, ok);
        Assert.Equal(new[] { MessageBoxResult.Ok }, okResults);
        Assert.Equal(-1, okCancel);
    }

    [Fact]
    public void Empty_defaults_leave_unlabelled_buttons_empty_for_the_host()
    {
        var (labels, _, _) = MobileDialogLayout.ButtonsConfirmLast(
            new MessageBoxOptions { Buttons = MessageBoxButtons.OkCancel, CancelText = "Keep" }, ok: "", cancel: "", yes: "", no: "");
        Assert.Equal(new[] { "Keep", "" }, labels);
    }

    [Theory]
    [InlineData("zh-Hans-CN", "是", "否")]
    [InlineData("zh_CN", "是", "否")]
    [InlineData("zh-TW", "是", "否")]
    [InlineData("ja-JP", "はい", "いいえ")]
    [InlineData("DE", "Ja", "Nein")]
    [InlineData("en-US", "Yes", "No")]
    [InlineData("sw", "Yes", "No")]
    [InlineData("", "Yes", "No")]
    [InlineData(null, "Yes", "No")]
    public void Yes_no_labels_follow_the_primary_language(string? language, string yes, string no) =>
        Assert.Equal((yes, no), MobileDialogLayout.YesNoLabels(language));

    [Fact]
    public void Yes_no_cancel_never_repeats_a_label_with_system_ok_cancel()
    {
        // 回归：Android 曾用 android.R.string.yes / no，而它们在 AOSP 中等于 OK / Cancel，界面显示成「OK / Cancel / Cancel」
        foreach (var (language, ok, cancel) in new[] { ("en-US", "OK", "Cancel"), ("zh-CN", "确定", "取消"), ("de-DE", "OK", "Abbrechen") })
        {
            var (yes, no) = MobileDialogLayout.YesNoLabels(language);
            var (labels, results, cancelIndex) = MobileDialogLayout.Buttons(
                new MessageBoxOptions { Buttons = MessageBoxButtons.YesNoCancel }, ok, cancel, yes, no);
            Assert.Equal(labels.Length, labels.Distinct().Count());
            Assert.DoesNotContain(ok, labels);
            Assert.Equal(new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel }, results);
            Assert.Equal(cancel, labels[cancelIndex]);
        }
    }

    [Theory]
    [InlineData(MessageBoxButtons.Ok, MessageBoxResult.None)]
    [InlineData(MessageBoxButtons.OkCancel, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButtons.YesNo, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButtons.YesNoCancel, MessageBoxResult.Cancel)]
    public void Dismissing_maps_to_cancel_only_when_there_is_a_cancel_choice(MessageBoxButtons buttons, MessageBoxResult expected) =>
        Assert.Equal(expected, MobileDialogLayout.DismissResult(new MessageBoxOptions { Buttons = buttons }));
}
