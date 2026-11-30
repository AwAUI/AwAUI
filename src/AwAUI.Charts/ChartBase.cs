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
/// and pointer hover tooltip hit-testing.
/// </summary>
public abstract partial class ChartBase : Control
{
    readonly State<ChartHitTestResult?> _hovered = new((ChartHitTestResult?)null);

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

    /// <summary>Builds the visual nodes inside the plot <see cref="Canvas"/> for UI tree rendering.</summary>
    protected abstract void PopulatePlotCanvas(NodeList children, Rect bounds, ChartHitTestResult? hovered);

    /// <inheritdoc />
    protected override Node Build()
    {
        var hoveredState = _hovered;
        var hovered = hoveredState.Value;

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
        var canvasChildren = new NodeList();
        PopulatePlotCanvas(canvasChildren, plotBounds, hovered);

        if (ShowTooltip && hovered is not null)
        {
            float tx = Math.Max(4f, Math.Min(Width - 140f, hovered.Anchor.X + 8f));
            float ty = Math.Max(4f, hovered.Anchor.Y - 28f);
            var tooltip = new Div
            {
                Style = $"background-color:#0f172a;color:#f8fafc;padding:4px 8px;border-radius:4px;font-size:11px;white-space:nowrap;pointer-events:none;",
                Children = { new UIText(hovered.TooltipText) },
            };
            tooltip.Attributes["part"] = "tooltip";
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

        var plotHost = new Div
        {
            Style = canvasStyle,
            Children = { canvas },
            OnPointerMove = e =>
            {
                var rect = (e.CurrentTarget as Element)?.GetBoundingClientRect() ?? plotBounds;
                float bw = rect.Width > 0 ? rect.Width : Width;
                float bh = rect.Height > 0 ? rect.Height : Height;
                var local = new Point(e.Position.X - rect.X, e.Position.Y - rect.Y);
                var hit = HitTest(local, new Rect(0, 0, bw, bh));
                if (!ReferenceEquals(hit, hoveredState.Value))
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
        };
        plotHost.Attributes["part"] = "plot";
        root.Children.Add(plotHost);

        return root;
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
