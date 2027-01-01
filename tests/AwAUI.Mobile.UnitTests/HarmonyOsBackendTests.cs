using System.Text;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

namespace AwAUI.Mobile.UnitTests;

public class HarmonyOsBackendTests
{
    sealed class MockHostBridge : OhosHostBridge
    {
        public int WakeupCount { get; private set; }
        public int VSyncRequestCount { get; private set; }
        public bool ExitCalled { get; private set; }
        public string? LastTitle { get; private set; }
        public bool? LastFullScreen { get; private set; }
        public OhosSystemBarsState? LastSystemBars { get; private set; }
        public OhosSoftKeyboardConfig? LastKeyboardConfig { get; private set; }
        public int HideKeyboardCount { get; private set; }
        public Rect? LastCursorRect { get; private set; }
        public OhosTextEditMenuRequest? LastEditMenu { get; private set; }
        public int HideEditMenuCount { get; private set; }
        public List<HapticFeedbackKind> Haptics { get; } = new();
        public List<ShareRequest> Shares { get; } = new();
        public List<Uri> LaunchedUris { get; } = new();
        public List<(string Text, bool Assertive)> Announcements { get; } = new();
        public int AccessibilityTreeChangedCount { get; private set; }
        public string? ClipboardText { get; set; }
        public string? ClipboardHtml { get; set; }
        public bool? LastDecorVisible { get; private set; }
        public bool? LastTransparentBackground { get; private set; }
        public OhosWindowBackdrop? LastBackdrop { get; private set; }
        public int DragMoveCount { get; private set; }
        public int MinimizeCount { get; private set; }
        public int MaximizeCount { get; private set; }
        public int RecoverCount { get; private set; }
        public (double Width, double Height)? LastWindowSize { get; private set; }
        public (double X, double Y)? LastWindowPosition { get; private set; }
        public bool? LastTopmost { get; private set; }
        public int ActivateCount { get; private set; }
        public CursorShape? LastCursor { get; private set; }

        public override void RequestWakeup() => WakeupCount++;
        public override void RequestVSync() => VSyncRequestCount++;
        public override void ExitApplication() => ExitCalled = true;
        public override void SetWindowTitle(string title) => LastTitle = title;
        public override void SetFullScreen(bool fullScreen) => LastFullScreen = fullScreen;
        public override void SetWindowDecorVisible(bool visible) => LastDecorVisible = visible;
        public override void SetTransparentBackground(bool transparent) => LastTransparentBackground = transparent;
        public override void SetWindowBackdrop(OhosWindowBackdrop backdrop) => LastBackdrop = backdrop;
        public override void BeginWindowDragMove() => DragMoveCount++;
        public override void MinimizeWindow() => MinimizeCount++;
        public override void MaximizeWindow() => MaximizeCount++;
        public override void RecoverWindow() => RecoverCount++;
        public override void SetWindowSize(double widthDip, double heightDip) => LastWindowSize = (widthDip, heightDip);
        public override void SetWindowPosition(double xDip, double yDip) => LastWindowPosition = (xDip, yDip);
        public override void SetWindowTopmost(bool topmost) => LastTopmost = topmost;
        public override void ActivateWindow() => ActivateCount++;
        public override void SetCursor(CursorShape shape) => LastCursor = shape;
        public override void ApplySystemBars(OhosSystemBarsState state) => LastSystemBars = state;
        public override void ShowSoftKeyboard(OhosSoftKeyboardConfig config) => LastKeyboardConfig = config;
        public override void HideSoftKeyboard() => HideKeyboardCount++;
        public override void UpdateCursorRect(Rect cursorRect) => LastCursorRect = cursorRect;
        public override void ShowTextEditMenu(OhosTextEditMenuRequest request) => LastEditMenu = request;
        public override void HideTextEditMenu() => HideEditMenuCount++;
        public override void PerformHaptics(HapticFeedbackKind kind) => Haptics.Add(kind);
        public override bool SupportsShare => true;
        public override Task<bool> ShareAsync(ShareRequest request) { Shares.Add(request); return Task.FromResult(true); }
        public override Task<bool> LaunchUriAsync(Uri uri) { LaunchedUris.Add(uri); return Task.FromResult(true); }
        public override void AnnounceAccessibility(string text, bool assertive) => Announcements.Add((text, assertive));
        public override void NotifyAccessibilityTreeChanged() => AccessibilityTreeChangedCount++;
        public override Task<string?> GetClipboardTextAsync() => Task.FromResult(ClipboardText);
        public override Task<bool> SetClipboardTextAsync(string text) { ClipboardText = text; return Task.FromResult(true); }
        public override Task<string?> GetClipboardHtmlAsync() => Task.FromResult(ClipboardHtml);
        public override Task<bool> SetClipboardHtmlAsync(string html) { ClipboardHtml = html; return Task.FromResult(true); }
        public override Task<bool> ClearClipboardAsync() { ClipboardText = null; ClipboardHtml = null; return Task.FromResult(true); }
    }

    sealed class RecordingWindowEvents : IWindowEvents, IWindowLifecycleEvents, IWindowStateEvents, IWindowMemoryPressureEvents
    {
        public List<TimeSpan> Frames { get; } = new();
        public List<(Size Size, double Scale)> Resizes { get; } = new();
        public List<RawPointerEvent> Pointers { get; } = new();
        public List<RawKeyEvent> Keys { get; } = new();
        public List<string> Texts { get; } = new();
        public List<bool> Focuses { get; } = new();
        public List<AppLifecycle> Lifecycles { get; } = new();
        public List<Thickness> SafeAreas { get; } = new();
        public List<WindowState> WindowStates { get; } = new();
        public List<bool> Activations { get; } = new();
        public int SurfaceRestoredCount { get; private set; }
        public int SurfaceLostCount { get; private set; }
        public int MemoryPressureCount { get; private set; }
        public bool CloseAllowed { get; set; } = true;
        public bool Closed { get; private set; }

