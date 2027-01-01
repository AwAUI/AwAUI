using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Threading.Tasks;
using AwAUI.Controls.Primitives;
using AwAUI.UI;

namespace AwAUI.Controls;

/// <summary>
/// A virtualization panel that creates elements only for the visible rows and their overscan.
/// It reads items by index, without copying the source or enumerating offscreen items.
/// Set <see cref="ItemHeight"/> for fixed-height rows (all calculations are O(1)); set it to <c>null</c> to measure
/// variable-height rows after layout, using <see cref="EstimatedItemHeight"/> until each row has been realized once.
/// Set <see cref="Lanes"/> above 1 to lay the realized items out in a virtualized grid; the item index maps to
/// row <c>index / Lanes</c> and column <c>index % Lanes</c>.
/// </summary>
public sealed partial class ItemsRepeater : Control
{
    VirtualizerHost? _host;
    // 跨滚动帧复用不可变选项与高频字符串，避免每次 Build 重复分配
    double? _optItemSize;
    double _optEstimate;
    int _optOverscan;
    int _optLanes;
    double _optGap;
    bool _optHorizontal;
    bool _optInitialized;
    bool _optPerItemEstimate;
    Func<int, double>? _estimateAt;
    int _cachedCount = -1;
    string _cachedSetSize = "0";
    double _cachedTotalSize = double.NaN;
    bool _cachedTotalHorizontal;
    string? _cachedExtentStyle;
    bool _cachedItemHorizontal;
    bool _cachedItemFixedSize;
    double _cachedItemSize;
    string? _cachedItemPrefix;

    readonly struct CachedRealizedRow
    {
        public readonly int Index;
        public readonly int Lane;
        public readonly double Start;
        public readonly object? Value;
        public readonly Div Node;

        public CachedRealizedRow(int index, int lane, double start, object? value, Div node)
        {
            Index = index;
            Lane = lane;
            Start = start;
            Value = value;
            Node = node;
        }
    }

    List<CachedRealizedRow>? _realizedPrev;
    List<CachedRealizedRow>? _realizedCurr;
    bool _scrollTriggeredBuild;
    IList? _prevSource;
    Func<object?, Node>? _prevItemTemplate;
    Func<object?, object>? _prevItemKey;
    int _prevLanes;
    bool _prevHorizontal;
    double _prevRowGap;
    double _prevColumnGap;
    string? _prevItemPrefix;
    string? _prevSetSize;
    bool _prevRecycleItems;
    readonly VirtualizerSlotPool _slotPool = new();

    /// <summary>Assign a new source or raise collection change notifications on the UI thread to refresh the list.</summary>
    public IList? ItemsSource { get; set; }

    /// <summary>Creates the content of one realized row. Defaults to presenting a node or formatted text.</summary>
    public Func<object?, Node>? ItemTemplate { get; set; }

    /// <summary>Optional unique, stable keys for keeping row identity across collection changes. The default key is the row index.</summary>
    public Func<object?, object>? ItemKey { get; set; }

    /// <summary>
    /// Opt-in element recycling for fixed-size virtualized scrolling when <see cref="ItemKey"/> is not set (#295).
    /// Leaving items return their reconciler slot key to newly entering items so existing elements are updated in place.
    /// With positive overscan a single-lane list may keep one outgoing row mounted until another row enters.
    /// </summary>
    public bool RecycleItems { get; set; }

    /// <summary>
    /// Height of every row in logical pixels, or <c>null</c> to measure each row after layout (variable-height mode).
    /// Fixed-height rows are clipped to these bounds; variable-height rows report their content height back to the list.
    /// Ignored when <see cref="Orientation"/> is <see cref="Orientation.Horizontal"/>.
    /// </summary>
    public double? ItemHeight { get; set; } = 32;

    /// <summary>Height assumed for rows that have not been measured yet in variable-height mode.</summary>
    public double EstimatedItemHeight { get; set; } = 32;

    /// <summary>
    /// Width of every item in logical pixels when <see cref="Orientation"/> is <see cref="Orientation.Horizontal"/>,
    /// or <c>null</c> to measure each item after layout. Ignored in the default vertical mode.
    /// </summary>
    public double? ItemWidth { get; set; } = 32;

    /// <summary>Width assumed for items that have not been measured yet in horizontal variable-width mode.</summary>
    public double EstimatedItemWidth { get; set; } = 32;

