using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Controls.Primitives;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>
/// Abstract base class for pure-C# self-drawn chart controls (D23 / D71).
/// Provides title, legend, palette, padding, responsive sizing, dual-layer incremental
/// <see cref="DrawingSurface"/> rendering (static data layer + independent hover/crosshair overlay),
/// pointer hover tooltip hit-testing (inline or overflow-safe <see cref="Portal"/> + <see cref="PopperEngine"/>),
/// optional <see cref="ChartSyncGroup"/> crosshair synchronization, and keyboard data-point exploration.
/// </summary>
public abstract partial class ChartBase : Control
{
    private protected static readonly Stroke GridStroke = new(1f);
    private protected void DrawGrid(DrawingContext dc, Rect plot, ChartScale.AxisRange yRange,
        ChartScale.AxisRange? xRange = null)
    {
        Span<LineSegment> lines = stackalloc LineSegment[32];
        int count = 0;
        var ys = yRange.Ticks;
        for (int i = 0; i < ys.Count; i++)
        {
            float y = ChartScale.MapY(ys[i], yRange.Min, yRange.Max, plot);
            lines[count++] = new(new(plot.Left, y), new(plot.Right, y));
            if (count != lines.Length) continue;
            dc.DrawLines(lines, GridColor, GridStroke);
            count = 0;
        }
        if (xRange is { } range)
        {
            var xs = range.Ticks;
            for (int i = 0; i < xs.Count; i++)
            {
                float x = ChartScale.MapX(xs[i], range.Min, range.Max, plot);
                lines[count++] = new(new(x, plot.Top), new(x, plot.Bottom));
                if (count != lines.Length) continue;
                dc.DrawLines(lines, GridColor, GridStroke);
                count = 0;
            }
        }
        if (count != 0) dc.DrawLines(lines[..count], GridColor, GridStroke);
    }

    private protected void DrawAxes(DrawingContext dc, Rect plot) =>
        dc.DrawLines([new(plot.TopLeft, plot.BottomLeft), new(plot.BottomLeft, plot.BottomRight)], AxisColor, GridStroke);

    static readonly Stroke s_crosshairStroke = new(1f, StrokeCap.Butt, StrokeJoin.Miter, 4f, new[] { 4f, 3f });

    static readonly PopperMiddleware[] TooltipMiddleware =
    {
        new OffsetMiddleware(8f),
        new FlipMiddleware(),
        new ShiftMiddleware(),
    };

    readonly State<ChartHitTestResult?> _hovered = new((ChartHitTestResult?)null);
    readonly State<int?> _activeDataPoint = new((int?)null);
    readonly State<bool> _plotFocusVisible = new(false);
    readonly State<Size?> _measuredPlotSize = new((Size?)null);
    readonly List<Ref<Element>> _dataPointRefs = new();
    readonly Ref<Element> _plotRef = new();
    readonly Ref<Element> _dataSurfaceRef = new();
    readonly Ref<Element> _overlaySurfaceRef = new();
    readonly Action<DrawingSurfacePaintContext> _drawDataLayer;
    readonly Action<DrawingSurfacePaintContext> _drawOverlayLayer;
    readonly Action<Rect, float> _onContentBoxChanged;

    ChartHitTestResult? _renderedHighlight;
    IReadOnlyList<ChartHitTestResult> _renderedDataPoints = Array.Empty<ChartHitTestResult>();
    double? _renderedCrosshairX;
    int _dataPointCount;
    int _lastDataSignature;
    bool _hasDataSignature;
    int _dataVersion = 1;
    int _overlayVersion = 1;
    int _dataRenderCount;
    int _overlayRenderCount;

    protected ChartBase()
    {
        _drawDataLayer = OnDrawDataLayer;
        _drawOverlayLayer = OnDrawOverlayLayer;
        _onContentBoxChanged = OnDataContentBoxChanged;
    }

    /// <summary>Optional chart title displayed above the plot.</summary>
    public string? Title { get; set; }

    /// <summary>Whether to display the series/slice legend.</summary>
    public bool ShowLegend { get; set; } = true;

    /// <summary>Optional custom color palette; falls back to <see cref="ChartPalette.Default"/>.</summary>
    public IReadOnlyList<Color>? Palette { get; set; }

    /// <summary>Inner padding around the plot area in logical pixels.</summary>
    public ChartPadding Padding { get; set; } = new(44f, 20f, 16f, 32f);

