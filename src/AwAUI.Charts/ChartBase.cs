using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls;
using AwAUI.Graphics;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Charts;

/// <summary>
/// Abstract base class for pure-C# self-drawn chart controls.
/// Provides title, legend, palette, padding, responsive sizing, <see cref="DrawingContext"/> rendering,
/// pointer hover tooltip hit-testing, and keyboard data-point exploration.
/// </summary>
public abstract partial class ChartBase : Control
{
    readonly State<ChartHitTestResult?> _hovered = new((ChartHitTestResult?)null);
    readonly State<int?> _activeDataPoint = new((int?)null);
    readonly State<bool> _plotFocusVisible = new(false);
    readonly List<Ref<Element>> _dataPointRefs = new();
    readonly Ref<Element> _plotRef = new();
    int _dataPointCount;

    /// <summary>Optional chart title displayed above the plot.</summary>
    public string? Title { get; set; }

    /// <summary>Whether to display the series/slice legend.</summary>
    public bool ShowLegend { get; set; } = true;

    /// <summary>Optional custom color palette; falls back to <see cref="ChartPalette.Default"/>.</summary>
    public IReadOnlyList<Color>? Palette { get; set; }

    /// <summary>Inner padding around the plot area in logical pixels.</summary>
    public ChartPadding Padding { get; set; } = new(44f, 20f, 16f, 32f);

    /// <summary>Preferred chart width in logical pixels (used for fixed sizing and offscreen <see cref="RenderDisplayList"/>).</summary>
    public float Width { get; set; } = 480f;

    /// <summary>Preferred chart height in logical pixels (used for fixed sizing and offscreen <see cref="RenderDisplayList"/>).</summary>
    public float Height { get; set; } = 300f;

    /// <summary>When <c>true</c>, the chart container stretches to 100% of its parent width.</summary>
    public bool Responsive { get; set; } = true;

    /// <summary>Whether to show a hover tooltip when the pointer is over a data element.</summary>
    public bool ShowTooltip { get; set; } = true;

    /// <summary>Whether the plot is keyboard focusable and arrow keys move through its data points.</summary>
    public bool KeyboardNavigationEnabled { get; set; } = true;

    /// <summary>Optional accessible summary for the plot. A generated summary is used when null.</summary>
    public string? AccessibilitySummary { get; set; }

    /// <summary>Callback invoked when the hovered data element changes.</summary>
    public Action<ChartHitTestResult?>? HoveredChanged { get; set; }

    /// <summary>Optional background fill for <see cref="Render"/>.</summary>
    public Color BackgroundColor { get; set; } = Color.Transparent;

    /// <summary>Color used for axes and ticks.</summary>
    public Color AxisColor { get; set; } = Color.FromRgb(148, 163, 184);

    /// <summary>Color used for background gridlines.</summary>
    public Color GridColor { get; set; } = Color.FromRgba(148, 163, 184, 64);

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

