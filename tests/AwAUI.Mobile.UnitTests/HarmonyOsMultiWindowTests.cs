using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;

// OhosNativeHost holds process-global active platform state shared with HarmonyOsBackendTests.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AwAUI.Mobile.UnitTests;

public class HarmonyOsMultiWindowTests
{
    sealed class MultiWindowMockHostBridge : OhosHostBridge
    {
        public List<OhosSubWindowRequest> CreatedSubWindows { get; } = new();
        public List<int> DestroyedSubWindows { get; } = new();
        public List<(int WindowId, bool Visible)> DecorCalls { get; } = new();
        public List<(int WindowId, bool Transparent)> TransparentCalls { get; } = new();
        public List<(int WindowId, OhosWindowBackdrop Backdrop)> BackdropCalls { get; } = new();
        public List<(int WindowId, double RadiusDip)> CornerRadiusCalls { get; } = new();
        public List<(int WindowId, double RadiusPx)> ShadowRadiusCalls { get; } = new();
        public List<int> DragMoveCalls { get; } = new();
        public List<int> MinimizeCalls { get; } = new();
        public List<int> MaximizeCalls { get; } = new();
        public List<int> RecoverCalls { get; } = new();
        public List<(int WindowId, string Title)> TitleCalls { get; } = new();
        public List<(int WindowId, double Width, double Height)> SizeCalls { get; } = new();
        public List<(int WindowId, double X, double Y)> PositionCalls { get; } = new();
        public List<(int WindowId, bool Topmost)> TopmostCalls { get; } = new();
        public List<int> ActivateCalls { get; } = new();
        public List<(int WindowId, CursorShape Shape)> CursorCalls { get; } = new();
        public int ApplySystemBarsCount { get; private set; }
        public List<bool> FullScreenCalls { get; } = new();

        public override void ApplySystemBars(OhosSystemBarsState state) => ApplySystemBarsCount++;
        public override void SetFullScreen(bool fullScreen) => FullScreenCalls.Add(fullScreen);

        public override void CreateSubWindow(OhosSubWindowRequest request) => CreatedSubWindows.Add(request);
        public override void DestroySubWindow(int windowId) => DestroyedSubWindows.Add(windowId);
        public override void SetWindowDecorVisible(int windowId, bool visible) => DecorCalls.Add((windowId, visible));
        public override void SetTransparentBackground(int windowId, bool transparent) => TransparentCalls.Add((windowId, transparent));
        public override void SetWindowBackdrop(int windowId, OhosWindowBackdrop backdrop) => BackdropCalls.Add((windowId, backdrop));
        public override void SetWindowCornerRadius(int windowId, double radiusDip) => CornerRadiusCalls.Add((windowId, radiusDip));
        public override void SetWindowShadowRadius(int windowId, double radiusPx) => ShadowRadiusCalls.Add((windowId, radiusPx));
        public override void BeginWindowDragMove(int windowId) => DragMoveCalls.Add(windowId);
        public override void MinimizeWindow(int windowId) => MinimizeCalls.Add(windowId);
        public override void MaximizeWindow(int windowId) => MaximizeCalls.Add(windowId);
        public override void RecoverWindow(int windowId) => RecoverCalls.Add(windowId);
        public override void SetWindowTitle(int windowId, string title) => TitleCalls.Add((windowId, title));
        public override void SetWindowSize(int windowId, double widthDip, double heightDip) => SizeCalls.Add((windowId, widthDip, heightDip));
        public override void SetWindowPosition(int windowId, double xDip, double yDip) => PositionCalls.Add((windowId, xDip, yDip));
        public override void SetWindowTopmost(int windowId, bool topmost) => TopmostCalls.Add((windowId, topmost));
        public override void ActivateWindow(int windowId) => ActivateCalls.Add(windowId);
        public override void SetCursor(int windowId, CursorShape shape) => CursorCalls.Add((windowId, shape));
    }

    sealed class LegacySingleWindowBridge : OhosHostBridge
    {
        public string? LastTitle { get; private set; }
        public OhosWindowBackdrop? LastBackdrop { get; private set; }
        public int DragMoveCount { get; private set; }
        public CursorShape? LastCursor { get; private set; }

