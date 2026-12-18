using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

/// <summary>
/// Computed Wayland subsurface placement, viewport crop, pixel size, and stacking metadata.
/// Pure value type with zero native dependencies for cross-platform unit testing.
/// </summary>
public readonly struct WaylandSubsurfaceGeometry : IEquatable<WaylandSubsurfaceGeometry>
{
    public WaylandSubsurfaceGeometry(
        int x,
        int y,
        int width,
        int height,
        double sourceX,
        double sourceY,
        double sourceWidth,
        double sourceHeight,
        PixelSize pixelSize,
        int zOrder,
        bool isVisible,
        bool isClipped,
        bool hasCornerRadius)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
        SourceX = sourceX;
        SourceY = sourceY;
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        PixelSize = pixelSize;
        ZOrder = zOrder;
        IsVisible = isVisible;
        IsClipped = isClipped;
        HasCornerRadius = hasCornerRadius;
    }

    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public double SourceX { get; }
    public double SourceY { get; }
    public double SourceWidth { get; }
    public double SourceHeight { get; }
    public PixelSize PixelSize { get; }
    public int ZOrder { get; }
    public bool IsVisible { get; }
    public bool IsClipped { get; }
    public bool HasCornerRadius { get; }

    public int SourceFixedX => DoubleToWlFixed(SourceX);
    public int SourceFixedY => DoubleToWlFixed(SourceY);
    public int SourceFixedWidth => DoubleToWlFixed(SourceWidth);
    public int SourceFixedHeight => DoubleToWlFixed(SourceHeight);

    public bool Equals(WaylandSubsurfaceGeometry other) =>
        X == other.X && Y == other.Y && Width == other.Width && Height == other.Height
        && SourceX.Equals(other.SourceX) && SourceY.Equals(other.SourceY)
        && SourceWidth.Equals(other.SourceWidth) && SourceHeight.Equals(other.SourceHeight)
        && PixelSize == other.PixelSize && ZOrder == other.ZOrder
        && IsVisible == other.IsVisible && IsClipped == other.IsClipped
        && HasCornerRadius == other.HasCornerRadius;

    public override bool Equals(object? obj) => obj is WaylandSubsurfaceGeometry other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int h = X;
            h = (h * 397) ^ Y;
            h = (h * 397) ^ Width;
            h = (h * 397) ^ Height;
            h = (h * 397) ^ ZOrder;
            h = (h * 397) ^ (IsVisible ? 1 : 0);
            return h;
        }
    }
}

/// <summary>Input record for computing <c>wl_subsurface.place_above</c> z-order stacking.</summary>
internal readonly struct WaylandSubsurfaceStackItem
{
    public WaylandSubsurfaceStackItem(int slotId, IntPtr surface, IntPtr subsurface, int zOrder, int insertionOrder, bool isVisible)
    {
        SlotId = slotId;
        Surface = surface;
        Subsurface = subsurface;
        ZOrder = zOrder;
        InsertionOrder = insertionOrder;
        IsVisible = isVisible;
    }

    public int SlotId { get; }
    public IntPtr Surface { get; }
    public IntPtr Subsurface { get; }
    public int ZOrder { get; }
    public int InsertionOrder { get; }
    public bool IsVisible { get; }
}

/// <summary>Ordered <c>wl_subsurface.place_above</c> operation computed by <see cref="WaylandNativeViewLayoutMath"/>.</summary>
internal readonly struct WaylandSubsurfaceStackCommand : IEquatable<WaylandSubsurfaceStackCommand>
{
    public WaylandSubsurfaceStackCommand(int slotId, IntPtr subsurface, IntPtr placeAboveSurface)
    {
        SlotId = slotId;
        Subsurface = subsurface;
        PlaceAboveSurface = placeAboveSurface;
    }

    public int SlotId { get; }
    public IntPtr Subsurface { get; }
    public IntPtr PlaceAboveSurface { get; }

    public bool Equals(WaylandSubsurfaceStackCommand other) =>
        SlotId == other.SlotId && Subsurface == other.Subsurface && PlaceAboveSurface == other.PlaceAboveSurface;

    public override bool Equals(object? obj) => obj is WaylandSubsurfaceStackCommand other && Equals(other);

    public override int GetHashCode() => unchecked((SlotId * 397) ^ PlaceAboveSurface.GetHashCode());
}

