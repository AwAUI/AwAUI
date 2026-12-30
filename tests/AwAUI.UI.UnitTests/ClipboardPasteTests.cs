using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

[Collection(nameof(ShortcutConventionsCollection))]
public sealed class ClipboardPasteTests
{
    sealed class SpyClipboard : Clipboard
    {
        public int GetTextCalls;
        public int GetFilesCalls;
        public int GetImageCalls;

        public string? TextResult;
        public IReadOnlyList<StorageFile>? FilesResult = Array.Empty<StorageFile>();
        public Func<Bitmap?>? ImageFactory;
        public Exception? FilesException;
        public Exception? ImageException;

        public override Task<string?> GetTextAsync()
        {
            GetTextCalls++;
            return Task.FromResult(TextResult);
        }

        public override Task<bool> SetTextAsync(string text)
        {
            TextResult = text;
            return Task.FromResult(true);
        }

        public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
        {
            GetFilesCalls++;
            if (FilesException is not null) return Task.FromException<IReadOnlyList<StorageFile>>(FilesException);
            return Task.FromResult(FilesResult!);
        }

        public override Task<Bitmap?> GetImageAsync()
        {
            GetImageCalls++;
            if (ImageException is not null) return Task.FromException<Bitmap?>(ImageException);
            return Task.FromResult(ImageFactory?.Invoke());
        }
    }

    sealed class BrowserLikeTextInput : TextInputMethod
    {
        public override bool HandlesClipboardShortcuts => true;

        protected override void OnClientChanged(ITextInputClient? oldClient, ITextInputClient? newClient) { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NonText_focus_CtrlV_and_CmdV_paste_files_and_cache_clipboard_read(bool mac)
    {
        try
        {
            Shortcuts.UseMacConventions = mac;
            var mod = mac ? KeyModifiers.Meta : KeyModifiers.Control;
            var other = mac ? KeyModifiers.Control : KeyModifiers.Meta;

            var received = new List<ClipboardEvent>();
            var f = new TextInputFixture(_ => new Div
            {
                Id = "zone",
                TabIndex = 0,
                OnPaste = e => received.Add(e),
            });

            var fileA = new HeadlessStorageFile("a.txt", "hello");
            var fileB = new HeadlessStorageFile("b.pdf", new byte[] { 1, 2, 3 });
            var spy = new SpyClipboard
            {
                FilesResult = new StorageFile[] { fileA, fileB },
                ImageFactory = () => new Bitmap(new PixelSize(2, 2)),
            };
            f.Host.Root.Input.Clipboard = spy;
            f.Focus("zone");

            // Wrong modifier does not fire OnPaste or read clipboard.
            f.Key(PhysicalKey.KeyV, other);
            Assert.Empty(received);
            Assert.Equal(0, spy.GetFilesCalls);
            Assert.Equal(0, spy.GetImageCalls);
            Assert.Equal(0, spy.GetTextCalls);

            // Primary modifier fires OnPaste lazily without reading clipboard until GetFilesAsync().
            f.Key(PhysicalKey.KeyV, mod);
            var ev = Assert.Single(received);
            Assert.Equal("paste", ev.Type);
            Assert.True(ev.Bubbles);
            Assert.Null(ev.Text);
            Assert.Same(f.Host.Root.RootElement.ById("zone"), ev.Target);
            Assert.Equal(0, spy.GetFilesCalls);
            Assert.Equal(0, spy.GetImageCalls);

            var files1 = await ev.GetFilesAsync();
            var files2 = await ev.GetFilesAsync();
            Assert.Equal(2, files1.Count);
            Assert.Same(fileA, files1[0]);
            Assert.Same(fileB, files1[1]);
            Assert.Same(files1, files2);
            Assert.Equal(1, spy.GetFilesCalls);
            Assert.Equal(0, spy.GetImageCalls);
            Assert.Equal(0, spy.GetTextCalls);
        }
        finally
        {
            Shortcuts.ResetPlatformConventions();
        }
    }

    [Fact]
    public async Task NonText_focus_paste_encodes_clipboard_bitmap_to_repeatable_readonly_png_and_disposes_bitmap()
    {
        ClipboardEvent? pasted = null;
        var f = new TextInputFixture(_ => new Div
        {
            Id = "zone",
            TabIndex = 0,
            OnPaste = e => pasted = e,
        });

        Bitmap? createdBitmap = null;
        var spy = new SpyClipboard
        {
            FilesResult = Array.Empty<StorageFile>(),
            ImageFactory = () =>
            {
                createdBitmap = new Bitmap(new PixelSize(2, 2));
                createdBitmap.Clear(Color.FromRgb(12, 134, 210));
                return createdBitmap;
            },
        };
        f.Host.Root.Input.Clipboard = spy;
        f.Focus("zone");

        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.NotNull(pasted);
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);

        var files = await pasted!.GetFilesAsync();
        Assert.Equal(1, spy.GetFilesCalls);
        Assert.Equal(1, spy.GetImageCalls);
        Assert.NotNull(createdBitmap);
        Assert.True(createdBitmap!.IsDisposed);

        var file = Assert.Single(files);
        Assert.EndsWith(".png", file.Name, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, file.Path);
        Assert.Equal("image/png", file.ContentType);

        byte[] read1;
        await using (var s1 = await file.OpenReadAsync())
        {
            using var ms = new MemoryStream();
            await s1.CopyToAsync(ms);
            read1 = ms.ToArray();
        }

        byte[] read2;
        await using (var s2 = await file.OpenReadAsync())
        {
            using var ms = new MemoryStream();
            await s2.CopyToAsync(ms);
            read2 = ms.ToArray();
        }

        Assert.NotEmpty(read1);
        Assert.Equal(read1.LongLength, await file.GetSizeAsync());
        Assert.Equal(read1, read2);

        using var decoded = PngCodec.Decode(read1);
        Assert.Equal(new PixelSize(2, 2), decoded.Size);
        var rgba = decoded.ToRgbaUnpremultiplied();
        Assert.Equal(12, rgba[0]);
        Assert.Equal(134, rgba[1]);
        Assert.Equal(210, rgba[2]);
        Assert.Equal(255, rgba[3]);

        await Assert.ThrowsAsync<NotSupportedException>(() => file.OpenWriteAsync());
    }