        public override void SetWindowTitle(string title) => LastTitle = title;
        public override void SetWindowBackdrop(OhosWindowBackdrop backdrop) => LastBackdrop = backdrop;
        public override void BeginWindowDragMove() => DragMoveCount++;
        public override void SetCursor(CursorShape shape) => LastCursor = shape;
    }

    sealed class RecordingWindowEvents : IWindowEvents, IWindowLifecycleEvents, IWindowStateEvents
    {
        public List<TimeSpan> Frames { get; } = new();
        public List<(Size Size, double Scale)> Resizes { get; } = new();
        public List<RawPointerEvent> Pointers { get; } = new();
        public List<RawKeyEvent> Keys { get; } = new();
        public List<string> Texts { get; } = new();
        public List<bool> Activations { get; } = new();
        public List<WindowState> WindowStates { get; } = new();
        public int SurfaceRestoredCount { get; private set; }
        public int SurfaceLostCount { get; private set; }
        public bool CloseAllowed { get; set; } = true;
        public int CloseRequestedCount { get; private set; }
        public bool Closed { get; private set; }

        public void OnFrame(TimeSpan timestamp) => Frames.Add(timestamp);
        public void OnResized(Size clientSize, double scale) => Resizes.Add((clientSize, scale));
        public void OnPointer(in RawPointerEvent e) => Pointers.Add(e);
        public void OnKey(in RawKeyEvent e) => Keys.Add(e);
        public void OnTextInput(string text) => Texts.Add(text);
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested()
        {
            CloseRequestedCount++;
            return CloseAllowed;
        }
        public void OnClosed() => Closed = true;
        public void OnSurfaceLost() => SurfaceLostCount++;
        public void OnSurfaceRestored() => SurfaceRestoredCount++;
        public void OnLifecycle(AppLifecycle state) { }
        public void OnActivated(bool activated) => Activations.Add(activated);
        public void OnSafeAreaChanged(Thickness insets) { }
        public void OnWindowStateChanged(WindowState state) => WindowStates.Add(state);
        public void OnPositionChanged(Point position) { }
    }

    [Fact]
    public void MultiWindow_creates_tracks_owns_and_destroys_subwindows()
    {
        var bridge = new MultiWindowMockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 2560, initialPixelHeight: 1600, initialDensity: 2.0);

        Assert.Null(platform.MainWindow);
        Assert.Null(platform.CurrentWindow);
        Assert.Empty(platform.Windows);

        var main = (OhosWindow)platform.CreateWindow(new WindowOptions
        {
            Title = "Main App",
            Size = new Size(1200, 800),
        });

        Assert.Equal(0, main.WindowId);
        Assert.False(main.IsSubWindow);
        Assert.Null(main.OwnerWindow);
        Assert.Same(main, platform.MainWindow);
        Assert.Same(main, platform.CurrentWindow);
        Assert.Same(main, platform.FindWindow(0));
        Assert.Single(platform.Windows);
        Assert.Empty(bridge.CreatedSubWindows);

        // First SubWindow: defaults OwnerWindow to MainWindow
        var sub1 = (OhosWindow)platform.CreateWindow(new WindowOptions
        {
            Title = "Inspector",
            Size = new Size(420, 640),
            Position = new Point(800, 100),
            Decorations = WindowDecorations.System,
        });

        Assert.Equal(1, sub1.WindowId);
        Assert.True(sub1.IsSubWindow);
        Assert.Same(main, sub1.OwnerWindow);
        Assert.Same(sub1, platform.FindWindow(1));
        Assert.Equal(2, platform.Windows.Count);

        // Second SubWindow: borderless transparent topmost modal owned by sub1
        var sub2 = (OhosWindow)platform.CreateWindow(new WindowOptions
        {
            Title = "Modal Sheet",
            Size = new Size(360, 240),
            Position = new Point(450, 300),
            Decorations = WindowDecorations.None,
            TransparentBackground = true,
            IsModal = true,
            Topmost = true,
            Owner = sub1,
        });