        public void OnFrame(TimeSpan timestamp) => Frames.Add(timestamp);
        public void OnResized(Size clientSize, double scale) => Resizes.Add((clientSize, scale));
        public void OnPointer(in RawPointerEvent e) => Pointers.Add(e);
        public void OnKey(in RawKeyEvent e) => Keys.Add(e);
        public void OnTextInput(string text) => Texts.Add(text);
        public void OnFocusChanged(bool focused) => Focuses.Add(focused);
        public bool OnCloseRequested() => CloseAllowed;
        public void OnClosed() => Closed = true;
        public void OnSurfaceLost() => SurfaceLostCount++;
        public void OnSurfaceRestored() => SurfaceRestoredCount++;
        public void OnLifecycle(AppLifecycle state) => Lifecycles.Add(state);
        public void OnActivated(bool activated) => Activations.Add(activated);
        public void OnSafeAreaChanged(Thickness insets) => SafeAreas.Add(insets);
        public void OnWindowStateChanged(WindowState state) => WindowStates.Add(state);
        public void OnPositionChanged(Point position) { }
        public void OnMemoryPressure() => MemoryPressureCount++;
    }

    sealed class FakeTextClient : ITextInputClient
    {
        string _text;
        TextInputRange _selection;
        TextInputRange? _composition;

        public FakeTextClient(string initial = "", TextInputOptions options = default)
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
        public Rect CaretRect { get; set; } = new(10, 20, 2, 18);

        public string GetText(TextInputRange range)
        {
            var r = range.Clamp(_text.Length);
            return _text.Substring(r.Start, r.Length);
        }

        public Rect GetCaretRect() => CaretRect;
        public Rect GetTextBounds(TextInputRange range) => CaretRect;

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

    sealed class PickerHost(IReadOnlyList<StorageFile> selection) : OhosHostBridge
    {
        public bool MultipleRequested { get; private set; }

        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
        {
            MultipleRequested = options.AllowMultiple;
            return Task.FromResult(selection);
        }
    }