/// <summary>
/// Pure cross-platform geometry, clipping, viewport source-crop, and z-order stacking calculations
/// for Wayland <c>wl_subsurface</c> native view hosting.
/// </summary>
public static class WaylandNativeViewLayoutMath
{
    public static WaylandSubsurfaceGeometry Compute(in NativeViewLayout layout)
    {
        if (!layout.IsVisible || layout.Bounds.IsEmpty || layout.ClipRect.IsEmpty)
        {
            return new WaylandSubsurfaceGeometry(
                0, 0, 0, 0, 0, 0, 0, 0,
                default, layout.ZOrder, isVisible: false, isClipped: false,
                hasCornerRadius: !layout.ClipRadius.IsZero);
        }

        float visLeft = Math.Max(layout.Bounds.Left, layout.ClipRect.Left);
        float visTop = Math.Max(layout.Bounds.Top, layout.ClipRect.Top);
        float visRight = Math.Min(layout.Bounds.Right, layout.ClipRect.Right);
        float visBottom = Math.Min(layout.Bounds.Bottom, layout.ClipRect.Bottom);

        if (visRight <= visLeft || visBottom <= visTop)
        {
            return new WaylandSubsurfaceGeometry(
                0, 0, 0, 0, 0, 0, 0, 0,
                default, layout.ZOrder, isVisible: false, isClipped: true,
                hasCornerRadius: !layout.ClipRadius.IsZero);
        }

        int x = (int)Math.Round(visLeft);
        int y = (int)Math.Round(visTop);
        int width = Math.Max(0, (int)Math.Round(visRight) - x);
        int height = Math.Max(0, (int)Math.Round(visBottom) - y);
        if (width <= 0 || height <= 0)
        {
            return new WaylandSubsurfaceGeometry(
                0, 0, 0, 0, 0, 0, 0, 0,
                default, layout.ZOrder, isVisible: false, isClipped: true,
                hasCornerRadius: !layout.ClipRadius.IsZero);
        }

        double srcX = Math.Max(0.0, visLeft - layout.Bounds.Left);
        double srcY = Math.Max(0.0, visTop - layout.Bounds.Top);
        double srcW = Math.Max(0.0, visRight - visLeft);
        double srcH = Math.Max(0.0, visBottom - visTop);
        bool clipped = srcX > 0.001 || srcY > 0.001
            || srcW < layout.Bounds.Width - 0.001
            || srcH < layout.Bounds.Height - 0.001;

        double scale = layout.RenderScale > 0 && !double.IsNaN(layout.RenderScale) && !double.IsInfinity(layout.RenderScale)
            ? layout.RenderScale
            : 1.0;
        PixelSize pixelSize = WaylandGeometry.LogicalToPixelSize(new Size(width, height), scale);

        return new WaylandSubsurfaceGeometry(
            x, y, width, height,
            srcX, srcY, srcW, srcH,
            pixelSize,
            layout.ZOrder,
            isVisible: true,
            isClipped: clipped,
            hasCornerRadius: !layout.ClipRadius.IsZero);
    }

