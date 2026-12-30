using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Mobile.UnitTests;

public class HarmonyOsRenderingAndImeTests
{
    sealed class TestHostBridge : OhosHostBridge
    {
        public int VSyncRequestCount { get; private set; }
        public int WakeupCount => Volatile.Read(ref _wakeupCount);
        public int ShowKeyboardCount { get; private set; }
        public int HideKeyboardCount { get; private set; }
        public OhosSoftKeyboardConfig? LastKeyboardConfig { get; private set; }
        public int ShowEditMenuCount { get; private set; }
        public int HideEditMenuCount { get; private set; }
        public OhosTextEditMenuRequest? LastEditMenu { get; private set; }
        public string? ClipboardText { get; set; }
        public TaskCompletionSource<string?>? PendingClipboardRead { get; set; }
        public TaskCompletionSource<bool>? PendingClipboardWrite { get; set; }
        int _wakeupCount;

        public override void RequestWakeup() => Interlocked.Increment(ref _wakeupCount);
        public override void RequestVSync() => VSyncRequestCount++;
        public override void ShowSoftKeyboard(OhosSoftKeyboardConfig config)
        {
            ShowKeyboardCount++;
            LastKeyboardConfig = config;
        }
        public override void HideSoftKeyboard() => HideKeyboardCount++;
        public override void ShowTextEditMenu(OhosTextEditMenuRequest request)
        {
            ShowEditMenuCount++;
            LastEditMenu = request;
        }
        public override void HideTextEditMenu() => HideEditMenuCount++;
        public override Task<string?> GetClipboardTextAsync() =>
            PendingClipboardRead?.Task ?? Task.FromResult(ClipboardText);
        public override Task<bool> SetClipboardTextAsync(string text)
        {
            ClipboardText = text;
            return PendingClipboardWrite?.Task ?? Task.FromResult(true);
        }
    }

