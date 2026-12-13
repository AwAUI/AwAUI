using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Controls.DataGrid;

public sealed partial class DataGrid
{
    DataGridColumn? _sortColumn;

    DataGridColumn? _appliedColumn;
    DataGridSortDirection _appliedDirection;
    string? _appliedPath;
    IComparer? _appliedComparer;
    bool _orderDirty = true;

    // Invalidation is split: a source snapshot may survive many sort orders, and
    // a display order survives all viewport/selection/layout-only builds.
    void EnsureDisplayOrder(List<object?> source)
    {
        ApplySortState();
        var column = _sortColumn;
        var direction = column?.SortDirection ?? DataGridSortDirection.None;
        string? path = column?.SortMemberPath ?? column?.Binding;
        var comparer = column?.Comparer;
        if (!_orderDirty && ReferenceEquals(column, _appliedColumn) && direction == _appliedDirection
            && path == _appliedPath && ReferenceEquals(comparer, _appliedComparer)) return;

        var display = column is null || source.Count < 2 ? source : SortRows(source, column);
        UpdateDisplayItems(display);
        _appliedColumn = column;
        _appliedDirection = direction;
        _appliedPath = path;
        _appliedComparer = comparer;
        _orderDirty = false;
    }

    static List<object?> SortRows(List<object?> source, DataGridColumn column)
    {
        bool ascending = column.SortDirection == DataGridSortDirection.Ascending;
        var comparer = column.Comparer;
        var keys = new object?[source.Count];
        var order = new int[source.Count];
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
            keys[i] = column.GetSortValue(source[i]);
        }
        Array.Sort(order, (a, b) =>
        {
            int result = CompareValues(keys[a], keys[b], comparer);
            if (result == 0) return a.CompareTo(b); // Stable even for descending order.
            return ascending ? result : (result < 0 ? 1 : -1);
        });
        var display = new List<object?>(source.Count);
        foreach (int index in order) display.Add(source[index]);
        return display;
    }

    void SortByColumn(int index)
    {
        if (!CanUserSortColumns || !IsEnabled || index < 0 || index >= _columns.Count) return;
        var column = _columns[index];
        if (!column.CanUserSort) return;
        var next = column.SortDirection == DataGridSortDirection.None ? DataGridSortDirection.Ascending
            : column.SortDirection == DataGridSortDirection.Ascending ? DataGridSortDirection.Descending
            : DataGridSortDirection.None;
        foreach (var other in _columns)
            if (!ReferenceEquals(other, column)) other.SortDirection = DataGridSortDirection.None;
        column.SortDirection = next;
        _sortColumn = next == DataGridSortDirection.None ? null : column;
        Invalidate();
    }

    /// <summary>Re-reads declarative sort directions supplied through <see cref="DataGridColumn.SortDirection"/>.</summary>
    void ApplySortState()
    {
        if (_sortColumn is not null && !_columns.Contains(_sortColumn)) _sortColumn = null;
        if (_sortColumn is not null && _sortColumn.SortDirection == DataGridSortDirection.None) _sortColumn = null;
        if (_sortColumn is null)
        {
            foreach (var column in _columns)
            {
                if (column.SortDirection == DataGridSortDirection.None) continue;
                _sortColumn = column;
                break;
            }
        }
    }

    static int CompareValues(object? left, object? right, IComparer? comparer)
    {
        if (ReferenceEquals(left, right)) return 0;
        if (left is null) return -1;
        if (right is null) return 1;
        if (comparer is not null)
        {
            try
            {
                return comparer.Compare(left, right);
            }
            catch (Exception)
            {
                // 自定义比较器不能比较这对值时回退到 IComparable / 字符串比较。
            }
        }
        if (left is IComparable comparable)
        {
            try
            {
                return comparable.CompareTo(right);
            }
            catch (ArgumentException)
            {
            }
        }
        if (right is IComparable reverse)
        {
            try
            {
                return -reverse.CompareTo(left);
            }
            catch (ArgumentException)
            {
            }
        }
        return string.Compare(
            Convert.ToString(left, CultureInfo.InvariantCulture),
            Convert.ToString(right, CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }
}