    internal static IReadOnlyList<WaylandSubsurfaceStackCommand> ComputeStackingOrder(
        IntPtr parentSurface,
        IReadOnlyList<WaylandSubsurfaceStackItem> items)
    {
        if (items is null || items.Count == 0)
            return Array.Empty<WaylandSubsurfaceStackCommand>();

        var visible = new List<WaylandSubsurfaceStackItem>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsVisible && item.Surface != IntPtr.Zero && item.Subsurface != IntPtr.Zero)
                visible.Add(item);
        }

        if (visible.Count == 0)
            return Array.Empty<WaylandSubsurfaceStackCommand>();

        visible.Sort(static (a, b) =>
        {
            int cmp = a.ZOrder.CompareTo(b.ZOrder);
            return cmp != 0 ? cmp : a.InsertionOrder.CompareTo(b.InsertionOrder);
        });

        var commands = new List<WaylandSubsurfaceStackCommand>(visible.Count);
        IntPtr anchor = parentSurface;
        for (int i = 0; i < visible.Count; i++)
        {
            var item = visible[i];
            commands.Add(new WaylandSubsurfaceStackCommand(item.SlotId, item.Subsurface, anchor));
            anchor = item.Surface;
        }
        return commands;
    }
}

/// <summary>Internal subsurface protocol operations abstraction (live Wayland vs fallback/test mock).</summary>
internal interface IWaylandSubsurfaceBackend
{
    bool IsSubcompositorAvailable { get; }
    IntPtr CreateSubsurface(IntPtr childSurface, IntPtr parentSurface);
    IntPtr CreateViewport(IntPtr childSurface);
    void SetPosition(IntPtr subsurface, int x, int y);
    void PlaceAbove(IntPtr subsurface, IntPtr siblingSurface);
    void SetSync(IntPtr subsurface);
    void SetDesync(IntPtr subsurface);
    void SetViewport(IntPtr viewport, in WaylandSubsurfaceGeometry geometry);
    void CommitSurface(IntPtr surface);
    void DestroyViewport(IntPtr viewport);
    void DestroySubsurface(IntPtr subsurface);
    void Flush();
}

internal sealed unsafe class WaylandLiveSubsurfaceBackend : IWaylandSubsurfaceBackend
{
    readonly WaylandPlatform _platform;

