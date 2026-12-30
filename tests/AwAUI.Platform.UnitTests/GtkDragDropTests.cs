using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Linux.Gtk;
using AwAUI.Platform;

namespace AwAUI.Platform.UnitTests;

public class GtkDragDropTests
{
    [Theory]
    [InlineData(true, 0u, DragDropEffects.None)]
    [InlineData(true, GtkDragDropLogic.Gtk4ActionCopy, DragDropEffects.Copy)]
    [InlineData(true, GtkDragDropLogic.Gtk4ActionMove, DragDropEffects.Move)]
    [InlineData(true, GtkDragDropLogic.Gtk4ActionLink, DragDropEffects.Link)]
    [InlineData(true, GtkDragDropLogic.Gtk4ActionCopy | GtkDragDropLogic.Gtk4ActionMove, DragDropEffects.Copy | DragDropEffects.Move)]
    [InlineData(true, GtkDragDropLogic.Gtk4ActionAsk, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)]
    [InlineData(false, 0u, DragDropEffects.None)]
    [InlineData(false, GtkDragDropLogic.Gtk3ActionDefault, DragDropEffects.Copy)]
    [InlineData(false, GtkDragDropLogic.Gtk3ActionCopy, DragDropEffects.Copy)]
    [InlineData(false, GtkDragDropLogic.Gtk3ActionMove, DragDropEffects.Move)]
    [InlineData(false, GtkDragDropLogic.Gtk3ActionLink, DragDropEffects.Link)]
    [InlineData(false, GtkDragDropLogic.Gtk3ActionPrivate, DragDropEffects.None)]
    [InlineData(false, GtkDragDropLogic.Gtk3ActionCopy | GtkDragDropLogic.Gtk3ActionLink, DragDropEffects.Copy | DragDropEffects.Link)]
    [InlineData(false, GtkDragDropLogic.Gtk3ActionAsk, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link)]
    public void Gdk_actions_map_distinctly_between_gtk3_and_gtk4(bool gtk4, uint gdkActions, DragDropEffects expected)
    {
        Assert.Equal(expected, GtkDragDropLogic.FromGdkActions(gtk4, gdkActions));
    }

    [Fact]
    public void Gtk3_allowed_effects_fall_back_to_suggested_action_when_mask_is_empty()
    {
        Assert.Equal(
            DragDropEffects.Move,
            GtkDragDropLogic.ResolveAllowedEffects(gtk4: false, gdkActions: 0, suggestedAction: GtkDragDropLogic.Gtk3ActionMove));
        Assert.Equal(
            DragDropEffects.Copy,
            GtkDragDropLogic.ResolveAllowedEffects(gtk4: false, gdkActions: GtkDragDropLogic.Gtk3ActionCopy, suggestedAction: GtkDragDropLogic.Gtk3ActionMove));
    }

    [Fact]
    public void Effect_filtering_clamps_to_allowed_and_picks_a_single_gdk_action_bit()
    {
        var allowed = DragDropEffects.Move | DragDropEffects.Link;

        Assert.Equal(DragDropEffects.None, GtkDragDropLogic.FilterEffect(DragDropEffects.Copy, allowed));
        Assert.Equal(0u, GtkDragDropLogic.ToSingleGdkAction(gtk4: true, DragDropEffects.Copy, allowed));
        Assert.Equal(0u, GtkDragDropLogic.ToSingleGdkAction(gtk4: false, DragDropEffects.Copy, allowed));

        // 组合效果收敛为单个动作位（满足 GTK4 gdk_drag_action_is_unique）
        uint v4 = GtkDragDropLogic.ToSingleGdkAction(gtk4: true, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, allowed);
        uint v3 = GtkDragDropLogic.ToSingleGdkAction(gtk4: false, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, allowed);
        Assert.Equal(GtkDragDropLogic.Gtk4ActionMove, v4);
        Assert.Equal(GtkDragDropLogic.Gtk3ActionMove, v3);
        Assert.True(GtkDragDropLogic.IsMoveDeleteAction(gtk4: true, DragDropEffects.Move, allowed));
        Assert.True(GtkDragDropLogic.IsMoveDeleteAction(gtk4: false, DragDropEffects.Move, allowed));
        Assert.False(GtkDragDropLogic.IsMoveDeleteAction(gtk4: false, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.Copy | DragDropEffects.Move));
    }

