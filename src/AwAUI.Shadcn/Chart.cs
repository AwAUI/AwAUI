using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Svg;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;
using UISvg = AwAUI.UI.Svg;

namespace AwAUI.Shadcn;

/// <summary>Label and optional color for one series or pie category.</summary>
public sealed record ChartConfig(string Label, string? Color = null);

/// <summary>The plot type rendered by <see cref="Chart"/>.</summary>
public enum ChartKind
{
    Line,
    Bar,
    Area,
    Pie,
    Donut,
    Radar,
}

/// <summary>Indicator glyph displayed beside each row in a chart tooltip.</summary>
public enum ChartTooltipIndicator { Dot, Line, Dashed }

/// <summary>One named data series. <see cref="Values"/> align with the chart's labels.</summary>
public sealed record ChartDataSeries(string Name, IReadOnlyList<double> Values, string? Color = null);

/// <summary>One series or slice entry in a <see cref="ChartTooltipPayload"/>.</summary>
public sealed record ChartTooltipItem(string Name, string Label, double Value, string FormattedValue, string Color);

/// <summary>Structured hover payload passed to <see cref="Chart.TooltipRenderer"/>.</summary>
public sealed record ChartTooltipPayload(int Index, string Label, IReadOnlyList<ChartTooltipItem> Items);

/// <summary>
/// A native chart composed from AwAUI primitives. The plot is real SVG (polyline, rect, polygon and arc paths),
/// while the axis labels, legend and tooltip are regular AwAUI text nodes. Colors default to the
/// <c>--chart-1…5</c> tokens and therefore follow the light/dark theme.
/// <para>
/// All kinds share one hovered-index state: bar, line and area put one transparent <c>data-slot="chart-hit"</c>
/// overlay per category, while pie/donut and radar map pointer coordinates into the SVG viewBox (inverting
/// <see cref="PreserveAspectRatio"/> when set). Supports <see cref="OnPointClick"/>, <see cref="OnSliceClick"/>,
/// <see cref="OnHoverChange"/>, interactive legend series toggling, and custom <see cref="TooltipRenderer"/>.
/// </para>
/// </summary>
public sealed partial class Chart : Component
{
    const string RootClass = "flex w-full flex-col gap-2 text-xs text-foreground";
    const string PlotClass = "relative w-full overflow-hidden";
    const string SvgWrapClass = "absolute inset-0";
    const string AxisClass = "flex items-center justify-between gap-1 px-2 text-[10px] leading-none text-muted-foreground";
    const string AxisPointClass = "flex items-center justify-between px-3 text-[10px] leading-none text-muted-foreground";
    const string AxisLabelClass = "flex-1 truncate pb-0.5 text-center";
    const string AxisPointLabelClass = "truncate pb-0.5";
    const string LegendClass = "flex flex-wrap items-center justify-center gap-3 text-xs text-muted-foreground";
    const string LegendItemClass = "flex cursor-pointer items-center gap-1.5 select-none transition-opacity";
    const string TooltipClass =
        "pointer-events-none absolute top-1 z-10 min-w-[6rem] rounded-md border bg-popover px-2 py-1 text-xs " +
        "text-popover-foreground shadow-md";
    const string TooltipRowClass = "flex items-center gap-1.5";
    const string HitClass = "absolute top-0 bottom-0";

    readonly State<int?> _hovered = new((int?)null);
    readonly State<int> _hiddenVersion = new(0);
    readonly HashSet<string> _hiddenKeys = new(StringComparer.Ordinal);
    readonly Ref<Element> _plotRef = new();

    // 实例级图层缓存：悬停切换 tooltip 重建时，若数据与外观参数未变则直接复用已解析的 (SvgDocument, Color)，
    // 不再重复用 StringBuilder 拼装 SVG XML。
    List<(SvgDocument Doc, string Color)>? _cachedLayers;
    ChartKind _cachedKind;
    float _cachedHeight;
    bool _cachedShowGrid;
    bool _cachedStacked;
    bool _cachedCurved;
    double _cachedInnerRadiusRatio;
    string? _cachedPreserveAspectRatio;
    string[]? _cachedLabels;
    string[]? _cachedSeriesNames;
    string[]? _cachedSeriesColors;
    double[][]? _cachedSeriesValues;

    public ChartKind Kind { get; set; }

    /// <summary>Category labels. Missing entries are numbered automatically.</summary>
    public IReadOnlyList<string> Labels { get; set; } = Array.Empty<string>();

    public IReadOnlyList<ChartDataSeries> Series { get; set; } = Array.Empty<ChartDataSeries>();

    /// <summary>Optional per-series (or per-category, for pie) label and color overrides.</summary>
    public IReadOnlyDictionary<string, ChartConfig>? Config { get; set; }

    public string? Class { get; set; }

    /// <summary>Extra content appended below the legend.</summary>
    public NodeList? Children { get; set; }

    public bool ShowLegend { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    public bool ShowAxis { get; set; } = true;

    /// <summary>Shows numeric Y-axis ticks on Cartesian charts (Bar/Line/Area).</summary>
    public bool ShowYAxis { get; set; }

    /// <summary>Stacks multiple series for Bar and Area charts.</summary>
    public bool Stacked { get; set; }

    /// <summary>Draws smooth cubic Bezier curves for Line and Area charts.</summary>
    public bool Curved { get; set; }

    /// <summary>Inner radius ratio (0–0.85) for <see cref="ChartKind.Donut"/> charts. Defaults to 0.56.</summary>
    public double InnerRadiusRatio { get; set; } = 0.56;

    /// <summary>Tooltip series indicator style (<c>dot</c>, <c>line</c>, or <c>dashed</c>).</summary>
    public ChartTooltipIndicator TooltipIndicator { get; set; } = ChartTooltipIndicator.Dot;

    /// <summary>Optional custom numeric formatter for tooltips and Y-axis ticks.</summary>
    public Func<double, string>? ValueFormatter { get; set; }

    /// <summary>Invoked when a data point/category is clicked on Line, Bar, Area, or Radar charts.</summary>
    public Action<int>? OnPointClick { get; set; }

    /// <summary>Invoked when a slice is clicked on Pie or Donut charts.</summary>
    public Action<int>? OnSliceClick { get; set; }

    /// <summary>Invoked when the hovered category/slice index changes (null when pointer leaves).</summary>
    public Action<int?>? OnHoverChange { get; set; }

    /// <summary>Optional custom tooltip renderer receiving the structured <see cref="ChartTooltipPayload"/>.</summary>
    public Func<ChartTooltipPayload, Node>? TooltipRenderer { get; set; }

    /// <summary>Height of the plot area in logical pixels.</summary>
    public float Height { get; set; } = 240;

    /// <summary>
    /// The <c>preserveAspectRatio</c> value of the plot SVG documents. The default (<c>null</c>) keeps the
    /// chart's existing <c>"none"</c> output so the plot stretches to the container; a supplied value such as
    /// <c>"xMidYMid meet"</c> is emitted verbatim.
    /// </summary>
    public string? PreserveAspectRatio { get; set; }

    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var config = Config;
        if (config is null && TryUse<ChartConfigContext>(out var provided)) config = provided.Config;

        var allSeries = Series ?? Array.Empty<ChartDataSeries>();
        float height = ChartParts.SafeHeight(Height);
        var labels = ChartParts.NormalizeLabels(Labels, allSeries, Kind);
        var entries = ChartParts.LegendEntries(Kind, allSeries, labels, config);
        // Read once so a rebuild is scheduled for every kind (pie included) when hover or legend visibility changes.
        int? hovered = _hovered.Value;
        _ = _hiddenVersion.Value;

        bool isRadial = Kind is ChartKind.Pie or ChartKind.Donut;
        IReadOnlyList<ChartDataSeries> activeSeries = FilterVisibleSeries(allSeries, labels, config, isRadial);

        var svgWrap = new Div { Class = SvgWrapClass };
        svgWrap.Attributes["data-slot"] = "chart-svg";
        svgWrap.Style = "position:absolute;top:0;right:0;bottom:0;left:0";
        foreach (var layer in GetOrBuildLayers(Kind, activeSeries, labels, config, ShowGrid, Stacked, Curved, InnerRadiusRatio, height, PreserveAspectRatio))
            svgWrap.Children.Add(layer);

        var plot = new Div { Ref = _plotRef, Class = PlotClass, Children = { svgWrap } };
        plot.Attributes["data-slot"] = "chart-plot";
        plot.Style = "position:relative;width:100%;height:" + ChartParts.N(height) + "px";
        plot.Role = Role.Image;
        plot.AriaLabel = ChartParts.Summary(Kind, entries);

        if (isRadial)
        {
            var values = ChartParts.PieValues(activeSeries);
            if (values.Count > 0)
            {
                AddPieHitTarget(plot, values, height, Kind == ChartKind.Donut ? InnerRadiusRatio : 0, PreserveAspectRatio);
                if (hovered is { } index && index >= 0 && index < values.Count && values[index] > 0)
                    plot.Children.Add(BuildPieTooltip(index, labels, values, config, height));
            }
        }
        else if (Kind == ChartKind.Radar && labels.Count > 0)
        {
            AddRadarHitTarget(plot, labels.Count, height, PreserveAspectRatio);
            if (hovered is { } index && index >= 0 && index < labels.Count)
                plot.Children.Add(BuildTooltip(index, labels, activeSeries, config));
        }
        else if (labels.Count > 0)
        {
            if (hovered is { } activeIndex && activeIndex >= 0 && activeIndex < labels.Count)
            {
                if (Kind == ChartKind.Bar)
                {
                    double colW = 100.0 / labels.Count;
                    var highlight = new Div { Class = "pointer-events-none absolute top-2 bottom-2 rounded-sm bg-muted/45" };
                    highlight.Attributes["data-slot"] = "chart-cursor";
                    highlight.Style = "position:absolute;left:" + ChartParts.N(activeIndex * colW) + "%;width:" + ChartParts.N(colW) + "%";
                    plot.Children.Add(highlight);
                }
                else
                {
                    double xPct = ChartParts.PointXPct(activeIndex, labels.Count);
                    var cursor = new Div { Class = "pointer-events-none absolute top-2 bottom-2 w-px bg-border/80" };
                    cursor.Attributes["data-slot"] = "chart-cursor";
                    cursor.Style = "position:absolute;left:" + ChartParts.N(xPct) + "%";
                    plot.Children.Add(cursor);
                    AddActiveDots(plot, activeSeries, activeIndex, labels.Count, height, xPct, config);
                }
            }
            AddHitTargets(plot, labels.Count);
            if (hovered is { } index && index >= 0 && index < labels.Count)
                plot.Children.Add(BuildTooltip(index, labels, activeSeries, config));
        }

        Node plotNode = plot;
        if (ShowYAxis && !isRadial && Kind != ChartKind.Radar)
        {
            ChartParts.Domain(activeSeries, Kind, Stacked, out double min, out double max);
            var yAxis = new Div { Class = "flex shrink-0 flex-col justify-between py-2 pr-1 text-right text-[10px] leading-none text-muted-foreground tabular-nums" };
            yAxis.Attributes["data-slot"] = "chart-y-axis";
            yAxis.Style = "height:" + ChartParts.N(height) + "px";
            for (int tick = 3; tick >= 0; tick--)
            {
                double val = min + (max - min) * tick / 3.0;
                string formatted = ValueFormatter?.Invoke(val) ?? Math.Round(val).ToString(CultureInfo.InvariantCulture);
                yAxis.Children.Add(new UIText(formatted));
            }
            plotNode = new Div { Class = "flex w-full items-stretch gap-1", Children = { yAxis, plot } };
        }

        var rootChildren = new NodeList { plotNode };
        if (ShowAxis && !isRadial && labels.Count > 0) rootChildren.Add(BuildAxis(labels, Kind));
        if (ShowLegend && entries.Count > 0) rootChildren.Add(BuildInteractiveLegend(entries));
        if (Children is not null) rootChildren.AddRange(Children);

        return StaticParts.Style(new Div { Children = rootChildren }, "chart", RootClass, Class, Rest);
    }

