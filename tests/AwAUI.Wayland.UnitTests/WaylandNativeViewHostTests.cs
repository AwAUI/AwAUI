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
        public void SetSync(IntPtr subsurface) { }
        public void SetDesync(IntPtr subsurface) { }
        public void SetViewport(IntPtr viewport, in WaylandSubsurfaceGeometry geometry) => Viewports++;
        public void CommitSurface(IntPtr surface) => Commits++;
        public void DestroyViewport(IntPtr viewport) => DestroyedViewports++;
        public void DestroySubsurface(IntPtr subsurface) => DestroyedSubsurfaces++;
        public void Flush() => FlushCount++;
    }
}