    /// <summary>
    /// Optional estimate of one item's main-axis size (height, or width in horizontal mode) used until that item has been
    /// measured in variable-size mode. The closer it is to the real size, the less the scrollbar shifts while unmeasured
    /// items scroll into view. It runs for every unmeasured item whenever the item count changes, so keep it cheap.
    /// Results that are not finite and positive fall back to <see cref="EstimatedItemHeight"/> / <see cref="EstimatedItemWidth"/>.
    /// Ignored when the item size is fixed.
    /// </summary>
    public Func<object?, double>? EstimateItemSize { get; set; }

    /// <summary>
    /// Main axis of the virtualized list. <see cref="Orientation.Vertical"/> scrolls down and stacks items in rows;
    /// <see cref="Orientation.Horizontal"/> scrolls right and stacks items in columns. Horizontal mode uses
    /// <see cref="ItemWidth"/> / <see cref="EstimatedItemWidth"/> and requires a constrained width.
    /// </summary>
    public Orientation Orientation { get; set; } = Primitives.Orientation.Vertical;

    /// <summary>Number of rows mounted just outside each edge of the viewport.</summary>
    public int Overscan { get; set; } = 2;

    /// <summary>
    /// Number of columns. The item at index <c>i</c> is placed in row <c>i / Lanes</c> and column <c>i % Lanes</c>;
    /// a row's height is the tallest realized item in it. Values below 1 are treated as 1.
    /// </summary>
    public int Lanes { get; set; } = 1;

    /// <summary>Vertical gap in logical pixels: between rows in vertical mode, between lanes (rows) in horizontal mode.</summary>
    public double RowGap { get; set; }

    /// <summary>Horizontal gap in logical pixels: between items in horizontal mode, between columns when <see cref="Lanes"/> is above 1 in vertical mode.</summary>
    public double ColumnGap { get; set; }

    /// <summary>Optional controller for scrolling to content outside the currently realized range.</summary>
    public ScrollController? ScrollController { get; set; }

    /// <summary>
    /// When <c>true</c>, emits <c>data-aw-repeater="plain"</c> on the root element so themes such as Fluent omit
    /// their default bordered container frame, focus ring, and per-item padding / divider chrome.
    /// </summary>
    public bool Plain { get; set; }

    /// <summary>Underlying virtualizer tracking item positions and measured sizes.</summary>
    public Virtualizer Virtualizer => Host.Virtualizer;

    VirtualizerHost Host => _host ??= new VirtualizerHost(OnScrollRangeRebuild);

    /// <summary>
    /// Returns the main-axis scroll offset that brings item <paramref name="index"/> into view according to
    /// <paramref name="alignment"/>, using measured sizes where available and estimated sizes elsewhere.
    /// Safe to call before the first frame to seed <see cref="ScrollController"/> synchronously.
    /// </summary>
    public double GetOffsetForIndex(int index, ScrollAlignment alignment = ScrollAlignment.Nearest)
    {
        var host = EnsureVirtualizerConfigured(out _, out _, out _, out _, out _, out _, out _);
        host.SyncViewport();
        return host.Virtualizer.GetOffsetForIndex(index, alignment);
    }

    /// <summary>
    /// Synchronously jumps the scroll offset so item <paramref name="index"/> is aligned per <paramref name="alignment"/>,
    /// without animation. Can be called before the first paint to present the initial frame at the target index.
    /// </summary>
    public void JumpToIndex(int index, ScrollAlignment alignment = ScrollAlignment.Nearest)
    {
        var host = EnsureVirtualizerConfigured(out bool horizontal, out _, out _, out _, out _, out _, out _);
        host.SyncViewport();
        double target = host.Virtualizer.GetOffsetForIndex(index, alignment);
        var controller = host.Controller;
        if (horizontal) controller.JumpTo(target, controller.OffsetY);
        else controller.JumpTo(controller.OffsetX, target);
        var before = host.Virtualizer.GetRange();
        host.SyncViewport();
        var after = host.Virtualizer.GetRange();
        if (IsMounted && (before.StartIndex != after.StartIndex || before.EndIndex != after.EndIndex
            || before.OverscanStartIndex != after.OverscanStartIndex || before.OverscanEndIndex != after.OverscanEndIndex))
            Invalidate();
    }