    void SetHovered(int? index)
    {
        if (_hovered.Peek() == index) return;
        _hovered.Value = index;
        OnHoverChange?.Invoke(index);
    }

    void ToggleSeriesVisibility(string key)
    {
        if (!_hiddenKeys.Add(key)) _hiddenKeys.Remove(key);
        _hiddenVersion.Value = _hiddenVersion.Peek() + 1;
    }

    IReadOnlyList<ChartDataSeries> FilterVisibleSeries(IReadOnlyList<ChartDataSeries> allSeries, IReadOnlyList<string> labels,
        IReadOnlyDictionary<string, ChartConfig>? config, bool isRadial)
    {
        if (_hiddenKeys.Count == 0) return allSeries;
        if (isRadial)
        {
            if (allSeries.Count == 0 || allSeries[0].Values is not { } vals) return allSeries;
            var filtered = new double[vals.Count];
            for (int i = 0; i < vals.Count; i++)
            {
                string key = i < labels.Count ? labels[i] : (i + 1).ToString(CultureInfo.InvariantCulture);
                filtered[i] = _hiddenKeys.Contains(key) ? 0d : vals[i];
            }
            return [new ChartDataSeries(allSeries[0].Name, filtered, allSeries[0].Color)];
        }

        var visible = new List<ChartDataSeries>(allSeries.Count);
        for (int i = 0; i < allSeries.Count; i++)
        {
            var s = allSeries[i];
            if (_hiddenKeys.Contains(s.Name)) continue;
            // Pin resolved color so hiding an earlier series does not shift later series' palette colors.
            visible.Add(new ChartDataSeries(s.Name, s.Values, ChartParts.SeriesColor(s, i, config)));
        }
        return visible;
    }

    List<UISvg> GetOrBuildLayers(ChartKind kind, IReadOnlyList<ChartDataSeries> series, IReadOnlyList<string> labels,
        IReadOnlyDictionary<string, ChartConfig>? config, bool showGrid, bool stacked, bool curved, double innerRadiusRatio,
        float height, string? preserveAspectRatio)
    {
        if (_cachedLayers is not null && MatchesLayerCache(kind, series, labels, config, showGrid, stacked, curved, innerRadiusRatio, height, preserveAspectRatio))
        {
            var reused = new List<UISvg>(_cachedLayers.Count);
            for (int i = 0; i < _cachedLayers.Count; i++)
                reused.Add(ChartParts.CreateSvgNode(_cachedLayers[i].Doc, _cachedLayers[i].Color));
            return reused;
        }

        var specs = ChartParts.BuildLayerSpecs(kind, series, labels, config, showGrid, stacked, curved, innerRadiusRatio, height, preserveAspectRatio);
        StoreLayerCache(specs, kind, series, labels, config, showGrid, stacked, curved, innerRadiusRatio, height, preserveAspectRatio);
        var built = new List<UISvg>(specs.Count);
        for (int i = 0; i < specs.Count; i++)
            built.Add(ChartParts.CreateSvgNode(specs[i].Doc, specs[i].Color));
        return built;
    }

    bool MatchesLayerCache(ChartKind kind, IReadOnlyList<ChartDataSeries> series, IReadOnlyList<string> labels,
        IReadOnlyDictionary<string, ChartConfig>? config, bool showGrid, bool stacked, bool curved, double innerRadiusRatio,
        float height, string? preserveAspectRatio)
    {
        if (_cachedKind != kind || _cachedHeight != height || _cachedShowGrid != showGrid
            || _cachedStacked != stacked || _cachedCurved != curved || !_cachedInnerRadiusRatio.Equals(innerRadiusRatio)
            || !string.Equals(_cachedPreserveAspectRatio, preserveAspectRatio, StringComparison.Ordinal))
            return false;
        if (_cachedLabels is null || _cachedLabels.Length != labels.Count) return false;
        for (int i = 0; i < labels.Count; i++)
            if (!string.Equals(_cachedLabels[i], labels[i], StringComparison.Ordinal)) return false;
        if (_cachedSeriesNames is null || _cachedSeriesColors is null || _cachedSeriesValues is null
            || _cachedSeriesNames.Length != series.Count)
            return false;
        bool isRadial = kind is ChartKind.Pie or ChartKind.Donut;
        if (isRadial)
        {
            if (_cachedSeriesColors.Length != labels.Count) return false;
            for (int i = 0; i < labels.Count; i++)
                if (!string.Equals(_cachedSeriesColors[i], ChartParts.CategoryColor(labels[i], i, config), StringComparison.Ordinal))
                    return false;
        }
        for (int i = 0; i < series.Count; i++)
        {
            var s = series[i];
            if (!string.Equals(_cachedSeriesNames[i], s.Name, StringComparison.Ordinal)) return false;
            if (!isRadial
                && !string.Equals(_cachedSeriesColors[i], ChartParts.SeriesColor(s, i, config), StringComparison.Ordinal))
                return false;
            var vals = s.Values;
            var cachedVals = _cachedSeriesValues[i];
            int len = vals?.Count ?? 0;
            if (cachedVals.Length != len) return false;
            for (int j = 0; j < len; j++)
                if (!cachedVals[j].Equals(vals![j])) return false;
        }
        return true;
    }

    void StoreLayerCache(List<(SvgDocument Doc, string Color)> specs, ChartKind kind, IReadOnlyList<ChartDataSeries> series,
        IReadOnlyList<string> labels, IReadOnlyDictionary<string, ChartConfig>? config, bool showGrid, bool stacked,
        bool curved, double innerRadiusRatio, float height, string? preserveAspectRatio)
    {
        _cachedLayers = specs;
        _cachedKind = kind;
        _cachedHeight = height;
        _cachedShowGrid = showGrid;
        _cachedStacked = stacked;
        _cachedCurved = curved;
        _cachedInnerRadiusRatio = innerRadiusRatio;
        _cachedPreserveAspectRatio = preserveAspectRatio;
        _cachedLabels = new string[labels.Count];
        for (int i = 0; i < labels.Count; i++) _cachedLabels[i] = labels[i];
        _cachedSeriesNames = new string[series.Count];
        _cachedSeriesValues = new double[series.Count][];
        bool isRadial = kind is ChartKind.Pie or ChartKind.Donut;
        _cachedSeriesColors = isRadial ? new string[labels.Count] : new string[series.Count];
        if (isRadial)
        {
            for (int i = 0; i < labels.Count; i++)
                _cachedSeriesColors[i] = ChartParts.CategoryColor(labels[i], i, config);
        }
        for (int i = 0; i < series.Count; i++)
        {
            var s = series[i];
            _cachedSeriesNames[i] = s.Name;
            if (!isRadial) _cachedSeriesColors[i] = ChartParts.SeriesColor(s, i, config);
            var vals = s.Values;
            int len = vals?.Count ?? 0;
            var copy = new double[len];
            for (int j = 0; j < len; j++) copy[j] = vals![j];
            _cachedSeriesValues[i] = copy;
        }
    }

