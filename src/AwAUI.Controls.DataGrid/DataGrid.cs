using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading;
using AwAUI.Controls.Primitives;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.DataGrid;

/// <summary>
/// A grid of rows and columns with column sorting, row selection, in-place cell editing, and fixed-height vertical
/// virtualization. The grid owns its scroll container, so rows outside the viewport are not instantiated.
/// <para>
/// Set <see cref="ItemsSource"/> to any sequence of row objects and describe the columns either explicitly through
/// <see cref="Columns"/> or automatically through <see cref="AutoGenerateColumns"/>. Column bindings are property
/// paths resolved with reflection; edits write back through the property setter.
/// </para>
/// </summary>
public sealed partial class DataGrid : Control
{
    const double DefaultRowHeight = 32;
    const double DefaultHeaderHeight = 32;
    const double DefaultRowHeaderWidth = 32;

    readonly Virtualizer _virtualizer = new Virtualizer(0);
    readonly ScrollController _scrollController = new ScrollController();
    readonly SelectionModel<int> _selection = new SelectionModel<int>();
    readonly List<int> _indices = new List<int>();
    List<object?> _displayItems = new();
    List<object?>? _sourceSnapshot;
    Type? _sourceItemType;
    readonly Dictionary<DataGridColumn, double> _autoWidths = new();
    readonly List<DataGridColumn> _columns = new List<DataGridColumn>();
    readonly List<DataGridColumn> _autoColumns = new List<DataGridColumn>();
    readonly List<double> _columnWidths = new List<double>();
    readonly List<double> _columnOffsets = new List<double>();

    UIRoot? _root;
    long _revision;
    int _currentRow = -1;
    int _currentColumn = -1;
    int _builtColumnStart = -1;
    int _builtColumnEnd = -1;
    double _builtViewportWidth = -1;
    double _builtViewportHeight = -1;
    VirtualRange _builtRange;
    bool _hasBuilt;

    IEnumerable? _itemsSource;
    IList<DataGridColumn> _columnsSource = new List<DataGridColumn>();
    bool _autoGenerateColumns;
    Func<Type, List<DataGridColumn>>? _autoColumnGenerator;
    double _rowHeight = DefaultRowHeight;
    DataGridLength _columnWidth = DataGridLength.Star(1);
    DataGridGridLines _gridLines;
    DataGridHeadersVisibility _headersVisibility = DataGridHeadersVisibility.Column;
    double _headerHeight = DefaultHeaderHeight;
    double _rowHeaderWidth = DefaultRowHeaderWidth;
    SelectionMode _selectionMode = SelectionMode.Extended;
    bool _canUserSortColumns = true;
    bool _isReadOnly;
    bool _isEnabled = true;
    bool _isVirtualized = true;
    bool _recycleRows;
    int _overscan = 2;
    static long s_nextGridId;
    readonly string _a11yPrefix = "aw-dg-" + Interlocked.Increment(ref s_nextGridId).ToString(CultureInfo.InvariantCulture) + "-r";
    int _cachedActiveRowIndex = -1;
    string? _cachedActiveRowId;
    Func<object?, string?>? _rowAriaLabel;
    readonly VirtualizerSlotPool _rowSlotPool = new();
    readonly Action<PointerEvent> _cellClickHandler;
    readonly List<string> _columnCellStyles = new();
    readonly List<double> _cachedCellStyleOffsets = new();
    readonly List<double> _cachedCellStyleWidths = new();
    readonly List<AttributeMap?[]> _columnCellAttrs = new();
    double _cachedRowStyleWidth = double.NaN;
    double _cachedRowStyleHeight = double.NaN;
    string _rowStyleSuffix = "";
    Div? _cachedHeader;
    readonly List<double> _headerInputs = new(), _builtHeaderInputs = new();
    readonly List<object?> _headerInputRefs = new(), _builtHeaderInputRefs = new();

    protected override string GlobalStyleSheet => """
        :where(.aw-datagrid-row) {
            position: absolute;
            left: 0;
            box-sizing: border-box;
        }
        :where(.aw-datagrid-cell) {
            position: absolute;
            top: 0;
            height: 100%;
            box-sizing: border-box;
            overflow: clip;
        }
        """;

    public DataGrid()
    {
        _scrollController.Scrolled += OnScrolled;
        _cellClickHandler = HandleCellElementClick;
    }

    // ------------------------------------------------------------ 内容

    /// <summary>
    /// Row objects are snapshotted on assignment and on collection notifications. Call
    /// <see cref="Refresh"/> after external edits or in-place changes to a plain enumerable.
    /// Scrolling, selection and changing the sort order do not re-enumerate the source.
    /// </summary>
    public IEnumerable? ItemsSource
    {
        get => _itemsSource;
        set
        {
            if (ReferenceEquals(_itemsSource, value)) return;
            _itemsSource = value;
            Refresh();
        }
    }

    /// <summary>
    /// The columns, in display order. Assign a new list or mutate the current one. With <see cref="AutoGenerateColumns"/>
    /// enabled, generated text columns are added to this list (and removed again when the row type changes).
    /// </summary>
    public IList<DataGridColumn> Columns
    {
        get => _columnsSource;
        set
        {
            if (ReferenceEquals(_columnsSource, value)) return;
            _columnsSource = value ?? new List<DataGridColumn>();
            Invalidate();
        }
    }

    /// <summary>
    /// Generates a text column for every public readable property of the row type using reflection.
    /// Not NativeAOT/trim-compatible; for AOT apps configure explicit columns with <see cref="DataGridTextColumn.Create{TRow, TValue}"/> or <see cref="DataGridTemplateColumn"/>.
    /// </summary>
    public bool AutoGenerateColumns
    {
        get => _autoGenerateColumns;
        [RequiresUnreferencedCode(DataGridTrimMessages.ReflectionBinding)]
        set
        {
            if (_autoGenerateColumns == value) return;
            _autoGenerateColumns = value;
            if (value) _autoColumnGenerator ??= CreateAutoColumns;
            Invalidate();
        }
    }