    /// <summary>
    /// Scrolls to item <paramref name="index"/> according to <paramref name="alignment"/> and optional
    /// <paramref name="animation"/> (defaults to the container's CSS <c>scroll-behavior</c>).
    /// </summary>
    public Task ScrollToIndex(int index, ScrollAlignment alignment = ScrollAlignment.Nearest, ScrollAnimation? animation = null)
    {
        var host = EnsureVirtualizerConfigured(out _, out _, out _, out _, out _, out _, out _);
        host.SyncViewport();
        return VirtualizerScrolling.ScrollToIndex(host.Virtualizer, host.Controller, index, alignment, animation);
    }

    void OnScrollRangeRebuild()
    {
        _scrollTriggeredBuild = true;
        InvalidateFromLayout();
    }

    /// <summary>虚拟化器按索引取估计值；数据源可能已经变短而项数还没同步，越界时用统一的估计值。</summary>
    double EstimateAt(int index)
    {
        if (EstimateItemSize is { } estimate && ItemsSource is { } source && (uint)index < (uint)source.Count)
        {
            double size = estimate(source[index]);
            if (size > 0 && !double.IsInfinity(size)) return size;
        }
        return _optEstimate;
    }

    VirtualizerHost EnsureVirtualizerConfigured(
        out bool horizontal, out bool fixedSize, out double size, out double estimate,
        out double gap, out int lanes, out int count)
    {
        var source = ItemsSource;
        horizontal = Orientation == Orientation.Horizontal;
        double? requestedSize = horizontal ? ItemWidth : ItemHeight;
        fixedSize = requestedSize is double requested && requested > 0 && !double.IsInfinity(requested);
        size = fixedSize ? requestedSize!.Value : 0;
        double estimated = horizontal ? EstimatedItemWidth : EstimatedItemHeight;
        estimate = estimated > 0 && !double.IsInfinity(estimated) ? estimated : 32;
        double mainGap = horizontal ? ColumnGap : RowGap;
        gap = mainGap > 0 && !double.IsInfinity(mainGap) ? mainGap : 0;
        lanes = Math.Max(1, Lanes);
        var host = Host;
        host.Mount(Root);
        host.UseController(ScrollController);
        // 定长、变长与列数都是主轴的项结构：选项未变化时跳过 VirtualizerOptions 分配
        int overscan = Math.Max(0, Overscan);
        double? optItemSize = fixedSize ? size : null;
        bool perItemEstimate = !fixedSize && EstimateItemSize is not null;
        if (!_optInitialized || _optPerItemEstimate != perItemEstimate || _optItemSize != optItemSize || _optEstimate != estimate
            || _optOverscan != overscan || _optLanes != lanes || _optGap != gap || _optHorizontal != horizontal)
        {
            _optInitialized = true;
            _optPerItemEstimate = perItemEstimate;
            _optItemSize = optItemSize;
            _optEstimate = estimate;
            _optOverscan = overscan;
            _optLanes = lanes;
            _optGap = gap;
            _optHorizontal = horizontal;
            host.SetOptions(new VirtualizerOptions
            {
                ItemSize = optItemSize,
                EstimatedItemSize = estimate,
                EstimateSize = perItemEstimate ? _estimateAt ??= EstimateAt : null,
                Overscan = overscan,
                Lanes = lanes,
                Gap = gap,
                Horizontal = horizontal,
            });
        }
        count = source?.Count ?? 0;
        host.Virtualizer.SetCount(count);
        return host;
    }