    void AddHitTargets(Div plot, int count)
    {
        double width = 100.0 / count;
        for (int i = 0; i < count; i++)
        {
            int index = i;
            var hit = new Div { Class = HitClass };
            hit.Attributes["data-slot"] = "chart-hit";
            hit.Attributes["aria-hidden"] = "true";
            hit.Style = "position:absolute;top:0;bottom:0;left:" + ChartParts.N(i * width) + "%;width:" +
                        ChartParts.N(width) + "%";
            hit.OnPointerEnter = e => SetHovered(index);
            hit.OnPointerMove = e => SetHovered(index);
            if (OnPointClick is not null)
                hit.OnClick = e => { if (!e.DefaultPrevented) OnPointClick?.Invoke(index); };
            plot.Children.Add(hit);
        }
        plot.OnPointerLeave = e => SetHovered(null);
    }

    void AddActiveDots(Div plot, IReadOnlyList<ChartDataSeries> series, int activeIndex, int labelCount, float height,
        double xPct, IReadOnlyDictionary<string, ChartConfig>? config)
    {
        if (series.Count == 0 || labelCount == 0) return;
        ChartParts.Domain(series, Kind, Stacked, out double min, out double max);
        double cumulative = 0;
        for (int i = 0; i < series.Count; i++)
        {
            var vals = series[i].Values;
            if (vals is null || activeIndex >= vals.Count) continue;
            double v = vals[activeIndex];
            if (double.IsNaN(v) || double.IsInfinity(v)) continue;
            double yVal = Stacked && Kind == ChartKind.Area ? (cumulative += Math.Max(0, v)) : v;
            double yPx = ChartParts.MapYValue(yVal, min, max, height);
            double yPct = yPx * 100.0 / height;
            string color = ChartParts.SeriesColor(series[i], i, config);
            var dot = new Div { Class = "pointer-events-none absolute size-2.5 rounded-full border-2 border-background shadow-xs" };
            dot.Attributes["data-slot"] = "chart-active-dot";
            dot.Style = "position:absolute;left:" + ChartParts.N(xPct) + "%;top:" + ChartParts.N(yPct) +
                        "%;transform:translate(-50%,-50%);background-color:" + color;
            plot.Children.Add(dot);
        }
    }

    void AddRadarHitTarget(Div plot, int count, float height, string? preserveAspectRatio)
    {
        var hit = new Div { Class = "absolute inset-0" };
        hit.Attributes["data-slot"] = "chart-hit";
        hit.Attributes["aria-hidden"] = "true";
        hit.Style = "position:absolute;top:0;right:0;bottom:0;left:0";

        void Hover(PointerEvent e)
        {
            if (e.CurrentTarget is not Element target) return;
            var box = target.GetBoundingClientRect();
            SetHovered(ChartParts.RadarHit(e.Position.X - box.X, e.Position.Y - box.Y,
                box.Width, box.Height, count, height, preserveAspectRatio));
        }

        hit.OnPointerEnter = Hover;
        hit.OnPointerMove = Hover;
        hit.OnPointerLeave = _ => SetHovered(null);
        if (OnPointClick is not null)
        {
            hit.OnClick = e =>
            {
                if (e.DefaultPrevented || e.CurrentTarget is not Element target) return;
                var box = target.GetBoundingClientRect();
                if (ChartParts.RadarHit(e.Position.X - box.X, e.Position.Y - box.Y,
                        box.Width, box.Height, count, height, preserveAspectRatio) is { } idx)
                    OnPointClick?.Invoke(idx);
            };
        }
        plot.Children.Add(hit);
        plot.OnPointerLeave = _ => SetHovered(null);
    }

    /// <summary>
    /// Pie/donut hit-testing: one transparent overlay covers the plot; the pointer is mapped into the SVG viewBox
    /// (inverting <see cref="PreserveAspectRatio"/> or default stretch) and then to polar coordinates around the pie center.
    /// A point outside the radius produces <c>null</c>, which clears the tooltip.
    /// </summary>
    void AddPieHitTarget(Div plot, IReadOnlyList<double> values, float height, double innerRatio, string? preserveAspectRatio)
    {
        var hit = new Div { Class = "absolute inset-0" };
        hit.Attributes["data-slot"] = "chart-hit";
        hit.Attributes["aria-hidden"] = "true";
        hit.Style = "position:absolute;top:0;right:0;bottom:0;left:0";

        void Hover(PointerEvent e)
        {
            if (e.CurrentTarget is not Element target) return;
            var box = target.GetBoundingClientRect();
            SetHovered(ChartParts.PieHit(e.Position.X - box.X, e.Position.Y - box.Y, box.Width,
                box.Height, values, height, innerRatio, preserveAspectRatio));
        }

        hit.OnPointerEnter = Hover;
        hit.OnPointerMove = Hover;
        hit.OnPointerLeave = e => SetHovered(null);
        if (OnSliceClick is not null)
        {
            hit.OnClick = e =>
            {
                if (e.DefaultPrevented || e.CurrentTarget is not Element target) return;
                var box = target.GetBoundingClientRect();
                if (ChartParts.PieHit(e.Position.X - box.X, e.Position.Y - box.Y, box.Width,
                        box.Height, values, height, innerRatio, preserveAspectRatio) is { } idx)
                    OnSliceClick?.Invoke(idx);
            };
        }
        plot.Children.Add(hit);
        plot.OnPointerLeave = e => SetHovered(null);
    }

    /// <summary>Pie/Donut tooltip, anchored at the hovered slice's mid-angle rather than at a column.</summary>
    Div BuildPieTooltip(int index, IReadOnlyList<string> labels, IReadOnlyList<double> values,
        IReadOnlyDictionary<string, ChartConfig>? config, float height)
    {
        string name = index < labels.Count ? labels[index] : (index + 1).ToString(CultureInfo.InvariantCulture);
        string label = name;
        if (config is not null && config.TryGetValue(name, out var entry) && !string.IsNullOrEmpty(entry.Label))
            label = entry.Label!;

        var (vx, vy) = ChartParts.PieAnchor(values, index, ChartParts.PieGeometryOf(height));
        string posStyle;
        if (_plotRef.Current is { IsRendered: true } plotEl)
        {
            var box = plotEl.GetBoundingClientRect();
            if (box.Width > 0 && box.Height > 0)
            {
                var (localX, localY) = ChartParts.MapViewBoxToLocal(vx, vy, box.Width, box.Height, height, PreserveAspectRatio);
                double pctX = Math.Max(14.0, Math.Min(86.0, localX / box.Width * 100.0));
                double clampedY = Math.Max(16.0, Math.Min(box.Height - 16.0, localY));
                posStyle = "position:absolute;left:" + ChartParts.N(pctX) +
                           "%;top:" + ChartParts.N(clampedY) + "px;transform:translate(-50%, -50%)";
            }
            else
            {
                double pctX = Math.Max(14.0, Math.Min(86.0, vx / ChartParts.RefWidth * 100.0));
                posStyle = "position:absolute;left:" + ChartParts.N(pctX) +
                           "%;top:" + ChartParts.N(vy) + "px;transform:translate(-50%, -50%)";
            }
        }
        else
        {
            double pctX = Math.Max(14.0, Math.Min(86.0, vx / ChartParts.RefWidth * 100.0));
            posStyle = "position:absolute;left:" + ChartParts.N(pctX) +
                       "%;top:" + ChartParts.N(vy) + "px;transform:translate(-50%, -50%)";
        }

        if (TooltipRenderer is { } customRenderer)
        {
            var items = new List<ChartTooltipItem>(1);
            if (index < values.Count)
            {
                string color = ChartParts.CategoryColor(name, index, config);
                string formatted = ValueFormatter?.Invoke(values[index]) ?? ChartParts.N(values[index]);
                items.Add(new ChartTooltipItem(name, label, values[index], formatted, color));
            }
            var wrap = StaticParts.Style(new Div { Children = { customRenderer(new ChartTooltipPayload(index, label, items)) } },
                "chart-tooltip", "pointer-events-none absolute z-10", null, null);
            wrap.Style = posStyle;
            return wrap;
        }

        var tooltip = StaticParts.Style(new Div(), "chart-tooltip", TooltipClass, null, null);
        tooltip.Style = posStyle;
        tooltip.Children.Add(new Div { Class = "font-medium", Children = { new UIText(label) } });
        if (index < values.Count)
        {
            var row = new Div { Class = TooltipRowClass };
            row.Children.Add(ChartParts.Indicator(ChartParts.CategoryColor(name, index, config), TooltipIndicator));
            row.Children.Add(new UIText(ValueFormatter?.Invoke(values[index]) ?? ChartParts.N(values[index])));
            tooltip.Children.Add(row);
        }
        return tooltip;
    }

