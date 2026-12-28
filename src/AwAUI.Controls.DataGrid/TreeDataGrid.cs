using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using UIButton = AwAUI.UI.Button;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.DataGrid;

/// <summary>
/// A hierarchical data grid with expandable tree rows, column sorting, single/multiple selection,
/// keyboard navigation, and fixed-height viewport virtualization.
/// </summary>
public sealed partial class TreeDataGrid : Control
{
    const double DefaultRowHeight = 32;
    const double DefaultHeaderHeight = 32;

    readonly Virtualizer _virtualizer = new(0);
    readonly ScrollController _scrollController = new();
    readonly SelectionModel<int> _selection = new();
    readonly List<int> _indices = new();
    readonly List<double> _columnWidths = new();
    readonly List<double> _columnOffsets = new();

    UIRoot? _root;
    TreeDataGridSource? _source;
    int _currentRow = -1;
    long _revision;
    double _rowHeight = DefaultRowHeight;
    double _headerHeight = DefaultHeaderHeight;
    DataGridLength _columnWidth = DataGridLength.Star(1);
    SelectionMode _selectionMode = SelectionMode.Single;
    bool _canUserSortColumns = true;
    bool _isEnabled = true;
    bool _isVirtualized = true;
    bool _recycleRows;
    int _overscan = 2;
    readonly VirtualizerSlotPool _rowSlotPool = new();
    Div? _cachedHeader;
    readonly List<double> _headerInputs = new(), _builtHeaderInputs = new();
    readonly List<object?> _headerInputRefs = new(), _builtHeaderInputRefs = new();
    bool _hasBuilt;
    double _builtViewportWidth = -1;
    double _builtViewportHeight = -1;
    VirtualRange _builtRange;

    public TreeDataGrid()
    {
        _scrollController.Scrolled += OnScrolled;
    }

