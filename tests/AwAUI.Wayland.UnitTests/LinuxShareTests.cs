using System.Runtime.InteropServices;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using Value = AwAUI.Linux.Shared.LinuxDBusValue;

namespace AwAUI.Wayland.UnitTests;

/// <summary>Linux 分享：请求 → 邮件内容、Email portal 请求与响应、xdg-email 参数、路线选择。</summary>
public class LinuxShareTests
{
    const string Owner = ":1.7";
    const string PathName = "/org/freedesktop/portal/desktop/request/1_8/awaui_test";

    static ShareRequest Files(params string[] paths) =>
        new() { Files = paths.Select(p => (StorageFile)new LinuxStorageFile(p)).ToArray() };

    [Fact]
    public void Text_links_or_local_files_can_be_shared()
    {
        Assert.False(LinuxShareLogic.CanShare(null));
        Assert.False(LinuxShareLogic.CanShare(new ShareRequest()));
        Assert.False(LinuxShareLogic.CanShare(new ShareRequest { Title = "only a title" }));
        Assert.True(LinuxShareLogic.CanShare(new ShareRequest { Text = "hi" }));
        Assert.True(LinuxShareLogic.CanShare(new ShareRequest { Uri = new Uri("https://example.com") }));
        Assert.False(LinuxShareLogic.CanShare(new ShareRequest { Uri = new Uri("relative", UriKind.Relative) }));
        Assert.True(LinuxShareLogic.CanShare(Files("/tmp/a.txt")));
        Assert.False(LinuxShareLogic.CanShare(Files("relative.txt", "/tmp/../etc/passwd", "/tmp/a\nb")));
    }

    [Theory]
    [InlineData("Title", "https://example.com/x", "body", "Title")]
    [InlineData(null, "https://example.com/x", "body", "example.com")]
    [InlineData("  ", null, "  first line  \nsecond", "first line")]
    [InlineData(null, null, null, "a.txt")]
    [InlineData("多行\r\n标题\t带  控制符", null, "x", "多行 标题 带  控制符")]
    [InlineData("\n\n", null, "x", "x")]
    public void Subject_follows_the_shared_title_rules_then_the_first_file(string? title, string? uri, string? text, string expected)
    {
        var request = new ShareRequest
        {
            Title = title, Text = text, Uri = uri is null ? null : new Uri(uri),
            Files = [new LinuxStorageFile("/tmp/a.txt")],
        };
        Assert.Equal(expected, LinuxShareLogic.BuildContent(request, _ => true).Subject);
    }

    [Fact]
    public void Subject_truncates_long_text_and_defaults_to_share()
    {
        string subject = LinuxShareLogic.BuildContent(new ShareRequest { Text = new string('a', 200) }).Subject;
        Assert.Equal(60, subject.Length);
        Assert.EndsWith("…", subject);
        Assert.Equal("Share", LinuxShareLogic.BuildContent(new ShareRequest { Files = [new LinuxStorageFile("/tmp/x")] }, _ => false).Subject);
    }

    [Theory]
    [InlineData("hello", "https://example.com/a?b=1", "hello\nhttps://example.com/a?b=1")]
    [InlineData("hello\n\n", "https://example.com/", "hello\nhttps://example.com/")]
    [InlineData(null, "https://example.com/", "https://example.com/")]
    [InlineData("see https://example.com/ now", "https://example.com/", "see https://example.com/ now")]
    [InlineData("see https://example.com now", "https://example.com", "see https://example.com now")]
    [InlineData("line1\nline2", null, "line1\nline2")]
    [InlineData("nul\0inside", null, "nulinside")]
    [InlineData(null, null, "")]
    public void Body_puts_the_link_on_its_own_line_after_the_text(string? text, string? uri, string expected)
    {
        var content = LinuxShareLogic.BuildContent(new ShareRequest { Text = text, Uri = uri is null ? null : new Uri(uri) });
        Assert.Equal(expected, content.Body);
        Assert.Equal(expected.Length > 0, content.HasBody);
    }

    [Fact]
    public void Attachments_keep_order_skip_unsafe_duplicate_and_missing_files()
    {
        var request = Files("/tmp/b.txt", "relative.txt", "/tmp/a.txt", "/tmp/b.txt", "/tmp/../etc/passwd", "/tmp/missing", "/tmp/c d's \"x\".txt");
        var content = LinuxShareLogic.BuildContent(request, path => path != "/tmp/missing");
        Assert.Equal(["/tmp/b.txt", "/tmp/a.txt", "/tmp/c d's \"x\".txt"], content.Attachments);
    }