    Div BuildTooltip(int index, IReadOnlyList<string> labels, IReadOnlyList<ChartDataSeries> series,
        IReadOnlyDictionary<string, ChartConfig>? config)
    {
        int count = Math.Max(1, labels.Count);
        double pct = Kind is ChartKind.Line or ChartKind.Area
            ? ChartParts.PointXPct(index, count)
            : (index + 0.5) * 100.0 / count;
        string posStyle = pct < 18.0
            ? "position:absolute;left:8px"
            : pct > 82.0
                ? "position:absolute;right:8px"
                : "position:absolute;left:" + ChartParts.N(pct) + "%;transform:translateX(-50%)";

        if (TooltipRenderer is { } customRenderer)
        {
            var items = new List<ChartTooltipItem>(series.Count);
            for (int i = 0; i < series.Count; i++)
            {
                var values = series[i].Values;
                if (values is null || index >= values.Count) continue;
                string seriesLabel = series[i].Name;
                if (config is not null && config.TryGetValue(series[i].Name, out var entry) && !string.IsNullOrEmpty(entry.Label))
                    seriesLabel = entry.Label;
                string color = ChartParts.SeriesColor(series[i], i, config);
                string formatted = ValueFormatter?.Invoke(values[index]) ?? ChartParts.N(values[index]);
                items.Add(new ChartTooltipItem(series[i].Name, seriesLabel, values[index], formatted, color));
            }
            var wrap = StaticParts.Style(new Div { Children = { customRenderer(new ChartTooltipPayload(index, labels[index], items)) } },
                "chart-tooltip", "pointer-events-none absolute top-1 z-10", null, null);
            wrap.Style = posStyle;
            return wrap;
        }

        var tooltip = StaticParts.Style(new Div(), "chart-tooltip", TooltipClass, null, null);
        tooltip.Style = posStyle;
        tooltip.Children.Add(new Div { Class = "font-medium", Children = { new UIText(labels[index]) } });
        for (int i = 0; i < series.Count; i++)
        {
            var values = series[i].Values;
            if (values is null || index >= values.Count) continue;
            var row = new Div { Class = TooltipRowClass };
            row.Children.Add(ChartParts.Indicator(ChartParts.SeriesColor(series[i], i, config), TooltipIndicator));
            string seriesLabel = series[i].Name;
            if (config is not null && config.TryGetValue(series[i].Name, out var entry) && !string.IsNullOrEmpty(entry.Label))
                seriesLabel = entry.Label;
            string formatted = ValueFormatter?.Invoke(values[index]) ?? ChartParts.N(values[index]);
            row.Children.Add(new UIText(seriesLabel + ": " + formatted));
            tooltip.Children.Add(row);
        }
        return tooltip;
    }

    static Div BuildAxis(IReadOnlyList<string> labels, ChartKind kind)
    {
        bool pointAligned = kind is ChartKind.Line or ChartKind.Area && labels.Count > 1;
        var axis = StaticParts.Style(new Div(), "chart-axis", pointAligned ? AxisPointClass : AxisClass, null, null);
        string cellClass = pointAligned ? AxisPointLabelClass : AxisLabelClass;
        foreach (var label in labels)
        {
            var cell = new Div { Class = cellClass };
            cell.Children.Add(new UIText(label));
            axis.Children.Add(cell);
        }
        return axis;
    }

    Div BuildInteractiveLegend(IReadOnlyList<ChartParts.LegendEntry> entries)
    {
        var legend = StaticParts.Style(new Div(), "chart-legend", LegendClass, null, null);
        foreach (var entry in entries)
        {
            string key = entry.Key;
            bool hidden = _hiddenKeys.Contains(key);
            var item = new Div
            {
                Role = Role.Button,
                TabIndex = 0,
                Class = hidden ? LegendItemClass + " opacity-45 line-through" : LegendItemClass,
            };
            item.Attributes["data-slot"] = "chart-legend-item";
            item.Attributes["aria-pressed"] = hidden ? "false" : "true";
            if (hidden) item.Attributes["data-hidden"] = "true";
            item.OnClick = e =>
            {
                if (!e.DefaultPrevented) ToggleSeriesVisibility(key);
            };
            item.OnKeyDown = e =>
            {
                if (!e.DefaultPrevented && e.Key is "Enter" or " ")
                {
                    e.PreventDefault();
                    ToggleSeriesVisibility(key);
                }
            };
            item.Children.Add(ChartParts.Swatch(entry.Color));
            item.Children.Add(new UIText(entry.Label));
            legend.Children.Add(item);
        }
        return legend;
    }

    internal static Div BuildLegend(IReadOnlyList<ChartParts.LegendEntry> entries)
    {
        var legend = StaticParts.Style(new Div(), "chart-legend", LegendClass, null, null);
        foreach (var entry in entries)
        {
            var item = new Div { Class = LegendItemClass };
            item.Attributes["data-slot"] = "chart-legend-item";
            item.Children.Add(ChartParts.Swatch(entry.Color));
            item.Children.Add(new UIText(entry.Label));
            legend.Children.Add(item);
        }
        return legend;
    }
}

/// <summary>
/// Optional wrapper that shares one <see cref="ChartConfig"/> with nested <see cref="Chart"/> and
/// <see cref="ChartLegend"/> instances.
/// </summary>
public sealed partial class ChartContainer : Component
{
    const string RootClass = "flex w-full flex-col justify-center gap-2 text-xs text-foreground";

    public IReadOnlyDictionary<string, ChartConfig>? Config { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var root = StaticParts.Style(new Div { Children = Children ?? new NodeList() }, "chart", RootClass, Class, Rest);
        return Config is null ? root : Provide(new ChartConfigContext(Config), root);
    }
}

/// <summary>A standalone legend. Use <see cref="Items"/> for names or supply <see cref="Children"/> directly.</summary>
public sealed partial class ChartLegend : Component
{
    const string RootClass = "flex flex-wrap items-center justify-center gap-3 text-xs text-muted-foreground";

    public IReadOnlyDictionary<string, ChartConfig>? Config { get; set; }

    /// <summary>Series or category names shown in the legend.</summary>
    public IReadOnlyList<string>? Items { get; set; }

    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var config = Config;
        if (config is null && TryUse<ChartConfigContext>(out var provided)) config = provided.Config;

        var root = StaticParts.Style(new Div(), "chart-legend", RootClass, Class, Rest);
        foreach (var entry in ChartParts.LegendEntries(Items, config))
        {
            var item = new Div { Class = "flex items-center gap-1.5" };
            item.Attributes["data-slot"] = "chart-legend-item";
            item.Children.Add(ChartParts.Swatch(entry.Color));
            item.Children.Add(new UIText(entry.Label));
            root.Children.Add(item);
        }
        if (Children is not null) root.Children.AddRange(Children);
        return root;
    }
}

internal sealed class ChartConfigContext
{
    public ChartConfigContext(IReadOnlyDictionary<string, ChartConfig>? config) => Config = config;

    public IReadOnlyDictionary<string, ChartConfig>? Config { get; }
}

/// <summary>Geometry, markup and color helpers shared by the chart parts.</summary>
internal static class ChartParts
{
    internal const double RefWidth = 520;
    const double PadLeft = 12;
    const double PadRight = 12;
    const double PadTop = 12;
    const double PadBottom = 12;

    static readonly string[] Palette =
    {
        "var(--chart-1)",
        "var(--chart-2)",
        "var(--chart-3)",
        "var(--chart-4)",
        "var(--chart-5)",
    };

    const int MaxCachedSvgDocuments = 256;
    static readonly object s_docGate = new();
    static readonly Dictionary<string, LinkedListNode<(string Key, SvgDocument Doc)>> s_docMap = new(StringComparer.Ordinal);
    static readonly LinkedList<(string Key, SvgDocument Doc)> s_docLru = new();

    static SvgDocument GetOrParseDocument(string markup)
    {
        lock (s_docGate)
        {
            if (s_docMap.TryGetValue(markup, out var existing))
            {
                s_docLru.Remove(existing);
                s_docLru.AddFirst(existing);
                return existing.Value.Doc;
            }
        }
        var parsed = SvgDocument.Parse(markup);
        lock (s_docGate)
        {
            if (s_docMap.TryGetValue(markup, out var existing))
            {
                s_docLru.Remove(existing);
                s_docLru.AddFirst(existing);
                return existing.Value.Doc;
            }
            var node = s_docLru.AddFirst((markup, parsed));
            s_docMap[markup] = node;
            while (s_docMap.Count > MaxCachedSvgDocuments && s_docLru.Last is { } oldest)
            {
                s_docMap.Remove(oldest.Value.Key);
                s_docLru.RemoveLast();
            }
        }
        return parsed;
    }

    internal sealed class LegendEntry
    {
        public LegendEntry(string label, string color, string? key = null)
        {
            Key = key ?? label;
            Label = label;
            Color = color;
        }