    sealed class RecordingEvents : IWindowEvents
    {
        public List<TimeSpan> Frames { get; } = new();
        public void OnFrame(TimeSpan timestamp) => Frames.Add(timestamp);
        public void OnResized(Size clientSize, double scale) { }
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) { }
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested() => true;
        public void OnClosed() { }
    }

    sealed class TestTextClient : ITextInputClient
    {
        string _text;
        TextInputRange _selection;
        TextInputRange? _composition;

        public TestTextClient(string initial = "", TextInputOptions options = default)
        {
            _text = initial;
            Options = options;
            _selection = TextInputRange.Caret(initial.Length);
        }

        public string Text => _text;
        public TextInputOptions Options { get; }
        public int Length => _text.Length;
        public TextInputRange Selection { get => _selection; set => _selection = value.Clamp(_text.Length); }
        public TextInputRange? Composition => _composition;

        public string GetText(TextInputRange range)
        {
            var r = range.Clamp(_text.Length);
            return _text.Substring(r.Start, r.Length);
        }

        public Rect GetCaretRect() => new(12, 24, 2, 20);
        public Rect GetTextBounds(TextInputRange range) => new(12, 24, 2, 20);

        public void SetComposition(string text, TextInputRange selection)
        {
            var target = (_composition ?? _selection).Clamp(_text.Length);
            _text = _text.Remove(target.Start, target.Length).Insert(target.Start, text);
            if (text.Length == 0)
            {
                _composition = null;
                _selection = TextInputRange.Caret(target.Start);
            }
            else
            {
                _composition = new TextInputRange(target.Start, target.Start + text.Length);
                var rel = selection.Clamp(text.Length);
                _selection = new TextInputRange(target.Start + rel.Start, target.Start + rel.End);
            }
        }

        public void Commit(string text)
        {
            var target = (_composition ?? _selection).Clamp(_text.Length);
            _text = _text.Remove(target.Start, target.Length).Insert(target.Start, text);
            _composition = null;
            _selection = TextInputRange.Caret(target.Start + text.Length);
        }

        public void ReplaceRange(TextInputRange range, string text)
        {
            var r = range.Clamp(_text.Length);
            _text = _text.Remove(r.Start, r.Length).Insert(r.Start, text);
            _composition = null;
            _selection = TextInputRange.Caret(r.Start + text.Length);
        }
    }

    // ---------- 1. LTPO Frame Rate Range & DisplaySoloist Fallback ----------

    [Fact]
    public void FrameRateRange_presets_clamping_and_equality_work_correctly()
    {
        // Presets
        Assert.Equal((30, 60, 30), (OhosFrameRateRange.Idle.Min, OhosFrameRateRange.Idle.Max, OhosFrameRateRange.Idle.Expected));
        Assert.Equal((60, 60, 60), (OhosFrameRateRange.Standard.Min, OhosFrameRateRange.Standard.Max, OhosFrameRateRange.Standard.Expected));
        Assert.Equal((30, 120, 90), (OhosFrameRateRange.Adaptive.Min, OhosFrameRateRange.Adaptive.Max, OhosFrameRateRange.Adaptive.Expected));
        Assert.Equal((60, 120, 120), (OhosFrameRateRange.HighRefresh.Min, OhosFrameRateRange.HighRefresh.Max, OhosFrameRateRange.HighRefresh.Expected));

        // Clamping to [0, 120] and enforcing Min <= Expected <= Max
        var outOfBounds = new OhosFrameRateRange(-30, 240, 180);
        Assert.Equal(0, outOfBounds.Min);
        Assert.Equal(120, outOfBounds.Max);
        Assert.Equal(120, outOfBounds.Expected);

        var inverted = new OhosFrameRateRange(100, 40, 80);
        Assert.Equal(40, inverted.Min);
        Assert.Equal(100, inverted.Max);
        Assert.Equal(80, inverted.Expected);

        var expectedBelowMin = new OhosFrameRateRange(60, 120, 15);
        Assert.Equal(60, expectedBelowMin.Min);
        Assert.Equal(120, expectedBelowMin.Max);
        Assert.Equal(60, expectedBelowMin.Expected);

        var expectedAboveMax = new OhosFrameRateRange(30, 60, 90);
        Assert.Equal(30, expectedAboveMax.Min);
        Assert.Equal(60, expectedAboveMax.Max);
        Assert.Equal(60, expectedAboveMax.Expected);

        // Equality & operators
        Assert.True(OhosFrameRateRange.HighRefresh == new OhosFrameRateRange(60, 120, 120));
        Assert.True(OhosFrameRateRange.Idle != OhosFrameRateRange.Standard);
        Assert.Equal(OhosFrameRateRange.Adaptive.GetHashCode(), new OhosFrameRateRange(30, 120, 90).GetHashCode());
        Assert.Contains("120", OhosFrameRateRange.HighRefresh.ToString());
    }

    [Fact]
    public unsafe void Window_frame_rate_range_and_c_abi_export_update_and_fallback_cleanly()
    {
        // On desktop macOS/Linux/Windows, libnative_display_soloist.so is absent and must not throw.
        Assert.False(OhosDisplaySoloistNative.IsAvailable);

        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var events = new RecordingEvents();
        window.Events = events;

        // Default is Adaptive (30..120, expected 90)
        Assert.Equal(OhosFrameRateRange.Adaptive, window.ExpectedFrameRateRange);

        // Direct API update
        window.SetExpectedFrameRateRange(OhosFrameRateRange.HighRefresh);
        Assert.Equal(OhosFrameRateRange.HighRefresh, window.ExpectedFrameRateRange);

        // Frame clock safely falls back to HostBridge.RequestVSync when DisplaySoloist & NativeVSync are unavailable
        window.RequestFrame();
        Assert.Equal(1, bridge.VSyncRequestCount);
        window.NotifyVSync(8_333_300);
        Assert.Single(events.Frames);

        // C ABI export awaui_ohos_frame_rate_range updates window state with clamping
        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<int, int, int, void> fnSetRange = &OhosInputMethodExports.FrameRateRange;
            fnSetRange(30, 60, 30);
            Assert.Equal(OhosFrameRateRange.Idle, window.ExpectedFrameRateRange);

            fnSetRange(10, 200, 150);
            Assert.Equal(new OhosFrameRateRange(10, 120, 120), window.ExpectedFrameRateRange);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    // ---------- 2. OhosSurface Shadow-Buffer Preservation ----------

    [Fact]
    public unsafe void Surface_preserves_shadow_buffer_pixels_across_partial_frames_and_resets_on_resize()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 16, initialPixelHeight: 16, initialDensity: 1.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions { Size = new Size(16, 16) });
        var fbSurface = window.Surface.GetFeature<IFramebufferSurface>()!;
        var ohosSurface = window.OhosSurfaceInternal;

        // Attach a non-zero fake native window handle too (in unit tests libnative_window.so is unavailable,
        // so Unlock must cleanly preserve _shadowPixels without attempting native P/Invoke).
        window.NotifySurfaceCreated(new IntPtr(0xCAFEBABE), 16, 16, 1.0);

        // Frame 1: draw sentinel BGRA pixel (0x11, 0x22, 0x33, 0xFF) into Region A = (2, 2)
        using (var fb1 = fbSurface.Lock())
        {
            Assert.Equal(new PixelSize(16, 16), fb1.Size);
            Assert.Equal(16 * 4, fb1.RowBytes);
            Assert.Equal(PixelFormat.Bgra8888, fb1.Format);

            byte* ptr = (byte*)fb1.Address;
            int offsetA = 2 * fb1.RowBytes + 2 * 4;
            ptr[offsetA + 0] = 0x11;
            ptr[offsetA + 1] = 0x22;
            ptr[offsetA + 2] = 0x33;
            ptr[offsetA + 3] = 0xFF;
        }

        // Frame 2: partial rasterization — draw sentinel BGRA pixel (0xAA, 0xBB, 0xCC, 0xEE) ONLY into Region B = (12, 10)
        using (var fb2 = fbSurface.Lock())
        {
            byte* ptr = (byte*)fb2.Address;
            int offsetB = 10 * fb2.RowBytes + 12 * 4;
            ptr[offsetB + 0] = 0xAA;
            ptr[offsetB + 1] = 0xBB;
            ptr[offsetB + 2] = 0xCC;
            ptr[offsetB + 3] = 0xEE;
        }

        // Frame 3: verify BOTH Region A and Region B pixels are preserved, while untouched Region C = (0, 0) stays 0
        using (var fb3 = fbSurface.Lock())
        {
            byte* ptr = (byte*)fb3.Address;
            int offsetA = 2 * fb3.RowBytes + 2 * 4;
            int offsetB = 10 * fb3.RowBytes + 12 * 4;
            int offsetC = 0;

            Assert.Equal((byte)0x11, ptr[offsetA + 0]);
            Assert.Equal((byte)0x22, ptr[offsetA + 1]);
            Assert.Equal((byte)0x33, ptr[offsetA + 2]);
            Assert.Equal((byte)0xFF, ptr[offsetA + 3]);

            Assert.Equal((byte)0xAA, ptr[offsetB + 0]);
            Assert.Equal((byte)0xBB, ptr[offsetB + 1]);
            Assert.Equal((byte)0xCC, ptr[offsetB + 2]);
            Assert.Equal((byte)0xEE, ptr[offsetB + 3]);

            Assert.Equal((byte)0x00, ptr[offsetC + 0]);
            Assert.Equal((byte)0x00, ptr[offsetC + 3]);
        }

        // SnapshotShadowPixels reflects exact preserved state
        byte[]? snapshot = ohosSurface.SnapshotShadowPixels();
        Assert.NotNull(snapshot);
        Assert.Equal(16 * 16 * 4, snapshot!.Length);
        Assert.Equal((byte)0x11, snapshot[2 * 64 + 8]);
        Assert.Equal((byte)0xAA, snapshot[10 * 64 + 48]);

        // Resize to same dimensions preserves buffer
        window.NotifySurfaceChanged(16, 16, 1.0);
        byte[]? sameDimSnapshot = ohosSurface.SnapshotShadowPixels();
        Assert.NotNull(sameDimSnapshot);
        Assert.Equal((byte)0x11, sameDimSnapshot![2 * 64 + 8]);

        // Resize to larger dimensions allocates a clean zeroed buffer of the new dimensions
        window.NotifySurfaceChanged(24, 10, 1.0);
        using (var fbResized = fbSurface.Lock())
        {
            Assert.Equal(new PixelSize(24, 10), fbResized.Size);
            Assert.Equal(24 * 4, fbResized.RowBytes);
        }
        byte[]? resizedSnapshot = ohosSurface.SnapshotShadowPixels();
        Assert.NotNull(resizedSnapshot);
        Assert.Equal(24 * 10 * 4, resizedSnapshot!.Length);
        Assert.All(resizedSnapshot, b => Assert.Equal((byte)0, b));

        // Resize to smaller dimensions also allocates a clean exact-sized buffer
        window.NotifySurfaceChanged(8, 8, 1.0);
        using (var fbSmaller = fbSurface.Lock())
        {
            Assert.Equal(new PixelSize(8, 8), fbSmaller.Size);
            Assert.Equal(8 * 4, fbSmaller.RowBytes);
        }
        byte[]? smallerSnapshot = ohosSurface.SnapshotShadowPixels();
        Assert.NotNull(smallerSnapshot);
        Assert.Equal(8 * 8 * 4, smallerSnapshot!.Length);
        Assert.All(smallerSnapshot, b => Assert.Equal((byte)0, b));
    }

    // ---------- 3. OhosTextInput Enterprise IME Queries, Navigation & Actions ----------

    [Fact]
    public void TextInput_cursor_queries_navigation_selection_and_extend_actions_work()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var ime = window.OhosTextInput;

        // No active client
        Assert.Equal(string.Empty, ime.GetLeftTextOfCursor(10));
        Assert.Equal(string.Empty, ime.GetRightTextOfCursor(10));
        Assert.Equal(-1, ime.GetTextIndexAtCursor());
        Assert.False(ime.MoveCursor(3));
        Assert.False(ime.HandleSetSelection(0, 1));
        Assert.False(ime.HandleExtendAction(0));

        // Multiline document with ASCII, CJK, and multi-codepoint emoji
        var client = new TestTextClient("Hello世界\nLine2👨‍👩‍👧End\nLast");
        ime.SetClient(client);

        // Place caret between "Hello" and "世界" (index 5)
        Assert.True(ime.HandleSetSelection(5, 5));
        Assert.Equal(5, ime.GetTextIndexAtCursor());
        Assert.Equal("Hello", ime.GetLeftTextOfCursor(10));
        Assert.Equal("llo", ime.GetLeftTextOfCursor(3));
        Assert.Equal(string.Empty, ime.GetLeftTextOfCursor(0));
        Assert.Equal("世界\nLi", ime.GetRightTextOfCursor(5));
        Assert.Equal(string.Empty, ime.GetRightTextOfCursor(-2));

        // Selection [2, 5) ("llo") -> Left text is before Start ("He"), Right text is after End ("世界"), cursor index is End (5)
        Assert.True(ime.HandleSetSelection(5, 2)); // reversed bounds normalized to [2, 5)
        Assert.Equal(new TextInputRange(2, 5), client.Selection);
        Assert.Equal("He", ime.GetLeftTextOfCursor(10));
        Assert.Equal("世界", ime.GetRightTextOfCursor(2));
        Assert.Equal(5, ime.GetTextIndexAtCursor());

        // MoveCursor Left (3) from selection collapses to selection start (2)
        Assert.True(ime.MoveCursor(3));
        Assert.Equal(TextInputRange.Caret(2), client.Selection);

        // MoveCursor Right (4) moves by one grapheme
        Assert.True(ime.MoveCursor(4));
        Assert.Equal(TextInputRange.Caret(3), client.Selection);

        // MoveCursor Right/Left skips full emoji grapheme cluster ("👨‍👩‍👧")
        int emojiStart = client.Text.IndexOf("👨‍👩‍👧", StringComparison.Ordinal);
        int emojiEnd = emojiStart + "👨‍👩‍👧".Length;
        Assert.True(ime.HandleSetSelection(emojiStart, emojiStart));
        Assert.True(ime.MoveCursor(4)); // Right across whole emoji
        Assert.Equal(TextInputRange.Caret(emojiEnd), client.Selection);
        Assert.True(ime.MoveCursor(3)); // Left across whole emoji
        Assert.Equal(TextInputRange.Caret(emojiStart), client.Selection);

        // MoveCursor Down (2) & Up (1) across lines
        // Line 1: "Hello世界" (indices 0..6, '\n' at 7)
        // Line 2: "Line2👨‍👩‍👧End" (starts at 8)
        // Line 3: "Last"
        Assert.True(ime.HandleSetSelection(2, 2)); // "He|llo世界" (col 2)
        Assert.True(ime.MoveCursor(2)); // Down -> line 2 col 2 ("Li|ne2...")
        Assert.Equal(TextInputRange.Caret(10), client.Selection);
        Assert.True(ime.MoveCursor(2)); // Down -> line 3 col 2 ("La|st")
        int line3Start = client.Text.LastIndexOf('\n') + 1;
        Assert.Equal(TextInputRange.Caret(line3Start + 2), client.Selection);
        Assert.True(ime.MoveCursor(2)); // Down on last line -> end of doc (line 3 col 4)
        Assert.Equal(TextInputRange.Caret(client.Length), client.Selection);
        Assert.True(ime.MoveCursor(1)); // Up -> line 2 col 4 ("Line|2...")
        Assert.Equal(TextInputRange.Caret(8 + 4), client.Selection);
        // Move Down from end of longer line 2 (col 16) -> clamped to end of shorter line 3 ("Last|")
        Assert.True(ime.HandleSetSelection(line3Start - 1, line3Start - 1));
        Assert.True(ime.MoveCursor(2));
        Assert.Equal(TextInputRange.Caret(client.Length), client.Selection);
        Assert.True(ime.HandleSetSelection(1, 1));
        Assert.True(ime.MoveCursor(1)); // Up on first line -> 0
        Assert.Equal(TextInputRange.Caret(0), client.Selection);

        // Invalid directions return false
        Assert.False(ime.MoveCursor(0));
        Assert.False(ime.MoveCursor(5));
        Assert.False(ime.MoveCursor(-1));

        // Extend actions (OpenHarmony InputMethod_ExtendAction: 0=SelectAll, 3=Cut, 4=Copy, 5=Paste)
        var editClient = new TestTextClient("AlphaBeta");
        ime.SetClient(editClient);

        Assert.True(ime.HandleExtendAction(0)); // SelectAll
        Assert.Equal(new TextInputRange(0, editClient.Length), editClient.Selection);

        Assert.True(ime.HandleExtendAction(4)); // Copy
        Assert.Equal("AlphaBeta", bridge.ClipboardText);

        Assert.True(ime.HandleSetSelection(0, 5)); // select "Alpha"
        Assert.True(ime.HandleExtendAction(3)); // Cut
        Assert.Equal("Alpha", bridge.ClipboardText);
        Assert.Equal("Beta", editClient.Text);

        Assert.True(ime.HandleSetSelection(4, 4)); // caret at end of "Beta"
        Assert.True(ime.HandleExtendAction(5)); // Paste
        Assert.Equal("BetaAlpha", editClient.Text);

        // Unsupported extend action codes return false
        Assert.False(ime.HandleExtendAction(1));
        Assert.False(ime.HandleExtendAction(2));
        Assert.False(ime.HandleExtendAction(99));

        // ReadOnly & Password guards still apply via HandleExtendAction
        var roClient = new TestTextClient("SecretReadOnly", new TextInputOptions { IsReadOnly = true });
        ime.SetClient(roClient);
        Assert.True(ime.HandleExtendAction(0));  // SelectAll allowed
        Assert.True(ime.HandleExtendAction(4));  // Copy allowed
        Assert.Equal("SecretReadOnly", bridge.ClipboardText);
        Assert.False(ime.HandleExtendAction(3)); // Cut blocked
        Assert.False(ime.HandleExtendAction(5)); // Paste blocked

        var pwClient = new TestTextClient("hunter2", new TextInputOptions(TextInputContentType.Password));
        ime.SetClient(pwClient);
        Assert.True(ime.HandleExtendAction(0));  // SelectAll allowed
        Assert.False(ime.HandleExtendAction(4)); // Copy blocked
        Assert.False(ime.HandleExtendAction(3)); // Cut blocked
    }

    // ---------- 4. NativeAOT C ABI Exports (awaui_ohos_ime_*) ----------

    [Fact]
    public unsafe void Ime_c_abi_exports_handle_cjk_utf8_truncation_navigation_selection_and_extend_actions()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());

        delegate* unmanaged[Cdecl]<int, byte*, int, int> fnGetLeft = &OhosInputMethodExports.ImeGetLeftText;
        delegate* unmanaged[Cdecl]<int, byte*, int, int> fnGetRight = &OhosInputMethodExports.ImeGetRightText;
        delegate* unmanaged[Cdecl]<int> fnGetCursor = &OhosInputMethodExports.ImeGetCursorIndex;
        delegate* unmanaged[Cdecl]<int, byte> fnMoveCursor = &OhosInputMethodExports.ImeMoveCursor;
        delegate* unmanaged[Cdecl]<int, int, byte> fnSetSelection = &OhosInputMethodExports.ImeSetSelection;
        delegate* unmanaged[Cdecl]<int, byte> fnExtendAction = &OhosInputMethodExports.ImeExtendAction;

        byte* buf = stackalloc byte[64];

        // Detached platform -> -1 / 0
        Assert.Equal(-1, fnGetLeft(10, buf, 64));
        Assert.Equal(-1, fnGetRight(10, buf, 64));
        Assert.Equal(-1, fnGetCursor());
        Assert.Equal((byte)0, fnMoveCursor(3));
        Assert.Equal((byte)0, fnSetSelection(0, 1));
        Assert.Equal((byte)0, fnExtendAction(0));

        OhosNativeHost.Attach(platform);
        try
        {
            // Attached platform, but no active text client -> -1 / 0
            Assert.Equal(-1, fnGetLeft(10, buf, 64));
            Assert.Equal(-1, fnGetRight(10, buf, 64));
            Assert.Equal(-1, fnGetCursor());

            var client = new TestTextClient("你好世界😀👍鸿蒙");
            window.OhosTextInput.SetClient(client);

            // Set caret after "你好世界" (index 4)
            Assert.Equal((byte)1, fnSetSelection(4, 4));
            Assert.Equal(4, fnGetCursor());

            // Full UTF-8 read of left text ("你好世界" = 4 * 3 = 12 bytes)
            int leftBytes = fnGetLeft(10, buf, 64);
            Assert.Equal(12, leftBytes);
            Assert.Equal("你好世界", Encoding.UTF8.GetString(buf, leftBytes));
            Assert.Equal((byte)0, buf[leftBytes]); // null-terminated when room remains

            // Safe multi-byte CJK truncation:
            // capacity = 5 bytes splits 2nd CJK char -> must back off cleanly to 3 bytes ("你")
            int trunc5 = fnGetLeft(10, buf, 5);
            Assert.Equal(3, trunc5);
            Assert.Equal("你", Encoding.UTF8.GetString(buf, trunc5));

            // capacity = 4 bytes -> 3 bytes ("你")
            int trunc4 = fnGetLeft(10, buf, 4);
            Assert.Equal(3, trunc4);
            Assert.Equal("你", Encoding.UTF8.GetString(buf, trunc4));

            // capacity = 2 bytes -> 0 bytes (cannot fit even one 3-byte CJK char)
            int trunc2 = fnGetLeft(10, buf, 2);
            Assert.Equal(0, trunc2);

            // capacity = 7 bytes -> 6 bytes ("你好")
            int trunc7 = fnGetLeft(10, buf, 7);
            Assert.Equal(6, trunc7);
            Assert.Equal("你好", Encoding.UTF8.GetString(buf, trunc7));

            // Full UTF-8 read of right text ("😀👍鸿蒙" = 4 + 4 + 3 + 3 = 14 bytes)
            int rightBytes = fnGetRight(10, buf, 64);
            Assert.Equal(14, rightBytes);
            Assert.Equal("😀👍鸿蒙", Encoding.UTF8.GetString(buf, rightBytes));

            // Safe 4-byte emoji truncation:
            // capacity = 3 bytes -> 0 bytes; capacity = 5 bytes -> 4 bytes ("😀"); capacity = 10 bytes -> 8 bytes ("😀👍")
            Assert.Equal(0, fnGetRight(10, buf, 3));
            int emoji5 = fnGetRight(10, buf, 5);
            Assert.Equal(4, emoji5);
            Assert.Equal("😀", Encoding.UTF8.GetString(buf, emoji5));
            int emoji10 = fnGetRight(10, buf, 10);
            Assert.Equal(8, emoji10);
            Assert.Equal("😀👍", Encoding.UTF8.GetString(buf, emoji10));

            // MoveCursor Right (4) skips "😀" (2 UTF-16 code units -> index 6)
            Assert.Equal((byte)1, fnMoveCursor(4));
            Assert.Equal(6, fnGetCursor());

            // MoveCursor Left (3) back to index 4
            Assert.Equal((byte)1, fnMoveCursor(3));
            Assert.Equal(4, fnGetCursor());

            // Extend actions via C ABI: SelectAll (0), Copy (4), Cut (3), Paste (5)
            Assert.Equal((byte)1, fnExtendAction(0));
            Assert.Equal(new TextInputRange(0, client.Length), client.Selection);

            Assert.Equal((byte)1, fnExtendAction(4));
            Assert.Equal("你好世界😀👍鸿蒙", bridge.ClipboardText);

            Assert.Equal((byte)1, fnSetSelection(0, 2)); // "你好"
            Assert.Equal((byte)1, fnExtendAction(3)); // Cut "你好"
            Assert.Equal("你好", bridge.ClipboardText);
            Assert.Equal("世界😀👍鸿蒙", client.Text);

            Assert.Equal((byte)1, fnSetSelection(client.Length, client.Length));
            Assert.Equal((byte)1, fnExtendAction(5)); // Paste "你好" at end
            Assert.Equal("世界😀👍鸿蒙你好", client.Text);

            Assert.Equal((byte)0, fnExtendAction(99));
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    // ---------- 6. NativeWindow BufferHandle ABI Layout (#299) & Release Fence Sync (#298) ----------

    [Fact]
    public void OhBufferHandle_matches_openharmony_64bit_native_layout()
    {
        // Issue #299: OpenHarmony native_window/buffer_handle.h 在 virAddr 与 phyAddr 之间包含 int32_t key 字段
        if (IntPtr.Size != 8) return;

        Assert.Equal(64, Marshal.SizeOf<OhosNativeInterop.OhBufferHandle>());
        Assert.Equal(0, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Fd)));
        Assert.Equal(4, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Width)));
        Assert.Equal(8, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Stride)));
        Assert.Equal(12, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Height)));
        Assert.Equal(16, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Size)));
        Assert.Equal(20, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Format)));
        Assert.Equal(24, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Usage)));
        Assert.Equal(32, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.VirAddr)));
        Assert.Equal(40, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.Key)));
        Assert.Equal(48, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.PhyAddr)));
        Assert.Equal(56, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.ReserveFds)));
        Assert.Equal(60, (int)Marshal.OffsetOf<OhosNativeInterop.OhBufferHandle>(nameof(OhosNativeInterop.OhBufferHandle.ReserveInts)));
    }

    [Theory]
    [InlineData(-1, 0, true, 0, 0, true, 1, 0)]    // 无 fence：直接写入并提交
    [InlineData(42, 0, true, 1, 1, true, 1, 0)]    // fence 已就绪：poll 一次、关闭一次、写入并提交
    [InlineData(43, 1, true, 2, 1, true, 1, 0)]    // fence 首次遇 EINTR 后就绪：重试 poll、关闭一次、写入并提交
    [InlineData(44, 0, false, 1, 1, false, 0, 1)]  // fence 超时/未就绪：关闭 fd、放弃缓冲区、不写入不提交
    public unsafe void BlitShadowToNativeWindow_waits_for_release_fence_before_writing_pixels(
        int returnedFenceFd,
        int eintrCount,
        bool fenceReady,
        int expectedPolls,
        int expectedCloses,
        bool expectedPixelWritten,
        int expectedFlushes,
        int expectedAborts)
    {
        // Issue #298: 软件渲染路径必须在写入像素前等待有效 release fence 就绪，失败时安全放弃缓冲区并关闭 fd
        byte[] shadow = { 0x11, 0x22, 0x33, 0xFF, 0x44, 0x55, 0x66, 0xFF };
        byte[] nativePixels = new byte[shadow.Length];
        int pollCalls = 0;
        int closeCalls = 0;
        int flushCalls = 0;
        int abortCalls = 0;
        int remainingEintr = eintrCount;

        fixed (byte* pDst = nativePixels)
        {
            var handle = new OhosNativeInterop.OhBufferHandle
            {
                Fd = -1,
                Width = 2,
                Height = 1,
                Stride = 8,
                Size = 8,
                Format = OhosNativeInterop.NATIVEBUFFER_PIXEL_FMT_BGRA_8888,
                VirAddr = (IntPtr)pDst,
            };
            OhosNativeInterop.OhBufferHandle* pHandle = &handle;

            var ops = new OhosSurface.NativeWindowBlitOps
            {
                RequestBuffer = (IntPtr _, out IntPtr buf, out int fd) =>
                {
                    buf = new IntPtr(0x1234);
                    fd = returnedFenceFd;
                    return 0;
                },
                PollFence = (ref OhosNativeInterop.OhPollFd pfd, int _, out int err) =>
                {
                    pollCalls++;
                    Assert.Equal(returnedFenceFd, pfd.Fd);
                    Assert.Equal(OhosNativeInterop.POLLIN, pfd.Events);
                    // 断言进入 poll 时像素尚未被写入
                    Assert.All(nativePixels, b => Assert.Equal((byte)0, b));
                    if (remainingEintr > 0)
                    {
                        remainingEintr--;
                        err = OhosNativeInterop.EINTR;
                        return -1;
                    }
                    err = 0;
                    if (fenceReady)
                    {
                        pfd.Revents = OhosNativeInterop.POLLIN;
                        return 1;
                    }
                    return 0;
                },
                CloseFd = fd =>
                {
                    Assert.Equal(returnedFenceFd, fd);
                    closeCalls++;
                    return 0;
                },
                GetBufferHandle = _ => pHandle,
                Mmap = (_, _, _, _, _, _) => IntPtr.Zero,
                Munmap = (_, _) => 0,
                FlushBuffer = (_, _, flushFence, _) =>
                {
                    Assert.Equal(-1, flushFence);
                    flushCalls++;
                    return 0;
                },
                AbortBuffer = (_, _) =>
                {
                    abortCalls++;
                    return 0;
                },
            };

            bool ok = OhosSurface.BlitShadowToNativeWindowCore(
                new IntPtr(0x5678), shadow, 2, 1, 8, in ops, fenceTimeoutMs: 500);

            Assert.Equal(expectedPixelWritten, ok);
            Assert.Equal(expectedPolls, pollCalls);
            Assert.Equal(expectedCloses, closeCalls);
            Assert.Equal(expectedFlushes, flushCalls);
            Assert.Equal(expectedAborts, abortCalls);
            if (expectedPixelWritten)
                Assert.Equal(shadow, nativePixels);
            else
                Assert.All(nativePixels, b => Assert.Equal((byte)0, b));
        }
    }

    [Fact]
    public unsafe void BlitShadowToNativeWindow_closes_fence_fd_if_request_buffer_fails()
    {
        int closedFd = -1;
        int pollCalls = 0;
        var ops = new OhosSurface.NativeWindowBlitOps
        {
            RequestBuffer = (IntPtr _, out IntPtr buf, out int fd) =>
            {
                buf = IntPtr.Zero;
                fd = 77;
                return -1;
            },
            PollFence = (ref OhosNativeInterop.OhPollFd _, int _, out int err) => { pollCalls++; err = 0; return 1; },
            CloseFd = fd => { closedFd = fd; return 0; },
            GetBufferHandle = _ => null,
            Mmap = (_, _, _, _, _, _) => IntPtr.Zero,
            Munmap = (_, _) => 0,
            FlushBuffer = (_, _, _, _) => 0,
            AbortBuffer = (_, _) => 0,
        };

        bool ok = OhosSurface.BlitShadowToNativeWindowCore(new IntPtr(1), new byte[4], 1, 1, 4, in ops);
        Assert.False(ok);
        Assert.Equal(0, pollCalls);
        Assert.Equal(77, closedFd);
    }

    // ---------- 7. Issue #313: Cross-thread IME marshaling, stale-session guard & screen-space cursor ----------

    sealed class ThreadCheckingTextClient : ITextInputClient
    {
        readonly OhosDispatcher _dispatcher;
        readonly TestTextClient _inner;

        public ThreadCheckingTextClient(OhosDispatcher dispatcher, string initial = "", TextInputOptions options = default)
        {
            _dispatcher = dispatcher;
            _inner = new TestTextClient(initial, options);
        }

        void AssertUiThread()
        {
            if (!_dispatcher.CheckAccess())
                throw new InvalidOperationException("ITextInputClient accessed off the UI thread.");
        }

        public string Text { get { AssertUiThread(); return _inner.Text; } }
        public TextInputOptions Options { get { AssertUiThread(); return _inner.Options; } }
        public int Length { get { AssertUiThread(); return _inner.Length; } }
        public TextInputRange Selection
        {
            get { AssertUiThread(); return _inner.Selection; }
            set { AssertUiThread(); _inner.Selection = value; }
        }
        public TextInputRange? Composition { get { AssertUiThread(); return _inner.Composition; } }
        public string GetText(TextInputRange range) { AssertUiThread(); return _inner.GetText(range); }
        public Rect GetCaretRect() { AssertUiThread(); return _inner.GetCaretRect(); }
        public Rect GetTextBounds(TextInputRange range) { AssertUiThread(); return _inner.GetTextBounds(range); }
        public void SetComposition(string text, TextInputRange selection) { AssertUiThread(); _inner.SetComposition(text, selection); }
        public void Commit(string text) { AssertUiThread(); _inner.Commit(text); }
        public void ReplaceRange(TextInputRange range, string text) { AssertUiThread(); _inner.ReplaceRange(range, text); }
    }

    static T RunOnWorkerThread<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ex; }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)), "Worker thread timed out.");
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    static void RunOnWorkerThread(Action work) =>
        _ = RunOnWorkerThread(() => { work(); return true; });

    [Fact]
    public void Issue313_worker_thread_ime_commit_and_edits_marshal_to_ui_thread_with_real_input_element()
    {
        // Repro for #313 item 1: real UIRoot + InputElement with OhosDispatcher VerifyAccess
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var root = new UIRoot(platform.Dispatcher);
        root.Input.TextInputMethod = window.TextInput;

        root.Mount(new Input());
        var input = Assert.IsType<InputElement>(root.RootElement.Children[0]);
        Assert.True(root.FocusManager.Focus(input));
        Assert.True(window.OhosTextInput.IsActive);

        // Simulate OpenHarmony IME IPC worker thread calling CommitText / SetComposingText / FinishComposingText / DeleteBackward
        bool commitAccepted = false;
        bool composeAccepted = false;
        bool finishAccepted = false;
        bool deleteAccepted = false;

        RunOnWorkerThread(() =>
        {
            Assert.False(platform.Dispatcher.CheckAccess());
            commitAccepted = window.OhosTextInput.CommitText("测");
            composeAccepted = window.OhosTextInput.SetComposingText("试中");
            finishAccepted = window.OhosTextInput.FinishComposingText();
            deleteAccepted = window.OhosTextInput.DeleteBackward();
        });

        Assert.True(commitAccepted);
        Assert.True(composeAccepted);
        Assert.True(finishAccepted);
        Assert.True(deleteAccepted);
        Assert.True(bridge.WakeupCount > 0);

        // Before UI thread drains dispatcher, UI state has not been mutated off-thread
        Assert.Equal(string.Empty, input.Value);

        // Drain on UI thread -> executes in exact FIFO order without triggering VerifyAccess
        int drained = platform.DrainDispatcher();
        Assert.True(drained >= 4);
        Assert.Equal("测试", input.Value);
        Assert.Equal(2, input.SelectionEnd);
    }

    [Fact]
    public void Issue313_stale_worker_ime_commits_are_dropped_after_blur_or_focus_switch()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());

        var clientA = new ThreadCheckingTextClient((OhosDispatcher)platform.Dispatcher, "A");
        var clientB = new ThreadCheckingTextClient((OhosDispatcher)platform.Dispatcher, "B");
        window.OhosTextInput.SetClient(clientA);

        // Worker thread queues commit while clientA is focused
        bool queued1 = RunOnWorkerThread(() => window.OhosTextInput.CommitText("1"));
        Assert.True(queued1);

        // Focus switches from clientA -> clientB before UI thread drains
        window.OhosTextInput.SetClient(clientB);
        platform.DrainDispatcher();
        Assert.Equal("A", clientA.Text);
        Assert.Equal("B", clientB.Text);

        // Worker thread queues commit for clientB, then clientB blurs and re-focuses clientB
        bool queued2 = RunOnWorkerThread(() => window.OhosTextInput.CommitText("2"));
        Assert.True(queued2);
        window.OhosTextInput.SetClient(null);
        window.OhosTextInput.SetClient(clientB);
        platform.DrainDispatcher();
        Assert.Equal("B", clientB.Text);

        // Fresh worker commit after refocus succeeds
        bool queued3 = RunOnWorkerThread(() => window.OhosTextInput.CommitText("3"));
        Assert.True(queued3);
        platform.DrainDispatcher();
        Assert.Equal("B3", clientB.Text);
    }

    [Fact]
    public void Issue313_worker_thread_ime_queries_read_snapshot_without_touching_client_off_thread()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());

        var client = new ThreadCheckingTextClient((OhosDispatcher)platform.Dispatcher, "你好😀世界");
        window.OhosTextInput.SetClient(client);
        Assert.True(window.OhosTextInput.HandleSetSelection(4, 4)); // after "你好😀" (2 + 2 UTF-16 units)

        // Worker thread queries must NEVER access ThreadCheckingTextClient directly
        var result = RunOnWorkerThread(() => (
            Active: window.OhosTextInput.IsActive,
            Index: window.OhosTextInput.GetTextIndexAtCursor(),
            LeftFull: window.OhosTextInput.GetLeftTextOfCursor(10),
            LeftSplitSurrogate: window.OhosTextInput.GetLeftTextOfCursor(1),
            RightFull: window.OhosTextInput.GetRightTextOfCursor(10),
            RightOne: window.OhosTextInput.GetRightTextOfCursor(1)
        ));

        Assert.True(result.Active);
        Assert.Equal(4, result.Index);
        Assert.Equal("你好😀", result.LeftFull);
        // Trailing 1 code unit of "你好😀" is a lone low surrogate -> safely trimmed to empty
        Assert.Equal(string.Empty, result.LeftSplitSurrogate);
        Assert.Equal("世界", result.RightFull);
        Assert.Equal("世", result.RightOne);

        // After blur, worker thread sees inactive snapshot
        window.OhosTextInput.SetClient(null);
        var inactive = RunOnWorkerThread(() => (
            Active: window.OhosTextInput.IsActive,
            Index: window.OhosTextInput.GetTextIndexAtCursor(),
            Left: window.OhosTextInput.GetLeftTextOfCursor(10),
            Commit: window.OhosTextInput.CommitText("x")
        ));
        Assert.False(inactive.Active);
        Assert.Equal(-1, inactive.Index);
        Assert.Equal(string.Empty, inactive.Left);
        Assert.False(inactive.Commit);
    }

    [Fact]
    public async Task Issue313_async_clipboard_paste_and_cut_return_to_ui_thread_and_respect_session()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());

        var client = new ThreadCheckingTextClient((OhosDispatcher)platform.Dispatcher, "Hello");
        window.OhosTextInput.SetClient(client);

        // Paste completes asynchronously from a background thread -> must hop back to UI thread via dispatcher
        var readTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.PendingClipboardRead = readTcs;
        var pasteTask = window.OhosTextInput.PerformContextMenuActionAsync(OhosTextMenuAction.Paste);
        Assert.False(pasteTask.IsCompleted);

        RunOnWorkerThread(() => readTcs.SetResult("World"));
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!pasteTask.IsCompleted && DateTime.UtcNow < deadline)
        {
            platform.DrainDispatcher();
            if (!pasteTask.IsCompleted)
                Thread.Sleep(5);
        }

        Assert.True(pasteTask.IsCompletedSuccessfully);
        Assert.True(await pasteTask);
        Assert.Equal("HelloWorld", client.Text);

        // Cut completes asynchronously from a background thread -> must hop back to UI thread via dispatcher
        Assert.True(window.OhosTextInput.HandleSetSelection(5, 10)); // "World"
        var writeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.PendingClipboardWrite = writeTcs;
        var cutTask = window.OhosTextInput.PerformContextMenuActionAsync(OhosTextMenuAction.Cut);
        Assert.False(cutTask.IsCompleted);

        RunOnWorkerThread(() => writeTcs.SetResult(true));
        deadline = DateTime.UtcNow.AddSeconds(2);
        while (!cutTask.IsCompleted && DateTime.UtcNow < deadline)
        {
            platform.DrainDispatcher();
            if (!cutTask.IsCompleted)
                Thread.Sleep(5);
        }

        Assert.True(cutTask.IsCompletedSuccessfully);
        Assert.True(await cutTask);
        Assert.Equal("Hello", client.Text);

        // Stale paste: blur before clipboard resolves -> paste is dropped without mutating client
        var staleReadTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.PendingClipboardRead = staleReadTcs;
        bridge.PendingClipboardWrite = null;
        var stalePasteTask = window.OhosTextInput.PerformContextMenuActionAsync(OhosTextMenuAction.Paste);
        window.OhosTextInput.SetClient(null);
        RunOnWorkerThread(() => staleReadTcs.SetResult("ShouldDrop"));
        deadline = DateTime.UtcNow.AddSeconds(2);
        while (!stalePasteTask.IsCompleted && DateTime.UtcNow < deadline)
        {
            platform.DrainDispatcher();
            if (!stalePasteTask.IsCompleted)
                Thread.Sleep(5);
        }

        Assert.True(stalePasteTask.IsCompletedSuccessfully);
        Assert.False(await stalePasteTask);
        window.OhosTextInput.SetClient(client);
        Assert.Equal("Hello", client.Text);
    }

    [Fact]
    public unsafe void Issue313_c_abi_ime_commit_from_worker_thread_succeeds_on_ui_drain()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());

        var client = new ThreadCheckingTextClient((OhosDispatcher)platform.Dispatcher, string.Empty);
        window.OhosTextInput.SetClient(client);

        OhosNativeHost.Attach(platform);
        try
        {
            byte accepted = RunOnWorkerThread(() =>
            {
                delegate* unmanaged[Cdecl]<IntPtr, int, int, byte> fnCommit = &OhosNativeHost.ImeCommit;
                byte[] utf8 = Encoding.UTF8.GetBytes("zhongwen");
                fixed (byte* p = utf8)
                    return fnCommit((IntPtr)p, utf8.Length, 1);
            });

            Assert.Equal((byte)1, accepted);
            Assert.Equal(string.Empty, client.Text);

            platform.DrainDispatcher();
            Assert.Equal("zhongwen", client.Text);
            Assert.Equal(TextInputRange.Caret(8), client.Selection);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    [Theory]
    [InlineData(48f, 180f, 1f, 20f, 0f, 0f, 1.0, 48f, 180f, 1f, 20f)]           // 原点为零、1x 密度
    [InlineData(48f, 180f, 1f, 20f, 1280f, 0f, 1.0, 1328f, 180f, 1f, 20f)]     // 嵌入式 XComponent 在 (1280, 0) px（#313 实机场景）
    [InlineData(48f, 180f, 1f, 20f, 200f, 120f, 1.5, 272f, 390f, 1.5f, 30f)]   // 窗口/组件偏移 + 1.5x 密度
    [InlineData(-10f, -5f, 0.2f, 0.2f, 0f, 0f, 1.0, 0f, 0f, 1f, 1f)]           // 负坐标钳制到 >= 0，宽高 >= 1
    public void Issue313_client_cursor_rect_maps_to_screen_physical_px_with_surface_origin(
        float localX,
        float localY,
        float localW,
        float localH,
        float originXPx,
        float originYPx,
        double density,
        float expectedX,
        float expectedY,
        float expectedW,
        float expectedH)
    {
        Rect screenRect = OhosInputMapping.ClientRectToScreenCursorPx(
            new Rect(localX, localY, localW, localH),
            new Point(originXPx, originYPx),
            density);

        Assert.Equal(expectedX, screenRect.X, precision: 3);
        Assert.Equal(expectedY, screenRect.Y, precision: 3);
        Assert.Equal(expectedW, screenRect.Width, precision: 3);
        Assert.Equal(expectedH, screenRect.Height, precision: 3);
    }

    // ---------- 8. Issue #322: Surface focus return & same-input pointer-down IME reconnect ----------

    [Fact]
    public unsafe void Issue322_surface_focus_loss_and_return_detaches_and_reattaches_ime_for_same_input()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var root = new UIRoot(platform.Dispatcher);
        root.Input.TextInputMethod = window.TextInput;

        root.Mount(new Div
        {
            Children =
            [
                new Input { Id = "A" },
                new Input { Id = "B" },
                new Input { Id = "RO", ReadOnly = true },
            ],
        });

        var container = root.RootElement.Children[0];
        var inputA = Assert.IsType<InputElement>(container.Children[0]);
        var inputRO = Assert.IsType<InputElement>(container.Children[2]);
        Assert.True(root.FocusManager.Focus(inputA));
        int showsAfterInitialFocus = bridge.ShowKeyboardCount;
        Assert.True(showsAfterInitialFocus >= 1);
        Assert.Equal(0, bridge.HideKeyboardCount);

        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<byte, void> fnFocusChanged = &OhosNativeHost.FocusChanged;

            // Worker thread queues an edit just before surface loses focus to a sibling ArkUI TextInput
            Assert.True(RunOnWorkerThread(() => window.OhosTextInput.CommitText("stale")));

            // XComponent.onBlur -> awaui_ohos_focus_changed(0): keeps managed focus on A, detaches IME, drops stale worker commit
            fnFocusChanged(0);
            Assert.True(inputA.IsFocused);
            Assert.Same(inputA, root.FocusManager.FocusedElement);
            Assert.Equal(1, bridge.HideKeyboardCount);
            platform.DrainDispatcher();
            Assert.Equal(string.Empty, inputA.Value);

            // XComponent.onFocus -> awaui_ohos_focus_changed(1): re-attaches IME even though managed focus stayed on A
            fnFocusChanged(1);
            Assert.Equal(showsAfterInitialFocus + 1, bridge.ShowKeyboardCount);

            // Fresh IME preview & commit after focus return succeeds on UI drain
            Assert.True(RunOnWorkerThread(() => window.OhosTextInput.SetComposingText("ce", 1)));
            Assert.True(RunOnWorkerThread(() => window.OhosTextInput.CommitText("测", 1)));
            platform.DrainDispatcher();
            Assert.Equal("测", inputA.Value);

            // Clicking directly back on already-focused inputA also calls ShowSoftKeyboard so native AttachNativeIme
            // can detect IME_ERR_DETACHED and re-attach even if a custom host did not wire onFocus/onBlur.
            root.Input.Click(inputA, new Point(10, 10));
            Assert.Equal(showsAfterInitialFocus + 2, bridge.ShowKeyboardCount);

            // ReadOnly input must NOT call ShowSoftKeyboard on focus return or re-click
            Assert.True(root.FocusManager.Focus(inputRO));
            int showCountBeforeRO = bridge.ShowKeyboardCount;
            fnFocusChanged(0);
            fnFocusChanged(1);
            root.Input.Click(inputRO, new Point(10, 10));
            Assert.Equal(showCountBeforeRO, bridge.ShowKeyboardCount);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    [Fact]
    public async Task Issue322_right_click_on_default_input_requests_host_edit_menu_and_respects_prevent_default()
    {
        var bridge = new TestHostBridge { ClipboardText = "0123456789" };
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var root = new UIRoot(platform.Dispatcher);
        root.Input.TextInputMethod = window.TextInput;

        root.Mount(new Div
        {
            Children =
            [
                new Input { Id = "menu" },
                new Input { Id = "custom", OnPointerDown = e => { if (e.Button == PointerButtons.Right) e.PreventDefault(); } },
            ],
        });

        var container = root.RootElement.Children[0];
        var menuInput = Assert.IsType<InputElement>(container.Children[0]);
        var customInput = Assert.IsType<InputElement>(container.Children[1]);

        static RawPointerEvent RightDown(Point pos) =>
            new(RawPointerEventType.Down, PointerType.Mouse, 1, pos, PointerButtons.Right, PointerButtons.Right, KeyModifiers.None, TimeSpan.FromMilliseconds(16));
        static RawPointerEvent RightUp(Point pos) =>
            new(RawPointerEventType.Up, PointerType.Mouse, 1, pos, PointerButtons.Right, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(32));

        // 1. Directly right-clicking an unfocused blank Input focuses it and requests host edit menu (CanPaste = true)
        root.Input.DispatchPointer(RightDown(new Point(42, 64)), menuInput);
        root.Input.DispatchPointer(RightUp(new Point(42, 64)), menuInput);
        Assert.True(menuInput.IsFocused);
        Assert.Equal(1, bridge.ShowEditMenuCount);
        Assert.NotNull(bridge.LastEditMenu);
        Assert.Equal(42f, bridge.LastEditMenu!.Value.Anchor.X);
        Assert.Equal(64f, bridge.LastEditMenu!.Value.Anchor.Y);
        Assert.True(bridge.LastEditMenu!.Value.CanPaste);
        Assert.False(bridge.LastEditMenu!.Value.CanCut);
        Assert.False(bridge.LastEditMenu!.Value.CanCopy);
        Assert.False(bridge.LastEditMenu!.Value.CanSelectAll);

        // Selecting Paste from the host menu inserts clipboard text once and hides the menu
        Assert.True(await window.OhosTextInput.PerformContextMenuActionAsync(OhosTextMenuAction.Paste));
        Assert.Equal("0123456789", menuInput.Value);
        Assert.False(window.OhosTextInput.IsEditMenuVisible);

        // 2. Right-clicking an already-focused Input with a selection preserves selection and offers Cut/Copy/Paste
        menuInput.SetSelectionRange(2, 6);
        root.Input.DispatchPointer(RightDown(new Point(50, 64)), menuInput);
        root.Input.DispatchPointer(RightUp(new Point(50, 64)), menuInput);
        Assert.Equal(2, bridge.ShowEditMenuCount);
        Assert.Equal(2, menuInput.SelectionStart);
        Assert.Equal(6, menuInput.SelectionEnd);
        Assert.True(bridge.LastEditMenu!.Value.CanCut);
        Assert.True(bridge.LastEditMenu!.Value.CanCopy);
        Assert.True(bridge.LastEditMenu!.Value.CanPaste);

        // Pressing Escape dismisses the open host edit menu
        int hideBeforeEsc = bridge.HideEditMenuCount;
        root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(48), "Escape"));
        Assert.Equal(hideBeforeEsc + 1, bridge.HideEditMenuCount);

        // 3. Right-clicking an Input wrapped with custom ContextMenu (PreventDefault on pointerdown) does NOT request host edit menu
        int showBeforeCustom = bridge.ShowEditMenuCount;
        root.Input.DispatchPointer(RightDown(new Point(20, 20)), customInput);
        root.Input.DispatchPointer(RightUp(new Point(20, 20)), customInput);
        Assert.Equal(showBeforeCustom, bridge.ShowEditMenuCount);
    }

    sealed class RecordingResizeRenderBackend : RenderBackend
    {
        public RecordingResizeTarget? LastTarget { get; private set; }
        public override string Name => "RecordingOhosGpu";
        public override BackendCapabilities Capabilities => BackendCapabilities.Gpu;
        public override RenderTarget CreateRenderTarget(NativeSurface surface) =>
            LastTarget = new RecordingResizeTarget(surface.Size, surface.Scale);
        public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale) =>
            new RecordingResizeTarget(size, scale);
    }

    sealed class RecordingResizeTarget : RenderTarget
    {
        PixelSize _size;
        double _scale;
        public RecordingResizeTarget(PixelSize size, double scale) { _size = size; _scale = scale; }
        public override PixelSize PixelSize => _size;
        public override double Scale => _scale;
        public List<(PixelSize Size, double Scale)> Resizes { get; } = new();
        public override void Resize(PixelSize size, double scale)
        {
            _size = size;
            _scale = scale;
            Resizes.Add((size, scale));
        }
        public override void Render(DisplayList content, in RenderOptions options) { }
        public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format) { }
    }

    [Theory]
    [InlineData(2560, 1440, 1.0)]  // #318 典型横向 2560x1440 @ 1x
    [InlineData(2560, 2560, 1.0)]  // 真实方形窗口 2560x2560 @ 1x
    [InlineData(1715, 964, 1.5)]   // 分数缩放横向 1715x964 @ 1.5x
    [InlineData(1440, 2560, 2.0)]  // 竖屏 1440x2560 @ 2x
    [InlineData(1080, 2400, 2.75)] // 分数缩放竖屏 1080x2400 @ 2.75x（避免 float 往返多出 1px）
    public void Issue318_ohos_surface_updates_exact_size_and_presentation_region_before_host_resize(
        int widthPx,
        int heightPx,
        double density)
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 1080, initialPixelHeight: 2340, initialDensity: 3.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        using var backend = new RecordingResizeRenderBackend();
        using var host = new UIHost(window, backend, new AwAUI.Text.Testing.TestTextEngine());

        // OnSurfaceCreated：先更新 Surface.Size 与 PresentationRegion 再触发 OnResized，UIHost 拿到精确物理像素尺寸
        window.NotifySurfaceCreated(new IntPtr(0x1111), widthPx, heightPx, density);
        Assert.Equal(new PixelSize(widthPx, heightPx), window.Surface.Size);
        Assert.Equal(new PixelSize(widthPx, heightPx), backend.LastTarget!.PixelSize);
        Assert.Equal(
            new SurfacePresentationRegion(new PixelRect(0, 0, widthPx, heightPx), SurfaceOrigin.BottomLeft, clampToSurface: true),
            window.Surface.PresentationRegion);

        // 旋转横竖屏（宽高互换）：Surface.Size、PresentationRegion 与 UIHost 渲染目标同步更新为精确物理尺寸
        window.NotifySurfaceChanged(heightPx, widthPx, density);
        Assert.Equal(new PixelSize(heightPx, widthPx), window.Surface.Size);
        Assert.Equal(new PixelSize(heightPx, widthPx), backend.LastTarget.PixelSize);
        Assert.Equal(
            new SurfacePresentationRegion(new PixelRect(0, 0, heightPx, widthPx), SurfaceOrigin.BottomLeft, clampToSurface: true),
            window.Surface.PresentationRegion);
    }

    [Fact]
    public void Issue318_ohos_window_allows_host_presentation_region_override_and_raises_releasing_before_detach()
    {
        var bridge = new TestHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 2560, initialPixelHeight: 1440, initialDensity: 1.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());

        IntPtr handle1 = new(0x2222);
        window.NotifySurfaceCreated(handle1, 2560, 1440, 1.0);
        Assert.Null(window.PresentationRegionOverride);
        Assert.Equal(
            new SurfacePresentationRegion(new PixelRect(0, 0, 2560, 1440), SurfaceOrigin.BottomLeft, clampToSurface: true),
            window.Surface.PresentationRegion);

        // 宿主显式覆盖有效呈现区域与原点（例如 TopLeft 子区域），并触发补帧请求
        window.NotifyVSync(1_000_000);
        int vsyncBefore = bridge.VSyncRequestCount;
        var customRegion = new SurfacePresentationRegion(new PixelRect(16, 24, 1280, 720), SurfaceOrigin.TopLeft, clampToSurface: false);
        window.SetPresentationRegion(customRegion);
        Assert.Equal(customRegion, window.PresentationRegionOverride);
        Assert.Equal(customRegion, window.Surface.PresentationRegion);
        Assert.Equal(vsyncBefore + 1, bridge.VSyncRequestCount);

        // 传 null 恢复默认（跟随 XComponent 物理尺寸）
        window.SetPresentationRegion(null);
        Assert.Null(window.PresentationRegionOverride);
        Assert.Equal(
            new SurfacePresentationRegion(new PixelRect(0, 0, 2560, 1440), SurfaceOrigin.BottomLeft, clampToSurface: true),
            window.Surface.PresentationRegion);

        // 销毁原生表面时必须在释放 OhNativeWindow 之前触发 NativeSurface.Releasing
        IntPtr handleObservedDuringReleasing = IntPtr.Zero;
        int releasingCount = 0;
        var ohosSurface = window.Surface.GetFeature<IOhosWindowSurface>()!;
        window.Surface.Releasing += () =>
        {
            releasingCount++;
            handleObservedDuringReleasing = ohosSurface.OhNativeWindow;
        };

        window.NotifySurfaceDestroyed();
        Assert.Equal(1, releasingCount);
        Assert.Equal(handle1, handleObservedDuringReleasing);
        Assert.Equal(IntPtr.Zero, ohosSurface.OhNativeWindow);
    }
}