    protected override Node Build()
    {
        var source = ItemsSource;
        var host = EnsureVirtualizerConfigured(
            out bool horizontal, out bool fixedSize, out double size, out _,
            out _, out int lanes, out int count);
        var items = host.Begin(count, keepRecyclingSlot: RecycleItems && ItemKey is null && fixedSize);

        UseEffect(() =>
        {
            if (source is not INotifyCollectionChanged observable) return null;
            NotifyCollectionChangedEventHandler handler = (_, _) =>
            {
                _scrollTriggeredBuild = false;
                _realizedPrev?.Clear();
                Invalidate();
            };
            observable.CollectionChanged += handler;
            return () => observable.CollectionChanged -= handler;
        }, source);

        double totalSize = host.Virtualizer.TotalSize;
        if (_cachedExtentStyle is null || _cachedTotalHorizontal != horizontal || !_cachedTotalSize.Equals(totalSize))
        {
            _cachedTotalHorizontal = horizontal;
            _cachedTotalSize = totalSize;
            _cachedExtentStyle = horizontal
                ? "position:relative;width:" + Pixels(totalSize) + ";height:100%"
                : "position:relative;height:" + Pixels(totalSize);
        }
        var rows = new Div
        {
            Style = _cachedExtentStyle,
            Children = source is not null && items.Count > 0 ? new NodeList(items.Count) : new NodeList(),
        };
        rows.Attributes["part"] = "extent";
        if (source is not null)
        {
            if (_cachedCount != count)
            {
                _cachedCount = count;
                _cachedSetSize = count.ToString(CultureInfo.InvariantCulture);
            }
            string setSize = _cachedSetSize;
            // 变长项不写固定尺寸：布局后按内容尺寸测量，再把尺寸写回虚拟化器
            if (_cachedItemPrefix is null || _cachedItemHorizontal != horizontal || _cachedItemFixedSize != fixedSize || !_cachedItemSize.Equals(size))
            {
                _cachedItemHorizontal = horizontal;
                _cachedItemFixedSize = fixedSize;
                _cachedItemSize = size;
                _cachedItemPrefix = "position:absolute;box-sizing:border-box;overflow:clip;"
                    + (fixedSize ? (horizontal ? "width:" : "height:") + Pixels(size) + ";" : "")
                    + (horizontal ? "inset-inline-start:" : "top:");
            }
            string itemPrefix = _cachedItemPrefix;
            string? singleLaneSuffix = lanes == 1 ? (horizontal ? ";inset-block:0;" : ";inset-inline:0;") : null;
            var itemKey = ItemKey;
            var itemTemplate = ItemTemplate;
            bool recycle = RecycleItems && itemKey is null && fixedSize;
            if (!recycle && _prevRecycleItems) _slotPool.Reset();
            bool canReuseRows = _scrollTriggeredBuild
                && fixedSize
                && _realizedPrev is { Count: > 0 }
                && ReferenceEquals(_prevSource, source)
                && Equals(_prevItemTemplate, itemTemplate)
                && Equals(_prevItemKey, itemKey)
                && _prevRecycleItems == recycle
                && _prevLanes == lanes
                && _prevHorizontal == horizontal
                && _prevRowGap.Equals(RowGap)
                && _prevColumnGap.Equals(ColumnGap)
                && string.Equals(_prevItemPrefix, itemPrefix, StringComparison.Ordinal)
                && string.Equals(_prevSetSize, setSize, StringComparison.Ordinal);
            _scrollTriggeredBuild = false;

            if (recycle)
            {
                Span<int> visible = items.Count <= 128 ? stackalloc int[items.Count] : new int[items.Count];
                for (int i = 0; i < items.Count; i++) visible[i] = items[i].Index;
                _slotPool.Prepare(visible);
            }

            List<CachedRealizedRow>? prevRows = canReuseRows ? _realizedPrev : null;
            int prevCount = prevRows?.Count ?? 0;
            int prevCursor = 0;
            List<CachedRealizedRow>? currRows = null;
            if (fixedSize)
            {
                currRows = _realizedCurr ??= new List<CachedRealizedRow>(Math.Max(16, items.Count));
                currRows.Clear();
            }
            else
            {
                _realizedPrev?.Clear();
            }

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var value = source[item.Index];
                if (prevRows is not null)
                {
                    while (prevCursor < prevCount && prevRows[prevCursor].Index < item.Index) prevCursor++;
                    if (prevCursor < prevCount)
                    {
                        var cached = prevRows[prevCursor];
                        if (cached.Index == item.Index
                            && cached.Lane == item.Lane
                            && cached.Start.Equals(item.Start)
                            && Equals(cached.Value, value))
                        {
                            rows.Children.Add(cached.Node);
                            currRows!.Add(cached);
                            continue;
                        }
                    }
                }
                Ref<Element>? reference = null;
                // 定高模式无需布局后回读高度：跳过每行 Ref<Element> 分配与跟踪
                if (!fixedSize)
                {
                    reference = new Ref<Element>();
                    host.Track(item.Index, reference);
                }
                string suffix = singleLaneSuffix ?? (";" + (horizontal ? LaneStyleHorizontal(item.Lane, lanes) : LaneStyle(item.Lane, lanes)));
                var row = new Div
                {
                    Ref = reference,
                    Key = itemKey is not null ? itemKey(value) : Node.BoxKey(recycle ? _slotPool.GetSlot(item.Index) : item.Index),
                    Role = Role.ListItem,
                    Style = string.Concat(itemPrefix, Pixels(item.Start), suffix),
                    Children = [itemTemplate is not null ? itemTemplate(value) : Node.From(value)],
                };
                row.Attributes["part"] = "item";
                row.Attributes["aria-posinset"] = (item.Index + 1).ToString(CultureInfo.InvariantCulture);
                row.Attributes["aria-setsize"] = setSize;
                rows.Children.Add(row);
                currRows?.Add(new CachedRealizedRow(item.Index, item.Lane, item.Start, value, row));
            }

            if (fixedSize && currRows is not null)
            {
                var oldPrev = _realizedPrev;
                oldPrev?.Clear();
                _realizedPrev = currRows;
                _realizedCurr = oldPrev;
                _prevSource = source;
                _prevItemTemplate = itemTemplate;
                _prevItemKey = itemKey;
                _prevRecycleItems = recycle;
                _prevLanes = lanes;
                _prevHorizontal = horizontal;
                _prevRowGap = RowGap;
                _prevColumnGap = ColumnGap;
                _prevItemPrefix = itemPrefix;
                _prevSetSize = setSize;
            }
        }
        else
        {
            _scrollTriggeredBuild = false;
            _realizedPrev?.Clear();
        }