        public string Key { get; }
        public string Label { get; }
        public string Color { get; }
    }

    internal static float SafeHeight(float height) =>
        height > 0 && !float.IsNaN(height) && !float.IsInfinity(height) ? height : 240f;

    internal static string N(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "0";
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    internal static IReadOnlyList<string> NormalizeLabels(IReadOnlyList<string>? labels, IReadOnlyList<ChartDataSeries> series,
        ChartKind kind)
    {
        int dataCount = 0;
        if (kind is ChartKind.Pie or ChartKind.Donut)
        {
            if (series.Count > 0 && series[0].Values is { } pieValues) dataCount = pieValues.Count;
        }
        else
        {
            foreach (var item in series)
            {
                if (item.Values is { } values && values.Count > dataCount) dataCount = values.Count;
            }
        }
        int count = Math.Max(dataCount, labels?.Count ?? 0);
        var result = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            string? label = labels is not null && i < labels.Count ? labels[i] : null;
            result.Add(string.IsNullOrEmpty(label) ? (i + 1).ToString(CultureInfo.InvariantCulture) : label!);
        }
        return result;
    }

    internal static string SeriesColor(ChartDataSeries series, int index, IReadOnlyDictionary<string, ChartConfig>? config)
    {
        if (!string.IsNullOrEmpty(series.Color)) return series.Color!;
        if (config is not null && config.TryGetValue(series.Name, out var entry) && !string.IsNullOrEmpty(entry.Color))
            return entry.Color!;
        return Palette[index % Palette.Length];
    }

    internal static string CategoryColor(string name, int index, IReadOnlyDictionary<string, ChartConfig>? config)
    {
        if (config is not null && config.TryGetValue(name, out var entry) && !string.IsNullOrEmpty(entry.Color))
            return entry.Color!;
        return Palette[index % Palette.Length];
    }

    internal static List<LegendEntry> LegendEntries(ChartKind kind, IReadOnlyList<ChartDataSeries> series,
        IReadOnlyList<string> labels, IReadOnlyDictionary<string, ChartConfig>? config)
    {
        var entries = new List<LegendEntry>();
        if (kind is ChartKind.Pie or ChartKind.Donut)
        {
            for (int i = 0; i < labels.Count; i++)
            {
                string name = labels[i];
                string label = name;
                if (config is not null && config.TryGetValue(name, out var entry) && !string.IsNullOrEmpty(entry.Label))
                    label = entry.Label;
                entries.Add(new LegendEntry(label, CategoryColor(name, i, config), name));
            }
            return entries;
        }

        for (int i = 0; i < series.Count; i++)
        {
            var item = series[i];
            string label = item.Name;
            if (config is not null && config.TryGetValue(item.Name, out var entry) && !string.IsNullOrEmpty(entry.Label))
                label = entry.Label;
            entries.Add(new LegendEntry(label, SeriesColor(item, i, config), item.Name));
        }
        return entries;
    }

    internal static List<LegendEntry> LegendEntries(IReadOnlyList<string>? items,
        IReadOnlyDictionary<string, ChartConfig>? config)
    {
        var entries = new List<LegendEntry>();
        if (items is null) return entries;
        for (int i = 0; i < items.Count; i++)
        {
            string name = items[i];
            string label = name;
            if (config is not null && config.TryGetValue(name, out var entry) && !string.IsNullOrEmpty(entry.Label))
                label = entry.Label;
            entries.Add(new LegendEntry(label, CategoryColor(name, i, config)));
        }
        return entries;
    }

    internal static Div Swatch(string color) => Indicator(color, ChartTooltipIndicator.Dot);

    internal static Div Indicator(string color, ChartTooltipIndicator indicator)
    {
        var swatch = new Div
        {
            Class = indicator switch
            {
                ChartTooltipIndicator.Line => "h-3 w-1 shrink-0 rounded-[2px]",
                ChartTooltipIndicator.Dashed => "h-3 w-0 shrink-0 border-l-[1.5px] border-dashed",
                _ => "size-2 shrink-0 rounded-[2px]",
            },
        };
        swatch.Style = indicator == ChartTooltipIndicator.Dashed
            ? "border-color:" + color
            : "background-color:" + color;
        swatch.Attributes["aria-hidden"] = "true";
        return swatch;
    }

    internal static List<(SvgDocument Doc, string Color)> BuildLayerSpecs(ChartKind kind, IReadOnlyList<ChartDataSeries> series,
        IReadOnlyList<string> labels, IReadOnlyDictionary<string, ChartConfig>? config, bool showGrid, bool stacked,
        bool curved, double innerRadiusRatio, float height, string? preserveAspectRatio)
    {
        var layers = new List<(SvgDocument Doc, string Color)>();
        if (height <= 0) return layers;

        if (kind is ChartKind.Pie or ChartKind.Donut)
        {
            BuildPieSpecs(series, labels, config, height, preserveAspectRatio, layers,
                kind == ChartKind.Donut ? Math.Max(0.1, Math.Min(0.85, innerRadiusRatio)) : 0);
            return layers;
        }

        if (kind == ChartKind.Radar)
        {
            BuildRadarSpecs(series, labels, config, showGrid, height, preserveAspectRatio, layers);
            return layers;
        }

        Domain(series, kind, stacked, out double min, out double max);
        if (showGrid) layers.Add((GetOrParseDocument(GridMarkup(height, preserveAspectRatio)), "var(--border)"));

        double[]? stackedBaseline = stacked && kind is ChartKind.Bar or ChartKind.Area
            ? new double[Math.Max(1, labels.Count)]
            : null;

        for (int i = 0; i < series.Count; i++)
        {
            string markup = kind switch
            {
                ChartKind.Bar => stackedBaseline is not null
                    ? StackedBarMarkup(series[i], stackedBaseline, labels.Count, min, max, height, preserveAspectRatio)
                    : BarMarkup(series[i], series.Count, i, labels.Count, min, max, height, preserveAspectRatio),
                ChartKind.Area => stackedBaseline is not null
                    ? StackedAreaMarkup(series[i], stackedBaseline, labels.Count, min, max, height, curved, preserveAspectRatio)
                    : AreaMarkup(series[i], labels.Count, min, max, height, curved, preserveAspectRatio),
                _ => LineMarkup(series[i], labels.Count, min, max, height, curved, preserveAspectRatio),
            };
            layers.Add((GetOrParseDocument(markup), SeriesColor(series[i], i, config)));
        }
        return layers;
    }

    internal static UISvg CreateSvgNode(SvgDocument document, string color)
    {
        var svg = new UISvg(document) { Class = "absolute inset-0 size-full" };
        svg.Style = "position:absolute;top:0;right:0;bottom:0;left:0;width:100%;height:100%;color:" + color;
        svg.Attributes["aria-hidden"] = "true";
        return svg;
    }

    /// <summary>
    /// Wraps the plot in its SVG document. <paramref name="preserveAspectRatio"/> is <c>null</c> for the default
    /// stretched output (<c>"none"</c>) or emitted verbatim, matching the shadcn/Recharts attribute.
    /// </summary>
    static string Root(string content, float height, string? preserveAspectRatio) =>
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 " + N(RefWidth) + " " + N(height) + "\" " +
        "preserveAspectRatio=\"" + (preserveAspectRatio ?? "none") + "\" width=\"100%\" height=\"100%\">" +
        content + "</svg>";

    static string GridMarkup(float height, string? preserveAspectRatio)
    {
        var sb = new StringBuilder();
        sb.Append("<g stroke=\"currentColor\" stroke-opacity=\"0.35\" stroke-width=\"1\">");
        const int ticks = 4;
        for (int i = 0; i < ticks; i++)
        {
            double y = PadTop + (height - PadTop - PadBottom) * i / (ticks - 1);
            sb.Append("<line x1=\"").Append(N(PadLeft)).Append("\" y1=\"").Append(N(y))
              .Append("\" x2=\"").Append(N(RefWidth - PadRight)).Append("\" y2=\"").Append(N(y)).Append("\"/>");
        }
        sb.Append("</g>");
        return Root(sb.ToString(), height, preserveAspectRatio);
    }

    internal static void Domain(IReadOnlyList<ChartDataSeries> series, ChartKind kind, bool stacked, out double min, out double max)
    {
        min = double.PositiveInfinity;
        max = double.NegativeInfinity;
        if (stacked && kind is ChartKind.Bar or ChartKind.Area && series.Count > 1)
        {
            int maxLen = 0;
            foreach (var item in series)
                if (item.Values is { Count: > 0 } vals && vals.Count > maxLen) maxLen = vals.Count;
            for (int idx = 0; idx < maxLen; idx++)
            {
                double sum = 0;
                foreach (var item in series)
                {
                    if (item.Values is not { } vals || idx >= vals.Count) continue;
                    double v = vals[idx];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    sum += Math.Max(0, v);
                }
                if (sum < min) min = sum;
                if (sum > max) max = sum;
            }
        }
        else
        {
            foreach (var item in series)
            {
                if (item.Values is null) continue;
                foreach (double value in item.Values)
                {
                    if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                    if (value < min) min = value;
                    if (value > max) max = value;
                }
            }
        }
        if (double.IsInfinity(min) || double.IsInfinity(max)) { min = 0; max = 1; }
        bool zeroPinned = false;
        if (kind == ChartKind.Bar || kind == ChartKind.Area)
        {
            if (min >= 0) { min = 0; zeroPinned = true; }
            if (max < 0) max = 0;
        }
        double span = max - min;
        if (!(span > 1e-9)) { min -= 1; max += 1; span = 2; }
        if (!zeroPinned) min -= span * 0.08;
        max += span * 0.08;
    }