    /// <summary>The flat or hierarchical data source.</summary>
    public TreeDataGridSource? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            if (_source is not null) _source.Changed -= OnSourceChanged;
            _source = value;
            if (_source is not null) _source.Changed += OnSourceChanged;
            _selection.Clear();
            _currentRow = _source is { Rows.Count: > 0 } ? 0 : -1;
            Invalidate();
        }
    }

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

    public bool IsVirtualized
    {
        get => _isVirtualized;
        set
        {
            if (_isVirtualized == value) return;
            _isVirtualized = value;
            if (!value) _rowSlotPool.Reset();
            Invalidate();
        }
    }

    /// <summary>Opt-in row recycling for virtualized scrolling (#295).</summary>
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

    public int RowCount => _source?.Rows.Count ?? 0;
    public int CurrentRowIndex => _currentRow;
    public int SelectedIndex => _selection.SelectedIndex;
    public IReadOnlyList<int> SelectedIndices => _selection.SelectedIndexes;

    public IReadOnlyList<object?> SelectedItems => new GridRows(_source?.Rows).Snapshot(_selection.SelectedIndexes);

    public event EventHandler<DataGridSelectionChangedEventArgs>? SelectionChanged;
    public Action<int>? SelectedIndexChanged { get; set; }

    public void Refresh() => Invalidate();

    internal void ToggleRowExpand(int rowIndex)
    {
        if (!IsEnabled || _source is null) return;
        _source.ToggleExpand(rowIndex);
    }

    protected override Node Build()
    {
        AttachRoot();

        var columns = _source?.Columns ?? Array.Empty<TreeDataGridColumn>();
        var rows = _source?.Rows ?? Array.Empty<TreeDataGridRowModel>();
        int rowCount = rows.Count;

        if (_indices.Count != rowCount)
        {
            _indices.Clear();
            for (int i = 0; i < rowCount; i++) _indices.Add(i);
            _selection.Source = _indices;
        }
        else if (_selection.Source is null)
        {
            _selection.Source = _indices;
        }

        if (rowCount > 0)
        {
            if (_currentRow < 0 || _currentRow >= rowCount)
                _currentRow = _selection.SelectedIndex >= 0 && _selection.SelectedIndex < rowCount ? _selection.SelectedIndex : 0;
        }
        else
        {
            _currentRow = -1;
        }

        _selection.SingleSelect = SelectionMode == SelectionMode.Single;

        double rowHeight = RowHeight > 0 && !double.IsInfinity(RowHeight) ? RowHeight : DefaultRowHeight;
        double headerHeight = Math.Max(0, HeaderHeight);
        double viewportWidth = _scrollController.ViewportSize.Width;
        double available = viewportWidth > 0 ? viewportWidth : 0;

        var lengths = new List<DataGridLength>(columns.Count);
        var autos = new List<double>(columns.Count);
        foreach (var column in columns)
        {
            lengths.Add(column.Width ?? ColumnWidth);
            autos.Add(column.Width is { IsAuto: true } || (column.Width is null && ColumnWidth.IsAuto)
                ? EstimateAutoWidth(column, rows)
                : 0);
        }

        var widths = DataGridColumnWidths.Allocate(lengths, autos, available);
        for (int i = 0; i < widths.Length; i++)
        {
            var col = columns[i];
            double w = Math.Max(col.MinWidth, Math.Min(col.MaxWidth, widths[i]));
            if (double.IsNaN(w) || double.IsInfinity(w) || w < 0) w = col.MinWidth;
            widths[i] = w;
        }

        _columnWidths.Clear();
        _columnOffsets.Clear();
        double x = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            _columnWidths.Add(widths[i]);
            _columnOffsets.Add(x);
            columns[i].ActualWidth = widths[i];
            x += widths[i];
        }
        double totalWidth = x;

        _revision++;

        double contentHeight = headerHeight + rowCount * rowHeight;
        IReadOnlyList<VirtualItem> virtualItems;
        if (IsVirtualized)
        {
            _virtualizer.SetOptions(new VirtualizerOptions
            {
                ItemSize = rowHeight,
                Overscan = Math.Max(0, Overscan),
                ScrollMargin = headerHeight,
                ScrollPaddingStart = headerHeight,
            });
            _virtualizer.SetCount(rowCount);
            SyncVirtualizer();
            _builtRange = _virtualizer.GetRange();
            virtualItems = _virtualizer.GetVirtualItems();
        }
        else
        {
            _builtRange = default;
            virtualItems = Array.Empty<VirtualItem>();
        }

        var extent = new Div
        {
            Style = "position:relative;width:" + Pixels(totalWidth) + ";height:" + Pixels(contentHeight) + ";",
        };
        extent.Attributes["part"] = "extent";

        if (headerHeight > 0)
        {
            if (_cachedHeader is null || HeaderInputsChanged(columns, headerHeight, totalWidth))
                _cachedHeader = BuildHeader(columns, headerHeight, totalWidth);
            extent.Children.Add(_cachedHeader);
        }
        else
        {
            _cachedHeader = null;
        }

        if (IsVirtualized)
        {
            if (_recycleRows)
            {
                Span<int> visible = virtualItems.Count <= 128 ? stackalloc int[virtualItems.Count] : new int[virtualItems.Count];
                int visibleCount = 0;
                for (int i = 0; i < virtualItems.Count; i++)
                {
                    int idx = virtualItems[i].Index;
                    if (idx >= 0 && idx < rowCount) visible[visibleCount++] = idx;
                }
                _rowSlotPool.Prepare(visible.Slice(0, visibleCount));
            }
            foreach (var item in virtualItems)
            {
                if (item.Index < 0 || item.Index >= rowCount) continue;
                extent.Children.Add(BuildRowComponent(item.Index, item.Start, rows[item.Index]));
            }
        }
        else
        {
            for (int i = 0; i < rowCount; i++)
                extent.Children.Add(BuildRowComponent(i, headerHeight + i * rowHeight, rows[i]));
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
        grid.Attributes["aria-rowcount"] = (rowCount + (headerHeight > 0 ? 1 : 0)).ToString(CultureInfo.InvariantCulture);
        grid.Attributes["aria-colcount"] = columns.Count.ToString(CultureInfo.InvariantCulture);
        grid.Attributes["aria-multiselectable"] = SelectionMode == SelectionMode.Single ? null : "true";
        grid.Attributes["aria-disabled"] = IsEnabled ? null : "true";

        _builtViewportWidth = viewportWidth;
        _builtViewportHeight = _scrollController.ViewportSize.Height;
        _hasBuilt = true;

        return Apply(grid, "aw-treedatagrid");
    }

    Div BuildHeader(IList<TreeDataGridColumn> columns, double headerHeight, double totalWidth)
    {
        var header = new Div
        {
            Class = "aw-treedatagrid-header",
            Role = Role.Row,
            Style = "position:sticky;top:0;z-index:3;display:flex;align-items:stretch;width:" + Pixels(totalWidth) + ";height:" + Pixels(headerHeight) + ";",
        };
        header.Attributes["part"] = "header";
        header.Attributes["aria-rowindex"] = "1";

        for (int c = 0; c < columns.Count; c++)
        {
            int columnIndex = c;
            var col = columns[c];
            double w = _columnWidths[c];
            bool sortable = CanUserSortColumns && col.CanUserSort;

            var cell = new UIButton
            {
                Class = "aw-treedatagrid-column-header",
                Disabled = !IsEnabled,
                TabIndex = sortable && IsEnabled ? 0 : -1,
                Style = "width:" + Pixels(w) + ";height:" + Pixels(headerHeight) + ";flex-shrink:0;",
                Children = [col.BuildHeaderContent()],
                OnClick = _ =>
                {
                    if (sortable && IsEnabled) SortByColumn(columnIndex);
                },
            };
            cell.Attributes["role"] = "columnheader";
            cell.Attributes["part"] = "column-header";
            cell.Attributes["aria-colindex"] = (c + 1).ToString(CultureInfo.InvariantCulture);
            cell.Attributes["data-sortable"] = sortable ? "true" : null;
            if (col.SortDirection != DataGridSortDirection.None)
            {
                cell.Attributes["data-sorted"] = col.SortDirection == DataGridSortDirection.Ascending ? "ascending" : "descending";
                cell.Attributes["aria-sort"] = col.SortDirection == DataGridSortDirection.Ascending ? "ascending" : "descending";
                var indicator = new UIText(col.SortDirection == DataGridSortDirection.Ascending ? "▲" : "▼");
                indicator.Class = "aw-treedatagrid-sort-indicator";
                indicator.Attributes["aria-hidden"] = "true";
                cell.Children.Add(indicator);
            }
            header.Children.Add(cell);
        }

        return header;
    }

    bool HeaderInputsChanged(IList<TreeDataGridColumn> columns, double headerHeight, double totalWidth)
    {
        _headerInputs.Clear();
        _headerInputRefs.Clear();
        _headerInputs.Add(headerHeight);
        _headerInputs.Add(totalWidth);
        _headerInputs.Add(CanUserSortColumns ? 1 : 0);
        _headerInputs.Add(IsEnabled ? 1 : 0);
        for (int c = 0; c < columns.Count; c++)
        {
            var col = columns[c];
            _headerInputRefs.Add(col);
            _headerInputRefs.Add(col.Header);
            _headerInputs.Add((int)col.SortDirection);
            _headerInputs.Add(col.CanUserSort ? 1 : 0);
            _headerInputs.Add(_columnWidths[c]);
        }
        bool changed = _headerInputs.Count != _builtHeaderInputs.Count || _headerInputRefs.Count != _builtHeaderInputRefs.Count;
        if (!changed)
        {
            for (int i = 0; i < _headerInputs.Count; i++)
                if (!_headerInputs[i].Equals(_builtHeaderInputs[i])) { changed = true; break; }
        }
        if (!changed)
        {
            for (int i = 0; i < _headerInputRefs.Count; i++)
                if (!ReferenceEquals(_headerInputRefs[i], _builtHeaderInputRefs[i])) { changed = true; break; }
        }
        _builtHeaderInputs.Clear();
        _builtHeaderInputs.AddRange(_headerInputs);
        _builtHeaderInputRefs.Clear();
        _builtHeaderInputRefs.AddRange(_headerInputRefs);
        return changed;
    }

    TreeDataGridRow BuildRowComponent(int rowIndex, double top, TreeDataGridRowModel model) => new()
    {
        Key = _recycleRows && IsVirtualized ? Node.BoxKey(_rowSlotPool.GetSlot(rowIndex)) : Node.BoxKey(rowIndex),
        Grid = this,
        RowIndex = rowIndex,
        Model = model,
        Top = top,
        IsSelected = _selection.IsSelected(rowIndex),
        Revision = _revision,
    };

    internal Node BuildRowNode(TreeDataGridRow rowComponent)
    {
        int rowIndex = rowComponent.RowIndex;
        var model = rowComponent.Model;
        double rowHeight = RowHeight > 0 && !double.IsInfinity(RowHeight) ? RowHeight : DefaultRowHeight;
        var columns = _source?.Columns ?? Array.Empty<TreeDataGridColumn>();

        var row = new Div
        {
            Class = "aw-treedatagrid-row",
            Role = Role.Row,
            Style = "position:absolute;left:0;right:0;top:" + Pixels(rowComponent.Top) + ";height:" + Pixels(rowHeight) + ";",
            OnPointerDown = e => OnRowPointerDown(e, rowIndex),
        };
        row.Attributes["part"] = "row";
        row.Attributes["aria-rowindex"] = (rowIndex + 2).ToString(CultureInfo.InvariantCulture);
        row.Attributes["aria-level"] = (model.Level + 1).ToString(CultureInfo.InvariantCulture);
        row.Attributes["aria-selected"] = rowComponent.IsSelected ? "true" : "false";
        row.Attributes["data-selected"] = rowComponent.IsSelected ? "true" : null;
        row.Attributes["data-current"] = rowIndex == _currentRow ? "true" : null;
        if (model.HasChildren)
            row.Attributes["aria-expanded"] = model.IsExpanded ? "true" : "false";

        for (int c = 0; c < columns.Count; c++)
        {
            var col = columns[c];
            double left = _columnOffsets[c];
            double width = _columnWidths[c];
            var cell = new Div
            {
                Class = "aw-treedatagrid-cell",
                Style = "position:absolute;top:0;bottom:0;left:" + Pixels(left) + ";width:" + Pixels(width) + ";",
                Children = [col.BuildCell(this, model, rowIndex, c)],
            };
            cell.Attributes["role"] = "gridcell";
            cell.Attributes["part"] = "cell";
            cell.Attributes["aria-colindex"] = (c + 1).ToString(CultureInfo.InvariantCulture);
            row.Children.Add(cell);
        }

        return row;
    }

    void OnRowPointerDown(PointerEvent e, int rowIndex)
    {
        if (!IsEnabled) return;
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        bool toggle = (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool right = e.Button == PointerButtons.Right;

        _currentRow = rowIndex;
        ChangeSelection(() => SelectionGestures.Update(
            _selection,
            rowIndex,
            PrimitiveSelectionMode,
            range: shift,
            toggle: toggle,
            rightButton: right,
            fromFocus: false));
    }

    void HandleKeyDown(KeyEvent e)
    {
        if (!IsEnabled || e.DefaultPrevented || _source is null) return;
        int count = RowCount;
        if (count == 0) return;
        if (_currentRow < 0 || _currentRow >= count) _currentRow = 0;

        string key = e.Key ?? "";
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        bool primary = e.HasPrimaryModifier;

        if (primary && (key == "a" || key == "A"))
        {
            if (SelectionMode == SelectionMode.Single) return;
            e.PreventDefault();
            ChangeSelection(() =>
            {
                _selection.SingleSelect = false;
                _selection.SelectAll();
            });
            return;
        }

        switch (key)
        {
            case "ArrowDown":
                e.PreventDefault();
                MoveToRow(Math.Min(count - 1, _currentRow + 1), shift);
                return;

            case "ArrowUp":
                e.PreventDefault();
                MoveToRow(Math.Max(0, _currentRow - 1), shift);
                return;

            case "Home":
                e.PreventDefault();
                MoveToRow(0, shift);
                return;

            case "End":
                e.PreventDefault();
                MoveToRow(count - 1, shift);
                return;

            case "ArrowRight":
            {
                e.PreventDefault();
                var current = _source.Rows[_currentRow];
                if (current.HasChildren && !current.IsExpanded)
                {
                    _source.Expand(_currentRow);
                }
                else if (current.HasChildren && current.IsExpanded && _currentRow + 1 < count)
                {
                    MoveToRow(_currentRow + 1, extend: false);
                }
                return;
            }

            case "ArrowLeft":
            {
                e.PreventDefault();
                var current = _source.Rows[_currentRow];
                if (current.HasChildren && current.IsExpanded)
                {
                    _source.Collapse(_currentRow);
                }
                else if (current.ParentIndex >= 0)
                {
                    MoveToRow(current.ParentIndex, extend: false);
                }
                return;
            }

            case " ":
            case "Spacebar":
                e.PreventDefault();
                if (SelectionMode == SelectionMode.Single)
                    ChangeSelection(() => SelectSingle(_currentRow));
                else
                    ChangeSelection(() => SelectionGestures.Update(_selection, _currentRow, PrimitiveSelectionMode,
                        range: false, toggle: true, rightButton: false, fromFocus: false));
                return;

            case "Enter":
            case "NumpadEnter":
                e.PreventDefault();
                if (_source.Rows[_currentRow].HasChildren)
                    _source.ToggleExpand(_currentRow);
                return;
        }
    }

    void MoveToRow(int target, bool extend)
    {
        if (target < 0 || target >= RowCount) return;
        _currentRow = target;
        if (extend && SelectionMode != SelectionMode.Single)
        {
            ChangeSelection(() => SelectionGestures.Update(_selection, target, PrimitiveSelectionMode,
                range: true, toggle: false, rightButton: false, fromFocus: false));
        }
        else if (SelectionMode == SelectionMode.Single)
        {
            ChangeSelection(() => SelectSingle(target));
        }
        else
        {
            Invalidate();
        }
    }

    void SortByColumn(int columnIndex)
    {
        if (_source is null || !CanUserSortColumns || !IsEnabled) return;
        var columns = _source.Columns;
        if (columnIndex < 0 || columnIndex >= columns.Count) return;
        var col = columns[columnIndex];
        if (!col.CanUserSort) return;

        var next = col.SortDirection switch
        {
            DataGridSortDirection.None => DataGridSortDirection.Ascending,
            DataGridSortDirection.Ascending => DataGridSortDirection.Descending,
            _ => DataGridSortDirection.None,
        };
        _source.SortBy(col, next);
    }

    void SelectSingle(int index)
    {
        _selection.Clear();
        _selection.Select(index);
    }

    void ChangeSelection(Action mutate)
    {
        if (GridSelection.Apply(_selection, mutate) is { } delta)
        {
            // Capture event data before a subscriber can change the row source.
            var args = SelectionChanged is null ? null : new GridRows(_source?.Rows).Event(_selection, delta);
            SelectedIndexChanged?.Invoke(_selection.SelectedIndex);
            if (args is not null) SelectionChanged?.Invoke(this, args);
        }
        Invalidate();
    }

    AwAUI.Controls.Primitives.SelectionMode PrimitiveSelectionMode => GridSelection.GestureMode(SelectionMode);

    void OnSourceChanged() => Invalidate();

    void AttachRoot()
    {
        var current = Root;
        if (ReferenceEquals(_root, current)) return;
        if (_root is not null) _root.LayoutCompleted -= OnLayoutCompleted;
        _root = current;
        if (_root is not null) _root.LayoutCompleted += OnLayoutCompleted;
    }

    void OnLayoutCompleted(UIRoot root)
    {
        if (!_hasBuilt) return;
        double w = _scrollController.ViewportSize.Width;
        double h = _scrollController.ViewportSize.Height;
        bool viewportChanged = !w.Equals(_builtViewportWidth) || !h.Equals(_builtViewportHeight);
        if (!viewportChanged) return;
        if (IsVirtualized)
        {
            SyncVirtualizer();
            var range = _virtualizer.GetRange();
            if (!RangesEqual(range, _builtRange) || !w.Equals(_builtViewportWidth))
                InvalidateFromLayout();
        }
        else if (!w.Equals(_builtViewportWidth))
        {
            InvalidateFromLayout();
        }
    }

    void OnScrolled(ScrollEvent e)
    {
        if (!_hasBuilt || !IsVirtualized) return;
        SyncVirtualizer();
        var range = _virtualizer.GetRange();
        if (!RangesEqual(range, _builtRange))
            Invalidate();
    }

    void SyncVirtualizer()
    {
        _virtualizer.ScrollOffset = Math.Max(0, _scrollController.OffsetY);
        _virtualizer.ViewportSize = Math.Max(0, _scrollController.ViewportSize.Height);
    }

    static bool RangesEqual(VirtualRange a, VirtualRange b) =>
        a.StartIndex == b.StartIndex && a.EndIndex == b.EndIndex
        && a.OverscanStartIndex == b.OverscanStartIndex && a.OverscanEndIndex == b.OverscanEndIndex;

    static double EstimateAutoWidth(TreeDataGridColumn column, IReadOnlyList<TreeDataGridRowModel> rows)
    {
        int chars = column.GetHeaderText().Length;
        int sample = Math.Min(rows.Count, 50);
        for (int i = 0; i < sample; i++)
            chars = Math.Max(chars, column.GetCellText(rows[i].Model).Length + rows[i].Level * 2);
        return Math.Max(column.MinWidth, chars * 8.0 + 24.0);
    }

    static string Pixels(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "px";
}

/// <summary>One realized row component of a <see cref="TreeDataGrid"/>.</summary>
public sealed partial class TreeDataGridRow : Component
{
    internal TreeDataGrid Grid { get; set; } = null!;
    public int RowIndex { get; set; }
    public TreeDataGridRowModel Model { get; set; } = null!;
    public double Top { get; set; }
    public bool IsSelected { get; set; }
    public long Revision { get; set; }

    protected override Node Build() => Grid.BuildRowNode(this);
}
