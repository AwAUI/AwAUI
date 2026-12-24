using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using AwAUI.Controls;
using AwAUI.Controls.Primitives;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>Interaction kind forwarded to a <see cref="ChartAdapterControl"/> subclass.</summary>
public enum ChartInteractionKind : byte
{
    Hover,
    Pan,
    Zoom,
    Click,
    Leave,
}

/// <summary>Normalized pointer/wheel interaction payload for third-party chart adapters.</summary>
public readonly struct ChartPointerInteraction
{
    public ChartPointerInteraction(
        ChartInteractionKind kind,
        Point localPosition,
        Point delta,
        double zoomFactor,
        Size logicalSize)
    {
        Kind = kind;
        LocalPosition = localPosition;
        Delta = delta;
        ZoomFactor = zoomFactor;
        LogicalSize = logicalSize;
    }

    public ChartInteractionKind Kind { get; }
    public Point LocalPosition { get; }
    public Point Delta { get; }
    public double ZoomFactor { get; }
    public Size LogicalSize { get; }
}

/// <summary>
/// Unified host base class for integrating third-party pure-.NET charting libraries (e.g., OxyPlot, ScottPlot, LiveCharts2)
/// or custom high-density visualizations into AwAUI (D23 / D72).
/// <para>
/// Provides dual-layer incremental <see cref="DrawingSurface"/> rendering (static chart data layer + independent 60/120fps
/// hover/crosshair overlay), responsive DPR-aware sizing, pointer pan/wheel zoom, keyboard data-point navigation,
/// ARIA semantics, <see cref="ChartSyncGroup"/> synchronization, and inline or <see cref="Portal"/> + <see cref="PopperEngine"/> tooltips.
/// </para>
/// </summary>
public abstract partial class ChartAdapterControl : Control
{
    static readonly Stroke s_crosshairStroke = new(1f, StrokeCap.Butt, StrokeJoin.Miter, 4f, new[] { 4f, 3f });
    static readonly Stroke s_ringStroke = new(1.5f);

    static readonly PopperMiddleware[] TooltipMiddleware =
    {
        new OffsetMiddleware(8f),
        new FlipMiddleware(),
        new ShiftMiddleware(),
    };

    readonly State<ChartHitTestResult?> _hovered = new((ChartHitTestResult?)null);
    readonly State<int?> _activeDataPoint = new((int?)null);
    readonly State<Size?> _measuredSize = new((Size?)null);
    readonly List<Ref<Element>> _dataPointRefs = new();
    readonly Ref<Element> _hostRef = new();
    readonly Ref<Element> _dataSurfaceRef = new();
    readonly Ref<Element> _overlaySurfaceRef = new();
    readonly Action<DrawingSurfacePaintContext> _drawDataLayer;
    readonly Action<DrawingSurfacePaintContext> _drawOverlayLayer;
    readonly Action<Rect, float> _onContentBoxChanged;

    ChartHitTestResult? _renderedHit;
    double? _renderedCrosshairX;
    bool _dragging;
    Point _lastDragPos;
    float _lastScale = 1f;
    int _dataVersion = 1;
    int _overlayVersion = 1;
    int _dataPointCount;
    int _dataRenderCount;
    int _overlayRenderCount;

    protected ChartAdapterControl()
    {
        _drawDataLayer = OnDrawDataLayer;
        _drawOverlayLayer = OnDrawOverlayLayer;
        _onContentBoxChanged = OnAdapterContentBoxChanged;
    }

    public string? Title { get; set; }
    /// <summary>
    /// Chart width in logical pixels. When <see cref="Responsive"/> is <c>true</c>, a value other than the default 480 caps the
    /// width; the default does not limit it.
    /// </summary>
    public float Width { get; set; } = ChartBase.DefaultWidth;
    public float Height { get; set; } = 300f;
    public bool Responsive { get; set; } = true;
    public bool EnableZoomPan { get; set; } = true;
    public bool ShowTooltip { get; set; } = true;
    public bool UsePortalTooltip { get; set; }
    public bool ShowCrosshair { get; set; } = true;
    public bool KeyboardNavigationEnabled { get; set; } = true;
    public string? AccessibilitySummary { get; set; }
    public Color CrosshairColor { get; set; } = Color.FromRgba(100, 116, 139, 150);

