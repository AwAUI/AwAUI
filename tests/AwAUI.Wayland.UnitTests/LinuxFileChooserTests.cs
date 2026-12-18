using AwAUI.Linux.Shared;
using AwAUI.Platform;
using Value = AwAUI.Linux.Shared.LinuxDBusValue;

namespace AwAUI.Wayland.UnitTests;

public class LinuxFileChooserTests
{
    const string Owner = ":1.7";
    const string PathName = "/org/freedesktop/portal/desktop/request/1_8/awaui_test";
    const string Request = "org.freedesktop.portal.Request";

    [Fact]
    public void Open_preserves_parent_title_multiple_and_both_filter_kinds_on_the_wire()
    {
        var options = new FilePickerOptions { Title = "选择文件", AllowMultiple = true };
        options.FileTypes.Add(new FilePickerFileType("图片 | Images") { Patterns = { "*.png" }, MimeTypes = { "image/*" } });
        var message = RoundTrip(LinuxFileDialogKind.Open, options);
        Assert.Equal("OpenFile", message.Member);
        Assert.Equal("x11:abcd", message.Body[0].AsString());
        Assert.Equal("选择文件", message.Body[1].AsString());
        var fields = Options(message);
        Assert.Equal("awaui_test", fields["handle_token"].AsString());
        Assert.True(fields["multiple"].AsBoolean());
        Assert.Equal("a(sa(us))", fields["filters"].Signature);
        var filter = Assert.Single(fields["filters"].Items);
        Assert.Equal("图片 | Images", filter.Items[0].AsString());
        var rules = filter.Items[1].Items;
        Assert.Equal(0u, rules[0].Items[0].AsUInt32());
        Assert.Equal("*.png", rules[0].Items[1].AsString());
        Assert.Equal(1u, rules[1].Items[0].AsUInt32());
        Assert.Equal("image/*", rules[1].Items[1].AsString());
    }

    [Fact]
    public void Folder_ignores_file_only_options()
    {
        var options = new FilePickerOptions { AllowMultiple = true, SuggestedFileName = "a.txt" };
        options.FileTypes.Add(new FilePickerFileType("Text") { Patterns = { "*.txt" } });
        var message = RoundTrip(LinuxFileDialogKind.Folder, options);
        var fields = Options(message);
        Assert.Equal("OpenFile", message.Member);
        Assert.True(fields["directory"].AsBoolean());
        Assert.DoesNotContain("multiple", fields.Keys);
        Assert.DoesNotContain("current_name", fields.Keys);
        Assert.DoesNotContain("filters", fields.Keys);
    }

    [Theory]
    [InlineData("新建", ".txt", "新建.txt")]
    [InlineData("report.md", "txt", "report.md")]
    [InlineData("../outside", "txt", null)]
    [InlineData("safe", "../outside", "safe")]
    public void Save_only_suggests_a_file_name(string name, string extension, string? expected)
    {
        var options = new FilePickerOptions { SuggestedFileName = name, DefaultExtension = extension };
        var message = RoundTrip(LinuxFileDialogKind.Save, options);
        Assert.Equal("SaveFile", message.Member);
        Assert.Equal(expected, Options(message).GetValueOrDefault("current_name")?.AsString());
    }

    [Theory]
    [InlineData("file:///tmp/%E4%B8%AD%E6%96%87%20%7C%20100%25%20%231.txt", "/tmp/中文 | 100% #1.txt")]
    [InlineData("file://localhost/tmp/a%2520b%3F", "/tmp/a%20b?")]
    [InlineData("file:///tmp/end%20", "/tmp/end ")]
    [InlineData("file:///tmp/t%0Axt", null)]
    [InlineData("file:///tmp/../etc/passwd", null)]
    [InlineData("file:///tmp/%2E%2e/secret", null)]
    [InlineData("file:///tmp/%00bad", null)]
    [InlineData("file:///tmp/%0", null)]
    [InlineData("file://remote/etc/passwd", null)]
    [InlineData("file://user@localhost/tmp/a", null)]
    [InlineData("file:///a?x", null)]
    [InlineData("file:///a#x", null)]
    [InlineData("https://example.org/a", null)]
    [InlineData("/tmp/a", null)]
    public void Only_local_file_uris_are_decoded_once(string text, string? expected) =>
        Assert.Equal(expected, LinuxStoragePath.FromFileUri(text));