    internal const float DefaultWidth = 480f;

    /// <summary>
    /// Chart width in logical pixels, also used by offscreen <see cref="RenderDisplayList"/>. When <see cref="Responsive"/> is
    /// <c>true</c>, a value other than the default 480 caps the width; the default does not limit it.
    /// </summary>
    public float Width { get; set; } = DefaultWidth;

    /// <summary>
    /// Plot height in logical pixels, also used by offscreen <see cref="RenderDisplayList"/>. The title and legend are laid out
    /// above the plot and add to the total height unless <see cref="FitHeight"/> is <c>true</c>.
    /// </summary>
    public float Height { get; set; } = 300f;

    /// <summary>When <c>true</c>, <see cref="Height"/> is the total height: the plot takes what the title and legend leave.</summary>
    public bool FitHeight { get; set; }

    /// <summary>When <c>true</c>, the chart stretches to 100% of its parent width. See <see cref="Width"/> for limiting it.</summary>
    public bool Responsive { get; set; } = true;

    /// <summary>Whether to show a hover tooltip when the pointer is over a data element.</summary>
    public bool ShowTooltip { get; set; } = true;

    /// <summary>
    /// When <c>true</c>, renders the hover tooltip in a top-level <see cref="Portal"/> positioned via
    /// <see cref="PopperEngine"/> so it automatically flips and never clips against the plot bounds.
    /// </summary>
    public bool UsePortalTooltip { get; set; }

    /// <summary>Whether to draw a vertical crosshair guideline on the overlay layer for the active point.</summary>
    public bool ShowCrosshair { get; set; }

    /// <summary>Optional multi-chart synchronization group for shared crosshair X position.</summary>
    public ChartSyncGroup? SyncGroup { get; set; }

    /// <summary>Whether the plot is keyboard focusable and arrow keys move through its data points.</summary>
    public bool KeyboardNavigationEnabled { get; set; } = true;

    /// <summary>Optional accessible summary for the plot. A generated summary is used when null.</summary>
    public string? AccessibilitySummary { get; set; }

    /// <summary>Callback invoked when the hovered data element changes.</summary>
    public Action<ChartHitTestResult?>? HoveredChanged { get; set; }

    /// <summary>Optional formatter for Y-axis tick labels. Defaults to <c>value.ToString("0.##", CultureInfo.InvariantCulture)</c>.</summary>
    public Func<double, string>? YAxisLabelFormatter { get; set; }

    /// <summary>Optional formatter for tooltip and data-point accessible text. Defaults to <see cref="ChartHitTestResult.TooltipText"/>.</summary>
    public Func<ChartHitTestResult, string>? TooltipFormatter { get; set; }

    /// <summary>Callback invoked when a bar, slice, or point is clicked (or activated with Enter/Space during keyboard navigation).</summary>
    public Action<ChartHitTestResult>? ItemClicked { get; set; }

    /// <summary>Optional caller-managed version token; increment to force the data layer to re-record.</summary>
    public int DataPaintVersion { get; set; }

    /// <summary>Optional background fill for <see cref="Render"/>.</summary>
    public Color BackgroundColor { get; set; } = Color.Transparent;

    /// <summary>Color used for axes and ticks.</summary>
    public Color AxisColor { get; set; } = Color.FromRgb(148, 163, 184);

    /// <summary>Color used for background gridlines.</summary>
    public Color GridColor { get; set; } = Color.FromRgba(148, 163, 184, 64);

    /// <summary>Color used for crosshair guidelines on the overlay layer.</summary>
    public Color CrosshairColor { get; set; } = Color.FromRgba(100, 116, 139, 140);

    /// <summary>Number of times the static data layer has been recorded (diagnostic/perf verification).</summary>
    public int DataRenderCount => _dataRenderCount;

    /// <summary>Number of times the interactive overlay layer has been recorded (diagnostic/perf verification).</summary>
    public int OverlayRenderCount => _overlayRenderCount;

    /// <summary>
    /// When <c>true</c>, <see cref="RenderPlot"/> renders only the static data/grid layer (receiving <c>hovered: null</c>)
    /// and <see cref="RenderOverlay"/> renders hover highlights and crosshairs on an independent <see cref="DrawingSurface"/>,
    /// avoiding data-layer re-recording on pointer hover.
    /// </summary>
    protected virtual bool SupportsSplitOverlay => false;