        RenderPlot(dc, plotArea, hovered);
    }

    /// <summary>Performs hit-testing at <paramref name="point"/> within <paramref name="bounds"/>.</summary>
    public abstract ChartHitTestResult? HitTest(Point point, Rect bounds);

    /// <summary>Performs hit-testing at <paramref name="point"/> using <see cref="Width"/> and <see cref="Height"/>.</summary>
    public ChartHitTestResult? HitTest(Point point) => HitTest(point, new Rect(0, 0, Width, Height));

    /// <summary>Renders the chart plot geometry into <paramref name="dc"/>.</summary>
    protected abstract void RenderPlot(DrawingContext dc, Rect plotArea, ChartHitTestResult? hovered);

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

    /// <inheritdoc />
    protected override Node Build()
    {
        var hoveredState = _hovered;
        var pointerHover = hoveredState.Value;
        int? activeIndex = _activeDataPoint.Value;

        string sizeStyle = Responsive
            ? $"width:100%;max-width:{Fmt(Width)}px;display:flex;flex-direction:column;gap:8px;position:relative;"
            : $"width:{Fmt(Width)}px;display:flex;flex-direction:column;gap:8px;position:relative;";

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

        var plotBounds = new Rect(0, 0, Width, Height);
        var dataPoints = KeyboardNavigationEnabled ? GetDataPoints(plotBounds) : Array.Empty<ChartHitTestResult>();
        _dataPointCount = dataPoints.Count;
        EnsureDataPointRefs(dataPoints.Count);

        ChartHitTestResult? keyboardHit = null;
        if (activeIndex is int active && active >= 0 && active < dataPoints.Count)
            keyboardHit = dataPoints[active];
        var highlighted = keyboardHit ?? pointerHover;

        var canvasChildren = new NodeList();
        var vector = new PaintSurface
        {
            Width = Width,
            Height = Height,
            Draw = (dc, contentBox) => RenderPlot(dc, ComputePlotArea(contentBox), highlighted),
        };
        vector.Attributes["part"] = "vector";
        vector.Attributes["aria-hidden"] = "true";
        canvasChildren.Add(Canvas.SetPosition(vector, left: 0, top: 0));

        PopulatePlotCanvas(canvasChildren, plotBounds, highlighted);
        if (KeyboardNavigationEnabled)
            AddDataPointFocusTargets(canvasChildren, dataPoints, activeIndex);

        if (ShowTooltip && highlighted is not null)
        {
            float tx = Math.Max(4f, Math.Min(Width - 140f, highlighted.Anchor.X + 8f));
            float ty = Math.Max(4f, highlighted.Anchor.Y - 28f);
            var tooltip = new Div
            {
                Role = Role.Tooltip,
                Style = $"background-color:#0f172a;color:#f8fafc;padding:4px 8px;border-radius:4px;font-size:11px;white-space:nowrap;pointer-events:none;",
                Children = { new UIText(highlighted.TooltipText) },
            };
            tooltip.Attributes["part"] = "tooltip";
            tooltip.Attributes["aria-live"] = "polite";
            canvasChildren.Add(Canvas.SetPosition(tooltip, left: tx, top: ty));
        }

        string canvasStyle = Responsive
            ? $"width:100%;height:{Fmt(Height)}px;position:relative;overflow:hidden;"
            : $"width:{Fmt(Width)}px;height:{Fmt(Height)}px;position:relative;overflow:hidden;";

        var canvas = new Canvas
        {
            Style = canvasStyle,
            Children = canvasChildren,
        };

        string plotStyle = canvasStyle + (_plotFocusVisible.Value ? "outline:2px solid #2563eb;outline-offset:2px;" : "");
        var plotHost = new Div
        {
            Ref = _plotRef,
            Style = plotStyle,
            Children = { canvas },
            OnPointerMove = e =>
            {
                var rect = (e.CurrentTarget as Element)?.GetBoundingClientRect() ?? plotBounds;
                float bw = rect.Width > 0 ? rect.Width : Width;
                float bh = rect.Height > 0 ? rect.Height : Height;
                var local = new Point(e.Position.X - rect.X, e.Position.Y - rect.Y);
                var hit = HitTest(local, new Rect(0, 0, bw, bh));
                if (!SameDataHit(hit, hoveredState.Value))
                {
                    hoveredState.Value = hit;
                    HoveredChanged?.Invoke(hit);
                }
            },
            OnPointerLeave = _ =>
            {
                if (hoveredState.Value is not null)
                {
                    hoveredState.Value = null;
                    HoveredChanged?.Invoke(null);
                }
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

        return root;
    }

    void AddDataPointFocusTargets(NodeList children, IReadOnlyList<ChartHitTestResult> dataPoints, int? activeIndex)
    {
        for (int i = 0; i < dataPoints.Count; i++)
        {
            var hit = dataPoints[i];
            bool active = activeIndex == i;
            string outline = active ? "outline:2px solid #2563eb;outline-offset:1px;" : "";
            var point = new Div
            {
                Key = "chart-data-point-" + i,
                Ref = _dataPointRefs[i],
                Role = Role.ListItem,
                TabIndex = -1,
                AriaLabel = hit.TooltipText,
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