    public ChartViewportController? Viewport { get; set; }
    public ChartSyncGroup? SyncGroup { get; set; }
    public Action<ChartHitTestResult?>? HoveredChanged { get; set; }

    public int DataRenderCount => _dataRenderCount;
    public int OverlayRenderCount => _overlayRenderCount;

    /// <summary>Invalidates the underlying chart data layer without rebuilding parent components.</summary>
    public void InvalidateChart()
    {
        if (_dataSurfaceRef.Current is DrawingSurfaceElement el)
            el.InvalidatePaint();
        else
            _dataVersion++;
    }

    /// <summary>Invalidates only the interactive overlay layer (crosshair / highlight / selection).</summary>
    public void InvalidateOverlay()
    {
        if (_overlaySurfaceRef.Current is DrawingSurfaceElement el)
            el.InvalidatePaint();
        else
            _overlayVersion++;
    }

    /// <summary>Renders the primary chart layer onto <paramref name="context"/>.</summary>
    protected abstract void RenderDataLayer(DrawingSurfacePaintContext context);

    /// <summary>Called when the layout content box or DPI scale changes.</summary>
    protected virtual void OnViewportSizeChanged(Size logicalSize, float scale) { }

    /// <summary>Maps a pointer position in local host coordinates to a hovered data element, or null.</summary>
    protected virtual ChartHitTestResult? HitTestData(Point localPoint, Size logicalSize) => null;

    /// <summary>Returns keyboard-navigable data points for accessibility and arrow-key exploration.</summary>
    protected virtual IReadOnlyList<ChartHitTestResult> GetAccessibleDataPoints(Size logicalSize) => Array.Empty<ChartHitTestResult>();

    /// <summary>Handles pan, zoom, hover, click, or leave interactions.</summary>
    protected virtual void OnInteraction(ChartPointerInteraction interaction)
    {
        if (!EnableZoomPan || Viewport is null || interaction.LogicalSize.Width <= 0 || interaction.LogicalSize.Height <= 0)
            return;

        if (interaction.Kind == ChartInteractionKind.Zoom && Math.Abs(interaction.ZoomFactor - 1.0) > 1e-6)
        {
            double nx = interaction.LocalPosition.X / interaction.LogicalSize.Width;
            double ny = 1.0 - interaction.LocalPosition.Y / interaction.LogicalSize.Height;
            Viewport.ZoomAt(nx, ny, interaction.ZoomFactor, interaction.ZoomFactor);
            InvalidateChart();
        }
        else if (interaction.Kind == ChartInteractionKind.Pan)
        {
            double dx = -interaction.Delta.X / interaction.LogicalSize.Width;
            double dy = interaction.Delta.Y / interaction.LogicalSize.Height;
            Viewport.PanByNormalized(dx, dy);
            InvalidateChart();
        }
    }

    /// <summary>Maps a synchronized X data coordinate from <see cref="SyncGroup"/> to a pixel X coordinate.</summary>
    protected virtual float? MapCrosshairXToPixel(double xValue, Rect bounds) => null;

    /// <summary>Renders hover highlights and crosshairs onto the independent overlay surface.</summary>
    protected virtual void RenderOverlay(DrawingContext dc, Rect bounds, ChartHitTestResult? activeHit)
    {
        if (ShowCrosshair && activeHit is not null)
        {
            float cx = Math.Clamp(activeHit.Anchor.X, bounds.Left, bounds.Right);
            dc.DrawLine(
                new Point(cx, bounds.Top),
                new Point(cx, bounds.Bottom),
                CrosshairColor,
                s_crosshairStroke);
            dc.FillCircle(activeHit.Anchor, 5f, activeHit.Color);
            dc.StrokePath(
                VectorPath.FromEllipse(new Rect(activeHit.Anchor.X - 6.5f, activeHit.Anchor.Y - 6.5f, 13f, 13f)),
                Color.White,
                s_ringStroke);
        }
    }

    protected Size ResolveEffectiveSize()
    {
        if (Responsive && _measuredSize.Value is { Width: > 1f, Height: > 1f } m)
            return m;
        return new Size(Width, Height);
    }

