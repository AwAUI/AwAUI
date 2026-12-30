using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.UnitTests.Integration;

public class FileUploadTests
{
    const string DefaultCss = """
        #zone, #upload, #outer, #inner {
            position: absolute;
            left: 0;
            top: 0;
            width: 300px;
            height: 160px;
            display: block;
        }
        #child-a {
            position: absolute;
            left: 10px;
            top: 10px;
            width: 100px;
            height: 60px;
            display: block;
        }
        #child-b {
            position: absolute;
            left: 140px;
            top: 10px;
            width: 100px;
            height: 60px;
            display: block;
        }
        #outside {
            position: absolute;
            left: 320px;
            top: 0;
            width: 100px;
            height: 160px;
            display: block;
        }
        #inner {
            left: 20px;
            top: 20px;
            width: 120px;
            height: 80px;
        }
        """;

    static TestFile MakeFile(string name, long size = 16, string? contentType = null) =>
        new(name, size, contentType);

    static RawDragEvent Drag(DataTransfer data, Point position, DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move) =>
        new(data, position, allowed, KeyModifiers.None);

    static Element ById(UIHost host, string id) => FindAll(host.Root.RootElement, e => e.Id == id).Single();

    static List<Element> FindAll(Element root, Func<Element, bool> predicate)
    {
        var result = new List<Element>();
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (predicate(current)) result.Add(current);
            for (int i = current.Children.Count - 1; i >= 0; i--)
                stack.Push(current.Children[i]);
        }
        return result;
    }

    static bool HasClass(Element element, string className) =>
        element.HasClass(className);

    // ------------------------------------------------------------ DropZone: children, drag-over, drop, nested

    [Fact]
    public void DropZone_renders_children_updates_drag_over_state_and_delivers_dropped_files()
    {
        IReadOnlyList<StorageFile>? dropped = null;
        using var harness = new FileTestHost(new Div
        {
            Children =
            [
                new DropZone
                {
                    Id = "zone",
                    Multiple = true,
                    OnFilesDropped = files => dropped = files,
                    Children =
                    [
                        new Div { Id = "child-a", Children = [new UIText("Drop here")] },
                        new Div { Id = "child-b", Children = [new UIText("Second child")] },
                    ],
                },
                new Div { Id = "outside" },
            ],
        });

        var zone = ById(harness.Host, "zone");
        Assert.True(HasClass(zone, "aw-drop-zone"));
        Assert.Equal(Role.Region, zone.Role);
        Assert.Equal("Drop files here", zone.AriaLabel);
        Assert.Equal("copy", zone.GetAttribute("aria-dropeffect"));
        Assert.Equal("idle", zone.GetAttribute("data-state"));
        Assert.Contains("Drop here", zone.TextContent());

        var payload = new DataTransfer { Files = [MakeFile("a.png"), MakeFile("b.jpg")] };
        var drag = harness.Drag;

        // Enter child A -> active drag-over state
        Assert.Equal(DragDropEffects.Copy, drag.OnDragEnter(Drag(payload, new Point(40, 30))));
        harness.Frame();
        Assert.True(HasClass(zone, "aw-drop-zone-over"));
        Assert.Equal("true", zone.GetAttribute("data-drag-over"));
        Assert.Equal("drag-over", zone.GetAttribute("data-state"));

        // Move across to child B inside the same DropZone -> remains drag-over
        Assert.Equal(DragDropEffects.Copy, drag.OnDragOver(Drag(payload, new Point(180, 30))));
        harness.Frame();
        Assert.True(HasClass(zone, "aw-drop-zone-over"));
        Assert.Equal("drag-over", zone.GetAttribute("data-state"));

        // Move outside -> drag-over cleared
        Assert.Equal(DragDropEffects.None, drag.OnDragOver(Drag(payload, new Point(350, 30))));
        harness.Frame();
        Assert.False(HasClass(zone, "aw-drop-zone-over"));
        Assert.Null(zone.GetAttribute("data-drag-over"));
        Assert.Equal("idle", zone.GetAttribute("data-state"));

        // Importing files must not ask a drag source to delete them (Move-only is rejected across enter/over/drop).
        Assert.Equal(DragDropEffects.None, drag.OnDragEnter(Drag(payload, new Point(40, 30), DragDropEffects.Move)));
        Assert.Equal(DragDropEffects.None, drag.OnDragOver(Drag(payload, new Point(40, 30), DragDropEffects.Move)));
        harness.Frame();
        Assert.False(HasClass(zone, "aw-drop-zone-over"));
        Assert.Equal(DragDropEffects.None, drag.OnDrop(Drag(payload, new Point(40, 30), DragDropEffects.Move)));
        Assert.Null(dropped);
        Assert.Equal(DragDropEffects.Copy, drag.OnDragEnter(Drag(payload, new Point(40, 30))));
        Assert.Equal(DragDropEffects.Copy, drag.OnDrop(Drag(payload, new Point(40, 30))));
        harness.Frame();

        Assert.False(HasClass(zone, "aw-drop-zone-over"));
        Assert.Equal("idle", zone.GetAttribute("data-state"));
        Assert.NotNull(dropped);
        Assert.Equal(["a.png", "b.jpg"], dropped.Select(f => f.Name).ToArray());
    }

    [Fact]
    public void Nested_DropZone_handles_drop_without_double_delivering_to_outer()
    {
        int outerCalls = 0;
        int innerCalls = 0;
        using var harness = new FileTestHost(new DropZone
        {
            Id = "outer",
            OnFilesDropped = _ => outerCalls++,
            Children =
            [
                new DropZone
                {
                    Id = "inner",
                    OnFilesDropped = _ => innerCalls++,
                },
            ],
        });

        var payload = new DataTransfer { Files = [MakeFile("nested.txt")] };
        var pos = new Point(50, 50);
        Assert.Equal(DragDropEffects.Copy, harness.Drag.OnDragEnter(Drag(payload, pos)));
        Assert.Equal(DragDropEffects.Copy, harness.Drag.OnDrop(Drag(payload, pos)));
        harness.Frame();

        Assert.Equal(1, innerCalls);
        Assert.Equal(0, outerCalls);
    }

    // ------------------------------------------------------------ Cross-platform drag previews & plain text rejection

    [Fact]
    public void Drag_preview_accepts_Browser_X11_Wayland_and_Android_previews_and_rejects_plain_text()
    {
        int droppedCount = 0;
        using var harness = new FileTestHost(new DropZone
        {
            Id = "zone",
            OnFilesDropped = _ => droppedCount++,
        });
        var zone = ById(harness.Host, "zone");
        var pos = new Point(50, 50);
        var drag = harness.Drag;

        // Browser format-only file preview (Files + text/plain) -> accepted
        var browserFiles = new DataTransfer();
        browserFiles.Custom["Files"] = Array.Empty<byte>();
        browserFiles.Custom["text/plain"] = Array.Empty<byte>();
        Assert.Equal(DragDropEffects.Copy, drag.OnDragEnter(Drag(browserFiles, pos)));
        harness.Frame();
        Assert.True(HasClass(zone, "aw-drop-zone-over"));
        drag.OnDragLeave();
        harness.Frame();
        Assert.False(HasClass(zone, "aw-drop-zone-over"));

        // Browser format-only plain text preview -> rejected
        var browserText = new DataTransfer();
        browserText.Custom["text/plain"] = Array.Empty<byte>();
        browserText.Custom["text/html"] = Array.Empty<byte>();
        Assert.Equal(DragDropEffects.None, drag.OnDragEnter(Drag(browserText, pos)));
        Assert.Equal(DragDropEffects.None, drag.OnDragOver(Drag(browserText, pos)));
        harness.Frame();
        Assert.False(HasClass(zone, "aw-drop-zone-over"));
        drag.OnDragLeave();

        // X11 format-only file preview (text/uri-list) -> accepted
        var x11Files = new DataTransfer();
        x11Files.Custom["text/uri-list"] = Array.Empty<byte>();
        x11Files.Custom["text/plain"] = Array.Empty<byte>();
        Assert.Equal(DragDropEffects.Copy, drag.OnDragEnter(Drag(x11Files, pos)));
        harness.Frame();
        Assert.True(HasClass(zone, "aw-drop-zone-over"));
        drag.OnDragLeave();
        harness.Frame();

        // X11 format-only plain text preview -> rejected
        var x11Text = new DataTransfer();
        x11Text.Custom["text/plain;charset=utf-8"] = Array.Empty<byte>();
        Assert.Equal(DragDropEffects.None, drag.OnDragEnter(Drag(x11Text, pos)));
        harness.Frame();
        Assert.False(HasClass(zone, "aw-drop-zone-over"));
        drag.OnDragLeave();

        // Wayland format-only file preview (placeholder file:/// URI + empty text) -> accepted
        var waylandFiles = new DataTransfer
        {
            Uris = [new Uri("file:///")],
            Text = string.Empty,
        };
        Assert.Equal(DragDropEffects.Copy, drag.OnDragEnter(Drag(waylandFiles, pos)));
        harness.Frame();
        Assert.True(HasClass(zone, "aw-drop-zone-over"));
        drag.OnDragLeave();
        harness.Frame();

        // Wayland format-only plain text preview (empty Text, no file URI) -> rejected
        var waylandText = new DataTransfer { Text = string.Empty };
        Assert.Equal(DragDropEffects.None, drag.OnDragEnter(Drag(waylandText, pos)));
        harness.Frame();
        Assert.False(HasClass(zone, "aw-drop-zone-over"));
        drag.OnDragLeave();

        // Desktop concrete plain text, HTML, and web URL -> rejected
        Assert.Equal(DragDropEffects.None, drag.OnDragEnter(Drag(new DataTransfer { Text = "hello" }, pos)));
        drag.OnDragLeave();
        Assert.Equal(DragDropEffects.None, drag.OnDragEnter(Drag(new DataTransfer { Html = "<p>hello</p>" }, pos)));
        drag.OnDragLeave();
        Assert.Equal(DragDropEffects.None, drag.OnDragEnter(Drag(new DataTransfer { Uris = [new Uri("https://example.com")] }, pos)));
        drag.OnDragLeave();

        // Android / iOS empty DataTransfer preview -> accepted on enter/over,
        // but dropping plain text is rejected on drop without firing OnFilesDropped.
        var androidPreview = new DataTransfer();
        Assert.True(androidPreview.IsEmpty);
        Assert.Equal(DragDropEffects.Copy, drag.OnDragEnter(Drag(androidPreview, pos)));
        Assert.Equal(DragDropEffects.Copy, drag.OnDragOver(Drag(androidPreview, pos)));
        harness.Frame();
        Assert.True(HasClass(zone, "aw-drop-zone-over"));

        var textDrop = new DataTransfer { Text = "just text" };
        Assert.Equal(DragDropEffects.None, drag.OnDrop(Drag(textDrop, pos)));
        harness.Frame();
        Assert.False(HasClass(zone, "aw-drop-zone-over"));
        Assert.Equal(0, droppedCount);

        // Android preview followed by real file drop -> accepted!
        Assert.Equal(DragDropEffects.Copy, drag.OnDragEnter(Drag(androidPreview, pos)));
        Assert.Equal(DragDropEffects.Copy, drag.OnDrop(Drag(new DataTransfer { Files = [MakeFile("photo.png")] }, pos)));
        harness.Frame();
        Assert.Equal(1, droppedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Declarative_drag_delivers_a_virtual_file_once_and_clears_preview(bool useUpload)
    {
        var file = new VirtualStorageFile("sample.svg",
            () => Task.FromResult<Stream>(new MemoryStream([1, 2, 3])), 3, "image/svg+xml");
        var accepted = new List<StorageFile>();
        var effects = new List<DragDropEffects>();
        var h = new UIHarness(() => new Div
        {
            Children =
            [
                new Div
                {
                    Id = "outside", Draggable = true,
                    OnDragStart = e => { e.AllowedEffects = DragDropEffects.Copy; e.Data.Files = [file]; },
                    OnDragEnd = e => effects.Add(e.Effect),
                },
                useUpload
                    ? new FileUpload { Id = "upload", Accept = "image/*", OnFilesChanged = accepted.AddRange }
                    : new DropZone { Id = "zone", Accept = "image/*", OnFilesDropped = accepted.AddRange },
            ],
        }, DefaultCss);
        var target = h.ById(useUpload ? "upload" : "zone");
        var position = target.GetBoundingClientRect().Center;
        h.PointerDown(h.Box("outside").Center);
        h.PointerMove(position);
        Assert.Equal("true", target.GetAttribute("data-drag-over"));
        Assert.Empty(accepted);
        h.PointerUp(position);
        Assert.Same(file, Assert.Single(accepted));
        Assert.Equal(DragDropEffects.Copy, Assert.Single(effects));
        Assert.Null(target.GetAttribute("data-drag-over"));
        Assert.False(h.Root.Input.HasActivePointers);
    }

    sealed class Folder(params StorageFile[] files) : StorageFolder
    {
        public override string Name => "photos";
        public override string Path => string.Empty;
        public override Task<IReadOnlyList<StorageFile>> GetFilesAsync() => Task.FromResult<IReadOnlyList<StorageFile>>(files);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Folder_drops_are_opt_in_and_use_the_same_validation(bool allow)
    {
        var accepted = new List<StorageFile>();
        var rejected = new List<FileRejection>();
        using var harness = new FileTestHost(new DropZone
        {
            Id = "zone", AllowFolders = allow, Multiple = true, Accept = ".png",
            OnFilesDropped = accepted.AddRange, OnFilesRejected = rejected.AddRange,
        });
        Assert.Equal(allow ? "Drop files or folders here" : "Drop files here", ById(harness.Host, "zone").AriaLabel);
        var data = new DataTransfer { Folders = [new Folder(MakeFile("photo.png"), MakeFile("note.txt"))] };
        var drag = Drag(data, new Point(40, 40));
        var effect = allow ? DragDropEffects.Copy : DragDropEffects.None;
        Assert.Equal(effect, harness.Drag.OnDragEnter(drag));
        Assert.Equal(effect, harness.Drag.OnDrop(drag));
        harness.Frame();
        if (allow)
        {
            Assert.Equal("photo.png", Assert.Single(accepted).Name);
            Assert.Equal("note.txt", Assert.Single(rejected).File.Name);
        }
        else
        {
            Assert.Empty(accepted);
            Assert.Empty(rejected);
        }
    }

    // ------------------------------------------------------------ Shared FileSelectionRules validation

    [Fact]
    public void DropZone_validates_Accept_Multiple_MaxFiles_and_MaxFileSize_via_FileSelectionRules()
    {
        IReadOnlyList<StorageFile>? accepted = null;
        IReadOnlyList<FileRejection>? rejected = null;

        using var harness = new FileTestHost(new DropZone
        {
            Id = "zone",
            Accept = ".png,image/jpeg",
            Multiple = true,
            MaxFiles = 2,
            MaxFileSize = 100,
            OnFilesDropped = f => accepted = f,
            OnFilesRejected = r => rejected = r,
        });

        var batch = new DataTransfer
        {
            Files =
            [
                MakeFile("ok1.png", size: 50),
                MakeFile("bad.txt", size: 10),
                MakeFile("huge.jpg", size: 200),
                MakeFile("ok2.jpeg", size: 100),
                MakeFile("extra.png", size: 20),
            ],
        };

        Assert.Equal(DragDropEffects.Copy, harness.Drag.OnDrop(Drag(batch, new Point(50, 50))));
        harness.Frame();

        Assert.NotNull(accepted);
        Assert.Equal(["ok1.png", "ok2.jpeg"], accepted.Select(f => f.Name).ToArray());

        Assert.NotNull(rejected);
        Assert.Equal(3, rejected.Count);
        Assert.Equal(("bad.txt", FileRejectionReason.InvalidType), (rejected[0].File.Name, rejected[0].Reason));
        Assert.Equal(("huge.jpg", FileRejectionReason.TooLarge), (rejected[1].File.Name, rejected[1].Reason));
        Assert.Equal(("extra.png", FileRejectionReason.TooManyFiles), (rejected[2].File.Name, rejected[2].Reason));
    }

    // ------------------------------------------------------------ FileUpload: click / Enter / Space picker + default display

    [Fact]
    public void FileUpload_opens_picker_on_click_Enter_and_Space_passes_rules_options_and_displays_filenames()
    {
        var storage = new FakeStorageProvider
        {
            NextResult = PickerResult<IReadOnlyList<StorageFile>>.Ok([MakeFile("report.pdf", 40), MakeFile("notes.pdf", 20)]),
        };
        var changes = new List<IReadOnlyList<StorageFile>>();

        using var harness = new FileTestHost(new FileUpload
        {
            Id = "upload",
            Accept = ".pdf",
            Multiple = true,
            MaxFiles = 3,
            MaxFileSize = 1024,
            OnFilesChanged = changes.Add,
        }, storage: storage);

        var upload = ById(harness.Host, "upload");
        Assert.True(HasClass(upload, "aw-file-upload"));
        Assert.Equal(Role.Button, upload.Role);
        Assert.Equal(0, upload.TabIndex);
        Assert.Equal("Upload files", upload.AriaLabel);
        Assert.Equal("idle", upload.GetAttribute("data-state"));

        // 1. Click opens picker
        harness.Click(upload);
        var firstCall = Assert.Single(storage.Calls);
        Assert.True(firstCall.AllowMultiple);
        Assert.Single(firstCall.FileTypes);
        Assert.Contains("*.pdf", firstCall.FileTypes[0].Patterns);

        Assert.Single(changes);
        Assert.Equal(["report.pdf", "notes.pdf"], changes[0].Select(f => f.Name).ToArray());
        Assert.True(HasClass(upload, "aw-file-upload-has-files"));
        Assert.Equal("true", upload.GetAttribute("data-has-files"));
        Assert.Equal("has-files", upload.GetAttribute("data-state"));
        Assert.Contains("report.pdf", upload.TextContent());
        Assert.Contains("notes.pdf", upload.TextContent());

        // 2. Enter opens picker when focused
        storage.NextResult = PickerResult<IReadOnlyList<StorageFile>>.Ok([MakeFile("enter.pdf", 12)]);
        harness.Host.Root.FocusManager.Focus(upload);
        harness.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(2, storage.Calls.Count);
        Assert.Equal(2, changes.Count);
        Assert.Contains("enter.pdf", upload.TextContent());
        Assert.DoesNotContain("report.pdf", upload.TextContent());

        // 3. Space opens picker when focused
        storage.NextResult = PickerResult<IReadOnlyList<StorageFile>>.Ok([MakeFile("space.pdf", 12)]);
        harness.Key(PhysicalKey.Space, " ");
        Assert.Equal(3, storage.Calls.Count);
        Assert.Equal(3, changes.Count);
        Assert.Contains("space.pdf", upload.TextContent());
    }

    [Fact]
    public void FileUpload_picker_cancelled_or_unsupported_keeps_existing_selection_and_prevents_reentrant_open()
    {
        var pending = new TaskCompletionSource<PickerResult<IReadOnlyList<StorageFile>>>();
        var storage = new FakeStorageProvider
        {
            Handler = (_, _) => pending.Task,
        };
        int changeCount = 0;
        int errorCount = 0;

        using var harness = new FileTestHost(new FileUpload
        {
            Id = "upload",
            OnFilesChanged = _ => changeCount++,
            OnError = _ => errorCount++,
        }, storage: storage);

        var upload = ById(harness.Host, "upload");
        harness.Click(upload);
        Assert.Single(storage.Calls);
        Assert.True(HasClass(upload, "aw-file-upload-busy"));
        Assert.Equal("true", upload.GetAttribute("aria-busy"));
        Assert.Equal("busy", upload.GetAttribute("data-state"));

        // Second click while picker is open is ignored
        harness.Click(upload);
        Assert.Single(storage.Calls);

        // Cancelled -> clears busy, no error, no callback
        pending.SetResult(PickerResult<IReadOnlyList<StorageFile>>.Cancelled());
        harness.Frame();
        Assert.False(HasClass(upload, "aw-file-upload-busy"));
        Assert.Null(upload.GetAttribute("aria-busy"));
        Assert.Equal("idle", upload.GetAttribute("data-state"));
        Assert.Equal(0, changeCount);
        Assert.Equal(0, errorCount);

        // Unsupported -> clears busy, no error, no callback
        storage.Handler = null;
        storage.NextResult = PickerResult<IReadOnlyList<StorageFile>>.Unsupported();
        harness.Click(upload);
        Assert.Equal(2, storage.Calls.Count);
        Assert.Equal(0, changeCount);
        Assert.Equal(0, errorCount);
    }

    // ------------------------------------------------------------ FileUpload: drop & paste share validation

    [Fact]
    public void FileUpload_shares_validation_across_drop_and_paste_and_honors_AllowDrop_and_AllowPaste()
    {
        IReadOnlyList<StorageFile>? lastChanged = null;
        IReadOnlyList<FileRejection>? lastRejected = null;

        using var harness = new FileTestHost(new FileUpload
        {
            Id = "upload",
            Accept = ".png",
            Multiple = false,
            MaxFileSize = 50,
            OnFilesChanged = f => lastChanged = f,
            OnFilesRejected = r => lastRejected = r,
        });

        var upload = ById(harness.Host, "upload");

        // 1. Drop onto FileUpload (AllowDrop defaults to true)
        var dropBatch = new DataTransfer { Files = [MakeFile("dropped.png", 30), MakeFile("second.png", 10)] };
        Assert.Equal(DragDropEffects.Copy, harness.Drag.OnDrop(Drag(dropBatch, new Point(50, 50))));
        harness.Frame();

        Assert.NotNull(lastChanged);
        Assert.Equal(["dropped.png"], lastChanged.Select(f => f.Name).ToArray());
        Assert.NotNull(lastRejected);
        Assert.Equal(FileRejectionReason.TooManyFiles, Assert.Single(lastRejected).Reason);
        Assert.Contains("dropped.png", upload.TextContent());

        // 2. Native paste onto focused FileUpload (AllowPaste defaults to true) -> calls PreventDefault and validates
        lastChanged = null;
        lastRejected = null;
        harness.Host.Root.FocusManager.Focus(upload);
        bool handled = harness.ClipboardEvents.OnPaste(null, [MakeFile("wrong.txt", 10), MakeFile("pasted.png", 40)]);
        harness.Frame();

        Assert.True(handled);
        Assert.NotNull(lastChanged);
        Assert.Equal(["pasted.png"], lastChanged.Select(f => f.Name).ToArray());
        Assert.NotNull(lastRejected);
        Assert.Equal(FileRejectionReason.InvalidType, Assert.Single(lastRejected).Reason);
        Assert.Contains("pasted.png", upload.TextContent());

        // 3. Paste with all rejected keeps previous selected files intact
        lastChanged = null;
        lastRejected = null;
        Assert.True(harness.ClipboardEvents.OnPaste(null, [MakeFile("too-big.png", 500)]));
        harness.Frame();
        Assert.Null(lastChanged);
        Assert.Equal(FileRejectionReason.TooLarge, Assert.Single(lastRejected!).Reason);
        Assert.Contains("pasted.png", upload.TextContent());

        // 4. Paste with only plain text (no files) does not clear previous files or invoke callbacks
        lastChanged = null;
        lastRejected = null;
        Assert.True(harness.ClipboardEvents.OnPaste("plain text", Array.Empty<StorageFile>()));
        harness.Frame();
        Assert.Null(lastChanged);
        Assert.Null(lastRejected);
        Assert.Contains("pasted.png", upload.TextContent());
    }

    [Fact]
    public void FileUpload_keyboard_paste_reads_files_from_platform_clipboard()
    {
        var clipboard = new FakeClipboard { Files = [MakeFile("from-clipboard.png", 25)] };
        IReadOnlyList<StorageFile>? changed = null;

        using var harness = new FileTestHost(new FileUpload
        {
            Id = "upload",
            Accept = ".png",
            OnFilesChanged = f => changed = f,
        }, clipboard: clipboard);

        var upload = ById(harness.Host, "upload");
        harness.Host.Root.FocusManager.Focus(upload);

        var primaryMod = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        harness.Key(PhysicalKey.KeyV, "v", primaryMod);

        Assert.Equal(1, clipboard.GetFilesCalls);
        Assert.NotNull(changed);
        Assert.Equal(["from-clipboard.png"], changed.Select(f => f.Name).ToArray());
        Assert.Contains("from-clipboard.png", upload.TextContent());
    }

    [Fact]
    public void FileUpload_AllowDrop_false_and_AllowPaste_false_disable_those_channels()
    {
        int calls = 0;
        using var harness = new FileTestHost(new FileUpload
        {
            Id = "upload",
            AllowDrop = false,
            AllowPaste = false,
            OnFilesChanged = _ => calls++,
        });

        var upload = ById(harness.Host, "upload");
        Assert.Equal("none", upload.GetAttribute("aria-dropeffect"));

        var payload = new DataTransfer { Files = [MakeFile("a.png")] };
        Assert.Equal(DragDropEffects.None, harness.Drag.OnDragEnter(Drag(payload, new Point(50, 50))));
        Assert.Equal(DragDropEffects.None, harness.Drag.OnDrop(Drag(payload, new Point(50, 50))));

        harness.Host.Root.FocusManager.Focus(upload);
        Assert.False(harness.ClipboardEvents.OnPaste(null, [MakeFile("b.png")]));
        harness.Frame();

        Assert.Equal(0, calls);
    }

    // ------------------------------------------------------------ Disabled state

    [Fact]
    public void Disabled_DropZone_and_FileUpload_block_all_inputs_and_expose_disabled_accessibility()
    {
        var storage = new FakeStorageProvider
        {
            NextResult = PickerResult<IReadOnlyList<StorageFile>>.Ok([MakeFile("a.png")]),
        };
        int zoneDrops = 0;
        int uploadChanges = 0;

        using var harness = new FileTestHost(new Div
        {
            Children =
            [
                new DropZone
                {
                    Id = "zone",
                    IsDisabled = true,
                    OnFilesDropped = _ => zoneDrops++,
                },
                new FileUpload
                {
                    Id = "upload",
                    IsDisabled = true,
                    OnFilesChanged = _ => uploadChanges++,
                },
            ],
        }, storage: storage, css: """
            #zone { position: absolute; left: 0; top: 0; width: 150px; height: 150px; display: block; }
            #upload { position: absolute; left: 160px; top: 0; width: 150px; height: 150px; display: block; }
            """);

        var zone = ById(harness.Host, "zone");
        var upload = ById(harness.Host, "upload");

        Assert.True(HasClass(zone, "aw-drop-zone-disabled"));
        Assert.Equal("true", zone.GetAttribute("data-disabled"));
        Assert.Equal("true", zone.GetAttribute("aria-disabled"));
        Assert.Equal("disabled", zone.GetAttribute("data-state"));
        Assert.Equal("none", zone.GetAttribute("aria-dropeffect"));

        Assert.True(HasClass(upload, "aw-file-upload-disabled"));
        Assert.Equal("true", upload.GetAttribute("data-disabled"));
        Assert.Equal("true", upload.GetAttribute("aria-disabled"));
        Assert.Equal("disabled", upload.GetAttribute("data-state"));
        Assert.Null(upload.TabIndex);

        var payload = new DataTransfer { Files = [MakeFile("a.png")] };
        Assert.Equal(DragDropEffects.None, harness.Drag.OnDragEnter(Drag(payload, new Point(50, 50))));
        Assert.Equal(DragDropEffects.None, harness.Drag.OnDrop(Drag(payload, new Point(50, 50))));
        Assert.Equal(DragDropEffects.None, harness.Drag.OnDrop(Drag(payload, new Point(200, 50))));

        harness.Click(upload);
        Assert.Empty(storage.Calls);
        Assert.Equal(0, zoneDrops);
        Assert.Equal(0, uploadChanges);
    }

    // ------------------------------------------------------------ Unmount & async error handling

    [Fact]
    public void Unmount_cancels_in_flight_validation_and_picker_and_ignores_late_completions()
    {
        var show = new State<bool>(true);
        var pickerTcs = new TaskCompletionSource<PickerResult<IReadOnlyList<StorageFile>>>();
        CancellationToken observedToken = default;
        var storage = new FakeStorageProvider
        {
            Handler = (_, ct) =>
            {
                observedToken = ct;
                return pickerTcs.Task;
            },
        };

        int changes = 0;
        int rejections = 0;
        int errors = 0;

        using var harness = new FileTestHost(new Host
        {
            Render = () => show.Value
                ? new FileUpload
                {
                    Id = "upload",
                    OnFilesChanged = _ => changes++,
                    OnFilesRejected = _ => rejections++,
                    OnError = _ => errors++,
                }
                : new Div { Id = "empty" },
        }, storage: storage);

        harness.Click(ById(harness.Host, "upload"));
        Assert.Single(storage.Calls);
        Assert.False(observedToken.IsCancellationRequested);

        // Unmount while picker is still pending -> cancels token
        show.Value = false;
        harness.Frame();
        Assert.True(observedToken.IsCancellationRequested);

        // Late completion after unmount must NOT invoke callbacks or throw
        pickerTcs.SetResult(PickerResult<IReadOnlyList<StorageFile>>.Ok([MakeFile("late.png")]));
        harness.Frame();

        Assert.Equal(0, changes);
        Assert.Equal(0, rejections);
        Assert.Equal(0, errors);
    }

    [Fact]
    public void Unmount_during_async_size_validation_ignores_late_DropZone_completion()
    {
        var show = new State<bool>(true);
        var sizeTcs = new TaskCompletionSource<long>();
        int drops = 0;
        int errors = 0;

        using var harness = new FileTestHost(new Host
        {
            Render = () => show.Value
                ? new DropZone
                {
                    Id = "zone",
                    MaxFileSize = 100,
                    OnFilesDropped = _ => drops++,
                    OnError = _ => errors++,
                }
                : new Div { Id = "empty" },
        });

        var slowFile = new DeferredSizeFile("slow.bin", sizeTcs.Task);
        Assert.Equal(DragDropEffects.Copy, harness.Drag.OnDrop(Drag(new DataTransfer { Files = [slowFile] }, new Point(50, 50))));
        harness.Frame();

        var zone = ById(harness.Host, "zone");
        Assert.True(HasClass(zone, "aw-drop-zone-busy"));
        Assert.Equal("true", zone.GetAttribute("aria-busy"));

        // Unmount before GetSizeAsync finishes
        show.Value = false;
        harness.Frame();

        sizeTcs.SetResult(50);
        harness.Frame();

        Assert.Equal(0, drops);
        Assert.Equal(0, errors);
    }

    [Fact]
    public void Async_errors_from_picker_and_paste_set_error_state_notify_OnError_and_clear_on_retry()
    {
        var storage = new FakeStorageProvider
        {
            NextResult = PickerResult<IReadOnlyList<StorageFile>>.Failed(new IOException("picker crashed")),
        };
        var clipboard = new FakeClipboard
        {
            Error = new InvalidOperationException("clipboard locked"),
        };
        var errors = new List<Exception>();

        using var harness = new FileTestHost(new FileUpload
        {
            Id = "upload",
            OnError = errors.Add,
        }, storage: storage, clipboard: clipboard);

        var upload = ById(harness.Host, "upload");

        // 1. Picker failure
        harness.Click(upload);
        var first = Assert.Single(errors);
        Assert.IsType<IOException>(first);
        Assert.True(HasClass(upload, "aw-file-upload-error"));
        Assert.Equal("true", upload.GetAttribute("data-error"));
        Assert.False(HasClass(upload, "aw-file-upload-busy"));

        // 2. Paste failure
        harness.Host.Root.FocusManager.Focus(upload);
        var primaryMod = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        harness.Key(PhysicalKey.KeyV, "v", primaryMod);
        Assert.Equal(2, errors.Count);
        Assert.IsType<InvalidOperationException>(errors[1]);
        Assert.True(HasClass(upload, "aw-file-upload-error"));

        // 3. Subsequent successful pick clears error state
        storage.NextResult = PickerResult<IReadOnlyList<StorageFile>>.Ok([MakeFile("recovered.txt", 10)]);
        harness.Click(upload);
        Assert.False(HasClass(upload, "aw-file-upload-error"));
        Assert.Null(upload.GetAttribute("data-error"));
        Assert.Contains("recovered.txt", upload.TextContent());
    }

    [Fact]
    public void Async_error_without_OnError_reports_diagnostic_instead_of_throwing_unobserved()
    {
        var storage = new FakeStorageProvider
        {
            Handler = (_, _) => Task.FromException<PickerResult<IReadOnlyList<StorageFile>>>(new InvalidOperationException("boom")),
        };
        var diagnostics = new List<UIDiagnostic>();

        using var harness = new FileTestHost(new FileUpload { Id = "upload" }, storage: storage);
        harness.Host.Root.Diagnostic += diagnostics.Add;

        harness.Click(ById(harness.Host, "upload"));

        var diag = Assert.Single(diagnostics, d => d.Code == "AW2010");
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("boom", diag.Message);
    }

    [Fact]
    public void Disabling_FileUpload_mid_operation_cancels_picker_and_ignores_late_result()
    {
        var disabled = new State<bool>(false);
        var pickerTcs = new TaskCompletionSource<PickerResult<IReadOnlyList<StorageFile>>>();
        CancellationToken observedToken = default;
        var storage = new FakeStorageProvider
        {
            Handler = (_, ct) =>
            {
                observedToken = ct;
                return pickerTcs.Task;
            },
        };
        int changes = 0;

        using var harness = new FileTestHost(new Host
        {
            Render = () => new FileUpload
            {
                Id = "upload",
                IsDisabled = disabled.Value,
                OnFilesChanged = _ => changes++,
            },
        }, storage: storage);

        harness.Click(ById(harness.Host, "upload"));
        Assert.Single(storage.Calls);
        Assert.False(observedToken.IsCancellationRequested);

        disabled.Value = true;
        harness.Frame();
        Assert.True(observedToken.IsCancellationRequested);

        pickerTcs.SetResult(PickerResult<IReadOnlyList<StorageFile>>.Ok([MakeFile("ignored.png")]));
        harness.Frame();

        Assert.Equal(0, changes);
    }

    // ------------------------------------------------------------ Test helpers

    sealed class FileTestHost : IDisposable
    {
        readonly TestWindow _window;
        TimeSpan _time;

        public UIHost Host { get; }
        public IWindowDragDropEvents Drag => Host;
        public IWindowClipboardEvents ClipboardEvents => Host;

        public FileTestHost(
            Node root,
            StorageProvider? storage = null,
            Clipboard? clipboard = null,
            string? css = null)
        {
            _window = new TestWindow(new Size(480, 240), storage, clipboard);
            Host = new UIHost(_window, new SoftwareRenderBackend(), new TestTextEngine(), dispatcher: null);
            Host.AddStyleSheet(css ?? DefaultCss, "file-upload-test.css");
            _window.Show();
            Host.Mount(root);
            Frame();
        }

        public void Frame()
        {
            for (int i = 0; i < 10; i++)
            {
                Host.Root.RunFrame();
                if (!Host.Root.NeedsFrame) return;
            }
        }

        public void Click(Element element)
        {
            var pos = element.GetBoundingClientRect().Center;
            _time += TimeSpan.FromMilliseconds(16);
            Host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, pos, PointerButtons.None, PointerButtons.None, KeyModifiers.None, _time));
            Host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, pos, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, _time));
            Host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, pos, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, _time));
            Frame();
        }

        public void Key(PhysicalKey key, string? logical = null, KeyModifiers mods = KeyModifiers.None)
        {
            _time += TimeSpan.FromMilliseconds(16);
            Host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, key, mods, false, 0, _time, logical));
            Host.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Up, key, mods, false, 0, _time, logical));
            Frame();
        }

        public void Dispose() => Host.Dispose();
    }

    sealed class TestWindow : WindowImpl
    {
        readonly TestSurface _surface;
        readonly Size _size;
        readonly StorageProvider? _storage;
        readonly Clipboard? _clipboard;

        public TestWindow(Size size, StorageProvider? storage, Clipboard? clipboard)
        {
            _size = size;
            _storage = storage;
            _clipboard = clipboard;
            _surface = new TestSurface(PixelSize.FromSize(size, 1));
        }

        public override NativeSurface Surface => _surface;
        public override Size ClientSize => _size;
        public override double RenderScale => 1;
        public override StorageProvider? StorageProvider => _storage;
        public override Clipboard? Clipboard => _clipboard;

        public override void Show() { }
        public override void Close() { }
        public override void SetTitle(string title) { }
        public override void RequestFrame() { }
    }

    sealed class TestSurface : NativeSurface, IFramebufferSurface
    {
        readonly PixelSize _size;
        Bitmap? _bitmap;

        public TestSurface(PixelSize size) => _size = size;
        public override PixelSize Size => _size;
        public override double Scale => 1;

        public ILockedFramebuffer Lock()
        {
            if (_bitmap is null || _bitmap.Size != _size)
            {
                _bitmap?.Dispose();
                _bitmap = new Bitmap(_size);
            }
            return new Locked(_bitmap);
        }

        sealed class Locked : ILockedFramebuffer
        {
            readonly Bitmap _bitmap;
            public Locked(Bitmap bitmap) => _bitmap = bitmap;
            public IntPtr Address => _bitmap.Address;
            public PixelSize Size => _bitmap.Size;
            public int RowBytes => _bitmap.RowBytes;
            public PixelFormat Format => _bitmap.Format;
            public void Dispose() { }
        }
    }

    sealed class FakeStorageProvider : StorageProvider
    {
        public List<FilePickerOptions> Calls { get; } = new();
        public PickerResult<IReadOnlyList<StorageFile>> NextResult { get; set; } = PickerResult<IReadOnlyList<StorageFile>>.Cancelled();
        public Func<FilePickerOptions, CancellationToken, Task<PickerResult<IReadOnlyList<StorageFile>>>>? Handler { get; set; }

        public override Task<PickerResult<IReadOnlyList<StorageFile>>> PickFilesAsync(FilePickerOptions options, CancellationToken cancellationToken = default)
        {
            Calls.Add(options);
            return Handler is not null ? Handler(options, cancellationToken) : Task.FromResult(NextResult);
        }

        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) =>
            Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

        public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options) =>
            Task.FromResult<StorageFile?>(null);

        public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) =>
            Task.FromResult<StorageFolder?>(null);
    }

    sealed class FakeClipboard : Clipboard
    {
        public IReadOnlyList<StorageFile> Files { get; set; } = Array.Empty<StorageFile>();
        public Exception? Error { get; set; }
        public int GetFilesCalls { get; private set; }

        public override Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
        public override Task<bool> SetTextAsync(string text) => Task.FromResult(false);

        public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
        {
            GetFilesCalls++;
            if (Error is not null) return Task.FromException<IReadOnlyList<StorageFile>>(Error);
            return Task.FromResult(Files);
        }
    }

    sealed class TestFile : StorageFile
    {
        readonly long _size;
        readonly string? _contentType;

        public TestFile(string name, long size = 16, string? contentType = null)
        {
            Name = name;
            _size = size;
            _contentType = contentType;
        }

        public override string Name { get; }
        public override string Path => "/" + Name;
        public override string? ContentType => _contentType;
        public override Task<long> GetSizeAsync() => Task.FromResult(_size);
        public override Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(new MemoryStream(new byte[Math.Max(0, _size)]));
        public override Task<Stream> OpenWriteAsync() => Task.FromException<Stream>(new NotSupportedException());
    }

    sealed class DeferredSizeFile : StorageFile
    {
        readonly Task<long> _sizeTask;

        public DeferredSizeFile(string name, Task<long> sizeTask)
        {
            Name = name;
            _sizeTask = sizeTask;
        }

        public override string Name { get; }
        public override string Path => "/" + Name;
        public override Task<long> GetSizeAsync() => _sizeTask;
        public override Task<Stream> OpenReadAsync() => Task.FromException<Stream>(new NotSupportedException());
        public override Task<Stream> OpenWriteAsync() => Task.FromException<Stream>(new NotSupportedException());
    }
}
