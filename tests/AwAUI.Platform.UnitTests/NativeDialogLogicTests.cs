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

    // ------------------------------------------------------------ Windows 分享（WinRT DataTransferManager）

    /// <summary>WinRT 参数化接口 IID：UUID v5，命名空间 11f47ad5-7b73-42c0-abae-878b1e16adee，SHA-1 覆盖 UTF-8 签名。</summary>
    static Guid PinterfaceIid(string signature)
    {
        byte[] ns = { 0x11, 0xf4, 0x7a, 0xd5, 0x7b, 0x73, 0x42, 0xc0, 0xab, 0xae, 0x87, 0x8b, 0x1e, 0x16, 0xad, 0xee };
        byte[] data = ns.Concat(System.Text.Encoding.UTF8.GetBytes(signature)).ToArray();
        byte[] h = System.Security.Cryptography.SHA1.HashData(data)[..16];
        h[6] = (byte)((h[6] & 0x0f) | 0x50);
        h[8] = (byte)((h[8] & 0x3f) | 0x80);
        return new Guid(h, bigEndian: true);
    }

    [Fact]
    public void Share_handler_iid_matches_the_winrt_signature()
    {
        // 先用 SDK 里公开的已知 IID 校验算法本身
        Assert.Equal(new Guid("e2fcc7c1-3bfc-5a0b-b2b0-72e769d1cb7e"), PinterfaceIid("pinterface({faa585ea-6214-4217-afda-7f46de5869b3};string)")); // IIterable<String>
        Assert.Equal(new Guid("cdb5efb3-5788-509d-9be1-71ccb8a3362a"), PinterfaceIid("pinterface({9fc2b0bb-e446-44e2-aa61-9cab8f636af2};b1)")); // IAsyncOperation<Boolean>
        Assert.Equal(PinterfaceIid(Win32ShareLogic.DataRequestedHandlerSignature), Win32ShareLogic.DataRequestedHandlerIid);
    }

    [Fact]
    public void Share_accepts_text_or_links_but_not_files_alone()
    {
        Assert.False(Win32ShareLogic.CanShare(null));
        Assert.False(Win32ShareLogic.CanShare(new ShareRequest()));
        Assert.True(Win32ShareLogic.CanShare(new ShareRequest { Text = "hi" }));
        Assert.True(Win32ShareLogic.CanShare(new ShareRequest { Uri = new Uri("https://example.com") }));
    }

    [Theory]
    [InlineData(" Report ", null, null, "Report")]
    [InlineData(null, "https://docs.example.com/a", "body", "docs.example.com")]
    [InlineData(null, null, "first line\nsecond", "first line")]
    [InlineData("", null, null, "Share")]
    public void Share_title_falls_back_to_host_then_first_line(string? title, string? uri, string? text, string expected)
    {
        var request = new ShareRequest { Title = title, Text = text, Uri = uri is null ? null : new Uri(uri) };
        Assert.Equal(expected, Win32ShareLogic.Title(request));
    }

    [Fact]
    public void Share_title_truncates_long_text()
    {
        string title = Win32ShareLogic.Title(new ShareRequest { Text = new string('a', 200) });
        Assert.Equal(60, title.Length);
        Assert.EndsWith("…", title);
    }
}