    protected override Node Build()
    {
        // Subscribe to reactive viewport/sync states if attached
        _ = Viewport?.XRange.Value;
        _ = Viewport?.YRange.Value;
        double? syncedX = SyncGroup?.SharedCrosshairX.Value;

        var pointerHit = _hovered.Value;
        int? activeIdx = _activeDataPoint.Value;
        var effectiveSize = ResolveEffectiveSize();

        var dataPoints = KeyboardNavigationEnabled
            ? GetAccessibleDataPoints(effectiveSize)
            : Array.Empty<ChartHitTestResult>();
        _dataPointCount = dataPoints.Count;
        while (_dataPointRefs.Count < dataPoints.Count) _dataPointRefs.Add(new Ref<Element>());

        ChartHitTestResult? keyboardHit = activeIdx is int idx && idx >= 0 && idx < dataPoints.Count
            ? dataPoints[idx]
            : null;
        var activeHit = keyboardHit ?? pointerHit;

        if (!ReferenceEquals(_renderedHit, activeHit) || !Nullable.Equals(_renderedCrosshairX, syncedX))
        {
            _renderedHit = activeHit;
            _renderedCrosshairX = syncedX;
            _overlayVersion++;
        }

        string rootStyle = ChartBase.RootWidthStyle(Responsive, Width) + "display:flex;flex-direction:column;gap:6px;position:relative;";
        var root = Apply(new Div { Style = rootStyle }, "aw-chart-adapter");

        if (!string.IsNullOrWhiteSpace(Title))
        {
            var titleNode = new Div
            {
                Style = "font-weight:600;font-size:14px;line-height:1.3;",
                Children = { new UIText(Title) },
            };
            titleNode.Attributes["part"] = "title";
            root.Children.Add(titleNode);
        }

        var plotChildren = new NodeList();
        var canvasChildren = new NodeList();
        var dataSurface = new DrawingSurface
        {
            Width = Responsive ? null : effectiveSize.Width,
            Height = Responsive ? null : effectiveSize.Height,
            Style = Responsive
                ? "position:absolute;left:0;top:0;right:0;bottom:0;width:100%;height:100%;"
                : $"position:absolute;left:0;top:0;width:{Fmt(effectiveSize.Width)}px;height:{Fmt(effectiveSize.Height)}px;",
            Draw = _drawDataLayer,
            PaintVersion = _dataVersion,
            AlwaysRepaint = false,
            OnContentBoxChanged = _onContentBoxChanged,
            Ref = _dataSurfaceRef,
        };
        dataSurface.Attributes["part"] = "vector";
        dataSurface.Attributes["aria-hidden"] = "true";
        plotChildren.Add(dataSurface);

        var overlaySurface = new DrawingSurface
        {
            Width = Responsive ? null : effectiveSize.Width,
            Height = Responsive ? null : effectiveSize.Height,
            Style = Responsive
                ? "position:absolute;left:0;top:0;right:0;bottom:0;width:100%;height:100%;pointer-events:none;"
                : $"position:absolute;left:0;top:0;width:{Fmt(effectiveSize.Width)}px;height:{Fmt(effectiveSize.Height)}px;pointer-events:none;",
            Draw = _drawOverlayLayer,
            PaintVersion = _overlayVersion,
            AlwaysRepaint = false,
            Ref = _overlaySurfaceRef,
        };
        overlaySurface.Attributes["part"] = "overlay";
        overlaySurface.Attributes["aria-hidden"] = "true";
        plotChildren.Add(overlaySurface);

        if (KeyboardNavigationEnabled)
        {
            for (int i = 0; i < dataPoints.Count; i++)
            {
                var pt = dataPoints[i];
                int captured = i;
                var target = new Div
                {
                    Key = "adapter-point-" + i,
                    Ref = _dataPointRefs[i],
                    Role = Role.ListItem,
                    TabIndex = -1,
                    AriaLabel = pt.TooltipText,
                    Style = "width:14px;height:14px;border-radius:9999px;pointer-events:none;",
                    OnFocus = _ => _activeDataPoint.Value = captured,
                    OnBlur = _ => { if (_activeDataPoint.Value == captured) _activeDataPoint.Value = null; },
                };
                target.Attributes["part"] = "data-point";
                target.Attributes["data-point-index"] = i.ToString(CultureInfo.InvariantCulture);
                canvasChildren.Add(Canvas.SetPosition(target, left: pt.Anchor.X - 7f, top: pt.Anchor.Y - 7f));
            }
        }

        if (ShowTooltip && activeHit is not null && !UsePortalTooltip)
        {
            float tx = Math.Max(4f, Math.Min(effectiveSize.Width - 140f, activeHit.Anchor.X + 8f));
            float ty = Math.Max(4f, activeHit.Anchor.Y - 28f);
            canvasChildren.Add(Canvas.SetPosition(BuildTooltip(activeHit), left: tx, top: ty));
        }

        string hostStyle = Responsive
            ? $"width:100%;height:{Fmt(Height)}px;position:relative;overflow:hidden;"
            : $"width:{Fmt(Width)}px;height:{Fmt(Height)}px;position:relative;overflow:hidden;";

        plotChildren.Add(new Canvas { Style = hostStyle, Children = canvasChildren });

        var plotHost = new Div
        {
            Ref = _hostRef,
            Style = hostStyle,
            Children = plotChildren,
            OnPointerDown = e =>
            {
                var size = ResolveInteractionSize(e.CurrentTarget as Element, effectiveSize, out var origin);
                var local = new Point(e.Position.X - origin.X, e.Position.Y - origin.Y);
                if (EnableZoomPan && e.IsPrimary)
                {
                    _dragging = true;
                    _lastDragPos = local;
                }
                OnInteraction(new ChartPointerInteraction(ChartInteractionKind.Click, local, default, 1.0, size));
            },
            OnPointerUp = _ => _dragging = false,
            OnPointerMove = e =>
            {
                var size = ResolveInteractionSize(e.CurrentTarget as Element, effectiveSize, out var origin);
                var local = new Point(e.Position.X - origin.X, e.Position.Y - origin.Y);
                if (_dragging && EnableZoomPan)
                {
                    var delta = new Point(local.X - _lastDragPos.X, local.Y - _lastDragPos.Y);
                    _lastDragPos = local;
                    OnInteraction(new ChartPointerInteraction(ChartInteractionKind.Pan, local, delta, 1.0, size));
                    return;
                }
                var hit = HitTestData(local, size);
                if (!ReferenceEquals(hit, _hovered.Value))
                {
                    _hovered.Value = hit;
                    HoveredChanged?.Invoke(hit);
                    SyncGroup?.SetCrosshair(hit?.XValue);
                }
                OnInteraction(new ChartPointerInteraction(ChartInteractionKind.Hover, local, default, 1.0, size));
            },
            OnPointerLeave = _ =>
            {
                _dragging = false;
                if (_hovered.Value is not null)
                {
                    _hovered.Value = null;
                    HoveredChanged?.Invoke(null);
                    SyncGroup?.SetCrosshair(null);
                }
                OnInteraction(new ChartPointerInteraction(ChartInteractionKind.Leave, default, default, 1.0, effectiveSize));
            },
            OnWheel = e =>
            {
                if (!EnableZoomPan || MathF.Abs(e.DeltaY) < 1e-4f) return;
                var size = ResolveInteractionSize(e.CurrentTarget as Element, effectiveSize, out var origin);
                var local = new Point(e.Position.X - origin.X, e.Position.Y - origin.Y);
                double factor = e.DeltaY > 0 ? 1.15 : 1.0 / 1.15;
                OnInteraction(new ChartPointerInteraction(ChartInteractionKind.Zoom, local, new Point(e.DeltaX, e.DeltaY), factor, size));
                e.PreventDefault();
            },
            OnKeyDown = OnHostKeyDown,
        };
        plotHost.Attributes["part"] = "plot";
        plotHost.Role = KeyboardNavigationEnabled ? Role.List : Role.Image;
        plotHost.TabIndex = KeyboardNavigationEnabled && dataPoints.Count > 0 ? 0 : (int?)null;
        plotHost.AriaLabel = AccessibilitySummary ?? Title ?? GetType().Name;
        root.Children.Add(plotHost);

        if (ShowTooltip && activeHit is not null && UsePortalTooltip)
        {
            var hostRect = _hostRef.Current?.GetBoundingClientRect() ?? new Rect(0, 0, effectiveSize.Width, effectiveSize.Height);
            var anchor = new Rect(hostRect.X + activeHit.Anchor.X - 4f, hostRect.Y + activeHit.Anchor.Y - 4f, 8f, 8f);
            float estWidth = Math.Clamp(activeHit.TooltipText.Length * 7f + 16f, 64f, 260f);
            var viewport = Root?.Pipeline is RenderPipeline pipe
                ? new Rect(0, 0, pipe.Viewport.Width, pipe.Viewport.Height)
                : new Rect(0, 0, Math.Max(hostRect.Right + 160f, 800f), Math.Max(hostRect.Bottom + 80f, 600f));
            var computed = PopperEngine.ComputePosition(
                anchor,
                new Size(estWidth, 26f),
                new PopperEnvironment(viewport),
                Placement.Top,
                TooltipMiddleware);
            var tooltip = BuildTooltip(activeHit);
            tooltip.Style = $"position:fixed;left:{Fmt(computed.X)}px;top:{Fmt(computed.Y)}px;background-color:var(--aw-tooltip-bg, #0f172a);color:var(--aw-tooltip-fg, #f8fafc);padding:4px 8px;border-radius:4px;font-size:11px;white-space:nowrap;pointer-events:none;";
            root.Children.Add(new Portal { ZOrder = OverlayZOrder.Tooltip, Children = { tooltip } });
        }

        return root;
    }