    /// <summary>Imperatively invalidates the data layer without rebuilding the parent component.</summary>
    public void InvalidateData()
    {
        if (_dataSurfaceRef.Current is DrawingSurfaceElement el)
            el.InvalidatePaint();
        else
            _dataVersion++;
    }

    /// <summary>Imperatively invalidates only the hover/crosshair overlay layer without re-recording the data layer.</summary>
    public void InvalidateOverlay()
    {
        if (_overlaySurfaceRef.Current is DrawingSurfaceElement el)
            el.InvalidatePaint();
        else
            _overlayVersion++;
    }

    /// <summary>Resolves the color for the item at <paramref name="index"/> using <see cref="Palette"/>.</summary>
    public Color ResolveColor(int index) => ChartPalette.GetColor(Palette, index);

    /// <summary>Computes the inner plot rectangle from <paramref name="bounds"/> and <see cref="Padding"/>.</summary>
    public Rect ComputePlotArea(Rect bounds)
    {
        float x = bounds.X + Math.Max(0f, Padding.Left);
        float y = bounds.Y + Math.Max(0f, Padding.Top);
        float w = Math.Max(0f, bounds.Width - Math.Max(0f, Padding.Left) - Math.Max(0f, Padding.Right));
        float h = Math.Max(0f, bounds.Height - Math.Max(0f, Padding.Top) - Math.Max(0f, Padding.Bottom));
        return new Rect(x, y, w, h);
    }

    /// <summary>Renders the chart into a frozen <see cref="DisplayList"/> at the given dimensions.</summary>
    public DisplayList RenderDisplayList(float? width = null, float? height = null, ChartHitTestResult? hovered = null)
    {
        float w = width ?? Width;
        float h = height ?? Height;
        using var dc = new DrawingContext(512);
        Render(dc, new Rect(0, 0, w, h), hovered);
        return dc.Finish();
    }

    /// <summary>Renders the chart into <paramref name="dc"/> within <paramref name="bounds"/>.</summary>
    public void Render(DrawingContext dc, Rect bounds, ChartHitTestResult? hovered = null)
    {
        if (dc is null) throw new ArgumentNullException(nameof(dc));
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        if (!BackgroundColor.IsTransparent)
            dc.FillRect(bounds, BackgroundColor);

        var plotArea = ComputePlotArea(bounds);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return;

        if (SupportsSplitOverlay)
        {
            RenderPlot(dc, plotArea, hovered: null);
            RenderOverlay(dc, plotArea, hovered);
        }
        else
        {
            RenderPlot(dc, plotArea, hovered);
        }
    }

    /// <summary>Performs hit-testing at <paramref name="point"/> within <paramref name="bounds"/>.</summary>
    public abstract ChartHitTestResult? HitTest(Point point, Rect bounds);

    /// <summary>Performs hit-testing at <paramref name="point"/> using <see cref="Width"/> and <see cref="Height"/>.</summary>
    public ChartHitTestResult? HitTest(Point point) => HitTest(point, new Rect(0, 0, Width, Height));