    [Theory]
    [InlineData(0u, "Shared")]
    [InlineData(1u, "Cancelled")]
    [InlineData(2u, "Failed")]
    [InlineData(3u, "Failed")]
    public void Portal_response_codes_map_to_results(uint code, string expected) =>
        Assert.Equal(expected, LinuxShareLogic.MapPortalResponse(code).ToString());

    [Theory]
    [InlineData(0, "Shared")]
    [InlineData(1, "Failed")]
    [InlineData(3, "Failed")]
    public void Xdg_email_exit_codes_map_to_results(int code, string expected) =>
        Assert.Equal(expected, LinuxShareLogic.MapXdgEmailExitCode(code).ToString());

    [Theory]
    // portal, fds, attachments, body, xdg-email
    [InlineData(true, false, false, true, false, "Portal")]
    [InlineData(true, true, true, false, false, "Portal")]
    [InlineData(true, false, true, true, true, "XdgEmail")]
    [InlineData(true, false, true, true, false, "PortalWithoutAttachments")]
    [InlineData(true, false, true, false, false, "None")]
    [InlineData(false, false, true, true, true, "XdgEmail")]
    [InlineData(false, false, false, true, true, "XdgEmail")]
    [InlineData(false, false, false, true, false, "None")]
    public void Route_prefers_the_portal_then_xdg_email(bool portal, bool fds, bool attachments, bool body, bool xdgEmail, string expected) =>
        Assert.Equal(expected, LinuxShareLogic.ChooseRoute(portal, fds, attachments, body, xdgEmail).ToString());

    [Fact]
    public void Compose_request_carries_subject_body_and_fd_indexes()
    {
        var content = new LinuxShareContent("主题", "正文\nhttps://example.com/", ["/tmp/a", "/tmp/b"]);
        var call = LinuxShareLogic.CreatePortalRequest(content, "wayland:abc", "awaui_test", 2);
        call.Serial = 4;
        call.UnixFds = 2;
        var message = LinuxDBusWire.Decode(LinuxDBusWire.Encode(call));
        Assert.Equal("org.freedesktop.portal.Desktop", message.Destination);
        Assert.Equal("/org/freedesktop/portal/desktop", message.Path);
        Assert.Equal("org.freedesktop.portal.Email", message.Interface);
        Assert.Equal("ComposeEmail", message.Member);
        Assert.Equal("sa{sv}", message.BodySignature);
        Assert.Equal("wayland:abc", message.Body[0].AsString());
        Assert.Equal(2u, message.UnixFds);
        var options = Options(message);
        Assert.Equal(["attachment_fds", "body", "handle_token", "subject"], options.Keys.Order().ToArray());
        Assert.Equal("awaui_test", options["handle_token"].AsString());
        Assert.Equal("主题", options["subject"].AsString());
        Assert.Equal("正文\nhttps://example.com/", options["body"].AsString());
        Assert.Equal("ah", options["attachment_fds"].Signature);
        Assert.Equal([0u, 1u], options["attachment_fds"].Items.Select(v => v.AsUInt32()).ToArray());
    }

    [Fact]
    public void Compose_request_omits_empty_body_and_attachments()
    {
        var content = new LinuxShareContent("a.txt", "", ["/tmp/a.txt"]);
        var message = LinuxDBusWire.Decode(LinuxDBusWire.Encode(LinuxShareLogic.CreatePortalRequest(content, "", "t", 0)));
        Assert.Equal("", message.Body[0].AsString());
        Assert.Equal(["handle_token", "subject"], Options(message).Keys.Order().ToArray());
        Assert.Equal(0u, message.UnixFds);
    }