    public WaylandLiveSubsurfaceBackend(WaylandPlatform platform)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
    }

    public bool IsSubcompositorAvailable => _platform.Subcompositor != IntPtr.Zero;

    public IntPtr CreateSubsurface(IntPtr childSurface, IntPtr parentSurface)
    {
        if (_platform.Subcompositor == IntPtr.Zero || childSurface == IntPtr.Zero || parentSurface == IntPtr.Zero)
            return IntPtr.Zero;

        return MarshalConstructor(
            _platform.Subcompositor,
            WL_SUBCOMPOSITOR_GET_SUBSURFACE,
            WlProtocols.WlSubsurface,
            wl_proxy_get_version(_platform.Subcompositor),
            default,
            WlArgument.FromPointer(childSurface),
            WlArgument.FromPointer(parentSurface));
    }

    public IntPtr CreateViewport(IntPtr childSurface)
    {
        if (_platform.Viewporter == IntPtr.Zero || childSurface == IntPtr.Zero)
            return IntPtr.Zero;

        return MarshalConstructor(
            _platform.Viewporter,
            WP_VIEWPORTER_GET_VIEWPORT,
            WlProtocols.WpViewport,
            wl_proxy_get_version(_platform.Viewporter),
            default,
            WlArgument.FromPointer(childSurface));
    }

    public void SetPosition(IntPtr subsurface, int x, int y)
    {
        if (subsurface == IntPtr.Zero) return;
        MarshalVoid(subsurface, WL_SUBSURFACE_SET_POSITION, WlArgument.FromInt(x), WlArgument.FromInt(y));
    }

    public void PlaceAbove(IntPtr subsurface, IntPtr siblingSurface)
    {
        if (subsurface == IntPtr.Zero || siblingSurface == IntPtr.Zero) return;
        MarshalVoid(subsurface, WL_SUBSURFACE_PLACE_ABOVE, WlArgument.FromPointer(siblingSurface));
    }

    public void SetSync(IntPtr subsurface)
    {
        if (subsurface == IntPtr.Zero) return;
        MarshalVoid(subsurface, WL_SUBSURFACE_SET_SYNC);
    }

    public void SetDesync(IntPtr subsurface)
    {
        if (subsurface == IntPtr.Zero) return;
        MarshalVoid(subsurface, WL_SUBSURFACE_SET_DESYNC);
    }

    public void SetViewport(IntPtr viewport, in WaylandSubsurfaceGeometry geometry)
    {
        if (viewport == IntPtr.Zero) return;
        if (geometry.IsVisible)
        {
            if (geometry.IsClipped)
            {
                MarshalVoid(viewport, WP_VIEWPORT_SET_SOURCE,
                    WlArgument.FromFixed(geometry.SourceFixedX),
                    WlArgument.FromFixed(geometry.SourceFixedY),
                    WlArgument.FromFixed(geometry.SourceFixedWidth),
                    WlArgument.FromFixed(geometry.SourceFixedHeight));
            }
            else
            {
                // Unset source crop (-1, -1, -1, -1 per wp_viewport spec).
                int unset = DoubleToWlFixed(-1.0);
                MarshalVoid(viewport, WP_VIEWPORT_SET_SOURCE,
                    WlArgument.FromFixed(unset), WlArgument.FromFixed(unset),
                    WlArgument.FromFixed(unset), WlArgument.FromFixed(unset));
            }

            MarshalVoid(viewport, WP_VIEWPORT_SET_DESTINATION,
                WlArgument.FromInt(Math.Max(1, geometry.Width)),
                WlArgument.FromInt(Math.Max(1, geometry.Height)));
        }
        else
        {
            // Collapse destination to minimal 1x1 when hidden; position is moved off-surface by slot.
            MarshalVoid(viewport, WP_VIEWPORT_SET_DESTINATION, WlArgument.FromInt(1), WlArgument.FromInt(1));
        }
    }

    public void CommitSurface(IntPtr surface)
    {
        if (surface == IntPtr.Zero) return;
        MarshalVoid(surface, WL_SURFACE_COMMIT);
    }

    public void DestroyViewport(IntPtr viewport)
    {
        if (viewport != IntPtr.Zero) MarshalDestroy(viewport, WP_VIEWPORT_DESTROY);
    }

    public void DestroySubsurface(IntPtr subsurface)
    {
        if (subsurface != IntPtr.Zero) MarshalDestroy(subsurface, WL_SUBSURFACE_DESTROY);
    }

    public void Flush()
    {
        if (_platform.Display != IntPtr.Zero) wl_display_flush(_platform.Display);
    }
}

internal sealed class WaylandFallbackSubsurfaceBackend : IWaylandSubsurfaceBackend
{
    public static readonly WaylandFallbackSubsurfaceBackend Instance = new();

    public bool IsSubcompositorAvailable => false;
    public IntPtr CreateSubsurface(IntPtr childSurface, IntPtr parentSurface) => IntPtr.Zero;
    public IntPtr CreateViewport(IntPtr childSurface) => IntPtr.Zero;
    public void SetPosition(IntPtr subsurface, int x, int y) { }
    public void PlaceAbove(IntPtr subsurface, IntPtr siblingSurface) { }
    public void SetSync(IntPtr subsurface) { }
    public void SetDesync(IntPtr subsurface) { }
    public void SetViewport(IntPtr viewport, in WaylandSubsurfaceGeometry geometry) { }
    public void CommitSurface(IntPtr surface) { }
    public void DestroyViewport(IntPtr viewport) { }
    public void DestroySubsurface(IntPtr subsurface) { }
    public void Flush() { }
}

/// <summary>
/// Wayland window-level native view host manager backed by <c>wl_subcompositor</c>/<c>wl_subsurface</c>
/// (with optional <c>wp_viewporter</c> clipping and safe fallback when the compositor does not advertise
/// <c>wl_subcompositor</c>). Exposed via <c>WaylandWindow.GetFeature&lt;NativeViewHostManager&gt;()</c>.
/// </summary>
internal sealed partial class WaylandNativeViewHostManager : NativeViewHostManager
{
    readonly IWaylandSubsurfaceBackend _backend;
    readonly Func<IntPtr> _parentSurfaceProvider;
    readonly Func<bool> _isWindowClosed;
    readonly Action? _requestParentCommit;
    readonly List<WaylandNativeViewSlot> _slots = new();
    int _nextSlotId = 1;
    int _transactionDepth;
    bool _dirtyInTransaction;
    bool _parentChanged;
    bool _hasSynchronizedViews;