    [Fact]
    public async Task Response_may_precede_the_method_reply_and_keeps_uri_boundaries()
    {
        var response = Response(0, "file:///a%7Cb", "sftp://remote/file", "file:///c%20d");
        Assert.Equal(["/a|b", "/c d"], await Read(multiple: true, response, Accepted()));
        Assert.Equal(["/a|b"], await Read(multiple: false, Accepted(), response));
    }

    [Fact]
    public async Task Only_the_expected_sender_serial_and_returned_handle_are_accepted()
    {
        var wrongOwner = Response(0, "file:///wrong-owner");
        wrongOwner.Sender = ":1.9";
        var wrongSerial = Accepted();
        wrongSerial.ReplySerial++;
        var accepted = Accepted("/legacy");
        var correct = Response(0, "file:///ok");
        correct.Path = "/legacy";
        Assert.Equal(["/ok"], await Read(false, wrongSerial, wrongOwner, accepted, Response(0, "file:///stale"), correct));
    }

    [Fact]
    public async Task User_cancellation_rejection_and_disconnect_after_acceptance_do_not_start_a_fallback()
    {
        Assert.Empty((await Read(false, Accepted(), Response(1, "file:///a")))!);
        Assert.Empty((await Read(false, Accepted(), Response(2)))!);
        Assert.Empty((await Read(false, Accepted()))!);
        var denied = LinuxDBusMessage.Error(4, "org.freedesktop.portal.Error.NotAllowed", "");
        denied.Sender = Owner;
        Assert.Empty((await Read(false, denied))!);
        var missing = LinuxDBusMessage.Error(4, "org.freedesktop.DBus.Error.UnknownMethod", "");
        missing.Sender = "org.freedesktop.DBus";
        Assert.Null(await Read(false, missing));
    }

    [Fact]
    public async Task Portal_restart_ends_only_an_outstanding_request_to_that_owner()
    {
        var signal = LinuxDBusMessage.Signal("/org/freedesktop/DBus", "org.freedesktop.DBus", "NameOwnerChanged",
            Value.String("org.freedesktop.portal.Desktop"), Value.String(Owner), Value.String(""));
        signal.Sender = "org.freedesktop.DBus";
        Assert.Empty((await Read(false, Accepted(), signal, Response(0, "file:///stale")))!);
    }

    [Fact]
    public async Task A_closed_window_does_not_launch_another_dialog()
    {
        using var picker = new LinuxStorageProvider();
        picker.Dispose();
        Assert.Empty(await picker.OpenFilesAsync(new()));
        Assert.Null(await picker.SaveFileAsync(new()));
        Assert.Null(await picker.OpenFolderAsync(new()));
    }

    static LinuxDBusMessage RoundTrip(LinuxFileDialogKind kind, FilePickerOptions options) =>
        LinuxDBusWire.Decode(LinuxDBusWire.Encode(LinuxFileChooserPortal.CreateRequest(kind, options, "x11:abcd", "awaui_test")));

    static Dictionary<string, Value> Options(LinuxDBusMessage message) =>
        message.Body[2].Items.ToDictionary(item => item.Items[0].AsString(), item => item.Items[1].Inner!);

    static LinuxDBusMessage Accepted(string path = PathName)
    {
        var message = LinuxDBusMessage.MethodReturn(4, Value.ObjectPath(path));
        message.Sender = Owner;
        return message;
    }

    static LinuxDBusMessage Response(uint code, params string[] uris)
    {
        var message = LinuxDBusMessage.Signal(PathName, Request, "Response", Value.UInt32(code),
            Value.Array("{sv}", [Value.DictEntry(Value.String("uris"), Value.Variant(Value.Array("s", uris.Select(Value.String).ToArray())))]));
        message.Sender = Owner;
        return message;
    }

    static async Task<IReadOnlyList<string>?> Read(bool multiple, params LinuxDBusMessage[] messages)
    {
        using var stream = new MemoryStream(messages.SelectMany(LinuxDBusWire.Encode).ToArray());
        using var client = new LinuxDBusClient(stream);
        return await LinuxFileChooserPortal.ReadResponseAsync(client, 4, Owner, PathName, multiple, CancellationToken.None);
    }
}