    [Fact]
    public void Format_preview_registers_uri_list_and_text_formats_without_eager_payloads()
    {
        var mimes = new[] { "text/plain", "text/uri-list", "UTF8_STRING", "application/x-custom" };

        Assert.Equal("text/uri-list", GtkDragDropLogic.ChoosePreferredMime(mimes));
        Assert.Equal(new[] { "text/uri-list", "UTF8_STRING", "text/plain" }, GtkDragDropLogic.GetPreferredReadMimes(mimes));

        var preview = GtkDragDropLogic.CreateFormatOnlyTransfer(mimes);
        Assert.False(preview.IsEmpty);
        Assert.Null(preview.Text);
        Assert.Null(preview.Html);
        Assert.Empty(preview.Files);
        Assert.Empty(preview.Folders);
        Assert.Empty(preview.Uris);
        Assert.True(preview.Custom.ContainsKey("text/uri-list"));
        Assert.True(preview.Custom.ContainsKey("text/plain;charset=utf-8"));
        Assert.True(preview.Custom.ContainsKey("text/plain"));
        Assert.True(preview.Custom.ContainsKey("application/x-custom"));
        Assert.Empty(preview.Custom["text/uri-list"]);
    }

    [Fact]
    public void Unsupported_mime_only_drag_is_rejected()
    {
        Assert.Null(GtkDragDropLogic.ChoosePreferredMime(new[] { "application/octet-stream", "image/x-custom" }));
        Assert.Empty(GtkDragDropLogic.GetPreferredReadMimes(new[] { "application/octet-stream" }));
    }

    [Fact]
    public void DecodePayload_classifies_uri_list_into_files_folders_and_remote_uris()
    {
        using var temp = new TempDirectory();
        string filePath = temp.WriteFile("hello world.txt", "abc");
        string folderPath = temp.CreateDir("sub folder");

        string uriList = string.Join("\r\n", new[]
        {
            "# comment should be ignored",
            new Uri(filePath).AbsoluteUri,
            new Uri(folderPath).AbsoluteUri + "/",
            new Uri(folderPath).AbsoluteUri, // duplicate without trailing slash
            "file:///tmp/../etc/passwd",     // unsafe traversal must be dropped
            "https://example.com/docs",
            "javascript:alert(1)",           // disallowed scheme must be dropped
            "file://remotehost/share/a.txt", // remote file URI kept in Uris
            "",
        });

        var data = GtkDragDropLogic.DecodePayload(
            "text/uri-list",
            Encoding.UTF8.GetBytes(uriList),
            static p => new TestStorageFile(p),
            static p => new TestStorageFolder(p));

        Assert.NotNull(data);
        Assert.Single(data!.Files);
        Assert.Equal(filePath, data.Files[0].Path);
        Assert.Single(data.Folders);
        Assert.Equal(folderPath, data.Folders[0].Path);
        Assert.Equal(2, data.Uris.Count);
        Assert.Contains(data.Uris, u => u.AbsoluteUri == "https://example.com/docs");
        Assert.Contains(data.Uris, u => u.AbsoluteUri == "file://remotehost/share/a.txt");
    }

    [Fact]
    public void DecodePayload_supports_injected_directory_classifier_and_text_html_formats()
    {
        var uriBytes = Encoding.UTF8.GetBytes("file:///work/notes.md\r\nfile:///work/project/\r\n");
        var uriData = GtkDragDropLogic.DecodePayload(
            "text/uri-list",
            uriBytes,
            static p => new TestStorageFile(p),
            static p => new TestStorageFolder(p),
            isDirectory: p => p.StartsWith("/work/project", StringComparison.Ordinal));

        Assert.NotNull(uriData);
        Assert.Equal(new[] { "/work/notes.md" }, uriData!.Files.Select(f => f.Path).ToArray());
        Assert.Equal(new[] { "/work/project" }, uriData.Folders.Select(f => f.Path).ToArray());

        var html = GtkDragDropLogic.DecodePayload(
            "text/html",
            Encoding.UTF8.GetBytes("<b>hi</b>"),
            static p => new TestStorageFile(p),
            static p => new TestStorageFolder(p));
        Assert.Equal("<b>hi</b>", html?.Html);

        var latin1 = GtkDragDropLogic.DecodePayload(
            "STRING",
            new byte[] { 0x63, 0x61, 0x66, 0xE9 },
            static p => new TestStorageFile(p),
            static p => new TestStorageFolder(p));
        Assert.Equal("café", latin1?.Text);

        var utf8 = GtkDragDropLogic.DecodePayload(
            "text/plain;charset=utf-8",
            Encoding.UTF8.GetBytes("line1\r\nline2"),
            static p => new TestStorageFile(p),
            static p => new TestStorageFolder(p));
        Assert.Equal("line1\nline2", utf8?.Text);
    }