    static double XAt(int index, int count)
    {
        double plotWidth = RefWidth - PadLeft - PadRight;
        if (count <= 1) return PadLeft + plotWidth / 2;
        return PadLeft + plotWidth * index / (count - 1);
    }

    static double YAt(double value, double min, double max, float height)
    {
        double plotHeight = height - PadTop - PadBottom;
        return PadTop + (max - value) / (max - min) * plotHeight;
    }

    static string Points(IReadOnlyList<double> values, int count, double min, double max, float height)
    {
        var sb = new StringBuilder();
        int n = Math.Min(count, values.Count);
        for (int i = 0; i < n; i++)
        {
            if (sb.Length > 0) sb.Append(' ');
            double x = XAt(i, count);
            double y = YAt(values[i], min, max, height);
            sb.Append(N(x)).Append(',').Append(N(y));
        }
        return sb.ToString();
    }

    static string SmoothPath(IReadOnlyList<(double X, double Y)> pts)
    {
        if (pts.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("M ").Append(N(pts[0].X)).Append(' ').Append(N(pts[0].Y));
        for (int i = 0; i < pts.Count - 1; i++)
        {
            var p0 = pts[i];
            var p1 = pts[i + 1];
            double mx = (p0.X + p1.X) * 0.5;
            sb.Append(" C ").Append(N(mx)).Append(' ').Append(N(p0.Y)).Append(", ")
              .Append(N(mx)).Append(' ').Append(N(p1.Y)).Append(", ")
              .Append(N(p1.X)).Append(' ').Append(N(p1.Y));
        }
        return sb.ToString();
    }

    static string LineMarkup(ChartDataSeries series, int count, double min, double max, float height, bool curved,
        string? preserveAspectRatio)
    {
        var values = series.Values;
        if (values is null || values.Count == 0 || count <= 0) return Root("", height, preserveAspectRatio);
        int n = Math.Min(count, values.Count);
        var sb = new StringBuilder();
        if (curved && n >= 2)
        {
            var pts = new (double X, double Y)[n];
            for (int i = 0; i < n; i++) pts[i] = (XAt(i, count), YAt(values[i], min, max, height));
            sb.Append("<path d=\"").Append(SmoothPath(pts))
              .Append("\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");
        }
        else
        {
            var points = Points(values, count, min, max, height);
            sb.Append("<polyline points=\"").Append(points)
              .Append("\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");
        }
        sb.Append("<g fill=\"currentColor\">");
        for (int i = 0; i < n; i++)
            sb.Append("<circle cx=\"").Append(N(XAt(i, count))).Append("\" cy=\"")
              .Append(N(YAt(values[i], min, max, height))).Append("\" r=\"2.5\"/>");
        sb.Append("</g>");
        return Root(sb.ToString(), height, preserveAspectRatio);
    }

    static string StackedBarMarkup(ChartDataSeries series, double[] baseline, int count, double min, double max,
        float height, string? preserveAspectRatio)
    {
        var values = series.Values;
        if (values is null || values.Count == 0 || count <= 0) return Root("", height, preserveAspectRatio);
        double plotWidth = RefWidth - PadLeft - PadRight;
        double band = plotWidth / Math.Max(1, count);
        double barWidth = band * 0.64;
        var sb = new StringBuilder("<g fill=\"currentColor\">");
        int n = Math.Min(count, values.Count);
        for (int i = 0; i < n; i++)
        {
            double val = Math.Max(0, values[i]);
            double prev = baseline[i];
            double next = prev + val;
            baseline[i] = next;
            double yTop = YAt(next, min, max, height);
            double yBottom = YAt(prev, min, max, height);
            double x = PadLeft + band * i + (band - barWidth) / 2;
            sb.Append("<rect x=\"").Append(N(x)).Append("\" y=\"").Append(N(yTop))
              .Append("\" width=\"").Append(N(Math.Max(0.5, barWidth)))
              .Append("\" height=\"").Append(N(Math.Max(0, yBottom - yTop))).Append("\" rx=\"2\"/>");
        }
        sb.Append("</g>");
        return Root(sb.ToString(), height, preserveAspectRatio);
    }

    static string BarMarkup(ChartDataSeries series, int seriesCount, int seriesIndex, int count, double min, double max,
        float height, string? preserveAspectRatio)
    {
        var values = series.Values;
        if (values is null || values.Count == 0 || count <= 0) return Root("", height, preserveAspectRatio);
        double plotWidth = RefWidth - PadLeft - PadRight;
        double band = plotWidth / Math.Max(1, count);
        double inner = band * 0.72;
        double barWidth = inner / Math.Max(1, seriesCount);
        double zero = YAt(Math.Max(min, Math.Min(0, max)), min, max, height);
        var sb = new StringBuilder("<g fill=\"currentColor\">");
        int n = Math.Min(count, values.Count);
        for (int i = 0; i < n; i++)
        {
            double value = values[i];
            double y = YAt(value, min, max, height);
            double top = Math.Min(y, zero);
            double h = Math.Abs(zero - y);
            double x = PadLeft + band * i + (band - inner) / 2 + barWidth * seriesIndex;
            sb.Append("<rect x=\"").Append(N(x)).Append("\" y=\"").Append(N(top))
              .Append("\" width=\"").Append(N(Math.Max(0.5, barWidth - 1)))
              .Append("\" height=\"").Append(N(h)).Append("\" rx=\"2\"/>");
        }
        sb.Append("</g>");
        return Root(sb.ToString(), height, preserveAspectRatio);
    }

    static string StackedAreaMarkup(ChartDataSeries series, double[] baseline, int count, double min, double max,
        float height, bool curved, string? preserveAspectRatio)
    {
        var values = series.Values;
        if (values is null || values.Count == 0 || count <= 0) return Root("", height, preserveAspectRatio);
        int n = Math.Min(count, values.Count);
        var topPts = new (double X, double Y)[n];
        var bottomPts = new (double X, double Y)[n];
        for (int i = 0; i < n; i++)
        {
            double prev = baseline[i];
            double next = prev + Math.Max(0, values[i]);
            baseline[i] = next;
            double x = XAt(i, count);
            topPts[i] = (x, YAt(next, min, max, height));
            bottomPts[i] = (x, YAt(prev, min, max, height));
        }
        var sb = new StringBuilder();
        if (curved && n >= 2)
        {
            string topCurve = SmoothPath(topPts);
            sb.Append("<path d=\"").Append(topCurve)
              .Append(" L ").Append(N(bottomPts[n - 1].X)).Append(' ').Append(N(bottomPts[n - 1].Y));
            for (int i = n - 1; i > 0; i--)
            {
                var p0 = bottomPts[i];
                var p1 = bottomPts[i - 1];
                double mx = (p0.X + p1.X) * 0.5;
                sb.Append(" C ").Append(N(mx)).Append(' ').Append(N(p0.Y)).Append(", ")
                  .Append(N(mx)).Append(' ').Append(N(p1.Y)).Append(", ")
                  .Append(N(p1.X)).Append(' ').Append(N(p1.Y));
            }
            sb.Append(" Z\" fill=\"currentColor\" fill-opacity=\"0.24\"/>");
            sb.Append("<path d=\"").Append(topCurve).Append("\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");
        }
        else
        {
            sb.Append("<polygon points=\"");
            for (int i = 0; i < n; i++) sb.Append(N(topPts[i].X)).Append(',').Append(N(topPts[i].Y)).Append(' ');
            for (int i = n - 1; i >= 0; i--) sb.Append(N(bottomPts[i].X)).Append(',').Append(N(bottomPts[i].Y)).Append(' ');
            sb.Append("\" fill=\"currentColor\" fill-opacity=\"0.24\"/>");
            sb.Append("<polyline points=\"");
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(N(topPts[i].X)).Append(',').Append(N(topPts[i].Y));
            }
            sb.Append("\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");
        }
        return Root(sb.ToString(), height, preserveAspectRatio);
    }

