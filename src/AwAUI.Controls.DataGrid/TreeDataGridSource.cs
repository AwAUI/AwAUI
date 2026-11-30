using System;
using System.Collections.Generic;

namespace AwAUI.Controls.DataGrid;

/// <summary>Represents one flattened visible row in a <see cref="TreeDataGrid"/>.</summary>
public sealed class TreeDataGridRowModel
{
    public TreeDataGridRowModel(object? model, int level, bool hasChildren, bool isExpanded, int parentIndex)
    {
        Model = model;
        Level = level;
        HasChildren = hasChildren;
        IsExpanded = isExpanded;
        ParentIndex = parentIndex;
    }

    public object? Model { get; }
    public int Level { get; }
    public bool HasChildren { get; }
    public bool IsExpanded { get; }
    public int ParentIndex { get; }
}

/// <summary>Data source contract for <see cref="TreeDataGrid"/>.</summary>
public abstract class TreeDataGridSource
{
    public abstract IList<TreeDataGridColumn> Columns { get; }
    public abstract IReadOnlyList<TreeDataGridRowModel> Rows { get; }
    public abstract event Action? Changed;

    public abstract void ToggleExpand(int rowIndex);
    public abstract void Expand(int rowIndex);
    public abstract void Collapse(int rowIndex);
    public abstract void ExpandAll();
    public abstract void CollapseAll();
    public abstract void SortBy(TreeDataGridColumn? column, DataGridSortDirection direction);
}

/// <summary>A flat (single-level) data source for <see cref="TreeDataGrid"/>.</summary>
public sealed class FlatTreeDataGridSource<T> : TreeDataGridSource
{
    readonly List<TreeDataGridColumn> _columns = new();
    readonly List<TreeDataGridRowModel> _rows = new();
    IEnumerable<T> _items;
    TreeDataGridColumn? _sortColumn;
    DataGridSortDirection _sortDirection;

    public FlatTreeDataGridSource(IEnumerable<T> items)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        Rebuild();
    }

    public IEnumerable<T> Items
    {
        get => _items;
        set
        {
            _items = value ?? Array.Empty<T>();
            Rebuild();
            Changed?.Invoke();
        }
    }

    public override IList<TreeDataGridColumn> Columns => _columns;
    public override IReadOnlyList<TreeDataGridRowModel> Rows => _rows;
    public override event Action? Changed;

    public override void ToggleExpand(int rowIndex) { }
    public override void Expand(int rowIndex) { }
    public override void Collapse(int rowIndex) { }
    public override void ExpandAll() { }
    public override void CollapseAll() { }

    public override void SortBy(TreeDataGridColumn? column, DataGridSortDirection direction)
    {
        _sortColumn = direction == DataGridSortDirection.None ? null : column;
        _sortDirection = direction;
        foreach (var col in _columns)
            col.SortDirection = ReferenceEquals(col, _sortColumn) ? direction : DataGridSortDirection.None;
        Rebuild();
        Changed?.Invoke();
    }

    void Rebuild()
    {
        var list = new List<T>(_items);
        if (_sortColumn is not null && _sortDirection != DataGridSortDirection.None && list.Count > 1)
        {
            bool asc = _sortDirection == DataGridSortDirection.Ascending;
            var indexed = new List<(T Item, int Index)>(list.Count);
            for (int i = 0; i < list.Count; i++) indexed.Add((list[i], i));
            indexed.Sort((a, b) =>
            {
                int cmp = _sortColumn.Compare(a.Item, b.Item);
                if (cmp == 0) return a.Index.CompareTo(b.Index);
                return asc ? cmp : -cmp;
            });
            list.Clear();
            foreach (var entry in indexed) list.Add(entry.Item);
        }

        _rows.Clear();
        foreach (var item in list)
            _rows.Add(new TreeDataGridRowModel(item, level: 0, hasChildren: false, isExpanded: false, parentIndex: -1));
    }
}

/// <summary>A hierarchical data source that flattens expanded branches for <see cref="TreeDataGrid"/>.</summary>
public sealed class HierarchicalTreeDataGridSource<T> : TreeDataGridSource
{
    readonly List<TreeDataGridColumn> _columns = new();
    readonly List<TreeDataGridRowModel> _rows = new();
    readonly HashSet<T> _expanded;
    IEnumerable<T> _items;
    Func<T, IEnumerable<T>?> _childrenSelector;
    Func<T, bool>? _hasChildrenSelector;
    TreeDataGridColumn? _sortColumn;
    DataGridSortDirection _sortDirection;