    [Fact]
    public async Task NonText_paste_bubbles_supports_PreventDefault_and_StopPropagation()
    {
        var phases = new List<string>();
        bool stopPropagation = false;
        bool parentSawPrevented = false;
        Task<IReadOnlyList<StorageFile>>? childTask = null;
        Task<IReadOnlyList<StorageFile>>? parentTask = null;

        var f = new TextInputFixture(_ => new Div
        {
            Id = "parent",
            OnPaste = e =>
            {
                phases.Add($"parent:{e.Phase}");
                parentSawPrevented = e.DefaultPrevented;
                parentTask = e.GetFilesAsync();
            },
            Children =
            {
                new Div
                {
                    Id = "child",
                    TabIndex = 0,
                    OnPaste = e =>
                    {
                        phases.Add($"child:{e.Phase}");
                        e.PreventDefault();
                        if (stopPropagation) e.StopPropagation();
                        childTask = e.GetFilesAsync();
                    },
                },
            },
        });

        var file = new HeadlessStorageFile("doc.txt", "abc");
        var spy = new SpyClipboard { FilesResult = new StorageFile[] { file } };
        f.Host.Root.Input.Clipboard = spy;
        f.Focus("child");

        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Equal(["child:AtTarget", "parent:Bubbling"], phases);
        Assert.True(parentSawPrevented);
        Assert.NotNull(childTask);
        Assert.NotNull(parentTask);
        Assert.Same(file, Assert.Single(await childTask!));
        Assert.Same(file, Assert.Single(await parentTask!));
        Assert.Equal(1, spy.GetFilesCalls);

        phases.Clear();
        stopPropagation = true;
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Equal(["child:AtTarget"], phases);
    }

    [Fact]
    public void KeyDown_PreventDefault_cancels_paste_and_does_not_read_clipboard()
    {
        int pasteCalls = 0;
        var f = new TextInputFixture(_ => new Div
        {
            Id = "zone",
            TabIndex = 0,
            OnKeyDown = e => e.PreventDefault(),
            OnPaste = _ => pasteCalls++,
        });

        var spy = new SpyClipboard { FilesResult = new StorageFile[] { new HeadlessStorageFile("x.txt", "x") } };
        f.Host.Root.Input.Clipboard = spy;
        f.Focus("zone");

        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Equal(0, pasteCalls);
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);
        Assert.Equal(0, spy.GetTextCalls);
    }