    [Fact]
    public void Gtk4_session_forwards_enter_motion_drop_and_ignores_leave_while_drop_read_is_pending()
    {
        var session = new GtkDragTargetSession();
        var events = new RecordingDragEvents
        {
            EnterResult = DragDropEffects.None, // enters over non-drop margin first
            OverResult = DragDropEffects.Copy | DragDropEffects.Link,
            DropResult = DragDropEffects.Copy | DragDropEffects.Move,
        };

        var mimes = new[] { "text/uri-list", "text/plain" };
        var enterEffect = session.HandleEnter(events, mimes, new Point(4, 4), DragDropEffects.Copy, KeyModifiers.None);
        Assert.Equal(DragDropEffects.None, enterEffect);
        Assert.True(session.IsEntered);
        Assert.Single(events.Log);
        Assert.Equal("enter", events.Log[0]);
        Assert.True(events.LastEvent!.Data.Custom.ContainsKey("text/uri-list"));

        var overEffect = session.HandleMotion(events, null, new Point(50, 60), DragDropEffects.Copy, KeyModifiers.Control);
        Assert.Equal(DragDropEffects.Copy, overEffect); // Link clamped away by AllowedEffects=Copy
        Assert.Equal(KeyModifiers.Control, events.LastEvent!.Modifiers);

        Assert.True(session.TryBeginDrop(events, new Point(52, 62), DragDropEffects.Copy, KeyModifiers.Control, out var preferred));
        Assert.Equal("text/uri-list", preferred);
        Assert.True(session.IsDropPending);

        // GTK4 drag-leave arriving while async read is pending must NOT prematurely emit OnDragLeave.
        session.HandleLeave(events);
        Assert.DoesNotContain("leave", events.Log);

        var payload = new DataTransfer { Files = [new TestStorageFile("/tmp/demo.png")] };
        var dropEffect = session.CompleteDrop(events, payload, out var allowedUsed);
        Assert.Equal(DragDropEffects.Copy, dropEffect); // Move clamped away by AllowedEffects=Copy
        Assert.Equal(DragDropEffects.Copy, allowedUsed);
        Assert.Equal(new[] { "enter", "over", "drop" }, events.Log);
        Assert.False(session.IsEntered);
        Assert.False(session.IsDropPending);
    }

    [Fact]
    public void Gtk3_deferred_leave_is_cancelled_by_immediate_drop_and_flushes_on_real_leave()
    {
        var session = new GtkDragTargetSession();
        var events = new RecordingDragEvents
        {
            EnterResult = DragDropEffects.Copy,
            OverResult = DragDropEffects.Copy,
            DropResult = DragDropEffects.Copy,
        };

        // GTK3 has no separate drag-enter: first drag-motion emits OnDragEnter.
        Assert.Equal(
            DragDropEffects.Copy,
            session.HandleMotion(events, new[] { "text/uri-list" }, new Point(10, 12), DragDropEffects.Copy | DragDropEffects.Move, KeyModifiers.None));
        Assert.Equal(new[] { "enter" }, events.Log);

        // GTK3 emits drag-leave right before drag-drop.
        int dropLeaveToken = session.ScheduleDeferredLeave();
        Assert.True(dropLeaveToken > 0);
        Assert.True(session.IsLeavePending);
        Assert.Equal(new[] { "enter" }, events.Log);

        // drag-drop arrives synchronously on the same tick and cancels the deferred leave.
        Assert.True(session.TryBeginDrop(events, new Point(10, 12), DragDropEffects.Copy, KeyModifiers.None, out _));
        Assert.False(session.IsLeavePending);

        // When the posted idle callback later runs, it must be a no-op.
        session.FlushDeferredLeave(dropLeaveToken, events);
        Assert.Equal(new[] { "enter" }, events.Log);

        var dropPayload = new DataTransfer { Folders = [new TestStorageFolder("/tmp/docs")] };
        Assert.Equal(DragDropEffects.Copy, session.CompleteDrop(events, dropPayload, out _));
        Assert.Equal(new[] { "enter", "drop" }, events.Log);

        // Second drag: real leave without drop -> deferred leave flushes OnDragLeave cleanly.
        events.Log.Clear();
        session.HandleMotion(events, new[] { "text/uri-list" }, new Point(20, 20), DragDropEffects.Copy, KeyModifiers.None);
        int realLeaveToken = session.ScheduleDeferredLeave();
        session.FlushDeferredLeave(realLeaveToken, events);
        Assert.Equal(new[] { "enter", "leave" }, events.Log);
        Assert.False(session.IsEntered);
    }