    [Fact]
    public async Task Portal_responses_are_read_from_the_request_object()
    {
        Assert.Equal(LinuxShareResult.Shared, await Read(Accepted(), Response(0)));
        Assert.Equal(LinuxShareResult.Cancelled, await Read(Response(1), Accepted()));
        Assert.Equal(LinuxShareResult.Failed, await Read(Accepted(), Response(2)));
        // 已被接受后断开：失败，不回退
        Assert.Equal(LinuxShareResult.Failed, await Read(Accepted()));
        // portal 拒绝：不回退
        var denied = LinuxDBusMessage.Error(4, "org.freedesktop.portal.Error.NotAllowed", "");
        denied.Sender = Owner;
        Assert.Equal(LinuxShareResult.Cancelled, await Read(denied));
        // 没有 Email 接口：交给 xdg-email
        var missing = LinuxDBusMessage.Error(4, "org.freedesktop.DBus.Error.UnknownMethod", "");
        missing.Sender = "org.freedesktop.DBus";
        Assert.Null(await Read(missing));
    }

    [Fact]
    public async Task Rejected_attachment_fds_are_reported_so_the_service_can_retry_with_copies()
    {
        // Flatpak 沙箱私有路径下的附件：portal 由 fd 反查不到宿主上的文件，以 InvalidArgument 拒绝（请求未被接受）
        var invalid = LinuxDBusMessage.Error(4, LinuxShareLogic.InvalidArgumentError, "Invalid attachment fd passed");
        invalid.Sender = Owner;
        var reply = await ReadReply(invalid);
        Assert.Equal(LinuxPortalRequestStatus.Unavailable, reply.Status);
        Assert.Equal(LinuxShareLogic.InvalidArgumentError, reply.ErrorName);
        Assert.True(LinuxShareLogic.AttachmentsRejected(reply, attachmentCount: 2));
        Assert.False(LinuxShareLogic.AttachmentsRejected(reply, attachmentCount: 0));
        Assert.Null(LinuxShareLogic.MapPortalReply(reply));

        // 其他错误、被接受的请求都不算附件被拒
        var missing = LinuxDBusMessage.Error(4, "org.freedesktop.DBus.Error.UnknownMethod", "");
        missing.Sender = Owner;
        Assert.False(LinuxShareLogic.AttachmentsRejected(await ReadReply(missing), 2));
        Assert.False(LinuxShareLogic.AttachmentsRejected(await ReadReply(Accepted(), Response(2)), 2));
    }

    [Fact]
    public void Sandbox_staging_root_is_the_flatpak_cache_or_the_snap_user_common_directory()
    {
        static string? Root(bool flatpak, params (string Name, string Value)[] env) =>
            LinuxShareService.SandboxStagingRoot(
                name => env.FirstOrDefault(e => e.Name == name).Value,
                path => flatpak && path == "/.flatpak-info");

        // Flatpak：$XDG_CACHE_HOME（~/.var/app/<id>/cache），没有时 ~/.cache；即使同时有 $SNAP 也按 Flatpak 处理
        Assert.Equal("/home/u/.var/app/io.x.App/cache",
            Root(true, ("XDG_CACHE_HOME", "/home/u/.var/app/io.x.App/cache"), ("HOME", "/home/u"), ("SNAP", "/snap/x/1")));
        Assert.Equal(Path.Combine("/home/u", ".cache"), Root(true, ("XDG_CACHE_HOME", "relative"), ("HOME", "/home/u")));
        Assert.Null(Root(true));

        // snap：$SNAP_USER_COMMON，没有时 $SNAP_USER_DATA；不用 $XDG_CACHE_HOME（宿主会话的 ~/.cache，严格约束下不可写）
        Assert.Equal("/home/u/snap/app/common",
            Root(false, ("SNAP", "/snap/app/x1"), ("SNAP_USER_COMMON", "/home/u/snap/app/common"),
                ("SNAP_USER_DATA", "/home/u/snap/app/x1"), ("XDG_CACHE_HOME", "/home/u/.cache")));
        Assert.Equal("/home/u/snap/app/x1", Root(false, ("SNAP", "/snap/app/x1"), ("SNAP_USER_DATA", "/home/u/snap/app/x1")));
        Assert.Null(Root(false, ("SNAP", "/snap/app/x1")));

        // 不在沙箱里（没有 /.flatpak-info，也没有绝对路径的 $SNAP）：不复制、不重试
        Assert.Null(Root(false, ("XDG_CACHE_HOME", "/home/u/.cache"), ("HOME", "/home/u"), ("SNAP_USER_COMMON", "/home/u/snap/app/common")));
        Assert.Null(Root(false, ("SNAP", "relative"), ("SNAP_USER_COMMON", "/home/u/snap/app/common")));
    }

