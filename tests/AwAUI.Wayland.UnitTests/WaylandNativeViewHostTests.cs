using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Wayland.UnitTests;

public unsafe class WaylandNativeViewHostTests
{
    [Fact]
    public void Subcompositor_and_subsurface_protocol_descriptors_match_wayland_spec()
    {
        Assert.True(WlProtocols.WlSubcompositor != null);
        Assert.Equal("wl_subcompositor", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubcompositor->name));
        Assert.Equal(2, WlProtocols.WlSubcompositor->method_count);
        Assert.Equal("get_subsurface", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubcompositor->methods[1].name));
        Assert.Equal("noo", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubcompositor->methods[1].signature));

        Assert.True(WlProtocols.WlSubsurface != null);
        Assert.Equal("wl_subsurface", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubsurface->name));
        Assert.Equal(6, WlProtocols.WlSubsurface->method_count);
        Assert.Equal("set_position", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubsurface->methods[1].name));
        Assert.Equal("place_above", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubsurface->methods[2].name));
        Assert.Equal("place_below", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubsurface->methods[3].name));
        Assert.Equal("set_sync", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubsurface->methods[4].name));
        Assert.Equal("set_desync", WaylandNative.PtrToStringUtf8(WlProtocols.WlSubsurface->methods[5].name));
    }

    [Fact]
    public void LayoutMath_computes_unclipped_geometry_and_fractional_pixel_size()
    {
        var layout = new NativeViewLayout(
            bounds: new Rect(20, 40, 300, 200),
            clipRect: new Rect(0, 0, 800, 600),
            clipRadius: new NativeViewCornerRadius(8),
            zOrder: 3,
            isVisible: true,
            renderScale: 1.5);

        var geo = WaylandNativeViewLayoutMath.Compute(in layout);

        Assert.True(geo.IsVisible);
        Assert.False(geo.IsClipped);
        Assert.True(geo.HasCornerRadius);
        Assert.Equal(20, geo.X);
        Assert.Equal(40, geo.Y);
        Assert.Equal(300, geo.Width);
        Assert.Equal(200, geo.Height);
        Assert.Equal(0.0, geo.SourceX, precision: 3);
        Assert.Equal(0.0, geo.SourceY, precision: 3);
        Assert.Equal(new PixelSize(450, 300), geo.PixelSize);
        Assert.Equal(3, geo.ZOrder);
    }

    [Fact]
    public void LayoutMath_computes_clipped_source_crop_and_hidden_intersections()
    {
        var clipped = new NativeViewLayout(
            bounds: new Rect(50, 100, 200, 150),
            clipRect: new Rect(80, 120, 100, 100),
            clipRadius: NativeViewCornerRadius.Zero,
            zOrder: 1,
            isVisible: true,
            renderScale: 2.0);

        var geo = WaylandNativeViewLayoutMath.Compute(in clipped);
        Assert.True(geo.IsVisible);
        Assert.True(geo.IsClipped);
        Assert.Equal(80, geo.X);
        Assert.Equal(120, geo.Y);
        Assert.Equal(100, geo.Width);
        Assert.Equal(100, geo.Height);
        Assert.Equal(30.0, geo.SourceX, precision: 3);
        Assert.Equal(20.0, geo.SourceY, precision: 3);
        Assert.Equal(100.0, geo.SourceWidth, precision: 3);
        Assert.Equal(100.0, geo.SourceHeight, precision: 3);
        Assert.Equal(WaylandNative.DoubleToWlFixed(30.0), geo.SourceFixedX);
        Assert.Equal(new PixelSize(200, 200), geo.PixelSize);

        // Completely outside clip rect -> hidden
        var outside = new NativeViewLayout(
            bounds: new Rect(0, 0, 50, 50),
            clipRect: new Rect(100, 100, 50, 50),
            clipRadius: NativeViewCornerRadius.Zero,
            zOrder: 0,
            isVisible: true,
            renderScale: 1.0);
        Assert.False(WaylandNativeViewLayoutMath.Compute(in outside).IsVisible);

        // Explicitly hidden
        var hidden = new NativeViewLayout(
            bounds: new Rect(0, 0, 100, 100),
            clipRect: new Rect(0, 0, 100, 100),
            clipRadius: NativeViewCornerRadius.Zero,
            zOrder: 0,
            isVisible: false,
            renderScale: 1.0);
        Assert.False(WaylandNativeViewLayoutMath.Compute(in hidden).IsVisible);
    }

    [Fact]
    public void ComputeStackingOrder_sorts_stably_by_zorder_and_skips_hidden()
    {
        var parent = new IntPtr(0x1000);
        var items = new[]
        {
            new WaylandSubsurfaceStackItem(1, new IntPtr(0x2001), new IntPtr(0x3001), zOrder: 10, insertionOrder: 0, isVisible: true),
            new WaylandSubsurfaceStackItem(2, new IntPtr(0x2002), new IntPtr(0x3002), zOrder: 5, insertionOrder: 1, isVisible: true),
            new WaylandSubsurfaceStackItem(3, new IntPtr(0x2003), new IntPtr(0x3003), zOrder: 1, insertionOrder: 2, isVisible: false),
            new WaylandSubsurfaceStackItem(4, new IntPtr(0x2004), new IntPtr(0x3004), zOrder: 5, insertionOrder: 3, isVisible: true),
        };

        var cmds = WaylandNativeViewLayoutMath.ComputeStackingOrder(parent, items);

        Assert.Equal(3, cmds.Count);
        // Slot 2 (z=5, order=1) above parent
        Assert.Equal(2, cmds[0].SlotId);
        Assert.Equal(parent, cmds[0].PlaceAboveSurface);
        // Slot 4 (z=5, order=3) above slot 2's surface
        Assert.Equal(4, cmds[1].SlotId);
        Assert.Equal(new IntPtr(0x2002), cmds[1].PlaceAboveSurface);
        // Slot 1 (z=10, order=0) above slot 4's surface
        Assert.Equal(1, cmds[2].SlotId);
        Assert.Equal(new IntPtr(0x2004), cmds[2].PlaceAboveSurface);
    }

    [Fact]
    public void HostManager_batches_transactions_applies_zorder_and_dispatches_focus()
    {
        var backend = new FakeSubsurfaceBackend();
        var parent = new IntPtr(0x100);
        var manager = new WaylandNativeViewHostManager(backend, () => parent);

        Assert.True(manager.IsSubcompositorAvailable);
        Assert.Throws<ArgumentException>(() => manager.Attach(NativeViewHandle.Empty));

        manager.BeginLayoutTransaction();
        manager.BeginLayoutTransaction(); // nested transaction

        var slotA = manager.Attach(new NativeViewHandle(new IntPtr(0xA01)));
        var slotB = manager.Attach(new NativeViewHandle(new IntPtr(0xB01)));

        slotA.UpdateLayout(new NativeViewLayout(new Rect(10, 10, 100, 100), new Rect(0, 0, 500, 500), NativeViewCornerRadius.Zero, zOrder: 2, isVisible: true, renderScale: 1.0));
        slotB.UpdateLayout(new NativeViewLayout(new Rect(20, 20, 80, 80), new Rect(0, 0, 500, 500), NativeViewCornerRadius.Zero, zOrder: 1, isVisible: true, renderScale: 1.0));

        // Nothing flushed yet inside nested transaction
        Assert.Equal(0, backend.FlushCount);

        manager.EndLayoutTransaction();
        Assert.Equal(0, backend.FlushCount); // still inside outer transaction

        manager.EndLayoutTransaction();
        Assert.Equal(1, backend.FlushCount);
        Assert.Equal(2, backend.PlaceAboveCalls.Count);
        // slotB (z=1) placed above parent, slotA (z=2) placed above slotB
        Assert.Equal(parent, backend.PlaceAboveCalls[0].Sibling);
        Assert.Equal(new IntPtr(0xB01), backend.PlaceAboveCalls[1].Sibling);

        var focusEvents = new RecordingSlotEvents();
        slotA.Events = focusEvents;
        slotA.Focus();
        slotA.Focus(); // idempotent
        Assert.Equal(1, focusEvents.FocusCount);
        slotA.Blur();
        slotA.Blur(); // idempotent
        Assert.Equal(1, focusEvents.BlurCount);

        manager.DisposeAll();
        Assert.Equal(0, manager.ActiveSlotCount);
        Assert.Equal(2, backend.DestroyedSubsurfaces);
        Assert.Equal(2, backend.DestroyedViewports);
    }

    [Fact]
    public void Layout_rollbacks_do_no_work_and_moves_do_not_recommit_or_restack_children()
    {
        var backend = new FakeSubsurfaceBackend();
        int commits = 0;
        var manager = new WaylandNativeViewHostManager(backend, () => new IntPtr(0x100), requestParentCommit: () => commits++);
        static NativeViewLayout At(int x, int width = 100) =>
            new(new Rect(x, 20, width, 40), new Rect(0, 0, 500, 500), NativeViewCornerRadius.Zero, 0, true, 1.0);
        manager.BeginLayoutTransaction();
        var first = manager.Attach(new NativeViewHandle(new IntPtr(0xA01)));
        var second = manager.Attach(new NativeViewHandle(new IntPtr(0xB01)));
        first.UpdateLayout(At(10));
        second.UpdateLayout(At(130));
        manager.EndLayoutTransaction();
        Assert.Equal((1, 2, 2, 2, 2), Counts());

        manager.BeginLayoutTransaction();
        first.UpdateLayout(At(40, 99));
        first.UpdateLayout(At(10));
        manager.EndLayoutTransaction();
        Assert.Equal((1, 2, 2, 2, 2), Counts());

        manager.BeginLayoutTransaction();
        for (int x = 11; x < 90; x++) first.UpdateLayout(At(x));
        manager.EndLayoutTransaction();
        Assert.Equal((2, 3, 2, 2, 2), Counts());
        first.UpdateLayout(At(89, 101));
        Assert.Equal((3, 3, 3, 3, 2), Counts());
        manager.DisposeAll();

        (int, int, int, int, int) Counts() =>
            (commits, backend.Positions, backend.Viewports, backend.Commits, backend.PlaceAboveCalls.Count);
    }

    [Fact]
    public void Replacing_the_parent_recreates_the_subsurface_but_preserves_the_viewport_and_layout()
    {
        var backend = new FakeSubsurfaceBackend();
        var parent = new IntPtr(0x100);
        int requested = 0;
        var manager = new WaylandNativeViewHostManager(backend, () => parent, requestParentCommit: () => requested++);
        var slot = Assert.IsType<WaylandNativeViewSlot>(manager.Attach(new NativeViewHandle(new IntPtr(0xA01))));
        slot.UpdateLayout(new NativeViewLayout(new Rect(20, 40, 100, 60), new Rect(0, 0, 300, 300),
            NativeViewCornerRadius.Zero, zOrder: 0, isVisible: true, renderScale: 1.25));
        var (original, viewport, geometry) = (slot.Subsurface, slot.Viewport, slot.CurrentGeometry);
        parent = new IntPtr(0x200);
        requested = 0;
        manager.Reparent(parent);
        Assert.Equal(1, backend.DestroyedSubsurfaces);
        Assert.NotEqual(original, slot.Subsurface);
        Assert.Equal(viewport, slot.Viewport);
        Assert.Equal(geometry, slot.CurrentGeometry);
        Assert.Equal(parent, backend.PlaceAboveCalls[^1].Sibling);
        Assert.Equal(1, requested);
        Assert.Equal(0, backend.FlushCount);
        manager.DisposeAll();
        Assert.Equal(2, backend.DestroyedSubsurfaces);
        Assert.Equal(1, backend.DestroyedViewports);
    }

    [Fact]
    public void HostManager_fallback_works_safely_when_subcompositor_missing()
    {
        var manager = new WaylandNativeViewHostManager(WaylandFallbackSubsurfaceBackend.Instance, () => new IntPtr(0x100));
        Assert.False(manager.IsSubcompositorAvailable);

        var slot = manager.Attach(new NativeViewHandle(new IntPtr(0x500), "webview-1"));
        var events = new RecordingSlotEvents();
        slot.Events = events;

        manager.BeginLayoutTransaction();
        slot.UpdateLayout(new NativeViewLayout(new Rect(0, 0, 200, 100), new Rect(0, 0, 200, 100), NativeViewCornerRadius.Zero, zOrder: 0, isVisible: true, renderScale: 1.0));
        manager.EndLayoutTransaction();

        slot.Focus();
        Assert.Equal(1, events.FocusCount);
        slot.Dispose(); // auto-blurs on dispose
        Assert.Equal(1, events.BlurCount);
        Assert.Equal(0, manager.ActiveSlotCount);
    }

    [Fact]
    public void Dma_buf_descriptors_define_asynchronous_import_and_modifier_events()
    {
        var dmabuf = WlProtocols.ZwpLinuxDmabufV1;
        var parameters = WlProtocols.ZwpLinuxBufferParamsV1;
        Assert.Equal("zwp_linux_dmabuf_v1", WaylandNative.PtrToStringUtf8(dmabuf->name));
        Assert.Equal(3, dmabuf->version);
        Assert.Equal("3uuu", WaylandNative.PtrToStringUtf8(dmabuf->events[1].signature));
        Assert.True(dmabuf->methods[1].types[0] == parameters);
        Assert.Equal("huuuuu", WaylandNative.PtrToStringUtf8(parameters->methods[1].signature));
        Assert.Equal("iiuu", WaylandNative.PtrToStringUtf8(parameters->methods[2].signature));
        Assert.Equal("created", WaylandNative.PtrToStringUtf8(parameters->events[0].name));
        Assert.True(parameters->events[0].types[0] == WlProtocols.WlBuffer);
        Assert.Equal("failed", WaylandNative.PtrToStringUtf8(parameters->events[1].name));
    }

    [Fact]
    public void Embedded_view_resumes_independent_frames_only_after_parent_layout_commit()
    {
        var backend = new FakeSubsurfaceBackend();
        int requested = 0;
        var manager = new WaylandNativeViewHostManager(backend, () => 1, requestParentCommit: () => requested++);
        var view = new EmbeddedView(10);
        manager.Register(view);
        var slot = manager.Attach(new NativeViewHandle(view.Surface));
        var external = manager.Attach(new NativeViewHandle(20));
        var bounds = new Rect(0, 0, 200, 100);
        var layout = new NativeViewLayout(bounds, bounds, default, 0, true, 1);
        slot.UpdateLayout(layout);
        external.UpdateLayout(layout);
        Assert.Equal((0, 0), (backend.Syncs, backend.Desyncs));
        manager.OnParentCommitted();
        manager.OnParentCommitted();
        Assert.Equal((0, 1), (backend.Syncs, backend.Desyncs));

        int before = requested;
        slot.UpdateLayout(layout);
        Assert.Equal(before, requested);
        slot.UpdateLayout(new NativeViewLayout(bounds, bounds, default, 0, true, 1.25));
        Assert.Equal(before + 1, requested);
        slot.UpdateLayout(new NativeViewLayout(bounds, bounds, default, 0, true, 1.5));
        Assert.Equal((1, 1), (backend.Syncs, backend.Desyncs));
        manager.OnParentCommitted();
        Assert.Equal((1, 2), (backend.Syncs, backend.Desyncs));

        slot.UpdateLayout(layout);
        slot.Dispose();
        manager.OnParentCommitted();
        Assert.Equal((2, 2), (backend.Syncs, backend.Desyncs));
    }

    [Fact]
    public void Embedded_view_respects_clip_and_stacking_and_keeps_pointer_grab_until_button_up()
    {
        var backend = new FakeSubsurfaceBackend();
        var manager = new WaylandNativeViewHostManager(backend, () => 1);
        var back = new EmbeddedView(10);
        var front = new EmbeddedView(20);
        manager.Register(back);
        manager.Register(front);
        var a = manager.Attach(new NativeViewHandle(back.Surface));
        var b = manager.Attach(new NativeViewHandle(front.Surface));
        var bounds = new Rect(0, 0, 200, 100);
        a.UpdateLayout(new NativeViewLayout(bounds, bounds, default, 0, true, 1.25));
        b.UpdateLayout(new NativeViewLayout(bounds, new Rect(50, 0, 100, 100), default, 2, true, 1.25));

        Assert.Equal(0, backend.Viewports);
        Assert.True(manager.DispatchPointer(Mouse(RawPointerEventType.Down, 125, PointerButtons.Left)));
        Assert.True(front.Focused);
        Assert.False(back.Focused);
        Assert.True(manager.DispatchPointer(Mouse(RawPointerEventType.Move, 20, PointerButtons.Left)));
        Assert.True(manager.DispatchPointer(Mouse(RawPointerEventType.Up, 20)));
        Assert.Equal([RawPointerEventType.Enter, RawPointerEventType.Down, RawPointerEventType.Move, RawPointerEventType.Up], front.PointerEvents);
        Assert.True(manager.DispatchPointer(Mouse(RawPointerEventType.Down, 20, PointerButtons.Left)));
        Assert.True(back.Focused);
        Assert.False(front.Focused);
        Assert.Equal(RawPointerEventType.Leave, front.PointerEvents[^1]);
        Assert.Same(a, manager.FocusedSlot());
        manager.SetWindowFocus(false);
        Assert.False(back.Focused);
        Assert.Null(manager.FocusedSlot());
        manager.SetWindowFocus(true);
        Assert.True(back.Focused);

        a.UpdateLayout(default);
        Assert.Null(manager.FocusedSlot());
        Assert.False(back.Focused);
        Assert.False(manager.DispatchPointer(Mouse(RawPointerEventType.Up, 120)));
        b.Focus();
        a.UpdateLayout(new NativeViewLayout(bounds, bounds, default, 0, true, 1.25));
        Assert.Same(b, manager.FocusedSlot());
        Assert.False(back.Focused);
        manager.DisposeAll();
        Assert.Null(manager.FocusedSlot());
        Assert.True(back.Disposed);
        Assert.True(front.Disposed);
    }

    [Fact]
    public void Parent_drags_are_not_stolen_and_each_touch_keeps_its_initial_target()
    {
        var manager = new WaylandNativeViewHostManager(new FakeSubsurfaceBackend(), () => 1);
        var view = new EmbeddedView(10);
        manager.Register(view);
        var slot = manager.Attach(new NativeViewHandle(view.Surface));
        var bounds = new Rect(0, 0, 200, 100);
        slot.UpdateLayout(new NativeViewLayout(bounds, bounds, default, 0, true, 1.0));
        Assert.False(manager.DispatchPointer(Mouse(RawPointerEventType.Down, 240, PointerButtons.Left)));
        Assert.False(manager.DispatchPointer(Mouse(RawPointerEventType.Move, 50, PointerButtons.Left)));
        Assert.False(manager.DispatchPointer(Mouse(RawPointerEventType.Up, 50)));
        Assert.Empty(view.PointerEvents);

        static RawPointerEvent Touch(long id, RawPointerEventType type, float x) =>
            new(type, PointerType.Touch, id, new Point(x, 20), default, default, default, default);

        Assert.True(manager.DispatchPointer(Touch(1, RawPointerEventType.Down, 40)));
        Assert.True(manager.DispatchPointer(Touch(2, RawPointerEventType.Down, 70)));
        Assert.False(manager.DispatchPointer(Touch(3, RawPointerEventType.Down, 210)));
        Assert.False(manager.DispatchPointer(Touch(3, RawPointerEventType.Move, 20)));
        Assert.True(manager.DispatchPointer(Touch(1, RawPointerEventType.Move, 270)));
        Assert.True(manager.DispatchPointer(Touch(2, RawPointerEventType.Cancel, 220)));
        Assert.False(manager.DispatchPointer(Touch(2, RawPointerEventType.Up, 20)));
        manager.Unregister(view);
        Assert.False(manager.DispatchPointer(Touch(1, RawPointerEventType.Up, 15)));
        Assert.Equal(0, manager.ActiveSlotCount);
        Assert.False(view.Disposed);
    }

    [Theory]
    [InlineData(PhysicalKey.KeyV, KeyModifiers.Control, true)]
    [InlineData(PhysicalKey.KeyV, KeyModifiers.Control | KeyModifiers.AltGraph, false)]
    [InlineData(PhysicalKey.KeyA, KeyModifiers.Shift, false)]
    [InlineData(PhysicalKey.KeyA, KeyModifiers.None, false)]
    [InlineData(PhysicalKey.F1, KeyModifiers.None, true)]
    [InlineData(PhysicalKey.Escape, KeyModifiers.None, true)]
    public void Native_shortcuts_exclude_ordinary_typing(PhysicalKey key, KeyModifiers modifiers, bool expected) =>
        Assert.Equal(expected, WaylandNativeViewHostManager.IsShortcut(key, modifiers));

    [Fact]
    public void Clipboard_negotiation_uses_the_exact_offered_text_mime()
    {
        Assert.Null(WaylandClipboard.TextMime(["image/png", "text/uri-list"]));
        Assert.Equal("text/plain", WaylandClipboard.TextMime(["text/html", "text/plain"]));
        Assert.Equal("UTF8_STRING", WaylandClipboard.TextMime(["text/plain", "UTF8_STRING"]));
        Assert.Equal("text/plain;charset=UTF-8", WaylandClipboard.TextMime(["UTF8_STRING", "text/plain;charset=UTF-8"]));
    }

    static RawPointerEvent Mouse(RawPointerEventType type, float x, PointerButtons buttons = default) =>
        new(type, PointerType.Mouse, 1, new Point(x, 20), PointerButtons.Left, buttons, default, default);

    sealed class EmbeddedView(IntPtr surface) : IWaylandEmbeddedView
    {
        public IntPtr Surface { get; } = surface;
        public bool Disposed { get; private set; }
        public bool Focused { get; private set; }
        public List<RawPointerEventType> PointerEvents { get; } = new();

        public void SetLayout(in NativeViewLayout layout, in WaylandSubsurfaceGeometry geometry) { }
        public void SetFocus(bool focused) => Focused = focused;
        public void Pointer(in RawPointerEvent e, RawPointerEventType type) => PointerEvents.Add(type);
        public void Key(uint key, uint keysym, uint time, bool down, KeyModifiers modifiers) { }
        public void Dispose() => Disposed = true;
    }

    sealed class RecordingSlotEvents : INativeViewSlotEvents
    {
        public int FocusCount { get; private set; }
        public int BlurCount { get; private set; }
        public void OnNativeFocused() => FocusCount++;
        public void OnNativeBlurred() => BlurCount++;
        public void OnNativeFocusExitRequested(bool forward) { }
    }

    sealed class FakeSubsurfaceBackend : IWaylandSubsurfaceBackend
    {
        long _nextHandle = 0x5000;
        public int FlushCount { get; private set; }
        public int DestroyedSubsurfaces { get; private set; }
        public int DestroyedViewports { get; private set; }
        public List<(IntPtr Subsurface, IntPtr Sibling)> PlaceAboveCalls { get; } = new();

        public bool IsSubcompositorAvailable => true;
        public IntPtr CreateSubsurface(IntPtr childSurface, IntPtr parentSurface) => new(++_nextHandle);
        public IntPtr CreateViewport(IntPtr childSurface) => new(++_nextHandle);
        public int Positions, Viewports, Commits;
        public void SetPosition(IntPtr subsurface, int x, int y) => Positions++;
        public void PlaceAbove(IntPtr subsurface, IntPtr siblingSurface) => PlaceAboveCalls.Add((subsurface, siblingSurface));
        public int Syncs, Desyncs;
        public void SetSync(IntPtr subsurface) => Syncs++;
        public void SetDesync(IntPtr subsurface) => Desyncs++;
        public void SetViewport(IntPtr viewport, in WaylandSubsurfaceGeometry geometry) => Viewports++;
        public void CommitSurface(IntPtr surface) => Commits++;
        public void DestroyViewport(IntPtr viewport) => DestroyedViewports++;
        public void DestroySubsurface(IntPtr subsurface) => DestroyedSubsurfaces++;
        public void Flush() => FlushCount++;
    }
}