    internal WaylandNativeViewHostManager(WaylandWindow window, WaylandPlatform platform)
        : this(
            platform.Subcompositor != IntPtr.Zero
                ? (IWaylandSubsurfaceBackend)new WaylandLiveSubsurfaceBackend(platform)
                : WaylandFallbackSubsurfaceBackend.Instance,
            () => window.WlSurface,
            () => window.IsClosed,
            window.RequestSubsurfaceCommit)
    {
    }

    internal WaylandNativeViewHostManager(
        IWaylandSubsurfaceBackend backend,
        Func<IntPtr> parentSurfaceProvider,
        Func<bool>? isWindowClosed = null,
        Action? requestParentCommit = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _parentSurfaceProvider = parentSurfaceProvider ?? throw new ArgumentNullException(nameof(parentSurfaceProvider));
        _isWindowClosed = isWindowClosed ?? (static () => false);
        _requestParentCommit = requestParentCommit;
    }

    public bool IsSubcompositorAvailable => _backend.IsSubcompositorAvailable;
    internal int ActiveSlotCount => _slots.Count;
    internal bool InTransaction => _transactionDepth > 0;
    internal IWaylandSubsurfaceBackend Backend => _backend;

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        if (handle.IsEmpty)
            throw new ArgumentException("Wayland NativeViewHandle must specify a wl_surface pointer or non-empty tag.", nameof(handle));

        var view = _views?.GetValueOrDefault(handle.Handle);
        IntPtr parentSurface = _parentSurfaceProvider();
        IntPtr subsurface = IntPtr.Zero;
        IntPtr viewport = IntPtr.Zero;

        if (!_isWindowClosed() && handle.Handle != IntPtr.Zero && parentSurface != IntPtr.Zero && _backend.IsSubcompositorAvailable)
        {
            subsurface = _backend.CreateSubsurface(handle.Handle, parentSurface);
            if (subsurface != IntPtr.Zero && view is null)
                viewport = _backend.CreateViewport(handle.Handle);
        }

        int id = _nextSlotId++;
        var slot = new WaylandNativeViewSlot(this, id, handle, subsurface, viewport) { View = view };
        _slots.Add(slot);

        if (subsurface != IntPtr.Zero) NotifySlotUpdated();