    [RequiresUnreferencedCode(DataGridTrimMessages.ReflectionBinding)]
    static List<DataGridColumn> CreateAutoColumns(Type itemType)
    {
        var properties = DataGridBinding.GetBindableProperties(itemType);
        var generated = new List<DataGridColumn>(properties.Count);
        foreach (var property in properties)
        {
            var column = new DataGridTextColumn
            {
                Header = property.Name,
                IsAutoGenerated = true,
            };
            column.SetAutoBinding(property.Name, ReflectionBindingAccessor.Create(property.Name));
            generated.Add(column);
        }
        return generated;
    }

    /// <summary>
    /// Copies declarative props without invoking the <see cref="RequiresUnreferencedCodeAttribute"/>-annotated
    /// <see cref="AutoGenerateColumns"/> setter, keeping delegate-only NativeAOT builds trim-warning free.
    /// </summary>
    protected override void AdoptProps(Component other)
    {
        base.AdoptProps(other);
        var o = (DataGrid)other;
        ItemsSource = o.ItemsSource;
        Columns = o.Columns;
        if (_autoGenerateColumns != o._autoGenerateColumns || _autoColumnGenerator != o._autoColumnGenerator)
        {
            _autoGenerateColumns = o._autoGenerateColumns;
            _autoColumnGenerator = o._autoColumnGenerator;
            Invalidate();
        }
        RowHeight = o.RowHeight;
        ColumnWidth = o.ColumnWidth;
        GridLines = o.GridLines;
        HeadersVisibility = o.HeadersVisibility;
        HeaderHeight = o.HeaderHeight;
        RowHeaderWidth = o.RowHeaderWidth;
        SelectionMode = o.SelectionMode;
        CanUserSortColumns = o.CanUserSortColumns;
        IsReadOnly = o.IsReadOnly;
        IsEnabled = o.IsEnabled;
        IsVirtualized = o.IsVirtualized;
        RecycleRows = o.RecycleRows;
        Overscan = o.Overscan;
        RowKey = o.RowKey;
        RowAriaLabel = o.RowAriaLabel;
        IsSelectionControlled = o.IsSelectionControlled;
        if (o._hasRequestedSelectionItem) SelectedItem = o._requestedSelectionItem;
        else if (o._hasRequestedSelectionIndex) SelectedIndex = o._requestedSelectionIndex;
        else if (IsSelectionControlled) SelectedIndex = -1;
        SelectedIndexChanged = o.SelectedIndexChanged;
        SelectionChanged = o.SelectionChanged;
        _fullRebuildPending = true;
    }

    /// <summary>Height of every data row in logical pixels. Rows are clipped to this height.</summary>
    public double RowHeight
    {
        get => _rowHeight;
        set
        {
            if (_rowHeight.Equals(value)) return;
            _rowHeight = value;
            Invalidate();
        }
    }

    /// <summary>
    /// Width applied to columns whose <see cref="DataGridColumn.Width"/> is null. The default is one star, so columns
    /// split the viewport. Use <see cref="DataGridLength.Auto"/> or pixels per column for other layouts.
    /// </summary>
    public DataGridLength ColumnWidth
    {
        get => _columnWidth;
        set
        {
            if (_columnWidth.Equals(value)) return;
            _columnWidth = value;
            Invalidate();
        }
    }

    /// <summary>Which separator lines are drawn between rows and columns.</summary>
    public DataGridGridLines GridLines
    {
        get => _gridLines;
        set
        {
            if (_gridLines == value) return;
            _gridLines = value;
            Invalidate();
        }
    }

    /// <summary>Which headers are displayed.</summary>
    public DataGridHeadersVisibility HeadersVisibility
    {
        get => _headersVisibility;
        set
        {
            if (_headersVisibility == value) return;
            _headersVisibility = value;
            Invalidate();
        }
    }

    /// <summary>Height of the sticky column-header row in logical pixels.</summary>
    public double HeaderHeight
    {
        get => _headerHeight;
        set
        {
            if (_headerHeight.Equals(value)) return;
            _headerHeight = value;
            Invalidate();
        }
    }

    /// <summary>Width of the optional row-header column in logical pixels.</summary>
    public double RowHeaderWidth
    {
        get => _rowHeaderWidth;
        set
        {
            if (_rowHeaderWidth.Equals(value)) return;
            _rowHeaderWidth = value;
            Invalidate();
        }
    }

    /// <summary>How rows react to pointer and keyboard selection gestures.</summary>
    public SelectionMode SelectionMode
    {
        get => _selectionMode;
        set
        {
            if (_selectionMode == value) return;
            _selectionMode = value;
            Invalidate();
        }
    }

    /// <summary>Whether clicking a column header cycles its sort direction.</summary>
    public bool CanUserSortColumns
    {
        get => _canUserSortColumns;
        set
        {
            if (_canUserSortColumns == value) return;
            _canUserSortColumns = value;
            Invalidate();
        }
    }

    /// <summary>Prevents every column from entering edit mode.</summary>
    public bool IsReadOnly
    {
        get => _isReadOnly;
        set
        {
            if (_isReadOnly == value) return;
            _isReadOnly = value;
            Invalidate();
        }
    }