        Assert.Equal(2, sub2.WindowId);
        Assert.True(sub2.IsSubWindow);
        Assert.Same(sub1, sub2.OwnerWindow);
        Assert.Same(sub2, platform.FindWindow(2));
        Assert.Null(platform.FindWindow(99));
        Assert.Equal(3, platform.Windows.Count);
        Assert.Equal(new[] { main, sub1, sub2 }, platform.Windows);

        // Verify CreateSubWindow request payloads
        Assert.Equal(2, bridge.CreatedSubWindows.Count);

        var req1 = bridge.CreatedSubWindows[0];
        Assert.Equal(1, req1.WindowId);
        Assert.False(string.IsNullOrWhiteSpace(req1.Name));
        Assert.Equal("Inspector", req1.Title);
        Assert.Equal(new Size(420, 640), req1.SizeDip);
        Assert.Equal(new Point(800, 100), req1.PositionDip);
        Assert.True(req1.DecorEnabled);
        Assert.False(req1.TransparentBackground);
        Assert.False(req1.IsModal);
        Assert.False(req1.Topmost);
        Assert.Equal(0, req1.OwnerWindowId);

        var req2 = bridge.CreatedSubWindows[1];
        Assert.Equal(2, req2.WindowId);
        Assert.NotEqual(req1.Name, req2.Name);
        Assert.Equal("Modal Sheet", req2.Title);
        Assert.Equal(new Size(360, 240), req2.SizeDip);
        Assert.Equal(new Point(450, 300), req2.PositionDip);
        Assert.False(req2.DecorEnabled);
        Assert.True(req2.TransparentBackground);
        Assert.True(req2.IsModal);
        Assert.True(req2.Topmost);
        Assert.Equal(1, req2.OwnerWindowId);

        // Show() on SubWindow must NOT overwrite main window system bars or fullscreen
        main.Show();
        Assert.Equal(1, bridge.ApplySystemBarsCount);
        sub1.Show();
        sub2.Show();
        Assert.Equal(1, bridge.ApplySystemBarsCount);
        Assert.Empty(bridge.FullScreenCalls);

        // Close sub2 -> removed from registry and DestroySubWindow(2) invoked
        sub2.Close();
        Assert.Null(platform.FindWindow(2));
        Assert.Equal(new[] { main, sub1 }, platform.Windows);
        Assert.Equal(new[] { 2 }, bridge.DestroyedSubWindows);

        // Closing main makes MainWindow null, CurrentWindow falls back to sub1, does NOT destroy subwindow 0
        main.Close();
        Assert.Null(platform.MainWindow);
        Assert.Same(sub1, platform.CurrentWindow);
        Assert.Equal(new[] { 2 }, bridge.DestroyedSubWindows);