        return slot;
    }

    // 子表面创建时已经 set_sync，整个生命周期内均使用同步模式。
    public override void BeginLayoutTransaction() => _transactionDepth++;

    public override void EndLayoutTransaction()
    {
        if (_transactionDepth == 0) return;
        _transactionDepth--;
        if (_transactionDepth == 0 && _dirtyInTransaction)
        {
            _dirtyInTransaction = false;
            if (!_isWindowClosed()) ApplyStackingAndCommit();
        }
    }

    internal void NotifySlotUpdated()
    {
        if (_isWindowClosed()) return;
        if (_transactionDepth > 0)
        {
            _dirtyInTransaction = true;
            return;
        }
        ApplyStackingAndCommit();
    }

    internal void Remove(WaylandNativeViewSlot slot)
    {
        ForgetInput(slot);
        _slots.Remove(slot);
        if (_isWindowClosed()) return;
        _parentChanged = true;
        NotifySlotUpdated();
    }

    internal void Reparent(IntPtr parent)
    {
        foreach (var slot in _slots) slot.Reparent(parent);
        if (_slots.Count > 0) NotifySlotUpdated();
    }

    internal void DisposeAll()
    {
        for (int i = _slots.Count - 1; i >= 0; i--)
            _slots[i].Dispose();
        _slots.Clear();
        if (_views is null) return;
        var views = _views;
        _views = null;
        foreach (var view in views.Values) view.Dispose();
    }

    void ApplyStackingAndCommit()
    {
        IntPtr parentSurface = _parentSurfaceProvider();
        if (parentSurface == IntPtr.Zero || !_backend.IsSubcompositorAvailable) return;

        bool restack = false;
        bool changed = _parentChanged;
        _parentChanged = false;
        foreach (var slot in _slots)
            changed |= slot.ApplyLayout(ref restack, ref _hasSynchronizedViews);

        if (restack)
        {
            var stackItems = new List<WaylandSubsurfaceStackItem>(_slots.Count);
            for (int i = 0; i < _slots.Count; i++)
            {
                var s = _slots[i];
                stackItems.Add(new WaylandSubsurfaceStackItem(
                    s.SlotId,
                    s.Handle.Handle,
                    s.Subsurface,
                    s.CurrentGeometry.ZOrder,
                    i,
                    s.CurrentGeometry.IsVisible));
            }

            var commands = WaylandNativeViewLayoutMath.ComputeStackingOrder(parentSurface, stackItems);
            for (int i = 0; i < commands.Count; i++)
                _backend.PlaceAbove(commands[i].Subsurface, commands[i].PlaceAboveSurface);
        }

        if (changed || restack) CommitParentAndFlush();
    }

    // 布局更新必须和父表面原子生效。提交后允许框架管理的视图独立刷新，
    // 否则每帧网页动画都需要额外提交一次完全不变的父表面。
    internal void OnParentCommitted()
    {
        if (!_hasSynchronizedViews) return;
        _hasSynchronizedViews = false;
        foreach (var slot in _slots)
            slot.ResumeIndependentFrames();
    }

    void CommitParentAndFlush()
    {
        // 父表面可能尚未 Show 或正在切换输出，必须等角色的初始状态配置完毕再提交。
        if (_requestParentCommit is not null)
        {
            _requestParentCommit();
            return;
        }
        IntPtr parentSurface = _parentSurfaceProvider();
        if (parentSurface != IntPtr.Zero)
        {
            _backend.CommitSurface(parentSurface);
            OnParentCommitted();
        }
        _backend.Flush();
    }
}

/// <summary>Individual native child surface slot attached to a <see cref="WaylandNativeViewHostManager"/>.</summary>
internal sealed class WaylandNativeViewSlot : NativeViewSlot
{
    const int HiddenOffscreenCoord = -100000;

    readonly WaylandNativeViewHostManager _owner;
    IntPtr _subsurface;
    IntPtr _viewport;
    WaylandSubsurfaceGeometry _geometry;
    WaylandSubsurfaceGeometry? _applied;
    bool _attached;
    bool _hasLayout;
    bool _focused;
    bool _disposed;

    internal WaylandNativeViewSlot(
        WaylandNativeViewHostManager owner,
        int slotId,
        NativeViewHandle handle,
        IntPtr subsurface,
        IntPtr viewport)
    {
        _owner = owner;
        SlotId = slotId;
        Handle = handle;
        _subsurface = subsurface;
        _viewport = viewport;
    }

    internal IWaylandEmbeddedView? View { get; init; }
    NativeViewLayout _layout;
    bool _layoutDirty;
    bool _synchronized;

    internal int SlotId { get; }
    internal IntPtr Subsurface => _subsurface;
    internal IntPtr Viewport => _viewport;
    internal WaylandSubsurfaceGeometry CurrentGeometry => _geometry;
    internal bool IsDisposed => _disposed;

    public override NativeViewHandle Handle { get; }