    static Div BuildTooltip(ChartHitTestResult hit)
    {
        var tip = new Div
        {
            Role = Role.Tooltip,
            Style = "background-color:var(--aw-tooltip-bg, #0f172a);color:var(--aw-tooltip-fg, #f8fafc);padding:4px 8px;border-radius:4px;font-size:11px;white-space:nowrap;pointer-events:none;",
            Children = { new UIText(hit.TooltipText) },
        };
        tip.Attributes["part"] = "tooltip";
        tip.Attributes["aria-live"] = "polite";
        return tip;
    }

    static Size ResolveInteractionSize(Element? target, Size fallback, out Point origin)
    {
        if (target is not null)
        {
            var r = target.GetBoundingClientRect();
            origin = new Point(r.X, r.Y);
            if (r.Width > 0 && r.Height > 0) return new Size(r.Width, r.Height);
        }
        origin = default;
        return fallback;
    }

    void OnDrawDataLayer(DrawingSurfacePaintContext ctx)
    {
        _dataRenderCount++;
        RenderDataLayer(ctx);
    }

    void OnDrawOverlayLayer(DrawingSurfacePaintContext ctx)
    {
        _overlayRenderCount++;
        RenderOverlay(ctx.DrawingContext, ctx.ContentBox, _renderedHit);
        if (_renderedHit is null && _renderedCrosshairX is double syncX)
        {
            float? px = MapCrosshairXToPixel(syncX, ctx.ContentBox);
            if (px is float x && x >= ctx.ContentBox.Left && x <= ctx.ContentBox.Right)
            {
                ctx.DrawingContext.DrawLine(
                    new Point(x, ctx.ContentBox.Top),
                    new Point(x, ctx.ContentBox.Bottom),
                    CrosshairColor,
                    s_crosshairStroke);
            }
        }
    }