        // Closing sub1 removes last window and destroys subwindow 1
        sub1.Close();
        Assert.Null(platform.CurrentWindow);
        Assert.Empty(platform.Windows);
        Assert.Equal(new[] { 2, 1 }, bridge.DestroyedSubWindows);
    }

    [Fact]
    public void Platform_dispose_closes_subwindows_before_main_window()
    {
        var bridge = new MultiWindowMockHostBridge();
        var platform = new OhosPlatform(bridge);
        var closeOrder = new List<int>();

        var main = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Main" });
        var sub1 = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Sub1" });
        var sub2 = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Sub2" });

        main.Events = new CloseOrderEvents(0, closeOrder);
        sub1.Events = new CloseOrderEvents(1, closeOrder);
        sub2.Events = new CloseOrderEvents(2, closeOrder);

        platform.Dispose();

        Assert.Empty(platform.Windows);
        Assert.Null(platform.MainWindow);
        Assert.Null(platform.CurrentWindow);
        // Subwindows closed before main window (windowId 0 is last)
        Assert.Equal(3, closeOrder.Count);
        Assert.Equal(0, closeOrder[^1]);
        Assert.Contains(1, closeOrder.Take(2));
        Assert.Contains(2, closeOrder.Take(2));
        Assert.Equal(2, bridge.DestroyedSubWindows.Count);
        Assert.DoesNotContain(0, bridge.DestroyedSubWindows);
    }

    sealed class CloseOrderEvents : IWindowEvents
    {
        readonly int _windowId;
        readonly List<int> _order;

        public CloseOrderEvents(int windowId, List<int> order)
        {
            _windowId = windowId;
            _order = order;
        }

        public void OnFrame(TimeSpan timestamp) { }
        public void OnResized(Size clientSize, double scale) { }
        public void OnPointer(in RawPointerEvent e) { }
        public void OnKey(in RawKeyEvent e) { }
        public void OnTextInput(string text) { }
        public void OnFocusChanged(bool focused) { }
        public bool OnCloseRequested() => true;
        public void OnClosed() => _order.Add(_windowId);
    }

    [Fact]
    public void PerWindow_properties_and_chrome_calls_route_with_exact_windowId()
    {
        var bridge = new MultiWindowMockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 2560, initialPixelHeight: 1600, initialDensity: 2.0);
        var main = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Main" });
        var sub = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Sub" });

        // Defaults
        Assert.Equal(0.0, main.CornerRadius);
        Assert.Equal(-1.0, main.ShadowRadius);
        Assert.Equal(0.0, sub.CornerRadius);
        Assert.Equal(-1.0, sub.ShadowRadius);

        // CornerRadius & ShadowRadius routed with exact windowId
        main.SetCornerRadius(12.0);
        sub.SetCornerRadius(20.0);
        Assert.Equal(12.0, main.CornerRadius);
        Assert.Equal(20.0, sub.CornerRadius);
        Assert.Equal(new[] { (0, 12.0), (1, 20.0) }, bridge.CornerRadiusCalls);

        main.SetShadowRadius(32.0);
        sub.SetShadowRadius(0.0); // explicitly disable shadow on subwindow
        Assert.Equal(32.0, main.ShadowRadius);
        Assert.Equal(0.0, sub.ShadowRadius);
        Assert.Equal(new[] { (0, 32.0), (1, 0.0) }, bridge.ShadowRadiusCalls);

        // Backdrop routed with exact windowId
        main.SetWindowBackdrop(OhosWindowBackdrop.RegularGlass);
        sub.SetWindowBackdrop(OhosWindowBackdrop.ThinGlass);
        Assert.Equal(
            new[] { (0, OhosWindowBackdrop.RegularGlass), (1, OhosWindowBackdrop.ThinGlass) },
            bridge.BackdropCalls);

        // DragMove, Cursor, Title, Size, Position, Topmost, Activate, Minimize, Maximize/Recover
        main.BeginDragMove();
        sub.BeginDragMove();
        Assert.Equal(new[] { 0, 1 }, bridge.DragMoveCalls);

        main.SetCursor(CursorShape.IBeam);
        sub.SetCursor(CursorShape.Hand);
        Assert.Equal(new[] { (0, CursorShape.IBeam), (1, CursorShape.Hand) }, bridge.CursorCalls);

        sub.SetTitle("Updated Sub");
        Assert.Contains((1, "Updated Sub"), bridge.TitleCalls);

        sub.SetClientSize(new Size(500, 400));
        Assert.Contains((1, 500.0, 400.0), bridge.SizeCalls);

        sub.SetPosition(new Point(220, 180));
        Assert.Contains((1, 220.0, 180.0), bridge.PositionCalls);

        sub.Topmost = true;
        Assert.Contains((1, true), bridge.TopmostCalls);

        sub.Activate();
        Assert.Contains(1, bridge.ActivateCalls);

        sub.ToggleMaximize();
        Assert.Contains(1, bridge.MaximizeCalls);
        sub.ToggleMaximize();
        Assert.Contains(1, bridge.RecoverCalls);

        sub.Minimize();
        Assert.Contains(1, bridge.MinimizeCalls);
    }

    [Fact]
    public void Legacy_bridge_default_forwarding_routes_window0_and_ignores_subwindows()
    {
        var bridge = new LegacySingleWindowBridge();
        using var platform = new OhosPlatform(bridge);
        var main = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Main" });
        var sub = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Sub" });

        main.SetWindowBackdrop(OhosWindowBackdrop.ThickGlass);
        main.BeginDragMove();
        main.SetCursor(CursorShape.Crosshair);

        Assert.Equal("Main", bridge.LastTitle);
        Assert.Equal(OhosWindowBackdrop.ThickGlass, bridge.LastBackdrop);
        Assert.Equal(1, bridge.DragMoveCount);
        Assert.Equal(CursorShape.Crosshair, bridge.LastCursor);

        // SubWindow calls must NOT clobber legacy single-window overrides
        sub.SetTitle("Sub Title");
        sub.SetWindowBackdrop(OhosWindowBackdrop.ThinGlass);
        sub.BeginDragMove();
        sub.SetCursor(CursorShape.Hand);

        Assert.Equal("Main", bridge.LastTitle);
        Assert.Equal(OhosWindowBackdrop.ThickGlass, bridge.LastBackdrop);
        Assert.Equal(1, bridge.DragMoveCount);
        Assert.Equal(CursorShape.Crosshair, bridge.LastCursor);
    }

    [Fact]
    public unsafe void Native_host_per_window_c_abi_exports_route_strictly_to_targeted_window()
    {
        var bridge = new MultiWindowMockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 2560, initialPixelHeight: 1600, initialDensity: 2.0);
        var main = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Main" });
        var sub1 = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Sub1" });
        var sub2 = (OhosWindow)platform.CreateWindow(new WindowOptions { Title = "Sub2" });

        var mainEvents = new RecordingWindowEvents();
        var sub1Events = new RecordingWindowEvents();
        var sub2Events = new RecordingWindowEvents();
        main.Events = mainEvents;
        sub1.Events = sub1Events;
        sub2.Events = sub2Events;

        OhosNativeHost.Attach(platform);
        try
        {
            delegate* unmanaged[Cdecl]<int, IntPtr, int, int, double, void> fnWinSurfaceCreated = &OhosNativeHost.WinSurfaceCreated;
            delegate* unmanaged[Cdecl]<int, int, int, double, void> fnWinSurfaceChanged = &OhosNativeHost.WinSurfaceChanged;
            delegate* unmanaged[Cdecl]<int, void> fnWinSurfaceDestroyed = &OhosNativeHost.WinSurfaceDestroyed;
            delegate* unmanaged[Cdecl]<int, long, void> fnWinVSync = &OhosNativeHost.WinVSync;
            delegate* unmanaged[Cdecl]<int, int, int, long, float, float, float, long, byte, void> fnWinTouch = &OhosNativeHost.WinTouch;
            delegate* unmanaged[Cdecl]<int, int, int, int, float, float, int, long, void> fnWinMouse = &OhosNativeHost.WinMouse;
            delegate* unmanaged[Cdecl]<int, byte, float, float, long, void> fnWinMouseHover = &OhosNativeHost.WinMouseHover;
            delegate* unmanaged[Cdecl]<int, float, float, float, float, byte, int, int, int, int, long, void> fnWinWheel = &OhosNativeHost.WinWheel;
            delegate* unmanaged[Cdecl]<int, int, int, int, byte, byte, long, byte> fnWinKeyEx = &OhosNativeHost.WinKeyEx;
            delegate* unmanaged[Cdecl]<int, byte, void> fnWinActivated = &OhosNativeHost.WinActivated;
            delegate* unmanaged[Cdecl]<int, byte> fnWinCloseRequested = &OhosNativeHost.WinCloseRequested;
            delegate* unmanaged[Cdecl]<int, void> fnWinClosed = &OhosNativeHost.WinClosed;

            // Surface created on sub1 (windowId = 1) does NOT touch main or sub2 or Screens.Primary
            IntPtr sub1SurfacePtr = new(0x5555);
            fnWinSurfaceCreated(1, sub1SurfacePtr, 800, 600, 2.0);
            Assert.Equal(sub1SurfacePtr, sub1.Surface.GetFeature<IOhosWindowSurface>()!.OhNativeWindow);
            Assert.Equal(IntPtr.Zero, main.Surface.GetFeature<IOhosWindowSurface>()!.OhNativeWindow);
            Assert.Equal(new Size(400, 300), sub1.ClientSize);
            Assert.Equal(1, sub1Events.SurfaceRestoredCount);
            Assert.Equal(0, mainEvents.SurfaceRestoredCount);
            Assert.Equal(0, sub2Events.SurfaceRestoredCount);
            Assert.Equal(new Rect(0, 0, 1280, 800), platform.Screens!.Primary.Bounds);

            // Surface changed on sub1
            fnWinSurfaceChanged(1, 1000, 700, 2.0);
            Assert.Equal(new Size(500, 350), sub1.ClientSize);
            Assert.Empty(mainEvents.Resizes);

            // VSync on sub1 only (main did not receive VSync)
            sub1.RequestFrame();
            fnWinVSync(1, 16_666_600);
            Assert.Single(sub1Events.Frames);
            Assert.Empty(mainEvents.Frames);
            Assert.Empty(sub2Events.Frames);

            // Mouse event on sub1 only
            fnWinMouse(
                1,
                (int)OhosMouseEventAction.Press,
                (int)OhosMouseEventButton.Left,
                (int)OhosMouseEventButton.Left,
                200f,
                120f,
                (int)OhosKeyModifierFlags.Shift,
                10_000_000);
            Assert.Single(sub1Events.Pointers);
            Assert.Equal(new Point(100, 60), sub1Events.Pointers[0].Position);
            Assert.Equal(PointerButtons.Left, sub1Events.Pointers[0].ChangedButton);
            Assert.Equal(KeyModifiers.Shift, sub1Events.Pointers[0].Modifiers);
            Assert.Empty(mainEvents.Pointers);
            Assert.Empty(sub2Events.Pointers);

            // Mouse hover, touch & wheel on sub2 only
            fnWinMouseHover(2, 1, 100f, 80f, 11_000_000);
            fnWinTouch(2, (int)OhosTouchEventType.Down, (int)OhosTouchSourceTool.Finger, 9, 40f, 60f, 0.9f, 12_000_000, 0);
            fnWinWheel(2, 100f, 80f, 0f, -24f, 1, (int)ScrollPhase.Changed, (int)ScrollPhase.None, 0, 0, 13_000_000);
            Assert.Equal(3, sub2Events.Pointers.Count);
            Assert.Single(sub1Events.Pointers);
            Assert.Empty(mainEvents.Pointers);

            // KeyEx on sub1 only (CapsLock = 1 -> "A")
            Assert.Equal((byte)1, fnWinKeyEx(1, (int)OhosKeyAction.Down, OhosInputMapping.KeyCodeA, 0, 1, 0, 14_000_000));
            Assert.Single(sub1Events.Keys);
            Assert.Equal("A", sub1Events.Keys[0].LogicalKey);
            Assert.Single(sub1Events.Texts, "A");
            Assert.Empty(mainEvents.Keys);
            Assert.Empty(sub2Events.Keys);

            // Activation on sub1 only
            fnWinActivated(1, 0);
            Assert.False(sub1.IsActive);
            Assert.Single(sub1Events.Activations, false);
            Assert.True(main.IsActive);
            Assert.Empty(mainEvents.Activations);

            // CloseRequested on sub1 only (1 = cancelled, 0 = allowed)
            sub1Events.CloseAllowed = false;
            Assert.Equal((byte)1, fnWinCloseRequested(1));
            Assert.Equal(1, sub1Events.CloseRequestedCount);
            Assert.Equal(0, mainEvents.CloseRequestedCount);
            sub1Events.CloseAllowed = true;
            Assert.Equal((byte)0, fnWinCloseRequested(1));
            Assert.Equal(2, sub1Events.CloseRequestedCount);

            // Surface destroyed on sub1
            fnWinSurfaceDestroyed(1);
            Assert.Equal(1, sub1Events.SurfaceLostCount);
            Assert.Equal(0, mainEvents.SurfaceLostCount);

            // External close via awaui_ohos_win_closed(1) closes sub1 and leaves main & sub2 alive
            fnWinClosed(1);
            Assert.True(sub1Events.Closed);
            Assert.Null(platform.FindWindow(1));
            Assert.False(mainEvents.Closed);
            Assert.False(sub2Events.Closed);
            Assert.Equal(new[] { main, sub2 }, platform.Windows);

            // Unknown windowId is safely ignored
            Assert.Equal((byte)0, fnWinKeyEx(999, (int)OhosKeyAction.Down, OhosInputMapping.KeyCodeA, 0, 0, 0, 15_000_000));
            Assert.Equal((byte)0, fnWinCloseRequested(999));
            fnWinClosed(999);
        }
        finally
        {
            OhosNativeHost.Detach(platform);
        }
    }

    [Fact]
    public void NotifyDisplaysChanged_updates_multi_display_screens_primary_and_fires_changed()
    {
        var bridge = new MultiWindowMockHostBridge();
        using var platform = new OhosPlatform(bridge, initialPixelWidth: 1080, initialPixelHeight: 2340, initialDensity: 3.0);
        var screens = platform.Screens!;

        int changedCount = 0;
        screens.Changed += () => changedCount++;

        var laptop = new OhosDisplayInfo(
            displayId: 0,
            name: "MateBook Built-in Display",
            isPrimary: true,
            pixelWidth: 2560,
            pixelHeight: 1600,
            density: 2.0,
            refreshRate: 120.0,
            workingAreaDip: new Rect(0, 0, 1280, 760));

        var external4K = new OhosDisplayInfo(
            displayId: 1,
            name: "External 4K Display",
            isPrimary: false,
            pixelWidth: 3840,
            pixelHeight: 2160,
            density: 2.0,
            refreshRate: 60.0,
            workingAreaDip: new Rect(1280, 0, 1920, 1040));

        platform.NotifyDisplaysChanged(new[] { laptop, external4K });

        Assert.Equal(1, changedCount);
        Assert.Equal(2, screens.All.Count);

        // Primary laptop display
        Assert.Equal("MateBook Built-in Display", screens.Primary.Name);
        Assert.True(screens.Primary.IsPrimary);
        Assert.Equal(2.0, screens.Primary.Scaling);
        Assert.Equal(new Rect(0, 0, 1280, 800), screens.Primary.Bounds);
        Assert.Equal(new Rect(0, 0, 1280, 760), screens.Primary.WorkingArea);

        // External 4K display
        var second = screens.All[1];
        Assert.Equal("External 4K Display", second.Name);
        Assert.False(second.IsPrimary);
        Assert.Equal(2.0, second.Scaling);
        Assert.Equal(new Rect(1280, 0, 1920, 1080), second.Bounds);
        Assert.Equal(new Rect(1280, 0, 1920, 1040), second.WorkingArea);

        // Point-to-screen resolution across both displays
        Assert.Same(screens.Primary, screens.FromPoint(new Point(640, 400)));
        Assert.Same(second, screens.FromPoint(new Point(2000, 500)));

        // Switching primary to external 4K monitor updates Primary and fires Changed
        var externalPrimary = new OhosDisplayInfo(
            displayId: 1,
            name: "External 4K Display",
            isPrimary: true,
            pixelWidth: 3840,
            pixelHeight: 2160,
            density: 2.0,
            refreshRate: 60.0,
            workingAreaDip: new Rect(0, 0, 1920, 1040));
        var laptopSecondary = new OhosDisplayInfo(
            displayId: 0,
            name: "MateBook Built-in Display",
            isPrimary: false,
            pixelWidth: 2560,
            pixelHeight: 1600,
            density: 2.0,
            refreshRate: 120.0,
            workingAreaDip: new Rect(1920, 0, 1280, 760));

        platform.NotifyDisplaysChanged(new[] { laptopSecondary, externalPrimary });

        Assert.Equal(2, changedCount);
        Assert.Equal("External 4K Display", screens.Primary.Name);
        Assert.True(screens.Primary.IsPrimary);
        Assert.Equal(new Rect(0, 0, 1920, 1080), screens.Primary.Bounds);
        Assert.False(screens.All[0].IsPrimary);
        Assert.Equal(new Rect(1920, 0, 1280, 800), screens.All[0].Bounds);
    }
}