    /// <summary>Whether the grid accepts focus and input.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            Invalidate();
        }
    }

    /// <summary>Mounts only the rows in and near the viewport. Off mounts every row (useful for small grids).</summary>
    public bool IsVirtualized
    {
        get => _isVirtualized;
        set
        {
            if (_isVirtualized == value) return;
            _isVirtualized = value;
            Invalidate();
        }
    }

    /// <summary>Number of rows mounted just outside each edge of the viewport.</summary>
    public int Overscan
    {
        get => _overscan;
        set
        {
            if (_overscan == value) return;
            _overscan = value;
            Invalidate();
        }
    }

    /// <summary>
    /// Optional selector producing the accessible name (<c>aria-label</c>) for each data row.
    /// When null, assistive technologies derive the row's accessible name from its visible cell text.
    /// </summary>
    public Func<object?, string?>? RowAriaLabel
    {
        get => _rowAriaLabel;
        set
        {
            if (ReferenceEquals(_rowAriaLabel, value)) return;
            _rowAriaLabel = value;
            Invalidate();
        }
    }

    /// <summary>The number of displayed rows after sorting.</summary>
    public int RowCount => _displayItems.Count;

    /// <summary>The current row index (the cell that receives keyboard input), or -1.</summary>
    public int CurrentRowIndex => _currentRow;

    /// <summary>The current column index, or -1 when there are no columns.</summary>
    public int CurrentColumnIndex => _currentColumn;

    /// <summary>The columns currently displayed, including auto-generated columns.</summary>
    public IReadOnlyList<DataGridColumn> ActiveColumns => _columns;

    /// <summary>The width assigned to each active column by the most recent build, in logical pixels.</summary>
    public IReadOnlyList<double> ColumnActualWidths => _columnWidths;

    /// <summary>Requests a rebuild after mutating a property or a non-observable source in place.</summary>
    public void Refresh()
    {
        _sourceSnapshot = null;
        _orderDirty = true;
        Invalidate();
    }

    // ------------------------------------------------------------ 构建

    protected override Node Build()
    {
        AttachRoot();
        UseObservableSource();

        var source = _sourceSnapshot ??= ReadSource();
        GenerateAutoColumns(_sourceItemType);
        EnsureColumns();
        EnsureDisplayOrder(source);
        _selection.SingleSelect = SelectionMode == SelectionMode.Single;

        if (RowCount > 0)
        {
            if (_currentRow < 0 || _currentRow >= RowCount) _currentRow = _selection.SelectedIndex >= 0 ? _selection.SelectedIndex : 0;
            if (_columns.Count > 0 && (_currentColumn < 0 || _currentColumn >= _columns.Count)) _currentColumn = 0;
            if (_columns.Count == 0) _currentColumn = -1;
        }
        else
        {
            _currentRow = -1;
            _currentColumn = _columns.Count > 0 ? 0 : -1;
        }

        ApplySelectionProps();

        double rowHeight = RowHeight > 0 && !double.IsInfinity(RowHeight) ? RowHeight : DefaultRowHeight;
        double headerHeight = ShowsColumnHeaders ? Math.Max(0, HeaderHeight) : 0;
        double rowHeaderWidth = ShowsRowHeaders ? Math.Max(0, RowHeaderWidth) : 0;
        double viewportWidth = _scrollController.ViewportSize.Width;
        double available = viewportWidth > 0 ? Math.Max(0, viewportWidth - rowHeaderWidth) : 0;

        var lengths = new List<DataGridLength>(_columns.Count);
        var autos = new List<double>(_columns.Count);
        foreach (var column in _columns)
        {
            lengths.Add(column.Width ?? ColumnWidth);
            autos.Add(column.Width is { IsAuto: true } || (column.Width is null && ColumnWidth.IsAuto)
                ? EstimateAutoWidth(column)
                : 0);
        }
        var widths = DataGridColumnWidths.Allocate(lengths, autos, available);
        for (int i = 0; i < widths.Length; i++)
        {
            var column = _columns[i];
            double width = widths[i];
            if (width < column.MinWidth) width = column.MinWidth;
            if (width > column.MaxWidth) width = column.MaxWidth;
            if (double.IsNaN(width) || double.IsInfinity(width) || width < 0) width = column.MinWidth;
            widths[i] = width;
        }

        _columnWidths.Clear();
        _columnOffsets.Clear();
        double x = rowHeaderWidth;
        for (int i = 0; i < widths.Length; i++)
        {
            _columnWidths.Add(widths[i]);
            _columnOffsets.Add(x);
            _columns[i].ActualWidth = widths[i];
            x += widths[i];
        }
        double totalWidth = x;
        EnsureCellStyleCache();
        EnsureRowStyleSuffix(totalWidth, rowHeight);

        ComputeVisibleColumns(viewportWidth, ref _builtColumnStart, ref _builtColumnEnd);

        // 行与单元格组件除 Props 之外还读取网格级状态（列宽、可见列、列的显示模板读取的数据项……）。
        // 只有确定这些都没变时才沿用上一次的 Revision，让 Props 未变的行跳过重建：
        // 本次重建只由纵向可见范围变化（滚动）或行级交互状态变化（选择/当前单元格/编辑草稿）引起，
        // 且行读取的网格级状态逐项相同。其余任何原因（属性、数据源与列变化、Refresh、响应式状态、父组件）
        // 都递增 Revision，所有可见行照旧重建。
        bool rowInputsChanged = RowInputsChanged(rowHeight, totalWidth, rowHeaderWidth);
        if (_fullRebuildPending || (!_viewportRebuildPending && !_rowStateRebuildPending) || rowInputsChanged) _revision++;
        _fullRebuildPending = _viewportRebuildPending = _rowStateRebuildPending = false;

        double contentHeight = headerHeight + RowCount * rowHeight;
        IReadOnlyList<VirtualItem> rows;
        if (IsVirtualized)
        {
            ConfigureVirtualizer(RowCount, rowHeight, headerHeight);
            SyncVirtualizer();
            _builtRange = _virtualizer.GetRange();
            rows = _virtualizer.GetVirtualItems();
        }
        else
        {
            _builtRange = default;
            rows = Array.Empty<VirtualItem>();
        }

        var extent = new Div
        {
            Style = "position:relative;width:" + Pixels(totalWidth) + ";height:" + Pixels(contentHeight) + ";",
        };
        extent.Attributes["part"] = "extent";

        if (ShowsColumnHeaders)
        {
            bool headerChanged = HeaderInputsChanged(headerHeight, totalWidth, rowHeaderWidth);
            if (_cachedHeader is null || headerChanged)
                _cachedHeader = BuildHeader(headerHeight, totalWidth, rowHeaderWidth);
            extent.Children.Add(_cachedHeader);
        }
        else
        {
            _cachedHeader = null;
        }

        bool currentRowRealized = false;
        if (IsVirtualized)
        {
            if (_recycleRows)
            {
                Span<int> visible = rows.Count <= 128 ? stackalloc int[rows.Count] : new int[rows.Count];
                int visibleCount = 0;
                for (int i = 0; i < rows.Count; i++)
                {
                    int idx = rows[i].Index;
                    if (idx >= 0 && idx < RowCount) visible[visibleCount++] = idx;
                }
                _rowSlotPool.Prepare(
                    visible.Slice(0, visibleCount),
                    pinnedIndex1: _isEditing ? _editRow : -1,
                    pinnedIndex2: FindPinnedInteractionRowIndex());
            }
            foreach (var item in rows)
            {
                if (item.Index < 0 || item.Index >= RowCount) continue;
                if (item.Index == _currentRow) currentRowRealized = true;
                extent.Children.Add(BuildRowComponent(item.Index, item.Start));
            }
        }
        else
        {
            currentRowRealized = _currentRow >= 0 && _currentRow < RowCount;
            for (int i = 0; i < RowCount; i++)
                extent.Children.Add(BuildRowComponent(i, headerHeight + i * rowHeight));
        }

        var grid = new Div
        {
            Role = Role.Grid,
            TabIndex = IsEnabled ? 0 : null,
            Style = "position:relative;overflow:auto;isolation:isolate;",
            ScrollController = _scrollController,
            OnKeyDown = HandleKeyDown,
        };
        grid.Children.Add(extent);
        grid.Attributes["aria-rowcount"] = (RowCount + (ShowsColumnHeaders ? 1 : 0)).ToString(CultureInfo.InvariantCulture);
        grid.Attributes["aria-colcount"] = _columns.Count.ToString(CultureInfo.InvariantCulture);
        grid.Attributes["aria-multiselectable"] = SelectionMode == SelectionMode.Single ? null : "true";
        grid.Attributes["aria-readonly"] = IsReadOnly ? "true" : null;
        grid.Attributes["aria-disabled"] = IsEnabled ? null : "true";
        grid.Attributes["aria-activedescendant"] = currentRowRealized ? RowElementId(_currentRow) : null;
        grid.Attributes["data-gridlines"] = GridLines == DataGridGridLines.None ? null : GridLines.ToString().ToLowerInvariant();
        grid.Attributes["data-headers"] = HeadersVisibility.ToString().ToLowerInvariant();

        _builtViewportWidth = viewportWidth;
        _builtViewportHeight = _scrollController.ViewportSize.Height;
        _hasBuilt = true;

        string className = "aw-datagrid";
        if ((GridLines & DataGridGridLines.Horizontal) != 0) className += " aw-datagrid-gridlines-horizontal";
        if ((GridLines & DataGridGridLines.Vertical) != 0) className += " aw-datagrid-gridlines-vertical";
        return Apply(grid, className);
    }

    // ---------------- 重建原因 ----------------

    bool _fullRebuildPending = true, _viewportRebuildPending, _rowStateRebuildPending;
    readonly List<double> _rowInputs = new(), _builtRowInputs = new();
    readonly List<object?> _rowInputRefs = new(), _builtRowInputRefs = new();

    /// <summary>请求完整重建（所有可见行随之重建）。网格级失效都经过这里。</summary>
    new void Invalidate()
    {
        _fullRebuildPending = true;
        base.Invalidate();
    }

    /// <summary>只因行级交互状态（选择、当前行列、编辑状态）变化而重建：仅状态变化的行更新，其余行跳过。</summary>
    void InvalidateRowState()
    {
        _rowStateRebuildPending = true;
        base.Invalidate();
    }

    /// <summary>只因纵向可见范围变化而重建：已实现的行 Props 不变时跳过它们的重建。</summary>
    void InvalidateViewport(bool fromLayout)
    {
        _viewportRebuildPending = true;
        if (fromLayout) InvalidateFromLayout();
        else base.Invalidate();
    }

    /// <summary>行组件构建时读取的网格级状态与上次构建相比是否变化（逐项精确比较）。</summary>
    bool RowInputsChanged(double rowHeight, double totalWidth, double rowHeaderWidth)
    {
        _rowInputs.Clear();
        _rowInputRefs.Clear();
        _rowInputs.Add(rowHeight);
        _rowInputs.Add(totalWidth);
        _rowInputs.Add(rowHeaderWidth);
        _rowInputs.Add(ShowsRowHeaders ? 1 : 0);
        _rowInputs.Add(_builtColumnStart);
        _rowInputs.Add(_builtColumnEnd);
        _rowInputs.Add(IsReadOnly ? 1 : 0);
        _rowInputs.Add(IsEnabled ? 1 : 0);
        foreach (var w in _columnWidths) _rowInputs.Add(w);
        foreach (var o in _columnOffsets) _rowInputs.Add(o);
        foreach (var c in _columns) _rowInputRefs.Add(c);
        _rowInputRefs.Add(_rowAriaLabel);
        bool changed = !Same(_rowInputs, _builtRowInputs) || !SameRefs(_rowInputRefs, _builtRowInputRefs);
        _builtRowInputs.Clear();
        _builtRowInputs.AddRange(_rowInputs);
        _builtRowInputRefs.Clear();
        _builtRowInputRefs.AddRange(_rowInputRefs);
        return changed;

        static bool Same(List<double> a, List<double> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!a[i].Equals(b[i])) return false;
            return true;
        }
    }

    bool ShowsColumnHeaders => HeadersVisibility == DataGridHeadersVisibility.Column || HeadersVisibility == DataGridHeadersVisibility.All;

    bool ShowsRowHeaders => HeadersVisibility == DataGridHeadersVisibility.Row || HeadersVisibility == DataGridHeadersVisibility.All;

    /// <summary>
    /// Opt-in row recycling for virtualized scrolling (#295). When enabled, rows leaving the viewport hand their
    /// reconciler slot key to newly entering rows so live <see cref="DataGridRow"/>, <see cref="DataGridCell"/>,
    /// and DOM elements are reused in place instead of allocated per scroll step. The row currently being edited
    /// or holding focus keeps its slot pinned.
    /// </summary>
    public bool RecycleRows
    {
        get => _recycleRows;
        set
        {
            if (_recycleRows == value) return;
            _recycleRows = value;
            if (!value) _rowSlotPool.Reset();
            Invalidate();
        }
    }

    int FindPinnedInteractionRowIndex()
    {
        var focused = _root?.FocusManager.FocusedElement;
        if (focused is not null)
        {
            int idx = FindRowIndexFromElement(focused);
            if (idx >= 0) return idx;
        }
        return -1;
    }

    int FindRowIndexFromElement(Element start)
    {
        var rootEl = _scrollController.Element;
        if (rootEl is null || !rootEl.IsInclusiveAncestorOf(start)) return -1;
        for (Element? cur = start; cur is not null && !ReferenceEquals(cur, rootEl); cur = cur.Parent)
        {
            if (cur.GetAttribute("part") == "row"
                && int.TryParse(cur.GetAttribute("aria-rowindex"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ariaRow)
                && ariaRow >= 2)
            {
                return ariaRow - 2;
            }
        }
        return -1;
    }

    bool HeaderInputsChanged(double headerHeight, double totalWidth, double rowHeaderWidth)
    {
        _headerInputs.Clear();
        _headerInputRefs.Clear();
        _headerInputs.Add(headerHeight);
        _headerInputs.Add(totalWidth);
        _headerInputs.Add(rowHeaderWidth);
        _headerInputs.Add(ShowsRowHeaders ? 1 : 0);
        _headerInputs.Add(CanUserSortColumns ? 1 : 0);
        _headerInputs.Add(IsEnabled ? 1 : 0);
        _headerInputs.Add(_builtColumnStart);
        _headerInputs.Add(_builtColumnEnd);
        for (int i = Math.Max(0, _builtColumnStart); i <= _builtColumnEnd && i < _columns.Count; i++)
        {
            var col = _columns[i];
            _headerInputRefs.Add(col);
            _headerInputRefs.Add(col.Header);
            _headerInputs.Add((int)col.SortDirection);
            _headerInputs.Add(col.CanUserSort ? 1 : 0);
            _headerInputs.Add(_columnOffsets[i]);
            _headerInputs.Add(_columnWidths[i]);
        }
        bool changed = _headerInputs.Count != _builtHeaderInputs.Count || !SameRefs(_headerInputRefs, _builtHeaderInputRefs);
        if (!changed)
        {
            for (int i = 0; i < _headerInputs.Count; i++)
            {
                if (!_headerInputs[i].Equals(_builtHeaderInputs[i]))
                {
                    changed = true;
                    break;
                }
            }
        }
        _builtHeaderInputs.Clear();
        _builtHeaderInputs.AddRange(_headerInputs);
        _builtHeaderInputRefs.Clear();
        _builtHeaderInputRefs.AddRange(_headerInputRefs);
        return changed;
    }

    internal bool IsRowSelected(int index) => _selection.IsSelected(index);

    /// <summary>Builds the realized row component created inside the grid build.</summary>
    internal DataGridRow BuildRowComponent(int index, double top)
    {
        bool isCurrentRow = index == _currentRow;
        bool isEditRow = _isEditing && index == _editRow;
        return new DataGridRow
        {
            Grid = this,
            RowIndex = index,
            Item = index >= 0 && index < _displayItems.Count ? _displayItems[index] : null,
            Top = top,
            IsSelected = _selection.IsSelected(index),
            IsCurrentRow = isCurrentRow,
            CurrentColumn = isCurrentRow ? _currentColumn : -1,
            EditColumn = isEditRow ? _editColumn : -1,
            IsEditInvalid = isEditRow && _editInvalid,
            EditRevision = isEditRow ? _editRevision : 0,
            Revision = _revision,
            Key = _recycleRows && IsVirtualized ? Node.BoxKey(_rowSlotPool.GetSlot(index)) : Node.BoxKey(index),
        };
    }

    /// <summary>Builds the row element; called from <see cref="DataGridRow.Build"/>.</summary>
    internal Node BuildRowNode(DataGridRow row)
    {
        bool selected = row.IsSelected;
        var rowAttrs = new AttributeMap(4)
        {
            ["part"] = "row",
            ["aria-rowindex"] = (row.RowIndex + 2).ToString(CultureInfo.InvariantCulture),
            ["aria-selected"] = selected ? "true" : "false",
            ["data-selected"] = selected ? "true" : "false",
        };
        var div = new Div
        {
            Key = _recycleRows && IsVirtualized ? null : Node.BoxKey(row.RowIndex),
            Id = row.IsCurrentRow ? RowElementId(row.RowIndex) : null,
            Class = "aw-datagrid-row",
            Style = string.Concat("top:", Pixels(row.Top), _rowStyleSuffix),
            Role = Role.Row,
            AriaLabel = _rowAriaLabel?.Invoke(row.Item),
            Attributes = rowAttrs,
        };

        if (ShowsRowHeaders)
            div.Children.Add(BuildRowHeader(row.RowIndex, RowHeaderWidth));

        for (int column = Math.Max(0, _builtColumnStart); column <= _builtColumnEnd && column < _columns.Count; column++)
        {
            bool isCurrent = row.IsCurrentRow && column == row.CurrentColumn;
            bool isEditing = column == row.EditColumn;
            bool isInvalid = isEditing && row.IsEditInvalid;

            var cellDiv = new Div
            {
                Key = Node.BoxKey(column),
                Class = "aw-datagrid-cell",
                Style = _columnCellStyles[column],
                Role = Role.Cell,
                Attributes = GetCellAttributes(column, selected, isCurrent, isEditing, isInvalid),
                Children =
                {
                    new DataGridCell
                    {
                        Grid = this,
                        RowIndex = row.RowIndex,
                        ColumnIndex = column,
                        Column = _columns[column],
                        Item = row.Item,
                        Left = _columnOffsets[column],
                        Width = _columnWidths[column],
                        IsInvalid = isInvalid,
                        IsEditing = isEditing,
                        EditRevision = isEditing ? row.EditRevision : 0,
                        Revision = row.Revision,
                    },
                },
                OnClick = _cellClickHandler,
            };
            div.Children.Add(cellDiv);
        }
        return div;
    }

    string RowElementId(int rowIndex)
    {
        if (_cachedActiveRowIndex == rowIndex && _cachedActiveRowId is not null)
            return _cachedActiveRowId;
        _cachedActiveRowIndex = rowIndex;
        return _cachedActiveRowId = _a11yPrefix + rowIndex.ToString(CultureInfo.InvariantCulture);
    }

    void EnsureRowStyleSuffix(double totalWidth, double rowHeight)
    {
        if (_cachedRowStyleWidth.Equals(totalWidth) && _cachedRowStyleHeight.Equals(rowHeight)) return;
        _cachedRowStyleWidth = totalWidth;
        _cachedRowStyleHeight = rowHeight;
        _rowStyleSuffix = ";width:" + Pixels(totalWidth) + ";height:" + Pixels(rowHeight) + ";";
    }

    void EnsureCellStyleCache()
    {
        int count = _columns.Count;
        bool same = _columnCellStyles.Count == count;
        if (same)
        {
            for (int i = 0; i < count; i++)
            {
                if (!_cachedCellStyleOffsets[i].Equals(_columnOffsets[i]) || !_cachedCellStyleWidths[i].Equals(_columnWidths[i]))
                {
                    same = false;
                    break;
                }
            }
        }
        if (same) return;

        _columnCellStyles.Clear();
        _cachedCellStyleOffsets.Clear();
        _cachedCellStyleWidths.Clear();
        for (int i = 0; i < count; i++)
        {
            double left = _columnOffsets[i];
            double width = _columnWidths[i];
            _cachedCellStyleOffsets.Add(left);
            _cachedCellStyleWidths.Add(width);
            _columnCellStyles.Add("left:" + Pixels(left) + ";width:" + Pixels(width) + ";");
        }
    }

    AttributeMap GetCellAttributes(int columnIndex, bool isSelected, bool isCurrent, bool isEditing, bool isInvalid)
    {
        while (_columnCellAttrs.Count <= columnIndex)
            _columnCellAttrs.Add(new AttributeMap?[16]);
        int mask = (isSelected ? 1 : 0) | (isCurrent ? 2 : 0) | (isEditing ? 4 : 0) | (isInvalid ? 8 : 0);
        var slot = _columnCellAttrs[columnIndex];
        if (slot[mask] is { } cached) return cached;

        int capacity = 5 + (isCurrent ? 1 : 0) + (isEditing ? 1 : 0) + (isInvalid ? 2 : 0);
        var map = new AttributeMap(capacity)
        {
            ["part"] = "cell",
            ["role"] = "gridcell",
            ["aria-colindex"] = (columnIndex + 1).ToString(CultureInfo.InvariantCulture),
            ["aria-selected"] = isSelected ? "true" : "false",
            ["data-selected"] = isSelected ? "true" : "false",
        };
        if (isCurrent) map["data-current"] = "true";
        if (isEditing) map["data-editing"] = "true";
        if (isInvalid)
        {
            map["data-invalid"] = "true";
            map["aria-invalid"] = "true";
        }
        return slot[mask] = map;
    }

    void HandleCellElementClick(PointerEvent e)
    {
        var cellEl = e.CurrentTarget;
        if (cellEl is null) return;
        if (!int.TryParse(cellEl.GetAttribute("aria-colindex"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ariaCol) || ariaCol < 1)
            return;
        int rowIndex = FindRowIndexFromElement(cellEl);
        if (rowIndex < 0) return;
        HandleCellClick(rowIndex, ariaCol - 1, e);
    }

    /// <summary>Builds a cell's inner content; called from <see cref="DataGridCell.Build"/>.</summary>
    internal Node BuildCellContent(DataGridCell cell)
    {
        var column = cell.Column;
        return column is null
            ? new UIText("")
            : cell.IsEditing
                ? column.BuildEditor(cell) ?? column.BuildDisplay(cell)
                : column.BuildDisplay(cell);
    }

    Div BuildHeader(double headerHeight, double totalWidth, double rowHeaderWidth)
    {
        var header = new Div
        {
            Class = "aw-datagrid-header",
            Style = "position:sticky;top:0;left:0;width:" + Pixels(totalWidth) + ";height:" + Pixels(headerHeight)
                + ";box-sizing:border-box;z-index:1;",
        };
        header.Role = Role.Row;
        header.Attributes["part"] = "header";
        header.Attributes["aria-rowindex"] = "1";

        if (ShowsRowHeaders)
        {
            var corner = new Div { Class = "aw-datagrid-corner", Style = CellStyle(0, rowHeaderWidth) };
            corner.Attributes["part"] = "cell";
            corner.Attributes["role"] = "columnheader";
            header.Children.Add(corner);
        }

        for (int i = Math.Max(0, _builtColumnStart); i <= _builtColumnEnd && i < _columns.Count; i++)
            header.Children.Add(BuildHeaderCell(i, headerHeight));
        return header;
    }

    Div BuildHeaderCell(int index, double headerHeight)
    {
        var column = _columns[index];
        var children = new NodeList { column.BuildHeaderContent() };
        if (column.SortDirection == DataGridSortDirection.Ascending)
            children.Add(new Span { Class = "aw-datagrid-sort-indicator", Children = { "▲" } });
        else if (column.SortDirection == DataGridSortDirection.Descending)
            children.Add(new Span { Class = "aw-datagrid-sort-indicator", Children = { "▼" } });

        var cell = new Div
        {
            // A component header belongs to its column, even when the column moves.
            Key = column,
            Class = "aw-datagrid-column-header",
            Style = "position:absolute;top:0;left:" + Pixels(_columnOffsets[index]) + ";width:" + Pixels(_columnWidths[index])
                + ";height:" + Pixels(headerHeight) + ";box-sizing:border-box;overflow:clip;",
            Children = children,
            AriaLabel = column.GetHeaderText(),
        };
        cell.Attributes["part"] = "cell";
        cell.Attributes["role"] = "columnheader";
        cell.Attributes["aria-colindex"] = (index + 1).ToString(CultureInfo.InvariantCulture);
        cell.Attributes["data-sortable"] = CanUserSortColumns && column.CanUserSort && IsEnabled ? "true" : "false";
        cell.Attributes["data-sorted"] = column.SortDirection == DataGridSortDirection.Ascending ? "ascending"
            : column.SortDirection == DataGridSortDirection.Descending ? "descending" : null;
        if (CanUserSortColumns && column.CanUserSort && IsEnabled)
            cell.OnClick = e =>
            {
                e.PreventDefault();
                SortByColumn(index);
            };
        return cell;
    }

    static string CellStyle(double left, double width) =>
        "position:absolute;top:0;left:" + Pixels(left) + ";width:" + Pixels(width) + ";height:100%;box-sizing:border-box;overflow:clip;";

    Div BuildRowHeader(int rowIndex, double width)
    {
        var cell = new Div
        {
            Class = "aw-datagrid-row-header",
            Style = CellStyle(0, width),
            Children = { new UIText((rowIndex + 1).ToString(CultureInfo.InvariantCulture)) },
        };
        cell.Attributes["part"] = "cell";
        cell.Attributes["role"] = "rowheader";
        return cell;
    }

    double TotalWidth
    {
        get
        {
            double total = ShowsRowHeaders ? Math.Max(0, RowHeaderWidth) : 0;
            foreach (var width in _columnWidths) total += width;
            return total;
        }
    }

    // ------------------------------------------------------------ 数据与布局

    List<object?> ReadSource()
    {
        _sourceItemType = null;
        var items = new List<object?>(ItemsSource is ICollection collection ? collection.Count : 0);
        if (ItemsSource is IEnumerable source)
        {
            foreach (var item in source)
            {
                items.Add(item);
                _sourceItemType ??= item?.GetType();
            }
        }
        return items;
    }

    void UseObservableSource()
    {
        UseEffect(() =>
        {
            if (ItemsSource is not INotifyCollectionChanged observable) return null;
            NotifyCollectionChangedEventHandler handler = (_, _) => Refresh();
            observable.CollectionChanged += handler;
            return () => observable.CollectionChanged -= handler;
        }, ItemsSource);
    }

    void GenerateAutoColumns(Type? itemType)
    {
        if (!AutoGenerateColumns || itemType is null || _autoColumnGenerator is null)
        {
            RemoveAutoColumns();
            return;
        }

        // 父组件每次重建可能传入新的 Columns 列表：清掉已不在活动列表中的自动列，再按需补齐。
        for (int i = _autoColumns.Count - 1; i >= 0; i--)
            if (!Columns.Contains(_autoColumns[i])) _autoColumns.RemoveAt(i);
        if (_autoColumnType != itemType)
        {
            RemoveAutoColumns();
            _autoColumnType = itemType;
        }
        foreach (var column in _autoColumnGenerator(itemType))
        {
            if (column.Binding is not null && HasColumn(column.Binding)) continue;
            _autoColumns.Add(column);
            Columns.Add(column);
        }
    }

    Type? _autoColumnType;

    void RemoveAutoColumns()
    {
        for (int i = _autoColumns.Count - 1; i >= 0; i--) Columns.Remove(_autoColumns[i]);
        _autoColumns.Clear();
        _autoColumnType = null;
    }

    bool HasColumn(string binding)
    {
        foreach (var column in _autoColumns)
            if (string.Equals(column.Binding, binding, StringComparison.Ordinal) && Columns.Contains(column)) return true;
        foreach (var column in Columns)
            if (!column.IsAutoGenerated && string.Equals(column.Binding, binding, StringComparison.Ordinal)) return true;
        return false;
    }

    static bool SameRefs(List<object?> a, List<object?> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    void UpdateDisplayItems(List<object?> display)
    {
        // The selection model validates indices against this live list. Grow it before
        // restoring a row that moved beyond the previous end of the collection.
        if (_indices.Count > display.Count) _indices.RemoveRange(display.Count, _indices.Count - display.Count);
        for (int i = _indices.Count; i < display.Count; i++) _indices.Add(i);
        if (_selection.Source is null) _selection.Source = _indices;

        if (!ReferenceEquals(_displayItems, display) && !SameRefs(_displayItems, display))
            RemapSelectionAfterReorder(_displayItems, display);
        _displayItems = display;
        ResetItemLookup();
        _autoWidths.Clear();
        _fullRebuildPending = true;
    }

    double EstimateAutoWidth(DataGridColumn column)
    {
        if (_autoWidths.TryGetValue(column, out double cached)) return cached;
        int longest = column.GetHeaderText().Length;
        int limit = Math.Min(_displayItems.Count, 2_000);
        for (int i = 0; i < limit; i++)
        {
            int length = column.GetCellText(_displayItems[i]).Length;
            if (length > longest) longest = length;
        }
        double width = longest * 7.5 + 20;
        if (width < 40) width = 40;
        if (width > 400) width = 400;
        return _autoWidths[column] = width;
    }

    void EnsureColumns()
    {
        foreach (var old in _columns)
            if (!Columns.Contains(old))
            {
                old.Owner = null;
                _autoWidths.Remove(old);
            }
        _columns.Clear();
        foreach (var column in Columns)
        {
            column.Owner = this;
            _columns.Add(column);
        }
    }

    /// <summary>A column width or sort direction changed: rebuild so layout and rows pick it up.</summary>
    internal void OnColumnLayoutChanged() => Invalidate();

    internal void OnColumnContentChanged(DataGridColumn column)
    {
        _autoWidths.Remove(column);
        Invalidate();
    }

    void ConfigureVirtualizer(int count, double rowHeight, double headerHeight)
    {
        _virtualizer.SetOptions(new VirtualizerOptions
        {
            ItemSize = rowHeight,
            Overscan = Math.Max(0, Overscan),
            ScrollMargin = headerHeight,
            ScrollPaddingStart = headerHeight,
            MaxRenderedItems = 10_000,
        });
        _virtualizer.SetCount(count);
    }

    void SyncVirtualizer()
    {
        _virtualizer.ScrollOffset = Math.Max(0, _scrollController.OffsetY);
        _virtualizer.ViewportSize = Math.Max(0, _scrollController.ViewportSize.Height);
    }

    void ComputeVisibleColumns(double viewportWidth, ref int start, ref int end)
    {
        start = 0;
        end = _columns.Count - 1;
        if (_columns.Count == 0) return;
        if (viewportWidth <= 0)
        {
            return;
        }
        double offset = Math.Max(0, _scrollController.OffsetX);
        double right = offset + viewportWidth;
        int first = -1;
        int last = -1;
        for (int i = 0; i < _columns.Count; i++)
        {
            double left = _columnOffsets[i];
            double cellRight = left + _columnWidths[i];
            if (cellRight <= offset || left >= right) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0)
        {
            // 内容比视口窄或刚过末尾：至少渲染一列，避免空行。
            first = last = offset > 0 ? _columns.Count - 1 : 0;
        }
        if (first > 0) first--;
        if (last < _columns.Count - 1) last++;
        start = first;
        end = last;
    }

    bool VisibleColumnsChanged()
    {
        int start = 0, end = 0;
        ComputeVisibleColumns(_scrollController.ViewportSize.Width, ref start, ref end);
        return start != _builtColumnStart || end != _builtColumnEnd;
    }

    // ------------------------------------------------------------ 滚动与生命周期

    void OnScrolled(ScrollEvent e)
    {
        if (!_hasBuilt) return;
        bool changed = false;
        if (IsVirtualized)
        {
            SyncVirtualizer();
            var after = _virtualizer.GetRange();
            changed = after.StartIndex != _builtRange.StartIndex || after.EndIndex != _builtRange.EndIndex
                || after.OverscanStartIndex != _builtRange.OverscanStartIndex || after.OverscanEndIndex != _builtRange.OverscanEndIndex;
        }
        // 可见列变化：行的子单元格集合变了，完整重建；只有纵向范围变化：已实现的行可以跳过
        if (VisibleColumnsChanged()) Invalidate();
        else if (changed) InvalidateViewport(fromLayout: false);
    }

    void OnLayoutCompleted(UIRoot root)
    {
        if (!ReferenceEquals(root, _root) || !_hasBuilt) return;
        double width = _scrollController.ViewportSize.Width;
        double height = _scrollController.ViewportSize.Height;
        if (Math.Abs(width - _builtViewportWidth) > 0.5 || Math.Abs(height - _builtViewportHeight) > 0.5)
        {
            InvalidateFromLayout();
            return;
        }
        if (IsVirtualized)
        {
            var before = _virtualizer.GetRange();
            SyncVirtualizer();
            var after = _virtualizer.GetRange();
            if (before.StartIndex != after.StartIndex || before.EndIndex != after.EndIndex
                || before.OverscanStartIndex != after.OverscanStartIndex || before.OverscanEndIndex != after.OverscanEndIndex)
            {
                if (VisibleColumnsChanged()) InvalidateFromLayout();
                else InvalidateViewport(fromLayout: true);
                return;
            }
        }
        if (VisibleColumnsChanged()) InvalidateFromLayout();
    }

    void AttachRoot()
    {
        var root = Root;
        if (ReferenceEquals(root, _root)) return;
        if (_root is not null) _root.LayoutCompleted -= OnLayoutCompleted;
        _root = root;
        if (_root is not null) _root.LayoutCompleted += OnLayoutCompleted;
    }

    protected override void OnUnmount()
    {
        if (_root is not null) _root.LayoutCompleted -= OnLayoutCompleted;
        _root = null;
        _sourceSnapshot = null;
        _orderDirty = true;
        _autoWidths.Clear();
        _rowSlotPool.Reset();
        _cachedHeader = null;
        _builtHeaderInputs.Clear();
        _builtHeaderInputRefs.Clear();
        _columnCellStyles.Clear();
        _cachedCellStyleOffsets.Clear();
        _cachedCellStyleWidths.Clear();
        _columnCellAttrs.Clear();
        _cachedRowStyleWidth = double.NaN;
        _cachedRowStyleHeight = double.NaN;
        _rowStyleSuffix = "";
        _cachedActiveRowIndex = -1;
        _cachedActiveRowId = null;
        ResetItemLookup();
        for (int i = 0; i < _columns.Count; i++)
        {
            if (ReferenceEquals(_columns[i].Owner, this)) _columns[i].Owner = null;
        }
        _columns.Clear();
        base.OnUnmount();
    }

    static string Pixels(double value) =>
        value.ToString("0.#########", CultureInfo.InvariantCulture) + "px";
}
