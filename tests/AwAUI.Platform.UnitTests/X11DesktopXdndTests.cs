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
        // X11 的路径总是 POSIX 路径：编码不依赖宿主系统（不经过 new Uri(path)），在 Windows 上运行测试也得到同样的结果
        string path = "/tmp/awaui b.txt";
        var data = new DataTransfer
        {
            Files = new StorageFile[] { new FakeFile(path) },
            Uris = new[] { new Uri("https://example.com/a"), new Uri("javascript:alert(1)") },
        };
        string? text = XdndData.BuildUriList(data);
        Assert.NotNull(text);
        Assert.StartsWith("file:///tmp/awaui%20b.txt\r\n", text);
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

    [Fact]
    public void Requested_action_reflects_modifiers_within_allowed_effects()
    {
        var a = Atoms();
        const DragDropEffects all = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
        Assert.Equal(a.ActionCopy, XdndProtocol.ResolveRequestedAction(all, KeyModifiers.None, a));
        Assert.Equal(a.ActionCopy, XdndProtocol.ResolveRequestedAction(all, KeyModifiers.Control, a));
        Assert.Equal(a.ActionMove, XdndProtocol.ResolveRequestedAction(all, KeyModifiers.Shift, a));
        Assert.Equal(a.ActionLink, XdndProtocol.ResolveRequestedAction(all, KeyModifiers.Control | KeyModifiers.Shift, a));
        Assert.Equal(a.ActionLink, XdndProtocol.ResolveRequestedAction(all, KeyModifiers.Alt, a));

        // 修饰键请求的效果不在 allowedEffects 中时退回默认效果
        Assert.Equal(a.ActionCopy, XdndProtocol.ResolveRequestedAction(DragDropEffects.Copy, KeyModifiers.Shift, a));
        Assert.Equal(a.ActionMove, XdndProtocol.ResolveRequestedAction(DragDropEffects.Move, KeyModifiers.Control, a));
        Assert.Equal(0UL, XdndProtocol.ResolveRequestedAction(DragDropEffects.None, KeyModifiers.Control, a));
    }

    static X11SelectionAtoms SelectionAtoms(XdndAtoms a) => new(
        a.Selection, 400, a.Utf8String, a.TextPlainUtf8, a.String, a.Text,
        a.Incr, 401, a.Property, a.Html, 0, a.UriList);

    [Fact]
    public async Task Drag_session_with_xi2_grabs_initiating_device_and_completes_drop()
    {
        var atoms = Atoms();
        var io = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, EventTime = 1000, TargetAtPointer = 0x2000 };
        var session = new X11DragSourceSession(io, atoms, SelectionAtoms(atoms));
        var tcs = new TaskCompletionSource<DragDropEffects>();

        session.Start(new DataTransfer { Text = "hello" }, DragDropEffects.Copy | DragDropEffects.Move, tcs);

        Assert.True(session.IsActive);
        Assert.True(session.OwnsSelection);
        Assert.Equal(X11DragGrabKind.Input2, session.ActiveGrab.Kind);
        Assert.Equal(2, session.ActiveGrab.DeviceId);
        Assert.Equal(new[] { 2 }, io.Input2Grabs);
        Assert.Equal(0, io.CoreGrabs);
        Assert.Contains("Enter:8192", io.Messages);
        Assert.Contains($"Pos:8192:0,0:{atoms.ActionCopy}", io.Messages);

        // 指针移动到目标窗口内，目标通过 XdndStatus 接受
        session.OnInput2Motion(2, 120, 240, 1010, KeyModifiers.None);
        Assert.True(session.HandleStatus(0x2000, 1, (long)atoms.ActionCopy));

        // 抬起后立即释放 XI2 抓取并发送 XdndDrop，同时保持选择所有权直到 XdndFinished
        session.OnInput2ButtonReleased(2, 1020);
        Assert.Equal(new[] { 2 }, io.Input2Ungrabs);
        Assert.Equal(0, io.CoreUngrabs);
        Assert.False(session.ActiveGrab.IsActive);
        Assert.True(session.OwnsSelection);
        Assert.Contains("Drop:8192", io.Messages);
        Assert.NotNull(session.NextDeadline);

        // XdndFinished 结束拖动，释放选择所有权且不重复 ungrab
        Assert.True(session.HandleFinished(0x2000, 1, (long)atoms.ActionCopy));
        Assert.Equal(DragDropEffects.Copy, await tcs.Task);
        Assert.False(session.IsActive);
        Assert.False(session.OwnsSelection);
        Assert.Single(io.Input2Ungrabs);
        Assert.Equal(1, io.SelectionReleases);
    }

    [Fact]
    public async Task Drag_session_without_xi2_uses_core_pointer_grab_and_ungrab()
    {
        var atoms = Atoms();
        var io = new FakeDragSourceIO { Input2 = false, EventTime = 500, TargetAtPointer = 0x3000 };
        var session = new X11DragSourceSession(io, atoms, SelectionAtoms(atoms));
        var tcs = new TaskCompletionSource<DragDropEffects>();

        session.Start(new DataTransfer { Text = "core" }, DragDropEffects.Copy, tcs);

        Assert.Equal(1, io.CoreGrabs);
        Assert.Empty(io.Input2Grabs);
        Assert.Equal(X11DragGrabKind.Core, session.ActiveGrab.Kind);

        // 核心拖动期间忽略 XI2 事件
        session.OnInput2Motion(2, 999, 999, 505, KeyModifiers.None);
        session.OnInput2ButtonReleased(2, 506);
        Assert.True(session.IsActive);

        session.OnCoreMotion(50, 60, 510, KeyModifiers.None);
        Assert.True(session.HandleStatus(0x3000, 1, (long)atoms.ActionCopy));
        session.OnCoreButtonReleased(520);
        Assert.Equal(1, io.CoreUngrabs);
        Assert.Empty(io.Input2Ungrabs);

        Assert.True(session.HandleFinished(0x3000, 1, (long)atoms.ActionCopy));
        Assert.Equal(DragDropEffects.Copy, await tcs.Task);
        Assert.Equal(1, io.CoreUngrabs);
    }

    [Fact]
    public void Drag_session_with_xi2_ignores_core_and_other_master_device_events()
    {
        var atoms = Atoms();
        var io = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, TargetAtPointer = 0x2000 };
        var session = new X11DragSourceSession(io, atoms, SelectionAtoms(atoms));
        var tcs = new TaskCompletionSource<DragDropEffects>();

        session.Start(new DataTransfer { Text = "mpx" }, DragDropEffects.Copy, tcs);
        int initialMessages = io.Messages.Count;

        // 传统核心事件与另一个主指针设备 (device 4) 的事件都不能驱动或结束 device 2 的拖动
        session.OnCoreMotion(10, 20, 100, KeyModifiers.None);
        session.OnCoreButtonReleased(101);
        session.OnInput2Motion(4, 30, 40, 102, KeyModifiers.None);
        session.OnInput2ButtonReleased(4, 103);

        Assert.Equal(initialMessages, io.Messages.Count);
        Assert.True(session.IsActive);
        Assert.Empty(io.Input2Ungrabs);

        // 只有发起拖动的 device 2 抬起才结束拖动
        session.OnInput2ButtonReleased(2, 104);
        Assert.False(session.IsActive);
        Assert.Equal(new[] { 2 }, io.Input2Ungrabs);
    }

    [Fact]
    public async Task Drag_session_resolves_xi2_device_fallbacks_and_rejects_missing_device()
    {
        var atoms = Atoms();

        // 1. 没有记录按下设备时回退到 XIGetClientPointer
        var ioClient = new FakeDragSourceIO { Input2 = true, PointerDevice = 0, ClientPointerDevice = 7, DefaultMasterDevice = 2 };
        var sClient = new X11DragSourceSession(ioClient, atoms, SelectionAtoms(atoms));
        sClient.Start(new DataTransfer { Text = "a" }, DragDropEffects.Copy, new TaskCompletionSource<DragDropEffects>());
        Assert.Equal(new[] { 7 }, ioClient.Input2Grabs);
        sClient.Cancel();
        Assert.Equal(new[] { 7 }, ioClient.Input2Ungrabs);

        // 2. ClientPointer 不可用时回退到 DefaultMasterPointerDevice
        var ioDefault = new FakeDragSourceIO { Input2 = true, PointerDevice = 1, ClientPointerDevice = 0, DefaultMasterDevice = 3 };
        var sDefault = new X11DragSourceSession(ioDefault, atoms, SelectionAtoms(atoms));
        sDefault.Start(new DataTransfer { Text = "b" }, DragDropEffects.Copy, new TaskCompletionSource<DragDropEffects>());
        Assert.Equal(new[] { 3 }, ioDefault.Input2Grabs);
        sDefault.Cancel();
        Assert.Equal(new[] { 3 }, ioDefault.Input2Ungrabs);

        // 3. 全部没有有效具体设备 ID 时干净失败，绝不以 0/1 调 XIGrabDevice 或泄漏选择所有权
        var ioNone = new FakeDragSourceIO { Input2 = true, PointerDevice = 1, ClientPointerDevice = 0, DefaultMasterDevice = 0 };
        var sNone = new X11DragSourceSession(ioNone, atoms, SelectionAtoms(atoms));
        var tcs = new TaskCompletionSource<DragDropEffects>();
        sNone.Start(new DataTransfer { Text = "c" }, DragDropEffects.Copy, tcs);
        Assert.True(tcs.Task.IsCompleted);
        Assert.Equal(DragDropEffects.None, await tcs.Task);
        Assert.False(sNone.IsActive);
        Assert.False(sNone.OwnsSelection);
        Assert.Empty(ioNone.Input2Grabs);
        Assert.Equal(0, ioNone.CoreGrabs);
        Assert.Equal(1, ioNone.SelectionReleases);
        Assert.Empty(ioNone.WrittenProperties);
    }

    [Fact]
    public async Task Drag_session_cancel_ungrabs_and_allows_subsequent_drag()
    {
        var atoms = Atoms();
        var io = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, TargetAtPointer = 0x2000 };
        var session = new X11DragSourceSession(io, atoms, SelectionAtoms(atoms));

        // 第一次拖动后按 Escape 取消
        var first = new TaskCompletionSource<DragDropEffects>();
        session.Start(new DataTransfer { Text = "first" }, DragDropEffects.Copy | DragDropEffects.Move, first);
        session.Cancel();

        Assert.Equal(DragDropEffects.None, await first.Task);
        Assert.False(session.IsActive);
        Assert.False(session.OwnsSelection);
        Assert.Equal(new[] { 2 }, io.Input2Ungrabs);
        Assert.Contains("Leave:8192", io.Messages);
        Assert.Equal(1, io.CancelNotifications);

        // 取消后再次发起拖动应干净成功
        var second = new TaskCompletionSource<DragDropEffects>();
        session.Start(new DataTransfer { Text = "second" }, DragDropEffects.Move, second);
        Assert.True(session.IsActive);
        Assert.Equal(new[] { 2, 2 }, io.Input2Grabs);

        Assert.True(session.HandleStatus(0x2000, 1, (long)atoms.ActionMove));
        session.OnInput2ButtonReleased(2, 2000);
        // XdndDrop 已发出后 Escape 不再取消，保护数据选择传输
        session.Cancel();
        Assert.True(session.IsActive);
        Assert.True(session.OwnsSelection);
        Assert.Equal(1, io.CancelNotifications);

        Assert.True(session.HandleFinished(0x2000, 1, (long)atoms.ActionMove));
        Assert.Equal(DragDropEffects.Move, await second.Task);
        Assert.Equal(new[] { 2, 2 }, io.Input2Ungrabs);
    }

    [Fact]
    public async Task Drag_session_cleans_up_state_when_grab_fails_or_start_throws()
    {
        var atoms = Atoms();
        var io = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, GrabInput2Result = false };
        var session = new X11DragSourceSession(io, atoms, SelectionAtoms(atoms));

        var failed = new TaskCompletionSource<DragDropEffects>();
        session.Start(new DataTransfer { Text = "fail" }, DragDropEffects.Copy, failed);
        Assert.Equal(DragDropEffects.None, await failed.Task);
        Assert.False(session.IsActive);
        Assert.False(session.OwnsSelection);
        Assert.Equal(1, io.SelectionReleases);
        Assert.Empty(io.Input2Ungrabs);
        Assert.Empty(io.WrittenProperties);

        // 抓取恢复成功后，若 WriteAtomList 抛出异常，FailStart 应释放抓取与选择所有权
        io.GrabInput2Result = true;
        io.ThrowOnWriteAtomList = true;
        var threw = new TaskCompletionSource<DragDropEffects>();
        Assert.Throws<InvalidOperationException>(() =>
            session.Start(new DataTransfer { Text = "throw" }, DragDropEffects.Copy, threw));
        session.FailStart(threw);
        Assert.Equal(DragDropEffects.None, await threw.Task);
        Assert.False(session.IsActive);
        Assert.False(session.OwnsSelection);
        Assert.Equal(new[] { 2 }, io.Input2Ungrabs);
        Assert.Equal(2, io.SelectionReleases);
    }

    [Fact]
    public async Task Drag_session_dispose_during_window_close_ungrabs_and_completes_without_leaking()
    {
        var atoms = Atoms();

        // 1. 拖动中窗口关闭（悬停在外部目标上）：应释放抓取、发送 XdndLeave、释放选择并结束任务
        var ioExternal = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, Window = 0x1000, TargetAtPointer = 0x2000 };
        var sExternal = new X11DragSourceSession(ioExternal, atoms, SelectionAtoms(atoms));
        var tExternal = new TaskCompletionSource<DragDropEffects>();
        sExternal.Start(new DataTransfer { Text = "ext" }, DragDropEffects.Copy, tExternal);

        ioExternal.Closed = true;
        sExternal.Dispose();

        Assert.Equal(DragDropEffects.None, await tExternal.Task);
        Assert.Equal(new[] { 2 }, ioExternal.Input2Ungrabs);
        Assert.Equal(1, ioExternal.SelectionReleases);
        Assert.Contains("Leave:8192", ioExternal.Messages);
        Assert.Equal(0, ioExternal.CancelNotifications);

        // 销毁后再发起拖动直接返回 None 且不碰 X11
        var afterDispose = new TaskCompletionSource<DragDropEffects>();
        sExternal.Start(new DataTransfer { Text = "after" }, DragDropEffects.Copy, afterDispose);
        Assert.Equal(DragDropEffects.None, await afterDispose.Task);
        Assert.Single(ioExternal.Input2Grabs);

        // 2. 同窗口拖动期间自身窗口关闭：不再向已关闭的自窗口发 XdndLeave
        var ioSelf = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, Window = 0x1000, TargetAtPointer = 0x1000 };
        var sSelf = new X11DragSourceSession(ioSelf, atoms, SelectionAtoms(atoms));
        var tSelf = new TaskCompletionSource<DragDropEffects>();
        sSelf.Start(new DataTransfer { Text = "self" }, DragDropEffects.Copy, tSelf);
        ioSelf.Closed = true;
        sSelf.Dispose();
        Assert.Equal(DragDropEffects.None, await tSelf.Task);
        Assert.DoesNotContain("Leave:4096", ioSelf.Messages);
        Assert.Equal(new[] { 2 }, ioSelf.Input2Ungrabs);

        // 3. 等待 XdndFinished 期间窗口关闭：不重复 ungrab，但释放选择并完成任务
        var ioWait = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, TargetAtPointer = 0x2000 };
        var sWait = new X11DragSourceSession(ioWait, atoms, SelectionAtoms(atoms));
        var tWait = new TaskCompletionSource<DragDropEffects>();
        sWait.Start(new DataTransfer { Text = "wait" }, DragDropEffects.Copy, tWait);
        Assert.True(sWait.HandleStatus(0x2000, 1, (long)atoms.ActionCopy));
        sWait.OnInput2ButtonReleased(2, 100);
        ioWait.Closed = true;
        sWait.Dispose();
        Assert.Equal(DragDropEffects.None, await tWait.Task);
        Assert.Single(ioWait.Input2Ungrabs);
        Assert.Equal(1, ioWait.SelectionReleases);
    }

    [Fact]
    public async Task Drag_session_updates_requested_action_on_modifier_change_and_handles_device_removal()
    {
        var atoms = Atoms();
        var io = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, RootX = 5, RootY = 6, Modifiers = KeyModifiers.Shift, TargetAtPointer = 0x2000 };
        var session = new X11DragSourceSession(io, atoms, SelectionAtoms(atoms));
        var tcs = new TaskCompletionSource<DragDropEffects>();

        session.Start(new DataTransfer { Text = "mods" }, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, tcs);
        Assert.Contains($"Pos:8192:5,6:{atoms.ActionMove}", io.Messages);
        session.OnInput2Motion(2, 10, 20, 100, KeyModifiers.None);
        session.OnModifiersChanged(KeyModifiers.Shift, 101);
        session.OnModifiersChanged(KeyModifiers.Control | KeyModifiers.Shift, 102);

        Assert.Contains($"Pos:8192:10,20:{atoms.ActionMove}", io.Messages);
        Assert.Contains($"Pos:8192:10,20:{atoms.ActionLink}", io.Messages);

        // 其他设备移除不影响 device 2
        session.OnInput2HierarchyChanged(id => id == 2);
        Assert.True(session.IsActive);

        // 正在抓取的 device 2 被移除时自动结束拖动，不再向已移除设备调用 XIUngrabDevice，但仍需通知窗口清理按下状态
        session.OnInput2HierarchyChanged(_ => false);
        Assert.False(session.IsActive);
        Assert.Equal(DragDropEffects.None, await tcs.Task);
        Assert.Empty(io.Input2Ungrabs);
        Assert.Equal(1, io.CancelNotifications);
        Assert.Equal(1, io.SelectionReleases);
    }

    [Fact]
    public async Task Drag_session_times_out_waiting_for_finished()
    {
        var atoms = Atoms();
        var io = new FakeDragSourceIO { Input2 = true, PointerDevice = 2, TargetAtPointer = 0x2000, NowTicks = 1000 };
        var session = new X11DragSourceSession(io, atoms, SelectionAtoms(atoms));
        var tcs = new TaskCompletionSource<DragDropEffects>();

        session.Start(new DataTransfer { Text = "timeout" }, DragDropEffects.Copy, tcs);
        Assert.True(session.HandleStatus(0x2000, 1, (long)atoms.ActionCopy));
        session.OnInput2ButtonReleased(2, 200);

        session.CheckTimeout(1000 + X11DragSourceSession.FinishTimeoutTicks - 1);
        Assert.False(tcs.Task.IsCompleted);

        session.CheckTimeout(1000 + X11DragSourceSession.FinishTimeoutTicks);
        Assert.Equal(DragDropEffects.None, await tcs.Task);
        Assert.Single(io.Input2Ungrabs);
        Assert.Equal(1, io.SelectionReleases);
    }

    sealed class FakeDragSourceIO : X11DragSourceIO
    {
        public ulong Window = 0x1000;
        public bool Closed;
        public bool Input2;
        public int PointerDevice;
        public int DefaultMasterDevice;
        public int ClientPointerDevice;
        public int RootX { get; set; }
        public int RootY { get; set; }
        public ulong EventTime { get; set; }
        public KeyModifiers Modifiers { get; set; }
        public long NowTicks;
        public ulong TargetAtPointer;
        public bool OwnSelectionResult = true;
        public bool GrabCoreResult = true;
        public bool GrabInput2Result = true;
        public bool ThrowOnWriteAtomList;

        public readonly List<int> Input2Grabs = new();
        public readonly List<int> Input2Ungrabs = new();
        public int CoreGrabs;
        public int CoreUngrabs;
        public int SelectionReleases;
        public int CancelNotifications;
        public readonly List<ulong> WrittenProperties = new();
        public readonly List<string> Messages = new();

        public override ulong WindowHandle => Window;
        public override bool IsWindowClosed => Closed;
        public override bool UsesInput2 => Input2;
        public override int Input2PointerDevice => PointerDevice;
        public override int DefaultMasterPointerDevice => DefaultMasterDevice;
        public override int LastRootX => RootX;
        public override int LastRootY => RootY;
        public override ulong LastEventTime => EventTime;
        public override KeyModifiers CurrentModifiers => Modifiers;
        public override long MonotonicTicks() => NowTicks;
        public override bool OwnSelection(X11ClipboardData content, ulong time) => OwnSelectionResult;
        public override void ReleaseSelection() => SelectionReleases++;
        public override bool GrabCorePointer(ulong time) { CoreGrabs++; return GrabCoreResult; }
        public override void UngrabCorePointer() => CoreUngrabs++;
        public override int QueryClientPointerDevice() => ClientPointerDevice;
        public override bool GrabInput2Device(int deviceId, ulong time) { Input2Grabs.Add(deviceId); return GrabInput2Result; }
        public override void UngrabInput2Device(int deviceId) => Input2Ungrabs.Add(deviceId);
        public override void WriteAtomList(ulong property, List<ulong> values)
        {
            if (ThrowOnWriteAtomList) throw new InvalidOperationException("simulated XChangeProperty failure");
            WrittenProperties.Add(property);
        }
        public override ulong FindTarget(int rootX, int rootY) => TargetAtPointer;
        public override void SendEnter(ulong target, ulong time) => Messages.Add($"Enter:{target}");
        public override void SendPosition(ulong target, int rootX, int rootY, ulong time, ulong requestedAction) =>
            Messages.Add($"Pos:{target}:{rootX},{rootY}:{requestedAction}");
        public override void SendLeave(ulong target) => Messages.Add($"Leave:{target}");
        public override void SendDrop(ulong target, ulong time) => Messages.Add($"Drop:{target}");
        public override void OnDragGrabCancelled() => CancelNotifications++;
        public override void Flush() { }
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
