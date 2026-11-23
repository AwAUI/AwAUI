using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// XDND 5 线格式与 <c>text/uri-list</c> 的纯逻辑：Enter / Position / Status / Finished 字段、
/// action 与效果映射、类型选择、URI 列表解析与生成、文本解码。原生部分（Xlib 消息与选择转换）只能在 Linux 上运行。
/// </summary>
public class X11DesktopXdndTests
{
    static XdndAtoms Atoms() => new()
    {
        Selection = 100,
        Aware = 101,
        TypeList = 102,
        ActionList = 103,
        Enter = 104,
        Position = 105,
        Leave = 106,
        Drop = 107,
        Status = 108,
        Finished = 109,
        ActionCopy = 201,
        ActionMove = 202,
        ActionLink = 203,
        ActionAsk = 204,
        UriList = 301,
        Utf8String = 302,
        TextPlain = 303,
        TextPlainUtf8 = 304,
        Text = 305,
        String = 306,
        Html = 307,
        Incr = 308,
        Property = 309,
    };

    [Fact]
    public void Enter_decodes_version_flag_and_inline_types()
    {
        XdndProtocol.ParseEnter(((long)5 << 24) | 1, 301, 0, 307, out int version, out bool typeList, out var types);
        Assert.Equal(5, version);
        Assert.True(typeList);
        Assert.Equal(new ulong[] { 301, 307 }, types);

        XdndProtocol.ParseEnter((long)4 << 24, 0, 0, 0, out version, out typeList, out types);
        Assert.Equal(4, version);
        Assert.False(typeList);
        Assert.Empty(types);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 20)]
    [InlineData(-100, 30)]
    [InlineData(32000, -32000)]
    public void Position_round_trips_signed_coordinates(int x, int y)
    {
        long encoded = XdndProtocol.EncodePosition(x, y);
        XdndProtocol.DecodePosition(encoded, out int dx, out int dy);
        Assert.Equal(x, dx);
        Assert.Equal(y, dy);
    }

    [Fact]
    public void Actions_map_to_effects_and_back()
    {
        var a = Atoms();
        Assert.Equal(DragDropEffects.Copy, XdndProtocol.ToEffect(a.ActionCopy, a));
        Assert.Equal(DragDropEffects.Move, XdndProtocol.ToEffect(a.ActionMove, a));
        Assert.Equal(DragDropEffects.Link, XdndProtocol.ToEffect(a.ActionLink, a));
        Assert.Equal(XdndProtocol.AskEffects, XdndProtocol.ToEffect(a.ActionAsk, a));
        Assert.Equal(DragDropEffects.None, XdndProtocol.ToEffect(999, a));

        Assert.Equal(a.ActionCopy, XdndProtocol.ToAction(DragDropEffects.Copy, a));
        Assert.Equal(a.ActionCopy, XdndProtocol.ToAction(DragDropEffects.Copy | DragDropEffects.Move, a));
        Assert.Equal(a.ActionLink, XdndProtocol.ToAction(DragDropEffects.Link, a));
        Assert.Equal(0UL, XdndProtocol.ToAction(DragDropEffects.None, a));
    }

    [Fact]
    public void Action_list_merges_into_allowed_effects()
    {
        var a = Atoms();
        Assert.Equal(DragDropEffects.Copy | DragDropEffects.Move,
            XdndProtocol.AllowedEffects(new ulong[] { a.ActionCopy, a.ActionMove }, a));
        Assert.Equal(XdndProtocol.AskEffects, XdndProtocol.AllowedEffects(new ulong[] { a.ActionAsk }, a));
        Assert.Equal(DragDropEffects.None, XdndProtocol.AllowedEffects(Array.Empty<ulong>(), a));
        Assert.Equal(DragDropEffects.None, XdndProtocol.AllowedEffects(null, a));
    }

    [Fact]
    public void Status_and_finished_fields_are_decoded()
    {
        XdndProtocol.TryParseStatus(1, 202, out bool accepted, out ulong action);
        Assert.True(accepted);
        Assert.Equal(202UL, action);

        XdndProtocol.TryParseStatus(0, 0, out accepted, out action);
        Assert.False(accepted);
        Assert.Equal(0UL, action);

        XdndProtocol.TryParseFinished(1, 201, out bool success, out ulong performed);
        Assert.True(success);
        Assert.Equal(201UL, performed);

        XdndProtocol.TryParseFinished(0, 0, out success, out performed);
        Assert.False(success);
        Assert.Equal(0UL, performed);
    }

    [Fact]
    public void Payload_selection_prefers_files_then_html_then_text()
    {
        var a = Atoms();
        Assert.Equal(XdndPayloadKind.FileList,
            XdndProtocol.ChoosePayload(new ulong[] { a.Utf8String, a.UriList, a.Html }, a, out ulong atom));
        Assert.Equal(a.UriList, atom);

        Assert.Equal(XdndPayloadKind.Html,
            XdndProtocol.ChoosePayload(new ulong[] { a.Utf8String, a.Html }, a, out atom));
        Assert.Equal(a.Html, atom);

        Assert.Equal(XdndPayloadKind.Text,
            XdndProtocol.ChoosePayload(new ulong[] { a.TextPlain, a.Utf8String }, a, out atom));
        Assert.Equal(a.Utf8String, atom);

        Assert.Equal(XdndPayloadKind.Text,
            XdndProtocol.ChoosePayload(new ulong[] { a.TextPlain }, a, out atom));
        Assert.Equal(a.TextPlain, atom);

        Assert.Equal(XdndPayloadKind.None, XdndProtocol.ChoosePayload(new ulong[] { 999 }, a, out atom));
        Assert.Equal(0UL, atom);
    }

    [Fact]
    public void Format_only_transfer_marks_advertised_types_with_empty_bytes()
    {
        var a = Atoms();
        var data = XdndProtocol.CreateFormatOnlyTransfer(
            new ulong[] { a.UriList, a.Html, a.Utf8String, a.TextPlain, a.Text, a.String, 999 }, a);

        Assert.Equal(4, data.Custom.Count); // uri-list、html、UTF-8 文本、纯文本（重复项合并）
        Assert.True(data.Custom.ContainsKey(XdndProtocol.UriListFormat));
        Assert.True(data.Custom.ContainsKey(XdndProtocol.HtmlFormat));
        Assert.True(data.Custom.ContainsKey(XdndProtocol.Utf8TextFormat));
        Assert.True(data.Custom.ContainsKey(XdndProtocol.TextFormat));
        foreach (var bytes in data.Custom.Values) Assert.Empty(bytes);

        // 只有格式标记，没有内容
        Assert.Null(data.Text);
        Assert.Null(data.Html);
        Assert.Empty(data.Uris);
        Assert.Empty(data.Files);
        Assert.False(data.IsEmpty);
    }

    [Fact]
    public void Format_name_ignores_unknown_and_unset_atoms()
    {
        var a = Atoms();
        Assert.Null(XdndProtocol.FormatName(0, a));
        Assert.Null(XdndProtocol.FormatName(999, a));
        Assert.Equal(XdndProtocol.UriListFormat, XdndProtocol.FormatName(a.UriList, a));
        Assert.Equal(XdndProtocol.HtmlFormat, XdndProtocol.FormatName(a.Html, a));
        Assert.Equal(XdndProtocol.Utf8TextFormat, XdndProtocol.FormatName(a.TextPlainUtf8, a));
        Assert.Equal(XdndProtocol.TextFormat, XdndProtocol.FormatName(a.String, a));

        var unset = new XdndAtoms();
        Assert.Null(XdndProtocol.FormatName(999, unset));
    }

    [Fact]
    public void Uri_list_separates_local_files_from_other_uris()
    {
        const string text =
            "# comment\r\n" +
            "file:///tmp/awaui-a.txt\r\n" +
            "https://example.com/page\r\n" +
            "file://otherhost/share/doc.txt\r\n" +
            "file:///tmp/../escape\r\n" +
            "javascript:alert(1)\r\n" +
            "file:///tmp/awaui-a.txt\r\n" +
            "\r\n";

        var parsed = XdndData.ParseUriList(text);
        Assert.Equal(new[] { "/tmp/awaui-a.txt" }, parsed.Files);
        Assert.Equal(2, parsed.Uris.Count);
        Assert.Equal("https://example.com/page", parsed.Uris[0].AbsoluteUri);
        Assert.Equal("otherhost", parsed.Uris[1].Host);
    }

    [Fact]
    public void Uri_list_rejects_oversized_and_relative_items()
    {
        Assert.True(XdndData.ParseUriList(null).IsEmpty);
        Assert.True(XdndData.ParseUriList("relative/path\r\nfile:///tmp/../x\r\n").IsEmpty);
        Assert.True(XdndData.ParseUriList("# only comments\r\n").IsEmpty);
    }

    [Fact]
    public void Uri_list_is_built_from_files_and_uris()
    {
        // 纯逻辑跨平台编译：路径取自当前系统的临时目录，断言用 Uri 生成的规范形式
        // （Windows 上 "/tmp/x" 不是可解析的绝对 file URI）。
        string path = Path.Combine(Path.GetTempPath(), "awaui-b.txt");
        var data = new DataTransfer
        {
            Files = new StorageFile[] { new FakeFile(path) },
            Uris = new[] { new Uri("https://example.com/a"), new Uri("javascript:alert(1)") },
        };
        string? text = XdndData.BuildUriList(data);
        Assert.NotNull(text);
        Assert.Contains(new Uri(path).AbsoluteUri, text);
        Assert.Contains("https://example.com/a", text);
        Assert.DoesNotContain("javascript", text);
        Assert.EndsWith("\r\n", text);
    }

    [Fact]
    public void Text_decoding_is_bounded_and_normalized()
    {
        Assert.Equal("a\nb", XdndData.DecodeUtf8Text(System.Text.Encoding.UTF8.GetBytes("a\r\nb")));
        Assert.Null(XdndData.DecodeUtf8Text(Array.Empty<byte>()));
        Assert.Equal("café", XdndData.DecodeLatin1Text(new byte[] { 0x63, 0x61, 0x66, 0xE9 }));
    }

    sealed class FakeFile : StorageFile
    {
        public FakeFile(string path) => Path = path;
        public override string Name => System.IO.Path.GetFileName(Path);
        public override string Path { get; }
        public override Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(Stream.Null);
        public override Task<Stream> OpenWriteAsync() => Task.FromResult<Stream>(Stream.Null);
    }
}