        bool hasAuthorStyling = !Class.IsEmpty || !Style.IsEmpty;
        var root = Apply(new Div
        {
            Role = Role.List,
            TabIndex = 0,
            ScrollController = host.Controller,
            Style = horizontal
                ? (hasAuthorStyling ? "overflow-y:hidden;overflow-x:auto;isolation:isolate;" : "overflow-y:hidden;overflow-x:auto;max-width:240px;isolation:isolate;")
                : (hasAuthorStyling ? "overflow-x:hidden;overflow-y:auto;isolation:isolate;" : "overflow-x:hidden;overflow-y:auto;max-height:240px;isolation:isolate;"),
            Children = [rows],
        }, "aw-items-repeater");
        if (Plain && root.Attributes["data-aw-repeater"] is null)
            root.Attributes["data-aw-repeater"] = "plain";
        return root;
    }

    /// <summary>
    /// 水平模式下每条 lane 是一行：单条 lane 撑满高度；多条时按行定位，行间距取 <see cref="RowGap"/>。
    /// 主轴用 <c>inset-inline-start</c>，RTL 下第一项从右边缘开始，与滚动容器的行内起点一致（见 <c>ScrollController</c> 的偏移约定）。
    /// </summary>
    string LaneStyleHorizontal(int lane, int lanes)
    {
        if (lanes == 1) return "inset-block:0;";
        double height = 100.0 / lanes;
        double gap = RowGap > 0 && !double.IsInfinity(RowGap) ? RowGap : 0;
        if (gap == 0)
            return "top:" + Percent(lane * height) + ";height:" + Percent(height) + ";";
        double totalGap = (lanes - 1) * gap;
        return "top:calc(" + Percent(lane * height) + " + " + Pixels(lane * gap / lanes) + ");height:calc("
            + Percent(height) + " - " + Pixels(totalGap / lanes) + ");";
    }

    /// <summary>
    /// 单列时占满整行；多列时按列定位。列间距写成「百分比 ± 固定 px」的组合（先在本侧算出系数），
    /// 避免依赖布局引擎对 calc 乘除法或百分比与 px 混合的支持程度。
    /// </summary>
    string LaneStyle(int lane, int lanes)
    {
        if (lanes == 1) return "inset-inline:0;";
        double width = 100.0 / lanes;
        double gap = ColumnGap > 0 && !double.IsInfinity(ColumnGap) ? ColumnGap : 0;
        if (gap == 0)
            return "inset-inline-start:" + Percent(lane * width) + ";width:" + Percent(width) + ";";
        double totalGap = (lanes - 1) * gap;
        return "inset-inline-start:calc(" + Percent(lane * width) + " + " + Pixels(lane * gap / lanes) + ");width:calc("
            + Percent(width) + " - " + Pixels(totalGap / lanes) + ");";
    }

    static string Percent(double value) =>
        value.ToString("0.#########", CultureInfo.InvariantCulture) + "%";

    protected override void OnMount() => _host?.Mount(Root);

    protected override void OnUnmount()
    {
        _scrollTriggeredBuild = false;
        _realizedPrev?.Clear();
        _realizedCurr?.Clear();
        _prevSource = null;
        _prevItemTemplate = null;
        _prevItemKey = null;
        _prevRecycleItems = false;
        _slotPool.Reset();
        _host?.Unmount();
    }

    static string Pixels(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture) + "px";
}