    void OnAdapterContentBoxChanged(Rect box, float scale)
    {
        bool sizeChanged = _measuredSize.Peek() is not { } prev
            || MathF.Abs(prev.Width - box.Width) >= 0.5f
            || MathF.Abs(prev.Height - box.Height) >= 0.5f;
        bool scaleChanged = MathF.Abs(_lastScale - scale) >= 0.01f;
        if (!sizeChanged && !scaleChanged) return;

        _lastScale = scale;
        var next = new Size(box.Width, box.Height);
        if (Responsive && sizeChanged)
            _measuredSize.Value = next;
        OnViewportSizeChanged(next, scale);
    }

    void OnHostKeyDown(KeyEvent e)
    {
        if (!KeyboardNavigationEnabled || e.DefaultPrevented || _dataPointCount == 0) return;
        if (e.Key is "ArrowLeft" or "ArrowRight")
        {
            int delta = e.Key == "ArrowRight" ? 1 : -1;
            int? cur = _activeDataPoint.Value;
            int next = cur is int idx ? idx + delta : (delta > 0 ? 0 : _dataPointCount - 1);
            if ((uint)next < (uint)_dataPointCount && _dataPointRefs[next].Current is { } el)
            {
                if (el.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard, PreventScroll = true }))
                    e.PreventDefault();
            }
        }
        else if (e.Key == "Escape")
        {
            _activeDataPoint.Value = null;
            _hovered.Value = null;
            HoveredChanged?.Invoke(null);
            SyncGroup?.SetCrosshair(null);
            _hostRef.Current?.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard, PreventScroll = true });
            e.PreventDefault();
        }
    }

    static string Fmt(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>
/// Tier 3 Path 3A (recommended): Pure vector chart adapter base class.
/// Subclasses bridge third-party engines (e.g., OxyPlot <c>IRenderContext</c> or custom plotters)
/// directly onto AwAUI's <see cref="DrawingContext"/> for crisp DPI-independent rendering and zero bitmap copies.
/// </summary>
public abstract partial class VectorChartAdapter : ChartAdapterControl
{
    protected sealed override void RenderDataLayer(DrawingSurfacePaintContext context) =>
        RenderVectorChart(context);

    protected abstract void RenderVectorChart(DrawingSurfacePaintContext context);
}

/// <summary>
/// Tier 3 Path 3B (pragmatic fallback): Offscreen raster bitmap chart adapter base class.
/// Designed for raster-oriented libraries (such as ScottPlot or Skia-backed engines):
/// manages a DPI-scaled reusable <see cref="Bitmap"/> and pixel staging buffer, automatically disposes it on unmount,
/// and keeps hover crosshairs/tooltips on AwAUI's native vector overlay layer at full frame rate.
/// </summary>
public abstract partial class RasterChartAdapter : ChartAdapterControl
{
    Bitmap? _bitmap;
    byte[]? _staging;
    int _bitmapAllocations;

    /// <summary>
    /// When <c>true</c>, pixels written by <see cref="RenderToPixels"/> are already premultiplied RGBA8888;
    /// when <c>false</c> (default), straight RGBA8888 pixels are premultiplied automatically during upload.
    /// </summary>
    public bool PixelsArePremultiplied { get; set; }

    /// <summary>Number of times an offscreen <see cref="Bitmap"/> has been allocated (for reuse diagnostics).</summary>
    public int BitmapAllocationCount => _bitmapAllocations;

    /// <summary>
    /// Writes the rendered chart frame into <paramref name="rgbaBuffer"/> (row-major, <c>pixelWidth * pixelHeight * 4</c> bytes).
    /// Return <c>true</c> if pixels were updated, or <c>false</c> to reuse the previous frame.
    /// </summary>
    protected abstract bool RenderToPixels(Span<byte> rgbaBuffer, int pixelWidth, int pixelHeight, float scale);

    protected sealed override void RenderDataLayer(DrawingSurfacePaintContext context)
    {
        int pw = Math.Max(1, (int)MathF.Ceiling(context.ContentBox.Width * Math.Max(1f, context.Scale)));
        int ph = Math.Max(1, (int)MathF.Ceiling(context.ContentBox.Height * Math.Max(1f, context.Scale)));

        if (_bitmap is null || _bitmap.IsDisposed || _bitmap.Width != pw || _bitmap.Height != ph)
        {
            _bitmap?.Dispose();
            _bitmap = new Bitmap(new PixelSize(pw, ph), PixelFormat.Rgba8888);
            _staging = new byte[pw * ph * 4];
            _bitmapAllocations++;
        }

        var buffer = _staging!;
        if (RenderToPixels(buffer, pw, ph, context.Scale))
        {
            int rowBytes = pw * 4;
            for (int y = 0; y < ph; y++)
            {
                var dst = _bitmap.GetRow(y);
                var src = buffer.AsSpan(y * rowBytes, rowBytes);
                if (PixelsArePremultiplied)
                {
                    src.CopyTo(dst);
                }
                else
                {
                    var src32 = MemoryMarshal.Cast<byte, uint>(src);
                    var dst32 = MemoryMarshal.Cast<byte, uint>(dst);
                    for (int p = 0; p < src32.Length; p++)
                    {
                        uint px = src32[p];
                        uint a = px >> 24;
                        if (a == 255u)
                        {
                            dst32[p] = px;
                        }
                        else if (a == 0u)
                        {
                            dst32[p] = 0u;
                        }
                        else
                        {
                            uint r = (((px & 0xFFu) * a) + 127u) / 255u;
                            uint g = ((((px >> 8) & 0xFFu) * a) + 127u) / 255u;
                            uint b = ((((px >> 16) & 0xFFu) * a) + 127u) / 255u;
                            dst32[p] = r | (g << 8) | (b << 16) | (a << 24);
                        }
                    }
                }
            }
            _bitmap.Invalidate();
        }

        context.DrawingContext.DrawImage(_bitmap, context.ContentBox);
    }

    protected override void OnUnmount()
    {
        base.OnUnmount();
        _bitmap?.Dispose();
        _bitmap = null;
        _staging = null;
    }
}