    internal void Reparent(IntPtr parent)
    {
        if (_disposed || _subsurface == IntPtr.Zero) return;
        var backend = _owner.Backend;
        backend.DestroySubsurface(_subsurface);
        _subsurface = backend.CreateSubsurface(Handle.Handle, parent);
        if (_subsurface == IntPtr.Zero) return;
        _attached = false;
        _applied = null;
    }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed) return;

        WaylandSubsurfaceGeometry next = WaylandNativeViewLayoutMath.Compute(in layout);
        if (_hasLayout && next.Equals(_geometry) && (View is null || layout.Equals(_layout))) return;
        if (View is not null)
        {
            _layout = layout;
            _layoutDirty = true;
        }

        _geometry = next;
        _hasLayout = true;
        if (_subsurface != IntPtr.Zero) _owner.NotifySlotUpdated();
    }

    internal void ResumeIndependentFrames()
    {
        if (!_synchronized || _subsurface == IntPtr.Zero) return;
        _synchronized = false;
        _owner.Backend.SetDesync(_subsurface);
    }

    internal bool ApplyLayout(ref bool restack, ref bool hasSynchronizedViews)
    {
        if (_subsurface == IntPtr.Zero) return false;
        bool attach = !_attached;
        _attached = true;
        var backend = _owner.Backend;
        bool synchronize = View is not null && (attach || _layoutDirty);
        if (synchronize)
        {
            // wl_subsurface 创建时默认处于同步模式。外部子表面延续该默认行为。
            if (!attach && !_synchronized) backend.SetSync(_subsurface);
            _synchronized = hasSynchronizedViews = true;
        }

        bool viewportChanged = false;
        bool moved = false;
        if (_hasLayout && (!_applied.HasValue || !_applied.Value.Equals(_geometry)))
        {
            var old = _applied.GetValueOrDefault();
            bool visibility = !_applied.HasValue || old.IsVisible != _geometry.IsVisible;
            moved = visibility || (_geometry.IsVisible && (old.X != _geometry.X || old.Y != _geometry.Y));
            if (moved)
                backend.SetPosition(_subsurface, _geometry.IsVisible ? _geometry.X : HiddenOffscreenCoord,
                    _geometry.IsVisible ? _geometry.Y : HiddenOffscreenCoord);

            restack |= _geometry.IsVisible && (visibility || old.ZOrder != _geometry.ZOrder);
            viewportChanged = _viewport != IntPtr.Zero &&
                (visibility || (_geometry.IsVisible && !SameViewport(in old, in _geometry)));
            if (viewportChanged) backend.SetViewport(_viewport, in _geometry);
            _applied = _geometry;
        }

        if (_layoutDirty)
        {
            _layoutDirty = false;
            if (!_geometry.IsVisible) _owner.ForgetInput(this);
            View?.SetLayout(in _layout, in _geometry);
            if (_focused) _owner.SetFocus(this, true);
        }

        // 位置和层次由父表面提交。只有 viewport 变化或新挂接时才需提交子表面。
        if (attach || viewportChanged) backend.CommitSurface(Handle.Handle);
        return attach || moved || viewportChanged || synchronize;
    }

    static bool SameViewport(in WaylandSubsurfaceGeometry a, in WaylandSubsurfaceGeometry b) =>
        a.Width == b.Width && a.Height == b.Height && a.IsClipped == b.IsClipped &&
        (!a.IsClipped || (a.SourceFixedX == b.SourceFixedX && a.SourceFixedY == b.SourceFixedY &&
            a.SourceFixedWidth == b.SourceFixedWidth && a.SourceFixedHeight == b.SourceFixedHeight));

    public override void Focus()
    {
        if (_disposed || _focused) return;
        _focused = true;
        _owner.SetFocus(this, true);
        Events?.OnNativeFocused();
    }

    public override void Blur()
    {
        if (_disposed || !_focused) return;
        _focused = false;
        _owner.SetFocus(this, false);
        Events?.OnNativeBlurred();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_focused)
        {
            _focused = false;
            _owner.SetFocus(this, false);
            Events?.OnNativeBlurred();
        }

        View?.SetLayout(default, default);
        if (_viewport != IntPtr.Zero)
        {
            _owner.Backend.DestroyViewport(_viewport);
            _viewport = IntPtr.Zero;
        }
        if (_subsurface != IntPtr.Zero)
        {
            _owner.Backend.DestroySubsurface(_subsurface);
            _subsurface = IntPtr.Zero;
        }

        _owner.Remove(this);
    }
}