    public HierarchicalTreeDataGridSource(
        IEnumerable<T> items,
        Func<T, IEnumerable<T>?> childrenSelector,
        Func<T, bool>? hasChildrenSelector = null)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _childrenSelector = childrenSelector ?? throw new ArgumentNullException(nameof(childrenSelector));
        _hasChildrenSelector = hasChildrenSelector;
        _expanded = typeof(T).IsValueType
            ? new HashSet<T>()
            : new HashSet<T>(ReferenceEqualityComparer.Instance as IEqualityComparer<T> ?? EqualityComparer<T>.Default);
        Rebuild();
    }

    public IEnumerable<T> Items
    {
        get => _items;
        set
        {
            _items = value ?? Array.Empty<T>();
            Rebuild();
            Changed?.Invoke();
        }
    }

    public Func<T, IEnumerable<T>?> ChildrenSelector
    {
        get => _childrenSelector;
        set
        {
            _childrenSelector = value ?? throw new ArgumentNullException(nameof(value));
            Rebuild();
            Changed?.Invoke();
        }
    }

    public Func<T, bool>? HasChildrenSelector
    {
        get => _hasChildrenSelector;
        set
        {
            _hasChildrenSelector = value;
            Rebuild();
            Changed?.Invoke();
        }
    }

    public override IList<TreeDataGridColumn> Columns => _columns;
    public override IReadOnlyList<TreeDataGridRowModel> Rows => _rows;
    public override event Action? Changed;

    public bool IsExpanded(T item) => _expanded.Contains(item);

    public void SetExpanded(T item, bool expanded)
    {
        bool changed = expanded ? _expanded.Add(item) : _expanded.Remove(item);
        if (!changed) return;
        Rebuild();
        Changed?.Invoke();
    }

    public override void ToggleExpand(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _rows.Count) return;
        var row = _rows[rowIndex];
        if (!row.HasChildren || row.Model is not T item) return;
        SetExpanded(item, !row.IsExpanded);
    }

    public override void Expand(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _rows.Count) return;
        var row = _rows[rowIndex];
        if (!row.HasChildren || row.IsExpanded || row.Model is not T item) return;
        SetExpanded(item, true);
    }

    public override void Collapse(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _rows.Count) return;
        var row = _rows[rowIndex];
        if (!row.HasChildren || !row.IsExpanded || row.Model is not T item) return;
        SetExpanded(item, false);
    }

    public override void ExpandAll()
    {
        bool changed = false;
        void Walk(IEnumerable<T> nodes)
        {
            foreach (var node in nodes)
            {
                var children = GetChildrenList(node);
                if (HasChildren(node, children))
                {
                    if (_expanded.Add(node)) changed = true;
                    if (children is not null) Walk(children);
                }
            }
        }
        Walk(_items);
        if (!changed) return;
        Rebuild();
        Changed?.Invoke();
    }

    public override void CollapseAll()
    {
        if (_expanded.Count == 0) return;
        _expanded.Clear();
        Rebuild();
        Changed?.Invoke();
    }

    public override void SortBy(TreeDataGridColumn? column, DataGridSortDirection direction)
    {
        _sortColumn = direction == DataGridSortDirection.None ? null : column;
        _sortDirection = direction;
        foreach (var col in _columns)
            col.SortDirection = ReferenceEquals(col, _sortColumn) ? direction : DataGridSortDirection.None;
        Rebuild();
        Changed?.Invoke();
    }

    void Rebuild()
    {
        _rows.Clear();
        AppendLevel(_items, level: 0, parentIndex: -1);
    }

    void AppendLevel(IEnumerable<T> items, int level, int parentIndex)
    {
        var list = SortLevel(items);
        foreach (var item in list)
        {
            var children = GetChildrenList(item);
            bool hasChildren = HasChildren(item, children);
            bool isExpanded = hasChildren && _expanded.Contains(item);
            int currentIndex = _rows.Count;
            _rows.Add(new TreeDataGridRowModel(item, level, hasChildren, isExpanded, parentIndex));
            if (isExpanded && children is not null)
                AppendLevel(children, level + 1, currentIndex);
        }
    }

    List<T> SortLevel(IEnumerable<T> items)
    {
        var list = new List<T>(items);
        if (_sortColumn is null || _sortDirection == DataGridSortDirection.None || list.Count <= 1)
            return list;

        bool asc = _sortDirection == DataGridSortDirection.Ascending;
        var indexed = new List<(T Item, int Index)>(list.Count);
        for (int i = 0; i < list.Count; i++) indexed.Add((list[i], i));
        indexed.Sort((a, b) =>
        {
            int cmp = _sortColumn.Compare(a.Item, b.Item);
            if (cmp == 0) return a.Index.CompareTo(b.Index);
            return asc ? cmp : -cmp;
        });

        var sorted = new List<T>(list.Count);
        foreach (var entry in indexed) sorted.Add(entry.Item);
        return sorted;
    }

    List<T>? GetChildrenList(T item)
    {
        var raw = _childrenSelector(item);
        if (raw is null) return null;
        if (raw is List<T> l) return l;
        return new List<T>(raw);
    }

    bool HasChildren(T item, List<T>? children) =>
        _hasChildrenSelector is not null
            ? _hasChildrenSelector(item)
            : children is { Count: > 0 };
}
