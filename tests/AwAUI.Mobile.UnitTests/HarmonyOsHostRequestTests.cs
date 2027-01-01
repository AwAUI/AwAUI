using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

[Collection(nameof(OhosAppBuilderCollection))]
public sealed class HarmonyOsHostRequestTests
{
    static readonly List<(int Id, string Op, string Value)> Calls = new();

    static unsafe OhosHostCallbacksBridge Bridge(int timeout = 5000)
    {
        Calls.Clear();
        var table = new OhosHostCallbacks();
        delegate* unmanaged[Cdecl]<nint, nint, void> register = &OhosHostRequests.Register;
        delegate* unmanaged[Cdecl]<int, byte*, int, byte*, int, byte> dispatch = &Dispatch;
        register((nint)(&table), (nint)dispatch);
        try { return new OhosHostCallbacksBridge(&table) { ClipboardReadTimeout = TimeSpan.FromMilliseconds(timeout) }; }
        finally { register(0, 0); }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static unsafe byte Dispatch(int id, byte* op, int opLen, byte* value, int length)
    {
        Calls.Add((id, Encoding.UTF8.GetString(op, opLen), length == 0 ? "" : Encoding.UTF8.GetString(value, length)));
        return 1;
    }

    static unsafe bool Reply(int id, string? text)
    {
        delegate* unmanaged[Cdecl]<int, byte*, int, byte, byte> result = &OhosHostRequests.Result;
        byte[] bytes = Encoding.UTF8.GetBytes(text ?? "");
        fixed (byte* p = bytes) return result(id, p, bytes.Length, text == null ? (byte)0 : (byte)1) != 0;
    }

    [Fact]
    public async Task Timed_out_read_cannot_complete_the_next_request()
    {
        var bridge = Bridge(150);
        var first = bridge.GetClipboardTextAsync();
        Assert.Same(first, bridge.GetClipboardTextAsync());
        Assert.Null(await first);
        int stale = Assert.Single(Calls).Id;
        var second = bridge.GetClipboardTextAsync();
        Assert.Equal(2, Calls.Count);
        Assert.False(Reply(stale, "旧内容"));
        Assert.False(second.IsCompleted);
        Assert.True(Reply(Calls[1].Id, "新内容"));
        Assert.Equal("新内容", await second);
    }

    [Theory]
    [InlineData("writeText")]
    [InlineData("writeHtml")]
    [InlineData("clear")]
    public async Task Successful_changes_separate_reads_still_waiting_for_old_contents(string operation)
    {
        var bridge = Bridge();
        var oldText = bridge.GetClipboardTextAsync();
        var oldHtml = bridge.GetClipboardHtmlAsync();
        var change = operation switch
        {
            "writeText" => bridge.SetClipboardTextAsync("新内容"),
            "writeHtml" => bridge.SetClipboardHtmlAsync("<b>新内容</b>"),
            _ => bridge.ClearClipboardAsync()
        };
        Assert.Equal(operation, Calls[2].Op);
        Assert.True(Reply(Calls[2].Id, ""));
        Assert.True(await change);

        var text = bridge.GetClipboardTextAsync();
        var html = bridge.GetClipboardHtmlAsync();
        Assert.True(Reply(Calls[0].Id, "旧内容"));
        Assert.True(Reply(Calls[1].Id, "<b>旧内容</b>"));
        Assert.Equal("旧内容", await oldText);
        Assert.Equal("<b>旧内容</b>", await oldHtml);
        Assert.Equal(5, Calls.Count);
        Assert.False(text.IsCompleted);
        Assert.False(html.IsCompleted);

        string? expectedText = operation == "clear" ? null : "新内容";
        string? expectedHtml = operation == "writeHtml" ? "<b>新内容</b>" : null;
        Assert.True(Reply(Calls[4].Id, expectedHtml));
        Assert.True(Reply(Calls[3].Id, expectedText));
        Assert.Equal(expectedText, await text);
        Assert.Equal(expectedHtml, await html);
    }

    [Fact]
    public async Task Html_and_text_are_independent_and_writes_wait_for_the_host()
    {
        var clip = new OhosClipboard(Bridge());
        Assert.Equal(ClipboardFormats.Text | ClipboardFormats.Html, clip.SupportedFormats);
        const string sample = "<b>复制 &amp; 粘贴</b>";
        var write = clip.SetHtmlAsync(sample);
        Assert.False(write.IsCompleted);
        Assert.Equal("writeHtml", Calls[0].Op);
        Assert.Equal(sample, Calls[0].Value);
        Assert.True(Reply(Calls[0].Id, ""));
        Assert.True(await write);
        var text = clip.GetTextAsync();
        var html = clip.GetHtmlAsync();
        Assert.Equal("readText", Calls[1].Op);
        Assert.Equal("readHtml", Calls[2].Op);
        Assert.True(Reply(Calls[2].Id, sample));
        Assert.True(Reply(Calls[1].Id, "复制 & 粘贴"));
        Assert.Equal(sample, await html);
        Assert.Equal("复制 & 粘贴", await text);
        var clear = clip.ClearAsync();
        Assert.Equal("clear", Calls[3].Op);
        Assert.False(clear.IsCompleted);
        Assert.True(Reply(Calls[3].Id, ""));
        Assert.True(await clear);
    }

    [Fact]
    public async Task Denied_requests_do_not_report_success_or_reuse_clipboard_contents()
    {
        var clip = new OhosClipboard(Bridge());
        var write = clip.SetTextAsync("被拒绝");
        Assert.Equal("writeText", Calls[0].Op);
        Assert.True(Reply(Calls[0].Id, null));
        Assert.False(await write);
        var clear = clip.ClearAsync();
        Assert.True(Reply(Calls[1].Id, null));
        Assert.False(await clear);
        var html = clip.GetHtmlAsync();
        Assert.True(Reply(Calls[2].Id, null));
        Assert.Null(await html);
        var unsupported = new OhosClipboard(new OhosHostCallbacksBridge(new OhosHostCallbacks()));
        Assert.False(unsupported.IsSupported);
        Assert.False(await unsupported.SetHtmlAsync("x"));
    }

    [Fact]
    public async Task Launch_uses_the_requested_path_and_waits_for_the_matching_system_result()
    {
        var launcher = new OhosLauncher(Bridge());
        string path = typeof(HarmonyOsHostRequestTests).Assembly.Location;
        string parent = Path.GetDirectoryName(path)!;
        var file = launcher.LaunchFileAsync(new OhosStorageFile(path));
        var folder = launcher.LaunchFolderAsync(new OhosStorageFolder(parent));
        Assert.Equal(("launchFile", path), (Calls[0].Op, Calls[0].Value));
        Assert.Equal(("launchFolder", parent), (Calls[1].Op, Calls[1].Value));
        Assert.False(folder.IsCompleted);
        Assert.True(Reply(Calls[1].Id, null));
        Assert.False(await folder);
        Assert.False(file.IsCompleted);
        Assert.True(Reply(Calls[0].Id, ""));
        Assert.True(await file);
        var success = launcher.LaunchFolderAsync(new OhosStorageFolder(parent));
        Assert.True(Reply(Calls[2].Id, ""));
        Assert.True(await success);
    }

    [Fact]
    public async Task Launch_rejects_relative_paths_wrong_kinds_and_unavailable_hosts()
    {
        var launcher = new OhosLauncher(Bridge());
        string path = typeof(HarmonyOsHostRequestTests).Assembly.Location;
        Assert.False(await launcher.LaunchFileAsync(new OhosStorageFile("local.txt")));
        Assert.False(await launcher.LaunchFolderAsync(new OhosStorageFolder(path)));
        Assert.False(await launcher.LaunchFileAsync(new OhosStorageFile(Path.GetDirectoryName(path)!)));
        var unsupported = new OhosLauncher(new OhosHostCallbacksBridge(new OhosHostCallbacks()));
        Assert.False(await unsupported.LaunchFileAsync(new OhosStorageFile(path)));
        Assert.Empty(Calls);
    }
}