    static string AreaMarkup(ChartDataSeries series, int count, double min, double max, float height, bool curved,
        string? preserveAspectRatio)
    {
        var values = series.Values;
        if (values is null || values.Count == 0 || count <= 0) return Root("", height, preserveAspectRatio);
        double baseY = YAt(Math.Max(min, Math.Min(0, max)), min, max, height);
        int n = Math.Min(count, values.Count);
        var sb = new StringBuilder();
        if (curved && n >= 2)
        {
            var pts = new (double X, double Y)[n];
            for (int i = 0; i < n; i++) pts[i] = (XAt(i, count), YAt(values[i], min, max, height));
            string topCurve = SmoothPath(pts);
            sb.Append("<path d=\"").Append(topCurve)
              .Append(" L ").Append(N(pts[n - 1].X)).Append(' ').Append(N(baseY))
              .Append(" L ").Append(N(pts[0].X)).Append(' ').Append(N(baseY))
              .Append(" Z\" fill=\"currentColor\" fill-opacity=\"0.22\"/>");
            sb.Append("<path d=\"").Append(topCurve)
              .Append("\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");
        }
        else
        {
            sb.Append("<polygon points=\"");
            for (int i = 0; i < n; i++)
                sb.Append(N(XAt(i, count))).Append(',').Append(N(YAt(values[i], min, max, height))).Append(' ');
            sb.Append(N(XAt(n - 1, count))).Append(',').Append(N(baseY)).Append(' ');
            sb.Append(N(XAt(0, count))).Append(',').Append(N(baseY))
              .Append("\" fill=\"currentColor\" fill-opacity=\"0.22\"/>");
            sb.Append("<polyline points=\"").Append(Points(values, count, min, max, height))
              .Append("\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>");
        }
        return Root(sb.ToString(), height, preserveAspectRatio);
    }

    /// <summary>Values used by a pie/donut (the first series only, matching Recharts' pie data shape).</summary>
    internal static IReadOnlyList<double> PieValues(IReadOnlyList<ChartDataSeries> series)
    {
        if (series.Count == 0 || series[0].Values is not { } first) return Array.Empty<double>();
        var values = new double[first.Count];
        for (int i = 0; i < first.Count; i++) values[i] = first[i];
        return values;
    }

    /// <summary>Center and radius of the pie in SVG viewBox units.</summary>
    internal readonly struct PieGeometry
    {
        public PieGeometry(double cx, double cy, double radius)
        {
            Cx = cx;
            Cy = cy;
            Radius = radius;
        }

        public double Cx { get; }
        public double Cy { get; }
        public double Radius { get; }
    }

    internal static PieGeometry PieGeometryOf(float height) =>
        new(RefWidth / 2, height / 2, Math.Max(1, Math.Min(RefWidth, height) / 2 - 12));

    internal static double PositiveTotal(IReadOnlyList<double> values)
    {
        double total = 0;
        foreach (double value in values)
            if (!double.IsNaN(value) && !double.IsInfinity(value) && value > 0) total += value;
        return total;
    }

    /// <summary>
    /// Maps a plot-local pointer position to the index of the pie slice under it, or <c>null</c> outside the pie
    /// radius (or when there is no positive data). The angle convention matches <see cref="BuildPie"/>: slices
    /// start at the top (−90°) and sweep clockwise.
    /// </summary>
    internal static double PointXPct(int index, int count)
    {
        double innerW = RefWidth - PadLeft - PadRight;
        double x = count <= 1 ? PadLeft + innerW / 2 : PadLeft + innerW * index / (count - 1);
        return x * 100.0 / RefWidth;
    }

    internal static double MapYValue(double value, double min, double max, float height)
    {
        double innerH = height - PadTop - PadBottom;
        double ratio = (value - min) / (max - min);
        return PadTop + innerH * (1 - ratio);
    }

    static (double X, double Y) MapLocalToViewBox(double localX, double localY, double boxWidth, double boxHeight,
        float height, string? preserveAspectRatio)
    {
        if (string.IsNullOrWhiteSpace(preserveAspectRatio)
            || string.Equals(preserveAspectRatio.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            return (localX * RefWidth / boxWidth, localY * height / boxHeight);
        }
        bool slice = preserveAspectRatio.Contains("slice", StringComparison.OrdinalIgnoreCase);
        double sx = boxWidth / RefWidth;
        double sy = boxHeight / height;
        double scale = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
        if (!(scale > 0)) return (localX * RefWidth / boxWidth, localY * height / boxHeight);
        double offsetX = (boxWidth - RefWidth * scale) * 0.5;
        double offsetY = (boxHeight - height * scale) * 0.5;
        if (preserveAspectRatio.Contains("xMin", StringComparison.OrdinalIgnoreCase)) offsetX = 0;
        else if (preserveAspectRatio.Contains("xMax", StringComparison.OrdinalIgnoreCase)) offsetX = boxWidth - RefWidth * scale;
        if (preserveAspectRatio.Contains("YMin", StringComparison.OrdinalIgnoreCase)) offsetY = 0;
        else if (preserveAspectRatio.Contains("YMax", StringComparison.OrdinalIgnoreCase)) offsetY = boxHeight - height * scale;
        return ((localX - offsetX) / scale, (localY - offsetY) / scale);
    }

    internal static (double X, double Y) MapViewBoxToLocal(double vx, double vy, double boxWidth, double boxHeight,
        float height, string? preserveAspectRatio)
    {
        if (string.IsNullOrWhiteSpace(preserveAspectRatio)
            || string.Equals(preserveAspectRatio.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            return (vx * boxWidth / RefWidth, vy * boxHeight / height);
        }
        bool slice = preserveAspectRatio.Contains("slice", StringComparison.OrdinalIgnoreCase);
        double sx = boxWidth / RefWidth;
        double sy = boxHeight / height;
        double scale = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
        if (!(scale > 0)) return (vx * boxWidth / RefWidth, vy * boxHeight / height);
        double offsetX = (boxWidth - RefWidth * scale) * 0.5;
        double offsetY = (boxHeight - height * scale) * 0.5;
        if (preserveAspectRatio.Contains("xMin", StringComparison.OrdinalIgnoreCase)) offsetX = 0;
        else if (preserveAspectRatio.Contains("xMax", StringComparison.OrdinalIgnoreCase)) offsetX = boxWidth - RefWidth * scale;
        if (preserveAspectRatio.Contains("YMin", StringComparison.OrdinalIgnoreCase)) offsetY = 0;
        else if (preserveAspectRatio.Contains("YMax", StringComparison.OrdinalIgnoreCase)) offsetY = boxHeight - height * scale;
        return (offsetX + vx * scale, offsetY + vy * scale);
    }

    internal static int? RadarHit(double localX, double localY, double boxWidth, double boxHeight,
        int count, float height, string? preserveAspectRatio = null)
    {
        if (!(boxWidth > 0) || !(boxHeight > 0) || count <= 0) return null;
        var (x, y) = MapLocalToViewBox(localX, localY, boxWidth, boxHeight, height, preserveAspectRatio);
        double cx = RefWidth / 2.0;
        double cy = height / 2.0;
        double radius = Math.Max(16, Math.Min(RefWidth, height) / 2.0 - 16);
        double dx = x - cx;
        double dy = y - cy;
        if (dx * dx + dy * dy > radius * radius * 1.15) return null;
        double delta = Math.Atan2(dy, dx) + Math.PI / 2;
        delta %= Math.PI * 2;
        if (delta < 0) delta += Math.PI * 2;
        int idx = (int)Math.Round(delta / (Math.PI * 2) * count) % count;
        return idx < 0 ? idx + count : idx;
    }

    internal static int? PieHit(double localX, double localY, double boxWidth, double boxHeight,
        IReadOnlyList<double> values, float height, double innerRatio = 0, string? preserveAspectRatio = null)
    {
        if (!(boxWidth > 0) || !(boxHeight > 0) || values.Count == 0) return null;
        double total = PositiveTotal(values);
        if (!(total > 0)) return null;

        var geometry = PieGeometryOf(height);
        var (x, y) = MapLocalToViewBox(localX, localY, boxWidth, boxHeight, height, preserveAspectRatio);
        double dx = x - geometry.Cx;
        double dy = y - geometry.Cy;
        double distSq = dx * dx + dy * dy;
        if (distSq > geometry.Radius * geometry.Radius) return null;
        if (innerRatio > 0)
        {
            double inner = geometry.Radius * innerRatio;
            if (distSq < inner * inner) return null;
        }

        double delta = Math.Atan2(dy, dx) + Math.PI / 2;
        delta %= Math.PI * 2;
        if (delta < 0) delta += Math.PI * 2;

        double cursor = 0;
        for (int i = 0; i < values.Count; i++)
        {
            double value = values[i];
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) continue;
            double sweep = value / total * Math.PI * 2;
            if (delta < cursor + sweep) return i;
            cursor += sweep;
        }
        return null;
    }

    /// <summary>ViewBox coordinates of the hovered slice's mid-angle, used to anchor the pie tooltip.</summary>
    internal static (double X, double Y) PieAnchor(IReadOnlyList<double> values, int index, PieGeometry geometry)
    {
        double total = PositiveTotal(values);
        double angle = -Math.PI / 2;
        for (int i = 0; i < values.Count && i <= index; i++)
        {
            double value = values[i];
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) continue;
            double sweep = total > 0 ? value / total * Math.PI * 2 : 0;
            if (i == index)
            {
                double mid = angle + sweep / 2;
                double radius = geometry.Radius * 0.6;
                return (geometry.Cx + radius * Math.Cos(mid), geometry.Cy + radius * Math.Sin(mid));
            }
            angle += sweep;
        }
        return (geometry.Cx, geometry.Cy);
    }