    [Fact]
    public async Task No_listener_unfocused_element_and_unrequested_GetFilesAsync_never_read_clipboard()
    {
        int listenedPastes = 0;
        var f = new TextInputFixture(_ => new Div
        {
            Children =
            {
                new Div { Id = "plain", TabIndex = 0 },
                new Div
                {
                    Id = "listener",
                    TabIndex = 0,
                    OnPaste = _ => listenedPastes++,
                },
            },
        });

        var spy = new SpyClipboard
        {
            TextResult = "secret",
            FilesResult = new StorageFile[] { new HeadlessStorageFile("x.txt", "x") },
            ImageFactory = () => new Bitmap(new PixelSize(1, 1)),
        };
        f.Host.Root.Input.Clipboard = spy;

        // 1. No focus at all: unfocused listener does not fire and clipboard is untouched.
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Equal(0, listenedPastes);
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);
        Assert.Equal(0, spy.GetTextCalls);

        // 2. Focused element has no OnPaste listener on path: clipboard is untouched.
        f.Focus("plain");
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Equal(0, listenedPastes);
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);
        Assert.Equal(0, spy.GetTextCalls);

        // 3. Focused element has OnPaste listener that never calls GetFilesAsync(): clipboard is still untouched.
        f.Focus("listener");
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Equal(1, listenedPastes);
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);
        Assert.Equal(0, spy.GetTextCalls);

        // 4. Directly constructed ClipboardEvent without source returns empty.
        Assert.Empty(await new ClipboardEvent("paste").GetFilesAsync());

        // 5. Empty / denied clipboard yields empty; actual clipboard failures propagate to the caller.
        var denied = new HeadlessClipboard { DenyAccess = true };
        ClipboardEvent? deniedEv = null;
        var fDenied = new TextInputFixture(_ => new Div
        {
            Id = "zone",
            TabIndex = 0,
            OnPaste = e => deniedEv = e,
        });
        fDenied.Host.Root.Input.Clipboard = denied;
        fDenied.Focus("zone");
        fDenied.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.NotNull(deniedEv);
        Assert.Empty(await deniedEv!.GetFilesAsync());

        spy.FilesException = new InvalidOperationException("files broken");
        ClipboardEvent? brokenEv = null;
        var f2 = new TextInputFixture(_ => new Div
        {
            Id = "zone",
            TabIndex = 0,
            OnPaste = e => brokenEv = e,
        });
        f2.Host.Root.Input.Clipboard = spy;
        f2.Focus("zone");
        f2.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.NotNull(brokenEv);
        await Assert.ThrowsAsync<InvalidOperationException>(() => brokenEv!.GetFilesAsync());

        spy.FilesException = null;
        spy.FilesResult = Array.Empty<StorageFile>();
        spy.ImageException = new InvalidOperationException("image broken");
        brokenEv = null;
        f2.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.NotNull(brokenEv);
        await Assert.ThrowsAsync<InvalidOperationException>(() => brokenEv!.GetFilesAsync());
    }

    [Fact]
    public async Task HandlesClipboardShortcuts_true_skips_keyboard_paste_and_HandlePaste_uses_snapshot_without_reading_clipboard()
    {
        var received = new List<ClipboardEvent>();
        bool prevent = true;

        var f = new TextInputFixture(_ => new Div
        {
            Id = "parent",
            OnPaste = e =>
            {
                received.Add(e);
                if (prevent) e.PreventDefault();
            },
            Children =
            {
                new Div { Id = "zone", TabIndex = 0 },
                new Input { Id = "editor", Value = "abc" },
            },
        });

        var spy = new SpyClipboard
        {
            TextResult = "system-text",
            FilesResult = new StorageFile[] { new HeadlessStorageFile("system.txt", "sys") },
            ImageFactory = () => new Bitmap(new PixelSize(1, 1)),
        };
        f.Host.Root.Input.Clipboard = spy;
        f.Host.Root.Input.TextInputMethod = new BrowserLikeTextInput();

        // Non-text element focused with HandlesClipboardShortcuts=true: Ctrl/Cmd+V does NOT dispatch OnPaste.
        f.Focus("zone");
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Empty(received);
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);
        Assert.Equal(0, spy.GetTextCalls);

        // InputElement focused with HandlesClipboardShortcuts=true: Ctrl/Cmd+V ALSO skips keyboard paste.
        f.Focus("editor");
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.Empty(received);
        Assert.Equal("abc", f.Input("editor").Value);

        // Native HandlePaste dispatches to focused non-text element, returns passed files directly without touching Clipboard.
        f.Focus("zone");
        var snapshot = new StorageFile[] { new HeadlessStorageFile("dom.png", new byte[] { 7, 8 }) };
        bool prevented = f.Host.Root.Input.HandlePaste("caption", snapshot);
        Assert.True(prevented);
        var ev = Assert.Single(received);
        Assert.Same(f.Host.Root.RootElement.ById("zone"), ev.Target);
        Assert.Equal("caption", ev.Text);
        Assert.Same(snapshot, await ev.GetFilesAsync());
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);
        Assert.Equal(0, spy.GetTextCalls);

        // Native HandlePaste with empty files does NOT fall back to system clipboard, and returns false when not prevented.
        received.Clear();
        prevent = false;
        var empty = Array.Empty<StorageFile>();
        Assert.False(f.Host.Root.Input.HandlePaste(null, empty));
        var ev2 = Assert.Single(received);
        Assert.Null(ev2.Text);
        Assert.Empty(await ev2.GetFilesAsync());
        Assert.Equal(0, spy.GetFilesCalls);
        Assert.Equal(0, spy.GetImageCalls);
    }

    [Fact]
    public async Task InputElement_paste_regression_supports_GetFilesAsync_PreventDefault_and_preserves_plain_text_paste()
    {
        bool prevent = true;
        ClipboardEvent? lastEvent = null;

        var f = new TextInputFixture(_ => new Div
        {
            Id = "wrapper",
            OnPaste = e =>
            {
                lastEvent = e;
                if (prevent) e.PreventDefault();
            },
            Children = { new Input { Id = "in", Value = "hi" } },
        });

        var file = new HeadlessStorageFile("photo.png", new byte[] { 9, 8, 7 });
        var spy = new SpyClipboard
        {
            TextResult = " world",
            FilesResult = new StorageFile[] { file },
        };
        f.Host.Root.Input.Clipboard = spy;
        f.Focus("in");

        // 1. Ancestor intercepts paste on Input, reads files, and calls PreventDefault(): text is NOT pasted.
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.NotNull(lastEvent);
        Assert.Same(f.Input("in"), lastEvent!.Target);
        Assert.Same(file, Assert.Single(await lastEvent.GetFilesAsync()));
        Assert.Equal("hi", f.Input("in").Value);
        Assert.Equal(0, spy.GetTextCalls);
        Assert.Equal(1, spy.GetFilesCalls);

        // 2. Without PreventDefault() and without calling GetFilesAsync(): plain text paste works and files are not read.
        prevent = false;
        lastEvent = null;
        f.Key(PhysicalKey.KeyV, Shortcuts.PrimaryModifier);
        Assert.NotNull(lastEvent);
        Assert.Equal("hi world", f.Input("in").Value);
        Assert.Equal(1, spy.GetTextCalls);
        Assert.Equal(1, spy.GetFilesCalls);
    }

    [Fact]
    public void NonText_paste_respects_logical_shortcut_key_and_ignores_Alt_AltGraph_and_KeyUp()
    {
        int pasteCalls = 0;
        var f = new TextInputFixture(_ => new Div
        {
            Id = "zone",
            TabIndex = 0,
            OnPaste = _ => pasteCalls++,
        });
        f.Focus("zone");

        var mod = Shortcuts.PrimaryModifier;

        // Alt / AltGraph combinations are not primary shortcuts.
        f.Key(PhysicalKey.KeyV, mod | KeyModifiers.Alt);
        f.Key(PhysicalKey.KeyV, KeyModifiers.AltGraph);
        Assert.Equal(0, pasteCalls);

        // KeyUp alone does not trigger paste.
        f.Window.SendKey(new RawKeyEvent(RawKeyEventType.Up, PhysicalKey.KeyV, mod, false, 0, TimeSpan.Zero, "v"));
        Assert.Equal(0, pasteCalls);

        // Non-QWERTY logical 'v' on a different physical key triggers paste on KeyDown.
        f.Window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Period, mod, false, 0, TimeSpan.Zero, "v"));
        Assert.Equal(1, pasteCalls);
    }
}