    [Fact]
    public void Staged_attachments_keep_their_names_in_a_fresh_cache_directory_and_expire_after_a_day()
    {
        string root = Path.Combine(Path.GetTempPath(), "awaui-stage-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "src");
        Directory.CreateDirectory(Path.Combine(source, "other"));
        try
        {
            string a = Path.Combine(source, "report.txt");
            string b = Path.Combine(source, "second file.csv");
            string sameName = Path.Combine(source, "other", "report.txt");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            File.WriteAllText(sameName, "c");
            string cache = Path.Combine(root, "cache");
            string expired = Path.Combine(cache, LinuxShareService.StagingDirectoryName, "old");
            string recent = Path.Combine(cache, LinuxShareService.StagingDirectoryName, "recent");
            Directory.CreateDirectory(expired);
            Directory.CreateDirectory(recent);
            var now = DateTime.UtcNow;
            Directory.SetLastWriteTimeUtc(expired, now - TimeSpan.FromDays(2));

            var content = new LinuxShareContent("s", "body", [a, b, sameName]);
            var staged = LinuxShareService.StageAttachments(content, cache, now);

            Assert.NotNull(staged);
            Assert.Equal("s", staged!.Subject);
            Assert.Equal("body", staged.Body);
            Assert.Equal(["report.txt", "second file.csv", "report.txt"], staged.Attachments.Select(Path.GetFileName));
            Assert.All(staged.Attachments, p => Assert.StartsWith(Path.Combine(cache, LinuxShareService.StagingDirectoryName), p, StringComparison.Ordinal));
            Assert.NotEqual(staged.Attachments[0], staged.Attachments[2]);
            Assert.Equal(["a", "b", "c"], staged.Attachments.Select(File.ReadAllText));
            Assert.False(Directory.Exists(expired));
            Assert.True(Directory.Exists(recent));

            // 没有缓存目录或源文件已不存在：不重试
            Assert.Null(LinuxShareService.StageAttachments(content, null, now));
            Assert.Null(LinuxShareService.StageAttachments(new LinuxShareContent("s", "", [Path.Combine(source, "gone.txt")]), cache, now));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void Version_reply_decides_whether_the_email_interface_exists()
    {
        var ok = LinuxDBusMessage.MethodReturn(2, Value.Variant(Value.UInt32(4)));
        ok.Sender = Owner;
        Assert.Equal(4u, LinuxPortalRequest.ReadVersion(ok, out string? owner, out bool denied));
        Assert.Equal(Owner, owner);
        Assert.False(denied);

        var unknown = LinuxDBusMessage.Error(2, "org.freedesktop.DBus.Error.InvalidArgs", "No such interface");
        unknown.Sender = Owner;
        Assert.Null(LinuxPortalRequest.ReadVersion(unknown, out _, out denied));
        Assert.False(denied);

        var refused = LinuxDBusMessage.Error(2, "org.freedesktop.DBus.Error.AccessDenied", "");
        Assert.Null(LinuxPortalRequest.ReadVersion(refused, out _, out denied));
        Assert.True(denied);
    }

    [Fact]
    public void Xdg_email_arguments_are_passed_one_by_one()
    {
        var content = new LinuxShareContent("-subject \"quoted\" 'single'", "--body\n$(rm -rf ~) `x` ; | & *", ["/tmp/a b.txt", "/tmp/-dash.txt"]);
        Assert.Equal(
            ["--utf8", "--subject", "-subject \"quoted\" 'single'", "--body", "--body\n$(rm -rf ~) `x` ; | & *",
             "--attach", "/tmp/a b.txt", "--attach", "/tmp/-dash.txt"],
            LinuxShareLogic.BuildXdgEmailArguments(content));
    }

    [Fact]
    public void Xdg_email_omits_an_empty_body()
    {
        var content = new LinuxShareContent("a.txt", "", ["/tmp/a.txt"]);
        Assert.Equal(["--utf8", "--subject", "a.txt", "--attach", "/tmp/a.txt"], LinuxShareLogic.BuildXdgEmailArguments(content));
    }

    [Theory]
    [InlineData("--help", "text", "mailto:?subject=--help&body=text")]
    [InlineData("Subject", "--version", "mailto:?subject=Subject&body=--version")]
    [InlineData("--manual", "", "mailto:?subject=--manual")]
    [InlineData("--help", "a b&c=d\n", "mailto:?subject=--help&body=a%20b%26c%3Dd%0A")]
    public void Xdg_common_switch_values_move_into_a_mailto_argument(string subject, string body, string mailto)
    {
        var args = LinuxShareLogic.BuildXdgEmailArguments(new LinuxShareContent(subject, body, ["/tmp/f"]));
        Assert.Equal(["--utf8", "--attach", "/tmp/f", mailto], args);
        Assert.DoesNotContain(args, a => a is "--help" or "--manual" or "--version");
    }

    [Fact]
    public async Task Xdg_email_fallback_receives_exact_arguments_and_maps_the_exit_code()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        string directory = Path.Combine(Path.GetTempPath(), "awaui-share-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string attachment = Path.Combine(directory, "a b's.txt");
            File.WriteAllText(attachment, "x");
            string log = Path.Combine(directory, "args");
            string script = Path.Combine(directory, "xdg-email");
            // 假 xdg-email：把收到的每个参数以 NUL 分隔写入日志，按环境变量给出退出码
            File.WriteAllText(script, "#!/bin/sh\nfor a in \"$@\"; do printf '%s\\0' \"$a\"; done > \"$AWAUI_SHARE_LOG\"\nexit ${AWAUI_SHARE_EXIT:-0}\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var request = new ShareRequest
            {
                Title = "-x \"quoted\"",
                Text = "hello world",
                Uri = new Uri("https://example.com/a b"),
                Files = [new LinuxStorageFile(attachment), new LinuxStorageFile(Path.Combine(directory, "missing"))],
            };
            Environment.SetEnvironmentVariable("AWAUI_SHARE_LOG", log);
            using var service = new LinuxShareService(findXdgEmail: () => script, usePortal: false);
            Assert.True(service.IsSupported);
            Assert.True(await service.ShareAsync(request));
            Assert.Equal(
                ["--utf8", "--subject", "-x \"quoted\"", "--body", "hello world\nhttps://example.com/a%20b", "--attach", attachment],
                File.ReadAllText(log).TrimEnd('\0').Split('\0'));

            Environment.SetEnvironmentVariable("AWAUI_SHARE_EXIT", "4");
            Assert.False(await service.ShareAsync(request));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AWAUI_SHARE_LOG", null);
            Environment.SetEnvironmentVariable("AWAUI_SHARE_EXIT", null);
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    [Fact]
    public async Task Without_portal_or_xdg_email_sharing_is_unsupported()
    {
        using var service = new LinuxShareService(findXdgEmail: () => null, usePortal: false);
        Assert.False(service.IsSupported);
        Assert.False(await service.ShareAsync(new ShareRequest { Text = "x" }));
        Assert.False(await service.ShareAsync(new ShareRequest()));
    }

    [Fact]
    public async Task A_disposed_service_shares_nothing()
    {
        var service = new LinuxShareService(findXdgEmail: () => "/bin/true", usePortal: false);
        service.Dispose();
        Assert.False(service.IsSupported);
        Assert.False(await service.ShareAsync(new ShareRequest { Text = "x" }));
    }

    static Dictionary<string, Value> Options(LinuxDBusMessage message) =>
        message.Body[1].Items.ToDictionary(item => item.Items[0].AsString(), item => item.Items[1].Inner!);

    static LinuxDBusMessage Accepted()
    {
        var message = LinuxDBusMessage.MethodReturn(4, Value.ObjectPath(PathName));
        message.Sender = Owner;
        return message;
    }

    static LinuxDBusMessage Response(uint code)
    {
        var message = LinuxDBusMessage.Signal(PathName, "org.freedesktop.portal.Request", "Response", Value.UInt32(code), Value.EmptyArray("{sv}"));
        message.Sender = Owner;
        return message;
    }

    static async Task<LinuxShareResult?> Read(params LinuxDBusMessage[] messages) => LinuxShareLogic.MapPortalReply(await ReadReply(messages));

    static async Task<LinuxPortalReply> ReadReply(params LinuxDBusMessage[] messages)
    {
        using var stream = new MemoryStream(messages.SelectMany(LinuxDBusWire.Encode).ToArray());
        using var client = new LinuxDBusClient(stream);
        return await LinuxPortalRequest.ReadResponseAsync(client, 4, Owner, PathName, CancellationToken.None);
    }
}