    // #350: exercise the managed boundary only. The native picker may grant just B,
    // even when the request permits multiple files; never infer A from prior clicks.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Picker_preserves_exactly_the_files_granted_by_the_host(bool both)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var a = new OhosStorageFile(Path.Combine(dir.FullName, "A.txt"));
            var b = new OhosStorageFile(Path.Combine(dir.FullName, "B.txt"));
            File.WriteAllText(a.Path, "sample A");
            File.WriteAllText(b.Path, "sample BB");
            var host = new PickerHost(both ? [a, b] : [b]);
            var result = await new OhosStorageProvider(host).PickFilesAsync(new() { AllowMultiple = true });
            Assert.True(host.MultipleRequested);
            Assert.Equal(PickerStatus.Ok, result.Status);
            var files = result.Value!;
            Assert.Equal(both ? new[] { a.Path, b.Path } : new[] { b.Path }, files.Select(f => f.Path));
            foreach (var file in files)
            {
                using var reader = new StreamReader(await file.OpenReadAsync());
                Assert.Equal(file.Path == a.Path ? "sample A" : "sample BB", await reader.ReadToEndAsync());
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Input_mapping_covers_touch_mouse_keys_modifiers_and_keyboard_types()
    {
        Assert.Equal(RawPointerEventType.Down, OhosInputMapping.MapTouchType(OhosTouchEventType.Down));
        Assert.Equal(RawPointerEventType.Move, OhosInputMapping.MapTouchType(OhosTouchEventType.Move));
        Assert.Equal(RawPointerEventType.Up, OhosInputMapping.MapTouchType(OhosTouchEventType.Up));
        Assert.Equal(RawPointerEventType.Cancel, OhosInputMapping.MapTouchType(OhosTouchEventType.Cancel));
        Assert.Null(OhosInputMapping.MapTouchType(OhosTouchEventType.Unknown));

        Assert.Equal(PointerType.Touch, OhosInputMapping.MapSourceTool(OhosTouchSourceTool.Finger));
        Assert.Equal(PointerType.Pen, OhosInputMapping.MapSourceTool(OhosTouchSourceTool.Pen));
        Assert.Equal(PointerType.Mouse, OhosInputMapping.MapSourceTool(OhosTouchSourceTool.Mouse));

        Assert.Equal(PhysicalKey.KeyA, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCodeA));
        Assert.Equal(PhysicalKey.KeyZ, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCodeZ));
        Assert.Equal(PhysicalKey.Digit0, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCode0));
        Assert.Equal(PhysicalKey.Digit9, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCode9));
        Assert.Equal(PhysicalKey.F1, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCodeF1));
        Assert.Equal(PhysicalKey.F12, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCodeF12));
        Assert.Equal(PhysicalKey.Enter, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCodeEnter));
        Assert.Equal(PhysicalKey.Backspace, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCodeDel));
        Assert.Equal(PhysicalKey.ArrowLeft, OhosInputMapping.MapKeyCode(OhosInputMapping.KeyCodeDpadLeft));

        Assert.Equal(
            KeyModifiers.Shift | KeyModifiers.Control,
            OhosInputMapping.MapModifiers(OhosKeyModifierFlags.Shift | OhosKeyModifierFlags.Ctrl));
        Assert.Equal(
            KeyModifiers.AltGraph,
            OhosInputMapping.MapModifiers(OhosKeyModifierFlags.Ctrl | OhosKeyModifierFlags.Alt | OhosKeyModifierFlags.AltGraph));

        Assert.Equal(OhosKeyboardType.None, OhosInputMapping.MapKeyboardType(new TextInputOptions { IsReadOnly = true }));
        Assert.Equal(OhosKeyboardType.OneTimeCode, OhosInputMapping.MapKeyboardType(new TextInputOptions(TextInputContentType.OneTimeCode)));
        Assert.Equal(OhosKeyboardType.NewPassword, OhosInputMapping.MapKeyboardType(new TextInputOptions(TextInputContentType.NewPassword)));
        Assert.Equal(OhosKeyboardType.Number, OhosInputMapping.MapKeyboardType(new TextInputOptions { InputMode = TextInputMode.Decimal }));
        Assert.Equal(OhosEnterKeyType.Search, OhosInputMapping.MapEnterKeyType(new TextInputOptions(TextInputContentType.Search)));
    }

    [Fact]
    public void Platform_exposes_all_mobile_services_and_bridges_lifecycle_and_configuration()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 1200, initialPixelHeight: 2600, initialDensity: 3.0);

        Assert.Equal("HarmonyOS", platform.Name);
        Assert.NotNull(platform.GetService<Clipboard>());
        Assert.NotNull(platform.GetService<Screens>());
        Assert.NotNull(platform.GetService<StorageProvider>());
        Assert.NotNull(platform.GetService<Launcher>());
        Assert.NotNull(platform.GetService<IBackButtonService>());
        Assert.NotNull(platform.GetService<IHapticsService>());
        Assert.NotNull(platform.GetService<IShareService>());
        Assert.True(platform.GetService<IShareService>()!.IsSupported);
        Assert.NotNull(platform.GetService<IAppActivationService>());
        Assert.NotNull(platform.GetService<ISystemBarsService>());
        Assert.NotNull(platform.GetService<PlatformSettings>());
        Assert.NotNull(platform.GetService<IAppearancePreference>());
        Assert.NotNull(platform.GetService<IReducedMotionPreference>());

        // Dispatcher cross-thread post & drain
        int ran = 0;
        platform.Dispatcher.Post(() => ran++);
        Assert.Equal(1, bridge.WakeupCount);
        Assert.Equal(1, platform.DrainDispatcher());
        Assert.Equal(1, ran);

        // Configuration updates
        bool settingsChanged = false;
        bool darkState = false;
        platform.GetService<PlatformSettings>()!.Changed += () => settingsChanged = true;
        platform.GetService<IAppearancePreference>()!.PrefersDarkChanged += v => darkState = v;
        platform.NotifyConfigurationChanged(prefersDark: true, fontScale: 1.35, prefersReducedMotion: true, highContrast: true);
        Assert.True(settingsChanged);
        Assert.True(darkState);
        Assert.Equal(1.35, platform.GetService<PlatformSettings>()!.FontScale, precision: 3);
        Assert.True(platform.GetService<IReducedMotionPreference>()!.PrefersReducedMotion);

        // Haptics, SystemBars, Deep Link Want
        platform.GetService<IHapticsService>()!.Perform(HapticFeedbackKind.Success);
        Assert.Single(bridge.Haptics, HapticFeedbackKind.Success);

        var bars = platform.GetService<ISystemBarsService>()!;
        bars.SetStatusBarStyle(SystemBarStyle.LightContent);
        bars.SetNavigationBarStyle(SystemBarStyle.DarkContent);
        Assert.Equal(SystemBarStyle.LightContent, bridge.LastSystemBars?.StatusBarStyle);
        Assert.Equal(SystemBarStyle.DarkContent, bridge.LastSystemBars?.NavigationBarStyle);

        AppActivationArgs? activated = null;
        var activation = platform.GetService<IAppActivationService>()!;
        activation.Activated += a => activated = a;
        platform.NotifyWantUri("awaui://demo/item?id=42");
        Assert.NotNull(activation.InitialActivation);
        Assert.Equal("awaui://demo/item?id=42", activated?.Uri?.ToString());

        platform.Exit();
        Assert.True(bridge.ExitCalled);
    }

    [Fact]
    public async Task Window_handles_surface_framebuffer_vsync_input_safe_area_and_back_button()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 1080, initialPixelHeight: 2400, initialDensity: 3.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "HarmonyDemo" });
        var events = new RecordingWindowEvents();
        window.Events = events;
        window.Show();

        Assert.Equal("HarmonyDemo", bridge.LastTitle);

        // Surface exposes both IOhosWindowSurface (for GLES) and IFramebufferSurface (for Software)
        var ohosSurface = window.Surface.GetFeature<IOhosWindowSurface>();
        var fbSurface = window.Surface.GetFeature<IFramebufferSurface>();
        Assert.NotNull(ohosSurface);
        Assert.NotNull(fbSurface);
        Assert.Equal(IntPtr.Zero, ohosSurface!.OhNativeWindow);

        IntPtr fakeWindowPtr = new(0x12345678);
        window.NotifySurfaceCreated(fakeWindowPtr, 1200, 2400, 3.0);
        Assert.Equal(fakeWindowPtr, ohosSurface.OhNativeWindow);
        Assert.Equal(1, events.SurfaceRestoredCount);
        Assert.Equal(new Size(400, 800), window.ClientSize);
        Assert.Equal(3.0, window.RenderScale);

        // Software fallback lock works cleanly without native libnative_window.so
        using (var locked = fbSurface!.Lock())
        {
            Assert.NotEqual(IntPtr.Zero, locked.Address);
            Assert.Equal(new PixelSize(1200, 2400), locked.Size);
            Assert.Equal(1200 * 4, locked.RowBytes);
        }

        // VSync request & frame dispatch
        window.RequestFrame();
        Assert.True(bridge.VSyncRequestCount >= 1);
        window.NotifyVSync(16_666_600);
        Assert.Single(events.Frames);

        // Touch & Mouse & Key events
        window.NotifyTouch(OhosTouchEventType.Down, OhosTouchSourceTool.Finger, 1, 300f, 600f, 0.8f, 1_000_000);
        Assert.Single(events.Pointers);
        Assert.Equal(new Point(100, 200), events.Pointers[0].Position);
        Assert.Equal(PointerType.Touch, events.Pointers[0].Device);

        window.NotifyMouse(OhosMouseEventAction.Press, OhosMouseEventButton.Right, OhosMouseEventButton.Right, 90f, 150f, OhosKeyModifierFlags.Ctrl, 2_000_000);
        Assert.Equal(2, events.Pointers.Count);
        Assert.Equal(PointerButtons.Right, events.Pointers[1].ChangedButton);
        Assert.Equal(KeyModifiers.Control, events.Pointers[1].Modifiers);

        // Safe area + soft keyboard avoidance updates both window and Screens.WorkingArea
        window.NotifySafeAreaChanged(leftPx: 0, topPx: 120, rightPx: 0, bottomPx: 90, keyboardHeightPx: 900);
        Assert.Equal(new Thickness(0, 40, 0, 300), window.SafeAreaInsets);
        Assert.Equal(new Rect(0, 40, 400, 460), platform.Screens!.Primary.WorkingArea);

        // Back button routes to IBackButtonService first
        int backCalls = 0;
        platform.GetService<IBackButtonService>()!.BackRequested += () => backCalls++;
        Assert.True(window.HandleBackPressed());
        Assert.Equal(1, backCalls);

        // Memory pressure & surface destroy
        window.NotifyMemoryPressure(OhosMemoryLevel.Critical);
        Assert.Equal(1, events.MemoryPressureCount);
        window.NotifySurfaceDestroyed();
        Assert.Equal(IntPtr.Zero, ohosSurface.OhNativeWindow);
        Assert.Equal(1, events.SurfaceLostCount);

        // Launcher validates URI whitelist
        Assert.False(await platform.Launcher!.LaunchUriAsync(new Uri("javascript:alert(1)")));
        Assert.True(await platform.Launcher.LaunchUriAsync(new Uri("https://example.com")));
        Assert.Single(bridge.LaunchedUris);
    }

    [Fact]
    public async Task TextInput_supports_ime_composition_readonly_password_and_context_menu()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var events = new RecordingWindowEvents();
        window.Events = events;
        var ime = window.OhosTextInput;

        // Normal editable text client
        var client = new FakeTextClient("Hello", new TextInputOptions(TextInputContentType.Text));
        ime.SetClient(client);
        Assert.True(ime.IsActive);
        Assert.Equal(OhosKeyboardType.Text, bridge.LastKeyboardConfig?.KeyboardType);

        // Composition & commit
        Assert.True(ime.SetComposingText("ni", 1));
        Assert.Equal("Helloni", client.Text);
        Assert.Equal(new TextInputRange(5, 7), client.Composition);
        Assert.True(ime.CommitText("你", 1));
        Assert.Equal("Hello你", client.Text);
        Assert.Null(client.Composition);

        // Delete backward removes grapheme cluster (including emoji)
        Assert.True(ime.CommitText("👨‍👩‍👧", 1));
        Assert.True(ime.DeleteBackward());
        Assert.Equal("Hello你", client.Text);

        // Context menu SelectAll / Copy / Cut / Paste
        ime.ShowContextMenu(new Rect(10, 10, 80, 24));
        Assert.True(ime.IsEditMenuVisible);
        Assert.True(bridge.LastEditMenu?.CanSelectAll);
        Assert.True(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.SelectAll));
        Assert.Equal(new TextInputRange(0, client.Length), client.Selection);

        Assert.True(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.Copy));
        Assert.Equal("Hello你", bridge.ClipboardText);

        Assert.True(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.Cut));
        Assert.Equal(string.Empty, client.Text);

        Assert.True(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.Paste));
        Assert.Equal("Hello你", client.Text);

        // ReadOnly client hides keyboard and blocks mutation while allowing Copy
        var roClient = new FakeTextClient("ReadOnly", new TextInputOptions { IsReadOnly = true });
        roClient.Selection = new TextInputRange(0, 8);
        ime.SetClient(roClient);
        Assert.True(bridge.HideKeyboardCount >= 1);
        Assert.False(ime.CommitText("X"));
        Assert.False(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.Cut));
        Assert.False(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.Paste));
        Assert.True(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.Copy));
        Assert.Equal("ReadOnly", bridge.ClipboardText);

        // Password client blocks Copy/Cut and bypasses composition
        var pwClient = new FakeTextClient("secret", new TextInputOptions(TextInputContentType.Password));
        pwClient.Selection = new TextInputRange(0, 6);
        ime.SetClient(pwClient);
        Assert.False(await ime.PerformContextMenuActionAsync(OhosTextMenuAction.Copy));
        Assert.True(ime.SetComposingText("1", 1));
        Assert.Null(pwClient.Composition);
        Assert.Equal("1", pwClient.Text);
    }

    [Fact]
    public void Accessibility_bridge_maps_nodes_hit_tests_live_regions_and_actions()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var a11y = window.OhosAccessibility;

        AccessibilityActionRequest? lastRequest = null;
        a11y.ActionRequested += req => lastRequest = req;

        var snapshot = new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[]
            {
                new AccessibilityNodeSnapshot
                {
                    Id = "root",
                    Role = "region",
                    Bounds = new Rect(0, 0, 400, 800),
                    ChildIds = new[] { "btn1", "status1" },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "btn1",
                    ParentId = "root",
                    Role = "button",
                    Name = "提交",
                    Bounds = new Rect(20, 100, 120, 44),
                    States = new[] { "focusable" },
                    Actions = new[] { AccessibilityActionKind.Invoke },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "status1",
                    ParentId = "root",
                    Role = "status",
                    Value = "已保存",
                    LiveRegion = AccessibilityPoliteness.Assertive,
                    Bounds = new Rect(20, 180, 200, 30),
                },
            },
        };

        a11y.Update(snapshot);
        Assert.Equal(1, bridge.AccessibilityTreeChangedCount);
        Assert.Single(bridge.Announcements);
        Assert.Equal(("已保存", true), bridge.Announcements[0]);

        long hitBtn = a11y.HitTestElementId(50, 120);
        var info = a11y.FindNodeByElementId(hitBtn);
        Assert.NotNull(info);
        Assert.Equal("Button", info!.ComponentType);
        Assert.Equal("提交", info.Name);
        Assert.True(info.IsClickable);

        Assert.True(a11y.PerformAction(hitBtn, AccessibilityActionKind.Invoke));
        Assert.Equal("btn1", lastRequest?.NodeId);
        Assert.Equal(AccessibilityActionKind.Invoke, lastRequest?.Action);
    }

    [Fact]
    public unsafe void Native_host_c_abi_exports_forward_events_to_active_window()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var events = new RecordingWindowEvents();
        window.Events = events;
        var client = new FakeTextClient();
        window.OhosTextInput.SetClient(client);

        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<IntPtr, int, int, double, void> fnSurfaceCreated = &OhosNativeHost.SurfaceCreated;
            delegate* unmanaged[Cdecl]<int, int, long, float, float, float, long, byte, void> fnTouch = &OhosNativeHost.Touch;
            delegate* unmanaged[Cdecl]<IntPtr, int, int, byte> fnImeCommit = &OhosNativeHost.ImeCommit;
            delegate* unmanaged[Cdecl]<byte> fnImeDeleteBackward = &OhosNativeHost.ImeDeleteBackward;

            fnSurfaceCreated(new IntPtr(0x99), 900, 1800, 3.0);
            Assert.Equal(new Size(300, 600), window.ClientSize);

            fnTouch((int)OhosTouchEventType.Down, (int)OhosTouchSourceTool.Finger, 7, 150f, 300f, 1.0f, 5_000_000, 0);
            Assert.Single(events.Pointers);
            Assert.Equal(new Point(50, 100), events.Pointers[0].Position);

            byte[] utf8 = Encoding.UTF8.GetBytes("鸿蒙");
            fixed (byte* p = utf8)
            {
                Assert.Equal((byte)1, fnImeCommit((IntPtr)p, utf8.Length, 1));
            }
            Assert.Equal("鸿蒙", client.Text);
            Assert.Equal((byte)1, fnImeDeleteBackward());
            Assert.Equal("鸿", client.Text);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    [Fact]
    public void Window_chrome_borderless_transparency_backdrop_cursor_and_pc_controls()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 2560, initialPixelHeight: 1600, initialDensity: 2.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions
        {
            Title = "PC Window",
            Decorations = WindowDecorations.None,
            TransparentBackground = true,
            Topmost = true,
            Position = new Point(120, 80),
        });
        var events = new RecordingWindowEvents();
        window.Events = events;

        // Options applied on construction
        Assert.Equal(WindowDecorations.None, window.Decorations);
        Assert.True(window.TransparentBackground);
        Assert.Equal(false, bridge.LastDecorVisible);
        Assert.Equal(true, bridge.LastTransparentBackground);
        Assert.Equal(true, bridge.LastTopmost);
        Assert.True(window.Topmost);
        Assert.Equal((120.0, 80.0), bridge.LastWindowPosition);
        Assert.Equal(new Point(120, 80), window.Position);

        // IWindowChrome feature
        var chrome = window.GetFeature<IWindowChrome>();
        Assert.NotNull(chrome);
        Assert.False(chrome!.IsMaximized);

        chrome.BeginDragMove();
        Assert.Equal(1, bridge.DragMoveCount);

        chrome.ToggleMaximize();
        Assert.True(chrome.IsMaximized);
        Assert.Equal(WindowState.Maximized, window.WindowState);
        Assert.Equal(1, bridge.MaximizeCount);
        Assert.Contains(WindowState.Maximized, events.WindowStates);

        chrome.ToggleMaximize();
        Assert.False(chrome.IsMaximized);
        Assert.Equal(WindowState.Normal, window.WindowState);
        Assert.Equal(1, bridge.RecoverCount);

        chrome.Minimize();
        Assert.Equal(WindowState.Minimized, window.WindowState);
        Assert.Equal(1, bridge.MinimizeCount);

        // FullScreen transition & recovery
        window.SetWindowState(WindowState.FullScreen);
        Assert.Equal(WindowState.FullScreen, window.WindowState);
        Assert.Equal(true, bridge.LastFullScreen);

        window.SetWindowState(WindowState.Normal);
        Assert.Equal(WindowState.Normal, window.WindowState);
        Assert.Equal(false, bridge.LastFullScreen);

        // Backdrop glass
        Assert.Equal(OhosWindowBackdrop.None, window.WindowBackdrop);
        window.SetWindowBackdrop(OhosWindowBackdrop.RegularGlass);
        Assert.Equal(OhosWindowBackdrop.RegularGlass, window.WindowBackdrop);
        Assert.Equal(OhosWindowBackdrop.RegularGlass, bridge.LastBackdrop);

        window.SetWindowBackdrop(OhosWindowBackdrop.ImmersiveGlass);
        Assert.Equal(OhosWindowBackdrop.ImmersiveGlass, window.WindowBackdrop);
        Assert.Equal(OhosWindowBackdrop.ImmersiveGlass, bridge.LastBackdrop);

        // Cursor, resize, position, topmost, activate
        window.SetCursor(CursorShape.Hand);
        Assert.Equal(CursorShape.Hand, bridge.LastCursor);
        window.SetCursor(CursorShape.ResizeHorizontal);
        Assert.Equal(CursorShape.ResizeHorizontal, bridge.LastCursor);

        window.SetClientSize(new Size(1024, 768));
        Assert.Equal((1024.0, 768.0), bridge.LastWindowSize);

        window.SetPosition(new Point(200, 150));
        Assert.Equal((200.0, 150.0), bridge.LastWindowPosition);
        Assert.Equal(new Point(200, 150), window.Position);

        window.Topmost = false;
        Assert.Equal(false, bridge.LastTopmost);
        Assert.False(window.Topmost);

        window.Activate();
        Assert.Equal(1, bridge.ActivateCount);

        // Host-driven state change, close interception & title button rect
        window.NotifyWindowStateChanged(WindowState.Maximized);
        Assert.True(chrome.IsMaximized);

        events.CloseAllowed = false;
        Assert.True(window.NotifyCloseRequested()); // cancelled = true
        events.CloseAllowed = true;
        Assert.False(window.NotifyCloseRequested()); // allowed -> cancelled = false

        Rect? receivedRect = null;
        window.TitleButtonRectChanged += r => receivedRect = r;
        window.NotifyTitleButtonRectChanged(leftPx: 2200, topPx: 16, widthPx: 320, heightPx: 72);
        Assert.Equal(new Rect(1100, 8, 160, 36), window.TitleButtonRect);
        Assert.Equal(new Rect(1100, 8, 160, 36), receivedRect);
    }

    [Fact]
    public void Device_type_switches_pointer_capability_and_scrollbar_style_for_two_in_one()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var settings = platform.GetService<PlatformSettings>()!;

        // Default Phone -> Coarse / Overlay
        Assert.Equal(OhosDeviceType.Phone, platform.DeviceType);
        Assert.Equal(PointerCapability.Coarse, settings.PrimaryPointerCapability);
        Assert.Equal(ScrollbarStyle.Overlay, window.PreferredScrollbarStyle);
        Assert.Equal(ScrollEdgeEffect.Elastic, window.PreferredScrollEdgeEffect);

        int settingsChanges = 0;
        OhosDeviceType? notifiedDevice = null;
        settings.Changed += () => settingsChanges++;
        platform.DeviceTypeChanged += dt => notifiedDevice = dt;

        // Tablet stays Coarse / Overlay
        platform.NotifyDeviceTypeChanged(OhosDeviceType.Tablet);
        Assert.Equal(OhosDeviceType.Tablet, platform.DeviceType);
        Assert.Equal(OhosDeviceType.Tablet, notifiedDevice);
        Assert.Equal(PointerCapability.Coarse, settings.PrimaryPointerCapability);
        Assert.Equal(ScrollbarStyle.Overlay, window.PreferredScrollbarStyle);
        Assert.Equal(0, settingsChanges);

        // TwoInOne switches to Fine / Classic
        platform.NotifyDeviceTypeChanged(OhosDeviceType.TwoInOne);
        Assert.Equal(OhosDeviceType.TwoInOne, platform.DeviceType);
        Assert.Equal(PointerCapability.Fine, settings.PrimaryPointerCapability);
        Assert.Equal(ScrollbarStyle.Classic, window.PreferredScrollbarStyle);
        Assert.Equal(1, settingsChanges);

        // Switching back to Phone reverts to Coarse / Overlay
        platform.NotifyDeviceTypeChanged(OhosDeviceType.Phone);
        Assert.Equal(PointerCapability.Coarse, settings.PrimaryPointerCapability);
        Assert.Equal(ScrollbarStyle.Overlay, window.PreferredScrollbarStyle);
        Assert.Equal(2, settingsChanges);
    }

    [Fact]
    public void Physical_keyboard_text_mapping_key_events_and_mouse_hover_leave()
    {
        // Letters with Shift / CapsLock
        Assert.Equal("a", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.None, capsLock: false));
        Assert.Equal("A", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.Shift, capsLock: false));
        Assert.Equal("A", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.None, capsLock: true));
        Assert.Equal("a", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.Shift, capsLock: true));
        Assert.Equal("z", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeZ, OhosKeyModifierFlags.None, capsLock: false));

        // Digits & shifted symbols
        Assert.Equal("1", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCode0 + 1, OhosKeyModifierFlags.None, false));
        Assert.Equal("!", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCode0 + 1, OhosKeyModifierFlags.Shift, false));
        Assert.Equal("@", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCode0 + 2, OhosKeyModifierFlags.Shift, false));
        Assert.Equal(")", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCode0, OhosKeyModifierFlags.Shift, false));

        // Punctuation, space & numpad
        Assert.Equal(" ", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeSpace, OhosKeyModifierFlags.None, false));
        Assert.Equal("-", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeMinus, OhosKeyModifierFlags.None, false));
        Assert.Equal("_", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeMinus, OhosKeyModifierFlags.Shift, false));
        Assert.Equal("?", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeSlash, OhosKeyModifierFlags.Shift, false));
        Assert.Equal("5", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeNumpad0 + 5, OhosKeyModifierFlags.None, false));
        Assert.Equal("+", OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeNumpadAdd, OhosKeyModifierFlags.None, false));

        // Command modifier suppression & non-printable keys
        Assert.Null(OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeA + 2, OhosKeyModifierFlags.Ctrl, false)); // Ctrl+C
        Assert.Null(OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.Alt, false));
        Assert.Null(OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.Meta, false));
        Assert.Null(OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeEnter, OhosKeyModifierFlags.None, false));
        Assert.Null(OhosInputMapping.TryMapKeyToText(OhosInputMapping.KeyCodeEscape, OhosKeyModifierFlags.None, false));

        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 1000, initialPixelHeight: 800, initialDensity: 2.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var events = new RecordingWindowEvents();
        window.Events = events;

        // Key down emits RawKeyEvent with LogicalKey + OnTextInput
        Assert.True(window.NotifyKey(OhosKeyAction.Down, OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.None, false, 1_000, capsLock: true));
        Assert.Single(events.Keys);
        Assert.Equal("A", events.Keys[0].LogicalKey);
        Assert.Single(events.Texts);
        Assert.Equal("A", events.Texts[0]);

        // Key up does NOT emit OnTextInput
        Assert.True(window.NotifyKey(OhosKeyAction.Up, OhosInputMapping.KeyCodeA, OhosKeyModifierFlags.None, false, 2_000, capsLock: true));
        Assert.Single(events.Texts);

        // Ctrl+C populates LogicalKey ("c") but suppresses OnTextInput
        Assert.True(window.NotifyKey(OhosKeyAction.Down, OhosInputMapping.KeyCodeA + 2, OhosKeyModifierFlags.Ctrl, false, 3_000));
        Assert.Equal("c", events.Keys[2].LogicalKey);
        Assert.Single(events.Texts);

        // Mouse hover enter & leave
        window.NotifyMouseHover(entered: true, physicalX: 200f, physicalY: 100f, timestampNanoseconds: 4_000_000);
        window.NotifyMouseHover(entered: false, physicalX: 200f, physicalY: 100f, timestampNanoseconds: 5_000_000);
        Assert.Equal(2, events.Pointers.Count);
        Assert.Equal(RawPointerEventType.Enter, events.Pointers[0].Type);
        Assert.Equal(new Point(100, 50), events.Pointers[0].Position);
        Assert.Equal(RawPointerEventType.Leave, events.Pointers[1].Type);
        Assert.Equal(PointerType.Mouse, events.Pointers[1].Device);
    }

    [Fact]
    public unsafe void Native_host_expanded_c_abi_exports_work_end_to_end()
    {
        var bridge = new MockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 1200, initialPixelHeight: 2400, initialDensity: 2.0);
        var window = (OhosWindow)platform.CreateWindow(new WindowOptions());
        var events = new RecordingWindowEvents();
        window.Events = events;

        var client = new FakeTextClient("ab", new TextInputOptions(TextInputContentType.Text));
        client.Selection = TextInputRange.Caret(1); // between 'a' and 'b'
        window.OhosTextInput.SetClient(client);

        AccessibilityActionRequest? lastA11yAction = null;
        window.OhosAccessibility.ActionRequested += req => lastA11yAction = req;
        window.OhosAccessibility.Update(new AccessibilitySnapshot
        {
            Version = 1,
            RootId = "root",
            Nodes = new[]
            {
                new AccessibilityNodeSnapshot
                {
                    Id = "root",
                    Role = "region",
                    Bounds = new Rect(0, 0, 600, 1200),
                    ChildIds = new[] { "btn" },
                },
                new AccessibilityNodeSnapshot
                {
                    Id = "btn",
                    ParentId = "root",
                    Role = "button",
                    Name = "OK",
                    Bounds = new Rect(50, 50, 100, 40),
                    Actions = new[] { AccessibilityActionKind.Invoke },
                },
            },
        });

        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<byte, float, float, long, void> fnMouseHover = &OhosNativeHost.MouseHover;
            delegate* unmanaged[Cdecl]<int, int, int, byte, byte, long, byte> fnKeyEx = &OhosNativeHost.KeyEx;
            delegate* unmanaged[Cdecl]<byte> fnImeDeleteForward = &OhosNativeHost.ImeDeleteForward;
            delegate* unmanaged[Cdecl]<IntPtr, int, int, byte> fnImeComposing = &OhosNativeHost.ImeComposing;
            delegate* unmanaged[Cdecl]<byte> fnImeFinishComposing = &OhosNativeHost.ImeFinishComposing;
            delegate* unmanaged[Cdecl]<int, byte> fnImeEditorAction = &OhosNativeHost.ImeEditorAction;
            delegate* unmanaged[Cdecl]<int, byte> fnImeTextMenuAction = &OhosNativeHost.ImeTextMenuAction;
            delegate* unmanaged[Cdecl]<byte, double, byte, byte, void> fnConfigChanged = &OhosNativeHost.ConfigChanged;
            delegate* unmanaged[Cdecl]<int, void> fnDeviceType = &OhosNativeHost.DeviceType;
            delegate* unmanaged[Cdecl]<int, void> fnWindowState = &OhosNativeHost.WindowStateChanged;
            delegate* unmanaged[Cdecl]<byte, void> fnWindowActivated = &OhosNativeHost.WindowActivated;
            delegate* unmanaged[Cdecl]<byte> fnCloseRequested = &OhosNativeHost.CloseRequested;
            delegate* unmanaged[Cdecl]<IntPtr, int, void> fnActivationUri = &OhosNativeHost.ActivationUri;
            delegate* unmanaged[Cdecl]<double, double, double, double, void> fnTitleButtonRect = &OhosNativeHost.TitleButtonRect;
            delegate* unmanaged[Cdecl]<float, float, int> fnA11yHitTest = &OhosNativeHost.AccessibilityHitTest;
            delegate* unmanaged[Cdecl]<int, int, byte> fnA11yPerformAction = &OhosNativeHost.AccessibilityPerformAction;

            // Mouse hover leave
            fnMouseHover(0, 100f, 80f, 1_000_000);
            Assert.Single(events.Pointers);
            Assert.Equal(RawPointerEventType.Leave, events.Pointers[0].Type);
            Assert.Equal(new Point(50, 40), events.Pointers[0].Position);

            // KeyEx with CapsLock=1
            Assert.Equal((byte)1, fnKeyEx((int)OhosKeyAction.Down, OhosInputMapping.KeyCodeA, 0, 1, 0, 2_000_000));
            Assert.Single(events.Keys);
            Assert.Equal("A", events.Keys[0].LogicalKey);
            Assert.Single(events.Texts, "A");

            // IME delete forward, composing, finish composing, editor action, text menu action
            Assert.Equal((byte)1, fnImeDeleteForward());
            Assert.Equal("a", client.Text);

            byte[] comp = Encoding.UTF8.GetBytes("hi");
            fixed (byte* p = comp)
            {
                Assert.Equal((byte)1, fnImeComposing((IntPtr)p, comp.Length, 1));
            }
            Assert.NotNull(client.Composition);
            Assert.Equal((byte)1, fnImeFinishComposing());
            Assert.Null(client.Composition);
            Assert.Equal("ahi", client.Text);

            Assert.Equal((byte)1, fnImeEditorAction((int)OhosEnterKeyType.Done));
            Assert.Contains(events.Keys, k => k.Key == PhysicalKey.Enter);

            Assert.Equal((byte)1, fnImeTextMenuAction((int)OhosTextMenuAction.SelectAll));
            Assert.Equal(new TextInputRange(0, 3), client.Selection);
            Assert.Equal((byte)1, fnImeTextMenuAction((int)OhosTextMenuAction.Copy));
            Assert.Equal("ahi", bridge.ClipboardText);

            // Config changed
            fnConfigChanged(1, 1.5, 1, 1);
            Assert.True(platform.GetService<IAppearancePreference>()!.PrefersDark);
            Assert.Equal(1.5, platform.GetService<PlatformSettings>()!.FontScale, precision: 3);
            Assert.True(platform.GetService<IReducedMotionPreference>()!.PrefersReducedMotion);
            Assert.True(platform.GetService<PlatformSettings>()!.HighContrast);

            // Device type
            fnDeviceType((int)OhosDeviceType.TwoInOne);
            Assert.Equal(OhosDeviceType.TwoInOne, platform.DeviceType);
            Assert.Equal(PointerCapability.Fine, platform.GetService<PlatformSettings>()!.PrimaryPointerCapability);
            Assert.Equal(ScrollbarStyle.Classic, window.PreferredScrollbarStyle);

            // Window state & activation
            fnWindowState((int)WindowState.Maximized);
            Assert.Equal(WindowState.Maximized, window.WindowState);

            fnWindowActivated(0);
            Assert.False(window.IsActive);
            Assert.Single(events.Activations, false);

            // Close interception
            events.CloseAllowed = false;
            Assert.Equal((byte)1, fnCloseRequested());
            events.CloseAllowed = true;
            Assert.Equal((byte)0, fnCloseRequested());

            // Activation URI
            byte[] uriBytes = Encoding.UTF8.GetBytes("awaui://open/doc?id=99");
            fixed (byte* p = uriBytes)
            {
                fnActivationUri((IntPtr)p, uriBytes.Length);
            }
            Assert.Equal("awaui://open/doc?id=99", platform.GetService<IAppActivationService>()!.InitialActivation?.Uri?.ToString());

            // Title button rect (physical px -> DIPs at scale 2.0)
            fnTitleButtonRect(1000, 12, 180, 64);
            Assert.Equal(new Rect(500, 6, 90, 32), window.TitleButtonRect);

            // Accessibility hit test (physical px (160, 140) -> DIP (80, 70) hits "btn") & perform action
            int hitId = fnA11yHitTest(160f, 140f);
            Assert.True(hitId > 0);
            Assert.Equal((byte)1, fnA11yPerformAction(hitId, (int)AccessibilityActionKind.Invoke));
            Assert.Equal("btn", lastA11yAction?.NodeId);
            Assert.Equal(AccessibilityActionKind.Invoke, lastA11yAction?.Action);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }
}