    [Fact]
    public void Failed_drop_or_rejected_drop_emits_paired_leave_while_silent_reset_on_destroy_does_not()
    {
        var session = new GtkDragTargetSession();
        var events = new RecordingDragEvents { EnterResult = DragDropEffects.Copy };

        // Async read failure emits OnDragLeave so UI never gets stuck in drag-over state.
        session.HandleEnter(events, new[] { "text/uri-list" }, new Point(10, 10), DragDropEffects.Copy, KeyModifiers.None);
        Assert.True(session.TryBeginDrop(events, new Point(10, 10), DragDropEffects.Copy, KeyModifiers.None, out _));
        session.FailDrop(events);
        Assert.Equal(new[] { "enter", "leave" }, events.Log);

        // Empty / invalid decoded payload also emits OnDragLeave instead of OnDrop.
        events.Log.Clear();
        session.HandleEnter(events, new[] { "text/uri-list" }, new Point(10, 10), DragDropEffects.Copy, KeyModifiers.None);
        Assert.True(session.TryBeginDrop(events, new Point(10, 10), DragDropEffects.Copy, KeyModifiers.None, out _));
        Assert.Equal(DragDropEffects.None, session.CompleteDrop(events, null, out _));
        Assert.Equal(new[] { "enter", "leave" }, events.Log);

        // Window close / destroy calls ResetSilent: invalidates deferred leave tokens and does not dispatch to closed window.
        events.Log.Clear();
        session.HandleEnter(events, new[] { "text/uri-list" }, new Point(10, 10), DragDropEffects.Copy, KeyModifiers.None);
        int token = session.ScheduleDeferredLeave();
        session.ResetSilent();
        session.FlushDeferredLeave(token, events);
        Assert.Equal(new[] { "enter" }, events.Log);
        Assert.False(session.IsEntered);
    }

    sealed class RecordingDragEvents : IWindowDragDropEvents
    {
        public List<string> Log { get; } = new();
        public RawDragEvent? LastEvent { get; private set; }
        public DragDropEffects EnterResult { get; set; } = DragDropEffects.Copy;
        public DragDropEffects OverResult { get; set; } = DragDropEffects.Copy;
        public DragDropEffects DropResult { get; set; } = DragDropEffects.Copy;

        public DragDropEffects OnDragEnter(RawDragEvent e)
        {
            Log.Add("enter");
            LastEvent = e;
            return EnterResult;
        }

        public DragDropEffects OnDragOver(RawDragEvent e)
        {
            Log.Add("over");
            LastEvent = e;
            return OverResult;
        }

        public void OnDragLeave() => Log.Add("leave");

        public DragDropEffects OnDrop(RawDragEvent e)
        {
            Log.Add("drop");
            LastEvent = e;
            return DropResult;
        }
    }

    sealed class TestStorageFile : StorageFile
    {
        public TestStorageFile(string path) => Path = path;
        public override string Name => System.IO.Path.GetFileName(Path);
        public override string Path { get; }
        public override Task<Stream> OpenReadAsync() => throw new NotSupportedException();
        public override Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
    }

    sealed class TestStorageFolder : StorageFolder
    {
        public TestStorageFolder(string path)
        {
            Path = path;
            Name = System.IO.Path.GetFileName(StorageTransferPaths.TrimTrailingDirectorySeparators(path));
        }

        public override string Name { get; }
        public override string Path { get; }
    }

    sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "awaui-gtk-dnd-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string CreateDir(string relative)
        {
            string full = Path.Combine(Root, relative);
            Directory.CreateDirectory(full);
            return full;
        }

        public string WriteFile(string relative, string content)
        {
            string full = Path.Combine(Root, relative);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch
            {
            }
        }
    }
}