    static void BuildPieSpecs(IReadOnlyList<ChartDataSeries> series, IReadOnlyList<string> labels,
        IReadOnlyDictionary<string, ChartConfig>? config, float height, string? preserveAspectRatio,
        List<(SvgDocument Doc, string Color)> layers, double innerRatio = 0)
    {
        var values = PieValues(series);
        double total = PositiveTotal(values);

        var geometry = PieGeometryOf(height);
        double cx = geometry.Cx;
        double cy = geometry.Cy;
        double radius = geometry.Radius;
        double inner = innerRatio > 0 ? radius * innerRatio : 0;
        if (total <= 0)
        {
            layers.Add((GetOrParseDocument(Root("", height, preserveAspectRatio)), Palette[0]));
            return;
        }

        double angle = -Math.PI / 2;
        for (int i = 0; i < values.Count; i++)
        {
            double value = values[i];
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) continue;
            double sweep = value / total * Math.PI * 2;
            string name = i < labels.Count ? labels[i] : (i + 1).ToString(CultureInfo.InvariantCulture);
            string content;
            if (values.Count == 1 || sweep >= Math.PI * 2 - 1e-6)
            {
                content = inner > 0
                    ? "<circle cx=\"" + N(cx) + "\" cy=\"" + N(cy) + "\" r=\"" + N((radius + inner) * 0.5) +
                      "\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"" + N(radius - inner) + "\"/>"
                    : "<circle cx=\"" + N(cx) + "\" cy=\"" + N(cy) + "\" r=\"" + N(radius) +
                      "\" fill=\"currentColor\"/>";
            }
            else if (inner > 0)
            {
                double ox1 = cx + radius * Math.Cos(angle);
                double oy1 = cy + radius * Math.Sin(angle);
                double end = angle + sweep;
                double ox2 = cx + radius * Math.Cos(end);
                double oy2 = cy + radius * Math.Sin(end);
                double ix1 = cx + inner * Math.Cos(end);
                double iy1 = cy + inner * Math.Sin(end);
                double ix2 = cx + inner * Math.Cos(angle);
                double iy2 = cy + inner * Math.Sin(angle);
                int large = sweep > Math.PI ? 1 : 0;
                content = "<path d=\"M " + N(ox1) + " " + N(oy1) +
                          " A " + N(radius) + " " + N(radius) + " 0 " + large + " 1 " + N(ox2) + " " + N(oy2) +
                          " L " + N(ix1) + " " + N(iy1) +
                          " A " + N(inner) + " " + N(inner) + " 0 " + large + " 0 " + N(ix2) + " " + N(iy2) +
                          " Z\" fill=\"currentColor\"/>";
            }
            else
            {
                double x1 = cx + radius * Math.Cos(angle);
                double y1 = cy + radius * Math.Sin(angle);
                double end = angle + sweep;
                double x2 = cx + radius * Math.Cos(end);
                double y2 = cy + radius * Math.Sin(end);
                int large = sweep > Math.PI ? 1 : 0;
                content = "<path d=\"M " + N(cx) + " " + N(cy) + " L " + N(x1) + " " + N(y1) +
                          " A " + N(radius) + " " + N(radius) + " 0 " + large + " 1 " + N(x2) + " " + N(y2) +
                          " Z\" fill=\"currentColor\"/>";
            }
            layers.Add((GetOrParseDocument(Root(content, height, preserveAspectRatio)), CategoryColor(name, i, config)));
            angle += sweep;
        }
    }

    static void BuildRadarSpecs(IReadOnlyList<ChartDataSeries> series, IReadOnlyList<string> labels,
        IReadOnlyDictionary<string, ChartConfig>? config, bool showGrid, float height, string? preserveAspectRatio,
        List<(SvgDocument Doc, string Color)> layers)
    {
        int count = Math.Max(3, labels.Count);
        var geometry = PieGeometryOf(height);
        double cx = geometry.Cx;
        double cy = geometry.Cy;
        double radius = geometry.Radius;

        double max = 0;
        foreach (var item in series)
        {
            if (item.Values is null) continue;
            foreach (double v in item.Values)
                if (!double.IsNaN(v) && !double.IsInfinity(v) && v > max) max = v;
        }
        if (!(max > 1e-9)) max = 1;

        if (showGrid)
        {
            var grid = new StringBuilder("<g fill=\"none\" stroke=\"currentColor\" stroke-opacity=\"0.35\" stroke-width=\"1\">");
            for (int ring = 1; ring <= 4; ring++)
            {
                double r = radius * ring / 4.0;
                grid.Append("<polygon points=\"");
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) grid.Append(' ');
                    double a = -Math.PI / 2 + Math.PI * 2 * i / count;
                    grid.Append(N(cx + r * Math.Cos(a))).Append(',').Append(N(cy + r * Math.Sin(a)));
                }
                grid.Append("\"/>");
            }
            for (int i = 0; i < count; i++)
            {
                double a = -Math.PI / 2 + Math.PI * 2 * i / count;
                grid.Append("<line x1=\"").Append(N(cx)).Append("\" y1=\"").Append(N(cy))
                    .Append("\" x2=\"").Append(N(cx + radius * Math.Cos(a))).Append("\" y2=\"").Append(N(cy + radius * Math.Sin(a))).Append("\"/>");
            }
            grid.Append("</g>");
            layers.Add((GetOrParseDocument(Root(grid.ToString(), height, preserveAspectRatio)), "var(--border)"));
        }

        for (int s = 0; s < series.Count; s++)
        {
            var values = series[s].Values;
            if (values is null || values.Count == 0) continue;
            var poly = new StringBuilder("<polygon points=\"");
            for (int i = 0; i < count; i++)
            {
                if (i > 0) poly.Append(' ');
                double v = i < values.Count ? Math.Max(0, values[i]) : 0;
                double r = radius * (v / max);
                double a = -Math.PI / 2 + Math.PI * 2 * i / count;
                poly.Append(N(cx + r * Math.Cos(a))).Append(',').Append(N(cy + r * Math.Sin(a)));
            }
            poly.Append("\" fill=\"currentColor\" fill-opacity=\"0.25\" stroke=\"currentColor\" stroke-width=\"2\"/>");
            layers.Add((GetOrParseDocument(Root(poly.ToString(), height, preserveAspectRatio)), SeriesColor(series[s], s, config)));
        }
    }

    internal static string Summary(ChartKind kind, IReadOnlyList<LegendEntry> entries)
    {
        string name = kind switch
        {
            ChartKind.Bar => "Bar chart",
            ChartKind.Area => "Area chart",
            ChartKind.Pie => "Pie chart",
            ChartKind.Donut => "Donut chart",
            ChartKind.Radar => "Radar chart",
            _ => "Line chart",
        };
        int count = entries.Count;
        if (count == 0) return name + " with no data.";
        var names = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (i > 0) names.Append(", ");
            names.Append(entries[i].Label);
        }
        string noun = kind is ChartKind.Pie or ChartKind.Donut ? "categories" : "series";
        return name + " with " + count.ToString(CultureInfo.InvariantCulture) + " " + noun + ": " + names + ".";
    }
}

/// <summary>Composable shadcn-style tooltip surface for custom chart layouts.</summary>
public sealed partial class ChartTooltipContent : Component
{
    const string BoxClass = "grid min-w-[8rem] items-start gap-1.5 rounded-lg border border-border/50 bg-background px-2.5 py-1.5 text-xs shadow-xl";

    public string? Label { get; set; }
    public bool HideLabel { get; set; }
    public bool HideIndicator { get; set; }
    public ChartTooltipIndicator Indicator { get; set; } = ChartTooltipIndicator.Dot;
    public IReadOnlyList<(string Name, string Value, string Color)>? Items { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build()
    {
        var box = StaticParts.Style(new Div(), "chart-tooltip-content", BoxClass, Class, Rest);
        if (!HideLabel && !string.IsNullOrEmpty(Label))
            box.Children.Add(new Div { Class = "font-medium text-foreground", Children = { new UIText(Label!) } });
        if (Items is { Count: > 0 })
        {
            var list = new Div { Class = "grid gap-1" };
            foreach (var item in Items)
            {
                var row = new Div { Class = "flex items-center justify-between gap-4" };
                var left = new Div { Class = "flex items-center gap-1.5 text-muted-foreground" };
                if (!HideIndicator) left.Children.Add(ChartParts.Indicator(item.Color, Indicator));
                left.Children.Add(new UIText(item.Name));
                row.Children.Add(left);
                row.Children.Add(new UIText(item.Value) { Class = "font-mono font-medium tabular-nums text-foreground" });
                list.Children.Add(row);
            }
            box.Children.Add(list);
        }
        if (Children is not null) box.Children.AddRange(Children);
        return box;
    }
}

/// <summary>Composable shadcn-style legend content reading shared <see cref="ChartContainer"/> config.</summary>
public sealed partial class ChartLegendContent : Component
{
    public IReadOnlyDictionary<string, ChartConfig>? Config { get; set; }
    public IReadOnlyList<string>? Items { get; set; }
    public string? Class { get; set; }
    public NodeList? Children { get; set; }
    [CaptureUnmatchedAttributes] public AttributeDictionary? Rest { get; set; }

    protected override Node Build() => new ChartLegend
    {
        Config = Config,
        Items = Items,
        Class = Class,
        Children = Children,
        Rest = Rest,
    };
}