    /// <summary>Renders the chart plot geometry into <paramref name="dc"/>.</summary>
    protected abstract void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered);

    /// <summary>
    /// Renders interactive hover highlights and crosshair guidelines onto the independent overlay layer
    /// when <see cref="SupportsSplitOverlay"/> is <c>true</c>.
    /// </summary>
    protected virtual void RenderOverlay(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered)
    {
        if (ShowCrosshair && hovered is not null)
        {
            float cx = Math.Clamp(hovered.Anchor.X, plotArea.Left, plotArea.Right);
            dc.DrawLine(
                new Point(cx, plotArea.Top),
                new Point(cx, plotArea.Bottom),
                CrosshairColor,
                s_crosshairStroke);
        }
    }

    /// <summary>
    /// Maps a synchronized X-axis data coordinate from <see cref="SyncGroup"/> into a pixel X coordinate
    /// within <paramref name="plotArea"/>, or <c>null</c> if unsupported.
    /// </summary>
    protected virtual float? MapCrosshairXToPixel(double xValue, Rect plotArea) => null;

    /// <summary>
    /// Computes a lightweight hash signature of the chart's data/visual properties so the static data layer
    /// automatically invalidates when props change while staying cached across hover updates.
    /// </summary>
    protected virtual int ComputeDataSignature()
    {
        var hc = new HashCode();
        hc.Add(Width);
        hc.Add(Height);
        hc.Add(Padding);
        hc.Add(BackgroundColor);
        hc.Add(AxisColor);
        hc.Add(GridColor);
        hc.Add(DataPaintVersion);
        return hc.ToHashCode();
    }

    /// <summary>Returns legend entries for the current chart data.</summary>
    protected abstract IReadOnlyList<(string Name, Color Color)> GetLegendItems();

    /// <summary>Builds overlay nodes (labels and other DOM affordances) inside the plot <see cref="Canvas"/>; vector geometry is rendered by <see cref="RenderPlot"/>.</summary>
    protected abstract void PopulatePlotCanvas(NodeList children, Rect bounds, ChartHitTestResult? hovered);

    /// <summary>Returns the keyboard-navigable data points in reading/exploration order.</summary>
    protected virtual IReadOnlyList<ChartHitTestResult> GetDataPoints(Rect bounds) => Array.Empty<ChartHitTestResult>();

    /// <summary>Builds the plot's accessible summary.</summary>
    protected virtual string GetAccessibilitySummary(int dataPointCount)
    {
        if (!string.IsNullOrWhiteSpace(AccessibilitySummary)) return AccessibilitySummary!;
        string kind = GetType().Name;
        if (kind.EndsWith("Chart", StringComparison.Ordinal)) kind = kind.Substring(0, kind.Length - "Chart".Length);
        string subject = string.IsNullOrWhiteSpace(Title) ? kind + " chart" : Title!;
        return subject + ": " + dataPointCount.ToString(CultureInfo.InvariantCulture) +
            " data points. Use Left and Right arrow keys to explore data points; Escape clears the active data point.";
    }

    /// <summary>Returns the active layout size of the plot host (prefers measured responsive bounds when available).</summary>
    protected Size ResolvePlotSize()
    {
        if (StretchesPlot && _measuredPlotSize.Value is { Width: > 1f, Height: > 1f } measured)
            return measured;
        return new Size(Width, Height);
    }

    /// <summary>The plot size comes from layout rather than from <see cref="Width"/> and <see cref="Height"/>.</summary>
    bool StretchesPlot => Responsive || FitHeight;

    internal static string RootWidthStyle(bool responsive, float width) =>
        !responsive ? $"width:{Fmt(width)}px;"
        : width == DefaultWidth ? "width:100%;"
        : $"width:100%;max-width:{Fmt(width)}px;";

    /// <summary>
    /// Adds evenly spaced X-axis labels, the first at <paramref name="firstLeft"/>. When they do not all fit, only every n-th
    /// is kept, with the smallest n that avoids overlaps. Blank labels take no space.
    /// </summary>
    private protected static void AddXLabels(NodeList children, IReadOnlyList<string> labels, int count, float firstLeft, float spacing, float top, string style)
    {
        const float gap = 4f;
        var shown = new List<(string Text, float Left, float Right)>(count);
        for (int i = 0; i < count; i++)
        {
            string text = labels[i];
            if (string.IsNullOrWhiteSpace(text)) continue;
            float left = Math.Max(0f, firstLeft + i * spacing);
            shown.Add((text, left, left + EstimateLabelWidth(text) + gap));
        }

        int step = 1;
        while (step < shown.Count && Overlaps(step)) step++;
        for (int i = 0; i < shown.Count; i += step)
        {
            var label = new Div { Style = style, Children = { new UIText(shown[i].Text) } };
            label.Attributes["part"] = "x-tick";
            children.Add(Canvas.SetPosition(label, left: shown[i].Left, top: top));
        }

        bool Overlaps(int every)
        {
            for (int i = every; i < shown.Count; i += every)
                if (shown[i].Left < shown[i - every].Right) return true;
            return false;
        }
    }

    /// <summary>
    /// Approximate width at the 10px axis font size; wide scripts such as CJK take a full em.
    /// Estimated because this package does not depend on the text layout layer.
    /// </summary>
    static float EstimateLabelWidth(string text)
    {
        float width = 0f;
        foreach (char c in text) width += c >= 0x1100 ? 10f : char.IsUpper(c) ? 8f : 6f;
        return width;
    }

    /// <inheritdoc />
    protected override Node Build()
    {
        var hoveredState = _hovered;
        var pointerHover = hoveredState.Value;
        int? activeIndex = _activeDataPoint.Value;
        double? syncedX = SyncGroup?.SharedCrosshairX.Value;

        var effectiveSize = ResolvePlotSize();
        float plotW = effectiveSize.Width;
        float plotH = effectiveSize.Height;

        int sig = HashCode.Combine(ComputeDataSignature(), MathF.Round(plotW), MathF.Round(plotH));
        if (!_hasDataSignature || sig != _lastDataSignature)
        {
            _hasDataSignature = true;
            _lastDataSignature = sig;
            _dataVersion++;
        }

        bool stretch = StretchesPlot;
        string sizeStyle = RootWidthStyle(Responsive, Width) + (FitHeight ? $"height:{Fmt(Height)}px;" : "")
            + "display:flex;flex-direction:column;gap:8px;position:relative;";

        var root = Apply(new Div { Style = sizeStyle }, "aw-chart");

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

        if (ShowLegend)
        {
            var items = GetLegendItems();
            if (items.Count > 0)
            {
                var legend = new Div
                {
                    Style = "display:flex;flex-wrap:wrap;gap:12px;align-items:center;font-size:12px;",
                };
                legend.Attributes["part"] = "legend";
                foreach (var (name, color) in items)
                {
                    var swatch = new Div
                    {
                        Style = $"width:10px;height:10px;border-radius:2px;background-color:{ToCssHex(color)};flex-shrink:0;",
                    };
                    var item = new Div
                    {
                        Style = "display:flex;align-items:center;gap:6px;",
                        Children = { swatch, new UIText(name) },
                    };
                    item.Attributes["part"] = "legend-item";
                    legend.Children.Add(item);
                }
                root.Children.Add(legend);
            }
        }

        var plotBounds = new Rect(0, 0, plotW, plotH);
        var dataPoints = KeyboardNavigationEnabled ? GetDataPoints(plotBounds) : Array.Empty<ChartHitTestResult>();
        _dataPointCount = dataPoints.Count;
        EnsureDataPointRefs(dataPoints.Count);

        ChartHitTestResult? keyboardHit = null;
        if (activeIndex is int active && active >= 0 && active < dataPoints.Count)
            keyboardHit = dataPoints[active];
        var highlighted = keyboardHit ?? pointerHover;

        bool overlayChanged = !SameDataHit(_renderedHighlight, highlighted) || !Nullable.Equals(_renderedCrosshairX, syncedX);
        _renderedHighlight = highlighted;
        _renderedCrosshairX = syncedX;
        if (overlayChanged)
            _overlayVersion++;

        var plotChildren = new NodeList();
        var canvasChildren = new NodeList();
        var dataLayer = new DrawingSurface
        {
            Width = stretch ? null : plotW,
            Height = stretch ? null : plotH,
            Style = stretch
                ? "position:absolute;left:0;top:0;right:0;bottom:0;width:100%;height:100%;"
                : $"position:absolute;left:0;top:0;width:{Fmt(plotW)}px;height:{Fmt(plotH)}px;",
            Draw = _drawDataLayer,
            PaintVersion = _dataVersion,
            AlwaysRepaint = !SupportsSplitOverlay,
            OnContentBoxChanged = _onContentBoxChanged,
            Ref = _dataSurfaceRef,
        };
        dataLayer.Attributes["part"] = "vector";
        dataLayer.Attributes["aria-hidden"] = "true";
        plotChildren.Add(dataLayer);

        if (SupportsSplitOverlay)
        {
            var overlayLayer = new DrawingSurface
            {
                Width = stretch ? null : plotW,
                Height = stretch ? null : plotH,
                Style = stretch
                    ? "position:absolute;left:0;top:0;right:0;bottom:0;width:100%;height:100%;pointer-events:none;"
                    : $"position:absolute;left:0;top:0;width:{Fmt(plotW)}px;height:{Fmt(plotH)}px;pointer-events:none;",
                Draw = _drawOverlayLayer,
                PaintVersion = _overlayVersion,
                AlwaysRepaint = false,
                Ref = _overlaySurfaceRef,
            };
            overlayLayer.Attributes["part"] = "overlay";
            overlayLayer.Attributes["aria-hidden"] = "true";
            plotChildren.Add(overlayLayer);
        }

        PopulatePlotCanvas(canvasChildren, plotBounds, highlighted);
        if (KeyboardNavigationEnabled)
            AddDataPointFocusTargets(canvasChildren, dataPoints, activeIndex);

        if (ShowTooltip && highlighted is not null && !UsePortalTooltip)
        {
            string tooltipText = FormatTooltip(highlighted);
            float tx = Math.Max(4f, Math.Min(plotW - 140f, highlighted.Anchor.X + 8f));
            float ty = Math.Max(4f, highlighted.Anchor.Y - 28f);
            canvasChildren.Add(Canvas.SetPosition(BuildTooltipNode(tooltipText), left: tx, top: ty));
        }

        string hostStyle = (Responsive ? "width:100%;" : $"width:{Fmt(Width)}px;")
            + (FitHeight ? "flex:1 1 0;min-height:0;" : $"height:{Fmt(Height)}px;") + "position:relative;overflow:hidden;";
        string canvasStyle = FitHeight
            ? "position:absolute;left:0;top:0;right:0;bottom:0;width:100%;height:100%;overflow:hidden;"
            : hostStyle;

        var canvas = new Canvas
        {
            Style = canvasStyle,
            Children = canvasChildren,
        };
        plotChildren.Add(canvas);

        string plotStyle = hostStyle + (_plotFocusVisible.Value ? "outline:2px solid var(--aw-accent, #2563eb);outline-offset:2px;" : "");
        var plotHost = new Div
        {
            Ref = _plotRef,
            Style = plotStyle,
            Children = plotChildren,
            OnPointerMove = e =>
            {
                var rect = _dataSurfaceRef.Current?.GetBoundingClientRect()
                    ?? (e.CurrentTarget as Element)?.GetBoundingClientRect()
                    ?? plotBounds;
                float bw = rect.Width > 0 ? rect.Width : plotW;
                float bh = rect.Height > 0 ? rect.Height : plotH;
                var local = new Point(e.Position.X - rect.X, e.Position.Y - rect.Y);
                var hit = HitTest(local, new Rect(0, 0, bw, bh));
                if (!SameDataHit(hit, hoveredState.Value))
                {
                    hoveredState.Value = hit;
                    HoveredChanged?.Invoke(hit);
                    if (SyncGroup is not null)
                        SyncGroup.SetCrosshair(hit?.XValue);
                }
            },
            OnPointerLeave = _ =>
            {
                if (hoveredState.Value is not null)
                {
                    hoveredState.Value = null;
                    HoveredChanged?.Invoke(null);
                    SyncGroup?.SetCrosshair(null);
                }
            },
            OnClick = e =>
            {
                if (ItemClicked is null) return;
                var rect = _dataSurfaceRef.Current?.GetBoundingClientRect()
                    ?? (e.CurrentTarget as Element)?.GetBoundingClientRect()
                    ?? plotBounds;
                float bw = rect.Width > 0 ? rect.Width : plotW;
                float bh = rect.Height > 0 ? rect.Height : plotH;
                var local = new Point(e.Position.X - rect.X, e.Position.Y - rect.Y);
                var hit = HitTest(local, new Rect(0, 0, bw, bh));
                if (hit is not null) ItemClicked(hit);
            },
            OnKeyDown = OnPlotKeyDown,
            OnFocus = e => _plotFocusVisible.Value = e.CurrentTarget is Element element && element.States.HasFlag(PseudoStates.FocusVisible),
            OnBlur = _ => _plotFocusVisible.Value = false,
        };
        plotHost.Attributes["part"] = "plot";
        if (KeyboardNavigationEnabled)
        {
            plotHost.TabIndex = dataPoints.Count > 0 ? 0 : (int?)null;
            plotHost.Role = Role.List;
            plotHost.AriaLabel = GetAccessibilitySummary(dataPoints.Count);
            plotHost.Attributes["aria-roledescription"] = "chart";
            plotHost.Attributes["aria-keyshortcuts"] = "ArrowLeft ArrowRight Escape";
        }
        else
        {
            plotHost.Role = Role.Image;
            plotHost.AriaLabel = AccessibilitySummary ?? Title;
        }
        root.Children.Add(plotHost);

        if (ShowTooltip && highlighted is not null && UsePortalTooltip)
        {
            string tooltipText = FormatTooltip(highlighted);
            var plotRect = _plotRef.Current?.GetBoundingClientRect() ?? plotBounds;
            var anchor = new Rect(plotRect.X + highlighted.Anchor.X - 4f, plotRect.Y + highlighted.Anchor.Y - 4f, 8f, 8f);
            float estWidth = Math.Clamp(tooltipText.Length * 7f + 16f, 64f, 260f);
            var viewport = Root?.Pipeline is RenderPipeline pipe
                ? new Rect(0, 0, pipe.Viewport.Width, pipe.Viewport.Height)
                : new Rect(0, 0, Math.Max(plotRect.Right + 160f, 800f), Math.Max(plotRect.Bottom + 80f, 600f));
            var computed = PopperEngine.ComputePosition(
                anchor,
                new Size(estWidth, 26f),
                new PopperEnvironment(viewport),
                Placement.Top,
                TooltipMiddleware);
            var tooltip = BuildTooltipNode(tooltipText);
            tooltip.Style = $"position:fixed;left:{Fmt(computed.X)}px;top:{Fmt(computed.Y)}px;background-color:var(--aw-tooltip-bg, #0f172a);color:var(--aw-tooltip-fg, #f8fafc);padding:4px 8px;border-radius:4px;font-size:11px;white-space:nowrap;pointer-events:none;";
            root.Children.Add(new Portal
            {
                ZOrder = OverlayZOrder.Tooltip,
                Children = { tooltip },
            });
        }

        return root;
    }

    protected string FormatYAxisLabel(double value) =>
        YAxisLabelFormatter?.Invoke(value) ?? value.ToString("0.##", CultureInfo.InvariantCulture);

    protected string FormatTooltip(ChartHitTestResult hit) =>
        TooltipFormatter?.Invoke(hit) ?? hit.TooltipText;

    static Div BuildTooltipNode(string text)
    {
        var tooltip = new Div
        {
            Role = Role.Tooltip,
            Style = "background-color:var(--aw-tooltip-bg, #0f172a);color:var(--aw-tooltip-fg, #f8fafc);padding:4px 8px;border-radius:4px;font-size:11px;white-space:nowrap;pointer-events:none;",
            Children = { new UIText(text) },
        };
        tooltip.Attributes["part"] = "tooltip";
        tooltip.Attributes["aria-live"] = "polite";
        return tooltip;
    }

    void OnDrawDataLayer(DrawingSurfacePaintContext ctx)
    {
        _dataRenderCount++;
        var dc = ctx.DrawingContext;
        var box = ctx.ContentBox;
        if (!BackgroundColor.IsTransparent)
            dc.FillRect(box, BackgroundColor);
        var plotArea = ComputePlotArea(box);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return;
        RenderPlot(dc, plotArea, SupportsSplitOverlay ? null : _renderedHighlight);
    }

    void OnDrawOverlayLayer(DrawingSurfacePaintContext ctx)
    {
        _overlayRenderCount++;
        var plotArea = ComputePlotArea(ctx.ContentBox);
        if (plotArea.Width <= 0 || plotArea.Height <= 0) return;
        RenderOverlay(ctx.DrawingContext, plotArea, _renderedHighlight);

        // Draw synchronized crosshair from sibling charts in SyncGroup when this chart is not directly hovered
        if (_renderedHighlight is null && _renderedCrosshairX is double syncX)
        {
            float? px = MapCrosshairXToPixel(syncX, plotArea);
            if (px is float x && x >= plotArea.Left && x <= plotArea.Right)
            {
                ctx.DrawingContext.DrawLine(
                    new Point(x, plotArea.Top),
                    new Point(x, plotArea.Bottom),
                    CrosshairColor,
                    s_crosshairStroke);
            }
        }
    }

    void OnDataContentBoxChanged(Rect contentBox, float _)
    {
        if (!StretchesPlot || contentBox.Width <= 1f || contentBox.Height <= 1f) return;
        var current = _measuredPlotSize.Peek();
        if (current is { } prev
            && MathF.Abs(prev.Width - contentBox.Width) < 0.5f
            && MathF.Abs(prev.Height - contentBox.Height) < 0.5f)
            return;
        _measuredPlotSize.Value = new Size(contentBox.Width, contentBox.Height);
    }

    void AddDataPointFocusTargets(NodeList children, IReadOnlyList<ChartHitTestResult> dataPoints, int? activeIndex)
    {
        _renderedDataPoints = dataPoints;
        for (int i = 0; i < dataPoints.Count; i++)
        {
            var hit = dataPoints[i];
            bool active = activeIndex == i;
            string outline = active ? "outline:2px solid var(--aw-accent, #2563eb);outline-offset:1px;" : "";
            var point = new Div
            {
                Key = "chart-data-point-" + i,
                Ref = _dataPointRefs[i],
                Role = Role.ListItem,
                TabIndex = -1,
                AriaLabel = FormatTooltip(hit),
                Style = "width:16px;height:16px;border-radius:9999px;pointer-events:none;" + outline,
            };
            point.Attributes["part"] = "data-point";
            point.Attributes["data-point-index"] = i.ToString(CultureInfo.InvariantCulture);
            point.Attributes["aria-roledescription"] = "data point";
            point.Attributes["aria-posinset"] = (i + 1).ToString(CultureInfo.InvariantCulture);
            point.Attributes["aria-setsize"] = dataPoints.Count.ToString(CultureInfo.InvariantCulture);

            int captured = i;
            point.OnFocus = _ => _activeDataPoint.Value = captured;
            point.OnBlur = _ =>
            {
                if (_activeDataPoint.Value == captured) _activeDataPoint.Value = null;
            };
            children.Add(Canvas.SetPosition(point, left: hit.Anchor.X - 8f, top: hit.Anchor.Y - 8f));
        }
    }

    void OnPlotKeyDown(KeyEvent e)
    {
        if (!KeyboardNavigationEnabled || e.DefaultPrevented) return;
        int delta = e.Key switch
        {
            "ArrowLeft" => -1,
            "ArrowRight" => 1,
            _ => 0,
        };
        if (delta != 0)
        {
            if (MoveDataPointFocus(delta)) e.PreventDefault();
            return;
        }
        if ((e.Key == "Enter" || e.Key == " ")
            && ItemClicked is not null
            && _activeDataPoint.Value is int activeIdx
            && (uint)activeIdx < (uint)_renderedDataPoints.Count)
        {
            ItemClicked(_renderedDataPoints[activeIdx]);
            e.PreventDefault();
            return;
        }
        if (e.Key == "Escape" && ClearDataHighlight(focusPlot: true))
            e.PreventDefault();
    }

    bool MoveDataPointFocus(int delta)
    {
        int count = _dataPointCount;
        if (count == 0) return false;

        int next;
        int? current = _activeDataPoint.Value;
        if (current is int index && index >= 0 && index < count)
        {
            next = index + delta;
            if (next < 0 || next >= count) return false;
        }
        else
        {
            next = delta > 0 ? 0 : count - 1;
        }

        if ((uint)next >= (uint)_dataPointRefs.Count || _dataPointRefs[next].Current is not { } element)
            return false;
        return element.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard, PreventScroll = true });
    }

    bool ClearDataHighlight(bool focusPlot)
    {
        bool changed = false;
        if (_activeDataPoint.Value is not null)
        {
            _activeDataPoint.Value = null;
            changed = true;
        }
        if (_hovered.Value is not null)
        {
            _hovered.Value = null;
            HoveredChanged?.Invoke(null);
            SyncGroup?.SetCrosshair(null);
            changed = true;
        }
        if (focusPlot && _plotRef.Current is { } plot)
            plot.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard, PreventScroll = true });
        return changed;
    }

    static bool SameDataHit(ChartHitTestResult? left, ChartHitTestResult? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        return left.SeriesIndex == right.SeriesIndex
            && left.PointIndex == right.PointIndex
            && left.Value.Equals(right.Value)
            && Nullable.Equals(left.XValue, right.XValue)
            && string.Equals(left.SeriesName, right.SeriesName, StringComparison.Ordinal)
            && string.Equals(left.Label, right.Label, StringComparison.Ordinal)
            && left.Anchor.Equals(right.Anchor)
            && left.Color.Equals(right.Color);
    }

    void EnsureDataPointRefs(int count)
    {
        while (_dataPointRefs.Count < count) _dataPointRefs.Add(new Ref<Element>());
    }

    protected static string Fmt(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    protected static string ToCssHex(Color c)
    {
        byte r = (byte)Math.Round(Math.Max(0f, Math.Min(1f, c.R)) * 255f);
        byte g = (byte)Math.Round(Math.Max(0f, Math.Min(1f, c.G)) * 255f);
        byte b = (byte)Math.Round(Math.Max(0f, Math.Min(1f, c.B)) * 255f);
        if (c.A >= 0.999f)
            return $"#{r:X2}{g:X2}{b:X2}";
        byte a = (byte)Math.Round(Math.Max(0f, Math.Min(1f, c.A)) * 255f);
        return $"#{r:X2}{g:X2}{b:X2}{a:X2}";
    }
}
